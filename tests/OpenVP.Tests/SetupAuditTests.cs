using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Hub;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Setup;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>The setup audit: what a room lacks, the worst first, on the site, over REST and MCP, and rolled up on the hub.</summary>
public static class SetupAuditTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    private sealed class Runtime : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => "Boardroom";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    private static string Ids(IEnumerable<SetupGap> g) => string.Join(",", g.Select(x => x.Id));

    [Test]
    public static void Lists_what_is_missing_worst_first_until_it_is_there()
    {
        var dir = Paths.TempData(); var now = T0;
        using var p = new Processor(dir, 3); using var rooms = new RoomModels(p); using var checks = new RoomCheckService(p, clock: () => now); using var flight = new FlightRecorder(p);
        var backup = new BackupSettings { Enabled = false }; var alerts = AlertConfig.Default(); List<AlertView> told = []; List<ScheduleDef> schedules = []; var https = new HttpsSettings(); long? free = 100;
        var audit = new SetupAudit(p, new(checks) { Version = "1.2.3", Rooms = rooms, Flight = flight, Schedules = () => schedules, Backups = () => backup, AlertConfig = () => alerts, AlertHistory = () => told, Https = () => https, FreeDiskMb = () => free, Name = n => n == 1 ? "Board" : "" }, () => now);
        Assert.True(audit.Get() is { Rooms.Count: 0, Version: "1.2.3" } none && Ids(none.Whole) == "disk-space,backups", "no program: only OpenVP itself");
        foreach (var n in new[] { 1, 2 }) { var f = Path.Combine(dir, $"x{n}.lpz"); File.WriteAllText(f, "program"); p.Slot(n).Load(f, new Runtime()); p.Slot(n).Start(); }

        var r = audit.Get();
        Assert.True(r.Rooms.Count == 2 && r.Rooms[0].Name == "Board" && r.Rooms[1].Name == "Slot 2" && audit.Get(n => n == 2).Rooms.Single().Slot == 2, "rooms with a program, and only those asked for");
        Assert.Equal("alert-routes,nightly-check,crash-policy,device-watches,room-model,flight-recorder", Ids(r.Rooms[0].Gaps), "everything, the worst first, and no word about results when there is no check");
        Assert.True(r.Rooms[0].Gaps.All(g => g is { State: "missing", Why.Length: > 20, Text.Length: > 5 } && !g.Page.Contains('{')) && r.Rooms[0].Gaps.Single(g => g.Id == "device-watches").Page.Contains("slot=1"), "each says why, and where");
        Assert.True(r.Whole.Single(g => g.Id == "backups").Fix == "backup-on" && r.Rooms[0].Gaps.Where(g => g.Fix != null).Select(g => g.Fix).SequenceEqual(["nightly-check", "crash-restart", "flight-recorder-on"]), "what one click can do");
        Assert.Equal("disk-space,backups", string.Join(",", audit.Lacks(null)), "for the hub"); Assert.Equal(6, audit.Lacks(1).Count, "a room's"); Assert.Equal(0, audit.Lacks(3).Count, "no program");

        p.Slot(1).UpdateSettings(s => s with { Crash = new CrashPolicy { Mode = CrashPolicy.Limited } });
        flight.Enable(1);
        p.Slot(1).Io.DeviceWatches.Add(new DeviceWatchDef { Name = "TV", Kind = "com", Target = "COM-01" });
        var draft = rooms.Save(1, new RoomModel("Board", "", null, [new("d", "TV", "display"), new("e", "Amp", "dsp")]));
        rooms.Confirm(1, ["d"], "Sam", draft.Revision);
        Assert.True(audit.Get().Rooms[0].Gaps.Single(g => g.Id == "room-model").Text.StartsWith("1 of the 2"), "half confirmed isn't confirmed");
        rooms.Confirm(1, ["e"], "Sam", rooms.Get(1)!.Revision);
        var c = checks.Store.Add(1, new RoomCheck { Name = "Night", Suite = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).Check;
        schedules.Add(new ScheduleDef { Id = "s", Name = "Night", Enabled = true, Mode = "daily", Time = "02:00", Action = new ScheduleAction { Type = ScheduleAction.RunSuite, Slot = 1, CheckId = c.Id } });
        alerts = new AlertConfig { Channels = [new() { Id = "mail", Name = "Mail", Type = "email" }], Rules = [new() { Id = "r", Name = "all", Channels = ["mail"] }] };
        told = [new("a", "k", "test", null, AlertSeverity.Info, "t", "m", now, now, 1, "event", null, null, null, null, [new(now, "mail", "Mail", "test", "sent", null, 1, 5)])];
        backup = new BackupSettings { LastRun = now.AddHours(-9), LastOk = true }; free = 50_000;
        r = audit.Get();
        Assert.True(Ids(r.Rooms[0].Gaps) == "recent-green" && r.Whole.Count == 0, "only a result is missing: " + Ids(r.Rooms[0].Gaps) + " " + Ids(r.Whole));
        checks.RunAsync(new RoomCheckRequest(1, c.Id, Who: "Sam")).GetAwaiter().GetResult();
        Assert.True(audit.Get().Rooms[0] is { Gaps.Count: 0, Fine.Count: 7 }, "nothing is missing");
        Assert.Equal(6, audit.Lacks(1).Count, "the hub's copy is a minute old at most"); now += TimeSpan.FromMinutes(1); Assert.Equal(0, audit.Lacks(1).Count, "then it is made anew");

        https = new HttpsSettings { Enabled = true, NotAfter = now.AddDays(10), Source = "acme" }; backup = backup with { LastOk = false };
        Assert.True(audit.Get().Whole is [{ Id: "backups", Fix: "backup-now" }, { Id: "certificate" } cert] && cert.Text.Contains("2026-03-14") && cert.Text.Contains("by itself"), "runs out");
        https.NotAfter = now.AddDays(-1); Assert.True(audit.Get().Whole[1].Text.Contains("ran out"), "over"); https.NotAfter = null; Assert.True(audit.Get().Whole[1].Text.Contains("no certificate"), "none");
        https.NotAfter = now.AddDays(80); Assert.Equal("backups", Ids(audit.Get().Whole), "good");
        var loose = new SetupAudit(p, new(checks) { Unowned = n => n == 1 ? ["the trigger “Lamp” of slot 1"] : [] }, () => now).Get();
        Assert.True(loose.Rooms[0].Gaps.Single(g => g.Id == "owners") is { Severity: "medium", Missing: [var one] } own && one.Contains("Lamp") && own.Text.Contains("save it again") && loose.Rooms[1].Fine.Contains("owners") && loose.Whole.All(g => g.Id != "owners"), "what acts for nobody, where it is");
        var bare = new SetupAudit(p, new(checks), () => now).Get();
        Assert.True(Ids(bare.Whole) == "backups" && bare.Whole[0].Fix == null && bare.Rooms[0].Gaps[0] is { Id: "alert-routes" } off && off.Text.Contains("switched off"), "without alerts and backups");
    }

    [Test]
    public static void Hub_rolls_it_up_in_its_own_words()
    {
        static FleetRoom Room(int slot, string name, params string[]? lacks) => new(slot, name, "Boardroom", "aaaa", "Running", "green", "Fine.", T0, null, lacks);
        static HubSite Site(string id, string v) => new() { Id = id, Name = id.ToUpperInvariant(), KeyHash = "k", Version = v, LastSeen = T0, Created = T0 };
        var f = new Dictionary<string, (HubSite Site, HubSiteReport? Up, FleetReport Report)>
        {
            ["a"] = (Site("a", "0.3.0"), new("read-only", null, [], "0.3.0", T0.AddHours(-1)), new(1, [Room(1, "One", "nightly-check", "alert-routes"), Room(2, "Two")], ["backups"])),
            ["b"] = (Site("b", "0.2.0"), new("read-only", null, [], "0.2.0", T0.AddHours(-1)), new(1, [Room(1, "Three", "alert-routes"), Room(2, "Old", null)])),
            ["c"] = (Site("c", "0.1.0"), null, new(1, [Room(1, "Dark", "flight-recorder")], ["disk-space"])),
        };
        FleetBoard Board(FleetQuery? q = null) => FleetBoard.Build(f.Values.Select(x => x.Site), id => f[id].Up, id => new FleetHeard(f[id].Report, T0.AddMinutes(-1)), q ?? new(), T0);
        var b = Board();
        Assert.Equal("backups:1:A|alert-routes:2:A: One,B: Three|nightly-check:1:A: One|openvp-version:1:B", string.Join("|", b.Setup.Select(g => $"{g.Id}:{g.Count}:{string.Join(",", g.Where)}")), "worst first, without the site that is offline");
        Assert.True(b.Setup[0] is { Sites: true, Severity: "high", Why.Length: > 20 } && !b.Setup[1].Sites && b.SetupUnknown == 2 && b.Summary.Lacking == 2, $"counts: {b.SetupUnknown} {b.Summary.Lacking}");
        Assert.Equal("One,Three", string.Join(",", Board(new(Only: "setup")).Rows.Select(r => r.Room).Order()), "only those"); Assert.Equal(4, Board(new(Search: "one")).Setup.Count, "a filter doesn't change it");

        static FleetReport Read(string j) => FleetReport.Read(JsonDocument.Parse(j).RootElement);
        var r = Read("""{"v":1,"lacks":["backups","<b>","alert-routes",null],"rooms":[{"slot":1,"lacks":["alert-routes","backups","openvp-version","x","alert-routes"]},{"slot":2},{"slot":3,"lacks":[]}]}""");
        Assert.True(string.Join(",", r.Lacks!) == "backups" && string.Join(",", r.Rooms![0].Lacks!) == "alert-routes" && r.Rooms[1].Lacks == null && r.Rooms[2].Lacks!.Count == 0, "only known names, and not saying isn't the same as nothing: " + JsonSerializer.Serialize(r));
        Assert.True(Read(JsonSerializer.Serialize(r, HubLink.Json)).Rooms![2].Lacks!.Count == 0, "and stays so over the link");
    }

    [Test]
    public static void Server_shows_it_to_whom_it_belongs_and_the_fixes_are_the_settings_themselves()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        string Token(string scope, params int[] slots) => s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
        var (roKey, twoKey) = (Token("read-only"), Token("admin", 2));
        using var none = new SecClient(s); using var ro = new SecClient(s, roKey); using var two = new SecClient(s, twoKey);
        Assert.Equal(401, none.Get("/api/health/setup").Status, "not without signing in");
        var all = ro.Get("/api/health/setup");
        List<string> Missing(int slot) => ro.Get("/api/health/setup").Json.GetProperty("rooms").EnumerateArray().Single(r => r.GetProperty("slot").GetInt32() == slot).GetProperty("gaps").EnumerateArray().Select(g => g.GetProperty("id").GetString()!).ToList();
        Assert.True(all.Json.GetProperty("rooms").GetArrayLength() == 2 && Missing(1).Contains("flight-recorder") && Missing(1).Contains("crash-policy") && Missing(1).Contains("known-good") && !all.Text.Contains(s.Dir), all.Text);
        Assert.True(two.Get("/api/health/setup").Json.GetProperty("rooms").EnumerateArray().Single().GetProperty("slot").GetInt32() == 2, "only its slot");

        Assert.True(ro.Put("/api/slots/1/flight/settings", new { enabled = true }).Status == 403 && ro.Put("/api/slots/1/settings", new { crash = new { mode = "limited" } }).Status == 403, "a fix needs what the setting needs");
        Assert.Equal(200, s.Put("/api/slots/1/flight/settings", new { enabled = true }).Status, "the recorder");
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { crash = new { mode = "limited", maxRestarts = 3, windowMinutes = 10 } }).Status, "the crash policy");
        Assert.True(!Missing(1).Contains("flight-recorder") && !Missing(1).Contains("crash-policy") && Missing(2).Contains("crash-policy"), "done");
        Assert.True(s.Post("/api/backups/run").Status == 200 && !s.Get("/api/health/setup").Text.Contains("\"backup-now\""), "backed up");

        (bool Error, string Text) Ask(string key, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("get_room_health", args).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(roKey, new() { ["setup"] = true, ["slot"] = 1 }) is { Error: false } m && m.Text.Contains("known-good") && m.Text.Contains("\"slot\":1") && !m.Text.Contains("\"slot\":2"), "over MCP");
        Assert.True(Ask(twoKey, new() { ["setup"] = true, ["slot"] = 1 }).Error && !Ask(twoKey, new() { ["setup"] = true }).Text.Contains("\"slot\":1"), "and only for its slots");
        Assert.True(s.Get("/health.html").Text.Contains("tab-setup") && s.Get("/help.html").Text.Contains("<b>Setup</b>"), "on the pages");
    }
}
