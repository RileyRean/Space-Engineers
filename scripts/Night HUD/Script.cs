/*  NIGHT HUD - see terrain and obstacles on a transparent LCD while flying in the dark
 *  Paste everything into its own Programmable Block, on the same grid as the cockpit.
 *
 *  Needs: a transparent LCD in front of the pilot with [hud] in its name, and at least one camera
 *  facing forward. More cameras = more detail; one facing down helps for landing.
 *  Also works on a cockpit screen: [hud:2] in the cockpit's name = its 2nd screen.
 *
 *  Run arguments:  on | off | toggle | clear (forget the terrain) | glass near / mid / far
 *                  eye up / down / left / right / forward / back / reset (line the picture up)
 *
 *  Symbols:  dots = ground, rock and ships the cameras measured, red ones are within braking distance
 *            circle with wings = where you are really going; keep it off the dots
 *            long line = level, short bars = pitch, faint line = edge of the planet
 *            square = the thing you are about to hit
 *
 *  !! It warns, it does not brake. Cameras only see 45 degrees around where they point.
 */

// ---------- SETTINGS ----------
const string LcdTag       = "hud";     // screens named [hud] show the picture
const string IgnoreTag    = "[nohud]"; // cameras with this in their name are left alone
const double MaxLook      = 3000;  // m, farthest look along the flight path
const double ScanRange    = 1000;  // m, range of the terrain dots; shorter = more dots per second
const double Reaction     = 1.5;   // s you need before you brake
const double LowAltitude  = 50;    // m, altitude turns yellow below this
const float  Brightness   = 0.8f;  // 0.2 to 1
const int    DrawEvery    = 5;     // ticks between pictures; lower = smoother, more server load
const double GlassSize    = 1.0;   // visible width of the LCD, in blocks
// ------------------------------

class Dot { public Vector3D P, V; public double T; public bool Rock; }

class Screen
{
    public IMyTextSurface S; public IMyTextPanel Panel;
    public Vector3D N, R, U, C;         // away from the pilot, right, up, eye to screen center
    public double Dist, Ppm; public Vector2 Size, Origin; public bool Glass;
}

const int MaxDots = 140;
readonly List<Dot> dots = new List<Dot>();
readonly List<Screen> screens = new List<Screen>();
readonly List<IMyCameraBlock> cams = new List<IMyCameraBlock>();
readonly List<IMyThrust> thrusters = new List<IMyThrust>();
readonly List<IMyShipController> seats = new List<IMyShipController>();
readonly HashSet<long> own = new HashSet<long>();
readonly Random rnd = new Random();
readonly double[] cap = new double[6];      // N: right, left, up, down, back, forward

IMyShipController ctrl;
bool on = true, awake, gravity, hasAlt, blind;
bool ready;                                 // next look is chosen, waiting for a camera to charge
int tick, step, looks, level;                      // level: 0 clear, 1 caution, 2 brake, 3 too late to brake
double now, seenPath, speed, stop, look, alt, sink, gap, dip, mass;
Vector3D vel, center, up, grav, eye, next;
Dot threat; string glass = "far";
Color green, yellow, red, faint;

public Program()
{
    green = Dim(70, 255, 130); yellow = Dim(255, 200, 40); red = Dim(255, 50, 40); faint = Dim(30, 110, 60);
    Load();
    Runtime.UpdateFrequency = UpdateFrequency.Update100;
    FindBlocks(); Blank();
    Report();
}

Color Dim(int r, int g, int b) { return new Color((int)(r * Brightness), (int)(g * Brightness), (int)(b * Brightness)); }

public void Main(string arg, UpdateType src)
{
    now += Runtime.TimeSinceLastRun.TotalSeconds;
    if ((src & (UpdateType.Update1 | UpdateType.Update100)) == 0) { Command((arg ?? "").Trim().ToLower()); return; }
    if (!awake) { if (on && FindPilot()) Wake(); return; }
    tick++;
    if (tick % 600 == 0) FindBlocks();
    if (tick % 10 == 0)
    {
        if (!FindPilot()) { Sleep(); return; }
        Fly(); Scan(); Judge();
    }
    if (tick % DrawEvery == 0 && ctrl != null) for (int i = 0; i < screens.Count; i++) Draw(screens[i]);
    if (tick % 60 == 0) Report();
}

