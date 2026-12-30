using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Known-good versions: what marks one, what the clean-up leaves alone, and a crashing slot going back to it once.</summary>
public static class KnownGoodTests
{
    private const string Pass = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""";
    private const string Fail = """{"name":"x","tests":[{"name":"t","steps":[{"expect":"nothing_like_it","value":true,"timeoutMs":10}]}]}""";
    private static readonly Principal Admin = new() { Kind = PrincipalKind.User, Name = "Ada", UserId = "ada", Perms = new HashSet<Perm> { Perm.Admin } };

    /// <summary>Loads .fake files. One whose text has "noload" or "nostart" fails there.</summary>
    private sealed class FakeLoader : IProgramLoader
    {
        public readonly List<string> Loads = new();
        public bool CanLoad(string path) => path.EndsWith(".fake", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot)
        {
            var text = File.ReadAllText(path);
            lock (Loads) Loads.Add(text);
            if (text.Contains("noload")) throw new InvalidDataException("bad program");
            return new FakeRuntime(text);
        }
    }

    private sealed class FakeRuntime(string text) : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => text;
        public void Start() { if (text.Contains("nostart")) throw new InvalidOperationException("won't start"); }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    /// <summary>Two slots put together as the server does it, with a clock that only moves by hand.</summary>
    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir;
        public readonly Processor P;
        public readonly FakeLoader L = new();
        public readonly ProgramVersions V;
        public readonly SlotSnapshots Snaps;
        public readonly SlotLocks Locks;
        public readonly AlertEngine Alerts;
        public readonly MonitorLoop Monitor;
        public readonly RoomCheckService Checks;
        public readonly KnownGoodService K;
        public readonly CrashSupervisor Sup;
        public readonly List<string> Acted = new();
        public int LoaderCalls;
        public bool SnapshotFails;
        public Action? BeforeBegin;

        public Rig(string? dir = null, int keep = 30, bool on = true)
        {
            Dir = dir ?? Paths.TempData();
            P = new Processor(Dir, 2);
            P.AddLoader(L);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            V = new ProgramVersions(Dir, keep, () => Now);
            Snaps = new SlotSnapshots(Dir);
            Locks = new SlotLocks(null, () => Now);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Monitor = new MonitorLoop(P, Alerts, () => cfg, null, autoStart: false);
            Checks = new RoomCheckService(P, Locks, null, Alerts, clock: () => Now);
            K = new KnownGoodService(P, V, Checks, Locks, Alerts, () => Now) { Loader = GoBack };
            Sup = new CrashSupervisor(P, TimeSpan.Zero, TimeSpan.Zero, () => Now) { Fallback = K };
            Sup.Acted += Monitor.OnCrash;
            Sup.Acted += (_, what, _) => { lock (Acted) Acted.Add(what); };
            if (on) P.Slot(1).UpdateSettings(s => s with { Crash = new CrashPolicy { Mode = CrashPolicy.Limited, MaxRestarts = 2, FallBackToKnownGood = true } });
        }

        private void GoBack(KnownGoodLoad l)
        {
            LoaderCalls++;
            BeforeBegin?.Invoke();
            P.WithSlotLocked(l.Slot, slot =>
            {
                if (SnapshotFails) throw new IOException("the disk is full");
                var snap = Snaps.Take(l.Slot, slot.Runtime?.ProgramName, Path.GetFileName(slot.ProgramPath), "before going back");
                if (l.Begin(snap?.Id)) Install(l.Slot, l.Files, "known-good", Actors.Auto);
                return 0;
            });
        }

        public ProgramVersion Install(int n, IReadOnlyList<(string Name, byte[] Data)> files, string how = "upload", string who = "Sam") => P.WithSlotLocked(n, slot =>
        {
            slot.Unload();
            var dir = DataLayout.Uploads(Dir, n);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            foreach (var f in files) File.WriteAllBytes(Path.Combine(dir, f.Name), f.Data);
            Sup.ClearHistory(n);
            try { P.LoadProgram(n, Path.Combine(dir, files[0].Name)); } catch (Exception) { } // the server answers 422 and goes on
            return V.Record(n, files, how, who);
        });

        /// <summary>A person loads a program with this text; time moves on so every load has its own.</summary>
        public ProgramVersion Load(string text, int slot = 1)
        {
            Now += TimeSpan.FromMinutes(30);
            var v = Install(slot, [("Room.fake", Encoding.UTF8.GetBytes(text))]);
            Now += TimeSpan.FromMinutes(1);
            return v;
        }

        public RoomCheckRun Check(string suite)
        {
            var c = Checks.Store.Add(1, new RoomCheck { Name = "c" + Checks.Store.List(1).Count, Suite = suite }).Check;
            return Checks.RunAsync(new RoomCheckRequest(1, c.Id, Who: "Sam")).GetAwaiter().GetResult();
        }

        /// <summary>Good is loaded and marked, then bad is loaded.</summary>
        public (ProgramVersion Good, ProgramVersion Bad) Prepare(string good = "good", string bad = "bad")
        {
            var g = Load(good);
            K.Mark(1, g.Id, "Sam");
            return (g, Load(bad));
        }

        /// <summary>One crash, handled when this returns.</summary>
        public void Crash(string reason = "boom")
        {
            var s = P.Slot(1);
            Assert.Equal(SlotState.Running, s.State, "running before it crashes");
            int acted; lock (Acted) acted = Acted.Count;
            var generation = s.Generation;
            s.Fault(reason);
            Assert.Eventually(() => { lock (Acted) if (Acted.Count == acted) return false; return s.State == SlotState.Running && s.Generation != generation || !Busy(); }, "the crash was handled");
            Assert.Eventually(() => !Busy(), "and finished");
        }

        // The supervisor is done when its last word is about staying stopped, or what it promised has happened.
        private bool Busy()
        {
            string last; lock (Acted) last = Acted[^1];
            var action = Sup.Status(1).LastAction;
            return last.StartsWith("restarting") ? P.Slot(1).State != SlotState.Running
                : last.StartsWith(CrashSupervisor.GoingBack) && action == "stopped" && !P.RecentLog(1).TakeLast(3).Any(e => e.Message.StartsWith("Crash policy: the slot was changed") || e.Message.StartsWith("Crash policy: the crash policy was changed"));
        }

        public void CrashUntilGivenUp() { for (var i = 0; i < 3; i++) Crash(); }
        public string Running => P.Slot(1).State == SlotState.Running ? P.Slot(1).Runtime!.ProgramName : P.Slot(1).State.ToString();
        public string LastActed { get { lock (Acted) return Acted[^1]; } }
        public AlertView? Alert => Alerts.Active().SingleOrDefault(a => a.Kind == AlertKinds.CrashFallback);
        public bool GaveUp => Alerts.Active().Any(a => a.Kind == AlertKinds.CrashGiveUp);

        public void Dispose() { Sup.Dispose(); K.Dispose(); Checks.Dispose(); Monitor.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    // ------------------------------------------------------------------ marking

    [Test]
    public static void A_green_check_marks_exactly_the_loaded_version()
    {
        using var r = new Rig();
        var a = r.Load("a");
        Assert.True(r.K.Status(1) is { Mark: null, Ready: false } st && st.LoadedVersion == a.Id, "known, not marked");
        Assert.Equal(RoomHealth.Red, r.Check(Fail).Status, "red");
        Assert.True(r.K.Status(1).Mark == null, "red marks nothing");
        r.Check(Pass);
        Assert.True(r.K.Status(1).Mark == null, "nor does one green while another check still fails");
        foreach (var c in r.Checks.Store.List(1).ToList()) r.Checks.Store.Delete(1, c.Id);
        var green = r.Check(Pass);
        Assert.Equal(RoomHealth.Green, green.Status, "green: " + green.Reason);
        var m = r.K.Status(1).Mark!;
        Assert.True(m.VersionId == a.Id && m.How == KnownGoodMark.ByCheck && m.CheckId == green.CheckId && m.CheckName == green.Name && m.RunId == green.Id && m.Who == "Sam" && m.Time == green.Finished && m.Why == green.Reason, "when, why and which check: " + m);

        var b = r.Load("b");
        Assert.Equal(a.Id, r.K.Status(1).Mark!.VersionId, "loading another version changes nothing");
        r.P.Restart(1);
        r.Check(Pass);
        Assert.Equal(b.Id, r.K.Status(1).Mark!.VersionId, "the newest that passed, also after a restart from the same files");
        Assert.Equal(b.Id, new ProgramVersions(r.Dir).KnownGood(1).Mark!.VersionId, "kept on disk");
    }

    [Test]
    public static void A_version_that_cant_be_proven_is_not_marked()
    {
        using var r = new Rig();
        r.Load("a");
        var file = Path.Combine(DataLayout.Uploads(r.Dir, 1), "Room.fake");
        File.WriteAllText(file, "edited since");
        Assert.Equal(RoomHealth.Green, r.Check(Pass).Status, "the check itself passes");
        Assert.True(r.K.Status(1) is { Mark: null, LoadedVersion: null } s && s.LoadedUnknown!.Contains("changed after"), "the files changed after the load");
        Assert.Throws<InvalidOperationException>(() => r.K.Mark(1, null, "Sam"));

        r.P.Restart(1);
        r.Check(Pass);
        Assert.True(r.K.Status(1) is { Mark: null } s2 && s2.LoadedUnknown!.Contains("versions OpenVP keeps"), "loaded as edited, but no version has these files");

        var elsewhere = Path.Combine(r.Dir, "Room.fake");
        File.WriteAllText(elsewhere, "a");
        r.P.LoadProgram(1, elsewhere);
        r.Check(Pass);
        Assert.True(r.K.Status(1) is { Mark: null } s3 && s3.LoadedUnknown!.Contains("own copy"), "not from the slot's own copy");

        var before = r.Now;
        r.Load("a");
        Assert.True(r.K.LoadedVersion(1, before).WhyNot!.Contains("meanwhile"), "a load during the check");
        Assert.True(r.K.LoadedVersion(1, r.Now).Version != null, "and none during it");

        using var late = new KnownGoodService(r.P, r.V, clock: () => r.Now);
        r.P.Slot(1).UpdateSettings(x => x with { Name = "Room" });
        Assert.True(late.LoadedVersion(1).Version == null, "a program that was there before the service is unknown, whatever its files say");
    }

    [Test]
    public static void The_simpl_sample_passes_and_is_marked()
    {
        using var r = new Rig();
        var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
        var v = r.Install(1, ProgramSource.Companions(smw).Select(f => (f.Name, File.ReadAllBytes(f.Source))).ToList());
        var run = r.Check("""{"name":"x","tests":[{"name":"toggles","steps":[{"press":"toggle_press","holdMs":10,"settleMs":10},{"expect":"toggle_press","value":false}]}]}""");
        Assert.Equal(RoomHealth.Green, run.Status, run.Reason);
        Assert.Equal(v.Id, r.K.Status(1).Mark?.VersionId, "a real program with its companion files: " + r.K.Status(1).LoadedUnknown);
    }

    [Test]
    public static void Marking_by_hand_clearing_deleting_and_damage()
    {
        using var r = new Rig();
        var a = r.Load("a");
        var b = r.Load("b");
        Assert.Throws<KeyNotFoundException>(() => r.K.Mark(1, "../../etc", "Sam"));
        Assert.Throws<KeyNotFoundException>(() => r.K.Mark(1, "ffffffffffff", "Sam"));
        Assert.Throws<KeyNotFoundException>(() => r.K.Mark(9, a.Id, "Sam"));
        Assert.Throws<ArgumentException>(() => r.K.Mark(1, a.Id, "Sam", new string('x', 501)));
        var m = r.K.Mark(1, a.Id, "Sam", " used all year ");
        Assert.True(m is { How: KnownGoodMark.ByHand, Who: "Sam", Why: "used all year", CheckId: null }, "by hand: " + m);
        Assert.Equal(b.Id, r.K.Mark(1, null, "Sam").VersionId, "no id: what is loaded");
        Assert.True(r.K.Clear(1, "Sam") && !r.K.Clear(1, "Sam") && r.K.Status(1).Mark == null, "cleared once");

        r.K.Mark(1, a.Id, "Sam");
        File.WriteAllText(Path.Combine(r.V.FolderOf(1, b.Id)!, "Room.fake"), "tampered");
        Assert.Throws<InvalidOperationException>(() => r.K.Mark(1, b.Id, "Sam"));
        Assert.Equal(a.Id, r.K.Status(1).Mark!.VersionId, "a refused mark changes nothing");
        r.V.Delete(1, a.Id);
        Assert.True(r.K.Status(1).Mark == null, "deleting the version by hand takes the mark along");

        File.WriteAllText(Path.Combine(r.Dir, "versions", "slot01", "knowngood.json"), "{ torn");
        Assert.True(r.K.Status(1).Mark == null, "a damaged file is no mark");
        File.WriteAllText(Path.Combine(r.Dir, "versions", "slot01", "knowngood.json"), """{"mark":{"versionId":"../../x"}}""");
        Assert.True(r.K.Status(1).Mark == null, "nor is an id that isn't one");
    }

    [Test]
    public static void The_clean_up_leaves_the_known_good_version_alone()
    {
        using var r = new Rig(keep: 2);
        var a = r.Load("a");
        r.K.Mark(1, a.Id, "Sam");
        foreach (var t in new[] { "b", "c", "d", "e" }) r.Load(t);
        Assert.Equal(3, r.V.List(1).Count, "two newest and the known-good one");
        Assert.True(r.V.ReadFiles(1, a.Id) != null, "with its files");
        r.V.SetKeep(1);
        Assert.Equal(2, r.V.List(1).Count, "also when the limit is lowered");
        var e = r.V.List(1)[0];
        r.K.Mark(1, e.Id, "Sam");
        r.Load("f");
        Assert.True(r.V.Get(1, a.Id) == null && r.V.Get(1, e.Id) != null, "the mark moved, and the old one is ordinary again");
    }

    [Test]
    public static void A_folder_has_the_same_hash_as_its_files_and_the_formula_hasnt_changed()
    {
        // Another formula would make every version already on disk unknown.
        const string expected = "99c0d0d0d9a42e03e0ac31f2bea9d6668f80440ed602a1fa8e1623190d76f071";
        Assert.Equal(expected, ProgramVersions.HashOf([("Room.smw", "one"u8.ToArray()), ("Room.sig", "two"u8.ToArray())]), "of files");
        var dir = Paths.TempData();
        Assert.True(ProgramVersions.HashOfFolder(dir) == null && ProgramVersions.HashOfFolder(Path.Combine(dir, "none")) == null, "nothing to hash");
        File.WriteAllText(Path.Combine(dir, "Room.smw"), "one");
        File.WriteAllText(Path.Combine(dir, "Room.sig"), "two");
        Assert.Equal(expected, ProgramVersions.HashOfFolder(dir), "of the folder");
    }

    // ------------------------------------------------------------------ going back

    [Test]
    public static void A_crashing_slot_goes_back_once_and_says_so()
    {
        using var r = new Rig(keep: 1);
        var (good, bad) = r.Prepare();
        Assert.True(r.K.Status(1) is { Enabled: true, Ready: true } s && s.Text.Contains(good.Id[..7]), "ready");
        r.Crash(); r.Crash();
        Assert.Equal("bad", r.Running, "two restarts first");
        Assert.Equal(0, r.LoaderCalls, "not yet");
        r.Crash("unhandled Oops");
        Assert.Equal("good", r.Running, "went back");
        Assert.Equal("went back", r.Sup.Status(1).LastAction, "status");
        var f = r.K.Status(1).Fallback!;
        Assert.True(f.FromVersion == bad.Id && f.ToVersion == good.Id && f.Crashes == 3 && f.Reason == "unhandled Oops" && f.Result == KnownGoodFallback.Done && f.Open, "written down: " + f);
        Assert.Equal("bad", r.Snaps.Get(1, f.Snapshot)!.Program, "with a snapshot of what was running");
        Assert.True(r.V.ReadFiles(1, bad.Id) != null, "and the crashed version survives a limit of one");
        var a = r.Alert!;
        Assert.True(a.Title == $"Slot 1 went back to version “Room” ({good.Id[..7]}) from {good.FirstLoaded.ToLocalTime():yyyy-MM-dd} after 3 crashes", a.Title);
        Assert.True(!r.GaveUp, "not reported as staying stopped");

        r.Crash();
        Assert.Equal("Error", r.Running, "the known-good version crashed too: stays stopped, no restarts");
        Assert.Equal(1, r.LoaderCalls, "once");
        Assert.True(r.GaveUp && r.Alert!.Message.Contains("crashed too"), "both alerts say it");
        r.Sup.ClearHistory(1);
        r.P.Restart(1);
        r.Crash();
        Assert.Equal("Error", r.Running, "starting it again by hand doesn't start the round again");
    }

    [Test]
    public static void The_alert_stays_until_acknowledged_and_then_the_policy_works_as_usual()
    {
        using var r = new Rig();
        r.Prepare();
        var notes = new List<string>();
        r.K.Noted += (_, action, _, who) => notes.Add(action + "/" + who);
        r.CrashUntilGivenUp();
        Assert.Equal("good", r.Running, "went back");
        r.P.Restart(1);
        r.Check(Pass);
        Assert.True(r.Alert != null, "restarting or passing a check doesn't clear it");
        r.Alerts.Acknowledge(r.Alert!.Id, "Kim");
        Assert.True(r.Alert == null && r.K.Status(1).Fallback is { Open: false, AckBy: "Kim" }, "acknowledged in the alert list");
        Assert.True(!r.K.Acknowledge(1, "Kim"), "nothing left to acknowledge");
        Assert.Equal("knowngood.fallback/auto,knowngood.ack/Kim", string.Join(",", notes), "for the activity log");
        r.Crash();
        Assert.Equal("good", r.Running, "restarted as usual");
        r.Crash(); r.Crash();
        Assert.Equal("Error", r.Running, "and then stays stopped");
        Assert.True(r.LoaderCalls == 1 && r.LastActed.Contains("that is the known-good version"), "never from a version to itself: " + r.LastActed);
    }

    [Test]
    public static void The_fall_back_survives_a_restart_of_openvp_until_another_program_is_loaded()
    {
        var dir = Paths.TempData();
        ProgramVersion good, bad;
        using (var r = new Rig(dir))
        {
            (good, bad) = r.Prepare();
            r.CrashUntilGivenUp();
        }
        using var q = new Rig(dir);
        Assert.True(q.Alert != null, "raised again");
        q.P.LoadProgram(1, Path.Combine(DataLayout.Uploads(dir, 1), "Room.fake")); // what start-up does
        Assert.True(q.Alert != null, "bringing the same program back isn't loading another");
        q.Crash();
        Assert.True(q.Running == "Error" && q.LoaderCalls == 0, "still the same round");

        q.Install(1, q.V.ReadFiles(1, bad.Id)!); // undo
        Assert.True(q.Alert == null && q.K.Status(1).Fallback is { Open: false, Replaced: not null }, "loading another program ends it");
        q.CrashUntilGivenUp();
        Assert.True(q.Running == "good" && q.LoaderCalls == 1 && q.Alert != null, "which makes the next one a new round");
    }

    [Test]
    public static void It_stays_stopped_when_going_back_isnt_allowed_or_makes_no_sense()
    {
        void Stays(string why, Action<Rig> arrange, bool on = true, int calls = 0)
        {
            using var r = new Rig(on: on);
            r.Prepare();
            if (!on) r.P.Slot(1).UpdateSettings(s => s with { Crash = new CrashPolicy { Mode = CrashPolicy.Limited, MaxRestarts = 2 } });
            arrange(r);
            var loads = r.L.Loads.Count;
            r.CrashUntilGivenUp();
            Assert.Equal("Error", r.Running, why);
            Assert.True(r.LastActed.Contains(why), $"says “{why}”: {r.LastActed}");
            Assert.True(r.GaveUp && r.Alert == null && r.K.Status(1).Fallback == null, "reported as staying stopped: " + why);
            Assert.Equal(calls, r.LoaderCalls, "loader calls: " + why);
            Assert.Equal(loads + 2, r.L.Loads.Count, "nothing but the two restarts: " + why);
        }
        Stays("so it stays stopped", _ => { }, on: false);
        Stays("locked by Ada", r => r.Locks.Lock(1, Admin, "live event", null));
        Stays("no version is marked", r => r.K.Clear(1, "Sam"));
        Stays("that is the known-good version", r => r.K.Mark(1, null, "Sam"));
        Stays("isn't set up", r => r.K.Loader = null);
        Stays("damaged", r => File.WriteAllText(Path.Combine(r.V.FolderOf(1, r.K.Status(1).Mark!.VersionId)!, "Room.fake"), "tampered"));
        Stays("files are gone", r => Directory.Delete(r.V.FolderOf(1, r.K.Status(1).Mark!.VersionId)!, true));
        Stays("can't tell which version", r => File.WriteAllText(Path.Combine(DataLayout.Uploads(r.Dir, 1), "extra.sig"), "x"));
        Stays("the disk is full", r => r.SnapshotFails = true, calls: 1);
        Stays("locked by Ada", r => r.BeforeBegin = () => r.Locks.Lock(1, Admin, null, null), calls: 1);
        Stays("wasn't loaded", r => r.K.Loader = _ => r.LoaderCalls++, calls: 1);
    }

    [Test]
    public static void A_program_loaded_by_a_person_meanwhile_is_left_alone()
    {
        using var r = new Rig();
        r.Prepare();
        r.BeforeBegin = () => r.Load("theirs");
        r.CrashUntilGivenUp();
        Assert.Equal("theirs", r.Running, "theirs runs on");
        Assert.True(r.K.Status(1).Fallback == null && r.Alert == null && !r.GaveUp, "and nothing is reported");
    }

    [Test]
    public static void A_known_good_version_that_doesnt_load_or_start_is_tried_once()
    {
        foreach (var how in new[] { "noload", "nostart" })
        {
            using var r = new Rig();
            r.Prepare(good: how);
            r.CrashUntilGivenUp();
            Assert.Equal("Error", r.Running, how);
            Assert.Equal(1, r.LoaderCalls, "once: " + how);
            Assert.True(r.K.Status(1).Fallback is { Result: KnownGoodFallback.Failed, Open: true, Error.Length: > 0 }, "kept for undo: " + how);
            Assert.True(r.Alert!.Title.Contains("couldn't go back") && r.GaveUp, "said clearly: " + r.Alert.Title);
        }
    }

    [Test]
    public static void The_option_is_off_unless_asked_for_and_old_settings_load_unchanged()
    {
        const string old = """{"roomId":"R1","crash":{"mode":"limited","maxRestarts":4,"windowMinutes":20,"stuckSeconds":30,"faultOnUnhandled":true}}""";
        var s = SlotSettings.FromJson(old);
        Assert.Equal(new CrashPolicy { Mode = "limited", MaxRestarts = 4, WindowMinutes = 20, StuckSeconds = 30, FaultOnUnhandled = true }, s.Crash, "as before, and off");
        SlotSettings Patch(SlotSettings x, string json) => x.WithPatch(JsonDocument.Parse(json).RootElement).Validated();
        var on = Patch(s, """{"crash":{"fallBackToKnownGood":true}}""");
        Assert.True(on.Crash is { FallBackToKnownGood: true, MaxRestarts: 4 }, "patched");
        Assert.True(SlotSettings.FromJson(on.ToJson()).Crash.FallBackToKnownGood, "kept");
        Assert.Throws<ArgumentException>(() => Patch(s, """{"crash":{"fallBackToKnownGood":"yes"}}"""));
    }
}
