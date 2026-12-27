using System;
using System.Collections.Generic;
using System.Globalization;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // Recognises the pirate ships that the game sends after a mission, removes forgotten ones,
    // and can place one itself for testing. Server only.
    class PirateShips
    {
        const string PirateTag = "SPRT";
        const double NoticeRange = 1500;  // metres, the game places them 500 m away
        const double DebrisRange = 200;   // a new grid this close to a known pirate ship broke off from it
        const int SmallestShip = 50;      // blocks
        const double ForgottenRange = 20000; // more than the 16.5 km at which the game removes them itself
        const double SalvageRange = 1000;
        const double SpawnRange = 500;

        readonly HashSet<long> known = new HashSet<long>();
        readonly List<IMyCubeGrid> added = new List<IMyCubeGrid>();
        readonly List<IMyPlayer> players = new List<IMyPlayer>();
        readonly Random random = new Random();

        public int Seen, Removed;
        public int Count { get { return known.Count; } }

        public static IMyFaction Faction
        {
            get { return MyAPIGateway.Session.Factions.TryGetFactionByTag(PirateTag); }
        }

        // Its blocks and owner are not known yet at this moment, so it is looked at a little later.
        public void OnEntityAdd(IMyEntity entity)
        {
            var grid = entity as IMyCubeGrid;
            if (grid != null)
                added.Add(grid);
        }

        // Tells about new pirate ships near any of the players that carry something.
        public void Check(ICollection<long> carriers, Action<IMyPlayer, int, double> attacked)
        {
            if (added.Count == 0)
                return;

            var ships = new List<IMyCubeGrid>();
            if (carriers.Count > 0)
            {
                foreach (IMyCubeGrid grid in added)
                {
                    if (!grid.Closed && !grid.IsStatic && !known.Contains(grid.EntityId) && IsPirate(grid)
                        && CountBlocks(grid) >= SmallestShip && !IsDebris(grid))
                        ships.Add(grid);
                }
            }
            added.Clear();
            if (ships.Count == 0)
                return;

            RefreshPlayers();
            foreach (IMyPlayer player in players)
            {
                if (!carriers.Contains(player.IdentityId) || player.Character == null)
                    continue;
                int count = 0;
                double nearest = double.MaxValue;
                foreach (IMyCubeGrid ship in ships)
                {
                    double distance = Vector3D.Distance(ship.GetPosition(), player.GetPosition());
                    if (distance > NoticeRange)
                        continue;
                    count++;
                    nearest = Math.Min(nearest, distance);
                    if (known.Add(ship.EntityId))
                        Seen++;
                }
                if (count > 0)
                    attacked(player, count, nearest);
            }
        }

        // After a reload the game no longer knows ships of a mission that has ended. They would stay forever and use
        // up the pirates' block limit, and without room in that limit there are no more attacks.
        public void RemoveForgotten()
        {
            RefreshPlayers();
            if (players.Count == 0)
                return;

            foreach (long id in new List<long>(known))
            {
                var ship = MyAPIGateway.Entities.GetEntityById(id) as IMyCubeGrid;
                if (ship == null || ship.Closed || !IsPirate(ship))
                {
                    known.Remove(id); // gone, or captured
                    continue;
                }
                if (IsNearPlayer(ship) || IsNearOtherShip(ship))
                    continue;
                known.Remove(id);
                Removed++;
                ship.Close();
            }
        }

        bool IsNearPlayer(IMyCubeGrid ship)
        {
            foreach (IMyPlayer player in players)
            {
                if (Vector3D.Distance(player.GetPosition(), ship.GetPosition()) < ForgottenRange)
                    return true;
            }
            return false;
        }

        // Someone may have towed it to their base.
        static bool IsNearOtherShip(IMyCubeGrid ship)
        {
            var sphere = new BoundingSphereD(ship.GetPosition(), SalvageRange);
            foreach (IMyEntity entity in MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere))
            {
                var grid = entity as IMyCubeGrid;
                if (grid != null && grid != ship && grid.BigOwners.Count > 0 && !IsPirate(grid))
                    return true;
            }
            return false;
        }

        bool IsDebris(IMyCubeGrid grid)
        {
            foreach (long id in known)
            {
                IMyEntity ship = MyAPIGateway.Entities.GetEntityById(id);
                if (ship != null && Vector3D.Distance(ship.GetPosition(), grid.GetPosition()) < DebrisRange)
                    return true;
            }
            return false;
        }

        static bool IsPirate(IMyCubeGrid grid)
        {
            IMyFaction pirates = Faction;
            return pirates != null && grid.BigOwners.Count > 0 && pirates.IsMember(grid.BigOwners[0]);
        }

        static int CountBlocks(IMyCubeGrid grid)
        {
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks);
            return blocks.Count;
        }

        void RefreshPlayers()
        {
            players.Clear();
            MyAPIGateway.Players.GetPlayers(players, player => !player.IsBot);
        }

        // Places a random group of the list near the player. Returns what went wrong, or null.
        public string Spawn(IMyPlayer player, List<string> groups, Action<IMyPlayer, int, double> attacked)
        {
            IMyFaction pirates = Faction;
            if (pirates == null)
                return "There is no pirate faction (" + PirateTag + ") in this world.";
            if (player.Character == null)
                return "You need to be alive for this.";
            float unused;
            Vector3D position = player.GetPosition();
            if (MyAPIGateway.Physics.CalculateNaturalGravityAt(position, out unused).LengthSquared() > 0.0001f)
                return "Pirates only attack in space. Leave the planet's gravity first.";

            MySpawnGroupDefinition group = null;
            string wanted = groups.Count == 0 ? null : groups[random.Next(groups.Count)];
            foreach (MySpawnGroupDefinition candidate in MyDefinitionManager.Static.GetSpawnGroupDefinitions())
            {
                if (candidate.Id.SubtypeName == wanted)
                    group = candidate;
            }
            if (group == null || group.Prefabs.Count == 0)
                return "The game has no pirate ship called " + wanted + ".";

            var direction = new Vector3D(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5);
            direction = direction.LengthSquared() < 0.001 ? Vector3D.Forward : Vector3D.Normalize(direction);
            Vector3D? free = MyAPIGateway.Entities.FindFreePlace(position + direction * SpawnRange, 60, 100, 10, 5);
            if (!free.HasValue)
                return "There is no free space around you.";

            Vector3 forward = (Vector3)Vector3D.Normalize(position - free.Value);
            Vector3 up = Vector3.CalculatePerpendicularVector(forward);
            foreach (MySpawnGroupDefinition.SpawnGroupPrefab part in group.Prefabs)
            {
                var grids = new List<IMyCubeGrid>();
                MyAPIGateway.PrefabManager.SpawnPrefab(grids, part.SubtypeId, free.Value + (Vector3D)part.Position, forward, up,
                    Vector3.Zero, Vector3.Zero, null, SpawningOptions.RotateFirstCockpitTowardsDirection | SpawningOptions.SetAuthorship,
                    pirates.FounderId, false,
                    () => MyAPIGateway.Utilities.InvokeOnGameThread(() =>
                    {
                        foreach (IMyCubeGrid grid in grids)
                            known.Add(grid.EntityId);
                        if (grids.Count > 0)
                            attacked(player, 1, Vector3D.Distance(grids[0].GetPosition(), player.GetPosition()));
                    }));
            }
            return null;
        }

        // ---------------------------------------------------------------- saving

        public string Save()
        {
            return string.Join(",", known);
        }

        public void Load(string text)
        {
            foreach (string part in text.Split(','))
            {
                long id;
                if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    known.Add(id);
            }
        }
    }
}
