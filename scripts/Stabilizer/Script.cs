/*  STABILIZER - attitude hold and thrust-torque compensation
 *  Paste everything into a Programmable Block. Needs: a cockpit/remote + gyros on the SAME grid.
 *
 *  Run arguments:  on | off | toggle | level | hold | scan
 *    level = keep the ship horizontal in gravity and hold its heading (in space: same as hold)
 *    hold  = keep exactly the attitude you let go at (use this for climbing / nose-up flight)
 *    scan  = re-read blocks and LCDs + print the balance report. Run it after rebuilding or loading cargo.
 *
 *  LCDs: put [stab] in the name of an LCD (or [stab:2] on a cockpit = its 2nd screen), then run scan.
 *
 *  Vanilla: thrust never rotates a ship, so the gyros are released whenever the ship is steady.
 *  Realistic Thrusters / Aerodynamic Physics: the script notices the ship turning by itself,
 *  then keeps control, also WHILE you steer, so off-center thrust and wind don't twist the ship.
 */

// ---------- SETTINGS ----------
const string ThrusterMod = "auto";      // Realistic Thrusters: "auto" detects it, "on" / "off" force it
const string IgnoreTag   = "[nostab]";  // gyros with this in their name are left alone
const string LcdTag      = "stab";      // screens named [stab] show the status
const double MaxRate     = 0.6;         // fastest automatic correction, rad/s
const double TurnLarge   = 0.5;         // your full-stick turn rate with a mod active, large grid, rad/s
const double TurnSmall   = 1.5;         // same, small grid
const double Deadband    = 0.017;       // rad (1 deg) of error before a released ship is corrected
// ------------------------------

const double Kp = 2, Settled = 0.004, Quiet = 0.0015;

readonly List<IMyShipController> ctrls = new List<IMyShipController>();
readonly List<IMyGyro> gyros = new List<IMyGyro>();
readonly List<IMyShipConnector> conns = new List<IMyShipConnector>();
readonly List<IMyLandingGear> gears = new List<IMyLandingGear>();
readonly List<int> gyroGroup = new List<int>();         // gyro index -> orientation group
readonly List<MyBlockOrientation> groupOri = new List<MyBlockOrientation>();
readonly List<Matrix> groupMat = new List<Matrix>();    // controller frame -> gyro frame
readonly List<Vector3> groupLast = new List<Vector3>(); // last values written
readonly List<IMyTextSurface> lcds = new List<IMyTextSurface>();
string lcdText;
readonly StringBuilder sb = new StringBuilder();

IMyShipController ctrl;
UpdateFrequency freq = UpdateFrequency.None;
bool on = true, level = true, engaged, hasTarget, docked, rtMod, useGravity, fresh;
double alpha = 0.5, wPrev;                // learned angular acceleration, last angular speed
double cx, cy, cz;                        // commanded rate, controller frame
double invR;                              // 1 / distance to the planet's center
bool parked;                              // error is negligible, only the curvature is followed
Vector3D up, tF, tU, wLast, trim;         // gravity up, target forward/up, last angular velocity, torque trim
Vector3 stick;
int slow, quiet, calm, drift, disturbed, sub;
string report = "", note = "", worst = "";

public Program()
{
    var s = (Storage ?? "").Split(';');
    if (s.Length == 3) { on = s[0] == "1"; level = s[1] == "1"; rtMod = s[2] == "1"; }
    if (ThrusterMod == "on") rtMod = true;
    if (ThrusterMod == "off") rtMod = false;
    Scan();
    Restart();
}

public void Save()
{
    Storage = (on ? "1;" : "0;") + (level ? "1;" : "0;") + (rtMod ? "1" : "0");
}

public void Main(string arg, UpdateType src)
{
    if ((src & (UpdateType.Update1 | UpdateType.Update10 | UpdateType.Update100)) == 0)
    {
        switch ((arg ?? "").Trim().ToLower())
        {
            case "on": on = true; break;
            case "off": on = false; break;
            case "": case "toggle": on = !on; break;
            case "level": level = on = true; break;
            case "hold": level = false; on = true; break;
            case "scan": Scan(); if (ThrusterMod == "auto") rtMod = false; break;
            default: note = "Unknown argument: " + arg; break;
        }
        Restart();
        return;
    }

    if ((src & UpdateType.Update1) != 0)            // pilot is steering with a mod active: 20 Hz
    {
        stick += ReadStick();
        if (++sub < 3) return;
        stick /= 3;
        Steer(3);
        stick = Vector3.Zero; sub = 0;
        return;
    }

    bool rare = (src & UpdateType.Update100) != 0;
    if (rare || ++slow >= 10) { slow = 0; Slow(); }
    if (!on || docked || ctrl == null) return;
    Hold(rare ? 100 : 10);
}

