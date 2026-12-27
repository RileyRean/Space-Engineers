// Sector Map for a programmable block. Paste this whole file into the block.
//
// 1. Put [MAP] into the name of an LCD panel or a cockpit. [MAP:1] uses the second screen of a cockpit.
//    Without such a block the map shows on the programmable block itself.
// 2. Put the programmable block on the toolbar of the cockpit, "Run", with one of these arguments:
//    next, prev   the territory
//    down, up     a place in the territory
//    here         back to the territory you are in
//    go, stop     start or end the course. "go" needs a Remote Control and thrusters in all directions.
// 3. Paste your GPS points into the Custom Data of this block, one on each line.

// ------------------------------------------------------------ change these if you like
const string Tag = "[MAP", Channel = "SectorMap";
// Territories clockwise from the bottom. The last one is the ring around the centre.
static readonly string[] names = { "Rust Field", "The Quiet Edge", "Ship Graveyard", "Broken Moon", "Iron Gate", "Ashen Nebula", "Glass Sea", "Ice Belt", "Ashen Wreath" };
static readonly int[] levels = { 2, 1, 5, 7, 8, 6, 4, 3, 9 };
const string CenterName = "Light Devourer";
// ------------------------------------------------------------

const string Help = @"; Sector Map. One entry on each line:
; GPS:Ore:1000:2000:3000:#FF75C9F1:
; station GPS:Base:1000:2000:3000:
; ship GPS:Miner:1000:2000:3000:
; enemy GPS:Pirates:1000:2000:3000:
; planet 60 GPS:My Planet:0:0:0:      (60 is the radius in km)
; system none      if this world does not use the planets of the Star System
; quiet            do not send the place of this ship to other maps
";

const double CX = 860, CY = 520, RX = 560, RY = 456, Tilt = 95, Inner = 0.355, Core = 0.14, FirstEdge = 77.5, Slice = 45, Smallest = 200000;
const int Wreath = 8, Planet = 0, Station = 1, Ship = 2, Enemy = 3, Point = 4;
const double Rad = Math.PI / 180;

class Place
{
    public int Kind, Sector;
    public string Id, Name;
    public Vector3D At;
    public double Radius, Size;
    public Color Tint;
    public Vector2D Raw, Spot;
    public int Age;
}
class Group { public List<Place> Places = new List<Place>(); public Vector2D Raw, Spot; public int Sector; }
struct Body { public Vector2D At; public double Size; }
struct Strip { public double Y, Left, Right; }

static readonly Color night = new Color(4, 5, 9), white = new Color(238, 242, 246), soft = new Color(150, 160, 172), faint = new Color(66, 74, 84),
    amber = new Color(255, 158, 66), red = new Color(255, 78, 54), blue = new Color(130, 205, 255);
static readonly Color[] nebula =
{
    new Color(92, 62, 48), new Color(40, 86, 140), new Color(78, 96, 92), new Color(66, 62, 124), new Color(136, 32, 26),
    new Color(124, 58, 128), new Color(16, 122, 104), new Color(48, 108, 158)
};
static readonly double[] labelAt = { 0.70, 0.68, 0.66, 0.66, 0.62, 0.70, 0.68, 0.68, 0.25 }, labelTurn = { 100, 145, 190, 235, 279, 318, 8, 55, 90 };

readonly List<Place> known = new List<Place>(), learned = new List<Place>(), written = new List<Place>(), planets = new List<Place>(), marks = new List<Place>();
readonly Dictionary<long, Place> heard = new Dictionary<long, Place>();
readonly List<Group> groups = new List<Group>();
readonly List<Body> bodies = new List<Body>();
readonly List<Place> list = new List<Place>();
readonly List<Strip> strips = new List<Strip>();
readonly List<IMyTextSurface> screens = new List<IMyTextSurface>();
readonly List<IMyTerminalBlock> blocks = new List<IMyTerminalBlock>();
readonly HashSet<string> ids = new HashSet<string>();
readonly StringBuilder text = new StringBuilder();
readonly IMyBroadcastListener radio;
IMyRemoteControl pilot;
IMyShipController seat;
Vector3D center, me;
Vector2D mySpot;
double reach = Smallest;
int sector, mySector, tick, spoken, drawn, stripsOf = -1;
bool quiet, system = true, flip;
string chosen, data, problem = "", message = "";
// The course: the place it leads to and the point where the ship stops.
string goalId, goalName;
Vector3D goal;

// The frame that is being drawn: its corner, the size of a map pixel and of the letters.
List<MySprite> frame = new List<MySprite>();
IMyTextSurface screen;
Vector2 corner;
double unit, letter;

