using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Scripting;
using OpenVP.Core.Security;
using OpenVP.Core.SelfHealing;
using OpenVP.Core.Triggers;
using OpenVP.Simpl;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>What acts by itself stops when whoever it runs for may not do it any more; and triggers and self-healing keep their limits over crashes and clocks that jump.</summary>
public static class AuthorTests
{
    private const string Password = "correct horse battery";

    private sealed class Accounts
    {
        public readonly UserStore Users; public readonly TokenStore Tokens; public readonly Authors Authors;
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public bool Key = true;
        public Accounts(string dir)
        {
            (Users, Tokens) = (new UserStore(dir), new TokenStore(dir));
            Authors = new Authors(Users, Tokens, () => Key, () => true, () => Now);
            Users.Create("boss", Password, Role.Admin);
        }
        public (Author Author, string Id) User(string name, Role role = Role.Programmer, int[]? slots = null)
        {
            var u = Users.Create(name, Password, role, slots);
            return (Author.Of(Principal.ForRole(role, name, "", slots, u.Id))!, u.Id);
        }
    }

    [Test]
    public static void Whether_somebody_still_may_is_looked_up_each_time_by_id()
    {
        var a = new Accounts(Paths.TempData());
        Perm[] act = [Perm.Schedule, Perm.Signal];
        string? Why(Author? x, int? slot = 1) => a.Authors.WhyNot(x, slot, act);
        var (sam, id) = a.User("sam");
        Assert.True(Why(sam) == null && Why(null) == null, "may; and what has no author goes on");
        a.Users.Update(id, setSlots: true, slots: [2]); Assert.True(Why(sam)!.Contains("slot 1") && Why(sam, 2) == null && Why(sam, null)!.Contains("some slots"), "another slot now: " + Why(sam));
        a.Users.Update(id, setSlots: true, slots: null); a.Users.Update(id, Role.Technician); Assert.True(Why(sam)!.Contains("Schedule"), "less rights: " + Why(sam));
        a.Users.Update(id, Role.Programmer, disabled: true); Assert.True(Why(sam)!.Contains("switched off"), "disabled");
        a.Users.Update(id, disabled: false); Assert.True(Why(sam) == null, "back");
        a.Users.Delete(id); a.User("sam"); Assert.True(Why(sam)!.Contains("deleted"), "another account of the same name isn't them");

        Author Token(string name, DateTimeOffset? end = null) => new(Author.Token, a.Tokens.Create(name, Scope.Programmer, null, end, "boss").Token.Id, name);
        var bot = Token("bot"); var brief = Token("brief", DateTimeOffset.UtcNow.AddHours(1));
        Assert.True(Why(bot) == null && Why(brief) == null, "tokens too");
        a.Now += TimeSpan.FromHours(2); Assert.True(Why(brief)!.Contains("expired"), "expired");
        a.Tokens.Revoke(bot.Id!); Assert.True(Why(bot)!.Contains("revoked"), "revoked"); a.Tokens.Remove(bot.Id!); Assert.True(Why(bot)!.Contains("deleted"), "removed");
        var key = Author.Of(Principal.AccessKey(""))!; Assert.True(Why(key) == null, "the key"); a.Key = false; Assert.True(Why(key) != null, "no key any more");
        var hub = Author.Of(new Principal { Kind = PrincipalKind.Token, TokenId = "hub", Name = "Hub", ViaHub = true })!;
        Assert.True(Why(hub)!.Contains("isn't connected"), "no hub"); a.Authors.Hub = () => (Scope.Programmer, new[] { 1 }); Assert.True(Why(hub) == null && Why(hub, 2) != null, "as the hub may now");
        Assert.True(Author.Of(null) == null && Author.Of(Principal.Anonymous("")) == null && Why(new Author("what", null, "x")) != null, "nobody");
    }

    // ------------------------------------------------------------------ triggers

