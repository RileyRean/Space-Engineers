using System;
using System.Collections.Generic;
using VRage.Game.ModAPI.Ingame.Utilities;

namespace HardEconomy
{
    // One running auction: its bids, its clock and the NPCs that bid in it.
    public class AuctionLot
    {
        const int LastMinute = 60;
        const int EndGame = 600; // seconds before the end when the NPCs get serious
        const double NpcBidsBefore = 10; // attempts by each NPC before that
        const double NpcBidChanceAtEnd = 1.0 / 45; // per second

        static readonly string[] NpcNames = { "a scrap dealer", "a salvage crew", "a shipyard", "a collector" };

        struct NpcBidder
        {
            public string Name;
            public long Limit;
        }

        readonly List<NpcBidder> npcs = new List<NpcBidder>();

        public int Id;
        public string Wreck = "", Title = "";
        public int Seed;               // which damage or contents it has
        public AuctionWrecks.Extra Extra;
        public long StationId;
        public long StartPrice, HighBid;
        public long Leader;            // 0 = nobody or an NPC
        public string LeaderName = "";
        public long LeaderPaid;        // less than the bid when an earlier version gave a store discount
        public int Duration, SecondsLeft;

        public long NextBid
        {
            get { return HighBid == 0 ? StartPrice : HighBid + Math.Max(1, HighBid / 20); }
        }

        // The limits follow what the lot is worth, not its starting price, so a bargain is not always free money.
        // They are fixed now, so nobody can talk an NPC into paying more.
        public void InviteNpcs(int most, long worth, Random random)
        {
            const double Lowest = 0.45, Highest = 0.95; // compared with shop prices
            int count = random.Next(most + 1);
            for (int i = 0; i < count; i++)
            {
                double limit = worth * (Lowest + random.NextDouble() * (Highest - Lowest));
                npcs.Add(new NpcBidder { Name = NpcNames[(Id + i) % NpcNames.Length], Limit = (long)limit });
            }
        }

        public void Accept(long player, string name, long amount, long paid)
        {
            HighBid = amount;
            Leader = player;
            LeaderName = name;
            LeaderPaid = paid;
            SecondsLeft = Math.Max(SecondsLeft, LastMinute);
        }

        // The NPC that wants to bid this second, or null.
        public string NextNpc(Random random)
        {
            double chance = SecondsLeft <= EndGame ? NpcBidChanceAtEnd : NpcBidsBefore / Math.Max(EndGame, Duration);
            foreach (NpcBidder npc in npcs)
            {
                if (npc.Name != LeaderName && NextBid <= npc.Limit && random.NextDouble() < chance)
                    return npc.Name;
            }
            return null;
        }

        public void Save(MyIni ini, string section)
        {
            ini.Set(section, "Lot", Id);
            ini.Set(section, "Wreck", Wreck);
            ini.Set(section, "Seed", Seed);
            ini.Set(section, "Extra", (int)Extra);
            ini.Set(section, "WreckTitle", Title);
            ini.Set(section, "StationId", StationId);
            ini.Set(section, "StartPrice", StartPrice);
            ini.Set(section, "HighBid", HighBid);
            ini.Set(section, "Leader", Leader);
            ini.Set(section, "LeaderName", LeaderName);
            ini.Set(section, "LeaderPaid", LeaderPaid);
            ini.Set(section, "Duration", Duration);
            ini.Set(section, "SecondsLeft", SecondsLeft);
            ini.Set(section, "Npcs", npcs.Count);
            for (int i = 0; i < npcs.Count; i++)
            {
                ini.Set(section, "NpcName" + i, npcs[i].Name);
                ini.Set(section, "NpcLimit" + i, npcs[i].Limit);
            }
        }

        public static AuctionLot Load(MyIni ini, string section)
        {
            var lot = new AuctionLot
            {
                Id = ini.Get(section, "Lot").ToInt32(),
                Wreck = ini.Get(section, "Wreck").ToString(),
                Seed = ini.Get(section, "Seed").ToInt32(),
                Extra = (AuctionWrecks.Extra)ini.Get(section, "Extra").ToInt32(),
                Title = ini.Get(section, "WreckTitle").ToString(),
                StationId = ini.Get(section, "StationId").ToInt64(),
                StartPrice = ini.Get(section, "StartPrice").ToInt64(),
                HighBid = ini.Get(section, "HighBid").ToInt64(),
                Leader = ini.Get(section, "Leader").ToInt64(),
                LeaderName = ini.Get(section, "LeaderName").ToString(),
                LeaderPaid = ini.Get(section, "LeaderPaid").ToInt64(),
                SecondsLeft = ini.Get(section, "SecondsLeft").ToInt32()
            };
            lot.Duration = Math.Max(lot.SecondsLeft, ini.Get(section, "Duration").ToInt32());
            int count = ini.Get(section, "Npcs").ToInt32();
            for (int i = 0; i < count; i++)
            {
                lot.npcs.Add(new NpcBidder
                {
                    Name = ini.Get(section, "NpcName" + i).ToString(),
                    Limit = ini.Get(section, "NpcLimit" + i).ToInt64()
                });
            }
            return lot;
        }
    }
}
