using System;
using System.Collections.Generic;
using VRage.Game.ModAPI.Ingame.Utilities;

namespace HardEconomy
{
    // The rules of an auction: bids, refunds, NPC bidders and the clock. Knows nothing about the game world.
    // A player's money is taken when they bid and given back when they are outbid.
    public class AuctionHouse
    {
        const string Section = "Auction";
        const int LastMinute = 60;
        const double NpcBidChancePerSecond = 1.0 / 45;
        const double NpcHighestLimit = 1.6; // compared with the starting price

        static readonly string[] NpcNames = { "a scrap dealer", "a salvage crew", "a shipyard", "a collector" };

        public class Claim
        {
            public long Player;
            public string Wreck;
            public int Seed;
            public long StationId;
            public long Paid;
        }

        struct NpcBidder
        {
            public string Name;
            public long Limit;
        }

        readonly Action<long, long> pay;       // player, amount
        readonly Action<long, string> notify;   // player, message
        readonly Action<Claim> onWon;
        readonly Random random;
        readonly List<NpcBidder> npcs = new List<NpcBidder>();

        readonly Dictionary<long, string> news = new Dictionary<long, string>();

        public readonly List<Claim> Claims = new List<Claim>();

        public bool Live { get; private set; }
        public int Lot { get; private set; }
        public string Wreck { get; private set; }
        public int Seed { get; private set; }          // which damage or contents it has
        public string WreckTitle { get; private set; }
        public long StationId { get; private set; }
        public long StartPrice { get; private set; }
        public long HighBid { get; private set; }
        public long Leader { get; private set; }       // 0 = nobody or an NPC
        public string LeaderName { get; private set; }
        public int SecondsLeft { get; private set; }
        public string LastSale { get; private set; }   // how the previous auction ended
        public int SecondsToNext;

        long leaderPaid; // less than the bid when the store gave a reputation discount

        public AuctionHouse(Action<long, long> pay, Action<long, string> notify, Action<Claim> onWon, Random random)
        {
            this.pay = pay;
            this.notify = notify;
            this.onWon = onWon;
            this.random = random;
            Wreck = WreckTitle = LeaderName = LastSale = "";
        }

        public long NextBid
        {
            get { return HighBid == 0 ? StartPrice : HighBid + Math.Max(1, HighBid / 20); }
        }

        public void Start(string wreck, int seed, string title, long stationId, long startPrice, int seconds, int maxNpcs)
        {
            Live = true;
            Lot++;
            Wreck = wreck;
            Seed = seed;
            WreckTitle = title;
            StationId = stationId;
            StartPrice = Math.Max(1, startPrice);
            HighBid = Leader = leaderPaid = 0;
            LeaderName = "";
            SecondsLeft = seconds;

            // Limits are fixed now, so nobody can talk an NPC into paying more.
            npcs.Clear();
            int count = random.Next(maxNpcs + 1);
            for (int i = 0; i < count; i++)
            {
                double limit = StartPrice * (1 + random.NextDouble() * (NpcHighestLimit - 1));
                npcs.Add(new NpcBidder { Name = NpcNames[(Lot + i) % NpcNames.Length], Limit = (long)limit });
            }
        }

        // Returns null when the bid counts, otherwise the reason it does not. The caller moves the bidder's money.
        public string Bid(long player, string name, long amount, long paid)
        {
            if (!Live)
                return "There is no auction right now.";
            if (FindClaim(player) != null)
                return "Pick up what you already won first.";
            if (Leader == player)
                return "You already have the highest bid.";
            if (amount < NextBid)
                return "The next bid must be at least " + Money(NextBid) + ".";

            Accept(player, name, amount, paid);
            return null;
        }

        void Accept(long player, string name, long amount, long paid)
        {
            if (Leader != 0)
                notify(Leader, name + " outbid you on " + WreckTitle + " with " + Money(amount) + ". You got your money back.");
            RefundLeader();
            HighBid = amount;
            Leader = player;
            LeaderName = name;
            leaderPaid = paid;
            SecondsLeft = Math.Max(SecondsLeft, LastMinute);
        }

        void RefundLeader()
        {
            if (Leader != 0)
                pay(Leader, leaderPaid);
            Leader = leaderPaid = 0;
        }

        // Call once per second.
        public void Tick()
        {
            if (SecondsToNext > 0)
                SecondsToNext--;
            if (!Live)
                return;

            foreach (NpcBidder npc in npcs)
            {
                if (npc.Name != LeaderName && NextBid <= npc.Limit && random.NextDouble() < NpcBidChancePerSecond)
                {
                    Accept(0, npc.Name, NextBid, 0);
                    break;
                }
            }

            if (--SecondsLeft <= 0)
                Finish();
        }

        public void Finish()
        {
            if (!Live)
                return;

            Live = false;
            LastSale = WreckTitle + (HighBid > 0 ? ": " + Money(HighBid) + ", " + LeaderName : ": no bids");
            if (Leader != 0)
            {
                var claim = new Claim { Player = Leader, Wreck = Wreck, Seed = Seed, StationId = StationId, Paid = leaderPaid };
                Claims.Add(claim);
                onWon(claim);
            }
        }

