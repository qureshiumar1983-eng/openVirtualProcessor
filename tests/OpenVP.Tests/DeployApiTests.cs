using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>Staged deploys between real servers in this process: REST, permissions and the MCP tools.</summary>
public static class DeployApiTests
{
    private const string Good = """{"name":"x","tests":[{"name":"toggles","steps":[{"press":"toggle_press","holdMs":10,"settleMs":10},{"expect":"toggle_press","value":false}]}]}""";
    private const string Bad = """{"name":"x","tests":[{"name":"impossible","steps":[{"expect":"toggle_press","value":true,"timeoutMs":20}]}]}""";

    private static string Sample => File.ReadAllText(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"), System.Text.Encoding.Latin1);
    private static string Token(OpsTestServer s, string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + Guid.NewGuid().ToString("N")[..4], scope, slots }).Json.GetProperty("token").GetString()!;
    private static string Target(OpsTestServer a, OpsTestServer b, string name, string? key = null) => a.Post("/api/targets", new { name, url = b.Url, key = key ?? Token(b, "programmer") }).Json.GetProperty("id").GetString()!;
    private static void Check(OpsTestServer s, string suite, int slot = 1) => Assert.Equal(200, s.Post($"/api/slots/{slot}/checks", new { name = "Morning", suite }).Status, "check saved");
    private static string? Current(OpsTestServer s, int slot = 1) => s.Get($"/api/slots/{slot}/versions").Json.GetProperty("current").GetString();
    private static JsonElement Until(OpsTestServer a, string id, string state)
    {
        JsonElement j = default;
        Assert.Eventually(() => (j = a.Get("/api/deploys/" + id).Json).GetProperty("state").GetString() == state, "the deploy is " + state, 60000);
        return j;
    }

    [Test]
    public static void A_deploy_tests_each_room_goes_back_on_red_and_asks_on_amber()
    {
        using var a = new OpsTestServer(); using var b = new OpsTestServer(); using var c = new OpsTestServer();
        b.LoadSample(1); b.LoadSample(2); c.LoadSample(1);
        a.LoadSample(1, "NewProgram.smw", Sample + "\r\n");
        Check(b, Good); Check(b, Bad, 2);
        string old = Current(b, 2)!, fresh = Current(a)!;
        Assert.True(old != fresh, "two versions");
        string bid = Target(a, b, "B"), cid = Target(a, c, "C");
        object Body(object[] rooms, int idle = 0) => new { slot = 1, rooms, idleMinutes = idle };
        object bad = new { targetId = bid, slot = 2 }, good = new { targetId = bid, slot = 1 }, none = new { targetId = cid, slot = 1 };

        var plan = a.Post("/api/deploys/plan", Body([good, bad, none]));
        Assert.True(plan.Status == 200 && plan.Json.GetProperty("ready").GetBoolean() && plan.Text.Contains("no room check"), "plan: " + plan.Text);
        Assert.True(Current(b) != fresh, "a plan changes nothing");

        var r = a.Post("/api/deploys", Body([good, bad, none]));
        Assert.Equal(200, r.Status, r.Text);
        var d = Until(a, r.Json.GetProperty("id").GetString()!, "stopped");
        Assert.Equal("ok,went back,queued", string.Join(",", d.GetProperty("rooms").EnumerateArray().Select(x => x.GetProperty("state").GetString())), d.ToString());
        Assert.True(Current(b) == fresh && Current(b, 2) == old && Current(c) != fresh, "what is where");
        Assert.True(b.Get("/api/slots/2").Json.GetProperty("state").GetString() == "Running" && b.Get("/api/slots/2").Json.GetProperty("program").GetString() == "SampleProgram", "the old one runs again");
        Assert.True(a.Get("/api/activity").Text.Contains("went back") || a.Get("/api/activity").Text.Contains("is back on"), "in the activity feed");

        r = a.Post("/api/deploys", Body([none]));
        var id = r.Json.GetProperty("id").GetString()!;
        d = Until(a, id, "paused");
        Assert.True(d.GetProperty("rooms")[0].GetProperty("state").GetString() == "needs you" && Current(c) == fresh, d.ToString());
        Assert.Equal(400, a.Post($"/api/deploys/{id}/resume").Status, "a decision is needed");
        Assert.Equal(200, a.Post($"/api/deploys/{id}/resume", new { decision = "back" }).Status, "back");
        Until(a, id, "stopped");
        Assert.True(Current(c) != fresh && c.Get("/api/slots/1").Json.GetProperty("state").GetString() == "Running", "C is back");
    }

