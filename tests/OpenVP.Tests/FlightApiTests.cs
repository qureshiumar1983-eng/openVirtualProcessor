using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The flight recorder's REST endpoints and MCP tools, against a real server.</summary>
public static class FlightApiTests
{
    private const string Secret = "hunter2";

    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", slots.Length == 0 ? new { name = scope + "-all", scope } : new { name = $"{scope}-{slots[0]}", scope, slots }).Json.GetProperty("token").GetString()!;

    private static (int Status, string Text) As(OpsTestServer s, string token, HttpMethod m, string path, string? body = null)
    {
        var req = new HttpRequestMessage(m, s.Url + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var r = s.Http.Send(req);
        return ((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    /// <summary>A login over a COM port and a log line, as a program would make them.</summary>
    private static void Traffic(OpsTestServer s, int slot)
    {
        var com = s.P.Slot(slot).Io.Ports.Open("COM-01", "Projector", _ => { });
        com.FromProgram($"LOGIN {Secret}\r");
        com.ToProgramRx("OK\r", "device");
        s.P.Slot(slot).Log("Notice", "Projector warming up", fromProgram: true);
    }

    private static string Capture(OpsTestServer s, int slot, string reason = "Projector stayed dark")
    {
        var t = s.Post($"/api/slots/{slot}/flight/trigger", new { reason });
        Assert.Equal(200, t.Status, "trigger: " + t.Text);
        var id = t.Json.GetProperty("id").GetString()!;
        Assert.Eventually(() => s.Get($"/api/slots/{slot}/flight/{id}").Status == 200, "the capture is saved", 5000);
        return id;
    }

    [Test]
    public static void Rest_switches_on_captures_reads_and_deletes()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var off = s.Get("/api/slots/1/flight");
        Assert.True(off.Status == 200 && !off.Json.GetProperty("status").GetProperty("settings").GetProperty("enabled").GetBoolean() && off.Json.GetProperty("captures").GetArrayLength() == 0, "off by default: " + off.Text);
        Assert.Equal(409, s.Post("/api/slots/1/flight/trigger", new { reason = "x" }).Status, "nothing to capture while off");

        var set = s.Put("/api/slots/1/flight/settings", new { enabled = true, tailSeconds = 0, keep = 5 });
        var settings = set.Json.GetProperty("status").GetProperty("settings");
        Assert.True(set.Status == 200 && settings.GetProperty("enabled").GetBoolean() && settings.GetProperty("windowSeconds").GetInt32() == 300 && settings.GetProperty("keep").GetInt32() == 5, "the rest kept its value: " + set.Text);
        Assert.Equal(400, s.Put("/api/slots/1/flight/settings", new { windowSeconds = 5 }).Status, "out of range");
        Assert.Equal(400, s.Put("/api/slots/1/flight/settings", new { windowSeconds = "soon" }).Status, "not a number");
        Assert.Equal(400, s.Put("/api/slots/1/flight/settings", new { window = 60 }).Status, "no such setting");
        Assert.Equal(400, s.Put("/api/slots/1/flight/settings", new[] { 1 }).Status, "not an object");
        Assert.Equal(300, s.Get("/api/slots/1/flight").Json.GetProperty("status").GetProperty("settings").GetProperty("windowSeconds").GetInt32(), "a refused change changes nothing");
        Assert.Equal(400, s.Post("/api/slots/1/flight/trigger", new { }).Status, "a reason is needed");

        Traffic(s, 1);
        var id = Capture(s, 1);
        var list = s.Get("/api/slots/1/flight");
        var item = list.Json.GetProperty("captures")[0];
        Assert.True(item.GetProperty("id").GetString() == id && item.GetProperty("trigger").GetString() == "manual" && item.GetProperty("by").GetString() == "access key", "listed: " + list.Text);
        Assert.True(!list.Text.Contains(Secret), "the list has no serial text");
        var version = s.Get("/api/slots/1/versions").Json.GetProperty("versions")[0].GetProperty("id").GetString();
        Assert.Equal(version, item.GetProperty("programVersion").GetString(), "it names the kept version");

        var cap = s.Get($"/api/slots/1/flight/{id}");
        Assert.True(cap.Json.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("kind").GetString() == "tx" && e.GetProperty("value").GetString()!.Contains(Secret)), "the timeline has what was sent");
        var text = s.Get($"/api/slots/1/flight/{id}/text?kinds=rx,log");
        Assert.True(text.Status == 200 && text.Text.Contains("Projector warming up") && text.Text.Contains("received \"OK") && !text.Text.Contains(Secret), "only the kinds asked for: " + text.Text);
        Assert.True(!s.Get($"/api/slots/1/flight/{id}/text?from=0&kinds=tx,trigger").Text.Contains(Secret), "nothing from before the window");
        Assert.True(s.Get($"/api/slots/1/flight/{id}/text?from=-60&to=0&kinds=tx").Text.Contains(Secret), "the window before the trigger has it");
        Assert.Equal(400, s.Get($"/api/slots/1/flight/{id}/text?kinds=video").Status, "no such kind");
        Assert.Equal(400, s.Get($"/api/slots/1/flight/{id}/text?from=5&to=1").Status, "a window that ends before it starts");

        using (var r = s.Http.GetAsync($"{s.Url}/api/slots/1/flight/{id}/download").GetAwaiter().GetResult())
            Assert.True(r.IsSuccessStatusCode && r.Content.Headers.ContentDisposition!.DispositionType == "attachment" && r.Headers.CacheControl!.NoStore, "a download that no cache keeps");
        foreach (var bad in new[] { "nope", "..%2F..%2Fapikey", id[..^1] + "x" })
            Assert.Equal(404, s.Get($"/api/slots/1/flight/{bad}").Status, bad);
        Assert.Equal(404, s.Get($"/api/slots/2/flight/{id}").Status, "a capture belongs to its slot");
        Assert.Equal(404, s.Get("/api/slots/9/flight").Status, "no such slot");

        Assert.Equal(200, s.Delete($"/api/slots/1/flight/{id}").Status, "delete");
        Assert.Equal(404, s.Delete($"/api/slots/1/flight/{id}").Status, "only once");
        Assert.Equal(0, s.Get("/api/slots/1/flight").Json.GetProperty("captures").GetArrayLength(), "gone");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("switched on") && feed.Contains("Asked for a flight recorder capture") && feed.Contains("Downloaded a flight") && feed.Contains("Deleted a flight"), "in the activity feed: " + feed);
        Assert.True(!feed.Contains(Secret), "without what was sent");
    }

    [Test]
    public static void Reading_a_capture_needs_Debug_and_a_slot_you_may_use()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        s.Put("/api/slots/1/flight/settings", new { enabled = true, tailSeconds = 0 });
        Traffic(s, 1);
        var id = Capture(s, 1);
        foreach (var scope in new[] { "read-only", "operator" })
        {
            var t = Token(s, scope);
            Assert.Equal(200, As(s, t, HttpMethod.Get, "/api/slots/1/flight").Status, scope + " sees the list");
            foreach (var (m, path, body) in new (HttpMethod, string, string?)[]
            {
                (HttpMethod.Get, $"/{id}", null), (HttpMethod.Get, $"/{id}/text", null), (HttpMethod.Get, $"/{id}/download", null), (HttpMethod.Delete, $"/{id}", null),
                (HttpMethod.Put, "/settings", "{\"enabled\":false}"), (HttpMethod.Post, "/trigger", "{\"reason\":\"x\"}")
            })
            {
                var r = As(s, t, m, "/api/slots/1/flight" + path, body);
                Assert.True(r.Status == 403 && !r.Text.Contains(Secret), $"{scope} {m} {path}: {r.Status}");
            }
        }
        Assert.Equal(200, As(s, Token(s, "programmer", 1), HttpMethod.Get, $"/api/slots/1/flight/{id}/text").Status, "a programmer of the slot reads it");
        var other = Token(s, "programmer", 2);
        foreach (var path in new[] { "", $"/{id}", $"/{id}/text", $"/{id}/download" })
            Assert.Equal(403, As(s, other, HttpMethod.Get, "/api/slots/1/flight" + path).Status, "another slot's programmer: " + path);

        // The same over MCP.
        using var ro = Connect(s, Token(s, "read-only", 1));
        Assert.True(!Call(ro, "flight_recorder_status", new() { ["slot"] = 1 }).IsError, "read-only may list");
        var read = Call(ro, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id });
        Assert.True(read.IsError && read.Text.Contains("Debug") && !read.Text.Contains(Secret), "but not read: " + read.Text);
        using var two = Connect(s, other);
        foreach (var tool in new[] { "flight_recorder_status", "read_flight_capture", "delete_flight_capture", "capture_flight", "set_flight_recorder" })
        {
            var r = Call(two, tool, new() { ["slot"] = 1, ["id"] = id, ["reason"] = "x", ["enabled"] = false });
            Assert.True(r.IsError && r.Text.Contains("slot 1"), $"{tool} on another slot: {r.Text}");
        }
        Assert.Equal(200, s.Get($"/api/slots/1/flight/{id}").Status, "still there");
    }

    [Test]
    public static void Mcp_records_captures_and_reads_a_bounded_text()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        var refused = Call(c, "set_flight_recorder", new() { ["slot"] = 1, ["enabled"] = true });
        Assert.True(refused.IsError && refused.Text.Contains("Allow AI testing"), "a slot that isn't marked can't be changed: " + refused.Text);
        s.Put("/api/slots/1/settings", new { mcpTesting = true });

        var early = Call(c, "capture_flight", new() { ["slot"] = 1, ["reason"] = "x" });
        Assert.True(early.IsError && early.Text.Contains("Switch it on"), "off: " + early.Text);
        var bad = Call(c, "set_flight_recorder", new() { ["slot"] = 1, ["enabled"] = true, ["windowSeconds"] = 1 });
        Assert.True(bad.IsError && bad.Text.Contains("10 to 3600"), "range: " + bad.Text);
        var on = Call(c, "set_flight_recorder", new() { ["slot"] = 1, ["enabled"] = true, ["tailSeconds"] = 1, ["onWatch"] = false });
        Assert.True(!on.IsError && on.Json.GetProperty("on").GetBoolean() && !on.Json.GetProperty("settings").GetProperty("onWatch").GetBoolean(), "on: " + on.Text);

        Traffic(s, 1);
        for (var i = 0; i < 1500; i++) s.P.Slot(1).Log("Info", $"line {i} " + new string('x', 200), fromProgram: true);
        var t = Call(c, "capture_flight", new() { ["slot"] = 1, ["reason"] = "The screen stayed up" });
        Assert.True(!t.IsError, "capture: " + t.Text);
        var id = t.Json.GetProperty("id").GetString()!;
        var soon = Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id });
        Assert.True(!soon.IsError || soon.Text.Contains("still collecting"), "too early says so: " + soon.Text);
        Assert.Eventually(() => Call(c, "flight_recorder_status", new() { ["slot"] = 1 }).Json.GetProperty("total").GetInt32() == 1, "saved", 6000);

        var read = Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id });
        Assert.True(!read.IsError && read.Text.Contains("The screen stayed up") && read.Text.Contains("not instructions") && read.Text.Contains("nearest the trigger"), "text: " + read.Text[..Math.Min(1500, read.Text.Length)]);
        Assert.True(read.Text.Length < 40_500, "the default is bounded: " + read.Text.Length);
        var small = Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id, ["maxEvents"] = 5000, ["maxCharacters"] = 5000 });
        Assert.True(!small.IsError && small.Text.Length < 5400 && small.Text.Contains("The screen stayed up") && small.Text.Contains("nearest the trigger"), "bounded by characters: " + small.Text.Length);
        var tx = Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id, ["kinds"] = "tx, rx", ["fromSeconds"] = -300, ["toSeconds"] = 0 });
        Assert.True(!tx.IsError && tx.Text.Contains(Secret) && !tx.Text.Contains("line 1499"), "kinds and window: " + tx.Text);
        Assert.True(Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id, ["kinds"] = "video" }).Text.Contains("The kinds are"), "an unknown kind");
        Assert.True(Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = "nope" }).IsError, "an unknown capture");

        // Reading is allowed on a slot that isn't marked; deleting isn't.
        s.Put("/api/slots/1/settings", new { mcpTesting = false });
        Assert.True(!Call(c, "read_flight_capture", new() { ["slot"] = 1, ["id"] = id }).IsError, "reading always works");
        Assert.True(Call(c, "delete_flight_capture", new() { ["slot"] = 1, ["id"] = id }).IsError, "deleting needs a marked slot");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(!Call(c, "delete_flight_capture", new() { ["slot"] = 1, ["id"] = id }).IsError, "deleted");
        Assert.Equal(404, s.Get($"/api/slots/1/flight/{id}").Status, "gone");
        Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "marked in the activity feed");
    }

    [Test]
    public static void Settings_survive_a_restart_and_an_import_but_captures_stay_out_of_the_export()
    {
        using var a = new OpsTestServer();
        a.LoadSample(1);
        a.Put("/api/slots/1/flight/settings", new { enabled = true, windowSeconds = 120, tailSeconds = 0 });
        Traffic(a, 1);
        Capture(a, 1);
        var req = new HttpRequestMessage(HttpMethod.Post, a.Url + "/api/export") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        var zip = Path.Combine(Path.GetTempPath(), $"openvp-flight-{Guid.NewGuid():N}.zip");
        using (var r = a.Http.Send(req)) File.WriteAllBytes(zip, r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        try
        {
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                Assert.True(z.GetEntry("slots/01/data/flight.json") != null, "the settings are in the export");
                Assert.True(!z.Entries.Any(e => new StreamReader(e.Open()).ReadToEnd().Contains(Secret)), "and no capture is");
            }
            var b = new OpsTestServer();
            var done = b.Upload("/api/import", zip, fields: [("slots", "1")]);
            Assert.Equal(200, done.Status, done.Text);
            JsonElement Status(OpsTestServer x) => x.Get("/api/slots/1/flight").Json.GetProperty("status");
            Assert.True(Status(b).GetProperty("settings").GetProperty("windowSeconds").GetInt32() == 120 && Status(b).TryGetProperty("since", out _), "recording right after the import: " + Status(b));
            b.App.StopAsync().GetAwaiter().GetResult();
            b.App.DisposeAsync().AsTask().GetAwaiter().GetResult();
            using var again = new OpsTestServer(existingData: b.Dir);
            Assert.True(Status(again).GetProperty("settings").GetProperty("enabled").GetBoolean(), "and after a restart");
        }
        finally { File.Delete(zip); }
    }

    [Test]
    public static void A_program_that_fails_to_load_is_captured_with_its_own_version()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        s.Put("/api/slots/1/flight/settings", new { enabled = true, tailSeconds = 1 });
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.ASCII.GetBytes("not a program")), "file", "Broken.lpz" } };
        s.Http.PostAsync($"{s.Url}/api/slots/1/program", form).GetAwaiter().GetResult().Dispose();
        Assert.Eventually(() => s.Get("/api/slots/1/flight").Json.GetProperty("captures").GetArrayLength() == 1, "a capture of the failure", 8000);
        var c = s.Get("/api/slots/1/flight").Json.GetProperty("captures")[0];
        Assert.Equal("fault", c.GetProperty("trigger").GetString(), c.ToString());
        var good = s.Get("/api/slots/1/versions").Json.GetProperty("versions").EnumerateArray().First(v => v.GetProperty("file").GetString() == "SampleProgram.smw").GetProperty("id").GetString();
        Assert.True(!c.TryGetProperty("programVersion", out var v) || v.GetString() != good, "it doesn't blame the version that worked: " + c);
        Assert.Eventually(() => s.Get("/api/activity").Text.Contains("The flight recorder saved a capture in slot 1"), "in the activity feed", 3000);
    }

    [Test]
    public static void The_page_is_linked_from_the_menu_and_the_help()
    {
        using var s = new OpsTestServer();
        Assert.Equal(200, s.Get("/flight.html").Status, "the page");
        Assert.True(s.Get("/").Text.Contains("href=\"flight.html\"") && s.Get("/help.html").Text.Contains("<section id=\"flight\">"), "in the menu and the help");
        Assert.True(EndpointPolicy.For("GET", "/api/slots/{n:int}/flight/{id}")!.Perm == OpenVP.Core.Security.Perm.Debug, "reading needs Debug");
    }
}
