/*  ROBOT ARM - a workshop arm that finds damage and welds it by itself
 *  Paste everything into a Programmable Block on the part the arm is bolted to, or next to the welder.
 *
 *  Any mix of rotors, hinges and pistons works. The script follows the joints from the welder
 *  back to the base and works out how to move them, so there is nothing to measure or enter.
 *
 *  Put [arm] in the name of:
 *    welder(s)     the hand (required)
 *    camera        scans objects that are not docked, and armor. Next to the welder, facing the same way,
 *                  the arm looks around with it when you run scan
 *    sensor        starts a scan when a ship parks
 *    projector     the arm builds what it projects (needs the camera)
 *    LCD panels    status
 *  Put [arm-stop] in the name of a sensor that detects players: the arm freezes while it sees one.
 *
 *  Run arguments:  sethome | on | off | toggle | scan | home | stop | reload
 */

// ---------- SETTINGS ----------
const string Tag         = "[arm]";
const string StopTag     = "[arm-stop]";
const double TravelSpeed = 2.5;   // m/s at the hand, moving between jobs
const double WorkSpeed   = 0.8;   // m/s at the hand, close to the work
const double JointSpeed  = 0.35;  // rad/s, fastest any rotor or hinge may turn
const double Clearance   = 3.0;   // m kept from the hull while moving between jobs (half on small grid)
const double Gap         = 0.6;   // m between the welder and a damaged block. Lower it if the arm stops short
const double Dwell       = 3.0;   // s spent on each scanned point
const double ScanRange   = 40;    // m, camera range
const double ScanAngle   = 35;    // deg to each side, camera scan (the game allows 45)
const int    ScanRays    = 25;    // rays per side, so 25 = 625 rays
readonly double LookEvery = 0;    // s between looks around with a camera on the hand, 0 = only when you run scan
const double LookAgain   = 300;   // s before something it already went over is done again: the camera can't see damage
const bool   LookAtBase  = true;  // also go over what stands on the arm's own base
const double Below       = 0.3;   // m under the foot of the arm where it still works. Raise it if the arm stands on a pedestal
readonly bool OnlyFoundation = true; // work only on what stands on the grid the arm is bolted to. Grows with it. false = all around
readonly double ArmorNear = 2.5;  // m around a fixed machine block where the armor is welded too, 0 = only when you run armor
const double FollowFar    = 6;    // m in front of you where follow welds armor
const double KeepOff      = 2;    // m the arm stays away from you while it follows
const double RetryAfter  = 120;   // s before a block that could not be fixed is tried again
readonly bool LookAtYou  = false; // true = follow a player the [arm] sensor sees, while idle
// ------------------------------

const double Dt = 1 / 6.0;        // Update10
const double RotorWeight = 0.04;  // 1 rad of rotor costs as much as 5 m of piston
const double Damping = 0.02;
const double Close = 1.0;         // m off that is still worth a try with the welder

enum S { Stopped, Homing, Idle, Scan, Travel, Approach, Weld, Retreat, Nod, Pick, Look, Touch }

class Joint
{
  public IMyMotorStator R;
  public IMyPistonBase P;
  public double Home, Goal, V, Z, Max;
  public Vector3D Col, Axis, At;   // where the joint is, live or in a rehearsal
  public double Q;
  public bool Locked;
  public IMyMechanicalConnectionBlock B { get { return R != null ? (IMyMechanicalConnectionBlock)R : P; } }
  public double Pos { get { return R != null ? R.Angle : P.CurrentPosition; } }
}

class Job
{
  public IMyCubeGrid Grid;
  public Vector3D Local, Normal;  // point on the surface and the way out of it, in the grid's frame
  public long Block;              // 0 = a scanned point
  public Vector3I Cell;
  public int Side;                // index into Dirs
  public double Gap;
  public double[] Pre;            // joint positions just above the work, from the rehearsal
  public double[] Fin;            // joint positions at the work
  public double Miss;             // how far off the rehearsal ended
  public long Anchor;             // armor: a machine block on the same grid, gone = the ship left. 0 = something else
  public bool Again;              // second rehearsal, from the ready pose
  public bool Loose;              // a close call: go there and see if the welder reaches
}

readonly List<Joint> joints = new List<Joint>();
readonly List<IMyShipWelder> welders = new List<IMyShipWelder>();
readonly List<IMySensorBlock> sensors = new List<IMySensorBlock>(), stops = new List<IMySensorBlock>();
readonly List<IMyTextPanel> lcds = new List<IMyTextPanel>();
readonly List<IMyTerminalBlock> blocks = new List<IMyTerminalBlock>();
readonly List<IMyMechanicalConnectionBlock> mechs = new List<IMyMechanicalConnectionBlock>();
readonly List<MyDetectedEntityInfo> seen = new List<MyDetectedEntityInfo>();
readonly HashSet<long> armGrids = new HashSet<long>(), scanned = new HashSet<long>(), present = new HashSet<long>();
readonly Dictionary<long, double> skip = new Dictionary<long, double>();
readonly Dictionary<long, int> tried = new Dictionary<long, int>();   // block -> sides that didn't work, as bits
readonly Dictionary<long, int> misses = new Dictionary<long, int>();  // block -> trips that didn't get there
readonly Dictionary<Vector2I, Vector3D> hits = new Dictionary<Vector2I, Vector3D>();
readonly List<Job> path = new List<Job>();
readonly StringBuilder sb = new StringBuilder();
static readonly Vector3I[] Dirs = { new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 1, 0),
                                    new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1),
                                    // 6 and up: slanted, over an edge
                                    new Vector3I(1, 1, 0), new Vector3I(1, -1, 0), new Vector3I(-1, 1, 0), new Vector3I(-1, -1, 0),
                                    new Vector3I(1, 0, 1), new Vector3I(1, 0, -1), new Vector3I(-1, 0, 1), new Vector3I(-1, 0, -1),
                                    new Vector3I(0, 1, 1), new Vector3I(0, 1, -1), new Vector3I(0, -1, 1), new Vector3I(0, -1, -1) };

IMyCubeGrid foot;                   // the grid the arm is bolted to
IMyCameraBlock cam;
IMyProjector proj;
bool handCam;                       // the camera sits next to the welder and looks the same way
const int LookWide = 11, LookHigh = 11;
int views = 8;                      // more when the hand is far out, so nothing falls between two views
int view;                           // where in the round the arm looks
long target;                        // the object being scanned from this view, 0 = an ordinary scan
MatrixD targetTurn;
double lookNext;
readonly Dictionary<string, Vector3D> looked = new Dictionary<string, Vector3D>();   // object + view -> where it was
readonly Dictionary<string, double> lookedAt = new Dictionary<string, double>();      // and when it was done
readonly Dictionary<long, Vector3D> around = new Dictionary<long, Vector3D>();       // objects seen this round
Joint tilt;                         // the joint that raises the camera for a look around, and how far
double tiltTo;
double[] lookPose;
bool lookReady;                     // a folded arm has unfolded for looking around
S state = S.Stopped;
Job job, best;
bool auto, atHome, looking, projScan, worked, frozen;
double now, inState, stall, bestErr, lastInt, noGain, reach, tool, gap, lift, wide, tol, step, projRetry;
double bestDist;
int cursor, ray, projLeft, fixedCount;
long visitor;
// An arm that rests folded up, with the welder away from the floor, works from a ready pose it finds by itself.
bool folded;
double[] ready;
double readyScore;
int readyTry;
Vector3D homeTip, homeFwd, lastNormal;  // in this block's grid frame
string error = "", note = "", waiting = "";   // waiting = a joint without power

public Program()
{
  var s = (Storage ?? "").Split('|');
  Setup();
  if (s.Length == 2)
  {
    var h = s[1].Split(';');
    if (h.Length == joints.Count)
      for (int i = 0; i < h.Length; i++)
      {
        double v;
        if (double.TryParse(h[i], System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture, out v)) joints[i].Home = v;
      }
    auto = s[0] == "1" && error == "";
  }
  Halt();
  if (auto) Go(S.Homing);
  Runtime.UpdateFrequency = UpdateFrequency.Update10;
}

