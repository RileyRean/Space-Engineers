using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Definitions;

namespace HardEconomy
{
    // Demand that remembers. Every station has its own record of how much of each item it already
    // bought. The game overwrites listings when it restocks, so they are compared with that record
    // about once a second and put back.
    class StationMarket
    {
        // Listings of the auctions are not ours to change.
        const string AuctionPrefix = "HardEconomyAuction";

        // A cheaper quarter only gets its better price back after this part of the demand recovered,
        // so the best price is never offered for just a handful of units.
        const double StepBackMargin = 0.1;

        // The game moves the price of an existing listing by up to 15% per restock. Anything
        // beyond that is a new listing with a new price.
        const double DriftDown = 0.8, DriftUp = 1.15;

        internal class Entry
        {
            public MyDefinitionId Item;
            public bool IsOffer;     // the station sells it, otherwise the station buys it
            public double Max;       // full demand
            public double Used;      // how much of it is used up
            public int Step;         // current quarter, 4 = nothing left
            public int FullPrice;
            public int SetAmount;    // what we last wrote into the listing
            public int SetPrice;
            public bool FirstLook = true;
            public bool Loaded;      // came from the save
            public long ListingId;
            public IMyStoreItem Watched;
            public Action<int, int, long, long, long> Handler;
        }

        public class Station
        {
            public IMyFactionStation Game;
            public string FactionType;
            public string Location;
            public bool DeepSpace;
            public double UsedSlots;                                   // see MissionBoard
            public Dictionary<long, IMyContract> Offered;              // see MissionBoard
            internal readonly Dictionary<long, int> Ships = new Dictionary<long, int>(); // listing, normal price
            internal readonly Dictionary<MyDefinitionId, Entry> Orders = new Dictionary<MyDefinitionId, Entry>(MyDefinitionId.Comparer);
            internal readonly Dictionary<MyDefinitionId, Entry> Offers = new Dictionary<MyDefinitionId, Entry>(MyDefinitionId.Comparer);
        }

        // The game's own price multipliers per station type, before the preset changed them.
        public struct TypePrices
        {
            public float Order, Offer, OfferFloor;
            public int Oxygen, Hydrogen;
        }

        readonly MarketSettings settings;
        readonly ItemValues values;
        readonly Dictionary<string, TypePrices> typePrices;
        readonly float buy, sell;

        readonly Dictionary<long, Station> stations = new Dictionary<long, Station>();
        readonly List<IMyStoreItem> listings = new List<IMyStoreItem>();
        readonly List<long> soldShips = new List<long>();

        // A new ship price must reach the save at once, or it would be raised again after a reload.
        public bool SaveNow;

        // For /hardeconomy report.
        int shipsRaised, offersRaised;
        int salesByEvent, salesByCounting, putBack, putBackAway, failed, keptAfterLoad, lostAfterLoad;
        string lastSale = "none yet";

        public StationMarket(MarketSettings settings, ItemValues values, Dictionary<string, TypePrices> typePrices, float buy, float sell)
        {
            this.settings = settings;
            this.values = values;
            this.typePrices = typePrices;
            this.buy = buy;
            this.sell = sell;
        }

        public Dictionary<long, Station>.ValueCollection Stations { get { return stations.Values; } }

        // Finds new stations and forgets removed ones.
        public void RefreshStations()
        {
            var seen = new HashSet<long>();
            foreach (IMyFaction faction in MyAPIGateway.Session.Factions.Factions.Values)
            {
                foreach (IMyFactionStation game in faction.Stations)
                {
                    seen.Add(game.Id);
                    Station station = GetOrAdd(game.Id);
                    station.Game = game;
                    if (station.Location != null)
                        continue;

                    station.FactionType = faction.FactionType.ToString();
                    station.DeepSpace = game.IsDeepSpaceStation;
                    station.Location = LocationOf(game);
                }
            }

            var gone = new List<long>();
            foreach (var pair in stations)
            {
                if (!seen.Contains(pair.Key))
                    gone.Add(pair.Key);
            }
            foreach (long id in gone)
            {
                Unwatch(stations[id]);
                stations.Remove(id);
            }
        }

        Station GetOrAdd(long id)
        {
            Station station;
            if (!stations.TryGetValue(id, out station))
                stations[id] = station = new Station();
            return station;
        }

