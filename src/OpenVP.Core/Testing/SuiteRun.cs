using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace OpenVP.Core.Testing;

/// <summary>
/// One run of a suite: the tests in order, each with its teardown and (live) retries, then the suite's teardown. In a live run it also keeps
/// to the "live" block: it waits for an idle room, checks every step before sending it and stops when a person touches a panel.
/// A suite without teardown or "live" block runs its steps directly, one after the other.
/// </summary>
internal sealed class SuiteRun : IDisposable
{
    /// <summary>How long a step may take to notice that the run was stopped before it is left behind and the teardown begins.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);

    private sealed class Users { public int Runs; public bool Live; public string What = ""; }
    private static readonly ConditionalWeakTable<ProgramSlot, Users> InUse = new();

    private readonly TestSuite _suite;
    private readonly ProgramSlot _slot;
    private readonly TestRunOptions _options;
    private readonly SuiteResult _result;
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _outer;
    private readonly LiveSettings? _live;
    private readonly LiveGuard? _guard;
    private readonly bool _managed, _abortOnTouch;
    private readonly List<SuiteInput> _phases = new();
    private volatile SuiteInput? _body; // the phase a touch cuts off; never a teardown
    private volatile string? _aborted;
    private bool _entered, _started;
    private TestEvidence? _evidence; // of the attempt or teardown going on; null when nobody wants a report
    private readonly Queue<SignalChange> _changes = new(); // the last few, written on the slot's thread
    private int _steps, _pictures;
    private long _pictureBytes;
    private ConcurrentDictionary<string, JsonElement> _captured = new(StringComparer.Ordinal); // by this attempt at a test
    private readonly ConcurrentDictionary<string, JsonElement> _first = new(StringComparer.Ordinal); // by the setup, the first time: how things were

    public SuiteRun(TestSuite suite, ProgramSlot slot, TestRunOptions options, SuiteResult result, CancellationTokenSource cts, CancellationToken outer)
    {
        _suite = suite; _slot = slot; _options = options; _result = result; _cts = cts; _outer = outer;
        _live = suite.Live;
        _guard = _live == null ? null : new LiveGuard(slot, _live);
        if (options.CollectEvidence) slot.Traced += OnTrace;
        _abortOnTouch = _live?.AbortOnTouch ?? options.AbortOnTouch;
        _managed = _live != null || _abortOnTouch || suite.Teardown.Count > 0 || suite.Matching(options.Filter).Any(t => t.Teardown.Count > 0);
    }

    private CancellationToken Cancel => _cts.Token;

    public async Task Go(IReadOnlyList<TestCase> tests)
    {
        if (!Enter())
        {
            if (_live == null) { _result.Error = $"{InUse.GetOrCreateValue(_slot).What} is running in slot {_slot.Number}. Wait for it to finish."; return; }
            Abort($"Another test suite is running in slot {_slot.Number}.");
        }
        else if (_live != null)
        {
            if (RefusedAnywhere() is { } refused) { _result.Error = refused; return; }
            // Listen first, then look: a touch in between is caught by one or the other.
            if (_abortOnTouch) _slot.Touches.Touched += OnTouch;
            var idle = _slot.Touches.IdleFor;
            if (idle < TimeSpan.FromMinutes(_live.RequireIdleMinutes))
                Abort($"The room isn't idle: {(_slot.Touches.Last is { } last ? $"a panel was touched {Minutes(idle)} ago ({last}, at {last.Time:HH:mm})" : $"OpenVP has only watched its panels for {Minutes(idle)}")}, and the suite needs {_live.RequireIdleMinutes:0.##} idle minutes. Nothing was run.");
        }
        else if (_abortOnTouch) _slot.Touches.Touched += OnTouch;
        if (_aborted == null)
        {
            if (TestSuiteRunner.LoadPanels(_suite, _slot, _options) is { } panelError) { _result.Error = panelError; return; }
            if (_guard?.Problems() is { Count: > 0 } wrong) { _result.Error = string.Join(" ", wrong) + " Nothing was run."; return; }
            // A teardown that would be refused can't put the room back, so don't start what it is there for.
            if (Refused(_suite.Teardown) is { } no) { _result.Error = $"The suite's teardown couldn't run, so nothing was run. {no}"; return; }
            if (_live != null) _slot.Log("Notice", $"Live test suite \"{_suite.Name}\" started.");
        }
        foreach (var test in tests)
        {
            TestResult r;
            if (test.Skip) r = new TestResult { Name = test.Name, Status = TestStatus.Skipped, Steps = test.Steps.Count };
            else if (_aborted is { } why) r = Stopped(test, TestStatus.Aborted, why);
            else if (Cancel.IsCancellationRequested || _outer.IsCancellationRequested) r = Stopped(test, TestStatus.Error, Cancelled());
            else r = await RunTest(test);
            if (test.Tags.Count > 0) r.Tags = test.Tags;
            _result.Tests.Add(r);
            _options.TestFinished?.Invoke(r);
        }
        if (_started && _suite.Teardown.Count > 0)
        {
            _captured = _first;
            if (_options.CollectEvidence) _result.TeardownEvidence = _evidence = new TestEvidence();
            await Teardown(null, _suite.Teardown, DateTimeOffset.Now);
        }
        _result.Aborted = _aborted;
        if (_live != null && _started) _slot.Log(_aborted == null ? "Notice" : "Warning", $"Live test suite \"{_suite.Name}\" {(_aborted == null ? "finished" : "was stopped: " + _aborted)}");
    }

