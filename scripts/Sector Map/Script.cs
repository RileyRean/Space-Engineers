// Sector Map for a programmable block. Paste this whole file into the block.
// In space it shows the planets and your places. In the gravity of a planet it shows the ground around the ship.
//
// 1. Put [MAP] into the name of an LCD panel or a cockpit. [MAP:1] uses the second screen of a cockpit.
//    Without such a block the map shows on the programmable block itself.
// 2. Put the programmable block on the toolbar of the cockpit, "Run", with one of these arguments:
//    down, up     the next or the previous place in the list, closest first
//    here         select nothing
//    go, stop     start or end the course. "go" needs a Remote Control and thrusters in all directions.
//    in, out      on a planet: show less or more of the ground
//    view         on a planet: change between the ground and the space map
//    follow NAME  on a drone: stay above the ship with this name, which also runs this script. "stop" ends it.
// 3. Paste your GPS points into the Custom Data of this block, one on each line.
// 4. The map of the ground needs a cockpit or a Remote Control. Put [MAP] into the name of cameras that look down:
//    they scan the ground around the ship. Without them the map knows only the ground the ship has crossed.

// ------------------------------------------------------------ change these if you like
const string Tag = "[MAP", Channel = "SectorMap";
// Half the width of the ground map in metres. "in" and "out" move through this list.
static readonly double[] zooms = { 100, 250, 500, 1000, 2500, 5000, 10000 };
// The picture of the ground has this many dots on each side. Fewer dots are less work for a server.
const int Dots = 100;
// The course on a planet stays this far above the highest ground the map knows on the way, and ends this far above the place.
const double Clearance = 300, Hover = 100;
// "follow" keeps the drone this far above the highest ground around the ship it follows.
const double Watch = 1500;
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

// The map is drawn in a square of 960 x 960.
const double Mid = 480, Rim = 430, Smallest = 200000;
const int Planet = 0, Station = 1, Ship = 2, Enemy = 3, Point = 4;
// The cameras measure Cells x Cells squares first, and then four times as many for the details.
const int Cells = 25, Fine = 50, Most = 6000, Few = 30;
// The layer with squares of 200 m.
const int Wide = 5;

class Place
{
    public int Kind;
    public string Id, Name;
    public Vector3D At;
    public double Radius, Size;
    public Color Tint;
    public Vector2D Raw, Spot;
    public int Age;
}
class Group { public List<Place> Places = new List<Place>(); public Vector2D Raw, Spot; }
struct Body { public Vector2D At; public double Size; }
// The heights that are known at one zoom, and the order in which they came.
struct Square { public float Mean, Peak; }
class Layer { public Dictionary<long, Square> Heights = new Dictionary<long, Square>(); public Queue<long> Order = new Queue<long>(); }

static readonly Color night = new Color(4, 5, 9), white = new Color(238, 242, 246), soft = new Color(150, 160, 172), faint = new Color(66, 74, 84),
    amber = new Color(255, 158, 66), red = new Color(255, 78, 54), blue = new Color(130, 205, 255), grid = new Color(30, 34, 40);
// The first of the 512 coloured squares in the Monospace font of the game. It is black.
const char Dark = '\uE100';
// The colours of the ground from the lowest to the highest.
static readonly Color[] slopes = { new Color(44, 72, 54), new Color(92, 116, 66), new Color(164, 146, 92), new Color(136, 100, 76), new Color(226, 228, 232) };

readonly List<Place> known = new List<Place>(), learned = new List<Place>(), written = new List<Place>(), planets = new List<Place>(), marks = new List<Place>();
readonly Dictionary<long, Place> heard = new Dictionary<long, Place>();
readonly List<Group> groups = new List<Group>();
readonly List<Body> bodies = new List<Body>();
readonly List<Place> list = new List<Place>();
readonly List<IMyTextSurface> screens = new List<IMyTextSurface>();
readonly List<IMyShipController> seats = new List<IMyShipController>();
readonly List<IMyCameraBlock> cameras = new List<IMyCameraBlock>();
readonly List<IMyTerminalBlock> blocks = new List<IMyTerminalBlock>();
readonly HashSet<string> ids = new HashSet<string>();
readonly StringBuilder text = new StringBuilder();
readonly IMyBroadcastListener radio, survey;
// The ground this ship has measured itself. Other maps get it over the antennas.
readonly List<Vector3D> points = new List<Vector3D>(), parcel = new List<Vector3D>();
int oldest, resend;
// The ship that this drone follows.
long followId;
string followName;
Vector3D heading;
IMyRemoteControl pilot;
IMyShipController seat;
Vector3D center, me;
Vector2D mySpot;
double reach = Smallest;
int tick, spoken, drawn;
bool quiet, system = true, flip;
string chosen, data, problem = "", message = "";
// The course: the place it leads to and the point where the ship stops.
string goalId, goalName;
Vector3D goal;

// The planet under the ship: its centre, its radius at sea level, the ship above the sea and above the ground.
bool landed, spaceView;
string world = "";
Vector3D core, up, north, east;
double round, sea, above;
int zoom = 3, aim, seen, details;
double lowest, highest, slope;
// Layer 0 is finer than the smallest zoom. Zoom z uses layer z + 1, and layer z for the details.
readonly Layer[] layers = new Layer[zooms.Length + 1];
readonly double[,] ground = new double[Cells, Cells], raw = new double[Cells, Cells], fine = new double[Fine, Fine], light = new double[Fine, Fine];
readonly bool[,] sure = new bool[Fine, Fine];
readonly StringBuilder dots = new StringBuilder();
string picture = "";
IEnumerator<bool> work, restore;
// The ground from the last save, until it is read.
string saved = "";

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
    for (int i = 0; i < layers.Length; i++) layers[i] = new Layer();
    Load();
    radio = IGC.RegisterBroadcastListener(Channel);
    survey = IGC.RegisterBroadcastListener(Channel + "Ground");
    if (Me.CustomData.Trim() == "") Me.CustomData = Help;
    Find();
    Update();
    Pick(0);
    Runtime.UpdateFrequency = UpdateFrequency.Update100;
    Draw();
}

