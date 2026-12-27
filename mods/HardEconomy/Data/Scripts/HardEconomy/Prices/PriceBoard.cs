using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Definitions;
using VRage.Game;
using VRageMath;

namespace HardEconomy
{
    // What every station pays and charges. The server sends it to a player who looks at prices, because
    // only the server knows what stations trade.
    public class PriceBoard
    {
        const char Separator = '\u0001';
        const int RowsPerPage = 10;
        const int PieceLength = 15000;

        // The newest one this game has received. Null until the server has sent the first.
        public static PriceBoard Current;

        public class Place
        {
            public long Id;
            public string Name = "";
            public Vector3D Position;
        }

        public class Listing
        {
            public Place Place;
            public int Price;
            public int Amount;  // traded at this price, 0 = nothing right now
            public long Total;  // traded in all, the rest at a worse price
        }

        public class Item
        {
            public string Id, Name;
            public readonly List<Listing> Buyers = new List<Listing>();  // stations that buy it from players
            public readonly List<Listing> Sellers = new List<Listing>(); // stations that sell it to players
        }

        // One page of the LCD app.
        public class Page
        {
            public string Title;
            public bool ToSell; // shows where players can sell, otherwise where they can buy
            public readonly List<Item> Items = new List<Item>();
        }

        static readonly string[] Groups = { "Ore", "Ingot", "Component", "AmmoMagazine", "" };
        static readonly string[] GroupNames = { "ores", "ingots", "components", "ammo", "other goods" };

        public bool Enabled = true;
        public DateTime Received = DateTime.UtcNow;
        public readonly List<Place> Places = new List<Place>();
        public readonly List<Item> Items = new List<Item>();
        public readonly List<Page> Pages = new List<Page>();
        readonly Dictionary<string, Item> byId = new Dictionary<string, Item>();

        public void Add(Place place, string id, bool stationBuys, int price, int amount, long total)
        {
            Item item;
            if (!byId.TryGetValue(id, out item))
            {
                byId[id] = item = new Item { Id = id };
                Items.Add(item);
            }
            (stationBuys ? item.Buyers : item.Sellers).Add(new Listing { Place = place, Price = price, Amount = amount, Total = total });
        }

        // Gives items the names that this player's game shows, and sorts them. Call it once, after the last Add.
        public void Finish()
        {
            foreach (Item item in Items)
                item.Name = NameOf(item.Id);
            Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            AddPages(true);
            AddPages(false);
        }

        void AddPages(bool toSell)
        {
            for (int group = 0; group < Groups.Length; group++)
            {
                Page page = null;
                foreach (Item item in Items)
                {
                    if (GroupOf(item.Id) != group || (toSell ? item.Buyers : item.Sellers).Count == 0)
                        continue;
                    if (page == null || page.Items.Count == RowsPerPage)
                    {
                        page = new Page { Title = (toSell ? "Sell " : "Buy ") + GroupNames[group], ToSell = toSell };
                        Pages.Add(page);
                    }
                    page.Items.Add(item);
                }
            }
        }

        static int GroupOf(string id)
        {
            string type = id.Substring(0, id.IndexOf('/'));
            for (int i = 0; i < Groups.Length - 1; i++)
            {
                if (type == Groups[i])
                    return i;
            }
            return Groups.Length - 1;
        }

        static string NameOf(string id)
        {
            MyDefinitionId full;
            MyPhysicalItemDefinition item;
            if (MyDefinitionId.TryParse("MyObjectBuilder_" + id, out full) && MyDefinitionManager.Static.TryGetDefinition(full, out item)
                && !string.IsNullOrEmpty(item.DisplayNameText))
                return item.DisplayNameText;
            return id.Substring(id.IndexOf('/') + 1);
        }

        // Best price first and then the nearest. Leaves out stations that trade none right now.
        public static List<Listing> Sorted(List<Listing> listings, bool toSell, Vector3D from)
        {
            List<Listing> open = listings.FindAll(l => l.Amount > 0);
            open.Sort((a, b) =>
            {
                int order = toSell ? b.Price.CompareTo(a.Price) : a.Price.CompareTo(b.Price);
                return order != 0 ? order
                    : Vector3D.DistanceSquared(a.Place.Position, from).CompareTo(Vector3D.DistanceSquared(b.Place.Position, from));
            });
            return open;
        }

