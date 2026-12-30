using System.Net.Http.Headers;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>Watched devices over REST and MCP on a real server: permissions, adding from a suggestion, a reply, silence, and the alert.</summary>
public static class DeviceWatchApiTests
{
    // Panel button src2_press sends "INPUT HDMI2\r" out of processor COM 1 (the program McpDevicesTests uses).
    private const string Program =
        "[\nObjTp=Hd\nPgmNm=DeviceTest\n]\n[\nObjTp=Sm\nH=1\nSmC=1\nNm=Central Control Modules\n]\n" +
        "[\nObjTp=Sm\nH=21\nSmC=6840\nNm=XPanel 2.0 Smart Graphics\nDvH=589\nPrH=1\nn1I=1\nn2I=0\nn3I=1\nn1O=1\nn2O=0\nn3O=0\nmI=2\nI1=20\nI2=22\nmO=1\nO1=20\n]\n" +
        "[\nObjTp=Sm\nH=42\nSmC=0\nNm=Serial Send\nmI=1\nI1=20\nmO=1\nO1=21\nmP=1\nP1=\"INPUT HDMI2\\x0D\"\n]\n" +
        "[\nObjTp=Sm\nH=8\nSmC=6581\nNm=CP4 COM\nDvH=516\nPrH=1\n]\n" +
        "[\nObjTp=Sm\nH=9\nSmC=6301\nNm=COM 2-Way Serial Driver\nDvH=518\nPrH=8\nn1I=5\nn1O=3\nmI=5\nmO=3\nI1=21\nO1=22\n]\n" +
        "[\nObjTp=Dv\nNm=COM 2-Way Serial Driver\nH=518\nPrH=517\nAd=01\nSmH=9\n]\n" +
        "[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n[\nObjTp=Sg\nH=20\nNm=src2_press\n]\n[\nObjTp=Sg\nH=21\nNm=tx\n]\n[\nObjTp=Sg\nH=22\nNm=rx\n]\n";
    private const string Com = "CP4 COM/COM-01", Base = "/api/slots/1/watched-devices";

    private sealed class Conn(McpClient client) : IDisposable
    {
        public (bool IsError, string Text, JsonElement Json) Call(string tool, Dictionary<string, object?> args)
        {
            var r = client.CallToolAsync(tool, args).GetAwaiter().GetResult();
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
    public static void A_device_is_watched_from_a_suggestion_answers_then_goes_silent_and_raises_the_alert()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1, "DeviceTest.smw", Program);
        using var c = Connect(s, s.Key);

        var sug = s.Get(Base + "/suggestions").Json.EnumerateArray().Single(x => x.GetProperty("target").GetString() == Com);
        Assert.True(!sug.GetProperty("hasAnswered").GetBoolean(), "nothing came back yet: " + sug);
        var added = s.Post(Base, new { kind = "com", target = Com, name = "Boardroom <display>", replyWithinMs = 200, misses = 1, severity = "critical" });
        Assert.Equal(200, added.Status, "added: " + added.Text);
        Assert.Equal("NoData", added.Json.GetProperty("state").GetString(), "nobody knows yet");
        Assert.Equal("No data", added.Json.GetProperty("stateText").GetString(), "in plain words");
        var id = added.Json.GetProperty("watch").GetProperty("id").GetString()!;
        Assert.Equal(0, s.Get(Base + "/suggestions").Json.GetArrayLength(), "no longer suggested");

        // A simulator answers: healthy, but the view says who answered.
        Assert.True(!c.Call("create_simulator", new() { ["slot"] = 1, ["profile"] = "projector", ["name"] = "Proj", ["com"] = "COM-01" }).IsError, "simulator");
        c.Call("press_button", new() { ["slot"] = 1, ["control"] = "src2_press" });
        JsonElement View() => s.Get(Base).Json.GetProperty("watches")[0];
        Assert.Eventually(() => View().GetProperty("state").GetString() == "Healthy", "it answered");
        Assert.True(View().GetProperty("answeredBy").GetString()!.Contains("Proj") && View().GetProperty("lastReply").ValueKind == JsonValueKind.String, "answered by the simulator: " + View());
        var times = s.Get($"{Base}/{id}/reply-times").Json;
        Assert.True(times.GetArrayLength() >= 1, "a reply time");
        var last = times[times.GetArrayLength() - 1].GetProperty("seq").GetInt64();
        Assert.Equal(0, s.Get($"{Base}/{id}/reply-times?afterSeq={last}").Json.GetArrayLength(), "nothing newer");

