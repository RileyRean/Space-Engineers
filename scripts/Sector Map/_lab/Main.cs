using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sandbox.ModAPI.Ingame;
using VRage;
using VRage.Game.GUI.TextPanel;
using VRageMath;

/// <summary>Counts like the game: one for every block of code, call, loop and lambda. The game stops a script at 50,000.</summary>
public static class Meter { public static int Count; public static void Add() { Count++; } }

class Counter : CSharpSyntaxRewriter
{
    static readonly StatementSyntax add = SyntaxFactory.ParseStatement("Meter.Add();");
    public override SyntaxNode VisitBlock(BlockSyntax node) { node = (BlockSyntax)base.VisitBlock(node); return node.WithStatements(node.Statements.Insert(0, add)); }
    StatementSyntax Wrap(StatementSyntax s) { return s is BlockSyntax ? s : SyntaxFactory.Block(add, s); }
    public override SyntaxNode VisitForStatement(ForStatementSyntax n) { n = (ForStatementSyntax)base.VisitForStatement(n); return n.WithStatement(Wrap(n.Statement)); }
    public override SyntaxNode VisitForEachStatement(ForEachStatementSyntax n) { n = (ForEachStatementSyntax)base.VisitForEachStatement(n); return n.WithStatement(Wrap(n.Statement)); }
    public override SyntaxNode VisitIfStatement(IfStatementSyntax n) { n = (IfStatementSyntax)base.VisitIfStatement(n); return n.WithStatement(Wrap(n.Statement)); }
    public override SyntaxNode VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax n) { return Body(n); }
    public override SyntaxNode VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax n) { return Body(n); }
    static SyntaxNode Body(LambdaExpressionSyntax n)
    {
        var e = n.Body as ExpressionSyntax;
        return e == null ? n : n.WithBody(SyntaxFactory.Block(add, SyntaxFactory.ReturnStatement(e.WithLeadingTrivia(SyntaxFactory.Space))));
    }
}

/// <summary>Stands in for any interface of the game. Everything that is not set answers with nothing.</summary>
public class Fake : DispatchProxy
{
    public readonly Dictionary<string, Func<object[], object>> On = new Dictionary<string, Func<object[], object>>();
    protected override object Invoke(MethodInfo m, object[] args)
    {
        Func<object[], object> f;
        if (On.TryGetValue(m.Name, out f)) return f(args);
        if (m.Name.StartsWith("set_")) { var v = args[0]; On["get_" + m.Name.Substring(4)] = a => v; return null; }
        return m.ReturnType == typeof(void) || !m.ReturnType.IsValueType ? null : Activator.CreateInstance(m.ReturnType);
    }
    public static T Make<T>(out Fake fake) where T : class { object o = Create<T, Fake>(); fake = (Fake)o; return (T)o; }
}

public interface IPanel : IMyTextPanel { }

static class Lab
{
    static int failed;
    static string folder;
    static Vector3D here;
    static readonly List<IMyTerminalBlock> blocks = new List<IMyTerminalBlock>();
    static readonly Queue<MyIGCMessage> letters = new Queue<MyIGCMessage>();
    static readonly Queue<MyIGCMessage> parcels = new Queue<MyIGCMessage>();
    static readonly List<object> surveys = new List<object>();
    static readonly List<string> flights = new List<string>();
    static readonly List<Vector3D> route = new List<Vector3D>();
    static readonly StringBuilder echo = new StringBuilder();
    static readonly List<MySprite> drawn = new List<MySprite>();
    static string custom, storage = "";
    static bool flying;
    static int sent, worst;
    static Type type;

    static void Expect(string what, bool good) { Console.WriteLine((good ? "PASS " : "FAIL ") + what); if (!good) failed++; }

    static Type Build(string path)
    {
        const string head = "using System;using System.Text;using System.Collections;using System.Collections.Generic;using System.Collections.Immutable;using System.Linq;" +
            "using VRageMath;using VRage;using VRage.Collections;using VRage.Game;using VRage.Game.Components;using VRage.Game.GUI.TextPanel;using VRage.Game.ModAPI.Ingame;" +
            "using VRage.Game.ModAPI.Ingame.Utilities;using VRage.Game.ObjectBuilders.Definitions;using Sandbox.ModAPI.Ingame;using Sandbox.ModAPI.Interfaces;using SpaceEngineers.Game.ModAPI.Ingame;\n" +
            "public class Program : MyGridProgram {\n#line 1\n";
        var tree = CSharpSyntaxTree.ParseText(head + File.ReadAllText(path) + "\n}", new CSharpParseOptions(LanguageVersion.CSharp6));
        var root = new Counter().Visit(tree.GetRoot());
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator).Where(p => !p.Contains("CodeAnalysis")).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var made = CSharpCompilation.Create("Script", new[] { CSharpSyntaxTree.Create((CSharpSyntaxNode)root, new CSharpParseOptions(LanguageVersion.CSharp6)) }, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using (var file = new MemoryStream())
        {
            var result = made.Emit(file);
            foreach (var d in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) Console.WriteLine(d);
            if (!result.Success) Environment.Exit(1);
            return Assembly.Load(file.ToArray()).GetType("Program");
        }
    }

