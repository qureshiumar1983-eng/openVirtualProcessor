using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Scheduled room checks: the store, running a saved suite or a recording, green/red/amber, the history, the alert and the schedule actions.</summary>
public static class RoomChecksTests
{
    private const string Good = """{"name":"x","tests":[{"name":"toggles","steps":[{"press":"toggle_press","holdMs":10,"settleMs":10},{"expect":"toggle_press","value":false}]}]}""";
    private const string Bad = """{"name":"x","tests":[{"name":"fine","steps":[{"wait":1}]},{"name":"impossible","steps":[{"wait":1},{"expect":"toggle_press","value":true,"timeoutMs":20}]}]}""";
    private const string Slow = """{"name":"x","tests":[{"name":"quick","steps":[{"wait":1}]},{"name":"slow","steps":[{"press":"toggle_press","holdMs":30000}]},{"name":"after","steps":[{"wait":1}]}]}""";
    private static readonly Principal Admin = new() { Kind = PrincipalKind.User, Name = "Ada", UserId = "ada", Perms = new HashSet<Perm> { Perm.Admin } };

    /// <summary>The SIMPL Windows sample running in slot 1 (slot 2 is empty), with locks, recordings, alerts and a clock that only moves by hand.</summary>
    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 3, 0, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly SlotLocks Locks;
        public readonly SlotRecordings Recordings;
        public readonly FakeDispatcher Sent = new();
        public AlertEngine Alerts;
        public string? InUse;
        public RoomCheckService S;