void Command(string arg)
{
    if (arg == "on") on = true;
    else if (arg == "off") on = false;
    else if (arg == "" || arg == "toggle") on = !on;
    else if (arg == "clear") dots.Clear();
    else if (arg == "glass near" || arg == "glass mid" || arg == "glass far") glass = arg.Substring(6);
    else if (arg == "eye reset") eye = DefaultEye();
    else if (arg == "eye up") eye.Y += 0.05;
    else if (arg == "eye down") eye.Y -= 0.05;
    else if (arg == "eye right") eye.X += 0.05;
    else if (arg == "eye left") eye.X -= 0.05;
    else if (arg == "eye back") eye.Z += 0.05;
    else if (arg == "eye forward") eye.Z -= 0.05;
    else { Echo("Unknown argument: " + arg); return; }
    if (!on && awake) Sleep();
    Store(); Report();
}

// ---------- settings kept in the save ----------
// Where the pilot's head is, seen from the cockpit's center: right, up, back (m)
Vector3D DefaultEye() { return Me.CubeGrid.GridSizeEnum == MyCubeSize.Small ? new Vector3D(0, 0.45, 0.3) : new Vector3D(0, 0.4, 0); }

void Store()
{
    Storage = (on ? "1" : "0") + ";" + glass + ";" + Math.Round(eye.X * 100) + ";" + Math.Round(eye.Y * 100) + ";" + Math.Round(eye.Z * 100);
}

void Load()
{
    eye = DefaultEye();
    var s = (Storage ?? "").Split(';'); int x = 0, y = 0, z = 0;
    if (s.Length != 5 || !int.TryParse(s[2], out x) || !int.TryParse(s[3], out y) || !int.TryParse(s[4], out z)) return;
    on = s[0] == "1"; glass = s[1]; eye = new Vector3D(x, y, z) / 100;
}

void Report()
{
    Echo("NIGHT HUD: " + (!on ? "off" : awake ? "running" : "waiting for a pilot"));
    Echo("Screens [" + LcdTag + "]: " + screens.Count + (screens.Count == 0 ? "  <- name one [" + LcdTag + "]" : ""));
    Echo("Cameras: " + cams.Count + (cams.Count == 0 ? "  <- add one facing forward" : ""));
    Echo("Thrusters: " + thrusters.Count + "   Dots: " + dots.Count);
    Echo("Eye: right " + eye.X.ToString("0.00") + "  up " + eye.Y.ToString("0.00") + "  back " + eye.Z.ToString("0.00") + "   Glass: " + glass);
}

// ---------- blocks ----------
void FindBlocks()
{
    GridTerminalSystem.GetBlocksOfType(seats, c => c.IsSameConstructAs(Me) && c.CanControlShip);
    GridTerminalSystem.GetBlocksOfType(cams, c => c.IsSameConstructAs(Me) && !c.CustomName.Contains(IgnoreTag));
    GridTerminalSystem.GetBlocksOfType(thrusters, t => t.IsSameConstructAs(Me));
    own.Clear(); screens.Clear();
    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType(all, b => b.IsSameConstructAs(Me));
    for (int i = 0; i < all.Count; i++)
    {
        own.Add(all[i].CubeGrid.EntityId);
        int n = TagIndex(all[i].CustomName);
        if (n < 0) continue;
        var s = all[i] as IMyTextSurface; var many = all[i] as IMyTextSurfaceProvider;
        if (s == null && many != null && n < many.SurfaceCount) s = many.GetSurface(n);
        if (s == null) continue;
        s.ContentType = ContentType.SCRIPT; s.Script = "";
        s.ScriptBackgroundColor = Color.Black;      // black is see-through on a transparent LCD
        screens.Add(new Screen { S = s, Panel = all[i] as IMyTextPanel, Size = s.SurfaceSize, Origin = (s.TextureSize - s.SurfaceSize) / 2 });
    }
    if (awake) for (int i = 0; i < cams.Count; i++) cams[i].EnableRaycast = true;
}