public void Save()
{
    text.Clear().Append("zoom|").Append(zoom).Append('\n');
    foreach (var p in learned) Line("planet", p.Name, (long)p.Radius + "", p.At);
    if (goalId != null) Line("goal", goalName, goalId, goal);
    if (followId != 0) Line("follow", followName, followId + "", Vector3D.Zero);
    // The ground is read bit by bit after the start. If that is not finished, the old text is still the best one.
    if (restore != null) text.Append(saved);
    else SaveGround();
    Storage = text.ToString();
}

// One letter holds one height: Chinese letters are safe in the file of the world and there are enough of them.
static char Letter(float height) { return (char)(0x4E00 + Math.Max(0, Math.Min(20000, (int)Math.Round(height) + 5000))); }
static float Read(char letter) { return letter - 0x4E00 - 5000; }

// The squares of 200 m come first, then the rougher ones, then the finer ones, as far as one run can count them.
void SaveGround()
{
    if (layers[Wide].Order.Count == 0) return;
    text.Append("ground|").Append((long)core.X).Append('|').Append((long)core.Y).Append('|').Append((long)core.Z).Append('|').Append((long)round);
    foreach (int i in new[] { Wide, Wide + 1, Wide + 2, Wide - 1, Wide - 2 })
    {
        var cells = layers[i].Heights;
        var keys = new long[cells.Count];
        cells.Keys.CopyTo(keys, 0);
        Array.Sort(keys);
        long last = -2;
        text.Append('|').Append(i).Append(';');
        foreach (var key in keys)
        {
            if (Runtime.CurrentInstructionCount > 42000) break;
            // Neighbours need no number of their own.
            if (key != last + 1) text.Append(' ').Append(key).Append(':');
            var s = cells[key];
            text.Append(Letter(s.Mean)).Append(Letter(s.Peak));
            last = key;
        }
    }
    text.Append('\n');
}

IEnumerator<bool> Restore()
{
    var parts = saved.Split('|');
    long x, y, z, r;
    if (parts.Length < 6 || !long.TryParse(parts[1], out x) || !long.TryParse(parts[2], out y) || !long.TryParse(parts[3], out z) || !long.TryParse(parts[4], out r)) yield break;
    var at = new Vector3D(x, y, z);
    if (!landed) { core = at; round = Math.Max(1000, r); }
    for (int i = 5; i < parts.Length; i++)
    {
        int split = parts[i].IndexOf(';'), number;
        if (split < 1 || !int.TryParse(parts[i].Substring(0, split), out number) || number < 0 || number >= layers.Length) continue;
        var l = layers[number];
        foreach (var run in parts[i].Substring(split + 1).Split(' '))
        {
            long key;
            int from = run.IndexOf(':');
            if (from < 1 || !long.TryParse(run.Substring(0, from), out key)) continue;
            for (int j = from + 1; j + 1 < run.Length; j += 2, key++)
            {
                // The ship is on another planet now.
                if (Vector3D.DistanceSquared(at, core) > 1e6) yield break;
                if (l.Heights.ContainsKey(key) || l.Order.Count >= Most) continue;
                var s = new Square { Mean = Read(run[j]), Peak = Read(run[j + 1]) };
                l.Heights[key] = s;
                l.Order.Enqueue(key);
                // Other maps get the saved ground too.
                if (number == Wide && points.Count < 8000) points.Add(core + Middle(key, number) * (round + s.Mean));
                if (l.Order.Count % 16 == 0) yield return true;
            }
            yield return true;
        }
    }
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
        if (line.StartsWith("ground|")) { saved = line + "\n"; restore = Restore(); continue; }
        var w = line.Split('|');
        long x, y, z, r;
        int s;
        if (w[0] == "zoom" && w.Length > 1 && int.TryParse(w[1], out s)) zoom = Math.Max(0, Math.Min(zooms.Length - 1, s));
        if (w.Length < 6 || !long.TryParse(w[3], out x) || !long.TryParse(w[4], out y) || !long.TryParse(w[5], out z)) continue;
        if (w[0] == "planet" && long.TryParse(w[2], out r)) learned.Add(World(w[1], r, new Vector3D(x, y, z), soft));
        if (w[0] == "follow" && long.TryParse(w[2], out r)) { followId = r; followName = w[1]; }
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
    if (!command && source == UpdateType.Once) { Work(); return; }
    if (command) { message = ""; spoken = tick; }
    else tick++;
    // After about ten seconds the course is worth more than the last answer.
    if (tick - spoken > 6) message = "";
    if (tick % 6 == 0 && !command) Find();
    if (!command) Radio();
    Update();
    if (!command && landed) Scan();
    if (!command) Share();
    if (!command && followId != 0 && tick % 3 == 0) Follow();
    if (argument == "follow" || argument.StartsWith("follow ")) { Choose(argument.Substring(6).Trim()); argument = ""; }
    switch (argument)
    {
        case "": break;
        case "next": case "down": Pick(1); break;
        case "prev": case "up": Pick(-1); break;
        case "here": chosen = null; break;
        case "in": Zoom(-1); break;
        case "out": Zoom(1); break;
        case "view":
            if (landed) { spaceView = !spaceView; chosen = null; Arrange(); }
            else message = "You are in space";
            break;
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

bool Low() { return landed && !spaceView; }

void Zoom(int by)
{
    if (!Low()) { message = "Only for the ground"; return; }
    zoom = Math.Max(0, Math.Min(zooms.Length - 1, zoom + by));
    Arrange();
}

// Moves through the list of places. Above the first one nothing is selected.
void Pick(int by)
{
    list.Clear();
    if (!Low()) list.AddRange(planets);
    list.AddRange(marks);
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
    if (p == null) { message = "Select a place first"; return; }
    if (landed && p.Kind != Planet && Local(p.At)) { GoLow(p); return; }
    var target = p.At;
    double away = Vector3D.Distance(target, me), stop = 0;
    // Stay in space above a planet and do not fly into a station.
    if (p.Kind == Planet) stop = p.Radius * 2;
    else if (p.Kind != Point) stop = 500;
    if (away < stop + 50) { message = "You are already there"; return; }
    target += (me - target) / away * stop;
    foreach (var w in planets)
    {
        if (Beside(w.At, target) > w.Radius * 0.98) continue;
        message = w.Name + " is in the way";
        return;
    }
    followId = 0;
    if (!Aim(p, target)) return;
    pilot.AddWaypoint(goal, goalName);
    Fly();
    message = "Course set";
}

// Remembers the course. False if there is nothing that could fly it.
bool Aim(Place p, Vector3D target)
{
    goal = target;
    goalId = p.Id;
    goalName = p.Name;
    if (pilot == null || pilot.Closed) { message = "Course set. No Remote Control to fly it"; return false; }
    pilot.SetAutoPilotEnabled(false);
    pilot.ClearWaypoints();
    return true;
}

void Fly()
{
    pilot.FlightMode = FlightMode.OneWay;
    pilot.SetCollisionAvoidance(true);
    pilot.SetAutoPilotEnabled(true);
}

// On a planet the ship climbs, follows the curve of the planet and comes down above the place.
void GoLow(Place p)
{
    var there = Vector3D.Normalize(p.At - core);
    double turn = Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(up, there)))), length = turn * round;
    var side = there - up * Math.Cos(turn);
    side = side.LengthSquared() < 1e-12 ? Vector3D.CalculatePerpendicularVector(up) : Vector3D.Normalize(side);
    double end = Vector3D.Distance(p.At, core) - round, peak = Math.Max(sea - above, end), height;
    if (Height(there, 0, layers.Length, out height)) end = Math.Max(end, height);
    end += Hover;
    var target = core + there * (round + end);
    if (Vector3D.Distance(target, me) < 150) { message = "You are already there"; return; }
    int gaps = 0;
    for (int i = 0; i <= 60; i++)
    {
        double part = turn * i / 60;
        if (Peak(up * Math.Cos(part) + side * Math.Sin(part), out height)) peak = Math.Max(peak, height);
        else gaps++;
    }
    double cruise = round + Math.Max(peak + Clearance, sea);
    followId = 0;
    if (!Aim(p, target)) return;
    if (length > 200)
    {
        int legs = Math.Max(1, Math.Min(30, (int)Math.Ceiling(length / 2000)));
        for (int i = 0; i <= legs; i++)
        {
            double part = turn * i / legs;
            pilot.AddWaypoint(core + (up * Math.Cos(part) + side * Math.Sin(part)) * cruise, goalName + " " + (i + 1));
        }
    }
    pilot.AddWaypoint(goal, goalName);
    Fly();
    message = gaps > 6 ? "Course set. Unknown ground ahead!" : "Course set";
}

