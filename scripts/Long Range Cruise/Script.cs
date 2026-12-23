/*  LONG-RANGE CRUISE - flies far on planets for the least energy per kilometer
 *  Paste everything into its own Programmable Block, on the same grid as cockpit and thrusters.
 *  Fly level, point where you want to go, run "on". Costs nothing on the server while off.
 *
 *  Run arguments:  on | off | toggle | sweep (measure again) | a number (fixed speed, e.g. 80) | auto
 *  Pressing S, switching dampeners off, leaving the seat or closing in on terrain ends the cruise.
 *
 *  LCDs: put [cruise] in the name of an LCD (or [cruise:2] on a cockpit = its 2nd screen).
 *  Screens are looked up when the script loads and each time a cruise starts.
 *
 *  What it does:
 *   1. Holds speed without the braking thrusters fighting it; vanilla has no drag, so you coast.
 *   2. Hovers on the most efficient lift thrusters and switches surplus ones off (ions waste most
 *      of their power in thick air), choosing ones that balance around the center of mass.
 *   3. Measures drag and lift at every speed while accelerating, then settles at the speed with the
 *      lowest energy per meter. No drag: that is top speed. Aerodynamic Physics: often slower.
 *
 *  !! While cruising, the braking thrusters are OFF. If this block is destroyed or loses power they
 *     stay off, so keep a toolbar button that switches your thrusters on.
 */

// ---------- SETTINGS ----------
const string IgnoreTag     = "[nocruise]"; // thrusters with this in their name are left alone
const string LcdTag        = "cruise";     // screens named [cruise] show the status
const double MaxSpeed      = 0;     // m/s, 0 = the server's limit
const double MinAltitude   = 100;   // m above ground; lower than this ends the cruise
const double LiftReserve   = 1.6;   // lift kept switched on, times the ship's weight
const double SweepAccel    = 2.0;   // m/s2 wanted while speeding up
const double BaseLoadMW    = 0;     // what the rest of the ship uses; higher = flies faster
const bool   HydrogenFirst = false; // true = burn hydrogen before electricity
const bool   HeatLimit     = true;  // with air drag present, stay below hull-burning speed
const bool   Unattended    = false; // true = keep cruising with nobody in the seat
// ------------------------------

class Thr { public IMyThrust T; public double Wpn, Max, Cost; public Vector3D Pos; public bool Use; }

const int Bins = 40;
readonly List<Thr> fwd = new List<Thr>(), back = new List<Thr>(), lift = new List<Thr>();
readonly List<Thr> pool = new List<Thr>();
readonly List<long> touched = new List<long>();
readonly double[] drag = new double[Bins + 1], hov = new double[Bins + 1];
readonly bool[] seen = new bool[Bins + 1];
readonly List<IMyTextSurface> lcds = new List<IMyTextSurface>();
string lcdText;
readonly List<IMyBatteryBlock> bats = new List<IMyBatteryBlock>();
readonly StringBuilder sb = new StringBuilder();

IMyShipController ctrl;
int state, slow, plan, still, warm, weak, coastN, steady, cooldown, climb;   // state: 0 off, 1 sweep, 2 coast, 3 cruise
double limit, binW, vTop, vSet, vFixed, vPrev, vSlow, aPrev, pD, pU, pV, mass, frac, frac0;
double capF, costF = 10, costU = 10, sD = 1, sU = 1, elevPrev = -1, brake, nowJ, coastSum, extra;
bool pend, air, gravity, liftCut, full;

public Program()
{
    Restore();      // undo anything a previous run left switched off
    FindLcds();
    Say("CRUISE ready. Run with: on");
}

