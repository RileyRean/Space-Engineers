using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;

namespace HardEconomy
{
    // Each station has a few mission slots. Accepting a mission empties a slot for a while,
    // and a delivery also takes its items out of the station's demand.
    class MissionBoard
    {
        readonly MarketSettings settings;
        readonly StationMarket market;
        readonly List<IMyContract> offered = new List<IMyContract>();
        readonly Random random = new Random();

        // Stations whose missions were made with other pay settings.
        readonly HashSet<long> outdated = new HashSet<long>();

        // For /hardeconomy report.
        int removedOldPay, accepted, deliveries, removed, removedNoDemand, failed;

        public MissionBoard(MarketSettings settings, StationMarket market)
        {
            this.settings = settings;
            this.market = market;
        }

        // The pay of a mission is fixed when the game creates it, so old ones are cleared once.
        // The game fills the boards again within ten minutes. Accepted missions stay as they are.
        public void ClearOldMissions()
        {
            foreach (var pair in MyAPIGateway.Session.Factions.Factions)
            {
                foreach (IMyFactionStation station in pair.Value.Stations)
                    outdated.Add(station.Id);
            }
        }

        bool SharesDemand { get { return settings.DeliveriesUseDemand && settings.LimitedDemand; } }

        public void Check(StationMarket.Station station)
        {
            offered.Clear();
            foreach (IMyContract contract in MyAPIGateway.ContractSystem.GetAvailableContractsForFactionStation(station.Game.Id))
            {
                if (IsOurs(contract))
                    offered.Add(contract);
            }

            CountAccepted(station);

            if (outdated.Remove(station.Game.Id))
            {
                for (int i = offered.Count - 1; i >= 0; i--)
                {
                    if (Remove(i))
                        removedOldPay++;
                }
            }

            if (SharesDemand)
            {
                for (int i = offered.Count - 1; i >= 0; i--)
                {
                    MyDefinitionId item;
                    int amount;
                    if (IsDelivery(offered[i], out item, out amount) && !market.Wants(station, item, amount) && Remove(i))
                        removedNoDemand++;
                }
            }

            if (settings.LimitMissions)
            {
                int free = settings.SlotsFor(station.FactionType, station.DeepSpace) - (int)Math.Ceiling(station.UsedSlots - 0.001);
                // Picked at random, so every type of mission has the same chance to stay.
                for (int tries = offered.Count; tries > 0 && offered.Count > Math.Max(0, free); tries--)
                {
                    if (Remove(random.Next(offered.Count)))
                        removed++;
                }
            }

            station.Offered = new Dictionary<long, IMyContract>();
            foreach (IMyContract contract in offered)
                station.Offered[contract.Id] = contract;
        }

        // A mission that was on offer last time and is active now was accepted by someone.
        void CountAccepted(StationMarket.Station station)
        {
            if (station.Offered == null)
                return;

            foreach (IMyContract contract in offered)
                station.Offered.Remove(contract.Id);

            foreach (IMyContract contract in station.Offered.Values)
            {
                if (MyAPIGateway.ContractSystem.GetContractState(contract.Id) != MyCustomContractStateEnum.Active)
                    continue;

                accepted++;
                if (settings.LimitMissions)
                    station.UsedSlots = Math.Min(settings.SlotsFor(station.FactionType, station.DeepSpace), station.UsedSlots + 1);

                MyDefinitionId item;
                int amount;
                if (SharesDemand && IsDelivery(contract, out item, out amount))
                {
                    deliveries++;
                    market.Reserve(station, item, amount);
                }
            }
        }

        public void Recover(double hours)
        {
            foreach (StationMarket.Station station in market.Stations)
            {
                if (station.UsedSlots <= 0)
                    continue;
                station.UsedSlots = Math.Max(0, station.UsedSlots - hours / settings.SlotReturnHours);
            }
        }

        bool Remove(int index)
        {
            if (!MyAPIGateway.ContractSystem.RemoveContract(offered[index].Id))
            {
                failed++;
                return false;
            }
            offered.RemoveAt(index);
            return true;
        }

        static bool IsDelivery(IMyContract contract, out MyDefinitionId item, out int amount)
        {
            // Not the contract's condition: salvage missions also bring back an item, but it is not something stations buy.
            var acquisition = contract as IMyContractAcquisition;
            item = acquisition == null ? default(MyDefinitionId) : acquisition.ItemTypeId;
            amount = acquisition == null ? 0 : acquisition.ItemAmount;
            return amount > 0;
        }

        // Leaves missions from other mods alone, and those a player starts by finding something.
        static bool IsOurs(IMyContract contract)
        {
            if (contract is IMyContractCustom)
                return false;
            MyDefinitionId? type = MyAPIGateway.ContractSystem.GetContractDefinitionId(contract.Id);
            if (!type.HasValue)
                return false;
            string name = type.Value.SubtypeName;
            return name != "GridHaulingTriggered" && (!name.StartsWith("Deliver_") || name.EndsWith("Risk"));
        }

        public string Report()
        {
            return "Missions: " + accepted + " accepted, " + deliveries + " of them deliveries"
                + "\nMissions removed: " + removed + " over the limit, " + removedNoDemand + " without demand, "
                + removedOldPay + " with old pay, "
                + failed + " could not be removed";
        }
    }
}
