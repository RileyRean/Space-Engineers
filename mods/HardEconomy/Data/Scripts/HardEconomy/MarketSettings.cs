using System;
using System.Collections.Generic;
using System.Globalization;
using VRage.Game;
using VRage.Game.ModAPI.Ingame.Utilities;

namespace HardEconomy
{
    // Everything in HardEconomy.ini except the preset: station demand and stock, location prices and missions.
    // The values below are the defaults written to a new file.
    class MarketSettings
    {
        const string Stations = "Stations";
        const string Stock = "Stock";
        const string TotalTrade = "TotalTrade";
        const string Demand = "Demand";
        const string Recovery = "RecoveryHours";
        const string Plentiful = "Plentiful";
        const string Scarce = "Scarce";
        const string ExtraOrders = "ExtraOrders";
        const string Missions = "Missions";
        const string Prices = "Prices";

        // Location name for stations that are not on or around a planet.
        public const string Space = "Space";

        public bool LimitedDemand = true;
        public bool LocationPrices = true;
        public float PlentifulPrice = 0.5f;
        public float MediumPrice = 1f;
        public float ScarcePrice = 2f;
        public float IngotBonus = 1.25f;
        public float ScarceOfferAmount = 0.05f;
        public float ScarceOfferPrice = 2f;
        public float DefaultRecoveryHours = 12f;

        // The most one full order for an item brings in, before the preset's sell multiplier. Not for ores and ingots.
        public float MostPerOrder = 4000000f;

        public bool NoCraftingProfit = true;
        public float BestRefineryYield = 2f;

        // Price of each quarter of the demand, compared with the full price.
        public readonly float[] StepPrices = { 1f, 0.85f, 0.65f, 0.4f };

        public bool LimitedStock = true;
        public float StockAmount = 0.5f;
        public float GasRecoveryHours = 6f;
        public float GasReserve = 0.05f;
        public float ShipRecoveryHours = 24f;

        // Price of what is left after each quarter of the stock is sold, compared with the full stock.
        public readonly float[] StockPrices = { 1f, 1.15f, 1.35f, 1.6f };

        // How far the total trade at all stations moves prices, on top of the quarters above.
        public float PriceRise = 0.5f;
        public float GasPriceRise = 0.1f;
        public float PriceDrop = 0.3f;
        public float FullEffectAt = 0.5f;

        // Minutes between the game's own store updates, 0 = leave the world's setting alone.
        public int StoreUpdateMinutes = 30;
        public bool ShowPrices = true;

        public bool LimitMissions = true;
        public bool DeliveriesUseDemand = true;
        public float SlotReturnHours = 2f;
        public int DeepSpaceSlots = 2;
        public int OtherSlots = 3;

        public readonly Dictionary<string, int> MissionSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Miner", 3 },
            { "Builder", 4 },
            { "Trader", 5 },
        };