        public Rig()
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Locks = new SlotLocks(null, () => Now);
            Recordings = new SlotRecordings(P, new RecordingStore(Dir));
            Alerts = NewAlerts();
            S = NewService();
        }

        public AlertEngine NewAlerts()
        {
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] });
            return new AlertEngine(() => cfg, Sent, null, () => Now, TimeZoneInfo.Utc);
        }
        public RoomCheckService NewService() => new(P, Locks, Recordings, Alerts, inUse: _ => InUse, clock: () => Now);
        public RoomCheck Add(string name, string suite, int slot = 1) => S.Store.Add(slot, new RoomCheck { Name = name, Suite = suite }).Check;
        public RoomCheckRun Run(RoomCheck c, string trigger = RoomCheckRequest.Manual, Principal? by = null) => S.RunAsync(new RoomCheckRequest(1, c.Id, Trigger: trigger, Who: "Sam", By: by)).GetAwaiter().GetResult();
        public object? Value(string signal) => PanelControls.ValueOf(P.Slot(1), signal);
        public void Dispose() { S.Dispose(); Alerts.Dispose(); Recordings.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    // ------------------------------------------------------------------ store

    [Test]
    public static void Store_checks_what_is_saved_and_survives_damage()
    {
        var dir = Paths.TempData();
        var store = new RoomCheckStore(dir);
        string Msg(RoomCheck c) => Assert.Throws<ArgumentException>(() => store.Add(1, c)).Message;
        Assert.True(Msg(new RoomCheck { Suite = Good }).Contains("name"), "needs a name");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = Good, Depth = "deep" }).Contains("quiet or full"), "depth");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = "" }).Contains("no test suite"), "empty suite");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = "{ nope" }).Contains("valid JSON"), "bad JSON");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = """{"tests":[{"name":"t","steps":[{"presss":"a"}]}]}""" }).Contains("presss"), "the validator's problems are passed on");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = """{"tests":[{"name":"t","steps":[{"replay":"/etc/passwd.json"}]}]}""" }).Contains("can't read files"), "no files from a saved check");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = """{"panels":[{"ipId":"03","path":"/tmp/a.vtz"}],"tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).Contains("panel projects"), "nor panels");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = Good + new string(' ', RoomCheckStore.MaxSuiteBytes) }).Contains("too large"), "size limit");
        Assert.True(Msg(new RoomCheck { Name = "a", Suite = Good, TimeoutSeconds = 0 }).Contains("time limit"), "time limit");

        var c = store.Add(1, new RoomCheck { Id = "../../evil", Name = " Morning ", Suite = Good, Depth = "Full" }).Check;
        Assert.True(RoomCheckStore.IsValidId(c.Id) && c.Name == "Morning" && c.Depth == "full", "the id is ours, the rest tidied");
        Assert.True(Msg(new RoomCheck { Name = "MORNING", Suite = Good }).Contains("already"), "one name each");
        Assert.True(store.Get(1, "../slot") == null && store.Get(2, c.Id) == null && !store.Delete(1, "../../x"), "only ids of this slot");
        Assert.Equal(Good, new RoomCheckStore(dir).Get(1, c.Id)!.Suite, "kept on disk as written");

        File.WriteAllText(Path.Combine(dir, "program01", "checks", "0123456789.json"), "{ torn");
        Assert.Equal(1, store.List(1).Count, "a damaged file costs only itself");
        for (var i = 0; i < RoomCheckStore.MaxPerSlot - 2; i++) store.Add(1, new RoomCheck { Name = "n" + i, Suite = Good });
        Assert.True(Msg(new RoomCheck { Name = "one more", Suite = Good }).Contains("At most"), "count limit");
        Assert.True(store.Delete(1, c.Id) && !store.Delete(1, c.Id), "deleted once");

        Assert.Throws<ArgumentException>(() => store.UpdateSettings(new RoomCheckSettings { StaleAfterHours = 0 }));
        store.UpdateSettings(new RoomCheckSettings { StaleAfterHours = 5, KeepDays = 7 });
        Assert.Equal(5, new RoomCheckStore(dir).Settings.StaleAfterHours, "settings kept");
        Assert.Equal("Signal,Operate", string.Join(",", RoomCheckStore.RequiredPermissions(TestSuite.Parse("""{"setup":[{"restart":true}],"tests":[{"name":"t","steps":[{"press":"a"}]}]}"""))), "what saving it needs");
    }

    [Test]
    public static void Store_warns_about_names_the_loaded_program_lacks()
    {
        using var r = new Rig();
        var saved = r.S.Store.Add(1, new RoomCheck { Name = "a", Suite = """{"slot":2,"tests":[{"name":"t","steps":[{"press":"no_such_thing"}]}]}""" }, r.P.Slot(1));
        Assert.True(saved.Warnings.Any(w => w.Contains("no_such_thing")) && saved.Warnings.Any(w => w.Contains("slot 2")), "warned, and saved: " + string.Join(" | ", saved.Warnings));
    }

    // ------------------------------------------------------------------ results

    [Test]
    public static void Green_and_red_runs_say_why_and_drive_the_alert()
    {
        using var r = new Rig();
        var seen = new List<RoomCheckRun>();
        r.S.Finished += seen.Add;
        var c = r.Add("Morning", Good);
        Assert.Equal("It has never run.", r.S.Health(1).Checks.Single().Reason, "never ran");
        Assert.Equal(RoomHealth.Amber, r.S.Health(1).Status, "never ran is amber");

        var g = r.Run(c, RoomCheckRequest.Mcp);
        Assert.Equal(RoomHealth.Green, g.Status, "passes: " + g.Reason);
        Assert.True(g.Reason == "The test passed." && g.Trigger == "mcp" && g.Who == "Sam" && g.ProgramFile == "SampleProgram.smw" && g.Program != null && g.Tests.Single().Status == TestStatus.Pass, "what it was: " + g);
        Assert.Equal(RoomHealth.Green, r.S.Health(1).Status, "healthy");
        Assert.Equal(0, r.Sent.Count, "nothing to report");

        r.Now += TimeSpan.FromHours(1);
        r.S.Store.Update(1, c.Id, x => x with { Suite = Bad });
        Assert.True(r.S.Health(1) is { Status: RoomHealth.Amber } h && h.Reason.Contains("changed after it last ran"), "a green for the old suite isn't one for the new");
        var bad = r.Run(c);
        Assert.Equal(RoomHealth.Red, bad.Status, "fails");
        Assert.True(bad.Reason.StartsWith("1 of 2 tests failed; “impossible”: step 2 (expect): toggle_press is false, expected true"), bad.Reason);
        Assert.True(bad is { Passed: 1, Failed: 1 } && bad.Tests[1].Message!.StartsWith("step 2"), "per test");
        var alert = r.Alerts.Active().Single();
        Assert.True(alert.Kind == AlertKinds.CheckFailed && alert.Slot == 1 && alert.Title.Contains("Morning"), "alert: " + alert.Title);

        r.Locks.Lock(1, Admin, null, null);
        r.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(RoomHealth.Amber, r.Run(c).Status, "locked");
        Assert.Equal(1, r.Alerts.Active().Count, "not being able to test clears nothing");
        r.Locks.Unlock(1, Admin);
        r.S.Store.Update(1, c.Id, x => x with { Suite = Good });
        r.Run(c);
        Assert.Equal(0, r.Alerts.Active().Count, "the next green clears it");
        Assert.Equal("raised,resolved", string.Join(",", r.Sent.Events("a")), "both told");
        Assert.Equal(4, seen.Count, "every run was announced");
        Assert.Equal("green,amber,red,green", string.Join(",", r.S.History.Query(1).Select(x => x.Status)), "history, newest first");
    }

    [Test]
    public static void Amber_when_the_room_cannot_be_tested()
    {
        using var r = new Rig();
        var c = r.Add("Morning", Good);
        void Amber(string text, Principal? by = null)
        {
            var x = r.Run(c, by: by);
            Assert.True(x.Status == RoomHealth.Amber && x.Reason.Contains(text), $"amber with \"{text}\": {x.Status} {x.Reason}");
        }
        r.Locks.Lock(1, Admin, "Board meeting", null);
        Amber("Slot 1 is locked by Ada (Board meeting)");
        Assert.Equal(RoomHealth.Green, r.Run(c, by: Admin).Status, "who may change a locked slot may test it");
        r.Locks.Unlock(1, Admin);
        r.InUse = "People are in the room."; Amber("People are in the room"); r.InUse = null;
        r.Recordings.StartRecording(1); Amber("is recording"); r.Recordings.StopRecording(1);
        r.P.Slot(1).Stop(); Amber("isn't running");
        r.P.Slot(1).Unload(); Amber("has no program");
        Assert.True(r.S.Health(1) is { Status: RoomHealth.Amber } h && h.Reason.Contains("no program") && h.Reason.Contains("Not checked since"), "health: " + r.S.Health(1).Reason);

        Assert.Throws<KeyNotFoundException>(() => r.S.RunAsync(new RoomCheckRequest(1, "0123456789")).GetAwaiter().GetResult());
        Assert.Throws<KeyNotFoundException>(() => r.S.RunAsync(new RoomCheckRequest(9, c.Id)).GetAwaiter().GetResult());
    }

    [Test]
    public static void All_skipped_is_not_a_pass()
    {
        using var r = new Rig();
        var x = r.Run(r.Add("Off", """{"tests":[{"name":"t","skip":true,"steps":[{"wait":1}]}]}"""));
        Assert.True(x.Status == RoomHealth.Amber && x.Reason.Contains("skipped"), x.Status + " " + x.Reason);
    }

    [Test]
    public static void One_run_at_a_time_and_locking_the_slot_stops_it()
    {
        using var r = new Rig();
        var slow = r.Add("Slow", Slow);
        var other = r.Add("Other", Good);
        var going = r.S.RunAsync(new RoomCheckRequest(1, slow.Id));
        Assert.Eventually(() => r.Value("toggle_press") is true, "the slow test holds its button");
        Assert.True(r.S.Health(1).Running?.Name == "Slow", "shown as running");
        var second = r.Run(other);
        Assert.True(second.Status == RoomHealth.Amber && second.Reason.Contains("“Slow” is already running"), "second: " + second.Reason);
        r.Locks.Lock(1, Admin, null, null);
        Assert.True(going.Wait(3000), "stopped by the lock");
        var x = going.Result;
        Assert.True(x.Status == RoomHealth.Amber && x.Reason == "The check was stopped: slot 1 was locked.", x.Status + " " + x.Reason);
        Assert.Equal("PASS,SKIPPED,SKIPPED", string.Join(",", x.Tests.Select(t => t.Status)), "tests cut short aren't failures");
        Assert.Eventually(() => r.Value("toggle_press") is false, "and the button was let go");
        Assert.True(r.S.Running(1) == null && !r.S.Cancel(1), "nothing going on");
    }

    [Test]
    public static void A_failure_before_the_stop_still_counts_and_a_timeout_is_red()
    {
        using var r = new Rig();
        var c = r.Add("Mixed", """{"tests":[{"name":"broken","steps":[{"expect":"toggle_press","value":true,"timeoutMs":0}]},{"name":"slow","steps":[{"wait":30000}]}]}""");
        var going = r.S.RunAsync(new RoomCheckRequest(1, c.Id));
        Thread.Sleep(200);
        r.S.Cancel(1);
        Assert.True(going.Wait(3000) && going.Result is { Status: RoomHealth.Red, Failed: 1, Skipped: 1 }, "red: " + going.Result.Reason);

        var t = r.S.Store.Add(1, new RoomCheck { Name = "Long", Suite = Slow, TimeoutSeconds = 1 }).Check;
        var x = r.Run(t);
        Assert.True(x.Status == RoomHealth.Red && x.Reason.Contains("ran out of time") && x is { Passed: 1, Failed: 1, Skipped: 1 }, x.Status + " " + x.Reason);
        Assert.Eventually(() => r.Value("toggle_press") is false, "the held button was let go");
    }

    [Test]
    public static void Replacing_the_program_under_a_check_is_amber_but_its_own_restart_is_not()
    {
        using var r = new Rig();
        var own = r.Run(r.Add("Restarts", """{"setup":[{"restart":true}],"tests":[{"name":"t","steps":[{"expect":"toggle_press","value":false}]}]}"""));
        Assert.Equal(RoomHealth.Green, own.Status, "its own restart: " + own.Reason);
        var c = r.Add("Swapped", """{"tests":[{"name":"t","steps":[{"wait":300},{"expect":"toggle_press","value":true,"timeoutMs":10}]}]}""");
        var going = r.S.RunAsync(new RoomCheckRequest(1, c.Id));
        Thread.Sleep(100);
        r.P.Restart(1);
        var x = going.GetAwaiter().GetResult();
        Assert.True(x.Status == RoomHealth.Amber && x.Reason.Contains("replaced or unloaded"), x.Status + " " + x.Reason);
    }

    [Test]
    public static void Replays_are_kept_as_health_runs()
    {
        using var r = new Rig();
        r.Recordings.StartRecording(1);
        Thread.Sleep(30);
        r.P.Slot(1).ForceSignal("toggle_press", true); Thread.Sleep(30); r.P.Slot(1).ForceSignal("toggle_press", false);
        Thread.Sleep(100);
        var info = r.Recordings.StopRecording(1, "baseline");
        r.P.Restart(1);
        RoomCheckRun Replay() => r.S.RunAsync(new RoomCheckRequest(1, RecordingId: info.Id)).GetAwaiter().GetResult();
        var g = Replay();
        Assert.True(g is { Status: RoomHealth.Green, Kind: RoomCheckRun.Replay, Name: "baseline" }, "matches: " + g.Reason);
        var bad = Replay(); // the toggle is now the other way round
        Assert.True(bad.Status == RoomHealth.Red && bad.Reason.Contains("differed from the recording"), "drifted: " + bad.Reason);
        Assert.Equal(RoomHealth.Red, r.S.Health(1).Status, "counts towards the slot");
        Assert.Equal(1, r.Alerts.Active().Count, "alert");
        r.Recordings.Store.Delete(1, info.Id);
        r.S.RecordingDeleted(1, info.Id);
        Assert.True(r.Alerts.Active().Count == 0 && r.S.Health(1).Checks.Count == 0, "gone with the recording");
        Assert.Throws<KeyNotFoundException>(() => Replay());
    }

    // ------------------------------------------------------------------ health and history

    [Test]
    public static void An_old_green_is_not_green()
    {
        using var r = new Rig();
        var c = r.Add("Nightly", Good);
        r.Run(c);
        r.Now += TimeSpan.FromHours(36);
        Assert.Equal(RoomHealth.Green, r.S.Health(1).Status, "still within the default 36 hours");
        r.Now += TimeSpan.FromMinutes(1);
        var h = r.S.Health(1);
        Assert.True(h.Status == RoomHealth.Amber && h.Reason.Contains("Not checked since 2026-03-0"), h.Reason);
        r.S.Store.Update(1, c.Id, x => x with { StaleAfterHours = 100 });
        Assert.Equal(RoomHealth.Green, r.S.Health(1).Status, "a check can have its own time");
        r.Now -= TimeSpan.FromHours(200);
        Assert.Equal(RoomHealth.Amber, r.S.Health(1).Status, "a result from the future proves nothing");
        r.Now += TimeSpan.FromHours(200);

        var weekly = r.Add("Weekly", Good);
        Assert.True(r.S.Health(1) is { Status: RoomHealth.Amber } w && w.Reason.Contains("“Weekly”: It has never run"), "as bad as the worst");
        r.S.Store.Update(1, weekly.Id, x => x with { Enabled = false });
        Assert.Equal(RoomHealth.Green, r.S.Health(1).Status, "a check that is off doesn't count");
        Assert.Equal("1", string.Join(",", r.S.HealthAll().Select(x => x.Slot)), "the empty slot isn't listed");
        Assert.Equal(RoomHealth.Amber, r.S.Health(2).Status, "a slot with no checks isn't green");
    }

    [Test]
    public static void Red_is_raised_again_after_a_restart_and_cleared_when_the_check_goes()
    {
        using var r = new Rig();
        var c = r.Add("Morning", Bad);
        r.Run(c);
        r.S.Dispose(); r.Alerts.Dispose();
        r.Alerts = r.NewAlerts();
        r.S = r.NewService();
        Assert.Equal(1, r.Alerts.Active().Count, "still red, so still an alert");
        Assert.Equal(RoomHealth.Red, r.S.Health(1).Status, "read back from disk");
        r.S.Store.Update(1, c.Id, x => x with { Enabled = false });
        Assert.Equal(0, r.Alerts.Active().Count, "switched off");
        r.S.Store.Update(1, c.Id, x => x with { Enabled = true });
        Assert.Equal(1, r.Alerts.Active().Count, "on again, and it never passed");
        r.S.Store.Delete(1, c.Id);
        Assert.Equal(0, r.Alerts.Active().Count, "deleted");
    }

    [Test]
    public static void History_is_bounded_and_survives_damage()
    {
        var dir = Paths.TempData();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        RoomCheckHistory New() => new(dir, () => 90, () => now);
        RoomCheckRun R(string id, string status, string reason = "r") => new() { Id = "x", Slot = 1, CheckId = id, Name = id, Status = status, Reason = reason, Started = now, Finished = now };
        var h = New();
        h.Append(R("a", RoomHealth.Green));
        now = now.AddDays(1);
        h.Append(R("b", RoomHealth.Red)); h.Append(R("b", RoomHealth.Amber));
        var file = Path.Combine(dir, "history", "roomchecks", "slot01.jsonl");
        File.AppendAllText(file, "null\n{\"status\":\"purple\",\"checkId\":\"z\"}\n{\"id\":\"torn");

        h = New();
        Assert.Equal(3, h.Query(1).Count, "bad lines are skipped");
        Assert.True(h.Latest(1, RoomCheckRun.Suite, "b") is { Latest.Status: RoomHealth.Amber, Tested.Status: RoomHealth.Red }, "latest, and latest that tested");
        h.Append(R("a", RoomHealth.Red));
        Assert.Equal("red", New().Query(1, 1)[0].Status, "a line after a torn one isn't lost");
        Assert.Equal(1, h.Query(1, 10, "b", RoomHealth.Red).Count, "filters");
        Assert.Equal(1, h.Query(1, before: now).Count, "paging back in time");
        Assert.Equal(0, h.Query(2).Count, "another slot");

        now = now.AddDays(89).AddHours(1);
        Assert.Equal(3, h.Query(1).Count, "the first day has aged out");
        now = now.AddDays(2);
        h.Append(R("c", RoomHealth.Green));
        Assert.Equal(1, File.ReadAllLines(file).Length, "and old lines leave the disk");

        File.WriteAllText(file, string.Concat(Enumerable.Repeat(System.Text.Json.JsonSerializer.Serialize(R("big", RoomHealth.Green, new string('x', 100_000)), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) + "\n", 45)));
        h.Append(R("last", RoomHealth.Green));
        Assert.True(new FileInfo(file).Length < RoomCheckHistory.MaxBytes && h.Query(1)[0].CheckId == "last", "a full file is cut down, newest kept");
    }

    // ------------------------------------------------------------------ schedules

    [Test]
    public static void Schedules_run_checks_and_record_skipped_failed_and_ok()
    {
        using var r = new Rig();
        using var sched = new Scheduler(r.Dir, (d, t) => r.S.ExecuteScheduleAsync(d, t, t == "manual" ? Admin : null), TimeZoneInfo.Utc, () => r.Now, autoStart: false);
        using var monitor = new MonitorLoop(r.P, r.Alerts, () => new AlertConfig(), null, autoStart: false);
        sched.Ran += monitor.OnScheduleRun;
        ScheduleDef Def(ScheduleAction a) => new() { Name = "Nightly", Time = "03:30", Action = a };
        Assert.True(Assert.Throws<ArgumentException>(() => sched.Add(Def(new ScheduleAction { Type = "runSuite", Slot = 1 }))).Message == "Choose a room check.", "which check");
        Assert.True(Assert.Throws<ArgumentException>(() => sched.Add(Def(new ScheduleAction { Type = "replay", Slot = 1, RecordingId = "../x" }))).Message == "Choose a recording.", "which recording");
        Assert.True(Assert.Throws<ArgumentException>(() => sched.Add(Def(new ScheduleAction { Type = "runSuite", CheckId = "0123456789" }))).Message == "Choose a slot.", "which slot");

        var c = r.Add("Morning", Good);
        var action = new ScheduleAction { Type = ScheduleAction.RunSuite, Slot = 1, CheckId = c.Id };
        Assert.Equal("Run the room check “Morning” in slot 1", r.S.DescribeAction(action), "in words");
        var id = sched.Add(Def(action)).Id;
        ScheduleRun Now() => sched.RunNowAsync(id).GetAwaiter().GetResult()!;
        var ok = Now();
        Assert.True(ok.Status == "ok" && ok.Message == "Room check “Morning” passed in slot 1: The test passed.", ok.Status + " " + ok.Message);
        Assert.Equal("Ada", r.S.History.Query(1)[0].Who, "who pressed Run now");

        r.Locks.Lock(1, Admin, "Live", null);
        r.Now = r.Now.AddMinutes(30);
        sched.Tick();
        Assert.Eventually(() => sched.History().Count == 2, "the schedule's time came");
        Assert.True(sched.History()[0] is { Status: "skipped", Trigger: "schedule" } sk && sk.Message.Contains("locked by Ada"), "a lock stops a schedule: " + sched.History()[0].Message);
        Assert.True(r.S.History.Query(1)[0] is { Status: RoomHealth.Amber, Trigger: "schedule", Who: "schedule “Nightly”" }, "and is recorded as amber");
        r.Locks.Unlock(1, Admin);

        r.S.Store.Update(1, c.Id, x => x with { Suite = Bad });
        var bad = Now();
        Assert.True(bad.Status == "failed" && bad.Message.Contains("impossible"), bad.Status + " " + bad.Message);
        Assert.Equal(AlertKinds.CheckFailed, string.Join(",", r.Alerts.Active().Select(a => a.Kind)), "one alert, not two");

        r.S.Store.Delete(1, c.Id);
        r.Now = r.Now.AddDays(1);
        sched.Tick();
        Assert.Eventually(() => sched.History().Count == 4, "ran again");
        Assert.True(sched.History()[0] is { Status: "skipped" } gone && gone.Message.Contains("no such room check"), "a deleted check: " + sched.History()[0].Message);
    }

    [Test]
    public static void Dispose_stops_a_running_check()
    {
        using var r = new Rig();
        var c = r.Add("Slow", Slow);
        var going = r.S.RunAsync(new RoomCheckRequest(1, c.Id));
        Assert.Eventually(() => r.Value("toggle_press") is true, "running");
        r.S.Dispose();
        Assert.True(going.Wait(1000) && going.Result is { Status: RoomHealth.Amber } x && x.Reason.Contains("shutting down"), "stopped and recorded");
        Assert.Throws<ObjectDisposedException>(() => r.S.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult());
    }

    [Test]
    public static void Checks_travel_with_a_processor_export()
    {
        using var r = new Rig();
        var c = r.Add("Morning", Good);
        var file = Path.Combine(r.Dir, "out.openvp");
        using (var fs = File.Create(file)) new ProcessorExporter(r.Dir, 2, null).Export(fs);
        var dir = Paths.TempData();
        using var p = new Processor(dir, 2);
        var result = new ProcessorImporter(p, new SlotSnapshots(dir), null, null).Apply(file, new ImportRequest());
        Assert.True(result.Slots.Count == 1, "slot 1 was imported");
        Assert.Equal(Good, new RoomCheckStore(dir).Get(1, c.Id)?.Suite, "and its room check with it");
    }

    // ------------------------------------------------------------------ live mode

    [Test]
    public static void A_room_in_use_is_amber_and_raises_no_alert()
    {
        using var rig = new Rig();
        // OpenVP only just started, so it can't know the room has been idle for an hour.
        var c = rig.Add("Live", """{"live":{"requireIdleMinutes":60},"tests":[{"name":"t","steps":[{"press":"toggle_press"}]}]}""");
        var r = rig.Run(c);
        Assert.Equal(RoomHealth.Amber, r.Status, r.Reason);
        Assert.True(r.Reason.Contains("idle") && r.Failed == 0, r.Reason);
        Assert.True(!rig.Alerts.IsActive($"{AlertKinds.CheckFailed}:1:suite:{c.Id}"), "in use isn't a fault");
    }

    [Test]
    public static void A_failed_clean_up_is_red_and_says_so_even_when_every_test_passed()
    {
        using var rig = new Rig();
        var c = rig.Add("Clean", """{"tests":[{"name":"t","steps":[{"wait":1}]}],"teardown":[{"expect":"toggle_press","value":true,"timeoutMs":20}]}""");
        var r = rig.Run(c);
        Assert.Equal(RoomHealth.Red, r.Status, r.Reason);
        Assert.True(r.Reason.Contains("may not be back to normal"), r.Reason);
        Assert.True(rig.Alerts.IsActive($"{AlertKinds.CheckFailed}:1:suite:{c.Id}"), "and it alerts");
    }

    [Test]
    public static void Permissions_and_limits_count_teardown_steps()
    {
        var suite = RoomCheckStore.ParseSuite("""{"tests":[{"name":"t","steps":[{"wait":1}],"teardown":[{"restart":true}]}]}""");
        Assert.True(RoomCheckStore.RequiredPermissions(suite).Contains(Perm.Operate), "a restart in a teardown needs Operate");
    }
}