public Program()
{
    // The planets of the game's Star System.
    Known("Earthlike", 60, 0.5, 0.5, 0.5, 70, 124, 178);
    Known("Moon", 9.5, 16384.5, 136384.5, -113615.5, 158, 156, 150);
    Known("Mars", 60, 1031072.5, 131072.5, 1631072.5, 196, 106, 70);
    Known("Europa", 9.5, 916384.5, 16384.5, 1616384.5, 200, 220, 234);
    Known("Alien", 60, 131072.5, 131072.5, 5731072.5, 158, 104, 172);
    Known("Titan", 9.5, 36384.5, 226384.5, 5796384.5, 182, 156, 100);
    Known("Triton", 40.1, -284463.5, -2434463.5, 365536.5, 120, 200, 194);
    Known("Pertam", 30, -3967231.5, -32231.5, -767231.5, 188, 134, 84);
    Load();
    radio = IGC.RegisterBroadcastListener(Channel);
    if (Me.CustomData.Trim() == "") Me.CustomData = Help;
    Find();
    Update();
    if (chosen == null && goalId == null) sector = mySector;
    Pick(0);
    Runtime.UpdateFrequency = UpdateFrequency.Update100;
    Draw();
}

public void Save()
{
    text.Clear().Append("sector|").Append(sector).Append('\n');
    foreach (var p in learned) Line("planet", p.Name, (long)p.Radius + "", p.At);
    if (goalId != null) Line("goal", goalName, goalId, goal);
    Storage = text.ToString();
}

// Whole metres are exact enough and look the same in every language of the system.
void Line(string kind, string name, string extra, Vector3D at)
{
    text.Append(kind).Append('|').Append(name.Replace('|', ' ')).Append('|').Append(extra.Replace('|', ' ')).Append('|')
        .Append((long)at.X).Append('|').Append((long)at.Y).Append('|').Append((long)at.Z).Append('\n');
}

void Load()
{
    foreach (var line in Storage.Split('\n'))
    {
        var w = line.Split('|');
        long x, y, z, r;
        int s;
        if (w[0] == "sector" && w.Length > 1 && int.TryParse(w[1], out s)) sector = Math.Max(0, Math.Min(8, s));
        if (w.Length < 6 || !long.TryParse(w[3], out x) || !long.TryParse(w[4], out y) || !long.TryParse(w[5], out z)) continue;
        if (w[0] == "planet" && long.TryParse(w[2], out r)) learned.Add(World(w[1], r, new Vector3D(x, y, z), soft));
        if (w[0] == "goal") { goalName = w[1]; goalId = w[2]; goal = new Vector3D(x, y, z); }
    }
}

void Known(string name, double km, double x, double y, double z, int r, int g, int b)
{
    known.Add(World(name, km * 1000, new Vector3D(x, y, z), new Color(r, g, b)));
}

static Place World(string name, double radius, Vector3D at, Color tint)
{
    return new Place { Kind = Planet, Id = "planet " + name, Name = name, Radius = radius, At = at, Tint = tint, Size = 38 + 26 * Math.Min(1.2, Math.Sqrt(radius / 60000)) };
}

public void Main(string argument, UpdateType source)
{
    argument = argument.Trim().ToLower();
    bool command = argument != "";
    if (!command && source == UpdateType.Once) { Screens(); return; }
    if (command) { message = ""; spoken = tick; }
    else tick++;
    // After about ten seconds the course is worth more than the last answer.
    if (tick - spoken > 6) message = "";
    if (tick % 6 == 0 && !command) Find();
    if (!command) Radio();
    Update();
    switch (argument)
    {
        case "": break;
        case "next": Turn(1); break;
        case "prev": Turn(8); break;
        case "down": Pick(1); break;
        case "up": Pick(-1); break;
        case "here": sector = mySector; chosen = null; break;
        case "go": Go(); break;
        case "stop": Stop(); break;
        default: message = "Unknown: " + argument; break;
    }
    Arrive();
    Pick(0);
    // Changes travel to all players near the screen, so the map is drawn only every five seconds.
    if (command || tick % 3 == 0) Draw();
    Report();
}

void Turn(int by) { sector = (sector + by) % 9; chosen = null; }

// Moves through the list of the territory. Above the first place is the territory itself.
void Pick(int by)
{
    list.Clear();
    foreach (var p in planets) if (p.Sector == sector) list.Add(p);
    foreach (var g in groups) if (g.Sector == sector) list.AddRange(g.Places);
    list.Sort((a, b) => Vector3D.DistanceSquared(a.At, me).CompareTo(Vector3D.DistanceSquared(b.At, me)));
    int at = list.FindIndex(p => p.Id == chosen);
    int next = Math.Max(-1, Math.Min(list.Count - 1, at + by));
    chosen = next < 0 ? null : list[next].Id;
}

Place Chosen() { return list.Find(p => p.Id == chosen); }

// ------------------------------------------------------------ the course

void Go()
{
    var p = Chosen();
    var target = p == null ? Middle(sector) : p.At;
    double away = Vector3D.Distance(target, me), stop = 0;
    // Stay in space above a planet and do not fly into a station.
    if (p != null && p.Kind == Planet) stop = p.Radius * 2;
    else if (p != null && p.Kind != Point) stop = 500;
    if (away < stop + 50) { message = "You are already there"; return; }
    target += (me - target) / away * stop;
    foreach (var w in planets)
    {
        if (Beside(w.At, target) > w.Radius * 0.98) continue;
        message = w.Name + " is in the way";
        return;
    }
    goal = target;
    goalId = p == null ? "sector " + sector : p.Id;
    goalName = p == null ? names[sector] : p.Name;
    if (pilot == null || pilot.Closed) { message = "Course set. No Remote Control to fly it"; return; }
    pilot.SetAutoPilotEnabled(false);
    pilot.ClearWaypoints();
    pilot.AddWaypoint(goal, goalName);
    pilot.FlightMode = FlightMode.OneWay;
    pilot.SetCollisionAvoidance(true);
    pilot.SetAutoPilotEnabled(true);
    message = "Course set";
}