        static string LocationOf(IMyFactionStation station)
        {
            if (station.Type != MyStationTypeEnum.Outpost && station.Type != MyStationTypeEnum.OrbitalStation)
                return MarketSettings.Space;
            MyPlanet planet = MyGamePruningStructure.GetClosestPlanet(station.Position);
            return planet == null ? MarketSettings.Space : planet.Generator.Id.SubtypeName;
        }

        public void Close()
        {
            foreach (Station station in stations.Values)
                Unwatch(station);
        }

        static void Unwatch(Station station)
        {
            foreach (Entry entry in station.Orders.Values)
                Watch(entry, null);
            foreach (Entry entry in station.Offers.Values)
                Watch(entry, null);
        }

        // ---------------------------------------------------------------- keeping listings right

        public void Check(Station station)
        {
            listings.Clear();
            listings.AddRange(station.Game.StoreItems);
            ForgetSoldShips(station);

            foreach (IMyStoreItem listing in listings)
            {
                if (listing.StoreItemType == StoreItemTypes.Offer && listing.ItemType == ItemTypes.Grid)
                    CheckShip(station, listing);
                else if (listing.StoreItemType == StoreItemTypes.Offer && listing.ItemType == ItemTypes.Oxygen)
                    RaiseOldOffer(station, listing, PricesOf(station).Oxygen);
                else if (listing.StoreItemType == StoreItemTypes.Offer && listing.ItemType == ItemTypes.Hydrogen)
                    RaiseOldOffer(station, listing, PricesOf(station).Hydrogen);

                if (listing.ItemType != ItemTypes.PhysicalItem || !listing.Item.HasValue)
                    continue;

                MyDefinitionId id = listing.Item.Value;
                if (id.SubtypeName.StartsWith(AuctionPrefix))
                    continue;

                ItemValues.Resource resource;
                bool isResource = values.TryGetResource(id, out resource);

                if (listing.StoreItemType == StoreItemTypes.Order)
                    CheckOrder(station, listing, id, isResource, resource);
                else if (isResource && settings.LimitedDemand && settings.LocationPrices
                    && settings.SupplyAt(station.Location, resource.Ore) == MarketSettings.Supply.Scarce)
                    CheckScarceOffer(station, listing, id, resource);
                else
                    RaiseOldOffer(station, listing, values.BasePrice(id));
            }
        }

        // The game sets ship prices without looking at the station type's multipliers.
        void CheckShip(Station station, IMyStoreItem listing)
        {
            int normal;
            bool known = station.Ships.TryGetValue(listing.Id, out normal);
            if (!known)
            {
                station.Ships[listing.Id] = normal = listing.PricePerUnit;
                SaveNow = true;
                shipsRaised++;
            }

            // Unsold ships get a little cheaper with every restock, down to the same floor as other goods.
            TypePrices prices = PricesOf(station);
            double full = (double)normal * buy;
            if (!known || listing.PricePerUnit < full * prices.OfferFloor / prices.Offer - 1)
                listing.PricePerUnit = ToPrice(full);
        }

        void ForgetSoldShips(Station station)
        {
            soldShips.Clear();
            foreach (long id in station.Ships.Keys)
            {
                bool listed = false;
                foreach (IMyStoreItem listing in listings)
                    listed |= listing.Id == id;
                if (!listed)
                    soldShips.Add(id);
            }
            foreach (long id in soldShips)
                station.Ships.Remove(id);
        }

        // Listings from before the mod was added keep their old price, gas even through restocks.
        // The station's own prices never go below the scaled floor, so anything cheaper is an old listing.
        void RaiseOldOffer(Station station, IMyStoreItem listing, double basePrice)
        {
            TypePrices prices = PricesOf(station);
            if (basePrice <= 0 || buy <= 1 || listing.PricePerUnit >= Math.Floor(basePrice * prices.OfferFloor * buy * 0.98))
                return;
            int price = ToPrice(basePrice * prices.Offer * buy);
            if (price == listing.PricePerUnit)
                return;
            listing.PricePerUnit = price;
            offersRaised++;
        }

