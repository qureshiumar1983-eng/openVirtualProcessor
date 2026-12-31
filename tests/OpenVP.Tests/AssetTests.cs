using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Assets;
using OpenVP.Core.Integrations;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>Asset records: where values come from, what changed, the timing flag, warranty reminders, CSV, and the API with its permissions.</summary>
public static class AssetTests
{
    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly FakeDispatcher Sent = new();
        public readonly AlertEngine Alerts;
        public readonly List<string> Noticed = new();
        public RoomWearService? W;
        public AssetService S;
        public Rig(object[]? faults = null, int watchedDays = 0)
        {
            P = new Processor(Dir, 2);
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            var config = new AlertConfigStore(Dir, new SecretStore(Dir));
            Alerts = new AlertEngine(() => config.Current, Sent, null, () => Now, TimeZoneInfo.Utc);
            Rooms.Save(1, new RoomModel("Boardroom", "", null, [new("panel", "Panel", "touchpanel", Connection: new(IpId: "03")), new("proj", "Projector", "projector", "Acme", "P-1", new(Socket: "10.0.0.5:4352")), new("maybe", "Maybe", "camera")]));
            Rooms.Confirm(1, ["panel", "proj"], "Sam");
            if (faults != null)
            {
                var dir = Directory.CreateDirectory(Path.Combine(Dir, "history", "wear")).FullName;
                var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                File.WriteAllText(Path.Combine(dir, "slot01.json"), JsonSerializer.Serialize(new { since = Now.AddDays(-60), today = DateOnly.FromDateTime(Now.UtcDateTime), faults }, web));
                File.WriteAllLines(Path.Combine(dir, "slot01-days.jsonl"), Enumerable.Range(1, watchedDays).Reverse().Select(i => JsonSerializer.Serialize(new { date = DateOnly.FromDateTime(Now.UtcDateTime).AddDays(-i), watchedSeconds = 3600, devices = new { } }, web)));
                W = new RoomWearService(P, Rooms, clock: () => Now, zone: TimeZoneInfo.Utc, autoStart: false);
            }
            S = New();
        }
        public AssetService New() { var s = new AssetService(P, Rooms, W, Alerts, _ => "Boardroom", TimeZoneInfo.Utc, () => Now, autoStart: false); s.Noticed += (_, t) => Noticed.Add(t); return s; }
        public AssetView Get(string id) => S.Get(1).Assets.Single(a => a.Id == id);
        public AssetView Save(string? id, params (string, string?)[] v) => S.Save(1, id, v.ToDictionary(x => x.Item1, x => x.Item2), "Kim", "console");
        public void Dispose() { S.Dispose(); W?.Dispose(); Rooms.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static object Fault(DateTimeOffset at, string device = "proj", bool seen = true) => new { device, kind = "silent", start = at, startSeen = seen, end = at.AddHours(1), endSeen = true };

    [Test]
    public static void Values_come_from_the_model_the_device_and_a_person_in_that_order()
    {
        using var r = new Rig();
        Assert.True(r.S.Get(1) is { Suggested: 1 } room && room.Assets.Count == 2, "only what a person confirmed");
        Assert.True(r.Get("proj") is var p && p["maker"] == "Acme" && p["address"] == "10.0.0.5" && p.Fields["model"].From == "model" && p.Connection == "network, 10.0.0.5:4352" && p["serial"] == null, "from the room model");
        var dev = r.P.Slot(1).RegisterDevice(3, "Panel", "");
        dev.AttachConnection(new DeviceConnection("Web panel", "10.0.0.99") { Model = "Browser", Firmware = "9" });
        r.S.Tick();
        Assert.True(r.Get("panel")["model"] == null, "a browser isn't the panel");
        var c = new DeviceConnection("CIP", "::ffff:10.0.0.7") { Model = "TP-10", Firmware = "1.0" };
        dev.AttachConnection(c); r.S.Tick();
        Assert.True(r.Get("panel") is var a && a["model"] == "TP-10" && a["address"] == "10.0.0.7" && a.Fields["firmware"].From == "device" && r.S.History(1).Count == 0, "it said so itself, and that isn't a change");
        r.Save("panel", ("firmware", "1.0"), ("serial", "A1"));
        c.Firmware = "1.1"; r.Now = r.Now.AddHours(2); r.S.Tick();
        Assert.True(r.Get("panel") is var b && b["firmware"] == "1.1" && b.Flags.Count == 0, "what OpenVP knew itself wasn't written down, so it follows");
        var h = r.S.History(1)[0];
        Assert.True(h is { Field: "firmware", From: "1.0", To: "1.1", Source: "device" } && h.Before == h.Time.AddHours(-2) && r.Noticed.Single().Contains("1.1"), "a change with the time in which it happened");
        r.Save("panel", ("firmware", "0.9"));
        Assert.True(r.Get("panel").Flags.Single() is { Kind: "differs" } d && d.Text.Contains("0.9") && d.Text.Contains("1.1"), "the device says something else");
        r.Save("panel", ("firmware", null));
        Assert.True(r.Get("panel").Flags.Count == 0, "taken away again");
        r.S.Dispose(); r.S = r.New();
        Assert.True(r.Get("panel") is var e && e["firmware"] == "1.1" && e["serial"] == "A1" && r.S.History(1).Count == 4, "kept: " + r.S.History(1).Count);
    }

    [Test]
    public static void Records_are_checked_and_hold_no_passwords()
    {
        using var r = new Rig();
        foreach (var (f, v) in new[] { ("password", "x"), ("notes", "Password: hunter2"), ("notes", "admin pwd=abc"), ("notes", "PIN 12345"), ("address", "http://joe:secret@10.0.0.1"), ("installed", "1/2/2026"), ("kind", "toaster"), ("serial", new string('x', 101)) })
            Assert.Throws<ArgumentException>(() => r.Save("proj", (f, v)));
        Assert.Throws<KeyNotFoundException>(() => r.Save("maybe", ("serial", "1")));
        Assert.Throws<ArgumentException>(() => r.Save(null, ("serial", "1")));
        Assert.Throws<ArgumentException>(() => r.Save("proj", ("installed", "2026-01-01"), ("warrantyEnds", "2025-01-01")));
        Assert.Throws<ArgumentException>(() => r.S.Save(1, "proj", new Dictionary<string, string?> { ["serial"] = "1" }, "Kim", "console", new DateOnly(2027, 1, 1)));
        Assert.Equal(0, r.S.History(1).Count, "nothing was saved");
        var x = r.Save(null, ("name", "Power supply"), ("kind", "Other"), ("serial", "S1"), ("notes", "HDMI pin 19 bent"));
        r.Save("proj", ("serial", "s1"));
        Assert.True(!x.InModel && r.Get("proj").Flags.Single() is { Kind: "serial" } s && s.Text.Contains("Power supply"), "the same serial number twice");
        Assert.True(r.S.Delete(1, x.Id, "Kim", "console") == "Power supply" && r.S.Delete(1, x.Id, "Kim", "console") == null && r.S.History(1)[0].Field == "removed", "deleted once, and noted");
        r.Rooms.Save(1, new RoomModel("Boardroom"));
        Assert.True(r.S.Get(1).Assets.Single() is { Id: "proj", InModel: false } gone && gone.Flags.Single().Kind == "gone", "a record outlives the room model");
        r.S.Dispose();
        var file = Path.Combine(OpenVP.Core.Ops.DataLayout.SlotFolder(r.P.DataDirectory, 1), "assets", "assets.json");
        File.WriteAllText(file, """{"assets":[null,{"id":"a"},{"id":"b","values":{"serial":"1","nope":"x","notes":"password: x"}}]}""");
        r.S = r.New();
        Assert.True(r.S.Get(1).Assets.Single() is var kept && kept["serial"] == "1" && kept["notes"] == null, "nonsense is left out");
        r.S.Dispose(); File.WriteAllText(file, "{ half"); r.S = r.New();
        Assert.True(r.S.Get(1).Problem!.Contains(".bad") && File.Exists(file + ".bad"), "said so, and kept");
    }

    [Test]
    public static void Faults_after_a_change_are_shown_as_timing_only_when_it_was_seen()
    {
        var day = new DateTimeOffset(2026, 3, 4, 0, 0, 0, TimeSpan.Zero);
        AssetFlag? After(object[] faults, int watched, DateOnly? on)
        {
            using var r = new Rig(faults, watched);
            r.Save("proj", ("firmware", "1.0"));
            r.S.Save(1, "proj", new Dictionary<string, string?> { ["firmware"] = "1.1" }, "Kim", "console", on);
            return r.Get("proj").Flags.FirstOrDefault(f => f.Kind == "timing");
        }
        var changed = new DateOnly(2026, 3, 1);
        var f = After([Fault(day.AddDays(-2).AddHours(10)), Fault(day.AddDays(-1))], 30, changed);
        Assert.True(f is { Title: "The firmware changed the day before the faults began" } && f.Text.Contains("from 1.0 to 1.1") && f.Text.Contains("2 faults") && f.Text.Contains("14 of them") && f.Text.EndsWith("timing, not proof."), f?.Title + " " + f?.Text);
        Assert.True(After([Fault(day.AddDays(-10)), Fault(day.AddDays(-2))], 30, changed) == null, "there were faults before");
        Assert.True(After([Fault(day.AddDays(-2))], 2, changed) == null, "nobody was watching before");
        Assert.True(After([Fault(day.AddDays(-2), seen: false)], 30, changed) == null, "nobody saw it begin");
        Assert.True(After([Fault(day.AddDays(-2), "panel")], 30, changed) == null, "another device");
        Assert.True(After([], 30, changed) == null, "no fault");
        Assert.True(After([Fault(day.AddHours(9.5))], 30, null) == null, "not yet");
        using var late = new Rig([Fault(day.AddHours(9.5))], 30);
        late.Save("proj", ("firmware", "1.0")); late.Save("proj", ("firmware", "1.1")); late.Now = late.Now.AddHours(3);
        Assert.True(late.Get("proj").Flags.Single() is { Title: "The firmware was noted as changed on the day the faults began" } n && n.Text.Contains("isn't known"), "written down isn't changed");
    }

    [Test]
    public static void A_warranty_is_mentioned_twice_before_it_ends_and_once_after()
    {
        using var r = new Rig();
        r.Save("proj", ("warrantyEnds", "2026-06-04"));
        r.S.Tick(); Assert.Equal(0, r.Sent.Count, "not yet");
        var said = new List<string>();
        for (var i = 0; i < 135; i++) { var had = r.Sent.Count; r.Now = r.Now.AddDays(1); r.S.Tick(); r.S.Tick(); if (r.Sent.Count > had) said.Add($"{r.Now:MM-dd} {r.Sent.Sent[^1].Note.Event}"); }
        Assert.Equal("04-05 raised,05-21 raised,06-05 raised,07-05 resolved", string.Join(",", said).Replace("reminder", "raised"), "when");
        Assert.True(r.Sent.Sent[0].Note.Text.Contains("Projector: ends 2026-06-04"), r.Sent.Sent[0].Note.Text);
        Assert.True(r.Get("proj").Flags.Single().Title == "The warranty has ended", "shown");
    }

    [Test]
    public static void Csv_goes_out_and_comes_back_all_or_nothing()
    {
        using var r = new Rig();
        r.Save("proj", ("serial", "=1+1"), ("notes", "a \"b\", c\nd"));
        string Csv() => AssetCsv.Write([("Board, room", r.S.Get(1))]);
        Assert.True(Csv().Contains("'=1+1") && Csv().Contains("\"a \"\"b\"\", c\nd\""), Csv());
        Assert.True(r.S.Import(1, "\uFEFF" + Csv(), "Kim", true) is { Applied: true } same && same.Rows.All(x => x.Action == "same") && r.S.History(1).Count == 2, "the same file changes nothing");
        var text = "Name;Serial number;Warranty until;Password;slot\nPROJECTOR;S-9;2030-01-31;geheim;1\nAmplifier;S-10;;x;1\nElsewhere;S-11;;;2\n";
        var dry = r.S.Import(1, text, "Kim", false);
        Assert.True(dry is { Applied: false, Errors.Count: 0, OtherSlots: 1 } && dry.Ignored.Single() == "Password" && string.Join(",", dry.Rows.Select(x => x.Action)) == "change,add" && r.Get("proj")["serial"] == "=1+1", "only looked");
        var bad = r.S.Import(1, text + "Projector;S-12;;;1\nLamp;S-13;soon;;1\n", "Kim", true);
        Assert.True(!bad.Applied && bad.Errors.Count == 2 && bad.Errors[1].StartsWith("Line 6") && r.S.Get(1).Assets.Count == 2, string.Join(" | ", bad.Errors));
        Assert.True(r.S.Import(1, text, "Kim", true).Applied && r.Get("proj") is var p && p["serial"] == "S-9" && p["notes"] != null && r.S.Get(1).Assets.Count == 3, "taken over; an empty cell keeps what was there");
        Assert.True(!File.ReadAllText(Path.Combine(OpenVP.Core.Ops.DataLayout.SlotFolder(r.P.DataDirectory, 1), "assets", "assets.json")).Contains("geheim"), "no password on disk");
        foreach (var no in new[] { "", "a,b\n1,2", "name,name\nx,y", "name\n\"x" }) Assert.Throws<ArgumentException>(() => r.S.Import(1, no, "Kim", false));
    }

    // ---------------------------------------------------------------- the server

    private const string Url = "/api/slots/1/assets";
    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rest_and_mcp_keep_to_permissions_and_slots()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var two = new SecClient(s, Token(s, "admin", 2));
        var body = new { name = "Amp <b>", serial = "SER-1" };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403) })
        {
            Assert.Equal(want, c.Post(Url, body).Status, "adding"); Assert.Equal(want, c.Post(Url + "/import", new { csv = "name\nx", apply = true }).Status, "importing");
        }
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        var made = prog.Post(Url, body);
        Assert.True(made.Status == 200 && made.Json.GetProperty("fields").GetProperty("serial").GetProperty("value").GetString() == "SER-1", "added, also in a locked slot: " + made.Text);
        s.Delete("/api/slots/1/lock");
        var id = made.Json.GetProperty("id").GetString()!;
        foreach (var bad in new object[] { new { serial = 5 }, new { nope = "x" }, new { on = "tomorrow", serial = "x" }, new { notes = "password: x" }, new { } }) Assert.Equal(400, prog.Put($"{Url}/{id}", bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        Assert.True(prog.Put($"{Url}/nope", new { serial = "x" }).Status == 404 && ro.Put($"{Url}/{id}", new { serial = "x" }).Status == 403 && ro.Delete($"{Url}/{id}").Status == 403, "refused");
        Assert.True(prog.Post(Url + "/import", new { csv = "name,serial\nAmp <b>,SER-2", apply = true }).Json.GetProperty("applied").GetBoolean() && prog.Post(Url + "/import", new { csv = 1 }).Status == 400, "imported");
        Assert.True(ro.Get(Url).Text.Contains("SER-2") && ro.Get(Url + "/export").Text.Contains("SER-2") && ro.Get("/api/health/assets/export").Text.Contains("SER-2"), "read");
        Assert.True(two.Get(Url).Status == 403 && two.Get(Url + "/export").Status == 403 && !two.Get("/api/health/assets").Text.Contains("SER-2") && !two.Get("/api/health/assets/export").Text.Contains("SER-2"), "not somebody else's room");
        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var x = c.CallToolAsync("room_assets", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (x.IsError == true, string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(two.Bearer!, new { action = "list" }) is { Error: false } l && !l.Text.Contains("SER-2") && Ask(two.Bearer!, new { action = "list", slot = 1 }).Error && Ask(ro.Bearer!, new { action = "save", slot = 1, id, values = new { serial = "x" } }).Error, "the same over MCP");
        Assert.True(Ask(s.Key, new { action = "save", slot = 1, id, values = new { firmware = "2.0" }, on = "2026-01-02" }) is { Error: false } saved && saved.Text.Contains("2.0") && Ask(s.Key, new { action = "save", slot = 1, id, values = new { notes = "password: x" } }).Error, "saved");
        Assert.True(!Ask(s.Key, new { action = "delete", slot = 1, id }).Error && !ro.Get(Url + "/export").Text.Contains("SER-2") && ro.Get(Url).Json.GetProperty("history").GetArrayLength() >= 4, "deleted, with its history kept");
        var feed = s.Get("/api/activity").Text;
        foreach (var a in new[] { "asset.save", "asset.import", "asset.delete" }) Assert.True(feed.Contains(a), "in the feed: " + a);
        Assert.True(s.Get("/health.html").Text.Contains("tab-assets") && s.Get("/api/alerts/config").Text.Contains("warranty.ending"), "on the pages");
    }
}
