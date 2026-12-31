using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>The staged deploy engine against made-up targets and a made-up clock.</summary>
public static class DeployTests
{
    /// <summary>A target with one kind of slot: what is in it, and what goes wrong.</summary>
    private sealed class Room
    {
        public string? Version = "old", Before; public string State = "Running"; public string? Locked;
        public bool McpTesting, RequiresTestSlot, WontRun, NoChecks, GoesBackBroken;
        public string CheckStatus = "green", Reason = "Every test passed."; public string? LatestId = "r0"; public string LatestStatus = "green";
        public double Idle = 60; public int Loads, Checks, Restores, Unloads, Silent; public bool LoseLoadAnswer, LoseLoad, SwapDuringCheck; public int RefuseLoad;
        public Action? OnLoad, OnCheck;
    }

    private sealed class Fake : IDeployRemote
    {
        public Dictionary<string, Room> Rooms = new(); public HashSet<string>? Perms = ["LoadProgram", "Snapshot", "Signal", "View"]; public List<string> Log = [];
        private Room R(PushTarget t) { lock (Rooms) { var r = Rooms[t.Name]; if (r.Silent > 0) { r.Silent--; throw new DeployRemoteException("No answer in time."); } return r; } }
        private void Note(string s) { lock (Log) Log.Add(s); }
        public Task<IReadOnlySet<string>?> PermsAsync(PushTarget t, CancellationToken ct) { R(t); return Task.FromResult<IReadOnlySet<string>?>(Perms); }
        public Task<RemoteSlot> SlotAsync(PushTarget t, int slot, CancellationToken ct) { var r = R(t); return Task.FromResult(new RemoteSlot(r.State, r.Version == null ? null : "P " + r.Version, null, r.State == "Error" ? "It crashed." : null, r.Locked, r.McpTesting, r.RequiresTestSlot)); }
        public Task<string?> VersionAsync(PushTarget t, int slot, CancellationToken ct) => Task.FromResult(R(t).Version);
        public Task<RemoteChecks> ChecksAsync(PushTarget t, int slot, CancellationToken ct) { var r = R(t); return Task.FromResult(new RemoteChecks(false, r.Idle, r.NoChecks ? [] : [new RemoteCheck("c1", "Morning", 60, ["Signal"], r.LatestId, r.LatestStatus, r.Reason)])); }
        public Task<string> SnapshotAsync(PushTarget t, int slot, CancellationToken ct) { var r = R(t); r.Before = r.Version; Note("snapshot " + t.Name); return Task.FromResult("s1"); }
        public Task LoadAsync(PushTarget t, int slot, IReadOnlyList<(string Name, byte[] Data)> files, CancellationToken ct)
        {
            var r = R(t); Note("load " + t.Name); r.OnLoad?.Invoke();
            if (r.RefuseLoad > 0) throw new DeployRemoteException("not allowed", r.RefuseLoad);
            if (r.LoseLoad) { r.LoseLoad = false; throw new DeployRemoteException("No answer in time."); }
            r.Loads++; r.Version = ProgramVersions.HashOf(files)[..12]; r.State = r.WontRun ? "Error" : "Running";
            if (r.LoseLoadAnswer) throw new DeployRemoteException("No answer in time.");
            return Task.CompletedTask;
        }
        public Task RunChecksAsync(PushTarget t, int slot, CancellationToken ct) { var r = R(t); r.Checks++; Note("check " + t.Name); r.OnCheck?.Invoke(); r.LatestId = "r" + r.Checks + "-new"; r.LatestStatus = r.CheckStatus; if (r.SwapDuringCheck) r.Version = "other"; return Task.CompletedTask; }
        public Task RestoreAsync(PushTarget t, int slot, string snapshot, bool start, CancellationToken ct) { var r = R(t); r.Restores++; Note("restore " + t.Name); r.Version = r.Before; r.State = r.GoesBackBroken ? "Error" : start ? "Running" : "Stopped"; return Task.CompletedTask; }
        public Task LoadVersionAsync(PushTarget t, int slot, string version, bool start, CancellationToken ct) => throw new DeployRemoteException("gone", 404);
        public Task UnloadAsync(PushTarget t, int slot, CancellationToken ct) { var r = R(t); r.Unloads++; r.Version = null; r.State = "Empty"; return Task.CompletedTask; }
    }

