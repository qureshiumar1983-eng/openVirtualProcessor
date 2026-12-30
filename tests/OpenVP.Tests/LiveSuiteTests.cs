using System.Text.Json;
using System.Xml.Linq;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>Suites against a real room: teardown that always runs, the "live" block's limits on every path, stopping when a person touches a panel, retries, and what the reports say.</summary>
public static class LiveSuiteTests
{
    private static string SampleSmw => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
    private static string SamplePanel => Path.Combine(Paths.RepoRoot, "samples", "SmartObjectProgram", "SmartObjectPanel.openvp-sg.json");

    /// <summary>The SIMPL Windows sample (or the smart-object SIMPL# sample with its panel project) running in slot 1.</summary>
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly SlotRecordings Recordings;
        public Rig(bool sharp = false)
        {
            P = new Processor(Dir, 1);
            Recordings = new SlotRecordings(P, new RecordingStore(Dir));
            if (sharp)
            {
                P.AddLoader(new SimplSharpLoader());
                P.LoadProgram(1, Paths.SmartObjectDll);
                Assert.Eventually(() => Slot.FindDevice(3) != null, "the panel registered");
                using var f = File.OpenRead(SamplePanel);
                new SmartGraphicsStore(Dir).Install(1, 3, f, Path.GetFileName(SamplePanel));
                return;
            }
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(SampleSmw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
        }
        public ProgramSlot Slot => P.Slot(1);
        public JoinDevice Panel => Slot.FindDevice(3)!;
        public object? Value(string signal) => PanelControls.ValueOf(Slot, signal);
        public Task<SuiteResult> Start(string json, TestRunOptions? o = null, CancellationToken cancel = default) =>
            TestSuiteRunner.RunAsync(TestSuite.Parse(json), Slot, o ?? new TestRunOptions { Recordings = Recordings }, cancel);
        public SuiteResult Run(string json, TestRunOptions? o = null) => Start(json, o).GetAwaiter().GetResult();
        /// <summary>One live test with these steps.</summary>
        public SuiteResult Live(string live, string steps, TestRunOptions? o = null) =>
            Run($$"""{"name":"live","live":{{live}},"tests":[{"name":"t","steps":[{{steps}}]}]}""", o);
        /// <summary>A person presses and releases a button.</summary>
        public void Touch(uint join = 5) { var k = new JoinKey(SigKind.Digital, join); Panel.ReceiveInput(k, true); Panel.ReceiveInput(k, false); }
        public string SaveRecording(params RecordedJoin[] events)
        {
            var r = new Recording { DurationMs = 60, Name = "made up" };
            var t = 0;
            foreach (var e in events) if (e is RecordedInput i) { i.T = t; i.Seq = t++; r.Inputs.Add(i); }
            return SaveRecording(r);
        }
        public string SaveRecording(Recording r) => Recordings.Store.Import(1, RecordingJson.SerializeBytes(r), "test").Id;
        public void Dispose() { Recordings.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static RecordedInput Input(string kind, uint join, object value, string source = "panel", uint ip = 3) => new() { Kind = kind, Join = join, Value = value, Source = source, Ip = ip };

    private static void Refused(SuiteResult r, string because, string what)
    {
        var t = r.Tests.Single();
        Assert.True(t.Status == TestStatus.Error && t.Failure!.Message.Contains("Refused") && t.Failure.Message.Contains(because), $"{what}: {t.Status} {t.Failure?.Message} {r.Error}");
    }

    private static object? Settled(Rig rig, string signal) { SlotStateStore.Settle(rig.Slot, 20); return rig.Value(signal); }

    // ------------------------------------------------------------------ ordinary suites

    [Test]
    public static void Suites_without_teardown_or_live_block_are_unchanged()
    {
        using var rig = new Rig();
        var r = rig.Run("""
            {"name":"plain","setup":[{"restart":true}],"tests":[
              {"name":"ok","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true}]},
              {"name":"bad","steps":[{"expect":"toggle_fb","value":true,"timeoutMs":50}]},
              {"name":"loud","steps":[{"set":"volume_level","value":"100%"},{"expect":"volume_level","value":65535}]}]}
            """);
        Assert.True(r.PassedCount == 2 && r.Failed == 1 && !r.Passed && r.Outcome == "FAILED", TestReports.Text(r));
        var json = JsonSerializer.Serialize(r);
        foreach (var added in new[] { "Aborted", "Flaky", "Teardown", "\"Live\"", "Attempts", "Outcome" }) Assert.True(!json.Contains(added), $"\"{added}\" isn't in an ordinary result: {json}");
        Assert.True(TestReports.Text(r).Contains("FAILED: 2 passed, 1 failed, 0 errors in"), TestReports.Text(r));
        Assert.True(rig.Slot.Touches.Last == null, "a suite's presses aren't a person's, live or not");
    }

    [Test]
    public static void The_sample_suites_still_pass()
    {
        foreach (var (sharp, file, count) in new[] { (false, Path.Combine("SimplWindows", "SampleProgram"), 6), (true, Path.Combine("SmartObjectProgram", "SmartObjectProgram"), 7) })
        {
            using var rig = new Rig(sharp);
            var suite = TestSuite.Load(Path.Combine(Paths.RepoRoot, "samples", file + TestSuite.FileSuffix));
            var r = TestSuiteRunner.RunAsync(suite, rig.Slot, new TestRunOptions { Recordings = rig.Recordings, BaseDirectory = suite.BaseDirectory }).GetAwaiter().GetResult();
            Assert.True(r.Passed && r.PassedCount == count, TestReports.Text(r));
        }
    }

    // ------------------------------------------------------------------ teardown

    [Test]
    public static void Teardown_runs_after_a_pass_a_failure_an_error_and_a_broken_setup()
    {
        using var rig = new Rig();
        var r = rig.Run("""
            {"name":"x","teardown":[{"set":"volume_level","value":7}],"tests":[
              {"name":"pass","steps":[{"set":"both_a","value":true}],"teardown":[{"set":"both_a","value":false},{"expect":"both_a","value":false}]},
              {"name":"fail","steps":[{"set":"both_a","value":true},{"expect":"toggle_fb","value":true,"timeoutMs":20}],"teardown":[{"set":"both_a","value":false},{"expect":"both_a","value":false}]},
              {"name":"error","steps":[{"set":"both_a","value":true},{"set":"volume_level","value":"loud"}],"teardown":[{"set":"both_a","value":false},{"expect":"both_a","value":false}]},
              {"name":"clean","steps":[{"expect":"both_a","value":false,"timeoutMs":0}]},
              {"name":"skipped","skip":true,"steps":[{"wait":1}],"teardown":[{"press":"nothing like it"}]}]}
            """);
        Assert.Equal("PASS,FAIL,ERROR,PASS,SKIPPED", string.Join(",", r.Tests.Select(t => t.Status)), TestReports.Text(r));
        Assert.True(r.TeardownFailures == null, "all teardowns worked: " + TestReports.Text(r));
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)7), "the suite's teardown ran at the end");

