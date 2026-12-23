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
using VRageMath;

namespace HardEconomy
{
    // Connects the auction rules to the game: money, stations, chat and the LCD app.
    // Players see and bid on auctions only on LCD screens, in AuctionApp. Chat is for messages about
    // their own bids and wins, and for the admin commands.
    // Everything is decided on the server. Clients only send commands and show what comes back.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class AuctionSession : MySessionComponentBase
    {
        const string ChatCommand = "/auction";
        const string ChatName = "Auction";
        const string FileName = "HardEconomyAuctions.ini";
        const string Section = "Auctions";
        const string SaveId = "HardEconomy.Auctions"; // stored inside the save itself
        const string OldBidItem = "HardEconomyAuctionBid"; // sold in stores by earlier versions
        const ushort Channel = 41879;
        const int TicksPerSecond = 60;
        const int SecondsPerSave = 10;
        const int SecondsPerBoard = 10; // corrects the clocks on the LCD screens
        const int FirstAuctionAfter = 300; // seconds, in a world that never had one
        const int RetryAfter = 60;
        const int NearbyStations = 5;
        const double ClaimDistance = 1000;
        const int HostileReputation = -500;
        const int SecondsPerDelivery = 15; // between attempts to place a ship
        const int MostAttempts = 10;       // then the winner gets the money back
        const string LcdHint = "Auctions are on LCD screens. Set a screen's Content to Apps and pick Vrakro wreck auctions.";
        const char Separator = '\u0001';

        // Settings
        bool enabled = true;
        float hoursBetween = 2f;
        float durationMinutes = 30f;
        float startPriceShare = 0.6f;
        int npcBidders = 2;

        readonly Random random = new Random();
        readonly AuctionWrecks wrecks = new AuctionWrecks();
        AuctionHouse house;

        readonly HashSet<long> delivering = new HashSet<long>();
        readonly Dictionary<long, int> attempts = new Dictionary<long, int>(); // player, failed deliveries

        bool isServer, hooked, ready, greeted;
        int ticks, seconds;
        string sentBoard = "";

        public override void LoadData()
        {
            isServer = MyAPIGateway.Session.IsServer;
            if (isServer)
                LoadConfig();
        }

        public override void BeforeStart()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            hooked = true;

            if (!isServer)
                return;

            house = new AuctionHouse(Pay, Notify, OnWon, random) { SecondsToNext = FirstAuctionAfter };
            string saved;
            if (MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) && !house.Load(saved))
                Log("Could not read the saved auction, starting fresh.");
            if (!enabled)
                house.Cancel(); // gives the money back; ships already won are still delivered