public void Save()
{
  sb.Clear().Append(auto ? "1|" : "0|");
  for (int i = 0; i < joints.Count; i++)
    sb.Append(i > 0 ? ";" : "").Append(joints[i].Home.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
  Storage = sb.ToString();
}

public void Main(string arg, UpdateType src)
{
  if ((src & UpdateType.Update10) == 0) { Command((arg ?? "").Trim().ToLower()); Status(); return; }

  now += Dt;
  inState += Dt;
  // what this script costs: the time of the run before this one, over the last ten seconds or so
  double ms = Runtime.LastRunTimeMs;
  if (now > 1) { msMean += (ms - msMean) * 0.02; msPeak = Math.Max(ms, msPeak * 0.98); }
  if (error == "" && state != S.Stopped && !ArmOk()) { Halt(); Go(S.Stopped); }
  frozen = false;
  foreach (var s in stops) if (s.IsWorking && s.IsActive) frozen = true;
  if (follow) { FindYou(); if (you.HasValue && TooClose()) frozen = true; }
  if (frozen || waiting != "") Halt();
  else if (error == "") Step();
  workPeak = Math.Max(Runtime.CurrentInstructionCount * 100.0 / Runtime.MaxInstructionCount, workPeak * 0.98);
  if ((int)(now / Dt) % 3 == 0) Status();
}
double msMean, msPeak, workPeak;

void Command(string a)
{
  note = "";
  if (a == "reload")
  {
    Halt();
    Storage = "";
    var old = new List<Joint>(joints);
    Setup();
    if (old.Count == joints.Count)
      for (int i = 0; i < old.Count; i++) if (old[i].B == joints[i].B) joints[i].Home = old[i].Home;
    Go(S.Stopped);
    auto = false;
    return;
  }
  if (error != "") return;
  if (a == "polish") a = "armor";
  bool was = follow;
  if (a == "on" || a == "off" || a == "home" || a == "stop" || a == "scan" || a == "armor" || a == "toggle" || a == "follow") { follow = false; you = null; }
  if (a == "toggle") a = auto ? "off" : "on";
  switch (a)
  {
    case "on": auto = true; NoArmor(); skip.Clear(); tried.Clear(); misses.Clear(); closest.Clear(); verdict.Clear(); touchNext.Clear(); bumps.Clear(); hunted.Clear(); hunt = huntNext = null; feelNext = 0; looked.Clear(); lookNext = 0; view = 0; round = false; scanned.Clear(); projRetry = 0; if (state == S.Stopped) Go(S.Homing); break;
    case "off": auto = round = false; NoArmor(); path.Clear(); Leave(); break;
    case "home": round = false; NoArmor(); path.Clear(); Leave(); break;
    case "stop": auto = round = false; NoArmor(); path.Clear(); job = null; Halt(); Go(S.Stopped); break;
    case "sethome":
      if (state != S.Stopped) { note = "Run stop first, pose the arm by hand, then sethome"; break; }
      foreach (var j in joints) j.Home = j.Pos;
      ready = null;
      readyTry = 0;
      note = "Home pose saved";
      break;
    case "scan":
      if (cam == null) { note = "No camera with " + Tag; break; }
      path.Clear();
      visitor = 0;
      if (handCam) looked.Clear();
      view = 0;
      wantScan = true;
      Leave();
      break;
    case "follow":
      path.Clear();
      NoArmor();
      seenPlates.Clear();
      frontAll = frontOpen = 0;
      GridTerminalSystem.GetBlocksOfType(sensors, b => Has(b, Tag) && b.IsSameConstructAs(Me));     // maybe there is a new one
      if (!was && sensors.Count == 0) note = "follow needs a sensor with " + Tag;
      else follow = !was;
      Leave();
      break;
    case "armor":
      path.Clear();
      NoArmor();
      armorAll = true;
      Leave();
      break;
    default: note = "Unknown argument: " + a; break;
  }
}
// Armor: scripts can see where it is, but not whether it is damaged. So the arm goes over all of it once.
class Plate
{
  public IMyCubeGrid Grid;
  public long Anchor;
  public Vector3I Cell;
  public int Bad;                 // sides that can't be used, as bits
}
readonly List<Plate> plates = new List<Plate>();                         // still to do
readonly List<IMyTerminalBlock> skins = new List<IMyTerminalBlock>();    // one block of each grid still to be listed
readonly List<KeyValuePair<long, Vector3D>> mended = new List<KeyValuePair<long, Vector3D>>();     // grid and place of fixed blocks
bool armorAll, listing;
bool follow;                        // weld the armor in front of the player
Vector3D? you;
Vector3D youFront, listFrom, listFront;
int frontAll, frontOpen;            // armor in front of the player: all of it, and what the arm may try
double youSeen, youSpeed, listNext, lastPlate;
readonly Dictionary<string, double> seenPlates = new Dictionary<string, double>();    // armor that was done, until when
Vector3I skinAt, skinLo, skinHi;
int plateAt, plateDone, plateLost;
Plate plateBest;
Job plateJob;
double plateScore;

bool wantScan;
IMyTerminalBlock hunt, huntNext;    // a block without a simple way in, any pose that gets the welder there will do
int huntTry;
bool byPose;                        // moving to the pose of the rehearsal instead of along a line
readonly Dictionary<long, double> hunted = new Dictionary<long, double>();
double press;                       // m moved in closer because the welder doesn't touch the block yet
bool gained;                        // it did get better since the hand got here
int sidesTried;                     // sides of one block welded for nothing
long sidesOf;
bool round;                         // a look around that isn't finished yet
bool checkedAll;                    // went through every block since coming home and found nothing to do
int hurt, hurtShown;                // damaged machine blocks found in this pass, and in the last whole one
double hurtNear;
string hurtName = "", hurtShownName = "", sight = "";
int sawArm, sawFar, sawLow, sawWork;
IMyTerminalBlock touching;          // a damaged block right in front of the welder, null = something only the camera sees
double feelNext;
readonly Dictionary<long, double> touchNext = new Dictionary<long, double>();
int grazes;                         // places where the rehearsed arm would run into the base
bool nearly;                        // the last rehearsal ended close to the block, clear of everything
string why = "", whyBest = "";      // why the last rehearsal failed, and the closest try for the current block
double miss, missBest;
long whyBlock;
readonly Dictionary<long, Job> closest = new Dictionary<long, Job>();     // block -> the way in that nearly works
readonly Dictionary<long, int> verdict = new Dictionary<long, int>();     // block -> why it is left alone, index into Verdicts
static readonly string[] Verdicts = { "to do", "too far away", "below the floor", "closed in by other blocks", "arm can't bend there",
                                      "arm would hit the base", "didn't get there", "parts missing or welder too short", "not on the foundation", "too close, the arm can't fold that tight" };
readonly int[] tally = new int[10], tallyShown = new int[10];
double hurtShownNear;

// Back off from the work if the hand is at it, otherwise go straight home.
void Leave()
{
  if (state == S.Approach || state == S.Weld) Go(S.Retreat);
  else if (state != S.Retreat) { job = null; Go(S.Homing); }
}

void Go(S s)
{
  state = s;
  inState = stall = noGain = press = 0;
  gained = byPose = false;
  route = null;
  routeTry = 0;
  routeMoved = false;
  looseUntil = 0;
  bumped = 0;
  retrace = retraced = false;
  trail.Clear();
  bestErr = double.MaxValue;
  lastInt = -1;
  if (s != S.Weld && s != S.Touch) Weld(false);
  if (s == S.Homing && homeFails == 0) homeSince = now;
  if (s != S.Idle) looking = false;
  else foreach (var j in joints) SetV(j, 0);      // stand still while picking the next block
  if (s == S.Look) { ray = -1; lookReady = false; }
  if (s == S.Homing || s == S.Travel || s == S.Look) atHome = false;
}

// ===================== what to do =====================
void Step()
{
  if (state != S.Stopped) Crumb();
  switch (state)
  {
    case S.Stopped: return;

    case S.Homing:
      var rest = new double[joints.Count];
      for (int i = 0; i < rest.Length; i++) rest[i] = joints[i].Home;
      int got = GoTo(rest, lastGrid, true);
      if (got < 1)
      {
        if (got == 0) return;
        if (++homeFails < 2) { Go(S.Homing); note = "Stuck, trying to get free"; return; }
        homeFails = 0;
        job = null;
        path.Clear();
        auto = wantScan = round = false;
        NoArmor();
        Halt();
        Go(S.Stopped);
        note = "Can't get home: something blocks the arm, or a joint is too weak. Clear it, then run home or on";
        return;
      }
      atHome = true;
      crumbs.Clear();
      homeFails = 0;
      lastGrid = null;
      if (note == "Stuck, trying to get free") note = "";
      homeTip = ToBase(Tip());
      homeFwd = Vector3D.TransformNormal(Fwd(), MatrixD.Transpose(foot.WorldMatrix));
      lastNormal = Vector3D.Zero;
      folded = Vector3D.Dot(Fwd(), joints[0].B.WorldMatrix.Up) > 0.3;
      if (folded) homeFwd = Vector3D.TransformNormal(-joints[0].B.WorldMatrix.Up, MatrixD.Transpose(foot.WorldMatrix));
      if (handCam) { if (!folded) FindTilt(); FindDeck(); }
      if (job != null) { Go(S.Travel); return; }
      if (wantScan && handCam && !(proj != null && proj.IsWorking && proj.RemainingBlocks > 0))
      {
        wantScan = false;
        round = true;
        Go(S.Look);
        return;
      }
      if (wantScan) { StartScan(proj != null && proj.IsWorking && proj.RemainingBlocks > 0); return; }
      if (worked && path.Count == 0) { worked = false; if (!folded) { Go(S.Nod); return; } }
      cursor = hurt = 0; Array.Clear(tally, 0, tally.Length); best = null;
      checkedAll = false;
      Go(S.Idle);
      return;

    case S.Nod:
      Drive(FromBase(homeTip) + joints[0].B.WorldMatrix.Up * 0.5 * Math.Sin(inState * 8), Fwd(), 3);
      if (inState > 1.6) Go(S.Homing);
      return;

    case S.Idle: Idle(); return;
    case S.Scan: Scan(); return;
    case S.Look: LookAround(); return;

    case S.Touch:
      // no moving, just weld what is there for as long as it helps
      foreach (var j in joints) SetV(j, 0);
      Weld(true);
      var tb = touching != null ? touching.CubeGrid.GetCubeBlock(touching.Position) : null;
      if (touching != null && (tb == null || !Hurt(tb))) { fixedCount++; if (tb != null) mended.Add(new KeyValuePair<long, Vector3D>(touching.CubeGrid.EntityId, new Vector3D(tb.Position) * touching.CubeGrid.GridSize)); Go(S.Homing); return; }
      if (tb == null) { if (inState > 4) Go(S.Homing); return; }
      double now1 = tb.BuildIntegrity - tb.CurrentDamage;
      if (now1 > lastInt + 0.01) { lastInt = now1; noGain = 0; }
      else if ((noGain += Dt) > 4)
      {
        verdict[touching.EntityId] = 7;
        note = "Touching " + touching.CustomName + " but it isn't getting better. Does the welder get parts?";
        Go(S.Homing);
      }
      return;
    case S.Pick: Halt(); Next(); return;
  }

  // Travel, Approach, Weld, Retreat all work on the current job
  if (job == null || (job.Block != 0 && GridTerminalSystem.GetBlockWithId(job.Block) == null) || (job.Anchor != 0 && GridTerminalSystem.GetBlockWithId(job.Anchor) == null))
  {
    job = null;
    Go(S.Homing);
    return;
  }
  var n = Vector3D.TransformNormal(job.Normal, job.Grid.WorldMatrix);
  var p = Vector3D.Transform(job.Local, job.Grid.WorldMatrix) + n * job.Gap;
  double err;
  switch (state)
  {
    case S.Travel:
      if ((job.Block != 0 || job.Anchor != 0) && job.Pre != null)
      {
        int there = GoTo(job.Pre, job.Grid, false);
        if (there == 1) Go(S.Approach);
        if (there >= 0) return;
        if (routeMoved) { GiveUp("Something is in the way of "); return; }
        BadSide(job);
        whyBlock = job.Block;
        missBest = 0;
        whyBest = "something is in the way";
        job = null;
        Go(S.Homing);
        return;
      }
      // swing out while there is still way to go sideways, so the hand doesn't cut across edges
      var way = p + n * lift - Tip();
      double side = (way - n * Vector3D.Dot(way, n)).Length();
      err = Drive(p + n * (lift + Math.Min(side * 0.6, lift)), -n, job.Loose ? TravelSpeed * 0.5 : TravelSpeed);
      double aim = Vector3D.Dot(Fwd(), -n);
      if (err < tol * 2 && aim > 0.95) Go(S.Approach);
      else if (Stalled(err + (1 - aim) * 3))
      {
        if (job.Loose ? err < Close && aim > 0.4 : err < tol * 2 && aim > (job.Side < 6 ? 0.7 : 0.9)) Go(S.Approach); else GiveUp("Can't reach ");
      }
      return;

    case S.Approach:
      if (byPose || job.Side == Dirs.Length)
      {
        for (int i = 0; i < joints.Count; i++) joints[i].Goal = job.Fin[i];
        err = DriveTo(WorkSpeed);
        if (err == 0) Go(S.Weld);
        else if (Stalled(err)) { if ((p - Tip()).Length() < Close) Go(S.Weld); else GiveUp("Something is in the way of "); }
        return;
      }
      err = Drive(p, -n, WorkSpeed);
      if (err < tol || Stalled(err) && err < Close) Go(S.Weld);     // close enough to try
      else if (Stalled(err) && job.Fin != null) { byPose = true; stall = 0; bestErr = double.MaxValue; }   // folded up: the rehearsal knows a pose
      else if (Stalled(err)) GiveUp("Something is in the way of ");
      return;

    case S.Weld:
      // the welder must touch the real shape of the block. A chair fills only part of its space:
      // when nothing happens, move in closer, then a little to each side
      var u = Vector3D.CalculatePerpendicularVector(n);
      int turn4 = !gained && noGain > 5 ? (int)((noGain - 5) / 1.5) : -1;
      var shift = turn4 < 0 ? Vector3D.Zero : (turn4 % 2 == 0 ? u : Vector3D.Cross(n, u)) * (turn4 < 2 ? 1 : -1) * tol * 2;
      err = Drive(p - n * press + shift, -n, WorkSpeed);
      if (job.Block != 0 && !gained && noGain > 1.2 && turn4 < 0 && err < tol && press < Deep(job)) press += 0.4 * Dt;
      Weld(true);
      worked = true;
      lastGrid = job.Grid;
      lastNormal = Vector3D.TransformNormal(n, MatrixD.Transpose(foot.WorldMatrix));
      if (job.Block == 0)
      {
        if (inState < (job.Anchor != 0 ? Dwell * 1.5 : Dwell)) return;
        if (job.Anchor == 0) { Next(); return; }
        Covered(job);
        if (follow && Turned()) Go(S.Retreat); else Slide();
        return;
      }
      var b = job.Grid.GetCubeBlock(job.Cell);
      if (b == null || !Hurt(b)) { fixedCount++; if (b != null) mended.Add(new KeyValuePair<long, Vector3D>(job.Grid.EntityId, new Vector3D(job.Cell) * job.Grid.GridSize)); tried.Remove(job.Block); misses.Remove(job.Block); verdict.Remove(job.Block); Go(S.Retreat); return; }
      double have = b.BuildIntegrity - b.CurrentDamage;
      if (have > lastInt + 0.01)
      {
        if (lastInt >= 0) { gained = true; sidesOf = 0; job.Gap -= press; p -= n * press; press = 0; job.Local += Vector3D.TransformNormal(shift, MatrixD.Transpose(job.Grid.WorldMatrix)); }
        lastInt = have;
        noGain = 0;
      }
      else if ((noGain += Dt) > (gained ? 6 : 11))
      {
        if (sidesOf != job.Block) { sidesOf = job.Block; sidesTried = 0; }
        if (!gained && ++sidesTried < 2)
        {
          BadSide(job);                 // from another side
          note = "No luck with " + JobName() + " from here, trying another side";
          Go(S.Retreat);
        }
        else
        {
          sidesOf = 0;
          if (!gained) tried.Remove(job.Block);
          GiveUp(gained ? "Missing components for " : "Missing components or no contact: ");
        }
      }
      return;

    case S.Retreat:
      if (job.Side == Dirs.Length)
      {
        for (int i = 0; i < joints.Count; i++) joints[i].Goal = job.Pre[i];
        err = DriveTo();
      }
      else err = Drive(p + n * lift, -n, TravelSpeed);
      if (err > tol * 2 && !Stalled(err)) return;
      job = null;
      if (path.Count > 0 || projScan) Next();
      else if ((auto || armorAll || follow) && !wantScan) { cursor = hurt = 0; Array.Clear(tally, 0, tally.Length); best = null; checkedAll = false; Go(S.Idle); }
      else Go(S.Homing);
      return;
  }
}

void Idle()
{
  if (follow) { if (folded && atHome && readyTry < 40) FindReady(); else Follow(); return; }
  if (!auto && !armorAll) { if (!atHome) Go(S.Homing); else if (round) Go(S.Look); else Look(); return; }

  if (folded && atHome && readyTry < 40) { FindReady(); return; }
  if (hunt != null) { Hunt(); return; }

  // 1. damaged blocks on everything this block is connected to, docked ships included
  if (!auto) cursor = blocks.Count;
  int end = Math.Min(cursor + 100, blocks.Count);
  for (; cursor < end && state == S.Idle; cursor++) Check(blocks[cursor]);
  if (state != S.Idle) return;
  if (cursor >= blocks.Count)
  {
    cursor = 0;
    hurtShown = hurt;
    hurtShownName = hurtName;
    hurtShownNear = hurtNear;
    hurt = 0;
    for (int i = 0; i < tally.Length; i++) { tallyShown[i] = tally[i]; tally[i] = 0; }
    checkedAll = best == null;
    if (best != null)
    {
      var j = best;
      best = null;
      if (j.Loose || Rehearse(j)) { closest.Remove(j.Block); Begin(j); return; }
      if (ready != null && !j.Again) { j.Again = true; best = j; cursor = blocks.Count; return; }     // once more from the ready pose, next tick
      BadSide(j);
      Job c;
      if (nearly && (!closest.TryGetValue(j.Block, out c) || (miss == 0 ? 5 : miss) < c.Miss)) { j.Miss = miss == 0 ? 5 : miss; j.Loose = true; closest[j.Block] = j; }
      if (whyBlock != j.Block || miss < missBest) { whyBlock = j.Block; missBest = miss; whyBest = why; }
      return;
    }
    if (huntNext != null) { hunt = huntNext; huntNext = null; huntTry = 0; checkedAll = false; return; }
    if (Armor()) return;
    if (!atHome) { Go(S.Homing); return; }
    GridTerminalSystem.GetBlocks(blocks);
  }
  if (!atHome || !checkedAll) return;       // repairs come before looking around

  if (handCam && now > feelNext && Feel()) return;

  if (cam != null)
  {
    // 2. a projection that can be built
    if (proj != null && proj.IsWorking && proj.RemainingBlocks > 0 && now > projRetry) { StartScan(true); return; }

    // 3. a ship that just parked in front of the sensor
    present.Clear();
    long found = 0;
    foreach (var s in sensors)
    {
      seen.Clear();
      s.DetectedEntities(seen);
      foreach (var e in seen)
      {
        if (!IsGrid(e) || armGrids.Contains(e.EntityId) || e.EntityId == foot.EntityId) continue;
        present.Add(e.EntityId);
        if (!scanned.Contains(e.EntityId) && e.Velocity.Length() < 0.2f) found = e.EntityId;
      }
    }
    scanned.IntersectWith(present);
    if (found != 0) { scanned.Add(found); visitor = found; StartScan(false); return; }

    // 4. take a look around
    if (handCam && (round || LookEvery > 0 && now > lookNext)) { Go(S.Look); return; }
  }
  Look();
}

void Look()
{
  Vector3D? at = null;
  if (LookAtYou)
    foreach (var s in sensors)
    {
      seen.Clear();
      s.DetectedEntities(seen);
      foreach (var e in seen) if (e.Type == MyDetectedEntityType.CharacterHuman) at = e.Position;
    }
  if (at.HasValue)
  {
    looking = true;
    Drive(FromBase(homeTip), Vector3D.Normalize(at.Value - Tip()), 1);
  }
  else if (looking) Go(S.Homing);
  else foreach (var j in joints) SetV(j, 0);
}

static bool IsGrid(MyDetectedEntityInfo e)
{
  return e.Type == MyDetectedEntityType.LargeGrid || e.Type == MyDetectedEntityType.SmallGrid;
}

static bool Hurt(IMySlimBlock b)
{
  return b.BuildIntegrity - b.CurrentDamage < b.MaxIntegrity * 0.995f;
}

// Is this block within the welder's reach right now, without moving?
bool AtTip(IMyTerminalBlock t)
{
  var g = t.CubeGrid;
  var p = Vector3D.TransformNormal(Tip() + Fwd() * 0.4 - g.WorldMatrix.Translation, MatrixD.Transpose(g.WorldMatrix)) / g.GridSize;
  var near = Vector3D.Clamp(p, new Vector3D(t.Min) - 0.5, new Vector3D(t.Max) + 0.5);
  return (p - near).Length() * g.GridSize < tol * 4;
}

// Something in front of the welder that only the camera can see, such as armor?
bool Feel()
{
  feelNext = now + 2;
  // aim at the spot in front of the welder's tip, the camera sits beside it
  var to = Vector3D.TransformNormal(Tip() + Fwd() * tol * 4 - cam.GetPosition(), MatrixD.Transpose(cam.WorldMatrix));
  double range = to.Length();
  float yaw = (float)MathHelper.ToDegrees(Math.Atan2(to.X, -to.Z)), pitch = (float)MathHelper.ToDegrees(Math.Atan2(to.Y, Math.Sqrt(to.X * to.X + to.Z * to.Z)));
  cam.EnableRaycast = true;
  if (Math.Abs(yaw) > 44 || Math.Abs(pitch) > 44 || !cam.CanScan(range)) return false;
  var e = cam.Raycast(range, pitch, yaw);
  if (e.IsEmpty() || !IsGrid(e) || armGrids.Contains(e.EntityId)) return false;
  feelNext = now + 60;
  touching = null;
  Go(S.Touch);
  return true;
}

// Remember the closest damaged block that has a free side. The best side is the one the hand already
// points at when it is home, then the one facing the arm. A side that didn't work is not used twice.
void Check(IMyTerminalBlock t)
{
  var g = t.CubeGrid;
  if (armGrids.Contains(g.EntityId)) return;
  var b = g.GetCubeBlock(t.Position);
  if (b == null || !Hurt(b)) return;
  if (g.IsStatic && Outside(t.GetPosition()) && !AtTip(t)) { tally[8]++; return; }
  double far = Vector3D.Distance(t.GetPosition(), joints[0].B.GetPosition());
  if (hurt++ == 0 || far < hurtNear) { hurtNear = far; hurtName = t.CustomName; }
  double wait;
  if (atHome && state == S.Idle && AtTip(t) && (!touchNext.TryGetValue(t.EntityId, out wait) || now > wait))
  {
    touchNext[t.EntityId] = now + 60;
    touching = t;
    Go(S.Touch);
    return;
  }
  int say;
  verdict.TryGetValue(t.EntityId, out say);
  tally[say]++;
  double until;
  if (skip.TryGetValue(t.EntityId, out until) && until > now) return;

  // two trips for nothing: leave it alone until the next "on". One: everything else goes first
  int miss;
  misses.TryGetValue(t.EntityId, out miss);
  if (miss > 1) { Wish(t); return; }
  double dist = Vector3D.Distance(t.GetPosition(), Tip()) + miss * 1000;
  if (best != null && dist >= bestDist) return;

  var root = joints[0].B.GetPosition();
  int free = (int)Math.Ceiling((lift + tool + gap) / g.GridSize);
  var toArm = Vector3D.Normalize(root - t.GetPosition());
  var ahead = Vector3D.TransformNormal(homeFwd, foot.WorldMatrix);
  int bad;
  tried.TryGetValue(t.EntityId, out bad);
  double score = -1;
  Job found = null;
  for (int side = 0; side < Dirs.Length; side++)
  {
    var d = Dirs[side];
    if ((bad >> side & 1) != 0) continue;
    var line = Vector3D.Normalize(new Vector3D(d));
    var way = Vector3D.TransformNormal(line, g.WorldMatrix);
    double s = Vector3D.Dot(toArm, way) * 0.5 - Vector3D.Dot(ahead, way) - (side < 6 ? 0 : 0.6);   // straight on is better
    if (s <= score) continue;
    int own = 0;
    bool clear = side < 6 || Slant(t, g, line);
    for (int k = 1; side < 6 && k <= own + free && clear; k++)
    {
      var c = b.Position + d * k;
      if (!g.CubeExists(c)) continue;
      var o = g.GetCubeBlock(c);
      if (o != null && o.Position == b.Position) own = k; else clear = false;
    }
    if (!clear) continue;
    var local = side < 6 ? (new Vector3D(b.Position) + line * (own + 0.5)) * g.GridSize : Edge(t, d);
    var spot = Vector3D.Transform(local, g.WorldMatrix);
    if (Vector3D.Distance(spot, root) > reach || Under(spot)) continue;
    score = s;
    found = new Job { Grid = g, Local = local, Normal = new Vector3D(d), Block = t.EntityId, Cell = b.Position, Side = side, Gap = gap };
  }
  if (found == null && closest.TryGetValue(t.EntityId, out found)) closest.Remove(t.EntityId);
  if (found == null)
  {
    Wish(t);
    skip[t.EntityId] = now + RetryAfter;
    tried.Remove(t.EntityId);
    var at = t.GetPosition() - root;
    double up = Vector3D.Dot(at, joints[0].B.WorldMatrix.Up);
    verdict[t.EntityId] = bad != 0 ? (whyBlock == t.EntityId && missBest == 0 ? 5 : 4) : Under(t.GetPosition()) ? 2 : at.Length() > reach ? 1 : 3;
    string where = "Can't reach " + t.CustomName + ", " + Math.Sqrt(Math.Max(0, at.LengthSquared() - up * up)).ToString("0.0") + " m out and " + up.ToString("0.0") + " m up: ";
    double out1 = Math.Sqrt(Math.Max(0, at.LengthSquared() - up * up));
    if (bad != 0 && out1 < reach * 0.4 && missBest > 0)
    {
      verdict[t.EntityId] = 9;
      note = t.CustomName + " is too close, " + out1.ToString("0.0") + " m from the first joint: the arm can't fold that tight. Move it further away";
    }
    else if (bad != 0) note = where + (whyBlock == t.EntityId ? whyBest : "no way in");
    else if (note == "") note = where + (Under(t.GetPosition()) ? "below the floor" : at.Length() > reach ? "too far away" : "no free way in for the hand");
    return;
  }
  best = found;
  bestDist = dist;
}

// Lower than the floor the arm stands on?
bool Under(Vector3D p) { return Height(p) < -Below; }

// Beside the foundation? One that is too small to work on (less than 6 m wide) doesn't count.
bool Outside(Vector3D p)
{
  if (!OnlyFoundation) return false;
  double size = foot.GridSize;
  var up = Vector3D.TransformNormal(joints[0].B.WorldMatrix.Up, MatrixD.Transpose(foot.WorldMatrix));
  var at = Vector3D.Transform(p, MatrixD.Invert(foot.WorldMatrix)) / size;
  bool beside = false;
  for (int i = 0; i < 3; i++)
  {
    if (Math.Abs(up.GetDim(i)) > 0.7) continue;
    double lo = new Vector3D(foot.Min).GetDim(i) - 0.5, hi = new Vector3D(foot.Max).GetDim(i) + 0.5;
    if ((hi - lo) * size < 6) return false;
    if (at.GetDim(i) < lo - 1 / size || at.GetDim(i) > hi + 1 / size) beside = true;
  }
  return beside;
}

string Area()
{
  if (!OnlyFoundation) return "all around";
  var up = Vector3D.TransformNormal(joints[0].B.WorldMatrix.Up, MatrixD.Transpose(foot.WorldMatrix));
  string size = "";
  for (int i = 0; i < 3; i++)
  {
    if (Math.Abs(up.GetDim(i)) > 0.7) continue;
    double wide1 = (new Vector3D(foot.Max - foot.Min).GetDim(i) + 1) * foot.GridSize;
    if (wide1 < 6) return "all around, the foundation is too small";
    size += (size == "" ? "" : " x ") + wide1.ToString("0.#");
  }
  return size + " m foundation";
}

// Meters above that floor.
double Height(Vector3D p)
{
  var b = joints[0].B;
  var up = Base6Directions.GetIntVector(b.Orientation.Up);
  var c = b.Max - b.Min;
  double half = (Math.Abs(c.X * up.X + c.Y * up.Y + c.Z * up.Z) + 1) * b.CubeGrid.GridSize / 2;
  return Vector3D.Dot(p - b.GetPosition(), b.WorldMatrix.Up) + half;
}

// The arm can be sunk into the floor: the usual height of the base a few meters around it, above the arm's foot.
double deck;
void FindDeck()
{
  var b = joints[0].B;
  var up = b.WorldMatrix.Up;
  var bottom = b.GetPosition() - up * Height(b.GetPosition());
  var tops = new List<double>();
  double size = foot.GridSize;
  for (int i = 0; i < 36; i++)
  {
    var at = bottom + Vector3D.TransformNormal(b.WorldMatrix.Forward, MatrixD.CreateFromAxisAngle(up, i * Math.PI / 6)) * (3 + i / 12 * 1.5);
    for (double h = 4; h > -size; h -= size * 0.5)
    {
      var cell = foot.WorldToGridInteger(at + up * h);
      if (!foot.CubeExists(cell)) continue;
      tops.Add(Height(foot.GridIntegerToWorld(cell)) + size / 2);
      break;
    }
  }
  tops.Sort();
  deck = tops.Count == 0 ? 0 : Math.Max(0, tops[tops.Count / 2]);
}

// Something standing on the arm's own base, and not the floor or what the arm itself is mounted on?
bool Standing(Vector3D p)
{
  var a = p - joints[0].B.GetPosition();
  var up = joints[0].B.WorldMatrix.Up;
  return LookAtBase && Height(p) > deck + 0.35 && (a - up * Vector3D.Dot(a, up)).Length() > 2.5;
}

// The middle of the block's edge that faces a slanted direction.
static Vector3D Edge(IMyCubeBlock b, Vector3I d)
{
  return ((new Vector3D(b.Min) + new Vector3D(b.Max)) / 2 + new Vector3D(d) * (new Vector3D(b.Max - b.Min) + 1) / 2) * b.CubeGrid.GridSize;
}

// Is there room for the whole width of the hand on a slanted way in?
bool Slant(IMyCubeBlock b, IMyCubeGrid g, Vector3D line)
{
  var d = new Vector3I(Math.Sign(line.X), Math.Sign(line.Y), Math.Sign(line.Z));
  var edge = Edge(b, d);
  var along = d.X == 0 ? new Vector3D(1, 0, 0) : d.Y == 0 ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, 1);
  var across = Vector3D.Cross(line, along);
  for (double s = gap; s <= gap + lift + tool * 2; s += g.GridSize * 0.7)
    for (int i = -1; i <= 1; i++)
      for (int j = -1; j <= 1; j++)
      {
        var p = (edge + line * s + (across * i + along * j) * wide * 0.5) / g.GridSize;
        if (g.CubeExists(new Vector3I((int)Math.Round(p.X), (int)Math.Round(p.Y), (int)Math.Round(p.Z)))) return false;
      }
  return true;
}

