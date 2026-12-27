using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;

namespace SharedCargo
{
    // The cargo containers of one ship or station: a grid plus its rotor, hinge and piston subgrids.
    //
    // Items stay in the container they were put in. What is shared is the room: every container's
    // limit is kept at "what it holds now + all free room in the pool". Any one container can then
    // take everything the pool has room for, and the total never exceeds the real capacity.
    public class CargoPool
    {
        class Container
        {
            public IMyCargoContainer Block;
            public MyInventory Inventory;
            public float BaseVolume;    // m3, before the world's inventory size setting
            public float Multiplier;    // the world's inventory size setting
            public double ShownLimit;   // limit last announced to an open terminal
            public double Limit;
        }

        // A limit of exactly 0 would make the game divide by zero when it works out how full a container is.
        const double MinVolume = 0.00001;

        readonly IMyGridGroupData group;
        readonly List<IMyCubeGrid> grids = new List<IMyCubeGrid>();
        readonly List<Container> containers = new List<Container>();
        bool rebuildNeeded = true;
        bool announcing;

        public CargoPool(IMyGridGroupData group)
        {
            this.group = group;
            group.OnGridAdded += OnGridsChanged;
            group.OnGridRemoved += OnGridsChanged;
        }

        public void Close()
        {
            group.OnGridAdded -= OnGridsChanged;
            group.OnGridRemoved -= OnGridsChanged;
            Detach();
        }

        // Called every tick. Changes to the grids are collected and handled once here.
        public void Update()
        {
            if (!rebuildNeeded)
                return;

            rebuildNeeded = false;
            Detach();
            Attach();
            Share();
        }

        // Gives every container its new limit.
        public void Share()
        {
            // Containers may already belong to another pool. The rebuild sorts that out.
            if (rebuildNeeded)
                return;

            double capacity = 0;
            double used = 0;

            foreach (var c in containers)
            {
                // Unfinished or broken containers add no room, but what is left in them still takes up room.
                if (c.Block.IsFunctional)
                    capacity += (double)c.BaseVolume * c.Multiplier;
                used += (double)c.Inventory.CurrentVolume;
            }

            double free = Math.Max(0, capacity - used);

            foreach (var c in containers)
            {
                c.Limit = Math.Max(MinVolume, (double)c.Inventory.CurrentVolume + free);
                SetVolume(c.Inventory, (float)(c.Limit / c.Multiplier));
            }
        }

        // The game stores limits in the save and drops items that don't fit when loading. So save the normal
        // limit, or just enough for the contents if there are more. That also makes the mod safe to remove.
        public void PrepareForSave()
        {
            if (rebuildNeeded)
                Update();

            foreach (var c in containers)
            {
                double held = (double)c.Inventory.CurrentVolume / c.Multiplier;
                SetVolume(c.Inventory, (float)Math.Max(c.BaseVolume, held * 1.001 + 0.001));
            }
        }

        // The terminal only redraws a container when its own contents change, so tell it when the limit moved.
        public void AnnounceLimits()
        {
            if (rebuildNeeded)
                return;

            announcing = true;
            try
            {
                foreach (var c in containers)
                {
                    if (Math.Abs(c.Limit - c.ShownLimit) < 0.0001)
                        continue;

                    c.ShownLimit = c.Limit;
                    c.Inventory.RaiseContentsChanged();
                }
            }
            finally
            {
                announcing = false;
            }
        }

        void Attach()
        {
            group.GetGrids(grids);

            foreach (var grid in grids)
            {
                grid.OnBlockAdded += OnBlockChanged;
                grid.OnBlockRemoved += OnBlockChanged;

                foreach (var block in grid.GetFatBlocks<IMyCargoContainer>())
                {
                    var inventory = block.GetInventory() as MyInventory;
                    if (inventory == null)
                        continue;

                    float baseVolume = GetBaseVolume(block);
                    if (baseVolume <= 0)
                        continue;

                    containers.Add(new Container
                    {
                        Block = block,
                        Inventory = inventory,
                        BaseVolume = baseVolume,
                        Multiplier = GetMultiplier(inventory),
                    });
                    inventory.ContentsChanged += OnContentsChanged;
                }
            }
        }

        void Detach()
        {
            foreach (var grid in grids)
            {
                grid.OnBlockAdded -= OnBlockChanged;
                grid.OnBlockRemoved -= OnBlockChanged;
            }
            grids.Clear();

            foreach (var c in containers)
                c.Inventory.ContentsChanged -= OnContentsChanged;
            containers.Clear();
        }

        void OnGridsChanged(IMyGridGroupData thisGroup, IMyCubeGrid grid, IMyGridGroupData otherGroup)
        {
            rebuildNeeded = true;
        }

        void OnBlockChanged(IMySlimBlock block)
        {
            if (block.FatBlock is IMyCargoContainer)
                rebuildNeeded = true;
        }

        // Handled right away, not at the end of the tick, so that two containers can't both take the last free room.
        void OnContentsChanged(MyInventoryBase inventory)
        {
            if (!announcing)
                Share();
        }

        static void SetVolume(MyInventory inventory, float volume)
        {
            // FixInventoryVolume only works on an inventory without a limit, so clear it first.
            inventory.ResetVolume();
            inventory.FixInventoryVolume(volume);
        }

        // Some inventories ignore the world's inventory size setting, so measure it instead of assuming.
        static float GetMultiplier(MyInventory inventory)
        {
            const float probe = 1000f;
            SetVolume(inventory, probe);

            float multiplier = inventory.MaxVolume == MyFixedPoint.MaxValue
                ? MyAPIGateway.Session.BlocksInventorySizeMultiplier    // creative mode: no limits
                : (float)inventory.MaxVolume / probe;

            return multiplier > 0 ? multiplier : 1f;
        }

        // The normal size comes from the block's definition. The inventory's own value can't be trusted,
        // as it may be a shared limit from a save or blueprint.
        static float GetBaseVolume(IMyCargoContainer block)
        {
            MyDefinitionId id = block.SlimBlock.BlockDefinition.Id;

            // Blocks can define their inventory separately. The game prefers that, so do the same.
            MyContainerDefinition components;
            if (MyComponentContainerExtension.TryGetContainerDefinition(id.TypeId, id.SubtypeId, out components)
                && components.DefaultComponents != null)
            {
                foreach (var part in components.DefaultComponents)
                {
                    MyComponentDefinitionBase found;
                    if (MyComponentContainerExtension.TryGetComponentDefinition(part.BuilderType, part.SubtypeId ?? id.SubtypeId, out found))
                    {
                        var definition = found as MyInventoryComponentDefinition;
                        if (definition != null)
                            return definition.Volume;
                    }
                }
            }

            var cargo = block.SlimBlock.BlockDefinition as MyCargoContainerDefinition;
            return cargo != null ? cargo.InventorySize.Volume : 0f;
        }
    }
}
