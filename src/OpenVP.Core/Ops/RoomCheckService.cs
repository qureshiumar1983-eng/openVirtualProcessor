using OpenVP.Core.Alerts;
using OpenVP.Core.Reports;
using OpenVP.Core.Repro;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>What to run: a saved room check or a recording, in which slot, and for whom.</summary>
/// <param name="By">Who asks, to see whether a slot lock stops them. Null for a schedule: any lock does.</param>
/// <param name="OnlyTests">Only these tests of the check, by the names its results have. Such a part says nothing about the whole room, so it isn't kept as a result: see <see cref="RoomCheckService.PartFinished"/>.</param>
public sealed record RoomCheckRequest(int Slot, string? CheckId = null, string? RecordingId = null, string Trigger = RoomCheckRequest.Manual, string Who = Actors.Unknown, Principal? By = null, IReadOnlyList<string>? OnlyTests = null)
{
    public const string Schedule = "schedule", Manual = "manual", Mcp = "mcp";
    /// <summary>Set for a scheduled run that does something in the room: how it stays out of people's way.</summary>
    internal RoomCare? Care { get; init; }
    /// <summary>Stop the run at this time: its quiet window is over.</summary>
    internal DateTimeOffset? Until { get; init; }
}

/// <summary>A check or replay that is going on.</summary>
public sealed record RoomCheckProgress(string Kind, string CheckId, string Name, DateTimeOffset Started, string Trigger, string Who);

/// <summary>One check in a slot's health: its last result as it counts now.</summary>
/// <param name="Status">Amber when the check never ran, couldn't be done, is out of date or changed since; otherwise the last result.</param>
/// <param name="Latest">The latest run or try.</param>
/// <param name="LastTested">The latest run that got a result (green or red), which may be older.</param>
public sealed record RoomCheckHealth(string Kind, string CheckId, string Name, string? Depth, bool Enabled, string Status, string Reason, RoomCheckRun? Latest, RoomCheckRun? LastTested);

/// <summary>A slot's health: as bad as its worst check that is switched on. Green only when every one of them passed recently.</summary>
public sealed record SlotHealth(int Slot, string Status, string Reason, DateTimeOffset? LastTested, RoomCheckProgress? Running, IReadOnlyList<RoomCheckHealth> Checks)
{
    /// <summary>The same for the quiet checks alone, and for the full ones. Null when none is switched on.</summary>
    public DepthHealth? Quiet { get; init; }
    public DepthHealth? Full { get; init; }
    /// <summary>Scheduled checks that wait for the room to be free.</summary>
    public IReadOnlyList<RoomCheckWait> Waiting { get; init; } = [];
}

/// <summary>How the slot's checks of one depth are.</summary>
public sealed record DepthHealth(string Status, string Reason, DateTimeOffset? LastTested, int Checks);

/// <summary>Thrown to the scheduler when a check found something wrong, so the schedule's history says failed.</summary>
public sealed class RoomCheckFailedException(string message) : Exception(message);

/// <summary>
/// Runs room checks (saved suites, see <see cref="RoomCheckStore"/>) and replays for a slot, one at a time per slot, and keeps each result as green, red or
/// amber (couldn't test) in a <see cref="RoomCheckHistory"/>. A red result raises a <see cref="AlertKinds.CheckFailed"/> alert; the check's next green clears it.
/// A locked slot isn't tested, and locking a slot stops the check going on in it. Create it once and dispose it before the recordings and the processor.
/// </summary>
public sealed partial class RoomCheckService : IDisposable
{
    private const int MaxMessage = 400;
    /// <summary>How the reason begins of a check that passed while something else stood in for a device.</summary>
    internal const string WithWorkaround = "The room is running with a workaround";
    internal const string AfterWorkaround = "It passed while a workaround was on, which says nothing about the device itself. Run it again.";
    /// <summary>How the reason of a run begins whose clean-up failed.</summary>
    internal const string NotBackToNormal = "The room may not be back to normal";

    private sealed class Active(RoomCheckProgress info)
    {
        public readonly RoomCheckProgress Info = info;
        public readonly CancellationTokenSource Cts = new();
        public volatile string? CancelReason;
        /// <summary>A person touched a panel during a run that stops for that: what the result says.</summary>
        public volatile string? Touched;
        /// <summary>What a replay sends goes through this, so a touch can cut it off at once.</summary>
        public volatile SuiteInput? Replay;
        public Task Task = Task.CompletedTask;
    }

    /// <summary>What a run found, before it is dressed up as a <see cref="RoomCheckRun"/>.</summary>
    private sealed record Outcome(string Status, string Reason, IReadOnlyList<RoomCheckTest> Tests)
    {
        /// <summary>What the runner saw, for the report. Null for a replay and for a check that didn't run.</summary>
        public SuiteResult? Seen { get; init; }
        /// <summary>The room was in use, or something else was in the way that passes: worth another try.</summary>
        public bool Blocked { get; init; }
        /// <summary>Who looked on, to play a failure again.</summary>
        public RunWitness? Witness { get; init; }
        public static Outcome CouldNot(string reason, IReadOnlyList<RoomCheckTest>? tests = null) => new(RoomHealth.Amber, reason, tests ?? []);
    }

    private readonly Processor _processor;
    private readonly SlotLocks? _locks;
    private readonly SlotRecordings? _recordings;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, Task>? _restart;
    private readonly Func<int, string?>? _inUse;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<int, Active> _active = new();
    private readonly Dictionary<(int, string), (string Key, IReadOnlyList<FlakyTest> Tests)> _flaky = new();
    private bool _disposed;