// [hud] gives 0, [hud:2] gives 1, no tag gives -1
int TagIndex(string name)
{
    int a = name.IndexOf("[" + LcdTag, StringComparison.OrdinalIgnoreCase), n = 1;
    if (a < 0) return -1;
    int b = a + LcdTag.Length + 1, e = name.IndexOf(']', b);
    if (e == b) return 0;
    if (e < 0 || name[b] != ':' || !int.TryParse(name.Substring(b + 1, e - b - 1), out n)) return -1;
    return n - 1;
}

bool FindPilot()
{
    if (ctrl != null && !ctrl.Closed && ctrl.IsUnderControl) return true;
    ctrl = null;
    for (int i = 0; i < seats.Count; i++)
        if (!seats[i].Closed && seats[i].IsUnderControl && (ctrl == null || seats[i].IsMainCockpit)) ctrl = seats[i];
    return ctrl != null;
}

void Wake()
{
    awake = true; ready = false; tick = 0; seenPath = now; dots.Clear();
    FindBlocks();
    Runtime.UpdateFrequency = UpdateFrequency.Update1;
    Fly(); Judge(); Report();
}

void Sleep()
{
    awake = false; ctrl = null; threat = null; dots.Clear();
    for (int i = 0; i < cams.Count; i++) cams[i].EnableRaycast = false;
    Runtime.UpdateFrequency = UpdateFrequency.Update100;
    Blank(); Report();
}

void Blank() { for (int i = 0; i < screens.Count; i++) screens[i].S.DrawFrame().Dispose(); }

// ---------- how the ship moves ----------
void Fly()
{
    var m = ctrl.WorldMatrix;
    vel = ctrl.GetShipVelocities().LinearVelocity; speed = vel.Length();
    center = ctrl.CubeGrid.WorldVolume.Center;
    grav = ctrl.GetNaturalGravity(); gravity = grav.LengthSquared() > 0.01;
    up = gravity ? -Vector3D.Normalize(grav) : m.Up;
    sink = -vel.Dot(up);

    hasAlt = gravity && ctrl.TryGetPlanetElevation(MyPlanetElevation.Surface, out alt);
    if (hasAlt) alt = Math.Max(0, alt - (ctrl.CenterOfMass - center).Dot(up) - Extent(up));
    Vector3D planet; double sea = 0; dip = 0;
    if (gravity && ctrl.TryGetPlanetPosition(out planet) && ctrl.TryGetPlanetElevation(MyPlanetElevation.Sealevel, out sea) && sea > 0)
    {
        double r = Vector3D.Distance(planet, ctrl.CenterOfMass);
        dip = Math.Acos(MathHelper.Clamp((r - sea) / r, 0, 1));
    }

    if (tick % 60 == 0)
    {
        mass = Math.Max(1, ctrl.CalculateShipMass().PhysicalMass);
        Array.Clear(cap, 0, 6);
        for (int i = 0; i < thrusters.Count; i++)
        {
            var t = thrusters[i];
            if (t.Closed || !t.IsWorking) continue;
            var d = t.WorldMatrix.Backward; double f = t.MaxEffectiveThrust;    // the way it pushes the ship
            for (int a = 0; a < 3; a++)
            {
                double x = d.Dot(Axis(m, a));
                if (x > 0.1) cap[a * 2] += f * x; else if (x < -0.1) cap[a * 2 + 1] -= f * x;
            }
        }
    }
    // Dampeners stop each axis on its own, so add up how far each one carries us along the path
    stop = 0;
    if (speed > 0.5)
        for (int a = 0; a < 3; a++)
        {
            var ax = Axis(m, a); double v = vel.Dot(ax), dir = v > 0 ? 1 : -1;
            double brake = (v > 0 ? cap[a * 2 + 1] : cap[a * 2]) / mass - grav.Dot(ax) * dir;
            stop += v * v / (2 * Math.Max(brake, 0.05)) * Math.Abs(v) / speed;
        }
    look = MathHelper.Clamp(stop * 1.5 + speed * 5, 150, MaxLook);
}

Vector3D Axis(MatrixD m, int a) { return a == 0 ? m.Right : a == 1 ? m.Up : m.Backward; }