    static MySprite[] shown;
    static int drawings, copies = 1;

    static void Screen(Fake f, float w, float h, float tw, float th)
    {
        f.On["get_SurfaceSize"] = a => new Vector2(w, h);
        f.On["get_TextureSize"] = a => new Vector2(tw, th);
        f.On["MeasureStringInPixels"] = a => new Vector2(((StringBuilder)a[0]).Length * 12.6f, 28.8f) * (float)a[2];
        f.On["DrawFrame"] = a => new MySpriteDrawFrame(d => { var all = new List<MySprite>(); d.AddToList(all); shown = all.ToArray(); drawings++; });
    }

    static void Block(Fake f, string name)
    {
        f.On["get_CustomName"] = a => name;
        f.On["IsSameConstructAs"] = a => true;
    }

    static object Get(object program, string field) { return type.GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(program); }

    // A planet with hills for the ground map.
    static Vector3D? core;
    static double size = 60000;
    static int lenses;
    static bool powered = true;
    static double charge;
    static double Hill(Vector3D way)
    {
        way = Vector3D.Normalize(way) * size;
        return 260 * Math.Sin(way.X / 700) * Math.Cos(way.Z / 900) + 120 * Math.Sin(way.X / 260 + way.Z / 310) + 300;
    }
    static double Above(Vector3D at) { var v = at - core.Value; return v.Length() - size - Hill(v); }

    static void Seat(Fake f)
    {
        f.On["TryGetPlanetPosition"] = a => { a[0] = core ?? Vector3D.Zero; return core.HasValue; };
        f.On["TryGetPlanetElevation"] = a =>
        {
            a[1] = !core.HasValue ? double.PositiveInfinity : (MyPlanetElevation)a[0] == MyPlanetElevation.Surface ? Above(here) : (here - core.Value).Length() - size;
            return core.HasValue;
        };
        f.On["get_CenterOfMass"] = a => here;
        f.On["get_WorldMatrix"] = a => MatrixD.CreateWorld(here, Vector3D.Normalize(new Vector3D(1, 0, 1)), Vector3D.UnitY);
    }

    // A camera that looks straight down, sees 45 degrees to each side and pays for the length of its rays.
    static IMyCameraBlock Lens()
    {
        Fake f;
        var c = Fake.Make<IMyCameraBlock>(out f);
        Block(f, "Camera [MAP]");
        f.On["get_IsWorking"] = a => powered;
        f.On["GetPosition"] = a => here;
        f.On["CanScan"] = a =>
        {
            var way = (Vector3D)a[0] - here;
            return way.Length() <= charge && Vector3D.Dot(Vector3D.Normalize(way), Vector3D.Normalize(core.Value - here)) >= Math.Sqrt(0.5);
        };
        f.On["Raycast"] = a =>
        {
            var way = (Vector3D)a[0] - here;
            charge -= way.Length();
            for (int i = 1; i <= 4000; i++)
                if (Above(here + way * (i / 4000.0)) <= 0)
                    return new MyDetectedEntityInfo(9, "Planet", MyDetectedEntityType.Planet, here + way * (i / 4000.0), MatrixD.Identity, Vector3.Zero, default(VRage.Game.MyRelationsBetweenPlayerAndBlock), default(BoundingBoxD), 0);
            return new MyDetectedEntityInfo();
        };
        return c;
    }

