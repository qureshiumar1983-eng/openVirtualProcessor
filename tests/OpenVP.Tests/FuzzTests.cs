using OpenVP.Core;
using OpenVP.Core.Eisc;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Random testing: the rules, the actions a seed gives, the shrinker, what keeps it away from real devices, and whole runs.</summary>
public static class FuzzTests
{
    // ------------------------------------------------------------------ a program with faults to find

    /// <summary>Buttons a, b, c and nv, a level, a text. What is wrong with it is chosen by its file's text.</summary>
    private sealed class Buggy(ProgramSlot slot, string bugs) : IProgramRuntime
    {
        private readonly Dictionary<string, object> _v = new() { ["a"] = false, ["b"] = false, ["c"] = false, ["nv"] = false, ["lamp"] = false, ["done"] = false, ["level"] = (ushort)0, ["text"] = "" };
        private bool _armed;
        private long _chain;
        private readonly List<ClockTimer> _timers = new();
        public string Kind => "Test"; public string ProgramName => "Buggy";
        public void Start() { if (bugs.Contains("startup")) slot.Dispatcher.Post(() => throw new InvalidOperationException("at start")); }
        public void Stop() { foreach (var t in _timers) t.Dispose(); }
        public void Dispose() => Stop();
        public IReadOnlyList<SignalInfo> GetSignals() { lock (_v) return _v.Select(p => new SignalInfo(p.Key, p.Value is bool ? SigKind.Digital : p.Value is ushort ? SigKind.Analog : SigKind.Serial, p.Value)).ToList(); }
        public bool TrySetSignal(string name, object value)
        {
            lock (_v) if (!_v.ContainsKey(name)) return false;
            slot.Dispatcher.Post(() => { _chain++; Set(name, value); });
            return true;
        }
        private void Set(string name, object value)
        {
            object old;
            lock (_v) { old = _v[name]; value = SigValue.Coerce(old is bool ? SigKind.Digital : old is ushort ? SigKind.Analog : SigKind.Serial, value); if (SigValue.AreEqual(old, value)) return; _v[name] = value; }
            slot.Trace(name, value is bool ? SigKind.Digital : value is ushort ? SigKind.Analog : SigKind.Serial, value, "test", chain: _chain);
            if (value is not true) return;
            switch (name)
            {
                case "a": _armed = true; break;
                case "b" when _armed: // only after a
                    if (bugs.Contains("lamp")) Set("lamp", true);
                    if (bugs.Contains("throw")) throw new FormatException("b after a");
                    if (bugs.Contains("loop")) for (var i = 0; i < 100; i++) Set("lamp", i % 2 == 0);
                    if (bugs.Contains("stuck")) Thread.Sleep(1500);
                    break;
                case "c": Set("done", false); After(bugs.Contains("slow") ? 9000 : 1000, () => { _chain++; Set("done", true); }); break;
                case "nv": File.WriteAllText(Path.Combine(slot.Directory, "nvram", "count.txt"), "changed"); break;
            }
        }
        private void After(int ms, Action a) { var t = slot.Clock.CreateTimer(() => slot.Dispatcher.Post(a)); _timers.Add(t); t.Change(ms, Timeout.Infinite); }
    }