        void CheckOrder(Station station, IMyStoreItem listing, MyDefinitionId id, bool isResource, ItemValues.Resource resource)
        {
            if (!settings.LimitedDemand)
            {
                if (isResource)
                    SetPriceOnly(listing, OrderPrice(station, resource));
                return;
            }

            Entry entry = OrderEntry(station, id, listing.Amount);
            Observe(station, entry, listing);

            if (isResource)
                entry.FullPrice = OrderPrice(station, resource);
            else if (entry.FullPrice == 0 || IsNewPrice(listing.PricePerUnit, entry.SetPrice))
                entry.FullPrice = listing.PricePerUnit;

            UpdateStep(entry);
            int amount = 0;
            int price = entry.SetPrice > 0 ? entry.SetPrice : entry.FullPrice;
            if (entry.Step < 4)
            {
                amount = (int)Math.Ceiling(entry.Max * (entry.Step + 1) / 4 - entry.Used - 0.001);
                price = (int)Math.Round(entry.FullPrice * (double)settings.StepPrices[entry.Step]);
            }
            Apply(station, entry, listing, Math.Max(0, amount), Math.Max(1, price));
        }

        void CheckScarceOffer(Station station, IMyStoreItem listing, MyDefinitionId id, ItemValues.Resource resource)
        {
            Entry entry;
            if (!station.Offers.TryGetValue(id, out entry))
                station.Offers[id] = entry = NewEntry(id, true);

            var definition = values.Definition(id);
            entry.Max = Math.Floor((definition == null ? 0 : definition.MaximumOfferAmount) * (double)settings.ScarceOfferAmount);
            Observe(station, entry, listing);

            double price = resource.Value * PricesOf(station).Offer * buy * settings.ScarceOfferPrice;
            Apply(station, entry, listing, Math.Max(0, (int)(entry.Max - entry.Used)), ToPrice(price));
        }

        // Works out what happened to the listing since the last look.
        void Observe(Station station, Entry entry, IMyStoreItem listing)
        {
            Watch(entry, listing);

            // Only needed if the game does not report sales, which salesByEvent proves it does.
            if (!entry.FirstLook && salesByEvent == 0 && listing.Id == entry.ListingId
                && listing.Amount < entry.SetAmount && listing.PricePerUnit == entry.SetPrice)
            {
                salesByCounting++;
                CountSale(entry, entry.SetAmount - listing.Amount, "noticed by counting");
            }

            bool same = listing.Amount == entry.SetAmount && listing.PricePerUnit == entry.SetPrice;
            if (entry.FirstLook)
            {
                if (entry.Loaded && same)
                    keptAfterLoad++;
                else if (entry.Loaded)
                    lostAfterLoad++;
                entry.FirstLook = false;
            }
            else if (!same)
            {
                putBack++;
                if (!IsLoaded(station.Game))
                    putBackAway++;
            }
            entry.ListingId = listing.Id;
        }

        void Apply(Station station, Entry entry, IMyStoreItem listing, int amount, int price)
        {
            if (listing.Amount != amount)
                listing.Amount = amount;
            if (listing.PricePerUnit != price)
                listing.PricePerUnit = price;
            if (listing.Amount != amount || listing.PricePerUnit != price)
                failed++;

            entry.SetAmount = amount;
            entry.SetPrice = price;
        }

        static void SetPriceOnly(IMyStoreItem listing, int price)
        {
            if (listing.PricePerUnit != price)
                listing.PricePerUnit = price;
        }

        static void UpdateStep(Entry entry)
        {
            while (entry.Step < 4 && entry.Used >= entry.Max * (entry.Step + 1) / 4 - 0.001)
                entry.Step++;
            while (entry.Step > 0 && entry.Used <= entry.Max * entry.Step / 4 - entry.Max * StepBackMargin)
                entry.Step--;
        }

        static bool IsNewPrice(int seen, int set)
        {
            if (set <= 0)
                return true;
            double ratio = seen / (double)set;
            return ratio < DriftDown || ratio > DriftUp;
        }

        static void Watch(Entry entry, IMyStoreItem listing)
        {
            if (ReferenceEquals(entry.Watched, listing))
                return;
            if (entry.Watched != null)
                entry.Watched.OnTransaction -= entry.Handler;
            entry.Watched = listing;
            if (listing != null)
                listing.OnTransaction += entry.Handler;
        }

        void OnSale(Entry entry, int amount, long total)
        {
            salesByEvent++;
            CountSale(entry, amount, total + " credits in total");
        }

        void CountSale(Entry entry, int amount, string how)
        {
            lastSale = amount + " " + ShortName(entry.Item) + (entry.IsOffer ? " bought from" : " sold to")
                + " a station, listed at " + entry.SetPrice + " each, " + how;
            entry.Used = Math.Min(entry.Max, entry.Used + amount);
            entry.SetAmount = Math.Max(0, entry.SetAmount - amount);
        }

