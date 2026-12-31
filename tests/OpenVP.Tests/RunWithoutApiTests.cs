using System.Net.Http.Headers;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>"Run without it" on a real server: REST, permissions, slot limits, locks, the slot's banner and the MCP tool.</summary>
public static class RunWithoutApiTests
{
    private const string Base = "/api/slots/1/run-without";
    private static readonly object Mode = new { device = "Projector <b>", kind = "tcp", target = "10.9.8.7:23", simulator = "profile:projector", guidance = "Use the side display", hours = 2, maxHours = 4 };

    private sealed class Conn(McpClient client) : IDisposable
    {
        public (bool IsError, string Text, JsonElement Json) Call(Dictionary<string, object?> args)
        {
            var r = client.CallToolAsync("run_without", args).GetAwaiter().GetResult();
            var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (r.IsError == true, text, j);
        }
        public void Dispose() { try { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static string Token(OpsTestServer s, object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
    private static void As(OpsTestServer s, string bearer) => s.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

    [Test]
    public static void A_mode_is_prepared_switched_on_seen_everywhere_and_ended()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var m = s.Post(Base, Mode);
        Assert.True(m.Status == 200 && m.Json.GetProperty("endWhenBack").GetBoolean() && m.Json.GetProperty("simulator").GetProperty("name").GetString() == "Generic projector", "prepared: " + m.Text);
        var id = m.Json.GetProperty("id").GetString()!;
        foreach (var (body, says) in new (object, string)[] { (new { device = "X" }, "does nothing"), (new { device = "X", simulator = "gone", kind = "com", target = "COM-01" }, "no such simulator"), (new { device = 5 }, "wrong type"), (new[] { 1 }, "JSON object") })
            Assert.True(s.Post(Base, body) is { Status: 400 } bad && bad.Text.Contains(says), "refused: " + says);
        var changed = s.Put($"{Base}/{id}", new { maxHours = 6 });
        Assert.True(changed.Status == 200 && changed.Json.GetProperty("maxHours").GetDouble() == 6 && changed.Json.GetProperty("guidance").GetString() == "Use the side display", "the rest stays: " + changed.Text);
        Assert.Equal(404, s.Put($"{Base}/nope", new { maxHours = 6 }).Status, "no such mode");

        Assert.True(s.Post($"{Base}/{id}/start", new { hours = 7 }) is { Status: 400 } l && l.Text.Contains("at most 6 hours"), "longer than approved");
        Assert.Equal(400, s.Post($"{Base}/{id}/start", new { hours = "long" }).Status, "not a number");
        var on = s.Post($"{Base}/{id}/start", new { why = "Lamp" });
        Assert.True(on.Status == 200, "on: " + on.Text);
        var wid = on.Json.GetProperty("id").GetString()!;
        Assert.True(s.Post($"{Base}/{id}/start") is { Status: 409 } two && two.Json.GetProperty("reason").GetString() == "taken", "never two");
        var slot = s.Get("/api/slots/1").Json.GetProperty("workarounds");
        Assert.True(slot.GetArrayLength() == 1 && slot[0].GetProperty("text").GetString()!.StartsWith("Running without the projector <b> until"), "the console's banner: " + slot);
        Assert.True(s.Get("/api/alerts").Json.GetProperty("active").EnumerateArray().Any(a => a.GetProperty("kind").GetString() == "workaround"), "the alert");
        Assert.True(s.Get("/api/slots/1/room-model/state").Text.Contains("Use the side display"), "the room's state");
        Assert.True(s.Get("/api/status/rooms").Json.GetProperty("rooms")[0].GetProperty("workaround").GetBoolean(), "the room status");
        Assert.True(s.Get("/api/slots/1/simulators").Json.GetProperty("simulators").GetArrayLength() == 0, "not one of the slot's simulators");
        Assert.Equal(200, s.Post($"/api/slots/1/workarounds/{wid}/extend", new { hours = 3 }).Status, "another end");
        Assert.Equal(400, s.Post($"/api/slots/1/workarounds/{wid}/extend").Status, "without hours");
        Assert.Equal(404, s.Post($"/api/slots/2/workarounds/{wid}/end").Status, "not in another slot");
        Assert.Equal(200, s.Post($"/api/slots/1/workarounds/{wid}/end").Status, "ended");
        Assert.Equal(404, s.Post($"/api/slots/1/workarounds/{wid}/end").Status, "once");
        Assert.Equal(0, s.Get(Base).Json.GetProperty("active").GetArrayLength(), "nothing is on");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("workaround.start") && feed.Contains("workaround.end") && feed.Contains("workaround.approve"), "in the activity feed");
        Assert.Equal(200, s.Delete($"{Base}/{id}").Status, "deleted");
        Assert.Equal(404, s.Delete($"{Base}/{id}").Status, "once");
    }

    [Test]
    public static void Permissions_slots_locks_and_the_MCP_tool()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var id = s.Post(Base, Mode).Json.GetProperty("id").GetString()!;
        string viewer = Token(s, new { name = "v", scope = "read-only" }), op = Token(s, new { name = "o", scope = "operator" }), two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });

        As(s, viewer);
        Assert.Equal(200, s.Get(Base).Status, "a viewer reads");
        Assert.True(s.Post(Base, Mode).Status == 403 && s.Post($"{Base}/{id}/start").Status == 403 && s.Post("/api/slots/1/workarounds/x/end").Status == 403 && s.Post("/api/slots/1/workarounds/x/extend").Status == 403, "and nothing else");
        As(s, op);
        Assert.True(s.Post(Base, Mode).Status == 403 && s.Put($"{Base}/{id}", new { maxHours = 300 }).Status == 403 && s.Delete($"{Base}/{id}").Status == 403, "an operator doesn't approve");
        var on = s.Post($"{Base}/{id}/start");
        Assert.True(on.Status == 200 && on.Json.GetProperty("by").GetString()!.Contains('o'), "but switches on: " + on.Text);
        var wid = on.Json.GetProperty("id").GetString()!;
        As(s, two);
        Assert.True(s.Get(Base) is { Status: 403 } hidden && !hidden.Text.Contains("Projector") && s.Post($"{Base}/{id}/start").Status == 403 && s.Post($"/api/slots/1/workarounds/{wid}/end").Status == 403, "another slot stays hidden");
        s.Http.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(401, s.Get(Base).Status, "signed out");
        As(s, s.Key);
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "gala" }).Status, "locked");
        As(s, op);
        Assert.Equal(423, s.Post($"/api/slots/1/workarounds/{wid}/end").Status, "not under a lock");
        As(s, s.Key);
        s.Delete("/api/slots/1/lock");

        using (var v = Connect(s, viewer))
        {
            Assert.True(v.Call(new() { ["slot"] = 1 }) is { IsError: false } l && l.Json.GetProperty("active").GetArrayLength() == 1, "a viewer lists");
            Assert.True(v.Call(new() { ["slot"] = 1, ["action"] = "end", ["id"] = wid }).Text.Contains("Operate"), "and doesn't end");
        }
        using (var t = Connect(s, two)) Assert.True(t.Call(new() { ["slot"] = 1 }) is { IsError: true } no && !no.Text.Contains("Projector"), "another slot stays hidden");
        using var c = Connect(s, s.Key);
        Assert.True(c.Call(new() { ["slot"] = 1, ["action"] = "end", ["id"] = wid }).Text.Contains("AI testing"), "only in a slot marked for it");
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "marked");
        Assert.True(!c.Call(new() { ["slot"] = 1, ["action"] = "end", ["id"] = wid }).IsError, "ends");
        Assert.True(c.Call(new() { ["slot"] = 1, ["action"] = "end", ["id"] = wid }).IsError, "once");
        var start = c.Call(new() { ["slot"] = 1, ["action"] = "start", ["id"] = id, ["hours"] = 1, ["why"] = "asked" });
        Assert.True(!start.IsError && start.Json.GetProperty("active")[0].GetProperty("by").GetString()!.EndsWith("(MCP)"), "starts: " + start.Text);
        Assert.True(c.Call(new() { ["slot"] = 1, ["action"] = "start", ["id"] = "nope" }).Text.Contains("no such mode") && c.Call(new() { ["slot"] = 1, ["action"] = "approve" }).IsError, "nothing else");
    }
}
