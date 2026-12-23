using System;
using System.Collections.Generic;
using System.IO;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Utils;

namespace HardEconomy
{
    // Scales what NPC stations charge, what they pay, and what missions pay.
    // It never touches individual items, so anything a station trades is affected, modded or not.
    // NPC trade is decided by the host/server, so nothing runs on clients.
    [MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
    public class HardEconomySession : MySessionComponentBase
    {
        const string FileName = "HardEconomy.ini";
        const string Section = "HardEconomy";
        const string ChatCommand = "/hardeconomy";

        // Defaults, used until the world has its own config file.
        float BuyPriceMultiplier = 2.5f;
        float SellPercentOfBuyPrice = 10f;
        float MissionPayMultiplier = 0.5f;

        // Definitions outlive the world, so every change is recorded and reverted on unload.
        readonly List<Action> undo = new List<Action>();
        string summary = "";
        bool chatHooked;

        public override void LoadData()
        {
            if (!MyAPIGateway.Session.IsServer)
                return;

            LoadConfig();

            int factions = ScaleStations();
            int contracts = ScaleMissions();

            summary = string.Format(
                "You pay x{0}, stations pay {1}% of their selling price, missions pay x{2}. Changed {3} faction types and {4} mission types.",
                BuyPriceMultiplier, SellPercentOfBuyPrice, MissionPayMultiplier, factions, contracts);
            Log(summary);

            if (factions == 0 || contracts == 0)
                Warn("Found no " + (factions == 0 ? "faction" : "mission") + " types to change. A game update may have moved them.");

            MyAPIGateway.Utilities.MessageEntered += OnChat;
            chatHooked = true;
        }

        protected override void UnloadData()
        {
            if (chatHooked)
                MyAPIGateway.Utilities.MessageEntered -= OnChat;

            for (int i = undo.Count - 1; i >= 0; i--)
                undo[i]();
            undo.Clear();
        }

        int ScaleStations()
        {
            var found = new HashSet<MyFactionTypeDefinition>();

            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions())
            {
                var type = def as MyFactionTypeDefinition;
                if (type != null)
                    found.Add(type);
            }

            var typed = MyDefinitionManager.Static.GetAllDefinitions<MyFactionTypeDefinition>();
            if (typed != null)
            {
                foreach (var type in typed)
                    found.Add(type);
            }

            foreach (var type in found)
                ScaleStation(type);

            return found.Count;
        }

        // "Offer" = the station sells to you. "Order" = the station buys from you.
        void ScaleStation(MyFactionTypeDefinition def)
        {
            float offerStart = def.OfferPriceStartingMultiplier;
            float offerFloor = def.OfferPriceBellowMinimumMultiplier;
            float orderStart = def.OrderPriceStartingMultiplier;
            float orderCap = def.OrderPriceOverMinimumMultiplier;

            undo.Add(() =>
            {
                def.OfferPriceStartingMultiplier = offerStart;
                def.OfferPriceBellowMinimumMultiplier = offerFloor;
                def.OrderPriceStartingMultiplier = orderStart;
                def.OrderPriceOverMinimumMultiplier = orderCap;
            });

            // The floor and cap move too, or price drift would pull prices back to vanilla.
            def.OfferPriceStartingMultiplier = offerStart * BuyPriceMultiplier;
            def.OfferPriceBellowMinimumMultiplier = offerFloor * BuyPriceMultiplier;

            if (orderStart <= 0f)
                return;

            float newOrderStart = def.OfferPriceStartingMultiplier * SellPercentOfBuyPrice / 100f;
            def.OrderPriceStartingMultiplier = newOrderStart;
            def.OrderPriceOverMinimumMultiplier = orderCap * (newOrderStart / orderStart);

            // Best price you can sell at vs. best price you can buy at, after drift.
            if (def.OrderPriceOverMinimumMultiplier >= def.OfferPriceBellowMinimumMultiplier)
            {
                Warn("SellPercentOfBuyPrice=" + SellPercentOfBuyPrice + " lets players buy low at one station and sell high at another ("
                    + def.Id.SubtypeName + "). Lower it to close the loophole.");
            }
        }

        int ScaleMissions()
        {
            int count = 0;

            foreach (var pair in MyDefinitionManager.Static.GetContractTypeDefinitions())
            {
                var def = pair.Value;
                long money = def.MinimumMoney;
                undo.Add(() => def.MinimumMoney = money);
                def.MinimumMoney = (long)Math.Round(money * (double)MissionPayMultiplier);

                // Missions with an extra payout on top of the base reward.
                var salvage = def as MyContractTypeSalvageDefinition;
                if (salvage != null)
                {
                    float distanceReward = salvage.DistanceRewardMultiplier;
                    undo.Add(() => salvage.DistanceRewardMultiplier = distanceReward);
                    salvage.DistanceRewardMultiplier = distanceReward * MissionPayMultiplier;
                }

                var hauling = def as MyContractTypeGridHaulingDefinition;
                if (hauling != null)
                {
                    float riskReward = hauling.RiskSettings.RewardMultiplier;
                    undo.Add(() => hauling.RiskSettings.RewardMultiplier = riskReward);
                    hauling.RiskSettings.RewardMultiplier = riskReward * MissionPayMultiplier;
                }

                count++;
            }

            return count;
        }

        void LoadConfig()
        {
            // While a brand new world is being created, world storage can point into the game's own
            // folder. Use the defaults for that first session; the file appears on the next load.
            string savePath = MyAPIGateway.Session.CurrentPath;
            string gamePath = MyAPIGateway.Utilities.GamePaths.ContentPath;
            if (savePath == null || gamePath == null || savePath.StartsWith(gamePath))
            {
                Log("New world: using default settings. The config file is created on the next load.");
                return;
            }

            var ini = new MyIni();

            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(HardEconomySession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(HardEconomySession)))
                    text = file.ReadToEnd();

                MyIniParseResult result;
                if (!ini.TryParse(text, out result))
                {
                    // Leave the file alone so the typo can be fixed.
                    Warn("Could not read " + FileName + ", using defaults. " + result.ToString());
                    return;
                }

                BuyPriceMultiplier = Read(ini, "BuyPriceMultiplier", BuyPriceMultiplier, 0.01f, 100f);
                SellPercentOfBuyPrice = Read(ini, "SellPercentOfBuyPrice", SellPercentOfBuyPrice, 0.1f, 100f);
                MissionPayMultiplier = Read(ini, "MissionPayMultiplier", MissionPayMultiplier, 0f, 100f);
            }