        // Ore names, measured in ore. Ingots get the amount this ore refines into.
        readonly Dictionary<string, float> demand = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            { "Iron", 20000 }, { "Nickel", 20000 }, { "Silicon", 20000 }, { "Ice", 20000 },
            { "Cobalt", 9000 }, { "Magnesium", 9000 }, { "Silver", 15000 }, { "Gold", 15000 },
            { "Platinum", 10000 }, { "Uranium", 10000 },
        };

        readonly Dictionary<string, float> recovery = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            { "Iron", 6 }, { "Nickel", 6 }, { "Silicon", 6 }, { "Ice", 6 },
            { "Cobalt", 12 }, { "Magnesium", 12 }, { "Silver", 12 },
            { "Gold", 24 }, { "Platinum", 24 }, { "Uranium", 24 },
        };

        // From the ore counts of the "Procedurally Generated Ore" mod. Anything in neither list is medium.
        readonly Dictionary<string, string> plentiful = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "EarthLike", "Iron,Cobalt,Silicon,Nickel" },
            { "Moon", "Silicon,Iron,Silver" },
            { "Mars", "Iron,Platinum" },
            { "Europa", "Magnesium,Iron" },
            { "Alien", "Uranium" },
            { "Titan", "Nickel,Iron,Silicon" },
            { "Triton", "Iron,Cobalt,Nickel,Silicon,Magnesium" },
            { "Pertam", "Iron,Cobalt,Silicon,Nickel,Magnesium" },
            { Space, "Iron,Silver" },
        };

        readonly Dictionary<string, string> scarce = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "EarthLike", "Silver,Uranium,Gold,Platinum" },
            { "Moon", "Platinum,Cobalt,Uranium" },
            { "Mars", "Nickel,Silicon,Cobalt,Uranium,Gold,Silver" },
            { "Europa", "Uranium,Platinum,Cobalt" },
            { "Alien", "Iron,Nickel,Silicon,Cobalt,Magnesium,Silver,Platinum" },
            { "Titan", "Uranium,Magnesium,Cobalt,Gold" },
            { "Triton", "Uranium,Platinum,Gold" },
            { "Pertam", "Silver,Uranium,Platinum,Gold" },
            { Space, "Nickel,Silicon,Cobalt,Magnesium,Gold,Platinum,Uranium" },
        };

        readonly Dictionary<string, string> extraOrders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Miner", "Ore/Iron,Ore/Nickel,Ore/Silicon,Ore/Ice" },
            { "Builder", "Ingot/Iron,Ingot/Nickel,Ingot/Silicon,Ingot/Cobalt" },
        };

        public enum Supply { Plentiful, Medium, Scarce }

        public Supply SupplyAt(string location, string ore)
        {
            if (Contains(plentiful, location, ore))
                return Supply.Plentiful;
            return Contains(scarce, location, ore) ? Supply.Scarce : Supply.Medium;
        }

        public float PriceFactor(Supply supply)
        {
            return supply == Supply.Plentiful ? PlentifulPrice : supply == Supply.Scarce ? ScarcePrice : MediumPrice;
        }

        // 0 = not configured.
        public float DemandFor(string ore)
        {
            float value;
            return demand.TryGetValue(ore, out value) ? value : 0;
        }

        public float RecoveryHoursFor(string ore)
        {
            float value;
            return ore != null && recovery.TryGetValue(ore, out value) ? value : DefaultRecoveryHours;
        }

        public int SlotsFor(string factionType, bool deepSpace)
        {
            int slots;
            if (!MissionSlots.TryGetValue(factionType, out slots))
                slots = OtherSlots;
            return deepSpace ? Math.Min(slots, DeepSpaceSlots) : slots;
        }

        public List<MyDefinitionId> ExtraOrdersFor(string factionType)
        {
            var result = new List<MyDefinitionId>();
            string names;
            if (!extraOrders.TryGetValue(factionType, out names))
                return result;

            foreach (string name in Split(names))
            {
                MyDefinitionId id;
                if (MyDefinitionId.TryParse("MyObjectBuilder_" + name, out id))
                    result.Add(id);
            }
            return result;
        }

        static bool Contains(Dictionary<string, string> lists, string location, string ore)
        {
            string names;
            if (!lists.TryGetValue(location, out names))
                return false;
            foreach (string name in Split(names))
            {
                if (name.Equals(ore, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static IEnumerable<string> Split(string names)
        {
            foreach (string name in names.Split(','))
            {
                string trimmed = name.Trim();
                if (trimmed != "")
                    yield return trimmed;
            }
        }

        // ---------------------------------------------------------------- file

        public void Read(MyIni ini)
        {
            LimitedDemand = ini.Get(Stations, "LimitedDemand").ToBoolean(LimitedDemand);
            LocationPrices = ini.Get(Stations, "LocationPrices").ToBoolean(LocationPrices);
            PlentifulPrice = Number(ini, Stations, "PlentifulPrice", PlentifulPrice, 0.01f, 100f);
            MediumPrice = Number(ini, Stations, "MediumPrice", MediumPrice, 0.01f, 100f);
            ScarcePrice = Number(ini, Stations, "ScarcePrice", ScarcePrice, 0.01f, 100f);
            IngotBonus = Number(ini, Stations, "IngotBonus", IngotBonus, 0.01f, 100f);
            ScarceOfferAmount = Number(ini, Stations, "ScarceOfferAmount", ScarceOfferAmount, 0f, 1f);
            ScarceOfferPrice = Number(ini, Stations, "ScarceOfferPrice", ScarceOfferPrice, 0.01f, 100f);
            DefaultRecoveryHours = Number(ini, Stations, "DefaultRecoveryHours", DefaultRecoveryHours, 0.1f, 10000f);
            MostPerOrder = Number(ini, Stations, "MostPerOrder", MostPerOrder, 0f, 1000000000f);
            NoCraftingProfit = ini.Get(Stations, "NoCraftingProfit").ToBoolean(NoCraftingProfit);
            BestRefineryYield = Number(ini, Stations, "BestRefineryYield", BestRefineryYield, 0.1f, 1000f);
            for (int i = 0; i < StepPrices.Length; i++)
                StepPrices[i] = Number(ini, Stations, "PriceOfQuarter" + (i + 1), StepPrices[i], 0.01f, 1f);

            LimitedStock = ini.Get(Stock, "LimitedStock").ToBoolean(LimitedStock);
            StockAmount = Number(ini, Stock, "StockAmount", StockAmount, 0.001f, 1000f);
            GasRecoveryHours = Number(ini, Stock, "GasRecoveryHours", GasRecoveryHours, 0.1f, 10000f);
            GasReserve = Number(ini, Stock, "GasReserve", GasReserve, 0f, 1f);
            ShipRecoveryHours = Number(ini, Stock, "ShipRecoveryHours", ShipRecoveryHours, 0.1f, 10000f);
            for (int i = 1; i < StockPrices.Length; i++)
                StockPrices[i] = Number(ini, Stock, "PriceOfQuarter" + (i + 1), StockPrices[i], 1f, 100f);

            PriceRise = Number(ini, TotalTrade, "PriceRise", PriceRise, 0f, 10f);
            GasPriceRise = Number(ini, TotalTrade, "GasPriceRise", GasPriceRise, 0f, 10f);
            PriceDrop = Number(ini, TotalTrade, "PriceDrop", PriceDrop, 0f, 0.9f);
            FullEffectAt = Number(ini, TotalTrade, "FullEffectAt", FullEffectAt, 0.01f, 1f);

            // The game allows 5 to 60 minutes.
            StoreUpdateMinutes = ini.Get(Stations, "StoreUpdateMinutes").ToInt32(StoreUpdateMinutes);
            StoreUpdateMinutes = StoreUpdateMinutes <= 0 ? 0 : Math.Max(5, Math.Min(60, StoreUpdateMinutes));
            ShowPrices = ini.Get(Prices, "ShowPrices").ToBoolean(ShowPrices);

            LimitMissions = ini.Get(Missions, "LimitMissions").ToBoolean(LimitMissions);
            DeliveriesUseDemand = ini.Get(Missions, "DeliveriesUseDemand").ToBoolean(DeliveriesUseDemand);
            SlotReturnHours = Number(ini, Missions, "SlotReturnHours", SlotReturnHours, 0.1f, 10000f);
            DeepSpaceSlots = Slots(ini, "DeepSpaceSlots", DeepSpaceSlots);
            OtherSlots = Slots(ini, "OtherSlots", OtherSlots);
            foreach (string type in new List<string>(MissionSlots.Keys))
                MissionSlots[type] = Slots(ini, type + "Slots", MissionSlots[type]);

            ReadNumbers(ini, Demand, demand, 0f, 100000000f);
            ReadNumbers(ini, Recovery, recovery, 0.1f, 10000f);
            ReadTexts(ini, Plentiful, plentiful);
            ReadTexts(ini, Scarce, scarce);
            ReadTexts(ini, ExtraOrders, extraOrders);
        }

        public void Write(MyIni ini)
        {
            Set(ini, Stations, "LimitedDemand", LimitedDemand,
                "Stations want a limited amount of each item, and it comes back slowly. false = normal game.");
            Set(ini, Stations, "LocationPrices", LocationPrices,
                "Ore and ingot prices depend on what the planet has. Made for the mod Procedurally Generated Ore.\n"
                + "false = every location pays the same.");
            Set(ini, Stations, "PlentifulPrice", PlentifulPrice,
                "Multiplies the preset's sell price for ores in the lists [Plentiful] and [Scarce] below.\n"
                + "Scarce ores never pay more than in the normal game, unless the preset already does.");
            Set(ini, Stations, "MediumPrice", MediumPrice, null);
            Set(ini, Stations, "ScarcePrice", ScarcePrice, null);
            Set(ini, Stations, "IngotBonus", IngotBonus, "Ingots pay this much compared with the ore they came from.");
            Set(ini, Stations, "ScarceOfferAmount", ScarceOfferAmount,
                "Where an ore is scarce, stations sell only this part of the normal maximum, at this many times the price.\n"
                + "Needs LocationPrices and LimitedStock.");
            Set(ini, Stations, "ScarceOfferPrice", ScarceOfferPrice, null);
            for (int i = 0; i < StepPrices.Length; i++)
            {
                Set(ini, Stations, "PriceOfQuarter" + (i + 1), StepPrices[i],
                    i == 0 ? "What stations pay for each quarter of their demand. 1 = full price." : null);
            }
            Set(ini, Stations, "MostPerOrder", MostPerOrder,
                "Stations want fewer of an expensive item, so that a full order brings in at most this many credits,\n"
                + "times the preset's sell multiplier: 4 million is 2 million in Hard. Not for ores and ingots, see [Demand]. 0 = off.");
            Set(ini, Stations, "NoCraftingProfit", NoCraftingProfit,
                "Stations never pay more for an item than it costs to buy it, or to craft it from what stations sell.");
            Set(ini, Stations, "BestRefineryYield", BestRefineryYield,
                "For NoCraftingProfit: what the best refinery gets out of ore, 2 = twice the normal amount, with four yield modules.");
            Set(ini, Stations, "DefaultRecoveryHours", DefaultRecoveryHours,
                "Hours until used up demand and stock are back, for everything not listed in [RecoveryHours].\nOnly counts while the world is running.");

            Set(ini, Stations, "StoreUpdateMinutes", StoreUpdateMinutes,
                "Minutes between store updates, when new listings and missions appear. 5 to 60, the normal game uses 10.\n"
                + "This changes the world's own setting. 0 = leave that alone.");

            Set(ini, Stock, "LimitedStock", LimitedStock,
                "Everything stations sell runs out and comes back slowly: items, gas and ships, also from mods.\n"
                + "Items take as long as in [RecoveryHours] and DefaultRecoveryHours. false = normal game.");
            Set(ini, Stock, "StockAmount", StockAmount, "Full stock, compared with the most the normal game puts up for sale.");
            for (int i = 1; i < StockPrices.Length; i++)
            {
                Set(ini, Stock, "PriceOfQuarter" + (i + 1), StockPrices[i],
                    i == 1 ? "What the rest costs after a quarter, half and three quarters of the stock are sold. 1 = full stock price." : null);
            }
            Set(ini, Stock, "GasRecoveryHours", GasRecoveryHours, "Hours until sold hydrogen and oxygen are back.");
            Set(ini, Stock, "GasReserve", GasReserve,
                "This part of the hydrogen and oxygen is always back within ten minutes, so nobody gets stranded.");
            Set(ini, Stock, "ShipRecoveryHours", ShipRecoveryHours, "Hours until a sold ship is for sale again. Shipyards have their own file.");

            Set(ini, TotalTrade, "PriceRise", PriceRise,
                "The more of an item players bought at all stations together, the more it costs at every station.\n"
                + "0.5 = at most 50% more, on top of the prices in [Stock]. 0 = off. Fades as the stock comes back.");
            Set(ini, TotalTrade, "GasPriceRise", GasPriceRise, "The same for hydrogen and oxygen.");
            Set(ini, TotalTrade, "PriceDrop", PriceDrop,
                "The more of an item players sold to all stations together, the less every station pays.\n"
                + "0.3 = at most 30% less. 0 = off. Fades as the demand comes back.");
            Set(ini, TotalTrade, "FullEffectAt", FullEffectAt,
                "Prices have moved all the way once this part of the stock or demand of all stations is used up. 0.5 = half.");
            Set(ini, Prices, "ShowPrices", ShowPrices,
                "Players can compare the prices of all stations, on LCD screens with the app Station prices and with /prices in chat.");

            Set(ini, Missions, "LimitMissions", LimitMissions, "Limits how many missions a station offers. false = normal game.");
            foreach (var pair in MissionSlots)
                Set(ini, Missions, pair.Key + "Slots", pair.Value, null);
            Set(ini, Missions, "OtherSlots", OtherSlots, "Every other station type.");
            Set(ini, Missions, "DeepSpaceSlots", DeepSpaceSlots, "The most any deep space station offers.");
            Set(ini, Missions, "SlotReturnHours", SlotReturnHours, "Hours until an accepted mission is replaced, one at a time.");
            Set(ini, Missions, "DeliveriesUseDemand", DeliveriesUseDemand,
                "Delivery missions use up the same demand as selling. Needs LimitedDemand.");

            foreach (var pair in demand)
                Set(ini, Demand, pair.Key, pair.Value, null);
            foreach (var pair in recovery)
                Set(ini, Recovery, pair.Key, pair.Value, null);
            foreach (var pair in plentiful)
                Set(ini, Plentiful, pair.Key, pair.Value, null);
            foreach (var pair in scarce)
                Set(ini, Scarce, pair.Key, pair.Value, null);
            foreach (var pair in extraOrders)
                Set(ini, ExtraOrders, pair.Key, pair.Value, null);

            // Emptied lists must stay in the file, or they would return to the defaults on the next load.
            foreach (string section in new[] { Demand, Recovery, Plentiful, Scarce, ExtraOrders })
            {
                if (!ini.ContainsSection(section))
                    ini.AddSection(section);
            }

            ini.SetSectionComment(Demand, "How much ore one station wants in total. Ingots use the amount this ore refines into.");
            ini.SetSectionComment(Recovery, "Hours until used up demand and stock are back. Ingots use the time of their ore.");
            ini.SetSectionComment(Plentiful, "Ores that are common at each planet. Space = asteroid and deep space stations.\nAdd modded planets by their name.");
            ini.SetSectionComment(Scarce, "Ores that are rare or missing at each planet.");
            ini.SetSectionComment(ExtraOrders, "Items a station type also buys, on top of the normal game.");
        }

        static float Number(MyIni ini, string section, string key, float fallback, float min, float max)
        {
            float value = ini.Get(section, key).ToSingle(fallback);
            return Math.Max(min, Math.Min(max, value));
        }

        static int Slots(MyIni ini, string key, int fallback)
        {
            return Math.Max(0, Math.Min(100, ini.Get(Missions, key).ToInt32(fallback)));
        }

        // A section in the file replaces the whole default list, so entries can be removed too.
        static void ReadNumbers(MyIni ini, string section, Dictionary<string, float> target, float min, float max)
        {
            if (!ini.ContainsSection(section))
                return;
            var keys = new List<MyIniKey>();
            ini.GetKeys(section, keys);
            target.Clear();
            foreach (MyIniKey key in keys)
                target[key.Name] = Math.Max(min, Math.Min(max, ini.Get(key).ToSingle(min)));
        }

        static void ReadTexts(MyIni ini, string section, Dictionary<string, string> target)
        {
            if (!ini.ContainsSection(section))
                return;
            var keys = new List<MyIniKey>();
            ini.GetKeys(section, keys);
            target.Clear();
            foreach (MyIniKey key in keys)
                target[key.Name] = ini.Get(key).ToString();
        }

        static void Set(MyIni ini, string section, string key, object value, string comment)
        {
            ini.Set(section, key, value is bool ? ((bool)value ? "true" : "false") : Convert.ToString(value, CultureInfo.InvariantCulture));
            if (comment != null)
                ini.SetComment(section, key, comment);
        }
    }
}