    private sealed class TrigRig : IDisposable
    {
        public readonly string Dir;
        public DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        public TimeSpan Up;
        public readonly Processor P;
        public readonly Accounts A;
        public readonly ScriptRunner Runner;
        public readonly ScriptStore Scripts;
        public readonly AlertEngine Alerts;
        public TriggerService T;
        public Func<TriggerResult> Snapshot = () => new(true, "ok");
        public int Snapshots;
        public TrigRig(string? dir = null)
        {
            Dir = dir ?? Paths.TempData();
            P = new Processor(Dir, 2); A = new Accounts(Paths.TempData());
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog"); Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"))) File.Copy(f.Source, Path.Combine(prog, f.Name), true);
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Runner = new ScriptRunner(P); Scripts = new ScriptStore(Dir);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            T = Make();
        }
        public TriggerService Make() => new(P, Runner, Scripts, new SlotLocks(null), Alerts, null, (_, _) => { Interlocked.Increment(ref Snapshots); return Task.FromResult(Snapshot()); }, () => Now, beat: false, authors: A.Authors, uptime: () => Up);
        public TriggerView Save(string json, Author? by = null, string? id = null) => T.Save(1, id, TriggerInput.Read(JsonDocument.Parse(json).RootElement), _ => true, by?.Name ?? "x", person: true, author: by)!;
        public string Script(string json) => Scripts.Save(1, null, OpenVP.Core.Scripting.Script.Parse(json), "x")!.Id;
        public void Boom() => P.Slot(1).ReportException("a handler", new InvalidOperationException("boom"));
        public void Pass(TimeSpan t) { Now += t; Up += t; }
        public TriggerView One => T.List(1)[0];
        public string All => string.Join("\n", T.History(1));
        public void Settled() => Assert.Eventually(() => T.List(1).All(v => v.State != "running"), "over", 10_000);
        public void Dispose() { T.Dispose(); Runner.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    private static string Trig(string then, string more = "") => $$"""{"name":"T","enabled":true,"when":{"type":"exception"},"then":[{{then}}],"cooldownSeconds":5{{more}}}""";
    private const string Shot = """{"type":"snapshot"}""";

    [Test]
    public static void A_trigger_stops_with_its_author_and_somebody_can_take_it_over()
    {
        using var r = new TrigRig();
        var (sam, id) = r.A.User("sam"); var (kim, _) = r.A.User("kim");
        var press = r.Script("""{"name":"S","live":{},"steps":[{"press":"toggle_press"}]}""");
        var t = r.Save(Trig($$"""{"type":"script","scriptId":"{{press}}"}"""), sam);
        r.Boom(); Assert.Eventually(() => r.T.History(1).Count == 1 && r.One.State == "on", "it runs while sam may", 10_000);
        Assert.Equal("done", r.T.History(1)[0].Outcome, r.All);
        r.A.Users.Delete(id); r.Pass(TimeSpan.FromMinutes(1));
        r.Boom(); Assert.Eventually(() => !r.One.Trigger.Enabled, "off when it is due", 10_000);
        Assert.True(r.Runner.Recent(1).Count == 1 && r.One.Trigger.OffReason!.Contains("sam") && r.One.FailuresInARow == 0, "and nothing was done: " + r.All);
        Assert.Eventually(() => r.Alerts.History().Any(a => a is { Kind: "automation.off", Severity: AlertSeverity.Info, Slot: 1 } && a.Title.Contains("“T”")), "somebody is told");
        r.Save("""{"enabled":true}""", kim, t.Trigger.Id);
        Assert.True(r.One.Trigger is { Author.Name: "kim", OffReason: null, Enabled: true }, "taken over");
        r.Pass(TimeSpan.FromMinutes(1)); r.Boom(); Assert.Eventually(() => r.Runner.Recent(1).Count == 2, "and it runs again", 10_000); r.Settled();

        // While its script runs, too; and at once when accounts are looked at.
        var wait = r.Script("""{"name":"W","live":{},"steps":[{"wait":60000},{"press":"toggle_press"}]}""");
        var (lee, leeId) = r.A.User("lee");
        r.Save($$"""{"then":[{"type":"script","scriptId":"{{wait}}"}]}""", lee, t.Trigger.Id);
        r.Pass(TimeSpan.FromMinutes(1)); r.Boom(); Assert.Eventually(() => r.Runner.Running(1) != null, "running", 10_000);
        r.A.Users.Update(leeId, disabled: true); r.T.CheckAuthors();
        Assert.Eventually(() => r.Runner.Running(1) == null && r.One is { State: "off" }, "stopped", 10_000);
        // One from before authors were kept goes on.
        r.Save(Trig(Shot), null); Assert.True(r.T.AllOn().Single().Trigger.Author == null, "no author"); r.T.CheckAuthors(); Assert.Equal(1, r.T.AllOn().Count, "goes on");
    }

    [Test]
    public static void What_strangers_report_starts_no_trigger_that_didnt_ask_for_it()
    {
        using var r = new TrigRig();
        r.Save("""{"name":"Any","enabled":true,"when":{"type":"alert"},"then":[{"type":"snapshot"}],"cooldownSeconds":5}""");
        void Report() => r.Alerts.Raise(new AlertCandidate(AlertKinds.ProblemReported, "p:" + r.Now.Ticks, AlertSeverity.Warning, "Somebody reported a problem", "x", 1, true));
        Report(); Thread.Sleep(100); Assert.Equal(0, r.T.History(1).Count, "not any alert");
        r.Save("""{"name":"Asked","enabled":true,"when":{"type":"alert","kinds":["problem.reported"]},"then":[{"type":"snapshot"}],"cooldownSeconds":5}""");
        r.Pass(TimeSpan.FromHours(1)); Report(); Assert.Eventually(() => r.T.History(1).Count == 1 && r.T.History(1)[0].Name == "Asked", "the one that names it", 10_000);
        r.Alerts.Raise(new AlertCandidate(AlertKinds.SlotStuck, "s", AlertSeverity.Warning, "Stuck", "x", 1)); Assert.Eventually(() => r.T.History(1).Any(h => h.Name == "Any"), "other alerts still do", 10_000);
    }

    [Test]
    public static void A_trigger_that_brings_OpenVP_down_ends_by_itself()
    {
        var dir = Paths.TempData();
        var file = Path.Combine(dir, "triggers", "slot01.json");
        string? id = null;
        var acted = 0;
        for (var start = 0; start < 8; start++)
        {
            // Each start: the event, the script begins, and OpenVP is gone. What it had written by then is what the next start finds.
            string? left = null;
            using (var r = new TrigRig(dir))
            {
                r.Now += TimeSpan.FromMinutes(start * 2);
                r.T.Dispose(); r.T = r.Make();
                if (id == null) id = r.Save(Trig(Shot, ""","maxPerHour":60""")).Trigger.Id;
                r.Snapshot = () => { left = File.ReadAllText(file); return new(true, "ok"); };
                r.Boom(); Thread.Sleep(50); r.Settled();
                acted += r.Snapshots;
                if (left == null) Assert.True(start >= 3 && !r.One.Trigger.Enabled && r.One.Trigger.OffReason!.Contains("3 times"), $"start {start}: off, {r.All}");
                else Assert.True(left.Contains("\"open\"") && left.Contains(id), "it was written down before it acted");
            }
            if (left != null) File.WriteAllText(file, left);
        }
        Assert.Equal(3, acted, "three times and no more");
    }

    [Test]
    public static void What_can_not_be_written_down_first_is_not_done_and_an_orderly_end_is_no_failure()
    {
        using var r = new TrigRig();
        r.Save(Trig(Shot));
        var file = Path.Combine(r.Dir, "triggers", "slot01.json");
        if (File.Exists(file)) File.Delete(file);
        Directory.CreateDirectory(file); // nothing can be written there
        r.Boom(); Assert.Eventually(() => r.T.History(1).Count == 1, "tried", 10_000);
        Assert.True(r.Snapshots == 0 && r.T.History(1)[0] is { Outcome: "skipped" } h && h.Results[0].Contains("couldn't be written down"), r.All);
        Directory.Delete(file); r.Settled();
        r.Pass(TimeSpan.FromMinutes(1));
        var gate = new TaskCompletionSource();
        r.Snapshot = () => { gate.Task.Wait(5000); return new(true, "ok"); };
        r.Boom(); Assert.Eventually(() => r.Snapshots == 1, "at work", 10_000);
        r.T.Dispose(); gate.SetResult();
        r.T = r.Make();
        Assert.True(r.One is { FailuresInARow: 0, RunsThisHour: >= 1 }, "ended as it should: counted, and no failure: " + r.All);
    }

    [Test]
    public static void The_hourly_limit_holds_when_the_clock_jumps_and_ends_when_it_was_wrong()
    {
        foreach (var jump in new[] { TimeSpan.FromDays(400), -TimeSpan.FromDays(400) })
        {
            using var r = new TrigRig();
            r.Save(Trig(Shot, ""","maxPerHour":1"""));
            r.Boom(); Assert.Eventually(() => r.Snapshots == 1, "once", 10_000); r.Settled();
            r.Now += jump; r.Boom();
            Assert.True(r.T.History(1)[0].Results[0].Contains("less than 5 seconds"), "the pause: " + r.All);
            r.Pass(TimeSpan.FromMinutes(1)); r.Boom();
            Assert.True(r.T.History(1)[0].Results[0].Contains("limit"), "the hour: " + r.All);
            r.T.Dispose(); r.T = r.Make(); r.Boom();
            Assert.True(r.T.History(1)[0].Results[0].Contains("limit") && r.Snapshots == 1, "after a restart as well: " + r.All);
            r.Now -= TimeSpan.FromDays(3650); r.T.Dispose(); r.T = r.Make(); // all it did lies years ahead now
            Assert.Equal(1, r.One.RunsThisHour, "it counts as now");
            r.Pass(TimeSpan.FromMinutes(61)); r.Boom();
            Assert.Eventually(() => r.Snapshots == 2, "and is over in an hour: " + r.All, 10_000); r.Settled();
        }
    }

    // ------------------------------------------------------------------ self-healing

    private const string Book = """
        { "id": "heal", "title": "Heal", "appliesTo": { "alertKinds": ["device.silent", "problem.reported"] }, "steps": [
          { "id": "act", "kind": "act", "text": "Do it.", "do": "DO", "risk": "medium", "approvedFor": ["automatic"], "onPass": "ok", "onFail": "nok" },
          { "id": "ok", "kind": "end", "result": "fixed", "text": "Works." }, { "id": "nok", "kind": "end", "result": "escalate", "text": "Call someone." } ] }
        """;

    private sealed class Nothing : IPlaybookRoom
    {
        public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names) => new(new Dictionary<string, object>(), [], true);
        public string? Control(PlaybookSituation where, string name) => name;
    }
    private sealed class Exec : IPlaybookExecutor
    {
        public int Ran;
        public Action? Then;
        public Task<PlaybookActOutcome> RunAsync(PlaybookActRequest q, CancellationToken cancel) { Ran++; Then?.Invoke(); return Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Done, "ok")); }
    }

    private sealed class HealRig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        public TimeSpan Up;
        public readonly string Dir;
        public readonly Processor P; public readonly Accounts A = new(Paths.TempData()); public readonly AlertEngine Alerts; public readonly PlaybookStore Store; public readonly PlaybookEngine Engine;
        public readonly Exec Exec = new(); public readonly SelfHealService S;
        public string? Blind;
        public HealRig(string? dir = null, DateTimeOffset? now = null, string act = "\"press\", \"control\": \"Connect\"")
        {
            Dir = dir ?? Paths.TempData(); Now = now ?? Now;
            P = new Processor(Dir, 1);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Store = new PlaybookStore(Dir);
            if (Store.Get("heal") == null) Store.Save(Book.Replace("\"DO\"", act));
            Engine = new PlaybookEngine(Store, new Nothing(), Exec, null, clock: () => Now, autoTick: false);
            S = new SelfHealService(P, Engine, Store, Alerts, null, (_, _, _) => null, clock: () => Now, autoTick: false, authors: A.Authors, uptime: () => Up) { CantTell = (_, _, _) => Blind };
            Exec.Then = () => Alerts.Resolve("silent");
        }
        public void On(Author? by) => S.Save(1, new SelfHealSettings { Mode = SelfHealMode.On, MaxPerHour = 1, MaxPerDay = 2 }, [new("heal", Store.Get("heal")!.Playbook.Version)], by?.Name ?? "x", by);
        public void Silent() => Alerts.Raise(new AlertCandidate(AlertKinds.DeviceSilent, "silent", AlertSeverity.Warning, "Codec isn't answering", "x", 1, false, [new("Device", "Codec")]));
        public void Pass(double seconds) { for (; seconds > 0; seconds -= 5) { Now = Now.AddSeconds(5); Up += TimeSpan.FromSeconds(5); Engine.Tick(); S.Tick(); } }
        public void Dispose() { S.Dispose(); Engine.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Self_healing_stops_with_whoever_allowed_it()
    {
        using var r = new HealRig();
        var (sam, id) = r.A.User("sam"); var (kim, _) = r.A.User("kim", Role.Admin);
        r.On(sam); r.Silent(); r.Pass(120);
        Assert.Equal(1, r.Exec.Ran, "while sam may");
        r.A.Users.Update(id, Role.Viewer);
        r.Pass(3600); r.Silent(); r.Pass(120);
        var v = r.S.View(1);
        Assert.True(r.Exec.Ran == 1 && v.Settings is { Mode: SelfHealMode.Off, OffReason: { } why } && why.Contains("sam") && v.Now.Count == 0, "off: " + v.Settings.OffReason);
        Assert.True(r.Alerts.History().Any(a => a.Kind == "automation.off" && a.Title.Contains("Self-healing")), "and told");
        using (var again = new HealRig(r.Dir, r.Now)) Assert.True(again.S.View(1).Settings is { Mode: SelfHealMode.Off, OffReason: not null }, "after a restart too");
        r.On(kim); Assert.True(r.S.On().Single().Author == kim && r.S.View(1).Settings.OffReason == null, "taken over");
        r.Alerts.Resolve("silent"); r.Alerts.Raise(new AlertCandidate(AlertKinds.ProblemReported, "p", AlertSeverity.Warning, "Somebody says", "x", 1, true)); r.Pass(120);
        Assert.True(r.S.View(1).Now.Count == 0 && r.Exec.Ran == 1, "what a stranger reports starts nothing");
        r.Pass(3600); r.Silent(); r.Pass(120); Assert.Equal(2, r.Exec.Ran, "but an alert does");
    }

    [Test]
    public static void Self_healing_restarts_nothing_where_nobody_could_tell()
    {
        using var r = new HealRig(act: "\"restart\"") { Blind = "Nothing confirmed tells it. Confirm it in the room model." };
        r.On(null); r.Silent(); r.Pass(120);
        Assert.True(r.Exec.Ran == 0 && r.S.View(1) is { Stopped: { } stop, CantTell: not null } && stop.Why.Contains("Confirm") && r.Alerts.IsActive("selfheal.stopped:1"), "a person is called, with the reason: " + r.S.View(1).Stopped?.Why);
        r.Blind = null; r.S.Resume(1, "x"); r.Alerts.Resolve("silent"); r.Silent(); r.Pass(120);
        Assert.Equal(1, r.Exec.Ran, "once it can");
    }

    [Test]
    public static void Self_healing_keeps_its_limits_when_the_clock_jumps()
    {
        foreach (var jump in new[] { TimeSpan.FromDays(400), -TimeSpan.FromDays(400) })
        {
            string dir; DateTimeOffset now;
            using (var r = new HealRig())
            {
                r.On(null); r.Silent(); r.Pass(60); Assert.Equal(1, r.Exec.Ran, "once");
                r.Now += jump; r.Pass(180); r.Silent(); r.Pass(120);
                Assert.True(r.Exec.Ran == 1 && r.S.View(1).Stopped!.Why.Contains("in an hour"), $"{jump}: the limit is still reached: {r.S.View(1).Stopped?.Why}");
                (dir, now) = (r.Dir, r.Now);
            }
            using (var r = new HealRig(dir, now)) Assert.Equal(1, r.S.View(1).LastHour, "after a restart too");
            // What it did lies years ahead: counted as now, and over in time, however often OpenVP starts.
            using (var r = new HealRig(dir, now.AddYears(-9))) Assert.Equal(1, r.S.View(1).LastDay, "as now");
            using (var r = new HealRig(dir, now.AddYears(-9).AddHours(25))) Assert.Equal(0, r.S.View(1).LastDay, "and over a day later");
        }
    }

    // ------------------------------------------------------------------ schedules, deploys, the server

    [Test]
    public static void A_schedule_that_lost_its_author_is_switched_off_when_its_time_comes()
    {
        var a = new Accounts(Paths.TempData());
        var (sam, id) = a.User("sam");
        var now = new DateTimeOffset(2026, 6, 1, 2, 0, 0, TimeSpan.Zero);
        var ran = new List<string>(); var off = new List<string>();
        var dir = Paths.TempData();
        using var s = new Scheduler(dir, (d, _) => { lock (ran) ran.Add(d.Name); return Task.FromResult("ok"); }, TimeZoneInfo.Utc, () => now, autoStart: false) { WhyNot = d => a.Authors.WhyNot(d.Author, d.Action.Slot, [Perm.Schedule]) };
        s.SwitchedOff += (d, why) => off.Add(d.Name + ": " + why);
        ScheduleDef Def(string name, Author? by, string type = ScheduleAction.Restart) => new() { Name = name, Mode = "daily", Time = "03:00", Author = by, Action = new ScheduleAction { Type = type, Slot = type == ScheduleAction.Backup ? null : 1 } };
        var mine = s.Add(Def("Sam's", sam)); s.Add(Def("Old", null)); s.Add(Def("Backup", sam, ScheduleAction.Backup));
        now = now.AddHours(1); s.Tick(); Assert.Eventually(() => ran.Count == 3, "all run"); 
        a.Users.Delete(id); now = now.AddDays(1); s.Tick();
        Assert.Eventually(() => ran.Count == 5 && s.History().Any(h => h.Status == "skipped"), "the backup and the one from before go on: " + string.Join(",", ran));
        Assert.True(s.Get(mine.Id) is { Enabled: false, OffReason: { } why } && why.Contains("sam") && off.Count == 1, "off, once");
        using (var again = new Scheduler(dir, (_, _) => Task.FromResult(""), TimeZoneInfo.Utc, () => now, autoStart: false)) Assert.True(again.Get(mine.Id) is { Enabled: false, Author.Id: not null }, "kept");
        Assert.Eventually(() => s.RunNowAsync(mine.Id).Result != null, "a person can still run it"); Assert.Equal("Sam's", ran[^1], "now");
    }

    [Test]
    public static void The_server_says_what_an_account_still_runs_and_stops_it_with_the_account()
    {
        using var s = new OpsTestServer(); s.LoadSample(1);
        Assert.Equal(200, s.Post("/api/users", new { name = "boss", password = Password, role = "admin" }).Status, "an admin");
        var id = s.Post("/api/users", new { name = "sam", password = Password, role = "programmer" }).Json.GetProperty("id").GetString();
        using var sam = new SecClient(s);
        Assert.Equal(200, sam.Post("/api/login", new { user = "sam", name = "sam", password = Password }).Status, "signed in");
        var script = sam.Post("/api/slots/1/scripts", new { source = """{"name":"S","live":{},"steps":[{"press":"toggle_press"}]}""" }).Json.GetProperty("script").GetProperty("id").GetString();
        var wait = """{"name":"W","live":{},"steps":[{"wait":60000}]}""";
        var trig = sam.Post("/api/slots/1/triggers", new { name = "Acts", enabled = true, when = new { type = "alert" }, then = new[] { new { type = "script", scriptId = script } }, cooldownSeconds = 5 });
        Assert.Equal(200, trig.Status, trig.Text);
        // Whose it is can't be claimed.
        var sched = sam.Post("/api/schedules", new { name = "Nightly", mode = "daily", time = "03:00", author = new { kind = "key", name = "x" }, action = new { type = "restart", slot = 1 } });
        Assert.Equal(200, sched.Status, sched.Text);
        Assert.Equal(202, sam.Post("/api/slots/1/scripts/run", new { source = wait }).Status, "a script runs");
        var runs = s.Get($"/api/users/{id}/runs").Text;
        Assert.True(runs.Contains("Acts") && runs.Contains("Nightly") && sam.Get($"/api/users/{id}/runs").Status == 403, "asked before it is deleted: " + runs);
        var gone = s.Delete("/api/users/" + id);
        Assert.True(gone.Status == 200 && gone.Text.Contains("Acts") && gone.Text.Contains("Nightly"), "and said after: " + gone.Text);
        var t = s.Get("/api/slots/1/triggers").Json.GetProperty("triggers")[0];
        Assert.True(!t.GetProperty("enabled").GetBoolean() && t.GetProperty("offReason").GetString()!.Contains("deleted"), "the trigger is off");
        var d = s.Get("/api/schedules").Json.GetProperty("schedules")[0];
        Assert.True(!d.GetProperty("enabled").GetBoolean() && d.GetProperty("offReason").GetString()!.Contains("sam"), "the schedule too: " + d);
        Assert.Eventually(() => s.Get("/api/slots/1/scripts").Text.Contains("was deleted"), "and the running script stopped", 10_000);
        Assert.True(s.Get("/api/alerts").Text.Contains("take it over"), "somebody is told");
        // Taken over by switching it on.
        Assert.Equal(400, s.Put("/api/slots/1/triggers/" + t.GetProperty("id").GetString(), new { enabled = true }).Status, "not with the access key, which names nobody");
        Assert.Equal(200, s.Person.Put("/api/slots/1/triggers/" + t.GetProperty("id").GetString(), new { enabled = true }).Status, "taken over");
        Assert.True(s.Get("/api/health/setup").Text is var audit && !audit.Contains("Nobody is named"), "nothing without an owner: " + audit);
    }
}
