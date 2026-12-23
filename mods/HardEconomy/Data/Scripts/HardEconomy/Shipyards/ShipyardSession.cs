using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Utils;
using VRageMath;

namespace HardEconomy
{
    // Connects the shipyards to the game: settings, chat and saving. The ships are normal listings in the
    // station's store, so the game itself takes the money and delivers them. Only the server changes anything.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class ShipyardSession : MySessionComponentBase
    {
        const string ChatCommand = "/shipyard";
        const string ChatName = "Shipyards";
        const string FileName = "HardEconomyShipyards.ini";
        const string Section = "Shipyards";
        const string SaveId = "HardEconomy.Shipyards"; // stored inside the save itself, must be unique
        const ushort Channel = 41880;                  // must differ from every other mod
        const int TicksPerSecond = 60;
        const int TicksPerShip = 20;     // how often a ship file is read after loading the world
        const int SecondsPerChoice = 10;
        const int SecondsPerSave = 60;
        const int ShownShipyards = 3;
        const double NearStation = 1000; // metres

        // Settings
        bool enabled = true;
        string stationTypes = "Builder,Military,Pirate";
        int stockSize = 40;
        float stockHours = 8f;
        float soldHours = 24f;
        int mostBlocks = 2500;
        string leaveOut = "";

        ShipCatalog catalog;
        ShipyardList shipyards;
        bool isServer, hooked, logged;
        int ticks, seconds;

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

            catalog = new ShipCatalog(AuctionSession.FactionTypes(), Split(leaveOut), mostBlocks);
            shipyards = new ShipyardList(catalog, Split(stationTypes), stockSize, stockHours, soldHours, new Random());
            string saved;
            if (MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) && saved != null)
                shipyards.Load(saved);
            shipyards.ChooseStations();

