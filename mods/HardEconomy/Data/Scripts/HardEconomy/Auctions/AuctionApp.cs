using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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
    // "Vrakro", the LCD app where players see the auction and bid. They pick it in a screen's Apps list.
    // It runs on each player's own computer, once per screen, and draws AuctionBoard.Current.
    // The game gives LCD apps no clicks, so AuctionSession calls ReadClick. The first click on a screen
    // asks for confirmation on the screen, the second one bids.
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
        static readonly Color Hazard = new Color(255, 196, 0);
        static readonly Color Bright = new Color(240, 240, 240);
        static readonly Color Dim = new Color(160, 168, 180);
        static readonly Color Good = new Color(90, 220, 120);
        static readonly Color Urgent = new Color(255, 90, 60);

        static readonly List<AuctionApp> open = new List<AuctionApp>();
        // The bid that waits for a second click, on every screen of this block.
        static IMyCubeBlock askedOn;
        static long askedBid;
        static DateTime askedAt, sentAt;

        static readonly List<IHitInfo> hits = new List<IHitInfo>();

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

        // Returns the command for the server when the player confirms a bid, otherwise null.
        public static string ReadClick()
        {
            VRage.ModAPI.IMyInput input = MyAPIGateway.Input; // VRage.Input has one too
            if (open.Count == 0 || input == null)
                return null;
            // Left click and F already open the panel's own settings, so the app uses the middle button.
            // On a gamepad it is RB, unless it is part of a combination with LB.
            bool clicked = input.IsNewMiddleMousePressed()
                || (input.IsJoystickButtonNewPressed(MyJoystickButtonsEnum.J06) && !input.IsJoystickButtonPressed(MyJoystickButtonsEnum.J05));
            if (!clicked)
                return null;

            IMyCubeBlock block = FindAimedBlock();
            AuctionBoard board = AuctionBoard.Current;
            if (block == null || board == null || !CanBid(board))
                return null;

            string command = null;
            double waited = (DateTime.UtcNow - askedAt).TotalSeconds;
            if (askedOn != block || askedBid != board.NextBid || waited > SecondsToConfirm)
            {
                askedOn = block;
                askedBid = board.NextBid;
                askedAt = DateTime.UtcNow;
            }
            else if (waited >= DoubleClick)
            {
                askedOn = null;
                sentAt = DateTime.UtcNow;
                command = "bid " + askedBid.ToString(CultureInfo.InvariantCulture);
            }

            foreach (AuctionApp app in open)
                app.runs = 0; // show it right away
            return command;
        }

        static bool CanBid(AuctionBoard board)
        {
            return board.Live && !HasWon(board) && !IsMe(board.Leader) && CanPay(board);
        }

        static bool CanPay(AuctionBoard board)
        {
            long balance;
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.TryGetBalanceInfo(out balance) && balance >= board.NextBid;
        }

        bool IsAsking(AuctionBoard board)
        {
            return askedOn == block && askedBid == board.NextBid && CanBid(board)
                && (DateTime.UtcNow - askedAt).TotalSeconds <= SecondsToConfirm;
        }

        static string ClickName
        {
            get { return MyAPIGateway.Input != null && MyAPIGateway.Input.IsJoystickLastUsed ? "Press RB" : "Middle-click"; }
        }

        // The block with this app that the player looks at from close by, on foot.
        static IMyCubeBlock FindAimedBlock()
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            if (player == null || player.Character == null || !(MyAPIGateway.Session.ControlledObject is IMyCharacter)
                || MyAPIGateway.Gui.IsCursorVisible || MyAPIGateway.Gui.ChatEntryVisible || MyAPIGateway.CubeBuilder.IsActivated)
                return null;

            MatrixD camera = MyAPIGateway.Session.Camera.WorldMatrix;
            hits.Clear();
            MyAPIGateway.Physics.CastRay(camera.Translation, camera.Translation + camera.Forward * RayLength, hits);

            IHitInfo nearest = null;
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

        void Draw(AuctionBoard board)
        {
            Vector2 size = Surface.SurfaceSize;
            corner = (Surface.TextureSize - size) * 0.5f;
            bool slim = size.Y < size.X * 0.4f; // corner LCDs
            unit = slim ? size.Y / SlimUnits : Math.Min(size.X, size.Y) / ScreenUnits;
            width = size.X / unit;
            height = size.Y / unit;

            frame = Surface.DrawFrame();
            Box(0, 0, width, height, Back);
            if (slim)
                DrawSlim(board);
            else
            {
                DrawHeader();
                if (board == null)
                    Write("Loading...", Margin, 200, 1.6f, Dim);
                else if (board.Live)
                    DrawAuction(board);
                else
                    DrawWaiting(board);
            }
            frame.Dispose();
        }

        void DrawHeader()
        {
            Box(0, 0, width, 66, Hazard);
            Write(Name, Margin, 4, 2f, Back);
            Write("wreck auctions", width - Margin, 24, 0.9f, Back, TextAlignment.RIGHT);
            for (float x = 0; x < width; x += 48)
                Box(x, 66, Math.Min(24, width - x), 10, Hazard);
        }

        void DrawAuction(AuctionBoard board)
        {
            bool winning = IsMe(board.Leader);
            bool ending = board.SecondsLeft <= 60;

            Write(board.Title, Margin, 88, 1.6f, Bright);
            Write(board.Details, Margin, 134, 0.85f, Dim);
            if (board.Kind != "")
                Write(board.Kind.Substring(0, 1).ToUpperInvariant() + board.Kind.Substring(1), Margin, 158, 0.85f, Dim);

            Write(board.HighBid == 0 ? "Starting price" : "Highest bid", Margin, 187, 0.85f, Dim);
            Write(AuctionHouse.Money(board.HighBid == 0 ? board.NextBid : board.HighBid), Margin, 212, 2.2f, Hazard);
            if (board.HighBid == 0)
                Write("No bids yet. Be the first!", Margin, 278, 1f, Bright);
            else
            {
                Write(winning ? "You have the highest bid" : "by " + board.LeaderName, Margin, 278, 1f, winning ? Good : Bright);
                Write("Next bid: " + AuctionHouse.Money(board.NextBid), Margin, 308, 1f, Dim);
            }

            float left = board.Duration <= 0 ? 0 : Math.Min(1, (float)board.SecondsLeft / board.Duration);
            Box(Margin, 350, width - 2 * Margin, 12, Panel);
            Box(Margin, 350, (width - 2 * Margin) * left, 12, ending ? Urgent : Hazard);
            Write(ending ? "Going, going... " + Clock(board.SecondsLeft) : Clock(board.SecondsLeft) + " left", Margin, 368, 1.2f, ending ? Urgent : Bright);
            if (board.StationName != "")
                Write("Pick up at " + board.StationName + ", " + DistanceTo(board), Margin, 412, 0.85f, Dim);

            if (HasWon(board))
                Footer(PickUp, Good, Back);
            else if (winning)
                Footer("You are winning", Panel, Good);
            else if ((DateTime.UtcNow - sentAt).TotalSeconds < SecondsSending)
                Footer("Sending your bid...", Panel, Bright);
            else if (!CanPay(board))
                Footer("You need " + AuctionHouse.Money(board.NextBid) + " to bid", Panel, Urgent);
            else if (IsAsking(board))
                Footer("Bid " + AuctionHouse.Money(board.NextBid) + "? " + ClickName + " again", Hazard, Back);
            else
                Footer(ClickName + " to bid", Panel, Bright);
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
                Footer(PickUp, Good, Back);
        }

        void Footer(string text, Color back, Color front)
        {
            Box(0, height - 54, width, 54, back);
            Write(text, width / 2, height - 42, 1f, front, TextAlignment.CENTER);
        }

        void DrawSlim(AuctionBoard board)
        {
            Box(0, 0, 124, height, Hazard);
            Write(Name, 62, 16, 1.1f, Back, TextAlignment.CENTER, 108);

            string first = "Loading...", second = "";
            if (board != null && board.Live)
            {
                first = board.Title;
                second = AuctionHouse.Money(board.HighBid == 0 ? board.NextBid : board.HighBid) + ", " + Clock(board.SecondsLeft) + " left";
                if (HasWon(board))
                    second = PickUp;
                else if (IsMe(board.Leader))
                    second = "You are winning, " + Clock(board.SecondsLeft) + " left";
                else if (IsAsking(board))
                {
                    first = "Bid " + AuctionHouse.Money(board.NextBid) + "?";
                    second = ClickName + " again";
                }
            }
            else if (board != null)
            {
                first = board.Enabled ? "Next auction in " + Clock(board.SecondsToNext) : "Auctions are switched off";
                second = board.LastSale;
            }
            Write(first, 136, 3, 0.95f, Bright, TextAlignment.LEFT, width - 144);
            Write(second, 136, 32, 0.95f, Hazard, TextAlignment.LEFT, width - 144);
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

        string DistanceTo(AuctionBoard board)
        {
            double km = Vector3D.Distance(block.GetPosition(), new Vector3D(board.X, board.Y, board.Z)) / 1000;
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
