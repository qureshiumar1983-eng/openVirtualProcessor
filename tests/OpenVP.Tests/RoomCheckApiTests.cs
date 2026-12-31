using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Room checks through the real server: REST, schedules, permissions, and the MCP tools.</summary>
public static class RoomCheckApiTests
{
    private const string Good = """{"name":"x","tests":[{"name":"toggles","steps":[{"press":"toggle_press","holdMs":10,"settleMs":10},{"expect":"toggle_press","value":false}]}]}""";
    private const string Look = """{"name":"x","tests":[{"name":"off","steps":[{"expect":"toggle_press","value":false}]}]}""";
    private const string Bad = """{"name":"x","tests":[{"name":"impossible","steps":[{"expect":"toggle_press","value":true,"timeoutMs":20}]}]}""";
    private const string Restarts = """{"name":"x","setup":[{"restart":true}],"tests":[{"name":"again","steps":[{"expect":"toggle_press","value":false}]},{"name":"twice","steps":[{"wait":1}]}]}""";
    private const string Slow = """{"name":"x","tests":[{"name":"slow","steps":[{"wait":30000}]}]}""";
    private const string Faults = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}],"teardown":[{"snapshotState":"after"}]}]}""";
    private const string Live = """{"name":"x","live":{"requireIdleMinutes":30},"tests":[{"name":"toggles","steps":[{"press":"toggle_press"}]}]}""";

    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public (bool IsError, string Text, JsonElement Json) Call(string tool, Dictionary<string, object?> args)
        {
            var r = Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
            var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (r.IsError == true, text, j);
        }
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static string Token(OpsTestServer s, string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + Guid.NewGuid().ToString("N")[..4], scope, slots }).Json.GetProperty("token").GetString()!;

    private static string Add(OpsTestServer s, string name, string suite, int slot = 1)
    {
        var r = s.Post($"/api/slots/{slot}/checks", new { name, suite });
        Assert.Equal(200, r.Status, "save " + name + ": " + r.Text);
        return r.Json.GetProperty("check").GetProperty("id").GetString()!;
    }

    private static JsonElement Room(OpsTestServer s, int slot = 1) => s.Get($"/api/slots/{slot}/checks").Json.GetProperty("health");

    private static void Done(OpsTestServer s, int slot = 1) => Assert.Eventually(() => !Room(s, slot).GetProperty("busy").GetBoolean(), "the check finishes", 20000);

    [Test]
    public static void Rest_saves_runs_and_reports_a_room_check()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var bad = s.Post("/api/slots/1/checks", new { name = "x", suite = """{"tests":[{"name":"t","steps":[{"presss":"a"}]}]}""" });
        Assert.True(bad.Status == 400 && bad.Text.Contains("presss"), "a mistake is refused: " + bad.Text);
        Assert.Equal(400, s.Post("/api/slots/1/checks", new { name = 5, suite = Good }).Status, "a name that isn't text");

        var saved = s.Post("/api/slots/1/checks", new { name = "Morning", suite = JsonDocument.Parse(Good).RootElement });
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("warnings")[0].GetString()!.Contains("\"live\" block"), "saved, and warned that it presses without a live block: " + saved.Text);
        var id = saved.Json.GetProperty("check").GetProperty("id").GetString()!;
        Assert.Equal("amber", Room(s).GetProperty("status").GetString(), "never ran");

        s.Post($"/api/slots/1/checks/{id}/run"); Done(s);
        var h = s.Get("/api/health/rooms").Json.GetProperty("slots").EnumerateArray().Single(x => x.GetProperty("slot").GetInt32() == 1);
        Assert.True(h.GetProperty("status").GetString() == "green" && h.GetProperty("reason").GetString()!.Contains("passed"), "green: " + h);
        var day = s.Get("/api/health/rooms/days").Json;
        Assert.True(day.GetProperty("slots")[0].GetProperty("days")[0].GetProperty("date").GetString() == day.GetProperty("today").GetString(), "today is on the strip: " + day);
        Assert.True(s.Get("/api/activity").Text.Contains("Room check “Morning” in slot 1 passed"), "in the activity feed");

        // A PUT changes only what it has, and a changed suite makes the old result worthless.
        Assert.Equal(200, s.Put($"/api/slots/1/checks/{id}", new { suite = Bad }).Status, "change the suite");
        Assert.Equal("Morning", s.Get($"/api/slots/1/checks/{id}").Json.GetProperty("name").GetString(), "the name stayed");
        Assert.Equal("amber", Room(s).GetProperty("status").GetString(), "the old green doesn't count for the new suite");
        Assert.Equal(202, s.Post("/api/slots/1/checks/run").Status, "check the whole slot"); Done(s);
        Assert.Equal("red", Room(s).GetProperty("status").GetString(), "red: " + Room(s));
        Assert.True(s.Get("/api/alerts").Text.Contains("check.failed"), "with an alert");
        var runs = s.Get("/api/slots/1/checks/history").Json;
        var one = s.Get("/api/slots/1/checks/history/" + runs[0].GetProperty("id").GetString()).Json;
        Assert.True(runs.GetArrayLength() == 2 && one.GetProperty("tests")[0].GetProperty("message").GetString()!.Contains("toggle_press"), "the result says what failed: " + one);
        Assert.Equal("red", s.Get("/api/health/rooms/days").Json.GetProperty("slots")[0].GetProperty("days")[0].GetProperty("status").GetString(), "a day with a failure is red");

        // Several at once, and stopping.
        s.Put($"/api/slots/1/checks/{id}", new { suite = Slow });
        var second = Add(s, "Second", Look);
        Assert.Equal(202, s.Post("/api/slots/1/checks/run").Status, "start both");
        Assert.Equal(409, s.Post($"/api/slots/1/checks/{second}/run").Status, "not while the slot is being checked");
        Assert.Eventually(() => Room(s).GetProperty("running").ValueKind == JsonValueKind.Object, "running");
        Assert.Equal(200, s.Post("/api/slots/1/checks/cancel").Status, "stop"); Done(s);
        Assert.True(!s.Get("/api/slots/1/checks/history?check=" + second).Json.EnumerateArray().Any(), "the one waiting behind it didn't start");
        Assert.Equal(409, s.Post("/api/slots/1/checks/cancel").Status, "nothing left to stop");

        Assert.Equal(400, s.Put("/api/checks/settings", new { staleAfterHours = 0 }).Status, "bad settings");
        Assert.Equal(48, s.Put("/api/checks/settings", new { staleAfterHours = 48 }).Json.GetProperty("staleAfterHours").GetInt32(), "settings");
        Assert.Equal(200, s.Delete($"/api/slots/1/checks/{id}").Status, "delete");
        Assert.Equal(404, s.Post($"/api/slots/1/checks/{id}/run").Status, "gone");
        Assert.Equal(200, s.Get("/health.html").Status, "the page is served");
    }

    [Test]
    public static void A_suite_that_restarts_the_slot_doesnt_deadlock_from_a_schedule_rest_or_mcp()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var id = Add(s, "Restarts", Restarts);
        // By hand.
        s.Post($"/api/slots/1/checks/{id}/run"); Done(s);
        Assert.Equal("green", Room(s).GetProperty("status").GetString(), "by hand: " + Room(s));
        // From a schedule, whose other actions run with the slot's upload lock held.
        var add = s.Post("/api/schedules", new { name = "Nightly", enabled = true, mode = "daily", time = "03:30", action = new { type = "runSuite", slot = 1, checkId = id } });
        Assert.Equal(200, add.Status, "schedule: " + add.Text);
        var sc = add.Json.GetProperty("schedules")[0];
        Assert.True(sc.GetProperty("actionText").GetString() == "Run the room check “Restarts” in slot 1" && sc.GetProperty("warning").GetString()!.Contains("“Nightly”"), "named, and warned about: " + sc);
        var sid = sc.GetProperty("id").GetString();
        Assert.Equal(202, s.Post($"/api/schedules/{sid}/run").Status, "a check is started, not waited for");
        Assert.Eventually(() => s.Get("/api/schedules").Json.GetProperty("history").GetArrayLength() == 1, "the schedule finishes", 20000);
        Assert.Equal("ok", s.Get("/api/schedules").Json.GetProperty("history")[0].GetProperty("status").GetString(), "and passed: " + s.Get("/api/schedules").Text);
        // Over MCP.
        using var c = Connect(s, s.Key);
        var run = c.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = id, ["waitSeconds"] = 30 });
        Assert.True(!run.IsError && run.Json.GetProperty("status").GetString() == "green", "over MCP: " + run.Text);
        // The lock is free again: a plain restart gets through.
        Assert.Equal(200, s.Post("/api/slots/1/restart").Status, "the slot's lock was released");

        // Red is failed, a locked slot is skipped (and amber), and pointing at a check that isn't there is refused.
        s.Put($"/api/slots/1/checks/{id}", new { suite = Bad });
        s.Post($"/api/schedules/{sid}/run");
        Assert.Eventually(() => s.Get("/api/schedules").Json.GetProperty("history")[0].GetProperty("status").GetString() == "failed", "a red check is a failed run", 20000);
        Assert.Equal(400, s.Post("/api/schedules", new { name = "x", mode = "daily", time = "03:30", action = new { type = "runSuite", slot = 1, checkId = "0123456789" } }).Status, "no such check");
        Assert.Equal(400, s.Post("/api/schedules", new { name = "x", mode = "daily", time = "03:30", action = new { type = "replay", slot = 1, recordingId = "20260101-000000-abcdef" } }).Status, "no such recording");
    }

    [Test]
    public static void Permissions_follow_the_steps_and_slots_stay_apart()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        var press = Add(s, "Press", Good); var fault = Add(s, "Faults", Faults); var other = Add(s, "Secret name", Good, 2);
        s.Post($"/api/slots/2/checks/{other}/run"); Done(s, 2);
        s.Post("/api/schedules", new { name = "Other slot", mode = "daily", time = "03:30", action = new { type = "runSuite", slot = 2, checkId = other } });

        using var ro = new SecClient(s, Token(s, "read-only"));
        Assert.Equal(200, ro.Get("/api/health/rooms").Status, "a viewer may look");
        Assert.Equal(200, ro.Get($"/api/slots/1/checks/{press}").Status, "at a check too");
        Assert.Equal(403, ro.Post($"/api/slots/1/checks/{press}/run").Status, "but not run");
        Assert.Equal(403, ro.Post("/api/slots/1/checks", new { name = "a", suite = Good }).Status, "or save");
        Assert.Equal(403, ro.Put("/api/checks/settings", new { keepDays = 1 }).Status, "or change settings");

        using var op = new SecClient(s, Token(s, "operator"));
        Assert.True(op.Post($"/api/slots/1/checks/{press}/run").Status is 200 or 202, "an operator may press, so may run it"); Done(s);
        var no = op.Post($"/api/slots/1/checks/{fault}/run");
        Assert.True(no.Status == 403 && no.Text.Contains("Snapshot"), "not one whose teardown takes a snapshot: " + no.Text);
        Assert.Equal(403, op.Post("/api/slots/1/checks/run").Status, "nor all of them, when one needs more");
        Assert.Equal(403, op.Post("/api/slots/1/checks", new { name = "a", suite = Good }).Status, "nor save");

        using var one = new SecClient(s, Token(s, "programmer", [1]));
        Assert.True(!one.Get("/api/health/rooms").Text.Contains("Secret name") && !one.Get("/api/schedules").Text.Contains("Secret name"), "a slot-limited account doesn't see the other slot");
        Assert.True(one.Get("/api/health/rooms/days").Json.GetProperty("slots").EnumerateArray().All(x => x.GetProperty("slot").GetInt32() == 1), "nor its days");
        Assert.Equal(403, one.Get("/api/slots/2/checks").Status, "nor its checks");
        Assert.Equal(200, one.Post("/api/slots/1/checks", new { name = "Mine", suite = Look }).Status, "but may save in its own");

        // A locked slot isn't tested; that is a result, not a refusal.
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        var locked = one.Post($"/api/slots/1/checks/{press}/run"); Done(s);
        Assert.True(locked.Status is 200 or 202 && s.Get("/api/slots/1/checks/history?check=" + press).Json[0].GetProperty("status").GetString() == "amber", "locked is amber: " + locked.Text);
    }

    [Test]
    public static void Mcp_tools_save_run_and_explain_and_need_a_test_slot()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1); s.LoadSample(2);
        using var c = Connect(s, s.Key);
        var no = c.Call("save_room_check", new() { ["slot"] = 1, ["name"] = "Night", ["suite"] = Live });
        Assert.True(no.IsError && no.Text.Contains("Allow AI testing"), "saving needs a test slot: " + no.Text);
        var byHand = Add(s, "By hand", Look);
        Assert.True(c.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = byHand }).Text.Contains("Allow AI testing"), "so does running");
        Assert.True(c.Call("delete_room_check", new() { ["slot"] = 1, ["checkId"] = byHand }).Text.Contains("Allow AI testing"), "and deleting");
        Assert.True(!c.Call("get_room_health", new() { ["slot"] = 1 }).IsError && !c.Call("list_room_checks", new() { ["slot"] = 1 }).IsError, "reading doesn't");
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "ticked");

        var live = c.Call("save_room_check", new() { ["slot"] = 1, ["name"] = "Night", ["suite"] = Live });
        Assert.True(!live.IsError && live.Json.GetProperty("warnings").GetArrayLength() == 0, "a live check has no warning: " + live.Text);
        var id = live.Json.GetProperty("check").GetProperty("id").GetString()!;
        var amber = c.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = id, ["waitSeconds"] = 30 });
        Assert.True(!amber.IsError && amber.Json.GetProperty("status").GetString() == "amber", "nobody knows yet that the room is idle: " + amber.Text);
        var change = c.Call("save_room_check", new() { ["slot"] = 1, ["id"] = id, ["suite"] = Good });
        Assert.True(change.Json.GetProperty("check").GetProperty("name").GetString() == "Night" && change.Json.GetProperty("warnings")[0].GetString()!.Contains("\"live\" block"), "changed, and warned: " + change.Text);
        var run = c.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = id, ["waitSeconds"] = 30 });
        Assert.Equal("green", run.Json.GetProperty("status").GetString(), "runs: " + run.Text);
        var back = c.Call("get_health_run", new() { ["slot"] = 1, ["runId"] = run.Json.GetProperty("id").GetString() });
        Assert.True(back.Json.GetProperty("trigger").GetString() == "mcp" && back.Json.GetProperty("tests").GetArrayLength() == 1, "read back: " + back.Text);
        Assert.Equal(1, c.Call("get_health_run", new() { ["slot"] = 1, ["status"] = "green" }).Json.GetProperty("runs").GetArrayLength(), "the list");
        Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "marked in the feed");

        // A long one goes on after the answer, and can be stopped.
        c.Call("save_room_check", new() { ["slot"] = 1, ["id"] = id, ["suite"] = Slow });
        var going = c.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = id, ["waitSeconds"] = 0 });
        Assert.True(going.Json.GetProperty("running").GetBoolean() && Room(s).GetProperty("busy").GetBoolean(), "still running: " + going.Text);
        Thread.Sleep(300);
        Assert.True(Room(s).GetProperty("busy").GetBoolean(), "the end of the call didn't stop it");
        Assert.True(!c.Call("cancel_room_check", new() { ["slot"] = 1 }).IsError, "stop"); Done(s);

        // Permissions as over REST.
        using var op = Connect(s, Token(s, "operator"));
        Assert.True(op.Call("save_room_check", new() { ["slot"] = 1, ["name"] = "x", ["suite"] = Look }).Text.Contains("Schedule"), "an operator can't save");
        var faults = Add(s, "Faults", Faults);
        Assert.True(op.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = faults }).Text.Contains("Snapshot"), "or run what its own rights don't cover");
        using var two = Connect(s, Token(s, "programmer", [2]));
        Assert.True(!two.Call("get_room_health", new()).Text.Contains("Night") && two.Call("get_room_health", new() { ["slot"] = 1 }).IsError, "a slot-limited token sees its own slots");
        Assert.True(!c.Call("delete_room_check", new() { ["slot"] = 1, ["checkId"] = id }).IsError, "delete");
    }

    [Test]
    public static void Mcp_suites_check_teardowns_say_aborted_and_the_prompt_only_looks()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        using var op = Connect(s, Token(s, "operator"));
        Assert.True(op.Call("run_test_suite", new() { ["slot"] = 1, ["suite"] = Faults }).Text.Contains("Snapshot"), "a teardown's permission is asked for");
        Assert.True(!c.Call("run_test_suite", new() { ["slot"] = 1, ["suite"] = Faults }).IsError, "and is enough");
        var a = c.Call("run_test_suite", new() { ["slot"] = 1, ["suite"] = Live });
        Assert.True(a.Json.GetProperty("outcome").GetString() == "ABORTED" && s.Get("/api/activity").Text.Contains("ABORTED"), "aborted, not failed: " + a.Text);
        Assert.True(c.Call("run_test_suite", new() { ["slot"] = 1, ["suite"] = Live, ["loadProgram"] = true }).Text.Contains("doesn't load one"), "a live suite doesn't load");

        var text = string.Concat(c.Client.GetPromptAsync("write_room_check", new Dictionary<string, object?> { ["slot"] = 1 }).GetAwaiter().GetResult().Messages.Select(m => m.Content).OfType<TextContentBlock>().Select(b => b.Text));
        foreach (var w in new[] { "only look", "requireIdleMinutes", "teardown", "neverPress", "clear yes", "save_room_check 1" }) Assert.True(text.Contains(w), "the prompt says " + w + ": " + text);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\b[a-z]+(?:_[a-z]+)+\b"))
            Assert.True(tools.Contains(m.Value), "a tool that exists: " + m.Value);
    }

    [Test]
    public static void Mcp_expect_port_rx_tells_a_reply_and_where_it_came_from()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1, "DeviceTest.smw", McpDevicesTests.Program);
        using var c = Connect(s, s.Key);
        var ports = c.Call("list_ports", new() { ["slot"] = 1 });
        const string port = "COM-01";
        var mark = ports.Json.GetProperty("mark").GetInt64();
        var none = c.Call("expect_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "PWR=ON", ["sinceMark"] = mark, ["timeoutMs"] = 50 });
        Assert.True(!none.IsError && !none.Json.GetProperty("passed").GetBoolean() && none.Json.TryGetProperty("problem", out _), "nothing came: " + none.Text);
        Assert.True(!c.Call("send_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "PWR=ON\\r" }).IsError, "a made-up reply");
        var got = c.Call("expect_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "PWR=ON\\r", ["sinceMark"] = mark });
        Assert.True(got.Json.GetProperty("passed").GetBoolean() && !got.Json.GetProperty("real").GetBoolean() && got.Json.GetProperty("from").GetString() == "send_port_rx", "it came, but not from a device: " + got.Text);
        Assert.True(!c.Call("expect_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "PWR=ON\\r", ["sinceMark"] = mark, ["real"] = true, ["timeoutMs"] = 50 }).Json.GetProperty("passed").GetBoolean(), "real doesn't count it");
        Assert.True(c.Call("expect_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "(", ["regex"] = true }).IsError, "a bad pattern is an error");
        Assert.True(c.Call("expect_port_rx", new() { ["slot"] = 1, ["port"] = port, ["text"] = "x", ["maxReplyMs"] = 0 }).IsError, "so is a bad limit");
    }

    [Test]
    public static void Cli_exits_3_when_a_live_suite_was_aborted()
    {
        var f = Path.Combine(Paths.TempData(), "live.openvp-test.json");
        File.WriteAllText(f, Live);
        var o = new StringWriter();
        var code = TestCommand.Run([f, "--program", Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw")], o);
        Assert.True(code == 3 && o.ToString().Contains("ABORTED") && o.ToString().Contains("requireIdleMinutes"), $"exit {code}:\n{o}");
        Assert.True(TestCommand.Usage.Contains("3 couldn't test"), "and the usage says so");
    }

    [Test]
    public static void Settings_and_checks_travel_with_an_export_but_only_for_the_right_people()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var id = Add(s, "Morning", Good);
        s.Put("/api/checks/settings", new { staleAfterHours = 72 });
        s.Post($"/api/slots/1/checks/{id}/run"); Done(s);
        var res = s.Http.PostAsync(s.Url + "/api/export", new StringContent("{\"history\":true}", System.Text.Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        var file = Path.Combine(Paths.TempData(), "e.openvp");
        File.WriteAllBytes(file, res.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        using var t = new OpsTestServer();
        var imp = t.Upload("/api/import", file, null, ("replaceSettings", "true"), ("restoreHistory", "true"));
        Assert.Equal(200, imp.Status, "import: " + imp.Text);
        Assert.Equal(72, t.Get("/api/checks/settings").Json.GetProperty("staleAfterHours").GetInt32(), "the settings count at once");
        Assert.Equal("green", Room(t).GetProperty("status").GetString(), "and so do the check and its result: " + Room(t));
    }
}
