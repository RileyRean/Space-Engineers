using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Utils;

namespace HardEconomy
{
    // Makes pirates come after players who carry a package or a container for a mission. The game sends the ships,
    // this sets how often, tells the player and cleans up. Only the server changes anything.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class AmbushSession : MySessionComponentBase
    {
        const string ChatCommand = "/ambush";
        const string ChatName = "Pirates";
        const string FileName = "HardEconomyAmbushes.ini";
        const string Section = "Ambushes";
        const string SaveId = "HardEconomy.Ambushes"; // stored inside the save itself, must be unique
        const ushort Channel = 41882;                 // must differ from every other mod
        const int TicksPerSecond = 60;
        const int SecondsPerMissionCheck = 10;
        const int SecondsPerCleanup = 60;
        const int SecondsBetweenWarnings = 10;
        const int WarningTime = 8000; // milliseconds
        const int HostileReputation = -500; // the game's own limit

        // Settings
        bool enabled = true;
        float lowRisk = 25, mediumRisk = 50, highRisk = 75;
        float stationDistance = 10;
        float minDelay = 30, maxDelay = 240, betweenAttacks = 180;
        bool warnings = true;

        readonly AmbushRisks risks = new AmbushRisks();
        readonly PirateShips ships = new PirateShips();
        readonly Dictionary<long, long> missions = new Dictionary<long, long>(); // mission to the player who accepted it
        readonly Dictionary<long, int> warned = new Dictionary<long, int>();     // player to the second of the last warning
        bool isServer, hooked, nextIsCertain;
        int ticks, seconds, accepted, attacks;
        int resetAt = -1;

        public override void LoadData()
        {
            isServer = MyAPIGateway.Session.IsServer;
            if (!isServer)
                return;
            LoadConfig();
            if (!enabled)
                return;

            // Before the game loads the missions of the save, because those copy the values too.
            risks.Change(MyDefinitionManager.Static.GetContractTypeDefinitions().Values,
                new[] { lowRisk / 100, mediumRisk / 100, highRisk / 100 },
                new AmbushRisks.Values
                {
                    StationDistance = stationDistance * 1000,
                    MinDelay = minDelay,
                    MaxDelay = Math.Max(minDelay, maxDelay),
                    BetweenAttacks = betweenAttacks
                });
            Log("Changed the pirate attacks of " + risks.Count + " mission types.");
        }

        public override void BeforeStart()
        {
            MyAPIGateway.Utilities.MessageEntered += OnChat;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Channel, OnNetworkMessage);
            hooked = true;
            if (!isServer || !enabled)
                return;

            Load();
            MyVisualScriptLogicProvider.ContractAccepted += OnAccepted;
            MyAPIGateway.Entities.OnEntityAdd += ships.OnEntityAdd;
            string problem = Problem();
            if (problem != null)
                Log(problem);
        }

        protected override void UnloadData()
        {
            risks.Undo();
            if (!hooked)
                return;
            MyAPIGateway.Utilities.MessageEntered -= OnChat;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(Channel, OnNetworkMessage);
            if (!isServer || !enabled)
                return;
            MyVisualScriptLogicProvider.ContractAccepted -= OnAccepted;
            MyAPIGateway.Entities.OnEntityAdd -= ships.OnEntityAdd;
        }

        public override void UpdateAfterSimulation()
        {
            if (!isServer || !enabled || !hooked || ++ticks % TicksPerSecond != 0)
                return;

            seconds++;
            if (seconds == resetAt)
                risks.MakeCertain(false);
            if (seconds % SecondsPerMissionCheck == 0)
                ForgetEndedMissions();
            ships.Check(missions.Values, OnAttack);
            if (seconds % SecondsPerCleanup == 0)
            {
                ships.RemoveForgotten();
                Save();
            }
        }

        // ---------------------------------------------------------------- what happens to the player

        void OnAccepted(long mission, MyDefinitionId type, long player, bool playerMade, long block, long faction, long station)
        {
            float chance = risks.ChanceFor(type);
            if (chance <= 0)
                return;
            accepted++;
            missions[mission] = player;
            if (nextIsCertain)
            {
                // Not right away, in case the mission has not copied the values yet.
                nextIsCertain = false;
                resetAt = seconds + 2;
            }
            if (warnings && Problem() == null)
                Tell(player, "Pirates may come after this cargo. Risk: " + Percent(chance * 100), "White");
        }

