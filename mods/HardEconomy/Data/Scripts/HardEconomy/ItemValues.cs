using System.Collections.Generic;
using Sandbox.Definitions;
using VRage.Game;

namespace HardEconomy
{
    // What ores and ingots are worth, read from the loaded game and mods.
    class ItemValues
    {
        public struct Resource
        {
            public string Ore;         // subtype of the ore, also for its ingot
            public double Value;       // price of one unit before any multiplier, 0 = unknown
            public double OrePerUnit;  // how much ore one unit takes
        }

        readonly Dictionary<MyDefinitionId, MyPhysicalItemDefinition> items =
            new Dictionary<MyDefinitionId, MyPhysicalItemDefinition>(MyDefinitionId.Comparer);
        readonly Dictionary<MyDefinitionId, Resource> resources =
            new Dictionary<MyDefinitionId, Resource>(MyDefinitionId.Comparer);

        public ItemValues(float ingotBonus)
        {
            foreach (var definition in MyDefinitionManager.Static.GetAllDefinitions())
            {
                var item = definition as MyPhysicalItemDefinition;
                if (item == null)
                    continue;
                items[item.Id] = item;
                if (IsType(item.Id, "MyObjectBuilder_Ore") && item.MinimalPricePerUnit > 0)
                    resources[item.Id] = new Resource { Ore = item.Id.SubtypeName, Value = item.MinimalPricePerUnit, OrePerUnit = 1 };
            }

            // Ingots have no price of their own, so find the recipe that makes them from the ore of the same name.
            foreach (var blueprint in MyDefinitionManager.Static.GetBlueprintDefinitions())
            {
                if (blueprint.Prerequisites == null || blueprint.Prerequisites.Length != 1
                    || blueprint.Results == null || blueprint.Results.Length != 1)
                    continue;

                var from = blueprint.Prerequisites[0];
                var to = blueprint.Results[0];
                Resource ore;
                if (!IsType(from.Id, "MyObjectBuilder_Ore") || !IsType(to.Id, "MyObjectBuilder_Ingot")
                    || from.Id.SubtypeName != to.Id.SubtypeName || resources.ContainsKey(to.Id)
                    || !resources.TryGetValue(from.Id, out ore) || (double)to.Amount <= 0)
                    continue;

                double orePerUnit = (double)from.Amount / (double)to.Amount;
                resources[to.Id] = new Resource { Ore = ore.Ore, Value = ore.Value * orePerUnit * ingotBonus, OrePerUnit = orePerUnit };
            }
        }

        public bool TryGetResource(MyDefinitionId id, out Resource resource)
        {
            return resources.TryGetValue(id, out resource);
        }

        public MyPhysicalItemDefinition Definition(MyDefinitionId id)
        {
            MyPhysicalItemDefinition item;
            return items.TryGetValue(id, out item) ? item : null;
        }

        static bool IsType(MyDefinitionId id, string type)
        {
            return id.TypeId.ToString() == type;
        }
    }
}