    public RoomCheckStore Store { get; }
    public RoomCheckHistory History { get; }
    /// <summary>The evidence of the last runs (docs/evidence-reports.md). Suites run by hand are kept here too.</summary>
    public ReportStore Reports { get; }
    /// <summary>The last failed checks with what is needed to play them again (docs/reproduce.md).</summary>
    public ReproStore Repros { get; }
    /// <summary>Takes the pictures of a check's screenshot steps. Null: they only leave a note.</summary>
    public Func<PictureRequest, CancellationToken, Task<PictureResult>>? TakePicture { get; set; }

    /// <summary>The faults a slot's devices report, for quiet checks. See <see cref="TestRunOptions.DeviceFaults"/>.</summary>
    public Func<int, IReadOnlyList<string>?>? DeviceFaults { get; set; }

    /// <summary>The temporary workaround a slot is running with ("Running without the projector until 17:00"), or null. A check that passes meanwhile is amber, not green: it may hide a real fault.</summary>
    public Func<int, string?>? WorkingAround { get; set; }

    /// <summary>Raised after a run is recorded, also one that couldn't be done.</summary>
    public event Action<RoomCheckRun>? Finished;
    /// <summary>Raised after a run of only some of a check's tests. It isn't in the history, and neither raises nor clears an alert.</summary>
    public event Action<RoomCheckRun>? PartFinished;

    /// <param name="restart">Restarts a slot for restart steps; null uses <see cref="Processor.Restart"/>. It may take the server's own slot lock, so don't hold that while a check runs.</param>
    /// <param name="inUse">Says in a sentence why a slot shouldn't be tested now (people are in the room), or null when it may be.</param>
    public RoomCheckService(Processor processor, SlotLocks? locks = null, SlotRecordings? recordings = null, AlertEngine? alerts = null, Func<int, Task>? restart = null,
        Func<int, string?>? inUse = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _locks = locks; _recordings = recordings; _alerts = alerts; _restart = restart; _inUse = inUse;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Store = new RoomCheckStore(processor.DataDirectory, _clock);
        History = new RoomCheckHistory(processor.DataDirectory, () => Store.Settings.KeepDays, _clock);
        Reports = new ReportStore(processor.DataDirectory);
        Repros = new ReproStore(processor.DataDirectory);
        Store.Changed += CheckChanged;
        if (_locks != null) _locks.Changed += LockChanged;
        RaiseCurrent();
    }

    /// <summary>Reads settings and results from disk again (after an import).</summary>
    public void Reload() { Store.Reload(); History.Reload(); lock (_flaky) _flaky.Clear(); RaiseCurrent(); }

    // ------------------------------------------------------------------ running

