using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Definitions.SessionComponents;

namespace HardEconomy
{
    // What ores and ingots are worth, read from the loaded game and mods.
    class ItemValues
    {
        public struct Resource
        {
            public string Ore;         // subtype of the ore, also for its ingot
            public MyDefinitionId OreId;
            public double Value;       // price of one unit before any multiplier, 0 = unknown
            public double OrePerUnit;  // how much ore one unit takes
        }

        readonly Dictionary<MyDefinitionId, MyPhysicalItemDefinition> items =
            new Dictionary<MyDefinitionId, MyPhysicalItemDefinition>(MyDefinitionId.Comparer);
        readonly Dictionary<MyDefinitionId, Resource> resources =
            new Dictionary<MyDefinitionId, Resource>(MyDefinitionId.Comparer);

        readonly Dictionary<MyDefinitionId, double> basePrices =
            new Dictionary<MyDefinitionId, double>(MyDefinitionId.Comparer);

        // How much cheaper deep space stations sell, 0.1 = 10%.
        public readonly float DeepSpaceDiscount;

        // How much cheaper stations sell to players with the best reputation, and how much more they pay them.
        public readonly float FriendlyDiscount, FriendlyBonus;

        public ItemValues(float ingotBonus)
        {
            var economies = MyDefinitionManager.Static.GetAllDefinitions<MySessionComponentEconomyDefinition>();
            if (economies != null)
            {
                foreach (var economy in economies)
                {
                    DeepSpaceDiscount = economy.DeepSpaceStationStoreBonus;
                    FriendlyDiscount = economy.OffersFriendlyBonus;
                    FriendlyBonus = economy.OrdersFriendlyBonus;
                }
            }

            foreach (var definition in MyDefinitionManager.Static.GetAllDefinitions())
            {
                var item = definition as MyPhysicalItemDefinition;
                if (item == null)
                    continue;
                items[item.Id] = item;
                if (IsType(item.Id, "MyObjectBuilder_Ore") && item.MinimalPricePerUnit > 0)
                    resources[item.Id] = new Resource { Ore = item.Id.SubtypeName, OreId = item.Id, Value = item.MinimalPricePerUnit, OrePerUnit = 1 };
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
                resources[to.Id] = new Resource { Ore = ore.Ore, OreId = ore.OreId, Value = ore.Value * orePerUnit * ingotBonus, OrePerUnit = orePerUnit };
            }
        }

        // Ores with a price, and the ingots made from them.
        public Dictionary<MyDefinitionId, Resource> Resources { get { return resources; } }

        public bool TryGetResource(MyDefinitionId id, out Resource resource)
        {
            return resources.TryGetValue(id, out resource);
        }

        public MyPhysicalItemDefinition Definition(MyDefinitionId id)
        {
            MyPhysicalItemDefinition item;
            return items.TryGetValue(id, out item) ? item : null;
        }

        // The game's own price before any multiplier: set on the item, or worked out from its recipe. 0 = unknown.
        public double BasePrice(MyDefinitionId id)
        {
            double price;
            if (basePrices.TryGetValue(id, out price))
                return price;
            basePrices[id] = 0; // stops recipes that lead back to themselves

            MyPhysicalItemDefinition item = Definition(id);
            if (item == null)
                return 0;
            if (item.MinimalPricePerUnit > 0)
                return basePrices[id] = item.MinimalPricePerUnit;

            MyBlueprintDefinitionBase recipe;
            if (!MyDefinitionManager.Static.TryGetBlueprintDefinitionByResultId(id, out recipe))
                return 0;

            double made = 0;
            foreach (MyBlueprintDefinitionBase.Item result in recipe.Results)
            {
                if (result.Id.Equals(id))
                    made = (double)result.Amount;
            }
            if (made <= 0)
                return 0;

            double cost = 0;
            foreach (MyBlueprintDefinitionBase.Item needed in recipe.Prerequisites)
                cost += BasePrice(needed.Id) * (double)needed.Amount;

            if (!item.IsIngot)
            {
                cost /= MyAPIGateway.Session.AssemblerEfficiencyMultiplier;
                cost *= 1 + Math.Log(recipe.BaseProductionTimeInSeconds + 1) / MyAPIGateway.Session.AssemblerSpeedMultiplier;
            }
            return basePrices[id] = cost / made;
        }

        public static bool IsOreOrIngot(MyDefinitionId id)
        {
            return IsType(id, "MyObjectBuilder_Ore") || IsType(id, "MyObjectBuilder_Ingot");
        }

        static bool IsType(MyDefinitionId id, string type)
        {
            return id.TypeId.ToString() == type;
        }
    }
}