        void OnAttack(IMyPlayer player, int count, double distance)
        {
            int last;
            if (warned.TryGetValue(player.IdentityId, out last) && seconds - last < SecondsBetweenWarnings)
                return;
            warned[player.IdentityId] = seconds;
            attacks++;
            if (warnings)
                Tell(player.IdentityId, "Pirates are after your cargo! " + (count == 1 ? "One ship" : count + " ships") + ", "
                    + Math.Round(distance / 10) * 10 + " m away.", "Red");
        }

        static void Tell(long player, string text, string colour)
        {
            MyVisualScriptLogicProvider.ShowNotification(text, WarningTime, colour, player);
        }

        void ForgetEndedMissions()
        {
            foreach (long mission in new List<long>(missions.Keys))
            {
                if (MyAPIGateway.ContractSystem.GetContractState(mission) != MyCustomContractStateEnum.Active)
                    missions.Remove(mission);
            }
        }

        // Why no pirates can come at all, or null.
        string Problem()
        {
            if (risks.Count == 0)
                return "Found no missions with a risk of pirates. A game update may have moved them.";
            if (!MyAPIGateway.Session.SessionSettings.EnableEconomy)
                return "Economy is switched off in the world settings, so there are no missions.";
            if (MyAPIGateway.Session.SessionSettings.PiratePCU <= 0)
                return "Pirate PCU is 0 in the world settings, so the game cannot send pirates. Set it higher, 25000 is normal.";
            if (PirateShips.Faction == null)
                return "There is no pirate faction in this world.";
            return null;
        }

        // ---------------------------------------------------------------- commands

        string Execute(string text, IMyPlayer player)
        {
            if (!enabled)
                return "The mod's pirate attacks are switched off in " + FileName + ". The game's own, rarer ones still happen.";

            string command = text.Trim().ToLowerInvariant();
            if (command == "")
                return Describe(player);
            if (player.PromoteLevel < MyPromoteLevel.Admin)
                return "/ambush shows how likely pirates are.";
            if (command == "now")
                return ships.Spawn(player, risks.SpawnGroups(), OnAttack) ?? "Pirates are on their way.";
            if (command == "next")
            {
                string problem = Problem();
                if (problem != null)
                    return problem;
                risks.MakeCertain(true);
                nextIsCertain = true;
                resetAt = -1;
                return "The next courier or hauling mission that someone accepts is attacked for certain, in space, "
                    + "5 to 10 seconds after you are 1 km away from the station.";
            }
            if (command == "report")
                return Report();
            return "/ambush, /ambush now, /ambush next, /ambush report";
        }

        string Describe(IMyPlayer player)
        {
            var text = new StringBuilder();
            text.Append("Courier and hauling missions attract pirates: low risk " + Percent(lowRisk) + ", medium " + Percent(mediumRisk)
                + ", high " + Percent(highRisk) + ". They come in space, more than " + Number(stationDistance) + " km from both stations.");
            int carrying = 0;
            foreach (long carrier in missions.Values)
            {
                if (carrier == player.IdentityId)
                    carrying++;
            }
            text.Append("\nYou have " + carrying + (carrying == 1 ? " mission" : " missions") + " that can attract them.");
            string problem = Problem();
            if (problem != null)
                text.Append("\n" + problem);
            else if (MyAPIGateway.Session.Factions.GetReputationBetweenPlayerAndFaction(player.IdentityId, PirateShips.Faction.FactionId) > HostileReputation)
                text.Append("\nThe pirates are not hostile to you, so they may leave you alone.");
            return text.ToString();
        }

        string Report()
        {
            return "Mission types with pirates: " + risks.Count + ", missions under way: " + missions.Count
                + "\nSince loading: " + accepted + " accepted, " + attacks + " attacks"
                + "\nPirate ships still around: " + ships.Count + ", forgotten ones removed: " + ships.Removed
                + "\n" + (Problem() ?? "Everything the attacks need is there.");
        }