public void Main(string arg, UpdateType src)
{
    if ((src & UpdateType.Update10) != 0) { if (state != 0) Step(); return; }
    arg = (arg ?? "").Trim().ToLower();
    double n = 0;
    if (arg == "off") Stop("switched off");
    else if (arg == "on" || arg == "" || arg == "toggle")
    {
        if (state == 0) Start(); else if (arg != "on") Stop("switched off");
    }
    else if (arg == "auto") { vFixed = 0; if (state == 0) Start(); else Choose(); }
    else if (arg == "sweep") { if (state == 0) Start(); else Sweep(); }
    else if (double.TryParse(arg, out n) && n > 0)
    {
        vFixed = n;
        if (state == 0) Start(); else Fix();
    }
    else Echo("Unknown argument: " + arg);
}

// ---------- start / stop ----------
void Start()
{
    FindLcds();
    var grid = Me.CubeGrid;
    GridTerminalSystem.GetBlocksOfType(bats, b => b.IsSameConstructAs(Me));
    var cs = new List<IMyShipController>();
    GridTerminalSystem.GetBlocksOfType(cs, c => c.CubeGrid == grid && c.CanControlShip);
    ctrl = null;
    for (int i = 0; i < cs.Count; i++)
        if (ctrl == null || cs[i].IsUnderControl || (cs[i].IsMainCockpit && !ctrl.IsUnderControl))
        { ctrl = cs[i]; if (ctrl.IsUnderControl) break; }
    if (ctrl == null) { Say("No cockpit or remote on this grid."); return; }
    if (!Unattended && !ctrl.IsUnderControl) { Say("Sit in the cockpit first."); return; }

    fwd.Clear(); back.Clear(); lift.Clear();
    var m = ctrl.WorldMatrix; var com = ctrl.CenterOfMass;
    var th = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType(th, t => t.CubeGrid == grid && t.Enabled && t.IsFunctional
        && !t.CustomName.Contains(IgnoreTag));
    bool large = grid.GridSizeEnum == MyCubeSize.Large;
    for (int i = 0; i < th.Count; i++)
    {
        var d = th[i].WorldMatrix.Backward;         // the way it pushes the ship
        double f = d.Dot(m.Forward), u = d.Dot(m.Up);
        var list = f > 0.9 ? fwd : f < -0.9 ? back : u > 0.9 ? lift : null;
        if (list == null) continue;
        var p = th[i].WorldMatrix.Translation - com;
        list.Add(new Thr { T = th[i], Max = th[i].MaxThrust, Wpn = WattsPerNewton(th[i], large),
                           Pos = p - d * p.Dot(d) });
    }
    if (fwd.Count == 0) { Say("No forward thrusters found."); return; }

    mass = ctrl.CalculateShipMass().PhysicalMass;
    var g = ctrl.GetNaturalGravity(); gravity = g.LengthSquared() > 0.01;
    double e = 0;
    if (gravity && ctrl.TryGetPlanetElevation(MyPlanetElevation.Surface, out e) && e < MinAltitude)
    { Say("Too low: climb above " + MinAltitude + " m first."); return; }

    double world = large ? World.LargeShipMaxSpeed : World.SmallShipMaxSpeed;
    if (world < 1) world = 100;
    limit = MaxSpeed > 0 ? Math.Min(MaxSpeed, world) : world;
    binW = limit / Bins;
    brake = 0;
    for (int i = 0; i < back.Count; i++) brake += back[i].T.MaxEffectiveThrust;
    brake /= mass;

    ctrl.DampenersOverride = true;
    for (int i = 0; i < back.Count; i++) { touched.Add(back[i].T.EntityId); back[i].T.Enabled = false; }
    for (int i = 0; i < fwd.Count; i++) touched.Add(fwd[i].T.EntityId);
    Remember();
    PlanLift();
    slow = plan = climb = 0; elevPrev = -1;
    vSlow = Speed();
    Runtime.UpdateFrequency = UpdateFrequency.Update10;
    Sweep();
    if (vFixed > 0) Fix();
    Status();
}