            wrecks.Find(FactionTypes());
            Log("Found " + wrecks.All.Count + " things to auction.");
            ready = true;
        }

        protected override void UnloadData()
        {
            AuctionBoard.Current = null;
            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
        }

        public override void SaveData()
        {
            SaveState();
        }

        void SaveState()
        {
            if (ready)
                MyAPIGateway.Utilities.SetVariable<string>(SaveId, house.Save());
        }

        public override void UpdateAfterSimulation()
        {
            if (++ticks < TicksPerSecond)
                return;
            ticks = 0;

            if (!greeted && MyAPIGateway.Session.Player != null)
            {
                greeted = true;
                SendCommand("hello");
            }
            if (!isServer && AuctionBoard.Current != null)
                AuctionBoard.Current.Tick();
            if (!ready)
                return;

            List<IMyPlayer> players = OnlinePlayers();
            if (enabled && players.Count > 0) // the clock stops while nobody is playing
            {
                house.Tick();
                if (!house.Live && house.SecondsToNext <= 0)
                {
                    string problem = StartAuction(players[random.Next(players.Count)], NearbyStations);
                    if (problem != null)
                    {
                        Log("No auction: " + problem);
                        house.SecondsToNext = RetryAfter;
                    }
                }
            }

            seconds++;
            if (seconds % SecondsPerDelivery == 0)
                DeliverNearby(players);
            if (seconds == 1 || seconds % SecondsPerSave == 0)
                RemoveOldBidItems(players);
            UpdateBoard();
            if (seconds % SecondsPerSave == 0)
                SaveState();
        }

        // Runs for every player, at the moment the game reads the mouse.
        public override void HandleInput()
        {
            string bid = AuctionApp.ReadClick();
            if (bid != null)
                SendCommand(bid);
        }

        // ---------------------------------------------------------------- running auctions

        string StartAuction(IMyPlayer near, int choices)
        {
            List<IMyFactionStation> stations = StationsNear(near);
            if (stations.Count == 0)
                return "found no friendly or neutral station.";

            IMyFactionStation station = stations[random.Next(Math.Min(choices, stations.Count))];
            AuctionWrecks.Wreck wreck = wrecks.Pick(station, random);
            if (wreck == null)
                return "found nothing to auction.";

            house.Start(wreck.Prefab, wreck.Seed, wreck.Title, station.Id, StartPriceOf(wreck), (int)(durationMinutes * 60), npcBidders);
            house.SecondsToNext = (int)(hoursBetween * 3600);
            Log("New auction: " + wreck.Title + " (" + wreck.KindName + ") at " + station.Name + ", starting at " + AuctionHouse.Money(house.StartPrice) + ".");
            SaveState();
            return null;
        }

        // A share of what a shop charges for the same parts, but always above what those parts could sell for.
        // Crates hold goods that are ready to use, so they are never cheaper than in a shop.
        long StartPriceOf(AuctionWrecks.Wreck wreck)
        {
            double shop = 0, bestSale = 0;
            foreach (MyFactionTypeDefinition type in FactionTypes())
            {
                shop = Math.Max(shop, type.OfferPriceStartingMultiplier);
                // Twice the starting price covers places where a scarce item pays extra.
                bestSale = Math.Max(bestSale, Math.Max(type.OrderPriceOverMinimumMultiplier, 2 * type.OrderPriceStartingMultiplier));
            }
            double share = wreck.Kind == AuctionWrecks.Kind.Crate ? Math.Max(1, startPriceShare) : startPriceShare;
            return (long)(wreck.PartsValue * Math.Max(shop * share, bestSale * 1.25));
        }

        static void Pay(long player, long amount)
        {
            MyAPIGateway.Players.RequestChangeBalance(player, amount);
        }

        void OnWon(AuctionHouse.Claim claim)
        {
            IMyFactionStation station = FindStation(claim.StationId);
            AuctionWrecks.Wreck wreck = wrecks.Get(claim.Wreck, claim.Seed);
            string name = wreck == null ? "the auction" : wreck.Title;
            Notify(claim.Player, "You won " + name + " for " + AuctionHouse.Money(house.HighBid) + "!"
                + (station == null ? "" : " Fly to " + station.Name + ", marked on your HUD. It is placed there when you arrive."));
            if (station != null)
                AddGps(claim.Player, "Auction: pick up " + name, station.Position);
            SaveState();
        }

        string Bid(IMyPlayer player, long amount)
        {
            long balance;
            if (!player.TryGetBalanceInfo(out balance) || balance < amount)
                return "You need " + AuctionHouse.Money(amount) + " for that bid.";

            string problem = house.Bid(player.IdentityId, player.DisplayName, amount, amount);
            if (problem != null)
                return problem;

            Pay(player.IdentityId, -amount);
            SaveState();
            return null;
        }

        // What a player won appears by itself when they come to the station. They could not use a screen there.
        void DeliverNearby(List<IMyPlayer> players)
        {
            foreach (IMyPlayer player in players)
            {
                AuctionHouse.Claim claim = house.FindClaim(player.IdentityId);
                if (claim == null || player.Character == null || delivering.Contains(player.IdentityId))
                    continue;

                IMyFactionStation station = FindStation(claim.StationId);
                AuctionWrecks.Wreck wreck = wrecks.Get(claim.Wreck, claim.Seed);
                if (station == null || wreck == null)
                    Refund(claim, "The " + (station == null ? "station" : "ship") + " you won at an auction no longer exists.");
                else if (Vector3D.Distance(player.GetPosition(), station.Position) <= ClaimDistance)
                {
                    string problem = Deliver(wreck, station, player, claim);
                    if (problem != null)
                        DeliveryFailed(claim, problem);
                }
            }
        }

        void DeliveryFailed(AuctionHouse.Claim claim, string problem)
        {
            int failed;
            attempts.TryGetValue(claim.Player, out failed);
            attempts[claim.Player] = ++failed;
            if (failed >= MostAttempts)
                Refund(claim, "What you won could not be placed.");
            else if (failed == 1)
                Notify(claim.Player, problem + " Stay near the station, it is tried again every few seconds.");
        }

        void Refund(AuctionHouse.Claim claim, string reason)
        {
            attempts.Remove(claim.Player);
            house.Claims.Remove(claim);
            Pay(claim.Player, claim.Paid);
            Notify(claim.Player, reason + " You got your money back.");
            SaveState();
        }

        // claim is null for the admin test command.
        string Deliver(AuctionWrecks.Wreck wreck, IMyFactionStation station, IMyPlayer player, AuctionHouse.Claim claim)
        {
            long id = player.IdentityId;
            delivering.Add(id);
            string problem = wrecks.Place(wreck, station, player, spot =>
            {
                delivering.Remove(id);
                if (!spot.HasValue)
                {
                    if (claim != null)
                        DeliveryFailed(claim, "It could not be placed.");
                    else
                        Reply(player, Chat("It could not be placed. Please try again."));
                    return;
                }
                if (claim != null)
                    house.Claims.Remove(claim);
                attempts.Remove(id);
                AddGps(id, "Auction: " + wreck.Title, spot.Value);
                Reply(player, Chat(wreck.Title + " is yours. It is outside the safe zone, marked on your HUD."));
                SaveState();
            });

            if (problem != null)
                delivering.Remove(id);
            return problem;
        }

        internal static List<MyFactionTypeDefinition> FactionTypes()
        {
            var types = new List<MyFactionTypeDefinition>();
            foreach (var definition in MyDefinitionManager.Static.GetAllDefinitions())
            {
                var type = definition as MyFactionTypeDefinition;
                if (type != null)
                    types.Add(type);
            }
            var typed = MyDefinitionManager.Static.GetAllDefinitions<MyFactionTypeDefinition>();
            if (typed != null)
            {
                foreach (MyFactionTypeDefinition type in typed)
                {
                    if (!types.Contains(type))
                        types.Add(type);
                }
            }
            return types;
        }

        // Earlier versions sold bids in the stores' Buy tab. Stations drop the item when they restock. Until then it is sold out.
        void RemoveOldBidItems(List<IMyPlayer> players)
        {
            foreach (var faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    foreach (IMyStoreItem item in station.StoreItems)
                    {
                        if (item.Amount > 0 && item.Item.HasValue && ((MyDefinitionId)item.Item.Value).SubtypeName == OldBidItem)
                            item.Amount = 0;
                    }
                }
            }

            MyDefinitionId id = MyDefinitionId.Parse("MyObjectBuilder_PhysicalObject/" + OldBidItem);
            foreach (IMyPlayer player in players)
            {
                IMyInventory inventory = player.Character == null ? null : player.Character.GetInventory();
                if (inventory == null)
                    continue;
                var amount = inventory.GetItemAmount(id);
                if ((double)amount > 0)
                    inventory.RemoveItemsOfType(amount, (SerializableDefinitionId)id, MyItemFlags.None);
            }
        }

        // ---------------------------------------------------------------- the LCD app

        void UpdateBoard()
        {
            var board = new AuctionBoard
            {
                Enabled = enabled,
                Live = house.Live,
                LastSale = house.LastSale,
                SecondsLeft = house.SecondsLeft,
                SecondsToNext = Math.Max(0, house.SecondsToNext)
            };
            foreach (AuctionHouse.Claim claim in house.Claims)
                board.Winners.Add(claim.Player);

            if (house.Live)
            {
                board.Title = house.WreckTitle;
                board.HighBid = house.HighBid;
                board.NextBid = house.NextBid;
                board.Leader = house.Leader;
                board.LeaderName = house.LeaderName;
                board.Duration = (int)(durationMinutes * 60);

                AuctionWrecks.Wreck wreck = wrecks.Get(house.Wreck, house.Seed);
                if (wreck != null)
                {
                    board.Details = wreck.Details;
                    board.Kind = wreck.KindName + (wreck.Cockpit || wreck.Kind == AuctionWrecks.Kind.Crate ? "" : ", no cockpit");
                }
                IMyFactionStation station = FindStation(house.StationId);
                if (station != null)
                {
                    board.StationName = station.Name;
                    board.X = station.Position.X;
                    board.Y = station.Position.Y;
                    board.Z = station.Position.Z;
                }
            }
            AuctionBoard.Current = board;

            string content = board.WithoutClocks(Separator);
            if (content == sentBoard && seconds % SecondsPerBoard != 0)
                return;
            sentBoard = content;
            MyAPIGateway.Multiplayer.SendMessageToOthers(Channel, Encoding.UTF8.GetBytes("B" + board.Write(Separator)));
        }

        // ---------------------------------------------------------------- finding things

        static List<IMyPlayer> OnlinePlayers()
        {
            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players, p => !p.IsBot);
            return players;
        }

        static IMyPlayer FindPlayer(long identity)
        {
            foreach (IMyPlayer player in OnlinePlayers())
            {
                if (player.IdentityId == identity)
                    return player;
            }
            return null;
        }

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

        // Nearest first, without stations that would shoot or refuse the player.
        static List<IMyFactionStation> StationsNear(IMyPlayer player)
        {
            var stations = new List<IMyFactionStation>();
            foreach (var faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                if (MyAPIGateway.Session.Factions.GetReputationBetweenPlayerAndFaction(player.IdentityId, faction.FactionId) < HostileReputation)
                    continue;
                foreach (IMyFactionStation station in faction.Stations)
                    stations.Add(station);
            }

            Vector3D position = player.GetPosition();
            stations.Sort((a, b) => Vector3D.DistanceSquared(a.Position, position).CompareTo(Vector3D.DistanceSquared(b.Position, position)));
            return stations;
        }

        static void AddGps(long player, string name, Vector3D position)
        {
            IMyGps gps = MyAPIGateway.Session.GPS.Create(name, "", position, true);
            MyAPIGateway.Session.GPS.AddGps(player, gps);
        }

        // ---------------------------------------------------------------- commands

        // Returns what to show the player, or null for nothing.
        string Execute(string text, IMyPlayer player)
        {
            if (!ready)
                return null;

            string[] words = text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string command = words.Length == 0 ? "" : words[0];
            string argument = words.Length < 2 ? "" : words[1];

            if (command == "hello")
                return Greeting(player);
            if (command == "bid") // sent by the LCD app
            {
                long amount;
                return long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out amount) ? ChatOrNothing(Bid(player, amount)) : null;
            }

            bool admin = player.PromoteLevel >= MyPromoteLevel.Admin;
            if (admin && command == "start")
            {
                if (!enabled)
                    return Chat("Auctions are switched off in " + FileName + ".");
                if (house.Live)
                    return Chat("An auction is already running. End it with /auction finish.");
                return Chat(StartAuction(player, 1) ?? "Started: " + house.WreckTitle + ". Look at an LCD with the Vrakro app.");
            }
            if (admin && command == "finish")
            {
                if (!house.Live)
                    return Chat("There is no auction right now.");
                house.Finish();
                SaveState();
                return Chat("Ended. " + house.LastSale + ".");
            }
            if (admin && command == "list")
                return ListWrecks();
            if (admin && command == "wreck")
                return ChatOrNothing(TestWreck(argument, player));

            return Chat(LcdHint + (admin ? "\nAdmin: /auction start, /auction finish, /auction list, /auction wreck <number>." : ""));
        }

        string TestWreck(string argument, IMyPlayer player)
        {
            List<IMyFactionStation> stations = StationsNear(player);
            if (stations.Count == 0)
                return "Found no friendly or neutral station.";
            if (Vector3D.Distance(player.GetPosition(), stations[0].Position) > ClaimDistance)
                return "Go to a station first. The nearest one is " + stations[0].Name + ".";

            int number;
            AuctionWrecks.Wreck wreck = int.TryParse(argument, out number) && number >= 1 && number <= wrecks.All.Count
                ? wrecks.Test(wrecks.All[number - 1], random)
                : wrecks.Pick(stations[0], random);
            return wreck == null ? "That one cannot be auctioned. It is a building, too big, or made of separate pieces." : Deliver(wreck, stations[0], player, null);
        }

        string ListWrecks()
        {
            var text = new StringBuilder();
            for (int i = 0; i < wrecks.All.Count; i++)
            {
                AuctionWrecks.Source source = wrecks.All[i];
                text.Append(i + 1).Append(". ").Append(AuctionWrecks.TitleOf(source.Prefab)).Append(" (").Append(AuctionWrecks.NameOf(source.Kind)).Append(")\n");
            }
            return "W" + text;
        }

        // ---------------------------------------------------------------- what players see

        string Greeting(IMyPlayer player)
        {
            string missed = house.TakeNews(player.IdentityId);
            if (missed != null)
                return Chat(missed);

            AuctionHouse.Claim claim = house.FindClaim(player.IdentityId);
            IMyFactionStation station = claim == null ? null : FindStation(claim.StationId);
            return station == null ? null : Chat("What you won at an auction waits at " + station.Name + ". It is placed there when you arrive.");
        }

        // About a player's own bids and wins. Kept for later when they are not playing.
        void Notify(long identity, string text)
        {
            IMyPlayer player = FindPlayer(identity);
            if (player != null)
                Reply(player, Chat(text));
            else
                house.AddNews(identity, text);
        }

        // ---------------------------------------------------------------- messages between server and players

        static string Chat(string text)
        {
            return "C" + text;
        }

        static string ChatOrNothing(string text)
        {
            return text == null ? null : Chat(text);
        }

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string command = text.Substring(ChatCommand.Length).Trim();
            // Bids only come from the LCD app.
            SendCommand(command.StartsWith("bid", StringComparison.OrdinalIgnoreCase) ? "help" : command);
        }

        void SendCommand(string text)
        {
            if (!isServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(text == "" ? "help" : text)); // never an empty message
            else if (MyAPIGateway.Session.Player != null)
                Show(Execute(text, MyAPIGateway.Session.Player));
        }

        void OnNetworkMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            string text = Encoding.UTF8.GetString(data);
            if (!isServer)
            {
                if (fromServer)
                    Show(text);
                return;
            }

            foreach (IMyPlayer player in OnlinePlayers())
            {
                if (player.SteamUserId == sender)
                {
                    Reply(player, Execute(text, player));
                    return;
                }
            }
        }

        static void Reply(IMyPlayer player, string message)
        {
            if (message == null)
                return;
            IMyPlayer local = MyAPIGateway.Session.Player;
            if (local != null && local.IdentityId == player.IdentityId)
                Show(message);
            else
                MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes(message), player.SteamUserId);
        }

        static void Show(string message)
        {
            if (string.IsNullOrEmpty(message))
                return;

            string body = message.Substring(1);
            if (message[0] == 'B')
            {
                AuctionBoard.Current = AuctionBoard.Read(body, Separator) ?? AuctionBoard.Current;
                return;
            }
            if (message[0] == 'W')
                MyAPIGateway.Utilities.ShowMissionScreen("Wreck auction", "", "Everything that can come up", body, null, "Close");
            else
                MyAPIGateway.Utilities.ShowMessage(ChatName, body);
        }

        // ---------------------------------------------------------------- settings

        void LoadConfig()
        {
            // While a brand new world is being created, world storage can point into the game's own folder.
            string savePath = MyAPIGateway.Session.CurrentPath;
            string gamePath = MyAPIGateway.Utilities.GamePaths.ContentPath;
            if (savePath == null || gamePath == null || savePath.StartsWith(gamePath))
                return;

            var ini = new MyIni();
            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(AuctionSession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(AuctionSession)))
                    text = file.ReadToEnd();

                MyIniParseResult result;
                if (!ini.TryParse(text, out result))
                {
                    // Leave the file alone so the typo can be fixed.
                    MyDefinitionErrors.Add((MyModContext)ModContext, "Could not read " + FileName + ", using the defaults. " + result,
                        TErrorSeverity.Warning, true);
                    return;
                }

                enabled = ini.Get(Section, "Enabled").ToBoolean(enabled);
                hoursBetween = Clamp(ini.Get(Section, "HoursBetween").ToSingle(hoursBetween), 0.1f, 1000f);
                durationMinutes = Clamp(ini.Get(Section, "DurationMinutes").ToSingle(durationMinutes), 1f, 1440f);
                startPriceShare = Clamp(ini.Get(Section, "StartPriceShare").ToSingle(startPriceShare), 0f, 100f);
                npcBidders = (int)Clamp(ini.Get(Section, "NpcBidders").ToInt32(npcBidders), 0, 4);
            }

            ini.Clear();
            ini.Set(Section, "Enabled", enabled);
            ini.SetComment(Section, "Enabled", "Wreck auctions on or off. Reload the world after changing anything here.");
            ini.Set(Section, "HoursBetween", hoursBetween);
            ini.SetComment(Section, "HoursBetween", "Hours of play from the start of one auction to the start of the next.");
            ini.Set(Section, "DurationMinutes", durationMinutes);
            ini.Set(Section, "StartPriceShare", startPriceShare);
            ini.SetComment(Section, "StartPriceShare",
                "Starting price compared with what shops charge for the parts left in the ship. 0.6 = 60%.\n"
                + "Crates never start below the shop price.\n"
                + "It never drops below what those parts could be sold for.");
            ini.Set(Section, "NpcBidders", npcBidders);
            ini.SetComment(Section, "NpcBidders", "The most NPCs that can bid in one auction, 0 to 4.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(AuctionSession)))
                file.Write(ini.ToString());
        }

        static float Clamp(float value, float min, float max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        static void Log(string text)
        {
            MyLog.Default.WriteLineAndConsole("[HardEconomy auctions] " + text);
        }
    }
}
