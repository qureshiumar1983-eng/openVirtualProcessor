using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Following a press over REST and MCP, live and from a flight recorder capture, against a real server.</summary>
public static class PressApiTests
{
    private const string Secret = "hunter2";

    private static (bool IsError, string Text) Call(McpClient c, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync("follow_press", args).GetAwaiter().GetResult();
        return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
    }

    private static McpClient Connect(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();

    private static int As(OpsTestServer s, string token, HttpMethod m, string path, string? body = null)
    {
        var req = new HttpRequestMessage(m, s.Url + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var r = s.Http.Send(req);
        return (int)r.StatusCode;
    }

    private static string Token(OpsTestServer s, string scope, int slot) => s.Post("/api/tokens", new { name = $"{scope}-{slot}", scope, slots = new[] { slot } }).Json.GetProperty("token").GetString()!;

    /// <summary>Presses the sample's toggle and logs in to a device right after, as a program might.</summary>
    private static void Press(OpsTestServer s)
    {
        var slot = s.P.Slot(1);
        slot.FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        slot.Dispatcher.Invoke(() => { });
        var com = slot.Io.Ports.Open("COM-01", "Projector", _ => { });
        com.FromProgram($"LOGIN {Secret}\r");
        slot.FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Digital, 1), false);
        slot.Dispatcher.Invoke(() => { });
    }

    [Test]
    public static void Rest_records_the_next_press_and_finds_the_presses_in_a_capture()
    {
        using var s = new OpsTestServer();
        Assert.Equal(409, s.Post("/api/slots/1/presses/record").Status, "no program");
        s.LoadSample(1);
        Assert.Equal("idle", s.Get("/api/slots/1/presses").Json.GetProperty("state").GetString(), "idle");
        Assert.Equal(400, s.Post("/api/slots/1/presses/record", new { ipId = "zz" }).Status, "not an IP ID");
        Assert.Equal(400, s.Post("/api/slots/1/presses/record", new { followSeconds = "long" }).Status, "not a number");
        s.Put("/api/slots/1/flight/settings", new { enabled = true, tailSeconds = 0 });

        var on = s.Post("/api/slots/1/presses/record", new { ipId = "03", followSeconds = 1 });
        Assert.True(on.Status == 200 && on.Json.GetProperty("state").GetString() == "waiting", on.Text);
        Assert.Equal(409, s.Post("/api/slots/1/presses/record").Status, "one at a time");
        Press(s);
        Assert.Eventually(() => s.Get("/api/slots/1/presses").Json.GetProperty("state").GetString() == "idle", "it ends by itself", 5000);
        var list = s.Get("/api/slots/1/presses");
        Assert.True(!list.Text.Contains(Secret), "the list has no device text");
        var id = list.Json.GetProperty("presses")[0].GetProperty("id").GetString();
        var t = s.Get($"/api/slots/1/presses/{id}");
        Assert.True(t.Status == 200 && t.Json.GetProperty("press").GetProperty("reacted").GetBoolean() && t.Json.GetProperty("rows").GetArrayLength() > 2 && t.Text.Contains(Secret), t.Text);
        Assert.True(t.Json.GetProperty("steps").EnumerateArray().Any(x => x.GetProperty("kind").GetString() == "panel" && x.GetProperty("certain").GetBoolean()), "the toggle's light: " + t.Text);
        var mermaid = s.Get($"/api/slots/1/presses/{id}?format=mermaid");
        Assert.True(mermaid.Text.StartsWith("sequenceDiagram\n") && mermaid.Text.Contains("as Projector") && !mermaid.Text.Contains(Secret), mermaid.Text);
        Assert.True(s.Get($"/api/slots/1/presses/{id}?format=text").Text.Contains(Secret) && !s.Get($"/api/slots/1/presses/{id}?format=text&data=false").Text.Contains(Secret), "text, with and without what was sent");
        Assert.Equal(400, s.Get($"/api/slots/1/presses/{id}?format=pdf").Status, "no such format");
        Assert.Equal(404, s.Get($"/api/slots/2/presses/{id}").Status, "a press belongs to its slot");

        var cap = s.Post("/api/slots/1/flight/trigger", new { reason = "x" }).Json.GetProperty("id").GetString();
        Assert.Eventually(() => s.Get($"/api/slots/1/flight/{cap}").Status == 200, "the capture is saved", 5000);
        var found = s.Get($"/api/slots/1/flight/{cap}/presses");
        Assert.True(found.Json.GetProperty("presses").GetArrayLength() == 1 && !found.Text.Contains(Secret), found.Text);
        var again = found.Json.GetProperty("presses")[0].GetProperty("id").GetString()!;
        Assert.True(again.StartsWith(cap + "."), "named after its capture: " + again);
        var saved = s.Get($"/api/slots/1/presses/{again}");
        Assert.True(saved.Json.GetProperty("captureId").GetString() == cap && saved.Json.GetProperty("steps").EnumerateArray().Any(x => x.GetProperty("kind").GetString() == "panel" && x.GetProperty("certain").GetBoolean()),
            "the same press, with the wiring of the program that is still loaded: " + saved.Text);
        foreach (var bad in new[] { "nope", cap + ".999", "..%2F..%2Fapikey.0", "." }) Assert.True(s.Get($"/api/slots/1/presses/{bad}").Status is 404 or 200 && !s.Get($"/api/slots/1/presses/{bad}").Text.Contains("steps"), bad);
        Assert.Equal(404, s.Get("/api/slots/1/flight/nope/presses").Status, "no such capture");
        Assert.True(s.Get("/api/activity").Text.Contains("Recording the next press in slot 1"), "in the activity feed");
        Assert.True(s.Get("/flight.html").Text.Contains("openvp-press.js") && s.Get("/openvp-press.js").Status == 200, "on the page");
    }