void Fix()
{
    vSet = Math.Min(vFixed, limit); full = false; state = 3; steady = 0; extra = 0;
    PlanForward(mass * SweepAccel);
}

void Say(string text) { Echo(text); ToLcd(text); }

void Stop(string why)
{
    Runtime.UpdateFrequency = UpdateFrequency.None;
    state = 0; frac = 0;
    for (int i = 0; i < fwd.Count; i++) if (fwd[i].T.ThrustOverridePercentage > 0) fwd[i].T.ThrustOverridePercentage = 0;
    for (int i = 0; i < back.Count; i++) back[i].T.Enabled = true;
    AllLift();
    touched.Clear(); Storage = "";
    Say("CRUISE OFF: " + why + "\nAll thrusters are back on.");
}

// Storage always lists what is switched off, so a reload or recompile can never strand the ship
void Remember() { Storage = string.Join(";", touched); }

void Restore()
{
    var s = (Storage ?? "").Split(';'); long id = 0;
    for (int i = 0; i < s.Length; i++)
    {
        if (!long.TryParse(s[i], out id)) continue;
        var t = GridTerminalSystem.GetBlockWithId(id) as IMyThrust;
        if (t != null) { t.Enabled = true; t.ThrustOverridePercentage = 0; }
    }
    Storage = "";
}

double Speed() { return ctrl.GetShipVelocities().LinearVelocity.Dot(ctrl.WorldMatrix.Forward); }

// ---------- every 10 ticks ----------
void Step()
{
    if (ctrl.Closed) { Stop("cockpit lost"); return; }
    var mv = ctrl.MoveIndicator;
    if (mv.Z > 0.1f) { Stop("you braked"); return; }
    if (!Unattended && !ctrl.IsUnderControl) { Stop("nobody in the seat"); return; }
    if (!ctrl.DampenersOverride) { Stop("dampeners are off"); return; }
    if (mv.Y > 0.1f) { if (liftCut) AllLift(); climb = 10; }

    double v = Speed();
    if (state == 1) Sample(v);
    else if (state == 2) Coast(v);
    else if (slow % 3 == 0) Throttle(v);
    vPrev = v;
    if (++slow >= 10) { slow = 0; Slow(v); }
}

// Slope of the flight path costs or gives thrust
double GravityAlong() { return gravity ? mass * ctrl.GetNaturalGravity().Dot(ctrl.WorldMatrix.Forward) : 0; }

double Sum(List<Thr> l)
{
    double s = 0;
    for (int i = 0; i < l.Count; i++) s += l[i].T.CurrentThrust;
    return s;
}

// ---------- sweep: speed up at constant thrust and learn drag and lift at each speed ----------
void Sweep()
{
    Array.Clear(seen, 0, seen.Length);
    sD = sU = 1; pend = air = full = false; still = warm = 0; aPrev = 0; vTop = 0; cooldown = 40;
    vPrev = Speed();
    PlanForward(mass * SweepAccel);
    SetThrottle(1);
    state = 1;
}

void Sample(double v)
{
    if (++warm < 6) return;                         // let the thrusters reach full power first
    double a = (v - vPrev) * 6, D = Sum(fwd) + GravityAlong() - mass * a, U = Sum(lift);
    // a sample only counts once the next one shows the speed limiter hadn't cut in
    if (pend && a > aPrev * 0.5) Learn(pV, pD, pU);
    pend = a > 0.05; pV = (v + vPrev) / 2; pD = D; pU = U; aPrev = a;
    if (D > mass * 0.3 && a > 0.3 && v < limit * 0.9) air = true;
    double top = Cap();
    still = a < 0.08 ? still + 1 : 0;
    if (still >= 12 && !full && v < top * 0.985)
    {   // stuck on air drag: drag can fall off again near top speed, so try once with everything
        full = true; still = warm = 0; pend = false;
        PlanForward(1e15); SetThrottle(1);
        return;
    }
    if (v >= top * 0.985 || still >= 12)
    {
        vTop = v; coastN = 0; coastSum = 0;
        SetThrottle(0);
        state = 2;
    }
}