        // The rule can be saved with the kind, and the page's list has it.
        var cfg = s.Get("/api/alerts/config").Json;
        Assert.Equal("A watched device stopped answering", cfg.GetProperty("kinds").EnumerateArray().Single(k => k.GetProperty("id").GetString() == "device.silent").GetProperty("label").GetString(), "in the rule editor's list");

        // Without the simulator nothing answers: the alert goes up, and comes down when the watch goes.
        c.Call("detach_simulator", new() { ["slot"] = 1, ["simulator"] = "Proj" });
        c.Call("press_button", new() { ["slot"] = 1, ["control"] = "src2_press" });
        JsonElement[] Active() => s.Get("/api/alerts").Json.GetProperty("active").EnumerateArray().Where(a => a.GetProperty("kind").GetString() == "device.silent").ToArray();
        Assert.Eventually(() => Active().Length == 1, "the alert is raised", 10000);
        Assert.True(Active()[0].GetProperty("title").GetString()!.Contains("Boardroom <display> isn't answering"), "it names the device: " + Active()[0]);
        var listed = c.Call("list_watched_devices", new() { ["slot"] = 1 });
        Assert.True(!listed.IsError && listed.Json.GetProperty("watches")[0].GetProperty("state").GetString() == "NotAnswering" && listed.Text.Contains("no-reply"), "MCP says so too: " + listed.Text);

        // Changes keep what was left out; bad values and doubles are refused in plain words.
        var off = s.Put($"{Base}/{id}", new { enabled = false });
        Assert.True(off.Status == 200 && off.Json.GetProperty("state").GetString() == "Off" && off.Json.GetProperty("watch").GetProperty("misses").GetInt32() == 1, "off, the rest kept: " + off.Text);
        Assert.Eventually(() => Active().Length == 0, "the alert is over", 10000);
        foreach (var (body, says) in new (object, string)[]
                 {
                     (new { kind = "com", target = Com }, "already watched"), (new { kind = "tcp", target = "nowhere" }, "host:port"),
                     (new { kind = "com", target = "COM-02", misses = "lots" }, "misses"), (new { kind = "com", target = "COM-02", severity = "awful" }, "Severity"), (new[] { 1 }, "JSON object"),
                 })
        {
            var bad = s.Post(Base, body);
            Assert.True(bad.Status == 400 && bad.Json.GetProperty("error").GetString()!.Contains(says), $"refused ({says}): {bad.Status} {bad.Text}");
        }
        Assert.Equal(404, s.Put(Base + "/nope", new { enabled = true }).Status, "no such watch");
        Assert.Equal(404, s.Get(Base + "/nope/reply-times").Status, "no such watch's times");
        Assert.Equal(200, s.Delete($"{Base}/{id}").Status, "removed");
        Assert.Equal(404, s.Delete($"{Base}/{id}").Status, "only once");

