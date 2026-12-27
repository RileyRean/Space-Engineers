using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // Runs demand and missions on the server: checks one station at a time, lets demand recover
    // slowly, and keeps the record in the world save.
    class Economy
    {
        const string SaveId = "HardEconomy.Demand"; // shared space in the save, must be unique

        const int TicksPerSecond = 60;
        const int StationListTicks = 10 * TicksPerSecond;
        const int SaveTicks = 60 * TicksPerSecond;
        const int RecoveryTicks = 10 * 60 * TicksPerSecond; // ten minutes, like the game's own restock
        const string TimePrefix = "T;";
        const string PayPrefix = "P;"; // the pay settings the current missions were made with

        readonly StationMarket market;
        readonly MissionBoard missions;
        readonly List<StationMarket.Station> queue = new List<StationMarket.Station>();

        const int TotalTradeSeconds = 60;

        int ticks, next, rounds;
        int recoveryTicks;
        readonly string missionPay;

        public Economy(MarketSettings settings, ItemValues values, CraftCosts costs, Dictionary<string, StationMarket.TypePrices> normalPrices, float buy, float sell, string missionPay)
        {
            this.missionPay = missionPay;
            string savedPay = "1";

            market = new StationMarket(settings, values, costs, normalPrices, buy, sell);
            missions = new MissionBoard(settings, market);

            string saved;
            if (MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) && saved != null)
            {
                foreach (string line in saved.Split('\n'))
                {
                    if (line.StartsWith(TimePrefix))
                        int.TryParse(line.Substring(TimePrefix.Length), out recoveryTicks);
                    else if (line.StartsWith(PayPrefix))
                        savedPay = line.Substring(PayPrefix.Length);
                }
                market.Load(saved);
            }
            if (savedPay != this.missionPay)
                missions.ClearOldMissions();
        }

        public void Update()
        {
            if (ticks % StationListTicks == 0)
            {
                market.RefreshStations();
                queue.Clear();
                queue.AddRange(market.Stations);
            }
            // Not only in SaveData, in case the game collects the shared space before it calls that.
            if (ticks % SaveTicks == 0)
                Save();
            ticks++;

            // Every station gets its turn once per second.
            int end = queue.Count * (ticks % TicksPerSecond + 1) / TicksPerSecond;
            if (ticks % TicksPerSecond == 0)
                next = 0;
            for (; next < end; next++)
            {
                market.Check(queue[next]);
                missions.Check(queue[next]);
            }

            // Only after a full round, because every station must have been looked at once.
            if (ticks % TicksPerSecond == TicksPerSecond - 1 && rounds++ % TotalTradeSeconds == 0)
                market.UpdateTotalTrade();

            if (market.SaveNow)
            {
                market.SaveNow = false;
                Save();
            }

            if (++recoveryTicks >= RecoveryTicks)
            {
                double hours = recoveryTicks / (TicksPerSecond * 3600.0);
                recoveryTicks = 0;
                market.Recover(hours);
                missions.Recover(hours);
            }
        }

        public StationMarket Market { get { return market; } }

        public void Save()
        {
            var text = new StringBuilder();
            text.Append(TimePrefix).Append(recoveryTicks).Append('\n');
            text.Append(PayPrefix).Append(missionPay).Append('\n');
            market.Save(text);
            MyAPIGateway.Utilities.SetVariable<string>(SaveId, text.ToString());
        }

        public void Close()
        {
            market.Close();
        }

        public string DescribeNearest(Vector3D position, bool stock)
        {
            StationMarket.Station station = market.Nearest(position);
            return station == null ? "There are no NPC stations in this world."
                : stock ? market.DescribeStock(station) : market.Describe(station);
        }

        public string Report()
        {
            return market.Report() + "\n" + missions.Report();
        }
    }
}
