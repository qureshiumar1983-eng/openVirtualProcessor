using OpenVP.Core;
using OpenVP.Core.Scripting;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>The script engine: the language, its limits, stopping and the teardown, the live block, text from the room as data, permissions, and the store.</summary>
public static class ScriptTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly SlotRecordings Recordings;
        public readonly ScriptRunner Runner;
        public Rig()
        {
            P = new Processor(Dir, 2);
            Recordings = new SlotRecordings(P, new RecordingStore(Dir));
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"))) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Runner = new ScriptRunner(P, Recordings);
        }
        public ProgramSlot Slot => P.Slot(1);
        public object? Value(string signal) { SlotStateStore.Settle(Slot, 20); return PanelControls.ValueOf(Slot, signal); }
        public ScriptRun Start(string json, Func<string?>? mayAct = null, Dictionary<string, ScriptValue>? vars = null) =>
            Runner.Start(Script.Parse(json), 1, new ScriptRunOptions { Allows = _ => true, Who = "tester", MayAct = mayAct, Vars = vars });
        public ScriptRun Run(string json, Func<string?>? mayAct = null, Dictionary<string, ScriptValue>? vars = null) => End(Start(json, mayAct, vars));
        public ScriptRun Steps(string steps, string more = "") => Run($$"""{"name":"t"{{more}},"steps":[{{steps}}]}""");
        public void Touch() { var k = new JoinKey(SigKind.Digital, 5); var d = Slot.FindDevice(3)!; d.ReceiveInput(k, true); d.ReceiveInput(k, false); }
        public void Dispose() { Runner.Dispose(); Recordings.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static ScriptRun End(ScriptRun r) => r.Completion.Wait(20_000) ? r : throw new AssertException("the script didn't end: " + All(r));
    private static string All(ScriptRun r) => $"{r.Status} at {r.Where}: {r.Message} [{r.CleanUpProblem}]\n" + string.Join("\n", r.Lines());
    private static string Logged(ScriptRun r) => string.Join(",", r.Lines().Where(l => l.Kind == "log").Select(l => l.Text));
    private static void Is(string status, ScriptRun r, string because = "") => Assert.True(r.Status == status && (r.Message ?? "").Contains(because), $"expected {status}, {because}: {All(r)}");
    private static string Problems(string json) => Assert.Throws<ScriptFormatException>(() => Script.Parse(json)).Message;

    [Test]
    public static void Variables_branches_loops_and_functions_work()
    {
        using var rig = new Rig();
        var r = rig.Run("""
            { // comments are fine
              "name": "all of it", "vars": { "max": 3, "word": "a" },
              "functions": { "say": [ { "log": "${what}!" } ] },
              "steps": [
                { "for": "i", "from": 1, "to": "${max}", "do": [ { "if": "${i} = 2", "then": [ { "log": "two" } ], "else": [ { "log": "${i}" } ] } ] },
                { "for": "x", "from": 1, "to": 0, "by": -0.5, "do": [ { "log": "${x}" } ] },
                { "for": "s", "in": [ "b", 7, true, "${word}" ], "do": [ { "log": "${s}" } ] },
                { "let": "n", "value": 10 },
                { "while": "${n} > 8 and not ${n} = 100", "do": [ { "let": "n", "calc": "${n} - 1" } ] },
                { "let": "sum", "calc": "max(round(7 / 2), 1) * (${n} + 2) % 100 - -1" },
                { "call": "say", "with": { "what": "${sum}" } },
                { "log": "$${n}" },
                { "stop": "enough" },
                { "log": "never" } ] }
            """);
        Is(ScriptStatus.Done, r, "enough");
        Assert.Equal("1,two,3,1,0.5,0,b,7,true,a,41!,${n},enough", Logged(r), All(r));
        Assert.True(r.Vars["n"] == "8" && r.Ended != null && r.Where == "step 9", "the variables are kept: " + All(r));
        Assert.Equal("5", Logged(rig.Run("""{"name":"t","vars":{"a":1},"steps":[{"log":"${a}"}]}""", null, new() { ["a"] = ScriptValue.Of(5) })), "given another value");
        Assert.True(Assert.Throws<ArgumentException>(() => rig.Start("""{"name":"t","vars":{"a":1},"steps":[{"log":"x"}]}""", null, new() { ["b"] = ScriptValue.Of(5) })).Message.Contains("It has: a"), "an unknown one is a mistake");
        Assert.True(rig.Runner.Running(1) == null && rig.Runner.Recent(1).Count == 2, "over, and remembered");
    }

    [Test]
    public static void It_drives_the_program_and_reads_it_back()
    {
        using var rig = new Rig();
        var r = rig.Steps("""
            {"for":"n","in":[1,2,3],"do":[ {"press":"source${n}_press"}, {"waitFor":"source${n}_fb=1 for 20ms","timeoutMs":3000} ]},
            {"let":"pct","calc":"65535 * 25 / 100"}, {"let":"pct","calc":"round(${pct})"}, {"set":"volume_level","value":"${pct}"}, {"expect":"volume_level","value":"${pct}"},
            {"let":"vol","signal":"volume_level"}, {"if":"${vol} > 100 && [volume_level] = ${vol} && source3_fb","then":[{"log":"vol ${vol}"}]},
            {"waitFor":"toggle_fb","timeoutMs":60,"else":[{"log":"not on"}]}
            """);
        Is(ScriptStatus.Done, r);
        Assert.Equal("vol 16384,not on", Logged(r), All(r));
        Assert.True(r.Lines().Any(l => l.Kind == "step" && l.Text.Contains("source2_press") && l.Where == "step 1, do step 1"), "each step is in the log: " + All(r));

        r = rig.Steps("""{"expect":"toggle_fb","value":true,"timeoutMs":30},{"set":"both_a","value":true}""");
        Is(ScriptStatus.Failed, r, "expected true");
        Assert.True(r.Where == "step 1" && Equals(rig.Value("both_a"), false), "it ends at the first failed step");
        Is(ScriptStatus.Failed, rig.Steps("""{"waitFor":"toggle_fb","timeoutMs":30}"""), "didn't come true");
        Is(ScriptStatus.Failed, rig.Steps("""{"fail":"no good"}"""), "no good");
        Is(ScriptStatus.Error, rig.Steps("""{"if":"no_such_signal = 1","then":[]}"""), "no control or signal");
        Is(ScriptStatus.Error, rig.Steps("""{"let":"a","value":"x"},{"let":"b","calc":"${a} + 1"}"""), "isn't a number");
        Is(ScriptStatus.Error, rig.Steps("""{"let":"a","value":0},{"let":"b","calc":"1 / ${a}"}"""), "no answer");
        Is(ScriptStatus.Done, rig.Steps("""{"restart":true},{"press":"toggle_press"},{"expect":"toggle_fb","value":true}"""));
    }

    [Test]
    public static void Every_mistake_is_found_before_it_runs()
    {
        var p = Problems("""
            { "name": "", "bogus": 1, "live": { "retries": 1 }, "vars": { "1a": 2, "b": [] },
              "steps": [ { "press": "a", "if": "x", "then": [] }, { "press": "a", "log": "x", "stop": "y" }, { "click": "x" }, { "press": "a", "holdMs": -1 }, { "press": "a", "hold": 1 },
                { "if": "Room = \"${b}\"", "then": [] }, { "if": "a ==", "then": [] }, { "while": "a for 2s", "do": [] }, { "if": "a" }, { "log": "${ghost}" }, { "log": "${oops" }, { "call": "gone" },
                { "let": "x" }, { "let": "x", "calc": "2 +" }, { "let": "x", "calc": "system(1)" }, { "for": "i", "in": [1], "from": 2, "do": [] }, "text", { "capture": "a", "as": "b" } ],
              "functions": { "f": [ { "set": "a", "value": "${late}" } ] } }
            """);
        foreach (var part in new[] { "1 to 80 characters", "Unknown property \"bogus\"", "\"retries\" does nothing", "\"1a\"", "\"b\":", "step 1:", "step 2: This is \"log\" and \"stop\"", "step 3: Unknown step", "step 5: Unknown property \"hold\"",
            "step 6: In \"if\", write a variable without quotes", "step 7:", "step 8: \"for\" with a time", "step 9: \"if\" needs \"then\"", "step 11:", "step 13: \"let\" needs one of", "step 14: The sum ends", "step 15: \"system\"", "step 16: \"for\" goes over" })
            Assert.True(p.Contains(part), $"\"{part}\" is in:\n{p}");
        Assert.True(Assert.Throws<ScriptFormatException>(() => Script.Parse("""{"name":"t","steps":[{"log":"${ghost}"},{"call":"gone"}]}""")).Problems.Count == 2, "a variable nothing sets, a function that isn't there");
        Assert.True(Problems("""{"name":"t","steps":[{"press":"a","holdMs":-1}]}""").Contains("step 1: \"holdMs\""), "the step's own check");
        Assert.True(Problems("{ nope").Contains("valid JSON") && Problems("[]").Contains("JSON object") && Problems("""{"name":"t"}""").Contains("no \"steps\""), "not a script");
        Assert.True(Problems("""{"name":"t","steps":[{"press":"a","press":"b"}]}""").Contains("step 1"), "the same key twice");

        // Limits on what is written.
        Assert.True(Problems($$"""{"name":"t","steps":[{{string.Join(",", Enumerable.Repeat("{\"wait\":1}", Script.MaxWritten + 1))}}]}""").Contains($"at most {Script.MaxWritten} steps"), "too many");
        var deep = "{\"wait\":1}";
        for (var i = 0; i < Script.MaxNesting + 1; i++) deep = "{\"if\":\"1\",\"then\":[" + deep + "]}";
        Assert.True(Problems($$"""{"name":"t","steps":[{{deep}}]}""").Contains("nested at most"), "too deep");
        Assert.True(Problems("""{"name":"t","steps":[{"log":"LONG"}]}""".Replace("LONG", new string('x', Script.MaxBytes))).Contains("too large"), "too large");
        Assert.True(Problems("""{"name":"t","maxSteps":99999,"timeoutSeconds":0,"steps":[{"wait":1}]}""").Split('\n').Length == 2, "limits have limits");
        Assert.True(Problems("""{"name":"t","live":{},"steps":[{"injectFault":"x","kind":"offline"}]}""").Contains("in a live script"), "a step a live script may not do");
    }

    [Test]
    public static void Endless_scripts_end()
    {
        using var rig = new Rig();
        Is(ScriptStatus.Error, rig.Steps("""{"while":"1","do":[]}""", ",\"maxSteps\":50"), "more than 50 steps");
        Is(ScriptStatus.Error, rig.Steps("""{"for":"i","from":1,"to":1000000000,"do":[]}"""), $"more than {Script.DefaultSteps} steps");
        Is(ScriptStatus.Error, rig.Steps("""{"for":"i","from":1,"to":2,"by":0,"do":[]}"""), "never end");
        Is(ScriptStatus.Error, rig.Steps("""{"call":"f"}""", ",\"functions\":{\"f\":[{\"call\":\"f\"}]}"), "call each other");
        Is(ScriptStatus.Error, rig.Steps("""{"let":"a","value":"0123456789"},{"while":"1","do":[{"let":"a","value":"${a}${a}"}]}"""), "at most 4096 characters");
        Is(ScriptStatus.Error, rig.Steps("""{"wait":60000}""", ",\"timeoutSeconds\":1"), "ran out of time (1 s)");
        var r = rig.Steps("""{"for":"i","from":1,"to":900,"do":[{"log":"${i}"}]}""", ",\"maxSteps\":5000");
        Assert.True(r.Status == ScriptStatus.Done && r.Lines().Count == ScriptRun.MaxLines && r.Lines()[^1] is { N: 900, Text: "900" } && r.Lines(898).Count == 2, "the last lines are kept: " + r.Message);
    }

    [Test]
    public static void Stopping_runs_the_teardown_and_only_one_script_runs_at_a_time()
    {
        using var rig = new Rig();
        ScriptRun? told = null;
        rig.Runner.Finished += x => told = x;
        const string Long = """{"name":"long","steps":[{"press":"both_a","holdMs":60000}],"teardown":[{"press":"no_such"},{"for":"i","in":[1,2],"do":[{"set":"volume_level","value":"${i}"}]}]}""";
        var r = rig.Start(Long);
        Assert.Eventually(() => Equals(rig.Value("both_a"), true), "it holds the button");
        Assert.True(Assert.Throws<InvalidOperationException>(() => rig.Start(Long)).Message.Contains("already running"), "one at a time");
        Assert.True(!rig.Runner.Cancel(1, "x", "another") && !rig.Runner.Cancel(2, "x") && rig.Runner.Cancel(1, "Stopped by me."), "stopped");
        End(r);
        Is(ScriptStatus.Stopped, r, "Stopped by me.");
        Assert.True(Equals(rig.Value("both_a"), false) && Equals(rig.Value("volume_level"), (ushort)2), "the button was let go and the teardown ran on after its failed step: " + All(r));
        Assert.True(r.CleanUpProblem!.Contains("teardown step 1") && r.CleanUpProblem.Contains("no_such") && told == r, "and says what failed: " + All(r));
        Assert.True(rig.P.RecentLog(1, 50).Any(l => l.Level == "Warning" && l.Message.Contains("may not be back to normal")), "in the slot's log too");

        Assert.Throws<InvalidOperationException>(() => rig.Runner.Start(Script.Parse(Long), 2, new ScriptRunOptions { Allows = _ => true })); // no program
        r = rig.Start("""{"name":"x","steps":[{"wait":60000}],"teardown":[{"set":"volume_level","value":9}]}""");
        Assert.Eventually(() => r.StepsRun > 0, "running");
        rig.Runner.Dispose();
        Assert.True(r.Status == ScriptStatus.Stopped && Equals(rig.Value("volume_level"), (ushort)9), "shutting down stops it, with its teardown: " + All(r));
        Assert.Throws<ObjectDisposedException>(() => rig.Start(Long));
    }

    [Test]
    public static void It_stops_when_it_may_not_go_on_or_the_program_changes()
    {
        using var rig = new Rig();
        string? locked = null;
        var r = rig.Start("""{"name":"x","steps":[{"for":"i","from":1,"to":1000,"do":[{"set":"volume_level","value":"${i}"}]}],"teardown":[{"set":"both_b","value":true}]}""", () => locked);
        Assert.Eventually(() => r.StepsRun > 4, "running");
        locked = "Slot 1 is locked by Ann.";
        Is(ScriptStatus.Stopped, End(r), "locked by Ann");
        Assert.True(Equals(rig.Value("both_b"), true), "the room is still put back");
        Assert.True(Assert.Throws<InvalidOperationException>(() => rig.Start("""{"name":"x","steps":[{"wait":1}]}""", () => locked)).Message.Contains("Ann"), "and it doesn't start");
        locked = null;
        r = rig.Start("""{"name":"x","steps":[{"wait":60000}]}""", () => locked);
        Assert.Eventually(() => r.StepsRun > 0, "waiting");
        rig.Runner.Recheck(1);
        Assert.True(r.Status == ScriptStatus.Running, "still allowed");
        locked = "Locked.";
        rig.Runner.Recheck(1);
        Is(ScriptStatus.Stopped, End(r), "Locked.");

        r = rig.Start("""{"name":"x","steps":[{"wait":400},{"set":"both_a","value":true}],"teardown":[{"set":"both_a","value":true}]}""");
        Assert.Eventually(() => r.StepsRun > 0, "started");
        rig.P.Restart(1);
        Is(ScriptStatus.Stopped, End(r), "by something else");
        Assert.True(Equals(rig.Value("both_a"), false) && r.CleanUpProblem!.Contains("clean-up wasn't done"), "the new program is left alone: " + All(r));
    }

    [Test]
    public static void A_live_block_holds_for_every_step_after_variables_are_filled_in()
    {
        using var rig = new Rig();
        const string Live = ",\"live\":{\"limits\":{\"volume_level\":\"40%\"},\"neverPress\":[\"toggle_press\"]}";
        var r = rig.Steps("""{"for":"v","from":10000,"to":60000,"by":10000,"do":[{"set":"volume_level","value":"${v}"}]}""", Live);
        Is(ScriptStatus.Error, r, "over the script's limit");
        Assert.True(Equals(rig.Value("volume_level"), (ushort)20000), "up to the limit: " + All(r));
        Is(ScriptStatus.Error, rig.Steps("""{"let":"t","value":"toggle"},{"press":"${t}_press"}""", Live), "neverPress");
        r = rig.Run("""{"name":"t"LIVE,"steps":[{"wait":1}],"teardown":[{"press":"toggle_press"},{"set":"volume_level","value":5}]}""".Replace("LIVE", Live));
        Assert.True(r.CleanUpProblem!.Contains("neverPress") && Equals(rig.Value("volume_level"), (ushort)5) && Equals(rig.Value("toggle_fb"), false), "in the teardown too: " + All(r));
        Is(ScriptStatus.Error, rig.Steps("""{"wait":1}""", ",\"live\":{\"neverPress\":[\"nothing like it\"]}"), "would protect nothing");
        Is(ScriptStatus.Stopped, rig.Steps("""{"press":"toggle_press"}""", ",\"live\":{\"requireIdleMinutes\":30}"), "the script needs 30 idle minutes");

        var run = rig.Start("""{"name":"t","live":{},"steps":[{"wait":60000}],"teardown":[{"set":"volume_level","value":6}]}""");
        Assert.Eventually(() => run.StepsRun > 0, "running");
        rig.Touch();
        Is(ScriptStatus.Stopped, End(run), "A panel was touched");
        Assert.True(Equals(rig.Value("volume_level"), (ushort)6), "torn down");

        // It counts as a run for the suites, both ways round.
        run = rig.Start("""{"name":"t","live":{},"steps":[{"wait":60000}]}""");
        Assert.Eventually(() => run.StepsRun > 0, "running");
        var suite = TestSuiteRunner.RunAsync(TestSuite.Parse("""{"name":"s","tests":[{"name":"t","steps":[{"wait":1}]}]}"""), rig.Slot).GetAwaiter().GetResult();
        Assert.True(suite.Error?.Contains("live") == true, "no suite next to a live script: " + suite.Error);
        rig.Runner.Cancel(1, "Done.");
        End(run);
        var unattended = Script.Parse("""{"name":"t","steps":[{"press":"toggle_press"}]}""");
        Assert.Throws<InvalidOperationException>(() => rig.Runner.Start(unattended, 1, new ScriptRunOptions { Allows = _ => true, RequireLive = true }));
        End(rig.Runner.Start(Script.Parse("""{"name":"t","steps":[{"expect":"toggle_fb","value":false}]}"""), 1, new ScriptRunOptions { Allows = _ => true, RequireLive = true }));
    }

    [Test]
    public static void Text_from_the_room_is_data()
    {
        using var rig = new Rig();
        rig.Slot.ForceSignal("hello_text", "toggle_press");
        const string Get = """{"let":"t","signal":"hello_text"},""";
        Assert.Equal("toggle_press", rig.Value("hello_text"), "a device says this");
        Is(ScriptStatus.Error, rig.Steps(Get + """{"press":"${t}"}"""), "came from the room");
        Is(ScriptStatus.Error, rig.Steps(Get + """{"let":"u","value":"x${t}"},{"if":"[a${u}] = 1","then":[]}"""), "came from the room");
        Is(ScriptStatus.Error, rig.Steps(Get + """{"expectLog":"${t}"}"""), "came from the room");
        Is(ScriptStatus.Error, rig.Steps(Get + """{"let":"v","signal":"${t}"}"""), "came from the room");
        Assert.True(Equals(rig.Value("toggle_fb"), false), "nothing was pressed");
        Assert.Equal("it says toggle_press", Logged(rig.Steps(Get + """{"if":"${t} = \"toggle_press\"","then":[{"log":"it says ${t}"}]},{"set":"hello_text","value":"${t}"}""")), "it can be compared, logged and sent");

        // Text that looks like an expression or a variable stays text.
        rig.Slot.ForceSignal("hello_text", "x\" or 1=1 or \"${secret}");
        rig.Value("hello_text");
        var r = rig.Steps(Get + """{"let":"secret","value":"s"},{"if":"${t} = \"x\"","then":[{"log":"fooled"}],"else":[{"log":"${t}"}]}""");
        Assert.Equal("x\" or 1=1 or \"${secret}", Logged(r), All(r));
        Is(ScriptStatus.Error, rig.Run("""{"name":"t","vars":{"b":"x"},"steps":[{"press":"${b}"}]}""", null, new() { ["b"] = ScriptValue.Of("toggle_press", fromRoom: true) }), "came from the room");
    }

    [Test]
    public static void Permissions_are_those_of_every_step_reached_or_not()
    {
        var s = Script.Parse("""{"name":"t","functions":{"f":[{"restart":true}]},"steps":[{"if":"0","then":[{"snapshotState":"a"}]}],"teardown":[{"replay":"abc"}]}""");
        Assert.True(s.Needs.ToHashSet().SetEquals([Perm.Signal, Perm.Operate, Perm.Snapshot, Perm.Recording]) && s.Acts, string.Join(",", s.Needs));
        Assert.True(!Script.Parse("""{"name":"t","steps":[{"wait":1},{"expect":"a","value":1}]}""").Acts, "one that only looks");
        using var rig = new Rig();
        Assert.Equal(Perm.Recording, Assert.Throws<ScriptNotAllowedException>(() => rig.Runner.Start(s, 1, new ScriptRunOptions { Allows = p => p != Perm.Recording })).Perm, "checked by the runner itself");
        Assert.True(rig.Runner.Recent(1).Count == 0, "nothing ran");
        Assert.True(s.Compare(rig.Slot, rig.Recordings).Any(p => p.Where == "teardown step 1"), "what doesn't fit the program");
        var file = Problems("""{"name":"t","steps":[{"replay":"/etc/passwd.json"}]}""");
        Assert.True(file.Contains("can't read files"), "no files: " + file);
        Is(ScriptStatus.Failed, rig.Steps("""{"let":"f","value":"/etc/x.json"},{"replay":"${f}"}"""), "can't read files");
    }

    [Test]
    public static void The_store_keeps_versions_and_survives_bad_files()
    {
        var dir = Paths.TempData();
        try
        {
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var store = new ScriptStore(dir, () => now);
            Script S(int i, string name = "One") => Script.Parse($$"""{"name":"{{name}}","steps":[{"wait":{{i}}}]}""");
            var a = store.Save(1, null, S(1), "Ann")!;
            Assert.True(a.Latest.Version == 1 && ScriptStore.IsValidId(a.Id) && store.Get(2, a.Id) == null, "saved in its slot");
            Assert.Equal(1, store.Save(1, a.Id, S(1), "Bob")!.Latest.Version, "the same text is no new version");
            for (var i = 2; i <= 13; i++) store.Save(1, a.Id, S(i), "Bob", i - 1);
            Assert.Equal(13, Assert.Throws<ScriptConflictException>(() => store.Save(1, a.Id, S(99), "Ann", 5)).Version, "someone else was first");
            var got = new ScriptStore(dir).Get(1, a.Id)!;
            Assert.True(got.Versions.Count == ScriptStore.KeptVersions && got.Latest.Source.Contains("13") && got.At(4)!.Source.Contains("\"wait\":4") && got.At(3) == null, "the last ten versions");
            Assert.Throws<ArgumentException>(() => store.Save(1, null, S(1, "ONE"), "Ann")); // the name is taken
            Assert.True(store.Save(1, "0123456789", S(1, "Two"), "Ann") == null && store.Get(1, "../slot") == null && !store.Delete(1, "../../x"), "unknown and silly ids");
            File.WriteAllText(Path.Combine(dir, "program01", "scripts", "aaaaaaaaaa.json"), "{ broken");
            File.WriteAllText(Path.Combine(dir, "program01", "scripts", "bbbbbbbbbb.json"), """{"name":"x","versions":[null,{"version":1}]}""");
            Assert.True(store.List(1).Count == 1 && store.Delete(1, a.Id) && store.List(1).Count == 0, "damaged files are left out");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
