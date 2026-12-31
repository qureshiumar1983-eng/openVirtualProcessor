using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Random testing over REST, MCP and the command line: who may, where, and what comes back.</summary>
public static class FuzzApiTests
{
    private const string Api = "/api/slots/1/fuzz";
    private static readonly string Smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) =>
        new(s, s.Post("/api/tokens", new { name = scope + (slots == null ? "" : " limited"), scope, slots }).Json.GetProperty("token").GetString());

    private static JsonElement Wait(OpsTestServer s, string id)
    {
        JsonElement r = default;
        Assert.Eventually(() => (r = s.Get($"{Api}/{id}").Json).GetProperty("run").GetProperty("status").GetString() != "running", "the test ends", 60_000);
        return r;
    }

    private static void Mark(OpsTestServer s, bool on = true) => Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = on }).Status, "marked");

    [Test]
    public static void A_run_over_rest_gives_the_steps_and_a_suite()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var no = s.Post(Api, new { });
        Assert.True(no.Status == 409 && no.Text.Contains("marked as a test slot"), "not marked: " + no.Text);
        Assert.True(!s.Get(Api).Json.GetProperty("ready").GetBoolean() && s.Get(Api).Json.GetProperty("problems").GetArrayLength() == 1, "says why");
        Mark(s);
        Assert.True(s.Get(Api).Json.GetProperty("ready").GetBoolean(), "ready: " + s.Get(Api).Text);
        foreach (var bad in new object[] { new { actions = 0 }, new { actions = "many" }, new { rules = new[] { "sometimes A" } }, new { kinds = new[] { "smash" } }, new { maxSeconds = 1 } })
            Assert.Equal(400, s.Post(Api, bad).Status, "refused: " + JsonSerializer.Serialize(bad));

        var go = s.Post(Api, new { seed = 3, actions = 150, rules = new[] { "never source2_fb && toggle_fb" } });
        Assert.Equal(202, go.Status, go.Text);
        var id = go.Json.GetProperty("run").GetProperty("id").GetString()!;
        Assert.Equal(409, s.Post(Api, new { }).Status, "one at a time");
        var r = Wait(s, id);
        Assert.True(r.GetProperty("run").GetProperty("status").GetString() == "failed" && r.GetProperty("failure").GetProperty("steps").GetArrayLength() == 2, r.ToString());
        Assert.True(r.GetProperty("failure").GetProperty("suiteFails").GetBoolean(), "the suite shows it");
        var suite = s.Get($"{Api}/{id}/suite");
        Assert.True(suite.Status == 200 && TestSuite.Parse(suite.Text).Tests.Count == 1, suite.Text);
        Assert.True(s.Get(Api + "/00000000").Status == 404 && s.Get(Api + "/..%2Fslot").Status == 404 && s.Get(Api + "/00000000/suite").Status == 404, "no such run");
        Assert.True(s.Get("/api/activity").Text.Contains("Started a random test in slot 1") && s.Get("/api/activity").Text.Contains("Random test in slot 1 failed"), "in the activity feed");
        Assert.Equal(409, s.Post(Api + "/stop").Status, "nothing to stop");
        File.WriteAllText(Path.Combine(s.Dir, "program01", "fuzz", "deadbeef.json"), "{ not json");
        Assert.True(s.Get(Api).Json.GetProperty("runs").GetArrayLength() == 1 && s.Get(Api + "/deadbeef").Status == 404, "a broken file is no run");
    }

    [Test]
    public static void Rights_slots_and_locks_are_kept()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Mark(s);
        using var viewer = Token(s, "read-only"); using var oper = Token(s, "operator"); using var other = Token(s, "operator", [2]); using var none = new SecClient(s);
        Assert.Equal(401, none.Get(Api).Status, "signed in only");
        Assert.Equal(200, viewer.Get(Api).Status, "a viewer reads");
        foreach (var r in new[] { viewer.Post(Api, new { }), viewer.Post(Api + "/stop", new { }), other.Get(Api), other.Post(Api, new { }), other.Post(Api + "/stop", new { }) }) Assert.Equal(403, r.Status, r.Text);
        var need = oper.Post(Api, new { });
        Assert.True(need.Status == 403 && need.Text.Contains("Simulator"), "an operator can't stand in for devices: " + need.Text);

        var id = s.Post(Api, new { actions = 10_000 }).Json.GetProperty("run").GetProperty("id").GetString()!;
        Assert.Eventually(() => s.Get($"{Api}/{id}").Json.GetProperty("run").GetProperty("actionsDone").GetInt32() > 2, "it runs", 20_000);
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        var r1 = Wait(s, id).GetProperty("run");
        Assert.True(r1.GetProperty("status").GetString() == "stopped" && r1.GetProperty("message").GetString()!.Contains("locked"), r1.ToString());
        Assert.True(s.Post(Api, new { }) is { Status: 409 } l && l.Text.Contains("locked"), "not even for the one who locked it");
        Assert.True(s.P.Slot(1).State == SlotState.Running, "the program runs again");
    }

    [Test]
    public static void Mcp_starts_follows_and_stops_one()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var c = McpStateTests.ConnectClient(s);
        try
        {
            var no = McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "start" });
            Assert.True(no.IsError && no.Text.Contains("marked"), "the mark is asked for even without McpRequireTestSlot: " + no.Text);
            Mark(s);
            var r = McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "start", ["seed"] = 3, ["actions"] = 150, ["rules"] = "never source2_fb && toggle_fb\nnever source1_fb && source2_fb" });
            Assert.True(!r.IsError && r.Json.GetProperty("run").GetProperty("status").GetString() == "failed", r.Text);
            var suite = McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "suite" });
            Assert.True(TestSuite.Parse(suite.Json.GetProperty("suite").GetString()!).Tests.Count == 1, suite.Text);
            Assert.True(McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "start", ["rules"] = "nonsense" }).IsError && McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "dance" }).IsError, "mistakes");
            Assert.True(!McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "start", ["actions"] = 10_000, ["waitSeconds"] = 0 }).IsError, "going");
            Assert.True(!McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1, ["action"] = "stop" }).IsError, "stopped");
            Assert.Eventually(() => McpStateTests.CallTool(c, "random_test", new() { ["slot"] = 1 }) is { IsError: false } n && !n.Json.TryGetProperty("running", out _), "over", 20_000);
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void The_command_line_tests_a_program_and_says_how_to_repeat_it()
    {
        var dir = Paths.TempData();
        try
        {
            (int Code, string Text) Run(params string[] args) { var o = new StringWriter(); return (FuzzCommand.Run(args, o), o.ToString()); }
            var ok = Run(Smw, "--actions", "40", "--seed", "3", "--rule", "never source1_fb && source2_fb");
            Assert.True(ok.Code == 0 && ok.Text.Contains("PASSED"), ok.Text);
            var file = Path.Combine(dir, "found.openvp-test.json");
            var bad = Run(Smw, "--actions", "150", "--seed", "3", "--rule", "never source2_fb && toggle_fb", "--suite", file);
            Assert.True(bad.Code == 1 && bad.Text.Contains("--seed 3 --start-at ") && bad.Text.Contains("Press toggle_press"), bad.Text);
            var o2 = new StringWriter();
            Assert.Equal(1, TestCommand.Run([file, "--program", Smw], o2), "the suite fails on its own too: " + o2);

            // A SIMPL# program: its joins come from its code, and its panel is one of ours.
            var sharp = Run(Paths.SampleDll, "--actions", "150", "--seed", "3", "--rule", "never IPID03.in.a1 > 60000", "--suite", file);
            Assert.True(sharp.Code == 1 && sharp.Text.Contains("Set IPID03.out.a1 to") && !sharp.Text.Contains("didn't fail in the same place"), sharp.Text);
            Assert.True(Run().Code == 2 && Run(Smw, "--actions", "x").Code == 2 && Run("nope.smw").Code == 2 && Run(Smw, "--rule", "never ghost").Code == 2, "mistakes");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