void Stop()
{
    // Leave an autopilot alone that somebody else has started.
    if ((goalId != null || followId != 0) && pilot != null && !pilot.Closed)
    {
        pilot.SetAutoPilotEnabled(false);
        pilot.ClearWaypoints();
    }
    message = followId != 0 ? "No longer following" : goalId == null ? "There is no course" : "Course ended";
    goalId = null;
    followId = 0;
}

// Without a name the drone follows the selected ship or the closest one.
void Choose(string name)
{
    long best = 0;
    double least = double.MaxValue;
    foreach (var h in heard)
    {
        string its = h.Value.Name.ToLower();
        if (name != "" && !its.Contains(name)) continue;
        double away = Vector3D.Distance(h.Value.At, me);
        // The exact name and the selected ship go first.
        if (name == "" ? h.Value.Id == chosen : its == name) away = -1;
        if (away < least) { least = away; best = h.Key; }
    }
    if (best == 0) { message = name == "" ? "No signal of another ship" : "No signal of " + name; return; }
    if (pilot == null || pilot.Closed) { message = "Following needs a Remote Control"; return; }
    goalId = null;
    followId = best;
    followName = heard[best].Name;
    heading = Vector3D.Zero;
    message = "Following " + followName;
    Follow();
}

// Keeps the drone above the ship. It flies in short legs, so that it follows the curve of the planet.
void Follow()
{
    Place ship;
    if (pilot == null || pilot.Closed) { message = "Following needs a Remote Control"; spoken = tick; return; }
    // Without a fresh signal the drone finishes its last leg and waits there.
    if (!heard.TryGetValue(followId, out ship) || tick - ship.Age > 12) { message = "No signal of " + followName; spoken = tick; return; }
    if (!landed || !Local(ship.At)) { message = "Follow works only on one planet"; spoken = tick; return; }
    var there = Vector3D.Normalize(ship.At - core);
    double turn = Math.Acos(Math.Max(-1, Math.Min(1, Vector3D.Dot(up, there)))), part = Math.Min(turn, 3000 / round), far = turn * round, height;
    var side = there - up * Math.Cos(turn);
    side = side.LengthSquared() < 1e-12 ? Vector3D.CalculatePerpendicularVector(up) : Vector3D.Normalize(side);
    double peak = sea - above;
    for (int i = 0; i <= 10; i++)
        if (Peak(up * Math.Cos(part * i / 10) + side * Math.Sin(part * i / 10), out height)) peak = Math.Max(peak, height);
    double cruise = Math.Max(peak + Watch, Vector3D.Distance(ship.At, core) - round + 500);
    // Climb first, then fly over.
    if (far > 200 && sea < cruise - 300) part = 0;
    var target = core + (up * Math.Cos(part) + side * Math.Sin(part)) * (round + cruise);
    double left = Vector3D.Distance(target, me);
    if (left < 150 || pilot.IsAutoPilotEnabled && Vector3D.Distance(target, heading) < Math.Max(150, left * 0.2)) return;
    heading = target;
    pilot.SetAutoPilotEnabled(false);
    pilot.ClearWaypoints();
    pilot.AddWaypoint(target, "Above " + followName);
    Fly();
}

// Sends what is new and, bit by bit, again what is old, for maps that were out of reach.
void Share()
{
    if (!quiet && landed && points.Count > 0)
    {
        for (int i = 0; i < 40 && i < points.Count; i++) parcel.Add(points[resend = (resend + 1) % points.Count]);
        IGC.SendBroadcastMessage(Channel + "Ground", ImmutableArray.CreateRange(parcel));
    }
    parcel.Clear();
    for (int i = 0; i < 6 && survey.HasPendingMessage; i++)
    {
        var letter = survey.AcceptMessage();
        if (!landed || !(letter.Data is ImmutableArray<Vector3D>)) continue;
        int count = 0;
        foreach (var at in (ImmutableArray<Vector3D>)letter.Data)
        {
            if (++count > 100 || Vector3D.Distance(at, core) < round * 0.5 || !Local(at)) continue;
            // What is new here goes on to others later.
            if (!layers[Wide - 1].Heights.ContainsKey(Key(Vector3D.Normalize(at - core), Wide - 1))) Keep(at);
            Note(at, 0);
        }
    }
}

