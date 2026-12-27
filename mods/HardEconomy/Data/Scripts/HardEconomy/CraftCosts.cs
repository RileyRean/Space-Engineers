using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.ModAPI;
using VRage.Game;

namespace HardEconomy
{
    // The least that an item can cost a player: bought at the cheapest station, or made from ore and other
    // items bought there. Stations pay less than this, so buying, crafting and selling is never a business.
    class CraftCosts
    {
        const double Share = 0.9; // what stations pay at most, compared with the cost
        const int Rounds = 6;     // items are made of items that are made of items

        readonly Dictionary<MyDefinitionId, double> costs = new Dictionary<MyDefinitionId, double>(MyDefinitionId.Comparer);
        readonly ItemValues values;

        public CraftCosts(ItemValues values)
        {
            this.values = values;
        }

        // A station type sells this, for this many times its base price.
        public void AddOffer(MyDefinitionId id, double multiplier)
        {
            double price = values.BasePrice(id) * multiplier * (1 - values.DeepSpaceDiscount) * (1 - values.FriendlyDiscount);
            if (price > 0)
                Lower(id, price);
        }

        // Call this after the last AddOffer. bestYield is what the best refinery gets out of ore, compared with its recipe.
        public void WorkOut(double bestYield)
        {
            // Ingots only count as made from their own ore. Mods that recycle would make circles here.
            foreach (var pair in values.Resources)
            {
                double ore;
                if (pair.Value.OreId.Equals(pair.Key) || !costs.TryGetValue(pair.Value.OreId, out ore))
                    continue;
                Lower(pair.Key, ore * pair.Value.OrePerUnit / bestYield);
            }

            for (int i = 0; i < Rounds; i++)
            {
                bool changed = false;
                foreach (var recipe in MyDefinitionManager.Static.GetBlueprintDefinitions())
                    changed |= Craft(recipe);
                if (!changed)
                    break;
            }
        }

        bool Craft(MyBlueprintDefinitionBase recipe)
        {
            if (recipe.Prerequisites == null || recipe.Prerequisites.Length == 0 || recipe.Results == null)
                return false;

            double cost = 0;
            foreach (MyBlueprintDefinitionBase.Item needed in recipe.Prerequisites)
            {
                double one;
                if (!costs.TryGetValue(needed.Id, out one))
                    return false; // no station sells what it takes
                cost += one * (double)needed.Amount;
            }
            cost /= MyAPIGateway.Session.AssemblerEfficiencyMultiplier;

            // Several results share the cost by what they are worth.
            double worth = 0;
            foreach (MyBlueprintDefinitionBase.Item made in recipe.Results)
                worth += values.BasePrice(made.Id) * (double)made.Amount;
            if (worth <= 0)
                return false;

            bool changed = false;
            foreach (MyBlueprintDefinitionBase.Item made in recipe.Results)
            {
                double price = values.BasePrice(made.Id);
                if (price > 0 && !ItemValues.IsOreOrIngot(made.Id))
                    changed |= Lower(made.Id, cost * price / worth);
            }
            return changed;
        }

        bool Lower(MyDefinitionId id, double cost)
        {
            double old;
            if (costs.TryGetValue(id, out old) && old <= cost * 1.000001)
                return false;
            costs[id] = cost;
            return true;
        }

        // The most a station may pay, also for players whose good reputation gets them a bonus.
        public int Limit(MyDefinitionId id, int price)
        {
            double cost;
            if (!costs.TryGetValue(id, out cost))
                return price;
            return (int)Math.Max(1, Math.Min(price, Math.Floor(cost * Share / (1 + values.FriendlyBonus))));
        }
    }
}
