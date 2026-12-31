using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>Test rigs over REST and MCP on a real server: permissions, slots, locks, sent files, and the rule that MCP only sets one up in a slot marked for testing.</summary>
public static class RigApiTests
{
    private const string Base = "/api/slots/1/rig";
    private const string Rig = """{"openvpRig":1,"name":"Demo <b>","roomId":"DEMO","simulators":[{"name":"Display","kind":"tcp","profile":"display"}],"state":{"files":[]},"watches":[]}""";

    private sealed class Conn(McpClient client) : IDisposable
    {
        public (bool IsError, string Text, JsonElement Json) Call(Dictionary<string, object?> args)
        {
            args.TryAdd("slot", 1);
            var r = client.CallToolAsync("test_rig", args).GetAwaiter().GetResult();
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
    private static object Body(string rig = Rig, bool replace = false) => new { rig = JsonDocument.Parse(rig).RootElement, replace };

    [Test]
    public static void A_rig_goes_up_and_down_over_rest()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var room = s.P.Slot(1).RoomId;
        Assert.True(!s.Get(Base).Json.GetProperty("up").GetBoolean(), "none is up");
        Assert.Equal(404, s.Delete(Base).Status, "nothing to take down");

        var plan = s.Post(Base + "/plan", Body());
        Assert.True(plan.Status == 200 && plan.Json.GetProperty("plan").GetProperty("canBuild").GetBoolean() && plan.Json.GetProperty("missing").ValueKind == JsonValueKind.Null, "planned: " + plan.Text);
        Assert.Equal(room, s.P.Slot(1).RoomId, "nothing changed");
        var up = s.Post(Base, Body());
        Assert.True(up.Status == 200 && s.P.Slot(1).RoomId == "DEMO" && s.P.Slot(1).Io.Simulators.All.Count == 1, "up: " + up.Text);
        var now = s.Get(Base).Json;
        Assert.True(now.GetProperty("up").GetBoolean() && now.GetProperty("rig").GetProperty("name").GetString() == "Demo <b>", "it says so: " + now);
        var twice = s.Post(Base, Body());
        Assert.True(twice.Status == 422 && twice.Text.Contains("Take it down first"), "one at a time: " + twice.Text);
        Assert.Equal(200, s.Post(Base, Body(replace: true)).Status, "unless it replaces it");

        // A program loaded meanwhile is saved as a snapshot before it goes.
        s.LoadSample(1, "Other.smw");
        var down = s.Delete(Base);
        Assert.True(down.Status == 200 && s.P.Slot(1).RoomId == room && Path.GetFileName(s.P.Slot(1).ProgramPath) == "SampleProgram.smw" && s.P.Slot(1).State == OpenVP.Core.SlotState.Running, "back: " + down.Text);
        Assert.True(s.Get("/api/slots/1/snapshots").Json.EnumerateArray().Any(x => x.GetProperty("reason").GetString() == "before taking a test rig down"), "the other program is kept");

        var export = s.Get(Base + "/export?name=Mine&state=true").Json;
        Assert.True(export.GetProperty("rig").GetProperty("name").GetString() == "Mine" && export.GetProperty("rig").GetProperty("program").TryGetProperty("version", out _) && export.GetProperty("notes").GetArrayLength() > 0, "exported: " + export);
        Assert.Equal(200, s.Post(Base, Body(export.GetProperty("rig").GetRawText())).Status, "and set up again");
        Assert.True(s.Delete(Base + "?keep=true").Json.GetProperty("kept").GetBoolean() && !s.Get(Base).Json.GetProperty("up").GetBoolean(), "kept as it is");
        Assert.Equal(404, s.Delete(Base + "?keep=true").Status, "only once");

        foreach (var (body, says) in new (object, string)[] { (new { }, "rig"), (new { rig = new { name = "x" } }, "isn't a test rig"), (new { rig = new { openvpRig = 1, name = "x", nope = 1 } }, "nope"), (new { path = "relative.json" }, "full path") })
        {
            var bad = s.Post(Base, body);
            Assert.True(bad.Status == 400 && bad.Json.GetProperty("error").GetString()!.Contains(says), $"refused ({says}): {bad.Status} {bad.Text}");
        }
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("Set up the test rig") && feed.Contains("Took down the test rig") && feed.Contains("as its test rig left it"), "in the activity feed");
    }

