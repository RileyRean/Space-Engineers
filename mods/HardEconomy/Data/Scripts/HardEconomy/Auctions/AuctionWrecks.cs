using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;

namespace HardEconomy
{
    // Everything that can come up for auction, what it is worth, and how to place it:
    // - the wrecks of salvage missions, as they are
    // - ships that stations sell, cargo ships, drifting ships and drones, which get damaged first
    // - crates of the components that stations sell
    // All of it is read from the game's definitions, so things added by other mods are included.
    public class AuctionWrecks
    {
        const double SafeZoneFallback = 100; // metres, when the zone itself cannot be found
        const double SafeZoneMargin = 20;
        const double SteepestSlope = 0.5;    // height difference compared with the wreck's width
        const int MostBlocks = 1500;         // bigger ships would make the game stutter when they appear
        const double LargestOnGround = 40;   // radius in metres
        const float WholeShip = 0.9f;        // average state of the blocks from which a ship counts as undamaged
        const string Crate = "crate:";
        const string CrateBlock = "MyObjectBuilder_CargoContainer/LargeBlockSmallContainer";
        const double CrateVolume = 15;       // cubic metres
        const double SmallestCrate = 500000, LargestCrate = 2000000; // base value of what is inside
        const int Recent = 8;                // lots that are not repeated right away

        public enum Kind
        {
            MissionWreck,
            StationShip,
            DriftingShip,
            CapturedShip,
            Crate
        }

        static readonly string[] KindNames = { "mission wreck", "damaged station ship", "damaged drifting ship", "damaged captured ship", "crate" };
        static readonly int[] KindShares = { 35, 25, 15, 15, 10 }; // how often each kind comes up, in percent

        // What makes some lots worth waiting for.
        public enum Extra
        {
            None,
            Bargain,  // starts far below the usual price
            WellKept, // hardly damaged
            Cargo     // may have valuable cargo, and nobody knows before it is delivered
        }

        // What is in a sealed cargo hold: the chance in percent, and the value compared with the ship's own parts.
        static readonly int[] CargoChances = { 40, 35, 20, 5 };
        static readonly double[] CargoShares = { 0, 0.4, 1.5, 4 };
        static readonly string[] CargoItems = { "Silver", "Gold", "Platinum", "Uranium" };
        const double CargoVolume = 0.1; // cubic metres, fits in the smallest container
        const int WellKeptPercent = 80;   // less means that it was a wreck from the start

        // Something that can be auctioned. Its ship file is only read when it is picked, because there are many.
        public class Source
        {
            public string Prefab; // or Crate and the item
            public Kind Kind;
            public bool OnGround, InSpace;
            public bool Unsuitable; // found out after reading it
        }

        // One particular lot. The same seed always gives the same damage, so the winner gets what was described.
        public class Wreck
        {
            public string Prefab;
            public string Title;
            public Kind Kind;
            public int Seed;
            public Extra Extra;
            public int Blocks;
            public bool LargeGrid;
            public long PartsValue;  // base value of the parts still in it, or of the crate and its items
            public int PartsPercent; // compared with the same blocks fully built
            public double Radius;
            public bool Cockpit;
            public bool Hold;        // has a cargo container
            public int Items;        // in a crate

            public string KindName
            {
                get { return Extra == Extra.WellKept ? NameOf(Kind).Replace("damaged ", "") : NameOf(Kind); }
            }

            public string Details
            {
                get
                {
                    return Kind == Kind.Crate
                        ? Items + " pieces, packed in a cargo container"
                        : (LargeGrid ? "Large" : "Small") + " grid, " + Blocks + " blocks, " + PartsPercent + "% of parts left";
                }
            }
        }

        public static string NameOf(Kind kind)
        {
            return KindNames[(int)kind];
        }

        public readonly List<Source> All = new List<Source>();
        readonly Dictionary<string, Wreck> examined = new Dictionary<string, Wreck>();
        readonly Dictionary<MyDefinitionId, long> prices = new Dictionary<MyDefinitionId, long>();
        readonly List<Source> recent = new List<Source>();