    static object Start(float w, float h, float tw, float th, bool remote)
    {
        blocks.Clear(); flights.Clear(); letters.Clear(); parcels.Clear(); surveys.Clear();
        flying = false;
        Fake f;
        var panel = Fake.Make<IPanel>(out f);
        Block(f, "LCD [MAP]");
        Screen(f, w, h, tw, th);
        for (int i = 0; i < copies; i++) blocks.Add(panel);
        if (remote)
        {
            var rc = Fake.Make<IMyRemoteControl>(out f);
            Block(f, "Remote");
            f.On["AddWaypoint"] = a => { flights.Add((string)a[1]); route.Add((Vector3D)a[0]); last = (Vector3D)a[0]; return null; };
            f.On["ClearWaypoints"] = a => { flights.Clear(); route.Clear(); return null; };
            f.On["SetAutoPilotEnabled"] = a => { flying = (bool)a[0]; return null; };
            f.On["get_IsAutoPilotEnabled"] = a => flying;
            f.On["get_SpeedLimit"] = a => 100f;
            Seat(f);
            blocks.Add(rc);
        }
        for (int i = 0; i < lenses; i++) blocks.Add(Lens());
        var program = RuntimeHelpers.GetUninitializedObject(type);
        var p = (Sandbox.ModAPI.IMyGridProgram)program;
        var grid = Fake.Make<VRage.Game.ModAPI.Ingame.IMyCubeGrid>(out f);
        f.On["get_EntityId"] = a => 1L;
        f.On["get_CustomName"] = a => "Mine";
        p.Me = Fake.Make<IMyProgrammableBlock>(out f);
        f.On["get_CubeGrid"] = a => grid;
        f.On["get_CustomData"] = a => custom;
        f.On["set_CustomData"] = a => { custom = (string)a[0]; return null; };
        f.On["GetPosition"] = a => here;
        p.Runtime = Fake.Make<IMyGridProgramRuntimeInfo>(out f);
        runtime = p.Runtime;
        f.On["get_CurrentInstructionCount"] = a => Meter.Count;
        p.GridTerminalSystem = Fake.Make<IMyGridTerminalSystem>(out f);
        f.On["GetBlocksOfType"] = a =>
        {
            var test = (Delegate)a[1];
            var kind = test.GetType().GetGenericArguments()[0];
            var into = (System.Collections.IList)a[0];
            into.Clear();
            foreach (var b in blocks) if (kind.IsInstanceOfType(b) && (bool)test.DynamicInvoke(b)) into.Add(b);
            return null;
        };
        var listener = Fake.Make<IMyBroadcastListener>(out f);
        f.On["get_HasPendingMessage"] = a => letters.Count > 0;
        f.On["AcceptMessage"] = a => letters.Dequeue();
        var other = Fake.Make<IMyBroadcastListener>(out f);
        f.On["get_HasPendingMessage"] = a => parcels.Count > 0;
        f.On["AcceptMessage"] = a => parcels.Dequeue();
        var igc = Fake.Make<IMyIntergridCommunicationSystem>(out f);
        f.On["RegisterBroadcastListener"] = a => ((string)a[0]).EndsWith("Ground") ? other : listener;
        f.On["SendBroadcastMessage"] = a => { if (((string)a[0]).EndsWith("Ground")) surveys.Add(a[1]); else sent++; return null; };
        p.IGC_ContextGetter = () => igc;
        p.Echo = s => echo.AppendLine(s);
        p.Storage = storage;
        Meter.Count = 0;
        type.GetConstructor(Type.EmptyTypes).Invoke(program, null);
        start = Math.Max(start, Meter.Count);
        return program;
    }
    static IMyGridProgramRuntimeInfo runtime;
    static Vector3D last;
    static int start;

    static void Run(object program, string argument = "")
    {
        echo.Clear();
        if (argument == "") charge += 3300;
        Meter.Count = 0;
        type.GetMethod("Main").Invoke(program, new object[] { argument, UpdateType.Update100 });
        worst = Math.Max(worst, Meter.Count);
        // The game runs the script again in the next tick.
        while ((runtime.UpdateFrequency & UpdateFrequency.Once) != 0)
        {
            runtime.UpdateFrequency &= ~UpdateFrequency.Once;
            Meter.Count = 0;
            type.GetMethod("Main").Invoke(program, new object[] { "", UpdateType.Once });
            worst = Math.Max(worst, Meter.Count);
        }
    }

    static bool Shows(string word) { return shown.Any(s => s.Type == SpriteType.TEXT && s.Data.Contains(word)); }