            ini.Clear();
            Write(ini, "BuyPriceMultiplier", BuyPriceMultiplier,
                "What stations charge you. 1 = normal, 2.5 = two and a half times normal.");
            Write(ini, "SellPercentOfBuyPrice", SellPercentOfBuyPrice,
                "What stations pay you, as a percent of what they charge.\n10 = they pay a tenth of their selling price. 90 = they pay 10% less than it.\nNormal game is about 59. Above about 45, players can profit by trading between stations.");
            Write(ini, "MissionPayMultiplier", MissionPayMultiplier,
                "Mission payouts. 1 = normal, 0.5 = half.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(HardEconomySession)))
                file.Write(ini.ToString());
        }

        static float Read(MyIni ini, string key, float fallback, float min, float max)
        {
            float value = ini.Get(Section, key).ToSingle(fallback);
            return Math.Max(min, Math.Min(max, value));
        }

        static void Write(MyIni ini, string key, float value, string comment)
        {
            ini.Set(Section, key, value);
            ini.SetComment(Section, key, comment);
        }

        void OnChat(string message, ref bool sendToOthers)
        {
            if (!message.Trim().Equals(ChatCommand, StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            MyAPIGateway.Utilities.ShowMessage("Hard Economy", summary);
        }

        static void Log(string text)
        {
            MyLog.Default.WriteLineAndConsole("[HardEconomy] " + text);
        }

        // Also shows up in the in-game F11 error list.
        void Warn(string text)
        {
            MyDefinitionErrors.Add((MyModContext)ModContext, text, TErrorSeverity.Warning, true);
        }
    }
}
