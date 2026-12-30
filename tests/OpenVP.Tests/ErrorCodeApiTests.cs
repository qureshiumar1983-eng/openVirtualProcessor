using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Ops;

namespace OpenVP.Tests;

/// <summary>Error decoding over REST and MCP against a real server: who may do what, faults from start to end, and tables in exports, imports and git.</summary>
public static class ErrorCodeApiTests
{
    private static object Table(string? id = "acme", string title = "Filter clogged") => new
    {
        id, name = "Acme", terminators = new[] { "\\r" }, notes = "Made up for a test", clearedBy = new[] { new { match = "ERR 00" } },
        rules = new[] { new { code = "ERR 04", match = "ERR 04", title, action = "Clean the filter.", audience = "user", severity = "critical" } }
    };
    private static object Link(string target = "COM-01", string table = "acme") => new { name = "Projector", kind = "com", target, tableId = table };

    private static PortChannel Port(OpsTestServer s, int slot = 1) => s.P.Slot(slot).Io.Ports.Open("Slot-01/COM-01", "COM 1", _ => { });

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    private static JsonElement Device(SecClient c, int slot = 1) => c.Get($"/api/slots/{slot}/error-devices").Json.GetProperty("devices")[0];

    private sealed class Mcp(OpsTestServer s, string bearer) : IDisposable
    {
        public readonly McpClient Client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
        public (bool Error, string Text, JsonElement Json) Call(string tool, params (string Key, object? Value)[] args)
        {
            var r = Client.CallToolAsync(tool, args.ToDictionary(a => a.Key, a => a.Value)).GetAwaiter().GetResult();
            var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (r.IsError == true, text, j);
        }
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    [Test]
    public static void A_fault_goes_from_a_reply_to_the_list_an_alert_and_the_history()
    {
        using var s = new OpsTestServer();
        using var c = new SecClient(s, s.Key);
        var port = Port(s);
        var saved = c.Post("/api/error-tables", Table());
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("warnings").GetArrayLength() == 0, "saved: " + saved.Text);
        Assert.Equal(409, c.Post("/api/error-tables", Table()).Status, "adding doesn't replace one");
        var targets = c.Get("/api/slots/1/error-devices").Json.GetProperty("targets");
        Assert.Equal("Slot-01/COM-01", targets[0].GetProperty("target").GetString(), "open ports to choose from");
        var link = c.Post("/api/slots/1/error-devices", Link());
        Assert.True(link.Status == 200 && link.Json.GetProperty("status").GetString() == "nothingReceived", "chosen: " + link.Text);
        var url = "/api/slots/1/error-devices/" + link.Json.GetProperty("id").GetString();

        port.RecordRx("OK\r");
        Assert.Eventually(() => Device(c).GetProperty("status").GetString() == "noKnownError", "read, no error");
        port.RecordRx("ERR 04\r");
        Assert.Eventually(() => Device(c).GetProperty("status").GetString() == "faults", "the fault");
        var f = Device(c).GetProperty("faults")[0];
        Assert.True(f.GetProperty("title").GetString() == "Filter clogged" && f.GetProperty("audience").GetString() == "user" && f.GetProperty("severity").GetString() == "critical", "in words: " + f);
        Assert.Equal(1, c.Get("/api/device-faults").Json.GetProperty("devices").GetArrayLength(), "in the list of all slots");
        Assert.Eventually(() => c.Get("/api/alerts").Text.Contains("Projector: Filter clogged"), "an alert");
        port.RecordRx("ERR 00\r");
        Assert.Eventually(() => Device(c).GetProperty("status").GetString() == "noKnownError", "the device says it's gone");
        port.RecordRx("ERR 04\r");
        Assert.Eventually(() => Device(c).GetProperty("status").GetString() == "faults", "back");
        Assert.Equal(1, c.Post(url + "/clear", new { code = "err 04" }).Json.GetProperty("cleared").GetInt32(), "cleared by hand");
        Assert.Equal(0, c.Call(HttpMethod.Post, url + "/clear").Json.GetProperty("cleared").GetInt32(), "nothing left");
        var h = c.Get(url + "/history").Json.GetProperty("faults");
        Assert.True(h.GetArrayLength() == 2 && h[0].GetProperty("clearedBy").GetString() == "Cleared by access key" && h[1].GetProperty("clearedBy").GetString()!.Contains("ERR 00"), "history: " + h);

