using System;
using System.Collections.Generic;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRageMath;

namespace HardEconomy
{
    // Every ship a shipyard can sell: the ones stations normally sell, cargo ships, drifting ships, drones and
    // pirate ships, including those of other mods. The list of candidates is the one the auctions use.
    class ShipCatalog
    {
        const double LargestRadius = 60;   // metres, the game looks for a free place of this size at stations in space
        const double WorkingShip = 0.7;    // value of the parts in it compared with the finished ship, below that it is a wreck

        // The names of things that have engines but are not whole ships. The auctions already leave out stations and missiles.
        static readonly string[] NotForSale = { "Wreck", "Debris", "Outpost", "Depot", "LogisticsPost", "SmallShipyard", "FreightPlate", "Modules", "Satellite" };

        public class Ship
        {
            public string Prefab;
            public AuctionWrecks.Kind Kind;
            public int Blocks;
            public int Pcu;
            public double Radius;
            public int Price; // the game's normal price, before the preset's multiplier
            public bool Space, Air, Airless; // where it can fly or drive
        }

        readonly AuctionWrecks source = new AuctionWrecks();
        readonly HashSet<string> leaveOut;
        readonly int mostBlocks;
        int next;

        public readonly List<Ship> Ships = new List<Ship>();
        public readonly List<string> Skipped = new List<string>(); // with the reason, for the log

        public ShipCatalog(List<MyFactionTypeDefinition> factionTypes, IEnumerable<string> leaveOut, int mostBlocks)
        {
            this.leaveOut = new HashSet<string>(leaveOut, StringComparer.OrdinalIgnoreCase);
            this.mostBlocks = mostBlocks;
            source.Find(factionTypes);
            source.All.RemoveAll(s => s.Kind == AuctionWrecks.Kind.MissionWreck || s.Kind == AuctionWrecks.Kind.Crate);
        }

        public bool Ready { get { return next >= source.All.Count; } }

        // Reads one ship file per call, because reading them all at once would freeze the game.
        public void ReadNext()
        {
            if (Ready)
                return;
            AuctionWrecks.Source candidate = source.All[next++];
            Ship ship;
            string problem = Examine(candidate, out ship);
            if (problem == null)
                Ships.Add(ship);
            else
                Skipped.Add(candidate.Prefab + ": " + problem);

            // Otherwise the contents of every ship file would stay in memory. The game reads it again when it is needed.
            MyPrefabDefinition definition = MyDefinitionManager.Static.GetPrefabDefinition(candidate.Prefab);
            if (definition != null)
                definition.Unload();
        }

        // Returns why it cannot be sold, or null.
        string Examine(AuctionWrecks.Source candidate, out Ship ship)
        {
            ship = new Ship { Prefab = candidate.Prefab, Kind = candidate.Kind };
            if (leaveOut.Contains(candidate.Prefab))
                return "left out in the settings";
            if (candidate.Kind != AuctionWrecks.Kind.StationShip)
            {
                foreach (string name in NotForSale)
                {
                    if (candidate.Prefab.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                        return "not a ship";
                }
            }

            MyPrefabDefinition definition = MyDefinitionManager.Static.GetPrefabDefinition(candidate.Prefab);
            if (definition == null || definition.CubeGrids == null || definition.CubeGrids.Length == 0)
                return "not in the game";
            MyObjectBuilder_CubeGrid[] grids = definition.CubeGrids;

            double value = 0, fullValue = 0, contents = 0;
            bool gyro = false, wheels = false, controls = false, ion = false, air = false, hydrogen = false;

            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                if (grid.IsStatic)
                    return "a station";

                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    MyDefinitionId id = block.GetId();
                    string name = id.ToString();
                    if (AuctionWrecks.IsSpecial(name))
                        return "contains " + name;

                    MyCubeBlockDefinition type = MyDefinitionManager.Static.GetCubeBlockDefinition(id);
                    if (type == null)
                        continue;

                    gyro |= name.Contains("Gyro");
                    wheels |= name.Contains("Suspension");
                    controls |= name.Contains("Cockpit") || name.Contains("RemoteControl");
                    if (name.Contains("Thrust"))
                    {
                        if (name.Contains("Atmospheric"))
                            air = true;
                        else if (name.Contains("Hydrogen"))
                            hydrogen = true;
                        else
                            ion = true;
                    }

                    ship.Blocks++;
                    ship.Pcu += type.PCU;
                    source.AddParts(type, block.BuildPercent, ref value, ref fullValue);
                    string special = AddContents(block, ref contents);
                    if (special != null)
                        return "carries " + special;
                }
            }

            bool thrust = ion || air || hydrogen;
            if (!wheels && !(thrust && gyro))
                return "cannot move";
            if (!controls && candidate.Kind != AuctionWrecks.Kind.StationShip)
                return "has no cockpit or remote control";
            if (ship.Blocks > mostBlocks)
                return "too many blocks: " + ship.Blocks;
            if (fullValue <= 0 || value < fullValue * WorkingShip)
                return "a wreck";
            if (!IsConnected(grids))
                return "made of separate pieces";
            ship.Radius = RadiusOf(grids);
            if (ship.Radius > LargestRadius)
                return "too big: radius " + (int)ship.Radius + " m";

