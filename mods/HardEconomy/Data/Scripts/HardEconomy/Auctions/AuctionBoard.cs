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

        public bool Enabled, Live;
        public string Title = "", Details = "", Kind = "", LeaderName = "", StationName = "", LastSale = "";
        public int Duration, SecondsLeft, SecondsToNext;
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
            return string.Join(separator.ToString(), Flag(Enabled), Flag(Live), Title, Details, Kind, LeaderName, StationName, LastSale,
                Text(Duration), Text(HighBid), Text(NextBid), Text(Leader),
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
            if (parts.Length != 18)
                return null;

            var board = new AuctionBoard
            {
                Enabled = parts[0] == "1",
                Live = parts[1] == "1",
                Title = parts[2],
                Details = parts[3],
                Kind = parts[4],
                LeaderName = parts[5],
                StationName = parts[6],
                LastSale = parts[7],
                Duration = (int)Number(parts[8]),
                HighBid = Number(parts[9]),
                NextBid = Number(parts[10]),
                Leader = Number(parts[11]),
                X = Number(parts[12]),
                Y = Number(parts[13]),
                Z = Number(parts[14]),
                SecondsLeft = (int)Number(parts[16]),
                SecondsToNext = (int)Number(parts[17])
            };
            foreach (string winner in parts[15].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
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