// the hull heats with speed squared; keeps Aerodynamic Physics below its warning level (default settings)
double Cap() { return HeatLimit && air ? Math.Min(limit, 0.9 * Math.Sqrt(375 * World1())) : limit; }
double World1() { return Me.CubeGrid.GridSizeEnum == MyCubeSize.Large ? World.LargeShipMaxSpeed : World.SmallShipMaxSpeed; }

void Learn(double v, double D, double U)
{
    int i = (int)MathHelper.Clamp(v / binW, 0, Bins);
    if (D < mass * 0.05) D = 0;
    if (seen[i]) { drag[i] += (D - drag[i]) * 0.3; hov[i] += (U - hov[i]) * 0.3; }
    else { drag[i] = D; hov[i] = U; seen[i] = true; }
}

// engines off for two seconds: the only honest drag reading at top speed
void Coast(double v)
{
    if (++coastN > 3) coastSum += -mass * (v - vPrev) * 6 + GravityAlong();
    if (coastN < 12) return;
    int i = (int)MathHelper.Clamp(vTop / binW, 0, Bins);
    seen[i] = false;
    Learn(vTop, coastSum / 9, Sum(lift));
    state = 3; sD = sU = 1; steady = 0;
    Choose();
}

double Vel(int i) { return Math.Min((i + 0.5) * binW, vTop); }

// energy per meter = power / speed; take the cheapest speed, prefer faster when it's a tie
void Choose()
{
    if (vFixed > 0) { vSet = Math.Min(vFixed, limit); return; }
    int best = -1; double bj = 0;
    for (int i = Bins; i >= 0; i--)
    {
        if (!seen[i] || Vel(i) < 5) continue;
        double j = J(i);
        if (best < 0 || j < bj * 0.985) { best = i; bj = j; }
    }
    if (best < 0) { vSet = Math.Max(vTop, 20); return; }
    double v = Vel(best), cur = vSet; full = false;
    int c = (int)MathHelper.Clamp(cur / binW, 0, Bins);
    if (cur > 5 && seen[c] && c != best && J(c) < bj * 1.03 && state == 3 && cooldown < 30) return;  // not worth a change
    extra = 0;
    vSet = v >= Cap() * 0.96 ? Cap() : v;           // the top bin means: as fast as allowed
    PlanForward(drag[best] * sD * 1.3 + mass * 0.3);
}

double J(int i) { return (drag[i] * sD * costF + hov[i] * sU * costU + BaseLoadMW * 1e6) / Vel(i); }

// ---------- cruise ----------
void Throttle(double v)
{
    int i = (int)MathHelper.Clamp(vSet / binW, 0, Bins);
    double err = vSet - v;
    if (Math.Abs(err) < 8 && (frac < 1 || err < 0)) extra = MathHelper.Clamp(extra + mass * err * 0.05, -capF, capF);
    double need = extra + (seen[i] ? drag[i] * sD : 0) - GravityAlong() + mass * err * 0.5;
    double f = capF > 0 ? MathHelper.Clamp(need / capF, 0, 1) : 0;
    if (v > vSet + 1.5) f = 0;
    if (f < 0.01) f = 0;
    weak = f == 1 && v < vPrev + 0.05 ? weak + 1 : 0;
    if (weak > 3 && !full) { full = true; weak = 0; PlanForward(1e15); return; }   // not enough push: use every engine
    if (f == 0 ? frac != 0 : Math.Abs(f - frac) > 0.02 || f == 1 && frac != 1) SetThrottle(f);
}

void SetThrottle(double f)
{
    frac = f;
    for (int i = 0; i < fwd.Count; i++)
        if (fwd[i].Use) fwd[i].T.ThrustOverridePercentage = (float)f;
}

