using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HardEconomy
{
    // What one player sees of the stock market. The server makes it and sends it as text.
    class StockBoard
    {
        const char Separator = '\u0001';

        public class Row
        {
            public long Faction;
            public string Name = "", Rival = ""; // no rival is empty
            public double Quote;
            public int Mine, Room; // shares the player has, and how many more they may own
            public long Paid;
            public bool Hostile;
            public List<double> History = new List<double>();
            public readonly List<StockMarket.Event> Events = new List<StockMarket.Event>();

            // In percent, over the time the history covers.
            public double Change
            {
                get { return History.Count == 0 || History[0] <= 0 ? 0 : 100 * (Quote / History[0] - 1); }
            }
        }

        // The latest one, null until the first arrives.
        public static StockBoard Current;

        public DateTime Received; // when it arrived on this computer
        public bool Enabled;
        public float FeePercent;
        public readonly List<Row> Rows = new List<Row>();

        public long Worth
        {
            get
            {
                long sum = 0;
                foreach (Row row in Rows)
                    sum += StockMarket.WorthOf(row.Quote, row.Mine);
                return sum;
            }
        }

        public string Write()
        {
            var text = new StringBuilder(Enabled ? "on" : "off").Append(Separator).Append(StockMarket.Text(FeePercent));
            foreach (Row row in Rows)
            {
                Add(text.Append("\nR").Append(row.Faction.ToString(CultureInfo.InvariantCulture)), Clean(row.Name), Clean(row.Rival),
                    StockMarket.Text(row.Quote), row.Mine.ToString(CultureInfo.InvariantCulture), row.Room.ToString(CultureInfo.InvariantCulture),
                    row.Paid.ToString(CultureInfo.InvariantCulture), row.Hostile ? "1" : "0", StockMarket.Join(row.History));
                foreach (StockMarket.Event entry in row.Events)
                    Add(text.Append("\nE").Append(StockMarket.Text(entry.Change)), entry.Text);
            }
            return text.ToString();
        }

        static void Add(StringBuilder text, params string[] parts)
        {
            foreach (string part in parts)
                text.Append(Separator).Append(part);
        }

        static string Clean(string name)
        {
            return name.Replace('\n', ' ').Replace(Separator, ' ');
        }

        // Returns null when it is not a stock board.
        public static StockBoard Read(string text)
        {
            string[] lines = text.Split('\n');
            string[] first = lines[0].Split(Separator);
            double fee;
            if (first.Length != 2 || !StockMarket.Number(first[1], out fee))
                return null;

            var board = new StockBoard { Enabled = first[0] == "on", FeePercent = (float)fee };
            Row row = null;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i] == "")
                    return null;
                string[] parts = lines[i].Substring(1).Split(Separator);
                double number;
                if (lines[i][0] == 'E' && row != null && parts.Length == 2 && StockMarket.Number(parts[0], out number))
                {
                    row.Events.Add(new StockMarket.Event { Change = number, Text = parts[1] });
                    continue;
                }

                row = new Row();
                if (parts.Length != 9 || !long.TryParse(parts[0], out row.Faction) || !StockMarket.Number(parts[3], out row.Quote)
                    || !int.TryParse(parts[4], out row.Mine) || !int.TryParse(parts[5], out row.Room) || !long.TryParse(parts[6], out row.Paid))
                    return null;
                row.Name = parts[1];
                row.Rival = parts[2];
                row.Hostile = parts[7] == "1";
                row.History = StockMarket.Split(parts[8]);
                board.Rows.Add(row);
            }
            return board;
        }
    }
}