void Restart()
{
    hasTarget = false; quiet = calm = drift = disturbed = slow = sub = 0;
    stick = Vector3.Zero;
    Release();
    docked = false;
    SetFreq(on && gyros.Count > 0 && ctrls.Count > 0 ? UpdateFrequency.Update10 : UpdateFrequency.None);
    if (freq != UpdateFrequency.None) Slow(); else Status();
}

void SetFreq(UpdateFrequency f)
{
    if (f == freq) return;
    freq = f;
    Runtime.UpdateFrequency = f;
}

// ---------- every 100 ticks: everything that doesn't need to be fresh ----------
void Slow()
{
    if (ctrl == null || ctrl.Closed || !ctrl.IsUnderControl)
    {
        IMyShipController best = null;
        for (int i = 0; i < ctrls.Count; i++)
        {
            var c = ctrls[i];
            if (c.Closed || !c.CanControlShip) continue;
            if (best == null || c.IsUnderControl || (c.IsMainCockpit && !best.IsUnderControl)) best = c;
            if (c.IsUnderControl) break;
        }
        if (best != ctrl) UseController(best);
    }
    if (ctrl == null) { Release(); SetFreq(UpdateFrequency.Update100); Status(); return; }

    for (int i = 0; i < gyros.Count; i++)
        if (gyros[i].Closed) { Release(); Scan(); break; }

    bool d = Me.CubeGrid.IsStatic;
    for (int i = 0; i < conns.Count && !d; i++) d = conns[i].Status == MyShipConnectorStatus.Connected;
    for (int i = 0; i < gears.Count && !d; i++) d = gears[i].IsLocked;
    var rc = ctrl as IMyRemoteControl;
    if (rc != null && rc.IsAutoPilotEnabled) d = true;  // never fight the autopilot
    if (d) { Release(); hasTarget = false; SetFreq(UpdateFrequency.Update100); }
    else if (docked) SetFreq(UpdateFrequency.Update10);
    docked = d;

    var g = ctrl.GetNaturalGravity();
    double gl = g.Length();
    bool grav = level && gl > 0.05;
    if (grav != useGravity) { useGravity = grav; hasTarget = false; }
    if (gl > 0.05) up = -g / gl;
    Vector3D planet;
    invR = grav && ctrl.TryGetPlanetPosition(out planet) ? 1 / Math.Max(1000, (ctrl.CenterOfMass - planet).Length()) : 0;
    if (disturbed > 0) disturbed--;
    Status();
}

Vector3 ReadStick()
{
    var r = ctrl.RotationIndicator;
    return new Vector3(r.X, r.Y, ctrl.RollIndicator);
}

// ---------- fly-by-wire: only used when an outside torque is known to exist ----------
void Steer(int ticks)
{
    if (stick.LengthSquared() < 1e-6f)
    {
        quiet += ticks;
        Command(0, 0, 0);
        if (quiet >= 20) SetFreq(UpdateFrequency.Update10);
        return;
    }
    quiet = 0;
    double m = Me.CubeGrid.GridSizeEnum == MyCubeSize.Large ? TurnLarge : TurnSmall;
    double x = stick.X / 20, y = stick.Y / 20, l = Math.Sqrt(x * x + y * y);
    if (l > 1) { x /= l; y /= l; }
    Command(-x * m, -y * m, -MathHelper.Clamp(stick.Z, -1f, 1f) * m);
}