// Working on another side of something? Go around by the home pose, so the arm doesn't cut through it.
void Begin(Job j)
{
  job = j;
  var n = Vector3D.TransformNormal(Vector3D.TransformNormal(j.Normal, j.Grid.WorldMatrix), MatrixD.Transpose(foot.WorldMatrix));
  Go(j.Block == 0 && !atHome && Vector3D.Dot(n, lastNormal) < 0.7 ? S.Homing : S.Travel);
}

// Next scanned point. Slides along the surface if it is flat, lifts off if it is not.
void Next()
{
  // blocks that were just built can stand where the hand would go: drop those points, the next scan sees them
  if (projScan && proj.RemainingBlocks == 0) path.Clear();
  while (projScan && path.Count > 0 && Overgrown(path[path.Count - 1])) path.RemoveAt(path.Count - 1);

  if (path.Count == 0)
  {
    if (projScan)
    {
      if (proj.RemainingBlocks < projLeft && proj.RemainingBlocks > 0) wantScan = true;
      else
      {
        projRetry = now + RetryAfter;
        if (proj.RemainingBlocks > 0) note = "Projection: no progress. Missing components or out of reach";
      }
      projScan = false;
    }
    if (job != null) Go(S.Retreat); else Go(S.Homing);
    return;
  }
  var next = path[path.Count - 1];
  if (visitor != 0 && !Visible(visitor)) { path.Clear(); note = "The object left"; Next(); return; }
  if (!Rehearse(next) && !(next.Loose = nearly && projScan && grazes == 0))    // unknown objects: no close calls, the arm would bump into them
  {
    // one per tick, a rehearsal is a lot of math
    path.RemoveAt(path.Count - 1);
    if (state != S.Weld) Go(S.Pick);
    return;
  }
  if (job != null)
  {
    var d = next.Local - job.Local;
    if (state == S.Weld && (projScan || Math.Abs(Vector3D.Dot(d, next.Normal)) > 0.5 || Vector3D.Dot(job.Normal, next.Normal) < 0.9 || d.Length() > step * 2.5)) { Go(S.Retreat); return; }
    path.RemoveAt(path.Count - 1);
    job = next;
    Go(S.Approach);
    return;
  }
  path.RemoveAt(path.Count - 1);
  Begin(next);
}

