using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Scheduled checks that press things stay out of people's way: the quiet window, idle time, trying again, and a touch at any step.</summary>
public static class NeverInTheWayTests
{
    private const string Press = """{"tests":[{"name":"t","steps":[{"press":"toggle_press","holdMs":1,"settleMs":1}]}]}""";
    private const string Look = """{"tests":[{"name":"off","steps":[{"expect":"both_a","value":false}]}]}""";
    private static readonly Principal Admin = new() { Kind = PrincipalKind.User, Name = "Ada", UserId = "ada", Perms = new HashSet<Perm> { Perm.Admin } };

    /// <summary>The sample program and a check service whose waits only move a clock. It is 22:00; the panel was last touched at <see cref="Touched"/>.</summary>
    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 22, 0, 0, TimeSpan.Zero), Touched = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly SlotLocks Locks;
        public readonly SlotRecordings Recordings;
        public readonly RoomCheckService S;
        public readonly List<RoomCheckWait> Waits = new();
        /// <summary>Called at every wait, before the clock moves.</summary>
        public Action? OnWait;
        /// <summary>Really wait, until the check is told to stop.</summary>
        public bool Hang;

        public Rig()
        {
            P = new Processor(Dir, 1);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Locks = new SlotLocks(null, () => Now);
            Recordings = new SlotRecordings(P, new RecordingStore(Dir));
            S = new RoomCheckService(P, Locks, Recordings, clock: () => Now)
            {
                Zone = TimeZoneInfo.Utc, IdleFor = _ => Now - Touched,
                Delay = async (t, cancel) =>
                {
                    var w = S!.WaitingIn(1).Single();
                    if (Waits.Count == 0 || Waits[^1] != w) Waits.Add(w);
                    OnWait?.Invoke();
                    if (Hang) await Task.Delay(Timeout.Infinite, cancel);
                    cancel.ThrowIfCancellationRequested();
                    Now += t;
                }
            };
        }
        public ProgramSlot Slot => P.Slot(1);
        public object? Value(string signal) { SlotStateStore.Settle(Slot, 20); return PanelControls.ValueOf(Slot, signal); }
        /// <summary>A person at the panel, on the panel's own thread.</summary>
        public void Touch()
        {
            using (ExecutionContext.SuppressFlow())
            {
                var t = new Thread(() => { var k = new JoinKey(SigKind.Digital, 5); var p = Slot.FindDevice(3)!; p.ReceiveInput(k, true); p.ReceiveInput(k, false); });
                t.Start(); t.Join();
            }
            Touched = Now;
        }
        public RoomCheck Add(string suite, string? window = "22:00-06:00", int? idle = 30, string name = "Night") => S.Store.Add(1, new RoomCheck { Name = name, Suite = suite, Window = window, IdleMinutes = idle }).Check;
        /// <summary>What a schedule's time does: "ok", "failed" or "skipped" with the message.</summary>
        public Task<string> Start(RoomCheck c, Func<bool>? wanted = null, string trigger = "schedule") => Task.Run(async () =>
        {
            try { return "ok: " + await S.ExecuteScheduleAsync(new ScheduleDef { Name = "Nightly", Action = new ScheduleAction { Type = ScheduleAction.RunSuite, Slot = 1, CheckId = c.Id } }, trigger, null, wanted); }
            catch (ScheduleSkippedException e) { return "skipped: " + e.Message; }
            catch (RoomCheckFailedException e) { return "failed: " + e.Message; }
        });
        public string Run(RoomCheck c, Func<bool>? wanted = null, string trigger = "schedule") => Start(c, wanted, trigger).GetAwaiter().GetResult();
        public IReadOnlyList<RoomCheckRun> Results => S.History.Query(1);
        public void Dispose() { S.Dispose(); Recordings.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static DateTimeOffset At(int day, int hour, int minute, int second = 0) => new(2026, 3, day, hour, minute, second, TimeSpan.Zero);

    // ------------------------------------------------------------------ the window

    [Test]
    public static void The_quiet_window_crosses_midnight_and_clock_changes()
    {
        var w = QuietWindow.Parse(" 22:00 - 6:00 ");
        Assert.Equal("22:00-06:00", w.ToSetting(), "tidied");
        var utc = TimeZoneInfo.Utc;
        Assert.Equal((At(4, 22, 0), At(5, 6, 0)), w.At(At(4, 22, 0), utc), "open as it begins");
        Assert.Equal((At(4, 22, 0), At(5, 6, 0)), w.At(At(5, 5, 59), utc), "open after midnight");
        Assert.Equal((At(5, 22, 0), At(6, 6, 0)), w.At(At(5, 6, 0), utc), "over: the next one");
        Assert.Equal((At(5, 1, 0), At(5, 5, 0)), QuietWindow.Parse("01:00-05:00").At(At(4, 6, 0), utc), "one within a day");
        // Clocks in Toronto went forward on 8 March 2026: 22:00 to 06:00 is an hour shorter.
        var toronto = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");
        var (start, end) = w.At(new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero), toronto);
        Assert.True(end - start == TimeSpan.FromHours(7) && start == new DateTimeOffset(2026, 3, 8, 3, 0, 0, TimeSpan.Zero), $"{start} {end}");
        foreach (var bad in new[] { "22:00", "22:00-25:00", "a-b", "05:00-05:00", "22-6" }) Assert.Throws<ArgumentException>(() => QuietWindow.Parse(bad));

        var store = new RoomCheckStore(Paths.TempData());
        Assert.Throws<ArgumentException>(() => store.UpdateSettings(new RoomCheckSettings { Window = "soon" }));
        Assert.Throws<ArgumentException>(() => store.UpdateSettings(new RoomCheckSettings { IdleMinutes = -1 }));
        Assert.Throws<ArgumentException>(() => store.Add(1, new RoomCheck { Name = "a", Suite = Press, IdleMinutes = 9999 }));
        Assert.Equal("any", store.Add(1, new RoomCheck { Name = "a", Suite = Press, Window = "Any" }).Check.Window, "none for this one");
    }

    // ------------------------------------------------------------------ waiting

    [Test]
    public static void A_room_in_use_is_tried_again_later_in_the_window()
    {
        using var r = new Rig();
        r.Touched = At(4, 21, 50);
        var touchedAgain = false;
        r.OnWait = () => { if (!touchedAgain && r.Now >= At(4, 22, 10)) { touchedAgain = true; r.Touched = r.Now; } };
        var c = r.Add(Press);
        Assert.True(r.Run(c).StartsWith("ok"), "done in the end");
        Assert.True(r.Waits.Count == 2 && r.Waits[0].NextTry == At(4, 22, 20, 1) && r.Waits[1].NextTry >= At(4, 22, 40) && r.Waits[1].Until == At(5, 6, 0), "when it tries next: " + string.Join(" | ", r.Waits));
        Assert.True(r.Waits[0].Reason.StartsWith("The room isn't idle") && r.Waits[0].Reason.Contains("30 idle minutes"), r.Waits[0].Reason);
        Assert.True(r.Results.Count == 1 && r.Results[0] is { Status: RoomHealth.Green, Trigger: "schedule" } g && g.Started >= At(4, 22, 40), "one result, and nothing recorded for the tries before");
        Assert.True(r.S.WaitingIn(1).Count == 0 && r.S.Health(1).Waiting.Count == 0, "waits no more");
    }

    [Test]
    public static void A_room_in_use_all_night_is_one_amber_that_says_so()
    {
        using var r = new Rig();
        r.OnWait = () => r.Touched = r.Now;
        r.Slot.FindDevice(3); // the panel
        var c = r.Add(Press);
        r.Touch();
        var said = r.Run(c);
        Assert.True(said.StartsWith("skipped") && r.Results.Count == 1, said);
        var x = r.Results[0];
        Assert.True(x.Status == RoomHealth.Amber && x.Reason.StartsWith("The room isn't idle: a panel was touched") && x.Reason.Contains("IP ID 03 d5") && x.Reason.Contains("quiet window (22:00 to 06:00)"), "names what blocked it: " + x.Reason);
        Assert.True(r.Now < At(5, 6, 0) && r.Now > At(5, 5, 0), "until the window had no room for another try: " + r.Now);
        Assert.Equal("it wasn't empty for long enough before the check", RoomStatusWords.CouldNot(x.Reason, 1), "in everyday words");
        Assert.True(r.Value("toggle_press") is false, "nothing was pressed");
    }

    [Test]
    public static void Locks_other_checks_and_the_rooms_own_signal_are_waited_for_too()
    {
        using var r = new Rig();
        var c = r.Add(Press);
        r.Locks.Lock(1, Admin, "Board meeting", null);
        var used = false;
        r.S.RoomInUse = _ => used ? "The room's own signal says that it is in use." : null;
        r.OnWait = () =>
        {
            if (r.Waits.Count == 1 && r.Now >= At(4, 22, 4)) { r.Locks.Unlock(1, Admin); used = true; }
            if (r.Waits.Count == 2 && r.Now >= At(4, 22, 9)) used = false;
        };
        Assert.True(r.Run(c).StartsWith("ok"), "done");
        Assert.True(r.Waits.Count == 2 && r.Waits[0].Reason.Contains("locked by Ada (Board meeting)") && r.Waits[0].NextTry == At(4, 22, 5) && r.Waits[1].Reason.Contains("own signal"), string.Join(" | ", r.Waits));

        // Without a window there is one try, and the reason names it.
        used = true;
        var once = r.Add(Press, window: null, idle: null, name: "Once");
        Assert.True(r.Run(once).Contains("own signal says") && r.Results[0].Status == RoomHealth.Amber, "one try: " + r.Results[0].Reason);
        Assert.Equal("the room's own signal says that it is in use", RoomStatusWords.CouldNot(r.Results[0].Reason, 1), "in everyday words");
        Assert.True(r.Run(once, trigger: "manual").StartsWith("ok"), "a person who asks for it gets it");
    }

    [Test]
    public static void Quiet_checks_and_people_do_not_wait()
    {
        using var r = new Rig();
        r.Touched = r.Now = At(4, 12, 0);
        r.S.RoomInUse = _ => "The room's own signal says that it is in use.";
        Assert.True(r.Run(r.Add(Look, name: "Look")).StartsWith("ok"), "one that only looks");
        Assert.True(r.Run(r.Add(Press), trigger: "manual").StartsWith("ok") && r.Waits.Count == 0, "Run now");
    }

    [Test]
    public static void The_window_is_waited_for_and_its_end_stops_a_check()
    {
        using var r = new Rig();
        r.Now = At(4, 12, 0);
        r.S.Store.UpdateSettings(new RoomCheckSettings { Window = "22:00-06:00", IdleMinutes = 30 });
        var c = r.Add("""{"tests":[{"name":"t","steps":[{"press":"toggle_press","holdMs":30000}]}],"teardown":[{"set":"both_b","value":true}]}""", window: null, idle: null);
        var going = r.Start(c);
        Assert.Eventually(() => PanelControls.ValueOf(r.Slot, "toggle_press") is true, "it presses");
        Assert.True(r.Waits.Single() is { } w && w.NextTry == At(4, 22, 0) && w.Reason.Contains("hasn't begun") && r.Now == At(4, 22, 0), "the general window counts, and it began with it: " + r.Waits[0]);
        r.Now = At(5, 6, 0);
        Assert.True(going.Wait(5000) && going.Result.Contains("quiet window ended"), "stopped at the end: " + going.Result);
        Assert.True(r.Value("toggle_press") is false && r.Value("both_b") is true, "the button was let go and the clean-up ran");
    }

    [Test]
    public static void Waiting_ends_when_told_when_the_schedule_goes_and_at_shutdown()
    {
        using var r = new Rig { Hang = true };
        r.Touched = r.Now;
        var c = r.Add(Press);
        var going = r.Start(c);
        Assert.Eventually(() => r.S.Health(1).Waiting.Count == 1, "shown as waiting");
        Assert.True(r.Run(c).Contains("already waiting"), "not twice");
        Assert.True(r.S.CancelWaiting(1, "cancelled by Sam.") && going.Wait(3000) && going.Result.Contains("cancelled by Sam") && r.Results[0].Status == RoomHealth.Amber, "told: " + going.Result);
        Assert.True(!r.S.CancelWaiting(1, "x"), "nobody waits");

        r.Hang = false;
        Assert.True(r.Run(c, wanted: () => false).Contains("switched off") && r.Results.Count == 1, "the schedule is gone: no result");

        r.Hang = true;
        r.Touched = r.Now;
        going = r.Start(c);
        Assert.Eventually(() => r.S.Health(1).Waiting.Count == 1, "waiting again");
        r.S.Dispose();
        Assert.True(going.IsCompleted && r.Results[0].Reason.Contains("OpenVP was stopped while the check waited"), "shutting down: " + r.Results[0].Reason);
    }

    // ------------------------------------------------------------------ a touch at any step

    [Test]
    public static void A_touch_at_any_step_stops_the_check_and_the_clean_up_runs()
    {
        using var r = new Rig();
        // Before, between and after the steps of the first test, and in the next one. The step there is a person touching the panel.
        TestStepRegistry.Default.Register(new TestStepKind { Name = "personTouches", Run = _ => { r.Touch(); return Task.CompletedTask; } });
        try
        {
            string[] steps = ["""{"wait":1}""", """{"set":"both_a","value":true}""", """{"press":"source1_press","holdMs":1,"settleMs":1}""", """{"expect":"both_a","value":true}""", """{"set":"toggle_press","value":true}"""];
            foreach (var live in new[] { true, false })
                for (var at = 0; at <= steps.Length + 1; at++)
                {
                    foreach (var s in new[] { "both_a", "both_b", "toggle_press" }) r.Slot.ForceSignal(s, false);
                    r.Slot.ForceSignal("volume_level", (ushort)0);
                    var all = steps.ToList();
                    string setup = """{"wait":1}""", second = """{"wait":1}""";
                    if (at <= steps.Length) all.Insert(at, """{"personTouches":true}""");
                    else second = """{"personTouches":true}""";
                    var suite = $$"""
                        {"name":"night"{{(live ? ""","live":{"allow":["personTouches"]}""" : "")}},"setup":[{{setup}}],"teardown":[{"set":"volume_level","value":77}],"tests":[
                          {"name":"first","steps":[{{string.Join(",", all)}}],"teardown":[{"set":"both_b","value":true}]},
                          {"name":"second","steps":[{{second}}]},{"name":"third","steps":[{"set":"toggle_press","value":true}]}]}
                        """;
                    // Without a window: one try. With a live block it stops by itself, without one because an idle time is set.
                    r.Touched = r.Now.AddHours(-1);
                    var c = r.Add(suite, window: "any", idle: live ? null : 30, name: $"touch {live} {at}");
                    var said = r.Run(c);
                    var x = r.Results[0];
                    var where = $"touched at step {at}, live {live}: {said} [{string.Join(",", x.Tests.Select(t => t.Status))}]";
                    Assert.True(x.CheckId == c.Id && x is { Status: RoomHealth.Amber, Failed: 0 } && x.Reason.StartsWith("A panel was touched during the run (IP ID 03 d5"), where);
                    Assert.True(r.Value("volume_level") is (ushort)77 && r.Value("both_b") is true, "both clean-ups ran, " + where);
                    Assert.True(r.Value("both_a") is bool a && a == at > 1, "nothing after the touch was sent, " + where);
                    Assert.True(r.Value("toggle_press") is bool h && h == at >= steps.Length, "nor by a later test, " + where);
                    r.S.Store.Delete(1, c.Id);
                }
        }
        finally { TestStepRegistry.Default.Remove("personTouches"); }
    }

    [Test]
    public static void After_a_touch_it_tries_again_but_not_all_night()
    {
        using var r = new Rig();
        var touches = 1;
        TestStepRegistry.Default.Register(new TestStepKind { Name = "personTouches", Run = _ => { if (touches-- > 0) r.Touch(); return Task.CompletedTask; } });
        try
        {
            var c = r.Add("""{"tests":[{"name":"t","steps":[{"personTouches":true},{"press":"toggle_press","holdMs":1}]}]}""");
            Assert.True(r.Run(c).StartsWith("ok") && r.Now >= At(4, 22, 30), "again once the room was idle");
            Assert.Equal("green,amber", string.Join(",", r.Results.Select(x => x.Status)), "the stopped run is kept: it did press things");
            Assert.True(r.Waits.Single().Reason.StartsWith("A panel was touched during the run"), r.Waits[0].Reason);
            touches = 99;
            r.Now = At(5, 22, 0);
            Assert.True(r.Run(c).StartsWith("skipped") && r.Results.Count(x => x.Status == RoomHealth.Amber) == 1 + RoomCheckService.MaxStarts, "three starts, then it leaves the room alone");
            Assert.True(r.Now < At(6, 1, 0), "long before the window ends");
        }
        finally { TestStepRegistry.Default.Remove("personTouches"); }
    }

    [Test]
    public static void A_touch_stops_a_scheduled_replay_whose_own_presses_are_no_touches()
    {
        using var r = new Rig();
        r.S.Store.UpdateSettings(new RoomCheckSettings { IdleMinutes = 30 });
        var rec = new Recording { DurationMs = 60_000, Name = "long" };
        rec.Inputs.Add(new RecordedInput { Kind = "d", Join = 1, Value = true, Source = "panel", Ip = 3 });
        rec.Inputs.Add(new RecordedInput { Kind = "d", Join = 6, Value = true, Source = "panel", Ip = 3, T = 50_000, Seq = 1 });
        var id = r.Recordings.Store.Import(1, RecordingJson.SerializeBytes(rec), "test").Id;
        var going = Task.Run(async () =>
        {
            try { return await r.S.ExecuteScheduleAsync(new ScheduleDef { Name = "n", Action = new ScheduleAction { Type = ScheduleAction.Replay, Slot = 1, RecordingId = id } }, "schedule"); }
            catch (ScheduleSkippedException e) { return e.Message; }
        });
        Assert.Eventually(() => PanelControls.ValueOf(r.Slot, "toggle_press") is true, "the replay holds a button");
        Assert.True(r.Slot.Touches.Last == null && !going.IsCompleted, "its own press isn't a person's");
        r.Touch();
        Assert.True(going.Wait(5000) && going.Result.Contains("A panel was touched during the run"), "stopped: " + going.Result);
        Assert.True(r.Value("toggle_press") is false, "and the button was let go");
    }

    // ------------------------------------------------------------------ through the server

    [Test]
    public static void The_server_shows_what_waits_and_when_it_tries_next()
    {
        var dir = "";
        string id;
        var later = DateTime.Now.AddHours(3);
        var window = $"{later:HH:mm}-{later.AddHours(2):HH:mm}";
        {
            var s = new OpsTestServer();
            dir = s.Dir;
            s.LoadSample(1);
            Assert.Equal(400, s.Put("/api/checks/settings", new { window = "soon" }).Status, "a bad window");
            var set = s.Put("/api/checks/settings", new { window, idleMinutes = 20 });
            Assert.True(set.Status == 200 && set.Json.GetProperty("window").GetString() == window && set.Json.GetProperty("keepDays").GetInt32() == 90, "settings: " + set.Text);
            var saved = s.Post("/api/slots/1/checks", new { name = "Week", suite = Press });
            Assert.True(saved.Json.GetProperty("warnings")[0].GetString() is { } w && w.Contains("\"live\" block") && w.Contains("20 minutes") && w.Contains("stops when"), "the warning says what holds now: " + saved.Text);
            id = saved.Json.GetProperty("check").GetProperty("id").GetString()!;
            var own = s.Put($"/api/slots/1/checks/{id}", new { window = "any", idleMinutes = 5 }).Json.GetProperty("check");
            Assert.True(own.GetProperty("window").GetString() == "any" && own.GetProperty("idleMinutes").GetInt32() == 5 && own.GetProperty("careful").GetBoolean(), "its own: " + own);
            own = s.Put($"/api/slots/1/checks/{id}", new { window = (string?)null, idleMinutes = (int?)null }).Json.GetProperty("check");
            Assert.True(own.GetProperty("window").ValueKind == JsonValueKind.Null && own.GetProperty("idleMinutes").ValueKind == JsonValueKind.Null, "back to the general ones: " + own);
            Assert.Equal(200, s.Post("/api/schedules", new { name = "Nightly", enabled = true, mode = "daily", time = "03:30", action = new { type = "runSuite", slot = 1, checkId = id } }).Status, "scheduled");
            Assert.Equal("Week", s.Get("/api/slots/1/checks").Json.GetProperty("health").GetProperty("next").GetProperty("name").GetString(), "what comes next");
            using var mcp = new QuietCheckTests.Mcp(s, s.Key);
            var m = mcp.Call("save_room_check", new() { ["slot"] = 1, ["id"] = id, ["window"] = "23:00-05:00", ["idleMinutes"] = 45 });
            Assert.True(!m.Error && m.Text.Contains("23:00-05:00"), "over MCP: " + m.Text);
            Assert.True(!mcp.Call("save_room_check", new() { ["slot"] = 1, ["id"] = id, ["window"] = "", ["idleMinutes"] = -1 }).Error, "and back");
            s.App.StopAsync().GetAwaiter().GetResult(); s.App.DisposeAsync().AsTask().GetAwaiter().GetResult(); s.Http.Dispose();
        }
        // The schedule's time comes: put it just behind us while OpenVP is stopped.
        var file = Path.Combine(dir, "schedules.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!;
        var due = DateTimeOffset.UtcNow.AddSeconds(-5);
        json["schedules"]![0]!["nextDue"] = due;
        json["schedules"]![0]!["runMissed"] = true;
        File.WriteAllText(file, json.ToJsonString());

        using var t = new OpsTestServer(existingData: dir);
        JsonElement Room() => t.Get("/api/slots/1/checks").Json.GetProperty("health");
        Assert.Eventually(() => Room().GetProperty("waiting").GetArrayLength() == 1, "it waits for its window", 15000);
        var h = Room();
        Assert.True(h.GetProperty("waiting")[0].GetProperty("checkId").GetString() == id && h.GetProperty("waiting")[0].GetProperty("reason").GetString()!.Contains("hasn't begun")
            && h.GetProperty("next").GetProperty("waitsFor").GetString()!.Contains("hasn't begun") && h.GetProperty("next").GetProperty("time").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddHours(2), "the next try: " + h);
        var sc = t.Get("/api/schedules").Json.GetProperty("schedules")[0];
        Assert.True(sc.GetProperty("waiting").GetProperty("untilLocal").GetString()!.EndsWith(window[6..]), "on the schedules page too: " + sc);
        var no = t.Post($"/api/schedules/{sc.GetProperty("id").GetString()}/run");
        Assert.True(no.Status == 409 && no.Text.Contains("waiting for the room"), no.Text);
        using (var ro = new SecClient(t, t.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!))
            Assert.Equal(403, ro.Post("/api/slots/1/checks/cancel").Status, "a viewer can't stop it");
        using (var one = new SecClient(t, t.Post("/api/tokens", new { name = "one", scope = "programmer", slots = new[] { 2 } }).Json.GetProperty("token").GetString()!))
            Assert.True(!one.Get("/api/health/rooms").Text.Contains(id) && one.Post("/api/slots/1/checks/cancel").Status == 403, "nor see or stop another slot's");
        using var mcp2 = new QuietCheckTests.Mcp(t, t.Key);
        Assert.True(mcp2.Call("get_room_health", new() { ["slot"] = 1 }).Text.Contains("Its quiet window"), "an assistant sees it");
        Assert.True(!mcp2.Call("cancel_room_check", new() { ["slot"] = 1 }).Error, "and may stop it");
        Assert.Eventually(() => t.Get("/api/schedules").Json.GetProperty("history").GetArrayLength() > 0, "over", 10000);
        Assert.True(t.Get("/api/schedules").Json.GetProperty("history")[0].GetProperty("status").GetString() == "skipped" && t.Get("/api/slots/1/checks/history").Json[0].GetProperty("reason").GetString()!.Contains("while it waited"), "amber, with who stopped it");
    }
}