    static void Picture(string name, float w, float h)
    {
        if (folder == null) return;
        Func<float, string> n = v => v.ToString("0.###", CultureInfo.InvariantCulture);
        File.WriteAllLines(Path.Combine(folder, name + ".tsv"), new[] { n(w) + "\t" + n(h) }.Concat(shown.Where(s => s.Data != null).Select(s => string.Join("\t",
            s.Type, s.Data.Replace("\n", "/"), n(s.Position.Value.X), n(s.Position.Value.Y), n(s.Size.HasValue ? s.Size.Value.X : 0), n(s.Size.HasValue ? s.Size.Value.Y : 0),
            s.Color.Value.R, s.Color.Value.G, s.Color.Value.B, s.Color.Value.A, n(s.RotationOrScale), s.Alignment))));
    }

    const string Example = @"station GPS:Trade Station:0:61500:900:#FF75C9F1:
station GPS:Mars Base:-3900000:9000:-700000:
station GPS:Alien Outpost:1900000:0:4200000:
enemy GPS:Pirate Base:-1700000:0:3300000:
ship GPS:Miner:400:61000:100:
GPS:Uranium:2100000.5:0:900000:#FF75C9F1:
GPS:Wreck:-1500000:0:1000000:
GPS:Ice:500:60000:40:
GPS:Cobalt:900:60000:4000:";

    // The dots of the picture that are not black.
    static int Dots(object p) { return ((string)Get(p, "picture")).Count(d => d > '\uE100'); }

    static double Unseen(object p) { return ((double[,])Get(p, "raw")).Cast<double>().Count(double.IsNaN); }

    static void Ground()
    {
        core = new Vector3D(0.5, 0.5, 0.5);
        var up = Vector3D.Normalize(new Vector3D(0.6, 0.35, 0.7));
        Func<double, double, double, Vector3D> at = (e, n, h) =>
        {
            var north = Vector3D.Normalize(-Vector3D.UnitY + up * up.Y);
            var way = Vector3D.Normalize(up * size + Vector3D.Cross(north, up) * e + north * n);
            return core.Value + way * (size + Hill(way) + h);
        };
        Func<Vector3D, string> gps = v => string.Join(":", new[] { v.X, v.Y, v.Z }.Select(c => c.ToString("0.0", CultureInfo.InvariantCulture))) + ":";
        custom = "station GPS:Base:" + gps(at(500, 400, 2)) + "\nGPS:Iron Ore:" + gps(at(-700, -300, 0)) + "\nenemy GPS:Pirate Base:" + gps(at(9000, -5000, 0)) + "\nstation GPS:Mars Base:1031072:131072:1690000:";
        here = at(0, 0, 1200);
        lenses = 0;
        var p = Start(1024, 512, 1024, 512, true);
        Run(p);
        Expect("gravity opens the ground map", Shows("Ground map") && Shows("Earthlike") && Shows("Above sea level"));
        Expect("only places of this planet are listed", ((System.Collections.IList)Get(p, "list")).Count == 3);
        Expect("without cameras the ground below is known", Unseen(p) <= 624 && Unseen(p) >= 620);
        Expect("the script asks for a camera", echo.ToString().Contains("camera that looks down"));

        Expect("the screen asks for a camera", Shows("No camera scans the ground") && Shows("Not scanned"));
        var painted = (double[,])Get(p, "ground");
        Expect("one measurement stays under the ship", !double.IsNaN(painted[12, 12]) && painted.Cast<double>().Count(v => !double.IsNaN(v)) <= 5 && Dots(p) < 200);

        lenses = 1;
        here = at(0, 0, 3);
        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 30; i++) Run(p);
        Expect("near the ground the screen asks to fly higher", Shows("Too low"));
        powered = false;
        for (int i = 0; i < 3; i++) Run(p);
        Expect("a camera without power is named", Shows("does not work"));
        powered = true;
        here = at(0, 0, 1200);
        charge = 0;
        p = Start(1024, 512, 1024, 512, true);
        int runs = 0;
        while (Unseen(p) > 125 && runs < 2000) { Run(p); runs++; }
        Console.WriteLine("     one camera scans 80 % of the map in " + (runs * 100 / 60) + " s");
        Expect("a camera scans the ground", runs < 2000);
        // The map must show the hills where they are.
        var seen = (double[,])Get(p, "raw");
        double step = 80, wrong = 0, mirrored = 0;
        int count = 0;
        for (int y = 0; y < 25; y++) for (int x = 0; x < 25; x++)
        {
            if (double.IsNaN(seen[x, y])) continue;
            double e = (x + 0.5) * step - 1000, n = 1000 - (y + 0.5) * step;
            wrong += Math.Abs(seen[x, y] - Hill(at(e, n, 0) - core.Value));
            mirrored += Math.Abs(seen[x, y] - Hill(at(-e, n, 0) - core.Value));
            count++;
        }
        Expect("the heights are right: " + (wrong / count).ToString("0") + " m off, mirrored " + (mirrored / count).ToString("0"), wrong / count < 25 && mirrored > wrong * 2);
        for (int i = 0; i < 3; i++) Run(p);
        Expect("the picture is 100 x 100 dots", ((string)Get(p, "picture")).Length == 10100 && Dots(p) > 7500);
        Expect("a scanned map has no hint", !Shows("Scanning"));
        Run(p, "down");
        Picture("ground", 1024, 512);
        for (int i = 0; i < 1500; i++) { Run(p); surveys.Clear(); }
        Picture("ground-detail", 1024, 512);
        Console.WriteLine("     after 42 more minutes " + (int)Get(p, "details") * 100 / 2500 + " % of the details");
        Expect("the closest place is selected", ((string)Get(p, "chosen")).Contains("Base"));

