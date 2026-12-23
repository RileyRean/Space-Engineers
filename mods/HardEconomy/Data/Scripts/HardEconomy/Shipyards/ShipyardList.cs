using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Definitions;

namespace HardEconomy
{
    // Decides which stations are shipyards and keeps their stock: ships leave after some hours, and others take their place.
    // The place of a ship that was bought stays empty for longer.
    class ShipyardList
    {
        const int SecondsHidden = 3;        // a new listing cannot be bought until StationMarket has raised its price
        static readonly int[] KindShares = { 0, 40, 35, 25, 0 }; // station ships, cargo and drifting ships, drones and pirates, in percent

        // One ship that we put up for sale.
        internal class Listing
        {
            public long Id;        // 0 while it is waiting to be listed again
            public string Prefab;
            public double Leaves; // on our own clock, in hours
            public int Hidden;    // seconds left before it can be bought
        }

        // The place of a ship that was bought. The same ship does not come back before it is filled again.
        internal class Gap
        {
            public string Prefab;
            public double Since; // on our own clock, in hours
        }

        public class Yard
        {
            public IMyFactionStation Station;
            internal readonly List<Listing> Listings = new List<Listing>();
            internal readonly List<Gap> Gaps = new List<Gap>();
            public bool Active;
        }

        readonly ShipCatalog catalog;
        readonly HashSet<string> types;
        readonly int stockSize;
        readonly float stockHours, soldHours;
        readonly Random random;

        readonly Dictionary<long, Yard> yards = new Dictionary<long, Yard>();
        readonly Dictionary<long, bool> chosenByAdmin = new Dictionary<long, bool>();
        double clock; // hours of play

        public int Sold, Expired, Refused;

        public ShipyardList(ShipCatalog catalog, IEnumerable<string> types, int stockSize, float stockHours, float soldHours, Random random)
        {
            this.catalog = catalog;
            this.types = new HashSet<string>(types, StringComparer.OrdinalIgnoreCase);
            this.stockSize = stockSize;
            this.stockHours = stockHours;
            this.soldHours = soldHours;
            this.random = random;
        }

        public IEnumerable<Yard> Active
        {
            get
            {
                foreach (Yard yard in yards.Values)
                {
                    if (yard.Active && yard.Station != null)
                        yield return yard;
                }
            }
        }

        static bool OnGround(IMyFactionStation station)
        {
            return station.Type == MyStationTypeEnum.Outpost;
        }

        // ---------------------------------------------------------------- which stations

        // Every builder faction has one shipyard in space and one on the ground. In space it is above a planet
        // when it can be, and only in deep space when there is nothing else. The choice depends on nothing
        // that changes, so it is the same after every reload.
        public void ChooseStations()
        {
            foreach (Yard yard in yards.Values)
            {
                yard.Active = false;
                yard.Station = null;
            }

            foreach (IMyFaction faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                IMyFactionStation space = null, ground = null;
                foreach (IMyFactionStation station in faction.Stations)
                {
                    Yard known;
                    if (yards.TryGetValue(station.Id, out known))
                        known.Station = station; // also when it stopped being a shipyard, so its listings can be removed

                    bool wanted;
                    if (chosenByAdmin.TryGetValue(station.Id, out wanted) && wanted)
                        Activate(station);

                    if (OnGround(station))
                        ground = Better(ground, station);
                    else
                        space = Better(space, station);
                }

                if (!types.Contains(faction.FactionType.ToString()))
                    continue;
                foreach (IMyFactionStation station in new[] { space, ground })
                {
                    if (station != null && !chosenByAdmin.ContainsKey(station.Id))
                        Activate(station);
                }
            }
        }

        static IMyFactionStation Better(IMyFactionStation a, IMyFactionStation b)
        {
            if (a == null)
                return b;
            int order = Distance(a).CompareTo(Distance(b));
            if (order == 0)
                order = a.Id.CompareTo(b.Id);
            return order <= 0 ? a : b;
        }

        static int Distance(IMyFactionStation station)
        {
            return station.IsDeepSpaceStation ? 2 : station.Type == MyStationTypeEnum.OrbitalStation ? 0 : 1;
        }

        void Activate(IMyFactionStation station)
        {
            Yard yard = GetOrAdd(station.Id);
            yard.Station = station;
            yard.Active = true;
        }

        Yard GetOrAdd(long id)
        {
            Yard yard;
            if (!yards.TryGetValue(id, out yard))
                yards[id] = yard = new Yard();
            return yard;
        }

