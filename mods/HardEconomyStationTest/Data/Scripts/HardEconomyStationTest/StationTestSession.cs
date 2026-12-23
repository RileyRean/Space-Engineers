using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Game.ObjectBuilders.Definitions;
using VRage.Utils;
using VRageMath;

namespace HardEconomyStationTest
{
    // Throwaway experiment, not part of HardEconomy: can a script limit what one NPC station buys?
    // It cuts one buy order to a quarter of its amount at half price, then watches whether that
    // limit holds through sales, restocks, reloads and nobody being near the station.
    // Everything is decided on the server. Clients only send their command and show the answers.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class StationTestSession : MySessionComponentBase
    {
        const string ChatCommand = "/stationtest";
        const string ChatName = "Station Test";
        const string Section = "StationTest";
        const string SaveId = "HardEconomyStationTest.State"; // stored inside the save itself
        const ushort Channel = 41877;
        const int TicksPerCheck = 300; // 5 seconds
        const int MinimumAmount = 4;   // a quarter of anything smaller would be nothing

        // The limit under test. Active only while stationId is not 0.
        long stationId;
        string itemId = "";
        int originalAmount;
        int originalPrice;
        int remaining;      // what the station should still want
        int price;          // what it should pay

        // What has been seen so far.
        bool changeHeld;
        int soldUnits;
        int salesWithoutEvent;
        int restocks;
        int restocksWhileAway;
        int limitRestored;
        int reloads;
        string reloadResult = "";

        IMyStoreItem watched;          // the listing whose sales we listen to
        string otherListings;          // fingerprint of the rest of the shop, to notice a restock
        bool firstCheckAfterLoad;
        bool missingReported;
        int ticks;
        bool hooked;

        public override void BeforeStart()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            hooked = true;

            if (!MyAPIGateway.Session.IsServer)
                return;

            LoadState();
            if (stationId != 0)
            {
                reloads++;
                firstCheckAfterLoad = true;
                SaveState();
                Log("Test continues after loading the world: " + remaining + " x " + itemId + " still wanted.");
            }
        }

        protected override void UnloadData()
        {
            Watch(null);
            if (!hooked)
                return;

            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
        }

        public override void UpdateAfterSimulation()
        {
            if (stationId == 0 || !MyAPIGateway.Session.IsServer || ++ticks < TicksPerCheck)
                return;

            ticks = 0;
            Check();
        }

        // ---------------------------------------------------------------- the experiment

        void Check()
        {
            IMyFactionStation station = FindStation(stationId);
            if (station == null)
            {
                ReportMissing("The test station no longer exists. Use " + ChatCommand + " stop.");
                return;
            }

            string away = IsLoaded(station) ? "" : " (station not loaded)";

            // A restock changes ids or prices of other listings. A sale only changes an amount.
            string others = Fingerprint(station);
            bool restocked = otherListings != null && others != otherListings;
            otherListings = others;
            if (restocked)
            {
                restocks++;
                if (away != "")
                    restocksWhileAway++;
                Announce("The station restocked" + away + ".");
            }

            IMyStoreItem order = FindOrder(station);
            Watch(order);

            if (order == null)
            {
                if (firstCheckAfterLoad)
                    reloadResult = "listing was gone after loading";
                else if (remaining > 0 && !restocked && !missingReported)
                {
                    // It vanished without a restock, so someone sold everything it wanted.
                    salesWithoutEvent++;
                    CountSale(remaining, " (listing vanished, no sale event)");
                }
                firstCheckAfterLoad = false;
                if (remaining > 0)
                    ReportMissing("The station stopped listing " + ShortName(itemId) + away + ". Waiting for it to come back.");
                SaveState();
                return;
            }
            missingReported = false;

            // Sold, but the game did not tell us through OnTransaction.
            if (order.Amount < remaining && order.PricePerUnit == price && !restocked && !firstCheckAfterLoad)
            {
                int sold = remaining - order.Amount;
                salesWithoutEvent++;
                CountSale(sold, " (noticed by counting, no sale event)");
            }

            bool held = order.Amount == remaining && order.PricePerUnit == price;
            if (firstCheckAfterLoad)
            {
                reloadResult = held ? "limit survived by itself" : "limit was lost and put back";
                Announce("After loading the world: " + reloadResult + ".");
                firstCheckAfterLoad = false;
            }

            if (held)
            {
                changeHeld = true;
            }
            else
            {
                string was = order.Amount + " at " + order.PricePerUnit;
                Apply(order);
                bool worked = order.Amount == remaining && order.PricePerUnit == price;
                limitRestored++;
                Announce("The game changed the listing to " + was + away + ". "
                    + (worked ? "Put back to " : "FAILED to put back to ") + remaining + " at " + price + ".");
            }

            SaveState();
        }

