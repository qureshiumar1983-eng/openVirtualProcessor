using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using OpenVP.Core;
using OpenVP.Core.Inspection;
using OpenVP.Lpz;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>Classes that notice when their code is run. Public, so a load context of their own can make them too.</summary>
public sealed class Tattler
{
    public static class Ran { public static int Count; public static object Note() { Count++; return new object(); } }

    public class LazyStart { public int Inside = 7; public static object Made = Ran.Note(); }
    public struct Point { public int X, Y; public override string ToString() { Ran.Note(); return "bad"; } }
    public enum Source { Hdmi = 1, Usb = 2 }
    public class MyList : List<int>, IEnumerable<int>
    {
        IEnumerator<int> IEnumerable<int>.GetEnumerator() { Ran.Note(); return new List<int>().GetEnumerator(); }
    }
    public class Setting { public string Name = ""; public string Value = ""; }
    public class PasswordStore { public string Entry = "hunter7"; }
    public class Base { private int _same = 1; public int Sum => _same; }

    public class Room : Base
    {
        private int _same = 2;
        public int Auto { get; set; } = 5;
        public int Loud { get { Ran.Note(); return 1; } }
        public override string ToString() { Ran.Note(); return "bad"; }
        public override bool Equals(object? o) { Ran.Note(); return true; }
        public override int GetHashCode() { Ran.Note(); return 0; }
        public int Same => _same;
        public LazyStart Lazy = new();
        public Point At = new() { X = 3, Y = 4 };
        public Source Now = Source.Usb;
        public Room? Me, Nothing;
        public string ApiKey = "hunter1", _loginPassword = "hunter2", KeypadName = "lobby";
        public string Json = "{\"user\":\"bob\",\"password\":\"hunter3\",\"port\":23}", Url = "rtsp://admin:hunter4@10.0.0.5/live";
        public Dictionary<string, string> Settings = new() { ["host"] = "10.0.0.5", ["gone"] = "x", ["Token"] = "hunter5" };
        public Setting Pair = new() { Name = "Admin Password", Value = "hunter6" };
        public PasswordStore Store = new();
        public System.Collections.Concurrent.ConcurrentDictionary<int, string> Busy = new();
        public MyList Mine = [10, 20];
        public Queue<int> Waiting = new();
        public HashSet<string> Seen = ["a", "b"];
        public int[] Many = Enumerable.Range(0, 500).ToArray();
        public Action Handler = () => { };
        public unsafe int* Raw = (int*)0x10;
        public (int, string) Two = (1, "x");

        public Room()
        {
            Me = this; Settings.Remove("gone"); Busy[4] = "four";
            for (var i = 0; i < 6; i++) Waiting.Enqueue(i);
            Waiting.Dequeue(); Waiting.Dequeue();
        }
    }

    public static class Plain { public static string? Word; [ThreadStatic] public static int Mine; public const int Never = 1; }
}

/// <summary>Reading a running program's objects without running its code, and finding the line that set a signal (docs/source-view.md).</summary>
public static class SourceViewTests
{
    private sealed class Fake(params ProgramRoot[] roots) : IProgramObjects
    {
        public IReadOnlyList<ProgramRoot> GetRoots() => roots;
        public ShownValue? Describe(object value) => null;
    }

    private static ObjectNode Child(ObjectNode? n, string name) => n!.Children!.First(c => c.Name == name);
    private static string All(ObjectNode? n) => n == null ? "" : $"{n.Name}={n.Value} {n.Note};" + string.Concat((n.Children ?? []).Select(All));