    private sealed class Loader : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith(".bug", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => new Buggy(slot, File.ReadAllText(path));
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public ProgramSlot Slot => P.Slot(1);
        public string? LockedBy;
        public SlotSafetyOptions Safety => new() { Locked = _ => LockedBy };
        public Rig(string bugs = "", string? smw = null)
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new Loader()); P.AddLoader(new SimplLoader());
            var f = Path.Combine(Dir, smw == null ? "room.bug" : "room.smw");
            File.WriteAllText(f, smw ?? bugs);
            P.LoadProgram(1, f);
            Slot.UpdateSettings(s => s with { McpTesting = true });
        }
        public FuzzRun Run(FuzzOptions o, CancellationToken cancel = default, FuzzRun? into = null)
        {
            var r = into ?? new FuzzRun { Id = "x", Slot = 1, Options = o.Validated() };
            FuzzRunner.Run(Slot, r, Safety, cancel);
            return r;
        }
        public void Dispose() { P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static readonly string[] Buttons = ["a", "b", "c", "nv", "level", "text"];
    private static FuzzOptions Options(params string[] rules) => new() { Seed = 7, Actions = 60, Rules = rules, Controls = Buttons };
    private static string Show(FuzzRun r) => $"{r.Status}: {r.Message} | {string.Join("; ", r.Steps?.Select(s => s.Describe) ?? [])} | {string.Join(" / ", r.Notes)}\n{r.Suite}";

    // ------------------------------------------------------------------ parts

    [Test]
    public static void Rules_are_read_or_say_what_is_wrong()
    {
        Assert.Equal(2000, FuzzRule.Parse("never A=1 && B=1 for 2s").ForMs, "for");
        Assert.Equal("not (A=1 && B=1)", FuzzRule.Parse("never A=1 && B=1 for 2s").Holds, "as a condition");
        var w = FuzzRule.Parse("when [x then y] = \" then \" then Fb=1 within 5s");
        Assert.True(w.WithinMs == 5000 && w.Signals.SequenceEqual(["x then y", "Fb"]), "the right then: " + string.Join("|", w.Signals));
        Assert.True(FuzzRule.Parse("Busy=0 within 1m") is { WithinMs: 60_000, Holds: "Busy=0" } && FuzzRule.Parse("ALWAYS Vol <= 80%").Holds == "Vol <= 80%", "the others");
        foreach (var bad in new[] { "", "A=1", "never", "never (", "always A for 2s", "when A within 2s", "when A then B within soon", "A within 2h", new string('x', 600) })
            Assert.Throws<ArgumentException>(() => FuzzRule.Parse(bad));
        Assert.Throws<ArgumentException>(() => FuzzRule.ParseAll(Enumerable.Repeat("never A", 51)));
    }

    [Test]
    public static void A_seed_always_gives_the_same_actions()
    {
        var s = new TestSurface([new("Power", SigKind.Digital), new("Vol", SigKind.Analog), new("Name", SigKind.Serial)], [new("COM-01", ["PWR=1\\r"])], [new("ab12cd", "com")], ["03"], []);
        var one = new ActionGenerator(s, 42).Take(500).ToList();
        Assert.True(one.SequenceEqual(new ActionGenerator(s, 42).Take(500)), "the same");
        Assert.True(!one.SequenceEqual(new ActionGenerator(s, 43).Take(500)), "another seed, others");
        Assert.True(ActionKind.All.All(k => one.Any(a => a.Kind == k)), "every kind comes");
        Assert.True(one.All(a => a.Value?.Contains('$') != true), "nothing a suite would take for a variable");
        var faults = one.Where(a => a.Kind == ActionKind.Fault && a.Value != "disconnect").Select(a => a.Value == "clear").ToList();
        Assert.True(faults.Select((c, i) => c == (i % 2 == 1)).All(x => x), "each fault is ended before the next");
        var calm = new ActionGenerator(s, 42, ActionProfile.Everyday).Take(200).ToList();
        Assert.True(calm.All(a => a.Kind is "press" or "level" or "wait"), "everyday use breaks nothing");
        Assert.Throws<ArgumentException>(() => new ActionGenerator(new([], [], [], [], []), 1));
    }

    [Test]
    public static void The_shrinker_finds_what_matters_within_its_tries()
    {
        var list = Enumerable.Range(1, 100).ToList();
        var asked = 0;
        var r = Shrinker.Shrink(list, l => { asked++; return l.Contains(13) && l.Any(x => x >= 70); }, 200, x => x > 90 ? [90] : []);
        Assert.True(r.Count == 2 && r[0] == 13 && r[1] is >= 70 and <= 90, "got " + string.Join(",", r));
        asked = 0;
        Assert.Equal(100, Shrinker.Shrink(list, _ => { asked++; return false; }, 5).Count, "nothing shorter fails");
        Assert.Equal(5, asked, "stops after its tries");
        Assert.Equal(0, Shrinker.Shrink(new List<int>(), _ => true, 5).Count, "an empty list");
    }

    [Test]
    public static void The_fence_lets_only_the_slots_simulators_through()
    {
        using var rig = new Rig();
        var red = rig.Slot.Io.Redirects;
        var sim = rig.Slot.Io.Simulators.Add(new SimDef { Name = "Web", Kind = "tcp" }).ListenPort;
        Assert.Equal("10.9.9.9", red.Resolve("10.9.9.9", 23).Host, "down: as ever");
        using (red.Fence.Raise())
        {
            var r = red.Resolve("10.9.9.9", 23, "udp");
            Assert.True(r is { Host: "127.0.0.1", Port: 1, Redirected: true }, "sent nowhere");
            Assert.True(red.Resolve("localhost", sim) is { Host: "localhost", Redirected: false } && red.Resolve("localhost", 9000).Port == 1 && red.Resolve("127.0.0.1", sim, "udp").Port == 1, "a simulator, and nothing else on this computer");
            red.Add(new RedirectEntry { From = "proj.local:4352", To = "10.1.1.1:4352" });
            red.Add(new RedirectEntry { From = "dsp.local", To = $"127.0.0.1:{sim}" });
            red.Add(new RedirectEntry { From = "web.local", To = "127.0.0.1:5000" });
            Assert.Equal(1, red.Resolve("proj.local", 4352).Port, "a redirect to a real device is no way out");
            Assert.True(red.Resolve("dsp.local", 23).Port == sim && red.Resolve("web.local", 80).Port == 1, "one to a simulator is, one to something else here isn't");
            Assert.True(red.Fence.Refuse("localhost", sim) == null && red.Fence.Refuse("::1", sim) != null && red.Fence.Refuse("255.255.255.255", 1) != null && red.Fence.Refuse("127.0.0.1.evil.com", 1) != null, "spellings");
            Assert.True(red.Fence.Blocked.Contains("10.9.9.9:23") && red.Fence.Blocked.Contains("10.1.1.1:4352") && red.Fence.Blocked.Contains("localhost:9000"), "remembered: " + string.Join(",", red.Fence.Blocked));
        }
        Assert.True(!red.Fence.IsUp && red.Resolve("10.9.9.9", 23).Host == "10.9.9.9", "down again");
    }

    [Test]
    public static void Every_way_to_a_real_device_stops_it()
    {
        using var rig = new Rig();
        var slot = rig.Slot;
        SlotSafetyReport Check() => SlotSafety.Check(slot, rig.Safety);
        void No(string word) { var r = Check(); Assert.True(!r.Safe && r.Problems.Any(p => p.Contains(word)), $"expected \"{word}\": {string.Join(" ", r.Problems)}"); }
        Assert.True(Check().Safe, "fine: " + string.Join(" ", Check().Problems));

        slot.UpdateSettings(s => s with { McpTesting = false }); No("isn't marked"); slot.UpdateSettings(s => s with { McpTesting = true });
        rig.LockedBy = "Slot 1 is locked by Sam."; No("locked by Sam"); rig.LockedBy = null;
        slot.UpdateSettings(s => s with { Crash = new CrashPolicy { Mode = "limited", FallBackToKnownGood = true } }); No("known-good"); slot.UpdateSettings(s => s with { Crash = new() });

        var sock = slot.Io.Sockets.Open("TCPClient", "client", "tcp", "", "10.0.0.5:23");
        No("10.0.0.5:23");
        sock.Close("connect failed");
        No("tried to talk to 10.0.0.5:23");
        P_Restart(rig);
        Assert.True(Check().Safe, "an earlier program's sockets don't count");
        slot.Io.Sockets.Open("TCPClient", "client", "tcp", "", "10.0.0.5:23").RedirectedTo = $"127.0.0.1:{slot.Io.Simulators.Add(new SimDef { Name = "Device server", Kind = "tcp" }).ListenPort}";
        Assert.True(Check().Safe, "redirected to a simulator");
        slot.Io.Sockets.Open("TCPClient", "client", "tcp", "", "127.0.0.1:4002"); No("127.0.0.1:4002"); // another slot's program, or OpenVP itself
        P_Restart(rig);
        var peer = slot.Io.Sockets.Open("TCPServer connection", "server", "tcp", "0.0.0.0:50", "10.0.0.8:4000");
        No("connected to the program's own server"); peer.Close();

        slot.Io.Ports.Open("COM-01", "COM port 1", _ => { });
        Assert.True(Check() is { Safe: true } c && c.Notes.Any(n => n.Contains("Nothing answers on COM port 1")), "a port that goes nowhere is only noted");
        File.WriteAllText(Path.Combine(rig.Dir, "comports.json"), """{"COM-01":"10.0.0.9:4001"}"""); No("10.0.0.9:4001");
        File.WriteAllText(Path.Combine(rig.Dir, "comports.json"), """{"COM-01":"127.0.0.1:4001"}"""); No("127.0.0.1:4001"); // a serial server here has real ports
        File.WriteAllText(Path.Combine(rig.Dir, "comports.json"), $$"""{"COM-01":"127.0.0.1:{{slot.Io.Simulators.All.First(s => s.Def.Name == "Device server").ListenPort}}"}"""); Assert.True(Check().Safe, "a simulator");

        var dev = slot.RegisterDevice(3, "Tsw1070", "");
        foreach (var (transport, address, word) in new[] { ("CIP", "10.0.0.7", "connected at IP ID 03"), (RemoteEiscSession.Transport, "10.0.0.6", "another processor"), ("EISC", "127.0.0.2", "would react") })
        {
            var conn = new DeviceConnection(transport, address, 5);
            dev.AttachConnection(conn); No(word); dev.DetachConnection(conn);
        }
        dev.AttachConnection(new DeviceConnection("Web panel", "10.0.0.20"));
        Assert.True(Check() is { Safe: true } w && w.Notes.Any(n => n.Contains("A panel is open")), "a browser panel is a person watching");
        Assert.True(!SlotSafety.Check(slot, new() { OtherWaysOut = _ => ["Relays are wired."] }).Safe, "what the host knows");
        slot.Stop(); No("isn't running");
        Assert.True(!SlotSafety.Check(rig.P.Slot(2)).Safe, "an empty slot");
        Assert.Throws<SlotNotSafeException>(() => IsolatedSlot.Open(slot));
    }

    private static void P_Restart(Rig rig) => rig.P.Restart(1);

    // ------------------------------------------------------------------ whole runs

    [Test]
    public static void A_broken_rule_is_shrunk_to_the_two_presses_that_matter()
    {
        using var rig = new Rig("lamp");
        var r = rig.Run(Options("never lamp=1"));
        Assert.True(r.Status == FuzzStatus.Failed && r.Repeatable == true, Show(r));
        Assert.True(r.Steps!.Count == 2 && r.Steps[0].Target == "a" && r.Steps[1].Target == "b", Show(r));
        Assert.True(r.Violation!.Message.Contains("lamp = 1"), r.Violation.Message);
        Assert.True(r.SuiteFails == true && TestSuiteValidator.Validate(TestSuite.Parse(r.Suite!), rig.Slot).Valid, "the suite shows it: " + Show(r));
        var again = rig.Run(Options("never lamp=1") with { StartAt = r.StartAt });
        Assert.True(again.FailedAt == r.FailedAt && again.Fingerprint == r.Fingerprint && again.Steps!.SequenceEqual(r.Steps), "the seed repeats it: " + Show(again));

        // Once the fault is mended, both the run and its suite pass.
        File.WriteAllText(rig.Slot.ProgramPath!, "");
        rig.P.Restart(1);
        var good = rig.Run(Options("never lamp=1", "always level <= 100%", "when c then done=1 within 5s"));
        Assert.True(good.Status == FuzzStatus.Passed && good.ActionsDone == 60 && good.ProgramMs > 20_000, Show(good));
        var suite = TestSuiteRunner.RunAsync(TestSuite.Parse(r.Suite!), rig.Slot).GetAwaiter().GetResult();
        Assert.True(suite.Passed, TestReports.Text(suite));
    }

    [Test]
    public static void Exceptions_loops_and_a_late_answer_are_found()
    {
        foreach (var (bug, kind, rules, last) in new[] { ("throw", "exception", Array.Empty<string>(), "b"), ("loop", "oscillation", [], "b"), ("slow", "rule", new[] { "when c then done=1 within 5s" }, "c") })
        {
            using var rig = new Rig(bug);
            var r = rig.Run(Options(rules));
            Assert.True(r.Status == FuzzStatus.Failed && r.Violation!.Kind == kind && r.Steps![^1].Target == last && r.Steps.Count <= 2, bug + " " + Show(r));
            if (kind != "oscillation") Assert.True(r.SuiteFails == true, bug + " suite: " + Show(r)); // a loop that is over at once can't be seen afterwards
        }
        using var start = new Rig("startup");
        var s = start.Run(Options());
        Assert.True(s.Status == FuzzStatus.Failed && s.FailedAt == 0 && s.Steps!.Count == 0 && s.SuiteFails == true, "while it starts: " + Show(s));
    }

    [Test]
    public static void A_program_that_hangs_is_backlog()
    {
        using var rig = new Rig("stuck");
        using var checker = new RuleChecker(rig.Slot);
        checker.StartJudging();
        var player = new ActionPlayer(rig.Slot, checker, new FuzzLimits { BacklogSeconds = 1 });
        Assert.True(player.Play(new(ActionKind.Press, "a", HoldMs: 100)) == null, "a is fine");
        var v = player.Play(new(ActionKind.Press, "b", HoldMs: 100));
        Assert.True(v is { Kind: "backlog" } && v.Message.Contains("waiting"), "got " + v);
    }

    [Test]
    public static void The_slot_is_put_back_and_nothing_real_is_reached()
    {
        using var rig = new Rig();
        var nv = Path.Combine(rig.Slot.Directory, "nvram", "count.txt");
        File.WriteAllText(nv, "mine");
        var r = rig.Run(Options() with { Controls = ["nv"], Actions = 5 });
        Assert.True(r.Status == FuzzStatus.Passed, Show(r));
        Assert.Equal("mine", File.ReadAllText(nv), "the files are back");
        Assert.True(rig.Slot is { State: SlotState.Running, Clock.Scale: 1 } && !rig.Slot.Io.Redirects.Fence.IsUp && Math.Abs((rig.Slot.Clock.Now - DateTime.Now).TotalSeconds) < 5, "running on real time, no fence");
        Assert.Equal(0, SlotStateStore.For(rig.P).List(1).Count, "no snapshot left behind");
        var suite = TestSuiteRunner.RunAsync(TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"wait":1}]}]}"""), rig.Slot).GetAwaiter().GetResult();
        Assert.True(suite.Passed, "test suites may run again: " + suite.Error);
        using (IsolatedSlot.Open(rig.Slot, rig.Safety))
        {
            Assert.Throws<SlotNotSafeException>(() => IsolatedSlot.Open(rig.Slot, rig.Safety));
            Assert.True(TestSuiteRunner.RunAsync(TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"wait":1}]}]}"""), rig.Slot).GetAwaiter().GetResult().Error!.Contains("automatic test"), "one at a time");
        }
        Assert.True(rig.Run(Options() with { Controls = ["ghost"] }) is { Status: "error" } g && g.Message.Contains("ghost"), "a name that is nothing");
        Assert.True(rig.Run(Options("never ghost=1")) is { Status: "error" } u && u.Message.Contains("ghost"), "a rule that could never tell");
        Assert.True(rig.Run(Options() with { Exclude = ["nv", "c"], Actions = 300, Kinds = ["press"] }) is { Status: "passed" } && File.ReadAllText(nv) == "mine", "exclude");
    }

    [Test]
    public static void A_lock_a_touch_or_another_program_stops_it()
    {
        foreach (var how in new[] { "lock", "touch", "stop", "load", "device" })
        {
            using var rig = new Rig();
            var panel = false;
            rig.P.DeviceRegistered += _ => panel = true;
            var run = new FuzzRun { Id = "x", Slot = 1, Options = (Options() with { Actions = 10_000 }).Validated() };
            using var cancel = new CancellationTokenSource();
            var t = Task.Run(() => rig.Run(run.Options, cancel.Token, run));
            Assert.Eventually(() => run.ActionsDone > 3, how + " begins", 10_000);
            switch (how)
            {
                case "lock": rig.LockedBy = "Slot 1 is locked by Sam."; break;
                case "touch": rig.Slot.RegisterDevice(3, "Tsw1070", "").ReceiveInput(new JoinKey(SigKind.Digital, 1), true); break;
                case "stop": cancel.Cancel(); break;
                case "load": File.WriteAllText(Path.Combine(rig.Slot.Directory, "nvram", "count.txt"), "new"); rig.P.Restart(1); break;
                case "device": rig.Slot.RegisterDevice(3, "Tsw1070", "").AttachConnection(new DeviceConnection("CIP", "10.0.0.7", 5)); break;
            }
            Assert.True(t.Wait(15_000), how + " ends");
            Assert.True(run.Status == FuzzStatus.Stopped, how + ": " + Show(run));
            // Putting the files back as they were before the run would remove this one. (The last action before the other program came may have written "changed".)
            if (how == "load") Assert.True(File.Exists(Path.Combine(rig.Slot.Directory, "nvram", "count.txt")), "another program's files are left alone");
            Assert.True(rig.Slot.State == SlotState.Running && !rig.Slot.Io.Redirects.Fence.IsUp, how + ": put back");
            _ = panel;
        }
    }

    [Test]
    public static void A_simpl_windows_program_is_driven_from_its_panel_wiring()
    {
        using var rig = new Rig(smw: File.ReadAllText(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"), System.Text.Encoding.Latin1));
        var s = TestSurface.Of(rig.Slot);
        Assert.True(s.Controls.Any(c => c.Name == "toggle_press") && s.Controls.Any(c => c is { Name: "volume_level", Kind: SigKind.Analog }) && s.Controls.All(c => !c.Name.EndsWith("_fb")), "what the panel sends: " + string.Join(", ", s.Controls.Select(c => c.Name)));
        Assert.True(s.Controls.All(c => c.Name != "eisc_d1_from_other_slot"), "not what another program sends");
        Assert.True(TestSurface.Of(rig.Slot, exclude: ["source*"]).Controls.All(c => !c.Name.StartsWith("source")), "exclude by pattern");
        var ok = rig.Run(new FuzzOptions { Seed = 3, Actions = 80, Rules = ["never source1_fb && source2_fb"] });
        Assert.True(ok.Status == FuzzStatus.Passed, Show(ok));
        var bad = rig.Run(new FuzzOptions { Seed = 3, Actions = 150, Rules = ["never source2_fb && toggle_fb"] });
        Assert.True(bad.Status == FuzzStatus.Failed && bad.Steps!.Count == 2 && bad.Steps.Any(x => x.Target == "source2_press") && bad.Steps.Any(x => x.Target == "toggle_press") && bad.SuiteFails == true, Show(bad));
    }

    [Test]
    public static void Rubbish_from_a_device_is_found_and_kept_as_a_suite()
    {
        using var rig = new Rig(smw: ExpectPortRxTests.Program);
        rig.Slot.Io.Simulators.Add(new SimDef { Name = "Projector", Kind = "com", Com = "COM-01", Rules = { new SimRule { Match = "PWR?", Reply = "PWR=1\\r" } } });
        var r = rig.Run(new FuzzOptions { Seed = 5, Actions = 200, Controls = ["tx"], Rules = ["never rx = \"PWR=1\""] }); // the reply without its end
        Assert.True(r.Status == FuzzStatus.Failed && r.Steps!.Count == 1 && r.Steps[0].Kind == ActionKind.BadReply && r.SuiteFails == true, Show(r));
        Assert.True(r.Suite!.Contains("sendPortRx") && !rig.Slot.Io.Simulators.All[0].Faults.Any, "as a step, and no fault is left on the simulator");
    }

    [Test]
    public static void The_new_suite_steps_say_what_they_saw()
    {
        using var rig = new Rig("throw");
        rig.Slot.RegisterDevice(3, "Tsw1070", "");
        TestResult Go(string steps) => TestSuiteRunner.RunAsync(TestSuite.Parse("{\"tests\":[{\"name\":\"t\",\"steps\":[" + steps + "]}]}"), rig.Slot).GetAwaiter().GetResult().Tests[0];
        var ok = Go("""{"set":"level","value":5},{"expectTrue":"level=5 && lamp=0"},{"panelLink":"03"},{"expectSteady":100}""");
        Assert.True(ok.Status == TestStatus.Pass && rig.Slot.FindDevice(3)!.Online, ok.Failure?.Message ?? "");
        Assert.True(Go("""{"panelLink":"03","online":false}""").Status == TestStatus.Pass && !rig.Slot.FindDevice(3)!.Online, "dropped off");
        var no = Go("""{"expectTrue":"level > 9","timeoutMs":0}""");
        Assert.True(no.Status == TestStatus.Fail && no.Failure!.Message.Contains("level = 5"), no.Failure?.Message ?? "");
        Assert.True(!TestSuiteValidator.Validate(TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"expectTrue":"("},{"panelLink":"zz"},{"expectSteady":1}]}]}"""), null).Valid, "checked beforehand");
        Assert.True(Go("""{"panelLink":"44"}""").Status == TestStatus.Fail, "no such panel");
    }
}