        void Start(IMyFactionStation station, IMyStoreItem order)
        {
            stationId = station.Id;
            itemId = KeyOf(order);
            originalAmount = order.Amount;
            originalPrice = order.PricePerUnit;
            remaining = originalAmount / 4;
            price = Math.Max(1, originalPrice / 2);

            changeHeld = false;
            soldUnits = salesWithoutEvent = restocks = restocksWhileAway = limitRestored = reloads = 0;
            reloadResult = "";
            firstCheckAfterLoad = missingReported = false;
            ticks = 0;

            Apply(order);
            Watch(order);
            otherListings = Fingerprint(station);
            SaveState();

            Announce(station.Name + " now buys only " + remaining + " " + ShortName(itemId) + " at " + price
                + " (was " + originalAmount + " at " + originalPrice + "). Open its store and check.");
        }

        string Stop()
        {
            IMyFactionStation station = FindStation(stationId);
            IMyStoreItem order = station == null ? null : FindOrder(station);
            Watch(null);

            if (order != null)
            {
                order.Amount = Math.Max(0, originalAmount - soldUnits);
                order.PricePerUnit = originalPrice;
            }

            stationId = 0;
            SaveState();
            return "Test stopped. " + (order != null
                ? "The listing is back to normal."
                : "The listing is not there right now, so there was nothing to put back.");
        }

        void Apply(IMyStoreItem order)
        {
            order.Amount = remaining;
            order.PricePerUnit = price;
        }

        void Watch(IMyStoreItem order)
        {
            if (ReferenceEquals(order, watched))
                return;
            if (watched != null)
                watched.OnTransaction -= OnSale;
            watched = order;
            if (watched != null)
                watched.OnTransaction += OnSale;
        }

        void OnSale(int sold, int left, long total, long owner, long customer)
        {
            CountSale(sold, " (sale event, game says " + left + " left)");
            SaveState();
        }

        void CountSale(int sold, string how)
        {
            soldUnits += sold;
            remaining = Math.Max(0, remaining - sold);
            Announce("Sold " + sold + " " + ShortName(itemId) + ", " + remaining + " still wanted" + how + ".");
        }

        void ReportMissing(string text)
        {
            if (missingReported)
                return;
            missingReported = true;
            Announce(text);
        }

        // ---------------------------------------------------------------- finding things