        var used = c.Delete("/api/error-tables/acme");
        Assert.True(used.Status == 409 && used.Text.Contains("Projector (slot 1)"), "a table in use stays: " + used.Text);
        Assert.Equal(200, c.Put(url, new { name = "Beamer", kind = "com", target = "COM-01", tableId = "pjlink-class1", enabled = false }).Status, "changed");
        Assert.Equal("off", Device(c).GetProperty("status").GetString(), "off");
        Assert.Equal(200, c.Delete("/api/error-tables/acme").Status, "now it can go");
        Assert.Equal(200, c.Delete(url).Status, "removed");
        foreach (var part in new[] { "Added the error table", "are decoded now", "cleared the fault err 04", "Deleted the error table", "no longer decoded" })
            Assert.True(c.Get("/api/activity").Json.GetRawText().Contains(part), "in the activity feed: " + part);
    }

    [Test]
    public static void Mistakes_are_answered_in_plain_words()
    {
        using var s = new OpsTestServer();
        using var c = new SecClient(s, s.Key);
        Assert.Equal(400, c.Post("/api/error-tables", new { name = "x" }).Status, "no rules");
        Assert.Equal(400, c.Post("/api/error-tables", "nonsense").Status, "not JSON");
        Assert.Equal(413, c.Post("/api/error-tables/check", "\"" + new string('x', 2_200_000) + "\"").Status, "too big");
        var check = c.Post("/api/error-tables/check", new { rules = new[] { new { code = "1", match = "(", regex = true, title = "t" } } });
        Assert.True(check.Status == 200 && check.Json.GetProperty("errors").GetArrayLength() == 2 && check.Json.GetProperty("warnings").GetArrayLength() == 1, "everything at once: " + check.Text);
        Assert.Equal(404, c.Put("/api/error-tables/none", Table()).Status, "no such table to change");
        Assert.Equal(400, c.Put("/api/error-tables/pjlink-class1", Table()).Status, "a built-in one can't be changed");
        Assert.Equal(400, c.Delete("/api/error-tables/pjlink-class1").Status, "or deleted");
        Assert.Equal(404, c.Delete("/api/error-tables/none").Status, "none to delete");
        Assert.Equal(404, c.Get("/api/error-tables/none").Status, "none to read");
        Assert.Equal(400, c.Post("/api/slots/1/error-devices", Link(table: "none")).Status, "an unknown table");
        Assert.Equal(400, c.Post("/api/slots/1/error-devices", "null").Status, "nothing");
        Assert.Equal(400, c.Post("/api/slots/1/error-devices", new { kind = "tcp", target = "host:99999", tableId = "pjlink-class1" }).Status, "a wrong address");
        Assert.Equal(404, c.Put("/api/slots/1/error-devices/none", Link(table: "pjlink-class1")).Status, "no such device");
        Assert.True(c.Delete("/api/slots/1/error-devices/none").Status == 404 && c.Get("/api/slots/1/error-devices/none/history").Status == 404 && c.Post("/api/slots/1/error-devices/none/clear").Status == 404, "anywhere");
        Assert.Equal(404, c.Get("/api/slots/9/error-devices").Status, "no such slot");
        var t = c.Post("/api/error-tables/try", new { tableId = "pjlink-class1", text = "%1ERST=000010\\r" });
        Assert.Equal("ERST filter 1", t.Json.GetProperty("active")[0].GetProperty("code").GetString(), "try a saved one: " + t.Text);
        Assert.Equal("ERR 04", c.Post("/api/error-tables/try", new { table = Table(), text = "ERR 04\\r" }).Json.GetProperty("active")[0].GetProperty("code").GetString(), "or a pasted one");
        Assert.True(c.Post("/api/error-tables/try", new { tableId = "none", text = "x" }).Status == 400 && c.Post("/api/error-tables/try", new { tableId = "pjlink-class1" }).Status == 400, "table and text are needed");
    }

