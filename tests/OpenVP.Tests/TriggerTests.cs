using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Scripting;
using OpenVP.Core.Security;
using OpenVP.Core.Triggers;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Triggers in the core: each event, the limits, loops, failures, locks, end dates, and what survives a restart, a damaged file and an import.</summary>
public static class TriggerTests
{
    private sealed class Quiet : IAlertDispatcher
    {
        public void Enqueue(AlertChannel channel, Notification note, bool retry, Action<DeliveryOutcome> done) { }
        public Task<DeliveryOutcome> SendNowAsync(AlertChannel channel, Notification note, CancellationToken ct) => Task.FromResult(new DeliveryOutcome(true, 1, 0, null));
        public void Dispose() { }
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public readonly Processor P;
        public readonly ScriptRunner Runner;
        public readonly ScriptStore Scripts;
        public readonly SlotLocks Locks = new(null);
        public readonly AlertEngine Alerts;
        public readonly FlightRecorder Flight;
        public TriggerService T;
        public readonly List<string> Notes = new(), Log = new(), Snapshots = new();
        public Func<TriggerResult> Snapshot = () => new(true, "Saved a snapshot.");
        public Rig()
        {
            P = new Processor(Dir, 2);
            P.LogWritten += e => { lock (Log) Log.Add(e.Message); };
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"))) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Runner = new ScriptRunner(P); Scripts = new ScriptStore(Dir); Flight = new FlightRecorder(P);
            Alerts = new AlertEngine(() => AlertConfig.Default(), new Quiet(), clock: () => Now);
            T = Make();
        }
        public TriggerService Make()
        {
            var t = new TriggerService(P, Runner, Scripts, Locks, Alerts, Flight, (n, name) => { lock (Snapshots) Snapshots.Add(name); return Task.FromResult(Snapshot()); }, () => Now, beat: false);
            t.Noted += (_, a, text) => { lock (Notes) Notes.Add(a + ": " + text); };
            return t;
        }
        public ProgramSlot Slot => P.Slot(1);
        public void Set(string signal, object value) { Slot.Runtime!.TrySetSignal(signal, value); SlotStateStore.Settle(Slot, 20); }
        public string Script(string json) => Scripts.Save(1, null, OpenVP.Core.Scripting.Script.Parse(json), "tester")!.Id;
        public TriggerView Save(string json, string? id = null, Func<Perm, bool>? allows = null, bool person = true) => T.Save(1, id, Input(json), allows ?? (_ => true), "tester", person)!;
        public TriggerFiring Last => T.History(1)[0];
        public int Runs => T.History(1).Count(h => h.Outcome != TriggerOutcome.Skipped);
        public void Ran(int times, string why) { Assert.Eventually(() => Runs == times && T.List(1).All(v => v.State != "running"), why + ": " + All, 15_000); }
        public string All => string.Join("\n", T.History(1));
        public void Dispose() { T.Dispose(); Runner.Dispose(); Flight.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static TriggerInput Input(string json) => TriggerInput.Read(JsonDocument.Parse(json).RootElement);
    private static string Trig(string when, string then = """{"type":"note","text":"seen"}""", string more = "", string name = "T") => $$"""{"name":"{{name}}","enabled":true,"when":{{when}},"then":[{{then}}]{{more}}}""";
    private static string Expr(string e) => $$"""{"type":"expression","expression":"{{e}}"}""";
    private const string Vol = """{"type":"expression","expression":"volume_level > 100"}""";
    private static string Refused(Action a) => Assert.Throws<ArgumentException>(a).Message;

    [Test]
    public static void An_expression_that_becomes_true_fires_once_and_is_off_by_default()
    {
        using var rig = new Rig();
        Assert.True(!rig.Slot.TraceWanted, "nothing listens without a trigger");
        var v = rig.Save($$"""{"name":"Loud","when":{{Vol}},"then":[{"type":"note","text":"too loud"}]}""");
        Assert.True(v.State == "off" && !rig.Slot.TraceWanted, "a new one is off and costs nothing");
        rig.Set("volume_level", (ushort)200);
        rig.Save("""{"enabled":true}""", v.Trigger.Id);
        rig.Set("volume_level", (ushort)300);
        Assert.Equal(0, rig.T.History(1).Count, "it was true already");
        rig.Set("volume_level", (ushort)0); rig.Set("volume_level", (ushort)400); rig.Set("volume_level", (ushort)500);
        rig.Ran(1, "once");
        lock (rig.Log) Assert.True(rig.Log.Any(l => l.Contains("Trigger “Loud”: too loud (volume_level > 100 became true)")), "the note");
        Assert.True(rig.Last.Outcome == "done" && rig.Notes.Any(n => n.StartsWith("trigger.run")), "and the feed: " + rig.All);
        rig.Save("""{"enabled":false}""", v.Trigger.Id);
        Assert.True(!rig.Slot.TraceWanted, "off again");
    }

    [Test]
    public static void Exceptions_crashes_and_alerts_fire_what_asks_for_them()
    {
        using var rig = new Rig();
        rig.Flight.Enable(1);
        rig.Save(Trig("""{"type":"exception","contains":"lamp"}""", """{"type":"flight"},{"type":"snapshot"}""", name: "Exc"));
        rig.Save(Trig("""{"type":"deviceSilent","device":"Display 1"}""", name: "Silent"));
        rig.Save(Trig("""{"type":"deviceFault","device":"Projector","code":"E1"}""", name: "Fault"));
        rig.Save(Trig("""{"type":"alert","kinds":["slot.stuck"]}""", name: "Stuck"));
        rig.Save(Trig("""{"type":"crash"}""", name: "Crash"));
        rig.Slot.ReportException("a handler", new InvalidOperationException("something else"));
        rig.Slot.ReportException("a handler", new InvalidOperationException("the LAMP\r\nis gone"));
        rig.Ran(1, "the one with the text");
        Assert.True(rig.Last.Name == "Exc" && rig.Last.Outcome == "done" && rig.Last.Results.Count == 2 && !rig.Last.Event.Contains('\n') && rig.Snapshots.SequenceEqual(["Exc"]), rig.All);
        void Raise(string kind, string key, string device, string code = "", int slot = 1) => rig.Alerts.Raise(new AlertCandidate(kind, key, AlertSeverity.Warning, "Title " + device, "Text", slot, Facts: [new("Device", device), new("Code", code)]));
        Raise(AlertKinds.DeviceSilent, "a", "Display 10"); Raise(AlertKinds.DeviceSilent, "b", "Display 1", slot: 2); Raise(AlertKinds.DeviceFault, "c", "Projector", "E2");
        Raise(AlertKinds.DeviceSilent, "d", "display 1"); Raise(AlertKinds.DeviceFault, "e", "Projector", "E1"); Raise(AlertKinds.SlotStuck, "f", "");
        Raise(AlertKinds.SlotStuck, "f", "");
        rig.Ran(4, "only what they ask for");
        Assert.True(rig.T.History(1).All(h => h.Count == 1 && h.Outcome == "done"), "an alert that goes on is no new one: " + rig.All);
        rig.Slot.Fault("boom");
        Assert.Eventually(() => rig.T.History(1).Any(h => h.Name == "Crash" && h.Event.Contains("boom")), "the crash");
    }

    [Test]
    public static void Pause_hourly_limit_and_the_wait_hold_it_back()
    {
        using var rig = new Rig();
        void Boom() => rig.Slot.ReportException("x", new Exception("e"));
        var v = rig.Save(Trig("""{"type":"exception"}""", more: ""","cooldownSeconds":60,"maxPerHour":2"""));
        Boom(); rig.Ran(1, "first");
        Boom(); Boom();
        Assert.True(rig.Last is { Outcome: "skipped", Count: 2 } && rig.Last.Results[0].Contains("60 seconds"), "the pause, as one entry: " + rig.All);
        rig.Now += TimeSpan.FromSeconds(61); Boom(); rig.Ran(2, "second");
        rig.Now += TimeSpan.FromSeconds(61); Boom();
        Assert.True(rig.Last.Results[0].Contains("limit"), "the hour: " + rig.All);
        rig.T.Dispose(); rig.T = rig.Make(); // the limit outlives a restart
        Boom();
        Assert.True(rig.Runs == 2 && rig.T.List(1)[0].RunsThisHour == 2, "still held: " + rig.All);
        rig.Now += TimeSpan.FromHours(1); Boom(); rig.Ran(3, "the next hour");

        rig.Save("""{"debounceSeconds":10,"cooldownSeconds":5}""", v.Trigger.Id);
        rig.Now += TimeSpan.FromMinutes(5); Boom(); Boom();
        Assert.Equal("waiting", rig.T.List(1)[0].State, "waiting");
        rig.Now += TimeSpan.FromSeconds(9); rig.T.Tick(); Assert.Equal(3, rig.Runs, "not yet");
        rig.Now += TimeSpan.FromSeconds(2); rig.T.Tick(); rig.Ran(4, "both as one");
        Assert.True(rig.Last.Event.Contains("2 times"), rig.All);

        rig.T.Delete(1, v.Trigger.Id);
        rig.Save(Trig(Vol, more: ""","debounceSeconds":10""", name: "V"));
        rig.Set("volume_level", (ushort)200); rig.Set("volume_level", (ushort)0);
        rig.Now += TimeSpan.FromSeconds(11); rig.T.Tick();
        Assert.True(rig.Last is { Name: "V", Outcome: "skipped" } && rig.Last.Results[0].Contains("over within"), "it has to last: " + rig.All);
        rig.Set("volume_level", (ushort)200); rig.Now += TimeSpan.FromSeconds(11); rig.T.Tick();
        rig.Ran(5, "it lasted");
    }

    [Test]
    public static void A_script_runs_with_the_event_and_what_it_causes_does_not_fire_it_again()
    {
        using var rig = new Rig();
        var up = rig.Script("""{"name":"Up","live":{},"vars":{"event":""},"steps":[{"log":"${event}"},{"set":"volume_level","value":0},{"set":"volume_level","value":300}]}""");
        rig.Save(Trig(Vol, $$"""{"type":"script","scriptId":"{{up}}"}""", ""","cooldownSeconds":5""", "A"));
        rig.Save(Trig(Expr("volume_level = 300"), $$"""{"type":"script","scriptId":"{{up}}"}""", ""","cooldownSeconds":5,"debounceSeconds":6""", "B"));
        rig.Set("volume_level", (ushort)200);
        rig.Ran(1, "A ran");
        Assert.True(rig.Runner.Recent(1)[0].Lines().Any(l => l.Kind == "log" && l.Text.Contains("became true")) && rig.Runner.Recent(1)[0].Trigger == "trigger", "it knows what happened");
        Assert.True(rig.T.History(1).Any(h => h.Name == "A" && h.Outcome == "skipped" && h.Results[0].Contains("own script")), "its own doing: " + rig.All);
        rig.Now += TimeSpan.FromSeconds(7); rig.T.Tick();
        rig.Ran(2, "B, which A set off, ran");
        rig.Now += TimeSpan.FromSeconds(7); rig.T.Tick();
        Assert.True(rig.Runs == 2 && rig.T.History(1).Where(h => h.Outcome == "skipped").All(h => h.Results[0].Contains("own script")), "and A isn't set off by B: the circle ends: " + rig.All);
    }

    [Test]
    public static void Saving_needs_the_permissions_a_live_block_and_a_person()
    {
        using var rig = new Rig();
        var bare = rig.Script("""{"name":"Bare","steps":[{"press":"toggle_press"}]}""");
        var live = rig.Script("""{"name":"Live","live":{},"steps":[{"press":"toggle_press"}]}""");
        string With(string id) => Trig("""{"type":"crash"}""", $$"""{"type":"script","scriptId":"{{id}}"}""");
        Assert.True(Refused(() => rig.Save(With(bare))).Contains("live"), "no limits, no trigger");
        Perm Needs(string json, params Perm[] has) => Assert.Throws<TriggerNotAllowedException>(() => rig.Save(json, null, has.Contains)).Perm;
        Assert.Equal(Perm.Schedule, Needs(With(live), Perm.Signal), "schedule");
        Assert.Equal(Perm.Signal, Needs(With(live), Perm.Schedule), "what the script needs");
        Assert.Equal(Perm.Debug, Needs(Trig("""{"type":"crash"}""", """{"type":"flight"}"""), Perm.Schedule), "flight");
        Assert.Equal(Perm.Snapshot, Needs(Trig("""{"type":"crash"}""", """{"type":"snapshot"}"""), Perm.Schedule), "snapshot");
        Assert.True(Refused(() => rig.Save(With(live), person: false)).Contains("only a person"), "an assistant can't switch it on");
        var v = rig.Save(With(live).Replace("true", "false"), person: false);
        Assert.True(v.Acts && Refused(() => rig.Save("""{"enabled":true}""", v.Trigger.Id, person: false)).Contains("only a person"), "nor afterwards");
        Assert.True(rig.Save(Trig("""{"type":"crash"}"""), person: false).State == "on", "a note is harmless");
        foreach (var bad in new[] { """{"name":"x"}""", Trig(Expr("a = ")), Trig("""{"type":"crash","device":"x"}"""), Trig("""{"type":"nope"}"""), Trig("""{"type":"alert","kinds":["nope"]}"""), Trig("""{"type":"crash"}""", ""),
                     Trig("""{"type":"crash"}""", """{"type":"note"}"""), Trig("""{"type":"crash"}""", """{"type":"script","scriptId":"../../etc"}"""), Trig("""{"type":"crash"}""", """{"type":"flight"},{"type":"flight"}"""),
                     Trig("""{"type":"crash"}""", more: ""","maxPerHour":61"""), Trig("""{"type":"crash"}""", more: ""","cooldown":9"""), Trig("""{"type":"crash"}""", more: ""","expires":"2001-01-01" """), "[]" })
            Refused(() => rig.Save(bad));
    }

    [Test]
    public static void A_changed_script_a_lock_and_failures_stop_it()
    {
        using var rig = new Rig();
        const string wait = """{"name":"Wait","live":{},"steps":[{"wait":60000}]}""";
        var id = rig.Script(wait);
        var v = rig.Save(Trig("""{"type":"exception"}""", $$"""{"type":"script","scriptId":"{{id}}"}""", ""","cooldownSeconds":5"""));
        void Boom() { rig.Now += TimeSpan.FromMinutes(1); rig.Slot.ReportException("x", new Exception("e")); }
        var admin = Principal.AccessKey("x");
        rig.Locks.Lock(1, admin, "live event", null);
        Boom();
        Assert.Eventually(() => rig.T.History(1).Count == 1, "tried");
        Assert.True(rig.Last.Outcome == "skipped" && rig.Last.Results[0].Contains("locked") && rig.T.List(1)[0].FailuresInARow == 0, "a lock is no failure: " + rig.All);
        rig.Locks.Unlock(1, admin);
        Boom();
        Assert.Eventually(() => rig.Runner.Running(1) != null, "running");
        rig.Save("""{"enabled":false}""", v.Trigger.Id);
        Assert.Eventually(() => rig.Runner.Running(1) == null, "switching it off stops its script");
        Assert.Eventually(() => rig.T.List(1)[0].State == "off", "and it is over");
        rig.Save("""{"enabled":true}""", v.Trigger.Id);

        rig.Scripts.Save(1, id, Script.Parse(wait.Replace("60000", "1")), "someone else");
        Assert.True(rig.T.List(1)[0].Problem!.Contains("was changed"), "it says so");
        for (var i = 1; i <= 3; i++) { Boom(); rig.Ran(i, "failure " + i); }
        Assert.Eventually(() => !rig.T.List(1)[0].Trigger.Enabled, "off after three");
        Assert.True(rig.T.List(1)[0].Trigger.OffReason!.Contains("3 times") && rig.Runner.Recent(1).Count == 1, "and the changed script never ran");
        Assert.Eventually(() => { lock (rig.Notes) return rig.Notes.Any(n => n.StartsWith("trigger.off")); }, "in the feed");
        rig.Save("""{"enabled":true}""", v.Trigger.Id);
        Boom(); rig.Ran(4, "saved again, it runs");
        Assert.Equal("done", rig.Last.Outcome, rig.All);
    }

    [Test]
    public static void End_dates_restarts_damaged_files_and_imports()
    {
        using var rig = new Rig();
        var id = rig.Script("""{"name":"S","live":{},"steps":[{"wait":1}]}""");
        rig.Save(Trig(Vol, more: $$""","expires":"{{rig.Now.AddHours(1):O}}" """, name: "Ends"));
        rig.Save(Trig("""{"type":"crash"}""", $$"""{"type":"script","scriptId":"{{id}}"}""", name: "Runs"));
        rig.Now += TimeSpan.FromHours(2); rig.T.Tick();
        Assert.True(rig.T.List(1)[0].State == "expired" && !rig.Slot.TraceWanted, "over, and nothing listens for it");
        rig.T.Dispose(); rig.T = rig.Make();
        Assert.True(rig.T.List(1).Count == 2 && rig.T.List(1)[1].State == "on", "kept");
        rig.T.Imported(1);
        var runs = rig.T.List(1)[1];
        Assert.True(runs.State == "off" && runs.Trigger.OffReason!.Contains("imported") && rig.T.List(1)[0].Trigger.Enabled, "a script from elsewhere waits for a person");
        rig.T.Dispose();
        var file = Path.Combine(rig.Slot.Directory, "triggers", "triggers.json");
        File.WriteAllText(file, "{ nope");
        rig.T = rig.Make();
        Assert.True(rig.T.List(1).Count == 0 && rig.T.LoadProblem(1) != null && File.ReadAllText(file + ".bad") == "{ nope", "put aside");
        rig.T.Dispose();
        File.WriteAllText(file, """{"triggers":[null,{"id":"../x","name":"bad"},{"id":"0123456789","name":"ok","when":{"type":"crash"},"then":[{"type":"note","text":"x"}]}]}""");
        rig.T = rig.Make();
        Assert.True(rig.T.List(1).Single().Trigger.Name == "ok", "one bad entry costs one trigger");
    }
}