    [Test]
    public static void Reading_never_runs_the_programs_code()
    {
        var room = new Tattler.Room();
        var p = new Fake(new ProgramRoot("Room", "", room), new ProgramRoot("static Plain", "", null, typeof(Tattler.Plain)), new ProgramRoot("static Lazy", "", null, typeof(Tattler.LazyStart)));
        Tattler.Plain.Word = "hi";
        var before = Tattler.Ran.Count;
        var top = ObjectReader.Read(p, "")!;
        Assert.Equal("Room|static Plain|static Lazy", string.Join("|", top.Children!.Select(c => c.Path)), "where to start");
        var r = ObjectReader.Read(p, "Room", depth: 3)!;
        Assert.Equal("5", Child(r, "Auto").Value, "a property's stored value, under the property's name");
        Assert.True(r.Children!.All(c => c.Name is not ("Loud" or "Same")), "no computed properties");
        Assert.Equal("2|1", Child(r, "_same").Value + "|" + Child(r, "_same~2").Value, "the same name in a base class");
        Assert.Equal("7", Child(Child(r, "Lazy"), "Inside").Value, "an object whose class hasn't been set up yet");
        Assert.Equal("4", Child(Child(r, "At"), "Y").Value, "a struct");
        Assert.Equal("Usb", Child(r, "Now").Value, "an enum");
        Assert.Equal("null", Child(r, "Nothing").Kind, "null");
        Assert.True(Child(r, "Me") is { Path: null, Note: { } }, "a loop ends");
        Assert.Equal("10|20", string.Join("|", Child(r, "Mine").Children!.Select(c => c.Value)), "a class made from a list");
        Assert.Equal("2|3|4|5", string.Join("|", Child(r, "Waiting").Children!.Select(c => c.Value)), "a queue, in order");
        Assert.Equal("a|b", string.Join("|", Child(r, "Seen").Children!.Select(c => c.Value)), "a set");
        Assert.Equal("[0] 4=four", Child(r, "Busy").Children!.Select(c => c.Name + "=" + c.Value).Single(), "a concurrent dictionary");
        Assert.True(Child(r, "Handler").Value!.Contains("lambda in "), "a delegate: " + Child(r, "Handler").Value);
        Assert.Equal("(pointer)", Child(r, "Raw").Value, "a pointer isn't followed");
        Assert.Equal("x", Child(Child(r, "Two"), "Item2").Value, "a tuple");
        Assert.Equal("hi", Child(ObjectReader.Read(p, "static Plain"), "Word").Value, "a static field");
        Assert.Equal(1, ObjectReader.Read(p, "static Plain")!.Children!.Count, "no constants and no per-thread fields");
        Assert.Equal("unread", Child(ObjectReader.Read(p, "static Lazy"), "Made").Kind, "reading this one could run code");
        Assert.Equal(before, Tattler.Ran.Count, "nothing of the program ran");
    }

    [Test]
    public static void Secrets_are_hidden_by_name_and_inside_texts()
    {
        var p = new Fake(new ProgramRoot("Room", "", new Tattler.Room()));
        var r = ObjectReader.Read(p, "Room", depth: 4)!;
        var all = All(r);
        Assert.True(!all.Contains("hunter"), "no secret anywhere: " + all);
        Assert.Equal("hidden|hidden", Child(r, "ApiKey").Kind + "|" + Child(r, "_loginPassword").Kind, "by name");
        Assert.True(ObjectReader.Read(p, "Room/ApiKey") is { Kind: "hidden", Value: SecretText.Hidden }, "asked for directly too");
        Assert.Equal("lobby", Child(r, "KeypadName").Value, "a keypad is no key");
        Assert.True(Child(r, "Json").Value!.Contains("bob") && Child(r, "Json").Value!.Contains("\"port\":23"), "the rest of a text stays: " + Child(r, "Json").Value);
        Assert.True(Child(r, "Url").Value!.EndsWith("@10.0.0.5/live"), Child(r, "Url").Value!);
        Assert.Equal("[0] \"host\"=10.0.0.5", Child(r, "Settings").Children!.Select(c => c.Name + "=" + c.Value).First(), "other settings are shown");
        Assert.Equal(2, Child(r, "Settings").Count, "without the removed one");
        foreach (var n in new[] { "Password", "adminPwd", "PIN_CODE", "LOGIN_PASSWORD$", "privateKey", "_key", "authToken", "Auth" }) Assert.True(SecretText.IsName(n), n);
        foreach (var n in new[] { "Volume", "KeyPad", "keyPressed", "Pinboard", "Monkey", "Author", "IPID03.in.d5", "Compass" }) Assert.True(!SecretText.IsName(n), n);
        Assert.True(!SecretText.Show(new string('x', 290) + " password=hunter8 and", 300).Contains("hunt"), "cut in the middle of one");
        Assert.True(!SecretText.Show("<Password>hunter9</Password> Authorization: Basic aHVudGVyOQ==", 300).Contains("9<") && !SecretText.Show("Authorization: Basic aHVudGVyOQ==", 300).Contains("aHV"), "XML and headers");
    }