    [Test]
    public static void Roles_and_slots_are_kept_apart()
    {
        using var s = new OpsTestServer();
        using var admin = new SecClient(s, s.Key);
        admin.Post("/api/error-tables", Table());
        foreach (var n in new[] { 1, 2 }) { Assert.Equal(200, admin.Post($"/api/slots/{n}/error-devices", Link()).Status, "device in slot " + n); Port(s, n).RecordRx("ERR 04\r"); }
        Assert.Eventually(() => admin.Get("/api/device-faults").Json.GetProperty("devices").GetArrayLength() == 2, "both");
        var one = "/api/slots/1/error-devices/" + Device(admin).GetProperty("id").GetString();

        using var viewer = new SecClient(s, Token(s, "read-only"));
        Assert.True(viewer.Get("/api/slots/1/error-devices").Status == 200 && viewer.Get(one + "/history").Status == 200 && viewer.Post("/api/error-tables/try", new { tableId = "acme", text = "x" }).Status == 200, "a viewer reads and tries");
        Assert.True(viewer.Get("/api/error-tables").Json.GetProperty("problems").ValueKind == JsonValueKind.Null, "file problems are the Admin's");
        Assert.True(viewer.Post(one + "/clear").Status == 403 && viewer.Post("/api/slots/1/error-devices", Link()).Status == 403 && viewer.Delete(one).Status == 403, "and changes nothing");
        using var op = new SecClient(s, Token(s, "operator"));
        Assert.True(op.Post(one + "/clear").Status == 200 && op.Put(one, Link()).Status == 403, "an operator clears, but doesn't choose tables");
        using var prog = new SecClient(s, Token(s, "programmer", 1));
        Assert.Equal(200, prog.Put(one, Link()).Status, "a programmer chooses tables");
        Assert.True(prog.Post("/api/error-tables", Table(null)).Status == 403 && prog.Delete("/api/error-tables/acme").Status == 403, "but every slot shares the tables");
        using var limitedAdmin = new SecClient(s, Token(s, "admin", 1));
        Assert.Equal(403, limitedAdmin.Put("/api/error-tables/acme", Table()).Status, "nor may an Admin of one slot change them");

        Assert.Eventually(() => { Port(s, 1).RecordRx("ERR 04\r"); return prog.Get("/api/device-faults").Json.GetProperty("devices").GetArrayLength() == 1; }, "only its own slot's faults");
        Assert.Equal(1, prog.Get("/api/device-faults").Json.GetProperty("devices")[0].GetProperty("slot").GetInt32(), "slot 1");
        Assert.True(prog.Get("/api/slots/2/error-devices").Status == 403, "another slot is closed");

        using var m = new Mcp(s, Token(s, "programmer", 1));
        var list = m.Call("list_device_faults");
        Assert.True(!list.Error && list.Json.GetProperty("devices").EnumerateArray().All(d => d.GetProperty("slot").GetInt32() == 1), "MCP too: " + list.Text);
        Assert.True(m.Call("list_device_faults", ("slot", 2)).Error && m.Call("decode_port_errors", ("slot", 2), ("target", "COM-02"), ("tableId", "acme")).Error, "another slot is refused");
        Assert.True(m.Call("save_error_table", ("tableJson", JsonSerializer.Serialize(Table()))).Error, "tables need an Admin");
        using var ma = new Mcp(s, Token(s, "admin", 1, 3));
        Assert.True(ma.Call("save_error_table", ("tableJson", JsonSerializer.Serialize(Table()))).Text.Contains("limited to some slots"), "of every slot");
        using var mv = new Mcp(s, Token(s, "read-only", 3));
        Assert.True(!mv.Call("list_error_tables").Error && mv.Call("stop_decoding_port", ("slot", 3), ("deviceId", "x")).Error, "a reader reads");
    }

    [Test]
    public static void Mcp_makes_a_table_uses_it_and_stops()
    {
        using var s = new OpsTestServer();
        using var m = new Mcp(s, s.Key);
        var json = JsonSerializer.Serialize(Table(null));
        var tried = m.Call("try_error_table", ("text", "ERR 04\\r"), ("tableJson", json));
        Assert.True(!tried.Error && tried.Json.GetProperty("active")[0].GetProperty("title").GetString() == "Filter clogged", "tried first: " + tried.Text);
        var saved = m.Call("save_error_table", ("tableJson", json));
        Assert.True(!saved.Error && saved.Json.GetProperty("id").GetString() == "acme" && !saved.Json.GetProperty("replaced").GetBoolean(), "saved: " + saved.Text);
        Assert.True(m.Call("save_error_table", ("tableJson", "{\"name\":\"x\"}")).Text.Contains("no rules"), "a wrong one says why");
        Assert.True(m.Call("get_error_table", ("id", "acme")).Text.Contains("Clean the filter") && m.Call("get_error_table", ("id", "none")).Error, "read back");
        var port = Port(s);
        var d = m.Call("decode_port_errors", ("slot", 1), ("target", "COM-01"), ("tableId", "acme"), ("name", "Projector"));
        Assert.True(!d.Error, "decoded: " + d.Text);
        Assert.True(m.Call("decode_port_errors", ("slot", 1), ("target", "COM-02"), ("tableId", "none")).Error, "an unknown table");
        port.RecordRx("ERR 04\r", TrafficOrigin.Simulator);
        Assert.Eventually(() => m.Call("list_device_faults", ("slot", 1)).Json.GetProperty("devices")[0] is var x && x.GetProperty("status").GetString() == "faults" && x.GetProperty("simulated").GetBoolean(), "listed, as a simulator's");
        var h = m.Call("device_fault_history", ("slot", 1), ("deviceId", "projector"));
        Assert.Equal("Clean the filter.", h.Json.GetProperty("faults")[0].GetProperty("action").GetString(), "history by name: " + h.Text);
        var changed = m.Call("decode_port_errors", ("slot", 1), ("target", "COM-01"), ("tableId", "pjlink-class1"), ("id", "Projector"));
        Assert.True(!changed.Error && changed.Json.GetProperty("device").GetProperty("name").GetString() == "Projector", "changed, name kept: " + changed.Text);
        Assert.True(!m.Call("stop_decoding_port", ("slot", 1), ("deviceId", "Projector")).Error && m.Call("stop_decoding_port", ("slot", 1), ("deviceId", "Projector")).Error, "stopped once");
        Assert.True(s.Get("/api/activity").Json.EnumerateArray().Count(e => e.GetRawText().Contains("(MCP)")) == 4, "noted: " + s.Get("/api/activity").Text);
    }

