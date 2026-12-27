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
using VRage.Game.ObjectBuilders.Definitions;
using VRage.ObjectBuilders;
using VRage.Utils;

namespace HardEconomy
{
    // Scales what NPC stations charge, what they pay, and what missions pay, then starts the Economy,
    // which limits demand and missions per station.
    // NPC trade is decided by the host/server, so only the server changes anything.
    // Clients receive the summary text and ask the server for everything else.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class HardEconomySession : MySessionComponentBase
    {
        const string FileName = "HardEconomy.ini";
        const string Section = "HardEconomy";
        const string ChatCommand = "/hardeconomy";
        const string SyncId = "HardEconomy.Summary"; // shared space in the save, must be unique
        const ushort Channel = 41878;                // must differ from every other mod

        struct Preset
        {
            public readonly string Name;
            public readonly float Buy, Sell, Missions, Bounties, BountyRarity;

            public Preset(string name, float buy, float sell, float missions, float bounties, float bountyRarity)
            {
                Name = name;
                Buy = buy;
                Sell = sell;
                Missions = missions;
                Bounties = bounties;
                BountyRarity = bountyRarity;
            }
        }

        const string CustomPreset = "Custom";

        static readonly Preset[] Presets =
        {
            new Preset("Tough", 1.5f, 0.75f, 0.75f, 0.5f, 0.5f),
            new Preset("Hard", 2.5f, 0.5f, 0.5f, 0.25f, 1f),
            new Preset("Brutal", 4f, 0.25f, 0.35f, 0.15f, 1.5f),
        };

        string presetName = "Hard";

        // What is actually applied. These start as Hard, used until the world has its own config file.
        float BuyPriceMultiplier = 2.5f;
        float SellPriceMultiplier = 0.5f;
        float MissionPayMultiplier = 0.5f;
        float BountyPayMultiplier = 0.25f;
        float BountyRarity = 1f;

        // Definitions outlive the world, so every change is recorded and reverted on unload.
        readonly List<Action> undo = new List<Action>();
        readonly MarketSettings settings = new MarketSettings();
        readonly Dictionary<string, StationMarket.TypePrices> normalPrices = new Dictionary<string, StationMarket.TypePrices>();
        string summary = "";
        bool chatHooked, networkHooked;
        ItemValues values;   // server only
        CraftCosts costs;    // server only
        Economy economy;     // server only

        // For the price lists. Null on clients, and until the world has started.
        internal static StationMarket Market;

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

            // The game reads this after LoadData. It is saved with the world and sent to joining players.
            if (settings.StoreUpdateMinutes > 0)
                MyAPIGateway.Session.SessionSettings.EconomyTickInSeconds = settings.StoreUpdateMinutes * 60;

            values = new ItemValues(settings.IngotBonus);
            costs = new CraftCosts(values);

            int factions = ScaleStations();
            costs.WorkOut(settings.BestRefineryYield);
            int contracts = ScaleMissions();

            summary = string.Format(
                "{0}: buying costs x{1}, selling pays x{2}, missions pay x{3}, bounties x{4}. Changed {5} faction types and {6} mission types.",
                presetName, BuyPriceMultiplier, SellPriceMultiplier, MissionPayMultiplier, BountyPayMultiplier, factions, contracts);
            Log(summary);
            MyAPIGateway.Utilities.SetVariable<string>(SyncId, summary); // sent to players as they join

            if (factions == 0 || contracts == 0)
                Warn("Found no " + (factions == 0 ? "faction" : "mission") + " types to change. A game update may have moved them.");
        }

        public override void BeforeStart()
        {
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnMessage);
            networkHooked = true;

