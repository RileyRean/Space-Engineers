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
    // Connects the auction rules to the game: money, chat, the auction window and the store listing.
    // Mods cannot add a tab to the store window. Instead, a bid is an item in the Buy tab of every
    // NPC store, and opening a store shows the auction window once per auction.
    // Everything is decided on the server. Clients only send commands and show what comes back.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class AuctionSession : MySessionComponentBase
    {
        const string ChatCommand = "/auction";
        const string ChatName = "Auction";
        const string FileName = "HardEconomyAuctions.ini";
        const string Section = "Auctions";
        const string SaveId = "HardEconomy.Auctions"; // stored inside the save itself
        const string BidItem = "HardEconomyAuctionBid";
        const ushort Channel = 41879;
        const int TicksPerSecond = 60;
        const int SecondsPerSave = 10;
        const int SecondsPerBoard = 10; // corrects the clocks on the LCD screens
        const int FirstAuctionAfter = 300; // seconds, in a world that never had one
        const int RetryAfter = 60;
        const int NearbyStations = 5;
        const double ClaimDistance = 1000;
        const int HostileReputation = -500;
        const double LowestStoreShare = 0.75; // a good reputation can make the store charge less than the listed price
        const char Separator = '\u0001';

        // Settings
        bool enabled = true;
        float hoursBetween = 2f;
        float durationMinutes = 30f;
        float startPriceShare = 0.6f;
        int npcBidders = 2;
        bool windowInStore = true;

        readonly Random random = new Random();
        readonly AuctionWrecks wrecks = new AuctionWrecks();
        AuctionHouse house;

        MyDefinitionId bidItemId;
        readonly List<MyFactionTypeDefinition> stockedTypes = new List<MyFactionTypeDefinition>();
        List<IMyStoreItem> listings = new List<IMyStoreItem>();
        List<IMyStoreItem> foundListings = new List<IMyStoreItem>();
        bool storeEventsWork;
        long listedPrice;

        readonly Dictionary<long, int> windowShown = new Dictionary<long, int>(); // player, lot
        readonly HashSet<long> delivering = new HashSet<long>();

        bool isServer, hooked, ready, greeted, storeOpened;
        int ticks, seconds;
        string sentBoard = "";

        public override void LoadData()
        {
            isServer = MyAPIGateway.Session.IsServer;
            bidItemId = MyDefinitionId.Parse("MyObjectBuilder_PhysicalObject/" + BidItem);
            if (!isServer)
                return;

            LoadConfig();
            if (enabled)
                AddToStores();
        }

        public override void BeforeStart()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            if (!MyAPIGateway.Utilities.IsDedicated)
                MyAPIGateway.Gui.GuiControlCreated += OnScreenOpened;
            hooked = true;

            if (!isServer)
                return;

            house = new AuctionHouse(Pay, Announce, OnWon, random) { SecondsToNext = FirstAuctionAfter };
            string saved;
            if (MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) && !house.Load(saved))
                Log("Could not read the saved auction, starting fresh.");
            if (!enabled)
                house.Cancel(); // gives the money back; ships already won can still be collected

            wrecks.Find(FactionTypes());
            Log("Found " + wrecks.All.Count + " things to auction.");
            ready = true;
        }

        protected override void UnloadData()
        {
            instance = null;
            AuctionBoard.Current = null;
            RemoveFromStores();
            foreach (IMyStoreItem item in listings)
                item.OnTransaction -= OnBidBought;
            listings.Clear();

            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
            if (!MyAPIGateway.Utilities.IsDedicated)
                MyAPIGateway.Gui.GuiControlCreated -= OnScreenOpened;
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
            if (storeOpened)
            {
                storeOpened = false;
                SendCommand("store");
            }

            if (!isServer && AuctionBoard.Current != null)
                AuctionBoard.Current.Tick();
            if (!ready)
                return;

            List<IMyPlayer> players = OnlinePlayers();
            if (enabled && players.Count > 0) // the clock stops while nobody is playing
            {
                TakeBidItems(players); // first, while listedPrice is still what those players paid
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
                UpdateListings();
            }

            seconds++;
            UpdateBoard();
            if (seconds % SecondsPerSave == 0)
                SaveState();
        }

        // Runs for every player, at the moment the game reads the mouse.
        public override void HandleInput()
        {
            // Left click and F already open the panel itself, so the app uses the middle button.
            if (MyAPIGateway.Input != null && MyAPIGateway.Input.IsNewMiddleMousePressed() && AuctionApp.IsAimedAt())
                SendCommand("");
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
            Announce("New auction: " + wreck.Title + " (" + wreck.KindName + ") at " + station.Name + ", starting at "
                + AuctionHouse.Money(house.StartPrice) + ". Type /auction, or open the store at any station.");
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
            if (station != null)
                AddGps(claim.Player, "Auction: collect what you won", station.Position);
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
            UpdateListings();
            SaveState();
            return null;
        }

        string Collect(IMyPlayer player)
        {
            AuctionHouse.Claim claim = house.FindClaim(player.IdentityId);
            if (claim == null)
                return "You have nothing to collect.";
            if (delivering.Contains(player.IdentityId))
                return "It is on its way.";

            IMyFactionStation station = FindStation(claim.StationId);
            AuctionWrecks.Wreck wreck = wrecks.Get(claim.Wreck, claim.Seed);
            if (station == null || wreck == null)
            {
                house.Claims.Remove(claim);
                Pay(claim.Player, claim.Paid);
                SaveState();
                return "The " + (station == null ? "station" : "ship") + " no longer exists, so you got your money back.";
            }

            if (Vector3D.Distance(player.GetPosition(), station.Position) > ClaimDistance)
                return "Go to " + station.Name + " first, then type /auction claim.";

            return Deliver(wreck, station, player, claim);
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
                    Reply(player, Chat("It could not be placed. Please try again."));
                    return;
                }
                if (claim != null)
                    house.Claims.Remove(claim);
                AddGps(id, "Auction: " + wreck.Title, spot.Value);
                Reply(player, Chat(wreck.Title + " is yours. It is outside the safe zone, marked on your HUD."));
                SaveState();
            });

            if (problem != null)
                delivering.Remove(id);
            return problem;
        }

        // ---------------------------------------------------------------- the listing in the store's Buy tab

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

        // Stations pick the item up by themselves the next time they restock.
        void AddToStores()
        {
            foreach (MyFactionTypeDefinition type in FactionTypes())
            {
                if (type.OffersList == null || type.OffersList.Length == 0)
                    continue; // does not run shops
                var offers = new List<SerializableDefinitionId>(type.OffersList);
                offers.Add(bidItemId);
                type.OffersList = offers.ToArray();
                stockedTypes.Add(type);
            }
        }

        // Removes only our own entry, because other code may have changed the list as well.
        void RemoveFromStores()
        {
            foreach (MyFactionTypeDefinition type in stockedTypes)
            {
                var offers = new List<SerializableDefinitionId>(type.OffersList);
                offers.RemoveAll(IsBidItem);
                type.OffersList = offers.ToArray();
            }
            stockedTypes.Clear();
        }

        static bool IsBidItem(SerializableDefinitionId id)
        {
            return ((MyDefinitionId)id).SubtypeName == BidItem;
        }

        void UpdateListings()
        {
            listedPrice = house.Live && house.NextBid <= int.MaxValue ? house.NextBid : 0;
            foundListings.Clear();

            foreach (var faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    foreach (IMyStoreItem item in station.StoreItems)
                    {
                        if (item.StoreItemType != StoreItemTypes.Offer || !item.Item.HasValue || !IsBidItem(item.Item.Value))
                            continue;

                        foundListings.Add(item);
                        int amount = listedPrice > 0 ? 1 : 0;
                        if (item.Amount != amount)
                            item.Amount = amount;
                        if (amount > 0 && item.PricePerUnit != listedPrice)
                            item.PricePerUnit = (int)listedPrice;
                    }
                }
            }

            foreach (IMyStoreItem item in listings)
            {
                if (!foundListings.Contains(item))
                    item.OnTransaction -= OnBidBought;
            }
            foreach (IMyStoreItem item in foundListings)
            {
                if (!listings.Contains(item))
                    item.OnTransaction += OnBidBought;
            }

            var previous = listings;
            listings = foundListings;
            foundListings = previous;
        }

        void OnBidBought(int sold, int left, long total, long owner, long customer)
        {
            storeEventsWork = true;
            StoreBid(customer, total);
        }

        // The store has already taken the money.
        void StoreBid(long customer, long paid)
        {
            IMyPlayer player = FindPlayer(customer);
            string name = player == null ? "Someone" : player.DisplayName;
            // Right after a restock the listing can briefly show the game's own price. That is not a bid.
            string problem = paid < listedPrice * LowestStoreShare
                ? "The store had not updated its price yet. Please bid again."
                : house.Bid(customer, name, listedPrice, paid);
            if (problem != null)
            {
                Pay(customer, paid);
                if (player != null)
                    Reply(player, Chat(problem + " You got your money back."));
            }
            SaveState();
            // The listing itself is updated within a second. Changing it now would interfere with the sale.
        }

        // Bought bids are used up. If the store never reports sales, finding the item is how we notice one.
        void TakeBidItems(List<IMyPlayer> players)
        {
            foreach (IMyPlayer player in players)
            {
                IMyInventory inventory = player.Character == null ? null : player.Character.GetInventory();
                if (inventory == null)
                    continue;

                var amount = inventory.GetItemAmount(bidItemId);
                if ((double)amount <= 0)
                    continue;

                inventory.RemoveItemsOfType(amount, (SerializableDefinitionId)bidItemId, MyItemFlags.None);
                if (!storeEventsWork && listedPrice > 0)
                    StoreBid(player.IdentityId, listedPrice);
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

            if (command == "" || command == "show")
                return Window(player);
            if (command == "hello")
                return Greeting(player);
            if (command == "store")
                return StoreWindow(player);
            if (command == "claim")
                return ChatOrNothing(Collect(player));
            if (command == "bid")
            {
                long amount = house.NextBid;
                if (argument != "" && !long.TryParse(argument.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out amount))
                    return Chat("Type a whole number, for example /auction bid 600000.");
                return ChatOrNothing(Bid(player, amount));
            }

            bool admin = player.PromoteLevel >= MyPromoteLevel.Admin;
            if (admin && command == "start")
            {
                if (!enabled)
                    return Chat("Auctions are switched off in " + FileName + ".");
                if (house.Live)
                    return Chat("An auction is already running. End it with /auction finish.");
                return ChatOrNothing(StartAuction(player, 1));
            }
            if (admin && command == "finish")
            {
                if (!house.Live)
                    return Chat("There is no auction right now.");
                house.Finish();
                SaveState();
                return null;
            }
            if (admin && command == "list")
                return ListWrecks();
            if (admin && command == "wreck")
                return ChatOrNothing(TestWreck(argument, player));

            return Chat("/auction shows the auction, /auction bid <amount> bids, /auction claim collects your ship."
                + (admin ? "\nAdmin: /auction start, /auction finish, /auction list, /auction wreck <number>." : ""));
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
            return WindowMessage("Wreck auction", wrecks.All.Count + " possible lots. Some may turn out to be unsuitable.", text.ToString(), "Close", "");
        }

        // ---------------------------------------------------------------- what players see

        string Greeting(IMyPlayer player)
        {
            if (house.FindClaim(player.IdentityId) != null)
                return Chat("You won an auction. Type /auction to see where to collect it.");
            return house.Live ? Chat("An auction is running: " + house.WreckTitle + ". Type /auction to see it.") : null;
        }

        // Once per auction, so it does not get in the way of normal shopping.
        string StoreWindow(IMyPlayer player)
        {
            int shown;
            windowShown.TryGetValue(player.IdentityId, out shown);
            if (!windowInStore || !house.Live || shown == house.Lot)
                return null;
            return Window(player);
        }

        string Window(IMyPlayer player)
        {
            AuctionHouse.Claim claim = house.FindClaim(player.IdentityId);
            if (claim != null)
            {
                AuctionWrecks.Wreck won = wrecks.Get(claim.Wreck, claim.Seed);
                IMyFactionStation place = FindStation(claim.StationId);
                return WindowMessage("Wreck auction", "You won " + (won == null ? "the auction" : won.Title),
                    "Collect it at " + (place == null ? "the station" : place.Name + ", " + DistanceTo(place, player)) + ".\n\n"
                    + "It appears just outside the station's safe zone. You can bid again once you have it.",
                    "Collect", "claim");
            }

            if (!house.Live)
                return WindowMessage("Wreck auction", "No auction right now",
                    enabled ? "The next one starts in about " + Minutes(house.SecondsToNext) + "." : "Auctions are switched off in this world.", "Close", "");

            windowShown[player.IdentityId] = house.Lot;
            AuctionWrecks.Wreck wreck = wrecks.Get(house.Wreck, house.Seed);
            IMyFactionStation station = FindStation(house.StationId);
            bool leading = house.Leader == player.IdentityId;

            var text = new StringBuilder();
            if (wreck != null)
            {
                text.Append(wreck.KindName.Substring(0, 1).ToUpperInvariant()).Append(wreck.KindName.Substring(1)).Append(".\n").Append(wreck.Details).Append(".\n");
                if (wreck.Kind != AuctionWrecks.Kind.Crate)
                    text.Append(wreck.Cockpit ? "" : "It has no cockpit.\n").Append("Sold as found. Cargo is not included.\n");
                text.Append('\n');
            }
            text.Append(house.HighBid == 0
                ? "No bids yet.\n"
                : "Highest bid: " + AuctionHouse.Money(house.HighBid) + " by " + (leading ? "you" : house.LeaderName) + "\n");
            text.Append("Next bid: ").Append(AuctionHouse.Money(house.NextBid)).Append('\n');
            text.Append("Time left: ").Append(Minutes(house.SecondsLeft)).Append('\n');
            if (station != null)
                text.Append("Collect at: ").Append(station.Name).Append(", ").Append(DistanceTo(station, player)).Append('\n');
            text.Append("\nYour money is taken when you bid and comes back if you are outbid.\n")
                .Append("You can also bid in any station's store, in the Buy tab, or type /auction bid <amount>.");

            // The amount is part of the button's command, so a price that changed meanwhile is never accepted by accident.
            return leading
                ? WindowMessage("Wreck auction", house.WreckTitle, text.ToString(), "Close", "")
                : WindowMessage("Wreck auction", house.WreckTitle, text.ToString(),
                    "Bid " + AuctionHouse.Money(house.NextBid), "bid " + house.NextBid.ToString(CultureInfo.InvariantCulture));
        }

        static string DistanceTo(IMyFactionStation station, IMyPlayer player)
        {
            double km = Vector3D.Distance(station.Position, player.GetPosition()) / 1000;
            return km.ToString(km < 100 ? "0.0" : "#,0", CultureInfo.InvariantCulture) + " km away";
        }

        static string Minutes(int seconds)
        {
            return seconds < 60 ? "1 minute" : (seconds + 59) / 60 + " minutes";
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

        static string WindowMessage(string title, string heading, string text, string button, string command)
        {
            return "W" + string.Join(Separator.ToString(), title, heading, text, button, command);
        }

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            SendCommand(text.Substring(ChatCommand.Length).Trim());
        }

        // Runs on clients. The type name is all a mod can see of the game's own windows.
        void OnScreenOpened(object screen)
        {
            if (screen.GetType().Name.Contains("Store"))
                storeOpened = true;
        }

        void SendCommand(string text)
        {
            if (!isServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(text == "" ? "show" : text)); // never an empty message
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

        static void Announce(string text)
        {
            Log(text);
            MyAPIGateway.Multiplayer.SendMessageToOthers(Channel, Encoding.UTF8.GetBytes(Chat(text)));
            if (!MyAPIGateway.Utilities.IsDedicated)
                Show(Chat(text));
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
            if (message[0] != 'W')
            {
                MyAPIGateway.Utilities.ShowMessage(ChatName, body);
                return;
            }

            string[] parts = body.Split(Separator);
            if (parts.Length != 5)
                return;
            string command = parts[4];
            MyAPIGateway.Utilities.ShowMissionScreen(parts[0], "", parts[1], parts[2], result =>
            {
                if (result == ResultEnum.OK && command != "" && instance != null)
                    instance.SendCommand(command);
            }, parts[3]);
        }

        static AuctionSession instance;

        public AuctionSession()
        {
            instance = this;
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
                windowInStore = ini.Get(Section, "WindowInStore").ToBoolean(windowInStore);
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
            ini.Set(Section, "WindowInStore", windowInStore);
            ini.SetComment(Section, "WindowInStore", "Show the auction window when you open a store, once per auction.");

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