// ---------- attitude hold ----------
void Hold(int ticks)
{
    bool guard = rtMod || disturbed > 0;
    if (ctrl.IsUnderControl && ReadStick().LengthSquared() > 1e-6f)
    {
        hasTarget = false; quiet = calm = drift = 0;
        if (guard) { sub = 0; trim = Vector3D.Zero; stick = Vector3.Zero; SetFreq(UpdateFrequency.Update1); }
        else { Release(); SetFreq(UpdateFrequency.Update10); }
        return;
    }
    quiet += ticks;

    var vel = ctrl.GetShipVelocities(); Vector3D w = vel.AngularVelocity, lv = vel.LinearVelocity;
    var m = ctrl.WorldMatrix;
    Vector3D f = m.Forward, u = m.Up, r = m.Right;
    double ws = w.Length();

    if (!hasTarget)
    {
        if (guard) Command(0, 0, 0);
        bool slowing = ws > 0.05 && ws < wPrev * 0.97;      // still settling after your turn
        wPrev = ws;
        if (quiet < 20 || slowing) return;
        tF = f; tU = u; hasTarget = true; fresh = false; calm = drift = 0; wPrev = ws;
    }

    // at speed the horizon keeps dropping away: following it smoothly beats correcting in steps
    bool follow = useGravity && lv.LengthSquared() > 400;
    var turn = Vector3D.Zero;
    if (follow)
    {
        var g = ctrl.GetNaturalGravity();
        if (g.LengthSquared() > 0.0025) up = -Vector3D.Normalize(g);
        turn = up.Cross(lv) * invR;                 // the horizon's own turn rate
    }
    if (useGravity)
    {   // carry the heading around the planet's curvature
        tU = up;
        var h = Vector3D.Reject(tF, up);
        if (h.LengthSquared() < 0.01) h = Vector3D.Reject(f, up);
        if (h.LengthSquared() < 0.01) h = Vector3D.Reject(f.Dot(up) > 0 ? -u : u, up);
        tF = Vector3D.Normalize(h);
    }

    // rotation error as one vector: direction = axis, length = sin(angle)
    var tR = tF.Cross(tU);
    var e = 0.5 * (f.Cross(tF) + u.Cross(tU) + r.Cross(tR));
    double s = e.Length();
    if (f.Dot(tF) + u.Dot(tU) + r.Dot(tR) < 1)      // more than 90 degrees off
    {
        e = s < 0.02 ? (u.Dot(tU) < 0 ? f : u) : e / s;
        s = 1;
    }

    if (!engaged)
    {
        if (!guard) Detect(w, ws, s >= Deadband);
        guard = rtMod || disturbed > 0;
        if (!guard && !follow && s < Deadband)
        {
            if (!ctrl.IsUnderControl && ++calm > 6) SetFreq(UpdateFrequency.Update100);
            else if (ctrl.IsUnderControl) SetFreq(UpdateFrequency.Update10);
            return;
        }
        if (ticks == 100) { calm = 0; SetFreq(UpdateFrequency.Update10); return; }
    }
    else if (ticks == 100)                          // asleep but guarding
    {
        if (ctrl.IsUnderControl || s > Settled || ws > 0.01) { calm = 0; SetFreq(UpdateFrequency.Update10); }
        return;
    }
    else
    {   // learn how fast this ship can really turn, so heavy ships brake in time
        double wx = w.Dot(r), wy = w.Dot(u), wz = -w.Dot(f);
        double lx = wLast.X, ly = wLast.Y, lz = wLast.Z;
        double ax = cx - lx, ay = cy - ly, az = cz - lz, al = Math.Sqrt(ax * ax + ay * ay + az * az);
        if (fresh && al > 0.1)
        {
            double got = ((wx - lx) * ax + (wy - ly) * ay + (wz - lz) * az) / al * 6;
            alpha += (MathHelper.Clamp(got, 0.01, 5) - alpha) * 0.25;
        }
    }
    wLast = new Vector3D(w.Dot(r), w.Dot(u), -w.Dot(f)); fresh = engaged;

    if (s < Settled && ws < 0.01)
    {
        if (++calm > 6)
        {
            if (!guard && !follow) { Release(); drift = 0; return; }
            if (!ctrl.IsUnderControl && !follow) { Command(0, 0, 0); SetFreq(UpdateFrequency.Update100); return; }
        }
    }
    else calm = 0;

    parked = s < (parked ? Settled : Quiet);        // hysteresis: no gyro chatter around zero
    // off-center thrust drags the ship a little behind the command: measure that lag and cancel it
    if (guard && engaged && s < 0.02)
        trim = Vector3D.ClampToSphere(trim + (new Vector3D(cx, cy, cz) - wLast - trim) * 0.3, 0.05);
    if (parked) e = turn;
    else e = turn + e * Math.Min(Kp, Math.Min(MaxRate / s, Math.Sqrt(alpha / s)));
    Command(e.Dot(r) + trim.X, e.Dot(u) + trim.Y, -e.Dot(f) + trim.Z, parked ? 0.0004 : 0.002 + 0.1 * e.Length());
}