    [Test]
    public static void A_program_that_cant_load_goes_back()
    {
        using var a = new OpsTestServer(); using var b = new OpsTestServer();
        b.LoadSample(1); Check(b, Good);
        a.Upload("/api/slots/1/program", Path.Combine(Paths.RepoRoot, "README.md"), "Broken.smw");
        var old = Current(b);
        var r = a.Post("/api/deploys", new { slot = 1, rooms = new[] { new { targetId = Target(a, b, "B"), slot = 1 } }, idleMinutes = 0 });
        Assert.Equal(200, r.Status, r.Text);
        var d = Until(a, r.Json.GetProperty("id").GetString()!, "stopped");
        Assert.True(d.GetProperty("rooms")[0].GetProperty("state").GetString() == "went back" && Current(b) == old && b.Get("/api/slots/1").Json.GetProperty("state").GetString() == "Running", d.ToString());
    }

    [Test]
    public static void Who_may_deploy_and_what_the_targets_key_allows()
    {
        using var a = new OpsTestServer(); using var b = new OpsTestServer();
        a.LoadSample(1); b.LoadSample(1);
        var weak = Target(a, b, "Weak", Token(b, "operator")); var other = Target(a, b, "Limited", Token(b, "programmer", [2])); var wrong = Target(a, b, "Wrong", "nope");
        foreach (var t in new[] { weak, other, wrong })
        {
            var r = a.Post("/api/deploys", new { slot = 1, rooms = new[] { new { targetId = t, slot = 1 } } });
            Assert.True(r.Status == 409 && r.Json.GetProperty("plan").GetProperty("rooms")[0].GetProperty("problems").GetArrayLength() > 0, "refused by the target's rules: " + r.Text);
        }
        Assert.Equal(0, a.Get("/api/deploys").Json.GetProperty("deploys").GetArrayLength(), "nothing started");
        Assert.Equal(400, a.Post("/api/deploys", new { slot = 2, rooms = new[] { new { targetId = weak, slot = 1 } } }).Status, "no program");
        Assert.Equal(400, a.Post("/api/deploys", new { slot = 1, rooms = "x" }).Status, "a body that isn't right");
        Assert.Equal(404, a.Get("/api/deploys/0123456789").Status, "no such deploy");

        foreach (var (scope, slots, status) in new[] { ("operator", (int[]?)null, 403), ("programmer", null, 403), ("admin", [1], 403), ("admin", null, 200) })
        {
            using var c = new SecClient(a, Token(a, scope, slots));
            var r = c.Get("/api/deploys");
            Assert.Equal(status, r.Status, scope);
            Assert.True(!r.Text.Contains(b.Url), "no addresses for those who aren't Admin");
            foreach (var act in new[] { "", "/plan", "/x/pause", "/x/resume", "/x/cancel" }) if (status == 403) Assert.Equal(403, c.Post("/api/deploys" + act, new { slot = 1 }).Status, scope + act);
        }
    }

    [Test]
    public static void Mcp_plans_starts_and_leaves_decisions_to_a_person()
    {
        using var a = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true"); using var b = new OpsTestServer();
        a.LoadSample(1, "NewProgram.smw", Sample + "\r\n"); b.LoadSample(1);
        var room = Target(a, b, "B") + ":1";
        (bool Error, string Text, JsonElement Json) Call(string bearer, string tool, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(a.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
            try
            {
                var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
                var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(x => x.Text));
                JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
                return (r.IsError == true, text, j);
            }
            finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        Dictionary<string, object?> Args(string action) => new() { ["action"] = action, ["slot"] = 1, ["rooms"] = new[] { room }, ["idleMinutes"] = 0 };
        var prog = Token(a, "admin");
        Assert.True(Call(Token(a, "operator"), "deploy_program", Args("start")).Text.Contains("Admin") && Call(Token(a, "admin", [1]), "get_deploys", new()).Text.Contains("limited to some slots"), "who may");
        var p = Call(prog, "deploy_program", Args("plan"));
        Assert.True(!p.Error && p.Text.Contains("Allow AI testing"), "the plan says the room isn't for testing: " + p.Text);
        Assert.True(Call(prog, "deploy_program", Args("start")) is { Error: true } no && no.Text.Contains("Allow AI testing"), "and it isn't started");
        Assert.Equal(200, b.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "marked on the target");
        var s = Call(prog, "deploy_program", Args("start"));
        Assert.True(!s.Error, s.Text);
        var id = s.Json.GetProperty("id").GetString()!;
        Until(a, id, "paused");
        Assert.True(Call(prog, "get_deploys", new() { ["id"] = id }).Text.Contains("needs you"), "status");
        Assert.True(Call(prog, "deploy_program", new() { ["action"] = "resume", ["id"] = id }) is { Error: true } ask && ask.Text.Contains("Ask the user"), "a person decides");
        Assert.True(!Call(prog, "deploy_program", new() { ["action"] = "cancel", ["id"] = id }).Error && a.Get("/api/deploys/" + id).Json.GetProperty("state").GetString() == "cancelled", "cancel");
    }
}
