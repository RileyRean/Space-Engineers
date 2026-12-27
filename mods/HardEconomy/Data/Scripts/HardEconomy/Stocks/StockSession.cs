using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Utils;

namespace HardEconomy
{
    // Connects the stock market to the game: factions, money, saving, and the LCD app StockApp.
    // Everything is decided on the server. A player's game asks for a StockBoard only while the player looks at one.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class StockSession : MySessionComponentBase
    {
        const string ChatCommand = "/stocks";
        const string ChatName = "Stocks";
        const string FileName = "HardEconomyStocks.ini";
        const string Section = "Stocks";
        const string SaveId = "HardEconomy.Stocks";    // stored inside the save itself
        const string NewsId = "HardEconomy.StockNews"; // messages for players who are not online
        const ushort Channel = 41883;                  // must differ from every other mod
        const int HostileReputation = -500;            // these factions do not sell to the player
        const int TicksPerSecond = 60;
        const int SecondsPerSave = 10;
        const int SecondsPerFactionCheck = 10;
        const int SecondsBeforeDelisting = 60;         // the world must be complete before a faction counts as gone
        const double SecondsFresh = 10;
        const double SecondsPerRequest = 5;            // before asking again when no answer came
        const double SecondsPerAnswer = 2;             // the server ignores a player who asks more often
        const double SecondsWatched = 3;               // after the last time a screen was drawn

        // For the faction missions: gives the rival of a faction, 0 for none. Without missions nobody has a rival.
        public static Func<long, long> RivalOf = faction => 0;

        static StockSession running;
        static DateTime wantedAt;

        readonly StockMarket.Settings settings = new StockMarket.Settings();
        readonly Dictionary<long, string> news = new Dictionary<long, string>();
        readonly Dictionary<ulong, DateTime> answered = new Dictionary<ulong, DateTime>();
        readonly StringBuilder received = new StringBuilder();
        StockMarket market;         // server only
        StationMarket stationMarket; // the one that reports trades
        bool enabled = true;
        bool isServer, hooked, greeted;
        int ticks, seconds;
        DateTime askedAt;

        // For the faction missions, on the server: a player finished work for one faction, against another, or both.
        // 0 means none. With only one, its rival moves the other way.
        public static void Worked(long helped, long harmed)
        {
            if (running != null && running.market != null)
                running.market.Worked(helped, harmed);
        }

        // Screens call this while they are visible.
        public static void Want()
        {
            wantedAt = DateTime.UtcNow;
        }

        // For the LCD app.
        public static void Send(string command)
        {
            if (running != null)
                running.SendCommand(command);
        }

        public override void LoadData()
        {
            isServer = MyAPIGateway.Session.IsServer;
            if (isServer)
                LoadConfig();
        }

        public override void BeforeStart()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            hooked = true;
            running = this;
            if (!isServer)
                return;

            market = new StockMarket(settings, new Random(), Notify, faction => RivalOf(faction));
            string saved;
            if (MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) && saved != null)
                market.Load(saved);
            if (MyAPIGateway.Utilities.GetVariable<string>(NewsId, out saved) && saved != null)
                LoadNews(saved);
        }

        protected override void UnloadData()
        {
            running = null;
            RivalOf = faction => 0;
            StockBoard.Current = null;
            StockApp.Forget();
            wantedAt = DateTime.MinValue;
            if (stationMarket != null)
                stationMarket.Traded -= OnTraded;
            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
        }

        public override void SaveData()
        {
            SaveState();
        }

        void SaveState()
        {
            if (market == null)
                return;
            MyAPIGateway.Utilities.SetVariable<string>(SaveId, market.Save());
            var text = new StringBuilder();
            foreach (var pair in news)
                text.Append(pair.Key).Append(';').Append(pair.Value).Append('\n');
            MyAPIGateway.Utilities.SetVariable<string>(NewsId, text.ToString());
        }

        void LoadNews(string saved)
        {
            foreach (string line in saved.Split('\n'))
            {
                int end = line.IndexOf(';');
                long player;
                if (end > 0 && long.TryParse(line.Substring(0, end), out player))
                    news[player] = line.Substring(end + 1);
            }
        }

        public override void UpdateAfterSimulation()
        {
            if (++ticks % 15 == 0)
                AskIfNeeded();
            if (ticks < TicksPerSecond)
                return;
            ticks = 0;

            if (!greeted && MyAPIGateway.Session.Player != null)
            {
                greeted = true;
                SendCommand("hello");
            }
            if (market == null)
                return;

            if (stationMarket == null && HardEconomySession.Market != null)
            {
                stationMarket = HardEconomySession.Market;
                stationMarket.Traded += OnTraded;
            }
            if (seconds % SecondsPerFactionCheck == 0)
                CheckFactions();
            seconds++;
            if (enabled && OnlinePlayers().Count > 0) // prices stand still while nobody is playing
                market.Tick();
            if (seconds % SecondsPerSave == 0)
                SaveState();
        }

        void OnTraded(long faction, long credits)
        {
            if (enabled)
                market.Traded(faction, credits);
        }

        // Every computer-run faction with a station is on the market.
        void CheckFactions()
        {
            var factions = MyAPIGateway.Session.Factions.Factions;
            foreach (IMyFaction faction in factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    market.List(faction.FactionId, faction.Name);
                    break; // one is enough
                }
            }
            if (seconds < SecondsBeforeDelisting || factions.Count == 0)
                return;

            var gone = new List<long>();
            foreach (StockMarket.Stock stock in market.Stocks)
            {
                if (!factions.ContainsKey(stock.Faction))
                    gone.Add(stock.Faction);
            }
            foreach (long faction in gone)
                market.Delist(faction, Pay);
            if (gone.Count > 0)
                SaveState();
        }

        static void Pay(long player, long amount)
        {
            MyAPIGateway.Players.RequestChangeBalance(player, amount);
        }

        // ---------------------------------------------------------------- commands, on the server

        // Sends the answer. command comes from the LCD app or from chat.
        void Execute(string command, IMyPlayer player)
        {
            string[] words = command.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string first = words.Length == 0 ? "" : words[0];
            long faction, seen;
            int shares;
            switch (first)
            {
                case "board":
                    DateTime last;
                    if (answered.TryGetValue(player.SteamUserId, out last) && (DateTime.UtcNow - last).TotalSeconds < SecondsPerAnswer)
                        return;
                    answered[player.SteamUserId] = DateTime.UtcNow;
                    SendBoard(player);
                    return;
                case "hello":
                    string missed;
                    if (news.TryGetValue(player.IdentityId, out missed))
                    {
                        news.Remove(player.IdentityId);
                        Reply(player, "C" + missed);
                    }
                    return;
                case "buy": // the faction, how many shares, and the total the player saw
                case "sell":
                    if (enabled && words.Length == 4 && long.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out faction)
                        && int.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out shares)
                        && long.TryParse(words[3], NumberStyles.None, CultureInfo.InvariantCulture, out seen))
                    {
                        Reply(player, "C" + (first == "buy" ? Buy(player, faction, shares, seen) : Sell(player, faction, shares, seen)));
                        SendBoard(player);
                    }
                    return;
            }

            bool admin = player.PromoteLevel >= MyPromoteLevel.Admin;
            if (admin && enabled && (first == "move" || first == "help" || first == "harm"))
            {
                Reply(player, "C" + Test(first, words.Length < 2 ? "" : words[1]));
                SendBoard(player);
            }
            else
                Reply(player, "W" + Overview(player, admin));
        }

        string Buy(IMyPlayer player, long faction, int shares, long seen)
        {
            if (IsHostile(player, faction))
                return "This faction is hostile to you and won't sell you shares.";
            long balance, cost;
            if (!player.TryGetBalanceInfo(out balance))
                return "Your bank account can't be reached. Please try again.";
            string problem = market.Buy(faction, player.IdentityId, shares, seen, balance, out cost);
            if (problem != null)
                return problem;
            Pay(player.IdentityId, -cost);
            SaveState();
            return "Bought " + StockMarket.Number(shares) + " shares of " + market.Find(faction).Name + " for " + StockMarket.Money(cost) + ".";
        }

        string Sell(IMyPlayer player, long faction, int shares, long seen)
        {
            long payout;
            string problem = market.Sell(faction, player.IdentityId, shares, seen, out payout);
            if (problem != null)
                return problem;
            Pay(player.IdentityId, payout);
            SaveState();
            return "Sold " + StockMarket.Number(shares) + " shares of " + market.Find(faction).Name + " for " + StockMarket.Money(payout) + ".";
        }

        static bool IsHostile(IMyPlayer player, long faction)
        {
            return MyAPIGateway.Session.Factions.GetReputationBetweenPlayerAndFaction(player.IdentityId, faction) < HostileReputation;
        }

        List<StockMarket.Stock> SortedStocks()
        {
            var stocks = new List<StockMarket.Stock>(market.Stocks);
            stocks.Sort((a, b) => a.Name != b.Name ? string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) : a.Faction.CompareTo(b.Faction));
            return stocks;
        }

        // For admins who test the mod. number is the one in the /stocks list.
        string Test(string command, string number)
        {
            int count;
            bool valid = int.TryParse(number, out count);
            if (command == "move")
            {
                count = valid ? Math.Max(1, Math.Min(1000, count)) : 1;
                for (int i = 0; i < count; i++)
                    market.Move();
                SaveState();
                return "Prices moved " + count + " times, like " + count * settings.MinutesPerMove / 60.0 + " hours of play.";
            }

            List<StockMarket.Stock> stocks = SortedStocks();
            if (!valid || count < 1 || count > stocks.Count)
                return "Add a number from the " + ChatCommand + " list, for example " + ChatCommand + " " + command + " 1.";
            StockMarket.Stock stock = stocks[count - 1];
            double before = stock.Quote;
            if (command == "help")
                market.Worked(stock.Faction, 0);
            else
                market.Worked(0, stock.Faction);
            return stock.Name + ": " + Price(before) + " to " + Price(stock.Quote) + ".";
        }

        string Overview(IMyPlayer player, bool admin)
        {
            var text = new StringBuilder();
            if (!enabled)
                text.Append("The stock market is switched off in this world.\n");
            List<StockMarket.Stock> stocks = SortedStocks();
            for (int i = 0; i < stocks.Count; i++)
            {
                text.Append(i + 1).Append(". ").Append(stocks[i].Name).Append(": ").Append(Price(stocks[i].Quote)).Append(" SC");
                int mine = StockMarket.SharesOf(stocks[i], player.IdentityId);
                if (mine > 0)
                    text.Append(", you own ").Append(StockMarket.Number(mine)).Append(" worth ").Append(StockMarket.Money(StockMarket.WorthOf(stocks[i].Quote, mine)));
                text.Append('\n');
            }
            text.Append("\nBuy and sell on an LCD screen: set its Content to Apps and pick Faction stocks.");
            if (admin)
                text.Append("\nAdmin, for testing: ").Append(ChatCommand).Append(" move 10 lets time pass, ").Append(ChatCommand).Append(" help 1 and ")
                    .Append(ChatCommand).Append(" harm 1 act like a mission.");
            return text.ToString();
        }

        internal static string Price(double quote)
        {
            return quote.ToString("#,0.00", CultureInfo.InvariantCulture);
        }

        // Kept for later when the player is not online.
        void Notify(long identity, string text)
        {
            IMyPlayer player = OnlinePlayers().Find(p => p.IdentityId == identity);
            string earlier;
            if (player != null)
                Reply(player, "C" + text);
            else
                news[identity] = news.TryGetValue(identity, out earlier) ? earlier + " " + text : text;
        }

        static List<IMyPlayer> OnlinePlayers()
        {
            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players, p => !p.IsBot);
            return players;
        }

        // ---------------------------------------------------------------- the board

        StockBoard BoardFor(IMyPlayer player)
        {
            var board = new StockBoard { Enabled = enabled, FeePercent = settings.FeePercent };
            foreach (StockMarket.Stock stock in SortedStocks())
            {
                StockMarket.Stock rival = market.Find(RivalOf(stock.Faction));
                StockMarket.Holding holding;
                stock.Holdings.TryGetValue(player.IdentityId, out holding);
                var row = new StockBoard.Row
                {
                    Faction = stock.Faction,
                    Name = stock.Name,
                    Rival = rival == null ? "" : rival.Name,
                    Quote = stock.Quote,
                    Mine = holding == null ? 0 : holding.Shares,
                    Paid = holding == null ? 0 : holding.Paid,
                    Room = market.RoomFor(stock, player.IdentityId),
                    Hostile = IsHostile(player, stock.Faction)
                };
                foreach (double price in stock.History)
                    row.History.Add(Math.Round(price, 2));
                row.Events.AddRange(stock.Events);
                board.Rows.Add(row);
            }
            return board;
        }

        void SendBoard(IMyPlayer player)
        {
            List<string> pieces = PriceBoard.Split(BoardFor(player).Write());
            for (int i = 0; i < pieces.Count; i++)
                Reply(player, (i == 0 ? "<" : "-") + (i == pieces.Count - 1 ? ">" : "-") + pieces[i]);
        }

        void AskIfNeeded()
        {
            DateTime now = DateTime.UtcNow;
            if ((now - wantedAt).TotalSeconds >= SecondsWatched || (now - askedAt).TotalSeconds < SecondsPerRequest
                || (StockBoard.Current != null && (now - StockBoard.Current.Received).TotalSeconds < SecondsFresh))
                return;
            askedAt = now;
            SendCommand("board");
        }

        // ---------------------------------------------------------------- messages between server and players

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string command = text.Substring(ChatCommand.Length).Trim();
            // Shares are only traded on LCD screens.
            bool fromApp = command.StartsWith("buy", StringComparison.OrdinalIgnoreCase) || command.StartsWith("sell", StringComparison.OrdinalIgnoreCase);
            SendCommand(command == "" || fromApp ? "list" : command);
        }

        void SendCommand(string text)
        {
            if (!isServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(text));
            else if (market != null && MyAPIGateway.Session.Player != null)
                Execute(text, MyAPIGateway.Session.Player);
        }

        void OnNetworkMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            string text = Encoding.UTF8.GetString(data);
            if (!isServer)
            {
                if (fromServer)
                    Show(text);
                return;
            }
            IMyPlayer player = OnlinePlayers().Find(p => p.SteamUserId == sender);
            if (player != null)
                Execute(text, player);
        }

        void Reply(IMyPlayer player, string message)
        {
            IMyPlayer local = MyAPIGateway.Session.Player;
            if (local != null && local.IdentityId == player.IdentityId)
                Show(message);
            else
                MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes(message), player.SteamUserId);
        }

        // C is for chat and W for a window. Boards come in pieces: < is the first, and > in the second place the last.
        void Show(string message)
        {
            if (message.Length < 2)
                return;
            if (message[0] == 'C')
                MyAPIGateway.Utilities.ShowMessage(ChatName, message.Substring(1));
            else if (message[0] == 'W')
                MyAPIGateway.Utilities.ShowMissionScreen("Faction stocks", "", "Prices per share", message.Substring(1), null, "Close");
            else
            {
                if (message[0] == '<')
                    received.Clear();
                received.Append(message, 2, message.Length - 2);
                if (message[1] != '>')
                    return;
                StockBoard board = StockBoard.Read(received.ToString());
                received.Clear();
                if (board == null)
                    return;
                board.Received = DateTime.UtcNow;
                StockBoard.Current = board;
                StockApp.Redraw();
            }
        }

        // ---------------------------------------------------------------- settings

        void LoadConfig()
        {
            // While a brand new world is being created, world storage can point into the game's own folder.
            string savePath = MyAPIGateway.Session.CurrentPath;
            string gamePath = MyAPIGateway.Utilities.GamePaths.ContentPath;
            if (savePath == null || gamePath == null || savePath.StartsWith(gamePath))
                return;

            var ini = new MyIni();
            StockMarket.Settings s = settings;
            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(StockSession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(StockSession)))
                    text = file.ReadToEnd();

                MyIniParseResult result;
                if (!ini.TryParse(text, out result))
                {
                    // Leave the file alone so the typo can be fixed.
                    MyDefinitionErrors.Add((MyModContext)ModContext, "Could not read " + FileName + ", using the defaults. " + result,
                        TErrorSeverity.Warning, true);
                    return;
                }

                enabled = ini.Get(Section, "Enabled").ToBoolean(enabled);
                s.StartPrice = Read(ini, "StartPrice", s.StartPrice, 1, 100000);
                s.BankruptBelow = Read(ini, "BankruptBelow", s.BankruptBelow, 0.01f, s.StartPrice * 0.9f);
                s.MinutesPerMove = (int)Read(ini, "MinutesPerMove", s.MinutesPerMove, 1, 360);
                s.RandomPercent = Read(ini, "RandomPercent", s.RandomPercent, 0, 10);
                s.NewsPerDay = Read(ini, "NewsPerDay", s.NewsPerDay, 0, 100);
                s.SharesPerPlayer = (int)Read(ini, "SharesPerPlayer", s.SharesPerPlayer, 1, 10000000);
                s.SharesPerFaction = (int)Read(ini, "SharesPerFaction", s.SharesPerFaction, 1, 100000000);
                s.FeePercent = Read(ini, "FeePercent", s.FeePercent, 0, 50);
                s.MostHelp = Read(ini, "MostHelp", s.MostHelp, 0, 100000);
                s.MostHarm = Read(ini, "MostHarm", s.MostHarm, 0, 100000);
                s.RivalShare = Read(ini, "RivalShare", s.RivalShare, 0, 1);
                s.TradePerPoint = Read(ini, "TradePerPoint", s.TradePerPoint, 0, 1000000000);
                s.MissionHelp = Read(ini, "MissionHelp", s.MissionHelp, 0, 100000);
                s.HarmJob = Read(ini, "HarmJob", s.HarmJob, 0, 100000);
            }

            ini.Clear();
            ini.Set(Section, "Enabled", enabled);
            ini.SetComment(Section, "Enabled", "The stock market on or off. Players keep their shares. Reload the world after changing anything here.");
            Write(ini, "StartPrice", s.StartPrice, "What a share of a new faction costs, in credits.");
            Write(ini, "BankruptBelow", s.BankruptBelow, "Below this price the faction is bankrupt: its shares are worthless and new ones start at StartPrice.");
            Write(ini, "MinutesPerMove", s.MinutesPerMove, "Prices make a random move this often, in minutes of play.");
            Write(ini, "RandomPercent", s.RandomPercent, "How big those moves usually are, in percent.");
            Write(ini, "NewsPerDay", s.NewsPerDay, "How often a faction is in the news in 24 hours of play. News moves its price by 5 to 12 percent.");
            Write(ini, "SharesPerPlayer", s.SharesPerPlayer, "The most shares of one faction a player can own.");
            Write(ini, "SharesPerFaction", s.SharesPerFaction, "The most shares of one faction all players can own together.");
            Write(ini, "FeePercent", s.FeePercent, "The fee for buying, and again for selling, in percent.");
            Write(ini, "MostHelp", s.MostHelp, "Players can raise a faction's price by this many credits at most in 6 hours of play.");
            Write(ini, "MostHarm", s.MostHarm, "Players can lower a faction's price by this many credits at most in 6 hours of play.");
            Write(ini, "RivalShare", s.RivalShare, "When a faction gains or loses, its rival moves this much of it the other way. 0.5 = half.");
            Write(ini, "TradePerPoint", s.TradePerPoint,
                "Buying from or selling to its stations for this many credits raises a faction's price by 1 credit. 0 = trade changes nothing.\n"
                + "This needs LimitedDemand and LimitedStock in HardEconomy.ini.");
            Write(ini, "MissionHelp", s.MissionHelp, "A finished faction mission raises the price by this many credits.");
            Write(ini, "HarmJob", s.HarmJob, "A finished job against a faction lowers its price by this many credits.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(StockSession)))
                file.Write(ini.ToString());
        }

        static float Read(MyIni ini, string name, float normal, float min, float max)
        {
            return Math.Max(min, Math.Min(max, ini.Get(Section, name).ToSingle(normal)));
        }

        static void Write(MyIni ini, string name, float value, string comment)
        {
            ini.Set(Section, name, value);
            ini.SetComment(Section, name, comment);
        }
    }
}
