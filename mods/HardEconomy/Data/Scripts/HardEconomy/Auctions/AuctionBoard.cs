using System;
using System.Collections.Generic;
using System.Globalization;

namespace HardEconomy
{
    // What the LCD app shows. The server sends it to everyone, because only the server knows the auctions.
    public class AuctionBoard
    {
        const char LotSeparator = '\u0002';
        const int Parts = 6, LotParts = 15;

        // The newest one this game has received. Null until the server has sent the first.
        public static AuctionBoard Current;

        public class Lot
        {
            public int Id;
            public string Title = "", Details = "", Kind = "", LeaderName = "", StationName = "";
            public AuctionWrecks.Extra Extra;
            public int Duration, SecondsLeft;
            public long HighBid, NextBid, Leader;
            public double X, Y, Z; // the station
        }

        public bool Enabled;
        public string LastSale = "";
        public int SecondsToNext, ShipsPerPlayer;
        public readonly List<Lot> Lots = new List<Lot>();
        public readonly List<long> Winners = new List<long>(); // players with a ship to pick up, once for each ship

        public Lot Find(int id)
        {
            foreach (Lot lot in Lots)
            {
                if (lot.Id == id)
                    return lot;
            }
            return null;
        }

        // Highest bids and ships to pick up.
        public int ShipsOf(long player)
        {
            int count = 0;
            foreach (long winner in Winners)
            {
                if (winner == player)
                    count++;
            }
            foreach (Lot lot in Lots)
            {
                if (lot.Leader == player)
                    count++;
            }
            return count;
        }

        // Between two messages from the server, each client counts down by itself.
        public void Tick()
        {
            foreach (Lot lot in Lots)
                lot.SecondsLeft = Math.Max(0, lot.SecondsLeft - 1);
            SecondsToNext = Math.Max(0, SecondsToNext - 1);
        }

        // Without the clocks, two boards are equal when nothing happened between them.
        public string Write(char separator, bool clocks = true)
        {
            string between = separator.ToString();
            var blocks = new List<string>
            {
                string.Join(between, Enabled ? "1" : "0", LastSale, Text(ShipsPerPlayer), string.Join(",", Winners),
                    Text(clocks ? SecondsToNext : 0), Text(Lots.Count))
            };
            foreach (Lot lot in Lots)
            {
                blocks.Add(string.Join(between, Text(lot.Id), lot.Title, lot.Details, lot.Kind, Text((int)lot.Extra), lot.LeaderName,
                    lot.StationName, Text(lot.Duration), Text(lot.HighBid), Text(lot.NextBid), Text(lot.Leader),
                    Text(lot.X), Text(lot.Y), Text(lot.Z), Text(clocks ? lot.SecondsLeft : 0)));
            }
            return string.Join(LotSeparator.ToString(), blocks);
        }

        // Returns null when the text is not a board.
        public static AuctionBoard Read(string text, char separator)
        {
            string[] blocks = text.Split(LotSeparator);
            string[] parts = blocks[0].Split(separator);
            if (parts.Length != Parts || Number(parts[5]) != blocks.Length - 1)
                return null;

            var board = new AuctionBoard
            {
                Enabled = parts[0] == "1",
                LastSale = parts[1],
                ShipsPerPlayer = (int)Number(parts[2]),
                SecondsToNext = (int)Number(parts[4])
            };
            foreach (string winner in parts[3].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                board.Winners.Add(Number(winner));

            for (int i = 1; i < blocks.Length; i++)
            {
                parts = blocks[i].Split(separator);
                if (parts.Length != LotParts)
                    return null;
                board.Lots.Add(new Lot
                {
                    Id = (int)Number(parts[0]),
                    Title = parts[1],
                    Details = parts[2],
                    Kind = parts[3],
                    Extra = (AuctionWrecks.Extra)Number(parts[4]),
                    LeaderName = parts[5],
                    StationName = parts[6],
                    Duration = (int)Number(parts[7]),
                    HighBid = Number(parts[8]),
                    NextBid = Number(parts[9]),
                    Leader = Number(parts[10]),
                    X = Number(parts[11]),
                    Y = Number(parts[12]),
                    Z = Number(parts[13]),
                    SecondsLeft = (int)Number(parts[14])
                });
            }
            return board;
        }

        static string Text(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        static string Text(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        static long Number(string text)
        {
            long value;
            long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            return value;
        }
    }
}