bool Overgrown(Job j)
{
  var g = proj.CubeGrid;
  var n = Vector3D.TransformNormal(j.Normal, j.Grid.WorldMatrix);
  var p = Vector3D.Transform(j.Local, j.Grid.WorldMatrix) + n * j.Gap;
  var side = Vector3D.CalculatePerpendicularVector(n) * 0.8;
  var up = Vector3D.Cross(n, side);
  for (double s = 0; s <= tool * 2; s += 0.6)
    if (g.CubeExists(g.WorldToGridInteger(p + n * s + side)) || g.CubeExists(g.WorldToGridInteger(p + n * s - side)) ||
      g.CubeExists(g.WorldToGridInteger(p + n * s + up)) || g.CubeExists(g.WorldToGridInteger(p + n * s - up))) return true;
  return false;
}

bool Visible(long id)
{
  bool blind = true;
  foreach (var s in sensors)
  {
    if (armGrids.Contains(s.CubeGrid.EntityId)) continue;   // looks elsewhere while the arm works
    blind = false;
    seen.Clear();
    s.DetectedEntities(seen);
    foreach (var e in seen) if (e.EntityId == id) return true;
  }
  return blind;
}

void BadSide(Job j)
{
  if (j.Anchor != 0) { BadPlate(j); return; }
  int bad;
  tried.TryGetValue(j.Block, out bad);
  tried[j.Block] = bad | 1 << j.Side;
}

// No simple way in: look for any pose, once in a while and after everything else.
void Wish(IMyTerminalBlock t)
{
  double until;
  if (huntNext == null && (!hunted.TryGetValue(t.EntityId, out until) || now > until) && !Under(t.GetPosition())
    && Vector3D.Distance(t.GetPosition(), joints[0].B.GetPosition()) < reach) huntNext = t;
}

// The point of a block that is closest to p.
Vector3D Nearest(IMyTerminalBlock t, Vector3D p)
{
  var g = t.CubeGrid;
  var l = Vector3D.TransformNormal(p - g.WorldMatrix.Translation, MatrixD.Transpose(g.WorldMatrix)) / g.GridSize;
  return Vector3D.Transform(Vector3D.Clamp(l, new Vector3D(t.Min) - 0.5, new Vector3D(t.Max) + 0.5) * g.GridSize, g.WorldMatrix);
}

// One try per tick: start the model in a random pose, let the hand slide to the block from there, and see if anything is in the way.
void Hunt()
{
  const int tries = 60;
  var t = hunt;
  if (huntTry++ >= tries || t.CubeGrid.GetCubeBlock(t.Position) == null)
  {
    hunted[t.EntityId] = now + 600;
    hunt = null;
    return;
  }
  Load();
  var up = joints[0].Axis;
  var center = t.GetPosition();
  for (int i = 0; i < joints.Count; i++)
  {
    var j = joints[i];
    double lo = j.R != null ? Math.Max(j.R.LowerLimitRad, -Math.PI) : j.P.MinLimit, hi = j.R != null ? Math.Min(j.R.UpperLimitRad, Math.PI) : j.P.MaxLimit;
    double to = lo + (hi - lo) * dice.NextDouble();
    if (i == 0 && huntTry % 4 != 0 && Endless(j))
    {
      // turn the arm toward the block, give or take
      var a = mTip - j.At; a -= up * Vector3D.Dot(a, up);
      var b = center - j.At; b -= up * Vector3D.Dot(b, up);
      to = j.Q + Math.Atan2(Vector3D.Dot(Vector3D.Cross(a, b), up), Vector3D.Dot(a, b)) + (dice.NextDouble() - 0.5) * 0.8;
    }
    Turn(i, to - j.Q);
  }
  var aim = mFwd;
  bool there = false;
  for (int k = 0; k < 40 && !there; k++)
  {
    if (Runtime.CurrentInstructionCount > Runtime.MaxInstructionCount * 0.6) return;
    var on = Nearest(t, mTip);
    var back = mTip - on;
    if (back.Length() < 0.05) back = mTip - center;
    if (back.Length() < 0.05) return;
    back.Normalize();
    // look at the block, but from wherever the hand happens to be
    aim = center - mTip;
    if (aim.Length() < 0.1) return;
    aim.Normalize();
    double err = Solve(on + back * gap * 0.7, aim, 10);
    if (err < tol && Vector3D.Dot(mFwd, aim) > 0.75) { there = true; break; }
    for (int i = 0; i < joints.Count; i++) Turn(i, Limit(joints[i], joints[i].V * 0.4));
  }
  if (!there || Bumps(t.CubeGrid) > 0) return;

  // nothing between the welder and the block?
  var g = t.CubeGrid;
  var own = g.GetCubeBlock(t.Position);
  var touch = Nearest(t, mTip);
  for (int k = 0; k <= 4; k++)
  {
    var c = g.WorldToGridInteger(mTip + (touch - mTip) * k / 4.3);
    if (c.IsInsideInclusiveEnd(t.Min, t.Max)) break;
    if (g.CubeExists(c)) return;
  }
  var world = MatrixD.Transpose(g.WorldMatrix);
  var found = new Job { Grid = g, Block = t.EntityId, Cell = own.Position, Side = Dirs.Length, Gap = 0 };
  found.Normal = Vector3D.TransformNormal(-mFwd, world);
  found.Local = Vector3D.TransformNormal(mTip - g.WorldMatrix.Translation, world);
  found.Fin = ModelPose();
  // and out again the way the welder points, as far as it goes
  var away = -mFwd;
  var from = mTip;
  found.Pre = found.Fin;
  for (int k = 0; k < 25; k++)
  {
    Solve(from + away * lift, -away, 10);
    for (int i = 0; i < joints.Count; i++) Turn(i, Limit(joints[i], joints[i].V * 0.4));
    if (Bumps(g) > 0) break;
    found.Pre = ModelPose();
  }
  hunted[t.EntityId] = now + 120;
  hunt = null;
  misses.Remove(t.EntityId);
  Go(S.Idle);
  job = found;
  Go(S.Travel);
}

// How much of a step the limits of a joint allow.
static double Limit(Joint j, double d)
{
  double lo = j.R != null ? j.R.LowerLimitRad : j.P.MinLimit, hi = j.R != null ? j.R.UpperLimitRad : j.P.MaxLimit;
  return Math.Max(lo, Math.Min(hi, j.Q + d)) - j.Q;
}

// How far the hand may move into the space of a block: to its middle.
double Deep(Job j)
{
  var t = GridTerminalSystem.GetBlockWithId(j.Block);
  if (t == null) return 0;
  var c = new Vector3D(t.Max - t.Min + 1) * j.Grid.GridSize / 2;
  var n = Vector3D.Normalize(j.Normal);
  return Math.Min(1.5, gap + Math.Abs(c.X * n.X) + Math.Abs(c.Y * n.Y) + Math.Abs(c.Z * n.Z));
}

void GiveUp(string why)
{
  var b = job.Block != 0 ? GridTerminalSystem.GetBlockWithId(job.Block) : null;
  note = why + (b != null ? b.CustomName : job.Anchor != 0 ? "armor" : "a scanned point");
  if (job.Block != 0)
  {
    if (state == S.Weld) { skip[job.Block] = now + RetryAfter; verdict[job.Block] = 7; }
    else
    {
      BadSide(job);
      int miss;
      misses.TryGetValue(job.Block, out miss);
      misses[job.Block] = miss + 1;
      verdict[job.Block] = 6;
      if (miss > 0) note = "Skipping " + JobName() + ": the arm can't get there. Run on to try it again";
    }
  }
  if (job.Anchor != 0) BadSide(job);
  if (state == S.Travel)
  {
    bool armor = job.Anchor != 0;
    job = null;
    if (armor) Go(S.Idle); else Next();
  }
  else Go(S.Retreat);
}

// ===================== armor =====================
void NoArmor()
{
  plates.Clear();
  skins.Clear();
  mended.Clear();
  armorAll = listing = false;
  plateBest = null;
  plateJob = null;
  plateHold = null;
  plateAt = plateDone = plateLost = 0;
}

// Where is the closest player, and which way do they face?
void FindYou()
{
  double least = double.MaxValue;
  var root = joints[0].B.GetPosition();
  foreach (var s in sensors)
  {
    seen.Clear();
    s.DetectedEntities(seen);
    foreach (var e in seen)
    {
      double far = Vector3D.Distance(e.Position, root);
      if (e.Type != MyDetectedEntityType.CharacterHuman || far >= least) continue;
      least = far;
      you = e.Position;
      youSeen = now;
      youSpeed = e.Velocity.Length();
      var up = joints[0].B.WorldMatrix.Up;
      youFront = e.Orientation.Forward;
      youFront -= up * Vector3D.Dot(youFront, up);
      if (youFront.Length() > 0.3) youFront.Normalize(); else youFront = Vector3D.Zero;     // looking straight up or down: all around
    }
  }
  if (now - youSeen > 3) you = null;       // the sensor may be on the arm and look away for a moment
}

// Distance from the player to the closest part of the arm, as it is now.
bool TooClose()
{
  for (int i = 1; i <= joints.Count; i++)
  {
    var a = joints[i - 1].B.GetPosition();
    var b = i < joints.Count ? joints[i].B.GetPosition() : Tip();
    var d = b - a;
    double f = MathHelper.Clamp(Vector3D.Dot(you.Value - a, d) / Math.Max(0.01, d.LengthSquared()), 0, 1);
    if (i > 1 && Vector3D.Distance(you.Value, a + d * f) < KeepOff * 0.6 + wide / 2) return true;
  }
  return false;
}

bool Turned() { return !you.HasValue || Vector3D.Distance(you.Value, listFrom) > 1 || Vector3D.Dot(youFront, listFront) < 0.85 && youFront + listFront != Vector3D.Zero; }

// Is this spot in front of the player, but not too close to them?
bool Ahead(Vector3D p)
{
  var d = p - listFrom;
  double far = d.Length();
  if (far < KeepOff + wide / 2 || far > FollowFar) return false;
  if (listFront == Vector3D.Zero) return true;
  var up = joints[0].B.WorldMatrix.Up;
  d -= up * Vector3D.Dot(d, up);
  double ahead = Vector3D.Dot(d, listFront);
  return ahead > 0 && (d - listFront * ahead).Length() < Math.Max(1.2, ahead * 0.3);
}

// Stays where it is while there is nothing to do near the player, and goes home when they are gone.
void Follow()
{
  if (!you.HasValue || Turned()) { plates.Clear(); skins.Clear(); plateBest = null; plateJob = plateHold = null; plateAt = 0; listing = false; }
  if (!you.HasValue) { if (!atHome) Go(S.Homing); else foreach (var j in joints) SetV(j, 0); return; }
  if (plates.Count > 0 || plateJob != null || listing)
  {
    lastPlate = now;
    Armor();
    return;
  }
  foreach (var j in joints) SetV(j, 0);
  if (youSpeed > 0.5) return;              // wait until they stand still
  if (Turned() || now > listNext)
  {
    listNext = now + 3;
    listFrom = you.Value;
    listFront = youFront;
    listing = true;
    frontAll = frontOpen = 0;
    skins.Clear();
    GridTerminalSystem.GetBlocks(blocks);
    var known = new HashSet<long>(armGrids);
    foreach (var b in blocks) if (known.Add(b.CubeGrid.EntityId)) skins.Add(b);
    Box();
  }
  else if (!atHome && now - lastPlate > 30) Go(S.Homing);
}

static string PlateKey(IMyCubeGrid g, Vector3I c) { return g.EntityId + ":" + c.X + ":" + c.Y + ":" + c.Z; }

// Next piece of armor work: list what there is, then one place after the other. False = nothing to do.
bool Armor()
{
  // did a ship leave?
  long last = 0;
  bool gone = false;
  if (plateAt == 0)
    for (int i = plates.Count - 1; i >= 0; i--)
    {
      if (plates[i].Anchor != last) { last = plates[i].Anchor; gone = GridTerminalSystem.GetBlockWithId(last) == null; }
      if (gone) plates.RemoveAt(i);
    }
  if (plateJob != null && GridTerminalSystem.GetBlockWithId(plateJob.Anchor) == null) plateJob = null;
  if (plateJob != null)
  {
    var j = plateJob;
    if (Rehearse(j)) { plateJob = null; job = j; Go(S.Travel); return true; }
    if (ready != null && !j.Again) { j.Again = true; return true; }
    plateJob = null;
    BadPlate(j);
    return true;
  }
  if (plates.Count > 0) { PickPlate(); return true; }
  if (follow && !listing) return false;
  if (!listing)
  {
    if (plateDone + plateLost > 0)
    {
      note = "Armor: went over " + plateDone + " blocks" + (plateLost > 0 ? ", " + plateLost + " can't be reached" : "");
      plateDone = plateLost = 0;
    }
    if (ArmorNear <= 0) mended.Clear();
    if (!armorAll && mended.Count == 0) return false;
    listing = true;
    skins.Clear();
    GridTerminalSystem.GetBlocks(blocks);
    var known = new HashSet<long>(armGrids);
    foreach (var b in blocks)
    {
      long id = b.CubeGrid.EntityId;
      if (known.Contains(id)) continue;
      known.Add(id);
      bool wanted = armorAll;
      foreach (var m in mended) if (m.Key == id) wanted = true;
      if (wanted) skins.Add(b);
    }
    Box();
    return true;
  }
  if (skins.Count == 0) { listing = armorAll = false; mended.Clear(); return plates.Count > 0; }
  List();
  return true;
}

