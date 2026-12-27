using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Definitions;

namespace HardEconomy
{
    // Demand and stock that remember. Every station has its own record of how much of each item it
    // already bought and sold. The game overwrites listings when it restocks, so they are compared with that record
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
            public double Max;       // full demand or stock
            public double Demand;    // for orders: Max before MostPerOrder lowers it
            public double Used;      // how much of it is used up
            public int Step;         // current quarter, 4 = nothing left
            public int FullPrice;
            public int SetAmount;    // what we last wrote into the listing
            public int SetPrice;
            public bool FirstLook = true;
            public bool Listed;      // seen in the store since the last UpdateTotalTrade
            public bool Loaded;      // came from the save
            public long ListingId;
            public IMyStoreItem Watched;
            public Action<int, int, long, long, long> Handler;
        }

        internal class Ship
        {
            public int Normal;       // the game's price before the preset
            public bool ForSale;     // it could be bought at the last look
            public double SoldHours; // hours until a sold ship is offered again
        }

        public class Station
        {
            public IMyFactionStation Game;
            public long Faction;
            public string FactionType;
            public string Location;
            public bool DeepSpace;
            public double UsedSlots;                                   // see MissionBoard
            public Dictionary<long, IMyContract> Offered;              // see MissionBoard
            internal readonly Dictionary<long, Ship> Ships = new Dictionary<long, Ship>(); // by listing
            internal readonly Dictionary<MyDefinitionId, Entry> Orders = new Dictionary<MyDefinitionId, Entry>(MyDefinitionId.Comparer);
            internal readonly Dictionary<MyDefinitionId, Entry> Offers = new Dictionary<MyDefinitionId, Entry>(MyDefinitionId.Comparer);
        }

        // The game's own price multipliers per station type, before the preset changed them.
        public struct TypePrices
        {
            public float Order, Offer, OfferFloor;
            public int Oxygen, Hydrogen, MaximumGas;
        }

        readonly MarketSettings settings;
        readonly ItemValues values;
        readonly CraftCosts costs; // null if crafting for profit is allowed
        readonly Dictionary<string, TypePrices> typePrices;
        readonly float buy, sell;
        readonly float deepSpaceDiscount;

        // Gas listings have no item, so they are recorded under these names.
        static readonly MyDefinitionId Oxygen = MyDefinitionId.Parse("MyObjectBuilder_GasProperties/Oxygen");
        static readonly MyDefinitionId Hydrogen = MyDefinitionId.Parse("MyObjectBuilder_GasProperties/Hydrogen");

        readonly Dictionary<long, Station> stations = new Dictionary<long, Station>();
        readonly List<IMyStoreItem> listings = new List<IMyStoreItem>();
        readonly List<long> soldShips = new List<long>();

        // Counted as extra stations that nobody trades with, so one station alone cannot move prices all the way.
        const double UntouchedStations = 3;

        struct Total
        {
            public double Max, Used;
            public int Stations;
        }

        // What to multiply the price by at every station. Items that are not in here did not change.
        readonly Dictionary<MyDefinitionId, double> offerFactors = new Dictionary<MyDefinitionId, double>(MyDefinitionId.Comparer);
        readonly Dictionary<MyDefinitionId, double> orderFactors = new Dictionary<MyDefinitionId, double>(MyDefinitionId.Comparer);
        readonly Dictionary<MyDefinitionId, Total> totals = new Dictionary<MyDefinitionId, Total>(MyDefinitionId.Comparer);

        // A new ship price must reach the save at once, or it would be raised again after a reload.
        public bool SaveNow;

        // A player bought from or sold to a station of this faction, for this many credits. For the stock market.
        public Action<long, long> Traded;

        // For /hardeconomy report.
        int shipsRaised, offersRaised, shipsSold;
        int salesByEvent, salesByCounting, putBack, putBackAway, failed, keptAfterLoad, lostAfterLoad;
        string lastSale = "none yet";

        public StationMarket(MarketSettings settings, ItemValues values, CraftCosts costs, Dictionary<string, TypePrices> typePrices, float buy, float sell)
        {
            this.costs = costs;
            this.settings = settings;
            this.values = values;
            this.typePrices = typePrices;
            this.buy = buy;
            this.sell = sell;
            deepSpaceDiscount = values.DeepSpaceDiscount;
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

                    station.Faction = faction.FactionId;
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
                    CheckOffer(station, listing, Oxygen, PricesOf(station).Oxygen);
                else if (listing.StoreItemType == StoreItemTypes.Offer && listing.ItemType == ItemTypes.Hydrogen)
                    CheckOffer(station, listing, Hydrogen, PricesOf(station).Hydrogen);

                if (listing.ItemType != ItemTypes.PhysicalItem || !listing.Item.HasValue)
                    continue;

                MyDefinitionId id = listing.Item.Value;
                if (id.SubtypeName.StartsWith(AuctionPrefix))
                    continue;

                ItemValues.Resource resource;
                bool isResource = values.TryGetResource(id, out resource);

                if (listing.StoreItemType == StoreItemTypes.Order)
                    CheckOrder(station, listing, id, isResource, resource);
                else
                    CheckOffer(station, listing, id, values.BasePrice(id));
            }
        }

        // The game sets ship prices without looking at the station type's multipliers.
        void CheckShip(Station station, IMyStoreItem listing)
        {
            Ship ship;
            bool known = station.Ships.TryGetValue(listing.Id, out ship);
            if (!known)
            {
                station.Ships[listing.Id] = ship = new Ship { Normal = listing.PricePerUnit };
                SaveNow = true;
                shipsRaised++;
            }

            // Unsold ships get a little cheaper with every restock, down to the same floor as other goods.
            TypePrices prices = PricesOf(station);
            double full = (double)ship.Normal * buy;
            if (!known || listing.PricePerUnit < full * prices.OfferFloor / prices.Offer - 1)
                listing.PricePerUnit = ToPrice(full);

            if (settings.LimitedStock)
                LimitShip(station, ship, listing, ToPrice(full));
        }

        // The game offers a sold ship again at its next restock, for a bit more each time.
        // New listings of our shipyards also start with none for sale, so only a change counts as sold.
        void LimitShip(Station station, Ship ship, IMyStoreItem listing, int price)
        {
            if (ship.SoldHours <= 0 && ship.ForSale && listing.Amount <= 0)
            {
                ship.SoldHours = settings.ShipRecoveryHours;
                SaveNow = true;
                shipsSold++;
                ReportTrade(station, price);
            }
            if (ship.SoldHours > 0)
            {
                if (listing.Amount != 0)
                    listing.Amount = 0;
                SetPriceOnly(listing, price);
            }
            ship.ForSale = listing.Amount > 0;
        }

        // Ships whose listing is gone: replaced by the game, or taken out by a shipyard.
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
                SetPriceOnly(listing, LimitPrice(id, isResource ? OrderPrice(station, resource) : listing.PricePerUnit));
                return;
            }

            Entry entry = OrderEntry(station, id, listing.Amount);
            Observe(station, entry, listing);

            if (isResource)
                entry.FullPrice = OrderPrice(station, resource);
            else if (entry.FullPrice == 0 || IsNewPrice(listing.PricePerUnit, entry.SetPrice))
                entry.FullPrice = listing.PricePerUnit;

            int fullPrice = LimitPrice(id, entry.FullPrice);
            entry.Max = isResource ? entry.Demand : LimitDemand(entry.Demand, fullPrice);
            entry.Used = Math.Min(entry.Used, entry.Max);

            UpdateStep(entry);
            int amount = 0;
            int price = entry.SetPrice > 0 ? entry.SetPrice : fullPrice;
            if (entry.Step < 4)
            {
                amount = (int)Math.Ceiling(entry.Max * (entry.Step + 1) / 4 - entry.Used - 0.001);
                price = (int)Math.Round(fullPrice * (double)settings.StepPrices[entry.Step] * TotalTradeFactor(id, false));
            }
            Apply(station, entry, listing, Math.Max(0, amount), Math.Max(1, price));
        }

        // Everything a station sells except ships. The whole rest of the stock is for sale at once,
        // and gets more expensive as it runs out.
        void CheckOffer(Station station, IMyStoreItem listing, MyDefinitionId id, double basePrice)
        {
            if (!settings.LimitedStock)
            {
                RaiseOldOffer(station, listing, basePrice);
                return;
            }

            Entry entry;
            if (!station.Offers.TryGetValue(id, out entry))
                station.Offers[id] = entry = NewEntry(station, id, true);

            ItemValues.Resource resource;
            bool scarce = settings.LocationPrices && values.TryGetResource(id, out resource)
                && settings.SupplyAt(station.Location, resource.Ore) == MarketSettings.Supply.Scarce;
            entry.Max = FullStock(station, entry, listing, scarce);
            entry.Used = Math.Min(entry.Used, entry.Max);
            bool isNew = entry.ListingId != listing.Id && !entry.Loaded;
            Observe(station, entry, listing);

            if (basePrice > 0)
            {
                double price = basePrice * PricesOf(station).Offer * buy;
                if (station.DeepSpace)
                    price *= 1 - deepSpaceDiscount;
                if (scarce)
                    price *= settings.ScarceOfferPrice;
                entry.FullPrice = ToPrice(price);
            }
            else if (entry.FullPrice == 0 || isNew)
                entry.FullPrice = listing.PricePerUnit;
            entry.Loaded = false;

            UpdateStep(entry);
            Apply(station, entry, listing, Math.Max(0, (int)(entry.Max - entry.Used + 0.001)),
                ToPrice(entry.FullPrice * (double)settings.StockPrices[Math.Min(entry.Step, 3)] * TotalTradeFactor(id, true)));
        }

        double FullStock(Station station, Entry entry, IMyStoreItem listing, bool scarce)
        {
            double normal;
            if (IsGas(entry.Item))
                normal = PricesOf(station).MaximumGas;
            else
            {
                MyPhysicalItemDefinition definition = values.Definition(entry.Item);
                normal = definition == null ? 0 : definition.MaximumOfferAmount;
            }
            // Items whose mod gives no maximum: what the game put up for sale the first time.
            if (normal <= 0)
                return entry.Max > 0 ? entry.Max : listing.Amount;
            return scarce ? Math.Floor(normal * settings.ScarceOfferAmount) : Math.Ceiling(normal * settings.StockAmount - 0.001);
        }

        static bool IsGas(MyDefinitionId id)
        {
            return id.Equals(Oxygen) || id.Equals(Hydrogen);
        }

        // Works out what happened to the listing since the last look.
        void Observe(Station station, Entry entry, IMyStoreItem listing)
        {
            entry.Listed = true;
            Watch(entry, listing);

            // Only needed if the game does not report sales, which salesByEvent proves it does.
            if (!entry.FirstLook && salesByEvent == 0 && listing.Id == entry.ListingId
                && listing.Amount < entry.SetAmount && listing.PricePerUnit == entry.SetPrice)
            {
                salesByCounting++;
                int sold = entry.SetAmount - listing.Amount;
                CountSale(station, entry, sold, (long)sold * entry.SetPrice, "noticed by counting");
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

        void OnSale(Station station, Entry entry, int amount, long total)
        {
            salesByEvent++;
            CountSale(station, entry, amount, total, total + " credits in total");
        }

        void CountSale(Station station, Entry entry, int amount, long total, string how)
        {
            ReportTrade(station, total);
            lastSale = amount + " " + ShortName(entry.Item) + (entry.IsOffer ? " bought from" : " sold to")
                + " a station, listed at " + entry.SetPrice + " each, " + how;
            entry.Used = Math.Min(entry.Max, entry.Used + amount);
            entry.SetAmount = Math.Max(0, entry.SetAmount - amount);
        }

        void ReportTrade(Station station, long credits)
        {
            if (Traded != null)
                Traded(station.Faction, credits);
        }

        // ---------------------------------------------------------------- total trade

        // The final price at a station is: its full price x the price of the current quarter x this.
        public double TotalTradeFactor(MyDefinitionId id, bool isOffer)
        {
            double factor;
            return (isOffer ? offerFactors : orderFactors).TryGetValue(id, out factor) ? factor : 1;
        }

        // How much of each item players bought from and sold to all stations together.
        public void UpdateTotalTrade()
        {
            UpdateFactors(true, offerFactors);
            UpdateFactors(false, orderFactors);
        }

        void UpdateFactors(bool offers, Dictionary<MyDefinitionId, double> factors)
        {
            totals.Clear();
            foreach (Station station in stations.Values)
            {
                foreach (Entry entry in (offers ? station.Offers : station.Orders).Values)
                {
                    // Stations stop trading an item now and then. Their untouched stock does not count.
                    if (entry.Max > 0 && (entry.Listed || entry.Used > 0))
                    {
                        Total total;
                        totals.TryGetValue(entry.Item, out total);
                        total.Max += entry.Max;
                        total.Used += entry.Used;
                        total.Stations++;
                        totals[entry.Item] = total;
                    }
                    entry.Listed = false;
                }
            }

            factors.Clear();
            foreach (var pair in totals)
            {
                Total total = pair.Value;
                if (total.Used <= 0)
                    continue;
                double used = total.Used / (total.Max * (1 + UntouchedStations / total.Stations));
                double effect = Math.Min(1, used / settings.FullEffectAt);
                double most = !offers ? -settings.PriceDrop : IsGas(pair.Key) ? settings.GasPriceRise : settings.PriceRise;
                factors[pair.Key] = 1 + most * effect;
            }
        }

        void AppendTotalTrade(StringBuilder text, MyDefinitionId id, bool isOffer)
        {
            int percent = (int)Math.Round(100 * (TotalTradeFactor(id, isOffer) - 1));
            if (percent != 0)
                text.Append(", ").Append(percent > 0 ? "+" : "").Append(percent).Append("% from trade at all stations");
        }

        // ---------------------------------------------------------------- amounts and prices

        Entry OrderEntry(Station station, MyDefinitionId id, int listedAmount)
        {
            Entry entry;
            if (!station.Orders.TryGetValue(id, out entry))
                station.Orders[id] = entry = NewEntry(station, id, false);
            if (entry.Demand <= 0)
                entry.Max = entry.Demand = FullDemand(id, listedAmount);
            return entry;
        }

        int LimitPrice(MyDefinitionId id, int price)
        {
            return costs == null ? price : costs.Limit(id, price);
        }

        // One station's order for expensive items must not be worth more than a good haul of ore.
        double LimitDemand(double demand, int fullPrice)
        {
            if (settings.MostPerOrder <= 0)
                return demand;
            double average = 0;
            foreach (float part in settings.StepPrices)
                average += part / settings.StepPrices.Length;
            return Math.Max(1, Math.Min(demand, Math.Floor(settings.MostPerOrder * (double)sell / (fullPrice * average))));
        }

        Entry NewEntry(Station station, MyDefinitionId id, bool isOffer)
        {
            var entry = new Entry { Item = id, IsOffer = isOffer };
            entry.Handler = (sold, left, total, owner, customer) => OnSale(station, entry, sold, total);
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
            if (IsGas(id))
                return settings.GasRecoveryHours;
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
                {
                    Recover(entry, hours);
                    // Enough to fly on, so nobody is stranded at an empty station.
                    if (IsGas(entry.Item))
                        entry.Used = Math.Min(entry.Used, entry.Max * (1 - settings.GasReserve));
                }
                foreach (Ship ship in station.Ships.Values)
                    ship.SoldHours = Math.Max(0, ship.SoldHours - hours);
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

        // ---------------------------------------------------------------- price lists

        // What every station trades right now, except ships. trades says if a faction deals with the player.
        public PriceBoard Prices(Func<long, bool> trades)
        {
            var board = new PriceBoard { Enabled = settings.ShowPrices };
            if (!settings.ShowPrices)
                return board;

            foreach (var pair in stations)
            {
                Station station = pair.Value;
                if (station.Game == null || !trades(station.Faction))
                    continue;
                var place = new PriceBoard.Place { Id = pair.Key, Name = station.Game.Name ?? "", Position = station.Game.Position };
                board.Places.Add(place);

                foreach (IMyStoreItem listing in station.Game.StoreItems)
                {
                    MyDefinitionId id;
                    if (!TryGetId(listing, out id))
                        continue;
                    bool buys = listing.StoreItemType == StoreItemTypes.Order;
                    Entry entry;
                    bool known = (buys ? station.Orders : station.Offers).TryGetValue(id, out entry);
                    board.Add(place, ShortName(id), buys, listing.PricePerUnit, listing.Amount,
                        known ? Math.Max(listing.Amount, (long)(entry.Max - entry.Used + 0.001)) : listing.Amount);
                }
            }
            return board;
        }

        // False for ships and for listings of the auctions.
        static bool TryGetId(IMyStoreItem listing, out MyDefinitionId id)
        {
            id = Oxygen;
            if (listing.ItemType == ItemTypes.Oxygen)
                return true;
            id = Hydrogen;
            if (listing.ItemType == ItemTypes.Hydrogen)
                return true;
            if (listing.ItemType != ItemTypes.PhysicalItem || !listing.Item.HasValue)
                return false;
            id = listing.Item.Value;
            return !id.SubtypeName.StartsWith(AuctionPrefix);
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
                    AppendTotalTrade(text, id, false);
                }
            }
            return text.ToString();
        }

        public string DescribeStock(Station station)
        {
            var text = new StringBuilder();
            text.Append(station.Game.Name).Append(" (").Append(station.FactionType).Append(", ").Append(station.Location).Append(") sells:");

            int ships = 0, soldShips = 0;
            foreach (Ship ship in station.Ships.Values)
            {
                if (ship.SoldHours > 0)
                    soldShips++;
                else if (ship.ForSale)
                    ships++;
            }
            if (settings.LimitedStock)
                text.Append("\nShips: ").Append(ships).Append(", ").Append(soldShips).Append(" sold out");

            foreach (IMyStoreItem listing in station.Game.StoreItems)
            {
                if (listing.StoreItemType != StoreItemTypes.Offer || listing.ItemType == ItemTypes.Grid)
                    continue;
                if (listing.ItemType == ItemTypes.PhysicalItem && !listing.Item.HasValue)
                    continue;

                MyDefinitionId id = listing.ItemType == ItemTypes.Oxygen ? Oxygen
                    : listing.ItemType == ItemTypes.Hydrogen ? Hydrogen : (MyDefinitionId)listing.Item.Value;
                if (id.SubtypeName.StartsWith(AuctionPrefix))
                    continue;
                text.Append("\n").Append(IsGas(id) ? id.SubtypeName : ShortName(id))
                    .Append(": ").Append(listing.Amount).Append(" at ").Append(listing.PricePerUnit);

                Entry entry;
                if (station.Offers.TryGetValue(id, out entry) && entry.Max > 0)
                {
                    text.Append(", ").Append((int)Math.Round(100 * entry.Used / entry.Max)).Append("% of ")
                        .Append((long)entry.Max).Append(" sold");
                    AppendTotalTrade(text, id, true);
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
                + "\nShips bought: " + shipsSold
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

        // One line per station that offers fewer missions, and one per item with used up demand or a changed price.
        public void Save(StringBuilder text)
        {
            foreach (var pair in stations)
            {
                if (pair.Value.UsedSlots > 0)
                    text.Append("M;").Append(pair.Key).Append(';').Append(Text(pair.Value.UsedSlots)).Append('\n');
                foreach (var ship in pair.Value.Ships)
                    text.Append("G;").Append(pair.Key).Append(';').Append(ship.Key).Append(';').Append(ship.Value.Normal)
                        .Append(';').Append(Text(ship.Value.SoldHours)).Append(';').Append(ship.Value.ForSale ? 1 : 0).Append('\n');
                Save(text, pair.Key, pair.Value.Orders);
                Save(text, pair.Key, pair.Value.Offers);
            }
        }

        void Save(StringBuilder text, long station, Dictionary<MyDefinitionId, Entry> entries)
        {
            foreach (Entry entry in entries.Values)
            {
                // A price moved by the total trade must not be taken for the full price after a reload.
                // Neither must the amount in the listing for the full demand, where a mod gives no maximum.
                bool noMaximum = !entry.IsOffer && FullDemand(entry.Item, 0) <= 1;
                if (entry.Used <= 0 && entry.SetPrice == entry.FullPrice && !noMaximum)
                    continue;
                text.Append(entry.IsOffer ? "S;" : "B;").Append(station).Append(';').Append(entry.Item.ToString())
                    .Append(';').Append(Text(entry.Used)).Append(';').Append(entry.Step).Append(';').Append(entry.FullPrice)
                    .Append(';').Append(entry.SetAmount).Append(';').Append(entry.SetPrice);
                if (!entry.IsOffer)
                    text.Append(';').Append(Text(entry.Demand));
                text.Append('\n');
            }
        }

        public void Load(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split(';');
                long id;
                double used, demand;
                if (parts.Length < 3 || !long.TryParse(parts[1], out id))
                    continue;

                if (parts[0] == "M" && Number(parts[2], out used))
                {
                    GetOrAdd(id).UsedSlots = used;
                    continue;
                }

                long shipId;
                int shipPrice;
                if (parts[0] == "G" && parts.Length >= 4 && long.TryParse(parts[2], out shipId) && int.TryParse(parts[3], out shipPrice))
                {
                    // Saves from older versions stop after the price.
                    var ship = new Ship { Normal = shipPrice };
                    if (parts.Length == 6 && Number(parts[4], out ship.SoldHours))
                        ship.ForSale = parts[5] == "1";
                    GetOrAdd(id).Ships[shipId] = ship;
                    continue;
                }

                MyDefinitionId item;
                int step, fullPrice, amount, price;
                if (parts.Length < 8 || !MyDefinitionId.TryParse(parts[2], out item) || !Number(parts[3], out used)
                    || !int.TryParse(parts[4], out step) || !int.TryParse(parts[5], out fullPrice)
                    || !int.TryParse(parts[6], out amount) || !int.TryParse(parts[7], out price))
                    continue;

                Station station = GetOrAdd(id);
                Entry entry = NewEntry(station, item, parts[0] == "S");
                entry.Used = used;
                entry.Step = Math.Max(0, Math.Min(4, step));
                entry.FullPrice = fullPrice;
                entry.SetAmount = amount;
                entry.SetPrice = price;
                entry.Loaded = true;
                // Both are worked out again at the first look, except for items whose mod gives no maximum.
                entry.Max = used + amount;
                if (!entry.IsOffer) // saves from older versions stop before the demand
                    entry.Max = entry.Demand = FullDemand(item, parts.Length > 8 && Number(parts[8], out demand) ? (int)demand : amount);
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