        public void Cancel()
        {
            RefundLeader();
            Live = false;
        }

        public Claim FindClaim(long player)
        {
            foreach (Claim claim in Claims)
            {
                if (claim.Player == player)
                    return claim;
            }
            return null;
        }

        // Messages for players who were not playing at the time.
        public void AddNews(long player, string text)
        {
            string earlier;
            news[player] = news.TryGetValue(player, out earlier) ? earlier + " " + text : text;
        }

        public string TakeNews(long player)
        {
            string text;
            if (news.TryGetValue(player, out text))
                news.Remove(player);
            return text;
        }

        public string Save()
        {
            var ini = new MyIni();
            ini.Set(Section, "Live", Live);
            ini.Set(Section, "Lot", Lot);
            ini.Set(Section, "Wreck", Wreck);
            ini.Set(Section, "Seed", Seed);
            ini.Set(Section, "WreckTitle", WreckTitle);
            ini.Set(Section, "StationId", StationId);
            ini.Set(Section, "StartPrice", StartPrice);
            ini.Set(Section, "HighBid", HighBid);
            ini.Set(Section, "Leader", Leader);
            ini.Set(Section, "LeaderName", LeaderName);
            ini.Set(Section, "LeaderPaid", leaderPaid);
            ini.Set(Section, "SecondsLeft", SecondsLeft);
            ini.Set(Section, "SecondsToNext", SecondsToNext);
            ini.Set(Section, "LastSale", LastSale);

            ini.Set(Section, "Npcs", npcs.Count);
            for (int i = 0; i < npcs.Count; i++)
            {
                ini.Set(Section, "NpcName" + i, npcs[i].Name);
                ini.Set(Section, "NpcLimit" + i, npcs[i].Limit);
            }

            ini.Set(Section, "Claims", Claims.Count);
            for (int i = 0; i < Claims.Count; i++)
            {
                ini.Set(Section, "ClaimPlayer" + i, Claims[i].Player);
                ini.Set(Section, "ClaimWreck" + i, Claims[i].Wreck);
                ini.Set(Section, "ClaimSeed" + i, Claims[i].Seed);
                ini.Set(Section, "ClaimStation" + i, Claims[i].StationId);
                ini.Set(Section, "ClaimPaid" + i, Claims[i].Paid);
            }

            int message = 0;
            ini.Set(Section, "News", news.Count);
            foreach (var pair in news)
            {
                ini.Set(Section, "NewsPlayer" + message, pair.Key);
                ini.Set(Section, "NewsText" + message++, pair.Value);
            }
            return ini.ToString();
        }

        public bool Load(string text)
        {
            var ini = new MyIni();
            if (!ini.TryParse(text))
                return false;

            Live = ini.Get(Section, "Live").ToBoolean();
            Lot = ini.Get(Section, "Lot").ToInt32();
            Wreck = ini.Get(Section, "Wreck").ToString();
            Seed = ini.Get(Section, "Seed").ToInt32();
            WreckTitle = ini.Get(Section, "WreckTitle").ToString();
            StationId = ini.Get(Section, "StationId").ToInt64();
            StartPrice = ini.Get(Section, "StartPrice").ToInt64();
            HighBid = ini.Get(Section, "HighBid").ToInt64();
            Leader = ini.Get(Section, "Leader").ToInt64();
            LeaderName = ini.Get(Section, "LeaderName").ToString();
            leaderPaid = ini.Get(Section, "LeaderPaid").ToInt64();
            SecondsLeft = ini.Get(Section, "SecondsLeft").ToInt32();
            SecondsToNext = ini.Get(Section, "SecondsToNext").ToInt32();
            LastSale = ini.Get(Section, "LastSale").ToString();

            npcs.Clear();
            int count = ini.Get(Section, "Npcs").ToInt32();
            for (int i = 0; i < count; i++)
            {
                npcs.Add(new NpcBidder
                {
                    Name = ini.Get(Section, "NpcName" + i).ToString(),
                    Limit = ini.Get(Section, "NpcLimit" + i).ToInt64()
                });
            }

            Claims.Clear();
            count = ini.Get(Section, "Claims").ToInt32();
            for (int i = 0; i < count; i++)
            {
                Claims.Add(new Claim
                {
                    Player = ini.Get(Section, "ClaimPlayer" + i).ToInt64(),
                    Wreck = ini.Get(Section, "ClaimWreck" + i).ToString(),
                    Seed = ini.Get(Section, "ClaimSeed" + i).ToInt32(),
                    StationId = ini.Get(Section, "ClaimStation" + i).ToInt64(),
                    Paid = ini.Get(Section, "ClaimPaid" + i).ToInt64()
                });
            }

            news.Clear();
            count = ini.Get(Section, "News").ToInt32();
            for (int i = 0; i < count; i++)
                news[ini.Get(Section, "NewsPlayer" + i).ToInt64()] = ini.Get(Section, "NewsText" + i).ToString();
            return true;
        }

        public static string Money(long amount)
        {
            return amount.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) + " SC";
        }
    }
}
