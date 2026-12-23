using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // The ships that salvage missions use as wrecks, what their parts are worth, and how to place one.
    // Reading them from the mission definitions means wrecks added by other mods are included.
    public class AuctionWrecks
    {
        const double SafeZoneFallback = 100; // metres, when the zone itself cannot be found
        const double SafeZoneMargin = 20;
        const double SteepestSlope = 0.5;    // height difference compared with the wreck's width

        public class Wreck
        {
            public string Prefab;
            public string Title;
            public bool Planetary;
            public int Blocks;
            public bool LargeGrid;
            public long PartsValue;  // base value of the parts still in it
            public int PartsPercent; // compared with the same blocks fully built
            public double Radius;
        }

        public readonly List<Wreck> All = new List<Wreck>();
        readonly Dictionary<MyDefinitionId, long> prices = new Dictionary<MyDefinitionId, long>();

        public void Find()
        {
            var groups = new Dictionary<string, MySpawnGroupDefinition>();
            foreach (MySpawnGroupDefinition group in MyDefinitionManager.Static.GetSpawnGroupDefinitions())
                groups[group.Id.SubtypeName] = group;

            var seen = new HashSet<string>();
            foreach (var pair in MyDefinitionManager.Static.GetContractTypeDefinitions())
            {
                var salvage = pair.Value as MyContractTypeSalvageDefinition;
                if (salvage == null || salvage.SpawnGroups == null)
                    continue;

                foreach (string name in salvage.SpawnGroups)
                {
                    MySpawnGroupDefinition group;
                    if (!groups.TryGetValue(name, out group))
                        continue;

                    bool planetary = group.IsPlanetaryEncounter || name.Contains("Planet");
                    foreach (MySpawnGroupDefinition.SpawnGroupPrefab part in group.Prefabs)
                    {
                        if (!seen.Add(part.SubtypeId))
                            continue;
                        Wreck wreck = Examine(part.SubtypeId, planetary);
                        if (wreck != null)
                            All.Add(wreck);
                    }
                }
            }
        }

        public Wreck Get(string prefab)
        {
            foreach (Wreck wreck in All)
            {
                if (wreck.Prefab.Equals(prefab, StringComparison.OrdinalIgnoreCase))
                    return wreck;
            }
            return null;
        }

        public Wreck Pick(IMyFactionStation station, Random random)
        {
            bool planetary = IsOnGround(station);
            var fitting = new List<Wreck>();
            foreach (Wreck wreck in All)
            {
                if (wreck.Planetary == planetary)
                    fitting.Add(wreck);
            }
            if (fitting.Count == 0)
                fitting = All;
            return fitting.Count == 0 ? null : fitting[random.Next(fitting.Count)];
        }

        static bool IsOnGround(IMyFactionStation station)
        {
            return station.Type == MyStationTypeEnum.Outpost;
        }

        // ---------------------------------------------------------------- what a wreck is worth

        Wreck Examine(string prefab, bool planetary)
        {
            MyPrefabDefinition definition = MyDefinitionManager.Static.GetPrefabDefinition(prefab);
            if (definition == null || definition.CubeGrids == null || definition.CubeGrids.Length == 0)
                return null;

            var wreck = new Wreck { Prefab = prefab, Planetary = planetary };
            double value = 0, fullValue = 0;
            bool isShip = false;

            foreach (MyObjectBuilder_CubeGrid grid in definition.CubeGrids)
            {
                float cell = grid.GridSizeEnum == MyCubeSize.Large ? 2.5f : 0.5f;
                wreck.LargeGrid |= grid.GridSizeEnum == MyCubeSize.Large;
                Vector3 low = new Vector3(float.MaxValue), high = new Vector3(float.MinValue);

                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    // Far too valuable or special to hand out.
                    MyDefinitionId id = block.GetId();
                    string name = id.ToString();
                    if (name.Contains("Prototech") || name.Contains("SafeZone"))
                        return null;
                    // Some missions use wrecked buildings. Only things that could fly or drive are auctioned.
                    isShip |= name.Contains("Thrust") || name.Contains("Gyro") || name.Contains("Suspension");

                    Vector3I cellPosition = block.Min;
                    Vector3 position = (Vector3)cellPosition * cell;
                    low = Vector3.Min(low, position);
                    high = Vector3.Max(high, position);

                    MyCubeBlockDefinition type = MyDefinitionManager.Static.GetCubeBlockDefinition(id);
                    if (type == null)
                        continue;
                    wreck.Blocks++;
                    AddParts(type, block.BuildPercent, ref value, ref fullValue);
                }

                if (grid.CubeBlocks.Count > 0)
                    wreck.Radius = Math.Max(wreck.Radius, (high - low).Length() / 2 + cell * 2);
            }

            if (!isShip || value < 1)
                return null;

            wreck.PartsValue = (long)value;
            wreck.PartsPercent = (int)Math.Round(100 * value / fullValue);
            wreck.Title = TitleOf(prefab);
            return wreck;
        }

        // Parts go into a block in a fixed order, so a half built block only holds the first ones.
        void AddParts(MyCubeBlockDefinition type, float built, ref double value, ref double fullValue)
        {
            double strength = 0;
            foreach (MyCubeBlockDefinition.Component part in type.Components)
                strength += part.Count * (double)part.Definition.MaxIntegrity;
            strength *= built;

            for (int i = 0; i < type.Components.Length; i++)
            {
                MyCubeBlockDefinition.Component part = type.Components[i];
                double price = PriceOf(part.Definition.Id);
                int present = Math.Min(part.Count, (int)(strength / part.Definition.MaxIntegrity + 0.01));
                if (i == 0)
                    present = Math.Max(1, present);
                strength = Math.Max(0, strength - present * (double)part.Definition.MaxIntegrity);

                value += present * price;
                fullValue += part.Count * price;
            }
        }

        // The game's own base price: either set on the item, or worked out from what it is made of.
        long PriceOf(MyDefinitionId id)
        {
            long price;
            if (prices.TryGetValue(id, out price))
                return price;
            prices[id] = 0; // stops recipes that lead back to themselves

            MyPhysicalItemDefinition item;
            if (!MyDefinitionManager.Static.TryGetDefinition(id, out item))
                return 0;

            if (item.MinimalPricePerUnit > 0)
                return prices[id] = item.MinimalPricePerUnit;

            MyBlueprintDefinitionBase recipe;
            if (!MyDefinitionManager.Static.TryGetBlueprintDefinitionByResultId(id, out recipe))
                return 0;

            double made = 0;
            foreach (MyBlueprintDefinitionBase.Item result in recipe.Results)
            {
                if (result.Id == id)
                    made = (double)result.Amount;
            }
            if (made <= 0)
                return 0;

            double cost = 0;
            foreach (MyBlueprintDefinitionBase.Item needed in recipe.Prerequisites)
                cost += PriceOf(needed.Id) * (double)needed.Amount;

            if (!item.IsIngot)
            {
                cost /= MyAPIGateway.Session.AssemblerEfficiencyMultiplier;
                cost *= 1 + Math.Log(recipe.BaseProductionTimeInSeconds + 1) / MyAPIGateway.Session.AssemblerSpeedMultiplier;
            }
            return prices[id] = (long)Math.Round(cost / made);
        }

        // "Salvage_Space_RookGunship" becomes "Rook Gunship".
        static string TitleOf(string prefab)
        {
            string name = prefab.Replace("Salvage_", "").Replace("Space_", "").Replace("Planetary_", "").Replace('_', ' ');
            var title = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                    title.Append(' ');
                title.Append(name[i]);
            }
            return title.ToString();
        }

        // ---------------------------------------------------------------- placing it

        // Returns null when the wreck is on its way, otherwise why it could not be placed.
        // done gets the position, or null if the game did not create it.
        public string Place(Wreck wreck, IMyFactionStation station, IMyPlayer owner, Action<Vector3D?> done)
        {
            IMyEntity zone = MyAPIGateway.Entities.GetEntityById(station.SafeZoneEntityId);
            double zoneRadius = zone == null ? SafeZoneFallback : zone.WorldAABB.HalfExtents.Max();
            double distance = zoneRadius + SafeZoneMargin + wreck.Radius;

            bool ground = IsOnGround(station);
            MyPlanet planet = ground ? MyGamePruningStructure.GetClosestPlanet(station.Position) : null;
            Vector3D up, spot;

            if (planet != null)
            {
                up = Vector3D.Normalize(station.Position - planet.PositionComp.GetPosition());
                if (!FindFlatGround(planet, station.Position, up, distance, wreck.Radius, out spot))
                    return "There is no flat, free ground around the station right now.";
            }
            else
            {
                Vector3D away = owner.GetPosition() - station.Position;
                away = away.LengthSquared() < 1 ? Vector3D.Forward : Vector3D.Normalize(away);
                up = Vector3D.CalculatePerpendicularVector(away);
                Vector3D? free = MyAPIGateway.Entities.FindFreePlace(station.Position + away * distance, (float)wreck.Radius + 5, 100, 10, 5);
                if (!free.HasValue || Vector3D.Distance(free.Value, station.Position) < distance - SafeZoneMargin)
                    return "There is no free space around the station right now.";
                spot = free.Value;
            }

            // Created above the ground first, then lowered once its real size is known.
            Vector3D start = planet == null ? spot : spot + up * (wreck.Radius + 30);
            Vector3D forward = Vector3D.CalculatePerpendicularVector(up);
            var grids = new List<IMyCubeGrid>();
            MyAPIGateway.PrefabManager.SpawnPrefab(grids, wreck.Prefab, start, (Vector3)forward, (Vector3)up,
                Vector3.Zero, Vector3.Zero, null, SpawningOptions.SetAuthorship, owner.IdentityId, false,
                () => MyAPIGateway.Utilities.InvokeOnGameThread(() =>
                {
                    if (grids.Count == 0)
                    {
                        done(null);
                        return;
                    }
                    Prepare(grids, owner.IdentityId, planet != null, spot, up);
                    done(spot);
                }));
            return null;
        }

        static void Prepare(List<IMyCubeGrid> grids, long owner, bool onGround, Vector3D spot, Vector3D up)
        {
            if (onGround)
            {
                double lowest = double.MaxValue;
                foreach (IMyCubeGrid grid in grids)
                {
                    MatrixD matrix = grid.WorldMatrix;
                    foreach (Vector3 corner in grid.LocalAABB.GetCorners())
                        lowest = Math.Min(lowest, Vector3D.Dot(Vector3D.Transform(corner, matrix) - spot, up));
                }

                Vector3D move = up * (0.3 - lowest);
                foreach (IMyCubeGrid grid in grids)
                    grid.SetPosition(grid.GetPosition() + move);
            }

            // In space a static wreck could not be towed. Near a planet, but not on it, a loose one would fall.
            float unused;
            bool wouldFall = !onGround
                && MyAPIGateway.Physics.CalculateNaturalGravityAt(spot, out unused).LengthSquared() > 0.0001f;

            var blocks = new List<IMySlimBlock>();
            foreach (IMyCubeGrid grid in grids)
            {
                if (wouldFall != grid.IsStatic)
                    grid.IsStatic = wouldFall;
                grid.ChangeGridOwnership(owner, MyOwnershipShareModeEnum.Faction);

                // Cargo, fuel and ammo are not part of the deal.
                blocks.Clear();
                grid.GetBlocks(blocks, b => b.FatBlock != null && b.FatBlock.HasInventory);
                foreach (IMySlimBlock block in blocks)
                {
                    for (int i = 0; i < block.FatBlock.InventoryCount; i++)
                        block.FatBlock.GetInventory(i).Clear();
                }
            }
        }

        static bool FindFlatGround(MyPlanet planet, Vector3D station, Vector3D up, double distance, double radius, out Vector3D best)
        {
            const int Directions = 24;
            best = Vector3D.Zero;
            double bestSlope = SteepestSlope;
            bool found = false;
            Vector3D right = Vector3D.CalculatePerpendicularVector(up);
            Vector3D forward = Vector3D.Cross(up, right);

            for (int ring = 0; ring < 3; ring++)
            {
                for (int i = 0; i < Directions; i++)
                {
                    double angle = i * 2 * Math.PI / Directions;
                    Vector3D direction = right * Math.Cos(angle) + forward * Math.Sin(angle);
                    Vector3D spot = planet.GetClosestSurfacePointGlobal(station + direction * (distance + ring * 40));
                    // The ground can be far above or below, so check the real distance too.
                    if (Vector3D.Distance(spot, station) < distance)
                        continue;

                    double top;
                    double slope = SlopeAt(planet, spot, up, right, forward, radius, out top);
                    if (slope >= bestSlope || !IsFree(spot, radius + 5))
                        continue;

                    bestSlope = slope;
                    best = spot + up * top; // rest on the highest point under it
                    found = true;
                }
                if (found)
                    return true;
            }
            return false;
        }

        static double SlopeAt(MyPlanet planet, Vector3D spot, Vector3D up, Vector3D right, Vector3D forward, double radius, out double top)
        {
            double low = 0;
            top = 0;
            for (int i = 0; i < 8; i++)
            {
                double angle = i * Math.PI / 4;
                Vector3D edge = spot + (right * Math.Cos(angle) + forward * Math.Sin(angle)) * radius;
                double height = Vector3D.Dot(planet.GetClosestSurfacePointGlobal(edge) - spot, up);
                low = Math.Min(low, height);
                top = Math.Max(top, height);
            }
            return (top - low) / (2 * radius);
        }

        static bool IsFree(Vector3D spot, double radius)
        {
            var sphere = new BoundingSphereD(spot, radius);
            foreach (IMyEntity entity in MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere))
            {
                if (entity is IMyCubeGrid || entity is IMyCharacter)
                    return false;
            }
            return true;
        }
    }
}