    private sealed class Rig : IDisposable
    {
        public string Dir = Paths.TempData(); public Fake Remote = new(); public TargetStore Targets; public DeployService S; public List<string> Said = [];
        private long _ticks = new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        public DateTimeOffset Now => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public DeployTimes Times = new();
        public Rig(params string[] names) { Targets = new TargetStore(Dir, new SecretStore(Dir)); foreach (var n in names) { Targets.Add(n, $"http://10.0.0.{Targets.List().Count + 1}:8080", null, null); Remote.Rooms[n] = new Room(); } S = Make(); }
        // Each wait moves the clock on at once, with a moment for other threads.
        public DeployService Make() { var s = new DeployService(Dir, Targets, Remote, TimeZoneInfo.Utc, Times, clock: () => Now, delay: async (t, ct) => { await Task.Delay(1, ct); Interlocked.Add(ref _ticks, t.Ticks); }); s.Happened += (x, _) => { lock (Said) Said.Add(x); }; return s; }
        public Room this[string n] => Remote.Rooms[n];
        public DeployRequest Request(string? from = null, string? to = null, int idle = 15, bool pause = false, bool mcp = false, bool testOnly = false) =>
            new([("New.smw", new byte[] { 1, 2, 3 })], Targets.List().Select(t => (t.Id, 1)).ToList(), from, to, idle, pause, mcp, testOnly);
        public string Go(DeployRequest? r = null) { var (d, plan) = S.StartAsync(r ?? Request(), "sam").GetAwaiter().GetResult(); Assert.True(d != null, "started: " + string.Join(" ", plan.Rooms.SelectMany(x => x.Problems))); return d!.Id; }
        public Deploy Until(string id, string state) { Assert.Eventually(() => S.Get(id)!.State == state, $"the deploy is {state}", 10000); return S.Get(id)!; }
        public void Dispose() { S.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void Rooms_go_one_after_the_other_each_tested_before_the_next()
    {
        using var r = new Rig("A", "B", "C");
        var id = r.Go();
        var d = r.Until(id, "done");
        Assert.Equal("snapshot A,load A,check A,snapshot B,load B,check B,snapshot C,load C,check C", string.Join(",", r.Remote.Log), "order");
        Assert.True(d.Rooms.All(x => x.State == "ok" && x.PreviousVersion == "old"), "all ok");
        Assert.True(Directory.GetFiles(Path.Combine(r.Dir, "deploys", id)).Length == 1, "the program's files are gone when it is over");
        Assert.Eventually(() => { lock (r.Said) return r.Said.Count == 5 && r.Said[0].StartsWith("Started") && r.Said[4].Contains("finished"); }, "each step is told");
    }

    [Test]
    public static void A_deploy_whose_author_is_gone_pauses_before_the_next_room_until_somebody_takes_it_over()
    {
        using var r = new Rig("A", "B");
        var accounts = Paths.TempData();
        var users = new UserStore(accounts); var authors = new Authors(users, new TokenStore(accounts));
        users.Create("boss", "correct horse battery", Role.Admin);
        var sam = users.Create("sam", "correct horse battery", Role.Admin);
        Author By(string id, string name) => new(Author.User, id, name);
        void Guard(DeployService s, List<string> told) { s.WhyNot = a => authors.WhyNot(a, null, [Perm.Admin]); s.LostAuthor += (_, why) => { lock (told) told.Add(why); }; }
        var told = new List<string>(); Guard(r.S, told);
        r["A"].OnCheck = () => { if (users.Get(sam.Id) != null) users.Delete(sam.Id); };
        var (d, _) = r.S.StartAsync(r.Request(), "sam", default, By(sam.Id, "sam")).GetAwaiter().GetResult();
        var paused = r.Until(d!.Id, "paused");
        Assert.True(paused.Rooms[0].State == "ok" && paused.Rooms[1].State == "queued" && r["B"].Loads == 0 && paused.Message.Contains("sam") && paused.Message.Contains("take it over"), "the room it worked on is finished, the next left alone: " + paused.Message);
        Assert.Eventually(() => { lock (told) return told.Count == 1; }, "told");
        // A restart, and somebody without the rights, don't get it going.
        r.S.Dispose(); r.S = r.Make(); Guard(r.S, told); r.S.Start();
        var kim = users.Create("kim", "correct horse battery", Role.Viewer);
        r.S.Resume(d.Id, null, "kim", By(kim.Id, "kim")); Assert.True(r.Until(d.Id, "paused").Message.Contains("kim") && r["B"].Loads == 0, "not for kim");
        r.S.Resume(d.Id, null, "boss", By(users.FindByName("boss")!.Id, "boss"));
        Assert.True(r.Until(d.Id, "done").Author!.Name == "boss" && r["B"].Loads == 1, "for the boss it goes on");
    }

    [Test]
    public static void Red_goes_back_and_stops_the_rest()
    {
        using var r = new Rig("A", "B", "C");
        r["B"].CheckStatus = "red"; r["B"].Reason = "No picture.";
        var d = r.Until(r.Go(), "stopped");
        Assert.Equal("ok,went back,queued", string.Join(",", d.Rooms.Select(x => x.State)), "states");
        Assert.True(r["B"].Version == "old" && r["B"].State == "Running" && r["C"].Loads == 0 && r["A"].Version == d.Version, "B is back, C untouched");
        Assert.True(d.Rooms[1].Message.Contains("No picture") && d.Message.Contains("1 more room wasn't touched"), d.Message);
    }

    [Test]
    public static void A_program_that_doesnt_run_goes_back_without_a_test_and_a_broken_way_back_is_said()
    {
        using (var r = new Rig("A", "B"))
        {
            r["A"].WontRun = true;
            var d = r.Until(r.Go(), "stopped");
            Assert.True(d.Rooms[0].State == "went back" && d.Rooms[0].Message.Contains("It crashed") && r["A"].Checks == 0 && r["B"].Loads == 0, d.Message);
        }
        using (var r = new Rig("A"))
        {
            r["A"].WontRun = true; r["A"].GoesBackBroken = true;
            var d = r.Until(r.Go(), "stopped");
            Assert.True(d.Rooms[0].State == "failed" && d.Rooms[0].Message.Contains("has to look"), d.Message);
        }
        using (var r = new Rig("A"))
        {
            (r["A"].Version, r["A"].State, r["A"].WontRun) = (null, "Empty", true);
            var d = r.Until(r.Go(), "stopped");
            Assert.True(d.Rooms[0].State == "went back" && r["A"].Unloads == 1 && r["A"].Restores == 0, "an empty slot is empty again: " + d.Message);
        }
    }

    [Test]
    public static void Amber_pauses_for_a_person_who_keeps_tests_again_or_goes_back()
    {
        using var r = new Rig("A", "B");
        r["A"].CheckStatus = "amber"; r["A"].Reason = "Someone used a panel.";
        var id = r.Go();
        var d = r.Until(id, "paused");
        Assert.True(d.Rooms[0].State == "needs you" && r["B"].Loads == 0 && r["A"].Restores == 0, d.Message);
        Assert.True(Assert.Throws<ArgumentException>(() => r.S.Resume(id, null, "sam")).Message.Contains("keep"), "it has to be decided");
        Assert.Throws<ArgumentException>(() => r.S.Resume(id, "whatever", "sam"));

        r.S.Resume(id, "recheck", "sam");
        Assert.Eventually(() => r["A"].Checks == 2 && r.S.Get(id)!.State == "paused", "tested again");
        Assert.Equal(1, r["A"].Loads, "not loaded again");
        r["B"].NoChecks = true;
        r.S.Resume(id, "keep", "sam");
        Assert.Eventually(() => r["B"].Loads == 1 && r.S.Get(id)!.State == "paused", "on to B, which has no check");
        d = r.S.Get(id)!;
        Assert.True(d.Rooms[0].State == "kept" && d.Rooms[1].Message.Contains("no room check"), d.Message);
        r.S.Resume(id, "back", "sam");
        d = r.Until(id, "stopped");
        Assert.True(d.Rooms[1].State == "went back" && r["B"].Version == "old" && r["A"].Version == d.Version, "only B went back");
        Assert.Throws<InvalidOperationException>(() => r.S.Resume(id, "keep", "sam"));
    }

    [Test]
    public static void An_old_result_is_never_taken_for_a_new_one_and_a_swapped_program_is_left_alone()
    {
        using var r = new Rig("A");
        (r["A"].LatestId, r["A"].LatestStatus, r["A"].CheckStatus) = ("r9", "red", "green");
        Assert.Equal("ok", r.Until(r.Go(), "done").Rooms[0].State, "last night's red result doesn't count");
        using var s = new Rig("A");
        (s["A"].SwapDuringCheck, s["A"].CheckStatus) = (true, "red");
        var d = s.Until(s.Go(), "paused");
        Assert.True(d.Rooms[0].State == "needs you" && s["A"].Version == "other" && s["A"].Restores == 0, "someone else's program isn't replaced: " + d.Message);
    }

    [Test]
    public static void It_waits_for_the_quiet_time_an_empty_room_and_a_lock()
    {
        Assert.True(DeployService.InQuietTime("22:00", "05:00", new(23, 0)) && DeployService.InQuietTime("22:00", "05:00", new(4, 59)) && !DeployService.InQuietTime("22:00", "05:00", new(5, 0)), "over midnight");
        Assert.True(DeployService.InQuietTime("12:00", "13:00", new(12, 0)) && !DeployService.InQuietTime("12:00", "13:00", new(11, 59)) && DeployService.InQuietTime(null, null, new(9, 0)), "within a day, or any time");
        using var r = new Rig("A");
        DateTimeOffset loaded = default;
        r["A"].OnLoad = () => loaded = r.Now;
        r.Until(r.Go(r.Request("22:00", "05:00")), "done");
        Assert.True(loaded.Hour == 22 && loaded.Day == 10, "loaded at " + loaded);

        using var b = new Rig("A");
        (b["A"].Idle, b["A"].Locked) = (3, "Kim");
        var id = b.Go();
        Assert.Eventually(() => b.S.Get(id)!.Message.Contains("locked by Kim"), "waits for the lock");
        b["A"].Locked = null;
        Assert.Eventually(() => b.S.Get(id)!.Message.Contains("less than 15 minutes"), "waits for the room");
        Assert.Equal(0, b["A"].Loads, "nothing loaded");
        b["A"].Idle = 20;
        b.Until(id, "done");
        using var c = new Rig("A") { Times = new() { WaitPoll = TimeSpan.FromHours(1) } };
        c.S = c.Make();
        c["A"].Idle = 0;
        Assert.True(c.Until(c.Go(), "paused").Message.Contains("7 days"), "a forgotten deploy asks first");
        Assert.Equal(0, c["A"].Loads, "nothing loaded");
    }

    [Test]
    public static void Pause_and_cancel_finish_the_room_at_hand()
    {
        using var r = new Rig("A", "B");
        string id = "";
        var ready = new ManualResetEventSlim();
        r["A"].OnLoad = () => { ready.Wait(5000); r.S.Pause(id, "sam"); };
        id = r.Go(); ready.Set();
        var d = r.Until(id, "paused");
        Assert.True(d.Rooms[0].State == "ok" && r["B"].Loads == 0, "A is finished, B not begun: " + d.Message);
        r.S.Resume(id, null, "sam");
        r.Until(id, "done");

        using var c = new Rig("A", "B");
        var ready2 = new ManualResetEventSlim();
        c["A"].CheckStatus = "red";
        c["A"].OnLoad = () => { ready2.Wait(5000); c.S.Cancel(id, "sam"); };
        id = c.Go(); ready2.Set();
        Assert.Eventually(() => c.S.Get(id)!.Finished != null, "it ends");
        Assert.True(c["A"].Version == "old" && c["B"].Loads == 0, "a cancelled deploy still puts a failed room back");

        using var p = new Rig("A", "B");
        id = p.Go(p.Request(pause: true));
        Assert.True(p.Until(id, "paused").Rooms[0].State == "ok", "pauses after the first");
        p.S.Cancel(id, "sam");
        Assert.True(p.S.Get(id)!.State == "cancelled" && p["A"].Version != "old" && p["B"].Loads == 0, "cancelled");
        Assert.Throws<InvalidOperationException>(() => p.S.Cancel(id, "sam"));
        Assert.Throws<KeyNotFoundException>(() => p.S.Pause("nope", "sam"));
    }

    [Test]
    public static void A_restart_goes_on_without_loading_twice()
    {
        // Stopped at each point in turn; a new service on the same folder goes on.
        foreach (var at in new[] { "load, not done", "load, done", "check" })
        {
            using var r = new Rig("A", "B");
            var first = r.S; var stopped = false;
            void Stop() { if (stopped) return; stopped = true; first.Dispose(); }
            if (at == "check") r["A"].OnCheck = Stop; else r["A"].OnLoad = Stop;
            if (at == "load, not done") r["A"].LoseLoad = true;
            if (at == "load, done") r["A"].LoseLoadAnswer = true;
            var id = r.Go();
            Assert.Eventually(() => stopped, at + ": stopped");
            Thread.Sleep(50);
            Assert.Equal(0, r["B"].Loads, at + ": the old one does nothing more");
            r["A"].LoseLoadAnswer = false;
            r.S = r.Make(); r.S.Start();
            var d = r.Until(id, "done");
            Assert.True(r["A"].Loads == 1 && r["B"].Loads == 1 && d.Rooms.All(x => x.State == "ok" && x.PreviousVersion == "old"), $"{at}: loaded once each, not {r["A"].Loads} and {r["B"].Loads}");
        }
        using var p = new Rig("A");
        p["A"].CheckStatus = "amber";
        var pid = p.Go(); p.Until(pid, "paused"); p.S.Dispose();
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(p.Dir, "deploys", "0123456789")).FullName, "deploy.json"), "{ broken");
        p.S = p.Make(); p.S.Start(); Thread.Sleep(50);
        Assert.True(p.S.List().Count == 1 && p.S.Get(pid)!.State == "paused" && p["A"].Loads == 1, "a paused one stays paused, a damaged file is passed over");
        p.S.Resume(pid, "back", "sam");
        Assert.True(p.Until(pid, "stopped").Rooms[0].State == "went back" && p["A"].Version == "old", "and can still go back");
    }

    [Test]
    public static void Lost_answers_silence_and_refusals()
    {
        using (var r = new Rig("A")) { r["A"].LoseLoadAnswer = true; r.Until(r.Go(), "done"); Assert.Equal(1, r["A"].Loads, "a lost answer isn't a reason to load again"); }
        using (var r = new Rig("A")) { r["A"].LoseLoad = true; r.Until(r.Go(), "done"); Assert.Equal(1, r["A"].Loads, "what surely didn't arrive is sent again"); }
        using (var r = new Rig("A", "B"))
        {
            r["A"].RefuseLoad = 403;
            var d = r.Until(r.Go(), "stopped");
            Assert.True(d.Rooms[0].State == "failed" && d.Rooms[0].Message.Contains("Nothing was changed") && r["A"].Restores == 0 && r["B"].Loads == 0, d.Message);
        }
        using (var r = new Rig("A"))
        {
            r["A"].OnLoad = () => r["A"].Silent = 100000;
            var d = r.Until(r.Go(), "paused");
            Assert.True(d.Rooms[0].State == "needs you" && d.Message.Contains("Nobody can tell"), "silent after the load: " + d.Message);
        }
        using (var r = new Rig("A"))
        {
            var id = r.Go(r.Request("22:00", "23:00"));
            r["A"].Silent = 100000;
            var d = r.Until(id, "paused");
            Assert.True(d.Rooms[0].State == "queued" && d.Message.Contains("Nothing was changed"), "silent before: " + d.Message);
            r["A"].Silent = 0;
            r.S.Resume(id, null, "sam"); r.Until(id, "done");
        }
    }

    [Test]
    public static void Planning_finds_problems_and_starts_nothing()
    {
        using var r = new Rig("A", "B");
        r.Remote.Perms = ["View", "Signal"];
        r["B"].NoChecks = true;
        var (d, plan) = r.S.StartAsync(r.Request(), "sam").GetAwaiter().GetResult();
        Assert.True(d == null && !plan.Ready && plan.Rooms[0].Problems.Any(p => p.Contains("LoadProgram")) && plan.Rooms[1].Warnings.Any(w => w.Contains("no room check")), "the key is too weak");
        r.Remote.Perms = null;
        var mcp = r.S.PlanAsync(r.Request(mcp: true, testOnly: true)).GetAwaiter().GetResult();
        Assert.True(mcp.Rooms.All(x => x.Problems.Any(p => p.Contains("Allow AI testing"))), "an assistant and rooms that aren't for testing");
        r["A"].RequiresTestSlot = true; r["B"].McpTesting = true;
        mcp = r.S.PlanAsync(r.Request(mcp: true)).GetAwaiter().GetResult();
        Assert.True(mcp.Rooms[0].Problems.Count == 1 && mcp.Rooms[1].Problems.Count == 0 && r.S.PlanAsync(r.Request()).GetAwaiter().GetResult().Ready, "the target's own rule counts for assistants only");
        Assert.True(r.S.List().Count == 0 && r.Remote.Log.Count == 0, "nothing happened");

        void Bad(DeployRequest q, string part) => Assert.True(Assert.Throws<ArgumentException>(() => r.S.PlanAsync(q).GetAwaiter().GetResult()).Message.Contains(part), part);
        Bad(r.Request("22:00"), "two times"); Bad(r.Request("7", "8"), "two times"); Bad(r.Request("07:00", "07:00"), "same moment"); Bad(r.Request(idle: 9999), "0 to 720");
        Bad(r.Request() with { Rooms = [] }, "at least one"); Bad(r.Request() with { Rooms = [("x", 1)] }, "any more"); Bad(r.Request() with { Rooms = [r.Request().Rooms[0], r.Request().Rooms[0]] }, "twice");

        r["A"].Locked = "Kim";
        r.Go();
        Assert.Throws<InvalidOperationException>(() => r.S.StartAsync(r.Request(), "sam").GetAwaiter().GetResult());
        Assert.Equal("P.sig", DeployService.AsUploaded([("P.lpz", []), ("P 2024.sig", [])])[1].Name, "a .sig gets the program's name, as an upload does");
    }

    [Test]
    public static void The_same_version_isnt_loaded_again_only_tested()
    {
        using var r = new Rig("A");
        r["A"].Version = ProgramVersions.HashOf([("New.smw", new byte[] { 1, 2, 3 })])[..12];
        var d = r.Until(r.Go(), "done");
        Assert.True(r["A"].Loads == 0 && r["A"].Checks == 1, "tested only");
        r["A"].CheckStatus = "red";
        d = r.Until(r.Go(), "stopped");
        Assert.True(d.Rooms[0].State == "failed" && r["A"].Restores == 0, "nothing to go back to: " + d.Message);
    }
}