// Gyros are free and nobody steers. A vanilla ship stays still here; if it keeps turning,
// something outside vanilla is pushing it.
void Detect(Vector3D w, double ws, bool turned)
{
    if (ws > 0.004 && ws > wPrev * 0.9) drift++; else drift = 0;
    wPrev = ws;
    if (drift < 5 && !(turned && drift > 0)) return;
    drift = 0;
    disturbed = 20;                                 // about 30 s, then check again
    if (ThrusterMod == "auto" && ThrustTorque(w, ws)) { rtMod = true; Save(); }
}

// Does the ship turn the way its running thrusters would twist it?
bool ThrustTorque(Vector3D w, double ws)
{
    var th = new List<IMyThrust>();                 // runs a handful of times per flight at most
    GridTerminalSystem.GetBlocksOfType(th, x => x.CubeGrid == Me.CubeGrid && x.IsWorking);
    var com = ctrl.CenterOfMass; var t = Vector3D.Zero; double sum = 0;
    for (int i = 0; i < th.Count; i++)
    {
        double n = th[i].CurrentThrust;
        if (n < 1) continue;
        sum += n;
        t += (th[i].WorldMatrix.Translation - com).Cross(th[i].WorldMatrix.Backward * n);
    }
    double tl = t.Length();
    return sum > 0 && tl > sum * 0.05 && t.Dot(w) > 0.7 * tl * ws;
}

// ---------- gyro output ----------
// Every write is synced to all players, so tiny changes (less than eps) are skipped.
void Command(double x, double y, double z, double eps = 0.01)
{
    if (x * x + y * y + z * z < 1e-8) x = y = z = 0;
    bool zero = x == 0 && y == 0 && z == 0;
    if (engaged && (zero ? cx == 0 && cy == 0 && cz == 0
        : Math.Abs(x - cx) < eps && Math.Abs(y - cy) < eps && Math.Abs(z - cz) < eps)) return;
    cx = x; cy = y; cz = z;
    var v = new Vector3(-x, -y, -z);                // the game's gyro properties are sign-flipped
    for (int i = 0; i < groupMat.Count; i++)
    {
        var mat = groupMat[i];
        groupLast[i] = Vector3.TransformNormal(v, mat);
    }
    for (int i = 0; i < gyros.Count; i++)
    {
        var g = gyros[i]; var p = groupLast[gyroGroup[i]];
        if (Math.Abs(g.Pitch - p.X) > 1e-4f) g.Pitch = p.X;
        if (Math.Abs(g.Yaw - p.Y) > 1e-4f) g.Yaw = p.Y;
        if (Math.Abs(g.Roll - p.Z) > 1e-4f) g.Roll = p.Z;
        if (!engaged) g.GyroOverride = true;
    }
    engaged = true;
}

void Release()
{
    if (!engaged) return;
    engaged = parked = false; trim = Vector3D.Zero; cx = cy = cz = 0; calm = 0;
    for (int i = 0; i < gyros.Count; i++) gyros[i].GyroOverride = false;
}

// ---------- setup ----------
void Scan()
{
    Release(); FindLcds();
    var grid = Me.CubeGrid;
    GridTerminalSystem.GetBlocksOfType(ctrls, b => b.CubeGrid == grid && b.CanControlShip);
    GridTerminalSystem.GetBlocksOfType(gyros, b => b.CubeGrid == grid && !b.CustomName.Contains(IgnoreTag));
    GridTerminalSystem.GetBlocksOfType(conns, b => b.CubeGrid == grid);
    GridTerminalSystem.GetBlocksOfType(gears, b => b.CubeGrid == grid);
    gyroGroup.Clear(); groupOri.Clear();
    for (int i = 0; i < gyros.Count; i++)
    {
        gyros[i].GyroOverride = false;
        var o = gyros[i].Orientation; int k = 0;
        while (k < groupOri.Count && !(groupOri[k].Forward == o.Forward && groupOri[k].Up == o.Up)) k++;
        if (k == groupOri.Count) groupOri.Add(o);
        gyroGroup.Add(k);
    }
    ctrl = null;
    if (ctrls.Count > 0)
    {
        ctrl = ctrls[0];
        for (int i = 0; i < ctrls.Count; i++) if (ctrls[i].IsMainCockpit) ctrl = ctrls[i];
    }
    note = ctrls.Count == 0 ? "No cockpit or remote on this grid" : gyros.Count == 0 ? "No gyros on this grid" : "";
    UseController(ctrl);
    Balance();
}

void UseController(IMyShipController c)
{
    ctrl = c; hasTarget = false;
    if (c == null) return;
    Matrix cm, gm;
    c.Orientation.GetMatrix(out cm);
    groupMat.Clear(); groupLast.Clear();
    for (int i = 0; i < groupOri.Count; i++)
    {
        groupOri[i].GetMatrix(out gm);
        groupMat.Add(cm * Matrix.Transpose(gm));
        groupLast.Add(Vector3.Zero);
    }
}