        public void Find(List<MyFactionTypeDefinition> factionTypes)
        {
            var seen = new HashSet<string>();
            var groups = new Dictionary<string, MySpawnGroupDefinition>();
            foreach (MySpawnGroupDefinition group in MyDefinitionManager.Static.GetSpawnGroupDefinitions())
                groups[group.Id.SubtypeName] = group;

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
                    AddGroup(group, Kind.MissionWreck, planetary, !planetary, seen);
                    groups.Remove(name);
                }
            }

            foreach (MyFactionTypeDefinition type in factionTypes)
            {
                foreach (string prefab in type.GridsForSale ?? new string[0])
                    Add(prefab, Kind.StationShip, true, true, seen);
            }

            foreach (MySpawnGroupDefinition group in groups.Values)
            {
                if (group.IsPlanetaryEncounter || group.IsGlobalEncounter)
                    continue; // bases, and too big
                AddGroup(group, group.IsCargoShip || group.IsEncounter ? Kind.DriftingShip : Kind.CapturedShip, true, true, seen);
            }

            foreach (MyFactionTypeDefinition type in factionTypes)
            {
                foreach (MyDefinitionId item in type.OffersList ?? new SerializableDefinitionId[0])
                {
                    MyComponentDefinition component;
                    if (!IsSpecial(item.ToString()) && MyDefinitionManager.Static.TryGetDefinition(item, out component))
                        Add(Crate + item, Kind.Crate, true, true, seen);
                }
            }
        }

        void AddGroup(MySpawnGroupDefinition group, Kind kind, bool onGround, bool inSpace, HashSet<string> seen)
        {
            foreach (MySpawnGroupDefinition.SpawnGroupPrefab part in group.Prefabs)
                Add(part.SubtypeId, kind, onGround, inSpace, seen);
        }

        void Add(string prefab, Kind kind, bool onGround, bool inSpace, HashSet<string> seen)
        {
            if (string.IsNullOrEmpty(prefab) || IsSpecial(prefab) || !seen.Add(prefab))
                return;
            foreach (string name in NotShips)
            {
                if (kind != Kind.MissionWreck && kind != Kind.Crate && prefab.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return;
            }
            All.Add(new Source { Prefab = prefab, Kind = kind, OnGround = onGround, InSpace = inSpace });
        }

        // Far too valuable or special to hand out.
        internal static bool IsSpecial(string name)
        {
            return name.Contains("Prototech") || name.Contains("SafeZone") || name.Contains("ZoneChip");
        }

        // These have thrusters, but nobody would call them ships.
        static readonly string[] NotShips =
        {
            "station", "Minefield", "Seeker Mine", "Homing beacon", "Weapon_Platform", "EMPMissile", "LateralMissile", "BumbleMissile", "DS_MilitaryMissile", "DS_Military_Missile"
        };

        // A seed of 0 means as it is. Auctions from before seeds existed have 0 as well.
        public Wreck Get(string prefab, int seed, Extra extra = Extra.None)
        {
            foreach (Source source in All)
            {
                if (source.Prefab.Equals(prefab, StringComparison.OrdinalIgnoreCase))
                    return Get(source, seed, extra);
            }
            return null;
        }

        Wreck Get(Source source, int seed, Extra extra)
        {
            string key = source.Prefab + "/" + seed + "/" + (int)extra;
            Wreck wreck;
            if (!examined.TryGetValue(key, out wreck))
            {
                examined[key] = wreck = source.Kind == Kind.Crate ? Pack(source, seed) : Examine(source, seed, extra);
                if (wreck != null)
                    wreck.Extra = extra;
            }
            return wreck;
        }

        // Picks the kind first, so the many crates and ships of one kind do not crowd out the others.
        public Wreck Pick(IMyFactionStation station, Random random)
        {
            bool ground = IsOnGround(station);
            while (true)
            {
                int roll = random.Next(100), kind = 0;
                while (kind < KindShares.Length - 1 && roll >= KindShares[kind])
                    roll -= KindShares[kind++];

                List<Source> fitting = All.FindAll(s => !s.Unsuitable && (ground ? s.OnGround : s.InSpace) && !recent.Contains(s));
                if (fitting.Count == 0 && recent.Count > 0)
                {
                    recent.Clear();
                    continue;
                }
                if (fitting.Count == 0)
                    return null;
                List<Source> ofKind = fitting.FindAll(s => s.Kind == (Kind)kind);
                if (ofKind.Count == 0)
                    ofKind = fitting;

                Source source = ofKind[random.Next(ofKind.Count)];
                Wreck wreck = Test(source, random);
                if (wreck == null)
                    source.Unsuitable = true; // a building, too big or not in the game any more
                else if (ground ? source.OnGround : source.InSpace)
                {
                    recent.Add(source);
                    if (recent.Count > Recent)
                        recent.RemoveAt(0);
                    return wreck;
                }
                // Otherwise it turned out not to work here, such as a rover in space.
                // Every round removes or restricts something, so this ends.
            }
        }

        // A lot with fresh damage or contents, or null when this cannot be auctioned.
        public Wreck Test(Source source, Random random)
        {
            return Get(source, source.Kind == Kind.MissionWreck ? 0 : random.Next(1, int.MaxValue), Extra.None);
        }

        // The same lot as something special, or null when it is not suited for that.
        public Wreck With(Wreck wreck, Extra extra)
        {
            bool whole = wreck.Kind != Kind.MissionWreck && wreck.Kind != Kind.Crate;
            if (extra == Extra.WellKept && !whole || extra == Extra.Cargo && (!whole || !wreck.Hold || CargoTypes().Count == 0))
                return null;
            Wreck special = Get(wreck.Prefab, wreck.Seed, extra);
            return extra == Extra.WellKept && special.PartsPercent < WellKeptPercent ? null : special;
        }

        // What everything in it is worth on average, before shop prices. A sealed hold counts with its average,
        // so the price says nothing about what is really inside.
        public static double AverageValue(Wreck wreck)
        {
            double cargo = 0;
            for (int i = 0; i < CargoChances.Length && wreck.Extra == Extra.Cargo; i++)
                cargo += CargoChances[i] / 100.0 * CargoShares[i];
            return wreck.PartsValue * (1 + cargo);
        }

        // Fixed by the seed, like the damage. Returns 0 for an empty hold.
        public int CargoOf(Wreck wreck, out MyPhysicalItemDefinition item)
        {
            item = null;
            if (wreck.Extra != Extra.Cargo)
                return 0;
            var random = new Random(wreck.Seed / 2 + 1); // not the same numbers as the damage
            int roll = random.Next(100), size = 0;
            while (size < CargoChances.Length - 1 && roll >= CargoChances[size])
                roll -= CargoChances[size++];
            double wanted = wreck.PartsValue * CargoShares[size];
            List<MyPhysicalItemDefinition> types = CargoTypes();
            if (wanted <= 0 || types.Count == 0)
                return 0;

            // Cheaper metals would not fit when the value is high.
            List<MyPhysicalItemDefinition> fitting = types.FindAll(t => wanted / PriceOf(t.Id) * t.Volume <= CargoVolume);
            if (fitting.Count == 0)
            {
                types.Sort((a, b) => (PriceOf(b.Id) / b.Volume).CompareTo(PriceOf(a.Id) / a.Volume));
                fitting.Add(types[0]);
            }
            item = fitting[random.Next(fitting.Count)];
            return (int)Math.Max(1, Math.Min(wanted / PriceOf(item.Id), CargoVolume / item.Volume));
        }

        List<MyPhysicalItemDefinition> CargoTypes()
        {
            var types = new List<MyPhysicalItemDefinition>();
            foreach (string name in CargoItems)
            {
                MyPhysicalItemDefinition item;
                if (MyDefinitionManager.Static.TryGetDefinition(MyDefinitionId.Parse("MyObjectBuilder_Ingot/" + name), out item)
                    && item.Volume > 0 && PriceOf(item.Id) > 0)
                    types.Add(item);
            }
            return types;
        }

        static bool IsOnGround(IMyFactionStation station)
        {
            return station.Type == MyStationTypeEnum.Outpost;
        }

        // ---------------------------------------------------------------- what a lot is worth

        Wreck Examine(Source source, int seed, Extra extra)
        {
            MyObjectBuilder_CubeGrid[] grids = GridsOf(source.Prefab, seed, extra);
            if (grids == null)
                return null;

            var wreck = new Wreck { Prefab = source.Prefab, Kind = source.Kind, Seed = seed };
            double value = 0, fullValue = 0;
            bool gyro = false, wheels = false, thrust = false, air = false, space = false;

            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                // Mission wrecks are always static. Anything else that is static is a station.
                if (source.Kind != Kind.MissionWreck && grid.IsStatic)
                    return null;

                float cell = grid.GridSizeEnum == MyCubeSize.Large ? 2.5f : 0.5f;
                wreck.LargeGrid |= grid.GridSizeEnum == MyCubeSize.Large;

                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    MyDefinitionId id = block.GetId();
                    string name = id.ToString();
                    if (IsSpecial(name))
                        return null;
                    gyro |= name.Contains("Gyro");
                    wheels |= name.Contains("Suspension");
                    wreck.Cockpit |= name.Contains("Cockpit");
                    wreck.Hold |= name.Contains("CargoContainer");
                    thrust |= name.Contains("Thrust");
                    air |= name.Contains("Thrust") && (name.Contains("Atmospheric") || name.Contains("Hydrogen"));
                    space |= name.Contains("Thrust") && !name.Contains("Atmospheric");

                    MyCubeBlockDefinition type = MyDefinitionManager.Static.GetCubeBlockDefinition(id);
                    if (type == null)
                        continue;
                    wreck.Blocks++;
                    AddParts(type, block.BuildPercent, ref value, ref fullValue);
                }

                Vector3 low, high;
                if (Extent(grid, out low, out high))
                    wreck.Radius = Math.Max(wreck.Radius, (high - low).Length() / 2 + cell * 2);
            }

            // Buildings are not auctioned. Some mission wrecks only have a gyroscope left to tell them apart.
            bool isShip = thrust || wheels || (gyro && source.Kind == Kind.MissionWreck);
            if (!isShip || value < 1 || (source.Kind != Kind.MissionWreck && wreck.Blocks > MostBlocks))
                return null;
            // Several grids are only certain to belong together when they are wheels.
            if (source.Kind != Kind.MissionWreck && grids.Length > 1 && !wheels)
                return null;
            if (source.Kind != Kind.MissionWreck)
            {
                source.InSpace = space;
                source.OnGround = (air || wheels) && wreck.Radius <= LargestOnGround; // the winner must find flat ground for it
                if (!source.InSpace && !source.OnGround)
                    return null;
            }

            wreck.PartsValue = (long)value;
            wreck.PartsPercent = (int)Math.Round(100 * value / fullValue);
            wreck.Title = TitleOf(source.Prefab);
            return wreck;
        }

        // The corners of a grid around its own origin, in metres.
        internal static bool Extent(MyObjectBuilder_CubeGrid grid, out Vector3 low, out Vector3 high)
        {
            float cell = grid.GridSizeEnum == MyCubeSize.Large ? 2.5f : 0.5f;
            low = new Vector3(float.MaxValue);
            high = new Vector3(float.MinValue);
            foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
            {
                Vector3I cellPosition = block.Min;
                Vector3 position = (Vector3)cellPosition * cell;
                low = Vector3.Min(low, position);
                high = Vector3.Max(high, position);
            }
            return grid.CubeBlocks.Count > 0;
        }

        // The ship as the game describes it, or a damaged copy.
        static MyObjectBuilder_CubeGrid[] GridsOf(string prefab, int seed, Extra extra)
        {
            MyPrefabDefinition definition = MyDefinitionManager.Static.GetPrefabDefinition(prefab);
            if (definition == null || definition.CubeGrids == null || definition.CubeGrids.Length == 0)
                return null;
            if (seed == 0)
                return definition.CubeGrids;

            var grids = new MyObjectBuilder_CubeGrid[definition.CubeGrids.Length];
            for (int i = 0; i < grids.Length; i++)
                grids[i] = (MyObjectBuilder_CubeGrid)definition.CubeGrids[i].Clone();
            Damage(grids, new Random(seed), extra == Extra.WellKept);
            return grids;
        }

        // One to three hits take parts out of the blocks around them, and everything else is a little worn.
        // No block is removed completely, because the ship could fall apart. A well kept ship only has a little wear.
        static void Damage(MyObjectBuilder_CubeGrid[] grids, Random random, bool wellKept)
        {
            double state = 0;
            int blocks = 0;
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    state += block.BuildPercent;
                    blocks++;
                }
            }
            if (blocks == 0 || state / blocks < WholeShip)
                return; // a wreck already

            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                Vector3 low, high;
                if (!Extent(grid, out low, out high))
                    continue;
                float cell = grid.GridSizeEnum == MyCubeSize.Large ? 2.5f : 0.5f;
                double reach = Math.Max(cell * 2, (high - low).Length() * 0.35);

                var hits = new Vector3[wellKept ? 0 : random.Next(1, 4)];
                for (int i = 0; i < hits.Length; i++)
                    hits[i] = PositionOf(grid.CubeBlocks[random.Next(grid.CubeBlocks.Count)], cell);

                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    double built = 1 - random.NextDouble() * (wellKept ? 0.1 : 0.3);
                    foreach (Vector3 hit in hits)
                        built -= Math.Max(0, 1 - (PositionOf(block, cell) - hit).Length() / reach);
                    block.BuildPercent = Math.Min(block.BuildPercent, (float)Math.Max(0.1, built));
                    block.IntegrityPercent = Math.Min(block.IntegrityPercent, block.BuildPercent);
                }
            }
        }

        static Vector3 PositionOf(MyObjectBuilder_CubeBlock block, float cell)
        {
            Vector3I position = block.Min;
            return (Vector3)position * cell;
        }

        Wreck Pack(Source source, int seed)
        {
            MyDefinitionId id = MyDefinitionId.Parse(source.Prefab.Substring(Crate.Length));
            MyPhysicalItemDefinition item;
            MyCubeBlockDefinition container = MyDefinitionManager.Static.GetCubeBlockDefinition(MyDefinitionId.Parse(CrateBlock));
            long price = PriceOf(id);
            if (container == null || price <= 0 || !MyDefinitionManager.Static.TryGetDefinition(id, out item))
                return null;

            double wanted = SmallestCrate + new Random(seed).NextDouble() * (LargestCrate - SmallestCrate);
            double room = item.Volume > 0 ? CrateVolume / item.Volume : double.MaxValue;
            int amount = (int)Math.Max(1, Math.Min(wanted / price, room));

            double value = 0, fullValue = 0;
            AddParts(container, 1, ref value, ref fullValue);
            return new Wreck
            {
                Prefab = source.Prefab,
                Kind = Kind.Crate,
                Seed = seed,
                Title = "Crate of " + item.DisplayNameText,
                Items = amount,
                LargeGrid = true,
                Blocks = 1,
                PartsPercent = 100,
                PartsValue = (long)value + amount * price,
                Radius = 5
            };
        }

        // Parts go into a block in a fixed order, so a half built block only holds the first ones.
        internal void AddParts(MyCubeBlockDefinition type, float built, ref double value, ref double fullValue)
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
        internal long PriceOf(MyDefinitionId id)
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

        static readonly string[] NotInTitles = { "Salvage_", "Space_", "Planetary_", "Eco_", "Ship_", "Rover_", "Pirate_", "Encounter_", "Encounter ", "Bounty_", "DoM_" };

        // "Salvage_Space_RookGunship" and "Eco_Ship_RookGunship" become "Rook Gunship".
        public static string TitleOf(string prefab)
        {
            if (prefab.StartsWith(Crate))
                return prefab.Substring(prefab.IndexOf('/') + 1);
            string name = prefab;
            foreach (string part in NotInTitles)
                name = name.Replace(part, "");
            // The game numbers many of its ships, such as "C32_" or "RE06_".
            int code = name.IndexOf('_');
            bool isCode = code > 0 && code <= 4;
            for (int i = 0; i < code && isCode; i++)
                isCode = char.IsUpper(name[i]) || char.IsDigit(name[i]);
            if (isCode)
                name = name.Substring(code + 1);
            name = name.Replace('_', ' ').Trim();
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
            if (wreck.Kind != Kind.MissionWreck)
            {
                Create(wreck, start, forward, up, owner.IdentityId, grids);
                if (grids.Count == 0)
                    return "The ship could not be placed. Please try again.";
                Prepare(grids, owner.IdentityId, planet != null, spot, up);
                if (wreck.Kind == Kind.Crate)
                    Fill(grids, MyDefinitionId.Parse(wreck.Prefab.Substring(Crate.Length)), wreck.Items);
                MyPhysicalItemDefinition cargo;
                int amount = CargoOf(wreck, out cargo);
                if (amount > 0)
                    Fill(grids, cargo.Id, amount);
                done(spot);
                return null;
            }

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

        // Builds a damaged ship or a crate. The game's own prefab spawner cannot do that.
        static void Create(Wreck wreck, Vector3D position, Vector3D forward, Vector3D up, long owner, List<IMyCubeGrid> created)
        {
            MyObjectBuilder_CubeGrid[] grids = wreck.Kind == Kind.Crate ? CrateGrid() : GridsOf(wreck.Prefab, wreck.Seed, wreck.Extra);
            if (grids == null)
                return;

            MyObjectBuilder_CubeGrid main = grids[0];
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                if (grid.CubeBlocks.Count > main.CubeBlocks.Count)
                    main = grid;
            }

            // The middle of the main grid goes to the position, upright. Wheels and other attached grids keep their place next to it.
            Vector3 low, high;
            Extent(main, out low, out high);
            MatrixD target = MatrixD.CreateWorld(position, forward, up);
            target.Translation = position - Vector3D.TransformNormal((Vector3D)(low + high) * 0.5, target);
            MatrixD move = MatrixD.Invert(MatrixOf(main)) * target;

            MyAPIGateway.Entities.RemapObjectBuilderCollection(grids);
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                grid.PositionAndOrientation = new MyPositionAndOrientation(MatrixOf(grid) * move);
                grid.PersistentFlags |= MyPersistentEntityFlags2.InScene;
                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    block.Owner = block.BuiltBy = owner;
                    block.ShareMode = MyOwnershipShareModeEnum.Faction;
                }
            }
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                var entity = MyAPIGateway.Entities.CreateFromObjectBuilderAndAdd(grid) as IMyCubeGrid;
                if (entity != null)
                    created.Add(entity);
            }
        }

        static MatrixD MatrixOf(MyObjectBuilder_CubeGrid grid)
        {
            return grid.PositionAndOrientation.HasValue ? grid.PositionAndOrientation.Value.GetMatrix() : MatrixD.Identity;
        }

        static MyObjectBuilder_CubeGrid[] CrateGrid()
        {
            var grid = new MyObjectBuilder_CubeGrid
            {
                GridSizeEnum = MyCubeSize.Large,
                PersistentFlags = MyPersistentEntityFlags2.CastShadows | MyPersistentEntityFlags2.InScene,
                DisplayName = "Auction crate"
            };
            grid.CubeBlocks.Add((MyObjectBuilder_CubeBlock)MyObjectBuilderSerializer.CreateNewObject((SerializableDefinitionId)MyDefinitionId.Parse(CrateBlock)));
            return new[] { grid };
        }

        // Into the biggest cargo container.
        static void Fill(List<IMyCubeGrid> grids, MyDefinitionId id, int amount)
        {
            var item = (MyObjectBuilder_PhysicalObject)MyObjectBuilderSerializer.CreateNewObject((SerializableDefinitionId)id);
            IMyInventory biggest = null;
            var blocks = new List<IMySlimBlock>();
            foreach (IMyCubeGrid grid in grids)
            {
                blocks.Clear();
                grid.GetBlocks(blocks, b => b.FatBlock is IMyCargoContainer);
                foreach (IMySlimBlock block in blocks)
                {
                    IMyInventory inventory = block.FatBlock.GetInventory(0);
                    if (inventory != null && (biggest == null || (double)inventory.MaxVolume > (double)biggest.MaxVolume))
                        biggest = inventory;
                }
            }
            if (biggest != null)
                biggest.AddItems(amount, item);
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