        // Returns whether it is a shipyard now.
        public bool Toggle(IMyFactionStation station)
        {
            Yard yard;
            bool active = !(yards.TryGetValue(station.Id, out yard) && yard.Active);
            chosenByAdmin[station.Id] = active;
            ChooseStations();
            return active;
        }

        // ---------------------------------------------------------------- the stock

        // Called once a second.
        public void Update(double hours)
        {
            clock += hours;
            foreach (Yard yard in yards.Values)
            {
                if (yard.Station == null)
                    continue;
                RemoveOld(yard);
                yard.Gaps.RemoveAll(gap => gap.Since + soldHours <= clock);
                if (yard.Active && catalog.Ready && (yard.Listings.Count < Places(yard) || yard.Listings.Exists(listing => listing.Id == 0)))
                    Fill(yard);
            }
        }

        int Places(Yard yard)
        {
            return stockSize - yard.Gaps.Count;
        }

        void RemoveOld(Yard yard)
        {
            for (int i = yard.Listings.Count - 1; i >= 0; i--)
            {
                Listing listing = yard.Listings[i];
                IMyStoreItem item = Find(yard.Station, listing);
                if (item == null)
                {
                    // Not sold, or we would have seen that. The game removes ships that stay unsold through
                    // a few restocks, which is much sooner than ours should leave.
                    listing.Id = 0;
                    if (!yard.Active || listing.Leaves <= clock)
                        yard.Listings.RemoveAt(i);
                    continue;
                }

                if (listing.Hidden > 0)
                {
                    if (--listing.Hidden == 0)
                        item.Amount = 1;
                    continue;
                }
                bool sold = item.Amount <= 0;
                if (!sold && yard.Active && listing.Leaves > clock)
                    continue;

                if (sold)
                {
                    Sold++;
                    yard.Gaps.Add(new Gap { Prefab = listing.Prefab, Since = clock });
                }
                else
                    Expired++;
                Remove(yard, i, item);
            }
        }

        static void Remove(Yard yard, int index, IMyStoreItem item)
        {
            // The mod API only offers reading, but this is the station's real list. The store block's own
            // InsertStoreItem and RemoveStoreItem change a list that NPC stations do not use.
            ((IList)yard.Station.StoreItems).Remove(item);
            yard.Listings.RemoveAt(index);
        }

        static IMyStoreItem Find(IMyFactionStation station, Listing listing)
        {
            foreach (IMyStoreItem item in station.StoreItems)
            {
                if (item.Id == listing.Id && item.ItemType == ItemTypes.Grid)
                    return item;
            }
            return null;
        }

        // Only works while the station is loaded, which it always is when somebody can open its store.
        void Fill(Yard yard)
        {
            IMyStoreBlock store = StoreOf(yard.Station);
            if (store == null)
                return;

            bool firstTime = yard.Listings.Count == 0 && yard.Gaps.Count == 0;
            var listed = new HashSet<string>();
            foreach (Gap gap in yard.Gaps)
                listed.Add(gap.Prefab);
            foreach (IMyStoreItem item in yard.Station.StoreItems)
            {
                if (item.ItemType == ItemTypes.Grid && item.PrefabName != null)
                    listed.Add(item.PrefabName);
            }
            List<ShipCatalog.Ship> fitting = catalog.Ships.FindAll(ship => Fits(ship, yard.Station) && !listed.Contains(ship.Prefab));

            for (int i = yard.Listings.Count - 1; i >= 0; i--)
            {
                Listing listing = yard.Listings[i];
                if (listing.Id != 0)
                    continue;
                ShipCatalog.Ship ship = fitting.Find(s => s.Prefab == listing.Prefab);
                fitting.Remove(ship);
                if (ship == null || !Offer(yard.Station, store, ship, listing))
                    yard.Listings.RemoveAt(i);
            }

            while (yard.Listings.Count < Places(yard) && fitting.Count > 0)
            {
                ShipCatalog.Ship ship = Pick(fitting);
                fitting.Remove(ship);
                // The first ships leave at different times, so the stock never changes all at once.
                var listing = new Listing { Leaves = clock + stockHours * (firstTime ? 0.25 + 0.75 * random.NextDouble() : 1) };
                if (Offer(yard.Station, store, ship, listing))
                    yard.Listings.Add(listing);
            }
        }