        rig.Run("""{"name":"x","setup":[{"press":"nothing like it"}],"tests":[{"name":"t","steps":[{"wait":1}],"teardown":[{"set":"volume_level","value":8}]}]}""");
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)8), "a test whose setup failed is torn down too");
    }

    [Test]
    public static void Teardown_runs_on_its_own_time_after_a_timeout_and_a_cancel_and_a_held_button_is_released()
    {
        using var rig = new Rig();
        const string Suite = """
            {"name":"x","teardown":[{"wait":50},{"set":"volume_level","value":VALUE}],"tests":[
              {"name":"long","steps":[{"press":"both_a","holdMs":60000}],"teardown":[{"wait":50},{"set":"both_b","value":true},{"expect":"both_b","value":true}]},
              {"name":"never","steps":[{"set":"hello_press","value":true}]}]}
            """;
        var r = rig.Run(Suite.Replace("VALUE", "11"), new TestRunOptions { Timeout = TimeSpan.FromMilliseconds(150) });
        Assert.True(r.Tests.All(t => t.Status == TestStatus.Error && t.Failure!.Message.Contains("ran out of time")), TestReports.Text(r));
        Assert.True(r.TeardownFailures == null && Equals(Settled(rig, "volume_level"), (ushort)11) && Equals(rig.Value("both_b"), true), "both teardowns ran after the timeout: " + TestReports.Text(r));
        Assert.True(Equals(rig.Value("both_a"), false), "the button being held was let go");
        Assert.True(Equals(rig.Value("hello_press"), false), "the next test didn't start");

        using var cancel = new CancellationTokenSource(150);
        r = rig.Start(Suite.Replace("VALUE", "12"), null, cancel.Token).GetAwaiter().GetResult();
        Assert.True(r.Tests[0].Failure!.Message.Contains("cancelled") && Equals(Settled(rig, "volume_level"), (ushort)12), "and after a cancel: " + TestReports.Text(r));
    }

    [Test]
    public static void Teardown_failures_are_reported_apart_and_every_step_is_tried()
    {
        using var rig = new Rig();
        var r = rig.Run("""
            {"name":"x","teardownTimeoutSeconds":1,"teardown":[{"press":"no_such_button"},{"set":"volume_level","value":21}],
             "tests":[{"name":"t","steps":[{"wait":1}],"teardown":[{"wait":60000},{"set":"volume_level","value":22}]}]}
            """);
        Assert.True(r.Tests[0].Status == TestStatus.Pass && !r.Passed && r.Outcome == "FAILED", "the test passed, the run didn't: " + TestReports.Text(r));
        var f = r.TeardownFailures!;
        Assert.True(f.Count == 3 && f[0].Test == "t" && f[0].Failure.Message.Contains("ran out of time (1 s)") && f[1].Failure.Index == 2 && f[2].Test == null && f[2].Failure.Message.Contains("no_such_button"), string.Join("\n", f));
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)21), "the step after a failed one still ran");
        Assert.True(TestReports.Text(r).Contains("TEARDOWN FAILED: the room may not be back to normal"), TestReports.Text(r));
        Assert.True(rig.P.RecentLog(1, 100).Any(l => l.Level == "Error" && l.Message.Contains("may not be back to normal")), "and the slot's log says so");
        var suite = XDocument.Parse(TestReports.JUnit(r)).Descendants("testsuite").Single();
        Assert.True((string)suite.Attribute("tests")! == "4" && (string)suite.Attribute("errors")! == "3" && suite.Elements("testcase").Count(c => ((string)c.Attribute("name")!).StartsWith("(teardown") && c.Element("error") != null) == 3, suite.ToString());
    }

    [Test]
    public static void A_step_that_ignores_being_stopped_does_not_keep_the_teardown_waiting()
    {
        using var rig = new Rig();
        var reg = TestStepRegistry.WithBuiltIns();
        using var hang = new ManualResetEventSlim();
        Exception? late = null;
        var done = new ManualResetEventSlim();
        reg.Register(new TestStepKind { Name = "hang", Run = c => { hang.Wait(10_000); try { c.Slot.ForceSignal("both_a", true); } catch (Exception e) { late = e; } done.Set(); return Task.CompletedTask; } });
        var r = rig.Run("""{"name":"x","tests":[{"name":"t","steps":[{"hang":true}],"teardown":[{"set":"volume_level","value":31}]}]}""", new TestRunOptions { Registry = reg, Timeout = TimeSpan.FromMilliseconds(50) });
        Assert.True(r.Tests[0].Status == TestStatus.Error && Equals(Settled(rig, "volume_level"), (ushort)31), TestReports.Text(r));
        hang.Set();
        done.Wait(3000);
        Assert.True(late is OperationCanceledException && Equals(Settled(rig, "both_a"), false), "what it was left behind with never goes out, even after the run: " + late);
        Assert.True(rig.Slot.ForceSignal("both_a", true), "others can still use the room");
    }

    [Test]
    public static void A_teardown_that_needs_an_unchecked_permission_is_not_run()
    {
        using var rig = new Rig();
        const string Suite = """{"name":"x","teardown":[{"restart":true}],"tests":[{"name":"t","steps":[{"set":"both_a","value":true}]}]}""";
        var r = rig.Run(Suite);
        Assert.True(r.Error?.Contains("Operate") == true && r.Tests.Count == 0 && Equals(rig.Value("both_a"), false), "a host that only checked setup and tests can't be bypassed: " + r.Error);
        r = rig.Run(Suite, new TestRunOptions { TeardownPermissionsChecked = true });
        Assert.True(r.Passed && Equals(rig.Value("both_a"), false), "with the check done it runs: " + TestReports.Text(r));
        Assert.Equal(2, TestSuite.Parse(Suite).StepsToRun(null).Count(), "StepsToRun lists the teardown for that check");
    }

    // ------------------------------------------------------------------ limits and neverPress, by every way in

    [Test]
    public static void Limits_hold_for_every_name_of_the_control()
    {
        using var rig = new Rig();
        foreach (var limit in new[] { "volume_level", "volume level", "VOLUME_LEVEL", "IPID03.a1", "ipid3.out.a01", "vol*", "/^volume/" })
        {
            var live = $$"""{"limits":{"{{limit}}":"40%"} }""";
            Refused(rig.Live(live, """{"set":"volume_level","value":"50%"}"""), "over the suite's limit", $"limit {limit}, set by signal");
            Refused(rig.Live(live, """{"set":"Volume Level","value":65535}"""), "over the suite's limit", $"limit {limit}, set by label");
            var id = rig.SaveRecording(Input("a", 1, 40000));
            Refused(rig.Live(live, $$"""{"replay":"{{id}}"}"""), "over the suite's limit", $"limit {limit}, replayed as panel join a1");
        }
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)0), "nothing was sent");
        var ok = rig.Live("""{"limits":{"volume_level":"40%"}}""", """{"set":"volume_level","value":"40%"},{"expect":"volume_level","value":26214}""");
        Assert.True(ok.Passed && ok.Live, "up to the limit is fine: " + TestReports.Text(ok));
        Refused(rig.Live("""{"limits":{"volume_level":"40%","vol*":100}}""", """{"set":"volume_level","value":101}"""), "limit of 100", "the lowest of two limits counts");
    }

    [Test]
    public static void Never_press_holds_for_every_name_of_the_control()
    {
        using var rig = new Rig();
        foreach (var never in new[] { "source1_press", "Source1 Press", "IPID03.d2", "*source1*", "/source1_p/" })
        {
            var live = $$"""{"neverPress":["{{never.Replace("\\", "\\\\")}}"]}""";
            Refused(rig.Live(live, """{"press":"source1_press"}"""), "neverPress", $"{never}: pressed by signal");
            Refused(rig.Live(live, """{"press":"SOURCE1 PRESS"}"""), "neverPress", $"{never}: pressed by label");
            Refused(rig.Live(live, """{"set":"source1_press","value":true}"""), "neverPress", $"{never}: set");
            Refused(rig.Live(live, $$"""{"replay":"{{rig.SaveRecording(Input("d", 2, true), Input("d", 2, false))}}"}"""), "neverPress", $"{never}: replayed as a panel press");
        }
        Assert.True(Equals(Settled(rig, "source1_fb"), false), "nothing was sent");
        Assert.True(rig.Live("""{"neverPress":["source1_press"]}""", """{"press":"source2_press"},{"expect":"source2_fb","value":true}""").Passed, "others can be pressed");
    }

    [Test]
    public static void Limits_hold_for_forces_and_starting_values_in_a_recording()
    {
        using var rig = new Rig();
        const string Live = """{"limits":{"volume_level":1000},"neverPress":["toggle_press"]}""";
        SuiteResult Replay(Recording r) => rig.Live(Live, $$"""{"replay":"{{rig.SaveRecording(r)}}"}""");
        Recording Force(string signal, object? value, bool pulse = false) => new() { DurationMs = 50, Name = "f", Forces = { new RecordedForce { Signal = signal, Value = value, Pulse = pulse } } };

        Refused(Replay(Force("VOLUME_level", 2000)), "over the suite's limit", "a recorded force");
        Refused(Replay(Force("toggle_press", null, pulse: true)), "neverPress", "a recorded pulse");
        Refused(Replay(Force("#16", 2000)), "lists no signal", "a signal by its number can't be checked, so it isn't sent");
        Refused(Replay(new Recording
        {
            DurationMs = 50, Name = "s", Inputs = { Input("a", 1, 10) },
            StartInputs = { new RecordedDevice { Ip = 3, Joins = { new RecordedJoin { Kind = "a", Join = 1, Value = 9000 } } } }
        }), "over the suite's limit", "the value a replay first goes back to");

        var file = Path.Combine(rig.Dir, "loud.json");
        File.WriteAllText(file, RecordingJson.Serialize(Force("volume_level", 2000)));
        Refused(rig.Live(Live, $$"""{"replay":{{JsonSerializer.Serialize(file)}}}"""), "over the suite's limit", "a recording file");
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)0) && Equals(rig.Value("toggle_fb"), false), "nothing was sent");
        Assert.True(Replay(Force("volume_level", 900)).Tests[0].Status != TestStatus.Error && Equals(Settled(rig, "volume_level"), (ushort)900), "a recording within the limits plays");
    }

    [Test]
    public static void Limits_hold_when_a_saved_state_is_restored()
    {
        using var rig = new Rig();
        rig.Slot.ForceSignal("volume_level", (ushort)50000);
        Settled(rig, "volume_level");
        SlotStateStore.For(rig.P).Take(rig.Slot, "loud", save: false);
        const string Live = """{"limits":{"volume_level":1000}}""";
        Assert.True(rig.Live(Live, """{"restoreState":"loud","settleMs":0}""").Passed, "a value that is there already isn't sent, so it isn't refused");
        rig.Slot.ForceSignal("volume_level", (ushort)500);
        Settled(rig, "volume_level");
        Refused(rig.Live(Live, """{"restoreState":"loud","settleMs":0}"""), "over the suite's limit", "restoring a loud level");
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)500), "nothing was sent");
    }

    [Test]
    public static void Limits_hold_in_teardown_and_a_run_that_could_not_be_torn_down_does_not_start()
    {
        using var rig = new Rig();
        var r = rig.Run("""{"name":"x","live":{"limits":{"volume_level":1000}},"tests":[{"name":"t","steps":[{"set":"both_a","value":true}],"teardown":[{"set":"volume_level","value":2000}]}]}""");
        Refused(r, "over the suite's limit", "a test's teardown");
        Assert.True(r.Tests[0].Failure!.Phase == "teardown" && Equals(Settled(rig, "both_a"), false), "the test wasn't started");
        r = rig.Run("""{"name":"x","live":{"neverPress":["both_b"]},"teardown":[{"press":"both_b"}],"tests":[{"name":"t","steps":[{"set":"both_a","value":true}]}]}""");
        Assert.True(r.Error?.Contains("teardown") == true && r.Error.Contains("neverPress") && r.Tests.Count == 0 && Equals(Settled(rig, "both_a"), false), "the suite's teardown: " + r.Error);

        // One that only turns out to be over the limit when it runs: the state it restores is saved by the test itself.
        rig.Slot.ForceSignal("volume_level", (ushort)5000);
        Settled(rig, "volume_level");
        r = rig.Run("""{"name":"x","live":{"limits":{"volume_level":1000}},"tests":[{"name":"t","steps":[{"snapshotState":"before"},{"set":"volume_level","value":10},{"expect":"volume_level","value":10}],"teardown":[{"restoreState":"before","settleMs":0}]}]}""", new TestRunOptions { TeardownPermissionsChecked = true });
        Assert.True(r.TeardownFailures?.Single().Failure.Message.Contains("over the suite's limit") == true && Equals(Settled(rig, "volume_level"), (ushort)10), "refused, and reported: " + TestReports.Text(r));
    }

    [Test]
    public static void The_gate_itself_refuses_what_a_custom_step_sends()
    {
        using var rig = new Rig();
        var reg = TestStepRegistry.WithBuiltIns();
        reg.Register(new TestStepKind { Name = "rogueForce", Run = c => { try { c.Slot.ForceSignal("volume_level", (ushort)60000); } catch (Exception) { /* swallowed */ } return Task.CompletedTask; } });
        reg.Register(new TestStepKind { Name = "roguePanel", Run = c => { c.Slot.FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)60000); return Task.CompletedTask; } });
        reg.Register(new TestStepKind { Name = "roguePress", Run = c => { c.Slot.ForcePulse("toggle_press"); return Task.CompletedTask; } });
        var o = new TestRunOptions { Registry = reg };
        foreach (var k in new[] { "rogueForce", "roguePanel", "roguePress" })
        {
            Refused(rig.Live("""{"limits":{"volume_level":1000},"neverPress":["toggle_press"]}""", $$"""{"{{k}}":true}""", o), "OpenVP doesn't know whether it is safe", k + " isn't a kind OpenVP knows");
            Refused(rig.Live($$"""{"limits":{"volume_level":1000},"neverPress":["toggle_press"],"allow":["{{k}}"]}""", $$"""{"{{k}}":true}""", o), k == "roguePress" ? "neverPress" : "over the suite's limit", k + ", allowed, still meets the limits");
        }
        Assert.True(Equals(Settled(rig, "volume_level"), (ushort)0) && Equals(rig.Value("toggle_fb"), false) && rig.Panel.GetInput(new JoinKey(SigKind.Analog, 1)) is (ushort)0, "nothing got through");
    }

    [Test]
    public static void Limits_hold_on_a_real_panel_project()
    {
        using var rig = new Rig(sharp: true);
        foreach (var limit in new[] { "Volume", "sldVolume", "p1.5", "IPID03.a10" })
        {
            var live = $$"""{"limits":{"{{limit}}":"40%"} }""";
            Refused(rig.Live(live, """{"setPanel":"Volume","value":"50%"}"""), "over the suite's limit", $"limit {limit}: by label");
            Refused(rig.Live(live, """{"setPanel":"vol","value":"50%"}"""), "over the suite's limit", $"limit {limit}: by part of the label");
            Refused(rig.Live(live, $$"""{"replay":"{{rig.SaveRecording(Input("a", 10, 60000))}}"}"""), "over the suite's limit", $"limit {limit}: replayed");
        }
        foreach (var never in new[] { "Projector On", "btnProjector", "*projector*", "IPID03.out.d10" })
        {
            var live = $$"""{"neverPress":["{{never}}"]}""";
            Refused(rig.Live(live, """{"pressPanel":"projector"}"""), "neverPress", $"{never}: by label");
            Refused(rig.Live(live, $$"""{"replay":"{{rig.SaveRecording(Input("d", 10, true))}}"}"""), "neverPress", $"{never}: replayed");
        }
        // Once the join has been used it is a control of the program too, with a name that says nothing about the projector.
        rig.Panel.ReceiveInput(new JoinKey(SigKind.Digital, 10), false);
        rig.Slot.ForceSignal("IPID03.out.d10", true); rig.Slot.ForceSignal("IPID03.out.d10", false);
        foreach (var name in new[] { "IPID03.d10", "ipid03.OUT.d10" })
            Refused(rig.Live("""{"neverPress":["Projector On"]}""", $$"""{"press":"{{name}}"}"""), "neverPress", $"pressed as {name}");
        Refused(rig.Live("""{"neverPress":["Toggle"]}""", $$"""{"replay":"{{rig.SaveRecording(new RecordedInput { Kind = "d", Join = 1, So = 2, Ip = 3, Value = true })}}"}"""), "neverPress", "a smart object's button");
        Assert.True(rig.Live("""{"limits":{"Volume":"40%"},"neverPress":["Projector On"]}""", """{"setPanel":"Volume","value":"30%"},{"expectPanel":"Volume","level":"30%"},{"pressPanel":"Sources"}""").Passed, "the rest of the panel works");
    }

    [Test]
    public static void Names_that_protect_nothing_stop_the_run()
    {
        using var rig = new Rig();
        foreach (var (live, says) in new[]
        {
            ("""{"neverPress":["Evacuate"]}""", "\"Evacuate\""), ("""{"limits":{"Volume":"40%"}}""", "\"Volume\""), ("""{"limits":{"toggle_press":1}}""", "isn't an analog"), ("""{"limits":{"IPID03.d1":1}}""", "isn't an analog")
        })
        {
            var r = rig.Live(live, """{"set":"both_a","value":true}""");
            Assert.True(r.Error?.Contains(says) == true && r.Tests.Count == 0, $"{live}: {r.Error}");
        }
        Assert.True(Equals(Settled(rig, "both_a"), false), "nothing was sent");
        Assert.True(rig.Live("""{"neverPress":["*evacuate*","IPID07.d9"]}""", """{"wait":1}""").Passed, "a pattern or a join may match nothing yet");
    }

    // ------------------------------------------------------------------ steps that aren't safe on a real room

    [Test]
    public static void Unsafe_steps_are_refused_unless_allowed()
    {
        using var rig = new Rig();
        foreach (var (kind, step) in new[]
        {
            ("restart", """{"restart":true}"""), ("injectFault", """{"injectFault":"eisc:10","kind":"down"}"""), ("setClock", """{"setClock":"fast","scale":10}"""),
            ("advanceClock", """{"advanceClock":1000}"""), ("sendPortRx", """{"sendPortRx":"COM-01","text":"x"}"""), ("restoreState", """{"restoreState":"s","mode":"Reload"}""")
        })
        {
            Refused(rig.Live("{}", step), $"\"{kind}\" isn't allowed in a live suite", kind);
            var setup = rig.Run($$"""{"name":"x","live":{},"setup":[{{step}}],"tests":[{"name":"t","steps":[{"wait":1}]}]}""");
            Assert.True(setup.Error?.Contains(kind) == true && setup.Tests.Count == 0, $"{kind} in setup stops the whole run: {setup.Error}");
            var allowed = rig.Live($$"""{"allow":["{{kind}}"]}""", step).Tests.Single();
            Assert.True(allowed.Failure?.Message.Contains("isn't allowed") != true, $"{kind} runs when allowed: {allowed.Failure?.Message}");
        }
        rig.Slot.Clock.Reset();
        Assert.True(rig.Live("{}", """{"snapshotState":"now"},{"restoreState":"now","settleMs":0}""").Passed, "a live restore is fine");
        var panels = rig.Run("""{"name":"x","live":{},"panels":[{"ipId":"03","path":"/nope.vtz"}],"tests":[{"name":"t","steps":[{"wait":1}]}]}""");
        Assert.True(panels.Error?.Contains("may not replace the room's panel projects") == true, "panel projects: " + panels.Error);
    }

    // ------------------------------------------------------------------ people

    [Test]
    public static void Touches_are_told_from_everything_that_is_not_a_person()
    {
        using var rig = new Rig();
        var d1 = new JoinKey(SigKind.Digital, 1);
        rig.Slot.ForceSignal("toggle_press", true);
        rig.Panel.ReceiveInput(d1, true, InputSource.Eisc);
        rig.Panel.ReceiveInput(d1, false, InputSource.Device);
        rig.Slot.FindDevice(0x10)!.ReceiveInput(d1, true);
        Assert.True(rig.Slot.Touches.Last == null, "forces, EISC traffic, device status: not a touch, but got " + rig.Slot.Touches.Last);

        var before = rig.Slot.Touches.IdleFor;
        Thread.Sleep(30);
        Assert.True(rig.Slot.Touches.IdleFor > before, "idle time runs from when OpenVP started watching");
        var conn = new DeviceConnection("test");
        rig.Panel.AttachConnection(conn);
        rig.Panel.ReceiveInput(d1, true);
        var t = rig.Slot.Touches.Last;
        Assert.True(t is { IpId: 3 } && t.Join == d1 && rig.Slot.Touches.IdleFor < TimeSpan.FromSeconds(1), "a press is a touch: " + t);
        rig.Panel.DetachConnection(conn);
        Assert.True(Equals(rig.Panel.GetInput(d1), false) && ReferenceEquals(rig.Slot.Touches.Last, t), "a panel that drops off lets go of the button, which nobody did");
        rig.P.Restart(1);
        Assert.True(ReferenceEquals(rig.Slot.Touches.Last, t), "a restart doesn't forget it");
        rig.Panel.ReceiveInput(d1, true);
        Assert.True(!ReferenceEquals(rig.Slot.Touches.Last, t), "and the new program's panel is watched");
    }

    [Test]
    public static void A_room_in_use_is_not_tested()
    {
        using var rig = new Rig();
        const string Suite = """{"name":"night","live":{"requireIdleMinutes":MIN},"teardown":[{"set":"both_b","value":true}],"tests":[{"name":"a","steps":[{"set":"both_a","value":true}]},{"name":"b","steps":[{"wait":1}]}]}""";
        rig.Touch();
        var r = rig.Run(Suite.Replace("MIN", "30"));
        Assert.True(r.Outcome == "ABORTED" && !r.Passed && r.Failed == 0 && r.Errors == 0 && r.Error == null && r.AbortedCount == 2, TestReports.Text(r));
        Assert.True(r.Aborted!.Contains("isn't idle") && r.Aborted.Contains("IP ID 03 d5"), r.Aborted!);
        Assert.True(Equals(Settled(rig, "both_a"), false) && Equals(rig.Value("both_b"), false), "nothing was sent, not even the teardown");
        Thread.Sleep(70);
        r = rig.Run(Suite.Replace("MIN", "0.001"));
        Assert.True(r.Passed, "idle long enough: " + TestReports.Text(r));
        Assert.True(rig.Run(Suite.Replace("MIN", "0.0001")).Passed, "the run before, and its presses, don't count as use");
    }

    [Test]
    public static void A_touch_stops_a_live_run_at_once_and_the_teardown_still_runs()
    {
        using var rig = new Rig();
        string Suite(string live) => $$"""
            {"name":"night","live":{{live}},"teardown":[{"wait":20},{"set":"volume_level","value":77}],"tests":[
              {"name":"first","steps":[{"press":"source1_press"},{"expect":"source1_fb","value":true}]},
              {"name":"second","steps":[{"press":"both_a","holdMs":HOLD},{"set":"hello_press","value":true}],"teardown":[{"set":"both_b","value":true},{"expect":"both_b","value":true}]},
              {"name":"third","steps":[{"set":"hello_press","value":true}]}]}
            """;
        var run = rig.Start(Suite("{}").Replace("HOLD", "30000"));
        Assert.Eventually(() => Equals(rig.Value("both_a"), true), "the second test holds its button");
        rig.Touch();
        Assert.True(run.Wait(2000), "stopped at once");
        var r = run.Result;
        Assert.Equal("PASS,ABORTED,ABORTED", string.Join(",", r.Tests.Select(t => t.Status)), TestReports.Text(r));
        Assert.True(r.Outcome == "ABORTED" && r.Failed == 0 && r.Errors == 0 && r.Aborted!.Contains("IP ID 03 d5"), TestReports.Text(r));
        Settled(rig, "both_a");
        Assert.True(Equals(rig.Value("both_a"), false) && Equals(rig.Value("hello_press"), false), "the held button was let go and nothing more was pressed");
        Assert.True(r.TeardownFailures == null && Equals(rig.Value("both_b"), true) && Equals(rig.Value("volume_level"), (ushort)77), "both teardowns ran");
        Assert.True(TestReports.Text(r).Contains("ABORTED (couldn't test): 1 passed, 0 failed, 0 errors, 2 aborted"), TestReports.Text(r));

        run = rig.Start(Suite("""{"abortOnTouch":false}""").Replace("HOLD", "300"));
        Thread.Sleep(150);
        rig.Touch();
        Assert.True(run.Result.Passed, "unless told to carry on: " + TestReports.Text(run.Result));
        rig.Touch();
        Assert.True(rig.Slot.Touches.Last != null, "after a run, touches are touches again");
    }

    [Test]
    public static void A_touch_stops_a_replay_which_lets_go_of_its_buttons()
    {
        using var rig = new Rig();
        var rec = new Recording { DurationMs = 60_000, Name = "long", Inputs = { Input("d", 1, true) }, Forces = { new RecordedForce { Signal = "both_a", Value = true } } };
        var late = Input("d", 6, true); late.T = 1200;
        rec.Inputs.Add(late);
        var id = rig.SaveRecording(rec);
        var run = rig.Start($$"""{"name":"x","live":{},"tests":[{"name":"t","steps":[{"replay":"{{id}}","fast":false}],"teardown":[{"wait":1}]}]}""");
        Assert.Eventually(() => Equals(rig.Value("both_a"), true) && Equals(rig.Value("toggle_press"), true), "the replay holds two buttons");
        Assert.True(!run.IsCompleted && rig.Slot.Touches.Last == null, "the replay's own presses aren't touches, though they come from another thread");
        rig.Touch();
        Assert.True(run.Wait(2000) && run.Result.Outcome == "ABORTED", "stopped");
        Settled(rig, "both_a");
        Assert.True(Equals(rig.Value("both_a"), false) && Equals(rig.Value("toggle_press"), false), "both let go");
        Assert.True(rig.Recordings.Status(1).Replay?.State != "running", "the replay is over");
    }

    [Test]
    public static void A_live_run_has_the_slot_to_itself()
    {
        using var rig = new Rig();
        const string Plain = """{"name":"p","tests":[{"name":"t","steps":[{"wait":300}]}]}""", Live = """{"name":"l","live":{},"tests":[{"name":"t","steps":[{"wait":300}]}]}""";
        var first = rig.Start(Live);
        Assert.True(rig.Run(Plain).Error?.Contains("live test suite is running") == true, "another suite has to wait");
        var second = rig.Run(Live);
        Assert.True(second.Outcome == "ABORTED" && second.Aborted!.Contains("Another test suite"), "so does another live one: " + TestReports.Text(second));
        Assert.True(first.Result.Passed, "the first isn't disturbed: " + TestReports.Text(first.Result));
        var plain = rig.Start(Plain);
        Assert.True(rig.Run(Live).Outcome == "ABORTED" && plain.Result.Passed && rig.Run(Live).Passed, "and a live run waits for an ordinary one");
    }

    // ------------------------------------------------------------------ retries and reports

    [Test]
    public static void A_pass_on_retry_is_reported_as_flaky()
    {
        using var rig = new Rig();
        // The toggle makes this fail the first time and pass the second.
        const string Tests = """
            "tests":[
              {"name":"flaky","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":false,"timeoutMs":60}],"teardown":[{"set":"both_a","value":true}]},
              {"name":"broken","steps":[{"expect":"both_pressed","value":true,"timeoutMs":20}]},
              {"name":"error","steps":[{"set":"volume_level","value":"loud"}]}]
            """;
        var r = rig.Run($$"""{"name":"x","live":{}, {{Tests}} }""");
        var t = r.Tests.ToDictionary(x => x.Name);
        Assert.True(t["flaky"] is { Status: "PASS", Flaky: true, Failure: null } && t["flaky"].FailedAttempts!.Single().Kind == "expect", TestReports.Text(r));
        Assert.True(t["broken"] is { Status: "FAIL", Flaky: false } && t["broken"].FailedAttempts!.Count == 1, "tried twice, failed twice");
        Assert.True(t["error"] is { Status: "ERROR", FailedAttempts: null }, "a mistake in the suite isn't tried again");
        Assert.True(r.FlakyCount == 1 && r.PassedCount == 1 && r.Failed == 1, "counts");
        Assert.True(TestReports.Text(r).Contains("FLAKY: attempt 1 failed at test step 2") && TestReports.Text(r, passing: false).Contains("FLAKY") && TestReports.Text(r).Contains("1 passed (1 flaky)"), TestReports.Text(r));
        var x = XDocument.Parse(TestReports.JUnit(r)).Descendants("testcase").ToDictionary(c => (string)c.Attribute("name")!);
        Assert.True(x["flaky"].Element("flakyFailure") != null && x["flaky"].Element("failure") == null, "flaky in JUnit: " + x["flaky"]);
        Assert.True(x["broken"].Element("failure") != null && x["broken"].Element("rerunFailure") != null, "failed twice in JUnit: " + x["broken"]);

        rig.P.Restart(1);
        r = rig.Run($$"""{"name":"x","live":{"retries":0}, {{Tests}} }""");
        Assert.True(r.Tests[0].Status == TestStatus.Fail && r.Tests[0].FailedAttempts == null, "retries 0: once is enough");
        rig.P.Restart(1);
        r = rig.Run($$"""{"name":"x", {{Tests}} }""");
        Assert.Equal(TestStatus.Fail, r.Tests[0].Status, "a suite that isn't live is never retried");
    }

    [Test]
    public static void No_retry_when_the_teardown_failed_and_a_stopped_retry_keeps_the_failure()
    {
        using var rig = new Rig();
        var r = rig.Run("""{"name":"x","live":{},"tests":[{"name":"t","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":false,"timeoutMs":20}],"teardown":[{"press":"gone"}]}]}""");
        Assert.True(r.Tests[0].Status == TestStatus.Fail && r.Tests[0].Notes.Any(n => n.Contains("teardown failed")) && r.TeardownFailures!.Count == 1, TestReports.Text(r));

        var run = rig.Start("""{"name":"x","live":{},"tests":[{"name":"t","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true,"timeoutMs":400}]},{"name":"u","steps":[{"wait":1}]}]}""");
        // toggle_fb is on, so the first try turns it off and fails after 400 ms; the retry turns it on again: touch it during the first press of the retry.
        Assert.Eventually(() => Equals(rig.Value("toggle_fb"), false), "first try");
        Assert.Eventually(() => Equals(rig.Value("toggle_fb"), true), "retry", 2000);
        rig.Touch();
        r = run.Result;
        Assert.True(r.Tests[0].Status == TestStatus.Fail && r.Tests[0].Notes.Any(n => n.Contains("retry couldn't finish")), "the failure stands: " + TestReports.Text(r));
        Assert.True(r.Tests[1].Status == TestStatus.Aborted && r.Outcome == "FAILED", "the rest wasn't tested: " + TestReports.Text(r));
    }

    [Test]
    public static void JUnit_shows_an_aborted_test_as_skipped_with_the_reason()
    {
        using var rig = new Rig();
        rig.Touch();
        var r = rig.Run("""{"name":"n","live":{"requireIdleMinutes":30},"tests":[{"name":"a","steps":[{"wait":1}]},{"name":"b","skip":true,"steps":[{"wait":1}]}]}""");
        var s = XDocument.Parse(TestReports.JUnit(r)).Descendants("testsuite").Single();
        Assert.True((string)s.Attribute("failures")! == "0" && (string)s.Attribute("errors")! == "0" && (string)s.Attribute("skipped")! == "2", s.ToString());
        Assert.True(((string)s.Elements("testcase").First().Element("skipped")!.Attribute("message")!).StartsWith("ABORTED, couldn't test: The room isn't idle"), s.ToString());
        Assert.True(s.Descendants("property").Any(p => (string)p.Attribute("name")! == "aborted"), "and as a property of the suite");
    }

    // ------------------------------------------------------------------ the file

    [Test]
    public static void Live_block_mistakes_are_reported_plainly()
    {
        static string Bad(string suite) => Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse(suite)).Message;
        static string Live(string live) => Bad($$"""{"live":{{live}},"tests":[]}""");
        Assert.True(Live("true").Contains("is an object"), "not an object");
        Assert.True(Live("""{"neverpress":[]}""").Contains("neverPress"), "a case slip lists the real ones");
        Assert.True(Live("""{"limits":{"Volume":"140%"}}""").Contains("0 to 65535 or a percentage"), "over 100%");
        Assert.True(Live("""{"limits":{"Volume":true}}""").Contains("0 to 65535"), "not a number");
        Assert.True(Live("""{"neverPress":"Evacuate"}""").Contains("array"), "a lone name");
        Assert.True(Live("""{"neverPress":["/(/"]}""").Contains("regular expression"), "a bad pattern");
        Assert.True(Live("""{"requireIdleMinutes":-1}""").Contains("requireIdleMinutes") && Live("""{"retries":9}""").Contains("0 to 5") && Live("""{"abortOnTouch":"no"}""").Contains("true or false"), "ranges");
        Assert.True(Bad("""{"teardownTimeoutSeconds":0,"tests":[]}""").Contains("1 to 600") && Bad("""{"teardown":{},"tests":[]}""").Contains("must be an array"), "teardown");
        var d = TestSuite.Parse("""{"live":{},"tests":[]}""").Live!;
        Assert.True(d is { AbortOnTouch: true, Retries: 1, RequireIdleMinutes: 0 } && d.Limits.Count == 0, "defaults");
    }

    [Test]
    public static void Validator_reports_what_a_live_run_would_refuse()
    {
        using var rig = new Rig();
        var suite = TestSuite.Parse("""
            {"name":"x","live":{"limits":{"volume_level":100},"neverPress":["both_a"],"allow":["resart"]},"teardown":[{"set":"volume_level","value":200}],"tests":[
              {"name":"t","steps":[{"restart":true},{"press":"both_a"},{"press":"both_b"}],"teardown":[{"bogus":1}]}]}
            """);
        var offline = TestSuiteValidator.Validate(suite, null).Problems.Select(p => $"{p.Where} {p.Step}: {p.Message}").ToList();
        Assert.True(offline.Any(p => p.Contains("resart")) && offline.Any(p => p.StartsWith("test \"t\" 1:") && p.Contains("isn't allowed in a live suite")) && offline.Any(p => p.StartsWith("teardown of test \"t\" 1:")), string.Join("\n", offline));
        var v = TestSuiteValidator.Validate(suite, rig.Slot).Problems.Select(p => $"{p.Where} {p.Step}: {p.Message}").ToList();
        Assert.True(v.Any(p => p.StartsWith("teardown 1:") && p.Contains("over the suite's limit")) && v.Any(p => p.StartsWith("test \"t\" 2:") && p.Contains("neverPress")) && !v.Any(p => p.StartsWith("test \"t\" 3:")), string.Join("\n", v));
        Assert.True(TestSuiteValidator.Validate(TestSuite.Parse("""{"live":{"neverPress":["Evacuate"]},"tests":[{"name":"t","steps":[{"wait":1}]}]}"""), rig.Slot).Problems.Single().Message.Contains("protect nothing"), "a name that matches nothing");
    }
}
