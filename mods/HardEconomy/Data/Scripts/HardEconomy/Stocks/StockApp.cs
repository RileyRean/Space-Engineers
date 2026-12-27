using System;
using System.Collections.Generic;
using System.Globalization;
using Sandbox.Game.GameSystems.TextSurfaceScripts;
using Sandbox.ModAPI;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI;
using VRageMath;

namespace HardEconomy
{
    // The LCD app where players buy and sell shares of the economy's factions. It lists all factions, and
    // opening one shows its price over the last day, what moved it, and the buttons to trade.
    // The first click on Buy or Sell asks for confirmation, and the second one does it.
    [MyTextSurfaceScript("HardEconomyStocks", "Faction stocks")]
    public class StockApp : ScreenApp
    {
        const int RowsPerPage = 8;
        const double SideShare = 0.2;  // of the screen's width, for Previous and for Next in the list
        const double SecondsToConfirm = 6;
        const double DoubleClick = 0.3; // seconds; one hasty double click should not spend money
        const double SecondsSending = 1.5;

        // The last one means as many as possible.
        static readonly int[] Amounts = { 100, 1000, 5000, int.MaxValue };

        enum Area
        {
            // The list
            PreviousPage, NextRow, Open, NextPage,
            // One faction, from left to right
            Back, Sell, Amount, Buy, NextFaction
        }

        class View
        {
            public int Row, Amount = 1;
            public long Faction; // the selected one, because rows can move
            public bool Open;
        }

        static readonly Dictionary<IMyCubeBlock, View> views = new Dictionary<IMyCubeBlock, View>();
        // What waits for a second click.
        static IMyCubeBlock askedOn;
        static string asked;
        static DateTime askedAt, sentAt;

        public StockApp(IMyTextSurface surface, IMyCubeBlock block, Vector2 size) : base(surface, block, size)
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
            askedOn = null;
            ScreenApp.Forget();
        }

        internal static void Redraw()
        {
            RedrawAll();
        }

        // ---------------------------------------------------------------- clicking

        protected override int AreaAt(double across)
        {
            View view;
            if (IsSlim)
                return (int)Area.NextFaction;
            if (views.TryGetValue(Block, out view) && view.Open)
                return (int)Area.Back + Math.Max(0, Math.Min(4, (int)(across * 5)));
            return (int)(across > 1 - SideShare ? Area.NextPage : across < SideShare ? Area.PreviousPage : across < 0.5 ? Area.NextRow : Area.Open);
        }

        protected override string Click(int area)
        {
            StockSession.Want();
            RedrawAll();
            StockBoard board = StockBoard.Current;
            if (!IsReady(board))
                return null;

            View view = ViewOf(board);
            StockBoard.Row row = board.Rows[view.Row];
            switch ((Area)area)
            {
                case Area.PreviousPage:
                    int pages = PagesOf(board);
                    Select(board, view, (view.Row / RowsPerPage + pages - 1) % pages * RowsPerPage);
                    break;
                case Area.NextPage:
                    Select(board, view, (view.Row / RowsPerPage + 1) % PagesOf(board) * RowsPerPage);
                    break;
                case Area.NextRow:
                    int top = view.Row / RowsPerPage * RowsPerPage;
                    Select(board, view, view.Row + 1 < Math.Min(top + RowsPerPage, board.Rows.Count) ? view.Row + 1 : top);
                    break;
                case Area.NextFaction:
                    Select(board, view, (view.Row + 1) % board.Rows.Count);
                    break;
                case Area.Open:
                    view.Open = true;
                    break;
                case Area.Back:
                    view.Open = false;
                    askedOn = null;
                    break;
                case Area.Amount:
                    view.Amount = (view.Amount + 1) % Amounts.Length;
                    askedOn = null;
                    break;
                case Area.Buy:
                case Area.Sell:
                    bool buying = area == (int)Area.Buy;
                    int shares = buying ? SharesToBuy(board, row, view) : SharesToSell(row, view);
                    if (shares > 0 && !IsSending)
                        AskOrSend(CommandFor(board, row, buying, shares));
                    break;
            }
            return null;
        }

