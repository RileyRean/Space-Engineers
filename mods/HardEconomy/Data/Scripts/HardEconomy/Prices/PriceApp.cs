using System;
using System.Collections.Generic;
using Sandbox.Game.GameSystems.TextSurfaceScripts;
using Sandbox.ModAPI;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // The LCD app that compares the prices of all stations. A page lists items with the best price for each.
    // Opening an item shows the best stations to sell and to buy it, and those can be marked on the HUD.
    [MyTextSurfaceScript("HardEconomyPrices", "Station prices")]
    public class PriceApp : ScreenApp
    {
        const int MostBuyers = 5, MostSellers = 4;
        const double SideShare = 0.2; // of the screen's width, for Previous and for Next

        enum Area
        {
            Previous,
            Left,  // next item on a page, back on an item
            Right, // open on a page, mark on an item
            Next
        }

        class View
        {
            public int Page, Row;
            public bool Open; // shows one item
        }

        static readonly Dictionary<IMyCubeBlock, View> views = new Dictionary<IMyCubeBlock, View>();

        public PriceApp(IMyTextSurface surface, IMyCubeBlock block, Vector2 size) : base(surface, block, size)
        {
        }

        protected override void ForgetBlock()
        {
            views.Remove(Block);
        }

        // Another world starts without any of this.
        public static new void Forget()
        {
            views.Clear();
            ScreenApp.Forget();
        }

        // ---------------------------------------------------------------- clicking

        protected override int AreaAt(double across)
        {
            if (across > 1 - SideShare)
                return (int)Area.Next;
            if (IsSlim)
                return (int)Area.Right;
            return (int)(across < SideShare ? Area.Previous : across < 0.5 ? Area.Left : Area.Right);
        }

        protected override string Click(int area)
        {
            PriceSession.Want(true);
            RedrawAll();
            PriceBoard board = PriceBoard.Current;
            if (board == null || board.Pages.Count == 0)
                return null;

            View view = ViewOf(board);
            bool showsItem = view.Open || IsSlim;
            switch ((Area)area)
            {
                case Area.Previous:
                    Step(board, view, showsItem, -1);
                    break;
                case Area.Next:
                    Step(board, view, showsItem, 1);
                    break;
                case Area.Left:
                    if (view.Open)
                        view.Open = false;
                    else
                        view.Row = (view.Row + 1) % board.Pages[view.Page].Items.Count;
                    break;
                case Area.Right:
                    if (showsItem)
                        MarkNext(board, view);
                    else
                        view.Open = true;
                    break;
            }
            return null;
        }

        // Prices change, and with them the pages.
        View ViewOf(PriceBoard board)
        {
            View view;
            if (!views.TryGetValue(Block, out view))
                views[Block] = view = new View();
            view.Page = Math.Min(view.Page, board.Pages.Count - 1);
            view.Row = Math.Min(view.Row, board.Pages[view.Page].Items.Count - 1);
            return view;
        }

        static void Step(PriceBoard board, View view, bool byItem, int direction)
        {
            view.Row += direction;
            if (byItem && view.Row >= 0 && view.Row < board.Pages[view.Page].Items.Count)
                return;
            view.Page = (view.Page + direction + board.Pages.Count) % board.Pages.Count;
            view.Row = byItem && direction < 0 ? board.Pages[view.Page].Items.Count - 1 : 0;
        }

        // Every click marks the next station on the screen, and after the last one none.
        void MarkNext(PriceBoard board, View view)
        {
            PriceBoard.Page page = board.Pages[view.Page];
            PriceBoard.Item item = page.Items[view.Row];
            var shown = new List<PriceBoard.Listing>();
            int buyers = 0;
            if (IsSlim)
            {
                PriceBoard.Listing best = PriceBoard.Best(page.ToSell ? item.Buyers : item.Sellers, page.ToSell, Block.GetPosition());
                if (best != null)
                    shown.Add(best);
                buyers = page.ToSell ? shown.Count : 0;
            }
            else
            {
                shown.AddRange(First(item.Buyers, true, MostBuyers));
                buyers = shown.Count;
                shown.AddRange(First(item.Sellers, false, MostSellers));
            }

            // A station can be in both lists, so the labels tell which one is marked.
            var labels = new List<string>();
            for (int i = 0; i < shown.Count; i++)
                labels.Add(LabelOf(item, i < buyers, shown[i]));
            int next = labels.IndexOf(PriceSession.MarkedLabel) + 1;
            if (next >= shown.Count)
                PriceSession.Unmark();
            else
                PriceSession.Mark(shown[next].Place, labels[next]);
        }

        static string LabelOf(PriceBoard.Item item, bool toSell, PriceBoard.Listing listing)
        {
            return (toSell ? "Sell " : "Buy ") + item.Name + ": " + listing.Place.Name;
        }

        List<PriceBoard.Listing> First(List<PriceBoard.Listing> listings, bool toSell, int most)
        {
            List<PriceBoard.Listing> sorted = PriceBoard.Sorted(listings, toSell, Block.GetPosition());
            return sorted.GetRange(0, Math.Min(most, sorted.Count));
        }

        // ---------------------------------------------------------------- drawing

        protected override void Draw()
        {
            PriceSession.Want(false);
            PriceBoard board = PriceBoard.Current;
            bool ready = board != null && board.Pages.Count > 0;
            string problem = board == null ? "Loading..." : !board.Enabled ? "Price lists are switched off" : "No station trades with you";
            View view = ready ? ViewOf(board) : null;
            if (IsSlim)
            {
                DrawSlim(board, view, problem);
                return;
            }

            DrawHeader("PRICES", ready ? board.Pages[view.Page].Title + "  " + (view.Page + 1) + "/" + board.Pages.Count : "all stations");
            if (!ready)
            {
                Write(problem, Margin, 200, 1.4f, Dim);
                return;
            }

            if (view.Open)
                DrawItem(board.Pages[view.Page].Items[view.Row]);
            else
                DrawPage(board.Pages[view.Page], view.Row);

            float side = Width * (float)SideShare, middle = Width / 2 - side;
            DrawButton(Area.Previous, 0, side - 3, "<");
            DrawButton(Area.Left, side + 3, middle - 6, view.Open ? "Back" : "Next item");
            DrawButton(Area.Right, Width / 2 + 3, middle - 6, view.Open ? "Mark on HUD" : "Open");
            DrawButton(Area.Next, Width - side + 3, side - 3, ">");
        }

        void DrawButton(Area area, float x, float buttonWidth, string text)
        {
            bool aimed = IsAimed((int)area);
            Button(x, buttonWidth, text, aimed ? Hazard : Panel, aimed ? Back : Bright);
        }

        void DrawPage(PriceBoard.Page page, int selected)
        {
            const float Top = 108, RowHeight = 34;
            float price = Width * 0.47f;
            Write("Item", Margin, 82, 0.75f, Dim);
            Write(page.ToSell ? "Pays" : "Costs", price, 82, 0.75f, Dim, TextAlignment.RIGHT);
            Write(page.ToSell ? "Best station" : "Cheapest station", price + 14, 82, 0.75f, Dim);
            for (int i = 0; i < page.Items.Count; i++)
            {
                PriceBoard.Item item = page.Items[i];
                float y = Top + i * RowHeight;
                if (i == selected)
                    Box(0, y - 2, Width, RowHeight - 2, Lit);
                Write(item.Name, Margin, y, 0.9f, Bright, TextAlignment.LEFT, price - Margin - 72);
                PriceBoard.Listing best = PriceBoard.Best(page.ToSell ? item.Buyers : item.Sellers, page.ToSell, Block.GetPosition());
                if (best == null)
                {
                    Write("-", price, y, 0.9f, Dim, TextAlignment.RIGHT);
                    Write(page.ToSell ? "nobody wants more" : "sold out everywhere", price + 14, y, 0.8f, Dim, TextAlignment.LEFT, Width - price - 14 - Margin);
                    continue;
                }
                Write(PriceBoard.Number(best.Price), price, y, 0.9f, Hazard, TextAlignment.RIGHT, 66);
                DrawPlace(best.Place, price + 14, y);
            }
        }

        void DrawItem(PriceBoard.Item item)
        {
            const float RowHeight = 29;
            Write(item.Name, Margin, 82, 1.4f, Bright);
            DrawStations(item, true, MostBuyers, 128, RowHeight);
            DrawStations(item, false, MostSellers, 306, RowHeight);
        }

        void DrawStations(PriceBoard.Item item, bool toSell, int most, float y, float rowHeight)
        {
            List<PriceBoard.Listing> listings = toSell ? item.Buyers : item.Sellers;
            float price = Margin + 66, amount = Width * 0.37f;
            List<PriceBoard.Listing> shown = First(listings, toSell, most);
            int open = listings.FindAll(l => l.Amount > 0).Count;
            Write((toSell ? "Sell it here" : "Buy it here") + (open > shown.Count ? ", best " + shown.Count + " of " + open : ""), Margin, y, 0.8f, toSell ? Good : Hazard,
                TextAlignment.LEFT, Width - 2 * Margin);
            if (shown.Count == 0)
            {
                Write(listings.Count == 0 ? (toSell ? "No station buys this" : "No station sells this")
                    : toSell ? "Nobody wants more right now" : "Sold out everywhere", Margin, y + 27, 0.9f, Dim);
                return;
            }
            for (int i = 0; i < shown.Count; i++)
            {
                float row = y + 27 + i * rowHeight;
                if (LabelOf(item, toSell, shown[i]) == PriceSession.MarkedLabel)
                    Box(0, row - 1, Width, rowHeight - 2, Lit);
                Write(PriceBoard.Number(shown[i].Price), price, row, 0.85f, Bright, TextAlignment.RIGHT, 66);
                Write((toSell ? "wants " : "has ") + PriceBoard.Number(shown[i].Amount), amount, row, 0.75f, Dim, TextAlignment.RIGHT, amount - price - 10);
                DrawPlace(shown[i].Place, amount + 14, row);
            }
        }

        void DrawPlace(PriceBoard.Place place, float x, float y)
        {
            const float DistanceRoom = 74;
            Write(place.Name, x, y, 0.8f, Bright, TextAlignment.LEFT, Width - Margin - DistanceRoom - 8 - x);
            Write(PriceBoard.Distance(Block.GetPosition(), place), Width - Margin, y, 0.8f, Dim, TextAlignment.RIGHT, DistanceRoom);
        }

        void DrawSlim(PriceBoard board, View view, string problem)
        {
            float left = Width < 300 ? 0 : 124; // very short ones have no room for the name
            float side = Width * (float)SideShare * 0.6f;
            if (left > 0)
            {
                Box(0, 0, left, Height, Hazard);
                Write("PRICES", 62, 16, 1.1f, Back, TextAlignment.CENTER, 108);
            }
            float room = Width - left - side - 20;
            if (view == null)
            {
                Write(problem, left + 12, 16, 0.95f, Bright, TextAlignment.LEFT, room);
                return;
            }

            bool next = IsAimed((int)Area.Next);
            Box(Width - side, 0, side, Height, next ? Hazard : Panel);
            Write(">", Width - side / 2, 16, 1.1f, next ? Back : Bright, TextAlignment.CENTER, side);

            PriceBoard.Page page = board.Pages[view.Page];
            PriceBoard.Item item = page.Items[view.Row];
            PriceBoard.Listing best = PriceBoard.Best(page.ToSell ? item.Buyers : item.Sellers, page.ToSell, Block.GetPosition());
            Write((page.ToSell ? "Sell " : "Buy ") + item.Name + (best == null ? "" : ": " + PriceBoard.Number(best.Price) + " SC"),
                left + 12, 3, 0.95f, Bright, TextAlignment.LEFT, room);
            Write(best == null ? (page.ToSell ? "Nobody wants more right now" : "Sold out everywhere")
                : best.Place.Name + ", " + PriceBoard.Distance(Block.GetPosition(), best.Place),
                left + 12, 32, 0.95f, best != null && LabelOf(item, page.ToSell, best) == PriceSession.MarkedLabel ? Good : Hazard, TextAlignment.LEFT, room);
        }
    }
}
