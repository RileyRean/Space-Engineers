/*  NIGHT HUD - see terrain and obstacles through a transparent LCD while flying in the dark
 *  Paste everything into its own Programmable Block, on the same grid as the cockpit.
 *
 *  Needs: transparent LCDs in front of the pilot, one or a whole wall (3x3, 5x5, ...), and cameras
 *  facing forward, 4 is good. Put [hud] in the LCD's name, or put the wall in a group named [hud].
 *  Also works on a cockpit screen: [hud:2] in the cockpit's name = its 2nd screen.
 *
 *  Run arguments:  on | off | toggle | mesh | dots | clear (forget the terrain) | glass near / mid / far
 *                  eye up / down / left / right / forward / back / reset (line the picture up)
 *
 *  Symbols:  grid = the ground; red = higher than your flight path, yellow = only just below it
 *            circle with wings = where you are really going; keep it off red
 *            long line = level, short bars = pitch, faint line = edge of the planet
 *            square = the thing you are about to hit, small squares = ships and stations
 *
 *  !! It warns, it does not brake. Cameras only see 45 degrees around where they point.
 */

// ---------- SETTINGS ----------
const string LcdTag       = "hud";     // screens named [hud] show the picture
const string IgnoreTag    = "[nohud]"; // cameras with this in their name are left alone
const double MaxLook      = 3000;  // m, farthest look along the flight path
const double ScanRange    = 1000;  // m, how far ahead the ground is mapped; shorter = fills in faster
const double Reaction     = 1.5;   // s you need before you brake
const double LowAltitude  = 50;    // m, altitude turns yellow below this
const float  Brightness   = 0.8f;  // 0.2 to 1
const int    DrawEvery    = 5;     // ticks between pictures; lower = smoother, more server load
const double Cell         = 75;    // m, size of the squares of the ground grid
const double Margin       = 25;    // m, ground closer than this below your flight path is red
const double GlassSize    = 1.0;   // visible part of the LCD, 1 = right up to its edges
// ------------------------------

class Dot { public Vector3D P, V; public double T; public bool Rock; }

class Pane
{
    public IMyTextSurface S; public IMyTextPanel Panel; public Vector2 Size, Origin;
    public double X, Y, Ppm; public int Col, Row; public MySpriteDrawFrame F;
}

// Panes side by side in one plane share one picture, measured in meters from the first pane's center
class Canvas
{
    public List<Pane> Panes = new List<Pane>(); public Pane[,] At;
    public Vector3D N, R, U, C;         // away from the pilot, right, up, eye to the first pane
    public double Dist, W, H, Depth, X0, Y0, X1, Y1, BoxX, BoxY, K; public bool Glass;
}

// Corner of the ground grid
class Node { public double H, W, T, Fade; public int Stamp, Risk; public Vector2D P; }

const int MaxDots = 140;
readonly List<Dot> dots = new List<Dot>();
readonly List<Pane> panes = new List<Pane>();
readonly List<Canvas> canvases = new List<Canvas>();
readonly Dictionary<long, Node> map = new Dictionary<long, Node>();
readonly List<long> seen = new List<long>();
readonly double[] skyline = new double[72];
readonly List<IMyCameraBlock> cams = new List<IMyCameraBlock>();
readonly List<IMyThrust> thrusters = new List<IMyThrust>();
readonly List<IMyShipController> seats = new List<IMyShipController>();
readonly HashSet<long> own = new HashSet<long>();
readonly Random rnd = new Random();
readonly double[] cap = new double[6];      // N: right, left, up, down, back, forward

IMyShipController ctrl;
bool on = true, mesh = true, mapped, awake, gravity, hasAlt, blind;
bool ready;                                 // next look is chosen, waiting for a camera to charge
int tick, step, looks, sweeps, level;                      // level: 0 clear, 1 caution, 2 brake, 3 too late to brake
double now, seenPath, speed, stop, look, alt, sink, gap, dip, mass;
Vector3D vel, center, up, grav, eye, next;
Vector3D planet, mapN, mapX, mapY; double mapR; int stamp;
IMyShipController builtFor;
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
    if (tick % DrawEvery == 0 && ctrl != null) Picture();
    if (tick % 60 == 0) Report();
}