// The part of the next grid that is within reach.
void Box()
{
  if (skins.Count == 0) return;
  var g = skins[skins.Count - 1].CubeGrid;
  var c = g.WorldToGridInteger(follow ? listFrom + listFront * FollowFar * 0.5 : joints[0].B.GetPosition());
  var r = new Vector3I((int)Math.Ceiling((follow ? listFront == Vector3D.Zero ? FollowFar : FollowFar * 0.6 : reach) / g.GridSize));
  skinLo = skinAt = Vector3I.Max(g.Min, c - r);
  skinHi = Vector3I.Min(g.Max, c + r);
}

void List()
{
  var b = skins[skins.Count - 1];
  var g = b.CubeGrid;
  double size = g.GridSize;
  int free = (int)Math.Ceiling((lift + tool + gap) / size);
  var root = joints[0].B.GetPosition();
  bool done = GridTerminalSystem.GetBlockWithId(b.EntityId) == null || skinLo.X > skinHi.X || skinLo.Y > skinHi.Y || skinLo.Z > skinHi.Z;
  while (!done && Runtime.CurrentInstructionCount < Runtime.MaxInstructionCount * 0.3)
  {
    var c = skinAt;
    if (++skinAt.X > skinHi.X)
    {
      skinAt.X = skinLo.X;
      if (++skinAt.Y > skinHi.Y) { skinAt.Y = skinLo.Y; if (++skinAt.Z > skinHi.Z) done = true; }
    }
    if (!g.CubeExists(c)) continue;
    int bad = 0;
    for (int i = 0; i < 6; i++) if (g.CubeExists(c + Dirs[i])) bad |= 1 << i;
    if (bad == 63 || g.GetCubeBlock(c) != null) continue;          // inside, or a machine block
    if (follow)
    {
      double until;
      if (!Ahead(g.GridIntegerToWorld(c))) continue;
      frontAll++;
      if (seenPlates.TryGetValue(PlateKey(g, c), out until) && until > now) continue;
    }
    else if (!armorAll)
    {
      bool near = false;
      foreach (var m in mended) if (m.Key == g.EntityId && Vector3D.Distance(m.Value, new Vector3D(c) * size) < ArmorNear + size / 2) near = true;
      if (!near) continue;
    }
    var p = g.GridIntegerToWorld(c);
    if (Vector3D.Distance(p, root) > reach || Under(p) || g == foot && !Standing(p) || g.IsStatic && Outside(p)) continue;
    for (int i = 0; i < 6; i++)
      for (int k = 2; k <= free && (bad & 1 << i) == 0; k++) if (g.CubeExists(c + Dirs[i] * k)) bad |= 1 << i;
    for (int i = 6; i < Dirs.Length; i++) if (!Beside(g, c, i)) bad |= 1 << i;
    if (bad == NoSide) { plateLost++; continue; }
    frontOpen++;
    plates.Add(new Plate { Grid = g, Anchor = b.EntityId, Cell = c, Bad = bad });
  }
  if (done) { skins.RemoveAt(skins.Count - 1); Box(); }
}

// The closest place to go on, preferably without turning the hand. Looks at some of them per tick.
void PickPlate()
{
  if (plateBest == null && plateAt == 0) plateScore = double.MaxValue;
  var tip = Tip();
  var back = atHome ? -FromBaseDir(homeFwd) : -Fwd();
  var root = joints[0].B.GetPosition();
  int end = Math.Min(plates.Count, plateAt + 30);
  for (; plateAt < end; plateAt++)
  {
    var q = plates[plateAt];
    var p = q.Grid.GridIntegerToWorld(q.Cell);
    double far = Vector3D.Distance(p, tip);
    if (far > plateScore + 1) continue;
    for (int i = 0; i < Dirs.Length; i++)
    {
      if ((q.Bad & 1 << i) != 0) continue;
      var n = Vector3D.Normalize(Vector3D.TransformNormal(new Vector3D(Dirs[i]), q.Grid.WorldMatrix));
      double score = far + (i < 6 ? 0 : 1) - Vector3D.Dot(n, back) * 2 - Vector3D.Dot(n, Vector3D.Normalize(root - p));
      if (score >= plateScore) continue;
      plateScore = score;
      plateBest = q;
      plateJob = PlateJob(q, i);
    }
  }
  if (plateAt < plates.Count) { if (plateJob != null) { plateHold = plateJob; plateJob = null; } return; }
  if (plateJob == null) plateJob = plateHold;
  plateHold = null;
  plateBest = null;
  plateAt = 0;
}
Job plateHold;
static readonly int NoSide = (1 << Dirs.Length) - 1;

// The middle of the open sides of a block that face a slanted way in.
static Vector3D Open(IMyCubeGrid g, Vector3I c, Vector3I d)
{
  var o = Vector3D.Zero;
  if (d.X != 0 && !g.CubeExists(c + new Vector3I(d.X, 0, 0))) o.X = d.X * 0.5;
  if (d.Y != 0 && !g.CubeExists(c + new Vector3I(0, d.Y, 0))) o.Y = d.Y * 0.5;
  if (d.Z != 0 && !g.CubeExists(c + new Vector3I(0, 0, d.Z))) o.Z = d.Z * 0.5;
  return o;
}

// Is there room for the hand on a slanted way in to an armor block?
bool Beside(IMyCubeGrid g, Vector3I c, int side)
{
  var d = Dirs[side];
  var o = Open(g, c, d);
  if (o == Vector3D.Zero) return false;
  var line = Vector3D.Normalize(new Vector3D(d));
  var along = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(line));
  if (d.X == 0) along = new Vector3D(1, 0, 0); else if (d.Y == 0) along = new Vector3D(0, 1, 0); else if (d.Z == 0) along = new Vector3D(0, 0, 1);
  var across = Vector3D.Cross(line, along);
  double size = g.GridSize;
  for (double s = gap; s <= gap + lift + tool; s += Math.Max(size, 0.5))
    for (int i = -1; i <= 1; i++)
      for (int j = -1; j <= 1; j++)
      {
        var p = new Vector3D(c) + o + (line * s + (across * i + along * j) * wide * 0.45) / size;
        if (g.CubeExists(new Vector3I((int)Math.Round(p.X), (int)Math.Round(p.Y), (int)Math.Round(p.Z)))) return false;
      }
  return true;
}


Vector3D FromBaseDir(Vector3D v) { return Vector3D.TransformNormal(v, foot.WorldMatrix); }

Job PlateJob(Plate q, int side)
{
  var d = new Vector3D(Dirs[side]);
  var o = side < 6 ? d * 0.5 : Open(q.Grid, q.Cell, Dirs[side]);
  d.Normalize();
  return new Job { Grid = q.Grid, Anchor = q.Anchor, Cell = q.Cell, Side = side, Normal = d, Local = (new Vector3D(q.Cell) + o) * q.Grid.GridSize, Gap = gap };
}

// This side of the block can't be reached. Far off? Then the ones right next to it can't either.
void BadPlate(Job j)
{
  for (int i = plates.Count - 1; i >= 0; i--)
  {
    var q = plates[i];
    if (q.Grid != j.Grid || (q.Cell - j.Cell).RectangularLength() > (miss > 1 ? 1 : 0)) continue;
    q.Bad |= 1 << j.Side;
    if (q.Bad == NoSide) { seenPlates[PlateKey(q.Grid, q.Cell)] = now + 600; plates.RemoveAt(i); plateLost++; }
  }
}

// The welder reaches the blocks around the one it points at as well.
void Covered(Job j)
{
  double size = j.Grid.GridSize;
  for (int i = plates.Count - 1; i >= 0; i--)
    if (plates[i].Grid == j.Grid && Vector3D.Distance(new Vector3D(plates[i].Cell), new Vector3D(j.Cell)) * size < step * 0.8 + 0.01) { seenPlates[PlateKey(j.Grid, plates[i].Cell)] = now + 600; plates.RemoveAt(i); plateDone++; }
}

// Along the same flat surface the hand can go on without backing off.
void Slide()
{
  Plate to = null;
  int least = int.MaxValue;
  foreach (var q in plates)
  {
    if (q.Grid != job.Grid || (q.Bad & 1 << job.Side) != 0) continue;
    var d = q.Cell - job.Cell;
    var a = Dirs[job.Side];
    if (d.X * a.X != 0 || d.Y * a.Y != 0 || d.Z * a.Z != 0) continue;
    int far = d.RectangularLength();
    if (far >= least || far * q.Grid.GridSize > step * 2.5) continue;
    least = far;
    to = q;
  }
  if (to != null)
  {
    var next = PlateJob(to, job.Side);
    bool clear = true;
    for (int k = 1; k < 4; k++)
    {
      var c = (new Vector3D(job.Cell) * (4 - k) + new Vector3D(to.Cell) * k) / 4 + new Vector3D(Dirs[job.Side]);
      if (job.Grid.CubeExists(new Vector3I((int)Math.Round(c.X), (int)Math.Round(c.Y), (int)Math.Round(c.Z)))) clear = false;
    }
    if (clear && Rehearse(next)) { job = next; Go(S.Approach); return; }
  }
  Go(S.Retreat);
}

// ===================== camera scan =====================
// Keep the rest pose, turn it to eight sides one after the other and tilt the hand to look out and down. Anything that is not the base
// and stands within reach gets scanned from there and welded, once. Again if it moves, comes back, or after LookAgain.
void LookAround()
{
  if (view >= views)
  {
    // forget what has left
    foreach (var k in new List<string>(looked.Keys)) if (!around.ContainsKey(long.Parse(k.Split(':')[0]))) looked.Remove(k);
    around.Clear();
    sight = "Last look: " + (sawWork > 0 ? "saw something to weld" : sawArm > views * LookWide * LookHigh / 2 ? "the arm itself blocks the camera" :
      sawFar > 0 ? "only things out of reach" : sawLow > 0 ? "only floor and lower things" : "saw nothing");
    sawArm = sawFar = sawLow = sawWork = 0;
    view = 0;
    lookNext = now + LookEvery;
    round = false;
    Go(S.Homing);
    return;
  }
  var turn = joints[0];
  if (folded && !lookReady)
  {
    if (ready == null) { if (readyTry < 40) FindReady(); else { note = "Can't look around: no room to unfold"; round = false; Go(S.Homing); } return; }
    int up1 = GoTo(ready, null, false);
    if (up1 < 0) { note = "Can't look around: no room to unfold"; round = false; Go(S.Homing); }
    if (up1 < 1) return;
    lookReady = true;
    FindTilt();
    route = null;
    routeTry = 0;
    return;
  }
  if (ray < 0)
  {
    for (int i = 0; i < joints.Count; i++) joints[i].Goal = folded ? ready[i] : joints[i].Home;
    double a = turn.Home + view * MathHelper.TwoPi / views;
    if (a > turn.R.UpperLimitRad - 0.01) a -= MathHelper.TwoPi;
    if (a < turn.R.LowerLimitRad) { view++; return; }    // it can't turn that far
    turn.Goal = a;
    if (tilt != null) tilt.Goal = tiltTo;
    lookPose = new double[joints.Count];
    for (int i = 0; i < lookPose.Length; i++) lookPose[i] = joints[i].Goal;
    route = null;
    routeTry = 0;
    ray = 0;
    stall = 0;
    bestErr = double.MaxValue;
  }
  if (ray == 0)
  {
    int got = GoTo(lookPose, null, false);
    if (got < 0) { view++; ray = -1; }                   // something is in the way there
    if (got < 1) return;
    cam.EnableRaycast = true;
    stall = 0;
  }
  var root = turn.B.GetPosition();
  double range = reach + 2;
  for (int k = 0; k < 20 && ray < LookWide * LookHigh && cam.CanScan(range); k++, ray++)
  {
    stall = 0;
    var e = cam.Raycast(range, Angle(ray / LookWide, LookHigh, 43), Angle(ray % LookWide, LookWide, 43));
    if (e.IsEmpty() || !e.HitPosition.HasValue || !IsGrid(e)) continue;
    if (armGrids.Contains(e.EntityId)) { sawArm++; continue; }
    if (Under(e.HitPosition.Value) || e.EntityId == foot.EntityId && !Standing(e.HitPosition.Value)) { sawLow++; continue; }
    around[e.EntityId] = e.Position;
    if (Vector3D.Distance(e.HitPosition.Value, root) > reach || Outside(e.HitPosition.Value)) { sawFar++; continue; }
    sawWork++;
    if (e.Velocity.Length() > 0.2f || !InView(e.HitPosition.Value)) continue;
    var key = e.EntityId + ":" + view;
    Vector3D was;
    double when;
    if (looked.TryGetValue(key, out was) && Vector3D.Distance(was, e.Position) < 1 && lookedAt.TryGetValue(key, out when) && now - when < LookAgain) continue;
    looked[key] = e.Position;
    lookedAt[key] = now;
    visitor = 0;
    StartScan(false);
    target = e.EntityId;
    targetTurn = e.Orientation;
    return;
  }
  if (ray >= LookWide * LookHigh) { view++; ray = -1; }
  else if ((stall += Dt) > 10) { note = "The camera can't scan. Is it powered?"; view = views; }
}