            if (enabled)
                return;
            shipyards.ClearAll();
            Save();
            shipyards = null;
        }

        protected override void UnloadData()
        {
            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
        }

        public override void SaveData()
        {
            Save();
        }

        void Save()
        {
            if (shipyards != null)
                MyAPIGateway.Utilities.SetVariable<string>(SaveId, shipyards.Save());
        }

        public override void UpdateAfterSimulation()
        {
            if (shipyards == null)
                return;

            ticks++;
            if (ticks % TicksPerShip == 0)
                catalog.ReadNext();
            if (ticks % TicksPerSecond != 0)
                return;

            if (catalog.Ready && !logged)
            {
                logged = true;
                Log("Shipyards can sell " + catalog.Ships.Count + " ships. Skipped:\n" + string.Join("\n", catalog.Skipped));
            }

            seconds++;
            if (seconds % SecondsPerChoice == 0)
                shipyards.ChooseStations();
            shipyards.Update(1 / 3600.0);
            if (seconds % SecondsPerSave == 0)
                Save();
        }

        // ---------------------------------------------------------------- commands

        string Execute(string text, IMyPlayer player)
        {
            if (shipyards == null)
                return "Shipyards are switched off in " + FileName + ".";

            string command = text.Trim().ToLowerInvariant();
            int number;
            if (command == "")
                return ShowNearest(player, 1);
            if (int.TryParse(command, out number))
                return ShowNearest(player, number);

            if (player.PromoteLevel < MyPromoteLevel.Admin)
                return "/shipyard shows the nearest shipyards and marks the first. /shipyard 2 marks the second.";
            if (command == "here")
                return Toggle(player);
            if (command == "restock")
                return Restock(player);
            if (command == "report")
                return Report();
            return "/shipyard, /shipyard <number>\nAdmin: /shipyard here makes the station you are at a shipyard, or stops it. "
                + "/shipyard restock changes all its ships. /shipyard report shows counters.";
        }

        List<ShipyardList.Yard> Nearest(IMyPlayer player)
        {
            var found = new List<ShipyardList.Yard>(shipyards.Active);
            Vector3D position = player.GetPosition();
            found.Sort((a, b) => Vector3D.DistanceSquared(a.Station.Position, position).CompareTo(Vector3D.DistanceSquared(b.Station.Position, position)));
            return found;
        }

        string ShowNearest(IMyPlayer player, int marked)
        {
            List<ShipyardList.Yard> found = Nearest(player);
            if (found.Count == 0)
                return "There are no shipyards in this world.";

            var text = new StringBuilder("Nearest shipyards:");
            for (int i = 0; i < found.Count && i < ShownShipyards; i++)
            {
                IMyFactionStation station = found[i].Station;
                text.Append('\n').Append(i + 1).Append(". ").Append(station.Name)
                    .Append(station.Type == MyStationTypeEnum.Outpost ? " (on the ground), " : " (in space), ")
                    .Append((Vector3D.Distance(station.Position, player.GetPosition()) / 1000).ToString("0.0")).Append(" km");
            }
            if (marked >= 1 && marked <= Math.Min(found.Count, ShownShipyards))
            {
                IMyFactionStation station = found[marked - 1].Station;
                Mark(player.IdentityId, "Shipyard: " + station.Name, station.Position);
                text.Append("\nNumber ").Append(marked).Append(" is marked on your HUD.");
            }
            return text.ToString();
        }

        static void Mark(long player, string name, Vector3D position)
        {
            foreach (IMyGps known in MyAPIGateway.Session.GPS.GetGpsList(player))
            {
                if (known.Name == name)
                    return;
            }
            MyAPIGateway.Session.GPS.AddGps(player, MyAPIGateway.Session.GPS.Create(name, "Sells many more ships than other stations.", position, true));
        }

        string Toggle(IMyPlayer player)
        {
            IMyFactionStation nearest = null;
            double best = NearStation;
            foreach (IMyFaction faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation station in faction.Stations)
                {
                    double distance = Vector3D.Distance(station.Position, player.GetPosition());
                    if (distance > best)
                        continue;
                    best = distance;
                    nearest = station;
                }
            }
            if (nearest == null)
                return "Go to a station first.";
            bool active = shipyards.Toggle(nearest);
            Save();
            if (!active)
                return nearest.Name + " is no longer a shipyard.";
            return nearest.Name + " is a shipyard now. " + (catalog.Ready ? "Its ships are ready in a few seconds." : Reading());
        }

        string Restock(IMyPlayer player)
        {
            List<ShipyardList.Yard> found = Nearest(player);
            if (found.Count == 0 || Vector3D.Distance(found[0].Station.Position, player.GetPosition()) > NearStation)
                return "Go to a shipyard first.";
            shipyards.Restock(found[0]);
            Save();
            return "New ships are ready in a few seconds. Close and reopen the store.";
        }

        string Reading()
        {
            return "Still reading the ship files after loading, this takes a minute or two.";
        }

        string Report()
        {
            int count = 0, filled = 0, ships = 0, gaps = 0;
            foreach (ShipyardList.Yard yard in shipyards.Active)
            {
                count++;
                int here = ShipyardList.CountForSale(yard);
                ships += here;
                gaps += ShipyardList.CountGaps(yard);
                if (here >= stockSize)
                    filled++;
            }
            int space = catalog.Ships.FindAll(ship => ship.Space).Count;
            return "Ships that can be sold: " + catalog.Ships.Count + " (" + space + " in space), " + catalog.Skipped.Count + " skipped"
                + (catalog.Ready ? "" : "\n" + Reading())
                + "\nShipyards: " + count + ", " + filled + " with a full stock, " + ships + " ships for sale, " + gaps + " places empty after a sale"
                + "\nA shipyard gets its ships when a player first comes near."
                + "\nSince loading: " + shipyards.Sold + " sold, " + shipyards.Expired + " replaced, " + shipyards.Refused + " refused by the game";
        }

        void OnChat(string message, ref bool sendToOthers)
        {
            string text = message.Trim();
            if (!text.Equals(ChatCommand, StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith(ChatCommand + " ", StringComparison.OrdinalIgnoreCase))
                return;

            sendToOthers = false;
            string command = text.Substring(ChatCommand.Length);
            if (!isServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Channel, Encoding.UTF8.GetBytes(command));
            else if (MyAPIGateway.Session.Player != null)
                Show(Execute(command, MyAPIGateway.Session.Player));
        }

        // The server gets a command from a player, a player gets the answer from the server.
        void OnNetworkMessage(ushort channel, byte[] data, ulong sender, bool fromServer)
        {
            if (!isServer)
            {
                if (fromServer)
                    Show(Encoding.UTF8.GetString(data));
                return;
            }
            if (data.Length > 100)
                return;

            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players, player => player.SteamUserId == sender);
            if (players.Count > 0)
                MyAPIGateway.Multiplayer.SendMessageTo(Channel, Encoding.UTF8.GetBytes(Execute(Encoding.UTF8.GetString(data), players[0])), sender);
        }

        static void Show(string text)
        {
            MyAPIGateway.Utilities.ShowMessage(ChatName, text);
        }

        // ---------------------------------------------------------------- settings

        static List<string> Split(string names)
        {
            var result = new List<string>();
            foreach (string name in names.Split(','))
            {
                if (name.Trim() != "")
                    result.Add(name.Trim());
            }
            return result;
        }

        void LoadConfig()
        {
            // While a brand new world is being created, world storage can point into the game's own folder.
            string savePath = MyAPIGateway.Session.CurrentPath;
            string gamePath = MyAPIGateway.Utilities.GamePaths.ContentPath;
            if (savePath == null || gamePath == null || savePath.StartsWith(gamePath))
                return;

            var ini = new MyIni();
            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(ShipyardSession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(ShipyardSession)))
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
                stationTypes = ini.Get(Section, "StationTypes").ToString(stationTypes);
                stockSize = Math.Max(1, Math.Min(300, ini.Get(Section, "StockSize").ToInt32(stockSize)));
                stockHours = Math.Max(0.1f, Math.Min(10000f, ini.Get(Section, "StockHours").ToSingle(stockHours)));
                soldHours = Math.Max(0f, Math.Min(10000f, ini.Get(Section, "SoldHours").ToSingle(soldHours)));
                mostBlocks = Math.Max(1, ini.Get(Section, "MostBlocks").ToInt32(mostBlocks));
                leaveOut = ini.Get(Section, "LeaveOut").ToString(leaveOut);
            }

            ini.Clear();
            ini.Set(Section, "Enabled", enabled);
            ini.SetComment(Section, "Enabled", "Shipyards on or off. Reload the world after changing anything here.");
            ini.Set(Section, "StationTypes", stationTypes);
            ini.SetComment(Section, "StationTypes",
                "Every faction of these types has one shipyard in space and one on a planet, if it has such stations.\n"
                + "The types are Miner, Trader, Builder, Military and Pirate.");
            ini.Set(Section, "StockSize", stockSize);
            ini.SetComment(Section, "StockSize", "How many different ships a shipyard has for sale at the same time.");
            ini.Set(Section, "StockHours", stockHours);
            ini.SetComment(Section, "StockHours", "Hours of play until a ship that nobody bought is replaced by another one.");
            ini.Set(Section, "SoldHours", soldHours);
            ini.SetComment(Section, "SoldHours",
                "Hours of play until another ship takes the place of one that was bought. 0 = right away.");
            ini.Set(Section, "MostBlocks", mostBlocks);
            ini.SetComment(Section, "MostBlocks", "Ships with more blocks are not sold. Big ones make the game stutter when they appear.");
            ini.Set(Section, "LeaveOut", leaveOut);
            ini.SetComment(Section, "LeaveOut", "Ships that are never sold, separated by commas. Use the names from the game's log.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(ShipyardSession)))
                file.Write(ini.ToString());
        }

        static void Log(string text)
        {
            MyLog.Default.WriteLineAndConsole("[HardEconomy shipyards] " + text);
        }
    }
}