        // The same over MCP, by name.
        var tcp = c.Call("watch_device", new() { ["slot"] = 1, ["target"] = "192.168.1.50:23", ["name"] = "DSP" });
        Assert.True(!tcp.IsError && tcp.Json.GetProperty("device").GetProperty("watch").GetProperty("kind").GetString() == "tcp", "host:port is tcp: " + tcp.Text);
        var changed = c.Call("watch_device", new() { ["slot"] = 1, ["id"] = "dsp", ["misses"] = 5 });
        var w = changed.Json.GetProperty("device").GetProperty("watch");
        Assert.True(!changed.IsError && w.GetProperty("misses").GetInt32() == 5 && w.GetProperty("target").GetString() == "192.168.1.50:23", "changed by name, target kept: " + changed.Text);
        Assert.True(c.Call("watch_device", new() { ["slot"] = 1 }).Text.Contains("Give target"), "a new watch needs a target");
        c.Call("watch_device", new() { ["slot"] = 1, ["target"] = "192.168.1.51:23", ["name"] = "DSP" });
        Assert.True(c.Call("unwatch_device", new() { ["slot"] = 1, ["id"] = "DSP" }).Text.Contains("More than one"), "two of one name: asks which");
        Assert.True(!c.Call("unwatch_device", new() { ["slot"] = 1, ["id"] = w.GetProperty("id").GetString() }).IsError, "removed by id");
        Assert.True(!c.Call("unwatch_device", new() { ["slot"] = 1, ["id"] = "DSP" }).IsError, "and now by name");
        Assert.Equal(0, s.Get(Base).Json.GetProperty("watches").GetArrayLength(), "none left");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("Started watching “DSP” (192.168.1.50:23) in slot 1 (MCP)") && feed.Contains("Changed the watched device"), "in the activity feed");
    }

    [Test]
    public static void Watched_devices_follow_permissions_slots_locks_and_test_slots()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var body = new { kind = "com", target = "COM-01", name = "Secret room" };
        Assert.Equal(200, s.Post(Base, body).Status, "admin adds");
        string viewer = Token(s, new { name = "v", scope = "read-only" }), op = Token(s, new { name = "o", scope = "operator" }),
            prog = Token(s, new { name = "p", scope = "programmer" }), two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });

        foreach (var t in new[] { viewer, op })
        {
            As(s, t);
            Assert.Equal(200, s.Get(Base).Status, "reads"); Assert.Equal(200, s.Get(Base + "/suggestions").Status, "reads suggestions");
            Assert.Equal(403, s.Post(Base, body).Status, "but doesn't add"); Assert.Equal(403, s.Put(Base + "/x", body).Status, "or change"); Assert.Equal(403, s.Delete(Base + "/x").Status, "or remove");
        }
        As(s, two);
        foreach (var path in new[] { Base, Base + "/suggestions", Base + "/x/reply-times" })
        {
            var r = s.Get(path);
            Assert.True(r.Status == 403 && !r.Text.Contains("Secret"), "another slot stays hidden: " + path + " " + r.Text);
        }
        Assert.Equal(403, s.Post(Base, body).Status, "nor added to");
        Assert.Equal(200, s.Post("/api/slots/2/watched-devices", body).Status, "their own slot works");
        s.Http.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(401, s.Get(Base).Status, "signed out");
        As(s, s.Key);

        using (var v = Connect(s, viewer))
        {
            Assert.True(!v.Call("list_watched_devices", new() { ["slot"] = 1 }).IsError, "a viewer lists");
            Assert.True(v.Call("watch_device", new() { ["slot"] = 1, ["target"] = "COM-02" }).Text.Contains("Simulator"), "but doesn't add");
            Assert.True(v.Call("unwatch_device", new() { ["slot"] = 1, ["id"] = "Secret room" }).IsError, "or remove");
        }
        using (var t = Connect(s, two))
        {
            var r = t.Call("list_watched_devices", new() { ["slot"] = 1 });
            Assert.True(r.IsError && !r.Text.Contains("Secret"), "another slot stays hidden: " + r.Text);
        }
        using var p = Connect(s, prog);
        Dictionary<string, object?> add = new() { ["slot"] = 1, ["target"] = "COM-02" };
        Assert.True(p.Call("watch_device", add).Text.Contains("Allow AI testing"), "not a test slot");
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "marked");
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.True(p.Call("watch_device", add).Text.Contains("live event"), "a locked slot refuses");
        Assert.True(p.Call("unwatch_device", new() { ["slot"] = 1, ["id"] = "Secret room" }).Text.Contains("live event"), "both ways");
        s.Delete("/api/slots/1/lock");
        Assert.True(!p.Call("watch_device", add).IsError, "then it works");
    }
}