void Stop()
{
    // Leave an autopilot alone that somebody else has started.
    if (goalId != null && pilot != null && !pilot.Closed)
    {
        pilot.SetAutoPilotEnabled(false);
        pilot.ClearWaypoints();
    }
    message = goalId == null ? "There is no course" : "Course ended";
    goalId = null;
}

void Arrive()
{
    if (goalId == null || Vector3D.DistanceSquared(goal, me) > 1e4 || pilot != null && !pilot.Closed && pilot.IsAutoPilotEnabled) return;
    message = "You have reached " + goalName;
    spoken = tick;
    goalId = null;
}

// The shortest distance between a point and the straight way to the target.
double Beside(Vector3D at, Vector3D target)
{
    var way = target - me;
    double share = Math.Max(0, Math.Min(1, Vector3D.Dot(at - me, way) / Math.Max(1, way.LengthSquared())));
    return Vector3D.Distance(at, me + way * share);
}

// ------------------------------------------------------------ what the map knows

void Find()
{
    screens.Clear();
    GridTerminalSystem.GetBlocksOfType(blocks, b => b.IsSameConstructAs(Me) && b.CustomName.Contains(Tag));
    foreach (var b in blocks)
    {
        var panel = b as IMyTextSurface;
        var many = b as IMyTextSurfaceProvider;
        int from = b.CustomName.IndexOf(Tag) + Tag.Length, to = b.CustomName.IndexOf(']', from), index = 0;
        if (to < 0) continue;
        if (to > from) int.TryParse(b.CustomName.Substring(from + 1, to - from - 1), out index);
        if (panel == null && many != null && index >= 0 && index < many.SurfaceCount) panel = many.GetSurface(index);
        if (panel != null) screens.Add(panel);
    }
    if (screens.Count == 0 && Me.SurfaceCount > 0) screens.Add(Me.GetSurface(0));
    foreach (var s in screens)
    {
        s.ContentType = ContentType.SCRIPT;
        s.Script = "";
        s.ScriptBackgroundColor = night;
    }
    pilot = null;
    seat = null;
    GridTerminalSystem.GetBlocksOfType<IMyShipController>(blocks, b => b.IsSameConstructAs(Me));
    foreach (var b in blocks)
    {
        if (pilot == null) pilot = b as IMyRemoteControl;
        if (seat == null) seat = b as IMyShipController;
    }
}

// Every map tells the others where it is. The antennas carry it.
void Radio()
{
    var grid = Me.CubeGrid;
    if (!quiet) IGC.SendBroadcastMessage(Channel, MyTuple.Create(grid.EntityId, grid.CustomName, Me.GetPosition(), grid.IsStatic));
    for (int i = 0; i < 50 && radio.HasPendingMessage; i++)
    {
        var letter = radio.AcceptMessage();
        if (!(letter.Data is MyTuple<long, string, Vector3D, bool>)) continue;
        var said = (MyTuple<long, string, Vector3D, bool>)letter.Data;
        if (said.Item1 == grid.EntityId || heard.Count >= 60 && !heard.ContainsKey(said.Item1)) continue;
        heard[said.Item1] = new Place { Kind = said.Item4 ? Station : Ship, Id = "signal " + said.Item1, Name = Short(said.Item2), At = said.Item3, Tint = blue, Age = tick };
    }
    // Forget a signal after about five minutes of silence.
    long old = 0;
    foreach (var h in heard) if (tick - h.Value.Age > 180) old = h.Key;
    if (old != 0) heard.Remove(old);
}

static string Short(string name)
{
    name = (name ?? "").Trim();
    return name == "" ? "Unnamed" : name.Length > 24 ? name.Substring(0, 22) + ".." : name;
}

void Update()
{
    me = Me.GetPosition();
    if (Me.CustomData != data) Read();
    planets.Clear();
    if (system) planets.AddRange(known);
    foreach (var p in written) if (p.Kind == Planet) planets.Add(p);
    Learn();
    Arrange();
}

// Gravity gives away the centre and the size of a planet that is not in any list.
void Learn()
{
    Vector3D at;
    double height;
    foreach (var p in learned) if (!Near(p.At)) planets.Add(p);
    if (seat == null || seat.Closed || !seat.TryGetPlanetPosition(out at) || Near(at)) return;
    if (!seat.TryGetPlanetElevation(MyPlanetElevation.Sealevel, out height)) return;
    var found = World("Planet " + (learned.Count + 1), Math.Max(1000, Vector3D.Distance(at, me) - height), at, soft);
    learned.Add(found);
    planets.Add(found);
}