void Command(string arg)
{
    if (arg == "on") on = true;
    else if (arg == "off") on = false;
    else if (arg == "" || arg == "toggle") on = !on;
    else if (arg == "clear") { dots.Clear(); map.Clear(); }
    else if (arg == "mesh" || arg == "dots") mesh = arg == "mesh";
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
    Storage = (on ? "1" : "0") + ";" + glass + ";" + Math.Round(eye.X * 100) + ";" + Math.Round(eye.Y * 100) + ";" + Math.Round(eye.Z * 100) + ";" + (mesh ? "mesh" : "dots");
}

void Load()
{
    eye = DefaultEye();
    var s = (Storage ?? "").Split(';'); int x = 0, y = 0, z = 0;
    if (s.Length < 5 || !int.TryParse(s[2], out x) || !int.TryParse(s[3], out y) || !int.TryParse(s[4], out z)) return;
    on = s[0] == "1"; glass = s[1]; eye = new Vector3D(x, y, z) / 100;
    mesh = s.Length < 6 || s[5] != "dots";
}

void Report()
{
    Echo("NIGHT HUD: " + (!on ? "off" : awake ? "running" : "waiting for a pilot"));
    Echo("Screens [" + LcdTag + "]: " + panes.Count + (panes.Count == 0 ? "  <- name one [" + LcdTag + "]" : ""));
    Echo("Cameras: " + cams.Count + (cams.Count == 0 ? "  <- add one facing forward" : ""));
    Echo("Thrusters: " + thrusters.Count + "   Dots: " + dots.Count + "   Ground: " + map.Count);
    Echo("Eye: right " + eye.X.ToString("0.00") + "  up " + eye.Y.ToString("0.00") + "  back " + eye.Z.ToString("0.00") + "   Glass: " + glass);
}

