using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;

namespace SharedCargo
{
    // Keeps one CargoPool per ship or station.
    // "Mechanical" groups are grids joined by rotors, hinges and pistons. Connectors and landing gear don't count.
    //
    // Runs on the server and on every client: the game doesn't sync inventory limits, so each works them out.
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class SharedCargoSession : MySessionComponentBase
    {
        const GridLinkTypeEnum Link = GridLinkTypeEnum.Mechanical;
        const int RefreshTicks = 100;   // catches containers that broke or got repaired
        const int AnnounceTicks = 60;

        readonly Dictionary<IMyGridGroupData, CargoPool> pools = new Dictionary<IMyGridGroupData, CargoPool>();
        bool running;
        bool restoreNeeded;
        int tick;

        public override void BeforeStart()
        {
            running = true;
            MyAPIGateway.GridGroups.OnGridGroupCreated += OnGroupCreated;
            MyAPIGateway.GridGroups.OnGridGroupDestroyed += OnGroupDestroyed;

            foreach (var group in MyAPIGateway.GridGroups.GetGridGroups(Link, new List<IMyGridGroupData>()))
                OnGroupCreated(group);
        }

        protected override void UnloadData()
        {
            // The game clears its grid group events itself, possibly before this runs, so only stop listening.
            running = false;
            foreach (var pool in pools.Values)
                pool.Close();
            pools.Clear();
        }

        public override void UpdateAfterSimulation()
        {
            tick++;
            bool refresh = restoreNeeded || tick % RefreshTicks == 0;
            bool announce = tick % AnnounceTicks == 0 && IsInventoryScreenOpen();
            restoreNeeded = false;

            foreach (var pool in pools.Values)
            {
                pool.Update();
                if (refresh)
                    pool.Share();
                if (announce)
                    pool.AnnounceLimits();
            }
        }

        // The game calls this just before it takes the snapshot of all grids for a save. SaveData comes after it.
        public override MyObjectBuilder_SessionComponent GetObjectBuilder()
        {
            foreach (var pool in pools.Values)
                pool.PrepareForSave();
            restoreNeeded = true;

            return base.GetObjectBuilder();
        }

        public override void SaveData()
        {
            foreach (var pool in pools.Values)
                pool.Share();
        }

        void OnGroupCreated(IMyGridGroupData group)
        {
            if (running && group.LinkType == Link && !pools.ContainsKey(group))
                pools.Add(group, new CargoPool(group));
        }

        void OnGroupDestroyed(IMyGridGroupData group)
        {
            CargoPool pool;
            if (running && pools.TryGetValue(group, out pool))
            {
                pool.Close();
                pools.Remove(group);
            }
        }

        static bool IsInventoryScreenOpen()
        {
            return !MyAPIGateway.Utilities.IsDedicated
                && MyAPIGateway.Gui.GetCurrentScreen == MyTerminalPageEnum.Inventory;
        }
    }
}