bool Near(Vector3D at)
{
    foreach (var p in planets) if (Vector3D.DistanceSquared(p.At, at) < 2.5e9) return true;
    return false;
}

void Read()
{
    data = Me.CustomData;
    written.Clear();
    ids.Clear();
    system = true;
    quiet = false;
    problem = "";
    int count = 0;
    foreach (var raw in data.Split('\n'))
    {
        count++;
        var line = raw.Trim();
        if (line == "" || line[0] == ';' || !ids.Add(line)) continue;
        string low = line.ToLower();
        if (low == "quiet") { quiet = true; continue; }
        if (low == "system none") { system = false; continue; }
        int from = low.IndexOf("gps:");
        var w = from < 0 ? null : line.Substring(from).Split(':');
        double x, y, z, km = 0;
        if (w == null || w.Length < 5 || !Number(w[2], out x) || !Number(w[3], out y) || !Number(w[4], out z)) { problem = "Line " + count + " is not clear"; continue; }
        var kind = low.Substring(0, from).Trim();
        var at = new Vector3D(x, y, z);
        string name = Short(w[1]);
        if (kind.StartsWith("planet"))
        {
            if (!Number(kind.Substring(6), out km) || km <= 0) { problem = "Line " + count + ": the radius is missing"; continue; }
            var p = World(name, km * 1000, at, soft);
            p.Id += " " + count;
            written.Add(p);
            continue;
        }
        int type = kind == "" ? Point : kind == "station" ? Station : kind == "ship" ? Ship : kind == "enemy" ? Enemy : -1;
        if (type < 0) { problem = "Line " + count + ": unknown word " + kind; continue; }
        if (written.Count >= 150) { problem = "Only the first 150 places are shown"; break; }
        written.Add(new Place { Kind = type, Id = line, Name = name, At = at, Tint = type == Enemy ? red : type == Point ? white : blue });
    }
}

static bool Number(string word, out double value)
{
    return double.TryParse(word.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)
        && Math.Abs(value) < 1e12;
}

// ------------------------------------------------------------ the shape of the map
// The map looks at the X-Z plane of the world from above. Distances shrink towards the rim.

static double Flat(Vector3D v) { return Math.Sqrt(v.X * v.X + v.Z * v.Z); }

void Fit()
{
    center = Vector3D.Zero;
    double far = 0;
    foreach (var p in planets) center += p.At / planets.Count;
    foreach (var p in planets) far = Math.Max(far, Flat(p.At - center));
    if (far < Smallest / 4)
    {
        // A single planet would hide in the centre. Put it into The Quiet Edge instead.
        double turn = (FirstEdge + 1.5 * Slice) * Rad;
        center -= new Vector3D(Math.Cos(turn), 0, Math.Sin(turn)) * (Smallest * 0.4);
        far = Smallest * 0.75;
    }
    reach = far * 1.3;
}

Vector2D Map(Vector3D world)
{
    var v = world - center;
    return Spot(Math.Min(0.94, Math.Sqrt(Flat(v) / reach)), Math.Atan2(v.Z, v.X));
}

Vector3D Middle(int s)
{
    if (s == Wreath) return center;
    double turn = (FirstEdge + (s + 0.5) * Slice) * Rad;
    return center + new Vector3D(Math.Cos(turn), 0, Math.Sin(turn)) * (0.52 * 0.52 * reach);
}

static Vector2D Spot(double at, double turn)
{
    return new Vector2D(CX + RX * at * Math.Cos(turn), CY - Tilt * (1 - at) + RY * at * Math.Sin(turn));
}

// The share of the way to the rim and the territory, or -1 outside the rim.
static int Sector(double px, double py, out double share)
{
    const double k = Tilt / RY;
    double x = (px - CX) / RX, y = (py - CY) / RY + k;
    share = (Math.Sqrt(k * k * y * y + (1 - k * k) * (x * x + y * y)) - k * y) / (1 - k * k);
    if (share > 1) return -1;
    if (share < Inner) return Wreath;
    double turn = Math.Atan2(y - k * share, x) / Rad - FirstEdge;
    return Math.Min(7, (int)((turn - 360 * Math.Floor(turn / 360)) / Slice));
}

static int Sector(Vector2D p) { double share; return Math.Max(0, Sector(p.X, p.Y, out share)); }

void Arrange()
{
    Fit();
    bodies.Clear();
    groups.Clear();
    for (int i = 0; i < 9; i++) bodies.Add(new Body { At = Spot(labelAt[i], labelTurn[i] * Rad), Size = 54 });
    bodies.Add(new Body { At = Spot(0, 0), Size = 70 });
    foreach (var p in planets)
    {
        var raw = Map(p.At);
        p.Sector = Sector(raw);
        p.Spot = Seat(raw, p.Size / 2 + 6, p.Sector);
    }
    marks.Clear();
    foreach (var p in written) if (p.Kind != Planet) marks.Add(p);
    foreach (var h in heard) marks.Add(h.Value);
    foreach (var m in marks) { m.Raw = Map(m.At); m.Sector = Sector(m.Raw); }
    double near = 34;
    while (!Gather(near)) near *= 1.8;
    foreach (var g in groups) g.Spot = Seat(g.Raw, 40, g.Sector);
    var here = Map(me);
    mySector = Sector(here);
    mySpot = Seat(here, 18, mySector);
}

