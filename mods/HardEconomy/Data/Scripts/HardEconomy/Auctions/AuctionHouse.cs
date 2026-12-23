using System;
using System.Collections.Generic;
using VRage.Game.ModAPI.Ingame.Utilities;

namespace HardEconomy
{
    // The rules for all running auctions: who may bid, refunds, wins and when the next one starts.
    // Knows nothing about the game world.
    // A player's money is taken when they bid and given back when they are outbid.
    public class AuctionHouse
    {
        const string Section = "Auction";

        public class Claim
        {
            public long Player;
            public string Wreck;
            public int Seed;
            public AuctionWrecks.Extra Extra;
            public long StationId;
            public long Paid;
            public int FailedDeliveries; // not saved
        }

        readonly Action<long, long> pay;       // player, amount
        readonly Action<long, string> notify;   // player, message
        readonly Action<Claim> onWon;
        readonly Random random;
        readonly Dictionary<long, string> news = new Dictionary<long, string>();

        int lastId;

        public readonly List<AuctionLot> Lots = new List<AuctionLot>(); // running, oldest first
        public readonly List<Claim> Claims = new List<Claim>();
        public int ShipsPerPlayer = 2; // highest bids and ships to pick up together
        public int SecondsToNext;
        public string LastSale { get; private set; } // how the previous auction ended

        public AuctionHouse(Action<long, long> pay, Action<long, string> notify, Action<Claim> onWon, Random random)
        {
            this.pay = pay;
            this.notify = notify;
            this.onWon = onWon;
            this.random = random;
            LastSale = "";
        }

        public AuctionLot Start(AuctionWrecks.Wreck wreck, long stationId, long startPrice, long worth, int seconds, int maxNpcs)
        {
            var lot = new AuctionLot
            {
                Id = ++lastId,
                Wreck = wreck.Prefab,
                Seed = wreck.Seed,
                Extra = wreck.Extra,
                Title = wreck.Title,
                StationId = stationId,
                StartPrice = Math.Max(1, startPrice),
                Duration = seconds,
                SecondsLeft = seconds
            };
            lot.InviteNpcs(maxNpcs, worth, random);
            Lots.Add(lot);
            return lot;
        }

        public AuctionLot Find(int id)
        {
            foreach (AuctionLot lot in Lots)
            {
                if (lot.Id == id)
                    return lot;
            }
            return null;
        }

        // Returns null when the bid counts, otherwise the reason it does not. The caller takes the bidder's money.
        public string Bid(int id, long player, string name, long amount)
        {
            AuctionLot lot = Find(id);
            if (lot == null)
                return "That auction is over.";
            if (lot.Leader == player)
                return "You already have the highest bid.";
            if (ShipsOf(player) >= ShipsPerPlayer)
                return "You can have " + ShipsPerPlayer + " at a time, counting your highest bids and what you still have to pick up.";
            if (amount < lot.NextBid)
                return "The next bid must be at least " + Money(lot.NextBid) + ".";

            Accept(lot, player, name, amount, amount);
            return null;
        }

        int ShipsOf(long player)
        {
            int count = 0;
            foreach (AuctionLot lot in Lots)
            {
                if (lot.Leader == player)
                    count++;
            }
            foreach (Claim claim in Claims)
            {
                if (claim.Player == player)
                    count++;
            }
            return count;
        }

        void Accept(AuctionLot lot, long player, string name, long amount, long paid)
        {
            if (lot.Leader != 0)
                notify(lot.Leader, name + " outbid you on " + lot.Title + " with " + Money(amount) + ". You got your money back.");
            Refund(lot);
            lot.Accept(player, name, amount, paid);
        }

        void Refund(AuctionLot lot)
        {
            if (lot.Leader != 0)
                pay(lot.Leader, lot.LeaderPaid);
            lot.Leader = lot.LeaderPaid = 0;
        }

        // Call once per second.
        public void Tick()
        {
            if (SecondsToNext > 0)
                SecondsToNext--;

            for (int i = Lots.Count - 1; i >= 0; i--)
            {
                AuctionLot lot = Lots[i];
                string npc = lot.NextNpc(random);
                if (npc != null)
                    Accept(lot, 0, npc, lot.NextBid, 0);
                if (--lot.SecondsLeft <= 0)
                    Finish(lot);
            }
        }

        public void Finish(AuctionLot lot)
        {
            Lots.Remove(lot);
            LastSale = lot.Title + (lot.HighBid > 0 ? ": " + Money(lot.HighBid) + ", " + lot.LeaderName : ": no bids");
            if (lot.Leader == 0)
                return;

            var claim = new Claim
            {
                Player = lot.Leader,
                Wreck = lot.Wreck,
                Seed = lot.Seed,
                Extra = lot.Extra,
                StationId = lot.StationId,
                Paid = lot.LeaderPaid
            };
            Claims.Add(claim);
            onWon(claim);
        }

        public void Cancel()
        {
            foreach (AuctionLot lot in Lots)
                Refund(lot);
            Lots.Clear();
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
            ini.Set(Section, "LastId", lastId);
            ini.Set(Section, "SecondsToNext", SecondsToNext);
            ini.Set(Section, "LastSale", LastSale);

            ini.Set(Section, "Lots", Lots.Count);
            for (int i = 0; i < Lots.Count; i++)
                Lots[i].Save(ini, "Lot" + i);

            ini.Set(Section, "Claims", Claims.Count);
            for (int i = 0; i < Claims.Count; i++)
            {
                ini.Set(Section, "ClaimPlayer" + i, Claims[i].Player);
                ini.Set(Section, "ClaimWreck" + i, Claims[i].Wreck);
                ini.Set(Section, "ClaimSeed" + i, Claims[i].Seed);
                ini.Set(Section, "ClaimExtra" + i, (int)Claims[i].Extra);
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

            SecondsToNext = ini.Get(Section, "SecondsToNext").ToInt32();
            LastSale = ini.Get(Section, "LastSale").ToString();

            Lots.Clear();
            int count = ini.Get(Section, "Lots").ToInt32(-1);
            if (count < 0)
            {
                // Saved by a version that ran one auction at a time.
                if (ini.Get(Section, "Live").ToBoolean())
                    Lots.Add(AuctionLot.Load(ini, Section));
                lastId = ini.Get(Section, "Lot").ToInt32();
                SecondsToNext = 0; // it waited much longer for the next one
            }
            else
            {
                lastId = ini.Get(Section, "LastId").ToInt32();
                for (int i = 0; i < count; i++)
                    Lots.Add(AuctionLot.Load(ini, "Lot" + i));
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
                    Extra = (AuctionWrecks.Extra)ini.Get(Section, "ClaimExtra" + i).ToInt32(),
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