// ---------- every 100 ticks ----------
void Slow(double v)
{
    var g = ctrl.GetNaturalGravity(); double gl = g.Length();
    gravity = gl > 0.1;
    double e = 0;
    if (gravity && ctrl.TryGetPlanetElevation(MyPlanetElevation.Surface, out e))
    {
        double closing = elevPrev < 0 ? 0 : (elevPrev - e) * 0.6;
        elevPrev = e;
        double stop = brake > 0.01 ? v / brake : 60;
        if (e < MinAltitude) { Stop("only " + e.ToString("0") + " m above ground"); return; }
        if (closing > 2 && e / closing < stop + 5) { Stop("TERRAIN AHEAD"); return; }
    }
    else elevPrev = -1;

    if (cooldown > 0) cooldown--;
    if (climb > 0 && --climb == 0) PlanLift();
    else if (liftCut && LiftOn() < mass * gl * 1.2) { AllLift(); climb = 10; }   // got heavier or air got thinner

    if (++plan >= 18)       // about every 30 s
    {
        plan = 0;
        mass = ctrl.CalculateShipMass().PhysicalMass;
        if (climb == 0) PlanLift();
        if (state == 3) Choose();
    }

    if (state == 3)
    {   // compare with what the sweep predicted: air density and lift change with altitude
        double U = Sum(lift);
        int i = (int)MathHelper.Clamp(v / binW, 0, Bins);
        double D = -1;
        if (frac == frac0 && ++steady > 1) D = Math.Max(0, Sum(fwd) + GravityAlong() - mass * (v - vSlow) * 0.6);
        else if (frac != frac0) steady = 0;
        if (seen[i])
        {
            if (hov[i] > mass * 0.1) sU += (MathHelper.Clamp(U / hov[i], 0.05, 5) - sU) * 0.2;
            if (D >= 0 && drag[i] > mass * 0.05) sD += (MathHelper.Clamp(D / drag[i], 0.05, 5) - sD) * 0.2;
        }
        // drag appeared from nowhere (entered air), or it faded enough to go faster than ever tried
        if (vFixed == 0 && cooldown == 0 && (seen[i] && drag[i] <= mass * 0.05 && D > mass * 0.3
            || sD < 0.5 && vTop < limit * 0.95)) Sweep();
        nowJ = v > 5 ? ((D >= 0 ? D : seen[i] ? drag[i] * sD : 0) * costF + U * costU + BaseLoadMW * 1e6) / v : 0;
    }
    frac0 = frac; vSlow = v;
    Status();
}

// ---------- choosing thrusters ----------
double WattsPerNewton(IMyThrust t, bool large)      // at full efficiency, from the game's block data
{
    var s = t.BlockDefinition.SubtypeId; bool big = s.Contains("BlockLarge");
    if (s.Contains("Hydrogen")) return HydrogenFirst ? 0.1 : 1000;
    if (s.Contains("Atmo")) return large ? (big ? 2.6 : 3.7) : (big ? 4.2 : 6.3);
    return large ? (big ? 7.8 : 9.7) : 13.9;
}

