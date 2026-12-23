using System;
using System.Collections.Generic;
using System.Globalization;

namespace HardEconomy
{
    // What the LCD app shows. The server sends it to everyone, because only the server knows the auction.
    public class AuctionBoard
    {
        // The newest one this game has received. Null until the server has sent the first.
        public static AuctionBoard Current;

        public bool Enabled, Live, LargeGrid;
        public string Title = "", LeaderName = "", StationName = "", LastSale = "";
        public int Blocks, PartsPercent, Duration, SecondsLeft, SecondsToNext;
        public long HighBid, NextBid, Leader;
        public double X, Y, Z; // the station
        public readonly HashSet<long> Winners = new HashSet<long>(); // players with a ship to collect

        // Between two messages from the server, each client counts down by itself.
        public void Tick()
        {
            if (Live)
                SecondsLeft = Math.Max(0, SecondsLeft - 1);
            SecondsToNext = Math.Max(0, SecondsToNext - 1);
        }

        // Equal for two boards that differ only in their clocks.
        public string WithoutClocks(char separator)
        {
            return string.Join(separator.ToString(), Flag(Enabled), Flag(Live), Flag(LargeGrid), Title, LeaderName, StationName, LastSale,
                Text(Blocks), Text(PartsPercent), Text(Duration), Text(HighBid), Text(NextBid), Text(Leader),
                Text(X), Text(Y), Text(Z), string.Join(",", Winners));
        }

        public string Write(char separator)
        {
            return WithoutClocks(separator) + separator + Text(SecondsLeft) + separator + Text(SecondsToNext);
        }

        // Returns null when the text is not a board.
        public static AuctionBoard Read(string text, char separator)
        {
            string[] parts = text.Split(separator);
            if (parts.Length != 19)
                return null;

            var board = new AuctionBoard
            {
                Enabled = parts[0] == "1",
                Live = parts[1] == "1",
                LargeGrid = parts[2] == "1",
                Title = parts[3],
                LeaderName = parts[4],
                StationName = parts[5],
                LastSale = parts[6],
                Blocks = (int)Number(parts[7]),
                PartsPercent = (int)Number(parts[8]),
                Duration = (int)Number(parts[9]),
                HighBid = Number(parts[10]),
                NextBid = Number(parts[11]),
                Leader = Number(parts[12]),
                X = Number(parts[13]),
                Y = Number(parts[14]),
                Z = Number(parts[15]),
                SecondsLeft = (int)Number(parts[17]),
                SecondsToNext = (int)Number(parts[18])
            };
            foreach (string winner in parts[16].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                board.Winners.Add(Number(winner));
            return board;
        }

        static string Flag(bool value)
        {
            return value ? "1" : "0";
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