        Run(p, "go");
        Func<double> clear = () =>
        {
            double least = double.MaxValue;
            var from = here;
            foreach (var to in route) { for (int i = 1; i <= 200; i++) least = Math.Min(least, Above(from + (to - from) * (i / 200.0))); from = to; }
            return least;
        };
        Expect("a course on known ground stays above it: " + clear().ToString("0") + " m", flying && clear() > 90 && !Shows("Unknown ground"));
        Expect("it ends 100 m above the place: " + Above(route.Last()).ToString("0"), Math.Abs(Above(route.Last()) - 100) < 30);
        here = route.Last(); flying = false;
        Run(p); Run(p); Run(p);
        Expect("the course on the ground ends", Get(p, "goalId") == null && Shows("You have reached"));
        here = at(0, 0, 1200);
        Run(p, "here"); Run(p, "down"); Run(p, "down"); Run(p, "down");
        Run(p, "go");
        Expect("unknown ground is announced", Shows("Unknown ground ahead"));
        Expect("a far course follows the planet: " + clear().ToString("0") + " m", clear() > 90);
        Run(p, "stop");
        Run(p, "in");
        Expect("in shows less of the ground", (int)Get(p, "zoom") == 2 && Shows("500 m"));
        for (int i = 0; i < 9; i++) Run(p, "out");
        Expect("out shows more", (int)Get(p, "zoom") == 6 && Shows("10.0 km") | Shows("10,0 km"));
        type.GetMethod("Save").Invoke(p, null);
        Expect("the zoom is saved", ((string)type.GetProperty("Storage").GetValue(p)).StartsWith("zoom|6"));
        Run(p, "view");
        Expect("view shows space on a planet", Shows("Space map") && Shows("Mars"));
        Run(p, "view");
        Expect("view goes back", Shows("Ground map"));
        var home = core;
        core = null;
        here *= 3;
        Run(p); Run(p); Run(p);
        Expect("leaving the gravity opens the space map", Shows("You are in space"));
        Run(p, "in");
        Expect("no zoom in space", Shows("Only for the ground"));
        core = home;
        here = at(0, 0, 1200);

