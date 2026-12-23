/*
 * SE CAR CONTROLLER v1.2  -  paste into a Programmable Block (no usings / class wrapper needed)
 * Run it once: it writes its settings into the block's Custom Data. Edit them, then recompile.
 *
 * BLOCK TAGS (put the tag anywhere in the block name; one tag may be on many blocks)
 *   [Car]     cockpit / remote control to read speed + input from (else first controller is used)
 *   [CamF]    front camera facing straight forward  [CamR]  rear camera facing straight back
 *             Mount them as HIGH as you can with a clear view: a low camera cannot see into holes.
 *   [Head]    headlights (low beam)      [High]  extra lights that only come on for high beam
 *   [Tail]    tail lights (on with headlights)   [Brake] brake lights   [Rev] reverse lights
 *   [SigL] [SigR]  turn signal lights    [Int]  interior lights (on when driver seated)
 *   [Dash]    LCD panels for the dashboard       [Terrain] LCD panels for the ground-profile strip
 *   [Horn]    sound block                        [Door] doors to lock/unlock
 *   [Engine]  extra blocks switched with the ignition (engine sound, thrusters, effects...)
 *             POWER IS NEVER SWITCHED OFF: batteries, reactors, hydrogen engines, solar panels
 *             and wind turbines are ignored here even if tagged, so the car stays a powered grid.
 *   [Fuel]    hydrogen tanks for the fuel gauge (else batteries are used)
 *   [Sun]     solar panel used for auto headlights
 * Wheels (suspension blocks) and gyroscopes on the same grid are found automatically.
 *
 * COMMANDS (Run with argument, or put on the toolbar)
 *   ign [on|off]   p / d / r / n      gear up|down|auto|<1-6>
 *   cruise [kmh]   limit <kmh|0>      hold (hill hold)    abs|tc|esc|hole [on|off]
 *   hole cautious   also brakes before crests until it can stop within the ground it sees
 *   hole normal     only warns and lifts the throttle there (better for hilly driving)
 *   lights [auto|off|low|high]        left | right | hazard      horn
 *   lock | unlock  ride low|normal|high   susp comfort|sport    trip
 *   gyrotest yaw|pitch|roll           camcal (re-measure cameras, stop on level ground)
 *   setup (rescan blocks)             help
 *
 * PERFORMANCE: runs at 6 Hz while parked and idle, 60 Hz only while driving; every property is
 * written only when its value changes; lights/dash/fuel run on slow timers; camera scans are
 * spread over ticks (1 ray, 2 when fast). The Programmable Block detail text shows the average ms per run.
 */

const int EXTRA = 5;
const double K = 3.6, DEG = 180.0 / Math.PI;
MyIni ini = new MyIni();
bool dirty;
IMyShipController cockpit;
List<IMyMotorSuspension> wheels = new List<IMyMotorSuspension>();
List<IMyGyro> gyros = new List<IMyGyro>();
List<IMyLightingBlock> lHead = new List<IMyLightingBlock>(), lHigh = new List<IMyLightingBlock>(),
    lTail = new List<IMyLightingBlock>(), lBrake = new List<IMyLightingBlock>(), lRev = new List<IMyLightingBlock>(),
    lSigL = new List<IMyLightingBlock>(), lSigR = new List<IMyLightingBlock>(), lInt = new List<IMyLightingBlock>();
List<IMyTextSurface> surfaces = new List<IMyTextSurface>(), tSurfaces = new List<IMyTextSurface>();
List<IMySoundBlock> horns = new List<IMySoundBlock>();
List<IMyDoor> doors = new List<IMyDoor>();
List<IMyFunctionalBlock> engines = new List<IMyFunctionalBlock>();
List<IMyGasTank> tanks = new List<IMyGasTank>();
List<IMyBatteryBlock> batts = new List<IMyBatteryBlock>();
List<IMySolarPanel> suns = new List<IMySolarPanel>();
IMyCameraBlock camF, camR;

class Prof
{
    public int n, m, idx, line;
    public double x0, range = 12; public int[] ord;
    public bool ready, blocked, rep;
    public double h;
    public double[] tx;                    // where each ray should meet flat ground
    public Vector3D[] w; public int[] st;  // current line: point, 0 unknown / 1 hit / 2 nothing there
    public double[] cx, cy; public int[] cs; // centre line, for the display
    public double[] hd = { -1, -1, -1 }, age = { 99, 99, 99 };
    public int[] ht = new int[3], cf = new int[3]; // 1 drop, 2 obstacle, 3 possible drop; scans agreeing
}
Prof pF = new Prof(), pR = new Prof();

// ---- settings (Custom Data) ----
string carTag;
double[] gearMax;
double revMax, topSpeed, absSlip, tcMin, tcTime, tcSlip, escSlip, escMinSpeed, escGain, escCut, gyroMax,
    airHeight, airGain, steerFade, steerMin, steerDeg, darkMW, scanAhead, dropM, dropS, stepM, climbS, suspM, halfW,
    decel, stopMargin, warnF, tiltWarn, budgetMs;
int absOnTicks, absOffTicks, cockpitScreen, rayCount;
float fontSize, tFontSize;
bool absOn, tcOn, escOn, autoIgn, autoRev, autoGear, hillHold, airLevel, speedSteer, invP, invY, invR, holeOn;

// ---- state ----
long tick;
bool ign, lastIgn, prevDriver, iSetHB, gyroOn, cruise, lightsAuto = true, sigL, sigR, hazard, lastBrake, cruiseWas, wasActive;
bool fBraking, fDriver, dark, lastRear;
char mode = 'P';
int gear = 1, headMode, gyroTest, slowN, wheelsOk, dashStep = 2;
double shiftTimer, cruiseSpeed, lastCap = -1, lastSteer = -1, odo, trip, vFnow, perf, slowT, retryT, msgT, calT;
double fuel = -1, fSpeedKmh, pitchDeg, rollDeg, hazShown = -1;
int hazShownType;
bool absActive, tcActive, escActive, aebActive, warnHaz, tiltWarn2;
Vector3D gyroTestAxis;
string lastMsg = "", status = "", echoStr = "", lastDash = "", lastTer = "";
UpdateFrequency curFreq = UpdateFrequency.None;
int[] lc = new int[8];
StringBuilder sb = new StringBuilder(), tsb = new StringBuilder();
char[][] tg = new char[7][];

public Program()
{
    for (int i = 0; i < 7; i++) tg[i] = new char[32];
    SetFreq(UpdateFrequency.Update10);
    try { var p = Storage.Split(';'); odo = double.Parse(p[0]); trip = double.Parse(p[1]);
        learned = double.Parse(p[2]); cruiseSign = p[3] == "-1" ? -1 : 1; signKnown = p[4] == "1"; } catch { }
    Setup();
}

