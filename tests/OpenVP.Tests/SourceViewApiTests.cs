using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>Looking into a running program over REST and MCP, against a real server.</summary>
public static class SourceViewApiTests
{
    private const string Objects = "/api/slots/1/objects", SetBy = "/api/slots/1/set-by";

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
            var r = client.CallToolAsync("inspect_program", JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value)).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void Rest_reads_objects_and_finds_the_line()
    {
        using var s = new OpsTestServer();
        Assert.Equal(409, s.Get(Objects).Status, "no program");
        s.P.LoadProgram(1, Paths.SampleDll);
        Assert.Equal("ControlSystem", s.Get(Objects).Json.GetProperty("children")[0].GetProperty("path").GetString(), "where to start");
        var cs = s.Get(Objects + "?path=ControlSystem");
        Assert.True(cs.Status == 200 && cs.Text.Contains("\"_beats\""), cs.Text);
        Assert.Equal(404, s.Get(Objects + "?path=ControlSystem/nope").Status, "not there");
        foreach (var bad in new object[] { new { }, new { signal = "" }, new { signal = 1 }, new { signal = "a", minutes = 0 }, new { signal = "a", minutes = "5" }, new[] { 1 } })
            Assert.Equal(400, s.Post(SetBy, bad).Status, JsonSerializer.Serialize(bad));
        Assert.Equal(200, s.Post(SetBy, new { signal = "IPID03.in.a1", minutes = 5 }).Status, "watch");
        s.P.Slot(1).FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)9);
        Assert.Eventually(() => s.Get(SetBy).Text.Contains("\"file\":\"ControlSystem.cs\""), "the file: " + s.Get(SetBy).Text);
        Assert.True(s.Get(SetBy).Json.GetProperty("cost").GetProperty("looked").GetInt32() == 1, "the cost");
        Assert.Equal(1, s.Delete(SetBy + "?signal=IPID03.in.a1").Json.GetProperty("removed").GetInt32(), "gone");
        Assert.True(s.Get("/api/activity?slot=1").Text.Contains("Started looking for the line"), "in the activity feed");

        // SIMPL Windows logic has symbols, not lines, and says so.
        s.LoadSample(1);
        Assert.Equal(409, s.Get(Objects).Status, "nothing to look into");
        s.Post(SetBy, new { signal = "toggle_fb" });
        s.Post("/api/slots/1/signals/toggle_press/pulse");
        Assert.Eventually(() => s.Get(SetBy).Text.Contains("\"by\":\"logic\""), "the symbol: " + s.Get(SetBy).Text);
        Assert.Equal(JsonValueKind.Null, s.Get(SetBy).Json.GetProperty("signals")[0].GetProperty("hits")[0].GetProperty("line").ValueKind, "no made-up line");
    }

    [Test]
    public static void Permissions_slots_and_mcp()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.P.LoadProgram(1, Paths.SampleDll);
        var body = new { signal = "IPID03.in.a1" };
        var two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });
        foreach (var t in new[] { Token(s, new { name = "v", scope = "read-only" }), Token(s, new { name = "o", scope = "operator" }), two })
        {
            Assert.Equal("403 403 403 403", $"{As(s, t, HttpMethod.Get, Objects)} {As(s, t, HttpMethod.Get, SetBy)} {As(s, t, HttpMethod.Post, SetBy, body)} {As(s, t, HttpMethod.Delete, SetBy)}", "not over REST");
            foreach (var a in new[] { "read", "who_set", "watch", "unwatch" }) Assert.True(Mcp(s, t, new { slot = 1, action = a, signal = "x" }).IsError, "nor over MCP: " + a);
        }
        var read = Mcp(s, s.Key, new { slot = 1, path = "ControlSystem" });
        Assert.True(!read.IsError && read.Text.Contains("_beats"), "reading changes nothing, so any slot: " + read.Text);
        Assert.True(Mcp(s, s.Key, new { slot = 1, action = "watch", body.signal }).Text.Contains("AI testing"), "looking for lines costs the program something: a test slot");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(!Mcp(s, s.Key, new { slot = 1, action = "watch", body.signal }).IsError, "now it may");
        s.P.Slot(1).FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)9);
        Assert.Eventually(() => Mcp(s, s.Key, new { slot = 1, action = "who_set" }).Text.Contains("ControlSystem.cs"), "the line");
        Assert.True(Mcp(s, s.Key, new { slot = 1, action = "break" }).IsError && Mcp(s, s.Key, new { slot = 1, path = "nope" }).IsError && Mcp(s, s.Key, new { slot = 1, action = "unwatch", signal = "nope" }).IsError, "mistakes are told");
        Assert.True(!Mcp(s, s.Key, new { slot = 1, action = "unwatch" }).IsError && !s.P.Slot(1).TraceWanted, "off");
    }
}
