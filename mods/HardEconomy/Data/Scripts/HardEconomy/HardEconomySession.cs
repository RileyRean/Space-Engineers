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
    // NPC trade is decided by the host/server, so only the server changes anything.
    // Clients just receive the summary text, so /hardeconomy works for everyone.
    [MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
    public class HardEconomySession : MySessionComponentBase
    {
        const string FileName = "HardEconomy.ini";
        const string Section = "HardEconomy";
        const string ChatCommand = "/hardeconomy";
        const string SyncId = "HardEconomy.Summary"; // shared space in the save, must be unique

        struct Preset
        {
            public readonly string Name;
            public readonly float Buy, Sell, Missions;

            public Preset(string name, float buy, float sell, float missions)
            {
                Name = name;
                Buy = buy;
                Sell = sell;
                Missions = missions;
            }
        }

        const string CustomPreset = "Custom";

        static readonly Preset[] Presets =
        {
            new Preset("Tough", 1.5f, 0.75f, 0.75f),
            new Preset("Hard", 2.5f, 0.5f, 0.5f),
            new Preset("Brutal", 4f, 0.25f, 0.35f),
        };

        string presetName = "Hard";

        // What is actually applied. These start as Hard, used until the world has its own config file.
        float BuyPriceMultiplier = 2.5f;
        float SellPriceMultiplier = 0.5f;
        float MissionPayMultiplier = 0.5f;

        // Definitions outlive the world, so every change is recorded and reverted on unload.
        readonly List<Action> undo = new List<Action>();
        string summary = "";
        bool chatHooked;

        public override void LoadData()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            chatHooked = true;

            if (!MyAPIGateway.Session.IsServer)
            {
                if (!MyAPIGateway.Utilities.GetVariable<string>(SyncId, out summary))
                    summary = "The server did not send its settings.";
                return;
            }

            LoadConfig();

            int factions = ScaleStations();
            int contracts = ScaleMissions();

            summary = string.Format(
                "{0}: buying costs x{1}, selling pays x{2}, missions pay x{3}. Changed {4} faction types and {5} mission types.",
                presetName, BuyPriceMultiplier, SellPriceMultiplier, MissionPayMultiplier, factions, contracts);
            Log(summary);
            MyAPIGateway.Utilities.SetVariable<string>(SyncId, summary); // sent to players as they join

            if (factions == 0 || contracts == 0)
                Warn("Found no " + (factions == 0 ? "faction" : "mission") + " types to change. A game update may have moved them.");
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

            def.OrderPriceStartingMultiplier = orderStart * SellPriceMultiplier;
            def.OrderPriceOverMinimumMultiplier = orderCap * SellPriceMultiplier;

            // Best price you can sell at vs. best price you can buy at, after drift.
            if (def.OrderPriceOverMinimumMultiplier >= def.OfferPriceBellowMinimumMultiplier)
            {
                Warn("SellPriceMultiplier=" + SellPriceMultiplier + " lets players buy low at one station and sell high at another ("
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
            float customBuy = BuyPriceMultiplier;
            float customSell = SellPriceMultiplier;
            float customMissions = MissionPayMultiplier;

            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(HardEconomySession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(HardEconomySession)))
                    text = file.ReadToEnd();

                MyIniParseResult result;
                if (!ini.TryParse(text, out result))
                {
                    // Leave the file alone so the typo can be fixed.
                    Warn("Could not read " + FileName + ", using the Hard preset. " + result.ToString());
                    return;
                }

                customBuy = Read(ini, "BuyPriceMultiplier", customBuy, 0.01f, 100f);
                customSell = Read(ini, "SellPriceMultiplier", customSell, 0.01f, 100f);
                customMissions = Read(ini, "MissionPayMultiplier", customMissions, 0f, 100f);

                string wanted = ini.Get(Section, "Preset").ToString(presetName).Trim();
                if (!ApplyPreset(wanted, customBuy, customSell, customMissions))
                {
                    Warn("Unknown preset '" + wanted + "' in " + FileName + ", using Hard. Choose Tough, Hard, Brutal or Custom.");
                    return;
                }
            }

            ini.Clear();
            ini.Set(Section, "Preset", presetName);
            ini.SetComment(Section, "Preset",
                "Tough, Hard, Brutal or Custom. Reload the world after changing it.\n"
                + "Tough:  buy x1.5, sell x0.75, missions x0.75\n"
                + "Hard:   buy x2.5, sell x0.5,  missions x0.5\n"
                + "Brutal: buy x4,   sell x0.25, missions x0.35");
            Write(ini, "BuyPriceMultiplier", customBuy,
                "The three numbers below are only used with Preset=Custom.\nWhat stations charge you. 1 = normal, 2 = double.");
            Write(ini, "SellPriceMultiplier", customSell, "What stations pay you. 1 = normal, 0.5 = half.");
            Write(ini, "MissionPayMultiplier", customMissions, "Mission payouts. 1 = normal, 0.5 = half.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(HardEconomySession)))
                file.Write(ini.ToString());
        }

        bool ApplyPreset(string name, float customBuy, float customSell, float customMissions)
        {
            if (name.Equals(CustomPreset, StringComparison.OrdinalIgnoreCase))
            {
                Use(new Preset(CustomPreset, customBuy, customSell, customMissions));
                return true;
            }

            foreach (Preset preset in Presets)
            {
                if (name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase))
                {
                    Use(preset);
                    return true;
                }
            }

            return false;
        }

        void Use(Preset preset)
        {
            presetName = preset.Name;
            BuyPriceMultiplier = preset.Buy;
            SellPriceMultiplier = preset.Sell;
            MissionPayMultiplier = preset.Missions;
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