// Cheapest first; among equally cheap ones, those that keep the pushing point over the center of mass.
// Returns usable newtons, cost = average watts per newton.
double Pick(List<Thr> l, double need, out double cost)
{
    pool.Clear();
    for (int i = 0; i < l.Count; i++)
    {
        var t = l[i]; t.Use = false;
        double n = t.T.Closed || !t.T.IsFunctional ? 0 : t.T.MaxEffectiveThrust;
        if (n <= 0) continue;
        t.Cost = t.Wpn * t.Max / n;
        pool.Add(t);
    }
    double sum = 0, watt = 0; var tq = Vector3D.Zero;
    if (pool.Count > 70)
    {   // huge ship: plain cheapest-first, so the run stays far below the game's instruction limit
        pool.Sort((a, b) => a.Cost.CompareTo(b.Cost));
        for (int i = 0; i < pool.Count && sum < need; i++)
        {
            double n = pool[i].T.MaxEffectiveThrust;
            pool[i].Use = true; sum += n; watt += n * pool[i].Cost;
        }
        pool.Clear();
    }
    while (pool.Count > 0 && sum < need)
    {
        double low = double.MaxValue, best = double.MaxValue; int b = 0;
        for (int i = 0; i < pool.Count; i++) if (pool[i].Cost < low) low = pool[i].Cost;
        for (int i = 0; i < pool.Count; i++)
        {
            var t = pool[i];
            if (t.Cost > low * 1.15) continue;
            double n = t.T.MaxEffectiveThrust, q = (tq + t.Pos * n).Length() / (sum + n);
            if (q < best) { best = q; b = i; }
        }
        var p = pool[b]; double f = p.T.MaxEffectiveThrust;
        p.Use = true; sum += f; watt += f * p.Cost; tq += p.Pos * f;
        pool[b] = pool[pool.Count - 1]; pool.RemoveAt(pool.Count - 1);
    }
    cost = sum > 0 ? watt / sum : 10;
    return sum;
}

void PlanForward(double need)
{
    double f = frac;
    for (int i = 0; i < fwd.Count; i++) if (fwd[i].Use) fwd[i].T.ThrustOverridePercentage = 0;
    capF = Pick(fwd, Math.Max(need, mass * 0.3), out costF);
    frac = 0;
    if (state == 3 && f > 0) Throttle(Speed());
}

void PlanLift()
{
    double g = ctrl.GetNaturalGravity().Length();
    if (g < 0.1) { AllLift(); costU = 0; return; }  // no weight to carry
    // positions were stored in world space at start, so re-read them against the center of mass
    var com = ctrl.CenterOfMass;
    for (int i = 0; i < lift.Count; i++)
    {
        var w = lift[i].T.WorldMatrix; var p = w.Translation - com;
        lift[i].Pos = p - w.Backward * p.Dot(w.Backward);
    }
    double need = mass * g * LiftReserve;
    if (Pick(lift, need, out costU) < need) { AllLift(); return; }
    bool change = false;
    for (int i = 0; i < lift.Count; i++)
    {
        var t = lift[i];
        if (t.T.Enabled == t.Use) continue;
        t.T.Enabled = t.Use;
        if (!t.Use && !touched.Contains(t.T.EntityId)) { touched.Add(t.T.EntityId); change = true; }
        if (!t.Use) liftCut = true;
    }
    if (change) Remember();
}

double LiftOn()
{
    double s = 0;
    for (int i = 0; i < lift.Count; i++) if (lift[i].T.IsWorking) s += lift[i].T.MaxEffectiveThrust;
    return s;
}

void AllLift()
{
    for (int i = 0; i < lift.Count; i++) if (!lift[i].T.Enabled) lift[i].T.Enabled = true;
    liftCut = false;
}