// How far the hull reaches from its center in this direction
double Extent(Vector3D dir)
{
    var g = ctrl.CubeGrid; var m = g.WorldMatrix;
    var half = (Vector3D)(g.Max - g.Min + Vector3I.One) * (g.GridSize / 2);
    return Math.Abs(dir.Dot(m.Right)) * half.X + Math.Abs(dir.Dot(m.Up)) * half.Y + Math.Abs(dir.Dot(m.Backward)) * half.Z;
}

// ---------- cameras ----------
void Scan()
{
    var fwd = speed > 5 ? vel / speed : ctrl.WorldMatrix.Forward;
    for (int i = dots.Count - 1; i >= 0; i--)
    {
        var d = dots[i]; double age = now - d.T;
        var q = d.P - center;
        bool behind = q.Dot(fwd) < -50 && q.Dot(ctrl.WorldMatrix.Forward) < -50;
        if (behind || age > (d.Rock ? 90 : d.V.LengthSquared() < 1 ? 15 : 4) || Vector3D.DistanceSquared(d.P, center) > MaxLook * MaxLook * 1.5) dots.RemoveAt(i);
    }
    blind = false;
    if (speed > 5 && Pick(fwd) == null) blind = now - seenPath > 1;
    for (int n = 0; n < 4; n++)
    {
        // one look in three goes down the flight path, more when it gets tight; the others draw the terrain
        bool path = step % (level > 1 ? 1 : level == 1 ? 2 : 3) == 0;
        if (!ready) { next = path ? AlongPath(fwd) : AtTerrain(fwd); ready = true; }
        var aim = center + next;
        var cam = Pick(Vector3D.Normalize(next));
        if (cam == null) { step++; ready = false; continue; }
        var ray = aim - cam.GetPosition();
        double len = ray.Length();
        if (cam.RaycastDistanceLimit > 0 && len > cam.RaycastDistanceLimit) { len = cam.RaycastDistanceLimit * 0.99; aim = cam.GetPosition() + Vector3D.Normalize(ray) * len; }
        if (cam.AvailableScanRange < len + 1) return;       // still charging, the same look comes next time
        step++; ready = false;
        var hit = cam.Raycast(aim);
        if (path) seenPath = now;
        if (hit.IsEmpty() || !hit.HitPosition.HasValue || own.Contains(hit.EntityId) || hit.Type == MyDetectedEntityType.FloatingObject) continue;
        Remember(hit);
    }
}

// The most charged camera that can see this way
IMyCameraBlock Pick(Vector3D dir)
{
    IMyCameraBlock best = null;
    for (int i = 0; i < cams.Count; i++)
    {
        var c = cams[i];
        if (c.Closed || !c.IsWorking || dir.Dot(c.WorldMatrix.Forward) < Math.Cos(MathHelper.ToRadians(Math.Max(1, c.RaycastConeLimit - 2)))) continue;
        if (best == null || c.AvailableScanRange > best.AvailableScanRange) best = c;
    }
    return best;
}

// Half of these go down the middle, half around the edges of the hull, wider than it because rays
// start at the camera and spread out. Every other one looks twice as far, for oncoming ships.
Vector3D AlongPath(Vector3D fwd)
{
    int k = looks++ % 4;
    var aim = fwd * (Math.Min(MaxLook, k > 1 ? look * 2 : look) + Extent(fwd));
    if (k % 2 == 0) return aim;
    var side = Vector3D.CalculatePerpendicularVector(fwd); var top = Vector3D.Cross(side, fwd);
    double a = rnd.NextDouble() * Math.PI * 2;
    var o = side * Math.Cos(a) + top * Math.Sin(a);
    return aim + o * Extent(o) * (0.6 + rnd.NextDouble());
}