// Which joint points the hand 60 degrees down and away from the arm, seen from the rest pose?
void FindTilt()
{
  tilt = null;
  var up = joints[0].B.WorldMatrix.Up;
  var outward = Tip() - joints[0].B.GetPosition();
  outward -= up * Vector3D.Dot(outward, up);
  if (outward.Length() < 1) return;
  outward.Normalize();
  double high = Math.Max(tool, Vector3D.Dot(Tip() - foot.GetPosition(), up));
  views = Math.Max(8, Math.Min(16, (int)Math.Ceiling(MathHelper.TwoPi * Vector3D.Dot(Tip() - joints[0].B.GetPosition(), outward) / (high * 1.5))));
  var side = Vector3D.Cross(up, outward);
  for (int i = joints.Count - 1; i > 0 && tilt == null; i--)
  {
    var r = joints[i].R;
    if (r == null || Math.Abs(Vector3D.Dot(r.WorldMatrix.Down, side)) < 0.7) continue;
    double now = Math.Atan2(Vector3D.Dot(Fwd(), up), Vector3D.Dot(Fwd(), outward));   // height of the view, + = up
    double up1 = Vector3D.Dot(r.WorldMatrix.Down, side) > 0 ? -1 : 1;                 // which way raises it
    tilt = joints[i];
    tiltTo = Math.Max(r.LowerLimitRad, Math.Min(r.UpperLimitRad, r.Angle + up1 * MathHelper.WrapAngle((float)(-Math.PI / 3 - now))));
  }
}

static float Angle(int i, int count, double max) { return (float)((i * 2.0 / (count - 1) - 1) * max); }

// Every view covers its own slice around the arm, so nothing is done twice.
bool InView(Vector3D p)
{
  var up = joints[0].B.WorldMatrix.Up;
  var a = p - joints[0].B.GetPosition();
  var b = cam.GetPosition() - joints[0].B.GetPosition();
  a -= up * Vector3D.Dot(a, up);
  b -= up * Vector3D.Dot(b, up);
  if (a.Length() < 0.1 || b.Length() < 0.1) return true;
  return Vector3D.Dot(Vector3D.Normalize(a), Vector3D.Normalize(b)) > Math.Cos(Math.PI / views * 1.1);
}

// The side of the object a scanned point is on: across its closest neighbors, then the nearest axis of the
// object from where the hand can come straight in. Zero = there is none.
Vector3D Face(Vector2I k, Vector3D back)
{
  var c = hits[k];
  var n = Vector3D.Zero;                        // no close neighbors: too uncertain, leave the point out
  double near = step * 4;
  for (int q = 0; q < 4; q++)
  {
    Vector3D a, b;
    if (!hits.TryGetValue(new Vector2I(k.X + (q & 1) * 2 - 1, k.Y), out a) || !hits.TryGetValue(new Vector2I(k.X, k.Y + (q & 2) - 1), out b)) continue;
    double size = (a - c).Length() + (b - c).Length();
    var x = Vector3D.Cross(a - c, b - c);
    if (size >= near || x.LengthSquared() < 1e-4) continue;
    near = size;
    n = Vector3D.Normalize(x) * (Vector3D.Dot(x, back) < 0 ? -1 : 1);
  }
  var best = Vector3D.Zero;
  double most = 0.3;
  for (int i = 0; i < 6; i++)
  {
    var d = Dirs[i];
    var w = Vector3D.TransformNormal(new Vector3D(d), targetTurn);
    double s = Vector3D.Dot(w, n);
    if (s < 0.9 || s <= most || Vector3D.Dot(w, back) < 0.05) continue;
    bool free = true;
    foreach (var h in hits.Values)
    {
      double out1 = Vector3D.Dot(h - c, w);
      if (out1 > gap * 2 && (h - c - w * out1).Length() < tool * 0.5) { free = false; break; }
    }
    if (free) { most = s; best = w; }
  }
  return best;
}

void StartScan(bool projection)
{
  wantScan = false;
  projScan = projection;
  target = 0;
  if (projection) { projLeft = proj.RemainingBlocks; visitor = 0; }
  ray = 0;
  hits.Clear();
  path.Clear();
  cam.EnableRaycast = true;
  foreach (var j in joints) SetV(j, 0);
  Go(S.Scan);
}

void Scan()
{
  var m = cam.WorldMatrix;
  double step = target != 0 ? this.step * 0.7 : this.step;   // slanted view: points land farther apart
  int total = ScanRays * ScanRays;
  double range = target != 0 ? reach + 2 : ScanRange;
  for (int k = 0; k < 20 && ray < total && cam.CanScan(range); k++, ray++)
  {
    stall = 0;
    float yaw = Angle(ray % ScanRays, ScanRays, target != 0 ? 43 : ScanAngle);
    float pitch = Angle(ray / ScanRays, ScanRays, target != 0 ? 43 : ScanAngle);
    var e = cam.Raycast(range, pitch, yaw);
    if (e.IsEmpty() || !e.HitPosition.HasValue || !IsGrid(e) || armGrids.Contains(e.EntityId)) continue;
    if (target != 0 && (e.EntityId != target || !InView(e.HitPosition.Value))) continue;
    // a projection grows out of the projector's own grid; otherwise the workshop itself is not a target
    if (projScan ? e.EntityId != proj.CubeGrid.EntityId : e.EntityId == foot.EntityId && (target == 0 || !Standing(e.HitPosition.Value)) || Under(e.HitPosition.Value) || target != 0 && Outside(e.HitPosition.Value)) continue;
    var d = e.HitPosition.Value - m.Translation;
    var key = new Vector2I((int)Math.Round(Vector3D.Dot(d, m.Right) / step), (int)Math.Round(Vector3D.Dot(d, m.Up) / step));
    Vector3D old;
    if (!hits.TryGetValue(key, out old) || d.LengthSquared() < (old - m.Translation).LengthSquared()) hits[key] = e.HitPosition.Value;
  }
  if (ray < total)
  {
    if ((stall += Dt) > 10) { note = "The camera can't scan. Is it powered?"; projRetry = now + RetryAfter; Go(S.Homing); }
    return;
  }

  var inv = MatrixD.Transpose(foot.WorldMatrix);
  var normal = Vector3D.TransformNormal(m.Backward, inv);
  var root = joints[0].B.GetPosition();
  var keys = new List<Vector2I>(hits.Keys);
  keys.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : (a.Y & 1) == 0 ? a.X.CompareTo(b.X) : b.X.CompareTo(a.X));
  // stay clear of raised edges, and leave room for the block a projection is about to get
  double off = projScan ? proj.CubeGrid.GridSize + 0.3 : gap * 2;
  foreach (var k in keys)
  {
    if (Vector3D.Distance(hits[k], root) >= reach) continue;
    if (target != 0)
    {
      var face = Face(k, m.Backward);
      if (face.LengthSquared() < 0.5) continue;
      normal = Vector3D.TransformNormal(face, inv);
    }
    path.Add(new Job { Grid = foot, Local = ToBase(hits[k]), Normal = normal, Gap = off });
  }
  note = "Scan: " + hits.Count + " points seen, " + path.Count + " in reach";
  if (path.Count == 0) { if (projScan) projRetry = now + RetryAfter; projScan = false; }
  job = null;
  if (path.Count > 0) Next(); else Go(S.Homing);
}

// ===================== movement =====================
Vector3D Tip()
{
  var p = Vector3D.Zero;
  foreach (var w in welders) p += w.GetPosition();
  return p / welders.Count + Fwd() * tool;
}

Vector3D Fwd() { return welders[0].WorldMatrix.Forward; }
Vector3D ToBase(Vector3D world) { return Vector3D.TransformNormal(world - foot.WorldMatrix.Translation, MatrixD.Transpose(foot.WorldMatrix)); }
Vector3D FromBase(Vector3D local) { return Vector3D.Transform(local, foot.WorldMatrix); }

bool Stalled(double err)
{
  if (err < bestErr - 0.05) { bestErr = err; stall = 0; }
  else stall += Dt;
  return stall > 5;
}

// Moves the hand toward a point while turning it toward a direction. The point comes first: aiming only
// uses the freedom that is left. Damped least squares on the joints as they are now. Returns meters left.
double Drive(Vector3D goal, Vector3D aim, double speed)
{
  Load();
  double err = Solve(goal, aim, speed);
  foreach (var j in joints) SetV(j, j.V);
  return err;
}

Vector3D mTip, mFwd;

void Load()
{
  mTip = Tip();
  mFwd = Fwd();
  foreach (var j in joints)
  {
    j.At = j.B.GetPosition();
    j.Axis = j.R != null ? j.R.WorldMatrix.Down : j.P.WorldMatrix.Up;   // a growing angle turns clockwise seen from the top
    j.Q = j.Pos;
  }
}

// Puts the model in the ready pose, turned toward a point.
void Ready(Vector3D to)
{
  for (int i = 1; i < joints.Count; i++) Turn(i, Limit(joints[i], ready[i] - joints[i].Q));
  var j = joints[0];
  var up = j.Axis;
  var a = mTip - j.At; a -= up * Vector3D.Dot(a, up);
  var b = to - j.At; b -= up * Vector3D.Dot(b, up);
  double turn = Math.Atan2(Vector3D.Dot(Vector3D.Cross(a, b), up), Vector3D.Dot(a, b));
  if (!Endless(j) && Limit(j, turn) != turn) turn += turn > 0 ? -MathHelper.TwoPi : MathHelper.TwoPi;
  Turn(0, Limit(j, turn));
}

// One try per tick: hand a third of the way out, two meters over the floor, looking down and a bit outward, joints far from their limits.
void FindReady()
{
  if (readyTry++ == 0) { ready = null; readyScore = double.MaxValue; }
  Load();
  var up = joints[0].B.WorldMatrix.Up;
  var root = joints[0].At;
  var side = Tip() - root;
  side -= up * Vector3D.Dot(side, up);
  if (side.Length() < 0.3) side = Vector3D.CalculatePerpendicularVector(up);
  side.Normalize();
  for (int i = 1; i < joints.Count; i++)
  {
    var j = joints[i];
    double lo = j.R != null ? Math.Max(j.R.LowerLimitRad, -Math.PI) : j.P.MinLimit, hi = j.R != null ? Math.Min(j.R.UpperLimitRad, Math.PI) : j.P.MaxLimit;
    Turn(i, lo + (hi - lo) * dice.NextDouble() - j.Q);
  }
  var bottom = root - up * Height(root);
  if (!Imagine(bottom + side * reach * 0.33 + up * (deck + 2 + lift * 0.5), Vector3D.Normalize(side * 0.4 - up), 0.8) || Bumps(null) > 0) return;
  double score = 0;
  for (int i = 1; i < joints.Count; i++)
  {
    var j = joints[i];
    double lo = j.R != null ? j.R.LowerLimitRad : j.P.MinLimit, hi = j.R != null ? j.R.UpperLimitRad : j.P.MaxLimit;
    if (hi - lo > 14 || hi - lo < 0.01) continue;
    double off = (j.Q - (lo + hi) / 2) / (hi - lo) * 2;
    score += off * off * off * off;
  }
  if (score < readyScore) { readyScore = score; ready = ModelPose(); }
}

// Goes through the whole move without moving anything: can the hand get to the job and to the point above it?
bool Rehearse(Job t)
{
  var n = Vector3D.TransformNormal(t.Normal, t.Grid.WorldMatrix);
  var p = Vector3D.Transform(t.Local, t.Grid.WorldMatrix) + n * t.Gap;
  Load();
  if (ready != null && (atHome || t.Again)) Ready(p);
  nearly = false;
  double exact = t.Side < 6 ? 0.8 : 0.93;       // a slanted way in is narrow
  for (int i = 0; i < 2; i++)
  {
    bool there = Imagine(i == 0 ? p + n * lift : p, -n, exact);
    if (i == 0) t.Pre = ModelPose(); else t.Fin = ModelPose();
    if (!there)
    {
      // continue to the block itself: maybe only the last bit is missing
      if (i == 0) { double m0 = miss; string w0 = why; Imagine(p, -n, exact); if (miss > m0) { miss = m0; why = w0; } }
      nearly = Vector3D.Distance(mTip, p) < Close && Vector3D.Dot(mFwd, -n) > 0.5 && Free(t.Grid);
      miss = Vector3D.Distance(mTip, p);
      return false;
    }
    if (!Free(t.Grid))
    {
      // only a brush, as far as a model can tell: worth one careful try when nothing else works
      nearly = grazes <= 3 && Imagine(p, -n, exact) && (Free(t.Grid) || grazes <= 3);
      miss = 0;
      why = "the arm would hit the base";
      return false;
    }
  }
  return true;
}

// Is the rehearsed pose clear of the grid being worked on and of the base?
bool Free(IMyCubeGrid work)
{
  grazes = Crossed() * 4;
  var root = joints[0].At;
  for (int i = 1; i < joints.Count; i++)
  {
    var a = joints[i].At;
    var d = (i + 1 < joints.Count ? joints[i + 1].At : mTip) - a;
    int n = (int)(d.Length() / 0.8) + 1;
    for (int k = 1; k <= n; k++)
    {
      var p = a + d * k / n;
      if (Vector3D.DistanceSquared(p, root) < 9) continue;   // right at its own foot
      if (Near(p)) grazes += 4;
      if (work.CubeExists(work.WorldToGridInteger(p))) grazes++;
      else if (work != foot && foot.CubeExists(foot.WorldToGridInteger(p))) grazes++;
    }
  }
  return grazes == 0;
}