public void Save() { Storage = odo.ToString("0.0") + ";" + trip.ToString("0.0") + ";" + learned.ToString("0.00") + ";" + cruiseSign + ";" + (signKnown ? "1" : "0"); }

void SetFreq(UpdateFrequency f) { if (f != curFreq) { Runtime.UpdateFrequency = f; curFreq = f; } }

// ===================== config helpers =====================
double CfgD(string k, double d) { if (!ini.ContainsKey("Car", k)) { ini.Set("Car", k, d); dirty = true; } return ini.Get("Car", k).ToDouble(d); }
bool CfgB(string k, bool d) { if (!ini.ContainsKey("Car", k)) { ini.Set("Car", k, d); dirty = true; } return ini.Get("Car", k).ToBoolean(d); }
string CfgS(string k, string d) { if (!ini.ContainsKey("Car", k)) { ini.Set("Car", k, d); dirty = true; } return ini.Get("Car", k).ToString(d); }

double[] ParseKmh(string s)
{
    var r = new List<double>();
    foreach (var x in s.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
    { double v; if (double.TryParse(x, out v)) r.Add(v / K); }
    if (r.Count == 0) r.Add(30 / K);
    return r.ToArray();
}

void Tagged<T>(List<T> list, string tag) where T : class, IMyTerminalBlock
{
    list.Clear();
    GridTerminalSystem.GetBlocksOfType(list, b => b.IsSameConstructAs(Me) && b.CustomName.Contains(tag));
}

IMyCameraBlock FirstCam(string tag)
{
    var l = new List<IMyCameraBlock>();
    Tagged(l, tag);
    if (l.Count == 0) return null;
    l[0].EnableRaycast = true;
    return l[0];
}

// ===================== setup =====================
void Setup()
{
    if (!ini.TryParse(Me.CustomData)) ini.Clear();
    dirty = false;
    carTag = CfgS("Tag", "[Car]");

    cockpit = null;
    var ctrls = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType(ctrls, b => b.IsSameConstructAs(Me));
    foreach (var c in ctrls) if (c.CustomName.Contains(carTag)) { cockpit = c; break; }
    if (cockpit == null) foreach (var c in ctrls) if (c.CanControlShip) { cockpit = c; break; }

    wheels.Clear();
    GridTerminalSystem.GetBlocksOfType(wheels, b => b.IsSameConstructAs(Me));
    gyros.Clear();
    GridTerminalSystem.GetBlocksOfType(gyros, b => b.IsSameConstructAs(Me));
    batts.Clear();
    GridTerminalSystem.GetBlocksOfType(batts, b => b.IsSameConstructAs(Me));
    Tagged(lHead, "[Head]"); Tagged(lHigh, "[High]"); Tagged(lTail, "[Tail]"); Tagged(lBrake, "[Brake]");
    Tagged(lRev, "[Rev]"); Tagged(lSigL, "[SigL]"); Tagged(lSigR, "[SigR]"); Tagged(lInt, "[Int]");
    Tagged(horns, "[Horn]"); Tagged(doors, "[Door]"); Tagged(engines, "[Engine]");
    Tagged(tanks, "[Fuel]"); Tagged(suns, "[Sun]");
    // Never touch power sources; also turn back on any that v1.1 switched off
    for (int i = engines.Count - 1; i >= 0; i--)
        if (engines[i] is IMyPowerProducer) { engines[i].Enabled = true; engines.RemoveAt(i); }
    own.Clear(); own.Add(Me.CubeGrid.EntityId);
    if (cockpit != null) own.Add(cockpit.CubeGrid.EntityId);
    side = new int[wheels.Count];
    Vector3D mid = Vector3D.Zero;
    foreach (var wh in wheels) mid += wh.GetPosition() / wheels.Count;
    for (int i = 0; i < wheels.Count; i++)
    {
        side[i] = cockpit != null && (wheels[i].GetPosition() - mid).Dot(cockpit.WorldMatrix.Right) < 0 ? -1 : 1;
        if (wheels[i].TopGrid != null) own.Add(wheels[i].TopGrid.EntityId);
    }
    camF = FirstCam("[CamF]"); camR = FirstCam("[CamR]");
    pF.ready = false; pR.ready = false;
    var panels = new List<IMyTextPanel>();
    Tagged(panels, "[Dash]");
    surfaces.Clear();
    foreach (var p in panels) surfaces.Add(p);
    Tagged(panels, "[Terrain]");
    tSurfaces.Clear();
    foreach (var p in panels) tSurfaces.Add(p);

    gearMax = ParseKmh(CfgS("GearMaxKmh", "25,50,80,115,150,190"));
    revMax = CfgD("ReverseMaxKmh", 25) / K;
    topSpeed = CfgD("TopSpeedKmh", 200) / K;
    absOn = CfgB("ABS", true); absOnTicks = (int)CfgD("AbsBrakeTicks", 2); absOffTicks = (int)CfgD("AbsReleaseTicks", 1);
    absSlip = CfgD("AbsSlipDeg", 10);
    tcOn = CfgB("TractionControl", true); tcMin = CfgD("TcStartPower", 0.4); tcTime = Math.Max(0.05, CfgD("TcLaunchSeconds", 0.7)); tcSlip = CfgD("TcSlipDeg", 5);
    escOn = CfgB("StabilityControl", true); escSlip = CfgD("EscSlipDeg", 8); escMinSpeed = CfgD("EscMinKmh", 30) / K;
    escGain = CfgD("EscGyroGain", 2.0); escCut = CfgD("EscMaxPowerCut", 0.6);
    gyroMax = CfgD("GyroMaxRadPerSec", 2.0);
    invP = CfgB("GyroInvertPitch", false); invY = CfgB("GyroInvertYaw", false); invR = CfgB("GyroInvertRoll", false);
    airLevel = CfgB("AirLeveling", true); airHeight = CfgD("AirMinHeightM", 3); airGain = CfgD("AirLevelGain", 3.0);
    hillHold = CfgB("HillHold", true); autoIgn = CfgB("AutoIgnition", true); autoRev = CfgB("AutoReverse", true);
    autoGear = CfgB("AutoGear", true);
    speedSteer = CfgB("SpeedSensitiveSteering", true); steerFade = CfgD("SteerFadeKmh", 120) / K; steerMin = CfgD("SteerMinFraction", 0.35);
    darkMW = CfgD("DarkBelowMW", 0.005);
    fontSize = (float)CfgD("DashFontSize", 1.3);
    tFontSize = (float)CfgD("TerrainFontSize", 0.8);
    cockpitScreen = (int)CfgD("CockpitScreen", -1);
    holeOn = CfgB("HoleProtection", true);
    rayCount = (int)Math.Max(3, Math.Min(14, CfgD("RayCount", 8)));
    scanAhead = CfgD("ScanRangeM", 45);
    cautious = CfgB("HoleCautious", true);
    halfW = CfgD("ScanHalfWidthM", 1.2);
    dropM = CfgD("DropMeters", 1.0); dropS = CfgD("DropSlopeDeg", 22); suspM = CfgD("PossibleDropMeters", 1.0);
    stepM = CfgD("StepMeters", 0.6); climbS = CfgD("ClimbSlopeDeg", 35);
    decel = CfgD("BrakeDecel", 6); stopMargin = CfgD("StopMarginM", 3); warnF = CfgD("WarnFactor", 1.8);
    tiltWarn = CfgD("TiltWarnDeg", 45);
    budgetMs = CfgD("PerfBudgetMs", 0.4);
    if (!ini.ContainsKey("Car", "SteerMaxDeg"))
    {
        double s = 0; int n = 0;
        foreach (var w in wheels) if (w.Steering) { s += w.MaxSteerAngle; n++; }
        ini.Set("Car", "SteerMaxDeg", n > 0 ? Math.Round(s / n * DEG, 1) : 30.0); dirty = true;
    }
    steerDeg = ini.Get("Car", "SteerMaxDeg").ToDouble(30);
    if (dirty) Me.CustomData = ini.ToString();

    if (cockpitScreen >= 0 && cockpit is IMyTextSurfaceProvider)
    {
        var sp = (IMyTextSurfaceProvider)cockpit;
        if (cockpitScreen < sp.SurfaceCount) surfaces.Add(sp.GetSurface(cockpitScreen));
    }
    foreach (var s in surfaces) { s.ContentType = ContentType.TEXT_AND_IMAGE; s.FontSize = fontSize; s.Font = "Monospace"; }
    foreach (var s in tSurfaces) { s.ContentType = ContentType.TEXT_AND_IMAGE; s.FontSize = tFontSize; s.Font = "Monospace"; }

    lastCap = -1; lastSteer = -1; lastDash = ""; lastTer = "";
    for (int i = 0; i < lc.Length; i++) lc[i] = -1;
    status = "CAR v1.2 | " + (cockpit == null ? "NO CONTROLLER!" : cockpit.CustomName) +
        " | wheels " + wheels.Count + " gyros " + gyros.Count + " dash " + surfaces.Count + "/" + tSurfaces.Count +
        " | cams " + (camF != null ? "F" : "-") + (camR != null ? "R" : "-");
    RefreshEcho();
}

void Msg(string s) { lastMsg = s; msgT = 8; RefreshEcho(); }

void RefreshEcho()
{
    echoStr = status + "\nrun " + perf.ToString("0.000") + " ms avg | " + (curFreq == UpdateFrequency.Update1 ? "ACTIVE" : "IDLE")
        + (holeOn ? " | HOLE " + (pF.ready ? "F" : "f?") + (camR == null ? "" : pR.ready ? "R" : "r?") : "")
        + (msgT > 0 ? "\n" + lastMsg : "");
}

// ===================== main =====================
public void Main(string argument, UpdateType updateSource)
{
    if ((updateSource & (UpdateType.Trigger | UpdateType.Terminal | UpdateType.Script | UpdateType.Mod)) != 0
        && argument != null && argument.Trim().Length > 0) Command(argument.Trim().ToLower());
    if ((updateSource & (UpdateType.Update1 | UpdateType.Update10 | UpdateType.Update100)) != 0) Tick();
    Echo(echoStr);
}

void Tick()
{
    tick++;
    double dt = Runtime.TimeSinceLastRun.TotalSeconds;
    if (dt <= 0 || dt > 0.5) dt = 1.0 / 60;
    perf = perf * 0.97 + Runtime.LastRunTimeMs * 0.03;
    if (cockpit == null || cockpit.Closed)
    {
        retryT += dt;
        if (retryT > 1) { retryT = 0; Setup(); }
        if (cockpit == null) return;
    }

    MatrixD m = cockpit.WorldMatrix;
    var vels = cockpit.GetShipVelocities();
    Vector3D vel = vels.LinearVelocity, w = vels.AngularVelocity;
    double vF = vel.Dot(m.Forward), vR = vel.Dot(m.Right), absF = Math.Abs(vF), speed = vel.Length();
    vFnow = vF; fSpeedKmh = speed * K;
    bool driver = cockpit.IsUnderControl; fDriver = driver;

    // ---- ignition / mode (runs even when idle so entering the seat wakes the script) ----
    if (autoIgn && driver != prevDriver)
    {
        if (driver) { ign = true; mode = 'D'; }
        else { ign = false; cruise = false; }
    }
    if (driver) stopOut = false;
    else if (prevDriver && mode != 'P' && mode != 'N') stopOut = true;   // driver left: brake to a stop, then Park
    if (stopOut) { cruise = false; if (absF < 0.5) { stopOut = false; mode = 'P'; } }
    prevDriver = driver;

    // ---- idle gate: slow, near-zero cost while parked ----
    bool active = driver || ign || absF > 0.3 || hazard || sigL || sigR || gyroTest > 0 || cruiseWas || gyroOn || stopOut;
    bool run = active || wasActive;   // one final full pass applies "everything off"
    wasActive = active;
    SetFreq(run ? UpdateFrequency.Update1 : UpdateFrequency.Update10);
    if (run != rayOn)   // parked cameras do not charge, which saves battery
    {
        rayOn = run;
        if (camF != null) camF.EnableRaycast = run;
        if (camR != null) camR.EnableRaycast = run;
    }
    if (!run)
    {
        slowT += dt;
        if (slowT >= 1.0) { slowT = 0; Slow(); }
        return;
    }

    Vector3 mv = cockpit.MoveIndicator;
    bool fwdIn = mv.Z < -0.1f, backIn = mv.Z > 0.1f;
    odo += absF * dt; trip += absF * dt;
    Age(pF, dt, vF); Age(pR, dt, -vF);
    if (ign != lastIgn) { foreach (var e in engines) e.Enabled = ign; lastIgn = ign; }
    if (!ign) cruise = false;
    if (autoRev && ign && absF < 0.8)
    {
        if (mode == 'D' && backIn && !fwdIn) mode = 'R';
        else if (mode == 'R' && fwdIn && !backIn) mode = 'D';
    }

    // ---- automatic gearbox ----
    shiftTimer -= dt;
    if (mode == 'D' && autoGear)
    {
        if (absF < 0.5) gear = 1;
        else if (shiftTimer <= 0)
        {
            if (gear < gearMax.Length && absF > gearMax[gear - 1] * 0.92 && (fwdIn || cruise)) { gear++; shiftTimer = 0.6; }
            else if (gear > 1 && absF < gearMax[gear - 2] * 0.7) { gear--; shiftTimer = 0.6; }
        }
    }
    gear = Math.Max(1, Math.Min(gear, gearMax.Length));

    // ---- braking / slip ----
    bool braking = ign && ((backIn && vF > 1.0) || (fwdIn && vF < -1.0));
    if (stopOut) braking = true;
    double slipDeg = absF > 2 ? Math.Atan2(vR, absF) * DEG : 0;
    double aslip = Math.Abs(slipDeg);

    // ---- camera hole / obstacle scan ----
    bool scanRear = vF < -0.5 || (absF < 0.5 && backIn);
    aebActive = false; warnHaz = false; hazShown = -1;
    bool coast = false, slow = false;
    if (holeOn && ign)
    {
        // calibrate both cameras whenever stopped, so reverse is protected the first time too
        if ((camF != null && !pF.ready) || (camR != null && !pR.ready))
        {
            calT += dt;
            if (absF < 0.5 && calT > 1)
            {
                calT = 0;
                if (camF != null && !pF.ready) Calibrate(camF, pF);
                if (camR != null && !pR.ready) Calibrate(camR, pR);
            }
        }
        IMyCameraBlock cam = scanRear ? camR : camF;
        Prof p = scanRear ? pR : pF;
        if (cam != null && p.ready)
        {
            double v = Math.Max(0, scanRear ? -vF : vF);
            double dec = learned > 0 ? Math.Max(1.5, Math.Min(12, learned * 0.85)) : decel;
            p.range = Math.Max(12, Math.Min(scanAhead, 1.4 * (v * v / (2 * dec) + v * 0.25 + stopMargin)));
            if (absF > 0.5 || fwdIn || backIn)
            {
                Vector3D gv = cockpit.GetNaturalGravity();
                Vector3D up = gv.LengthSquared() > 0.25 ? -Vector3D.Normalize(gv) : m.Up;
                double curve = absF > 2 ? w.Dot(m.Up) / absF : 0;   // + = turning left
                int rays = perf <= budgetMs && absF > 15 ? 2 : 1;
                for (int r = 0; r < rays; r++) ScanOne(cam, p, up, curve);
                lastRear = scanRear;
            }
            bool towards = scanRear ? !fwdIn : !backIn;
            for (int i = 0; i < 3; i++)
            {
                if (p.cf[i] < 2 || p.age[i] > 2) continue;
                double d = p.hd[i], margin = p.ht[i] == 2 ? Math.Min(1.2, stopMargin) : stopMargin;
                double stopD = v * v / (2 * dec) + v * 0.25 + margin;
                bool act = false;
                if (p.ht[i] == 3) 
                {   // ground disappears from view (cliff or just a crest): slow until we can stop within what we see
                    if (d < stopD && v > 3) { act = true; if (cautious && towards) slow = true; else coast = true; }
                }
                else if (towards && d < stopD) { aebActive = true; act = true; }
                else if (d < stopD * warnF) { warnHaz = true; act = true; }
                if (act && (hazShown < 0 || d < hazShown)) { hazShown = d; hazShownType = p.ht[i]; }
            }
        }
    }
    if (slow || coast) warnHaz = !aebActive;
    if (aebActive || slow) braking = true;
    fBraking = braking;

    // ---- power cap (0..1) ----
    double limit = Math.Min(mode == 'R' ? revMax : gearMax[gear - 1], topSpeed);
    double cap = 1, over = absF / limit;
    if (over > 0.9) cap = Math.Max(0, (1 - over) / 0.1);
    // Traction control: short soft launch, then full power; cut while the car slides sideways
    tcActive = false;
    if (tcOn && (fwdIn || backIn) && !braking)
    {
        if (absF > 3 && aslip > tcSlip) tcP = Math.Max(tcMin, tcP - 3 * dt);
        else tcP = Math.Min(1, Math.Max(tcP, absF > 8 ? 0.8 : tcMin) + (1 - tcMin) * dt / tcTime);
        if (tcP < 0.99) { cap = Math.Min(cap, tcP); tcActive = true; }
    }
    else tcP = tcMin;
    escActive = escOn && ign && absF > escMinSpeed && aslip > escSlip;
    if (escActive) cap *= 1 - Math.Min(escCut, (aslip - escSlip) / 20.0 * escCut);
    if (braking || coast) cap = 0;
    if (!ign || mode == 'P' || mode == 'N') cap = 0;
    if (Math.Abs(cap - lastCap) > 0.03 || (cap != lastCap && (cap == 0 || cap == 1)) || tick % 120 == 0)
    {
        foreach (var wh in wheels) wh.SetValueFloat("Power", (float)(cap * 100));
        lastCap = cap;
    }

    // ---- handbrake (park / hill hold) ----
    bool wantHB = mode == 'P' || (hillHold && ign && driver && mode == 'D' && absF < 0.4 && !fwdIn && !backIn);
    if (wantHB) { cockpit.HandBrake = true; iSetHB = true; }
    else if (iSetHB) { cockpit.HandBrake = false; iSetHB = false; }

    // ---- service brake with ABS pulsing ----
    absActive = braking && absOn && aslip > absSlip;   // full brakes unless the car is sliding
    bool brakeOn = braking;
    if (absActive) brakeOn = tick % Math.Max(1, absOnTicks + absOffTicks) < absOnTicks;
    // learn how hard this car really brakes
    brakeT = braking && !absActive ? brakeT + dt : 0;
    if (brakeT > 0.3 && absF > 3)
    {
        double sample = Math.Max(0, Math.Min(15, (prevAbs - absF) / dt));
        learned = (learned > 0 ? learned : decel) * 0.98 + sample * 0.02;
    }
    prevAbs = absF;
    bool wantBrake = brakeOn || cockpit.HandBrake;
    if (wantBrake != lastBrake || tick % 120 == 0)
    {
        foreach (var wh in wheels) wh.Brake = wantBrake;
        lastBrake = wantBrake;
    }

    // ---- cruise control ----
    if (cruise && (braking || backIn || !ign || mode != 'D' || cockpit.HandBrake)) cruise = false;
    if (cruise)
    {
        if (!cruiseWas) { cruiseV0 = vF; cruiseT = 0; cruiseDir = 0; flipped = false; }
        double ov = Math.Max(-0.3, Math.Min(1, (Math.Min(cruiseSpeed, limit) - vF) * 0.6));
        if (!signKnown)   // first use: find out which override direction drives this car forward
        {
            int want = ov > 0.1 ? 1 : ov < -0.1 ? -1 : 0;
            if (want != cruiseDir) { cruiseDir = want; cruiseV0 = vF; cruiseT = 0; }
            cruiseT += dt;
            double gain = (vF - cruiseV0) * want;
            if (gain > 1) signKnown = true;
            else if (gain < -1.5)
            {
                cruiseSign = -cruiseSign; cruiseV0 = vF; cruiseT = 0;
                if (flipped) { cruise = false; ov = 0; Msg("Cruise could not hold speed, try on flat ground"); }
                flipped = true;
            }
        }
        for (int i = 0; i < wheels.Count; i++) wheels[i].SetValueFloat("Propulsion override", (float)(ov * side[i] * cruiseSign));
        cruiseWas = true;
    }
    else if (cruiseWas)
    {
        foreach (var wh in wheels) wh.SetValueFloat("Propulsion override", 0f);
        cruiseWas = false;
    }

    // ---- speed-sensitive steering ----
    if (speedSteer && tick % 4 == 0)
    {
        double f = 1 - (1 - steerMin) * Math.Min(1, absF / steerFade);
        float ang = (float)(steerDeg / DEG * f);
        if (Math.Abs(ang - lastSteer) > 0.002)
        {
            foreach (var wh in wheels) if (wh.Steering) wh.MaxSteerAngle = ang;
            lastSteer = ang;
        }
    }

    // ---- gyro: stability counter-steer / air leveling ----
    Vector3D rv = Vector3D.Zero; bool gyroWant = false;
    if (gyroTest > 0)
    {
        gyroTest--; gyroWant = true;
        rv = Vector3D.TransformNormal(gyroTestAxis, m) * 0.6;
    }
    else if (gyros.Count > 0 && ign && (escActive || airLevel))
    {
        Vector3D g = cockpit.GetNaturalGravity();
        bool hasG = g.LengthSquared() > 0.25;
        if (hasG)
        {
            Vector3D upv = -Vector3D.Normalize(g);
            double elev = 0;
            bool air = airLevel && tick % 6 == 0 ? cockpit.TryGetPlanetElevation(MyPlanetElevation.Surface, out elev) && elev > airHeight : airNow;
            if (airLevel && tick % 6 == 0) airNow = air;
            if (airNow)
            {
                rv = Vector3D.Cross(m.Up, upv) * airGain - w * 1.0;
                gyroWant = true;
            }
            else if (escActive)
            {
                Vector3D vH = vel - upv * vel.Dot(upv);
                Vector3D fH = m.Forward - upv * m.Forward.Dot(upv);
                if (vH.LengthSquared() > 1 && fH.LengthSquared() > 0.01)
                {
                    vH.Normalize(); fH.Normalize();
                    Vector3D tgt = vF >= 0 ? vH : -vH;
                    rv = Vector3D.Cross(fH, tgt) * escGain - upv * (w.Dot(upv) * 0.5);
                    gyroWant = true;
                }
            }
        }
    }
    if (gyroWant) { GyroRot(rv); gyroOn = true; }
    else if (gyroOn) { foreach (var gy in gyros) { gy.GyroOverride = false; gy.Pitch = 0; gy.Yaw = 0; gy.Roll = 0; } gyroOn = false; }

    // ---- slow work (lights, dash, fuel) at 10 Hz ----
    slowT += dt;
    if (slowT >= 0.1) { slowT -= 0.1; if (slowT > 0.1) slowT = 0; Slow(); }
}
bool airNow, stopOut, signKnown, flipped, rayOn = true;
double learned, brakeT, prevAbs, tcP, cruiseV0, cruiseT, battPct = -1;
int cruiseSign = 1, cruiseDir;
bool cautious;
int[] side = new int[0];
HashSet<long> own = new HashSet<long>();

// ===================== slow (timer based) work =====================
void Slow()
{
    slowN++;
    if (msgT > 0) { msgT -= curFreq == UpdateFrequency.Update1 ? 0.1 : 1.0; if (msgT <= 0) RefreshEcho(); }
    if (slowN % 20 == 1)
    {
        if (suns.Count > 0) { double mx = 0; foreach (var s in suns) mx = Math.Max(mx, s.CurrentOutput); dark = mx < darkMW; }
        fuel = FuelPct();
        int ok = 0; foreach (var wh in wheels) if (wh.IsFunctional) ok++;
        wheelsOk = ok;
        double bc = 0, bm = 0;
        foreach (var b in batts) { bc += b.CurrentStoredPower; bm += b.MaxStoredPower; }
        battPct = bm > 0 ? 100 * bc / bm : -1;
        RefreshEcho();
    }
    int hm = lightsAuto ? (ign && dark ? 1 : 0) : headMode;
    bool blink = ((slowN / 5) % 2) == 0;
    SetL(lHead, hm >= 1, 0); SetL(lTail, hm >= 1, 1); SetL(lHigh, hm >= 2, 2);
    SetL(lBrake, fBraking || (cockpit != null && cockpit.HandBrake), 3);
    SetL(lRev, ign && mode == 'R', 4);
    SetL(lInt, fDriver, 5);
    SetL(lSigL, (sigL || hazard) && blink, 6); SetL(lSigR, (sigR || hazard) && blink, 7);

    dashStep = perf > budgetMs ? 5 : 2;
    if (slowN % dashStep != 0) return;
    if (cockpit != null)
    {
        Vector3D g = cockpit.GetNaturalGravity();
        if (g.LengthSquared() > 0.25)
        {
            Vector3D upv = -Vector3D.Normalize(g);
            MatrixD m = cockpit.WorldMatrix;
            pitchDeg = Math.Asin(Math.Max(-1, Math.Min(1, m.Forward.Dot(upv)))) * DEG;
            rollDeg = Math.Asin(Math.Max(-1, Math.Min(1, -m.Right.Dot(upv)))) * DEG;
        }
        else { pitchDeg = 0; rollDeg = 0; }
    }
    tiltWarn2 = Math.Abs(pitchDeg) > tiltWarn || Math.Abs(rollDeg) > tiltWarn;
    if (surfaces.Count > 0) DrawDash();
    if (tSurfaces.Count > 0) DrawTerrain();
}

void SetL(List<IMyLightingBlock> l, bool on, int i)
{
    int v = on ? 1 : 0;
    if (lc[i] == v) return;
    lc[i] = v;
    foreach (var b in l) b.Enabled = on;
}

// ===================== camera scanning =====================
void Age(Prof p, double dt, double v)
{
    for (int i = 0; i < 3; i++) { p.age[i] += dt; if (p.hd[i] >= 0) p.hd[i] = Math.Max(0, p.hd[i] - v * dt); }
}

// Two rays down at the ground must agree on the camera height
void Calibrate(IMyCameraBlock cam, Prof p)
{
    Vector3D g = cockpit.GetNaturalGravity();
    if (g.LengthSquared() < 0.25 || cam.AvailableScanRange < 52) return;
    string nm = cam == camR ? "Rear camera" : "Front camera";
    Vector3D up = -Vector3D.Normalize(g), cu = cockpit.WorldMatrix.Up, f = cam.WorldMatrix.Forward, pos = cam.GetPosition();
    if (f.Dot(cockpit.WorldMatrix.Forward) * (cam == camR ? -1 : 1) < 0.9) { Msg(nm + " must face straight " + (cam == camR ? "back" : "forward")); return; }
    double h1 = 0, h2 = 0;
    for (int i = 0; i < 2; i++)
    {
        var info = cam.Raycast(pos + Vector3D.Normalize(f - cu * (i == 0 ? 0.8 : 0.55)) * 25);
        if (info.IsEmpty() || !info.HitPosition.HasValue) { Msg(nm + ": no ground found, stop on level ground"); return; }
        if (own.Contains(info.EntityId)) { Msg(nm + " is blocked by the car itself"); return; }
        double hh = -(info.HitPosition.Value - pos).Dot(up);
        if (i == 0) h1 = hh; else h2 = hh;
    }
    if (h1 < 0.1 || Math.Abs(h1 - h2) > 0.25 * h1 + 0.1) { Msg(nm + ": ground not level, move and stop again"); return; }
    p.h = h1;
    int n = p.n = rayCount, cap = n + EXTRA;
    p.m = n; p.ord = new int[cap];
    p.idx = 0; p.line = 0; p.rep = false; p.blocked = false;
    p.tx = new double[cap]; p.w = new Vector3D[cap]; p.st = new int[cap];
    p.cx = new double[n]; p.cy = new double[n]; p.cs = new int[n];
    p.x0 = Math.Sqrt(p.h * p.h + halfW * halfW) * 1.15;
    for (int i = 0; i < 3; i++) { p.hd[i] = -1; p.cf[i] = 0; p.age[i] = 99; }
    p.ready = true;
    Msg(nm + " ready, height " + p.h.ToString("0.0") + " m" + (p.h < 0.9 ? " (LOW: mount higher to see holes sooner)" : ""));
}

// Look only as far as the current speed needs: shorter rays recharge faster, so scans come more often
void AimLine(Prof p)
{
    double far = Math.Max(p.range, p.x0 * 2);
    for (int i = 0; i < p.n - 1; i++) p.tx[i] = p.x0 + (far - p.x0) * Math.Pow(i / (p.n - 2.0), 1.6);
    p.tx[p.n - 1] = far;   // last ray looks slightly up, for walls
}

// One ray. Lines: 0 centre, 1 left wheel path, 2 right wheel path; all bend with the steering.
void ScanOne(IMyCameraBlock cam, Prof p, Vector3D up, double curve)
{
    int i = p.idx;
    if (i == 0) AimLine(p);
    Vector3D cu = cockpit.WorldMatrix.Up, f = cam.WorldMatrix.Forward, pos = cam.GetPosition();
    f = Vector3D.Normalize(f - cu * f.Dot(cu));
    double x = p.tx[i], lat = (p.line == 0 ? 0 : p.line == 1 ? -halfW : halfW) - curve * x * x / 2;
    double mx = Math.Sqrt(Math.Max(0, 0.81 * x * x - p.h * p.h));   // stay inside the 45 degree camera cone
    lat = Math.Max(-mx, Math.Min(mx, lat));
    bool wall = i == p.n - 1;
    Vector3D dir = f * x + Vector3D.Cross(f, cu) * lat + cu * (wall ? x * 0.08 : -p.h);
    double len = dir.Length(), L = wall ? len : Math.Min(110, i == 0 ? len * 6 : len * (1 + 1.1 * Math.Min(suspM, p.h) / p.h) + 1);
    if (cam.AvailableScanRange < L) return;   // wait for charge, keep this ray
    Vector3D end = pos + dir * (L / len);
    var info = cam.Raycast(end);
    if (!info.IsEmpty() && info.HitPosition.HasValue)
    {
        bool self = own.Contains(info.EntityId);
        if (self && !p.blocked) { p.blocked = true; Msg("A camera ray hits the car itself: move the camera"); }
        p.st[i] = self ? 0 : 1; p.w[i] = info.HitPosition.Value;
    }
    else { p.st[i] = 2; p.w[i] = end; }
    p.idx++;
    if (p.st[i] == 2 && i < p.n - 1)   // past the first miss everything is hidden: skip to the wall ray
        while (p.idx < p.n - 1) p.st[p.idx++] = 0;
    if (p.idx == p.n && p.m == p.n && Refine(p, pos, up, f)) return;   // something odd: look closer
    if (p.idx >= p.m) { EvalLine(cam, p, up, f); p.idx = 0; p.m = p.n; }
}

// If a ray fell into a dip or found nothing, aim a few extra rays around that spot
bool Refine(Prof p, Vector3D pos, Vector3D up, Vector3D f)
{
    double fu = f.Dot(up), tan = fu / Math.Sqrt(Math.Max(0.05, 1 - fu * fu));
    Vector3D fl = Vector3D.Normalize(f - up * fu);
    for (int i = 0; i < p.n - 1; i++)
    {
        if (p.st[i] == 0) continue;
        Vector3D rel = p.w[i] - pos;
        if (p.st[i] == 1 && rel.Dot(up) > -p.h + rel.Dot(fl) * tan - 0.15) continue;
        double lo = i > 0 ? p.tx[i - 1] : p.tx[0], hi = p.st[i] == 1 && i < p.n - 2 ? p.tx[i + 1] : p.tx[i];
        if (hi - lo < 0.1) return false;
        int k = p.st[i] == 2 ? 2 : EXTRA;
        for (int j = 0; j < k; j++) p.tx[p.n + j] = lo + (hi - lo) * (j + 1) / (k + 1.0);
        p.m = p.n + k;
        return true;
    }
    return false;
}

// Works against gravity, not the car's nose, so hills and suspension dive do not look like holes
void EvalLine(IMyCameraBlock cam, Prof p, Vector3D up, Vector3D f)
{
    double sl = Math.Max(-0.95, Math.Min(0.95, f.Dot(up))), tilt = Math.Asin(sl), ps = tilt * DEG, tan = Math.Tan(tilt);
    Vector3D fl = Vector3D.Normalize(f - up * f.Dot(up)), pos = cam.GetPosition();
    double lx = 0, ly = -p.h, ax = 0, ay = -p.h, gx = 0, dist = -1, sus = -1;
    double down = Math.Min(0, ps) - dropS, rise = Math.Max(0, ps) + climbS;
    int type = 0;
    double sg = Math.Min(suspM, p.h);
    for (int i = 0; i < p.m; i++)   // near to far, the wall ray last
    {
        int j = i;
        while (j > 0 && Aim(p, p.ord[j - 1]) > Aim(p, i)) { p.ord[j] = p.ord[j - 1]; j--; }
        p.ord[j] = i;
    }
    for (int q = 0; q < p.m; q++)
    {
        int i = p.ord[q];
        Vector3D rel = p.w[i] - pos;
        double x = rel.Dot(fl), y = rel.Dot(up);
        if (p.line == 0 && i < p.n) { p.cx[i] = x; p.cy[i] = y - x * tan + p.h; p.cs[i] = p.st[i]; }
        if (type != 0 || p.st[i] == 0 || x < 0.3) continue;   // x: already driven past it
        double aA = Math.Atan2(y - ay, Math.Max(0.05, Math.Abs(x - ax))) * DEG;
        if (y - ay < -dropM && aA < down) { type = 1; dist = ax; continue; }   // for a miss, the ground is even lower
        if (p.st[i] == 2)
        {
            if (sus < 0 && y < -p.h + x * tan - sg) sus = lx;
            continue;
        }
        double a = Math.Atan2(y - ly, Math.Max(0.05, Math.Abs(x - lx))) * DEG;
        double plane = -p.h + x * tan;
        bool pit = ay < -p.h + ax * tan - 0.15;
        bool face = a > Math.Max(55, rise);   // two hits stacked on a steep face
        if ((a > rise && y - ay > (pit ? 0.25 : stepM)) || (face && (pit ? y - ay > 0.12 : y > plane + stepM)))
        {
            type = pit ? 1 : 2; dist = pit ? gx : x;   // steep rise out of a dip = far side of a hole
            continue;
        }
        if (a <= rise && a >= down) { ax = x; ay = y; }
        if (y > plane - 0.15) gx = x;
        lx = x; ly = y;
    }
    if (type == 0 && sus >= 0) { type = 3; dist = sus; }
    int k = p.line;
    bool again = false;
    if (type != 0)
    {
        bool same = p.cf[k] > 0 && p.age[k] < 2 && Math.Abs(p.hd[k] - dist) < 4 && (p.ht[k] == type || p.ht[k] + type != 5);
        p.cf[k] = same ? Math.Min(9, p.cf[k] + 1) : 1;
        p.hd[k] = Math.Max(0, dist); p.ht[k] = type;
        again = p.cf[k] == 1 && !p.rep;   // look again at once before trusting it
    }
    else { p.cf[k] = 0; p.hd[k] = -1; }
    p.age[k] = 0;
    p.rep = again;
    if (!again) p.line = (k + 1) % 3;
}

// ===================== gyro =====================
void GyroRot(Vector3D rv)
{
    double len = rv.Length();
    if (len > gyroMax) rv *= gyroMax / len;
    foreach (var g in gyros)
    {
        g.GyroOverride = true;
        Vector3D l = Vector3D.TransformNormal(rv, MatrixD.Transpose(g.WorldMatrix));
        g.Pitch = (float)(invP ? -l.X : l.X);
        g.Yaw = (float)(invY ? -l.Y : l.Y);
        g.Roll = (float)(invR ? -l.Z : l.Z);
    }
}

double FuelPct()
{
    if (tanks.Count > 0) { double s = 0; foreach (var t in tanks) s += t.FilledRatio; return 100 * s / tanks.Count; }
    double cur = 0, max = 0;
    foreach (var b in batts) { cur += b.CurrentStoredPower; max += b.MaxStoredPower; }
    return max > 0 ? 100 * cur / max : -1;
}

// ===================== displays =====================
void DrawDash()
{
    sb.Clear();
    string gs = mode == 'D' ? gear.ToString() + (autoGear ? "A" : "M") : "";
    sb.Append(fSpeedKmh.ToString("0")).Append(" km/h\n");
    sb.Append("GEAR ").Append(mode).Append(gs).Append("   IGN ").Append(ign ? "ON" : "OFF").Append('\n');
    if (fuel >= 0) sb.Append("FUEL ").Append(fuel.ToString("0")).Append("%").Append(fuel < 15 ? "  LOW!" : "").Append('\n');
    sb.Append(sigL || hazard ? "<" : " ").Append(" ").Append(hazard ? "HAZ" : "   ").Append(" ").Append(sigR || hazard ? ">" : " ");
    sb.Append("  LIGHT ").Append(lightsAuto ? "AUTO" : (headMode == 0 ? "OFF" : headMode == 1 ? "LOW" : "HIGH")).Append('\n');
    if (battPct >= 0 && battPct < 10) sb.Append("!! CHARGE BATTERY: ").Append(battPct.ToString("0")).Append("% !!\n");
    if (cruise) sb.Append("CRUISE ").Append((cruiseSpeed * K).ToString("0")).Append('\n');
    if (aebActive || warnHaz)
        sb.Append(aebActive ? "!! STOP: " : "! CAUTION: ").Append(HazName(hazShownType))
          .Append(hazShown.ToString("0")).Append("m ").Append(lastRear ? "BEHIND" : "AHEAD").Append('\n');
    sb.Append("PITCH ").Append(pitchDeg.ToString("+0;-0;0")).Append(" ROLL ").Append(rollDeg.ToString("+0;-0;0"));
    if (tiltWarn2) sb.Append("  TILT!");
    sb.Append('\n');
    sb.Append("ABS ").Append(absOn ? (absActive ? "*" : "on") : "--");
    sb.Append(" TC ").Append(tcOn ? (tcActive ? "*" : "on") : "--");
    sb.Append(" ESC ").Append(escOn ? (escActive ? "*" : "on") : "--");
    sb.Append(" HOLE ").Append(holeOn ? "on" : "--").Append('\n');
    sb.Append("ODO ").Append((odo / 1000).ToString("0.0")).Append(" km  TRIP ").Append((trip / 1000).ToString("0.0")).Append('\n');
    sb.Append("WHEELS ").Append(wheelsOk).Append("/").Append(wheels.Count);
    string t = sb.ToString();
    if (t == lastDash) return;
    lastDash = t;
    foreach (var s in surfaces) s.WriteText(t);
}

double Aim(Prof p, int i) { return i == p.n - 1 ? 1e6 : p.tx[i]; }

string HazName(int t) { return t == 2 ? "OBSTACLE " : t == 3 ? "DROP? " : "HOLE/DROP "; }

// Side view of the ground ahead (or behind when reversing): '=' ground, '!' hazard, 'V' no ground found
void DrawTerrain()
{
    Prof p = lastRear ? pR : pF;
    tsb.Clear();
    if (!holeOn) tsb.Append("HOLE PROTECTION OFF");
    else if (!p.ready) tsb.Append("TERRAIN: camera not calibrated\nStop on level ground, ignition on.\nNeeds [CamF]/[CamR] tag.");
    else
    {
        const int cols = 32;
        for (int r = 0; r < 7; r++) for (int c = 0; c < cols; c++) tg[r][c] = r == 3 ? '.' : ' ';
        double far = Math.Max(p.range, p.x0 * 2), hz = -1; int ht = 0;
        for (int i = 0; i < 3; i++)
            if (p.cf[i] >= 2 && p.age[i] < 2 && (hz < 0 || p.hd[i] < hz)) { hz = p.hd[i]; ht = p.ht[i]; }
        for (int c = 0; c < cols; c++)
        {
            double x = (c + 0.5) * far / cols;
            int bi = 0; double bd = 1e9;
            for (int i = 0; i < p.n - 1; i++) { double d = Math.Abs((p.cs[i] == 1 ? p.cx[i] : p.tx[i]) - x); if (d < bd) { bd = d; bi = i; } }
            if (p.cs[bi] == 0) continue;
            if (p.cs[bi] == 2) { tg[6][c] = 'V'; tg[5][c] = 'V'; continue; }
            double dyg = p.cy[bi];
            int row = (int)Math.Round(3 - Math.Max(-3, Math.Min(3, dyg)));
            bool bad = hz >= 0 && x >= hz - 1 && x <= hz + 3;
            tg[row][c] = bad ? '!' : '=';
        }
        tsb.Append(lastRear ? "BEHIND" : "AHEAD");
        if (hz >= 0) tsb.Append("  ").Append(HazName(ht)).Append(hz.ToString("0")).Append("m");
        tsb.Append('\n');
        for (int r = 0; r < 7; r++) tsb.Append(tg[r]).Append('\n');
        tsb.Append("0m").Append(' ', cols - 5).Append(Math.Max(p.range, p.x0 * 2).ToString("0")).Append('m');
    }
    string t = tsb.ToString();
    if (t == lastTer) return;
    lastTer = t;
    foreach (var s in tSurfaces) s.WriteText(t);
}

// ===================== commands =====================
void SetMode(char c)
{
    if (Math.Abs(vFnow) > 3 && c != 'N') { Msg("Too fast to shift to " + c); return; }
    mode = c; cruise = false;
}

void Toggle(ref bool flag, string p, string name)
{
    flag = p == "on" ? true : p == "off" ? false : !flag;
    Msg(name + (flag ? " ON" : " OFF"));
}

void Command(string arg)
{
    string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
    string c = a[0], p = a.Length > 1 ? a[1] : "";
    double num;
    switch (c)
    {
        case "ign": case "ignition": Toggle(ref ign, p, "Ignition"); break;
        case "p": case "park": SetMode('P'); break;
        case "d": case "drive": SetMode('D'); break;
        case "r": case "reverse": SetMode('R'); break;
        case "n": case "neutral": SetMode('N'); break;
        case "gear":
            if (p == "auto") { autoGear = true; Msg("Auto gearbox"); }
            else if (p == "up") { autoGear = false; gear = Math.Min(gearMax.Length, gear + 1); Msg("Gear " + gear); }
            else if (p == "down") { autoGear = false; gear = Math.Max(1, gear - 1); Msg("Gear " + gear); }
            else if (double.TryParse(p, out num)) { autoGear = false; gear = (int)Math.Max(1, Math.Min(gearMax.Length, num)); Msg("Gear " + gear); }
            break;
        case "cruise":
            if (double.TryParse(p, out num)) { cruiseSpeed = num / K; cruise = ign && mode == 'D'; }
            else if (cruise || p == "off") cruise = false;
            else if (vFnow > 5 && ign && mode == 'D') { cruiseSpeed = vFnow; cruise = true; }
            else { Msg("Cruise needs D and >18 km/h"); break; }
            Msg(cruise ? "Cruise " + (cruiseSpeed * K).ToString("0") + " km/h" : "Cruise OFF");
            break;
        case "limit":
            if (double.TryParse(p, out num)) { topSpeed = num <= 0 ? 1000 : num / K; Msg("Top speed " + (num <= 0 ? "off" : num.ToString("0") + " km/h")); }
            break;
        case "hold": Toggle(ref hillHold, p, "Hill hold"); break;
        case "abs": Toggle(ref absOn, p, "ABS"); break;
        case "tc": Toggle(ref tcOn, p, "Traction control"); break;
        case "esc": Toggle(ref escOn, p, "Stability control"); break;
        case "hole":
            if (p == "cautious" || p == "normal") { cautious = p == "cautious"; holeOn = true; Msg("Hole protection " + p); }
            else Toggle(ref holeOn, p, "Hole protection");
            break;
        case "camcal": pF.ready = false; pR.ready = false; calT = 2; Msg("Recalibrating cameras (stop on level ground)"); break;
        case "lights":
            if (p == "auto") lightsAuto = true;
            else
            {
                lightsAuto = false;
                headMode = p == "off" ? 0 : p == "low" ? 1 : p == "high" ? 2 : (headMode + 1) % 3;
            }
            Msg("Lights " + (lightsAuto ? "auto" : headMode == 0 ? "off" : headMode == 1 ? "low" : "high"));
            break;
        case "left": sigL = !sigL; sigR = false; hazard = false; break;
        case "right": sigR = !sigR; sigL = false; hazard = false; break;
        case "hazard": hazard = !hazard; sigL = false; sigR = false; break;
        case "horn": foreach (var h in horns) h.Play(); break;
        case "lock": foreach (var d in doors) { d.CloseDoor(); d.Enabled = false; } Msg("Doors locked"); break;
        case "unlock": foreach (var d in doors) d.Enabled = true; Msg("Doors unlocked"); break;
        case "ride":
            { double f = p == "low" ? 0.2 : p == "high" ? 0.9 : 0.5; foreach (var wh in wheels) SetFrac(wh, "Height", f); Msg("Ride height " + p); }
            break;
        case "susp":
            { double f = p == "sport" ? 0.8 : 0.3; foreach (var wh in wheels) SetFrac(wh, "Strength", f); Msg("Suspension " + p); }
            break;
        case "trip": trip = 0; Msg("Trip reset"); break;
        case "gyrotest":
            gyroTest = 90;
            gyroTestAxis = p == "pitch" ? new Vector3D(1, 0, 0) : p == "roll" ? new Vector3D(0, 0, -1) : new Vector3D(0, 1, 0);
            Msg("Gyro test " + (p == "" ? "yaw" : p) + ": expect left turn / nose up / right side down");
            break;
        case "setup": case "refresh": Setup(); Msg("Rescanned"); break;
        case "help": Msg("ign p d r n gear cruise limit hold abs tc esc hole camcal lights left right hazard horn lock unlock ride susp trip gyrotest setup"); break;
        default: Msg("Unknown command: " + c); break;
    }
}

void SetFrac(IMyMotorSuspension w, string prop, double f)
{
    float mn = w.GetMinimum<float>(prop), mx = w.GetMaximum<float>(prop);
    w.SetValueFloat(prop, (float)(mn + (mx - mn) * f));
}