// Places of one kind that are too close to tell apart share a mark. Four kinds in nine territories always fit.
bool Gather(double near)
{
    groups.Clear();
    near *= near;
    foreach (var p in marks)
    {
        Group home = null;
        foreach (var g in groups)
            if (g.Sector == p.Sector && g.Places[0].Kind == p.Kind && Vector2D.DistanceSquared(g.Raw, p.Raw) < near) { home = g; break; }
        if (home == null)
        {
            if (groups.Count == 36) return false;
            home = new Group { Raw = p.Raw, Sector = p.Sector };
            groups.Add(home);
        }
        home.Places.Add(p);
    }
    return true;
}

// Puts a mark on the nearest free spot of the territory where it really is.
Vector2D Seat(Vector2D raw, double size, int home)
{
    var best = raw;
    double most = double.MinValue, share;
    for (int ring = 0; ring < 18 && most < 0; ring++)
        for (int i = 0; i < 12 && most < 0; i++)
        {
            double turn = (i + 0.5 * (ring % 2)) * Math.PI / 6;
            var spot = raw + new Vector2D(Math.Cos(turn), Math.Sin(turn)) * (ring * 22);
            if (ring > 0 && (Sector(spot.X, spot.Y, out share) != home || share > 0.95)) continue;
            double free = double.MaxValue;
            foreach (var b in bodies)
            {
                free = Math.Min(free, Vector2D.Distance(b.At, spot) - b.Size - size);
                if (free <= most) break;
            }
            if (free > most) { most = free; best = spot; }
            if (ring == 0) break;
        }
    bodies.Add(new Body { At = best, Size = size });
    return best;
}

// The selected territory as thin strips, because the screens have no shape like it.
void Cut()
{
    if (stripsOf == sector) return;
    stripsOf = sector;
    strips.Clear();
    double left = double.MaxValue, right = double.MinValue, top = double.MaxValue, low = double.MinValue;
    for (int i = 0; i <= 24; i++)
    {
        double turn = sector == Wreath ? i * 15 : FirstEdge + (sector + i / 24.0) * Slice;
        for (int j = 0; j < 2; j++)
        {
            var p = Spot(j == 0 ? Inner : 1, turn * Rad);
            if (sector == Wreath && j == 1) continue;
            left = Math.Min(left, p.X); right = Math.Max(right, p.X); top = Math.Min(top, p.Y); low = Math.Max(low, p.Y);
        }
    }
    for (double y = top + 4; y < low; y += 8)
    {
        double from = 0;
        bool before = false;
        for (double x = left - 1; x < right + 26; x += 25)
        {
            double share;
            bool inside = Sector(x, y, out share) == sector;
            if (inside == before) continue;
            double a = x - 25, b = x;
            for (int i = 0; i < 4; i++)
            {
                double m = (a + b) / 2;
                if (Sector(m, y, out share) == sector == before) a = m; else b = m;
            }
            if (inside) from = b; else strips.Add(new Strip { Y = y, Left = from, Right = a });
            before = inside;
        }
    }
}

// ------------------------------------------------------------ drawing

void Draw()
{
    Cut();
    // The game sends only the sprites that differ from the last picture, by their position in the list. A player who
    // comes later would miss the rest, so once a minute an empty sprite moves all of them by one.
    if (tick % 36 == 0) flip = !flip;
    drawn = 0;
    Screens();
}

// One run may not use more than 50,000 instructions. Screens that do not fit follow in the next run.
void Screens()
{
    for (; drawn < screens.Count; drawn++)
    {
        if (Runtime.CurrentInstructionCount > 30000) { Runtime.UpdateFrequency |= UpdateFrequency.Once; return; }
        var s = screens[drawn];
        screen = s;
        var size = s.SurfaceSize;
        corner = (s.TextureSize - size) / 2;
        frame.Clear();
        if (flip) frame.Add(new MySprite());
        bool wide = size.X > size.Y * 1.35f;
        float mapX = wide ? size.X * 0.69f : size.X, mapY = wide ? size.Y : size.Y * 0.79f;
        unit = Math.Min(mapX / 1180, mapY / 960);
        letter = Math.Max(9, Math.Min(mapX, mapY) * 0.031);
        corner += new Vector2((float)(mapX / 2 - CX * unit), (float)(mapY / 2 - CY * unit));
        DrawMap();
        corner = (s.TextureSize - size) / 2;
        unit = 1;
        if (wide) Panel(mapX, 0, size.X - mapX, size.Y, true);
        else Panel(0, mapY, size.X, size.Y - mapY, false);
        using (var f = s.DrawFrame()) f.AddRange(frame);
    }
}