    [Test]
    public static void A_rig_brings_its_files_or_is_read_from_this_computer()
    {
        using var s = new OpsTestServer();
        var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
        const string rig = """{"openvpRig":1,"name":"Files","program":{"file":"SampleProgram.smw"}}""";
        MultipartFormDataContent Form(bool withFile)
        {
            var f = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(rig)), "rig", "room.openvp-rig.json" } };
            if (withFile) f.Add(new ByteArrayContent(File.ReadAllBytes(smw)), "files", "SampleProgram.smw");
            return f;
        }
        var missing = s.Http.PostAsync(s.Url + Base, Form(false)).GetAwaiter().GetResult();
        Assert.True((int)missing.StatusCode == 422 && missing.Content.ReadAsStringAsync().Result.Contains("wasn't sent"), "a file is missing");
        var ok = s.Http.PostAsync(s.Url + Base, Form(true)).GetAwaiter().GetResult();
        Assert.True((int)ok.StatusCode == 200 && s.P.Slot(1).State == OpenVP.Core.SlotState.Running, "runs: " + ok.Content.ReadAsStringAsync().Result);
        Assert.Equal(200, s.Delete(Base).Status, "down");
        Assert.Equal(OpenVP.Core.SlotState.Empty, s.P.Slot(1).State, "the slot was empty");

        var path = Path.Combine(s.Dir, "r.json");
        File.WriteAllText(path, rig.Replace("SampleProgram.smw", JsonEncodedText.Encode(smw).ToString()));
        Assert.Equal(200, s.Post(Base, new { path }).Status, "from a path on this computer");
        Assert.Equal(200, s.Delete(Base).Status, "down");
        s.Http.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.9");
        var far = s.Post(Base, new { path });
        Assert.True(far.Status == 400 && far.Text.Contains("only works on the computer"), "not from elsewhere: " + far.Text);
        far = s.Post(Base, Body(File.ReadAllText(path)));
        Assert.True(far.Status == 422 && far.Text.Contains("Send it with the rig"), "nor a file named in it: " + far.Text);
    }

    [Test]
    public static void Rigs_follow_permissions_slots_and_locks()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        string viewer = Token(s, new { name = "v", scope = "read-only" }), op = Token(s, new { name = "o", scope = "operator" }), prog = Token(s, new { name = "p", scope = "programmer" }),
            two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });
        foreach (var t in new[] { viewer, op })
        {
            As(s, t);
            Assert.True(s.Get(Base).Status == 200 && s.Get(Base + "/export").Status == 200, "reads");
            Assert.True(s.Post(Base + "/plan", Body()).Status == 403 && s.Post(Base, Body()).Status == 403 && s.Delete(Base).Status == 403, "but does nothing");
        }
        As(s, two);
        Assert.True(s.Get(Base).Status == 403 && s.Get(Base + "/export").Status == 403 && s.Post(Base + "/plan", Body()).Status == 403 && s.Post(Base, Body()).Status == 403 && s.Delete(Base).Status == 403, "another slot stays closed");
        As(s, s.Key);
        var version = s.Get(Base + "/export").Json.GetProperty("rig").GetProperty("program").GetProperty("version").GetString();
        As(s, two);
        var other = s.Post("/api/slots/2/rig", Body("""{"openvpRig":1,"name":"x","program":{"version":"V"}}""".Replace("V\"", version + "\"")));
        Assert.True(other.Status == 422 && other.Text.Contains("no kept program version"), "nor another slot's program: " + other.Text);
        s.Http.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(401, s.Get(Base).Status, "signed out");

        As(s, s.Key);
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        As(s, prog);
        Assert.Equal(200, s.Post(Base + "/plan", Body()).Status, "a plan is fine");
        Assert.True(s.Post(Base, Body()).Status == 423 && s.Delete(Base).Status == 423, "but a locked slot isn't changed");
        Assert.True(s.P.Slot(1).RoomId != "DEMO", "untouched");
    }

    [Test]
    public static void Over_mcp_only_a_slot_marked_for_testing_gets_a_rig()
    {
        using var s = new OpsTestServer(); // OpenVP:McpRequireTestSlot is off: a rig needs the mark anyway
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        Assert.True(!c.Call(new()).Json.GetProperty("up").GetBoolean(), "status by default");
        var plan = c.Call(new() { ["action"] = "plan", ["rig"] = Rig });
        Assert.True(!plan.IsError && plan.Json.GetProperty("plan").GetProperty("changes").GetArrayLength() > 2 && !plan.Json.GetProperty("slotAllowsTesting").GetBoolean(), "a plan needs no mark: " + plan.Text);
        var no = c.Call(new() { ["action"] = "build", ["rig"] = Rig });
        Assert.True(no.IsError && no.Text.Contains("isn't marked for AI testing") && s.P.Slot(1).RoomId != "DEMO", "refused: " + no.Text);
        Assert.True(c.Call(new() { ["action"] = "take_down" }).Text.Contains("isn't marked"), "taking down too");

        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(c.Call(new() { ["action"] = "build" }).Text.Contains("Give the rig"), "a rig is needed");
        Assert.True(c.Call(new() { ["action"] = "build", ["rig"] = "{}" }).Text.Contains("isn't a test rig"), "a real one");
        Assert.True(c.Call(new() { ["action"] = "dance" }).Text.Contains("action must be"), "an unknown action");
        using (var viewer = Connect(s, Token(s, new { name = "v", scope = "read-only" })))
            Assert.True(!viewer.Call(new() { ["action"] = "export" }).IsError && viewer.Call(new() { ["action"] = "build", ["rig"] = Rig }).Text.Contains("LoadProgram") && viewer.Call(new() { ["action"] = "plan", ["rig"] = Rig }).IsError, "a viewer only reads");
        using (var two = Connect(s, Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } })))
            Assert.True(two.Call(new()).Text.Contains("isn't allowed to use slot 1"), "another slot's account");

        var up = c.Call(new() { ["action"] = "build", ["rig"] = Rig });
        Assert.True(!up.IsError && up.Json.GetProperty("rig").GetProperty("who").GetString()!.EndsWith("(MCP)") && s.P.Slot(1).RoomId == "DEMO", "up: " + up.Text);
        Assert.True(s.P.Slot(1).Settings.McpTesting, "a rig doesn't change the mark");
        var down = c.Call(new() { ["action"] = "take-down" });
        Assert.True(!down.IsError && s.P.Slot(1).RoomId != "DEMO" && s.P.Slot(1).Settings.McpTesting, "down: " + down.Text);
        Assert.True(c.Call(new() { ["action"] = "take_down" }).Text.Contains("No test rig is up"), "once");
        Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "in the activity feed");
    }
}