void Measured(Vector3D at)
{
    parcel.Add(at);
    Keep(at);
}

void Keep(Vector3D at)
{
    if (points.Count < 8000) points.Add(at);
    else points[oldest = (oldest + 1) % points.Count] = at;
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
    GridTerminalSystem.GetBlocksOfType(seats, b => b.IsSameConstructAs(Me));
    foreach (var c in seats)
    {
        if (pilot == null) pilot = c as IMyRemoteControl;
        // The arrow of the ship follows the seat that somebody flies from, or else a cockpit.
        if (seat == null || c.IsUnderControl && !seat.IsUnderControl || c is IMyCockpit && !(seat is IMyCockpit) && !seat.IsUnderControl) seat = c;
    }
    cameras.Clear();
    GridTerminalSystem.GetBlocksOfType(cameras, b => b.IsSameConstructAs(Me) && b.CustomName.Contains(Tag));
    foreach (var c in cameras) c.EnableRaycast = true;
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
    Feel();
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

// ------------------------------------------------------------ the ground
// A script cannot read the ground of a planet. It measures it: straight below the ship, and with the rays of the cameras.

// Natural gravity tells a planet from space.
void Feel()
{
    Vector3D at;
    double height = 0;
    bool was = landed;
    landed = seat != null && !seat.Closed && seat.TryGetPlanetPosition(out at) && seat.TryGetPlanetElevation(MyPlanetElevation.Sealevel, out height);
    if (landed != was) { spaceView = false; chosen = null; }
    if (!landed) return;
    seat.TryGetPlanetPosition(out at);
    if (Vector3D.DistanceSquared(at, core) > 1e6) { points.Clear(); foreach (var l in layers) { l.Heights.Clear(); l.Order.Clear(); } }
    core = at;
    sea = height;
    up = Vector3D.Normalize(me - core);
    round = Math.Max(1000, Vector3D.Distance(me, core) - sea);
    // North is the direction of -Y in the world.
    north = -Vector3D.UnitY - up * -up.Y;
    north = north.LengthSquared() < 1e-6 ? Vector3D.CalculatePerpendicularVector(up) : Vector3D.Normalize(north);
    east = Vector3D.Cross(north, up);
    world = "Planet";
    double best = double.MaxValue;
    foreach (var p in planets)
    {
        double d = Vector3D.DistanceSquared(p.At, core);
        if (d < best) { best = d; world = p.Name; }
    }
    if (!seat.TryGetPlanetElevation(MyPlanetElevation.Surface, out height)) { above = Math.Max(0, sea); return; }
    above = height;
    var mass = seat.CenterOfMass;
    if (!layers[0].Heights.ContainsKey(Key(Vector3D.Normalize(mass - core), 0))) Measured(mass - Vector3D.Normalize(mass - core) * above);
    Note(mass, above);
}

bool Local(Vector3D at) { return Vector3D.Distance(at, core) < round * 1.5; }

// Remembers the ground that lies this far below a point.
void Note(Vector3D at, double below)
{
    var way = at - core;
    double far = way.Length();
    var height = (float)(far - below - round);
    way /= far;
    for (int i = 0; i < layers.Length; i++)
    {
        var l = layers[i];
        long key = Key(way, i);
        Square old;
        if (l.Heights.TryGetValue(key, out old))
        {
            // The map draws the mean. The course needs the highest point, so that no peak gets lost.
            l.Heights[key] = new Square { Mean = old.Mean + (height - old.Mean) * 0.25f, Peak = Math.Max(old.Peak, height) };
            continue;
        }
        if (l.Order.Count >= Most) l.Heights.Remove(l.Order.Dequeue());
        l.Heights[key] = new Square { Mean = height, Peak = height };
        l.Order.Enqueue(key);
    }
}

// The number of the square in which a direction from the centre of the planet lies. The planet is a cube with six faces here.
long Key(Vector3D way, int layer)
{
    double x = Math.Abs(way.X), y = Math.Abs(way.Y), z = Math.Abs(way.Z), a, b, top;
    long face;
    if (x >= y && x >= z) { face = way.X > 0 ? 0 : 1; top = x; a = way.Y; b = way.Z; }
    else if (y >= z) { face = way.Y > 0 ? 2 : 3; top = y; a = way.X; b = way.Z; }
    else { face = way.Z > 0 ? 4 : 5; top = z; a = way.X; b = way.Y; }
    double size = round / ((layer == 0 ? zooms[0] / 2 : zooms[layer - 1]) * 2 / Cells);
    return (face << 48) + ((long)Math.Floor(Math.Atan2(a, top) * size) + 1000000 << 24) + (long)Math.Floor(Math.Atan2(b, top) * size) + 1000000;
}

// The direction to the middle of a square, the way back from its number.
Vector3D Middle(long key, int layer)
{
    double size = round / ((layer == 0 ? zooms[0] / 2 : zooms[layer - 1]) * 2 / Cells);
    double a = Math.Tan(((key >> 24 & 0xFFFFFF) - 1000000 + 0.5) / size), b = Math.Tan(((key & 0xFFFFFF) - 1000000 + 0.5) / size);
    long face = key >> 48;
    double top = face % 2 == 0 ? 1 : -1;
    return Vector3D.Normalize(face < 2 ? new Vector3D(top, a, b) : face < 4 ? new Vector3D(a, top, b) : new Vector3D(a, b, top));
}

// The height above the sea, from the finest of these layers that knows it.
bool Height(Vector3D way, int layer, int last, out double height)
{
    Square found;
    for (; layer <= last && layer < layers.Length; layer++)
        if (layers[layer].Heights.TryGetValue(Key(way, layer), out found)) { height = found.Mean; return true; }
    height = 0;
    return false;
}

// The highest point that any layer knows around here.
bool Peak(Vector3D way, out double height)
{
    Square found;
    height = double.MinValue;
    for (int i = 0; i < layers.Length; i++)
        if (layers[i].Heights.TryGetValue(Key(way, i), out found)) height = Math.Max(height, found.Peak);
    return height > double.MinValue;
}

// The direction from the centre of the planet to a point of the map, in metres to the east and to the north.
Vector3D Way(double x, double y)
{
    double far = Math.Sqrt(x * x + y * y);
    if (far < 1e-3) return up;
    double turn = far / round;
    return up * Math.Cos(turn) + (east * x + north * y) * (Math.Sin(turn) / far);
}

// A ray costs its length, and a camera earns 2 km of it in a second. The rays go to squares that are still empty.
void Scan()
{
    double half = zooms[zoom], floor = sea - above;
    int rays = 0;
    foreach (var c in cameras)
    {
        if (c.Closed || !c.IsWorking) continue;
        var from = c.GetPosition();
        // First the whole map, then the details.
        for (int i = 0; i < 160 && rays < 40; i++)
        {
            int layer = i < 80 ? zoom + 1 : zoom;
            // Spreads the points evenly over the map.
            aim = (aim + 1) % 1000000;
            var way = Way((aim * 0.7548776662 % 1 * 2 - 1) * half, (aim * 0.5698402910 % 1 * 2 - 1) * half);
            if (layers[layer].Heights.ContainsKey(Key(way, layer))) continue;
            // A bit further than the ground should be, because it may lie lower.
            var to = from + (core + way * (round + floor) - from) * 1.2;
            if (!c.CanScan(to)) continue;
            rays++;
            var hit = c.Raycast(to);
            if (hit.Type == MyDetectedEntityType.Planet && hit.HitPosition.HasValue && Local(hit.HitPosition.Value)) { Note(hit.HitPosition.Value, 0); Measured(hit.HitPosition.Value); }
        }
    }
}

// Paints the picture of the ground in small steps, because one run may not use more than 50,000 instructions.
IEnumerator<bool> Paint()
{
    double half = zooms[zoom], step = half * 2 / Cells, height;
    int count = 0;
    for (int y = 0; y < Cells; y++)
    {
        for (int x = 0; x < Cells; x++)
        {
            bool found = Height(Way((x + 0.5) * step - half, half - (y + 0.5) * step), zoom + 1, zoom + 1, out height);
            raw[x, y] = found ? height : double.NaN;
            if (found) count++;
        }
        yield return true;
    }
    seen = count;
    for (int y = 0; y < Cells; y++)
    {
        for (int x = 0; x < Cells; x++)
        {
            ground[x, y] = raw[x, y];
            if (!double.IsNaN(raw[x, y]) || seen < Few) continue;
            // Close small gaps with the middle of the squares around them, or with the next rougher layer.
            int near;
            double mean = Around(raw, x, y, out near);
            if (near >= 3) ground[x, y] = mean;
            else if (Height(Way((x + 0.5) * step - half, half - (y + 0.5) * step), zoom + 2, zoom + 2, out height)) ground[x, y] = height;
        }
        yield return true;
    }
    // Details where they are known, and a smooth surface between the squares elsewhere.
    step = half * 2 / Fine;
    count = 0;
    double low = double.MaxValue, high = double.MinValue;
    for (int y = 0; y < Fine; y++)
    {
        for (int x = 0; x < Fine; x++)
        {
            bool found = Height(Way((x + 0.5) * step - half, half - (y + 0.5) * step), zoom, zoom, out height);
            if (found) count++;
            else height = Between(x, y);
            fine[x, y] = height;
            sure[x, y] = !double.IsNaN(height);
            if (!sure[x, y]) continue;
            low = Math.Min(low, height);
            high = Math.Max(high, height);
        }
        yield return true;
    }
    details = count;
    // The slope under the ship, for landing.
    int mid = Fine / 2;
    double right = At(fine, mid + 1, mid, double.NaN) - At(fine, mid - 1, mid, double.NaN), down = At(fine, mid, mid + 1, double.NaN) - At(fine, mid, mid - 1, double.NaN);
    slope = Math.Atan(Math.Sqrt(right * right + down * down) / (2 * step)) * 180 / Math.PI;
    lowest = low;
    highest = high;
    for (int y = 0; y < Fine; y++)
    {
        for (int x = 0; x < Fine; x++)
        {
            // The light comes from the north-west, the upper left.
            double h = fine[x, y];
            light[x, y] = 1;
            if (!sure[x, y]) continue;
            double rise = At(fine, x + 1, y, h) - At(fine, x - 1, y, h) + At(fine, x, y + 1, h) - At(fine, x, y - 1, h);
            light[x, y] = Math.Max(0.4, Math.Min(1.35, 0.9 + rise / step * 0.5));
        }
        yield return true;
    }
    double range = Math.Max(half * 0.06, high - low);
    dots.Clear();
    for (int y = 0; y < Dots; y++)
    {
        double v = Math.Max(0, Math.Min(Fine - 1.001, (y + 0.5) * Fine / Dots - 0.5));
        int b = (int)v, nextRow = (int)(v + 0.5);
        v -= b;
        for (int x = 0; x < Dots; x++)
        {
            double u = Math.Max(0, Math.Min(Fine - 1.001, (x + 0.5) * Fine / Dots - 0.5));
            int a = (int)u, near = (int)(u + 0.5);
            if (!sure[near, nextRow]) { dots.Append(Dark); continue; }
            u -= a;
            double h = fine[near, nextRow], shine = light[near, nextRow];
            if (sure[a, b] && sure[a + 1, b] && sure[a, b + 1] && sure[a + 1, b + 1])
            {
                h = (fine[a, b] * (1 - u) + fine[a + 1, b] * u) * (1 - v) + (fine[a, b + 1] * (1 - u) + fine[a + 1, b + 1] * u) * v;
                shine = (light[a, b] * (1 - u) + light[a + 1, b] * u) * (1 - v) + (light[a, b + 1] * (1 - u) + light[a + 1, b + 1] * u) * v;
            }
            double place = Math.Max(0, Math.Min(0.999, (h - lowest) / range)) * (slopes.Length - 1);
            int i = (int)place;
            place -= i;
            Color p = slopes[i], q = slopes[i + 1];
            // The font has eight steps of each colour.
            int red = Math.Min(7, (int)((p.R + (q.R - p.R) * place) * shine * 7 / 255 + 0.5));
            int green = Math.Min(7, (int)((p.G + (q.G - p.G) * place) * shine * 7 / 255 + 0.5));
            int blue = Math.Min(7, (int)((p.B + (q.B - p.B) * place) * shine * 7 / 255 + 0.5));
            dots.Append((char)(Dark + (red << 6) + (green << 3) + blue));
        }
        dots.Append('\n');
        yield return true;
    }
    picture = dots.ToString();
}

// The mean of the known squares around a square.
static double Around(double[,] from, int x, int y, out int count)
{
    double sum = 0;
    count = 0;
    for (int i = 0; i < 9; i++)
    {
        double v = At(from, x + i % 3 - 1, y + i / 3 - 1, double.NaN);
        if (!double.IsNaN(v)) { sum += v; count++; }
    }
    return count == 0 ? double.NaN : sum / count;
}

// The height of a detail on the smooth surface through the middles of the squares.
double Between(int x, int y)
{
    double u = (x + 0.5) * Cells / Fine - 0.5, v = (y + 0.5) * Cells / Fine - 0.5, h = ground[x * Cells / Fine, y * Cells / Fine];
    if (double.IsNaN(h)) return h;
    int a = (int)Math.Floor(u), b = (int)Math.Floor(v);
    u -= a;
    v -= b;
    return (At(ground, a, b, h) * (1 - u) + At(ground, a + 1, b, h) * u) * (1 - v) + (At(ground, a, b + 1, h) * (1 - u) + At(ground, a + 1, b + 1, h) * u) * v;
}

static double At(double[,] from, int x, int y, double other)
{
    if (x < 0 || y < 0 || x >= from.GetLength(0) || y >= from.GetLength(1)) return other;
    double v = from[x, y];
    return double.IsNaN(v) ? other : v;
}

// ------------------------------------------------------------ the shape of the map
// In space the map looks at the X-Z plane of the world from above, and distances shrink towards the rim.
// On a planet it looks down at the ground, with north at the top.

static double Flat(Vector3D v) { return Math.Sqrt(v.X * v.X + v.Z * v.Z); }

void Fit()
{
    center = Vector3D.Zero;
    double far = 0;
    foreach (var p in planets) center += p.At / planets.Count;
    foreach (var p in planets) far = Math.Max(far, Flat(p.At - center));
    if (far < Smallest / 4)
    {
        // A single planet gets the centre and room around it.
        far = Smallest * 0.75;
    }
    reach = far * 1.3;
}

Vector2D Map(Vector3D place)
{
    if (Low())
    {
        var way = Vector3D.Normalize(place - core);
        double x = Vector3D.Dot(way, east), y = Vector3D.Dot(way, north), flat = Math.Sqrt(x * x + y * y);
        if (flat < 1e-9) return new Vector2D(Mid, Mid);
        double far = Math.Atan2(flat, Vector3D.Dot(way, up)) * round / zooms[zoom] * Rim / flat;
        return new Vector2D(Mid + x * far, Mid - y * far);
    }
    var v = place - center;
    return Spot(Math.Min(0.96, Math.Sqrt(Flat(v) / reach)), Math.Atan2(v.Z, v.X));
}

static Vector2D Spot(double at, double turn)
{
    return new Vector2D(Mid + Rim * at * Math.Cos(turn), Mid + Rim * at * Math.Sin(turn));
}

static bool Inside(Vector2D p) { return Math.Abs(p.X - Mid) <= Rim && Math.Abs(p.Y - Mid) <= Rim; }

void Arrange()
{
    bool low = Low();
    Fit();
    bodies.Clear();
    // The distances on the circles keep their place.
    if (!low) for (int i = 1; i <= 4; i++) bodies.Add(new Body { At = Spot(i / 4.0, 2.6), Size = 24 });
    if (!low) foreach (var p in planets) p.Spot = Seat(Map(p.At), p.Size / 2 + 6);
    marks.Clear();
    foreach (var p in written) if (p.Kind != Planet && (!low || Local(p.At))) marks.Add(p);
    foreach (var h in heard) if (!low || Local(h.Value.At)) marks.Add(h.Value);
    foreach (var m in marks) m.Raw = Map(m.At);
    double near = 34;
    while (!Gather(near)) near *= 1.8;
    // On the ground the foot of a mark stands exactly on its place.
    foreach (var g in groups) g.Spot = low ? g.Raw - new Vector2D(0, 22) : Seat(g.Raw, 40);
    mySpot = low ? new Vector2D(Mid, Mid) : Seat(Map(me), 18);
}

// Places of one kind that are too close to tell apart share a mark.
bool Gather(double near)
{
    groups.Clear();
    near *= near;
    foreach (var p in marks)
    {
        if (Low() && !Inside(p.Raw)) continue;
        Group home = null;
        foreach (var g in groups)
            if (g.Places[0].Kind == p.Kind && Vector2D.DistanceSquared(g.Raw, p.Raw) < near) { home = g; break; }
        if (home == null)
        {
            if (groups.Count == 36) return false;
            home = new Group { Raw = p.Raw };
            groups.Add(home);
        }
        home.Places.Add(p);
    }
    return true;
}

// Puts a mark on the free spot closest to where it really is.
Vector2D Seat(Vector2D raw, double size)
{
    var best = raw;
    double most = double.MinValue;
    for (int ring = 0; ring < 18 && most < 0; ring++)
        for (int i = 0; i < 12 && most < 0; i++)
        {
            double turn = (i + 0.5 * (ring % 2)) * Math.PI / 6;
            var spot = raw + new Vector2D(Math.Cos(turn), Math.Sin(turn)) * (ring * 22);
            if (ring > 0 && Vector2D.Distance(spot, new Vector2D(Mid, Mid)) > Rim * 0.96) continue;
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

// ------------------------------------------------------------ drawing

void Draw()
{
    // The game sends only the sprites that differ from the last picture, by their position in the list. A player who
    // comes later would miss the rest, so once a minute an empty sprite moves all of them by one.
    if (tick % 36 == 0) flip = !flip;
    drawn = 0;
    work = Low() ? Paint() : null;
    Work();
}

void Work()
{
    while (restore != null)
    {
        if (Runtime.CurrentInstructionCount > 25000) { Runtime.UpdateFrequency |= UpdateFrequency.Once; return; }
        if (!restore.MoveNext()) { restore = null; saved = ""; }
    }
    while (work != null)
    {
        if (Runtime.CurrentInstructionCount > 25000) { Runtime.UpdateFrequency |= UpdateFrequency.Once; return; }
        if (!work.MoveNext()) work = null;
    }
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
        unit = Math.Min(mapX, mapY) / 960;
        letter = Math.Max(9, Math.Min(mapX, mapY) * 0.031);
        corner += new Vector2((float)(mapX / 2 - Mid * unit), (float)(mapY / 2 - Mid * unit));
        if (Low()) DrawGround(); else DrawMap();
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

void DrawMap()
{
    double hair = 1.2 / unit;
    // Circles around the middle of all planets, with their real distance.
    for (int i = 4; i > 0; i--)
    {
        double wide = Rim * i / 2.0;
        Picture("Circle", Mid, Mid, wide + hair, wide + hair, i == 4 ? soft : faint);
        Picture("Circle", Mid, Mid, wide - hair, wide - hair, night);
    }
    Stroke(Spot(1, 0), Spot(1, Math.PI), hair, grid);
    Stroke(Spot(1, Math.PI / 2), Spot(1, -Math.PI / 2), hair, grid);
    for (int i = 1; i <= 4; i++) { var at = Spot(i / 4.0, 2.6); Words(Units(reach * i * i / 16), at.X, at.Y - letter / unit * 0.4, 0.75, soft); }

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
    foreach (var g in groups) Mark(g);
    Picture("CircleHollow", mySpot.X, mySpot.Y, 34, 34, white);
    Picture("Circle", mySpot.X, mySpot.Y, 12, 12, white);
    if (goalId != null) Target();
}

void DrawGround()
{
    double hair = 1.2 / unit, half = zooms[zoom];
    // A letter of this font is 28.8 pixels wide and high at the scale 1.
    frame.Add(new MySprite(SpriteType.TEXT, picture, corner + new Vector2((float)((Mid - Rim) * unit), (float)((Mid - Rim) * unit)), null, white, "Monospace", TextAlignment.LEFT, (float)(Rim * 2 * unit / Dots / 28.8)));
    // Two frames show the scale.
    for (int i = 1; i <= 2; i++)
    {
        double r = Rim * i / 2;
        var a = new Vector2D(Mid - r, Mid - r); var b = new Vector2D(Mid + r, Mid - r); var c = new Vector2D(Mid + r, Mid + r); var d = new Vector2D(Mid - r, Mid + r);
        var line = i == 2 ? soft : faint;
        Stroke(a, b, hair, line); Stroke(b, c, hair, line); Stroke(c, d, hair, line); Stroke(d, a, hair, line);
        Words(Units(half * i / 2), Mid + r - 6, Mid - 2 - letter / unit * 0.5, 0.8, white, TextAlignment.RIGHT);
    }
    Words("N", Mid, Mid - Rim + 4, 1.2, white);
    if (goalId != null && Local(goal)) Stroke(mySpot, Edge(Map(goal)), hair * 2, amber);
    foreach (var g in groups) Mark(g);
    // A selected place outside the map shows as a ring on its edge.
    var p = Chosen();
    if (p != null && !Inside(p.Raw)) { var at = Edge(p.Raw); Picture("CircleHollow", at.X, at.Y, 40, 40, white); Icon(p.Kind, at.X, at.Y, 22, p.Tint); }
    if (goalId != null && Local(goal)) Target();
    Hint();
    if (seat == null) return;
    var nose = seat.WorldMatrix.Forward;
    double turn = Math.Atan2(Vector3D.Dot(nose, east), Vector3D.Dot(nose, north));
    Picture("Triangle", Mid, Mid, 34, 46, night, turn);
    Picture("Triangle", Mid, Mid, 24, 34, white, turn);
}

// Says on the map why it is still empty. A black line under the words keeps them readable.
void Hint()
{
    if (seen >= Cells * Cells / 4) return;
    string what, how;
    if (cameras.Count == 0) { what = "No camera scans the ground"; how = "Put " + Tag + "] into the name of a camera that looks down, or send a drone"; }
    else if (!cameras.Exists(c => !c.Closed && c.IsWorking)) { what = "The camera does not work"; how = "Check its power"; }
    else if (above < zooms[zoom] / 4) { what = "Too low to see much ground"; how = "Fly higher, up to " + Units(zooms[zoom]) + " above the ground"; }
    else { what = "Scanning the ground"; how = "This takes some minutes"; }
    double line = letter / unit, y = Mid + Rim * 0.62, room = Rim * 1.8 * unit;
    Picture("SquareSimple", Mid, y + line * 1.35, Rim * 1.9, line * 3.3, night);
    Words(what, Mid, y, 1.15, amber, TextAlignment.CENTER, room);
    Words(how, Mid, y + line * 1.45, 0.95, white, TextAlignment.CENTER, room);
}

// The point on the straight way from the ship where the map ends, or the point itself.
static Vector2D Edge(Vector2D p)
{
    double x = p.X - Mid, y = p.Y - Mid, over = Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)) / Rim);
    return new Vector2D(Mid + x / over, Mid + y / over);
}

static Color Dim(Color c, double by) { return new Color(Math.Min(255, (int)(c.R * by)), Math.Min(255, (int)(c.G * by)), Math.Min(255, (int)(c.B * by))); }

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
    var at = Low() ? Edge(Map(goal)) : Map(goal);
    if (!Low()) foreach (var p in planets) if (p.Id == goalId) at = p.Spot;
    foreach (var g in groups) foreach (var p in g.Places) if (p.Id == goalId) at = g.Spot;
    Picture("CircleHollow", at.X, at.Y - 4, 76, 76, amber);
    Picture("Triangle", at.X, at.Y - 56, 26, 16, amber, Math.PI);
    Picture("Triangle", at.X, at.Y - 74, 26, 16, Dim(amber, 0.55), Math.PI);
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
    if (followId != 0) return "Following " + followName;
    if (goalId == null) return "No course";
    return (pilot != null && !pilot.Closed && pilot.IsAutoPilotEnabled ? "Flying to " : "Course: ") + goalName + ", " + Units(Vector3D.Distance(goal, me));
}

