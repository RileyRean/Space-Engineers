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
    // "Vrakro", the LCD app where players see the auctions and bid. They pick it in a screen's Apps list.
    // It draws AuctionBoard.Current. Left of the middle is the previous
    // auction, right of it the next. In the middle, the first click asks for confirmation and the second one bids.
    [MyTextSurfaceScript("HardEconomyVrakro", "Vrakro wreck auctions")]
    public class AuctionApp : ScreenApp
    {
        const string Name = "VRAKRO";
        const string PickUp = "You won! Fly to the station to get it";
        const double SecondsToConfirm = 6;
        const double DoubleClick = 0.3; // seconds; one hasty double click should not spend money
        const double SecondsSending = 1.5;

        enum Area
        {
            Previous,
            Bid,
            Next
        }

        struct Page
        {
            public int Id, Index; // of the auction it shows
        }

        const double SideShare = 0.22; // of the screen's width, for Previous and for Next

        static readonly Dictionary<IMyCubeBlock, Page> pages = new Dictionary<IMyCubeBlock, Page>();
        // The bid that waits for a second click.
        static IMyCubeBlock askedOn;
        static int askedLot;
        static long askedBid;
        static DateTime askedAt, sentAt;

        public AuctionApp(IMyTextSurface surface, IMyCubeBlock block, Vector2 size) : base(surface, block, size)
        {
        }

        protected override void ForgetBlock()
        {
            pages.Remove(Block);
        }

        // Another world starts without any of this.
        public static new void Forget()
        {
            pages.Clear();
            askedOn = null;
            ScreenApp.Forget();
        }

        // ---------------------------------------------------------------- clicking

        protected override int AreaAt(double across)
        {
            AuctionBoard board = AuctionBoard.Current;
            if (board != null && board.Lots.Count > 1)
            {
                if (across > 1 - SideShare)
                    return (int)Area.Next;
                if (across < SideShare && !IsSlim)
                    return (int)Area.Previous;
            }
            return (int)Area.Bid;
        }

        protected override string Click(int area)
        {
            AuctionBoard board = AuctionBoard.Current;
            if (board == null || board.Lots.Count == 0)
                return null;

            RedrawAll();
            AuctionBoard.Lot lot = LotOn(Block, board);
            if (area != (int)Area.Bid)
            {
                int index = board.Lots.IndexOf(lot) + (area == (int)Area.Next ? 1 : board.Lots.Count - 1);
                index %= board.Lots.Count;
                pages[Block] = new Page { Id = board.Lots[index].Id, Index = index };
                askedOn = null;
                return null;
            }
            if (!CanBid(board, lot))
                return null;

            double waited = (DateTime.UtcNow - askedAt).TotalSeconds;
            if (askedOn != Block || askedLot != lot.Id || askedBid != lot.NextBid || waited > SecondsToConfirm)
            {
                askedOn = Block;
                askedLot = lot.Id;
                askedBid = lot.NextBid;
                askedAt = DateTime.UtcNow;
                return null;
            }
            if (waited < DoubleClick)
                return null;

            askedOn = null;
            sentAt = DateTime.UtcNow;
            return "bid " + askedLot.ToString(CultureInfo.InvariantCulture) + " " + askedBid.ToString(CultureInfo.InvariantCulture);
        }

        // When the auction it showed is over, the screen moves on to the one that took its place.
        static AuctionBoard.Lot LotOn(IMyCubeBlock screen, AuctionBoard board)
        {
            Page page;
            pages.TryGetValue(screen, out page);
            AuctionBoard.Lot lot = board.Find(page.Id);
            if (lot == null)
                lot = board.Lots[Math.Min(page.Index, board.Lots.Count - 1)];
            pages[screen] = new Page { Id = lot.Id, Index = board.Lots.IndexOf(lot) };
            return lot;
        }

        static bool CanBid(AuctionBoard board, AuctionBoard.Lot lot)
        {
            return !IsMe(lot.Leader) && HasRoom(board) && CanPay(lot);
        }

        static bool HasRoom(AuctionBoard board)
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && board.ShipsOf(player.IdentityId) < board.ShipsPerPlayer;
        }

        static bool CanPay(AuctionBoard.Lot lot)
        {
            long balance;
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.TryGetBalanceInfo(out balance) && balance >= lot.NextBid;
        }

        bool IsAsking(AuctionBoard board, AuctionBoard.Lot lot)
        {
            return askedOn == Block && askedLot == lot.Id && askedBid == lot.NextBid && CanBid(board, lot)
                && (DateTime.UtcNow - askedAt).TotalSeconds <= SecondsToConfirm;
        }

        // ---------------------------------------------------------------- drawing

        protected override void Draw()
        {
            AuctionBoard board = AuctionBoard.Current;
            AuctionBoard.Lot lot = board == null || board.Lots.Count == 0 ? null : LotOn(Block, board);
            if (IsSlim)
            {
                DrawSlim(board, lot);
                return;
            }
            DrawHeader(Name, lot == null ? "wreck auctions" : "Auction " + (board.Lots.IndexOf(lot) + 1) + " of " + board.Lots.Count);
            if (board == null)
                Write("Loading...", Margin, 200, 1.6f, Dim);
            else if (lot != null)
                DrawAuction(board, lot);
            else
                DrawWaiting(board);
        }

        void DrawAuction(AuctionBoard board, AuctionBoard.Lot lot)
        {
            bool winning = IsMe(lot.Leader);
            bool ending = lot.SecondsLeft <= 60;

            Write(lot.Title, Margin, 88, 1.6f, Bright);
            Write(lot.Details, Margin, 134, 0.85f, Dim);
            if (lot.Kind != "")
                Write(lot.Kind.Substring(0, 1).ToUpperInvariant() + lot.Kind.Substring(1), Margin, 158, 0.85f, Dim);

            Write(lot.HighBid == 0 ? "Starting price" : "Highest bid", Margin, 187, 0.85f, Dim);
            if (lot.Extra != AuctionWrecks.Extra.None)
            {
                Box(Width - Margin - 200, 184, 200, 30, Good);
                Write(LabelOf(lot.Extra), Width - Margin - 100, 187, 0.8f, Back, TextAlignment.CENTER, 190);
            }
            Write(AuctionHouse.Money(lot.HighBid == 0 ? lot.NextBid : lot.HighBid), Margin, 212, 2.2f, Hazard);
            if (lot.HighBid == 0)
                Write("No bids yet. Be the first!", Margin, 278, 1f, Bright);
            else
            {
                Write(winning ? "You have the highest bid" : "by " + lot.LeaderName, Margin, 278, 1f, winning ? Good : Bright);
                Write("Next bid: " + AuctionHouse.Money(lot.NextBid), Margin, 308, 1f, Dim);
            }

            float left = lot.Duration <= 0 ? 0 : Math.Min(1, (float)lot.SecondsLeft / lot.Duration);
            Box(Margin, 346, Width - 2 * Margin, 12, Panel);
            Box(Margin, 346, (Width - 2 * Margin) * left, 12, ending ? Urgent : Hazard);
            Write(ending ? "Going, going... " + Clock(lot.SecondsLeft) : Clock(lot.SecondsLeft) + " left", Margin, 362, 1.2f, ending ? Urgent : Bright);
            if (lot.StationName != "")
                Write("Pick up at " + lot.StationName + ", " + DistanceTo(lot), Margin, 402, 0.85f, Dim);
            if (HasWon(board))
                Write(PickUp, Margin, 428, 0.85f, Good);
            else if (lot.Extra != AuctionWrecks.Extra.None)
                Write(NoteOn(lot.Extra), Margin, 428, 0.85f, Good);

            bool sides = board.Lots.Count > 1;
            float side = sides ? Width * (float)SideShare : 0;
            string text, below = "";
            Color back = Panel, front = Bright;
            if (winning)
            {
                text = "You are winning";
                front = Good;
            }
            else if ((DateTime.UtcNow - sentAt).TotalSeconds < SecondsSending)
                text = "Sending your bid...";
            else if (!HasRoom(board))
            {
                text = "You already have " + board.ShipsPerPlayer;
                front = Urgent;
            }
            else if (!CanPay(lot))
            {
                text = "You need " + AuctionHouse.Money(lot.NextBid);
                front = Urgent;
            }
            else if (IsAsking(board, lot))
            {
                text = "Bid " + AuctionHouse.Money(lot.NextBid) + "?";
                below = ClickName + " again";
                back = Hazard;
                front = Back;
            }
            else
            {
                text = ClickName + " to bid";
                back = IsAimed((int)Area.Bid) ? Lit : Panel;
            }
            Button(side, Width - 2 * side, text, back, front, below);
            if (sides)
            {
                Button(0, side - 6, "<", IsAimed((int)Area.Previous) ? Hazard : Panel, IsAimed((int)Area.Previous) ? Back : Bright);
                Button(Width - side + 6, side - 6, ">", IsAimed((int)Area.Next) ? Hazard : Panel, IsAimed((int)Area.Next) ? Back : Bright);
            }
        }

        static string LabelOf(AuctionWrecks.Extra extra)
        {
            return extra == AuctionWrecks.Extra.Bargain ? "BARGAIN" : extra == AuctionWrecks.Extra.WellKept ? "WELL KEPT" : "SEALED CARGO";
        }

        static string NoteOn(AuctionWrecks.Extra extra)
        {
            return extra == AuctionWrecks.Extra.Bargain ? "Starts at about half the usual price"
                : extra == AuctionWrecks.Extra.WellKept ? "Hardly damaged"
                : "The hold can be empty or worth a fortune";
        }

        void DrawWaiting(AuctionBoard board)
        {
            if (board.Enabled)
            {
                Write("Next auction in", Margin, 120, 1.2f, Dim);
                Write(Clock(board.SecondsToNext), Margin, 154, 3f, Hazard);
            }
            else
                Write("Auctions are switched off", Margin, 150, 1.4f, Dim);

            if (board.LastSale != "")
            {
                Write("Last auction", Margin, 290, 0.85f, Dim);
                Write(board.LastSale, Margin, 314, 1.1f, Bright);
            }
            if (HasWon(board))
                Button(0, Width, PickUp, Good, Back);
        }

        void DrawSlim(AuctionBoard board, AuctionBoard.Lot lot)
        {
            bool sides = board != null && board.Lots.Count > 1;
            float left = Width < 300 ? 0 : 124; // very short ones have no room for the name
            float side = sides ? Width * (float)SideShare * 0.6f : 0;
            if (left > 0)
            {
                Box(0, 0, left, Height, Hazard);
                Write(Name, 62, sides ? 6 : 16, 1.1f, Back, TextAlignment.CENTER, 108);
                if (sides)
                    Write(board.Lots.IndexOf(lot) + 1 + " of " + board.Lots.Count, 62, 38, 0.7f, Back, TextAlignment.CENTER, 108);
            }
            if (sides)
            {
                Box(Width - side, 0, side, Height, IsAimed((int)Area.Next) ? Hazard : Panel);
                Write(">", Width - side / 2, 16, 1.1f, IsAimed((int)Area.Next) ? Back : Bright, TextAlignment.CENTER, side);
            }

            string first = "Loading...", second = "";
            if (lot != null)
            {
                first = (lot.Extra == AuctionWrecks.Extra.None ? "" : LabelOf(lot.Extra) + ": ") + lot.Title;
                second = AuctionHouse.Money(lot.HighBid == 0 ? lot.NextBid : lot.HighBid) + ", " + Clock(lot.SecondsLeft) + " left";
                if (IsMe(lot.Leader))
                    second = "You are winning, " + Clock(lot.SecondsLeft) + " left";
                else if (IsAsking(board, lot))
                {
                    first = "Bid " + AuctionHouse.Money(lot.NextBid) + "?";
                    second = ClickName + " again";
                }
            }
            else if (board != null)
            {
                first = board.Enabled ? "Next auction in " + Clock(board.SecondsToNext) : "Auctions are switched off";
                second = HasWon(board) ? PickUp : board.LastSale;
            }
            float room = Width - left - side - 20;
            Write(first, left + 12, 3, 0.95f, Bright, TextAlignment.LEFT, room);
            Write(second, left + 12, 32, 0.95f, Hazard, TextAlignment.LEFT, room);
        }

        // ---------------------------------------------------------------- texts

        static bool IsMe(long identity)
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.IdentityId == identity;
        }

        static bool HasWon(AuctionBoard board)
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && board.Winners.Contains(player.IdentityId);
        }

        string DistanceTo(AuctionBoard.Lot lot)
        {
            double km = Vector3D.Distance(Block.GetPosition(), new Vector3D(lot.X, lot.Y, lot.Z)) / 1000;
            return km.ToString(km < 100 ? "0.0" : "#,0", CultureInfo.InvariantCulture) + " km";
        }

        static string Clock(int seconds)
        {
            string rest = (seconds % 60).ToString("00");
            return seconds < 3600
                ? seconds / 60 + ":" + rest
                : seconds / 3600 + ":" + (seconds / 60 % 60).ToString("00") + ":" + rest;
        }
    }
}
