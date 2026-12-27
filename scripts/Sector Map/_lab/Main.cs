using System;
using System.Collections.Generic;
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
    static readonly List<string> flights = new List<string>();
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

    static object Start(float w, float h, float tw, float th, bool remote, Vector3D? gravity = null)
    {
        blocks.Clear(); flights.Clear(); letters.Clear();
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
            f.On["AddWaypoint"] = a => { flights.Add((string)a[1]); last = (Vector3D)a[0]; return null; };
            f.On["ClearWaypoints"] = a => { flights.Clear(); return null; };
            f.On["SetAutoPilotEnabled"] = a => { flying = (bool)a[0]; return null; };
            f.On["get_IsAutoPilotEnabled"] = a => flying;
            f.On["get_SpeedLimit"] = a => 100f;
            f.On["TryGetPlanetPosition"] = a => { a[0] = gravity ?? Vector3D.Zero; return gravity.HasValue; };
            f.On["TryGetPlanetElevation"] = a => { a[1] = 500.0; return true; };
            blocks.Add(rc);
        }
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
        var igc = Fake.Make<IMyIntergridCommunicationSystem>(out f);
        f.On["RegisterBroadcastListener"] = a => listener;
        f.On["SendBroadcastMessage"] = a => { sent++; return null; };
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
            s.Type, s.Data, n(s.Position.Value.X), n(s.Position.Value.Y), n(s.Size.HasValue ? s.Size.Value.X : 0), n(s.Size.HasValue ? s.Size.Value.Y : 0),
            s.Color.Value.R, s.Color.Value.G, s.Color.Value.B, s.Color.Value.A, n(s.RotationOrScale), s.Alignment))));
    }

    const string Example = @"station GPS:Orsa Harbor:0:61500:900:#FF75C9F1:
station GPS:Virga Station:-3900000:9000:-700000:
station GPS:Halmar Dock:1900000:0:4200000:
enemy GPS:Pirate Relay:-1700000:0:3300000:
ship GPS:Miner 2:400:61000:100:
GPS:Ore:2100000.5:0:900000:#FF75C9F1:
GPS:Wreck:-1500000:0:1000000:
GPS:Ice:500:60000:40:
GPS:Cobalt:900:60000:4000:";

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
        Expect("the map opens with the territory of the ship", (int)Get(p, "sector") == (int)Get(p, "mySector") && Shows("Territory"));
        Picture("wide", 1024, 512);
        Run(p);
        Expect("all lines are read in a Slovak system", !echo.ToString().Contains("Custom Data:") && ((System.Collections.IList)Get(p, "written")).Count == 9);
        Expect("the ship tells its place", sent > 0);
        Run(p, "down");
        Expect("down picks the closest place", (string)Get(p, "chosen") == "ship GPS:Miner 2:400:61000:100:");
        Run(p, "go");
        Expect("no flight to a ship next to us", flights.Count == 0 && Shows("already there"));
        Run(p, "here");
        here = new Vector3D(300, 0, -400000);
        Run(p, "go");
        Expect("go flies to the territory", flying && flights.Count == 1 && Shows("Course set"));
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
        for (int i = 0; i < 9 && (int)Get(p, "sector") != 6; i++) Run(p, "next");
        for (int i = 0; i < 5; i++) { Run(p, "down"); if (((string)Get(p, "chosen") ?? "") == "planet Mars") break; }
        Run(p, "go");
        double off = Vector3D.Distance(last, new Vector3D(1031072.5, 131072.5, 1631072.5));
        Expect("a course to Mars stops above it: " + off.ToString("0"), flying && Math.Abs(off - 120000) < 10);
        Picture("square", 512, 512);
        Run(p, "stop");
        Expect("stop ends the flight", !flying && flights.Count == 0);
        here = new Vector3D(0, 0, -61000);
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
        p = Start(512, 307.2f, 512, 512, true, new Vector3D(5000, 0, 5000));
        Run(p);
        Expect("gravity gives away a planet of its own", ((System.Collections.IList)Get(p, "planets")).Count == 1);
        Expect("a bad line is named", echo.ToString().Contains("Line 2"));
        Expect("quiet is quiet", sent == 0);
        Picture("cockpit", 512, 512);
        custom = "system none";
        p = Start(512, 512, 512, 512, false);
        Run(p, "go");
        Expect("a world without planets and Remote Control works", Shows("No Remote Control"));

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
        for (int i = 0; i < 9; i++) Run(p, "next");
        Picture("crowd", 1024, 512);
        copies = 12;
        p = Start(1024, 512, 1024, 512, true);
        drawings = 0;
        Run(p, "next");
        Expect("twelve screens are all drawn: " + drawings, drawings == 12);
        Expect("instructions: usual " + usual + ", start " + start + ", crowded " + worst + " of 50000", worst < 45000 && start < 45000);
        Expect("sprites on a crowded screen: " + shown.Length, shown.Length < 700);
        Expect("the script fits into the block: " + File.ReadAllText(args[0]).Length, File.ReadAllText(args[0]).Length < 100000);
        Console.WriteLine(failed == 0 ? "All checks passed" : failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
