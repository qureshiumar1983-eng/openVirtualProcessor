using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Stability;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Soak tests and the stability grade over REST, MCP and the command line: who may, where, and what comes back.</summary>
public static class StabilityApiTests
{
    private static readonly string Smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
    private static string Api(string kind) => "/api/slots/1/" + kind;

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) =>
        new(s, s.Post("/api/tokens", new { name = scope + (slots == null ? "" : " limited"), scope, slots }).Json.GetProperty("token").GetString());

    private static JsonElement Wait(OpsTestServer s, string kind, string id)
    {
        JsonElement r = default;
        Assert.Eventually(() => (r = s.Get($"{Api(kind)}/{id}").Json).GetProperty("run").GetProperty("status").GetString() != "running", "the test ends", 120_000);
        return r;
    }

    private static void Mark(OpsTestServer s) => Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "marked");
    private static string Id(JsonElement j) => j.GetProperty("run").GetProperty("id").GetString()!;

    [Test]
    public static void A_soak_test_over_rest()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Assert.True(s.Post(Api("soak"), new { }) is { Status: 409 } no && no.Text.Contains("marked as a test slot"), "not marked");
        Mark(s);
        Assert.True(s.Get(Api("soak")).Json.GetProperty("ready").GetBoolean(), s.Get(Api("soak")).Text);
        foreach (var bad in new object[] { new { days = 0 }, new { days = "many" }, new { dayz = 1 }, new { rules = new[] { "sometimes A" } }, new { limits = new { backlog = -1 } }, new[] { 1 } })
            Assert.Equal(400, s.Post(Api("soak"), bad).Status, "refused: " + JsonSerializer.Serialize(bad));
        var go = s.Post(Api("soak"), new { name = "Short", days = 0.2, startAt = "2026-05-04T09:00:00", actionsPerHour = 30, seed = 3 });
        Assert.Equal(202, go.Status, go.Text);
        Assert.Equal(409, s.Post(Api("soak"), new { }).Status, "one at a time");
        var r = Wait(s, "soak", Id(go.Json));
        Assert.True(r.GetProperty("run").GetProperty("status").GetString() == "passed" && r.GetProperty("checks").GetArrayLength() == 8 && r.GetProperty("samples").GetArrayLength() >= 20, r.ToString());
        Assert.True(r.GetProperty("scenario").GetProperty("name").GetString() == "Short" && r.GetProperty("programSha256").GetString()!.Length == 64, "what was run");
        var again = s.Post(Api("soak"), r.GetProperty("scenario"));
        Assert.Equal(202, again.Status, "its scenario can be sent back: " + again.Text);
        Assert.Equal(200, s.Post(Api("soak") + "/stop").Status, "stopped");
        Assert.True(Wait(s, "soak", Id(again.Json)).GetProperty("run").GetProperty("message").GetString()!.Contains("Someone stopped it"), "says so");
        Assert.True(s.Get(Api("soak") + "/00000000").Status == 404 && s.Get(Api("soak") + "/..%2Fslot").Status == 404 && s.Post(Api("soak") + "/stop").Status == 409, "no such run");
        Assert.True(s.Get("/api/activity").Text.Contains("Started a soak test in slot 1") && s.Get("/api/activity").Text.Contains("Soak test in slot 1 passed"), "in the activity feed");
        File.WriteAllText(Path.Combine(s.Dir, "program01", "soak", "deadbeef.json"), "{ not json");
        Assert.True(s.Get(Api("soak")).Json.GetProperty("runs").GetArrayLength() == 2 && s.Get(Api("soak") + "/deadbeef").Status == 404, "a broken file is no run");
    }

    [Test]
    public static void A_grade_over_rest_mcp_and_the_command_line()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Mark(s);
        foreach (var bad in new object[] { new { phaseSeconds = 1 }, new { speed = 3 }, new { controls = 5 } }) Assert.Equal(400, s.Post(Api("grade"), bad).Status, JsonSerializer.Serialize(bad));
        var go = s.Post(Api("grade"), new { phaseSeconds = 10 });
        Assert.Equal(202, go.Status, go.Text);
        var r = Wait(s, "grade", Id(go.Json));
        Assert.True(r.GetProperty("run").GetProperty("grade").GetString() is "A" or "B" && r.GetProperty("rules").GetArrayLength() == 9 && r.GetProperty("cases").GetArrayLength() >= 1, r.ToString());
        Assert.Eventually(() => s.Get("/api/activity").Text.Contains("Started grading the program in slot 1") && s.Get("/api/activity").Text.Contains("Stability grading in slot 1 passed"), "in the activity feed");
        var c = McpStateTests.ConnectClient(s);
        try
        {
            var m = McpStateTests.CallTool(c, "stability_test", new() { ["slot"] = 1, ["test"] = "grade" });
            Assert.True(!m.IsError && m.Json.GetProperty("runs")[0].GetProperty("grade").GetString() is "A" or "B", m.Text);
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        var dir = Paths.TempData();
        try
        {
            var (program, report) = (Path.Combine(dir, "ports.smw"), Path.Combine(dir, "grade.json"));
            File.WriteAllText(program, ExpectPortRxTests.Program);
            (int Code, string Text) Run(params string[] args) { var o = new StringWriter(); return (StabilityCommand.Grade(args, o), o.ToString()); }
            var b = Run(program, "--report", report);
            Assert.True(b.Code == 0 && b.Text.Contains("Grade B") && b.Text.Contains("Nothing answers on CP4 COM/COM-01"), b.Text);
            Assert.Equal("B", JsonDocument.Parse(File.ReadAllText(report)).RootElement.GetProperty("run").GetProperty("grade").GetString(), "the report");
            Assert.Equal(1, Run(program, "--least", "A").Code, "not good enough");
            Assert.True(Run(program, "--least", "Z").Code == 2 && Run().Code == 2 && Run("--help").Code == 0, "mistakes");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Test]
    public static void Rights_slots_and_locks_are_kept()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Mark(s);
        using var viewer = Token(s, "read-only"); using var oper = Token(s, "operator"); using var other = Token(s, "operator", [2]); using var none = new SecClient(s);
        foreach (var kind in Kinds)
        {
            var api = Api(kind);
            Assert.Equal(401, none.Get(api).Status, "signed in only");
            Assert.Equal(200, viewer.Get(api).Status, "a viewer reads");
            foreach (var r in new[] { viewer.Post(api, new { }), viewer.Post(api + "/stop", new { }), other.Get(api), other.Post(api, new { }), other.Post(api + "/stop", new { }) }) Assert.Equal(403, r.Status, r.Text);
            Assert.True(oper.Post(api, new { }) is { Status: 403 } need && need.Text.Contains("Simulator"), "an operator can't stand in for devices");
        }
        var id = Id(s.Post(Api("soak"), new { days = 60 }).Json);
        Assert.Eventually(() => s.Get($"{Api("soak")}/{id}").Json.GetProperty("actionsDone").GetInt32() > 2, "it runs", 30_000);
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.True(Wait(s, "soak", id).GetProperty("run").GetProperty("message").GetString()!.Contains("locked"), "a lock ends it");
        foreach (var kind in Kinds) Assert.True(s.Post(Api(kind), new { }) is { Status: 409 } l && l.Text.Contains("locked"), "not even for the one who locked it");
        Assert.True(s.P.Slot(1).State == SlotState.Running, "the program runs again");
    }

    private static readonly string[] Kinds = ["soak", "grade"];

    [Test]
    public static void Mcp_starts_follows_and_stops_one()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var c = McpStateTests.ConnectClient(s);
        try
        {
            (bool IsError, string Text) Call(params (string, object?)[] a) { var d = a.ToDictionary(x => x.Item1, x => x.Item2); d["slot"] = 1; var r = McpStateTests.CallTool(c, "stability_test", d); return (r.IsError, r.Text); }
            Assert.True(Call(("action", "start")) is { IsError: true } no && no.Text.Contains("marked"), "the mark is asked for even without McpRequireTestSlot");
            Mark(s);
            var r = Call(("action", "start"), ("options", """{"days":0.1,"startAt":"2026-05-04T09:00:00","seed":3}"""), ("waitSeconds", 120));
            Assert.True(!r.IsError && r.Text.Contains("passed") && r.Text.Contains("Memory growth"), r.Text);
            Assert.True(Call(("action", "start"), ("options", "{\"dayz\":1}")).IsError && Call(("action", "dance")).IsError && Call(("test", "taste")).IsError && Call(("runId", "00000000")).IsError, "mistakes");
            Assert.True(!Call(("action", "start"), ("options", "{\"days\":60}"), ("waitSeconds", 0)).IsError && !Call(("action", "stop")).IsError, "stopped");
            Assert.Eventually(() => Call() is { IsError: false } n && n.Text.Contains("Someone stopped it"), "over", 30_000);
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void The_command_line_soaks_a_program()
    {
        var dir = Paths.TempData();
        try
        {
            (int Code, string Text) Run(params string[] args) { var o = new StringWriter(); return (StabilityCommand.Soak(args, o), o.ToString()); }
            var (scenario, report) = (Path.Combine(dir, "s.json"), Path.Combine(dir, "report.json"));
            File.WriteAllText(scenario, (new SoakScenario { StartAt = new DateTime(2026, 5, 4, 9, 0, 0), ActionsPerHour = 30, Rules = ["never source1_fb && source2_fb"] }).Write());
            var ok = Run(Smw, "--scenario", scenario, "--days", "0.2", "--seed", "3", "--report", report);
            Assert.True(ok.Code == 0 && ok.Text.Contains("PASSED") && ok.Text.Contains("Memory growth"), ok.Text);
            Assert.True(JsonDocument.Parse(File.ReadAllText(report)).RootElement.GetProperty("samples").GetArrayLength() >= 20, "the report");
            File.WriteAllText(scenario, (new SoakScenario { StartAt = new DateTime(2026, 5, 4, 9, 0, 0), Rules = ["never source2_fb && toggle_fb"] }).Write());
            var bad = Run(Smw, "--scenario", scenario, "--days", "0.2", "--seed", "3");
            Assert.True(bad.Code == 1 && bad.Text.Contains("OVER Faults") && bad.Text.Contains("Broke the rule"), bad.Text);
            Assert.True(Run().Code == 2 && Run(Smw, "--days", "x").Code == 2 && Run("nope.smw").Code == 2 && Run(Smw, "--bogus").Code == 2 && Run("--help").Code == 0, "mistakes");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