// Moves one joint of the model and everything after it.
void Turn(int i, double d)
{
  var j = joints[i];
  j.Q += d;
  if (j.R == null)
  {
    for (int m = i + 1; m < joints.Count; m++) joints[m].At += j.Axis * d;
    mTip += j.Axis * d;
    return;
  }
  var turn = MatrixD.CreateFromAxisAngle(j.Axis, d);
  for (int m = i + 1; m < joints.Count; m++)
  {
    joints[m].At = j.At + Vector3D.TransformNormal(joints[m].At - j.At, turn);
    joints[m].Axis = Vector3D.TransformNormal(joints[m].Axis, turn);
  }
  mTip = j.At + Vector3D.TransformNormal(mTip - j.At, turn);
  mFwd = Vector3D.TransformNormal(mFwd, turn);
}

double[] ModelPose() { var q = new double[joints.Count]; for (int i = 0; i < q.Length; i++) q[i] = joints[i].Q; return q; }

bool Imagine(Vector3D goal, Vector3D aim, double exact)
{
  const double dt = 0.4;
  double least = double.MaxValue;
  for (int k = 0, idle = 0; k < 90 && idle < 12; k++)
  {
    // the game stops a script that does too much in one tick
    if (Runtime.CurrentInstructionCount > Runtime.MaxInstructionCount * 0.7) { miss = 99; why = "it took too long to work out"; return false; }
    double err = Solve(goal, aim, 10), dot = Vector3D.Dot(mFwd, aim);
    if (err < tol && dot > exact) return true;
    if (err + (1 - dot) * 3 < least - 0.02) { least = err + (1 - dot) * 3; idle = 0; } else idle++;
    for (int i = 0; i < joints.Count; i++)
    {
      var j = joints[i];
      double lo = j.R != null ? j.R.LowerLimitRad : j.P.MinLimit, hi = j.R != null ? j.R.UpperLimitRad : j.P.MaxLimit;
      double d = Math.Max(lo, Math.Min(hi, j.Q + j.V * dt)) - j.Q;
      Turn(i, d);
    }
  }
  miss = (goal - mTip).Length();
  why = miss > tol ? "the hand stops " + miss.ToString("0.0") + " m short" : "the hand can't turn toward it";
  foreach (var j in joints) if (AtLimit(j, 1) || AtLimit(j, -1)) why += ", " + j.B.CustomName + " at its limit";
  return false;
}

// Joint speeds that bring the loaded pose closer to the goal. Returns meters left.
double Solve(Vector3D goal, Vector3D aim, double speed)
{
  var tip = mTip;
  var f = mFwd;
  var e = goal - tip;
  double err = e.Length();
  var v = e * 2;
  if (v.Length() > speed) v *= speed / v.Length();

  var turn = Vector3D.Cross(f, aim);
  if (Vector3D.Dot(f, aim) < 0)
    turn = turn.LengthSquared() > 1e-4 ? Vector3D.Normalize(turn) : Vector3D.CalculatePerpendicularVector(f);

  foreach (var j in joints)
  {
    j.Locked = false;
    if (j.R != null)
    {
      j.Col = Vector3D.Cross(j.Axis, tip - j.At);
      j.Z = Vector3D.Dot(j.Axis, turn) * 1.2;
    }
    else { j.Col = j.Axis; j.Z = 0; }
  }

  for (int pass = 0; pass <= joints.Count; pass++)
  {
    double xx = Damping, yy = Damping, zz = Damping, xy = 0, xz = 0, yz = 0;
    var r = v;
    foreach (var j in joints)
    {
      if (j.Locked) continue;
      double w = j.R != null ? RotorWeight : 1;
      var c = j.Col;
      xx += w * c.X * c.X; yy += w * c.Y * c.Y; zz += w * c.Z * c.Z;
      xy += w * c.X * c.Y; xz += w * c.X * c.Z; yz += w * c.Y * c.Z;
      r -= c * j.Z;
    }
    Vector3D a = new Vector3D(xx, xy, xz), b = new Vector3D(xy, yy, yz), d = new Vector3D(xz, yz, zz);
    double det = Vector3D.Dot(a, Vector3D.Cross(b, d));
    var y = (Vector3D.Cross(b, d) * r.X + Vector3D.Cross(d, a) * r.Y + Vector3D.Cross(a, b) * r.Z) / det;

    bool again = false;
    foreach (var j in joints)
    {
      if (j.Locked) { j.V = 0; continue; }
      j.V = j.Z + (j.R != null ? RotorWeight : 1) * Vector3D.Dot(j.Col, y);
      if (AtLimit(j, j.V)) { j.Locked = again = true; }
    }
    if (!again) break;
  }

  double over = 1;
  foreach (var j in joints) over = Math.Max(over, Math.Abs(j.V) / j.Max);
  foreach (var j in joints) j.V /= over;
  return err;
}

static bool AtLimit(Joint j, double v)
{
  double lo = j.R != null ? j.R.LowerLimitRad : j.P.MinLimit;
  double hi = j.R != null ? j.R.UpperLimitRad : j.P.MaxLimit;
  return v < 0 ? j.Q < lo + 0.01 : j.Q > hi - 0.01;
}

// ===================== getting around obstacles =====================
// A route is a list of joint poses. It is tried on the model first, with room for the thickness of the arm:
// straight there, by the rest pose, or up over everything and down again. If none works, random variations.
// When it bumps into something, it backs up the way it came, remembers the pose and tries another way.
const int Routes = 4, Variations = 14, MaxBumps = 6;
readonly Random dice = new Random();
class Bump { public double[] Q; public double Until; }
readonly List<Bump> bumps = new List<Bump>();
readonly List<double[]> trail = new List<double[]>();   // the last poses on the way
readonly List<double[]> crumbs = new List<double[]>();  // the way here from the rest pose. It was free, so it is a way back
bool retrace, retraced;
double[] backTo;
int bumped;
List<double[]> route;
int routeTry, routeAt;
bool routeMoved;
double looseUntil;                  // pulling the hand back out of whatever it got caught on
Vector3D looseTo;
int homeFails;
double homeSince;
IMyCubeGrid lastGrid;               // what was worked on last, the way home goes around it

double[] Now() { var q = new double[joints.Count]; for (int i = 0; i < q.Length; i++) q[i] = joints[i].Pos; return q; }

List<double[]> MakeRoute(int kind, double[] goal)
{
  var way = new List<double[]>();
  if (kind >= Routes)
  {
    // fold somewhere between the rest pose and straight up, turn either way, unfold
    var q = Now();
    for (int i = 1; i < q.Length; i++)
    {
      var j = joints[i];
      double v = j.Home + (Up(i) - j.Home) * dice.NextDouble();
      if (j.R != null) v = Math.Max(j.R.LowerLimitRad, Math.Min(j.R.UpperLimitRad, v + dice.NextDouble() - 0.5));
      q[i] = v;
    }
    way.Add((double[])q.Clone());
    double d = Diff(joints[0], goal[0], q[0]);
    if (kind % 2 == 1 && Math.Abs(d) > 0.3 && Endless(joints[0]))
    {
      q[0] -= Math.Sign(d) * (Math.PI - Math.Abs(d) / 2);      // half of the long way round
      way.Add((double[])q.Clone());
    }
    q[0] = goal[0];
    way.Add((double[])q.Clone());
  }
  else if (kind > 0)
  {
    // fold (rest pose, or all joints straight = up), turn, unfold
    var q = Now();
    if (kind == 3)
    {
      // the lowest joint first, and last on the way down
      if (q.Length > 1) q[1] = Up(1);
      way.Add((double[])q.Clone());
    }
    for (int i = 1; i < q.Length; i++) q[i] = kind == 1 ? joints[i].Home : Up(i);
    way.Add((double[])q.Clone());
    q[0] = goal[0];
    way.Add((double[])q.Clone());
    if (kind == 3)
    {
      for (int i = 2; i < q.Length; i++) q[i] = goal[i];
      way.Add((double[])q.Clone());
    }
  }
  way.Add(goal);
  return way;
}

double Up(int i) { var j = joints[i]; return j.R != null ? Math.Max(j.R.LowerLimitRad, Math.Min(j.R.UpperLimitRad, 0)) : j.P.MinLimit; }

static double Diff(Joint j, double to, double from)
{
  double d = to - from;
  return Endless(j) ? MathHelper.WrapAngle((float)d) : d;
}

static bool Endless(Joint j) { return j.R != null && j.R.LowerLimitRad < -7 && j.R.UpperLimitRad > 7; }

// How close the modeled arm is to a pose, as the biggest difference of any joint.
double Off(double[] q)
{
  double most = 0;
  for (int i = 0; i < q.Length; i++) most = Math.Max(most, Math.Abs(Diff(joints[i], q[i], joints[i].Q)) * (joints[i].R != null ? 1 : 0.15));
  return most;
}

bool Clear(List<double[]> way, IMyCubeGrid work)
{
  Load();
  int start = Bumps(work);
  // what touches at the very end is the rehearsal's business
  var keep = way[way.Count - 1];
  for (int i = 0; i < joints.Count; i++) Turn(i, Diff(joints[i], keep[i], joints[i].Q));
  int end = Bumps(work);
  Load();
  bumps.RemoveAll(b => now > b.Until);
  var from = new double[bumps.Count];
  for (int b = 0; b < from.Length; b++) from[b] = Off(bumps[b].Q);
  foreach (var q in way)
  {
    double most = 0;
    for (int i = 0; i < q.Length; i++) most = Math.Max(most, Math.Abs(Diff(joints[i], q[i], joints[i].Q)) * (joints[i].R != null ? 1 : 0.15));
    int steps = Math.Max(1, (int)Math.Ceiling(most / 0.17));
    var d = new double[q.Length];
    for (int i = 0; i < d.Length; i++) d[i] = Diff(joints[i], q[i], joints[i].Q) / steps;
    for (int k = 0; k < steps; k++)
    {
      for (int i = 0; i < d.Length; i++) if (d[i] != 0) Turn(i, d[i]);
      if (Bumps(work) > Math.Max(start, end)) return false;
      for (int b = 0; b < from.Length; b++)
      {
        double off = Off(bumps[b].Q);
        if (off < 0.25 && off < from[b] - 0.02) return false;       // it got stuck there before
      }
      if (Runtime.CurrentInstructionCount > Runtime.MaxInstructionCount * 0.8) return false;
    }
  }
  return true;
}

// Would parts of the arm run into each other? Parts that are next to each other can't.
int Crossed()
{
  int n = 0;
  double room = wide * 0.85;
  int last = joints.Count;                     // part i goes from joint i to joint i + 1, the last one to the tip
  for (int i = 1; i < last - 1; i++)
  {
    var a = joints[i].At;
    var ab = joints[i + 1].At - a;
    double between = 0;
    for (int k = i + 2; k < last; k++)
    {
      between += (joints[k].At - joints[k - 1].At).Length();
      if (between < wide * 1.1) continue;
      var c = joints[k].At;
      var cd = (k + 1 < last ? joints[k + 1].At : mTip) - c;
      for (int q = 0; q <= 4; q++)
      {
        var p = c + cd * q / 4;
        double f = Math.Max(0, Math.Min(1, Vector3D.Dot(p - a, ab) / Math.Max(0.01, ab.LengthSquared())));
        if (Vector3D.DistanceSquared(p, a + ab * f) < room * room) { n++; break; }
      }
    }
  }
  return n;
}

// How many places of the modeled arm are inside the base or the work.
int Bumps(IMyCubeGrid work)
{
  int n = Crossed();
  var root = joints[0].At;
  var side = joints[1].Axis * (wide * 0.45);
  for (int i = 1; i < joints.Count; i++)
  {
    var a = joints[i].At;
    var d = (i + 1 < joints.Count ? joints[i + 1].At : mTip) - a;
    var over = d.LengthSquared() > 0.01 ? Vector3D.Normalize(Vector3D.Cross(d, side)) * (wide * 0.45) : side;
    int m = (int)(d.Length() / 0.8) + 1;
    for (int k = 1; k <= m; k++)
    {
      var p = a + d * k / m;
      if (Vector3D.DistanceSquared(p, root) < 6) continue;
      if (Solid(p + side + over, work) || Solid(p - side + over, work) || Solid(p + side - over, work) || Solid(p - side - over, work)) n++;
    }
  }
  return n;
}

bool Near(Vector3D p) { return follow && you.HasValue && Vector3D.DistanceSquared(p, you.Value) < (KeepOff + wide / 2) * (KeepOff + wide / 2); }

bool Solid(Vector3D p, IMyCubeGrid work)
{
  return follow && you.HasValue && Vector3D.DistanceSquared(p, you.Value) < KeepOff * KeepOff || foot.CubeExists(foot.WorldToGridInteger(p)) || work != null && work != foot && work.CubeExists(work.WorldToGridInteger(p));
}