            ship.Space = ion || hydrogen;
            ship.Air = air || hydrogen || wheels;
            ship.Airless = ion || hydrogen || wheels;
            double price = value + contents;
            if (price > int.MaxValue)
                return "too expensive";
            ship.Price = Rounded(price);
            return null;
        }

        // The game rounds its own ship prices like this.
        static int Rounded(double price)
        {
            int step = price > 100000 ? 1000 : price > 10000 ? 100 : 1;
            return Math.Max(1, (int)(price / step) * step);
        }

        // ---------------------------------------------------------------- what is on board

        // Cargo ships are not empty. The cargo is part of the price, or it could be sold for a profit.
        // Returns the name of something too special to sell, or null.
        string AddContents(MyObjectBuilder_CubeBlock block, ref double value)
        {
            string special = null;
            if (block.ComponentContainer != null && block.ComponentContainer.Components != null)
            {
                foreach (MyObjectBuilder_ComponentContainer.ComponentData part in block.ComponentContainer.Components)
                {
                    special = special ?? AddInventory(part.Component as MyObjectBuilder_Inventory, ref value);
                    var several = part.Component as MyObjectBuilder_InventoryAggregate;
                    if (several == null || several.Inventories == null)
                        continue;
                    foreach (MyObjectBuilder_InventoryBase inventory in several.Inventories)
                        special = special ?? AddInventory(inventory as MyObjectBuilder_Inventory, ref value);
                }
            }

            // Older ship files keep the items in the block itself.
            var reactor = block as MyObjectBuilder_Reactor;
            if (reactor != null)
                special = special ?? AddInventory(reactor.Inventory, ref value);
            var cargo = block as MyObjectBuilder_CargoContainer;
            if (cargo != null)
            {
                special = special ?? AddLoot(cargo.ContainerType, ref value);
            }
            return special;
        }

        string AddInventory(MyObjectBuilder_Inventory inventory, ref double value)
        {
            if (inventory == null || inventory.Items == null)
                return null;
            foreach (MyObjectBuilder_InventoryItem item in inventory.Items)
            {
                if (item.PhysicalContent == null)
                    continue;
                MyDefinitionId id = item.PhysicalContent.GetId();
                if (AuctionWrecks.IsSpecial(id.ToString()))
                    return id.ToString();
                value += (double)item.Amount * source.PriceOf(id);
            }
            return null;
        }

        // Some containers are filled at random when the ship appears. Counts the most that can be in there.
        string AddLoot(string containerType, ref double value)
        {
            if (string.IsNullOrEmpty(containerType))
                return null;
            MyContainerTypeDefinition loot = MyDefinitionManager.Static.GetContainerTypeDefinition(containerType);
            if (loot == null || loot.Items == null)
                return null;

            double best = 0;
            foreach (MyContainerTypeDefinition.ContainerTypeItem item in loot.Items)
            {
                if (AuctionWrecks.IsSpecial(item.DefinitionId.ToString()))
                    return item.DefinitionId.ToString();
                best = Math.Max(best, (double)item.AmountMax * source.PriceOf(item.DefinitionId));
            }
            value += best * loot.CountMax;
            return null;
        }

        // ---------------------------------------------------------------- size and shape

        // Wheels, rotors, hinges and pistons hold several grids together. Anything else would drift apart.
        static bool IsConnected(MyObjectBuilder_CubeGrid[] grids)
        {
            if (grids.Length == 1)
                return true;

            var gridOfBlock = new Dictionary<long, int>();
            for (int i = 0; i < grids.Length; i++)
            {
                foreach (MyObjectBuilder_CubeBlock block in grids[i].CubeBlocks)
                {
                    if (block.EntityId != 0)
                        gridOfBlock[block.EntityId] = i;
                }
            }

            var group = new int[grids.Length];
            for (int i = 0; i < group.Length; i++)
                group[i] = i;
            for (int i = 0; i < grids.Length; i++)
            {
                foreach (MyObjectBuilder_CubeBlock block in grids[i].CubeBlocks)
                {
                    var joint = block as MyObjectBuilder_MechanicalConnectionBlock;
                    int other;
                    if (joint == null || !joint.TopBlockId.HasValue || !gridOfBlock.TryGetValue(joint.TopBlockId.Value, out other))
                        continue;
                    int from = group[other], to = group[i];
                    for (int j = 0; j < group.Length; j++)
                    {
                        if (group[j] == from)
                            group[j] = to;
                    }
                }
            }
            foreach (int number in group)
            {
                if (number != group[0])
                    return false;
            }
            return true;
        }

        static double RadiusOf(MyObjectBuilder_CubeGrid[] grids)
        {
            var box = BoundingBoxD.CreateInvalid();
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                Vector3 low, high;
                if (!AuctionWrecks.Extent(grid, out low, out high))
                    continue;
                MatrixD matrix = grid.PositionAndOrientation.HasValue ? grid.PositionAndOrientation.Value.GetMatrix() : MatrixD.Identity;
                Vector3D middle = Vector3D.Transform((low + high) * 0.5f, matrix);
                double radius = (high - low).Length() / 2 + (grid.GridSizeEnum == MyCubeSize.Large ? 2.5 : 0.5);
                box.Include(middle - new Vector3D(radius));
                box.Include(middle + new Vector3D(radius));
            }
            return box.HalfExtents.Max();
        }
    }
}