        // Landing.
        here = at(0, 0, 120);
        charge = 0;
        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 9; i++) Run(p, "in");
        runs = 0;
        while (Unseen(p) > 125 && runs < 2000) { Run(p); runs++; }
        Console.WriteLine("     80 % of the landing map after " + runs * 100 / 60 + " s");
        while ((int)Get(p, "details") < 1750 && runs < 2000) { Run(p); runs++; }
        for (int i = 0; i < 3; i++) Run(p);
        Picture("landing", 512, 512);
        double tilt = Math.Atan(Math.Sqrt(Math.Pow((Hill(at(10, 0, 0) - core.Value) - Hill(at(-10, 0, 0) - core.Value)) / 20, 2) + Math.Pow((Hill(at(0, 10, 0) - core.Value) - Hill(at(0, -10, 0) - core.Value)) / 20, 2))) * 180 / Math.PI;
        Expect("landing: 70 % of the 4 m squares after " + runs * 100 / 60 + " s from 120 m, slope " + ((double)Get(p, "slope")).ToString("0.0") + " of " + tilt.ToString("0.0"), runs < 2000 && Math.Abs((double)Get(p, "slope") - tilt) < 5);

        // A drone scans, and a ship on the ground without cameras sees it.
        here = at(0, 0, 1200);
        lenses = 1;
        charge = 0;
        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 300; i++) Run(p);
        var gifts = surveys.ToList();
        int drone = (int)Get(p, "seen");
        lenses = 0;
        here = at(0, 0, 3);
        p = Start(512, 512, 512, 512, true);
        parcels.Enqueue(new MyIGCMessage("rubbish", "SectorMapGround", 7L));
        foreach (var g in gifts) { parcels.Enqueue(new MyIGCMessage(g, "SectorMapGround", 7L)); Run(p); }
        for (int i = 0; i < 4; i++) Run(p);
        Expect("the ground of a drone reaches a ship: " + (int)Get(p, "seen") + " of " + drone, drone > 200 && (int)Get(p, "seen") >= drone * 0.9);

        // The ground survives a reload, also without any camera, and goes on to others.
        type.GetMethod("Save").Invoke(p, null);
        storage = (string)type.GetProperty("Storage").GetValue(p);
        Func<object, int> known = q => ((Array)Get(q, "layers")).Cast<object>().Skip(3).Sum(l => ((System.Collections.IDictionary)l.GetType().GetField("Heights").GetValue(l)).Count);
        int had = known(p);
        double dark = Unseen(p);
        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 4; i++) Run(p);
        Expect("the ground survives a reload: " + known(p) + " of " + had + " squares in " + storage.Length + " letters", known(p) >= had && Unseen(p) <= dark);
        surveys.Clear();
        for (int i = 0; i < 3; i++) Run(p);
        Expect("saved ground goes on to others", surveys.Count == 3 && ((ImmutableArray<Vector3D>)surveys[0]).All(v => Math.Abs(Above(v)) < 150));
        var middle = type.GetMethod("Middle", BindingFlags.NonPublic | BindingFlags.Instance);
        var number = type.GetMethod("Key", BindingFlags.NonPublic | BindingFlags.Instance);
        bool back = true;
        foreach (var way in new[] { new Vector3D(1, .3, .2), new Vector3D(-1, .3, -.9), new Vector3D(.1, 1, .2), new Vector3D(.1, -1, -.7), new Vector3D(.5, .3, 1), new Vector3D(-.5, .3, -1) })
        {
            var key = number.Invoke(p, new object[] { Vector3D.Normalize(way), 4 });
            back &= key.Equals(number.Invoke(p, new object[] { middle.Invoke(p, new object[] { key, 4 }), 4 }));
        }
        Expect("the middle of a square lies in it", back);
        var note = type.GetMethod("Note", BindingFlags.NonPublic | BindingFlags.Instance);
        for (int i = 0; i < 40000; i++) note.Invoke(p, new object[] { at(i % 200 * 150 - 15000, i / 200 * 150 - 15000, 0), 0.0 });
        Meter.Count = 0;
        type.GetMethod("Save").Invoke(p, null);
        int cost = Meter.Count, first = start;
        storage = (string)type.GetProperty("Storage").GetValue(p);
        start = 0;
        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 3; i++) Run(p);
        Expect("a large map: " + storage.Length + " letters, save " + cost + ", start " + start + ", " + known(p) + " squares", cost < 47000 && start < 45000 && known(p) > 6000);
        start = Math.Max(start, first);
        storage = "";

        // The drone follows a ship that drives away.
        here = at(0, 0, 3);
        p = Start(512, 512, 512, 512, true);
        Run(p, "follow rover");
        Expect("following needs a signal", !flying && Shows("No signal of rover"));
        double drive = 0, closest = double.MaxValue, late = 0;
        for (int i = 0; i < 700; i++)
        {
            if (i < 500) drive += 30;
            letters.Enqueue((MyIGCMessage)Activator.CreateInstance(typeof(MyIGCMessage), MyTuple.Create(77L, "My Rover", at(drive, 0, 2), false), "SectorMap", 7L));
            Run(p);
            if (i == 0) { Run(p, "follow rover"); Expect("the drone climbs first", flying && Vector3D.Dot(Vector3D.Normalize(last - here), up) > 0.99); }
            // 60 m/s for 100 ticks.
            if (flying) { var way = last - here; if (way.Length() <= 100) { here = last; flying = false; } else here += way / way.Length() * 100; }
            if (i > 40) closest = Math.Min(closest, Above(here));
            if (i > 100) late = Math.Max(late, Vector3D.Distance(Vector3D.Normalize(here - core.Value) * size, Vector3D.Normalize(at(drive, 0, 0) - core.Value) * size));
        }
        Expect("it stays above the ship: at most " + late.ToString("0") + " m beside it, " + closest.ToString("0") + " m above the ground", late < 700 && closest > 900);
        Expect("the screen names the ship", Shows("Following My Rover"));
        type.GetMethod("Save").Invoke(p, null);
        Expect("following survives a reload", ((string)type.GetProperty("Storage").GetValue(p)).Contains("follow|My Rover|77|"));
        for (int i = 0; i < 20; i++) Run(p);
        Expect("a lost signal is named", Shows("No signal of My Rover"));
        Run(p, "stop");
        Expect("stop ends the following", !flying && Shows("No longer following"));
        here = at(0, 0, 1200);
        lenses = 1;

        // Every pole and edge of the cube, and a small moon.
        bool fine = true;
        foreach (var way in new[] { Vector3D.UnitY, -Vector3D.UnitY, Vector3D.UnitX, new Vector3D(1, 1, 1), new Vector3D(-1, 0, -1) })
            foreach (var r in new[] { 60000.0, 9500.0 })
            {
                size = r;
                here = core.Value + Vector3D.Normalize(way) * (r + 2500);
                charge = 0;
                p = Start(512, 512, 512, 512, true);
                for (int i = 0; i < 9; i++) Run(p, "out");
                for (int i = 0; i < 40; i++) Run(p);
                fine &= Shows("Ground") && shown.All(s => s.Data == null || !float.IsNaN(s.Position.Value.X) && !float.IsNaN(s.RotationOrScale)) && Unseen(p) < 620;
            }
        Expect("poles, edges and a small moon work", fine);
        size = 60000;
        here = at(0, 0, 1200);
        lenses = 4;
        copies = 12;
        p = Start(1024, 512, 1024, 512, true);
        int before = worst;
        worst = 0;
        drawings = 0;
        charge = 1e9;
        for (int i = 0; i < 6; i++) Run(p);
        Expect("the ground on twelve screens: " + drawings + " pictures, " + worst + " instructions, start " + start, drawings >= 24 && worst < 45000);
        Expect("sprites of the ground: " + shown.Length, shown.Length < 200);
        lenses = 0;
        copies = 1;
        p = Start(512, 512, 512, 512, true);
        Run(p); Run(p); Run(p);
        Picture("ground-start", 512, 512);
        core = null;
        worst = before;
    }

    static int Main(string[] args)
    {
        if (args.Length > 1) Directory.CreateDirectory(folder = args[1]);
        // The game reads and writes numbers in the language of the system.
        CultureInfo.CurrentCulture = new CultureInfo("sk-SK");
        type = Build(args[0]);
        here = new Vector3D(300, 61000, 500);

        custom = "";
        var p = Start(1024, 512, 1024, 512, true);
        Expect("empty Custom Data gets the instructions", custom.Contains("station GPS:"));
        Run(p);
        Expect("the instructions are not an error", !echo.ToString().Contains("Custom Data:"));

        custom = Example;
        p = Start(1024, 512, 1024, 512, true);
        Expect("the space map opens in space", Shows("You are in space") && Shows("Earthlike") && !Shows("Ground"));
        Picture("wide", 1024, 512);
        Run(p);
        Expect("all lines are read in a Slovak system", !echo.ToString().Contains("Custom Data:") && ((System.Collections.IList)Get(p, "written")).Count == 9);
        Expect("the ship tells its place", sent > 0);
        Run(p, "down");
        Expect("down picks the closest place", (string)Get(p, "chosen") == "ship GPS:Miner:400:61000:100:");
        Run(p, "go");
        Expect("no flight to a ship next to us", flights.Count == 0 && Shows("already there"));
        Run(p, "here");
        Run(p, "go");
        Expect("go needs a place", Shows("Select a place first"));
        here = new Vector3D(300, 0, -400000);
        for (int i = 0; i < 30 && (string)Get(p, "chosen") != "planet Moon"; i++) Run(p, "down");
        Run(p, "go");
        Expect("go flies to the place", flying && flights.Count == 1 && Shows("Course set"));
        Run(p); Run(p); Run(p);
        for (int i = 0; i < 9; i++) Run(p);
        Expect("the flight takes the place of the answer", Shows("Flying to"));
        type.GetMethod("Save").Invoke(p, null);
        storage = (string)type.GetProperty("Storage").GetValue(p);
        var again = Start(1024, 512, 1024, 512, true);
        Expect("a course survives a reload", (string)Get(again, "goalId") == (string)Get(p, "goalId") && Get(p, "goalId") != null);
        storage = "";
        here = last;
        flying = false;
        for (int i = 0; i < 3; i++) Run(again);
        Expect("the course ends on arrival", Get(again, "goalId") == null && Shows("You have reached"));

        here = new Vector3D(300, 61000, 500);
        custom = "GPS:One:300:61100:500:\nGPS:One:300:61100:500:\nGPS:Two:300:61200:500:";
        p = Start(1024, 512, 1024, 512, true);
        Run(p, "down"); Run(p, "down");
        Expect("a line written twice does not stop the selection", (string)Get(p, "chosen") == "GPS:Two:300:61200:500:");
        custom = Example;

        p = Start(512, 512, 512, 512, true);
        for (int i = 0; i < 30 && (string)Get(p, "chosen") != "planet Mars"; i++) Run(p, "down");
        Run(p, "go");
        double off = Vector3D.Distance(last, new Vector3D(1031072.5, 131072.5, 1631072.5));
        Expect("a course to Mars stops above it: " + off.ToString("0"), flying && Math.Abs(off - 120000) < 10);
        Picture("square", 512, 512);
        Run(p, "stop");
        Expect("stop ends the flight", !flying && flights.Count == 0);
        here = new Vector3D(-61000, 0, -61000);
        Run(p, "go");
        Expect("a planet in the way stops the course", !flying && Shows("Earthlike is in the way"));
        Run(p, "nonsense");
        Expect("an unknown argument is named", Shows("Unknown: nonsense"));

        here = new Vector3D(300, 61000, 500);
        var program = p;
        Func<object, MyIGCMessage> letter = d => (MyIGCMessage)Activator.CreateInstance(typeof(MyIGCMessage), d, "SectorMap", 7L);
        letters.Enqueue(letter("rubbish"));
        letters.Enqueue(letter(MyTuple.Create(5L, "Friend", new Vector3D(2000000, 0, 4000000), true)));
        Run(p);
        Expect("another map appears, rubbish does not", ((System.Collections.IDictionary)Get(p, "heard")).Count == 1);
        for (int i = 0; i < 185; i++) Run(p);
        Expect("a silent map disappears", ((System.Collections.IDictionary)Get(p, "heard")).Count == 0);

        custom = "system none\nGPS:Broken:abc:1:2:\nquiet";
        sent = 0;
        core = new Vector3D(5000, 0, 5000);
        p = Start(512, 307.2f, 512, 512, true);
        Run(p);
        Expect("gravity gives away a planet of its own", ((System.Collections.IList)Get(p, "planets")).Count == 1);
        Expect("a bad line is named", echo.ToString().Contains("Line 2"));
        Expect("quiet is quiet", sent == 0);
        Picture("cockpit", 512, 512);
        core = null;
        custom = "system none\nGPS:Ore:900000:0:0:";
        p = Start(512, 512, 512, 512, false);
        Run(p, "down");
        Run(p, "go");
        Expect("a world without planets and Remote Control works", Shows("No Remote Control"));
        Ground();

        int usual = worst;
        var many = new StringBuilder();
        var random = new Random(5);
        for (int i = 0; i < 200; i++)
        {
            double far = i % 2 == 0 ? 6e6 : 2e4;
            many.Append(new[] { "", "station ", "ship ", "enemy " }[i % 4]).Append("GPS:Mark ").Append(i).Append(':');
            foreach (var v in new[] { random.NextDouble() - 0.5, 0, random.NextDouble() - 0.2 }) many.Append((v * far).ToString("0", CultureInfo.InvariantCulture)).Append(':');
            many.Append('\n');
        }
        custom = many.ToString();
        p = Start(1024, 512, 1024, 512, true);
        for (int i = 0; i < 60; i++) letters.Enqueue(letter(MyTuple.Create(100L + i, "Signal " + i, new Vector3D(random.NextDouble() * 5e6, 0, random.NextDouble() * 5e6), i % 2 == 0)));
        for (int i = 0; i < 6; i++) Run(p);
        for (int i = 0; i < 9; i++) Run(p, "down");
        Picture("crowd", 1024, 512);
        copies = 12;
        p = Start(1024, 512, 1024, 512, true);
        drawings = 0;
        Run(p, "down");
        Expect("twelve screens are all drawn: " + drawings, drawings == 12);
        Expect("instructions: usual " + usual + ", start " + start + ", crowded " + worst + " of 50000", worst < 45000 && start < 45000);
        Expect("sprites on a crowded screen: " + shown.Length, shown.Length < 700);
        Expect("the script fits into the block: " + File.ReadAllText(args[0]).Length, File.ReadAllText(args[0]).Length < 100000);
        Console.WriteLine(failed == 0 ? "All checks passed" : failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