        // ---------------------------------------------------------------- amounts and prices

        Entry OrderEntry(Station station, MyDefinitionId id, int listedAmount)
        {
            Entry entry;
            if (!station.Orders.TryGetValue(id, out entry))
                station.Orders[id] = entry = NewEntry(id, false);
            if (entry.Max <= 0 || entry.Loaded && entry.FirstLook)
                entry.Max = FullDemand(id, listedAmount);
            return entry;
        }

        Entry NewEntry(MyDefinitionId id, bool isOffer)
        {
            var entry = new Entry { Item = id, IsOffer = isOffer };
            entry.Handler = (sold, left, total, owner, customer) => OnSale(entry, sold, total);
            return entry;
        }

        double FullDemand(MyDefinitionId id, int listedAmount)
        {
            ItemValues.Resource resource;
            if (values.TryGetResource(id, out resource))
            {
                double ore = settings.DemandFor(resource.Ore);
                if (ore > 0)
                    return Math.Max(1, Math.Round(ore / resource.OrePerUnit));
            }

            var definition = values.Definition(id);
            if (definition != null && definition.MaximumOrderAmount > 0)
                return definition.MaximumOrderAmount;
            return Math.Max(1, listedAmount);
        }

        int OrderPrice(Station station, ItemValues.Resource resource)
        {
            float factor = settings.LocationPrices
                ? settings.PriceFactor(settings.SupplyAt(station.Location, resource.Ore))
                : 1f;
            // Never above the normal game, or hauling between stations would beat mining.
            float multiplier = Math.Min(sell * factor, Math.Max(1f, sell));
            return ToPrice(resource.Value * PricesOf(station).Order * multiplier);
        }

        TypePrices PricesOf(Station station)
        {
            TypePrices prices;
            return typePrices.TryGetValue(station.FactionType, out prices) ? prices : new TypePrices { Order = 0.8f, Offer = 1.35f, OfferFloor = 0.85f };
        }

        static int ToPrice(double price)
        {
            return (int)Math.Max(1, Math.Min(int.MaxValue, Math.Round(price)));
        }

        float RecoveryHours(MyDefinitionId id)
        {
            ItemValues.Resource resource;
            return settings.RecoveryHoursFor(values.TryGetResource(id, out resource) ? resource.Ore : null);
        }

        // ---------------------------------------------------------------- slow recovery and missions

        public void Recover(double hours)
        {
            foreach (Station station in stations.Values)
            {
                foreach (Entry entry in station.Orders.Values)
                    Recover(entry, hours);
                foreach (Entry entry in station.Offers.Values)
                    Recover(entry, hours);
            }
        }

        void Recover(Entry entry, double hours)
        {
            if (entry.Used <= 0)
                return;
            entry.Used = Math.Max(0, entry.Used - entry.Max * hours / RecoveryHours(entry.Item));
        }

        // Does the station still want this much of an item?
        public bool Wants(Station station, MyDefinitionId id, int amount)
        {
            Entry entry;
            return !station.Orders.TryGetValue(id, out entry) || entry.Used <= 0 || entry.Max - entry.Used >= amount;
        }

        // A delivery mission takes its part of the demand as soon as it is accepted.
        public void Reserve(Station station, MyDefinitionId id, int amount)
        {
            Entry entry = OrderEntry(station, id, amount);
            entry.Used = Math.Min(entry.Max, entry.Used + amount);
        }

        // ---------------------------------------------------------------- reports

        public Station Nearest(VRageMath.Vector3D position)
        {
            Station nearest = null;
            double best = double.MaxValue;
            foreach (Station station in stations.Values)
            {
                if (station.Game == null)
                    continue;
                double distance = VRageMath.Vector3D.DistanceSquared(position, station.Game.Position);
                if (distance < best)
                {
                    best = distance;
                    nearest = station;
                }
            }
            return nearest;
        }