            if (!MyAPIGateway.Session.IsServer)
                return;
            economy = new Economy(settings, values, settings.NoCraftingProfit ? costs : null, normalPrices, BuyPriceMultiplier, SellPriceMultiplier,
                string.Format(CultureInfo.InvariantCulture, "{0}/{1}/{2}", MissionPayMultiplier, BountyPayMultiplier, BountyRarity));
            Market = economy.Market;
        }

        public override void UpdateAfterSimulation()
        {
            if (economy != null)
                economy.Update();
        }

        public override void SaveData()
        {
            if (economy != null)
                economy.Save();
        }

        protected override void UnloadData()
        {
            if (chatHooked)
                MyAPIGateway.Utilities.MessageEntered -= OnChat;
            if (networkHooked)
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnMessage);
            if (economy != null)
                economy.Close();
            economy = null;
            Market = null;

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
            int missions = def.MaxContractCount;

            normalPrices[def.Id.SubtypeName] = new StationMarket.TypePrices
            {
                Order = orderStart,
                Offer = offerStart,
                OfferFloor = offerFloor,
                Oxygen = def.MinimumOxygenPrice,
                Hydrogen = def.MinimumHydrogenPrice,
                MaximumGas = def.MaximumOfferGasAmount,
            };
            AddOrders(def);

            // The cheapest it gets. Without limited stock, unsold items drift down to the floor.
            float cheapest = settings.LimitedStock ? offerStart : Math.Min(offerStart, offerFloor);
            if (def.OffersList != null)
            {
                foreach (SerializableDefinitionId offer in def.OffersList)
                    costs.AddOffer(offer, cheapest * BuyPriceMultiplier * Math.Min(1f, settings.ScarceOfferPrice));
            }

            undo.Add(() =>
            {
                def.OfferPriceStartingMultiplier = offerStart;
                def.OfferPriceBellowMinimumMultiplier = offerFloor;
                def.OrderPriceStartingMultiplier = orderStart;
                def.OrderPriceOverMinimumMultiplier = orderCap;
                def.MaxContractCount = missions;
            });

            if (settings.LimitMissions)
                def.MaxContractCount = Math.Min(missions, settings.SlotsFor(def.Id.SubtypeName, false));

            // The floor and cap move too, or price drift would pull prices back to vanilla.
            def.OfferPriceStartingMultiplier = offerStart * BuyPriceMultiplier;
            def.OfferPriceBellowMinimumMultiplier = offerFloor * BuyPriceMultiplier;

            def.OrderPriceStartingMultiplier = orderStart * SellPriceMultiplier;
            def.OrderPriceOverMinimumMultiplier = orderCap * SellPriceMultiplier;

            // Best price you can sell at vs. best price you can buy at, after drift.
            if (!settings.NoCraftingProfit && def.OrderPriceOverMinimumMultiplier >= def.OfferPriceBellowMinimumMultiplier)
            {
                Warn("SellPriceMultiplier=" + SellPriceMultiplier + " lets players buy low at one station and sell high at another ("
                    + def.Id.SubtypeName + "). Lower it to close the loophole.");
            }
        }

        void AddOrders(MyFactionTypeDefinition def)
        {
            var added = new List<SerializableDefinitionId>();
            var orders = new List<SerializableDefinitionId>();
            if (def.OrdersList != null)
                orders.AddRange(def.OrdersList);

            foreach (MyDefinitionId id in settings.ExtraOrdersFor(def.Id.SubtypeName))
            {
                if (Contains(orders, id) || values.Definition(id) == null)
                    continue;
                orders.Add(id);
                added.Add(id);
            }
            if (added.Count == 0)
                return;

            def.OrdersList = orders.ToArray();

            // Takes out only what was added, other mods may have changed the list as well.
            undo.Add(() =>
            {
                var left = new List<SerializableDefinitionId>();
                foreach (SerializableDefinitionId order in def.OrdersList)
                {
                    if (!Contains(added, order))
                        left.Add(order);
                }
                def.OrdersList = left.ToArray();
            });
        }

        static bool Contains(List<SerializableDefinitionId> list, MyDefinitionId id)
        {
            foreach (SerializableDefinitionId entry in list)
            {
                if (((MyDefinitionId)entry).Equals(id))
                    return true;
            }
            return false;
        }

        int ScaleMissions()
        {
            int count = 0;

            foreach (var pair in MyDefinitionManager.Static.GetContractTypeDefinitions())
            {
                var def = pair.Value;
                if (ScaleHauling(def))
                {
                    count++;
                    continue;
                }

                long money = def.MinimumMoney;
                undo.Add(() => def.MinimumMoney = money);
                var bounty = def as MyContractTypePvEBountyDefinition;
                def.MinimumMoney = (long)Math.Round(money * (double)(bounty != null ? BountyPayMultiplier : MissionPayMultiplier));
                if (bounty != null)
                    MakeToughTargetsRarer(bounty);

                // Missions with an extra payout on top of the base reward.
                var salvage = def as MyContractTypeSalvageDefinition;
                if (salvage != null)
                {
                    float distanceReward = salvage.DistanceRewardMultiplier;
                    undo.Add(() => salvage.DistanceRewardMultiplier = distanceReward);
                    salvage.DistanceRewardMultiplier = distanceReward * MissionPayMultiplier;
                }

                count++;
            }

            return count;
        }

        // Package and ship transports multiply everything they pay with the reward multiplier of their risk,
        // also the part that depends on the distance.
        // The others start from a found item or ship, and pay at least the minimum.
        bool ScaleHauling(MyContractTypeDefinition def)
        {
            var package = def as MyContractTypeDeliverDefinition;
            if (package != null && !package.UseExternalItem && package.RiskSettings.RewardMultiplier > 0)
            {
                float reward = package.RiskSettings.RewardMultiplier;
                undo.Add(() => package.RiskSettings.RewardMultiplier = reward);
                package.RiskSettings.RewardMultiplier = reward * MissionPayMultiplier;
                return true;
            }

            var ship = def as MyContractTypeGridHaulingDefinition;
            if (ship != null && !ship.UseExternalGrid && ship.RiskSettings.RewardMultiplier > 0)
            {
                float reward = ship.RiskSettings.RewardMultiplier;
                undo.Add(() => ship.RiskSettings.RewardMultiplier = reward);
                ship.RiskSettings.RewardMultiplier = reward * MissionPayMultiplier;
                return true;
            }
            return false;
        }

        // The game picks a target at random from this list and pays more for tougher ones. It has no
        // chance setting, so easy targets are listed more often. With rarity 1, a target that pays
        // 5 times as much comes up 5 times less often.
        void MakeToughTargetsRarer(MyContractTypePvEBountyDefinition bounty)
        {
            const double MostCopies = 100;
            List<MyBountySpawnGroupEntry> targets = bounty.TargetSpawnGroups;
            if (targets == null || targets.Count < 2 || BountyRarity <= 0)
                return;

            float easiest = float.MaxValue;
            foreach (MyBountySpawnGroupEntry target in targets)
            {
                if (target.RewardMultiplier > 0)
                    easiest = Math.Min(easiest, target.RewardMultiplier);
            }

            var weighted = new List<MyBountySpawnGroupEntry>();
            foreach (MyBountySpawnGroupEntry target in targets)
            {
                double share = target.RewardMultiplier > 0 ? Math.Pow(easiest / target.RewardMultiplier, BountyRarity) : 1;
                int copies = Math.Max(1, (int)Math.Round(MostCopies * share));
                for (int i = 0; i < copies; i++)
                    weighted.Add(target);
            }

            undo.Add(() => bounty.TargetSpawnGroups = targets);
            bounty.TargetSpawnGroups = weighted;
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
            var custom = new Preset(CustomPreset, BuyPriceMultiplier, SellPriceMultiplier, MissionPayMultiplier,
                BountyPayMultiplier, BountyRarity);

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

                custom = new Preset(CustomPreset,
                    Read(ini, "BuyPriceMultiplier", custom.Buy, 0.01f, 100f),
                    Read(ini, "SellPriceMultiplier", custom.Sell, 0.01f, 100f),
                    Read(ini, "MissionPayMultiplier", custom.Missions, 0f, 100f),
                    Read(ini, "BountyPayMultiplier", custom.Bounties, 0f, 100f),
                    Read(ini, "BountyRarity", custom.BountyRarity, 0f, 5f));

                string wanted = ini.Get(Section, "Preset").ToString(presetName).Trim();
                if (!ApplyPreset(wanted, custom))
                {
                    Warn("Unknown preset '" + wanted + "' in " + FileName + ", using Hard. Choose Tough, Hard, Brutal or Custom.");
                    return;
                }
                settings.Read(ini);
            }

            ini.Clear();
            ini.Set(Section, "Preset", presetName);
            ini.SetComment(Section, "Preset",
                "Tough, Hard, Brutal or Custom. Reload the world after changing it.\n"
                + "Tough:  buy x1.5, sell x0.75, missions x0.75, bounties x0.5,  BountyRarity 0.5\n"
                + "Hard:   buy x2.5, sell x0.5,  missions x0.5,  bounties x0.25, BountyRarity 1\n"
                + "Brutal: buy x4,   sell x0.25, missions x0.35, bounties x0.15, BountyRarity 1.5");
            Write(ini, "BuyPriceMultiplier", custom.Buy,
                "The numbers below are only used with Preset=Custom.\nWhat stations charge you. 1 = normal, 2 = double.");
            Write(ini, "SellPriceMultiplier", custom.Sell, "What stations pay you. 1 = normal, 0.5 = half.");
            Write(ini, "MissionPayMultiplier", custom.Missions, "Mission payouts, except bounties. 1 = normal, 0.5 = half.");
            Write(ini, "BountyPayMultiplier", custom.Bounties, "Payouts for bounties on NPC ships. 1 = normal, 0.25 = a quarter.");
            Write(ini, "BountyRarity", custom.BountyRarity,
                "How rare tough bounty targets are. 0 = normal. 1 = a target that pays 5 times as much comes up 5 times less often.\n"
                + "Higher = rarer, at most 5.");
            settings.Write(ini);

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(HardEconomySession)))
                file.Write(ini.ToString());
        }

        bool ApplyPreset(string name, Preset custom)
        {
            if (name.Equals(CustomPreset, StringComparison.OrdinalIgnoreCase))
            {
                Use(custom);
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
            BountyPayMultiplier = preset.Bounties;
            BountyRarity = preset.BountyRarity;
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
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string command = text.Substring(ChatCommand.Length).Trim().ToLowerInvariant();

            if (command == "")
                Show(summary + "\nMore: " + ChatCommand + " station, " + ChatCommand + " stock, " + ChatCommand + " report");
            else if (MyAPIGateway.Session.IsServer)
                Show(Answer(command, MyAPIGateway.Session.Player));
            else
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(command));
        }

        // The server gets a command from a player, a player gets the answer from the server.
        void OnMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!MyAPIGateway.Session.IsServer)
            {
                if (fromServer)
                    Show(Encoding.UTF8.GetString(data));
                return;
            }
            if (data.Length > 100)
                return;

            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players, player => player.SteamUserId == sender);
            if (players.Count == 0)
                return;
            string answer = Answer(Encoding.UTF8.GetString(data), players[0]);
            MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes(answer), sender);
        }

        string Answer(string command, IMyPlayer player)
        {
            if (economy == null)
                return "Still starting, try again in a moment.";
            if (command == "station")
                return player == null ? "Only works for players in the world." : economy.DescribeNearest(player.GetPosition(), false);
            if (command == "stock")
                return player == null ? "Only works for players in the world." : economy.DescribeNearest(player.GetPosition(), true);
            if (command == "report")
                return economy.Report();
            return "Unknown command. Use " + ChatCommand + ", " + ChatCommand + " station, " + ChatCommand + " stock or " + ChatCommand + " report.";
        }

        static void Show(string text)
        {
            MyAPIGateway.Utilities.ShowMessage("Hard Economy", text);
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
