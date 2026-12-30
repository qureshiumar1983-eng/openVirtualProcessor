using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The console's metrics, alerts, versions, files, schedules, backups and support bundle over MCP, on a real server: what they answer, and who may ask.</summary>
public static class McpConsoleTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
        public (bool IsError, string Text, JsonElement Json) this[string tool, object? args = null]
        {
            get
            {
                var a = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args ?? new { }))!;
                var r = Client.CallToolAsync(tool, a).GetAwaiter().GetResult();
                var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
                JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
                return (r.IsError == true, text, j);
            }
        }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", slots.Length == 0 ? new { name = "t-" + scope, scope } : (object)new { name = "t-" + scope, scope, slots }).Json.GetProperty("token").GetString()!;

    private static void Ok((bool IsError, string Text, JsonElement Json) r, string what) => Assert.True(!r.IsError, what + ": " + r.Text);
    private static void Refused((bool IsError, string Text, JsonElement Json) r, string contains, string what) =>
        Assert.True(r.IsError && r.Text.Contains(contains, StringComparison.OrdinalIgnoreCase), $"{what} should be refused with \"{contains}\": {r.Text}");
    private static string UserFile(OpsTestServer s, int slot, string rel) => Path.Combine(s.P.Slot(slot).Directory, "user", rel);

    // A room check that can't pass raises an alert in its slot: a real one, through the server's own engine.
    private static void RaiseAlert(OpsTestServer s, int slot, string name)
    {
        var suite = new { tests = new[] { new { name = "never", steps = new[] { new { expect = "no_such_signal", value = "1" } } } } };
        var add = s.Post($"/api/slots/{slot}/checks", new { name, suite, enabled = true });
        Assert.Equal(200, add.Status, "add a check: " + add.Text);
        var id = s.Get($"/api/slots/{slot}/checks").Text.Split("\"id\":\"")[1].Split('"')[0];
        s.Post($"/api/slots/{slot}/checks/{id}/run");
        for (var i = 0; i < 200 && !s.Get("/api/alerts").Text.Contains($"check.failed:{slot}"); i++) Thread.Sleep(50);
        Assert.True(s.Get("/api/alerts").Text.Contains("check.failed"), "the failed check raised an alert: " + s.Get("/api/alerts").Text);
    }

    [Test]
    public static void Mcp_console_tools_need_the_permission_of_their_rest_twin()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var reader = Connect(s, Token(s, "read-only"));
        using var op = Connect(s, Token(s, "operator"));
        using var prog = Connect(s, Token(s, "programmer"));
        foreach (var (tool, args) in new (string, object)[]
        {
            ("get_metrics", new { }), ("get_metrics", new { view = "history" }), ("get_metrics", new { view = "uptime", slot = 1 }), ("list_alerts", new { }), ("program_versions", new { slot = 1 }),
            ("read_slot_files", new { slot = 1, root = "nvram" }), ("read_slot_files", new { slot = 1, root = "splus" }), ("list_schedules", new { })
        }) Ok(reader[tool, args], tool + " with View");
        Refused(op["acknowledge_alert", new { id = "x" }], "AlertAck", "acknowledging");
        Refused(op["write_slot_file", new { slot = 1, root = "user", path = "a.txt", text = "x" }], "Files", "writing");
        Refused(op["get_support_bundle", new { slot = 1 }], "Debug", "the bundle");
        Refused(prog["backups", new { action = "list" }], "Admin", "listing backups");
        Refused(prog["backups", new { action = "run" }], "Admin", "making one");
        Assert.True(!File.Exists(UserFile(s, 1, "a.txt")), "nothing was written");

        var tools = reader.Client.ListToolsAsync().GetAwaiter().GetResult().ToDictionary(t => t.Name, t => t.ProtocolTool.Annotations);
        foreach (var t in new[] { "get_metrics", "list_alerts", "program_versions", "read_slot_files", "list_schedules", "get_support_bundle" }) Assert.True(tools[t]?.ReadOnlyHint == true, t + " is marked read-only");
        foreach (var t in new[] { "acknowledge_alert", "write_slot_file", "backups" }) Assert.True(tools[t]?.ReadOnlyHint != true, t + " isn't");
    }

    [Test]
    public static void Mcp_console_tools_never_show_another_slot_to_a_limited_account()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        RaiseAlert(s, 1, "Secret room");
        Assert.Equal(200, s.Post("/api/schedules", new { name = "Hidden restart", mode = "daily", time = "03:00", action = new { type = "restart", slot = 1 } }).Status, "a schedule for slot 1");
        var token = Token(s, "programmer", 2);
        using var c = Connect(s, token);

        var now = c["get_metrics"];
        Assert.True(now.Json.GetProperty("slots").GetArrayLength() == 1 && now.Json.GetProperty("slots")[0].GetProperty("slot").GetInt32() == 2, "metrics: " + now.Text);
        foreach (var v in new[] { "history", "uptime" })
        {
            var r = c["get_metrics", new { view = v }];
            Ok(r, v);
            Assert.True(!r.Text.Contains("\"slot\":1,"), v + ": " + r.Text);
        }
        var alerts = c["list_alerts"];
        Assert.True(!alerts.IsError && !alerts.Text.Contains("Secret room") && alerts.Json.GetProperty("activeCount").GetInt32() == 0, "alerts: " + alerts.Text);
        var sched = c["list_schedules"];
        Assert.True(!sched.IsError && !sched.Text.Contains("Hidden restart"), "schedules: " + sched.Text);
        var id = s.Get("/api/alerts").Json.GetProperty("active")[0].GetProperty("id").GetString();
        Refused(c["acknowledge_alert", new { id }], "no alert", "an alert of slot 1 (as if it weren't there)");
        foreach (var (tool, args) in new (string, object)[]
        {
            ("get_metrics", new { slot = 1 }), ("list_alerts", new { slot = 1 }), ("program_versions", new { slot = 1 }), ("program_versions", new { slot = 2, a = "loaded", b = "loaded", bSlot = 1 }),
            ("read_slot_files", new { slot = 1, root = "user" }), ("write_slot_file", new { slot = 1, root = "user", path = "a.txt", text = "x" }), ("get_support_bundle", new { slot = 1 })
        }) Refused(c[tool, args], "slot 1", tool);

        // The REST compare could reach into another slot through aSlot and bSlot.
        var req = new HttpRequestMessage(HttpMethod.Post, s.Url + "/api/slots/2/versions/diff") { Content = new StringContent("{\"a\":\"loaded\",\"b\":\"loaded\",\"bSlot\":1}", System.Text.Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new("Bearer", token);
        Assert.Equal(404, (int)s.Http.Send(req).StatusCode, "REST compare with a slot the account can't see");
        Assert.Equal(200, s.Post("/api/slots/2/versions/diff", new { a = "loaded", b = "loaded", bSlot = 1 }).Status, "an account with every slot still can");
    }

    [Test]
    public static void Mcp_console_files_are_read_in_parts_and_written_only_from_the_version_that_was_read()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s, Token(s, "programmer"));
        var created = c["write_slot_file", new { slot = 1, root = "user", path = "config/room.json", text = "{\"level\": 1}" }];
        Ok(created, "a new file, in a new folder");
        var list = c["read_slot_files", new { slot = 1, root = "USER", path = "config" }];
        Assert.True(list.Json.GetProperty("entries")[0].GetProperty("name").GetString() == "room.json", "listed: " + list.Text);
        var read = c["read_slot_files", new { slot = 1, root = "user", path = "config/room.json" }];
        Assert.Equal("{\"level\": 1}", read.Json.GetProperty("content").GetProperty("text").GetString(), "read back");
        var tag = read.Json.GetProperty("tag").GetString();

        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "config/room.json", text = "{}" }], "already there", "replacing a file nobody read");
        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "config/room.json", text = "{\"level\": }", tag }], "Line 1", "bad JSON");
        Ok(c["write_slot_file", new { slot = 1, root = "user", path = "config/room.json", text = "{\"level\": 2}", tag }], "a change");
        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "config/room.json", text = "{\"level\": 3}", tag }], "changed on disk", "a change to an old version");
        Assert.Equal("{\"level\": 2}", File.ReadAllText(UserFile(s, 1, "config/room.json")), "the file has the one good change");
        Assert.True(s.Get("/api/activity?slot=1").Text.Contains("(MCP)"), "it is in the activity feed");
        Assert.True(s.Get("/api/trash").Text.Contains("earlier content of room.json"), "and the earlier content in the trash");

        foreach (var path in new[] { "../slot.json", "../../apikey.txt", "a/../../slot.json" })
        {
            Refused(c["read_slot_files", new { slot = 1, root = "user", path }], "outside", "reading " + path);
            Refused(c["write_slot_file", new { slot = 1, root = "user", path, text = "x" }], "outside", "writing " + path);
        }
        Refused(c["read_slot_files", new { slot = 1, root = "app" }], "nvram, user or splus", "another folder");
        Refused(c["read_slot_files", new { slot = 1, root = "user", path = "nothing.txt" }], "No such", "a missing file");
        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "run.exe", text = "x" }], "text files", "another kind of file");
        File.WriteAllText(UserFile(s, 1, "big.txt"), new string('x', 2_200_000));
        Refused(c["read_slot_files", new { slot = 1, root = "user", path = "big.txt" }], "up to 2 MB", "the console's size limit");

        // In parts (no nextOffset after the last one), without cutting a two-place character in half.
        File.WriteAllText(UserFile(s, 1, "long.txt"), new string('a', 99) + "😀" + new string('b', 50));
        var p1 = c["read_slot_files", new { slot = 1, root = "user", path = "long.txt", maxChars = 100 }].Json.GetProperty("content");
        Assert.Equal(99, p1.GetProperty("nextOffset").GetInt32(), "stops before the emoji");
        var p2 = c["read_slot_files", new { slot = 1, root = "user", path = "long.txt", offset = 99 }].Json.GetProperty("content");
        Assert.True(p2.GetProperty("text").GetString()!.StartsWith("😀") && !p2.TryGetProperty("nextOffset", out _) && p2.GetProperty("totalChars").GetInt32() == 151, "the rest");

        // A locked slot, and one that isn't marked for AI testing, can be read but not written.
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "lock");
        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "new.txt", text = "x" }], "locked", "a locked slot");
        Ok(c["read_slot_files", new { slot = 1, root = "user" }], "reading a locked slot");
    }

    [Test]
    public static void Mcp_console_changes_follow_the_test_slot_rule_and_reading_doesnt()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        RaiseAlert(s, 1, "Night check");
        using var c = Connect(s, s.Key);
        var id = c["list_alerts", new { slot = 1 }].Json.GetProperty("active")[0].GetProperty("id").GetString();
        Refused(c["acknowledge_alert", new { id }], "AI testing", "acknowledging");
        Refused(c["write_slot_file", new { slot = 1, root = "user", path = "a.txt", text = "x" }], "AI testing", "writing");
        Ok(c["get_support_bundle", new { slot = 1 }], "the bundle only reads");
        Ok(c["read_slot_files", new { slot = 1, root = "user" }], "files can be read");

        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "the user ticks the box");
        Refused(c["acknowledge_alert", new { id = "nope" }], "no alert", "an unknown alert");
        var ack = c["acknowledge_alert", new { id }];
        Assert.True(!ack.IsError && ack.Json.GetProperty("acknowledgedBy").GetString()!.EndsWith("(MCP)"), "acknowledged: " + ack.Text);
        Assert.True(s.Get("/api/alerts").Json.GetProperty("active")[0].GetProperty("ackBy").GetString()!.EndsWith("(MCP)"), "and the console says who did it");
        Assert.True(s.Get("/api/activity").Text.Contains("alert.ack"), "in the activity feed");
    }

    [Test]
    public static void Mcp_console_versions_schedules_backups_and_bundle_answer()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var smw = File.ReadAllText(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"), System.Text.Encoding.Latin1);
        s.LoadSample(1, smwText: smw.Replace("toggle_press", "toggle_pressed"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(s.P.Slot(1).ProgramPath)!, "Volume.usp"), "// volume\nPUSH up { }\n");
        using var c = Connect(s, s.Key);

        var v = c["program_versions", new { slot = 1 }];
        var ids = v.Json.GetProperty("versions").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToList();
        Assert.Equal(2, ids.Count, "two versions: " + v.Text);
        var d = c["program_versions", new { slot = 1, a = ids[1], b = ids[0] }];
        Assert.True(!d.IsError && !d.Json.GetProperty("identical").GetBoolean() && d.Json.GetProperty("report").GetProperty("text").GetString()!.Contains("toggle_pressed"), "compared: " + d.Text);
        Refused(c["program_versions", new { slot = 1, a = ids[0] }], "both a and b", "half a compare");
        Refused(c["program_versions", new { slot = 1, a = ids[0], b = "../../x" }], "isn't there", "no such version");

        Assert.True(c["read_slot_files", new { slot = 1, root = "splus" }].Json.GetProperty("sources")[0].GetProperty("name").GetString() == "Volume.usp", "SIMPL+ sources");
        Assert.True(c["read_slot_files", new { slot = 1, root = "splus", path = "Volume.usp" }].Text.Contains("PUSH up"), "and the text of one");
        Refused(c["read_slot_files", new { slot = 1, root = "splus", path = "../Volume.usp" }], "no SIMPL+ source", "never a path");

        s.Post("/api/schedules", new { name = "Nightly restart", mode = "daily", time = "03:00", action = new { type = "restart", slot = 1 } });
        var sched = c["list_schedules"];
        Assert.True(sched.Json.GetProperty("schedules")[0].GetProperty("name").GetString() == "Nightly restart", "schedules: " + sched.Text);

        Assert.Equal(0, c["backups"].Json.GetProperty("backups").GetArrayLength(), "no backup yet");
        var run = c["backups", new { action = "run" }];
        Assert.True(!run.IsError && run.Json.GetProperty("made").GetProperty("size").GetInt64() > 0, "made one: " + run.Text);
        Assert.Equal(1, c["backups", new { action = "list" }].Json.GetProperty("backups").GetArrayLength(), "and it is listed");
        Assert.True(s.Post("/api/backups/run").Json.GetProperty("backup").GetProperty("size").GetInt64() > 0, "the console's own button still gets its answer");
        Refused(c["backups", new { action = "delete" }], "list or run", "nothing else");

        var bundle = c["get_support_bundle", new { slot = 1 }];
        Assert.True(bundle.Text.Contains("log.txt") && !bundle.Text.Contains("program-files"), "bundle: " + bundle.Text);
        var info = c["get_support_bundle", new { slot = 1, file = "info.txt" }];
        Assert.True(info.Json.GetProperty("content").GetProperty("text").GetString()!.Contains("Slot 1"), "one file: " + info.Text);
        Refused(c["get_support_bundle", new { slot = 1, file = "../x" }], "no file", "a file it doesn't have");
        Refused(c["get_metrics", new { view = "history", range = "2y" }], "range is", "a range it doesn't know");
        Refused(c["get_metrics", new { view = "users" }], "view is", "a view it doesn't know");

        // Nothing here gives away the access key.
        foreach (var (tool, args) in new (string, object)[] { ("backups", new { }), ("list_alerts", new { }), ("get_support_bundle", new { slot = 1, file = "settings.json" }), ("get_support_bundle", new { slot = 1, file = "activity.json" }), ("get_support_bundle", new { slot = 1, file = "log.txt" }) })
            Assert.True(!c[tool, args].Text.Contains(s.Key), tool + " doesn't hold the access key");
    }

    [Test]
    public static void Mcp_console_works_with_alerts_switched_off()
    {
        using var s = new OpsTestServer(more: "--OpenVP:Alerts=false");
        using var c = Connect(s, s.Key);
        Ok(c["get_metrics"], "metrics now don't need them");
        Refused(c["get_metrics", new { view = "uptime" }], "OpenVP:Alerts", "uptime says why");
        Refused(c["list_alerts"], "OpenVP:Alerts", "alerts too");
    }
}
