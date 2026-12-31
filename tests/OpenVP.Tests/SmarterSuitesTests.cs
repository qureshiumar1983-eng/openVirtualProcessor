using System.Text.Json;
using System.Xml.Linq;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Variables, captures, repeat and forEach blocks, data tables, tags and flaky tests in suites, and that a live suite's limits and the permissions hold through all of them.</summary>
public static class SmarterSuitesTests
{
    private static string SampleSmw => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public Rig()
        {
            P = new Processor(Dir, 1);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(SampleSmw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
        }
        public ProgramSlot Slot => P.Slot(1);
        public object? Value(string signal) { SlotStateStore.Settle(Slot, 20); return PanelControls.ValueOf(Slot, signal); }
        public SuiteResult Run(string json, TestRunOptions? o = null) => TestSuiteRunner.RunAsync(TestSuite.Parse(json), Slot, o ?? new TestRunOptions()).GetAwaiter().GetResult();
        public void Dispose() { P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static string Steps(TestSuite s, int test = 0) => string.Join(" ", s.Tests[test].Steps.Select(x => x.Json.GetRawText()));
    private static string Wrong(string json) => Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse(json)).Message;
    private static string WrongSteps(string steps, string more = "") => Wrong($$"""{"name":"x",{{more}}"tests":[{"name":"t","steps":[{{steps}}]}]}""");

    // ------------------------------------------------------------------ expansion

    [Test]
    public static void Variables_keep_their_type_and_values_are_never_read_again()
    {
        var s = TestSuite.Parse("""
            {"name":"x","vars":{"vol":100,"on":true,"room":"A","label":"Room ${room}","trick":"$${vol}"},"tests":[{"name":"t","vars":{"room":"B"},"steps":[
              {"set":"v","value":"${vol}"},{"set":"d","value":"${on}"},{"press":"${label} ${ room }"},{"set":"s","value":"${trick}/$${x}/$5"},{"wait":1,"comment":"${whatever}"}]}]}
            """);
        Assert.Equal("""{"set":"v","value":100} {"set":"d","value":true} {"press":"Room A B"} {"set":"s","value":"${vol}/${x}/$5"} {"wait":1,"comment":"${whatever}"}""", Steps(s), "filled in");

        // A suite that uses none of this is left alone, "${" and all.
        var old = TestSuite.Parse("""{"name":"x","tests":[{"name":"t ${a}","steps":[{"expectLog":"${a} $${b}"}]}]}""");
        Assert.True(!old.Expanded && old.Tests[0].Name == "t ${a}" && Steps(old) == """{"expectLog":"${a} $${b}"}""", Steps(old));
    }

    [Test]
    public static void Blocks_unroll_and_say_where_they_came_from()
    {
        var s = TestSuite.Parse("""
            {"name":"x","vars":{"n":2},"tests":[{"name":"t","steps":[
              {"wait":1},
              {"repeat":"${n}","as":"i","steps":[{"forEach":["a","b"],"as":"src","steps":[{"press":"${src}${i}"}]}]},
              {"forEach":[{"name":"HDMI","in":1},{"name":"PC","in":2}],"as":"s","steps":[{"set":"${s.name}","value":"${s.in}"}]},
              {"wait":2}]}]}
            """);
        Assert.Equal("""{"wait":1} {"press":"a1"} {"press":"b1"} {"press":"a2"} {"press":"b2"} {"set":"HDMI","value":1} {"set":"PC","value":2} {"wait":2}""", Steps(s), "unrolled");
        Assert.Equal("|step 2, repeat 1, step 1, src = a, step 1|step 4", string.Join("|", new[] { 0, 1, 7 }.Select(i => s.Tests[0].Steps[i].Place)), "places in the file");

        // The validator gives the number in the file, and says a mistake in a block once.
        var v = TestSuiteValidator.Validate(TestSuite.Parse("""{"name":"x","tests":[{"name":"t","steps":[{"wait":1},{"repeat":50,"steps":[{"press":"a","holdMS":1}]},{"wait":"soon"}]}]}"""), null);
        Assert.True(v.Problems.Count == 2 && v.Problems[0].Step == 2 && v.Problems[0].Message.Contains("repeat 1") && v.Problems[1].Step == 3 && v.Steps == 52, string.Join(" | ", v.Problems));
    }

    [Test]
    public static void Mistakes_are_said_plainly()
    {
        Assert.True(WrongSteps("""{"press":"${vool}"}""", "\"vars\":{\"vol\":1},") is var m && m.Contains("${vool}") && m.Contains("There is: vol"), "unknown: " + m);
        Assert.True(WrongSteps("""{"press":"${vol"}""", "\"vars\":{\"vol\":1},").Contains("without a \"}\""), "not closed");
        Assert.True(WrongSteps("""{"repeat":0,"steps":[{"wait":1}]}""").Contains("from 1 to"), "zero times");
        Assert.True(WrongSteps("""{"repeat":2}""").Contains("needs \"steps\""), "no steps");
        Assert.True(WrongSteps("""{"repeat":2,"steps":[{"wait":1}],"times":3}""").Contains("times"), "unknown property");
        Assert.True(WrongSteps("""{"forEach":["a"],"steps":[{"wait":1}]}""").Contains("needs \"as\""), "no as");
        Assert.True(WrongSteps("""{"forEach":["a"],"as":"v","steps":[{"wait":1}]}""", "\"vars\":{\"v\":1},").Contains("already used"), "hides a variable");
        Assert.True(Wrong("""{"vars":{"a b":1},"tests":[]}""").Contains("can't be a name"), "bad name");
        Assert.True(Wrong("""{"vars":{"a":[1]},"tests":[]}""").Contains("must be text"), "a list isn't a value");
        Assert.True(Wrong("""{"tests":[{"name":"t","rows":[{"a":1},{"b":1}],"steps":[]}]}""").Contains("same ones"), "columns differ");
        Assert.True(Wrong("""{"tests":[{"name":"t","rows":[],"steps":[]}]}""").Contains("rows"), "no rows");
        Assert.True(Wrong("""{"tests":[{"name":"t ${a}","rows":[{"a":1},{"a":1}],"steps":[]}]}""").Contains("Two tests"), "rows with one name");
        Assert.True(Wrong("""{"tests":[{"name":"t","tags":["no way"],"steps":[]}]}""").Contains("tag"), "bad tag");
    }

    [Test]
    public static void Expansion_is_bounded()
    {
        const string Nested = """{"repeat":1000,"steps":[{"repeat":1000,"steps":[{"repeat":1000,"steps":[{"wait":0}]}]}]}""";
        Assert.True(WrongSteps(Nested).Contains("more than 10"), "steps");
        Assert.True(WrongSteps(string.Concat(Enumerable.Repeat("""{"repeat":1,"steps":[""", 7)) + """{"wait":0}""" + string.Concat(Enumerable.Repeat("]}", 7))).Contains("deep"), "depth");
        var much = string.Concat(Enumerable.Repeat("${v}", 1000));
        Assert.True(WrongSteps("{\"repeat\":1000,\"steps\":[{\"expectLog\":\"" + much + "\"}]}", "\"vars\":{\"v\":\"" + new string('x', 1000) + "\"},").Contains("8 MB"), "text");
        var rows = string.Join(",", Enumerable.Range(0, 600).Select(i => $$"""{"a":{{i}}}"""));
        Assert.True(Wrong($$"""{"tests":[{"name":"t","rows":[{{rows}}],"steps":[]},{"name":"u","rows":[{{rows}}],"steps":[]}]}""").Contains("tests"), "tests");
    }

    // ------------------------------------------------------------------ running

    [Test]
    public static void A_captured_value_puts_things_back_and_can_be_compared()
    {
        using var rig = new Rig();
        rig.Slot.ForceSignal("volume_level", (ushort)1234);
        var r = rig.Run("""
            {"name":"x","setup":[{"capture":"volume_level","as":"start"}],"tests":[
              {"name":"back","steps":[{"capture":"volume_level","as":"before"},{"set":"volume_level","value":50},{"expect":"volume_level","value":50}],
               "teardown":[{"set":"volume_level","value":"${before}"},{"expect":"volume_level","value":1234}]},
              {"name":"left","steps":[{"set":"volume_level","value":60},{"capture":"volume_level","as":"now"},{"expect":"volume_level","value":"${now}"}]},
              {"name":"text","steps":[{"capture":"status_text","as":"s"},{"expect":"status_text","value":"${s}"},{"expect":"status_text","value":"${s}!","timeoutMs":0}]}],
             "teardown":[{"set":"volume_level","value":"${start}"}]}
            """);
        Assert.Equal("PASS,PASS,FAIL", string.Join(",", r.Tests.Select(t => t.Status)), TestReports.Text(r));
        Assert.True(r.Tests[2].Failure!.Message.Contains("!\""), "filled in inside a text: " + r.Tests[2].Failure!.Message);
        Assert.True(r.TeardownFailures == null && Equals(rig.Value("volume_level"), (ushort)1234), "the suite's teardown has what the setup saw first: " + TestReports.Text(r));
        Assert.True(r.Tests[0].Notes.Any(n => n == "captured before = 1234"), "noted: " + string.Join("|", r.Tests[0].Notes));

        // A test that stopped before the capture says so in its teardown.
        r = rig.Run("""{"name":"x","tests":[{"name":"t","steps":[{"expect":"volume_level","value":1,"timeoutMs":0},{"capture":"volume_level","as":"b"}],"teardown":[{"set":"volume_level","value":"${b}"}]}]}""");
        Assert.True(r.TeardownFailures!.Single().Failure.Message.Contains("Nothing was captured as \"b\""), TestReports.Text(r));
    }

    [Test]
    public static void What_a_program_says_can_only_be_a_value()
    {
        const string Cap = """{"capture":"status_text","as":"s"},""";
        foreach (var step in new[] { """{"press":"${s}"}""", """{"set":"${s}","value":1}""", """{"replay":"${s}"}""", """{"expectLog":"${s}"}""", """{"pressPanel":"x","page":"${s}"}""", """{"sendPortRx":"COM-01","text":"${s}"}""",
            """{"restoreState":"${s}"}""", """{"wait":"${s}"}""", """{"capture":"x","as":"${s}"}""", """{"expectPortTx":"COM-01","text":"${s}","regex":true}""", """{"plugin":{"a":"${s}"}}""", """{"repeat":"${s}","steps":[{"wait":1}]}""" })
            Assert.True(WrongSteps(Cap + step).Contains("captured value"), step);
        Assert.True(WrongSteps(Cap.TrimEnd(',') + """,{"forEach":["a"],"as":"s","steps":[{"wait":1}]}""").Contains("already used"), "nor be hidden by a block");
        Assert.True(WrongSteps("""{"capture":"a","as":"v"}""", "\"vars\":{\"v\":1},").Contains("already a variable"), "nor hide a variable");
        Assert.True(WrongSteps("""{"expect":"a","value":"${b}"},{"capture":"a","as":"b"}""").Contains("nothing before it"), "nor be used before it is captured");

        // A backslash in it isn't an escape, and "${" in it isn't a variable.
        var step1 = TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"capture":"a","as":"s"},{"expectPortTx":"COM-01","text":"\\r${s}"}]}]}""").Tests[0].Steps[1];
        var real = (TestStep)typeof(TestStep).GetMethod("Resolve", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(step1, [new Dictionary<string, JsonElement> { ["s"] = JsonSerializer.SerializeToElement(@"\n${s}") }])!;
        Assert.Equal(@"\r\\n${s}", real.Json.GetProperty("text").GetString(), "as it was said");
        Assert.True(step1.Text.Contains("${s}"), "a report shows the name: " + step1.Text);
    }

    [Test]
    public static void Rows_are_tests_of_their_own_in_every_report()
    {
        using var rig = new Rig();
        var json = """
            {"name":"x","tags":["sample"],"tests":[
              {"name":"Source ${n}","tags":["sources"],"rows":[{"n":1,"other":2},{"n":2,"other":3},{"n":3,"other":3}],"steps":[
                {"press":"source${n}_press"},{"expect":"source${n}_fb","value":true},{"repeat":1,"steps":[{"expect":"source${other}_fb","value":false,"timeoutMs":100}]}]},
              {"name":"Level","rows":[{"to":10},{"to":20}],"steps":[{"set":"volume_level","value":"${to}"},{"expect":"volume_level","value":"${to}"}]}]}
            """;
        var r = rig.Run(json);
        Assert.Equal("Source 1,Source 2,Source 3,Level [to=10],Level [to=20]", string.Join(",", r.Tests.Select(t => t.Name)), "one each");
        Assert.True(r.PassedCount == 4 && r.Tests[2].Status == TestStatus.Fail, TestReports.Text(r));
        Assert.True(TestReports.Text(r).Contains("in the file: step 3, repeat 1, step 1"), TestReports.Text(r));
        var x = XDocument.Parse(TestReports.JUnit(r)).Descendants("testcase").ToList();
        Assert.True(x.Count == 5 && x[2].Element("failure")!.Value.Contains("in the file") && x[0].Descendants("property").Select(p => (string)p.Attribute("value")!).SequenceEqual(["sample", "sources"]), "JUnit: " + TestReports.JUnit(r));
    }

    [Test]
    public static void Tags_choose_tests()
    {
        using var rig = new Rig();
        const string Suite = """
            {"name":"x",LIVE"tests":[{"name":"a","tags":["smoke"],"steps":[{"wait":0}]},{"name":"b","tags":["Smoke","loud"],"steps":[{"wait":0}]},{"name":"c","steps":[{"wait":0}]}]}
            """;
        string Ran(string? tags, string? not, string live = "")
        {
            var r = rig.Run(Suite.Replace("LIVE", live), new TestRunOptions { Tags = TestSelection.ParseTags(tags), ExcludeTags = TestSelection.ParseTags(not) });
            return r.Error ?? string.Join("", r.Tests.Select(t => t.Name));
        }
        Assert.Equal("ab", Ran("SMOKE", null), "with a tag"); Assert.Equal("ac", Ran(null, "loud"), "without one");
        Assert.Equal("a", Ran("smoke", "loud"), "both"); Assert.Equal("ab", Ran("nope, loud smoke", null), "any of several");
        Assert.True(Ran("nope", null).Contains("Its tags: loud, smoke"), Ran("nope", null));
        Assert.Equal("abc", Ran(null, "lodu"), "fine in a suite for the bench");
        Assert.True(Ran(null, "lodu", "\"live\":{},").Contains("would leave out nothing"), "but a misspelt tag may not let a live suite run what it should keep out");
        Assert.Throws<ArgumentException>(() => TestSelection.ParseTags("a/b"));
    }

    // ------------------------------------------------------------------ live rooms

    [Test]
    public static void Live_limits_and_never_press_hold_through_variables_blocks_rows_and_captures()
    {
        using var rig = new Rig();
        const string Live = "\"live\":{\"limits\":{\"volume_level\":1000},\"neverPress\":[\"toggle_press\"],\"retries\":0},";
        SuiteResult Run(string steps, string rest = "", string vars = "\"vars\":{\"loud\":2000,\"t\":\"toggle\"},") => rig.Run($$"""{"name":"l",{{Live}}{{vars}}"tests":[{"name":"t"{{rest}},"steps":[{{steps}}]}]}""");
        void Refused(SuiteResult r, string why, string what)
        {
            Assert.True(r.Tests[^1].Status == TestStatus.Error && r.Tests[^1].Failure!.Message.Contains("wasn't started") && r.Tests[^1].Failure!.Message.Contains(why), $"{what}: {TestReports.Text(r)}");
            Assert.True(Equals(rig.Value("volume_level"), (ushort)500) && Equals(rig.Value("toggle_fb"), false), what + ": nothing was sent");
        }
        rig.Slot.ForceSignal("volume_level", (ushort)500); Assert.Eventually(() => Equals(rig.Value("volume_level"), (ushort)500), "forced");
        Refused(Run("""{"set":"volume_level","value":7},{"set":"volume_level","value":"${loud}"}"""), "over the suite's limit", "a variable");
        Refused(Run("""{"press":"${t}_press"}"""), "neverPress", "a name put together");
        Refused(Run("""{"forEach":[10,20,3000],"as":"v","steps":[{"set":"volume_level","value":"${v}"}]}"""), "over the suite's limit", "the last time round");
        Refused(Run("""{"set":"volume_level","value":"${v}"}""", ",\"rows\":[{\"v\":3000}]"), "over the suite's limit", "a row");
        Refused(Run("""{"wait":0}""", ",\"teardown\":[{\"repeat\":2,\"steps\":[{\"press\":\"${t}_press\"}]}]"), "neverPress", "a teardown");
        Refused(Run("""{"capture":"volume_level","as":"b"},{"set":"toggle_press","value":"${b}"}"""), "neverPress", "a captured value to a control on the list");
        Refused(Run("""{"repeat":1,"steps":[{"restart":true}]}"""), "isn't allowed in a live suite", "a kind that isn't safe, in a block");
        Assert.True(TestSuiteValidator.Validate(TestSuite.Parse($$"""{{{Live}}"tests":[{"name":"t","steps":[{"repeat":3,"steps":[{"press":"toggle_press"}]}]}]}"""), rig.Slot).Problems.Single().Message.Contains("neverPress"), "the validator sees it too");

        // What was captured is only known on the way: it is held against the limit just before it is sent.
        rig.Slot.ForceSignal("volume_level", (ushort)5000); Assert.Eventually(() => Equals(rig.Value("volume_level"), (ushort)5000), "forced");
        var r = Run("""{"capture":"volume_level","as":"b"},{"set":"volume_level","value":100}""", ",\"teardown\":[{\"set\":\"volume_level\",\"value\":\"${b}\"}]");
        Assert.True(r.Tests[0].Status == TestStatus.Pass && r.TeardownFailures!.Single().Failure.Message.Contains("5000") && Equals(rig.Value("volume_level"), (ushort)100), "refused, and reported: " + TestReports.Text(r));
        rig.Slot.ForceSignal("volume_level", (ushort)700); Assert.Eventually(() => Equals(rig.Value("volume_level"), (ushort)700), "forced");
        r = Run("""{"capture":"volume_level","as":"b"},{"set":"volume_level","value":100}""", ",\"teardown\":[{\"set\":\"volume_level\",\"value\":\"${b}\"}]");
        Assert.True(r.Passed && Equals(rig.Value("volume_level"), (ushort)700), "under the limit it is put back: " + TestReports.Text(r));
    }

    // ------------------------------------------------------------------ room checks and flaky tests

    [Test]
    public static void A_flaky_test_goes_back_and_forth_and_a_broken_one_doesnt()
    {
        var t0 = new DateTimeOffset(2026, 3, 1, 3, 0, 0, TimeSpan.Zero);
        // P passed, F failed, R passed on a retry, - skipped; lower case: another program.
        IReadOnlyList<FlakyTest> Find(string runs) => FlakyTests.Find(runs.Select((c, i) => new RoomCheckRun
        {
            Id = i.ToString(), CheckId = "c", Program = char.IsLower(c) ? "new" : "old", Finished = t0.AddDays(i),
            Tests = [new RoomCheckTest("t", char.ToUpper(c) switch { 'F' => TestStatus.Fail, '-' => TestStatus.Skipped, _ => TestStatus.Pass }, 5, c == 'F' ? "off" : null) { Flaky = c == 'R' }]
        }).Reverse());
        foreach (var fine in new[] { "", "PPPP", "FFFF", "PPFF", "FFPP", "PPRP", "P-P-", "PPff", "PPfpp", "PfP" }) Assert.Equal(0, Find(fine).Count, fine);
        foreach (var flaky in new[] { "PFP", "PP-F-PP", "RPR", "FPR", "PPffpf" }) Assert.Equal(1, Find(flaky).Count, flaky);
        var f = Find("PPFPRFF").Single();
        Assert.True(f is { Runs: 7, Failed: 3, Retried: 1, Changes: 3, Message: "off" } && f.LastTrouble == t0.AddDays(6), f.ToString());
        Assert.Equal(0, Find("PFP" + new string('P', FlakyTests.MaxRuns)).Count, "long ago doesn't count");
    }

    [Test]
    public static void A_room_check_keeps_its_tags_and_finds_its_flaky_tests()
    {
        using var rig = new Rig();
        var now = new DateTimeOffset(2026, 3, 4, 3, 0, 0, TimeSpan.Zero);
        using var s = new RoomCheckService(rig.P, clock: () => now);
        const string Suite = """{"tests":[{"name":"level","tags":["night"],"steps":[{"expect":"volume_level","value":5,"timeoutMs":0}]},{"name":"day","tags":["loud"],"steps":[{"restart":true}]}]}""";
        Assert.True(Assert.Throws<ArgumentException>(() => s.Store.Add(1, new RoomCheck { Name = "n", Suite = Suite, ExcludeTags = ["lodu"] })).Message.Contains("lodu"), "a misspelt tag");
        var c = s.Store.Add(1, new RoomCheck { Name = "n", Suite = Suite, Tags = ["night"] }).Check;
        Assert.Equal("Signal", string.Join(",", RoomCheckStore.RequiredPermissions(RoomCheckStore.SuiteOf(c))), "only what it runs needs permission");
        RoomCheckRun Go(ushort level) { now = now.AddHours(1); rig.Slot.ForceSignal("volume_level", level); rig.Value("volume_level"); return s.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult(); }
        Assert.True(Go(5) is { Status: RoomHealth.Green, Tests: [{ Name: "level" }] }, "one test, green");
        Assert.Equal(0, s.Flaky(1, c).Count, "one run says nothing");
        Go(6); Go(5);
        Assert.Equal("level", s.Flaky(1, c).Single().Name, "red in between");
        now = now.AddHours(1);
        var changed = s.Store.Update(1, c.Id, x => x with { Tags = [], ExcludeTags = ["loud"] })!.Check;
        Assert.True(changed.SuiteChanged == now && s.Flaky(1, changed).Count == 0, "other tests: a new start");
        Assert.True(s.Store.Get(1, c.Id) is { Tags.Count: 0, ExcludeTags: ["loud"] }, "kept on disk");
    }

    // ------------------------------------------------------------------ command line, REST, MCP

    [Test]
    public static void Command_line_takes_tags()
    {
        var dir = Paths.TempData();
        var file = Path.Combine(dir, "a.openvp-test.json");
        File.WriteAllText(file, """{"tests":[{"name":"one","tags":["smoke"],"steps":[{"forEach":["toggle"],"as":"b","steps":[{"press":"${b}_press"},{"expect":"${b}_fb","value":true}]}]},{"name":"two","steps":[{"expect":"toggle_fb","value":true,"timeoutMs":0}]}]}""");
        (int Code, string Text) Run(params string[] a) { var o = new StringWriter(); return (TestCommand.Run([file, "--program", SampleSmw, .. a], o), o.ToString()); }
        var r = Run("--tag", "smoke");
        Assert.True(r.Code == 0 && r.Text.Contains("one") && !r.Text.Contains("two"), r.Text);
        Assert.Equal(1, Run("--exclude-tag", "smoke").Code, "the other one fails");
        Assert.True(Run("--tag", "nope") is { Code: 2 } none && none.Text.Contains("Its tags: smoke"), "no such tag");
        Assert.Equal(2, Run("--tag", "a/b").Code, "no tag at all");
    }

    [Test]
    public static void Rest_and_mcp_take_tags_and_permissions_see_inside_blocks()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        const string Suite = """{"name":"x","vars":{"b":"toggle"},"tests":[{"name":"P${n}","tags":["quick"],"rows":[{"n":1},{"n":2}],"steps":[{"press":"${b}_press","holdMs":5,"settleMs":5}]},{"name":"R","tags":["deep"],"steps":[{"repeat":2,"steps":[{"snapshotState":"s"}]}]}]}""";
        string Token(string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope, scope, slots }).Json.GetProperty("token").GetString()!;
        var bad = s.Post("/api/slots/1/checks", new { name = "A", suite = Suite, tags = "nope" });
        Assert.True(bad.Status == 400 && bad.Text.Contains("Its tags"), bad.Text);
        Assert.Equal(400, s.Post("/api/slots/1/checks", new { name = "A", suite = Suite, tags = 5 }).Status, "tags that aren't text");
        var add = s.Post("/api/slots/1/checks", new { name = "A", suite = Suite, excludeTags = new[] { "deep" } });
        Assert.Equal(200, add.Status, add.Text);
        var check = add.Json.GetProperty("check");
        Assert.True(check.GetProperty("tests").GetInt32() == 2 && !check.GetProperty("needs").ToString().Contains("Snapshot") && check.GetProperty("flaky").GetArrayLength() == 0, "two rows, no snapshot: " + check);
        var id = check.GetProperty("id").GetString();
        s.Post($"/api/slots/1/checks/{id}/run");
        Assert.Eventually(() => s.Get("/api/slots/1/checks/history").Json.GetArrayLength() == 1, "it runs", 20000);
        Assert.Equal(2, s.Get("/api/slots/1/checks/history").Json[0].GetProperty("passed").GetInt32(), "two passed");
        Assert.True(s.Put($"/api/slots/1/checks/{id}", new { excludeTags = (string?)null }).Json.GetProperty("check").GetProperty("needs").ToString().Contains("Snapshot"), "with everything in, a step in a block is seen");

        using var conn = new Conn(Connect(s, Token("operator", [1]))); var c = conn.Client;
        var run = Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = Suite, ["excludeTags"] = "deep" });
        Assert.True(!run.IsError && run.Text.Contains("PASSED: 2 passed"), run.Text);
        Assert.True(Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = Suite }) is { IsError: true } p && p.Text.Contains("Snapshot"), "a step in a block needs its permission");
        Assert.True(Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = Suite, ["tags"] = "nope" }) is { IsError: true } n && n.Text.Contains("Its tags: deep, quick"), "no such tag");
        Assert.True(Call(c, "run_test_suite", new() { ["slot"] = 2, ["suite"] = Suite, ["tags"] = "quick" }).IsError, "not another slot");
        using var conn2 = new Conn(Connect(s, Token("read-only"))); var ro = conn2.Client;
        Assert.True(Call(ro, "validate_test_suite", new() { ["slot"] = 1, ["suite"] = Suite }) is { IsError: false } v && v.Json.GetProperty("valid").GetBoolean() && v.Json.GetProperty("tests").GetInt32() == 3, "checked, not run");
        Assert.True(Call(ro, "run_test_suite", new() { ["slot"] = 1, ["suite"] = Suite, ["tags"] = "quick" }).IsError, "looking isn't pressing");
    }

    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static McpClient Connect(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool IsError, string Text, JsonElement Json) Call(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }
}