    [Test]
    public static void Mcp_only_changes_slots_marked_for_testing()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        using var m = new Mcp(s, s.Key);
        Assert.True(m.Call("decode_port_errors", ("slot", 1), ("target", "COM-01"), ("tableId", "pjlink-class1")).Text.Contains("Allow AI testing"), "not marked");
        Assert.True(!m.Call("list_device_faults", ("slot", 1)).Error, "reading works");
        s.Post("/api/error-tables", Table()); s.Post("/api/slots/1/error-devices", Link());
        var json = JsonSerializer.Serialize(Table(title: "Other"));
        Assert.True(m.Call("save_error_table", ("tableJson", json)).Text.Contains("Allow AI testing"), "a table an unmarked slot uses stays as it is");
        Assert.True(s.Get("/api/error-tables/acme").Text.Contains("Filter clogged"), "unchanged");
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "marked");
        Assert.True(!m.Call("save_error_table", ("tableJson", json)).Error, "now it can");
    }

    [Test]
    public static void Tables_travel_with_export_import_and_git()
    {
        using var a = new OpsTestServer();
        a.Post("/api/error-tables", Table()); a.Post("/api/slots/1/error-devices", Link());
        var file = Path.Combine(Paths.TempData(), "all.openvp");
        using (var req = new HttpRequestMessage(HttpMethod.Post, a.Url + "/api/export") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") })
        using (var r = a.Http.Send(req)) File.WriteAllBytes(file, r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());

        using var b = new OpsTestServer();
        var prev = b.Upload("/api/import/preview", file);
        Assert.True(prev.Json.GetProperty("settings").EnumerateArray().Any(x => x.GetString() == "error tables"), "named in the preview: " + prev.Text);
        var done = b.Post("/api/import", new { previewId = prev.Json.GetProperty("previewId").GetString(), slots = new[] { 1 }, replaceSettings = true });
        Assert.Equal(200, done.Status, "imported: " + done.Text);
        var port = Port(b);
        port.RecordRx("ERR 04\r");
        Assert.Eventually(() => b.Get("/api/device-faults").Text.Contains("Filter clogged"), "works at once, without a restart: " + b.Get("/api/slots/1/error-devices").Text);

        using var g = new GitConfigSync(a.Dir, 3, () => []);
        Assert.True(g.Plan(g.Settings, []).ContainsKey("processor/" + ErrorTableStore.FileName), "in git");
    }

    [Test]
    public static void Alerts_of_other_slots_are_hidden_from_a_limited_account()
    {
        using var s = new OpsTestServer();
        Assert.Equal(200, s.Post("/api/error-tables", Table()).Status, "table");
        Assert.True(s.Post("/api/slots/1/error-devices", Link()).Status is 200 or 201, "decode slot 1's port");
        Port(s).ToProgramRx("ERR 04\r", TrafficOrigin.Device);
        Assert.Eventually(() => s.Get("/api/alerts").Json.GetProperty("active").GetArrayLength() == 1, "the fault is an alert");
        var id = s.Get("/api/alerts").Json.GetProperty("active")[0].GetProperty("id").GetString();

        using var own = new SecClient(s, Token(s, "programmer", 1));
        using var other = new SecClient(s, Token(s, "programmer", 2));
        Assert.Equal(1, own.Get("/api/alerts").Json.GetProperty("active").GetArrayLength(), "its own slot's");
        var j = other.Get("/api/alerts").Json;
        Assert.True(j.GetProperty("active").GetArrayLength() == 0 && j.GetProperty("history").GetArrayLength() == 0, "another slot's, nowhere");
        Assert.Equal(404, other.Post($"/api/alerts/{id}/mute", new { }).Status, "nor can it mute it");
        Assert.True(own.Post($"/api/alerts/{id}/ack", new { }).Status != 404, "its own it can handle");
    }
}