    [Test]
    public static void Reads_are_bounded_and_paged()
    {
        var p = new Fake(new ProgramRoot("Room", "", new Tattler.Room()), new ProgramRoot("Big", "", Enumerable.Range(0, 200).Select(_ => new int[200]).ToArray()));
        var many = ObjectReader.Read(p, "Room/Many", from: 450, items: 9999)!;
        Assert.True(many is { Count: 500, More: false, From: 450 } && many.Children!.Count == 50 && many.Children[0].Value == "450", "the end of a list");
        Assert.True(ObjectReader.Read(p, "Room/Many", items: 10) is { More: true, Children.Count: 10 }, "a page");
        Assert.True(ObjectReader.Read(p, "Room/Many/[499]") is { Value: "499" }, "one item");
        Assert.True(ObjectReader.Read(p, "Room", items: 3) is { More: true, Children.Count: 3 }, "a page of fields");
        int Nodes(ObjectNode n) => 1 + (n.Children?.Sum(Nodes) ?? 0);
        var big = ObjectReader.Read(p, "Big", depth: 99, items: 200)!;
        Assert.True(Nodes(big) <= ObjectReader.MaxNodes + 1 && All(big).Contains("Only the first"), "at most so many at once: " + Nodes(big));
        foreach (var bad in new[] { "Nope", "Room/Nope", "Room/Many/[500]", "Room/Many/[", "Room/Many/[-1]", "Room/ApiKey/x", "Room/../Room", string.Join('/', Enumerable.Repeat("Room", 99)) })
            Assert.True(ObjectReader.Read(p, bad) == null, bad);
    }

