using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox.Game;
using Sandbox.Game.GameSystems.TextSurfaceScripts;
using Sandbox.ModAPI;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI;
using VRage.Input;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace HardEconomy
{
    // "Vrakro", the LCD app where players see the auctions and bid. They pick it in a screen's Apps list.
    // It runs on each player's own computer, once per screen, and draws AuctionBoard.Current. So what one
    // player clicks through does not change the screen for others.
    // The game gives LCD apps no clicks, so AuctionSession calls ReadInput. Left of the middle is the previous
    // auction, right of it the next. In the middle, the first click asks for confirmation and the second one bids.
    [MyTextSurfaceScript("HardEconomyVrakro", "Vrakro wreck auctions")]
    public class AuctionApp : MyTSSCommon
    {
        const string Font = "White";
        const string Name = "VRAKRO";
        const string PickUp = "You won! Fly to the station to get it";
        const float ScreenUnits = 512; // layouts are drawn in units, so they fit every screen size
        const float SlimUnits = 64;
        const float Margin = 20;
        const int RunsPerDraw = 6; // about once a second
        const double Reach = 5;    // metres between the player and the screen
        const double RayLength = 20; // longer than Reach, because the third person camera is behind the player

        const double SecondsToConfirm = 6;
        const double DoubleClick = 0.3; // seconds; one hasty double click should not spend money
        const double SecondsSending = 1.5;

        static readonly Color Back = new Color(16, 18, 22);
        static readonly Color Panel = new Color(38, 42, 50);
        static readonly Color Lit = new Color(74, 80, 94);
        static readonly Color Hazard = new Color(255, 196, 0);
        static readonly Color Bright = new Color(240, 240, 240);
        static readonly Color Dim = new Color(160, 168, 180);
        static readonly Color Good = new Color(90, 220, 120);
        static readonly Color Urgent = new Color(255, 90, 60);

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
        const int CallsPerAim = 6;     // about 10 times a second

        static readonly List<AuctionApp> open = new List<AuctionApp>();
        static readonly Dictionary<IMyCubeBlock, Page> pages = new Dictionary<IMyCubeBlock, Page>();
        static readonly List<IHitInfo> hits = new List<IHitInfo>();

        // Where the player looks.
        static IMyCubeBlock aimedAt;
        static Area aimedArea;
        static int calls;

        // The game is asked to ignore the left button while the player looks at the app, see ReadInput.
        static bool leftTaken, leftMayBeStuck;

        // The bid that waits for a second click.
        static IMyCubeBlock askedOn;
        static int askedLot;
        static long askedBid;
        static DateTime askedAt, sentAt;

        readonly IMyTerminalBlock block;
        readonly StringBuilder measured = new StringBuilder();
        MySpriteDrawFrame frame;
        Vector2 corner;
        float unit, width, height;
        int runs;
        bool failed;

        public AuctionApp(IMyTextSurface surface, IMyCubeBlock block, Vector2 size) : base(surface, block, size)
        {
            this.block = (IMyTerminalBlock)block;
            this.block.OnMarkForClose += OnBlockRemoved; // the game does not call Dispose then
            open.Add(this);
        }

        public override ScriptUpdate NeedsUpdate
        {
            get { return ScriptUpdate.Update10; }
        }

        public override void Dispose()
        {
            open.Remove(this);
            if (!open.Exists(app => app.block == block))
                pages.Remove(block);
            block.OnMarkForClose -= OnBlockRemoved;
            base.Dispose();
        }

        void OnBlockRemoved(IMyEntity entity)
        {
            Dispose();
        }

        public override void Run()
        {
            if (Surface == null || runs++ % RunsPerDraw != 0)
                return;
            try
            {
                base.Run();
                Draw(AuctionBoard.Current);
            }
            catch (Exception e)
            {
                if (!failed) // once is enough in the log
                    MyLog.Default.WriteLineAndConsole("[HardEconomy auctions] LCD app: " + e);
                failed = true;
            }
        }

        // ---------------------------------------------------------------- clicking

        // Call this every time the game reads the mouse. Returns a command for the server, or null.
        public static string ReadInput()
        {
            VRage.ModAPI.IMyInput input = MyAPIGateway.Input; // VRage.Input has one too
            if (input == null || (open.Count == 0 && !leftTaken && !leftMayBeStuck))
                return null;

            // Left click normally opens the panel's own window. The game can be told to ignore it, but only by the
            // server, so that is done as soon as the player looks at the app. F still opens the panel.
            VRage.ModAPI.IMyControl left = input.GetGameControl(MyControlsSpace.PRIMARY_TOOL_ACTION);
            bool leftPressed = left != null && left.IsNewPressed();
            bool gameIgnoresIt = leftPressed && !input.IsNewGameControlPressed(MyControlsSpace.PRIMARY_TOOL_ACTION);

            // A gamepad has its own button for this: RB, unless it is part of a combination with LB.
            bool clicked = (leftPressed && gameIgnoresIt && leftTaken) || input.IsNewMiddleMousePressed()
                || (input.IsJoystickButtonNewPressed(MyJoystickButtonsEnum.J06) && !input.IsJoystickButtonPressed(MyJoystickButtonsEnum.J05));
            if (!clicked && calls++ % CallsPerAim != 0 && !leftPressed)
                return null;

            Aim();
            if (clicked && aimedAt != null)
            {
                string command = Click();
                if (command != null)
                    return command;
            }

            bool take = aimedAt != null && !HoldsTool();
            if (take != leftTaken)
            {
                leftTaken = take;
                leftMayBeStuck = !take;
                return take ? "aim on" : "aim off";
            }
            if (leftPressed && take && !gameIgnoresIt)
                return "aim on"; // it did not arrive
            if (leftPressed && leftMayBeStuck)
            {
                // The game forgets to give the button back when the player just died.
                if (gameIgnoresIt)
                    return "aim off";
                leftMayBeStuck = false;
            }
            return null;
        }

        // Runs on the server, which passes it on to the player's game.
        public static void TakeLeftClick(long player, bool take)
        {
            MyVisualScriptLogicProvider.SetPlayerInputBlacklistState(MyControlsSpace.PRIMARY_TOOL_ACTION.String, player, !take);
        }

        // Another world starts without any of this.
        public static void Forget()
        {
            pages.Clear();
            aimedAt = askedOn = null;
            leftTaken = leftMayBeStuck = false;
        }

        static string Click()
        {
            AuctionBoard board = AuctionBoard.Current;
            if (board == null || board.Lots.Count == 0)
                return null;

            RedrawAll();
            AuctionBoard.Lot lot = LotOn(aimedAt, board);
            if (aimedArea != Area.Bid)
            {
                int index = board.Lots.IndexOf(lot) + (aimedArea == Area.Next ? 1 : board.Lots.Count - 1);
                index %= board.Lots.Count;
                pages[aimedAt] = new Page { Id = board.Lots[index].Id, Index = index };
                askedOn = null;
                return null;
            }
            if (!CanBid(board, lot))
                return null;

            double waited = (DateTime.UtcNow - askedAt).TotalSeconds;
            if (askedOn != aimedAt || askedLot != lot.Id || askedBid != lot.NextBid || waited > SecondsToConfirm)
            {
                askedOn = aimedAt;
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

        static void RedrawAll()
        {
            foreach (AuctionApp app in open)
                app.runs = 0;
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
            return askedOn == block && askedLot == lot.Id && askedBid == lot.NextBid && CanBid(board, lot)
                && (DateTime.UtcNow - askedAt).TotalSeconds <= SecondsToConfirm;
        }

        static string ClickName
        {
            get
            {
                if (MyAPIGateway.Input != null && MyAPIGateway.Input.IsJoystickLastUsed)
                    return "Press RB";
                return HoldsTool() ? "Middle-click" : "Click";
            }
        }

        static bool HoldsTool()
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.Character != null && player.Character.EquippedTool != null;
        }

        // ---------------------------------------------------------------- aiming

        static void Aim()
        {
            IHitInfo hit;
            IMyCubeBlock block = FindAimedBlock(out hit);
            Area area = Area.Bid;
            AuctionBoard board = AuctionBoard.Current;
            if (block != null && board != null && board.Lots.Count > 1)
            {
                double across = PositionAcross(block, hit.Position, hit.Normal);
                bool slim = !open.Exists(app => app.block == block && !app.IsSlim);
                if (across > 1 - SideShare)
                    area = Area.Next;
                else if (across < SideShare && !slim)
                    area = Area.Previous;
            }
            if (block == aimedAt && area == aimedArea)
                return;
            aimedAt = block;
            aimedArea = area;
            RedrawAll(); // the area lights up
        }

        // 0 is the left edge of the block as the player sees it, 1 the right edge.
        // Every kind of screen has its own shape and place on the block, so only this direction is used.
        static double PositionAcross(IMyCubeBlock block, Vector3D point, Vector3D normal)
        {
            MatrixD matrix = block.WorldMatrix;
            Vector3D right = MyAPIGateway.Session.Camera.WorldMatrix.Right;
            Vector3D offset = point - matrix.Translation;
            Vector3 low = block.LocalAABB.Min, high = block.LocalAABB.Max;

            Vector3D[] axes = { matrix.Right, matrix.Up, matrix.Backward };
            double[] lows = { low.X, low.Y, low.Z }, highs = { high.X, high.Y, high.Z };
            int front = 0;
            for (int i = 1; i < 3; i++)
            {
                if (Math.Abs(Vector3D.Dot(axes[i], normal)) > Math.Abs(Vector3D.Dot(axes[front], normal)))
                    front = i;
            }
            int a = (front + 1) % 3, b = (front + 2) % 3;
            int across = Math.Abs(Vector3D.Dot(axes[a], right)) >= Math.Abs(Vector3D.Dot(axes[b], right)) ? a : b;

            double share = (Vector3D.Dot(offset, axes[across]) - lows[across]) / Math.Max(0.01, highs[across] - lows[across]);
            return Vector3D.Dot(axes[across], right) >= 0 ? share : 1 - share;
        }

        // The block with this app that the player looks at from close by, on foot.
        static IMyCubeBlock FindAimedBlock(out IHitInfo nearest)
        {
            nearest = null;
            IMyPlayer player = MyAPIGateway.Session.Player;
            if (open.Count == 0 || player == null || player.Character == null || !(MyAPIGateway.Session.ControlledObject is IMyCharacter)
                || MyAPIGateway.Gui.IsCursorVisible || MyAPIGateway.Gui.ChatEntryVisible || MyAPIGateway.CubeBuilder.IsActivated)
                return null;
            if (!open.Exists(app => Vector3D.Distance(app.block.GetPosition(), player.GetPosition()) < RayLength))
                return null; // no need to search

            MatrixD camera = MyAPIGateway.Session.Camera.WorldMatrix;
            hits.Clear();
            MyAPIGateway.Physics.CastRay(camera.Translation, camera.Translation + camera.Forward * RayLength, hits);

            foreach (IHitInfo hit in hits)
            {
                if (hit.HitEntity != player.Character && (nearest == null || hit.Fraction < nearest.Fraction))
                    nearest = hit;
            }
            hits.Clear();

            var grid = nearest == null ? null : nearest.HitEntity as IMyCubeGrid;
            if (grid == null || Vector3D.Distance(nearest.Position, player.GetPosition()) > Reach)
                return null;

            // A little past the surface, so the point is inside the block.
            IMySlimBlock found = grid.GetCubeBlock(grid.WorldToGridInteger(nearest.Position + camera.Forward * 0.02));
            if (found == null || found.FatBlock == null)
                return null;
            foreach (AuctionApp app in open)
            {
                if (app.block == found.FatBlock)
                    return app.block;
            }
            return null;
        }

        // ---------------------------------------------------------------- drawing

        bool IsSlim // corner LCDs
        {
            get { return Surface != null && Surface.SurfaceSize.Y < Surface.SurfaceSize.X * 0.4f; }
        }

        void Draw(AuctionBoard board)
        {
            Vector2 size = Surface.SurfaceSize;
            corner = (Surface.TextureSize - size) * 0.5f;
            bool slim = IsSlim;
            unit = slim ? size.Y / SlimUnits : Math.Min(size.X, size.Y) / ScreenUnits;
            width = size.X / unit;
            height = size.Y / unit;

            AuctionBoard.Lot lot = board == null || board.Lots.Count == 0 ? null : LotOn(block, board);
            frame = Surface.DrawFrame();
            Box(0, 0, width, height, Back);
            if (slim)
                DrawSlim(board, lot);
            else
            {
                DrawHeader(lot == null ? "wreck auctions" : "Auction " + (board.Lots.IndexOf(lot) + 1) + " of " + board.Lots.Count);
                if (board == null)
                    Write("Loading...", Margin, 200, 1.6f, Dim);
                else if (lot != null)
                    DrawAuction(board, lot);
                else
                    DrawWaiting(board);
            }
            frame.Dispose();
        }

        void DrawHeader(string text)
        {
            Box(0, 0, width, 66, Hazard);
            Write(Name, Margin, 4, 2f, Back);
            Write(text, width - Margin, 22, 1f, Back, TextAlignment.RIGHT);
            for (float x = 0; x < width; x += 48)
                Box(x, 66, Math.Min(24, width - x), 10, Hazard);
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
                Box(width - Margin - 200, 184, 200, 30, Good);
                Write(LabelOf(lot.Extra), width - Margin - 100, 187, 0.8f, Back, TextAlignment.CENTER, 190);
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
            Box(Margin, 346, width - 2 * Margin, 12, Panel);
            Box(Margin, 346, (width - 2 * Margin) * left, 12, ending ? Urgent : Hazard);
            Write(ending ? "Going, going... " + Clock(lot.SecondsLeft) : Clock(lot.SecondsLeft) + " left", Margin, 362, 1.2f, ending ? Urgent : Bright);
            if (lot.StationName != "")
                Write("Pick up at " + lot.StationName + ", " + DistanceTo(lot), Margin, 402, 0.85f, Dim);
            if (HasWon(board))
                Write(PickUp, Margin, 428, 0.85f, Good);
            else if (lot.Extra != AuctionWrecks.Extra.None)
                Write(NoteOn(lot.Extra), Margin, 428, 0.85f, Good);

            bool sides = board.Lots.Count > 1;
            float side = sides ? width * (float)SideShare : 0;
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
                back = IsAimed(Area.Bid) ? Lit : Panel;
            }
            Button(side, width - 2 * side, text, back, front, below);
            if (sides)
            {
                Button(0, side - 6, "<", IsAimed(Area.Previous) ? Hazard : Panel, IsAimed(Area.Previous) ? Back : Bright);
                Button(width - side + 6, side - 6, ">", IsAimed(Area.Next) ? Hazard : Panel, IsAimed(Area.Next) ? Back : Bright);
            }
        }

        bool IsAimed(Area area)
        {
            return aimedAt == block && aimedArea == area;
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
                Button(0, width, PickUp, Good, Back);
        }

        void Button(float x, float buttonWidth, string text, Color back, Color front, string below = "")
        {
            Box(x, height - 54, buttonWidth, 54, back);
            if (below != "")
                Write(below, x + buttonWidth / 2, height - 26, 0.8f, front, TextAlignment.CENTER, buttonWidth - 16);
            Write(text, x + buttonWidth / 2, height - (below == "" ? 42 : 53), 1f, front, TextAlignment.CENTER, buttonWidth - 16);
        }

        void DrawSlim(AuctionBoard board, AuctionBoard.Lot lot)
        {
            bool sides = board != null && board.Lots.Count > 1;
            float left = width < 300 ? 0 : 124; // very short ones have no room for the name
            float side = sides ? width * (float)SideShare * 0.6f : 0;
            if (left > 0)
            {
                Box(0, 0, left, height, Hazard);
                Write(Name, 62, sides ? 6 : 16, 1.1f, Back, TextAlignment.CENTER, 108);
                if (sides)
                    Write(board.Lots.IndexOf(lot) + 1 + " of " + board.Lots.Count, 62, 38, 0.7f, Back, TextAlignment.CENTER, 108);
            }
            if (sides)
            {
                Box(width - side, 0, side, height, IsAimed(Area.Next) ? Hazard : Panel);
                Write(">", width - side / 2, 16, 1.1f, IsAimed(Area.Next) ? Back : Bright, TextAlignment.CENTER, side);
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
            float room = width - left - side - 20;
            Write(first, left + 12, 3, 0.95f, Bright, TextAlignment.LEFT, room);
            Write(second, left + 12, 32, 0.95f, Hazard, TextAlignment.LEFT, room);
        }

        // x and y are the top left corner, in units.
        void Box(float x, float y, float boxWidth, float boxHeight, Color color)
        {
            var size = new Vector2(boxWidth, boxHeight) * unit;
            frame.Add(new MySprite(SpriteType.TEXTURE, "SquareSimple", corner + new Vector2(x, y) * unit + size * 0.5f, size, color));
        }

        void Write(string text, float x, float y, float scale, Color color, TextAlignment alignment = TextAlignment.LEFT, float room = 0)
        {
            if (room <= 0)
                room = width - 2 * Margin;
            scale *= unit;

            // Long names get smaller letters instead of running off the screen.
            measured.Clear().Append(text);
            float length = Surface.MeasureStringInPixels(measured, Font, scale).X;
            if (length > room * unit)
                scale *= room * unit / length;

            MySprite sprite = MySprite.CreateText(text, Font, color, scale, alignment);
            sprite.Position = corner + new Vector2(x, y) * unit;
            frame.Add(sprite);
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
            double km = Vector3D.Distance(block.GetPosition(), new Vector3D(lot.X, lot.Y, lot.Z)) / 1000;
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