        static IMyFactionStation FindStation(long id)
        {
            foreach (var faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    if (station.Id == id)
                        return station;
                }
            }
            return null;
        }

        static IMyFactionStation NearestStation(Vector3D position)
        {
            IMyFactionStation nearest = null;
            double best = double.MaxValue;

            foreach (var faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    double distance = Vector3D.DistanceSquared(position, station.Position);
                    if (distance < best)
                    {
                        best = distance;
                        nearest = station;
                    }
                }
            }
            return nearest;
        }

        IMyStoreItem FindOrder(IMyFactionStation station)
        {
            foreach (IMyStoreItem item in station.StoreItems)
            {
                if (IsOrder(item) && KeyOf(item) == itemId)
                    return item;
            }
            return null;
        }

        // "Order" = the station buys from players.
        static bool IsOrder(IMyStoreItem item)
        {
            return item.StoreItemType == StoreItemTypes.Order && item.ItemType == ItemTypes.PhysicalItem && item.Item.HasValue;
        }

        static List<IMyStoreItem> TestableOrders(IMyFactionStation station)
        {
            var orders = new List<IMyStoreItem>();
            foreach (IMyStoreItem item in station.StoreItems)
            {
                if (IsOrder(item) && item.Amount >= MinimumAmount)
                    orders.Add(item);
            }
            return orders;
        }

        string Fingerprint(IMyFactionStation station)
        {
            var text = new StringBuilder();
            foreach (IMyStoreItem item in station.StoreItems)
            {
                if (IsOrder(item) && KeyOf(item) == itemId)
                    continue;
                // Sold out listings may be dropped at any time, which is not a restock.
                if (item.Amount > 0)
                    text.Append(item.Id).Append(':').Append(item.PricePerUnit).Append(';');
            }
            return text.ToString();
        }

        static bool IsLoaded(IMyFactionStation station)
        {
            return MyAPIGateway.Entities.GetEntityById(station.StationEntityId) != null;
        }

        static string KeyOf(IMyStoreItem item)
        {
            MyDefinitionId id = item.Item.Value;
            return id.ToString();
        }

        static string ShortName(string key)
        {
            return key.Replace("MyObjectBuilder_", "");
        }

        static string Where(IMyFactionStation station)
        {
            MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(station.Position);
            if (planet == null)
                return station.Type + ", no planet nearby";

            double altitude = Vector3D.Distance(station.Position, planet.PositionComp.GetPosition()) - planet.AverageRadius;
            return station.Type + ", closest planet " + planet.Generator.Id.SubtypeName + ", "
                + (altitude / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " km from its surface";
        }

        // ---------------------------------------------------------------- commands

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string arguments = text.Substring(ChatCommand.Length).Trim();

            if (MyAPIGateway.Session.IsServer)
                Show(Execute(arguments, MyAPIGateway.Session.Player));
            else
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(arguments));
        }

        void OnNetworkMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            string text = Encoding.UTF8.GetString(data);

            if (!MyAPIGateway.Session.IsServer)
            {
                if (fromServer)
                    Show(text);
                return;
            }

            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players);
            foreach (IMyPlayer player in players)
            {
                if (player.SteamUserId != sender)
                    continue;
                string answer = Execute(text, player);
                MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes(answer), sender);
                return;
            }
        }

        string Execute(string arguments, IMyPlayer player)
        {
            if (player == null)
                return "No player found.";

            string[] words = arguments.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string command = words.Length == 0 ? "report" : words[0];

            if (command == "report")
                return Report();
            if (command == "list")
                return ListOrders(player);

            if (command != "start" && command != "stop")
                return "Commands: list, start <number>, report, stop";
            if (player.PromoteLevel < MyPromoteLevel.Admin)
                return "Only an admin can start or stop the test.";

            if (command == "stop")
                return stationId == 0 ? "No test is running." : Stop();

            if (stationId != 0)
                return "A test is already running. Use " + ChatCommand + " stop first.";

            IMyFactionStation station = NearestStation(player.GetPosition());
            if (station == null)
                return "This world has no NPC stations. Is the economy turned on?";

            List<IMyStoreItem> orders = TestableOrders(station);
            int number;
            if (words.Length < 2 || !int.TryParse(words[1], out number) || number < 1 || number > orders.Count)
                return "Pick a number from " + ChatCommand + " list, for example " + ChatCommand + " start 1";

            Start(station, orders[number - 1]);
            return "Test started. Use " + ChatCommand + " report to see the results.";
        }

        static string ListOrders(IMyPlayer player)
        {
            IMyFactionStation station = NearestStation(player.GetPosition());
            if (station == null)
                return "This world has no NPC stations. Is the economy turned on?";

            var text = new StringBuilder();
            text.Append(station.Name).Append(" (").Append(Where(station)).Append(")");

            List<IMyStoreItem> orders = TestableOrders(station);
            if (orders.Count == 0)
                text.Append("\nIt is not buying anything right now. Wait for a restock or try another station.");
            for (int i = 0; i < orders.Count; i++)
            {
                text.Append("\n").Append(i + 1).Append(". ").Append(ShortName(KeyOf(orders[i])))
                    .Append(": ").Append(orders[i].Amount).Append(" at ").Append(orders[i].PricePerUnit);
            }
            Log(text.ToString());
            return text.ToString();
        }

        string Report()
        {
            if (stationId == 0)
                return "No test is running. Go near an NPC station and use " + ChatCommand + " list.";

            IMyFactionStation station = FindStation(stationId);
            var text = new StringBuilder();
            text.Append(ShortName(itemId)).Append(": ").Append(remaining).Append(" still wanted at ").Append(price);
            if (station != null)
                text.Append("\nLocation: ").Append(Where(station));

            text.Append("\n1. Change the order: ").Append(changeHeld ? "YES" : "not confirmed yet");
            text.Append("\n2. Sales use up demand: ").Append(soldUnits == 0
                ? "nothing sold yet"
                : soldUnits + " sold, " + salesWithoutEvent + " times without a sale event");
            text.Append("\n3. Restocks: ").Append(restocks).Append(" seen, ").Append(restocksWhileAway)
                .Append(" with the station not loaded");
            text.Append("\n4. Limit put back by the script: ").Append(limitRestored).Append(" times");
            text.Append("\n5. World reload: ").Append(reloads == 0 ? "not tried yet" : reloadResult == "" ? "checking" : reloadResult);
            Log(text.ToString());
            return text.ToString();
        }

        // ---------------------------------------------------------------- output and saving

        // Tells everyone, so both players can follow the test.
        static void Announce(string text)
        {
            Log(text);
            if (MyAPIGateway.Multiplayer.MultiplayerActive)
                MyAPIGateway.Multiplayer.SendMessageToOthers(Channel, Encoding.UTF8.GetBytes(text));
            if (!MyAPIGateway.Utilities.IsDedicated)
                Show(text);
        }

        static void Show(string text)
        {
            MyAPIGateway.Utilities.ShowMessage(ChatName, text);
        }

        static void Log(string text)
        {
            MyLog.Default.WriteLineAndConsole("[StationTest] " + text);
        }

        // Kept in the save, not in a separate file, so loading an older save also loads the older limit.
        void SaveState()
        {
            var ini = new MyIni();
            ini.Set(Section, "Station", stationId);
            ini.Set(Section, "Item", itemId);
            ini.Set(Section, "OriginalAmount", originalAmount);
            ini.Set(Section, "OriginalPrice", originalPrice);
            ini.Set(Section, "Remaining", remaining);
            ini.Set(Section, "Price", price);
            ini.Set(Section, "ChangeHeld", changeHeld);
            ini.Set(Section, "Sold", soldUnits);
            ini.Set(Section, "SalesWithoutEvent", salesWithoutEvent);
            ini.Set(Section, "Restocks", restocks);
            ini.Set(Section, "RestocksAway", restocksWhileAway);
            ini.Set(Section, "LimitRestored", limitRestored);
            ini.Set(Section, "Reloads", reloads);
            MyAPIGateway.Utilities.SetVariable<string>(SaveId, ini.ToString());
        }

        void LoadState()
        {
            string text;
            var ini = new MyIni();
            if (!MyAPIGateway.Utilities.GetVariable<string>(SaveId, out text) || !ini.TryParse(text))
                return;

            stationId = ini.Get(Section, "Station").ToInt64();
            itemId = ini.Get(Section, "Item").ToString();
            originalAmount = ini.Get(Section, "OriginalAmount").ToInt32();
            originalPrice = ini.Get(Section, "OriginalPrice").ToInt32();
            remaining = ini.Get(Section, "Remaining").ToInt32();
            price = ini.Get(Section, "Price").ToInt32();
            changeHeld = ini.Get(Section, "ChangeHeld").ToBoolean();
            soldUnits = ini.Get(Section, "Sold").ToInt32();
            salesWithoutEvent = ini.Get(Section, "SalesWithoutEvent").ToInt32();
            restocks = ini.Get(Section, "Restocks").ToInt32();
            restocksWhileAway = ini.Get(Section, "RestocksAway").ToInt32();
            limitRestored = ini.Get(Section, "LimitRestored").ToInt32();
            reloads = ini.Get(Section, "Reloads").ToInt32();
        }
    }
}
