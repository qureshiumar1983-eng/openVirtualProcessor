using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core.Scripting;

namespace OpenVP.Tests;

/// <summary>Scripts over REST and MCP against a real server: who may save and run, slots, locks, test slots, export and the tools.</summary>
public static class ScriptApiTests
{
    private const string Api = "/api/slots/1/scripts";
    private const string Press = """{"name":"Press it","vars":{"n":1},"steps":[{"for":"i","from":1,"to":"${n}","do":[{"press":"toggle_press"}]},{"log":"pressed ${n}"}]}""";
    private const string Long = """{"name":"Long","steps":[{"wait":60000}],"teardown":[{"set":"volume_level","value":9}]}""";

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null)
    {
        var r = s.Post("/api/tokens", new { name = scope + (slots == null ? "" : " limited"), scope, slots });
        Assert.Equal(200, r.Status, "token: " + r.Text);
        return new SecClient(s, r.Json.GetProperty("token").GetString());
    }

    private static string S(JsonElement j, string key) => j.GetProperty(key).ToString();

    [Test]
    public static void Save_run_follow_stop_and_delete_over_rest()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var bad = s.Post(Api, new { source = """{"name":"x","steps":[{"click":"a"}]}""" });
        Assert.True(bad.Status == 400 && S(bad.Json.GetProperty("problems")[0], "where") == "step 1", "a mistake, with its place: " + bad.Text);
        var check = s.Post(Api + "/check", new { source = Press.Replace("toggle_press", "nope") });
        Assert.True(check.Status == 200 && check.Json.GetProperty("valid").GetBoolean() && check.Json.GetProperty("warnings").EnumerateArray().Any(w => w.GetString()!.Contains("nope")) && check.Json.GetProperty("warnings").EnumerateArray().Any(w => w.GetString()!.Contains("live")), "checked against the program: " + check.Text);
        Assert.True(!s.Post(Api + "/check", new { source = "{" }).Json.GetProperty("valid").GetBoolean() && s.Post(Api + "/check", new { source = 5 }).Status == 400 && s.Post(Api, new { }).Status == 400, "nonsense");

        var saved = s.Post(Api, new { source = Press });
        Assert.Equal(200, saved.Status, saved.Text);
        var id = S(saved.Json.GetProperty("script"), "id");
        Assert.Equal(400, s.Post(Api, new { source = Press }).Status, "the name is taken");
        Assert.Equal(200, s.Put($"{Api}/{id}", new { source = Press.Replace("pressed", "done"), expectedVersion = 1 }).Status, "changed");
        Assert.Equal(409, s.Put($"{Api}/{id}", new { source = Press, expectedVersion = 1 }).Status, "an old page can't overwrite it");
        Assert.True(S(s.Get($"{Api}/{id}?version=1").Json, "source").Contains("pressed") && S(s.Get($"{Api}/{id}").Json, "version") == "2" && s.Get($"{Api}/{id}?version=7").Status == 404 && s.Get(Api + "/0123456789").Status == 404, "both versions");

        var run = s.Post($"{Api}/{id}/run", new { vars = new { n = 2 } });
        Assert.True(run.Status is 200 or 202, run.Text);
        var runId = S(run.Json.GetProperty("run"), "id");
        JsonElement last = default;
        Assert.Eventually(() => S((last = s.Get($"{Api}/runs/{runId}").Json).GetProperty("run"), "status") == "done", "it ran", 10_000);
        Assert.True(last.GetProperty("lines").EnumerateArray().Any(l => S(l, "text") == "done 2") && S(last.GetProperty("vars"), "n") == "2", last.ToString());
        Assert.Equal(400, s.Post($"{Api}/{id}/run", new { vars = new { ghost = 2 } }).Status, "an unknown variable");
        Assert.Equal(400, s.Post($"{Api}/{id}/run", new { vars = new { n = new[] { 1 } } }).Status, "a silly value");

        Assert.Equal(202, s.Post(Api + "/run", new { source = Long }).Status, "one that isn't saved");
        Assert.Equal(409, s.Post($"{Api}/{id}/run").Status, "one at a time");
        Assert.True(S(s.Get(Api).Json, "running").Length > 0 && s.Post(Api + "/stop").Status == 200, "stopping");
        Assert.Eventually(() => s.Get(Api).Json.GetProperty("running").ValueKind == JsonValueKind.Null, "stopped");
        Assert.True(S(s.Get(Api).Json.GetProperty("runs")[0], "message").Contains("Stopped by") && s.Post(Api + "/stop").Status == 409, "says who");
        Assert.Equal(409, s.Post("/api/slots/2/scripts/run", new { source = Long }).Status, "no program there");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("script.save") && feed.Contains("script.run") && feed.Contains("Press it"), "in the activity feed");
        Assert.True(s.Delete($"{Api}/{id}").Status == 200 && s.Delete($"{Api}/{id}").Status == 404, "deleted");
    }

    [Test]
    public static void Rights_slots_and_locks_are_kept()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var viewer = Token(s, "read-only"); using var oper = Token(s, "operator"); using var other = Token(s, "operator", [2]); using var none = new SecClient(s);
        var replay = """{"name":"Replay it","functions":{"never":[{"injectFault":"x","kind":"offline"},{"replay":"abc"}]},"steps":[{"wait":1}]}""";
        var id = S(s.Post(Api, new { source = replay }).Json.GetProperty("script"), "id");
        Assert.Equal(401, none.Get(Api).Status, "signed in only");
        Assert.True(viewer.Get($"{Api}/{id}").Status == 200 && viewer.Post(Api + "/check", new { source = Press }).Status == 200, "a viewer reads and checks");
        foreach (var r in new[] { viewer.Post(Api, new { source = Press }), viewer.Post(Api + "/run", new { source = Press }), viewer.Post($"{Api}/{id}/run", new { }), viewer.Post(Api + "/stop", new { }), viewer.Delete($"{Api}/{id}") }) Assert.Equal(403, r.Status, "and no more");
        foreach (var r in new[] { other.Get(Api), other.Get($"{Api}/{id}"), other.Post(Api + "/run", new { source = Press }), other.Post(Api + "/check", new { source = Press }) }) Assert.Equal(403, r.Status, "another slot stays closed");

        foreach (var r in new[] { oper.Post(Api + "/run", new { source = replay }), oper.Post($"{Api}/{id}/run", new { }), oper.Post(Api, new { source = replay.Replace("Replay it", "Mine") }) })
            Assert.True(r.Status == 403 && r.Text.Contains("Recording"), "a step that is never reached counts too: " + r.Text);
        Assert.True(oper.Put($"{Api}/{id}", new { source = Press }).Status == 403 && oper.Delete($"{Api}/{id}").Status == 403, "nor can it be swapped for something harmless");
        Assert.Equal(200, oper.Post(Api, new { source = Press }).Status, "an operator saves what it may do");

        // A lock stops a run that is going on, and new ones; reading goes on.
        Assert.Equal(202, oper.Post(Api + "/run", new { source = Long }).Status, "running");
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.Eventually(() => s.Get(Api).Json.GetProperty("running").ValueKind == JsonValueKind.Null, "the lock stopped it");
        var last = s.Get(Api).Json.GetProperty("runs")[0];
        Assert.True(S(last, "status") == "stopped" && S(last, "message").Contains("locked"), last.ToString());
        Assert.Equal(423, oper.Post(Api + "/run", new { source = Press }).Status, "locked out");
        Assert.Equal(200, viewer.Get(Api).Status, "still readable");
    }

    [Test]
    public static void Scripts_travel_with_an_export()
    {
        using var s = new OpsTestServer(); using var t = new OpsTestServer();
        s.LoadSample(1);
        s.Post(Api, new { source = Press });
        var res = s.Http.PostAsync(s.Url + "/api/export", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        var file = Path.Combine(s.Dir, "x.zip");
        File.WriteAllBytes(file, res.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        var imp = t.Upload("/api/import", file);
        Assert.Equal(200, imp.Status, "import: " + imp.Text);
        Assert.Equal("Press it", S(t.Get(Api).Json.GetProperty("scripts")[0], "name"), "it came along");
    }

    // ------------------------------------------------------------------ MCP

    private static McpClient Connect(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool Error, string Text, JsonElement Json) Call(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    [Test]
    public static void Mcp_saves_runs_follows_and_stops_scripts()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var c = Connect(s, s.Key);
        try
        {
            var check = Call(c, "save_script", new() { ["slot"] = 1, ["script"] = Press, ["checkOnly"] = true });
            Assert.True(!check.Error && check.Json.GetProperty("valid").GetBoolean() && s.Get(Api).Json.GetProperty("scripts").GetArrayLength() == 0, "only checked: " + check.Text);
            var bad = Call(c, "save_script", new() { ["slot"] = 1, ["script"] = """{"name":"x","steps":[{"click":"a"}]}""" });
            Assert.True(bad.Error && bad.Text.Contains("step 1: Unknown step"), bad.Text);
            var id = S(Call(c, "save_script", new() { ["slot"] = 1, ["script"] = Press }).Json.GetProperty("script"), "id");
            Assert.Equal("2", S(Call(c, "save_script", new() { ["slot"] = 1, ["id"] = id, ["script"] = Press.Replace("pressed", "did") }).Json.GetProperty("script"), "version"), "a new version");
            Assert.True(Call(c, "list_scripts", new() { ["slot"] = 1 }).Text.Contains(id) && S(Call(c, "list_scripts", new() { ["slot"] = 1, ["scriptId"] = id, ["version"] = 1 }).Json, "source").Contains("pressed"), "listed, with its text");
            var run = Call(c, "run_script", new() { ["slot"] = 1, ["scriptId"] = id, ["vars"] = """{"n":3}""" });
            Assert.True(!run.Error && S(run.Json.GetProperty("run"), "status") == "done" && run.Text.Contains("did 3"), run.Text);
            Assert.True(Call(c, "run_script", new() { ["slot"] = 1 }).Error && Call(c, "run_script", new() { ["slot"] = 1, ["scriptId"] = "nope" }).Error && Call(c, "run_script", new() { ["slot"] = 1, ["scriptId"] = id, ["vars"] = "{" }).Error, "mistakes");

            var on = Call(c, "run_script", new() { ["slot"] = 1, ["script"] = Long, ["waitSeconds"] = 0 });
            Assert.Equal("running", S(on.Json.GetProperty("run"), "status"), on.Text);
            Assert.Equal("running", S(Call(c, "script_status", new() { ["slot"] = 1 }).Json.GetProperty("run"), "status"), "followed");
            var stopped = Call(c, "script_status", new() { ["slot"] = 1, ["action"] = "stop" });
            Assert.True(S(stopped.Json.GetProperty("run"), "status") == "stopped" && stopped.Text.Contains("(MCP)"), stopped.Text);
            Assert.True(Call(c, "script_status", new() { ["slot"] = 1, ["action"] = "stop" }).Error, "nothing to stop");
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void Mcp_keeps_to_test_slots_and_permissions()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var c = Connect(s, s.Key);
        var token = s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!;
        var ro = Connect(s, token);
        try
        {
            foreach (var (tool, args) in new (string, Dictionary<string, object?>)[] { ("save_script", new() { ["slot"] = 1, ["script"] = Press }), ("run_script", new() { ["slot"] = 1, ["script"] = Press }) })
            {
                var r = Call(c, tool, args);
                Assert.True(r.Error && r.Text.Contains("isn't marked for AI testing"), tool + ": " + r.Text);
                Assert.True(Call(ro, tool, args) is { Error: true } no && no.Text.Contains("Signal"), tool + " needs more than reading");
            }
            Assert.True(!Call(ro, "list_scripts", new() { ["slot"] = 1 }).Error, "reading works");

            // Taking the mark away stops a run that is going on.
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            var run = Call(c, "run_script", new() { ["slot"] = 1, ["script"] = """{"name":"x","steps":[{"for":"i","from":1,"to":1000,"do":[{"wait":20}]}]}""", ["waitSeconds"] = 0 });
            Assert.True(!run.Error, run.Text);
            s.Put("/api/slots/1/settings", new { mcpTesting = false });
            Assert.Eventually(() => S(Call(ro, "script_status", new() { ["slot"] = 1 }).Json.GetProperty("run"), "status") == ScriptStatus.Stopped, "it stopped", 8000);
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); ro.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
