using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>The hub's fleet board: what a site reports, how the hub keeps and judges it, and who sees what.</summary>
public static class FleetTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
    private static HubSite Site(string id, string? version = "0.2.0", string? key = "k") => new() { Id = id, Name = id.ToUpperInvariant(), KeyHash = key, Version = version, LastSeen = T0, Created = T0.AddDays(-9) };
    private static HubSiteReport Up(string version = "0.2.0", params HubProgram[] programs) => new("read-only", null, programs, version, T0.AddHours(-1));
    private static FleetRoom Room(int slot, string name, string status = "green", string id = "aaaa", string program = "Boardroom", string state = "Running", DateTimeOffset? last = null, params FleetDevice[] devices) =>
        new(slot, name, program, id, state, status, status == "green" ? "The room check passed." : "“Morning”: 1 of 2 tests failed.", last ?? T0.AddHours(-2), devices);
    private static FleetHeard Heard(params FleetRoom[] rooms) => new(new FleetReport(1, rooms), T0.AddMinutes(-1));

    private static FleetBoard Board(Dictionary<string, (HubSite Site, HubSiteReport? Up, FleetHeard? Heard)> f, FleetQuery? q = null) =>
        FleetBoard.Build(f.Values.Select(x => x.Site), id => f[id].Up, id => f[id].Heard, q ?? new(), T0);

    // ------------------------------------------------------------------ the board

    [Test]
    public static void Fleet_board_puts_the_worst_first_and_offline_is_unknown()
    {
        var tv = new FleetDevice("Display", "notAnswering", "display", "Acme", "X1", T0, 3);
        var f = new Dictionary<string, (HubSite, HubSiteReport?, FleetHeard?)>
        {
            ["a"] = (Site("a"), Up(), Heard(Room(1, "Good"), Room(2, "Old", "amber"), Room(3, "Bad", "red"))),
            ["b"] = (Site("b"), null, Heard(Room(1, "Dark", "red"))),
            ["c"] = (Site("c", "0.1.0"), Up("0.1.0"), Heard(Room(1, "Silent", devices: [tv]), Room(2, "Crashed", state: "Error"), Room(3, "Off", state: "Stopped"))),
        };
        var b = Board(f);
        Assert.Equal("Silent,Crashed,Bad,Dark,Off,Old,Good", string.Join(",", b.Rows.Select(r => r.Room)), "order");
        Assert.Equal(new FleetSummary(3, 2, 7, 3, 1, 2, 1, 0, 1, 1), b.Summary, "counts");
        var dark = b.Rows.Single(r => r.Room == "Dark");
        Assert.True(dark.Status == "unknown" && dark.Reason.Contains("offline. Last seen 2026-03-04 12:00 UTC") && dark.Before!.StartsWith("red: ") && !dark.Online && dark.LastChecked != null, "offline: " + dark);
        Assert.True(b.Rows[0].Status == "red" && b.Rows[0].Reason == "“Display” isn't answering." && b.Rows[0].OldVersion, "a silent device makes a room red though its check passed: " + b.Rows[0]);
        Assert.Equal("Acme X1/1/1/3/C: Silent", string.Join(";", b.Models.Select(m => $"{m.Model}/{m.Total}/{m.NotAnswering}/{m.Failures}/{string.Join(",", m.Rooms)}")), "models");

        Assert.Equal("Bad", string.Join(",", Board(f, new("a bad")).Rows.Select(r => r.Room)), "every word");
        Assert.Equal("Silent", string.Join(",", Board(f, new("x1")).Rows.Select(r => r.Room)), "by device model");
        Assert.Equal("Dark", string.Join(",", Board(f, new(Status: "Unknown")).Rows.Select(r => r.Room)), "status");
        Assert.Equal("Silent", string.Join(",", Board(f, new(Only: "devices")).Rows.Select(r => r.Room)), "devices");
        Assert.Equal(3, Board(f, new(Only: "oldversion")).Matching, "old version");
        var cut = Board(f, new(Limit: 2)); Assert.True(cut.Rows.Count == 2 && cut.Matching == 7 && cut.Summary.Rooms == 7, "limit keeps the counts");
        Assert.Throws<ArgumentException>(() => Board(f, new(Status: "bad")));
        Assert.Throws<ArgumentException>(() => Board(f, new(Only: "x")));
    }

    [Test]
    public static void Fleet_board_says_why_a_site_is_unknown()
    {
        string Why(HubSite s, HubSiteReport? up, FleetHeard? heard) => Board(new() { [s.Id] = (s, up, heard) }).Rows.Single() is { Status: "unknown" } r ? $"{r.Slot}|{r.Reason}" : "known";
        Assert.True(Why(Site("a", key: null), null, null).StartsWith("|This site isn't set up"), "no key");
        Assert.True(Why(Site("a") with { LastSeen = null }, null, null).Contains("never connected"), "never");
        Assert.True(Why(Site("a"), Up(programs: new HubProgram(4, "Room", "P", "Running")), null).StartsWith("4|The site doesn't report"), "an older OpenVP still says what is loaded");
        Assert.True(Why(Site("a"), Up() with { Since = T0.AddSeconds(-5) }, null).Contains("just connected"), "wait a moment");
        Assert.True(Why(Site("a"), Up() with { Since = T0.AddMinutes(-10) }, Heard(Room(1, "R")) with { Received = T0.AddMinutes(-20) }).Contains("doesn't report"), "a report from an earlier connection doesn't count");
        Assert.True(Why(Site("a"), Up(), Heard(Room(1, "R")) with { Received = T0.AddMinutes(-16) }).Contains("hasn't reported its health since"), "out of date");
        Assert.True(Why(Site("a"), Up(), Heard(Room(1, "R")) with { Newer = true }).Contains("Update the hub"), "newer format");
        Assert.True(Board(new() { ["a"] = (Site("a"), Up(), Heard()) }).Rows.Single() is { Status: "amber", Slot: null }, "nothing loaded");
    }

    [Test]
    public static void Fleet_board_finds_the_rooms_with_another_program_version()
    {
        var f = new Dictionary<string, (HubSite, HubSiteReport?, FleetHeard?)>
        {
            ["a"] = (Site("a"), Up(), Heard(Room(1, "A1"), Room(2, "A2", id: "bbbb"), Room(3, "Other", id: "cccc", program: "Lobby"))),
            ["b"] = (Site("b"), Up(), Heard(Room(1, "B1"))),
            ["c"] = (Site("c"), null, Heard(Room(1, "C1", id: "dddd"))),
        };
        var b = Board(f, new(Only: "drift"));
        Assert.True(b.Rows.Single() is { Room: "A2" } r && r.Drift!.Contains("2 of 3"), "the odd one out, without the offline site: " + b.Rows[0]);
        f.Remove("b");
        Assert.Equal("A1,A2", string.Join(",", Board(f, new(Only: "drift")).Rows.Select(x => x.Room).Order()), "one against one: neither is called right");
    }

    // ------------------------------------------------------------------ reading and keeping reports

    [Test]
    public static void Fleet_report_is_cleaned_and_versions_are_checked()
    {
        static FleetReport Read(string j) => FleetReport.Read(JsonDocument.Parse(j).RootElement);
        var r = Read("""{"v":1,"later":{"x":1},"rooms":[null,{"slot":1,"name":"a\u0000b\u202e","state":"Running","status":"purple","reason":"R","devices":[{"name":"D","state":"on fire","failures":-4}]},{"slot":1,"status":"green"}]}""");
        Assert.True(r.Rooms!.Count == 1 && r.Rooms[0].Name == "a b" && r.Rooms[0].Status == "amber" && r.Rooms[0].Devices![0] is { State: "unknown", Failures: 0 }, "cleaned: " + JsonSerializer.Serialize(r));
        Assert.Throws<NotSupportedException>(() => Read("""{"v":2,"rooms":[]}"""));
        foreach (var bad in new[] { "[]", "{}", """{"v":"1"}""", """{"v":1,"rooms":5}""" }) Assert.Throws<InvalidDataException>(() => Read(bad));
        var big = new FleetReport(1, Enumerable.Range(1, 300).Select(i => Room(i, new string('x', 9999), devices: Enumerable.Range(0, 300).Select(_ => new FleetDevice(new string('y', 999), "answering")).ToArray())).ToList());
        var cut = FleetReport.Read(JsonSerializer.SerializeToElement(big, HubLink.Json));
        Assert.True(cut.Rooms!.Count == 100 && cut.Rooms.Sum(x => x.Devices?.Count ?? 0) == 500 && cut.Rooms[0].Name!.Length == 100, "bounded");
    }

    [Test]
    public static void Fleet_reports_survive_a_restart_and_a_damaged_file()
    {
        var dir = Paths.TempData(); var now = DateTimeOffset.UtcNow.AddMinutes(1); const string inst = "0123456789abcdef";
        var hub = new HubStore(dir); var st = new FleetStore(dir, hub, () => now);
        HubSite Join(string n) { var (s, code) = hub.AddSite(n); return hub.Enroll(code, inst, "1")!.Value.Site; }
        var (a, b) = (Join("A"), Join("B"));
        static JsonElement J(string name, int v = 1) => JsonSerializer.SerializeToElement(new FleetReport(v, [Room(1, name)]), HubLink.Json);
        st.Accept(a, J("one")); st.Accept(b, J("two"));
        now += TimeSpan.FromSeconds(5); st.Accept(a, J("newer"));
        Assert.Equal("one", new FleetStore(dir, hub).Get(a.Id)!.Report!.Rooms![0].Name, "not written on every report");
        st.Flush(a.Id);
        Assert.Equal("newer", new FleetStore(dir, hub).Get(a.Id)!.Report!.Rooms![0].Name, "written when the link ends");
        st.Accept(a, J("x", 2));
        Assert.True(st.Get(a.Id) is { Newer: true, Report: not null }, "a newer format keeps the old report");
        st.Accept(a, JsonSerializer.SerializeToElement("junk")); Assert.True(st.Get(a.Id)!.Newer, "junk is dropped");
        st.Accept(a with { KeyHash = "old" }, J("stale")); Assert.True(st.Get(a.Id)!.Report!.Rooms![0].Name == "newer", "a link with a replaced key can't report");
        var files = Directory.GetFiles(Path.Combine(dir, "fleet")); Assert.Equal(2, files.Length, "a file each");
        File.WriteAllText(files.Single(f => File.ReadAllText(f).Contains("two")), "{ damaged");
        var again = new FleetStore(dir, hub); Assert.True(again.Get(b.Id) == null && again.Get(a.Id) != null, "one damaged file costs only that site");
        hub.RemoveSite(a.Id); st.Forget(a.Id);
        Assert.True(st.Get(a.Id) == null && Directory.GetFiles(Path.Combine(dir, "fleet")).Length == 1, "forgotten with the site");
        Directory.Delete(dir, true);
    }

    // ------------------------------------------------------------------ what a site says

    private sealed class FakeRuntime : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => "Boardroom";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [new SignalInfo("Room_On", SigKind.Digital, false), new SignalInfo("d10", SigKind.Digital, false)];
        public bool TrySetSignal(string name, object value) => false;
    }

    [Test]
    public static void Fleet_reporter_sums_up_a_slot_in_plain_words()
    {
        var dir = Paths.TempData(); var now = T0;
        using var p = new Processor(dir, 2);
        var file = Path.Combine(dir, "x.lpz"); File.WriteAllText(file, "program");
        p.Slot(1).Load(file, new FakeRuntime()); p.Slot(1).Start();
        var io = p.Slot(1).Io; io.DeviceWatches.UseClock(() => now);
        var port = io.Ports.Open("IP-ID-11/Slot-08/COM-01", "COM 1", _ => { });
        using var alerts = new AlertEngine(() => new AlertConfig(), new FakeDispatcher(), null, () => now, TimeZoneInfo.Utc);
        using var checks = new RoomCheckService(p, clock: () => now); using var rooms = new RoomModels(p);
        var rep = new FleetReporter(p, checks, rooms, alerts, () => now);

        var r = rep.Build(null).Rooms!.Single();
        Assert.True(r is { Slot: 1, Status: "amber", Reason: "No room check is set up.", Program: "Boardroom", State: "Running", Devices: null }, "no checks: " + r);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("program"))).ToLowerInvariant()[..12], r.ProgramId, "the program's fingerprint");
        Assert.Equal(0, rep.Build([2]).Rooms!.Count, "a slot that isn't shared is left out");

        var c = checks.Store.Add(1, new OpenVP.Core.Ops.RoomCheck { Name = "Morning", Suite = """{"name":"x","tests":[{"name":"ok","steps":[{"wait":1}]},{"name":"Display turns on","steps":[{"expect":"Room_On","value":true,"timeoutMs":10}]}]}""" }).Check;
        Assert.Equal(RoomHealth.Red, checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult().Status, "red");
        r = rep.Build(null).Rooms!.Single();
        Assert.True(r.Status == "red" && r.Reason == "“Morning”: 1 of 2 tests failed: “Display turns on”." && r.LastChecked == T0, "no signal, step or value: " + r.Reason);
        checks.Store.Update(1, c.Id, x => x with { Suite = """{"name":"x","tests":[{"name":"Room_On goes high","steps":[{"expect":"Room_On","value":true,"timeoutMs":10}]}]}""" });
        now += TimeSpan.FromMinutes(1); checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult();
        Assert.Equal("“Morning”: its test failed.", rep.Build(null).Rooms!.Single().Reason, "a test named after a signal isn't quoted");

        var w = io.DeviceWatches.Add(new DeviceWatchDef { Name = "TV", Kind = "com", Target = "COM-01", ReplyWithinMs = 1000, Misses = 1 }).Watch;
        io.DeviceWatches.Add(new DeviceWatchDef { Kind = "tcp", Target = "10.0.0.5:23" });
        var draft = rooms.Save(1, new RoomModel(Name: "Boardroom 6A", Devices: [new RoomDevice("display-1", "Main display", "display", "Acme", "X1", new RoomConnection(ComPort: "IP-ID-11/Slot-08/COM-01")), new RoomDevice("d2", "Guess", "dsp", null, "Z")]));
        rooms.Confirm(1, ["display-1"], "Sam", draft.Revision);
        port.FromProgram("on\r"); now += TimeSpan.FromSeconds(5);
        for (var i = 0; i < 2; i++) { alerts.Raise(new AlertCandidate(AlertKinds.DeviceSilent, DeviceWatchAlerts.KeyFor(1, w.Id), AlertSeverity.Warning, "t", "m", 1)); alerts.Resolve(DeviceWatchAlerts.KeyFor(1, w.Id)); now += TimeSpan.FromHours(1); }
        var full = rep.Build(null); r = full.Rooms!.Single();
        Assert.Equal("Boardroom 6A", r.Name, "the room model's name");
        Assert.True(r.Devices!.Count == 2 && r.Devices[0] is { Name: "Main display", Maker: "Acme", Model: "X1", State: "notAnswering", Failures: 2 } && r.Devices[1] is { Name: "A device on the network", State: "unknown" }, "devices: " + JsonSerializer.Serialize(r.Devices));
        var json = JsonSerializer.Serialize(full, HubLink.Json);
        Assert.True(!json.Contains("10.0.0.5") && !json.Contains("COM-01") && !json.Contains(dir) && !json.Contains("Guess"), "no addresses, ports, paths or unconfirmed guesses: " + json);
    }

    // ------------------------------------------------------------------ over the link

    [Test]
    public static void Fleet_health_arrives_over_the_link_and_stays_when_the_site_goes()
    {
        using var h = new HubTests.TestHub(); using var old = new HubTests.TestSite(); old.Join(h, "Old one");
        var dir = Paths.TempData();
        using (var c = new SiteConnector(dir, new SecretStore(dir), "0123456789abcdef", "0.3.0", (_, _) => throw new InvalidOperationException(), () => [], null, _ => new FleetReport(1, [Room(1, "Shared"), Room(2, "Private")])))
        {
            c.Start(); c.EnrollAsync(h.Url, h.AddSite("New <b>"), "read-only", [1], 10).GetAwaiter().GetResult();
            Assert.Eventually(() => h.S.Fleet.Get("new-b")?.Report != null, "the report arrives", 5000);
            var b = h.Admin(HttpMethod.Get, "/fleet").Json;
            Assert.Equal("Shared:green,Boardroom:unknown,Lobby.lpz:unknown", string.Join(",", b.GetProperty("rows").EnumerateArray().OrderBy(r => r.GetProperty("site").GetString()).Select(r => $"{(r.TryGetProperty("room", out var n) ? n : r.GetProperty("program")).GetString()}:{r.GetProperty("status").GetString()}")), "only the shared slot, and the old site still shows: " + b);
            Assert.Equal(1, h.Admin(HttpMethod.Get, "/fleet?search=shared&status=green&limit=5").Json.GetProperty("matching").GetInt32(), "filters");
            Assert.Equal(400, h.Admin(HttpMethod.Get, "/fleet?status=nope").Status, "a wrong filter");
        }
        Assert.Eventually(() => h.S.Router.Fleet(null, new("shared")).Rows.Single() is { Status: "unknown", Before: "green: The room check passed." }, "offline is unknown", 5000);
        Assert.Equal(401, h.Admin(HttpMethod.Get, "/fleet", key: h.S.Store.AddPerson("P", "programmer", null).Token).Status, "a person's token doesn't open the page's API");

        var limited = h.Person("Limited", "read-only", ["old-one"]);
        JsonNode Ask(HubPerson p, string args) => h.Call(p, "get_fleet_health", args);
        var seen = (string)Ask(limited, "{}")["content"]![0]!["text"]!;
        Assert.True(seen.Contains("old-one") && !seen.Contains("new-b") && seen.Contains("\"sites\":1"), "a person sees only their sites, also in the counts: " + seen);
        Assert.True((bool)Ask(limited, """{"only":"nope"}""")["isError"]!, "a wrong filter is explained");
        h.Admin(HttpMethod.Delete, "/sites/new-b"); Assert.True(h.S.Fleet.Get("new-b") == null, "a removed site is forgotten");
    }

    [Test]
    public static void Fleet_health_that_fails_or_is_junk_does_not_cost_the_link()
    {
        using var h = new HubTests.TestHub(); var dir = Paths.TempData();
        using var c = new SiteConnector(dir, new SecretStore(dir), "0123456789abcdef", "0.3.0", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(new { content = Array.Empty<object>() })), () => [new HubProgram(1, "R", "P", "Running")], null, _ => throw new InvalidOperationException("boom"));
        c.Start(); c.EnrollAsync(h.Url, h.AddSite("S"), "read-only", null, 10).GetAwaiter().GetResult();
        Assert.Eventually(() => c.Status().State == "connected", "connected", 5000);
        Assert.True(h.Call(h.Person("P"), "read_log", """{"site":"s","slot":1}""")["isError"] == null, "calls still work");
        Assert.Equal("unknown", h.S.Router.Fleet(null, new()).Rows.Single().Status, "and the room is unknown, not green");
    }
}
