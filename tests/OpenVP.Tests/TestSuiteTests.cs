using System.Xml.Linq;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Saved test suites (OpenVP.Core.Testing): the format, the validator, the runner against a real program, reports, and the headless CLI.</summary>
public static class TestSuiteTests
{
    private static string SampleSuite => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.openvp-test.json");
    private static string SampleSmw => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");

    /// <summary>A processor with the SIMPL Windows sample running in slot 1, and recordings, in a temp folder.</summary>
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly SlotRecordings Recordings;
        public Rig()
        {
            P = new Processor(Dir, 1);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            Recordings = new SlotRecordings(P, new RecordingStore(Dir));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(SampleSmw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
        }
        public ProgramSlot Slot => P.Slot(1);
        public SuiteResult Run(string json, TestRunOptions? o = null) =>
            TestSuiteRunner.RunAsync(TestSuite.Parse(json), Slot, o ?? new TestRunOptions { Recordings = Recordings }).GetAwaiter().GetResult();
        public void Dispose() { Recordings.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void Suite_format_reports_mistakes_plainly()
    {
        Assert.True(Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("{ not json")).Message.Contains("isn't valid JSON"), "bad JSON");
        Assert.True(Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"name":"x"}""")).Message.Contains("\"tests\""), "no tests");
        Assert.True(Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"name":"x","tests":[],"bogus":1}""")).Message.Contains("bogus"), "unknown suite key");
        Assert.True(Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"tests":[{"name":"a","steps":[]},{"name":"a","steps":[]}]}""")).Message.Contains("Two tests"), "duplicate names");

        // Comments and trailing commas are fine; the suite file name is the default name.
        var s = TestSuite.Parse("""
            // a comment
            { "tests": [ { "name": "t", "steps": [ { "wait": 1 }, ], }, ], }
            """, source: "Room.openvp-test.json");
        Assert.Equal("Room", s.Name, "name from the file");

        var bad = TestSuite.Parse("""{"name":"x","tests":[{"name":"t","steps":[{"Press":"a"},{"press":"a","holdMS":5},{"wait":"soon"},{"expect":"a"},{"press":"a","wait":5}]}]}""");
        var v = TestSuiteValidator.Validate(bad, null);
        var msgs = v.Problems.Select(p => $"{p.Step}: {p.Message}").ToList();
        Assert.True(!v.Valid && msgs.Any(m => m.StartsWith("1:") && m.Contains("Did you mean \"press\"")), "a case slip names the right kind: " + string.Join(" | ", msgs));
        Assert.True(msgs.Any(m => m.StartsWith("2:") && m.Contains("holdMS") && m.Contains("holdMs")), "a mistyped option lists the real ones");
        Assert.True(msgs.Any(m => m.StartsWith("3:") && m.Contains("whole number")), "a wait that isn't a number");
        Assert.True(msgs.Any(m => m.StartsWith("4:") && m.Contains("needs a \"value\"")), "expect without value");
        Assert.True(msgs.Any(m => m.StartsWith("5:") && m.Contains("2 step kinds")), "two kinds in one step");

        Assert.True(TestSuiteValidator.Validate(TestSuite.Load(SampleSuite), null).Valid, "the sample suite is valid");
    }

    [Test]
    public static void Validator_checks_names_against_the_loaded_program()
    {
        using var rig = new Rig();
        var v = TestSuiteValidator.Validate(TestSuite.Parse("""
            {"name":"x","tests":[{"name":"t","steps":[
              {"press":"toggle_press"},{"press":"no_such_thing"},{"expect":"toggle_fb","value":"maybe"},{"set":"volume_level","value":70000},{"replay":"nope"}]}]}
            """), rig.Slot, new TestRunOptions { Recordings = rig.Recordings });
        var msgs = v.Problems.Select(p => $"{p.Step}: {p.Message}").ToList();
        Assert.True(v.CheckedNames, "names were checked");
        Assert.True(!msgs.Any(m => m.StartsWith("1:")), "a real control is fine: " + string.Join(" | ", msgs));
        Assert.True(msgs.Any(m => m.StartsWith("2:") && m.Contains("no control or signal")), "an unknown control");
        Assert.True(msgs.Any(m => m.StartsWith("3:") && m.Contains("digital value")), "a digital that isn't true/false");
        Assert.True(msgs.Any(m => m.StartsWith("4:") && m.Contains("0 to 65535")), "an analog out of range");
        Assert.True(msgs.Any(m => m.StartsWith("5:") && m.Contains("no recording")), "an unknown recording");
        Assert.True(TestSuiteValidator.Validate(TestSuite.Load(SampleSuite), rig.Slot).Valid, "the sample suite's names all exist");
    }

    [Test]
    public static void Runner_passes_the_sample_suite_and_reports_failures_with_expected_and_actual()
    {
        using var rig = new Rig();
        var ok = TestSuiteRunner.RunAsync(TestSuite.Load(SampleSuite), rig.Slot, new TestRunOptions { Recordings = rig.Recordings }).GetAwaiter().GetResult();
        Assert.True(ok.Passed && ok.PassedCount == 6, "the sample suite passes:\n" + TestReports.Text(ok));

        var r = rig.Run("""
            {"name":"mixed","setup":[{"restart":true}],"tests":[
              {"name":"fails","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":false,"timeoutMs":200},{"press":"toggle_press"}]},
              {"name":"unknown control","steps":[{"press":"no_such_button"}]},
              {"name":"bad value","steps":[{"set":"volume_level","value":"loud"}]},
              {"name":"passes","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true}]},
              {"name":"skipped","skip":true,"steps":[{"wait":1}]}]}
            """);
        var byName = r.Tests.ToDictionary(t => t.Name);
        var f = byName["fails"];
        Assert.Equal(TestStatus.Fail, f.Status, "a wrong value is FAIL");
        Assert.True(f.Failure!.Index == 2 && f.Failure.Phase == "test" && f.Failure.Kind == "expect", "the failing step is named: " + f.Failure);
        Assert.True(Equals(f.Failure.Expected, false) && Equals(f.Failure.Actual, true), "expected false, actual true");
        Assert.Equal(2, f.StepsRun, "stops at the first failure (restart + press ran)");
        Assert.True(byName["unknown control"].Status == TestStatus.Fail && byName["unknown control"].Failure!.Message.Contains("no control or signal"), "unknown control fails");
        Assert.Equal(TestStatus.Error, byName["bad value"].Status, "a step that can't run is ERROR");
        Assert.Equal(TestStatus.Pass, byName["passes"].Status, "setup restarts, so the earlier presses don't leak: " + byName["passes"].Failure);
        Assert.Equal(TestStatus.Skipped, byName["skipped"].Status, "skip");
        Assert.True(!r.Passed && r.Failed == 2 && r.Errors == 1 && r.PassedCount == 1 && r.Skipped == 1, "counts: " + TestReports.Text(r));

        var only = rig.Run("""{"name":"x","tests":[{"name":"alpha","steps":[{"wait":1}]},{"name":"beta","steps":[{"wait":1}]}]}""", new TestRunOptions { Filter = "BET" });
        Assert.True(only.Tests.Count == 1 && only.Tests[0].Name == "beta", "filter by name");
        Assert.True(rig.Run("""{"name":"x","tests":[{"name":"a","steps":[{"wait":1}]}]}""", new TestRunOptions { Filter = "zzz" }).Error != null, "a filter matching nothing is an error");

        var text = TestReports.Text(r);
        Assert.True(text.Contains("FAIL    fails") && text.Contains("expected: false   actual: true") && text.Contains("FAILED: 1 passed, 2 failed, 1 errors"), "readable summary:\n" + text);
        var xml = XDocument.Parse(TestReports.JUnit(r));
        var suiteEl = xml.Root!.Element("testsuite")!;
        Assert.Equal("2", suiteEl.Attribute("failures")!.Value, "junit failures");
        Assert.Equal("1", suiteEl.Attribute("errors")!.Value, "junit errors");
        Assert.True(suiteEl.Elements("testcase").Single(e => e.Attribute("name")!.Value == "fails").Element("failure")!.Attribute("message")!.Value.Contains("toggle_fb"), "junit failure message");
        Assert.True(suiteEl.Elements("testcase").Single(e => e.Attribute("name")!.Value == "skipped").Element("skipped") != null, "junit skipped");
    }

    [Test]
    public static void Log_and_exception_steps_and_custom_step_kinds()
    {
        using var rig = new Rig();
        // A registry with one more kind, the way other features plug in their own steps.
        var reg = TestStepRegistry.WithBuiltIns();
        reg.Register(new TestStepKind
        {
            Name = "say", Options = new[] { "level" },
            Description = "Write a line to the slot log.",
            Validate = c => { if (c.Args.MainText("text").Length == 0) c.Problem("say what?"); },
            Run = c => { c.Slot.Log(c.Args.String("level") ?? "Info", c.Args.MainText("text")); return Task.CompletedTask; }
        });
        Assert.True(TestStepRegistry.Default.Find("say") == null, "the default registry isn't touched");
        var r = rig.Run("""
            {"name":"logs","tests":[
              {"name":"found","steps":[{"say":"Projector warming up","level":"Warning"},{"expectLog":"projector WARMING"},{"expectLog":"/warm(ing)? up$/","level":"Warning"},{"expectNoExceptions":true}]},
              {"name":"too quiet","steps":[{"say":"just info"},{"expectLog":"just info","level":"Error","timeoutMs":100}]},
              {"name":"thrown","steps":[{"say":"x"},{"expectNoExceptions":true}]}]}
            """, new TestRunOptions { Registry = reg });
        Assert.Equal(TestStatus.Pass, r.Tests[0].Status, "log found: " + r.Tests[0].Failure);
        Assert.True(r.Tests[0].Log.Any(l => l.Contains("Projector warming up")), "a passed test keeps its warnings");
        Assert.True(r.Tests[1].Status == TestStatus.Fail && r.Tests[1].Failure!.Message.Contains("at Error or worse"), "the level is a minimum: " + r.Tests[1].Failure);
        Assert.Equal(TestStatus.Pass, r.Tests[2].Status, "no exceptions");
        Assert.True(TestSuiteValidator.Validate(TestSuite.Parse("""{"name":"x","tests":[{"name":"t","steps":[{"say":""}]}]}"""), null, new TestRunOptions { Registry = reg }).Problems.Single().Message == "say what?", "custom validation");
        Assert.True(!TestSuiteValidator.Validate(TestSuite.Parse("""{"name":"x","tests":[{"name":"t","steps":[{"say":"hi"}]}]}"""), null).Valid, "unknown to the default registry");

        rig.Slot.ReportException("CTimer Test.OnTick", new InvalidOperationException("boom"));
        var thrown = rig.Run("""{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""");
        Assert.Equal(TestStatus.Pass, thrown.Tests[0].Status, "an exception from before the test doesn't count");
    }

    [Test]
    public static void Replay_step_runs_a_recording_by_id_or_file()
    {
        using var rig = new Rig();
        rig.Recordings.StartRecording(1);
        Thread.Sleep(50);
        rig.Slot.ForceSignal("toggle_press", true); Thread.Sleep(50); rig.Slot.ForceSignal("toggle_press", false);
        Thread.Sleep(200);
        var info = rig.Recordings.StopRecording(1, "baseline");
        var r = rig.Run($$"""{"name":"x","setup":[{"restart":true}],"tests":[{"name":"by id","steps":[{"replay":"{{info.Id}}"}]},{"name":"by name","steps":[{"replay":"baseline"}]}]}""");
        Assert.True(r.Passed, "replay by id and by name:\n" + TestReports.Text(r));

        var file = Path.Combine(rig.Dir, "baseline.openvp-recording.json");
        File.WriteAllBytes(file, rig.Recordings.Store.ReadFile(1, info.Id)!);
        var before = rig.Recordings.Store.List(1).Count;
        var suite = TestSuite.Parse("""{"name":"x","setup":[{"restart":true}],"tests":[{"name":"file","steps":[{"replay":"baseline.openvp-recording.json"}]}]}""", rig.Dir);
        var fr = TestSuiteRunner.RunAsync(suite, rig.Slot, new TestRunOptions { Recordings = rig.Recordings, BaseDirectory = rig.Dir }).GetAwaiter().GetResult();
        Assert.True(fr.Passed, "replay from a file:\n" + TestReports.Text(fr));
        Assert.Equal(before, rig.Recordings.Store.List(1).Count, "the imported copy is removed again");
        var denied = TestSuiteRunner.RunAsync(suite, rig.Slot, new TestRunOptions { Recordings = rig.Recordings, BaseDirectory = rig.Dir, AllowFiles = false }).GetAwaiter().GetResult();
        Assert.True(denied.Tests[0].Status == TestStatus.Fail && denied.Tests[0].Failure!.Message.Contains("can't read files"), "files can be switched off");

        // A program that no longer does what was recorded fails the replay step.
        var broken = rig.Run($$"""{"name":"x","setup":[{"restart":true},{"press":"toggle_press"}],"tests":[{"name":"drifted","steps":[{"replay":"{{info.Id}}"}]}]}""");
        Assert.True(broken.Tests[0].Status == TestStatus.Fail && broken.Tests[0].Failure!.Message.Contains("FAILED"), "a different outcome fails: " + broken.Tests[0].Failure);
    }

    [Test]
    public static void Cli_runs_a_suite_headless_writes_junit_and_sets_the_exit_code()
    {
        var dir = Paths.TempData();
        try
        {
            var junit = Path.Combine(dir, "out", "results.xml");
            var o = new StringWriter();
            var code = TestCommand.Run(new[] { SampleSuite, "--junit", junit }, o);
            Assert.True(code == 0, "the sample suite passes from the CLI (exit 0):\n" + o);
            Assert.True(o.ToString().Contains("PASSED: 6 passed"), "summary printed:\n" + o);
            Assert.Equal("0", XDocument.Load(junit).Root!.Element("testsuite")!.Attribute("failures")!.Value, "junit written");

            var failing = Path.Combine(dir, "bad.openvp-test.json");
            File.WriteAllText(failing, $$"""{"name":"bad","program":{{System.Text.Json.JsonSerializer.Serialize(SampleSmw)}},"tests":[{"name":"wrong","steps":[{"expect":"toggle_fb","value":true,"timeoutMs":100}]}]}""");
            o = new StringWriter();
            Assert.Equal(1, TestCommand.Run(new[] { failing, "--slot", "2" }, o), "a failing test exits 1:\n" + o);
            Assert.True(o.ToString().Contains("slot 2") && o.ToString().Contains("expected: true   actual: false"), "and says why:\n" + o);

            Assert.Equal(2, TestCommand.Run(new[] { Path.Combine(dir, "missing.openvp-test.json") }, new StringWriter()), "a missing suite exits 2");
            Assert.Equal(2, TestCommand.Run(new[] { SampleSuite, "--program", Path.Combine(dir, "nope.smw") }, new StringWriter()), "a missing program exits 2");
            var invalid = Path.Combine(dir, "invalid.openvp-test.json");
            File.WriteAllText(invalid, """{"name":"x","tests":[{"name":"t","steps":[{"prress":"a"}]}]}""");
            o = new StringWriter();
            Assert.Equal(2, TestCommand.Run(new[] { invalid, "--program", SampleSmw }, o), "a bad suite exits 2");
            Assert.True(o.ToString().Contains("Unknown step"), "and lists the problem:\n" + o);
            Assert.Equal(2, TestCommand.Run(new[] { SampleSuite, "--bogus" }, new StringWriter()), "an unknown option exits 2");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