// How far each thrust direction pulls beside the center of mass, and whether the gyros can hold it
void Balance()
{
    report = worst = ""; double top = -1;
    if (ctrl == null) return;
    var th = new List<IMyThrust>();
    GridTerminalSystem.GetBlocksOfType(th, x => x.CubeGrid == Me.CubeGrid);
    double gyro = 0;
    for (int i = 0; i < gyros.Count; i++)
        if (gyros[i].IsWorking)
            gyro += (Me.CubeGrid.GridSizeEnum == MyCubeSize.Large ? 3.36e7 : 4.48e5) * gyros[i].GyroPower;
    var com = ctrl.CenterOfMass; var m = ctrl.WorldMatrix;
    var names = new[] { "Forward ", "Backward", "Left    ", "Right   ", "Up      ", "Down    " };
    var dirs = new[] { m.Forward, m.Backward, m.Left, m.Right, m.Up, m.Down };
    sb.Clear();
    for (int d = 0; d < 6; d++)
    {
        var t = Vector3D.Zero; double sum = 0;
        for (int i = 0; i < th.Count; i++)
        {
            if (th[i].WorldMatrix.Backward.Dot(dirs[d]) < 0.9) continue;
            double n = th[i].MaxEffectiveThrust;
            sum += n;
            t += (th[i].WorldMatrix.Translation - com).Cross(dirs[d] * n);
        }
        if (sum <= 0) continue;
        double pct = gyro > 0 ? t.Length() / gyro * 100 : 999;
        if (pct > top) { top = pct; worst = pct.ToString("0") + "% (" + names[d].Trim() + ")" + (pct > 80 ? " TOO MUCH" : ""); }
        sb.Append(names[d]).Append(' ').Append((t.Length() / sum).ToString("0.0")).Append(" m off, ")
          .Append(pct.ToString("0")).Append("% of gyros").Append(pct > 80 ? "  << TOO MUCH\n" : "\n");
    }
    report = sb.ToString();
}

void Status()
{
    sb.Clear();
    sb.Append("STABILIZER ").Append(!on ? "OFF" : docked ? "paused (docked / autopilot)" : level ? "LEVEL" : "HOLD")
      .Append("\nGyros: ").Append(gyros.Count).Append(engaged ? " (in control)" : " (free)")
      .Append("\nRealistic Thrusters: ").Append(rtMod ? "yes" : "not seen")
      .Append("\nOutside torque: ").Append(disturbed > 0 ? "yes" : "no");
    if (note != "") sb.Append("\n! ").Append(note);
    sb.Append("\n\nFull-thrust balance (matters with\nRealistic Thrusters only):\n").Append(report);
    Echo(sb.ToString());
    if (lcds.Count == 0) return;

    sb.Clear();
    sb.Append("STABILIZER  ").Append(!on ? "OFF" : docked ? "PAUSED" : level ? "LEVEL" : "HOLD");
    if (note != "") sb.Append("\n! ").Append(note);
    if (ctrl != null && on)
    {
        var g = ctrl.GetNaturalGravity(); var m = ctrl.WorldMatrix;
        if (g.LengthSquared() > 0.0025)
        {
            var u = -Vector3D.Normalize(g);
            sb.Append("\nPitch  ").Append(Deg(Math.Asin(MathHelper.Clamp(m.Forward.Dot(u), -1, 1))))
              .Append("\nRoll   ").Append(Deg(Math.Atan2(m.Left.Dot(u), m.Up.Dot(u))));
        }
        else sb.Append("\nNo gravity");
        sb.Append("\nTurning  ").Append(Deg(ctrl.GetShipVelocities().AngularVelocity.Length())).Append("/s");
    }
    sb.Append("\nGyros  ").Append(gyros.Count).Append(engaged ? " holding" : " free")
      .Append("\nThrust mod  ").Append(rtMod ? "YES" : "no")
      .Append("\nOutside push  ").Append(disturbed > 0 ? "YES" : "no")
      .Append(rtMod && worst != "" ? "\nWorst gyro load  " + worst : "");
    ToLcd(sb.ToString());
}

string Deg(double rad)
{
    double d = Math.Round(rad * 57.29578, 1);
    return (d == 0 ? 0 : d).ToString("0.0") + " deg";   // no "-0.0"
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