        public static Listing Best(List<Listing> listings, bool toSell, Vector3D from)
        {
            List<Listing> open = Sorted(listings, toSell, from);
            return open.Count == 0 ? null : open[0];
        }

        public Place Nearest(Vector3D position)
        {
            Place nearest = null;
            foreach (Place place in Places)
            {
                if (nearest == null || Vector3D.DistanceSquared(place.Position, position) < Vector3D.DistanceSquared(nearest.Position, position))
                    nearest = place;
            }
            return nearest;
        }

        // ---------------------------------------------------------------- texts

        public static string Distance(Vector3D from, Place place)
        {
            double km = Vector3D.Distance(from, place.Position) / 1000;
            return km.ToString(km < 100 ? "0.0" : "#,0", CultureInfo.InvariantCulture) + " km";
        }

        public static string Number(long number)
        {
            return number.ToString("#,0", CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- sending

        // First the items, and then every station with its listings, which name items by number.
        public string Write()
        {
            var text = new StringBuilder(Enabled ? "on" : "off");
            var lines = new Dictionary<Place, StringBuilder>();
            foreach (Place place in Places)
            {
                lines[place] = new StringBuilder("\nP").Append(place.Id).Append(Separator)
                    .Append(place.Name.Replace('\n', ' ').Replace(Separator, ' ')).Append(Separator)
                    .Append(Whole(place.Position.X)).Append(Separator).Append(Whole(place.Position.Y)).Append(Separator).Append(Whole(place.Position.Z));
            }
            for (int i = 0; i < Items.Count; i++)
            {
                text.Append("\nI").Append(Items[i].Id);
                Write(lines, i, Items[i].Buyers, 'B');
                Write(lines, i, Items[i].Sellers, 'S');
            }
            foreach (Place place in Places)
                text.Append(lines[place]);
            return text.ToString();
        }

        static void Write(Dictionary<Place, StringBuilder> lines, int item, List<Listing> listings, char kind)
        {
            foreach (Listing listing in listings)
            {
                StringBuilder line = lines[listing.Place].Append('\n').Append(kind).Append(item).Append(Separator)
                    .Append(Whole(listing.Price)).Append(Separator).Append(Whole(listing.Amount));
                if (listing.Total != listing.Amount)
                    line.Append(Separator).Append(Whole(listing.Total));
            }
        }

        static string Whole(double value)
        {
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        // A world with many stations makes a long text, so it is sent in pieces that end at a line.
        public static List<string> Split(string text)
        {
            var pieces = new List<string>();
            int start = 0;
            while (text.Length - start > PieceLength)
            {
                int end = text.LastIndexOf('\n', start + PieceLength, PieceLength);
                if (end <= start)
                    break;
                pieces.Add(text.Substring(start, end - start));
                start = end;
            }
            pieces.Add(text.Substring(start));
            return pieces;
        }

        // Returns null when it is not a price board.
        public static PriceBoard Read(string text)
        {
            string[] lines = text.Split('\n');
            if (lines[0] != "on" && lines[0] != "off")
                return null;

            var board = new PriceBoard { Enabled = lines[0] == "on" };
            var ids = new List<string>();
            Place place = null;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i] == "")
                    return null;
                char kind = lines[i][0];
                string[] parts = lines[i].Substring(1).Split(Separator);
                if (kind == 'I')
                {
                    if (parts[0].IndexOf('/') < 0)
                        return null;
                    ids.Add(parts[0]);
                }
                else if (kind == 'P')
                {
                    long id;
                    double x, y, z;
                    if (parts.Length != 5 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
                        || !Decimal(parts[2], out x) || !Decimal(parts[3], out y) || !Decimal(parts[4], out z))
                        return null;
                    place = new Place { Id = id, Name = parts[1], Position = new Vector3D(x, y, z) };
                    board.Places.Add(place);
                }
                else
                {
                    long item, price, amount, total;
                    if (place == null || parts.Length < 3 || !Integer(parts[0], out item) || item < 0 || item >= ids.Count
                        || !Integer(parts[1], out price) || !Integer(parts[2], out amount) || !Integer(parts[parts.Length - 1], out total))
                        return null;
                    board.Add(place, ids[(int)item], kind == 'B', (int)price, (int)amount, total);
                }
            }
            board.Finish();
            return board;
        }

        static bool Integer(string text, out long value)
        {
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        static bool Decimal(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
