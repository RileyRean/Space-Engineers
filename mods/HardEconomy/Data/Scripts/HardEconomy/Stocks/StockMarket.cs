using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HardEconomy
{
    // The rules of the stock market. Knows nothing about the game, StockSession connects the two.
    //
    // Prices have no memory: a random move is as likely to win as to lose, and nothing pulls a price back to normal.
    // Otherwise buying after every drop would be free money. Only what players do for or against a faction has a
    // known direction. That adds or takes a fixed number of credits, up to a limit per six hours, because a
    // percentage would make profits grow without end.
    class StockMarket
    {
        public const int HistoryHours = 24;
        const int LimitHours = 6;
        const int MostEvents = 3;
        const double SmallestNews = 0.05, BiggestNews = 0.12;

        static readonly string[] GoodNews =
        {
            "News: rich ore vein found", "News: big order came in", "News: new trade route opened",
            "News: costs were cut", "News: a debt was paid off"
        };
        static readonly string[] BadNews =
        {
            "News: a freighter was lost", "News: a mine collapsed", "News: a buyer went broke",
            "News: workers on strike", "News: caught smuggling"
        };

        public class Settings
        {
            public float StartPrice = 100, BankruptBelow = 20;
            public int MinutesPerMove = 30;
            public float RandomPercent = 1.5f, NewsPerDay = 2;
            public int SharesPerPlayer = 20000, SharesPerFaction = 100000;
            public float FeePercent = 3;
            public float MostHelp = 10, MostHarm = 15, RivalShare = 0.5f;
            public float TradePerPoint = 200000, MissionHelp = 2, HarmJob = 5;
        }

        public class Holding
        {
            public int Shares;
            public long Paid; // for the shares that are left, with fees
        }

        public class Event
        {
            public string Text;
            public double Change;
            public int Move; // when it happened
        }

        public class Stock
        {
            public long Faction;
            public string Name = "";
            public double Price;
            public readonly List<double> History = new List<double>(); // the price after each move, oldest first
            public readonly List<Event> Events = new List<Event>();    // newest first
            public readonly Dictionary<long, Holding> Holdings = new Dictionary<long, Holding>(); // by player
            // How far players moved the price in each part of the last six hours, newest last.
            internal double[] Helped, Harmed;

            // What the player sees and pays. Small changes still add up in Price.
            public double Quote { get { return Math.Round(Price, 2); } }

            public int SharesSold
            {
                get
                {
                    int sum = 0;
                    foreach (Holding holding in Holdings.Values)
                        sum += holding.Shares;
                    return sum;
                }
            }
        }

        readonly Settings settings;
        readonly Random random;
        readonly Action<long, string> notify; // player, text
        readonly Func<long, long> rivalOf;    // 0 for none
        readonly Dictionary<long, Stock> stocks = new Dictionary<long, Stock>();
        readonly int limitMoves, historyMoves;
        int seconds, move;

        public StockMarket(Settings settings, Random random, Action<long, string> notify, Func<long, long> rivalOf)
        {
            this.settings = settings;
            this.random = random;
            this.notify = notify;
            this.rivalOf = rivalOf;
            limitMoves = Math.Max(1, LimitHours * 60 / settings.MinutesPerMove);
            historyMoves = Math.Max(2, HistoryHours * 60 / settings.MinutesPerMove);
        }

        public Dictionary<long, Stock>.ValueCollection Stocks { get { return stocks.Values; } }

        public Stock Find(long faction)
        {
            Stock stock;
            return stocks.TryGetValue(faction, out stock) ? stock : null;
        }

        public void List(long faction, string name)
        {
            Stock stock = Find(faction);
            if (stock == null)
                stock = Add(faction, settings.StartPrice);
            stock.Name = name;
        }

        Stock Add(long faction, double price)
        {
            var stock = new Stock { Faction = faction, Price = price, Helped = new double[limitMoves], Harmed = new double[limitMoves] };
            stock.History.Add(price);
            stocks[faction] = stock;
            return stock;
        }

        // The faction no longer exists. pay gets the player and what the shares were worth.
        public void Delist(long faction, Action<long, long> pay)
        {
            Stock stock = stocks[faction];
            stocks.Remove(faction);
            foreach (var pair in stock.Holdings)
            {
                pay(pair.Key, WorthOf(stock.Quote, pair.Value.Shares));
                notify(pair.Key, stock.Name + " no longer exists. Your shares were paid out.");
            }
        }

        // ---------------------------------------------------------------- what moves prices

        // Call once per second while someone is playing.
        public void Tick()
        {
            if (++seconds < settings.MinutesPerMove * 60)
                return;
            seconds = 0;
            Move();
        }

        public void Move()
        {
            move++;
            foreach (Stock stock in stocks.Values)
            {
                Shift(stock.Helped);
                Shift(stock.Harmed);

                stock.Price *= 1 + Normal() * settings.RandomPercent / 100;
                if (random.NextDouble() < settings.NewsPerDay * settings.MinutesPerMove / (24.0 * 60))
                {
                    bool good = random.Next(2) == 0;
                    double change = stock.Price * (SmallestNews + random.NextDouble() * (BiggestNews - SmallestNews)) * (good ? 1 : -1);
                    string[] texts = good ? GoodNews : BadNews;
                    Change(stock, change, texts[random.Next(texts.Length)]);
                }
                else
                    CheckBankrupt(stock);

                stock.History.Add(stock.Price);
                if (stock.History.Count > historyMoves)
                    stock.History.RemoveAt(0);
            }
        }

        static void Shift(double[] parts)
        {
            for (int i = 1; i < parts.Length; i++)
                parts[i - 1] = parts[i];
            parts[parts.Length - 1] = 0;
        }

        // Average 0, usually between -1 and 1, never beyond 6.
        double Normal()
        {
            double sum = -6;
            for (int i = 0; i < 12; i++)
                sum += random.NextDouble();
            return sum;
        }

        public void Traded(long faction, long credits)
        {
            if (settings.TradePerPoint > 0)
                HelpAndRival(faction, credits / settings.TradePerPoint, "Players traded with them");
        }

        // A mission helps one faction, and its rival suffers. A harm job has a faction that ordered it and a target,
        // or only a target. When both are given, nobody else is affected. 0 means none.
        public void Worked(long helped, long harmed)
        {
            if (helped != 0 && harmed != 0)
            {
                Help(helped, settings.MissionHelp, "Job completed for them");
                Harm(harmed, settings.HarmJob, "Attacked by a player");
            }
            else if (helped != 0)
                HelpAndRival(helped, settings.MissionHelp, "Mission completed");
            else if (harmed != 0)
            {
                double change = Harm(harmed, settings.HarmJob, "Attacked by a player");
                Help(rivalOf(harmed), change * settings.RivalShare, "Their rival was attacked");
            }
        }

        void HelpAndRival(long faction, double amount, string text)
        {
            double change = Help(faction, amount, text);
            Harm(rivalOf(faction), change * settings.RivalShare, "Their rival is doing well");
        }

        // Both return how much of it was within the limit.
        double Help(long faction, double amount, string text)
        {
            Stock stock = Find(faction);
            amount = stock == null ? 0 : Limit(stock.Helped, settings.MostHelp, amount);
            if (amount > 0)
                Change(stock, amount, text);
            return amount;
        }

        double Harm(long faction, double amount, string text)
        {
            Stock stock = Find(faction);
            amount = stock == null ? 0 : Limit(stock.Harmed, settings.MostHarm, amount);
            if (amount > 0)
                Change(stock, -amount, text);
            return amount;
        }

        static double Limit(double[] parts, double most, double amount)
        {
            double used = 0;
            foreach (double part in parts)
                used += part;
            amount = Math.Max(0, Math.Min(amount, most - used));
            parts[parts.Length - 1] += amount;
            return amount;
        }

        void Change(Stock stock, double change, string text)
        {
            stock.Price += change;

            Event same = stock.Events.Find(e => e.Move == move && e.Text == text);
            if (same == null)
                same = new Event { Text = text, Move = move };
            else
                stock.Events.Remove(same);
            same.Change += change;
            AddEvent(stock, same);
            CheckBankrupt(stock);
        }

        static void AddEvent(Stock stock, Event entry)
        {
            stock.Events.Insert(0, entry);
            if (stock.Events.Count > MostEvents)
                stock.Events.RemoveAt(MostEvents);
        }

        void CheckBankrupt(Stock stock)
        {
            if (stock.Price >= settings.BankruptBelow)
                return;
            foreach (var pair in stock.Holdings)
                notify(pair.Key, stock.Name + " went bankrupt. Your " + Number(pair.Value.Shares) + " shares are worthless.");
            stock.Holdings.Clear();
            stock.Price = settings.StartPrice;
            stock.History.Clear();
            stock.History.Add(stock.Price);
            stock.Events.Clear();
            AddEvent(stock, new Event { Text = "Went bankrupt, new shares are out", Move = move });
        }

        // ---------------------------------------------------------------- buying and selling

        // Without the fee.
        public static long WorthOf(double quote, int shares)
        {
            return (long)Math.Round(quote * shares);
        }

        public static long CostOf(double quote, int shares, float feePercent)
        {
            return (long)Math.Ceiling(Math.Round(quote * shares * (1 + feePercent / 100.0), 2));
        }

        public static long PayoutOf(double quote, int shares, float feePercent)
        {
            return (long)Math.Floor(Math.Round(quote * shares * (1 - feePercent / 100.0), 2));
        }

        // How many more this player may own.
        public int RoomFor(Stock stock, long player)
        {
            return Math.Max(0, Math.Min(settings.SharesPerPlayer - SharesOf(stock, player), settings.SharesPerFaction - stock.SharesSold));
        }

        public static int SharesOf(Stock stock, long player)
        {
            Holding holding;
            return stock.Holdings.TryGetValue(player, out holding) ? holding.Shares : 0;
        }

        // seen is the total the player agreed to on the screen. Returns what is wrong, or null.
        public string Buy(long faction, long player, int shares, long seen, long balance, out long cost)
        {
            cost = 0;
            Stock stock = Find(faction);
            if (stock == null || shares <= 0)
                return "These shares are not for sale.";
            if (shares > RoomFor(stock, player))
                return "You can buy only " + Number(RoomFor(stock, player)) + " more shares of " + stock.Name + ".";
            cost = CostOf(stock.Quote, shares, settings.FeePercent);
            if (cost > seen)
                return "The price just went up. Please try again.";
            if (cost > balance)
                return "You need " + Money(cost) + " for that.";

            Holding holding;
            if (!stock.Holdings.TryGetValue(player, out holding))
                stock.Holdings[player] = holding = new Holding();
            holding.Shares += shares;
            holding.Paid += cost;
            return null;
        }

        public string Sell(long faction, long player, int shares, long seen, out long payout)
        {
            payout = 0;
            Stock stock = Find(faction);
            if (stock == null || shares <= 0 || shares > SharesOf(stock, player))
                return "You don't have these shares anymore.";
            payout = PayoutOf(stock.Quote, shares, settings.FeePercent);
            if (payout < seen)
                return "The price just went down. Please try again.";

            Holding holding = stock.Holdings[player];
            holding.Paid -= (long)Math.Round(holding.Paid * (double)shares / holding.Shares);
            holding.Shares -= shares;
            if (holding.Shares == 0)
                stock.Holdings.Remove(player);
            return null;
        }

        public static string Number(long value)
        {
            return value.ToString("#,0", CultureInfo.InvariantCulture);
        }

        public static string Money(long amount)
        {
            return Number(amount) + " SC";
        }

        // ---------------------------------------------------------------- saving

        public string Save()
        {
            var text = new StringBuilder("T;").Append(seconds).Append(';').Append(move);
            foreach (Stock stock in stocks.Values)
            {
                string id = ";" + stock.Faction.ToString(CultureInfo.InvariantCulture) + ";";
                text.Append("\nS").Append(id).Append(Text(stock.Price)).Append(';').Append(Join(stock.Helped)).Append(';')
                    .Append(Join(stock.Harmed)).Append(';').Append(Join(stock.History));
                foreach (Event entry in stock.Events)
                    text.Append("\nE").Append(id).Append(entry.Move).Append(';').Append(Text(entry.Change)).Append(';').Append(entry.Text);
                foreach (var pair in stock.Holdings)
                    text.Append("\nH").Append(id).Append(pair.Key).Append(';').Append(pair.Value.Shares).Append(';').Append(pair.Value.Paid);
            }
            return text.ToString();
        }

        public void Load(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split(';');
                long id;
                if (parts[0] == "T" && parts.Length == 3)
                {
                    int.TryParse(parts[1], out seconds);
                    int.TryParse(parts[2], out move);
                }
                if (parts.Length < 5 || !long.TryParse(parts[1], out id))
                    continue;

                if (parts[0] == "S" && parts.Length == 6)
                {
                    double price;
                    if (!Number(parts[2], out price) || !(price > 0))
                        continue;
                    Stock added = Add(id, price);
                    Fill(added.Helped, Split(parts[3]));
                    Fill(added.Harmed, Split(parts[4]));
                    List<double> history = Split(parts[5]);
                    if (history.Count > historyMoves)
                        history.RemoveRange(0, history.Count - historyMoves);
                    if (history.Count > 0)
                    {
                        added.History.Clear();
                        added.History.AddRange(history);
                    }
                    continue;
                }

                Stock stock = Find(id);
                long player, paid;
                int shares, when;
                double change;
                if (stock == null)
                    continue;
                if (parts[0] == "E" && int.TryParse(parts[2], out when) && Number(parts[3], out change))
                    stock.Events.Add(new Event { Move = when, Change = change, Text = parts[4] });
                else if (parts[0] == "H" && long.TryParse(parts[2], out player) && int.TryParse(parts[3], out shares)
                    && long.TryParse(parts[4], out paid) && shares > 0)
                    stock.Holdings[player] = new Holding { Shares = shares, Paid = paid };
            }
        }

        // The newest values belong at the end, also when MinutesPerMove was changed.
        static void Fill(double[] parts, List<double> saved)
        {
            for (int i = 1; i <= parts.Length && i <= saved.Count; i++)
                parts[parts.Length - i] = saved[saved.Count - i];
        }

        internal static string Join(IEnumerable<double> values)
        {
            var text = new StringBuilder();
            foreach (double value in values)
                text.Append(text.Length == 0 ? "" : ",").Append(Text(value));
            return text.ToString();
        }

        internal static List<double> Split(string text)
        {
            var values = new List<double>();
            foreach (string part in text.Split(','))
            {
                double value;
                if (Number(part, out value))
                    values.Add(value);
            }
            return values;
        }

        internal static string Text(double value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        internal static bool Number(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
