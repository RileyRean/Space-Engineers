using System;
using System.Collections.Generic;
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
    // What the mod's LCD apps have in common: buttons that can be clicked, and drawing.
    // Apps run on each player's own computer, once per screen. So what one player clicks through does not
    // change the screen for others.
    // The game gives LCD apps no clicks, so AuctionSession calls ReadInput, for all of them.
    public abstract class ScreenApp : MyTSSCommon
    {
        const string Font = "White";
        const float ScreenUnits = 512; // layouts are drawn in units, so they fit every screen size
        const float SlimUnits = 64;
        const float LetterHeight = 22; // from the top of a line to the bottom of its letters, at scale 1
        protected const float Margin = 20;
        const int RunsPerDraw = 6; // about once a second
        const int CallsPerAim = 6; // about 10 times a second
        const double Reach = 5;    // metres between the player and the screen
        const double RayLength = 20; // longer than Reach, because the third person camera is behind the player

        protected static readonly Color Back = new Color(16, 18, 22);
        protected static readonly Color Panel = new Color(38, 42, 50);
        protected static readonly Color Lit = new Color(74, 80, 94);
        protected static readonly Color Hazard = new Color(255, 196, 0);
        protected static readonly Color Bright = new Color(240, 240, 240);
        protected static readonly Color Dim = new Color(160, 168, 180);
        protected static readonly Color Good = new Color(90, 220, 120);
        protected static readonly Color Urgent = new Color(255, 90, 60);

        static readonly List<ScreenApp> open = new List<ScreenApp>();
        static readonly List<IHitInfo> hits = new List<IHitInfo>();

        // Where the player looks. What the areas mean is up to the app.
        static IMyCubeBlock aimedAt;
        static ScreenApp aimedApp;
        static int aimedArea;
        static int calls;

        // The game is asked to ignore the left button while the player looks at an app, see ReadInput.
        static bool leftTaken, leftMayBeStuck;

        protected new readonly IMyTerminalBlock Block; // the game's own one is only the in-game script interface
        readonly StringBuilder measured = new StringBuilder();
        MySpriteDrawFrame frame;
        Vector2 corner;
        float unit;
        int runs;
        bool failed;

        // Of the screen, in units.
        protected float Width { get; private set; }
        protected float Height { get; private set; }

        protected ScreenApp(IMyTextSurface surface, IMyCubeBlock block, Vector2 size) : base(surface, block, size)
        {
            Block = (IMyTerminalBlock)block;
            Block.OnMarkForClose += OnBlockRemoved; // the game does not call Dispose then
            open.Add(this);
        }

        // Which button is at this part of the width? 0 is the left edge, 1 the right edge.
        protected abstract int AreaAt(double across);

        // Returns a command for AuctionSession to send, or null.
        protected abstract string Click(int area);

        protected abstract void Draw();

        // The last screen with this app on the block is gone.
        protected abstract void ForgetBlock();

        public override ScriptUpdate NeedsUpdate
        {
            get { return ScriptUpdate.Update10; }
        }

        public override void Dispose()
        {
            open.Remove(this);
            if (!open.Exists(app => app.Block == Block))
                ForgetBlock();
            Block.OnMarkForClose -= OnBlockRemoved;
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
                Vector2 size = Surface.SurfaceSize;
                corner = (Surface.TextureSize - size) * 0.5f;
                unit = IsSlim ? size.Y / SlimUnits : Math.Min(size.X, size.Y) / ScreenUnits;
                Width = size.X / unit;
                Height = size.Y / unit;

                frame = Surface.DrawFrame();
                Box(0, 0, Width, Height, Back);
                Draw();
                frame.Dispose();
            }
            catch (Exception e)
            {
                if (!failed) // once is enough in the log
                    MyLog.Default.WriteLineAndConsole("[HardEconomy] LCD app: " + e);
                failed = true;
            }
        }

        // ---------------------------------------------------------------- clicking

        // Call this every time the game reads the mouse. Returns a command for AuctionSession's
        // side of the server, or null.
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
                string command = aimedApp.Click(aimedArea);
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
            aimedAt = null;
            aimedApp = null;
            leftTaken = leftMayBeStuck = false;
        }

        protected static void RedrawAll()
        {
            foreach (ScreenApp app in open)
                app.runs = 0;
        }

        protected static string ClickName
        {
            get
            {
                if (MyAPIGateway.Input != null && MyAPIGateway.Input.IsJoystickLastUsed)
                    return "Press RB";
                return HoldsTool() ? "Middle-click" : "Click";
            }
        }

        protected static bool HoldsTool()
        {
            IMyPlayer player = MyAPIGateway.Session.Player;
            return player != null && player.Character != null && player.Character.EquippedTool != null;
        }

        // ---------------------------------------------------------------- aiming

        static void Aim()
        {
            IHitInfo hit;
            IMyCubeBlock block = FindAimedBlock(out hit);
            // A block can have several screens. A corner LCD has fewer buttons, so a bigger one decides.
            ScreenApp app = block == null ? null : open.Find(a => a.Block == block && !a.IsSlim) ?? open.Find(a => a.Block == block);
            int area = app == null ? 0 : app.AreaAt(PositionAcross(block, hit.Position, hit.Normal));
            if (block == aimedAt && app == aimedApp && area == aimedArea)
                return;
            aimedAt = block;
            aimedApp = app;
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
            if (!open.Exists(app => Vector3D.Distance(app.Block.GetPosition(), player.GetPosition()) < RayLength))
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
            foreach (ScreenApp app in open)
            {
                if (app.Block == found.FatBlock)
                    return app.Block;
            }
            return null;
        }

        // ---------------------------------------------------------------- drawing

        protected bool IsSlim // corner LCDs
        {
            get { return Surface != null && Surface.SurfaceSize.Y < Surface.SurfaceSize.X * 0.4f; }
        }

        protected void DrawHeader(string name, string text)
        {
            Box(0, 0, Width, 66, Hazard);
            Write(name, Margin, 4, 2f, Back);
            Write(text, Width - Margin, 22, 1f, Back, TextAlignment.RIGHT, Width - 220);
            for (float x = 0; x < Width; x += 48)
                Box(x, 66, Math.Min(24, Width - x), 10, Hazard);
        }

        protected void Button(float x, float buttonWidth, string text, Color back, Color front, string below = "")
        {
            Box(x, Height - 54, buttonWidth, 54, back);
            if (below != "")
                Write(below, x + buttonWidth / 2, Height - 26, 0.8f, front, TextAlignment.CENTER, buttonWidth - 16);
            Write(text, x + buttonWidth / 2, Height - (below == "" ? 42 : 53), 1f, front, TextAlignment.CENTER, buttonWidth - 16);
        }

        protected bool IsAimed(int area)
        {
            return aimedAt == Block && aimedArea == area;
        }

        // x and y are the top left corner, in units.
        protected void Box(float x, float y, float boxWidth, float boxHeight, Color color)
        {
            var size = new Vector2(boxWidth, boxHeight) * unit;
            frame.Add(new MySprite(SpriteType.TEXTURE, "SquareSimple", corner + new Vector2(x, y) * unit + size * 0.5f, size, color));
        }

        protected void Write(string text, float x, float y, float scale, Color color, TextAlignment alignment = TextAlignment.LEFT, float room = 0)
        {
            if (room <= 0)
                room = Width - 2 * Margin;
            scale *= unit;

            // Long names get smaller letters instead of running off the screen.
            measured.Clear().Append(text);
            float length = Surface.MeasureStringInPixels(measured, Font, scale).X;
            float lower = 0;
            if (length > room * unit)
            {
                float smaller = scale * room * unit / length;
                lower = (scale - smaller) * LetterHeight; // stays on the same line as the text next to it
                scale = smaller;
            }

            MySprite sprite = MySprite.CreateText(text, Font, color, scale, alignment);
            sprite.Position = corner + new Vector2(x, y) * unit + new Vector2(0, lower);
            frame.Add(sprite);
        }
    }
}