// A random spot the pilot can see through one of the screens. Over ground, usually the farthest of
// three that is still in range: far dots stay in the picture longest while you fly towards them.
Vector3D AtTerrain(Vector3D fwd)
{
    var s = screens.Count > 0 ? screens[rnd.Next(screens.Count)] : null;
    if (s == null || s.Dist <= 0) return fwd * ScanRange;       // not drawn yet
    var best = fwd; double reach = 0, len = ScanRange; int tries = hasAlt && looks % 4 != 0 ? 3 : 1;
    for (int i = 0; i < tries; i++)
    {
        var dir = Vector3D.Normalize(s.C + s.R * ((rnd.NextDouble() - 0.5) * s.Size.X / s.Ppm) + s.U * ((rnd.NextDouble() - 0.5) * s.Size.Y / s.Ppm));
        double down = -dir.Dot(up), r = down > 0.02 ? alt / down : ScanRange * 2;
        if (i > 0 && (r > ScanRange * 0.9 || r < reach)) continue;
        best = dir; reach = r > ScanRange * 0.9 ? 0 : r;
        len = hasAlt ? Math.Min(ScanRange, r * 1.3 + 30) : ScanRange;
    }
    return best * len;
}

void Remember(MyDetectedEntityInfo hit)
{
    var p = hit.HitPosition.Value;
    bool rock = hit.Type == MyDetectedEntityType.Planet || hit.Type == MyDetectedEntityType.Asteroid;
    double near = Vector3D.Distance(p, center) * 0.02; near *= near;
    Dot d = null, old = null;
    for (int i = 0; i < dots.Count && d == null; i++)
    {
        if (dots[i].Rock == rock && Vector3D.DistanceSquared(dots[i].P, p) < near) d = dots[i];
        if (old == null || dots[i].T < old.T) old = dots[i];
    }
    if (d == null)
    {
        if (dots.Count >= MaxDots) d = old; else { d = new Dot(); dots.Add(d); }
    }
    d.P = p; d.V = rock ? Vector3D.Zero : (Vector3D)hit.Velocity; d.T = now; d.Rock = rock;
}

// ---------- are we going to hit something ----------
void Judge()
{
    level = 0; gap = double.MaxValue; threat = null;
    if (speed < 2) return;
    for (int i = 0; i < dots.Count; i++)
    {
        var d = dots[i]; var rel = vel - d.V; double c = rel.Length();
        if (c < 2) continue;
        rel /= c;
        var q = d.P + d.V * (now - d.T) - center; double along = q.Dot(rel);
        if (along <= 0) continue;
        var off = q - rel * along; double miss = off.Length();
        if (miss > 0.01 && miss > Extent(off / miss) + 2 + along * 0.02) continue;
        double g = Math.Max(0, along - Extent(rel));
        int l = Danger(g, c, stop * c * c / (speed * speed));
        if (l > level || (l == level && g < gap)) { level = l; gap = g; threat = d; }
    }
    // Radar altitude needs no camera: assume the ground below goes on flat
    if (hasAlt && sink > 1)
    {
        double g = alt * speed / sink; int l = Danger(g, speed, stop);
        if (l > level || (l == level && g < gap)) { level = l; gap = g; threat = null; }
    }
}

int Danger(double g, double closing, double need)
{
    double react = closing * Reaction * MathHelper.Clamp(closing / 20, 0.3, 1);
    return g < need ? 3 : g < need + react ? 2 : g < need * 1.5 + react * 3 ? 1 : 0;
}

// ---------- picture ----------
void Aim(Screen s, MatrixD m)
{
    var e = m.Translation + m.Right * eye.X + m.Up * eye.Y + m.Backward * eye.Z;
    s.Glass = false;
    if (s.Panel != null && !s.Panel.Closed)
    {
        var w = s.Panel.WorldMatrix; double size = s.Panel.CubeGrid.GridSize;
        var c = w.Translation - e;
        s.N = c.Dot(w.Forward) > 0 ? w.Forward : w.Backward;
        s.C = c + s.N * (glass == "far" ? size / 2 : glass == "near" ? -size / 2 : 0);
        s.Dist = s.C.Dot(s.N);
        s.U = w.Up; s.R = Vector3D.Cross(s.N, s.U); s.Ppm = s.Size.X / (size * GlassSize);
        s.Glass = s.Dist > 0.1 && s.N.Dot(m.Forward) > 0.3 && Vector3D.Normalize(s.C).Dot(m.Forward) > 0.5;
    }
    if (s.Glass) return;
    // not a pane in front of the pilot: show a normal picture straight ahead, 70 degrees wide
    s.N = m.Forward; s.U = m.Up; s.R = m.Right; s.C = s.N; s.Dist = 1; s.Ppm = s.Size.X / 1.4;
}