void Picture(string name, double x, double y, double w, double h, Color color, double turn = 0)
{
    frame.Add(new MySprite(SpriteType.TEXTURE, name, corner + new Vector2((float)(x * unit), (float)(y * unit)),
        new Vector2((float)Math.Max(1, w * unit), (float)Math.Max(1, h * unit)), color, null, TextAlignment.CENTER, (float)turn));
}

// The size is in letters. The words shrink if they are wider than the room in pixels.
void Words(string words, double x, double y, double size, Color color, TextAlignment align = TextAlignment.CENTER, double room = 0)
{
    double scale = letter * size / 28.8;
    if (room > 0)
    {
        text.Clear().Append(words);
        double width = screen.MeasureStringInPixels(text, "White", (float)scale).X;
        if (width > room) scale *= room / width;
    }
    frame.Add(new MySprite(SpriteType.TEXT, words, corner + new Vector2((float)(x * unit), (float)(y * unit)), null, color, "White", align, (float)scale));
}

void Stroke(Vector2D a, Vector2D b, double width, Color color)
{
    var way = b - a;
    Picture("SquareSimple", (a.X + b.X) / 2, (a.Y + b.Y) / 2, way.Length(), width, color, Math.Atan2(way.Y, way.X));
}

// A filled ring. The next smaller one covers its inside, so two circles draw a thin line.
void Ring(double at, double width, Color line, Color fill)
{
    double y = CY - Tilt * (1 - at), w = RX * at * 2, h = RY * at * 2;
    Picture("Circle", CX, y, w + width, h + width, line);
    Picture("Circle", CX, y, w - width, h - width, fill);
}

void Edge(double at, double from, double to, Color color, double width)
{
    int count = Math.Max(6, (int)((to - from) / 4));
    var last = Spot(at, from * Rad);
    for (int i = 1; i <= count; i++)
    {
        var next = Spot(at, (from + (to - from) * i / count) * Rad);
        Stroke(last, next, width, color);
        last = next;
    }
}

void DrawMap()
{
    double hair = 1.2 / unit;
    var rim = new Color(140, 148, 156);
    for (int i = 0; i < 64; i++)
        Stroke(Spot(1, (FirstEdge + i * 5.625) * Rad), Spot(i % 4 == 0 ? 1.03 : 1.015, (FirstEdge + i * 5.625) * Rad), hair, soft);
    Ring(1, hair, rim, night);
    // The orbits, from the largest to the smallest.
    var orbits = new List<double>();
    foreach (var p in planets) { double share; Sector(p.Spot.X, p.Spot.Y, out share); if (orbits.Count < 20) orbits.Add(share); }
    orbits.Sort();
    for (int i = orbits.Count - 1; i >= 0; i--) if (orbits[i] > Inner) Ring(orbits[i], hair, new Color(40, 45, 52), night);
    // Colour times strength suits both ways in which the game may blend it.
    for (int i = 0; i < 8; i++)
    {
        var at = Spot(0.72, (FirstEdge + (i + 0.5) * Slice) * Rad);
        for (int j = 0; j < 7; j++) Picture("Circle", at.X, at.Y, 370 - j * 48, 300 - j * 40, nebula[i] * 0.085f);
    }
    for (int i = 0; i < 8; i++)
    {
        double turn = (FirstEdge + i * Slice) * Rad;
        Stroke(Spot(Inner, turn), Spot(1, turn), hair, new Color(48, 54, 62));
    }
    // The burning ring around the centre.
    Ring(Inner, hair, new Color(92, 60, 50), new Color(38, 13, 9));
    for (int j = 0; j < 7; j++)
    {
        double at = Inner - 0.02 - j * 0.022;
        Picture("Circle", CX, CY - Tilt * (1 - at), RX * at * 2, RY * at * 2, new Color(46 + j * 10, 16 + j * 3, 9 + j));
    }
    Ring(Core, hair, new Color(150, 60, 40), new Color(66, 14, 10));

    foreach (var s in strips) Picture("SquareSimple", (s.Left + s.Right) / 2, s.Y, s.Right - s.Left, 8, white * 0.13f);
    if (sector == Wreath) Edge(Inner, 0, 360, white, hair * 1.6);
    else
    {
        double a = FirstEdge + sector * Slice, b = a + Slice;
        Edge(1, a, b, white, hair * 1.6);
        Edge(Inner, a, b, white, hair * 1.6);
        Stroke(Spot(Inner, a * Rad), Spot(1, a * Rad), hair * 1.6, white);
        Stroke(Spot(Inner, b * Rad), Spot(1, b * Rad), hair * 1.6, white);
    }

    foreach (var p in planets)
    {
        double x = p.Spot.X, y = p.Spot.Y, d = p.Size;
        if (p.Id == chosen) Picture("CircleHollow", x, y, d + 22, d + 22, white);
        // The light comes from the upper left.
        Picture("Circle", x, y, d, d, Dim(p.Tint, 0.34));
        Picture("Circle", x - d * 0.05, y - d * 0.05, d * 0.88, d * 0.88, Dim(p.Tint, 0.62));
        Picture("Circle", x - d * 0.10, y - d * 0.10, d * 0.70, d * 0.70, Dim(p.Tint, 0.85));
        Picture("Circle", x - d * 0.15, y - d * 0.15, d * 0.44, d * 0.44, p.Tint);
        Words(p.Name, x, y + d / 2 + 1, 0.82, p.Id == chosen ? white : soft);
    }
    for (int i = 0; i < 9; i++)
    {
        var at = Spot(labelAt[i], labelTurn[i] * Rad);
        Words(names[i], at.X, at.Y - letter / unit, 1.08, white);
        Words("level " + levels[i], at.X, at.Y + 0.05 * letter / unit, 0.85, soft);
    }
    Emblem();
    foreach (var g in groups) Mark(g);
    Picture("CircleHollow", mySpot.X, mySpot.Y, 34, 34, white);
    Picture("Circle", mySpot.X, mySpot.Y, 12, 12, white);
    if (goalId != null) Target();
}