// Moves to a joint pose by the first route that is clear. 1 = there, 0 = on the way, -1 = no way.
int GoTo(double[] goal, IMyCubeGrid work, bool must)
{
  if (now < looseUntil)
  {
    if (backTo == null) { Drive(looseTo, Fwd(), WorkSpeed); return 0; }
    for (int i = 0; i < joints.Count; i++) joints[i].Goal = backTo[i];
    if (DriveTo() > 0) return 0;
    looseUntil = 0;
  }
  int last = Routes + Variations;
  if (route == null)
  {
    foreach (var j in joints) SetV(j, 0);
    retrace = must && !retraced && crumbs.Count > 1 && (bumped > 0 || routeTry >= Routes);
    if (retrace)
    {
      retraced = true;
      route = new List<double[]>(crumbs);
      route.Reverse();
      route.Add(goal);
      routeAt = 0;
      stall = 0;
      bestErr = double.MaxValue;
      return 0;
    }
    // nothing on the model is clear: straight there anyway, if it has to
    if (routeTry > last || routeTry == last && !must) return -1;
    var way = MakeRoute(routeTry == last ? 0 : routeTry, goal);
    if (routeTry < last && !Clear(way, work)) { routeTry++; return 0; }   // one per tick, it is a lot of math
    route = way;
    routeAt = 0;
    stall = 0;
    bestErr = double.MaxValue;
  }
  if (trail.Count == 0 || Apart(trail[trail.Count - 1]) > 0.08)
  {
    trail.Add(Now());
    if (trail.Count > 30) trail.RemoveAt(0);
  }
  for (int i = 0; i < joints.Count; i++) joints[i].Goal = route[routeAt][i];
  double left = DriveTo();
  bool lastLeg = routeAt == route.Count - 1;
  if (left == 0 || !lastLeg && left < (retrace ? 0.1 : 0.2))
  {
    if (lastLeg) return 1;
    routeAt++;
    stall = 0;
    bestErr = double.MaxValue;
    return 0;
  }
  routeMoved = true;
  // bumped into something the model doesn't know: back up, then another way from there
  if (Stalled(left) || stall > 2)
  {
    bumps.Add(new Bump { Q = Now(), Until = now + 300 });
    if (bumps.Count > 12) bumps.RemoveAt(0);
    route = null;
    routeTry = ++bumped > (homeFails > 0 ? 2 : must ? 4 : MaxBumps) ? last + 1 : routeTry == last ? last + 1 : 0;
    if (must && now - homeSince > 90) { homeFails = 9; routeTry = last + 1; }     // really trapped
    looseUntil = now + 2.5;
    backTo = trail.Count > 3 ? trail[trail.Count - 4] : null;
    if (backTo != null) trail.RemoveRange(trail.Count - 3, 3);
    looseTo = Tip() - Fwd() * lift * 0.5 + joints[0].B.WorldMatrix.Up * lift * 0.5;
  }
  return 0;
}

void Crumb()
{
  if (crumbs.Count > 0 && Apart(crumbs[crumbs.Count - 1]) < 0.25) return;
  // been here before: cut out the detour
  for (int i = 0; i < crumbs.Count - 1; i++)
    if (Apart(crumbs[i]) < 0.15) { crumbs.RemoveRange(i + 1, crumbs.Count - i - 1); return; }
  crumbs.Add(Now());
  if (crumbs.Count > 200) crumbs.RemoveAt(0);
}

double Apart(double[] q)
{
  double sum = 0;
  for (int i = 0; i < q.Length; i++) sum += Math.Abs(Diff(joints[i], q[i], joints[i].Pos));
  return sum;
}

// All joints arrive together, so the hand follows the same smooth path every time.
// Returns how far the joints still have to go, 0 = there.
double DriveTo(double speed = TravelSpeed)
{
  double time = 0.7;
  double left = 0;
  bool done = true;
  foreach (var j in joints)
  {
    double d = j.Goal - j.Pos;
    if (Endless(j)) d = MathHelper.WrapAngle((float)d);
    if (Math.Abs(d) > 0.03) done = false;
    left += Math.Abs(d);
    time = Math.Max(time, Math.Abs(d) / j.Max);
    j.V = d;
  }
  var tip = Tip();
  var move = Vector3D.Zero;
  foreach (var j in joints)
    move += (j.R != null ? Vector3D.Cross(j.R.WorldMatrix.Down, tip - j.R.GetPosition()) : j.P.WorldMatrix.Up) * j.V;
  time = Math.Max(time, move.Length() / speed);
  foreach (var j in joints) SetV(j, done ? 0 : j.V / time);
  return done ? 0 : left;
}

void SetV(Joint j, double v)
{
  if (j.R != null) j.R.TargetVelocityRad = (float)v; else j.P.Velocity = (float)v;
}

void Weld(bool on) { foreach (var w in welders) if (w.Enabled != on) w.Enabled = on; }

void Halt()
{
  foreach (var j in joints) SetV(j, 0);
  Weld(false);
}

// ===================== setup =====================
bool ArmOk()
{
  waiting = "";
  foreach (var j in joints)
  {
    if (!j.B.IsAttached || !j.B.IsFunctional) return Fail(j.B.CustomName + " is damaged or has no head. Fix it, then run reload");
    if (!j.B.IsWorking) waiting = j.B.CustomName;
  }
  foreach (var w in welders)
    if (!w.IsFunctional) return Fail(w.CustomName + " is damaged. Fix it, then run reload");
  return true;
}

bool Fail(string s) { error = s; return false; }

static bool Has(IMyTerminalBlock b, string tag) { return b.CustomName.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0; }

void Setup()
{
  error = waiting = "";
  joints.Clear();
  armGrids.Clear();
  job = best = null;
  path.Clear();
  NoArmor();
  cursor = 0;
  GridTerminalSystem.GetBlocks(blocks);
  GridTerminalSystem.GetBlocksOfType(welders, b => Has(b, Tag) && b.IsSameConstructAs(Me));
  GridTerminalSystem.GetBlocksOfType(sensors, b => Has(b, Tag) && b.IsSameConstructAs(Me));
  GridTerminalSystem.GetBlocksOfType(stops, b => Has(b, StopTag) && b.IsSameConstructAs(Me));
  GridTerminalSystem.GetBlocksOfType(lcds, b => Has(b, Tag) && b.IsSameConstructAs(Me));
  GridTerminalSystem.GetBlocksOfType(mechs, b => (b is IMyMotorStator || b is IMyPistonBase) && b.IsSameConstructAs(Me));
  cam = null;
  proj = null;
  foreach (var b in blocks)
  {
    if (!Has(b, Tag)) continue;
    if (b is IMyCameraBlock && b.IsSameConstructAs(Me)) cam = (IMyCameraBlock)b;
    if (b is IMyProjector) proj = (IMyProjector)b;
  }
  foreach (var l in lcds) l.ContentType = ContentType.TEXT_AND_IMAGE;

  if (welders.Count == 0) { Fail("No welder with " + Tag + " in its name"); return; }
  foreach (var w in welders)
    if (w.CubeGrid != welders[0].CubeGrid || Vector3D.Dot(w.WorldMatrix.Forward, Fwd()) < 0.99)
    { Fail("All " + Tag + " welders must sit on the same part and face the same way"); return; }

  var g = welders[0].CubeGrid;
  foot = Me.CubeGrid;
  bool onHand = g == Me.CubeGrid;     // then the arm ends where the joints end
  while (onHand || g != Me.CubeGrid)
  {
    IMyMechanicalConnectionBlock up = null;
    foreach (var m in mechs)
    {
      if (m.TopGrid != g) continue;
      if (up != null) { Fail(up.CustomName + " and " + m.CustomName + " drive the same part. Use one joint per part"); return; }
      up = m;
    }
    if (up == null && onHand) break;
    armGrids.Add(g.EntityId);
    if (up == null || armGrids.Contains(up.CubeGrid.EntityId))
    {
      joints.Clear();
      Fail("Can't follow the joints from the welder to this block. Every rotor, hinge and piston must have its base toward this block, and this block must sit where the arm is bolted on, or right next to the welder");
      return;
    }
    var j = new Joint { R = up as IMyMotorStator, P = up as IMyPistonBase };
    j.Home = j.Pos;
    j.Max = j.R != null ? JointSpeed : Math.Min(TravelSpeed, j.P.MaxVelocity);
    if (j.R != null) j.R.RotorLock = false;
    joints.Insert(0, j);
    g = up.CubeGrid;
  }
  foot = g;
  handCam = false;
  if (joints.Count < 3) { joints.Clear(); Fail("The arm needs at least 3 joints between its base and the welder"); return; }

  // fingers and other parts hanging off the arm belong to it too
  for (bool more = true; more;)
  {
    more = false;
    foreach (var m in mechs)
      if (m.TopGrid != null && armGrids.Contains(m.CubeGrid.EntityId) && armGrids.Add(m.TopGrid.EntityId)) more = true;
  }

  handCam = cam != null && cam.CubeGrid == welders[0].CubeGrid && Vector3D.Dot(cam.WorldMatrix.Forward, Fwd()) > 0.95 && joints[0].R != null;
  var w0 = welders[0];
  double size = w0.CubeGrid.GridSize;
  var cells = w0.Max - w0.Min;
  var f = Base6Directions.GetIntVector(w0.Orientation.Forward);
  tool = (Math.Abs(cells.X * f.X + cells.Y * f.Y + cells.Z * f.Z) + 1) * size / 2;
  bool large = size > 1;
  var flat = (new Vector3D(cells) + 1) * (Vector3D.One - Vector3D.Abs(new Vector3D(f)));
  wide = Math.Max(flat.X, Math.Max(flat.Y, flat.Z)) * size;
  gap = large ? Gap : Gap * 0.6;
  lift = large ? Clearance : Clearance * 0.5;
  tol = large ? 0.4 : 0.2;
  step = large ? 1.6 : 1.0;

  reach = gap;
  for (int i = 0; i < joints.Count; i++)
  {
    var next = i + 1 < joints.Count ? joints[i + 1].B.GetPosition() : Tip();
    double len = Vector3D.Distance(joints[i].B.GetPosition(), next);
    if (joints[i].P != null) len += joints[i].P.MaxLimit - joints[i].P.CurrentPosition;
    reach += len;
  }
}

void Status()
{
  sb.Clear().Append("ROBOT ARM  ").Append(follow ? "follow" : auto ? "auto" : "manual").Append('\n');
  if (error != "") sb.Append("PROBLEM: ").Append(error).Append('\n');
  else
  {
    sb.Append(frozen ? "Frozen: someone is too close" : waiting != "" ? "Waiting: " + waiting + " is switched off or has no power" : Doing()).Append('\n');
    sb.Append(joints.Count).Append(" joints").Append(handCam ? ", camera on the hand\n" : "\n");
    foreach (var j in joints)
    {
      if (j.R == null) continue;
      double lo = j.R.LowerLimitRad, hi = j.R.UpperLimitRad;
      sb.Append(j.B.CustomName).Append(": ").Append(Deg(MathHelper.WrapAngle((float)j.Pos)));
      if (lo > -7 || hi < 7) sb.Append(" (limits ").Append(Deg(lo)).Append(" to ").Append(Deg(hi)).Append(hi - lo < 2 ? ") TOO NARROW" : ")");
      sb.Append('\n');
    }
    if (follow)
    {
      int working = 0;
      foreach (var q in sensors) if (q.IsWorking) working++;
      sb.Append("Sensors with ").Append(Tag).Append(": ").Append(sensors.Count).Append(working < sensors.Count ? ", switched on: " + working : "").Append('\n');
      sb.Append(you.HasValue ? "I see you, " + Vector3D.Distance(you.Value, joints[0].B.GetPosition()).ToString("0.0") + " m from the arm" : "I don't see you: range too short, or Detect Players is off").Append('\n');
      if (you.HasValue && !listing && plates.Count == 0)
        sb.Append(youSpeed > 0.5 ? "Stand still, then I start" : frontAll == 0 ? "No armor " + (KeepOff + wide / 2).ToString("0.#") + " to " + FollowFar + " m in front of you" :
                  frontOpen == 0 ? "The armor in front of you is done, or out of my reach" : "Done here, go to the next spot").Append('\n');
    }
    sb.Append("Work area: ").Append(Area()).Append('\n');
    sb.Append("Blocks fixed: ").Append(fixedCount).Append('\n');
    sb.Append("Damaged machine blocks: ").Append(hurtShown);
    if (hurtShown > 0) sb.Append(" (nearest: ").Append(hurtShownName).Append(", ").Append(hurtShownNear.ToString("0.0")).Append(" m)");
    sb.Append('\n');
    for (int i = 0; i < tallyShown.Length; i++) if (tallyShown[i] > 0) sb.Append("  ").Append(tallyShown[i]).Append(' ').Append(Verdicts[i]).Append('\n');
    if (sight != "") sb.Append(sight).Append('\n');
    if (plates.Count > 0) sb.Append("Armor blocks left: ").Append(plates.Count).Append('\n');
    if (path.Count > 0) sb.Append("Points left: ").Append(path.Count).Append('\n');
  }
  if (note != "") sb.Append(note).Append('\n');
  sb.Append("Performance: ").Append(msMean.ToString("0.00")).Append(" ms per run, peak ").Append(msPeak.ToString("0.00"))
    .Append(" ms, ").Append(workPeak.ToString("0")).Append("% of the limit\n");
  var s = sb.ToString();
  Echo(s);
  foreach (var l in lcds) l.WriteText(s);
}

static string Deg(double a) { return Math.Abs(a) > 7 ? "none" : MathHelper.ToDegrees(a).ToString("0"); }

string Doing()
{
  switch (state)
  {
    case S.Stopped: return "Stopped. Run on to start";
    case S.Homing: return "Going home";
    case S.Nod: return "Done!";
    case S.Scan: return "Scanning " + ray * 100 / (ScanRays * ScanRays) + "%";
    case S.Travel: return "Moving to " + JobName();
    case S.Approach: return "Closing in on " + JobName();
    case S.Weld: return "Welding " + JobName();
    case S.Retreat: return "Backing off";
    case S.Pick: return "Planning";
    case S.Look: return "Looking around";
    case S.Touch: return "Welding what is in front of me";
    default: if (follow) return !you.HasValue ? "Following: the sensor sees nobody" : plates.Count > 0 || listing ? "Planning" : "Following you: face the armor and stand still";
      return looking ? "Looking at you" : auto && !atHome ? "Planning" : "Waiting for work";
  }
}

string JobName()
{
  var b = job != null && job.Block != 0 ? GridTerminalSystem.GetBlockWithId(job.Block) : null;
  if (b == null) return job != null && job.Anchor != 0 ? "armor" : "a scanned point";
  return b.CustomName + " (" + Vector3D.Distance(b.GetPosition(), joints[0].B.GetPosition()).ToString("0") + " m)";
}
