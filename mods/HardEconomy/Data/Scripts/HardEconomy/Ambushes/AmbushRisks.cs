using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using VRage.Game;

namespace HardEconomy
{
    // The game itself can send pirates after courier and hauling missions, but rarely does. Each of those mission
    // types has a risk level, a chance and a list of pirate ships. This makes the attacks more likely and earlier.
    // The pay in the same settings belongs to HardEconomySession and is left alone.
    class AmbushRisks
    {
        public struct Values
        {
            public float Chance; // of each attack, not of the whole mission
            public int Attacks;
            public float StationDistance, MinDelay, MaxDelay, BetweenAttacks; // metres and seconds
        }

        class Mission
        {
            public MyContractTypeDefinition Definition;
            public Values Normal, Changed;
        }

        readonly Dictionary<MyDefinitionId, Mission> missions = new Dictionary<MyDefinitionId, Mission>();

        public int Count { get { return missions.Count; } }

        // chances: for the whole mission, by risk level from low to high, from 0 to 1.
        public void Change(IEnumerable<MyContractTypeDefinition> definitions, float[] chances, Values wanted)
        {
            foreach (MyContractTypeDefinition definition in definitions)
            {
                MyContractRiskSettings risk;
                if (!TryGet(definition, out risk) || risk.RiskLevel <= 0 || risk.SpawnGroups == null || risk.SpawnGroups.Count == 0)
                    continue;

                var mission = new Mission { Definition = definition, Normal = Read(risk) };
                mission.Changed = wanted;
                mission.Changed.Attacks = Math.Max(1, risk.MaxSpawnEvents);
                mission.Changed.Chance = ChancePerAttack(chances[Math.Min(risk.RiskLevel, chances.Length) - 1], mission.Changed.Attacks);
                missions[definition.Id] = mission;
                Write(definition, mission.Changed);
            }
        }

        // The game rolls once for every possible attack, so two attacks need a lower chance each.
        public static float ChancePerAttack(float chanceForMission, int attacks)
        {
            return (float)(1 - Math.Pow(1 - chanceForMission, 1.0 / attacks));
        }

        // Definitions outlive the world.
        public void Undo()
        {
            foreach (Mission mission in missions.Values)
                Write(mission.Definition, mission.Normal);
            missions.Clear();
        }

        // Missions copy these values when someone accepts them, so this only counts for the next one.
        public void MakeCertain(bool certain)
        {
            foreach (Mission mission in missions.Values)
            {
                Write(mission.Definition, !certain ? mission.Changed : new Values
                {
                    Chance = 1,
                    Attacks = 1,
                    StationDistance = 1000,
                    MinDelay = 5,
                    MaxDelay = 10,
                    BetweenAttacks = 0
                });
            }
        }

        // The chance that pirates come at least once, or 0 for missions without risk.
        public float ChanceFor(MyDefinitionId id)
        {
            Mission mission;
            if (!missions.TryGetValue(id, out mission))
                return 0;
            Values now = Read(Get(mission.Definition));
            return (float)(1 - Math.Pow(1 - now.Chance, now.Attacks));
        }

        // All ships that can attack, for testing.
        public List<string> SpawnGroups()
        {
            var groups = new List<string>();
            foreach (Mission mission in missions.Values)
            {
                foreach (string group in Get(mission.Definition).SpawnGroups)
                {
                    if (!groups.Contains(group))
                        groups.Add(group);
                }
            }
            return groups;
        }

        static Values Read(MyContractRiskSettings risk)
        {
            return new Values
            {
                Chance = risk.HostileSpawnChance,
                Attacks = risk.MaxSpawnEvents,
                StationDistance = risk.MinDistanceFromStation,
                MinDelay = risk.MinSpawnDelaySeconds,
                MaxDelay = risk.MaxSpawnDelaySeconds,
                BetweenAttacks = risk.MinSecondsBetweenSpawns
            };
        }

        static void Write(MyContractTypeDefinition definition, Values values)
        {
            MyContractRiskSettings risk = Get(definition);
            risk.HostileSpawnChance = values.Chance;
            risk.MaxSpawnEvents = values.Attacks;
            risk.MinDistanceFromStation = values.StationDistance;
            risk.MinSpawnDelaySeconds = values.MinDelay;
            risk.MaxSpawnDelaySeconds = values.MaxDelay;
            risk.MinSecondsBetweenSpawns = values.BetweenAttacks;

            // A struct, so the changed copy has to go back.
            var courier = definition as MyContractTypeDeliverDefinition;
            if (courier != null)
                courier.RiskSettings = risk;
            var hauling = definition as MyContractTypeGridHaulingDefinition;
            if (hauling != null)
                hauling.RiskSettings = risk;
        }

        static MyContractRiskSettings Get(MyContractTypeDefinition definition)
        {
            MyContractRiskSettings risk;
            TryGet(definition, out risk);
            return risk;
        }

        static bool TryGet(MyContractTypeDefinition definition, out MyContractRiskSettings risk)
        {
            var courier = definition as MyContractTypeDeliverDefinition;
            var hauling = definition as MyContractTypeGridHaulingDefinition;
            risk = courier != null ? courier.RiskSettings : hauling != null ? hauling.RiskSettings : default(MyContractRiskSettings);
            return courier != null || hauling != null;
        }
    }
}