// Where this direction, seen from the pilot's eye, crosses the screen
bool Project(Screen s, Vector3D dir, out Vector2 p)
{
    double n = dir.Dot(s.N); p = Vector2.Zero;
    if (n < 0.05 * dir.Length()) return false;
    var q = dir * (s.Dist / n) - s.C;
    p = new Vector2((float)(q.Dot(s.R) * s.Ppm), (float)(-q.Dot(s.U) * s.Ppm)) + s.Size / 2;
    return true;
}

bool Inside(Screen s, Vector2 p) { return p.X > 0 && p.Y > 0 && p.X < s.Size.X && p.Y < s.Size.Y; }

void Draw(Screen s)
{
    var m = ctrl.WorldMatrix;
    Aim(s, m);
    var from = m.Translation + m.Right * eye.X + m.Up * eye.Y + m.Backward * eye.Z;
    float k = Math.Min(s.Size.X, s.Size.Y) / 512f;
    Vector2 p, q;
    using (var f = s.S.DrawFrame())
    {
        if (gravity)
        {
            var ahead = Vector3D.Reject(m.Forward, up);
            if (ahead.LengthSquared() < 0.01) ahead = Vector3D.Reject(m.Forward.Dot(up) > 0 ? m.Down : m.Up, up);
            ahead.Normalize();
            var side = Vector3D.Cross(ahead, up);
            if (dip > 0.02) Rung(f, s, ahead, side, -dip, 0.6, 2 * k, faint);
            Rung(f, s, ahead, side, 0, 0.6, 3 * k, green);
            for (int a = -60; a <= 60; a += 10)
            {
                if (a == 0) continue;
                double r = MathHelper.ToRadians(a);
                Rung(f, s, ahead, side, r, 0.06, 2 * k, faint);
                if (Project(s, ahead * Math.Cos(r) + up * Math.Sin(r) + side * 0.09, out p) && Inside(s, p)) Text(f, s, a.ToString(), p - new Vector2(0, 8 * k), 0.55f * k, faint, TextAlignment.LEFT);
            }
        }

        for (int i = 0; i < dots.Count; i++)
        {
            var d = dots[i]; var dir = d.P + d.V * (now - d.T) - from;
            if (!Project(s, dir, out p) || !Inside(s, p)) continue;
            double far = dir.Length();
            float size = (float)MathHelper.Clamp(2500 / far, 4, 14) * k;
            Shape(f, s, d.Rock ? "Circle" : "SquareSimple", p, new Vector2(size), far < stop + speed * Reaction ? red : far < 2 * stop + speed * 4 ? yellow : green);
        }

        var tone = level == 0 ? green : level == 1 ? yellow : red;
        if (threat != null && level > 0 && Project(s, threat.P + threat.V * (now - threat.T) - from, out p) && Inside(s, p))
            Shape(f, s, "SquareHollow", p, new Vector2(56 * k), tone);

        if (speed > 3 && Project(s, vel, out p))
        {
            // off the edge it stays at the border, so you can see which way you are drifting
            q = Vector2.Clamp(p, new Vector2(24 * k), s.Size - 24 * k);
            Shape(f, s, "CircleHollow", q, new Vector2(30 * k), tone);
            if (q == p)
            {
                Shape(f, s, "SquareSimple", p - new Vector2(26 * k, 0), new Vector2(20 * k, 3 * k), tone);
                Shape(f, s, "SquareSimple", p + new Vector2(26 * k, 0), new Vector2(20 * k, 3 * k), tone);
            }
        }
        if (!s.Glass || Straight(s)) Readout(f, s, k, tone);
    }
}

// Of several panes only the one closest to straight ahead carries the numbers
bool Straight(Screen s)
{
    double mine = Vector3D.Normalize(s.C).Dot(ctrl.WorldMatrix.Forward);
    for (int i = 0; i < screens.Count; i++)
        if (screens[i] != s && screens[i].Glass && Vector3D.Normalize(screens[i].C).Dot(ctrl.WorldMatrix.Forward) > mine + 0.0001) return false;
    return true;
}

