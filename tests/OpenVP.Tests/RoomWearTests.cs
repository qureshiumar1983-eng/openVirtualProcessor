using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>History and wear: what is counted, what is a gap, restarts, limits, and the API with its permissions.</summary>
public static class RoomWearTests
{
    private sealed class Named : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public required ProgramSlot Slot;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v switch { bool => SigKind.Digital, ushort => SigKind.Analog, _ => SigKind.Serial };
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList();
        public void Set(string name, object value) { Values[name] = value; Slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value) { Set(name, value); return true; }
    }

    private static RoomRole Fb(string meaning, string? control = null, params RoomValue[] values) => new(meaning, RoomDirection.Feedback, control, values);

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 8, 0, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly FakeDispatcher Sent = new();
        public readonly AlertEngine Alerts;
        public readonly List<string> Notes = new();
        public readonly Named Rt;
        public RoomWearService W;
        public Rig()
        {
            P = new Processor(Dir, 2);
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            var config = new AlertConfigStore(Dir, new SecretStore(Dir));
            Alerts = new AlertEngine(() => config.Current, Sent, null, () => Now, TimeZoneInfo.Utc);
            Rt = new Named { Slot = P.Slot(1) };
            foreach (var n in new[] { "Proj_On", "Proj_Cool", "Up", "Down", "Offline_X" }) Rt.Values[n] = false;
            Rt.Values["Err"] = ""; Rt.Values["Online"] = false; Rt.Values["In"] = (ushort)0;
            P.Slot(1).Load("fake", Rt); P.Slot(1).Start();
            Rooms.Save(1, new RoomModel("Boardroom", "", null,
            [
                new RoomDevice("proj", "Projector", "projector", Roles: [Fb("power", null, new RoomValue("on", When: "Proj_On=1 and Proj_Cool=0"), new RoomValue("cooling down", When: "Proj_Cool=1"), new RoomValue("off", When: "Proj_On=0 and Proj_Cool=0")),
                    Fb("input", "In", new RoomValue("HDMI 1", Value: "1"), new RoomValue("HDMI 2", Value: "2")), Fb("error", "Err"), Fb("online", "Online")]),
                new RoomDevice("screen", "Screen", "screen", Roles: [Fb("position", null, new RoomValue("up", "Up"), new RoomValue("down", "Down"))]),
                new RoomDevice("lamp", "Lamp", "other", Roles: [Fb("power", "Proj_On")]),
            ]));
            Rooms.Confirm(1, ["proj", "screen"], "Sam");
            W = New();
        }
        public RoomWearService New()
        {
            var w = new RoomWearService(P, Rooms, Alerts, clock: () => Now, zone: TimeZoneInfo.Utc, autoStart: false);
            w.Noted += (_, t) => Notes.Add(t);
            return w;
        }
        public void Set(string n, object v) { Rt.Set(n, v); W.Tick(); }
        /// <summary>Time goes by with a look every 20 seconds.</summary>
        public void Run(TimeSpan t) { for (var end = Now + t; Now < end;) { Now = Now.AddSeconds(20); W.Tick(); } }
        public void Ready() { Rt.Set("Proj_On", false); Rt.Set("Proj_Cool", false); Rt.Set("Online", true); Rt.Set("Err", "x"); Rt.Set("Err", ""); Rt.Set("Up", true); Rt.Set("Down", false); Rt.Set("In", (ushort)1); W.Tick(); Run(TimeSpan.FromMinutes(2)); }
        public DeviceWear Dev(string id, int days = 90) => W.Get(1, days).Devices.Single(d => d.Id == id);
        public void Dispose() { W.Dispose(); Rooms.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static void Near(double want, double got, string what) => Assert.True(Math.Abs(want - got) < 0.02, $"{what}: expected about {want}, got {got}");

    [Test]
    public static void Hours_cycles_sources_and_movements_come_from_confirmed_feedback_only()
    {
        using var r = new Rig();
        r.Ready();
        r.Set("Proj_On", true); r.Run(TimeSpan.FromHours(1));
        r.Set("In", (ushort)2); r.Run(TimeSpan.FromMinutes(30));
        r.Set("Proj_Cool", true); r.Set("Proj_On", false); r.Run(TimeSpan.FromMinutes(5));
        r.Set("Proj_Cool", false); r.Run(TimeSpan.FromHours(1));
        r.Set("Proj_On", true); r.Run(TimeSpan.FromMinutes(30));
        r.Set("Up", false); r.Run(TimeSpan.FromMinutes(1)); r.Set("Down", true); r.Run(TimeSpan.FromMinutes(1)); r.Set("Down", false); r.Set("Up", true);
        var p = r.Dev("proj");
        Near(2.03, p.Hours!.Value, "hours on, without cooling down");
        Assert.Equal(2L, p.Total.TurnedOn, "turned on");
        Near(1, p.Total.Sources["HDMI 1"] / 3600, "on HDMI 1 while it was on");
        Near(1.03, p.Total.Sources["HDMI 2"] / 3600, "on HDMI 2 while it was on");
        Assert.True(p.Movements == null && p.Total.Errors == 0, "no movements for a projector");
        var s = r.Dev("screen");
        Assert.True(s.Movements!.Value == 2 && s.Hours == null, "up, down, up: " + s.Movements.Value);
        var w = r.W.Get(1);
        Assert.True(w.Devices.All(d => d.Id != "lamp"), "nobody confirmed the lamp");
        Assert.True(w.GapHours < 0.02 && w.Name == "Boardroom" && w.Days.Count == 1, $"no gap: {w.GapHours}");
        r.Rooms.Confirm(1, ["lamp"], "Sam"); r.Run(TimeSpan.FromMinutes(1));
        Near(0.0167, r.Dev("lamp").Hours!.Value, "counts from when it is confirmed");
        Assert.Equal(2L, r.Dev("proj").Total.TurnedOn, "a changed model isn't an event");
        r.Rooms.Unconfirm(1, ["lamp"]); r.Run(TimeSpan.FromMinutes(5));
        Assert.True(r.Dev("lamp") is { InModel: false, NotCounting: not null } l && l.Hours!.Value < 0.03, "kept, but no longer counted");
    }

    [Test]
    public static void Time_nobody_watched_is_a_gap_and_counts_survive_a_restart()
    {
        using var r = new Rig();
        r.Ready();
        r.Set("Proj_On", true); r.Run(TimeSpan.FromHours(1));
        r.W.Dispose();
        r.Now = r.Now.AddDays(2);
        r.W = r.New(); r.Run(TimeSpan.FromMinutes(31));
        var p = r.Dev("proj");
        Assert.True(p.Hours!.Value is > 1.48 and < 1.53, "the two days are in no count: " + p.Hours.Value);
        Assert.Equal(1L, p.Total.TurnedOn, "on before and after: not turned on again");
        var w = r.W.Get(1);
        Assert.True(w.Days.Count == 3 && w.Days[1].WatchedSeconds == 0 && w.Days[0].WatchedSeconds > 3500, "the day between has nothing");
        Assert.True(w.GapHours is > 47.9 and < 48.2, "the gap is shown: " + w.GapHours);
        var csv = RoomWearCsv.Days(w).Split("\r\n");
        Assert.True(csv.Any(l => l.StartsWith("2026-03-05,Boardroom,proj,Projector,projector,0,,,,,")), "unknown in the CSV, not zero:\n" + string.Join("\n", csv));

        // The computer slept, or its clock was set.
        var before = r.Dev("proj").Hours!.Value;
        r.Now = r.Now.AddHours(5); r.W.Tick(); r.Now = r.Now.AddHours(-3); r.W.Tick();
        Near(before, r.Dev("proj").Hours!.Value, "a jump of the clock");
        // Stopped, just started, and a test clock.
        r.P.Slot(1).Stop(); r.W.Tick(); r.Run(TimeSpan.FromHours(1));
        Near(before, r.Dev("proj").Hours!.Value, "a stopped program");
        Assert.True(r.Dev("proj").NotCounting!.Contains("isn't running"), r.Dev("proj").NotCounting!);
        r.P.Slot(1).Start(); r.Rt.Set("Proj_On", false); r.W.Tick(); r.Run(TimeSpan.FromSeconds(20)); r.Rt.Set("Proj_On", true); r.Run(TimeSpan.FromMinutes(2));
        Assert.Equal(1L, r.Dev("proj").Total.TurnedOn, "what a program shows while it starts isn't an event");
        r.P.Slot(1).Clock.SetScale(100); r.Run(TimeSpan.FromMinutes(1)); before = r.Dev("proj").Hours!.Value; r.Run(TimeSpan.FromHours(1));
        Near(before, r.Dev("proj").Hours!.Value, "a test clock");
        // An offline device's last word isn't the present.
        r.P.Slot(1).Clock.Reset(); r.Run(TimeSpan.FromMinutes(2)); r.Set("Online", false); before = r.Dev("proj").Hours!.Value; r.Run(TimeSpan.FromHours(1));
        Near(before, r.Dev("proj").Hours!.Value, "an offline device");
    }

    [Test]
    public static void Faults_have_a_start_and_an_end_and_say_when_nobody_saw_them()
    {
        using var r = new Rig();
        r.Ready();
        var t0 = r.Now;
        r.Set("Err", "Lamp <b>hot</b>"); r.Run(TimeSpan.FromMinutes(10)); r.Set("Err", "");
        r.Set("Online", false); r.Run(TimeSpan.FromMinutes(5));
        r.W.Dispose(); r.Now = r.Now.AddHours(3); r.Rt.Set("Online", true); r.W = r.New(); r.Run(TimeSpan.FromMinutes(2));
        var f = r.W.Faults(1, t0, r.Now);
        Assert.True(f.Count == 2 && f[1] is { Kind: "error", StartSeen: true, EndSeen: true, Text: "Lamp <b>hot</b>" } e && e.Start == t0 && (e.End!.Value - e.Start).TotalMinutes is > 9.9 and < 10.1, JsonSerializer.Serialize(f));
        Assert.True(f[0] is { Kind: "offline", StartSeen: true, EndSeen: false, End: not null }, "it came back while OpenVP was off: " + JsonSerializer.Serialize(f[0]));
        Assert.True(r.Dev("proj").Total is { Errors: 1, WentOffline: 1 }, "counted");
        Assert.Equal(0, r.W.Faults(1, t0.AddHours(1), r.Now, "screen").Count, "of one device");
    }

    [Test]
    public static void A_simulated_device_wears_nothing()
    {
        using var r = new Rig();
        var m = r.Rooms.Get(1)!;
        r.Rooms.Save(1, m with { Devices = m.DeviceList.Select(d => d.Id == "proj" ? d with { Connection = new RoomConnection(ComPort: "COM-01") } : d).ToList() });
        r.Rooms.Confirm(1, ["proj"], "Sam");
        r.Ready(); r.Set("Proj_On", true); r.Run(TimeSpan.FromMinutes(30));
        var before = r.Dev("proj").Hours!.Value;
        Assert.True(before is > 0.49 and < 0.52, "the real one counts: " + before);
        var sim = r.P.Slot(1).Io.Simulators.Add(new SimDef { Name = "Fake projector", Kind = "com", Com = "COM-01" });
        r.Run(TimeSpan.FromSeconds(20)); before = r.Dev("proj").Hours!.Value; r.Run(TimeSpan.FromHours(1));
        Near(before, r.Dev("proj").Hours!.Value, "a simulator answers");
        Assert.True(r.Dev("proj").NotCounting!.Contains("simulator"), r.Dev("proj").NotCounting!);
        r.P.Slot(1).Io.Simulators.Remove(sim.Def.Id); r.Run(TimeSpan.FromHours(1));
        Assert.True(r.Dev("proj").Hours!.Value > before + 0.9 && r.Dev("proj").Total.TurnedOn == 1, "the real one again");
    }

    [Test]
    public static void A_service_life_reminds_once_and_starting_hours_can_be_set()
    {
        using var r = new Rig();
        Assert.Throws<KeyNotFoundException>(() => r.W.Set(1, "proj", new WearChange(Hours: 5), "Sam"));
        r.Ready(); r.Set("Proj_On", true); r.Run(TimeSpan.FromMinutes(30));
        var d = r.W.Set(1, "proj", new WearChange(Hours: 1999, HoursLimit: 2000), "Sam");
        Assert.True(d.Hours is { Value: 1999, Limit: 2000, Due: false, SetBy: "Sam" } && d.Hours.Counted is > 0.49 and < 0.52, JsonSerializer.Serialize(d.Hours));
        r.Run(TimeSpan.FromMinutes(50)); Assert.Equal(0, r.Notes.Count, "not yet");
        r.Run(TimeSpan.FromMinutes(20));
        const string key = "wear.limit:1:proj:hours";
        Assert.True(r.Notes.Count == 1 && r.Notes[0].Contains("2,000 hours") && r.Alerts.IsActive(key), string.Join("|", r.Notes));
        r.W.Dispose(); r.W = r.New(); r.Run(TimeSpan.FromMinutes(5));
        Assert.True(r.Notes.Count == 1 && r.Dev("proj").Hours!.Due, "a restart doesn't say it again in the feed");
        r.W.Set(1, "proj", new WearChange(Hours: 0), "Sam");
        Assert.True(!r.Alerts.IsActive(key) && r.Dev("proj").Hours is { Due: false, Value: < 0.01 }, "a new lamp");
        r.W.Set(1, "proj", new WearChange(HoursLimit: 0), "Sam");
        Assert.Equal(null, r.Dev("proj").Hours!.Limit, "no limit");
        foreach (var bad in new[] { new WearChange(), new WearChange(Hours: -1), new WearChange(Hours: double.NaN), new WearChange(Movements: 3) })
            Assert.Throws<ArgumentException>(() => r.W.Set(1, "proj", bad, "Sam"));
        Assert.Equal(12.0, r.W.Set(1, "screen", new WearChange(Movements: 12, MovementsLimit: 5000), "Sam").Movements!.Value, "movements");
    }

    [Test]
    public static void Damaged_files_are_survived_and_csv_is_safe()
    {
        using var r = new Rig();
        r.Ready(); r.Set("Proj_On", true); r.Run(TimeSpan.FromHours(17)); // into the next day
        r.W.Dispose();
        var dir = Path.Combine(r.Dir, "history", "wear");
        File.AppendAllText(Path.Combine(dir, "slot01-days.jsonl"), "{\"date\":\"2026-03-");
        File.WriteAllText(Path.Combine(dir, "slot01.json"), "{ nonsense");
        r.W = r.New(); r.Run(TimeSpan.FromHours(24));
        Assert.True(File.Exists(Path.Combine(dir, "slot01.json.bad")), "kept aside");
        var days = r.W.Days(1, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 9));
        Assert.True(days.Select(d => d.Date.Day).SequenceEqual([4, 5, 6]), "the broken line cost nothing else: " + string.Join(",", days.Select(d => d.Date)));
        Near(15.97, days[0].Devices["proj"].OnSeconds / 3600, "the first day");
        r.W.Dispose();
        File.WriteAllText(Path.Combine(dir, "slot01.json"), """{"devices":{"proj":null,"x":{"total":{"onSeconds":-5,"sources":null},"hours":null}},"faults":[null],"todayDevices":null}""");
        r.W = r.New(); r.Run(TimeSpan.FromMinutes(2));
        Assert.True(r.Dev("x").Total.OnSeconds == 0, "a strange file");
        Assert.Equal("'=1+1", RoomWearCsv.Field("=1+1"), "a formula");
        Assert.Equal("\"a,\"\"b\"\"\"", RoomWearCsv.Field("a,\"b\""), "quotes");
    }

    [Test]
    public static void Rest_permissions_slot_limits_and_mcp()
    {
        // History from before: the server reads it when it starts.
        var data = Directory.CreateTempSubdirectory("openvp-wear").FullName;
        var dir = Path.Combine(data, "history", "wear"); Directory.CreateDirectory(dir);
        var now = DateTimeOffset.UtcNow;
        string State(string name) => JsonSerializer.Serialize(new { since = now.AddDays(-3), today = DateOnly.FromDateTime(DateTime.Now), watched = 60, devices = new { d1 = new { name, kind = "display", since = now.AddDays(-3), hadPower = true, total = new { onSeconds = 7200, turnedOn = 4 } } } });
        File.WriteAllText(Path.Combine(dir, "slot01.json"), State("Big display")); File.WriteAllText(Path.Combine(dir, "slot02.json"), State("Lobby display"));
        using var s = new OpsTestServer(existingData: data);
        string Token(string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + Guid.NewGuid().ToString("N")[..4], scope, slots }).Json.GetProperty("token").GetString()!;
        (int Status, string Text) As(string token, HttpMethod m, string path, string body = "{}")
        {
            var q = new HttpRequestMessage(m, s.Url + path); q.Headers.Authorization = new("Bearer", token);
            if (m != HttpMethod.Get) q.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            var a = s.Http.Send(q); return ((int)a.StatusCode, a.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }
        var all = s.Get("/api/health/wear?days=30");
        Assert.True(all.Status == 200 && all.Json.GetProperty("rooms").GetArrayLength() == 2 && all.Text.Contains("Lobby display"), all.Text);
        var one = s.Get("/api/slots/1/wear");
        Assert.True(one.Json.GetProperty("devices")[0].GetProperty("hours").GetProperty("value").GetDouble() == 2 && one.Json.GetProperty("days").GetArrayLength() == 4, one.Text);
        Assert.Equal(400, s.Get("/api/slots/1/wear?days=0").Status, "days");
        Assert.Equal(400, s.Get("/api/slots/1/wear/export?what=x").Status, "what");
        Assert.True(s.Get("/api/slots/1/wear/export?what=devices").Text.Contains("Big display") && s.Get("/api/slots/1/wear/export").Text.Contains("watched_hours"), "CSV");

        var set = s.Put("/api/slots/1/wear/d1", new { hours = 1500, hoursLimit = 3000 });
        Assert.True(set.Status == 200 && set.Json.GetProperty("hours").GetProperty("value").GetDouble() == 1500, set.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("hours to 1500"), "in the activity feed");
        Assert.Equal(400, s.Put("/api/slots/1/wear/d1", new { hours = "many" }).Status, "not a number");
        Assert.Equal(400, s.Put("/api/slots/1/wear/d1", new { }).Status, "nothing");
        Assert.Equal(404, s.Put("/api/slots/1/wear/nope", new { hours = 1 }).Status, "no such device");

        var viewer = Token("read-only"); var limited = Token("read-only", [2]);
        Assert.Equal(403, As(viewer, HttpMethod.Put, "/api/slots/1/wear/d1", "{\"hours\":1}").Status, "a viewer can't set hours");
        var mine = As(limited, HttpMethod.Get, "/api/health/wear");
        Assert.True(mine.Status == 200 && mine.Text.Contains("Lobby display") && !mine.Text.Contains("Big display"), "only its own slot: " + mine.Text);
        Assert.Equal(403, As(limited, HttpMethod.Get, "/api/slots/1/wear").Status, "not another slot");
        Assert.Equal(403, As(limited, HttpMethod.Get, "/api/slots/1/wear/export").Status, "nor its CSV");

        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + limited } })).GetAwaiter().GetResult();
        try
        {
            (bool, string) Ask(Dictionary<string, object?> a) { var x = client.CallToolAsync("get_room_health", a).GetAwaiter().GetResult(); return (x.IsError == true, string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
            var (err, text) = Ask(new() { ["historyDays"] = 30 });
            Assert.True(!err && text.Contains("Lobby display") && text.Contains("gapHours") && !text.Contains("Big display"), "over MCP, its own slot only: " + text);
            Assert.True(Ask(new() { ["historyDays"] = 30, ["slot"] = 1 }).Item1 && Ask(new() { ["historyDays"] = 0 }).Item1, "not another slot, and not 0 days");
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