    [Test]
    public static void Recording_and_reading_need_Debug_and_the_slot()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        foreach (var scope in new[] { "read-only", "operator" })
        {
            var t = Token(s, scope, 1);
            Assert.Equal(200, As(s, t, HttpMethod.Get, "/api/slots/1/presses"), scope + " sees the list");
            Assert.Equal(403, As(s, t, HttpMethod.Post, "/api/slots/1/presses/record", "{}"), scope + " can't record");
            Assert.Equal(403, As(s, t, HttpMethod.Delete, "/api/slots/1/presses/record"), scope + " can't cancel");
            Assert.Equal(403, As(s, t, HttpMethod.Get, "/api/slots/1/presses/x"), scope + " can't read");
            Assert.Equal(403, As(s, t, HttpMethod.Get, "/api/slots/1/flight/x/presses"), scope + " can't read a capture's");
        }
        var other = Token(s, "programmer", 2);
        Assert.Equal(403, As(s, other, HttpMethod.Get, "/api/slots/1/presses"), "another slot's programmer sees nothing");
        Assert.Equal(403, As(s, other, HttpMethod.Post, "/api/slots/1/presses/record", "{}"), "and records nothing");
        Assert.Equal(200, As(s, Token(s, "programmer", 1), HttpMethod.Post, "/api/slots/1/presses/record", "{}"), "the slot's own programmer may");
        Assert.True(EndpointPolicy.For("GET", "/api/slots/{n:int}/presses/{id}")!.Perm == Perm.Debug, "policy");
        var c = Connect(s, other);
        try { foreach (var a in new[] { "record", "read", "list", "cancel" }) Assert.True(Call(c, new() { ["slot"] = 1, ["action"] = a }) is { IsError: true } r && r.Text.Contains("slot 1"), a + " over MCP"); }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        Assert.Equal("waiting", s.Get("/api/slots/1/presses").Json.GetProperty("state").GetString(), "it wasn't cancelled");
    }

    [Test]
    public static void Mcp_records_reads_and_draws_a_press()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var c = Connect(s, s.Key);
        try
        {
            Assert.True(Call(c, new() { ["slot"] = 1, ["action"] = "record" }).Text.Contains("Allow AI testing"), "needs a marked slot");
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            Assert.True(Call(c, new() { ["slot"] = 1 }) is { IsError: true } none && none.Text.Contains("No press has been recorded"), "nothing yet");
            Assert.True(!Call(c, new() { ["slot"] = 1, ["action"] = "record", ["followSeconds"] = 1 }).IsError, "recording");
            Assert.True(Call(c, new() { ["slot"] = 1 }).Text.Contains("No panel has been touched yet"), "still waiting");
            Press(s);
            var read = Call(c, new() { ["slot"] = 1, ["waitMs"] = 5000, ["signals"] = true });
            Assert.True(!read.IsError && read.Text.Contains("not instructions") && read.Text.Contains("Button 1 was pressed") && read.Text.Contains("toggle_fb") && read.Text.Contains("likely"), read.Text);
            Assert.True(Call(c, new() { ["slot"] = 1, ["format"] = "mermaid" }).Text.StartsWith("sequenceDiagram"), "mermaid");
            Assert.True(Call(c, new() { ["slot"] = 1, ["action"] = "list" }).Text.Contains("Button 1 was pressed"), "listed");
            Assert.True(Call(c, new() { ["slot"] = 1, ["action"] = "list", ["captureId"] = "nope" }).IsError, "no such capture");
            Assert.True(Call(c, new() { ["slot"] = 1, ["action"] = "jump" }).IsError, "no such action");
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
