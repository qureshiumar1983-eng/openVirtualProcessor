using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Rooms;
using OpenVP.Core.Trends;

namespace OpenVP.Tests;

/// <summary>Early warnings: what counts as usual, few false alarms with noise, and the server around them. The clock and all measurements are made up.</summary>
public static class TrendTests
{
    private static readonly DateOnly Day0 = new(2026, 3, 1);
    /// <summary>A normally spread number with middle 0 and deviation 1.</summary>
    private static double Noise(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    [Test]
    public static void Usual_is_robust_and_needs_seven_days()
    {
        (DateOnly, double)[] Days(params double[] v) => v.Select((x, i) => (Day0.AddDays(i), x)).ToArray();
        Assert.True(TrendMath.Baseline(TrendKind.Reply, Days(40, 41, 39, 40, 42, 38)) == null, "six days are too few");
        Assert.True(TrendMath.Baseline(TrendKind.Reply, Enumerable.Repeat((Day0, 40.0), 50).ToArray()) == null, "nor is one day with many hours");
        var b = TrendMath.Baseline(TrendKind.Reply, Days(40, 41, 39, 40, 42, 9000, 8000))!;
        Assert.True(b is { Usual: 41, Days: 7, Limit: < 200 }, "two bad days hardly move it: " + b);
        Assert.Equal(20.0, TrendMath.Baseline(TrendKind.Errors, Days(0, 0, 0, 0, 0, 0, 0))!.Limit, "never less than the least rise");
        Assert.True(TrendMath.Baseline(TrendKind.Reply, Days(100, 900, 200, 800, 150, 700, 500))!.Limit > 2500, "a device that is all over the place has a high limit");
        Assert.True(TrendMath.Climbs([500, 540, 580, 625, 660, 700, 745], 200) && !TrendMath.Climbs([500, 540, 580, 300, 340, 380, 745], 200) && !TrendMath.Climbs([500, 510, 520, 530, 540, 550, 560], 200) && !TrendMath.Climbs([1, 900], 200), "a steady climb");
    }

    [Test]
    public static void Noise_alone_gives_no_warnings_and_a_real_change_is_found()
    {
        // Two hundred devices for sixty days: answers with a long tail, slower in office hours, and now and then a really bad hour.
        int alarms = 0, judged = 0, found = 0;
        for (var seed = 1; seed <= 200; seed++)
        {
            var r = new Random(seed); var middle = 20 + r.NextDouble() * 400; var spread = 0.1 + r.NextDouble() * 0.4;
            double Hour(int h) => middle * (h is > 8 and < 18 ? 1.4 : 1) * Math.Exp(Noise(r) * spread) * (r.Next(200) == 0 ? 10 : 1);
            var past = new List<(DateOnly Day, int Hour, double Value)>(); var row = 0;
            for (var d = 0; d < 60; d++)
                for (var h = 0; h < 24; h++)
                {
                    var v = Hour(h); var day = Day0.AddDays(d);
                    if (TrendMath.Baseline(TrendKind.Reply, past.Where(p => p.Day < day && p.Day >= day.AddDays(-28) && Math.Abs(p.Hour - h) <= 1).Select(p => (p.Day, p.Value)).ToList()) is { } b)
                    {
                        judged++; row = v > b.Limit ? row + 1 : 0;
                        if (row == TrendService.HoursInARow) alarms++;
                        if (d == 59 && h == 12 && middle * 1.4 * 10 > b.Limit) found++;
                    }
                    past.Add((day, h, v));
                    if (past.Count > 24 * 30) past.RemoveAt(0);
                }
        }
        Assert.True(judged > 200_000 && alarms <= 1, $"{alarms} false alarms in {judged} hours");
        Assert.True(found >= 195, $"ten times slower is found for {found} of 200");
    }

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

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public AlertEngine Alerts;
        public TrendService S;
        public readonly FakeDispatcher Sent = new();
        public readonly List<string> Raised = new();
        public PortChannel Port;
        public string Watch;
        public readonly Random R = new(7);
        public double Ms = 40, Memory = 400, Queue = 1; public int Errors = 1; public bool Answer = true;
        public Func<double>? Leak;

        public Rig()
        {
            P = new Processor(Dir, 2); Rooms = new RoomModels(P);
            P.Slot(1).Io.DeviceWatches.UseClock(() => Now);
            Load("one");
            Port = P.Slot(1).Io.Ports.Open("COM-01", "COM 1", _ => { });
            Watch = P.Slot(1).Io.DeviceWatches.Add(new DeviceWatchDef { Name = "DSP", Kind = "com", Target = "COM-01", Misses = 100 }).Watch.Id;
            Alerts = Engine(); S = Make();
        }

        public void Load(string text) { var f = Path.Combine(Dir, text + ".lpz"); File.WriteAllText(f, text); P.Slot(1).Load(f, new Runtime()); P.Slot(1).Start(); }
        public AlertEngine Engine() { var e = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), Sent, Path.Combine(Dir, "alerts", "state.json"), () => Now, TimeZoneInfo.Utc); e.Raised += c => Raised.Add(c.Title); return e; }
        public TrendService Make(RoomWearService? wear = null) => new(P, wear, Rooms, Alerts, Metrics, n => $"Room {n}", null, TimeZoneInfo.Utc, () => Now, autoStart: false);
        public void Restart() { S.Dispose(); Alerts.Dispose(); Alerts = Engine(); S = Make(); }

        private IReadOnlyList<HistoryPoint> Metrics(DateTimeOffset from, DateTimeOffset to)
        {
            var list = new List<HistoryPoint>();
            for (var t = from; t < to; t = t.AddMinutes(1))
            {
                var mem = (Leak?.Invoke() ?? Memory) + Noise(R) * 15; var q = Math.Max(0, Queue + Noise(R) * 2);
                list.Add(new HistoryPoint(t, 60, 1, 1, mem, mem, 20, 0, 0, 0, [new SlotPoint(1, 60, 1, 1, 1, 1, q, q * 5, 1)]));
            }
            return list;
        }

        public void Hours(int n)
        {
            for (var h = 0; h < n; h++)
            {
                for (var i = 0; i < 45; i++)
                {
                    if (i % 2 == 0)
                    {
                        Port.FromProgram("LEVEL?\r");
                        if (Answer || R.Next(2) > 0) { var ms = Math.Max(1, Ms * Math.Exp(Noise(R) * 0.3)); Now += TimeSpan.FromMilliseconds(ms); Port.RecordRx("1\r"); Now -= TimeSpan.FromMilliseconds(ms); }
                    }
                    if (i < Errors + R.Next(3) - 1) for (var k = 0; k < Math.Max(1, Errors / 45); k++) P.Slot(1).Log("Error", "x");
                    Now += TimeSpan.FromSeconds(80); S.Tick();
                }
            }
        }
        public void Days(int n) => Hours(24 * n);
        public TrendView Get(string key, int slot = 1) => S.Get(slot).Single(v => v.Key == key);
        public IReadOnlyList<AlertView> Active => Alerts.Active();
        public void Dispose() { S.Dispose(); Alerts.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Learns_stays_quiet_warns_and_ends()
    {
        using var r = new Rig();
        var reply = "reply:" + r.Watch;
        r.Days(3);
        Assert.True(r.Get(reply) is { State: "learning", LearnedDays: >= 2 and < 7 } l && l.Text.Contains("of 7 days"), "learning: " + r.Get(reply));
        r.Days(27);
        Assert.True(r.Raised.Count == 0, "a month of ordinary days: " + string.Join("; ", r.Raised));
        var u = r.Get(reply);
        Assert.True(u is { State: "usual", Usual: > 30 and < 50, Unit: "ms", Name: "DSP" } && u.Days.Count >= 28 && r.S.Get(1).Count == 4 && r.Get("memory", 0) is { State: "usual", Usual: > 380 and < 420 }, "usual: " + u);

        r.Ms = 900; r.Hours(1);
        Assert.True(r.Active.Count == 0, "one bad hour is no news");
        r.Hours(2);
        Assert.True(r.Active.Single() is { Kind: "early.warning", Slot: 1, Severity: AlertSeverity.Warning } a && a.Title.StartsWith("Room 1: DSP: replies slowed from ") && a.Title.Contains("ms to ") && a.Message.Contains("still answers"), r.Active.FirstOrDefault()?.Title ?? "none");
        var id = r.Active[0].Id; var sent = r.Sent.Count;
        r.Restart(); r.S.Tick();
        Assert.True(r.Active.Single().Id == id && r.Sent.Count == sent && r.Raised.Count == 1 && r.Get(reply).State == "warning", "after a restart it goes on, and nobody is told again");
        r.Hours(30);
        Assert.True(r.Active.Count == 1 && r.Sent.Count == sent && r.Get(reply) is { Usual: < 50, Value: > 700 }, "it stays, and the bad hours don't become usual");
        r.Ms = 40; r.Hours(3);
        Assert.True(r.Active.Count == 0 && r.Get(reply).State == "usual" && r.Alerts.History()[0].Message.Contains("back to what is usual"), "over by itself");

        r.Answer = false; r.Errors = 90; r.Queue = 200; r.Memory = 900; r.Hours(3);
        var titles = string.Join("; ", r.Active.Select(x => x.Title));
        Assert.True(r.Active.Count == 4 && titles.Contains("got no answer in time") && titles.Contains("falling behind") && titles.Contains("errors in an hour") && titles.Contains("OpenVP's memory grew from 4") && r.Active.Single(x => x.Slot == null).Key.Contains(":0:memory"), "the others: " + titles);
        Assert.True(r.S.Accept(1, "errors") is { } n && n.Contains("Errors") && r.Active.Count == 3 && r.Get("errors") is { State: "learning", LearnedDays: 0 }, "a person says it is usual now");
        Assert.True(r.S.Accept(1, "nope") == null && r.S.Accept(1, "reply:nope") == null && r.S.Accept(1, null) == null, "no such thing");
        Assert.Throws<KeyNotFoundException>(() => r.S.Get(3));
        r.Load("two"); r.Hours(1);
        Assert.True(r.Active.Count == 1 && r.Active[0].Key.Contains("unanswered") && r.Get("backlog").State == "learning", "another program: only the device's own is left: " + string.Join("; ", r.Active.Select(x => x.Key)));
        r.P.Slot(1).Io.DeviceWatches.Remove(r.Watch); r.Hours(1);
        Assert.True(r.Active.Count == 0 && r.S.Get(1).All(v => !v.Key.Contains(r.Watch)), "no longer watched");
    }

    [Test]
    public static void A_slow_leak_and_what_becomes_usual_by_itself()
    {
        using var r = new Rig();
        var start = r.Now; r.Leak = () => 400 + 36 * Math.Max(0, (r.Now - start).TotalDays - 3);
        r.Days(12);
        Assert.True(r.Active.SingleOrDefault() is { } a && a.Title.Contains("memory grew"), "a climb of 36 MB a day: " + string.Join("; ", r.Raised));
        r.Leak = null; r.Memory = 400; r.Hours(5);
        Assert.Equal(0, r.Active.Count, "a restart gives it back");

        r.Ms = 600; r.Days(10);
        Assert.Equal(1, r.Active.Count, "still slow after ten days");
        r.Days(16);
        Assert.True(r.Active.Count == 0 && r.Alerts.History().Any(h => h.Message.Contains("for weeks")), "after weeks it is how it is");
        r.Days(2);
        Assert.True(r.Active.Count == 0 && r.Get("reply:" + r.Watch) is { State: "usual", Usual: > 400 }, "and is learned: " + r.Get("reply:" + r.Watch));
    }

    [Test]
    public static void What_is_not_the_room_does_not_count_and_damaged_files_start_again()
    {
        using var r = new Rig();
        r.P.Slot(1).Io.Simulators.Add(new SimDef { Name = "Fake DSP", Com = "COM-01" });
        r.Hours(2);
        Assert.True(r.S.Get(1).All(v => v.Kind is not ("reply" or "unanswered")), "a simulator isn't the device: " + string.Join(",", r.S.Get(1).Select(v => v.Key)));
        var file = Path.Combine(r.Dir, "history", "trends", "slot01.json");
        Assert.True(File.Exists(file) && !File.Exists(file + ".tmp"), "saved");
        File.WriteAllText(file, "{ half"); r.S.Reload();
        Assert.True(r.S.Get(1).Count == 0 && r.S.Problem(1)!.Contains(".bad") && File.Exists(file + ".bad"), "kept and said");
        File.WriteAllText(file, """{"days":[null,{"key":"x"},{"date":"2026-03-01","key":"errors","tag":"t","hours":{"99":1,"3":-4,"4":2},"odd":[]}],"states":{"nope":{},"errors":{"tag":"t","name":"The program","last":"2026-03-01T04:00:00"},"backlog":null}}"""); r.S.Reload();
        Assert.True(r.S.Get(1).Single() is { Key: "errors", Days: [{ Value: 2 }] }, "nonsense is left out");
        r.Hours(2);
        Assert.True(r.S.Problem(1) == null, "and it goes on");
    }

    [Test]
    public static void Drop_outs_per_day_come_from_the_history_of_the_room()
    {
        using var r = new Rig();
        var draft = r.Rooms.Save(1, new RoomModel("Board", "", null, [new("d", "Projector", "projector"), new("e", "Amp", "dsp")])); r.Rooms.Confirm(1, ["d", "e"], "Sam", draft.Revision);
        var dir = Path.Combine(r.Dir, "history", "wear"); Directory.CreateDirectory(dir);
        r.Now = new(2026, 3, 20, 9, 0, 0, TimeSpan.Zero);
        void Write(long yesterday)
        {
            var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            File.WriteAllLines(Path.Combine(dir, "slot01-days.jsonl"), Enumerable.Range(1, 19).Select(d => JsonSerializer.Serialize(new WearDay(new DateOnly(2026, 3, d), 80000,
                new Dictionary<string, WearTally> { ["d"] = new() { WentOffline = d == 19 ? yesterday : d % 3, Errors = 2 }, ["e"] = new() { StoppedAnswering = d == 19 ? 3 : 1 } }), web)));
            File.WriteAllText(Path.Combine(dir, "slot01.json"), """{"since":"2026-03-01T00:00:00Z","today":"2026-03-20"}""");
        }
        Write(14);
        using var wear = new RoomWearService(r.P, r.Rooms, clock: () => r.Now, zone: TimeZoneInfo.Utc, autoStart: false);
        r.S.Dispose(); r.S = r.Make(wear);
        r.Hours(1);
        Assert.True(r.Active.Single() is { } a && a.Title == "Room 1: Projector dropped out 14 times in a day, usually 1", string.Join("; ", r.Raised));
        Assert.True(r.Get("drops:d") is { State: "warning", Usual: 1 } && r.Get("faults:d").State == "usual" && r.Get("drops:e").State == "usual", "only that one");
        r.Restart(); r.S.Dispose(); r.S = r.Make(wear); r.S.Tick();
        Assert.True(r.Active.Count == 1 && r.Raised.Count == 1, "after a restart");
        Assert.True(r.S.Accept(1, "drops:d") == "Projector: Dropped out, per day" && r.Active.Count == 0, "accepted"); r.Hours(2);
        Assert.True(r.Active.Count == 0 && r.Get("drops:d").State == "learning", "and learned anew");
        File.Delete(Path.Combine(r.Dir, "history", "trends", "slot01.json")); r.Restart(); r.S.Dispose(); r.S = r.Make(wear); r.Hours(2); Assert.Equal(1, r.Active.Count, "warned again");
        Write(0); wear.Reload(); r.Hours(1);
        Assert.Equal(0, r.Active.Count, "over once the day was ordinary");
    }

    [Test]
    public static void Server_keeps_to_permissions_and_slots_and_answers_over_mcp()
    {
        var data = Paths.TempData(); var dir = Path.Combine(data, "history", "trends"); Directory.CreateDirectory(dir);
        foreach (var (file, key) in new[] { ("slot01.json", "errors"), ("openvp.json", "memory") })
            File.WriteAllText(Path.Combine(dir, file), """{"days":[],"states":{"KEY":{"tag":"t","name":"The <b>program","last":"2026-03-01T04:00:00","value":80,"warning":{"since":"2026-03-01T04:00:00Z","usual":1,"value":80,"text":"The program logged 80 errors."}}}}""".Replace("KEY", key));
        using var s = new OpsTestServer(existingData: data);
        s.LoadSample(1); s.LoadSample(2);
        string Token(string scope, params int[] slots) => s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
        var (roKey, twoKey) = (Token("read-only"), Token("admin", 2));
        using var none = new SecClient(s); using var ro = new SecClient(s, roKey); using var two = new SecClient(s, twoKey); using var prog = new SecClient(s, Token("programmer"));
        Assert.Equal(401, none.Get("/api/health/trends").Status, "not without signing in");
        var all = ro.Get("/api/health/trends");
        Assert.True(all.Json.GetProperty("rooms").GetArrayLength() == 2 && all.Text.Contains("80 errors") && all.Json.GetProperty("openvp").GetProperty("items")[0].GetProperty("state").GetString() == "warning", all.Text);
        Assert.True(two.Get("/api/health/trends").Json.GetProperty("rooms").GetArrayLength() == 1 && two.Get("/api/slots/1/trends").Status == 403 && ro.Get("/api/slots/1/trends").Status == 200, "slots");
        var body = new { key = "errors" };
        Assert.True(ro.Post("/api/slots/1/trends/accept", body).Status == 403 && two.Post("/api/slots/1/trends/accept", body).Status == 403 && two.Post("/api/health/trends/accept", new { key = "memory" }).Status == 403, "not everyone");
        Assert.True(prog.Post("/api/slots/1/trends/accept", new { key = 5 }).Status == 400 && prog.Post("/api/slots/1/trends/accept", new { key = "memory" }).Status == 404, "bad input");

        (bool Error, string Text) Ask(string key, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("get_room_health", args).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(roKey, new() { ["trends"] = true }) is { Error: false } t && t.Text.Contains("80 errors") && t.Text.Contains("openvp"), "over MCP");
        Assert.True(Ask(twoKey, new() { ["trends"] = true, ["slot"] = 1 }).Error && !Ask(twoKey, new() { ["trends"] = true }).Text.Contains("\"errors\""), "and only for its slots");

        Assert.True(prog.Post("/api/slots/1/trends/accept", body) is { Status: 200 } ok && ok.Json.GetProperty("items")[0].GetProperty("state").GetString() == "learning", "accepted");
        Assert.Equal(200, s.Post("/api/health/trends/accept", new { key = "memory" }).Status, "OpenVP's own");
        Assert.True(s.Get("/api/activity").Text.Contains("trend.accept") && s.Get("/health.html").Text.Contains("tab-early") && s.Get("/help.html").Text.Contains("early.warning") && s.Get("/api/alerts/config").Text.Contains("early.warning"), "noted, and on the pages");
    }
}