void Status()
{
    int off = 0;
    for (int i = 0; i < lift.Count; i++) if (!lift[i].T.Enabled) off++;
    sb.Clear();
    sb.Append("CRUISE ").Append(state == 1 ? "measuring while speeding up" : state == 2 ? "measuring drag" : "holding speed")
      .Append("\nSpeed: ").Append(vPrev.ToString("0"));
    if (state == 3) sb.Append(" / ").Append(vSet.ToString("0")).Append(vFixed > 0 ? " m/s (fixed)" : " m/s (best)");
    sb.Append("\nThrottle: ").Append((frac * 100).ToString("0")).Append("%")
      .Append("\nAir drag: ").Append(air ? "yes" : "no")
      .Append("\nLift thrusters resting: ").Append(off).Append('/').Append(lift.Count);
    if (state == 3 && costU < 500 && costF < 500)
        sb.Append("\nEnergy: ").Append((nowJ / 3600).ToString("0.0")).Append(" kWh/km  (try other altitudes)");
    sb.Append("\nStopping: ").Append(brake > 0.01 ? (vPrev * vPrev / 2 / brake).ToString("0") + " m" : "NO BRAKING THRUSTERS");
    Echo(sb.ToString());
    if (lcds.Count == 0) return;

    sb.Clear();
    sb.Append("CRUISE  ").Append(state == 1 ? "MEASURING" : state == 2 ? "MEASURING DRAG" : vFixed > 0 ? "FIXED SPEED" : "BEST SPEED")
      .Append("\nSpeed  ").Append(vPrev.ToString("0"));
    if (state == 3) sb.Append(" / ").Append(vSet.ToString("0"));
    sb.Append(" m/s\nThrottle  ");
    Bar(frac);
    if (elevPrev >= 0) sb.Append("\nGround  ").Append(elevPrev.ToString("0")).Append(" m");
    sb.Append("\nStopping  ").Append(brake > 0.01 ? (vPrev * vPrev / 2 / brake).ToString("0") + " m" : "NO BRAKES");
    if (state == 3 && costU < 500 && costF < 500)
        sb.Append("\nEnergy  ").Append((nowJ / 3600).ToString("0.0")).Append(" kWh/km");
    sb.Append("\nLift resting  ").Append(off).Append('/').Append(lift.Count);

    double have = 0, max = 0, net = 0;              // MWh, MWh, MW leaving the batteries
    for (int i = 0; i < bats.Count; i++)
    {
        var b = bats[i];
        if (b.Closed || !b.IsWorking) continue;
        have += b.CurrentStoredPower; max += b.MaxStoredPower; net += b.CurrentOutput - b.CurrentInput;
    }
    if (max > 0)
    {
        sb.Append("\nBattery  ");
        Bar(have / max);
        sb.Append("\nRange  ");
        if (net < 0.001) sb.Append("not draining");
        else if (state != 3) sb.Append("...");
        else sb.Append((have / net * vPrev * 3.6).ToString("0")).Append(" km");
    }
    ToLcd(sb.ToString());
}

void Bar(double f)
{
    int n = (int)Math.Round(MathHelper.Clamp(f, 0, 1) * 10);
    sb.Append('[').Append('|', n).Append('.', 10 - n).Append("] ").Append((f * 100).ToString("0")).Append('%');
}

// ---------- LCDs ----------
// Any screen whose block name contains the tag. [TAG] = first screen, [TAG:2] = second screen of a cockpit.
void FindLcds()
{
    lcds.Clear(); lcdText = null;
    var l = new List<IMyTerminalBlock>();
    GridTerminalSystem.GetBlocksOfType(l, b => b.CustomName.IndexOf("[" + LcdTag, StringComparison.OrdinalIgnoreCase) >= 0
        && b.IsSameConstructAs(Me));
    for (int i = 0; i < l.Count; i++)
    {
        var name = l[i].CustomName;
        int a = name.IndexOf("[" + LcdTag, StringComparison.OrdinalIgnoreCase) + LcdTag.Length + 1, n = 1;
        int z = name.IndexOf(']', a);
        if (z < 0 || z > a && (name[a] != ':' || !int.TryParse(name.Substring(a + 1, z - a - 1), out n))) continue;
        var s = l[i] as IMyTextSurface; var p = l[i] as IMyTextSurfaceProvider;
        if (s == null && p != null && n >= 1 && n <= p.SurfaceCount) s = p.GetSurface(n - 1);
        if (s == null) continue;
        s.ContentType = ContentType.TEXT_AND_IMAGE;
        lcds.Add(s);
    }
}

// Screen text is synced to players, so it's only sent when it really changed
void ToLcd(string text)
{
    if (text == lcdText) return;
    lcdText = text;
    for (int i = 0; i < lcds.Count; i++) lcds[i].WriteText(text);
}