static Color Dim(Color c, double by) { return new Color((int)(c.R * by), (int)(c.G * by), (int)(c.B * by)); }

void Emblem()
{
    var at = Spot(0, 0);
    Picture("Circle", at.X, at.Y + 4, 46, 46, new Color(24, 8, 8));
    Picture("CircleHollow", at.X, at.Y + 4, 48, 48, red);
    double y = at.Y - 40;
    Picture("Triangle", at.X - 17, y - 14, 18, 36, red, -0.38);
    Picture("Triangle", at.X + 17, y - 14, 18, 36, red, 0.38);
    Picture("Triangle", at.X, y + 10, 50, 46, red, Math.PI);
    Picture("Triangle", at.X - 9, y + 1, 7, 13, night, 1.95);
    Picture("Triangle", at.X + 9, y + 1, 7, 13, night, -1.95);
    Words(CenterName, at.X, at.Y + 30, 1, white);
}

void Icon(int kind, double x, double y, double s, Color color)
{
    if (kind == Station || kind == Enemy)
    {
        Picture("CircleHollow", x, y, s * 1.3, s * 0.72, color);
        Picture("SquareSimple", x, y, s * 0.48, s * 0.8, night);
        Picture("SquareSimple", x, y, s * 0.26, s * 0.6, color);
        Picture("Triangle", x, y - s * 0.4, s * 0.26, s * 0.22, color);
        Picture("Triangle", x, y + s * 0.4, s * 0.26, s * 0.22, color, Math.PI);
    }
    else if (kind == Ship)
    {
        Picture("Triangle", x, y, s * 0.8, s, color);
        Picture("Triangle", x, y + s * 0.38, s * 0.42, s * 0.3, night);
    }
    else if (kind == Planet) Picture("Circle", x, y, s * 0.8, s * 0.8, color);
    else
    {
        // Two slim diamonds make a star.
        Picture("Triangle", x, y - s * 0.27, s * 0.26, s * 0.54, color);
        Picture("Triangle", x, y + s * 0.27, s * 0.26, s * 0.54, color, Math.PI);
        Picture("Triangle", x - s * 0.19, y, s * 0.26, s * 0.38, color, -Math.PI / 2);
        Picture("Triangle", x + s * 0.19, y, s * 0.26, s * 0.38, color, Math.PI / 2);
    }
}

void Mark(Group g)
{
    var p = g.Places[0];
    double x = g.Spot.X, y = g.Spot.Y;
    bool lit = false;
    foreach (var q in g.Places) if (q.Id == chosen) { lit = true; p = q; }
    if (lit) Picture("CircleHollow", x, y - 8, 66, 66, white);
    Picture("SquareSimple", x, y + 14, 1.5, 14, p.Tint);
    Picture("CircleHollow", x, y + 22, 24, 11, p.Tint);
    Icon(p.Kind, x, y - 9, 34, p.Tint);
    Words(g.Places.Count == 1 ? p.Name : p.Name + " +" + (g.Places.Count - 1), x, y + 27, 0.82, lit ? white : soft);
}

void Target()
{
    var at = Map(goal);
    foreach (var p in planets) if (p.Id == goalId) at = p.Spot;
    foreach (var g in groups) foreach (var p in g.Places) if (p.Id == goalId) at = g.Spot;
    Picture("CircleHollow", at.X, at.Y - 4, 76, 76, amber);
    Picture("Triangle", at.X, at.Y - 56, 26, 16, amber, Math.PI);
    Picture("Triangle", at.X, at.Y - 74, 26, 16, Dim(amber, 0.55), Math.PI);
}

static Color Danger(int level)
{
    return level <= 1 ? new Color(150, 226, 170) : level <= 3 ? new Color(247, 205, 128) : level <= 6 ? new Color(245, 158, 86) : new Color(255, 92, 66);
}

static string Units(double m)
{
    return m < 1000 ? m.ToString("0") + " m" : m < 100000 ? (m / 1000).ToString("0.0") + " km" : (m / 1000).ToString("0") + " km";
}

string Duration(double metres)
{
    double speed = pilot == null || pilot.Closed || pilot.SpeedLimit < 1 ? 100 : pilot.SpeedLimit;
    double minutes = metres / speed / 60;
    string time = minutes < 1 ? "under 1 min" : minutes < 60 ? minutes.ToString("0") + " min" : (int)(minutes / 60) + " h " + (int)(minutes % 60) + " min";
    return time + " at " + speed.ToString("0") + " m/s";
}