    private static TestResult Stopped(TestCase test, string status, string why) =>
        new() { Name = test.Name, Status = status, Steps = test.Steps.Count, Failure = new FailedStep("test", 0, "", "", why, null, null) };

    private string Cancelled() => _outer.IsCancellationRequested ? "The run was cancelled." : $"The suite ran out of time ({_options.Timeout?.TotalSeconds:0} s).";

    private static string Minutes(TimeSpan t) => t.TotalMinutes < 2 ? $"{t.TotalSeconds:0} seconds" : $"{t.TotalMinutes:0} minutes";

    // ------------------------------------------------------------------ one run at a time in a live room, and stopping

    /// <summary>Keeps test suites out of a slot while something else tests it. Null when one is running there.</summary>
    internal static IDisposable? Claim(ProgramSlot slot, string what)
    {
        var u = InUse.GetOrCreateValue(slot);
        lock (u)
        {
            if (u.Runs > 0) return null;
            (u.Runs, u.Live, u.What) = (1, true, what);
        }
        return new Claimed(u);
    }

    private sealed class Claimed(Users u) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) lock (u) { u.Runs--; u.Live = false; } }
    }

    private bool Enter()
    {
        var u = InUse.GetOrCreateValue(_slot);
        lock (u)
        {
            if (u.Live || (_live != null && u.Runs > 0)) return false;
            u.Runs++;
            u.Live = _live != null;
            u.What = "A live test suite";
            return _entered = true;
        }
    }

    public void Dispose()
    {
        if (_options.CollectEvidence) _slot.Traced -= OnTrace;
        if (_abortOnTouch) _slot.Touches.Touched -= OnTouch;
        foreach (var p in _phases) p.End();
        if (!_entered) return;
        var u = InUse.GetOrCreateValue(_slot);
        lock (u) { u.Runs--; if (_live != null) u.Live = false; }
    }

    // On the panel's own thread: note it, shut the gate, and let another thread wake the run.
    private void OnTouch(PanelTouch t) => Abort($"A panel was touched during the run ({t}, at {t.Time:HH:mm:ss}).");

    private void Abort(string why)
    {
        if (Interlocked.CompareExchange(ref _aborted, why, null) != null) return;
        _body?.Cut();
        try { _ = _cts.CancelAsync(); }
        catch (ObjectDisposedException) { /* the run ended this instant */ }
    }

    private SuiteInput Phase(bool body)
    {
        var p = new SuiteInput(_slot, _guard);
        lock (_phases) _phases.Add(p);
        if (!body) return p;
        _body = p;
        if (_aborted != null) p.Cut(); // the touch came just before this phase was there to be cut
        return p;
    }

    // ------------------------------------------------------------------ what a live run won't do

    private string? RefusedAnywhere()
    {
        if (_suite.Panels.Count > 0 && !_live!.Allow.Contains(LiveSettings.AllowPanels)) return TestSuiteRunner.PanelsRefused;
        foreach (var (steps, where) in new[] { (_suite.Setup, "setup"), (_suite.Teardown, "teardown") })
            for (var i = 0; i < steps.Count; i++)
                if (KindOf(steps[i]) is { } k && _live!.RefuseKind(k.Name, steps[i].Json) is { } no) return $"Nothing was run. Step {i + 1} of {where}: {no}";
        return null;
    }

    private TestStepKind? KindOf(TestStep s)
    {
        try { return s.KindIn(_options.Registry); }
        catch (TestSuiteFormatException) { return null; } // reported when the step runs
    }

    private string? Refused(TestStep step, TestStepKind kind) =>
        _live == null ? null : _live.RefuseKind(kind.Name, step.Json) ?? _guard!.CheckStep(kind.Name, step.Json, _options);

    /// <summary>The first of these steps a live run would refuse, and why; null when none.</summary>
    private string? Refused(IReadOnlyList<TestStep> steps)
    {
        if (_live == null) return null;
        for (var i = 0; i < steps.Count; i++)
            if (KindOf(steps[i]) is { } k && Refused(steps[i], k) is { } no) return $"Step {i + 1}, {steps[i].Text}: {no}";
        return null;
    }

    // ------------------------------------------------------------------ a test

    private async Task<TestResult> RunTest(TestCase test)
    {
        var steps = _suite.Setup.Select((s, i) => (Phase: "setup", Index: i + 1, Step: s)).Concat(test.Steps.Select((s, i) => (Phase: "test", Index: i + 1, Step: s))).ToList();
        var attempts = new List<TestResult>();
        while (true)
        {
            if (_live != null && Check(test, steps) is { } refused)
            {
                attempts.Add(new TestResult { Name = test.Name, Status = TestStatus.Error, Steps = steps.Count, Failure = refused });
                break;
            }
            var started = DateTimeOffset.Now;
            _started = true;
            var r = await Attempt(test, steps, started);
            attempts.Add(r);
            var clean = test.Teardown.Count == 0 || await Teardown(test.Name, test.Teardown, started);
            if (r.Status != TestStatus.Fail || attempts.Count > (_live?.Retries ?? 0)) break;
            if (!clean) { r.Notes.Add("Not tried again: the teardown failed, so the room may not be back to normal."); break; }
            if (_aborted != null || Cancel.IsCancellationRequested) { r.Notes.Add("Not tried again: the run was stopped."); break; }
        }
        var last = attempts[^1];
        if (attempts.Count == 1) return last;
        var earlier = attempts.Take(attempts.Count - 1).ToList();
        if (last.Status is TestStatus.Aborted or TestStatus.Error)
        {
            // A retry that couldn't finish doesn't undo the failure before it.
            var failed = earlier[^1];
            failed.Notes.Add($"The retry couldn't finish: {last.Failure?.Message}");
            earlier.RemoveAt(earlier.Count - 1);
            last = failed;
        }
        if (earlier.Count > 0) last.FailedAttempts = earlier.Select(a => a.Failure!).ToList();
        if (last.Status == TestStatus.Pass) last.Flaky = true;
        return last;
    }

    /// <summary>Checks a live test whole, teardown included, before its first step: a test that would be refused halfway isn't begun.</summary>
    private FailedStep? Check(TestCase test, List<(string Phase, int Index, TestStep Step)> steps)
    {
        foreach (var (phase, index, step) in steps.Concat(test.Teardown.Select((s, i) => (Phase: "teardown", Index: i + 1, Step: s))))
            if (KindOf(step) is { } kind && Refused(step, kind) is { } no)
                return new FailedStep(phase, index, kind.Name, step.Text, $"Refused; the test wasn't started. {no}", null, null) { Place = step.Place };
        return null;
    }

    private async Task<TestResult> Attempt(TestCase test, List<(string Phase, int Index, TestStep Step)> steps, DateTimeOffset started)
    {
        var r = new TestResult { Name = test.Name, Steps = steps.Count };
        if (_options.CollectEvidence) { r.Evidence = _evidence = new TestEvidence(); lock (_changes) _changes.Clear(); }
        _captured = new(StringComparer.Ordinal);
        var input = Phase(body: true);
        input.Enter();
        var sw = Stopwatch.StartNew();
        foreach (var (phase, index, step) in steps)
        {
            // Whoever stops a run doesn't wait until this one hears of it, so look before every step.
            if (_managed && _outer.IsCancellationRequested) _cts.Cancel();
            var (status, failure) = await Step(step, phase, index, started, input, r.Notes, Cancel, Cancelled);
            if (failure == null) { r.StepsRun++; continue; }
            r.Status = _aborted != null ? TestStatus.Aborted : status;
            r.Failure = _aborted is { } why ? failure with { Message = why, Expected = null, Actual = null } : failure;
            break;
        }
        if (_managed) input.Cut(); // nothing of this test may reach the room once its teardown, or the next test, begins
        r.DurationMs = sw.ElapsedMilliseconds;
        if (r.Evidence is { } evidence && r.Status != TestStatus.Pass) lock (_changes) evidence.Changes = _changes.ToArray();
        var log = _slot.Processor.RecentLog(_slot.Number, 500).Where(l => l.Time >= started).ToList();
        r.Log = (r.Status == TestStatus.Pass ? log.Where(l => l.Level is "Warning" or "Error") : log).TakeLast(20).Select(l => $"{l.Time:HH:mm:ss.fff} {l.Level}: {l.Message}").ToList();
        r.Exceptions = _slot.Exceptions.Recent().Where(e => e.Time >= started).Take(10).Select(e => $"{e.Type}: {e.Message} ({e.Source})").ToList();
        return r;
    }

    /// <summary>Runs one step. The failure is null when it did what it should.</summary>
    private async Task<(string Status, FailedStep? Failure)> Step(TestStep step, string phase, int index, DateTimeOffset started, SuiteInput input,
        List<string> notes, CancellationToken cancel, Func<string> stopped)
    {
        var kindName = "";
        var sw = Stopwatch.StartNew();
        TestStepContext? seen = null;
        (string, FailedStep?) Failed(string status, string message, object? expected = null, object? actual = null) =>
            (status, Keep(status, new FailedStep(phase, index, kindName, step.Text, message, expected, actual) { Place = step.Place }));
        FailedStep? Keep(string status, FailedStep? failure)
        {
            if (_evidence != null) Remember(_evidence, step, phase, index, kindName, status, sw.ElapsedMilliseconds, failure, seen, notes);
            return failure;
        }
        try
        {
            if (_managed) cancel.ThrowIfCancellationRequested();
            var kind = step.KindIn(_options.Registry);
            kindName = kind.Name;
            step = step.Resolve(_captured); // and only then look at what it would send
            if (Refused(step, kind) is { } refused) return Failed(TestStatus.Error, "Refused; the step sent nothing. " + refused);
            var ctx = new TestStepContext(_slot, new TestStepArgs(kind.Name, step.Json), started, _options, cancel) { Variables = _captured, Simulated = _suite.Environment == SuiteEnvironments.SimName };
            seen = ctx;
            var replay = _managed && kind.Name == "replay";
            input.Replaying = replay;
            var ok = false;
            try
            {
                if (_managed) await Watched(kind, ctx, input, cancel);
                else await kind.Run(ctx);
                ok = true;
                if (phase == "setup" && kind.Name == CaptureStep.KindName) foreach (var (name, value) in _captured) _first.TryAdd(name, value);
            }
            finally
            {
                if (replay && !ok) await StopReplay(input);
                input.Replaying = false;
                notes.AddRange(ctx.Notes.ToArray());
            }
            // A step that swallowed the refusal still didn't do what it was for.
            return input.Refused is { } no ? Failed(TestStatus.Error, "Refused. " + no) : (TestStatus.Pass, Keep(TestStatus.Pass, null));
        }
        catch (Exception) when (input.Refused != null) { return Failed(TestStatus.Error, "Refused. " + input.Refused); }
        catch (CannotTellException e) { return Failed(TestStatus.Skipped, e.Message); }
        catch (TestStepFailedException e) { return Failed(TestStatus.Fail, e.Message, e.Expected, e.Actual); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || input.IsCut) { return Failed(TestStatus.Error, stopped()); }
        catch (Exception e) { return Failed(TestStatus.Error, e is TestSuiteFormatException ? e.Message : $"{e.GetType().Name}: {e.Message}"); }
    }

    // ------------------------------------------------------------------ for the report

    private void OnTrace(TraceEvent e)
    {
        lock (_changes)
        {
            if (_changes.Count >= TestEvidence.MaxChanges) _changes.Dequeue();
            _changes.Enqueue(new SignalChange(DateTimeOffset.Now, e.Signal, e.Value));
        }
    }

    private void Remember(TestEvidence to, TestStep step, string phase, int index, string kind, string status, long ms, FailedStep? failure, TestStepContext? ctx, List<string> notes)
    {
        if (kind.Length > 0)
        {
            Reports.SecretWords.AddFrom(_result.Secrets, kind, step.Json);
            var name = TestStepArgs.ValueText(step.Json.GetProperty(kind));
            if (Reports.SecretWords.IsName(name))
            {
                // What the control really had is as secret as what was expected of it.
                if ((failure?.Actual ?? ctx?.Found?.Actual) is string actual) Reports.SecretWords.Add(_result.Secrets, actual);
                if (kind == CaptureStep.KindName && step.Json.TryGetProperty("as", out var var_) && _captured.TryGetValue(var_.ToString(), out var v)) Reports.SecretWords.Add(_result.Secrets, TestStepArgs.ValueText(v));
            }
        }
        if (_steps < TestEvidence.MaxSteps)
        {
            _steps++;
            to.Steps.Add(new StepRecord(phase, index, kind, step.Json, status, ms)
            {
                Place = step.Place, Message = failure?.Message, Expected = failure != null ? failure.Expected : ctx?.Found?.Expected,
                Actual = failure != null ? failure.Actual : ctx?.Found?.Actual, ReplyMs = ctx?.Found?.ReplyMs
            });
        }
        else to.StepsLeftOut++;
        foreach (var p in ctx?.Pictures.ToArray() ?? [])
            if (_pictures < TestEvidence.MaxPictures && _pictureBytes + p.Image.Length <= TestEvidence.MaxPictureBytes) { _pictures++; _pictureBytes += p.Image.Length; to.Pictures.Add(p); }
            else notes.Add($"The picture “{p.Caption}” wasn't kept: a run keeps {TestEvidence.MaxPictures} pictures and {TestEvidence.MaxPictureBytes / 1024 / 1024} MB of them.");
    }

    /// <summary>Runs a step so that one which ignores being stopped can't keep the teardown waiting.</summary>
    private static async Task Watched(TestStepKind kind, TestStepContext ctx, SuiteInput input, CancellationToken cancel)
    {
        var task = Task.Run(() => kind.Run(ctx), CancellationToken.None);
        try { await task.WaitAsync(cancel); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && !task.IsCompleted)
        {
            if (await Task.WhenAny(task, Task.Delay(Grace, CancellationToken.None)) == task) { await task; return; }
            input.Abandon();
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // nobody waits for it any more
            throw;
        }
    }

    /// <summary>A replay plays on its own thread: wait until it has really stopped, then let go of the buttons it was holding.</summary>
    private async Task StopReplay(SuiteInput input)
    {
        input.Cut();
        bool Running() => _options.Recordings?.Status(_slot.Number).Replay is { State: "running" };
        for (var i = 0; i < 100 && Running(); i++) await Task.Delay(20);
        if (Running()) input.Abandon();
        if (input.ReleaseHeld() is var n and > 0) _slot.Log("Notice", $"Released {n} button{(n == 1 ? "" : "s")} the stopped replay was holding.");
    }

    // ------------------------------------------------------------------ teardown

    /// <summary>
    /// Runs every teardown step, whatever the others do, on its own time: cancelling or aborting the run doesn't touch it. Returns whether
    /// all of them worked.
    /// </summary>
    private async Task<bool> Teardown(string? test, IReadOnlyList<TestStep> steps, DateTimeOffset started)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(_suite.TeardownTimeoutSeconds));
        string OutOfTime() => $"The teardown ran out of time ({_suite.TeardownTimeoutSeconds} s).";
        var notes = new List<string>();
        var clean = true;
        for (var i = 0; i < steps.Count; i++)
        {
            var input = Phase(body: false); // each step its own, so one that is cut off doesn't stop the next
            input.Enter();
            var (_, failure) = await Step(steps[i], "teardown", i + 1, started, input, notes, budget.Token, OutOfTime);
            input.Cut();
            if (failure == null) continue;
            clean = false;
            (_result.TeardownFailures ??= new()).Add(new TeardownFailure(test, failure));
            _slot.Log("Error", $"The teardown of {(test == null ? $"the test suite \"{_suite.Name}\"" : $"test \"{test}\"")} failed at step {i + 1}, so the room may not be back to normal: {failure.Message}");
        }
        return clean;
    }
}
