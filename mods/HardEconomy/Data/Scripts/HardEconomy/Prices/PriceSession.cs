using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // Lets players compare the prices of all stations, in the LCD app PriceApp and with /prices.
    // The chat command is for when they stand at a station, because players cannot use screens there.
    // A player's game asks the server for a PriceBoard only while the player looks at prices.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class PriceSession : MySessionComponentBase
    {
        const string ChatCommand = "/prices";
        const string ChatName = "Prices";
        const ushort Channel = 41881;         // must differ from every other mod
        const int HostileReputation = -500;   // these stations do not trade with the player
        const double SecondsFresh = 60;       // screens that only show prices
        const double SecondsFreshInUse = 10;  // for a click or a command
        const double SecondsPerRequest = 5;   // before asking again when no answer came
        const double SecondsPerAnswer = 3;    // the server ignores a player who asks more often
        const double SecondsWatched = 3;      // after the last time a screen was drawn
        const int MostMatches = 6;
        const int MostStations = 8;           // per item in the window

        // What the marker on the HUD says, empty for none.
        public static string MarkedLabel = "";
        static IMyGps marker;

        static DateTime wantedAt, wantedNowAt;

        readonly Dictionary<ulong, DateTime> answered = new Dictionary<ulong, DateTime>();
        readonly List<PriceBoard.Place> listed = new List<PriceBoard.Place>(); // the numbers in the last window
        readonly StringBuilder received = new StringBuilder();
        bool isServer, hooked;
        int ticks;
        DateTime askedAt;
        string waiting; // a command that needs newer prices first

        // Screens call this while they are visible. inUse is for a click.
        public static void Want(bool inUse)
        {
            wantedAt = DateTime.UtcNow;
            if (inUse)
                wantedNowAt = wantedAt;
        }

        public override void BeforeStart()
        {
            isServer = MyAPIGateway.Session.IsServer;
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            hooked = true;
        }

        protected override void UnloadData()
        {
            PriceBoard.Current = null;
            PriceApp.Forget();
            MarkedLabel = "";
            marker = null;
            wantedAt = wantedNowAt = DateTime.MinValue;
            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
        }

        public override void UpdateAfterSimulation()
        {
            if (++ticks % 15 != 0)
                return;
            DateTime now = DateTime.UtcNow;
            bool inUse = waiting != null || (now - wantedNowAt).TotalSeconds < SecondsWatched;
            if (!inUse && (now - wantedAt).TotalSeconds >= SecondsWatched)
                return;
            if (!IsFresh(inUse ? SecondsFreshInUse : SecondsFresh) && (now - askedAt).TotalSeconds >= SecondsPerRequest)
                Ask();
        }

        static bool IsFresh(double seconds)
        {
            return PriceBoard.Current != null && (DateTime.UtcNow - PriceBoard.Current.Received).TotalSeconds < seconds;
        }

        void Ask()
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            if (player == null)
                return;
            askedAt = DateTime.UtcNow;
            if (!isServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes("prices"));
            else
            {
                PriceBoard board = BoardFor(player);
                if (board == null)
                    return; // still starting
                board.Finish();
                Receive(board);
            }
        }

        void Receive(PriceBoard board)
        {
            PriceBoard.Current = board;
            string command = waiting;
            waiting = null;
            if (command != null)
                Run(command);
        }

        // The server gets a request from a player, a player gets the prices from the server.
        void OnNetworkMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!isServer)
            {
                if (fromServer)
                    ReceivePiece(Encoding.UTF8.GetString(data));
                return;
            }

            DateTime last;
            if (answered.TryGetValue(sender, out last) && (DateTime.UtcNow - last).TotalSeconds < SecondsPerAnswer)
                return;
            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players, player => player.SteamUserId == sender);
            PriceBoard board = players.Count == 0 ? null : BoardFor(players[0]);
            if (board == null)
                return;
            answered[sender] = DateTime.UtcNow;
            List<string> pieces = PriceBoard.Split(board.Write());
            for (int i = 0; i < pieces.Count; i++)
                MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes((i == 0 ? "<" : "-") + (i == pieces.Count - 1 ? ">" : "-") + pieces[i]), sender);
        }

        // Starts with < for the first piece, and has > in the second place for the last. They arrive in order.
        void ReceivePiece(string piece)
        {
            if (piece.Length < 2)
                return;
            if (piece[0] == '<')
                received.Clear();
            received.Append(piece, 2, piece.Length - 2);
            if (piece[1] != '>')
                return;
            PriceBoard board = PriceBoard.Read(received.ToString());
            received.Clear();
            if (board != null)
                Receive(board);
        }

        // Runs on the server.
        static PriceBoard BoardFor(IMyPlayer player)
        {
            StationMarket market = HardEconomySession.Market;
            return market == null ? null : market.Prices(faction =>
                MyAPIGateway.Session.Factions.GetReputationBetweenPlayerAndFaction(player.IdentityId, faction) >= HostileReputation);
        }

        // ---------------------------------------------------------------- marker

        // Shows one station on this player's HUD, instead of the one before. It is not saved.
        public static void Mark(PriceBoard.Place place, string label)
        {
            Unmark();
            marker = MyAPIGateway.Session.GPS.Create(label, "", place.Position, true);
            MyAPIGateway.Session.GPS.AddLocalGps(marker);
            MarkedLabel = label;
        }

        public static void Unmark()
        {
            if (marker != null)
                MyAPIGateway.Session.GPS.RemoveLocalGps(marker);
            marker = null;
            MarkedLabel = "";
        }

        // ---------------------------------------------------------------- chat

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string command = text.Substring(ChatCommand.Length).Trim();
            if (command.Equals("mark", StringComparison.OrdinalIgnoreCase) || command.StartsWith("mark ", StringComparison.OrdinalIgnoreCase))
                MarkListed(command.Substring(4).Trim());
            else if (IsFresh(SecondsFreshInUse))
                Run(command);
            else
            {
                waiting = command;
                Ask();
            }
        }

        void MarkListed(string argument)
        {
            int number;
            if (argument == "")
            {
                Unmark();
                Say("Marker removed.");
            }
            else if (int.TryParse(argument, out number) && number >= 1 && number <= listed.Count)
            {
                Mark(listed[number - 1], listed[number - 1].Name);
                Say(listed[number - 1].Name + " is marked on your HUD.");
            }
            else
                Say("Look up an item first, for example " + ChatCommand + " gold. Then use a number from that list.");
        }

        void Run(string command)
        {
            PriceBoard board = PriceBoard.Current;
            IMyPlayer player = MyAPIGateway.Session.Player;
            if (player == null)
                return;
            if (!board.Enabled)
                Say("Price lists are switched off in this world.");
            else if (board.Places.Count == 0)
                Say("No station trades with you.");
            else if (command == "")
                ShowStation(board, player.GetPosition());
            else
                ShowItems(board, command, player.GetPosition());
        }

        // What the nearest station trades, and which station has a better price.
        void ShowStation(PriceBoard board, Vector3D position)
        {
            PriceBoard.Place here = board.Nearest(position);
            var text = new StringBuilder();
            foreach (bool toSell in new[] { true, false })
            {
                text.Append(toSell ? "THIS STATION BUYS\n" : "\nTHIS STATION SELLS\n");
                foreach (PriceBoard.Item item in board.Items)
                {
                    List<PriceBoard.Listing> listings = toSell ? item.Buyers : item.Sellers;
                    PriceBoard.Listing local = listings.Find(l => l.Place == here);
                    if (local == null)
                        continue;

                    text.Append(item.Name).Append(": ");
                    if (local.Amount > 0)
                        text.Append(PriceBoard.Number(local.Price)).Append(" SC");
                    else
                        text.Append(toSell ? "wants no more for now" : "sold out");

                    PriceBoard.Listing best = PriceBoard.Best(listings, toSell, position);
                    if (best != null && best.Place != here && (local.Amount <= 0 || best.Price != local.Price))
                        text.Append(". Best: ").Append(PriceBoard.Number(best.Price)).Append(" SC at ").Append(best.Place.Name)
                            .Append(", ").Append(PriceBoard.Distance(position, best.Place));
                    else if (best != null)
                        text.Append(" (best price)");
                    text.Append('\n');
                }
            }
            text.Append("\nCompare all stations for one item: ").Append(ChatCommand).Append(" gold");
            ShowWindow(here.Name + ", " + PriceBoard.Distance(position, here), text);
        }

        void ShowItems(PriceBoard board, string name, Vector3D position)
        {
            List<PriceBoard.Item> found = board.Items.FindAll(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (found.Count == 0)
                found = board.Items.FindAll(i => i.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0
                    || i.Id.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (found.Count == 0)
            {
                Say("No station trades '" + name + "'.");
                return;
            }

            listed.Clear();
            var text = new StringBuilder();
            for (int i = 0; i < found.Count && i < MostMatches; i++)
            {
                text.Append(found[i].Name.ToUpperInvariant()).Append('\n');
                ListStations(text, found[i].Buyers, true, position);
                ListStations(text, found[i].Sellers, false, position);
                text.Append('\n');
            }
            if (found.Count > MostMatches)
                text.Append(found.Count - MostMatches).Append(" more items match. Type more of the name to see them.\n");
            text.Append("Show a station on your HUD: ").Append(ChatCommand).Append(" mark 1");
            ShowWindow(found.Count == 1 ? found[0].Name : "Items with '" + name + "'", text);
        }

        void ListStations(StringBuilder text, List<PriceBoard.Listing> listings, bool toSell, Vector3D position)
        {
            if (listings.Count == 0)
                return;
            List<PriceBoard.Listing> open = PriceBoard.Sorted(listings, toSell, position);
            text.Append(toSell ? "You can sell it at" : "You can buy it at").Append(open.Count == 0 ? " no station right now\n" : "\n");
            for (int i = 0; i < open.Count && i < MostStations; i++)
            {
                listed.Add(open[i].Place);
                text.Append("  ").Append(listed.Count).Append(". ").Append(PriceBoard.Number(open[i].Price)).Append(" SC, ")
                    .Append(open[i].Place.Name).Append(", ").Append(PriceBoard.Distance(position, open[i].Place))
                    .Append(toSell ? ", wants " : ", has ").Append(PriceBoard.Number(open[i].Amount));
                if (open[i].Total > open[i].Amount)
                    text.Append(" (and ").Append(PriceBoard.Number(open[i].Total - open[i].Amount)).Append(" more for less)");
                text.Append('\n');
            }
            if (open.Count > MostStations)
                text.Append("  and ").Append(open.Count - MostStations).Append(" more stations\n");
        }

        static void ShowWindow(string about, StringBuilder text)
        {
            MyAPIGateway.Utilities.ShowMissionScreen("Station prices", "", about, text.ToString(), null, "Close");
        }

        static void Say(string text)
        {
            MyAPIGateway.Utilities.ShowMessage(ChatName, text);
        }
    }
}