string Course()
{
    if (goalId == null) return "No course";
    return (pilot != null && !pilot.Closed && pilot.IsAutoPilotEnabled ? "Flying to " : "Course: ") + goalName + ", " + Units(Vector3D.Distance(goal, me));
}

void Panel(double x, double y, double w, double h, bool tall)
{
    double gap = letter * 0.8, l = letter;
    Picture("SquareSimple", x + w / 2, y + h / 2, w, h, new Color(10, 12, 16));
    if (tall) Picture("SquareSimple", x, y + h / 2, 1, h, faint); else Picture("SquareSimple", x + w / 2, y, w, 1, faint);
    var p = Chosen();
    double away = Vector3D.Distance(p == null ? Middle(sector) : p.At, me), left = x + gap, room = w - 2 * gap, right = x + w - gap;
    string title = p == null ? names[sector] : p.Name, kind = p == null ? "Territory" : new[] { "Planet", "Station", "Ship", "Enemy", "GPS point" }[p.Kind] + " in " + names[sector];
    string level = "Level " + levels[sector], state = message != "" ? message : Course();
    var tone = Danger(levels[sector]);
    if (!tall)
    {
        double half = room * 0.55;
        // The strip is low, so its letters follow its height.
        double keep = letter;
        letter = Math.Min(letter * 1.35, h / 5.6);
        l = letter;
        y += l * 0.35;
        Words(title, left, y, 1.45, white, TextAlignment.LEFT, half);
        Words(kind, left, y + l * 1.75, 0.95, soft, TextAlignment.LEFT, half);
        Words(level, right, y + l * 0.2, 1.1, tone, TextAlignment.RIGHT, room * 0.4);
        Words(list.Count + " known places", right, y + l * 1.75, 0.95, soft, TextAlignment.RIGHT, room * 0.4);
        Words(Units(away) + ", " + Duration(away), left, y + l * 2.9, 1, white, TextAlignment.LEFT, room);
        Words(state, left, y + l * 4.05, 1, goalId == null && message == "" ? soft : amber, TextAlignment.LEFT, room);
        letter = keep;
        return;
    }
    y += gap;
    Words(title, left, y, 1.6, white, TextAlignment.LEFT, room);
    Words(kind, left, y + l * 1.8, 1, soft, TextAlignment.LEFT, room);
    Picture("Circle", left + l * 0.3, y + l * 3.75, l * 0.55, l * 0.55, tone);
    Words(level, left + l, y + l * 3.15, 1.1, tone, TextAlignment.LEFT, room);
    Picture("SquareSimple", x + w / 2, y + l * 4.9, room, 1, faint);
    double row = l * 1.55, top = y + l * 5.3, end = y - gap + h - l * 5.6;
    int fit = Math.Max(1, (int)((end - top) / row)), at = list.FindIndex(q => q.Id == chosen);
    int first = Math.Max(0, Math.Min(list.Count - fit, at - fit / 2));
    if (list.Count == 0) Words("Nothing known here", left, top, 1, soft, TextAlignment.LEFT, room);
    for (int i = first; i < list.Count && i < first + fit; i++, top += row)
    {
        var q = list[i];
        if (i == at) Picture("SquareSimple", x + w / 2, top + row * 0.45, room + gap, row * 0.95, new Color(44, 50, 58));
        Icon(q.Kind, left + l * 0.45, top + row * 0.42, l, q.Tint);
        Words(q.Name, left + l * 1.5, top + l * 0.08, 1, i == at ? white : soft, TextAlignment.LEFT, room * 0.58);
        Words(Units(Vector3D.Distance(q.At, me)), right, top + l * 0.08, 0.95, soft, TextAlignment.RIGHT, room * 0.3);
    }
    y = y - gap + h - l * 5.1;
    Words("Distance", left, y, 1.05, soft, TextAlignment.LEFT, room * 0.4);
    Words(Units(away), right, y, 1.05, white, TextAlignment.RIGHT, room * 0.55);
    Words(Duration(away), right, y + l * 1.2, 0.9, soft, TextAlignment.RIGHT, room);
    bool set = goalId != null || message != "";
    Picture("SquareSimple", x + w / 2, y + l * 3.4, room, l * 1.7, set ? amber : new Color(30, 34, 40));
    Words(state, x + w / 2, y + l * 2.85, 1, set ? night : soft, TextAlignment.CENTER, room - gap);
}

void Report()
{
    Echo("Sector Map\nYou are in " + names[mySector] + "\n" + Course());
    if (message != "") Echo(message);
    if (problem != "") Echo("Custom Data: " + problem);
    foreach (var p in learned)
        if (system && planets.Contains(p)) { Echo("This world has a planet of its own. If it is not the Star System, write \"system none\" into the Custom Data."); break; }
    Echo("Screens: " + screens.Count + ", signals: " + heard.Count + ", Remote Control: " + (pilot == null ? "none" : "ready"));
}
