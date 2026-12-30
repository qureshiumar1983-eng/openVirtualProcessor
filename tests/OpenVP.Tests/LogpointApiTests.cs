using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>Logpoints over REST and MCP, against a real server and program.</summary>
public static class LogpointApiTests
{
    private const string Url = "/api/slots/1/logpoints";

    private static string Token(OpsTestServer s, object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;

    private static int As(OpsTestServer s, string token, HttpMethod m, string path, object? body = null)
    {
        var req = new HttpRequestMessage(m, s.Url + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var r = s.Http.Send(req);
        return (int)r.StatusCode;
    }

    private static (bool IsError, string Text) Mcp(OpsTestServer s, string bearer, object args)
    {
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
        })).GetAwaiter().GetResult();
        try
        {
            var r = client.CallToolAsync("logpoints", JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value)).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static bool Logged(OpsTestServer s, string text) => s.P.RecentLog(1, 500).Any(l => l.Message == text);

    [Test]
    public static void Rest_adds_changes_and_removes()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var add = s.Post(Url, new { on = "signal", target = "toggle_press", text = "pressed, fb was {toggle_fb}", minutes = 5 });
        Assert.True(add.Status == 200 && add.Json.GetProperty("problem").ValueKind == JsonValueKind.Null, add.Text);
        var id = add.Json.GetProperty("id").GetString()!;

        // The symbol behind the feedback, found by the signal it drives.
        var sym = s.Get(Url + "/targets?on=symbol&search=toggle_fb").Json.GetProperty("targets").EnumerateArray().First(t => t.GetProperty("label").GetString()!.Contains("→ ") && t.GetProperty("label").GetString()!.Contains("toggle_fb"));
        Assert.Equal(200, s.Post(Url, new { on = "symbol", target = sym.GetProperty("target").GetString(), name = "tgl" }).Status, "a symbol");
        s.Post("/api/slots/1/signals/toggle_press/pulse");
        Assert.Eventually(() => Logged(s, "Logpoint pressed, fb was 0") && Logged(s, "Logpoint tgl: toggle_fb = 1"), "both wrote: " + string.Join("|", s.P.RecentLog(1, 50).Select(l => l.Message)));

        var off = s.Put($"{Url}/{id}", new { enabled = false });
        Assert.True(off.Status == 200 && off.Json.GetProperty("text").GetString() == "pressed, fb was {toggle_fb}" && off.Json.GetProperty("until").ValueKind == JsonValueKind.Null, "only that changed: " + off.Text);
        foreach (var bad in new object[] { new { on = "x", target = "a" }, new { target = "" }, new { target = "a", minutes = "5" }, new { target = "a", minutes = 1.5 }, new { target = "a", text = "{" }, new[] { 1 } })
            Assert.Equal(400, s.Post(Url, bad).Status, JsonSerializer.Serialize(bad));
        Assert.Equal(400, s.Put($"{Url}/{id}", new { minutes = 0 }).Status, "bad change");
        Assert.Equal(400, s.Get(Url + "/targets?on=nope").Status, "bad search");
        Assert.Equal(404, s.Put(Url + "/nope", new { enabled = false }).Status, "unknown");
        Assert.Equal(404, s.Delete(Url + "/nope").Status, "unknown");
        Assert.Equal(200, s.Delete($"{Url}/{id}").Status, "one");
        Assert.Equal(1, s.Delete(Url).Json.GetProperty("removed").GetInt32(), "the rest");
        Assert.True(s.Get("/api/activity?slot=1").Text.Contains("Added a logpoint in slot 1"), "in the activity feed");
    }

    [Test]
    public static void Permissions_slots_and_mcp()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var body = new { target = "toggle_press" };
        var view = Token(s, new { name = "v", scope = "read-only" });
        var op = Token(s, new { name = "o", scope = "operator" });
        var two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });
        foreach (var t in new[] { view, op })
        {
            Assert.Equal(200, As(s, t, HttpMethod.Get, Url), "anyone who sees the slot may look");
            Assert.Equal(403, As(s, t, HttpMethod.Post, Url, body), "not add");
            Assert.Equal(403, As(s, t, HttpMethod.Put, Url + "/x", body), "not change");
            Assert.Equal(403, As(s, t, HttpMethod.Delete, Url), "not remove");
            Assert.True(Mcp(s, t, new { slot = 1, action = "add", target = "toggle_press" }).Text.Contains("Debug permission"), "nor over MCP");
        }
        foreach (var path in new[] { Url, Url + "/targets" }) Assert.Equal(403, As(s, two, HttpMethod.Get, path), "not another slot");
        Assert.Equal(403, As(s, two, HttpMethod.Post, Url, body), "nor add there");
        Assert.True(Mcp(s, two, new { slot = 1 }).IsError && Mcp(s, two, new { slot = 1, action = "find" }).IsError, "nor over MCP");

        Assert.True(Mcp(s, s.Key, new { slot = 1, action = "add", target = "toggle_press" }).Text.Contains("AI testing"), "needs a test slot");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        var add = Mcp(s, s.Key, new { slot = 1, action = "add", on = "expression", target = "toggle_press=1", text = "from mcp {toggle_press}", minutes = 5 });
        Assert.True(!add.IsError, add.Text);
        s.Post("/api/slots/1/signals/toggle_press/pulse");
        Assert.Eventually(() => Logged(s, "Logpoint from mcp 1"), "it writes");
        Assert.True(Mcp(s, s.Key, new { slot = 1 }).Text.Contains("from mcp 1"), "the list shows the last line");
        Assert.True(Mcp(s, s.Key, new { slot = 1, action = "find", on = "signal", search = "toggle" }).Text.Contains("toggle_fb"), "find");
        Assert.True(Mcp(s, s.Key, new { slot = 1, action = "add", target = "a", text = "{" }).IsError && Mcp(s, s.Key, new { slot = 1, action = "remove", id = "nope" }).IsError, "mistakes are told");
        var id = JsonDocument.Parse(add.Text).RootElement.GetProperty("added").GetProperty("id").GetString();
        Assert.True(!Mcp(s, s.Key, new { slot = 1, action = "remove", id }).IsError && s.Get(Url).Json.GetProperty("logpoints").GetArrayLength() == 0, "removed");
    }
}