    [Test]
    public static void Looking_keeps_no_unloaded_program_alive()
    {
        var gone = LookAndUnload();
        for (var i = 0; i < 20 && gone.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.True(!gone.IsAlive, "its classes are gone");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LookAndUnload()
    {
        var alc = new AssemblyLoadContext("look", isCollectible: true);
        var a = alc.LoadFromAssemblyPath(typeof(Tattler).Assembly.Location);
        var room = Activator.CreateInstance(a.GetType("OpenVP.Tests.Tattler+Room")!)!;
        var r = ObjectReader.Read(new Fake(new ProgramRoot("Room", "", room)), "Room", depth: 2)!;
        Assert.Equal("7", Child(Child(r, "Lazy"), "Inside").Value, "read through a field load made for it");
        Assert.Equal(0, (int)a.GetType("OpenVP.Tests.Tattler+Ran")!.GetField("Count")!.GetValue(null)!, "and its code didn't run");
        alc.Unload();
        return new WeakReference(alc);
    }

    // ------------------------------------------------------------------ a real SIMPL# program

    private static Processor Sample(out ProgramSlot slot)
    {
        var p = new Processor(Paths.TempData());
        p.AddLoader(new SimplSharpLoader());
        p.LoadProgram(1, Paths.SampleDll);
        slot = p.Slot(1);
        Assert.Equal(SlotState.Running, slot.State, "running: " + slot.LastError);
        return p;
    }

    [Test]
    public static void A_running_simplsharp_program_shows_its_variables_while_its_thread_is_stuck()
    {
        using var p = Sample(out var slot);
        using var stuck = new ManualResetEventSlim();
        slot.Dispatcher.Post(() => stuck.Wait(20_000));
        var rt = (IProgramObjects)slot.Runtime!;
        var cs = ObjectReader.Read(rt, "ControlSystem", depth: 2)!;
        stuck.Set();
        Assert.True(int.TryParse(Child(cs, "_beats").Value, out _), "a number: " + All(cs));
        Assert.True(Child(cs, "_panel").Value!.StartsWith("ID 03, "), "a panel in words: " + Child(cs, "_panel").Value);
        Assert.True(Child(cs, "_heartbeat") is { Value: "timer, repeats every 1000 ms" } t && Child(t, "callback").Value!.Contains("InitializeSystem"), "a timer: " + All(Child(cs, "_heartbeat")));
        slot.Unload();
        Assert.Equal(0, rt.GetRoots().Count, "nothing after it is gone");
    }

    [Test]
    public static void The_line_that_set_a_join_is_found_and_only_while_it_is_asked_for()
    {
        using var p = Sample(out var slot);
        using var t = new SetByTracker(p);
        Assert.True(!slot.TraceWanted && slot.ModuleOutput == null, "nothing listens before");
        t.Watch(1, "ipid03.in.a1");
        t.Watch(1, "IPID03.out.a1");
        var panel = slot.FindDevice(3)!;
        panel.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)77);
        SetByStatus Of(string n) => t.List(1).Single(s => s.Signal.Equals(n, StringComparison.OrdinalIgnoreCase));
        Assert.Eventually(() => Of("IPID03.in.a1").Hits.Count == 1, "it was seen");
        var hit = Of("IPID03.in.a1").Hits[0];
        var want = File.ReadAllLines(Path.Combine(Paths.RepoRoot, "samples", "SampleProgram", "ControlSystem.cs")).ToList().FindIndex(l => l.Contains("device.UShortInput[1].UShortValue = ")) + 1;
        Assert.Equal("code 77 ControlSystem.OnPanelSig ControlSystem.cs", $"{hit.By} {hit.Value} {hit.Spot!.Method} {hit.Spot.File}", "the method and file");
        // The samples are Release builds here, so the line is near, and says so.
        Assert.True(Math.Abs(hit.Spot.Line - want) <= 3 && !hit.Spot.Exact, $"the line: {hit.Spot}, wanted {want}");
        Assert.Equal("device", Of("IPID03.out.a1").Hits.Single().By, "a press comes from outside");
        var c = t.Cost(1);
        Assert.True(c.Looked == 1 && c.TotalMilliseconds > 0 && c.LongestMicroseconds >= c.AverageMicroseconds, "measured: " + c);
        Console.WriteLine("    first look: " + c);

        for (var i = 0; i < 300; i++) panel.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)(100 + i));
        Assert.Eventually(() => Of("IPID03.in.a1").Sets == 301, "every one is counted");
        Assert.True(Of("IPID03.in.a1").Skipped > 0 && Of("IPID03.in.a1").Hits.Count == SetByTracker.MaxHits, "but not every one looked at");
        Console.WriteLine("    many: " + t.Cost(1));

        p.LoadProgram(1, Paths.SampleDll);
        Assert.True(Of("IPID03.in.a1") is { On: true, Sets: 0, Hits.Count: 0 }, "a new program starts at nothing");
        Assert.Equal(2, t.Forget(1, null), "both");
        Assert.True(!slot.TraceWanted && slot.ModuleOutput == null, "off costs nothing");
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static void SetTwice(ProgramSlot slot)
    {
        slot.Trace("Two", SigKind.Analog, (ushort)1, "program");
        slot.Trace("Two", SigKind.Analog, (ushort)2, "program");
    }

    [Test]
    public static void Unoptimized_code_gives_the_exact_line_and_its_caller()
    {
        using var p = new Processor(Paths.TempData());
        using var t = new SetByTracker(p);
        t.Watch(1, "Two");
        SetTwice(p.Slot(1));
        var hits = t.List(1).Single().Hits;
        var lines = File.ReadAllLines(Path.Combine(Paths.RepoRoot, "tests", "OpenVP.Tests", "SourceViewTests.cs")).ToList();
        var first = lines.FindIndex(l => l.Contains("\"Two\", SigKind.Analog, (ushort)1")) + 1;
        Assert.Equal($"2:{first + 1} 1:{first}", string.Join(" ", hits.Select(h => $"{h.Value}:{h.Spot!.Line}")), "each statement, the last first");
        Assert.True(hits.All(h => h.Spot is { Exact: true, Method: "SourceViewTests.SetTwice", File: "SourceViewTests.cs" }), "exact: " + hits[0].Spot);
        Assert.Equal("SourceViewTests.Unoptimized_code_gives_the_exact_line_and_its_caller", hits[0].Callers[0].Method, "who called it");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        public Action? Due;
        public override DateTimeOffset GetUtcNow() => Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) { Due = () => callback(state); return new T(); }
        private sealed class T : ITimer { public bool Change(TimeSpan a, TimeSpan b) => true; public void Dispose() { } public ValueTask DisposeAsync() => default; }
    }

    [Test]
    public static void Looking_ends_by_itself_and_has_limits()
    {
        using var p = new Processor(Paths.TempData());
        var clock = new Clock();
        using var t = new SetByTracker(p, clock);
        bool Refused(string s, int m) { try { t.Watch(1, s, m); return false; } catch (ArgumentException) { return true; } }
        Assert.True(Refused("", 5) && Refused("a", 0) && Refused("a", 241) && Refused(new string('a', 201), 5), "bad ones");
        t.Watch(1, "Admin_Password$", 5);
        p.Slot(1).Trace("Admin_Password$", SigKind.Serial, "hunter2", "program");
        Assert.Equal(SecretText.Hidden, t.List(1).Single().Hits.Single().Value, "a secret signal's value");
        clock.Now += TimeSpan.FromMinutes(6);
        clock.Due!();
        Assert.True(t.List(1).Single() is { On: false, Hits.Count: 1 } && !p.Slot(1).TraceWanted, "off, with what it saw");
        for (var i = 1; i < SetByTracker.MaxSignals; i++) t.Watch(1, "s" + i, 5);
        Assert.True(Refused("one more", 5), "at most so many");
        Assert.Equal(0, t.List(2).Count, "other slots have their own");
    }

    [Test]
    public static void A_simplplus_module_shows_its_variables_and_its_own_source_line()
    {
        using var p = new Processor(Paths.TempData());
        p.AddLoader(new LpzLoader());
        using var t = new SetByTracker(p);
        p.LoadProgram(1, SplusTests.BuildProgram());
        var slot = p.Slot(1);
        t.Watch(1, "#21");
        slot.FindDevice(4)!.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)21);
        Assert.Eventually(() => (ushort)slot.FindDevice(4)!.GetFeedback(new JoinKey(SigKind.Analog, 1)) == 42, "the handler ran");
        var hit = t.List(1).Single().Hits.Single(); // once: the logic hearing of it isn't a second time
        Assert.Equal("module 42 S-1 Sample_Splus.dll 12", $"{hit.By} {hit.Value} {hit.Symbol} {hit.ModuleFile} {hit.Spot!.Line}", "where");
        Assert.True(hit.Spot.Method.EndsWith(".LEVEL_OnChange_1"), hit.Spot.Method);
        var m = ObjectReader.Read((IProgramObjects)slot.Runtime!, "S-1", depth: 2)!;
        Assert.Equal("21|42|\"ready\"|3|0", string.Join("|", new[] { "LEVEL", "DOUBLED", "GREETING$", "STEP", "COUNT" }.Select(n => Child(m, n).Value)), "its variables: " + All(m));
    }
}