void Panel(double x, double y, double w, double h, bool tall)
{
    double gap = letter * 0.8, l = letter;
    Picture("SquareSimple", x + w / 2, y + h / 2, w, h, new Color(10, 12, 16));
    if (tall) Picture("SquareSimple", x, y + h / 2, 1, h, faint); else Picture("SquareSimple", x + w / 2, y, w, 1, faint);
    var p = Chosen();
    bool low = Low();
    double away = p == null ? 0 : Vector3D.Distance(p.At, me), left = x + gap, room = w - 2 * gap, right = x + w - gap;
    string where = landed ? world : "Space", title = p == null ? where : p.Name;
    string kind = p != null ? new[] { "Planet", "Station", "Ship", "Enemy", "GPS point" }[p.Kind] : low ? "Ground map" : landed ? "Space map" : "You are in space";
    string state = message != "" ? message : Course(), count = list.Count + (list.Count == 1 ? " place" : " places");
    string scanned = seen < 6 ? "Not scanned" : seen < Cells * Cells * 3 / 4 ? "Scanned " + seen * 100 / (Cells * Cells) + " %" : "Details " + details * 100 / (Fine * Fine) + " %", heights = lowest > highest ? "unknown" : highest - lowest < 1 ? Signed(lowest) : Signed(lowest) + " to " + Signed(highest);
    string steep = double.IsNaN(slope) ? "unknown" : slope.ToString("0") + "°";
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
        Words(low ? Units(above) + " above ground" : count, right, y + l * 0.2, 1.1, white, TextAlignment.RIGHT, room * 0.42);
        Words(low ? scanned : landed ? "On " + world : "", right, y + l * 1.75, 0.95, soft, TextAlignment.RIGHT, room * 0.4);
        Words(p != null ? Units(away) + ", " + Duration(away) : low ? "Ground " + heights + ", slope " + steep : "Select a place with down", left, y + l * 2.9, 1, white, TextAlignment.LEFT, room);
        Words(state, left, y + l * 4.05, 1, goalId == null && message == "" ? soft : amber, TextAlignment.LEFT, room);
        letter = keep;
        return;
    }
    y += gap;
    Words(title, left, y, 1.6, white, TextAlignment.LEFT, room);
    Words(kind, left, y + l * 1.8, 1, soft, TextAlignment.LEFT, room);
    double row = l * 1.55, top = y + l * 3.3;
    if (low)
    {
        Fact("Above ground", Units(above), left, right, top);
        Fact("Above sea level", Units(sea), left, right, top + l * 1.25);
        Fact("Ground", heights, left, right, top + l * 2.5);
        Fact("Slope below", steep, left, right, top + l * 3.75);
        Fact(scanned, cameras.Count == 0 ? "no camera" : cameras.Count == 1 ? "1 camera" : cameras.Count + " cameras", left, right, top + l * 5);
        top += l * 6.45;
    }
    Picture("SquareSimple", x + w / 2, top - l * 0.2, room, 1, faint);
    top += l * 0.2;
    double end = y - gap + h - l * 5.6;
    int fit = Math.Max(1, (int)((end - top) / row)), at = list.FindIndex(q => q.Id == chosen);
    int first = Math.Max(0, Math.Min(list.Count - fit, at - fit / 2));
    if (list.Count == 0) Words("No places here", left, top, 1, soft, TextAlignment.LEFT, room);
    for (int i = first; i < list.Count && i < first + fit; i++, top += row)
    {
        var q = list[i];
        if (i == at) Picture("SquareSimple", x + w / 2, top + row * 0.45, room + gap, row * 0.95, new Color(44, 50, 58));
        Icon(q.Kind, left + l * 0.45, top + row * 0.42, l, q.Tint);
        Words(q.Name, left + l * 1.5, top + l * 0.08, 1, i == at ? white : soft, TextAlignment.LEFT, room * 0.58);
        Words(Units(Vector3D.Distance(q.At, me)), right, top + l * 0.08, 0.95, soft, TextAlignment.RIGHT, room * 0.3);
    }
    y = y - gap + h - l * 5.1;
    if (p != null)
    {
        Fact("Distance", Units(away), left, right, y);
        Words(Duration(away), right, y + l * 1.2, 0.9, soft, TextAlignment.RIGHT, room);
    }
    bool set = goalId != null || message != "";
    Picture("SquareSimple", x + w / 2, y + l * 3.4, room, l * 1.7, set ? amber : new Color(30, 34, 40));
    Words(state, x + w / 2, y + l * 2.85, 1, set ? night : soft, TextAlignment.CENTER, room - gap);
}

void Fact(string what, string value, double left, double right, double y)
{
    Words(what, left, y, 0.95, soft, TextAlignment.LEFT, (right - left) * 0.48);
    Words(value, right, y, 0.95, white, TextAlignment.RIGHT, (right - left) * 0.5);
}

// Heights are counted from the sea level of the planet.
static string Signed(double m) { return m.ToString("0") + " m"; }

void Report()
{
    Echo("Sector Map\n" + (landed ? "You are on " + world : "You are in space") + "\n" + Course());
    if (message != "") Echo(message);
    if (problem != "") Echo("Custom Data: " + problem);
    foreach (var p in learned)
        if (system && planets.Contains(p)) { Echo("This world has a planet of its own. If it is not the Star System, write \"system none\" into the Custom Data."); break; }
    if (seat == null) Echo("Add a cockpit or a Remote Control, or the map cannot tell a planet from space.");
    else if (landed && cameras.Count == 0) Echo("Put " + Tag + "] into the name of a camera that looks down to scan the ground.");
    Echo("Screens: " + screens.Count + ", signals: " + heard.Count + ", cameras: " + cameras.Count + ", Remote Control: " + (pilot == null ? "none" : "ready"));
}