        bool Offer(IMyFactionStation station, IMyStoreBlock store, ShipCatalog.Ship ship, Listing listing)
        {
            // The normal price. StationMarket multiplies it like every other ship.
            IMyStoreItem item = store.CreateStoreItem(ship.Prefab, 1, ship.Price, ship.Pcu);
            if (item == null)
            {
                Refused++;
                return false;
            }
            item.Amount = 0;
            ((IList)station.StoreItems).Add(item);
            listing.Id = item.Id;
            listing.Prefab = ship.Prefab;
            listing.Hidden = SecondsHidden;
            return true;
        }

        static bool Fits(ShipCatalog.Ship ship, IMyFactionStation station)
        {
            if (!OnGround(station))
                return ship.Space;
            return station.IsOnPlanetWithAtmosphere ? ship.Air : ship.Airless;
        }

        ShipCatalog.Ship Pick(List<ShipCatalog.Ship> fitting)
        {
            int roll = random.Next(100), kind = 0;
            while (kind < KindShares.Length - 1 && roll >= KindShares[kind])
                roll -= KindShares[kind++];
            List<ShipCatalog.Ship> ofKind = fitting.FindAll(ship => ship.Kind == (AuctionWrecks.Kind)kind);
            if (ofKind.Count == 0)
                ofKind = fitting;
            return ofKind[random.Next(ofKind.Count)];
        }

        static IMyStoreBlock StoreOf(IMyFactionStation station)
        {
            var grid = MyAPIGateway.Entities.GetEntityById(station.StationEntityId) as IMyCubeGrid;
            if (grid == null)
                return null;
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, block => block.FatBlock is IMyStoreBlock);
            return blocks.Count == 0 ? null : (IMyStoreBlock)blocks[0].FatBlock;
        }

        // Makes room for a completely new stock.
        public void Restock(Yard yard)
        {
            Clear(yard);
            yard.Gaps.Clear();
        }

        void Clear(Yard yard)
        {
            for (int i = yard.Listings.Count - 1; i >= 0; i--)
            {
                IMyStoreItem item = Find(yard.Station, yard.Listings[i]);
                if (item == null)
                    yard.Listings.RemoveAt(i);
                else
                    Remove(yard, i, item);
            }
        }

        public void ClearAll()
        {
            foreach (Yard yard in yards.Values)
            {
                if (yard.Station != null)
                    Clear(yard);
            }
        }

        public static int CountGaps(Yard yard)
        {
            return yard.Gaps.Count;
        }

        public static int CountForSale(Yard yard)
        {
            int count = 0;
            foreach (IMyStoreItem item in yard.Station.StoreItems)
            {
                if (item.ItemType == ItemTypes.Grid && item.StoreItemType == StoreItemTypes.Offer && item.Amount > 0)
                    count++;
            }
            return count;
        }

        // ---------------------------------------------------------------- saving

        public string Save()
        {
            var text = new StringBuilder();
            text.Append("C;").Append(Text(clock)).Append('\n');
            foreach (var pair in chosenByAdmin)
                text.Append("A;").Append(pair.Key).Append(';').Append(pair.Value ? 1 : 0).Append('\n');
            foreach (var pair in yards)
            {
                foreach (Listing listing in pair.Value.Listings)
                {
                    text.Append("L;").Append(pair.Key).Append(';').Append(listing.Id).Append(';').Append(Text(listing.Leaves)).Append(';')
                        .Append(listing.Hidden).Append(';').Append(listing.Prefab).Append('\n');
                }
                foreach (Gap gap in pair.Value.Gaps)
                    text.Append("E;").Append(pair.Key).Append(';').Append(Text(gap.Since)).Append(';').Append(gap.Prefab).Append('\n');
            }
            return text.ToString();
        }

        public void Load(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split(new[] { ';' }, 6);
                long station, id;
                double leaves;
                int hidden;
                if (parts[0] == "C" && parts.Length == 2)
                    Number(parts[1], out clock);
                else if (parts[0] == "A" && parts.Length == 3 && long.TryParse(parts[1], out station))
                    chosenByAdmin[station] = parts[2] == "1";
                else if (parts[0] == "L" && parts.Length == 6 && long.TryParse(parts[1], out station)
                    && long.TryParse(parts[2], out id) && Number(parts[3], out leaves) && int.TryParse(parts[4], out hidden))
                    GetOrAdd(station).Listings.Add(new Listing { Id = id, Leaves = leaves, Hidden = hidden, Prefab = parts[5] });
                else if (parts[0] == "E" && parts.Length == 4 && long.TryParse(parts[1], out station) && Number(parts[2], out leaves))
                    GetOrAdd(station).Gaps.Add(new Gap { Since = leaves, Prefab = parts[3] });
            }
        }

        static string Text(double value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        static bool Number(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