// ---------- blocks ----------
void FindBlocks()
{
    GridTerminalSystem.GetBlocksOfType(seats, c => c.IsSameConstructAs(Me) && c.CanControlShip);
    GridTerminalSystem.GetBlocksOfType(cams, c => c.IsSameConstructAs(Me) && !c.CustomName.Contains(IgnoreTag));
    GridTerminalSystem.GetBlocksOfType(thrusters, t => t.IsSameConstructAs(Me));
    own.Clear(); panes.Clear(); builtFor = null;
    var grouped = new HashSet<long>(); var members = new List<IMyTextPanel>();
    GridTerminalSystem.GetBlockGroups(null, g =>
    {
        if (TagIndex(g.Name) >= 0) { g.GetBlocksOfType(members); for (int i = 0; i < members.Count; i++) grouped.Add(members[i].EntityId); }
        return false;
    });
    var all = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType(all, b => b.IsSameConstructAs(Me));
    for (int i = 0; i < all.Count; i++)
    {
        own.Add(all[i].CubeGrid.EntityId);
        int n = TagIndex(all[i].CustomName);
        if (n < 0 && grouped.Contains(all[i].EntityId)) n = 0;
        if (n < 0) continue;
        var s = all[i] as IMyTextSurface; var many = all[i] as IMyTextSurfaceProvider;
        if (s == null && many != null && n < many.SurfaceCount) s = many.GetSurface(n);
        if (s == null) continue;
        s.ContentType = ContentType.SCRIPT; s.Script = "";
        s.ScriptBackgroundColor = Color.Black;      // black is see-through on a transparent LCD
        panes.Add(new Pane { S = s, Panel = all[i] as IMyTextPanel, Size = s.SurfaceSize, Origin = (s.TextureSize - s.SurfaceSize) / 2 });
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
    awake = true; ready = false; tick = 0; seenPath = now; dots.Clear(); map.Clear(); mapped = false;
    for (int i = 0; i < skyline.Length; i++) skyline[i] = -10;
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

void Blank() { for (int i = 0; i < panes.Count; i++) panes[i].S.DrawFrame().Dispose(); }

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
    double sea = 0; dip = 0;
    bool onPlanet = gravity && ctrl.TryGetPlanetPosition(out planet);
    Anchor(onPlanet);
    if (onPlanet && ctrl.TryGetPlanetElevation(MyPlanetElevation.Sealevel, out sea) && sea > 0)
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
    if (speed > 5 && Pick(center + fwd * look) == null) blind = now - seenPath > 1;
    for (int n = 0; n < 4; n++)
    {
        // one look in three goes down the flight path, more when it gets tight; the others draw the terrain
        bool path = step % (level > 1 ? 1 : level == 1 ? 2 : 3) == 0;
        if (!ready) { next = path ? AlongPath(fwd) : AtTerrain(fwd); ready = true; }
        var aim = center + next;
        var cam = Pick(aim);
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

// The most charged camera that can see this point
IMyCameraBlock Pick(Vector3D aim)
{
    IMyCameraBlock best = null;
    for (int i = 0; i < cams.Count; i++)
    {
        var c = cams[i];
        if (c.Closed || !c.IsWorking || Vector3D.Normalize(aim - c.GetPosition()).Dot(c.WorldMatrix.Forward) < Math.Cos(MathHelper.ToRadians(Math.Max(1, c.RaycastConeLimit - 2)))) continue;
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
    if (threat != null)
    {
        // something is close to the path: check how far it reaches in front of the hull
        var q = threat.P - center; double along = q.Dot(fwd); var off = q - fwd * along;
        if (along > 30 && off.Normalize() > 1) return (fwd * along + (off + o * 0.4) * Extent(off) * rnd.NextDouble()) * Math.Min(1.3, MaxLook / along);
    }
    return aim + o * Extent(o) * (0.6 + rnd.NextDouble());
}

// A random spot the pilot can see through the glass. Over ground it takes the best of six: one not
// mapped yet, else the one measured longest ago. Every other look goes just above the highest ground
// mapped that way, so hills are followed up to their tops.
Vector3D AtTerrain(Vector3D fwd)
{
    var s = canvases.Count > 0 ? canvases[rnd.Next(canvases.Count)] : null;
    if (s == null || s.Dist <= 0) return fwd * ScanRange;       // not drawn yet
    var best = fwd; double old = -1, len = ScanRange; int tries = hasAlt ? 6 : 1;
    if (hasAlt && mapped && sweeps++ % 2 == 0)
    {
        var d = s.C + s.R * MathHelper.Lerp(s.X0, s.X1, rnd.NextDouble()) - s.U * ((s.Y0 + s.Y1) / 2);
        d = Vector3D.Reject(d, up);
        if (d.Normalize() > 0.01) return Vector3D.Normalize(d + up * (Math.Max(-0.08, skyline[Bearing(d)]) - 0.02 + rnd.NextDouble() * 0.12)) * ScanRange;
    }
    for (int i = 0; i < tries; i++)
    {
        var dir = Vector3D.Normalize(s.C + s.R * MathHelper.Lerp(s.X0, s.X1, rnd.NextDouble()) - s.U * MathHelper.Lerp(s.Y0, s.Y1, rnd.NextDouble()));
        double down = -dir.Dot(up), reach = down > 0.02 ? alt / down : ScanRange * 2;
        bool near = hasAlt && reach < ScanRange * 0.95;
        double age = 0; Node n;
        if (near && mapped)
        {
            var m = ToMap(center + dir * reach);
            age = map.TryGetValue(Key(Round(m.X), Round(m.Y)), out n) ? now - n.T : 1000;
        }
        if (i > 0 && (!near || age < old)) continue;
        best = dir; old = near ? age : -1;
        len = near ? Math.Min(ScanRange, reach * 1.3 + 30) : ScanRange;
    }
    return best * len;
}

// ---------- the ground as a grid of heights, fixed to the planet ----------
void Anchor(bool onPlanet)
{
    if (!onPlanet) { mapped = false; map.Clear(); return; }
    if (mapped)
    {
        var m = ToMap(center);
        if (Math.Abs(m.X) < 20000 && Math.Abs(m.Y) < 20000 && (planet + mapN * mapR - center).LengthSquared() < 9e8)
        {
            if (tick % 60 != 0) return;
            seen.Clear();
            foreach (var kv in map) if (Math.Abs((int)(kv.Key >> 32) * Cell - m.X) > ScanRange * 1.5 || Math.Abs((int)kv.Key * Cell - m.Y) > ScanRange * 1.5) seen.Add(kv.Key);
            for (int i = 0; i < seen.Count; i++) map.Remove(seen[i]);
            return;
        }
    }
    map.Clear(); mapped = true;
    mapN = center - planet; mapR = mapN.Normalize();
    mapX = Vector3D.CalculatePerpendicularVector(mapN); mapY = Vector3D.Cross(mapN, mapX);
}

// Which of the 72 slices of the skyline lies this way
int Bearing(Vector3D d)
{
    var east = Vector3D.Normalize(Vector3D.Reject(mapX, up));
    return (int)((Math.Atan2(d.Dot(Vector3D.Cross(up, east)), d.Dot(east)) / Math.PI + 1) * 36) % 72;
}

long Key(int i, int j) { return ((long)i << 32) | (uint)j; }
int Round(double x) { return (int)Math.Round(x / Cell); }

// x, y along the ground and height, counted from where the map was started
Vector3D ToMap(Vector3D p)
{
    p -= planet; double k = mapR / Math.Max(1, p.Dot(mapN));
    return new Vector3D(p.Dot(mapX) * k, p.Dot(mapY) * k, p.Length() - mapR);
}

Vector3D FromMap(double x, double y, double h) { return planet + Vector3D.Normalize(mapN * mapR + mapX * x + mapY * y) * (mapR + h); }

// One measurement sets the corners around it, near ones most. Corners nothing was measured near stay empty.
void Learn(Vector3D p)
{
    var m = ToMap(p); int i0 = Round(m.X), j0 = Round(m.Y);
    for (int i = i0 - 2; i <= i0 + 2; i++)
        for (int j = j0 - 2; j <= j0 + 2; j++)
        {
            double x = i - m.X / Cell, y = j - m.Y / Cell, d = x * x + y * y;
            if (d > 2.6) continue;
            Node n; double w = 1 / (d * d + 0.05);
            if (!map.TryGetValue(Key(i, j), out n)) map[Key(i, j)] = n = new Node();
            n.H = (n.H * n.W + m.Z * w) / (n.W + w); n.W = Math.Min(20, n.W + w);
            if (d < 1) n.T = now; else if (n.T == 0) n.T = now - 500;
        }
}

void Remember(MyDetectedEntityInfo hit)
{
    var p = hit.HitPosition.Value;
    bool rock = hit.Type == MyDetectedEntityType.Planet || hit.Type == MyDetectedEntityType.Asteroid;
    if (mapped && hit.Type == MyDetectedEntityType.Planet) Learn(p);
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
void Picture()
{
    if (builtFor != ctrl) Arrange();
    for (int i = 0; i < canvases.Count; i++) Aim(canvases[i]);
    Canvas main = null;
    for (int i = 0; i < canvases.Count; i++)
        if (canvases[i].Glass && (main == null || Ahead(canvases[i]) > Ahead(main))) main = canvases[i];
    for (int i = 0; i < canvases.Count; i++) Draw(canvases[i], !canvases[i].Glass || canvases[i] == main);
}

// How close the middle of the canvas is to straight ahead
double Ahead(Canvas s)
{
    return Vector3D.Normalize(s.C + s.R * ((s.X0 + s.X1) / 2) - s.U * ((s.Y0 + s.Y1) / 2)).Dot(ctrl.WorldMatrix.Forward);
}

Vector3D Eye() { var m = ctrl.WorldMatrix; return m.Translation + m.Right * eye.X + m.Up * eye.Y + m.Backward * eye.Z; }

// Join panes that lie side by side, facing the same way, into one canvas
void Arrange()
{
    builtFor = ctrl; canvases.Clear();
    for (int i = 0; i < panes.Count; i++)
    {
        var p = panes[i]; Canvas s = null; p.X = p.Y = 0; p.Col = p.Row = 0;
        if (p.Panel != null)
        {
            Vector3D n, r, u, half; Facing(p, out n, out r, out u, out half);
            for (int k = 0; k < canvases.Count && s == null; k++)
            {
                var c = canvases[k];
                if (c.Panes[0].Panel == null || Math.Abs(c.W - half.X * 2) > 0.01 || Math.Abs(c.H - half.Y * 2) > 0.01 || c.N.Dot(n) < 0.999 || c.U.Dot(u) < 0.999) continue;
                var off = p.Panel.WorldMatrix.Translation - c.Panes[0].Panel.WorldMatrix.Translation;
                if (Math.Abs(off.Dot(n)) > 0.05) continue;
                p.X = off.Dot(r); p.Y = -off.Dot(u);
                p.Col = (int)Math.Round(p.X / c.W); p.Row = (int)Math.Round(p.Y / c.H);
                if (Math.Abs(p.Col) < 20 && Math.Abs(p.Row) < 20) s = c; else p.X = p.Y = p.Col = p.Row = 0;
            }
            if (s == null) { s = new Canvas { N = n, R = r, U = u, W = half.X * 2, H = half.Y * 2, Depth = half.Z }; canvases.Add(s); }
            p.Ppm = p.Size.X / (s.W * GlassSize);
        }
        else { s = new Canvas { W = 1.4, H = 1.4 * p.Size.Y / p.Size.X }; p.Ppm = p.Size.X / 1.4; canvases.Add(s); }
        s.Panes.Add(p);
    }
    for (int k = 0; k < canvases.Count; k++)
    {
        var s = canvases[k]; int c0 = 0, r0 = 0, c1 = 0, r1 = 0;
        for (int i = 0; i < s.Panes.Count; i++)
        {
            var p = s.Panes[i];
            c0 = Math.Min(c0, p.Col); c1 = Math.Max(c1, p.Col); r0 = Math.Min(r0, p.Row); r1 = Math.Max(r1, p.Row);
        }
        s.X0 = (c0 - 0.5) * s.W; s.X1 = (c1 + 0.5) * s.W; s.Y0 = (r0 - 0.5) * s.H; s.Y1 = (r1 + 0.5) * s.H;
        s.At = new Pane[c1 - c0 + 1, r1 - r0 + 1];
        for (int i = 0; i < s.Panes.Count; i++) s.At[s.Panes[i].Col - c0, s.Panes[i].Row - r0] = s.Panes[i];
    }
}

// Which way a pane lies as the pilot sees it, and half its size: across, up, deep
void Facing(Pane p, out Vector3D n, out Vector3D r, out Vector3D u, out Vector3D half)
{
    var w = p.Panel.WorldMatrix; var g = p.Panel.CubeGrid;
    n = (w.Translation - Eye()).Dot(w.Forward) > 0 ? w.Forward : w.Backward;
    u = w.Up; r = Vector3D.Cross(n, u);
    var size = (Vector3D)(p.Panel.Max - p.Panel.Min + Vector3I.One) * (g.GridSize / 2);
    var gm = g.WorldMatrix;
    half = new Vector3D(Span(gm, size, r), Span(gm, size, u), Span(gm, size, n));
}

double Span(MatrixD m, Vector3D half, Vector3D dir)
{
    return Math.Abs(dir.Dot(m.Right)) * half.X + Math.Abs(dir.Dot(m.Up)) * half.Y + Math.Abs(dir.Dot(m.Backward)) * half.Z;
}

void Aim(Canvas s)
{
    var m = ctrl.WorldMatrix; var first = s.Panes[0].Panel;
    s.Glass = false;
    if (first != null && !first.Closed)
    {
        var w = first.WorldMatrix; var c = w.Translation - Eye();
        s.N = c.Dot(w.Forward) > 0 ? w.Forward : w.Backward;
        s.U = w.Up; s.R = Vector3D.Cross(s.N, s.U);
        s.C = c + s.N * (glass == "far" ? s.Depth : glass == "near" ? -s.Depth : 0);
        s.Dist = s.C.Dot(s.N);
        s.Glass = s.Dist > 0.1 && s.N.Dot(m.Forward) > 0.3;
    }
    // not glass in front of the pilot: show a normal picture straight ahead, 70 degrees wide
    if (!s.Glass) { s.N = m.Forward; s.U = m.Up; s.R = m.Right; s.Dist = (s.X1 - s.X0) / 1.4; s.C = s.N * s.Dist - s.R * ((s.X0 + s.X1) / 2) + s.U * ((s.Y0 + s.Y1) / 2); }
    // the numbers go in a box around straight ahead, small enough to read at a glance
    double half = Math.Min(s.Glass ? s.Dist * 0.4 : 100, Math.Min(s.X1 - s.X0, s.Y1 - s.Y0) / 2);
    Vector2D p; if (!Project(s, m.Forward, out p)) p = Vector2D.Zero;
    s.BoxX = MathHelper.Clamp(p.X, s.X0 + half, s.X1 - half); s.BoxY = MathHelper.Clamp(p.Y, s.Y0 + half, s.Y1 - half);
    s.K = half / 256;
}

// Where this direction, seen from the pilot's eye, crosses the canvas; y counts down
bool Project(Canvas s, Vector3D dir, out Vector2D p)
{
    double n = dir.Dot(s.N); p = Vector2D.Zero;
    if (n < 0.05 * dir.Length()) return false;
    var q = dir * (s.Dist / n) - s.C;
    p = new Vector2D(q.Dot(s.R), -q.Dot(s.U));
    return true;
}

bool Inside(Canvas s, Vector2D p) { return p.X > s.X0 && p.Y > s.Y0 && p.X < s.X1 && p.Y < s.Y1; }

void Draw(Canvas s, bool numbers)
{
    var m = ctrl.WorldMatrix; var from = Eye(); double k = s.K;
    Vector2D p, q;
    for (int i = 0; i < s.Panes.Count; i++) s.Panes[i].F = s.Panes[i].S.DrawFrame();
    bool grid = mesh && mapped && hasAlt;
    if (grid) Ground(s, from);
    if (gravity)
    {
        var ahead = Vector3D.Reject(m.Forward, up);
        if (ahead.LengthSquared() < 0.01) ahead = Vector3D.Reject(m.Forward.Dot(up) > 0 ? m.Down : m.Up, up);
        ahead.Normalize();
        var side = Vector3D.Cross(ahead, up);
        if (dip > 0.02) Rung(s, ahead, side, -dip, 0.9, 2 * k, faint);
        Rung(s, ahead, side, 0, 0.9, 3 * k, green);
        for (int a = -60; a <= 60; a += 10)
        {
            if (a == 0) continue;
            double r = MathHelper.ToRadians(a);
            Rung(s, ahead, side, r, 0.06, 2 * k, faint);
            if (Project(s, ahead * Math.Cos(r) + up * Math.Sin(r) + side * 0.09, out p) && Inside(s, p)) Text(s, a.ToString(), p.X, p.Y - 8 * k, 0.55, faint, TextAlignment.LEFT);
        }
    }

    for (int i = 0; i < dots.Count; i++)
    {
        var d = dots[i]; var dir = d.P + d.V * (now - d.T) - from; double far = dir.Length();
        int risk = grid && d.Rock ? Risk(ToMap(d.P)) : far < stop + speed * Reaction ? 2 : far < 2 * stop + speed * 4 ? 1 : 0;
        if (grid && d.Rock && risk == 0) continue;      // the grid already shows harmless ground
        if (!Project(s, dir, out p) || !Inside(s, p)) continue;
        double size = MathHelper.Clamp(2500 / far, 4, 14) * k;
        Shape(s, d.Rock ? "Circle" : "SquareSimple", p, size, size, Tone(risk));
    }

    var tone = Tone(level);
    if (threat != null && level > 0 && Project(s, threat.P + threat.V * (now - threat.T) - from, out p) && Inside(s, p))
        Shape(s, "SquareHollow", p, 56 * k, 56 * k, tone);

    if (speed > 3 && Project(s, vel, out p))
    {
        // off the edge it stays at the border, so you can see which way you are drifting
        q = new Vector2D(MathHelper.Clamp(p.X, s.X0 + 24 * k, s.X1 - 24 * k), MathHelper.Clamp(p.Y, s.Y0 + 24 * k, s.Y1 - 24 * k));
        Shape(s, "CircleHollow", q, 30 * k, 30 * k, tone);
        if (q == p)
        {
            Shape(s, "SquareSimple", p - new Vector2D(26 * k, 0), 20 * k, 3 * k, tone);
            Shape(s, "SquareSimple", p + new Vector2D(26 * k, 0), 20 * k, 3 * k, tone);
        }
    }
    if (numbers) Readout(s, tone);
    for (int i = 0; i < s.Panes.Count; i++) s.Panes[i].F.Dispose();
}

Color Tone(int risk) { return risk == 0 ? green : risk == 1 ? yellow : red; }

// 2: this ground reaches into the flight path, 1: it comes close, 0: well below
int Risk(Vector3D ground)
{
    var ship = ToMap(center); double dx = ground.X - ship.X, dy = ground.Y - ship.Y;
    double level = Math.Sqrt(Math.Max(0, speed * speed - sink * sink)), far = Math.Sqrt(dx * dx + dy * dy);
    double path = ship.Z - Extent(up) - (sink > 0 && level > 5 ? far * sink / level : 0);
    double room = Margin * MathHelper.Clamp(speed / 30, 0, 1), clear = path - ground.Z;
    return clear < room ? 2 : clear < room * 2 ? 1 : 0;
}

// The ground as a wire grid, nearest squares first so that hills hide what is behind them
void Ground(Canvas s, Vector3D from)
{
    var ship = ToMap(from); int i0 = Round(ship.X), j0 = Round(ship.Y), rings = (int)(ScanRange / Cell);
    stamp++; seen.Clear();
    for (int b = 0; b < skyline.Length; b++) skyline[b] = -10;
    var east = Vector3D.Normalize(Vector3D.Reject(mapX, up)); var north = Vector3D.Cross(up, east);
    for (int r = 0; r <= rings; r++)
        for (int e = 0; e < Math.Max(1, r * 8); e++)
        {
            // walk around the square ring
            int a = r == 0 ? 0 : e % (r * 2) - r, side = r == 0 ? 0 : e / (r * 2);
            int i = i0 + (side == 0 ? a : side == 1 ? r : side == 2 ? -a : -r), j = j0 + (side == 0 ? -r : side == 1 ? a : side == 2 ? r : -a);
            Node n; if (!map.TryGetValue(Key(i, j), out n) || n.W < 0.3) continue;
            var dir = FromMap(i * Cell, j * Cell, n.H) - from;
            double x = dir.Dot(east), y = dir.Dot(north), flat = Math.Max(1, Math.Sqrt(x * x + y * y)), rise = dir.Dot(up) / flat;
            if (flat > ScanRange * 1.05) continue;
            int bin = (int)((Math.Atan2(y, x) / Math.PI + 1) * 36), wide = (int)Math.Min(8, Cell * 5 / flat);
            bool hidden = rise < skyline[(bin + 72) % 72] - 0.015;
            for (int b = bin - wide; b <= bin + wide; b++) { int c = (b + 72) % 72; if (rise > skyline[c]) skyline[c] = rise; }
            if (hidden || !Project(s, dir, out n.P)) continue;
            n.Stamp = stamp; n.Fade = 1 - 0.65 * flat / ScanRange; n.Risk = Risk(new Vector3D(i * Cell, j * Cell, n.H));
            seen.Add(Key(i, j));
        }
    for (int k = 0; k < seen.Count; k++)
    {
        if (Runtime.CurrentInstructionCount > Runtime.MaxInstructionCount * 0.6) return;    // never let the game stop the script
        int i = (int)(seen[k] >> 32), j = (int)seen[k]; var n = map[seen[k]];
        Wire(s, n, i + 1, j); Wire(s, n, i, j + 1);
    }
}

void Wire(Canvas s, Node a, int i, int j)
{
    Node b; if (!map.TryGetValue(Key(i, j), out b) || b.Stamp != stamp) return;
    int risk = Math.Max(a.Risk, b.Risk);
    Line(s, a.P, b.P, (risk == 2 ? 3 : 2) * s.K, Color.Multiply(Tone(risk), (float)(risk == 0 ? (a.Fade + b.Fade) * 0.35 : (a.Fade + b.Fade) / 2)));
}

void Readout(Canvas s, Color tone)
{
    double k = s.K, l = s.BoxX - 242 * k, r = s.BoxX + 242 * k, x = s.BoxX, top = s.BoxY - 242 * k, low = s.BoxY + 194 * k;
    Text(s, "SPEED", l, top, 0.65, faint, TextAlignment.LEFT);
    Text(s, speed.ToString("0") + " m/s", l, top + 16 * k, 1.1, green, TextAlignment.LEFT);
    if (hasAlt)
    {
        var c = alt < LowAltitude ? yellow : green;
        Text(s, "ALTITUDE", r, top, 0.65, faint, TextAlignment.RIGHT);
        Text(s, Meters(alt), r, top + 16 * k, 1.1, c, TextAlignment.RIGHT);
        Text(s, (sink > 0.5 ? "down " : sink < -0.5 ? "up " : "level ") + Math.Abs(sink).ToString("0"), r, top + 48 * k, 0.65, c, TextAlignment.RIGHT);
    }
    Text(s, "TO STOP", l, low, 0.65, faint, TextAlignment.LEFT);
    Text(s, stop > 20000 ? "NO BRAKES" : Meters(stop), l, low + 16 * k, 1.1, stop > 20000 ? red : green, TextAlignment.LEFT);
    if (gap < double.MaxValue)
    {
        Text(s, "TO IMPACT", r, low, 0.65, faint, TextAlignment.RIGHT);
        Text(s, Meters(gap), r, low + 16 * k, 1.1, tone, TextAlignment.RIGHT);
    }
    if (level == 1) Text(s, "CAUTION", x, s.BoxY - 154 * k, 1.4, yellow, TextAlignment.CENTER);
    else if (level > 1 && now % 0.5 < 0.35) Text(s, level == 2 ? "BRAKE" : gravity ? "PULL UP" : "TURN AWAY", x, s.BoxY - 154 * k, 2.4, red, TextAlignment.CENTER);
    if (cams.Count == 0) Text(s, "NO CAMERA", x, s.BoxY + 154 * k, 0.9, yellow, TextAlignment.CENTER);
    else if (blind) Text(s, "NO CAMERA SEES YOUR PATH", x, s.BoxY + 154 * k, 0.9, yellow, TextAlignment.CENTER);
    if (!ctrl.DampenersOverride) Text(s, "DAMPENERS OFF", x, s.BoxY + 184 * k, 0.8, yellow, TextAlignment.CENTER);
}

string Meters(double x) { return x >= 1000 ? (x / 1000).ToString("0.0") + " km" : x.ToString("0") + " m"; }

// A line of equal pitch; half = its half width in radians
void Rung(Canvas s, Vector3D ahead, Vector3D side, double pitch, double half, double thick, Color c)
{
    Vector2D a, b; var d = ahead * Math.Cos(pitch) + up * Math.Sin(pitch); var w = side * Math.Tan(half);
    if (Project(s, d - w, out a) && Project(s, d + w, out b)) Line(s, a, b, thick, c);
}

void Line(Canvas s, Vector2D a, Vector2D b, double thick, Color c)
{
    var l = b - a; double len = l.Length();
    Put(s, SpriteType.TEXTURE, "SquareSimple", (a + b) / 2, Math.Abs(l.X) / 2 + thick, Math.Abs(l.Y) / 2 + thick, len, thick, c, TextAlignment.CENTER, Math.Atan2(l.Y, l.X));
}

void Shape(Canvas s, string name, Vector2D p, double w, double h, Color c)
{
    Put(s, SpriteType.TEXTURE, name, p, w / 2, h / 2, w, h, c, TextAlignment.CENTER, 0);
}

void Text(Canvas s, string text, double x, double y, double scale, Color c, TextAlignment align)
{
    double unit = scale * s.K;
    Put(s, SpriteType.TEXT, text, new Vector2D(x, y), text.Length * 20 * unit, 32 * unit, 0, 0, c, align, unit);
}

// Adds a sprite to every pane it touches; each pane cuts off what sticks out, so it runs on across the seams
void Put(Canvas s, SpriteType type, string data, Vector2D p, double rx, double ry, double w, double h, Color c, TextAlignment align, double turn)
{
    if (p.X + rx < s.X0 || p.X - rx > s.X1 || p.Y + ry < s.Y0 || p.Y - ry > s.Y1) return;
    int c0 = (int)Math.Max(0, (p.X - rx - s.X0) / s.W), c1 = (int)Math.Min(s.At.GetLength(0) - 1, (p.X + rx - s.X0) / s.W);
    int r0 = (int)Math.Max(0, (p.Y - ry - s.Y0) / s.H), r1 = (int)Math.Min(s.At.GetLength(1) - 1, (p.Y + ry - s.Y0) / s.H);
    for (int i = c0; i <= c1; i++)
        for (int j = r0; j <= r1; j++)
        {
            var n = s.At[i, j]; if (n == null) continue;
            var at = new Vector2((float)((p.X - n.X) * n.Ppm), (float)((p.Y - n.Y) * n.Ppm)) + n.Size / 2 + n.Origin;
            if (type == SpriteType.TEXT) n.F.Add(new MySprite(type, data, at, null, c, "White", align, (float)(turn * n.Ppm)));
            else n.F.Add(new MySprite(type, data, at, new Vector2((float)(w * n.Ppm), (float)(h * n.Ppm)), c, null, align, (float)turn));
        }
}
