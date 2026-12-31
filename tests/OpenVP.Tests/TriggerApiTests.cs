using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>Triggers over REST and MCP against a real server: rights, slots, a run from event to snapshot, export, and the tools.</summary>
public static class TriggerApiTests
{
    private const string Api = "/api/slots/1/triggers";
    private static object Crash(object then, bool enabled = true, string name = "On a crash") => new { name, enabled, when = new { type = "exception" }, then = new[] { then }, cooldownSeconds = 5 };
    private static readonly object Note = new { type = "note", text = "look at this" };

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) =>
        new(s, s.Post("/api/tokens", new { name = scope + (slots == null ? "" : " limited"), scope, slots }).Json.GetProperty("token").GetString());
    private static string S(JsonElement j, string key) => j.GetProperty(key).ToString();
    private static void Boom(OpsTestServer s) => s.P.Slot(1).ReportException("a handler", new InvalidOperationException("<b>boom</b>"));

    [Test]
    public static void Rest_saves_runs_and_deletes_and_keeps_rights()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var viewer = Token(s, "read-only"); using var oper = Token(s, "operator"); using var prog = Token(s, "programmer"); using var other = Token(s, "programmer", [2]); using var none = new SecClient(s);
        Assert.Equal(401, none.Get(Api).Status, "signed in only");
        foreach (var c in new[] { viewer, oper }) Assert.True(c.Get(Api).Status == 200 && c.Post(Api, Crash(Note)).Status == 403, "reading only");
        Assert.True(other.Get(Api).Status == 403 && other.Post(Api, Crash(Note)).Status == 403, "another slot stays closed");
        var saved = prog.Post(Api, Crash(new { type = "snapshot" }));
        Assert.Equal(200, saved.Status, saved.Text);
        var id = S(saved.Json, "id");
        Assert.True(viewer.Put($"{Api}/{id}", new { enabled = false }).Status == 403 && other.Delete($"{Api}/{id}").Status == 403, "nor change it");
        Assert.True(s.Post(Api, new { name = "x", nope = 1 }).Status == 400 && s.Put(Api + "/0123456789", new { enabled = false }).Status == 404 && s.Delete(Api + "/nope").Status == 404, "mistakes");
        Boom(s);
        Assert.Eventually(() => s.Get(Api).Json.GetProperty("history") is var h && h.GetArrayLength() == 1 && S(h[0], "outcome") == "done", "it ran", 10_000);
        Assert.True(s.Get("/api/slots/1/snapshots").Text.Contains("trigger"), "a snapshot");
        Assert.True(s.Get("/api/activity").Text is var feed && feed.Contains("trigger.save") && feed.Contains("trigger.run"), "in the feed");
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.True(prog.Put($"{Api}/{id}", new { enabled = false }).Status == 200, "off always works");
        Assert.True(prog.Delete($"{Api}/{id}").Status == 200 && s.Get(Api).Json.GetProperty("triggers").GetArrayLength() == 0, "deleted");
    }

    [Test]
    public static void Triggers_travel_with_an_export_and_scripts_wait_for_a_person()
    {
        using var s = new OpsTestServer(); using var t = new OpsTestServer();
        s.LoadSample(1);
        var script = S(s.Post("/api/slots/1/scripts", new { source = """{"name":"S","live":{},"steps":[{"press":"toggle_press"}]}""" }).Json.GetProperty("script"), "id");
        Assert.Equal(200, s.Person.Post(Api, Crash(new { type = "script", scriptId = script }, name: "Acts")).Status, "acts");
        Assert.Equal(200, s.Post(Api, Crash(Note, name: "Notes")).Status, "notes");
        var res = s.Http.PostAsync(s.Url + "/api/export", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        var file = Path.Combine(s.Dir, "x.zip");
        File.WriteAllBytes(file, res.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        Assert.Equal(200, t.Upload("/api/import", file).Status, "import");
        var list = t.Get(Api).Json.GetProperty("triggers");
        Assert.True(list.GetArrayLength() == 2 && S(list[0], "state") == "off" && S(list[0], "offReason").Contains("imported") && S(list[1], "state") == "on", list.ToString());
    }

    private static McpClient Connect(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool Error, string Text) Call(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
    }

    [Test]
    public static void Mcp_saves_and_lists_but_does_not_switch_on_what_acts()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var script = S(s.Post("/api/slots/1/scripts", new { source = """{"name":"S","live":{},"steps":[{"press":"toggle_press"}]}""" }).Json.GetProperty("script"), "id");
        var c = Connect(s, s.Key);
        var ro = Connect(s, s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!);
        Dictionary<string, object?> Save(object trigger, string? id = null) => new() { ["slot"] = 1, ["trigger"] = JsonSerializer.Serialize(trigger), ["id"] = id };
        try
        {
            Assert.True(Call(c, "save_trigger", Save(Crash(Note))) is { Error: true } no && no.Text.Contains("AI testing"), "test slots only");
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            Assert.True(Call(ro, "save_trigger", Save(Crash(Note))) is { Error: true } r && r.Text.Contains("Schedule"), "needs Schedule");
            Assert.True(Call(c, "save_trigger", Save(Crash(new { type = "script", scriptId = script }))) is { Error: true } p && p.Text.Contains("only a person"), "a person switches it on");
            var off = Call(c, "save_trigger", Save(Crash(new { type = "script", scriptId = script }, false)));
            Assert.True(!off.Error, off.Text);
            Assert.True(!Call(c, "save_trigger", Save(Crash(Note, name: "Noter"))).Error, "a note is fine");
            Boom(s);
            Assert.Eventually(() => Call(ro, "list_triggers", new() { ["slot"] = 1 }).Text.Contains("Wrote the note"), "listed with what happened", 10_000);
            Assert.True(Call(c, "save_trigger", new() { ["slot"] = 1, ["trigger"] = "{" }).Error && Call(c, "save_trigger", Save(new { enabled = false }, "0123456789")).Error, "mistakes");
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); ro.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