        void AskOrSend(string command)
        {
            double waited = (DateTime.UtcNow - askedAt).TotalSeconds;
            if (!IsAsking(command))
            {
                askedOn = Block;
                asked = command;
                askedAt = DateTime.UtcNow;
            }
            else if (waited >= DoubleClick)
            {
                askedOn = null;
                sentAt = DateTime.UtcNow;
                StockSession.Send(command);
            }
        }

        // The price is part of it, so a new price asks again.
        bool IsAsking(string command)
        {
            return askedOn == Block && asked == command && (DateTime.UtcNow - askedAt).TotalSeconds <= SecondsToConfirm;
        }

        static bool IsSending
        {
            get { return (DateTime.UtcNow - sentAt).TotalSeconds < SecondsSending; }
        }

        static string CommandFor(StockBoard board, StockBoard.Row row, bool buying, int shares)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3}", buying ? "buy" : "sell", row.Faction, shares, Total(board, row, buying, shares));
        }

        static long Total(StockBoard board, StockBoard.Row row, bool buying, int shares)
        {
            return buying ? StockMarket.CostOf(row.Quote, shares, board.FeePercent) : StockMarket.PayoutOf(row.Quote, shares, board.FeePercent);
        }

        // Fewer than chosen when the player cannot own or pay for that many.
        static int SharesToBuy(StockBoard board, StockBoard.Row row, View view)
        {
            if (row.Hostile)
                return 0;
            int most = Math.Min(Amounts[view.Amount], row.Room);
            long balance = Balance();
            double each = row.Quote * (1 + board.FeePercent / 100.0);
            if (most > 0 && StockMarket.CostOf(row.Quote, most, board.FeePercent) > balance)
            {
                most = (int)Math.Min(most, balance / each);
                // Totals are rounded up.
                while (most > 0 && StockMarket.CostOf(row.Quote, most, board.FeePercent) > balance)
                    most--;
            }
            return most;
        }

        static int SharesToSell(StockBoard.Row row, View view)
        {
            return Math.Min(Amounts[view.Amount], row.Mine);
        }

        static long Balance()
        {
            long balance;
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.TryGetBalanceInfo(out balance) ? balance : 0;
        }

        static bool IsReady(StockBoard board)
        {
            return board != null && board.Enabled && board.Rows.Count > 0;
        }

        static int PagesOf(StockBoard board)
        {
            return (board.Rows.Count + RowsPerPage - 1) / RowsPerPage;
        }

        static void Select(StockBoard board, View view, int row)
        {
            view.Row = row;
            view.Faction = board.Rows[row].Faction;
            askedOn = null;
        }

        View ViewOf(StockBoard board)
        {
            View view;
            if (!views.TryGetValue(Block, out view))
                views[Block] = view = new View();
            int row = board.Rows.FindIndex(r => r.Faction == view.Faction);
            view.Row = row >= 0 ? row : Math.Min(view.Row, board.Rows.Count - 1);
            view.Faction = board.Rows[view.Row].Faction;
            return view;
        }

        // ---------------------------------------------------------------- drawing

        protected override void Draw()
        {
            StockSession.Want();
            StockBoard board = StockBoard.Current;
            string problem = board == null ? "Loading..." : !board.Enabled ? "The stock market is switched off" : "No faction has shares";
            View view = IsReady(board) ? ViewOf(board) : null;
            if (IsSlim)
                DrawSlim(board, view, problem);
            else if (view == null)
            {
                DrawHeader("STOCKS", "");
                Write(problem, Margin, 200, 1.4f, Dim);
            }
            else if (view.Open)
                DrawFaction(board, view);
            else
                DrawList(board, view);
        }

        void DrawList(StockBoard board, View view)
        {
            const float Top = 112, RowHeight = 41;
            float owned = Width - Margin, change = Width * 0.78f, price = Width * 0.61f;
            DrawHeader("STOCKS", StockMarket.Money(board.Worth));
            Write("Faction", Margin, 84, 0.75f, Dim);
            Write("Price", price, 84, 0.75f, Dim, TextAlignment.RIGHT);
            Write("24 h", change, 84, 0.75f, Dim, TextAlignment.RIGHT);
            Write("You own", owned, 84, 0.75f, Dim, TextAlignment.RIGHT);

            int top = view.Row / RowsPerPage * RowsPerPage;
            for (int i = top; i < Math.Min(top + RowsPerPage, board.Rows.Count); i++)
            {
                StockBoard.Row row = board.Rows[i];
                float y = Top + (i - top) * RowHeight;
                if (i == view.Row)
                    Box(0, y - 4, Width, RowHeight - 4, Lit);
                Write(row.Name, Margin, y, 1f, row.Hostile ? Urgent : Bright, TextAlignment.LEFT, price - Margin - 96);
                Write(StockSession.Price(row.Quote), price, y, 0.95f, Hazard, TextAlignment.RIGHT, 88);
                Write(Signed(row.Change, "0.0") + "%", change, y, 0.9f, ColorOf(row.Change), TextAlignment.RIGHT, change - price - 8);
                Write(row.Mine == 0 ? "-" : StockMarket.Number(row.Mine), owned, y, 0.9f, row.Mine == 0 ? Dim : Bright, TextAlignment.RIGHT, owned - change - 8);
            }

            float side = Width * (float)SideShare, middle = Width / 2 - side;
            DrawButton(Area.PreviousPage, 0, side - 3, "<");
            DrawButton(Area.NextRow, side + 3, middle - 6, "Next");
            DrawButton(Area.Open, Width / 2 + 3, middle - 6, "Open");
            DrawButton(Area.NextPage, Width - side + 3, side - 3, ">");
        }

        void DrawFaction(StockBoard board, View view)
        {
            StockBoard.Row row = board.Rows[view.Row];
            float right = Width - Margin;
            DrawHeader("STOCKS", view.Row + 1 + "/" + board.Rows.Count);
            Write(row.Name, Margin, 80, 1.3f, Bright, TextAlignment.LEFT, Width - 2 * Margin - 170);
            Write(StockSession.Price(row.Quote) + " SC", right, 80, 1.3f, Hazard, TextAlignment.RIGHT, 160);
            Write(row.Hostile ? "Hostile to you, sells you no shares" : row.Rival == "" ? "" : "Rival: " + row.Rival, Margin, 116, 0.8f,
                row.Hostile ? Urgent : Dim, TextAlignment.LEFT, Width - 2 * Margin - 170);
            Write("24 h " + Signed(row.Change, "0.0") + "%", right, 116, 0.8f, ColorOf(row.Change), TextAlignment.RIGHT, 160);

            DrawChart(row, 142, 138);

            for (int i = 0; i < row.Events.Count; i++)
            {
                double change = row.Events[i].Change;
                Write(row.Events[i].Text, Margin, 288 + i * 26, 0.85f, Bright, TextAlignment.LEFT, Width - 2 * Margin - 90);
                if (Math.Abs(change) >= 0.005)
                    Write(Signed(change, "0.00"), right, 288 + i * 26, 0.85f, ColorOf(change), TextAlignment.RIGHT, 80);
            }

            Box(Margin, 370, Width - 2 * Margin, 2, Panel);
            if (row.Mine == 0)
                Write("You own no shares", Margin, 380, 0.95f, Dim);
            else
            {
                long worth = StockMarket.WorthOf(row.Quote, row.Mine);
                Write("You own " + StockMarket.Number(row.Mine) + " shares", Margin, 380, 0.95f, Bright, TextAlignment.LEFT, Width / 2 + 20);
                Write(StockMarket.Money(worth), right, 380, 0.95f, Bright, TextAlignment.RIGHT, Width / 2 - 2 * Margin - 28);
                Write("Paid " + StockMarket.Money(row.Paid), Margin, 410, 0.85f, Dim, TextAlignment.LEFT, Width / 2 + 20);
                Write(Signed(worth - row.Paid, "#,0"), right, 410, 0.85f, ColorOf(worth - row.Paid), TextAlignment.RIGHT, Width / 2 - 2 * Margin - 28);
            }

            int buy = SharesToBuy(board, row, view), sell = SharesToSell(row, view);
            float step = Width / 5;
            DrawButton(Area.Back, 0, step - 3, "Back");
            DrawTrade(board, row, false, sell, step + 3, step - 6, "none to sell");
            DrawButton(Area.Amount, 2 * step + 3, step - 6, Amounts[view.Amount] == int.MaxValue ? "Max" : StockMarket.Number(Amounts[view.Amount]), "amount");
            DrawTrade(board, row, true, buy, 3 * step + 3, step - 6, row.Hostile ? "hostile" : row.Room == 0 ? "limit reached" : "no money");
            DrawButton(Area.NextFaction, 4 * step + 3, step - 3, ">");
        }

        void DrawTrade(StockBoard board, StockBoard.Row row, bool buying, int shares, float x, float buttonWidth, string whyNot)
        {
            Area area = buying ? Area.Buy : Area.Sell;
            string name = buying ? "Buy" : "Sell";
            if (shares <= 0)
                Button(x, buttonWidth, name, Panel, Dim, whyNot);
            else if (IsSending)
                Button(x, buttonWidth, name, Panel, Dim, "sending...");
            else if (IsAsking(CommandFor(board, row, buying, shares)))
                Button(x, buttonWidth, StockMarket.Number(Total(board, row, buying, shares)) + "?", Good, Back, ClickName + " again");
            else
                DrawButton(area, x, buttonWidth, name + " " + StockMarket.Number(shares), StockMarket.Money(Total(board, row, buying, shares)));
        }

        // A line made of upright and level boxes, because prices move in steps.
        void DrawChart(StockBoard.Row row, float y, float height)
        {
            const float Edge = 12, Line = 3;
            Box(0, y, Width, height, Panel);
            var prices = new List<double>(row.History) { row.Quote };
            double low = row.Quote, high = row.Quote;
            foreach (double price in prices)
            {
                low = Math.Min(low, price);
                high = Math.Max(high, price);
            }
            // Tiny changes should look tiny.
            double spare = Math.Max(0, row.Quote * 0.04 - (high - low)) / 2;
            low -= spare;
            high += spare;

            float width = (Width - 2 * Margin) / prices.Count, room = height - 2 * Edge - Line;
            float before = 0;
            for (int i = 0; i < prices.Count; i++)
            {
                float at = y + Edge + room * (float)((high - prices[i]) / (high - low));
                float x = Margin + i * width;
                Box(x, at, width, Line, Hazard);
                if (i > 0)
                    Box(x, Math.Min(at, before), Line, Math.Abs(at - before) + Line, Hazard);
                before = at;
            }
        }

        void DrawSlim(StockBoard board, View view, string problem)
        {
            float left = Width < 300 ? 0 : 124; // very short ones have no room for the name
            if (left > 0)
            {
                Box(0, 0, left, Height, Hazard);
                Write("STOCKS", 62, 16, 1.1f, Back, TextAlignment.CENTER, 108);
            }
            float room = Width - left - 24;
            if (view == null)
            {
                Write(problem, left + 12, 16, 0.95f, Bright, TextAlignment.LEFT, room);
                return;
            }
            StockBoard.Row row = board.Rows[view.Row];
            Write(row.Name + (row.Mine == 0 ? "" : ", you own " + StockMarket.Number(row.Mine)), left + 12, 3, 0.95f, Bright, TextAlignment.LEFT, room);
            Write(StockSession.Price(row.Quote) + " SC, 24 h " + Signed(row.Change, "0.0") + "%", left + 12, 32, 0.95f, ColorOf(row.Change), TextAlignment.LEFT, room);
        }

        void DrawButton(Area area, float x, float buttonWidth, string text, string below = "")
        {
            bool aimed = IsAimed((int)area);
            Button(x, buttonWidth, text, aimed ? Hazard : Panel, aimed ? Back : Bright, below);
        }

        static Color ColorOf(double change)
        {
            return change >= 0.005 ? Good : change <= -0.005 ? Urgent : Dim;
        }

        static string Signed(double value, string format)
        {
            string text = Math.Abs(value).ToString(format, CultureInfo.InvariantCulture);
            return (value >= 0 ? "+" : "-") + text;
        }
    }
}