void Readout(MySpriteDrawFrame f, Screen s, float k, Color tone)
{
    float w = s.Size.X, h = s.Size.Y, e = 14 * k, big = 1.1f * k, small = 0.65f * k;
    Text(f, s, "SPEED", new Vector2(e, e), small, faint, TextAlignment.LEFT);
    Text(f, s, speed.ToString("0") + " m/s", new Vector2(e, e + 16 * k), big, green, TextAlignment.LEFT);
    if (hasAlt)
    {
        var c = alt < LowAltitude ? yellow : green;
        Text(f, s, "ALTITUDE", new Vector2(w - e, e), small, faint, TextAlignment.RIGHT);
        Text(f, s, Meters(alt), new Vector2(w - e, e + 16 * k), big, c, TextAlignment.RIGHT);
        Text(f, s, (sink > 0.5 ? "down " : sink < -0.5 ? "up " : "level ") + Math.Abs(sink).ToString("0"), new Vector2(w - e, e + 48 * k), small, c, TextAlignment.RIGHT);
    }
    float y = h - e - 48 * k;
    Text(f, s, "TO STOP", new Vector2(e, y), small, faint, TextAlignment.LEFT);
    Text(f, s, stop > 20000 ? "NO BRAKES" : Meters(stop), new Vector2(e, y + 16 * k), big, stop > 20000 ? red : green, TextAlignment.LEFT);
    if (gap < double.MaxValue)
    {
        Text(f, s, "TO IMPACT", new Vector2(w - e, y), small, faint, TextAlignment.RIGHT);
        Text(f, s, Meters(gap), new Vector2(w - e, y + 16 * k), big, tone, TextAlignment.RIGHT);
    }
    var mid = new Vector2(w / 2, h * 0.2f);
    if (level == 1) Text(f, s, "CAUTION", mid, 1.4f * k, yellow, TextAlignment.CENTER);
    else if (level > 1 && now % 0.5 < 0.35) Text(f, s, level == 2 ? "BRAKE" : gravity ? "PULL UP" : "TURN AWAY", mid, 2.4f * k, red, TextAlignment.CENTER);
    if (cams.Count == 0) Text(f, s, "NO CAMERA", new Vector2(w / 2, h * 0.8f), 0.9f * k, yellow, TextAlignment.CENTER);
    else if (blind) Text(f, s, "NO CAMERA SEES YOUR PATH", new Vector2(w / 2, h * 0.8f), 0.9f * k, yellow, TextAlignment.CENTER);
    if (!ctrl.DampenersOverride) Text(f, s, "DAMPENERS OFF", new Vector2(w / 2, h * 0.86f), 0.8f * k, yellow, TextAlignment.CENTER);
}

string Meters(double x) { return x >= 1000 ? (x / 1000).ToString("0.0") + " km" : x.ToString("0") + " m"; }

// A line of equal pitch; half = its half width in radians
void Rung(MySpriteDrawFrame f, Screen s, Vector3D ahead, Vector3D side, double pitch, double half, float thick, Color c)
{
    Vector2 a, b; var d = ahead * Math.Cos(pitch) + up * Math.Sin(pitch); var w = side * Math.Tan(half);
    if (!Project(s, d - w, out a) || !Project(s, d + w, out b)) return;
    var mid = (a + b) / 2; var l = b - a; float len = l.Length();
    if (mid.X < -len || mid.Y < -len || mid.X > s.Size.X + len || mid.Y > s.Size.Y + len) return;
    f.Add(new MySprite(SpriteType.TEXTURE, "SquareSimple", mid + s.Origin, new Vector2(len, thick), c, null, TextAlignment.CENTER, (float)Math.Atan2(l.Y, l.X)));
}

void Shape(MySpriteDrawFrame f, Screen s, string name, Vector2 p, Vector2 size, Color c)
{
    f.Add(new MySprite(SpriteType.TEXTURE, name, p + s.Origin, size, c));
}

void Text(MySpriteDrawFrame f, Screen s, string text, Vector2 p, float scale, Color c, TextAlignment align)
{
    f.Add(new MySprite(SpriteType.TEXT, text, p + s.Origin, null, c, "White", align, scale));
}