        public string Describe(Station station)
        {
            var text = new StringBuilder();
            text.Append(station.Game.Name).Append(" (").Append(station.FactionType).Append(", ").Append(station.Location).Append(") buys:");

            foreach (IMyStoreItem listing in station.Game.StoreItems)
            {
                if (listing.StoreItemType != StoreItemTypes.Order || !listing.Item.HasValue)
                    continue;

                MyDefinitionId id = listing.Item.Value;
                if (id.SubtypeName.StartsWith(AuctionPrefix))
                    continue;
                text.Append("\n").Append(ShortName(id));

                ItemValues.Resource resource;
                if (settings.LocationPrices && values.TryGetResource(id, out resource))
                    text.Append(" [").Append(settings.SupplyAt(station.Location, resource.Ore).ToString().ToLowerInvariant()).Append("]");
                text.Append(": ").Append(listing.Amount).Append(" at ").Append(listing.PricePerUnit);

                Entry entry;
                if (station.Orders.TryGetValue(id, out entry))
                {
                    text.Append(", ").Append((int)Math.Round(100 * entry.Used / entry.Max)).Append("% of ")
                        .Append((long)entry.Max).Append(" used");
                }
            }
            return text.ToString();
        }

        public string Report()
        {
            return "Stations: " + stations.Count
                + "\nSales: " + salesByEvent + " reported by the game, " + salesByCounting + " noticed by counting"
                + "\nLast sale: " + lastSale
                + "\nPut back after the game changed them: " + putBack + " listings, " + putBackAway + " at stations not loaded"
                + "\nStation prices raised: " + shipsRaised + " ships, " + offersRaised + " old listings"
                + "\nCould not be changed: " + failed
                + "\nAfter loading the world: " + keptAfterLoad + " kept, " + lostAfterLoad + " put back";
        }

        static bool IsLoaded(IMyFactionStation station)
        {
            return MyAPIGateway.Entities.GetEntityById(station.StationEntityId) != null;
        }

        public static string ShortName(MyDefinitionId id)
        {
            return id.ToString().Replace("MyObjectBuilder_", "");
        }

        // ---------------------------------------------------------------- saving

        // One line per station that offers fewer missions, and one per item with used up demand.
        public void Save(StringBuilder text)
        {
            foreach (var pair in stations)
            {
                if (pair.Value.UsedSlots > 0)
                    text.Append("M;").Append(pair.Key).Append(';').Append(Text(pair.Value.UsedSlots)).Append('\n');
                foreach (var ship in pair.Value.Ships)
                    text.Append("G;").Append(pair.Key).Append(';').Append(ship.Key).Append(';').Append(ship.Value).Append('\n');
                Save(text, pair.Key, pair.Value.Orders);
                Save(text, pair.Key, pair.Value.Offers);
            }
        }

        static void Save(StringBuilder text, long station, Dictionary<MyDefinitionId, Entry> entries)
        {
            foreach (Entry entry in entries.Values)
            {
                if (entry.Used <= 0)
                    continue;
                text.Append(entry.IsOffer ? "S;" : "B;").Append(station).Append(';').Append(entry.Item.ToString())
                    .Append(';').Append(Text(entry.Used)).Append(';').Append(entry.Step).Append(';').Append(entry.FullPrice)
                    .Append(';').Append(entry.SetAmount).Append(';').Append(entry.SetPrice).Append('\n');
            }
        }

        public void Load(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split(';');
                long id;
                double used;
                if (parts.Length < 3 || !long.TryParse(parts[1], out id))
                    continue;

                if (parts[0] == "M" && Number(parts[2], out used))
                {
                    GetOrAdd(id).UsedSlots = used;
                    continue;
                }

                long shipId;
                int shipPrice;
                if (parts[0] == "G" && parts.Length == 4 && long.TryParse(parts[2], out shipId) && int.TryParse(parts[3], out shipPrice))
                {
                    GetOrAdd(id).Ships[shipId] = shipPrice;
                    continue;
                }

                MyDefinitionId item;
                int step, fullPrice, amount, price;
                if (parts.Length != 8 || !MyDefinitionId.TryParse(parts[2], out item) || !Number(parts[3], out used)
                    || !int.TryParse(parts[4], out step) || !int.TryParse(parts[5], out fullPrice)
                    || !int.TryParse(parts[6], out amount) || !int.TryParse(parts[7], out price))
                    continue;

                Entry entry = NewEntry(item, parts[0] == "S");
                entry.Used = used;
                entry.Step = Math.Max(0, Math.Min(4, step));
                entry.FullPrice = fullPrice;
                entry.SetAmount = amount;
                entry.SetPrice = price;
                entry.Loaded = true;
                entry.Max = FullDemand(item, amount);
                Station station = GetOrAdd(id);
                (entry.IsOffer ? station.Offers : station.Orders)[item] = entry;
            }
        }

        static string Text(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        static bool Number(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