        static string Percent(float value)
        {
            return Math.Round(value).ToString(CultureInfo.InvariantCulture) + "%";
        }

        static string Number(float value)
        {
            return value.ToString("0.#", CultureInfo.InvariantCulture);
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

        // ---------------------------------------------------------------- saving

        public override void SaveData()
        {
            Save();
        }

        void Save()
        {
            if (!isServer || !enabled || !hooked)
                return;
            var text = new StringBuilder();
            foreach (KeyValuePair<long, long> mission in missions)
                text.Append(mission.Key).Append(':').Append(mission.Value).Append(',');
            MyAPIGateway.Utilities.SetVariable<string>(SaveId, text + "\n" + ships.Save());
        }

        void Load()
        {
            string saved;
            if (!MyAPIGateway.Utilities.GetVariable<string>(SaveId, out saved) || saved == null)
                return;
            string[] lines = saved.Split('\n');
            foreach (string entry in lines[0].Split(','))
            {
                string[] parts = entry.Split(':');
                long mission, player;
                if (parts.Length == 2 && long.TryParse(parts[0], out mission) && long.TryParse(parts[1], out player))
                    missions[mission] = player;
            }
            if (lines.Length > 1)
                ships.Load(lines[1]);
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
            if (MyAPIGateway.Utilities.FileExistsInWorldStorage(FileName, typeof(AmbushSession)))
            {
                string text;
                using (TextReader file = MyAPIGateway.Utilities.ReadFileInWorldStorage(FileName, typeof(AmbushSession)))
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
                lowRisk = Read(ini, "LowRisk", lowRisk, 100);
                mediumRisk = Read(ini, "MediumRisk", mediumRisk, 100);
                highRisk = Read(ini, "HighRisk", highRisk, 100);
                stationDistance = Read(ini, "StationDistance", stationDistance, 1000);
                minDelay = Read(ini, "MinDelay", minDelay, 100000);
                maxDelay = Read(ini, "MaxDelay", maxDelay, 100000);
                betweenAttacks = Read(ini, "BetweenAttacks", betweenAttacks, 100000);
                warnings = ini.Get(Section, "Warnings").ToBoolean(warnings);
            }

            ini.Clear();
            ini.Set(Section, "Enabled", enabled);
            ini.SetComment(Section, "Enabled",
                "Pirates come after players on courier and hauling missions. false = as rarely as in the normal game.\n"
                + "Reload the world after changing anything here.");
            ini.Set(Section, "LowRisk", lowRisk);
            ini.SetComment(Section, "LowRisk",
                "The chance in percent that pirates attack during a mission, by its risk. The normal game has 10, 20 and 64.\n"
                + "High risk missions can be attacked twice. 0 = never.");
            ini.Set(Section, "MediumRisk", mediumRisk);
            ini.Set(Section, "HighRisk", highRisk);
            ini.Set(Section, "StationDistance", stationDistance);
            ini.SetComment(Section, "StationDistance", "Kilometres around both stations without attacks. The normal game has 20.");
            ini.Set(Section, "MinDelay", minDelay);
            ini.SetComment(Section, "MinDelay",
                "Seconds of flight outside that distance until the attack, between MinDelay and MaxDelay.\n"
                + "A shorter trip is over before the pirates come. The normal game has 60 and 900.");
            ini.Set(Section, "MaxDelay", maxDelay);
            ini.Set(Section, "BetweenAttacks", betweenAttacks);
            ini.SetComment(Section, "BetweenAttacks", "Seconds between two attacks on the same mission, at least.");
            ini.Set(Section, "Warnings", warnings);
            ini.SetComment(Section, "Warnings", "Show the risk when a mission is accepted, and a message when pirates arrive.");

            using (TextWriter file = MyAPIGateway.Utilities.WriteFileInWorldStorage(FileName, typeof(AmbushSession)))
                file.Write(ini.ToString());
        }

        static float Read(MyIni ini, string key, float standard, float most)
        {
            float value = ini.Get(Section, key).ToSingle(standard);
            return float.IsNaN(value) ? standard : Math.Max(0, Math.Min(most, value));
        }

        static void Log(string text)
        {
            MyLog.Default.WriteLineAndConsole("[HardEconomy ambushes] " + text);
        }
    }
}