    /// <summary>
    /// Runs a check or a replay and records the result. Always returns a run; amber says why the room couldn't be tested. Throws <see cref="KeyNotFoundException"/>
    /// for an unknown slot, or, unless a schedule asked, an unknown check or recording.
    /// </summary>
    /// <param name="cancel">Stops the run, which is then amber.</param>
    public async Task<RoomCheckRun> RunAsync(RoomCheckRequest req, CancellationToken cancel = default)
    {
        if (!_processor.IsValidSlot(req.Slot)) throw new KeyNotFoundException($"Slot {req.Slot} doesn't exist.");
        if ((req.CheckId == null) == (req.RecordingId == null)) throw new ArgumentException("Choose a room check or a recording.");
        var slot = _processor.Slot(req.Slot);
        var check = req.CheckId == null ? null : Store.Get(req.Slot, req.CheckId);
        var recording = req.RecordingId == null ? null : _recordings?.Store.Get(req.Slot, req.RecordingId);
        string? gone = check != null || recording != null ? null
            : req.CheckId != null ? $"Slot {req.Slot} has no such room check any more." : $"Slot {req.Slot} has no such recording any more.";
        if (gone != null && req.Trigger != RoomCheckRequest.Schedule) throw new KeyNotFoundException(req.CheckId != null ? "There's no such room check." : "There's no such recording.");
        var kind = req.CheckId != null ? RoomCheckRun.Suite : RoomCheckRun.Replay;
        var id = req.CheckId ?? req.RecordingId!;
        var started = _clock();
        var run = NewRun(req, check, started);
        if (gone != null) return Record(run, Outcome.CouldNot(gone));

        var active = new Active(new RoomCheckProgress(kind, id, run.Name, started, run.Trigger, run.Who));
        Active? other;
        Task<RoomCheckRun>? task = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_active.TryGetValue(req.Slot, out other))
            {
                _active[req.Slot] = active;
                active.Task = task = Task.Run(() => RunActiveAsync(req, slot, check, run, active));
            }
        }
        if (task == null) return Record(run, Outcome.CouldNot($"“{other!.Info.Name}” is already running in slot {req.Slot}.") with { Blocked = true }, req.OnlyTests != null);
        using var _ = cancel.Register(() => Stop(active, null));
        return await task;
    }

    private RoomCheckRun NewRun(RoomCheckRequest req, RoomCheck? check, DateTimeOffset started)
    {
        var slot = _processor.Slot(req.Slot);
        var id = Cut(req.CheckId ?? req.RecordingId!, 40);
        return new RoomCheckRun
        {
            Id = Guid.NewGuid().ToString("N")[..12], Slot = req.Slot, Kind = req.CheckId != null ? RoomCheckRun.Suite : RoomCheckRun.Replay, CheckId = id, Depth = check?.Depth, Started = started,
            Name = check?.Name ?? (req.RecordingId == null ? null : _recordings?.Store.Get(req.Slot, req.RecordingId)?.Name) ?? id,
            Program = slot.Runtime?.ProgramName, ProgramFile = slot.ProgramPath is { } p ? Path.GetFileName(p) : null, Trigger = req.Trigger, Who = Cut(req.Who, 120)
        };
    }

    private async Task<RoomCheckRun> RunActiveAsync(RoomCheckRequest req, ProgramSlot slot, RoomCheck? check, RoomCheckRun run, Active active)
    {
        // On the panel's own thread. The beginning of the sentence is known to RoomStatusWords.
        void OnTouch(PanelTouch t)
        {
            active.Touched ??= $"A panel was touched during the run ({t}, at {t.Time:HH:mm:ss}).";
            active.Replay?.Cut();
            Stop(active, null);
        }
        var listen = req.Care is { StopOnTouch: true };
        if (listen) slot.Touches.Touched += OnTouch; // before looking whether the room is idle, so no touch falls in between
        using var closing = req.Until is { } end ? new Timer(_ => { if (_clock() >= end) Stop(active, "its quiet window ended."); }, null, 500, 500) : null;
        try
        {
            Outcome o;
            run = run with { ProgramSha256 = ProgramHash.Of(slot.ProgramPath) };
            var around = WorkingAround?.Invoke(req.Slot);
            try
            {
                o = check != null && ProgramDown(req, slot, check) is { } down ? down : WhyNot(req, slot, check) is { } why ? Outcome.CouldNot(why.Why) with { Blocked = why.Passing }
                    : check != null ? await RunCheckAsync(check, slot, active, req.OnlyTests, listen) : await RunReplayAsync(slot, req.RecordingId!, run.Name, active);
            }
            catch (Exception e) { o = Outcome.CouldNot($"The check couldn't be done: {e.Message}"); }
            if (o.Status == RoomHealth.Green && (around ?? WorkingAround?.Invoke(req.Slot)) is { } w) o = o with { Status = RoomHealth.Amber, Reason = $"{WithWorkaround}: {w}. {o.Reason} That says nothing about what the workaround replaces." };
            run = Record(run, o, req.OnlyTests != null);
            using (o.Witness) if (o.Witness != null && run.Status == RoomHealth.Red) KeepFailure(run, check!, o.Seen!, o.Witness, slot);
            return run;
        }
        finally
        {
            if (listen) slot.Touches.Touched -= OnTouch;
            lock (_gate) _active.Remove(req.Slot);
        }
    }

    /// <summary>A program that has stopped or faulted is what a check that looks at the program is there to find: that is red, not "couldn't be tested". Else null.</summary>
    private Outcome? ProgramDown(RoomCheckRequest req, ProgramSlot slot, RoomCheck check)
    {
        if (slot.State is not (SlotState.Stopped or SlotState.Error) || _locks?.Blocking(slot.Number, req.By) != null || (!check.Enabled && req.Trigger == RoomCheckRequest.Schedule)) return null;
        if (_inUse?.Invoke(slot.Number) != null) return null; // it is being restarted on purpose
        TestSuite suite;
        try { suite = RoomCheckStore.SuiteOf(check); } catch (ArgumentException) { return null; }
        var i = suite.Tests.ToList().FindIndex(t => !t.Skip && t.Steps.Any(HealthStep.LooksAtProgram));
        if (i < 0) return null;
        var what = slot.State == SlotState.Error ? "The program has faulted and isn't running." : "The program isn't running.";
        return new Outcome(RoomHealth.Red, what, suite.Tests.Select((t, n) => n == i ? new RoomCheckTest(Cut(t.Name, 120), TestStatus.Fail, 0, what)
            : new RoomCheckTest(Cut(t.Name, 120), TestStatus.Skipped, 0, "Not looked at: the program isn't running.")).ToList());
    }

    /// <summary>Why the slot can't be tested now, or null. <c>Passing</c>: it may be possible in a few minutes.</summary>
    private (string Why, bool Passing)? WhyNot(RoomCheckRequest req, ProgramSlot slot, RoomCheck? check)
    {
        var n = slot.Number;
        if (_locks?.Blocking(n, req.By) is { } held) return ($"Slot {n} is locked by {held.By}{(string.IsNullOrEmpty(held.Reason) ? "" : $" ({held.Reason})")}.", true);
        if (check is { Enabled: false } && req.Trigger == RoomCheckRequest.Schedule) return ("The room check is switched off.", false);
        if (slot.Runtime == null) return ($"Slot {n} has no program.", false);
        if (slot.State == SlotState.Error) return ($"The program in slot {n} has faulted and isn't running.", false);
        if (slot.State != SlotState.Running) return ($"The program in slot {n} isn't running.", false);
        if (slot.Stepper.IsPaused) return ($"Slot {n} is paused in the debugger.", true);
        if (slot.Stepper.Hold is { } hold) return ($"{hold.By} is debugging slot {n}.", true);
        if (_recordings?.Busy(n) is { } busy) return ($"Slot {n} is {busy}.", true);
        return (_inUse?.Invoke(n) ?? (req.Care is { } care ? InTheWay(care, slot) : null)) is { } used ? (used, true) : null;
    }

    /// <summary>
    /// The one place a room check meets the suite runner. Anything the runner learns to do for a live room (options by <see cref="RoomCheck.Depth"/>, teardown, stopping
    /// when someone touches a panel) is passed in here and read back in <see cref="Judge"/>.
    /// </summary>
    private static Task<SuiteResult> RunSuiteAsync(TestSuite suite, RoomCheck check, ProgramSlot slot, TestRunOptions options, CancellationToken cancel) =>
        TestSuiteRunner.RunAsync(suite, slot, options, cancel);

    private async Task<Outcome> RunCheckAsync(RoomCheck check, ProgramSlot slot, Active active, IReadOnlyList<string>? only, bool abortOnTouch)
    {
        TestSuite suite;
        try { suite = RoomCheckStore.SuiteOf(check); }
        catch (ArgumentException e) { return Outcome.CouldNot(e.Message); }
        if (check.Depth == RoomCheck.Quiet && QuietCheck.WhyNotQuiet(suite) is { } acts) return Outcome.CouldNot(acts);
        if (only != null)
        {
            suite = suite.Only(new TestSelection { Names = suite.Tests.Select(t => t.Name).Where(n => only.Contains(Cut(n, 120))).ToList() });
            if (suite.Tests.Count == 0) return Outcome.CouldNot("The tests aren't in the check any more.");
        }

        // Loads and restarts the suite does itself are expected; any other means someone changed the program under the test.
        var reloads = suite.StepsToRun(null).Any(s => s.Json.TryGetProperty("restoreState", out _));
        var generation = slot.Generation;
        var faulted = false;
        void Watch(ProgramSlot s) { if (s.State == SlotState.Error) Volatile.Write(ref faulted, true); }
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var witness = only == null && Store.Settings.KeepFailures > 0 ? LookOn(slot) : null;
        slot.StateChanged += Watch;
        SuiteResult r;
        string? changed = null;
        try
        {
            r = await RunSuiteAsync(suite, check, slot, new TestRunOptions
            {
                CollectEvidence = true, TakePicture = TakePicture, DeviceFaults = DeviceFaults, AbortOnTouch = abortOnTouch,
                Recordings = _recordings, AllowFiles = false, TeardownPermissionsChecked = true, // the host checks RoomCheckStore.RequiredPermissions, teardowns included
                Timeout = TimeSpan.FromSeconds(check.TimeoutSeconds),
                Restart = async n =>
                {
                    if (_restart != null) await _restart(n); else _processor.Restart(n);
                    generation = slot.Generation;
                },
                TestFinished = t => { if (!active.Cts.IsCancellationRequested) finished.Add(t.Name); }
            }, active.Cts.Token);
            if (!Volatile.Read(ref faulted))
                changed = slot.Runtime == null || (!reloads && slot.Generation != generation) ? $"The program in slot {slot.Number} was replaced or unloaded during the check."
                    : slot.State == SlotState.Stopped ? $"The program in slot {slot.Number} was stopped during the check." : null;
        }
        catch { witness?.Dispose(); throw; }
        finally { slot.StateChanged -= Watch; }
        if (changed == null) ReleaseHeldButton(suite, slot, r);
        return Judge(r, finished, active, changed, slot) with { Seen = r, Witness = witness };
    }

    /// <summary>Turns the runner's result into green, red or amber.</summary>
    private static Outcome Judge(SuiteResult r, HashSet<string> finished, Active active, string? changed, ProgramSlot slot)
    {
        if (r.Error != null) return Outcome.CouldNot(r.Error);
        var cancelled = active.Cts.IsCancellationRequested;
        // A test the cancellation cut short says nothing about the room, nor does one that never started (the runner calls that step 0).
        var tests = r.Tests.Select(t => cancelled && !finished.Contains(t.Name) ? new RoomCheckTest(Cut(t.Name, 120), TestStatus.Skipped, t.DurationMs, "Not finished: the check was stopped.")
            : t.Failure is { Index: 0 } ? new RoomCheckTest(Cut(t.Name, 120), TestStatus.Skipped, 0, "Not started: the check ran out of time.")
            : t.Status == TestStatus.Aborted ? new RoomCheckTest(Cut(t.Name, 120), TestStatus.Skipped, t.DurationMs, "Not finished: the room was in use.")
            : t.Flaky ? new RoomCheckTest(Cut(t.Name, 120), t.Status, t.DurationMs, "Passed only on a second try.") { Flaky = true }
            : LookedAt(slot, t) is var (what, expected) && t.Failure is { } f ? new RoomCheckTest(Cut(t.Name, 120), t.Status, t.DurationMs, Cut(Where(f) + f.Message + (f.Place != null ? $" (In the suite: {f.Place}.)" : ""), MaxMessage), what, expected)
            : new RoomCheckTest(Cut(t.Name, 120), t.Status, t.DurationMs)).ToList();
        var bad = tests.Where(t => t.Status is TestStatus.Fail or TestStatus.Error).ToList();
        if (changed != null) return Outcome.CouldNot(changed, tests);
        // Whatever else happened, a clean-up that failed matters most: someone may walk into a room that was left on.
        if (r.TeardownFailures is { Count: > 0 } left)
            return new Outcome(RoomHealth.Red, $"{NotBackToNormal}: the clean-up after the check failed ({Where(left[0].Failure)}{left[0].Failure.Message}).{(bad.Count > 0 ? $" {bad.Count} of {Tests(tests.Count)} failed too." : "")}", tests);
        if (bad.Count > 0) return new Outcome(RoomHealth.Red, $"{(tests.Count == 1 ? "The test" : $"{bad.Count} of {tests.Count} tests")} failed; {(bad.Count > 1 ? "the first, " : "")}“{bad[0].Name}”: {bad[0].Message}", tests);
        if (r.Aborted != null) return Outcome.CouldNot(r.Aborted, tests) with { Blocked = true };
        if (cancelled && finished.Count < r.Tests.Count) return Outcome.CouldNot(Stopped(active), tests) with { Blocked = active.Touched != null };
        if (!cancelled && r.Tests.Any(t => t.Failure is { Index: 0 })) return new Outcome(RoomHealth.Red, "The check ran out of time before every test had run.", tests);
        var passed = tests.Count(t => t.Status == TestStatus.Pass);
        if (passed == 0) return Outcome.CouldNot("Every test in the check is skipped.", tests);
        var flaky = r.FlakyCount > 0 ? $" {r.FlakyCount} needed a second try." : "";
        return new Outcome(RoomHealth.Green, (passed == tests.Count ? $"{(passed == 1 ? "The test" : $"All {passed} tests")} passed." : $"{Tests(passed)} passed; {tests.Count - passed} skipped.") + flaky, tests);
    }

    /// <summary>The signal and value, or the port, a failed test waited for.</summary>
    private static (string? What, string? Expected) LookedAt(ProgramSlot slot, TestResult t)
    {
        if (t.Status != TestStatus.Fail || t.Failure is not { Kind: "expect" or "expectPortRx" } f) return default;
        try
        {
            using var step = System.Text.Json.JsonDocument.Parse(f.Step);
            var name = new TestStepArgs(f.Kind, step.RootElement).MainText("a name");
            if (f.Kind == "expectPortRx") return (Cut(PortTraffic.Find(slot.Io, name) is { } port ? port.Socket?.Remote ?? port.Key : name, 300), null);
            return (Cut(PanelControls.Resolve(slot, name).Feedback, 300), f.Expected switch { null => null, bool b => b ? "true" : "false", var v => Cut(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "", 120) });
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or ControlNotFoundException or TestSuiteFormatException) { return default; } // a very long step is cut short
    }

    private static string Where(FailedStep f) => f.Kind == HealthStep.KindName ? "" : $"{(f.Phase == "setup" ? "setup step" : "step")} {f.Index}{(f.Kind.Length > 0 ? $" ({f.Kind})" : "")}: ";
    private static string Tests(int n) => n == 1 ? "1 test" : $"{n} tests";
    private static string Stopped(Active a) => a.Touched ?? (a.CancelReason is { } why ? $"The check was stopped: {why}" : "The check was cancelled.");

    /// <summary>A press step that was stopped half way (cancelled, or out of time) leaves its button down; let go of it.</summary>
    private static void ReleaseHeldButton(TestSuite suite, ProgramSlot slot, SuiteResult r)
    {
        foreach (var t in r.Tests)
        {
            if (t.Status != TestStatus.Error || t.Failure is not { Kind: "press", Index: > 0 } f) continue;
            var steps = f.Phase == "setup" ? suite.Setup : suite.Tests.FirstOrDefault(x => x.Name == t.Name)?.Steps;
            if (steps == null || f.Index > steps.Count) continue;
            try { slot.ForceSignal(PanelControls.Resolve(slot, new TestStepArgs("press", steps[f.Index - 1].Json).MainText("a control name")).Drive, SigValue.False); }
            catch (Exception e) { slot.Log("Warning", $"Couldn't release the button of a stopped room check: {e.Message}"); }
        }
    }

    private async Task<Outcome> RunReplayAsync(ProgramSlot slot, string recordingId, string name, Active active)
    {
        var n = slot.Number;
        var rec = _recordings!;
        // Its presses are OpenVP's own: they are no touches, and what a stopped replay holds down is let go.
        var input = new SuiteInput(slot, null) { Replaying = true };
        input.Enter();
        active.Replay = input;
        if (active.Touched != null) input.Cut();
        try { return await ReplayAsync(slot, rec, recordingId, name, active); }
        finally
        {
            if (active.Cts.IsCancellationRequested && rec.Status(n).Replay is not { State: "running" }) input.ReleaseHeld();
            input.End();
        }
    }

    private static async Task<Outcome> ReplayAsync(ProgramSlot slot, SlotRecordings rec, string recordingId, string name, Active active)
    {
        var n = slot.Number;
        try { rec.StartReplay(n, recordingId); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException) { return Outcome.CouldNot(e.Message); }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (rec.Status(n).Replay is not { } st || st.RecordingId != recordingId) return Outcome.CouldNot("Another recording or replay started before the result could be read.");
            if (st.State == "running")
            {
                if (active.Cts.IsCancellationRequested) rec.CancelReplay(n);
                try { await Task.Delay(50, active.Cts.Token); }
                catch (OperationCanceledException) { rec.CancelReplay(n); await Task.Delay(50); }
                continue;
            }
            if (active.Touched != null || st.Report is not { } report)
                return st.State == "cancelled" || active.Touched != null ? Outcome.CouldNot(active.Cts.IsCancellationRequested ? Stopped(active) : "The replay was cancelled.") with { Blocked = active.Touched != null }
                    : Outcome.CouldNot(st.Message ?? $"The replay ended early ({st.State}).");
            var fails = report.Differences.Where(d => d.Severity == "fail").ToList();
            var line = report.Passed ? $"The replay matched the recording ({report.Counts.Matched} of {report.Counts.FeedbackExpected} feedback changes)."
                : $"The replay differed from the recording {(fails.Count == 1 ? "once" : $"{fails.Count}{(report.Truncated ? " or more" : "")} times")}, first: {fails[0].Message}";
            return new Outcome(report.Passed ? RoomHealth.Green : RoomHealth.Red, line,
                [new RoomCheckTest(Cut(name, 120), report.Passed ? TestStatus.Pass : TestStatus.Fail, sw.ElapsedMilliseconds, report.Passed ? null : Cut(line, MaxMessage))]);
        }
    }

    private RoomCheckRun Record(RoomCheckRun run, Outcome o, bool part = false)
    {
        run = run with
        {
            Finished = _clock(), Status = o.Status, Reason = Cut(o.Reason, MaxMessage + 200), Tests = o.Tests,
            Passed = o.Tests.Count(t => t.Status == TestStatus.Pass), Failed = o.Tests.Count(t => t.Status is TestStatus.Fail or TestStatus.Error), Skipped = o.Tests.Count(t => t.Status == TestStatus.Skipped), Blocked = o.Blocked
        };
        var slot = _processor.Slot(run.Slot);
        if (part)
        {
            slot.Log("Notice", $"{Title(run)}, only what failed before: {run.Reason}");
            try { PartFinished?.Invoke(run); } catch { }
            return run;
        }
        if (o.Seen is { Tests.Count: > 0 } seen) SaveReport(run, seen, slot);
        if (History.Append(run) is { } error) slot.Log("Warning", $"Couldn't save the result of “{run.Name}”: {error}");
        slot.Log(run.Status == RoomHealth.Red ? "Warning" : "Notice", $"{Title(run)}{(run.Status switch { RoomHealth.Green => " passed", RoomHealth.Red => " failed", _ => " wasn't done" })}: {run.Reason}");
        // The check may have been deleted or switched off while it ran; then there is nothing left to clear its alert.
        if (run.Status == RoomHealth.Green) _alerts?.Resolve(AlertKey(run.Slot, run.Kind, run.CheckId), $"{Title(run)} passed again.");
        else if (run.Status == RoomHealth.Red && Counts(run)) RaiseAlert(run);
        try { Finished?.Invoke(run); } catch { }
        return run;
    }

    private static RunWitness? LookOn(ProgramSlot slot)
    {
        try { return new RunWitness(slot); }
        catch (Exception e) { slot.Log("Warning", $"If this check fails it can't be played again: {e.Message}"); return null; } // never at the cost of the check
    }

    private void KeepFailure(RoomCheckRun run, RoomCheck check, SuiteResult seen, RunWitness witness, ProgramSlot slot)
    {
        try { Repros.Save(witness.Finish(run, check, seen), Store.Settings.KeepFailures); }
        catch (Exception e) { slot.Log("Warning", $"Couldn't keep what is needed to play “{run.Name}” again: {e.Message}"); }
    }

    private void SaveReport(RoomCheckRun run, SuiteResult seen, ProgramSlot slot)
    {
        string? error;
        try { error = Reports.Save(EvidenceReport.Of(run, seen, slot)); }
        catch (Exception e) { error = e.Message; } // a report must never cost the result
        if (error != null) slot.Log("Warning", $"Couldn't keep the report of “{run.Name}”: {error}");
    }

    /// <summary>The report of a run: with its steps while they are kept, else what the results still say. Null when neither is there.</summary>
    public EvidenceReport? Report(int slot, string id) =>
        Reports.Get(slot, id) ?? (History.Get(slot, id) is { } run ? EvidenceReport.Of(run, null, _processor.Slot(slot)) : null);

    /// <summary>Stops the check or replay going on in a slot; its result is amber with this reason (a sentence). False if there is none.</summary>
    public bool Cancel(int slot, string? reason = null)
    {
        Active? a;
        lock (_gate) _active.TryGetValue(slot, out a);
        if (a == null) return false;
        Stop(a, reason);
        return true;
    }

    private static void Stop(Active a, string? reason)
    {
        if (a.Cts.IsCancellationRequested) return;
        a.CancelReason = reason;
        _ = a.Cts.CancelAsync(); // not Cancel: what waits on it would go on in this thread, which may be a request or a lock change
    }

    public RoomCheckProgress? Running(int slot) { lock (_gate) return _active.TryGetValue(slot, out var a) ? a.Info : null; }

    // ------------------------------------------------------------------ schedules

    /// <summary>
    /// Does a <see cref="ScheduleAction.RunSuite"/> or <see cref="ScheduleAction.Replay"/> action. Returns a short result when green, throws <see cref="RoomCheckFailedException"/>
    /// when red and <see cref="ScheduleSkippedException"/> when the room couldn't be tested.
    /// </summary>
    /// <param name="by">Who pressed "Run now", for the slot lock; null when the schedule's time came.</param>
    /// <param name="wanted">Asked after a wait for the room: false when the schedule was switched off, changed or deleted meanwhile.</param>
    public async Task<string> ExecuteScheduleAsync(ScheduleDef d, string trigger, Principal? by = null, Func<bool>? wanted = null)
    {
        var a = d.Action;
        if (!a.IsRoomCheck) throw new ArgumentException("That isn't a room check.");
        var manual = trigger == "manual";
        var req = new RoomCheckRequest(a.Slot ?? 0, a.Type == ScheduleAction.RunSuite ? a.CheckId : null, a.Type == ScheduleAction.Replay ? a.RecordingId : null,
            manual ? RoomCheckRequest.Manual : RoomCheckRequest.Schedule, manual && by != null ? by.Display : $"schedule “{d.Name}”", manual ? by : null);
        var run = manual ? await RunAsync(req) : await RunWhenFreeAsync(req, wanted);
        return run.Status switch
        {
            RoomHealth.Green => $"{Title(run)} passed in slot {run.Slot}: {run.Reason}",
            RoomHealth.Red => throw new RoomCheckFailedException($"{Title(run)} failed in slot {run.Slot}: {run.Reason}"),
            _ => throw new ScheduleSkippedException($"{Title(run)} wasn't done in slot {run.Slot}: {run.Reason}")
        };
    }

    /// <summary>The action in a few words, for the list of schedules: "Run the room check “Morning” in slot 1".</summary>
    public string DescribeAction(ScheduleAction a) => a.Type switch
    {
        ScheduleAction.RunSuite => $"Run {(Store.Get(a.Slot ?? 0, a.CheckId) is { } c ? $"the room check “{c.Name}”{(c.Enabled ? "" : " (switched off)")}" : "a room check that was deleted")} in slot {a.Slot}",
        ScheduleAction.Replay => $"Replay {(_recordings?.Store.Get(a.Slot ?? 0, a.RecordingId) is { } r ? $"“{r.Name}”" : "a recording that was deleted")} in slot {a.Slot}",
        _ => a.Type
    };

    private static string Title(RoomCheckRun r) => r.Kind == RoomCheckRun.Replay ? $"Replay of “{r.Name}”" : $"Room check “{r.Name}”";

    // ------------------------------------------------------------------ health

    /// <summary>
    /// How the slot is now. A result counts until it is older than the check's stale time or the check's suite changes; after that it is amber, "not checked since".
    /// A replayed recording counts as long as the recording is there.
    /// </summary>
    public SlotHealth Health(int slot)
    {
        var now = _clock();
        var settings = Store.Settings;
        var list = new List<RoomCheckHealth>();
        foreach (var c in Store.List(slot))
        {
            var last = History.Latest(slot, RoomCheckRun.Suite, c.Id);
            var (status, reason) = !c.Enabled ? (RoomHealth.Amber, "The room check is switched off.") : Now(last?.Latest, last?.Tested, now, c.StaleAfterHours ?? settings.StaleAfterHours, c.SuiteChanged);
            list.Add(new RoomCheckHealth(RoomCheckRun.Suite, c.Id, c.Name, c.Depth, c.Enabled, status, reason, last?.Latest, last?.Tested));
        }
        foreach (var (latest, tested) in History.Latest(slot).Where(l => l.Latest.Kind == RoomCheckRun.Replay).OrderBy(l => l.Latest.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (_recordings?.Store.Get(slot, latest.CheckId) == null) continue;
            var (status, reason) = Now(latest, tested, now, settings.StaleAfterHours, null);
            list.Add(new RoomCheckHealth(RoomCheckRun.Replay, latest.CheckId, latest.Name, null, true, status, reason, latest, tested));
        }
        if (WorkingAround?.Invoke(slot) is { } around)
            list = list.Select(c => c.Status == RoomHealth.Green ? c with { Status = RoomHealth.Amber, Reason = $"{WithWorkaround}: {around}. Before that it passed." } : c).ToList();
        else
            list = list.Select(c => c.Status == RoomHealth.Amber && c.Reason.StartsWith(WithWorkaround, StringComparison.Ordinal) ? c with { Reason = AfterWorkaround } : c).ToList();
        var all = Together(list);
        return new SlotHealth(slot, all?.Status ?? RoomHealth.Amber, all?.Reason ?? $"No room check is set up for slot {slot}.", all?.LastTested, Running(slot), list)
        {
            Waiting = WaitingIn(slot), Quiet = Together(list.Where(c => c.Depth == RoomCheck.Quiet)), Full = Together(list.Where(c => c.Depth == RoomCheck.Full))
        };
    }

    /// <summary>The names of the checks that would be green now if the slot weren't running with a workaround.</summary>
    public IReadOnlyList<string> HeldBack(int slot) => WorkingAround?.Invoke(slot) == null ? []
        : Health(slot).Checks.Where(c => c.Enabled && c.Status == RoomHealth.Amber && c.Reason.StartsWith(WithWorkaround, StringComparison.Ordinal)).Select(c => c.Name).ToList();

    /// <summary>As bad as the worst of these that is switched on; null when none is.</summary>
    private static DepthHealth? Together(IEnumerable<RoomCheckHealth> checks)
    {
        var on = checks.Where(c => c.Enabled).ToList();
        if (on.Count == 0) return null;
        var worst = on.FirstOrDefault(c => c.Status == RoomHealth.Red) ?? on.FirstOrDefault(c => c.Status == RoomHealth.Amber);
        return new DepthHealth(worst?.Status ?? RoomHealth.Green,
            worst != null ? $"“{worst.Name}”: {worst.Reason}" : on.Count == 1 ? $"“{on[0].Name}”: {on[0].Reason}" : $"All {on.Count} room checks passed.", on.Select(c => c.LastTested?.Finished).Max(), on.Count);
    }

    /// <summary>The health of every slot that has a program, a check or a result.</summary>
    public IReadOnlyList<SlotHealth> HealthAll() =>
        _processor.Slots.Select(s => (Slot: s, Health: Health(s.Number))).Where(x => x.Slot.Runtime != null || x.Health.Checks.Count > 0).Select(x => x.Health).ToList();

    private static (string Status, string Reason) Now(RoomCheckRun? latest, RoomCheckRun? tested, DateTimeOffset now, int staleHours, DateTimeOffset? suiteChanged)
    {
        if (latest == null) return (RoomHealth.Amber, "It has never run.");
        var since = tested == null ? "It has never tested the room." : $"Not checked since {tested.Finished.ToLocalTime():yyyy-MM-dd HH:mm}{(tested.Status == RoomHealth.Red ? ", when it failed" : "")}.";
        // Either way round: after the computer's clock was set back, a result from "the future" is no proof either.
        if (tested == null || (now - tested.Finished).Duration() > TimeSpan.FromHours(staleHours)) return (RoomHealth.Amber, latest.Tested ? since : $"{latest.Reason} {since}");
        if (!latest.Tested) return (RoomHealth.Amber, $"{latest.Reason} {since}");
        if (latest.Started < suiteChanged) return (RoomHealth.Amber, $"The check was changed after it last ran. {since}");
        return (latest.Status, latest.Reason);
    }

    /// <summary>The check's tests that pass one time and fail another, over the runs kept since its suite last changed. Read from disk only after a new run.</summary>
    public IReadOnlyList<FlakyTest> Flaky(int slot, RoomCheck check)
    {
        if (History.Latest(slot, RoomCheckRun.Suite, check.Id)?.Latest is not { } latest) return [];
        var key = latest.Id + check.SuiteChanged.UtcTicks;
        lock (_flaky) if (_flaky.TryGetValue((slot, check.Id), out var was) && was.Key == key) return was.Tests;
        var found = FlakyTests.Find(History.Query(slot, FlakyTests.MaxRuns, check.Id).Where(r => r.Kind == RoomCheckRun.Suite && r.Started >= check.SuiteChanged));
        lock (_flaky)
        {
            if (_flaky.Count > 500) _flaky.Clear();
            _flaky[(slot, check.Id)] = (key, found);
        }
        return found;
    }

    // ------------------------------------------------------------------ alerts

    private static string AlertKey(int slot, string kind, string id) => $"{AlertKinds.CheckFailed}:{slot}:{kind}:{id}";

    private void RaiseAlert(RoomCheckRun run)
    {
        var name = _processor.Slot(run.Slot).Name;
        _alerts?.Raise(new AlertCandidate(AlertKinds.CheckFailed, AlertKey(run.Slot, run.Kind, run.CheckId), AlertSeverity.Warning,
            $"Slot {run.Slot}{(string.IsNullOrWhiteSpace(name) ? "" : $" ({name})")}: {(run.Kind == RoomCheckRun.Replay ? "replay of" : "room check")} “{run.Name}” failed", run.Reason, run.Slot));
    }

    private bool Counts(RoomCheckRun r) => r.Kind == RoomCheckRun.Suite ? Store.Get(r.Slot, r.CheckId) is { Enabled: true } : _recordings?.Store.Get(r.Slot, r.CheckId) != null;

    /// <summary>The alert engine forgets what was active when OpenVP stopped; raise what was red then and hasn't passed since.</summary>
    private void RaiseCurrent()
    {
        if (_alerts == null) return;
        foreach (var s in _processor.Slots)
            foreach (var (_, tested) in History.Latest(s.Number))
                if (tested is { Status: RoomHealth.Red } && !_alerts.IsActive(AlertKey(s.Number, tested.Kind, tested.CheckId)) && Counts(tested)) RaiseAlert(tested);
    }

    private void CheckChanged(int slot, string id, RoomCheck? c)
    {
        if (_alerts == null) return;
        if (c is not { Enabled: true }) _alerts.Resolve(AlertKey(slot, RoomCheckRun.Suite, id), c == null ? "The room check was deleted." : "The room check was switched off.");
        else if (History.Latest(slot, RoomCheckRun.Suite, id)?.Tested is { Status: RoomHealth.Red } red && !_alerts.IsActive(AlertKey(slot, RoomCheckRun.Suite, id))) RaiseAlert(red);
    }

    /// <summary>Call after a recording is deleted: clears the alert its last replay raised, which nothing else could.</summary>
    public void RecordingDeleted(int slot, string recordingId) => _alerts?.Resolve(AlertKey(slot, RoomCheckRun.Replay, recordingId), "The recording was deleted.");

    private void LockChanged(int slot, bool locked)
    {
        if (locked) Cancel(slot, $"slot {slot} was locked.");
    }

    private static string Cut(string s, int max)
    {
        s = string.Join(' ', s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return s.Length > max ? s[..(max - 1)] + "…" : s;
    }

    /// <summary>Stops what is running (recorded as amber) and waits a few seconds for it to finish.</summary>
    public void Dispose()
    {
        Active[] running;
        Waiting[] waiting;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            running = _active.Values.ToArray();
            waiting = _waiting.Values.ToArray();
        }
        Store.Changed -= CheckChanged;
        if (_locks != null) _locks.Changed -= LockChanged;
        foreach (var a in running) Stop(a, "OpenVP was shutting down.");
        foreach (var w in waiting) GiveUp(w, $"{w.Info?.Reason} OpenVP was stopped while the check waited for the room.".Trim());
        try { Task.WaitAll(running.Select(a => a.Task).Concat(waiting.Select(w => w.Over.Task)).ToArray(), TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }
}
