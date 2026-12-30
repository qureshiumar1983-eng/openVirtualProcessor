using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Scripting;

public static class ScriptStatus
{
    /// <summary>Failed: the program didn't do what a step expected, or a "fail" step. Error: the script is wrong, broke a limit or was refused something. Stopped: someone or something else ended it, or the room was in use; it says nothing about the program.</summary>
    public const string Running = "running", Done = "done", Failed = "failed", Error = "error", Stopped = "stopped";
}

/// <summary>A line of a run: what a step sent (<c>step</c>), said (<c>log</c>, <c>note</c>) or what went wrong (<c>error</c>). <see cref="N"/> counts from 1.</summary>
public sealed record ScriptLine(int N, long Ms, string Where, string Kind, string Text);

/// <summary>How a script is run, and for whom.</summary>
public sealed class ScriptRunOptions
{
    /// <summary>Whether whoever this run is for may do this. Every permission in <see cref="Script.Needs"/> is asked for before anything runs.</summary>
    public required Func<Perm, bool> Allows { get; init; }
    /// <summary>Who started it, for the log.</summary>
    public string Who { get; init; } = "";
    /// <summary>What started it: "manual", "mcp", or a feature's own word.</summary>
    public string Trigger { get; init; } = "manual";
    /// <summary>The saved script it is, when it is one.</summary>
    public string? ScriptId { get; init; }
    public int? Version { get; init; }
    /// <summary>Other values for the script's "vars". Mark text from an event or a device with <c>fromRoom</c>.</summary>
    public IReadOnlyDictionary<string, ScriptValue>? Vars { get; init; }
    /// <summary>Asked before the run and before each step that does something: why it may not go on (the slot is locked), or null. Not asked during the teardown.</summary>
    public Func<string?>? MayAct { get; init; }
    /// <summary>Refuse a script that changes something in the room and has no "live" block: for runs that nobody watches.</summary>
    public bool RequireLive { get; init; }
}

/// <summary>Whoever the script is run for may not do what one of its steps does.</summary>
public sealed class ScriptNotAllowedException(Perm perm) : Exception($"The script's steps need the {perm} permission.") { public Perm Perm { get; } = perm; }

/// <summary>One run of a script, going on or over. Kept in memory only. Thread-safe.</summary>
public sealed class ScriptRun
{
    public const int MaxLines = 500, MaxLineText = 500;

    private readonly object _gate = new();
    private readonly Queue<ScriptLine> _lines = new();
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
    private readonly TaskCompletionSource<ScriptRun> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _count, _steps;
    private bool _over;
    private IReadOnlyDictionary<string, string> _vars = new Dictionary<string, string>();

    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public int Slot { get; }
    public string Name { get; }
    public string? ScriptId { get; }
    public int? Version { get; }
    public string Who { get; }
    public string Trigger { get; }
    public DateTimeOffset Started { get; }
    public DateTimeOffset? Ended { get; private set; }
    public string Status { get; private set; } = ScriptStatus.Running;
    /// <summary>How it ended, in a sentence.</summary>
    public string? Message { get; private set; }
    /// <summary>The step it ended at, when it didn't get to the end.</summary>
    public string? Where { get; private set; }
    /// <summary>What went wrong in the teardown: the room may not be back to normal.</summary>
    public string? CleanUpProblem { get; private set; }
    public int StepsRun => Volatile.Read(ref _steps);
    /// <summary>Ends when the run and its teardown are over. Never faults.</summary>
    public Task<ScriptRun> Completion => _done.Task;
    /// <summary>What the variables were when the steps ended.</summary>
    public IReadOnlyDictionary<string, string> Vars { get { lock (_gate) return _vars; } }

    internal ScriptRun(Script script, int slot, ScriptRunOptions o, DateTimeOffset now)
    {
        Slot = slot; Name = script.Name; ScriptId = o.ScriptId; Version = o.Version; Who = Cut(o.Who, 120); Trigger = o.Trigger; Started = now;
    }

    /// <summary>The lines after number <paramref name="after"/>, oldest first. Only the last <see cref="MaxLines"/> are kept.</summary>
    public IReadOnlyList<ScriptLine> Lines(int after = 0) { lock (_gate) return _lines.Where(l => l.N > after).ToList(); }

    internal void Count() => Interlocked.Increment(ref _steps);

    internal void Add(string where, string kind, string text)
    {
        lock (_gate)
        {
            if (_over) return;
            _lines.Enqueue(new ScriptLine(++_count, _sw.ElapsedMilliseconds, where, kind, Cut(text, MaxLineText)));
            if (_lines.Count > MaxLines) _lines.Dequeue();
        }
    }

    internal void Remember(IReadOnlyDictionary<string, ScriptValue> vars) { lock (_gate) if (!_over) _vars = vars.Take(Script.MaxVars).ToDictionary(v => v.Key, v => Cut(v.Value.Text, 200)); }

    internal void End(string status, string message, string? where, string? cleanUp, DateTimeOffset now)
    {
        lock (_gate) { Message = Cut(message, 1000); Where = where; CleanUpProblem = cleanUp == null ? null : Cut(cleanUp, 1000); Ended = now; Status = status; _over = true; }
    }

    internal void Finish() => _done.TrySetResult(this);

    private static string Cut(string? s, int max) => s == null ? "" : s.Length <= max ? s : s[..max] + "…";

    /// <summary>The suite engine's messages, about a script.</summary>
    internal static string Words(string s) => s.Replace("the suite's ", "the script's ").Replace("The suite's ", "The script's ").Replace("in a live suite", "in a live script").Replace("the suite needs ", "the script needs ").Replace("Another test suite", "Another test suite or script");
}

/// <summary>
/// Runs scripts, one at a time in each slot, and remembers the last runs of each. This is the one way to run a script: the console, MCP and features that start scripts by
/// themselves all call <see cref="Start"/>. A run goes through the test-suite runner as a suite of one test, so a live block, touches, the time limit, the teardown and
/// "one live run at a time" are the suites' own.
/// </summary>
public sealed class ScriptRunner : IDisposable
{
    public const int KeptRuns = 20;
    private const string BodyKind = "script", TeardownKind = "scriptTeardown";

    private sealed record Active(ScriptRun Run, CancellationTokenSource Cts, Func<string?>? MayAct) { public volatile string? Reason; }

    private readonly Processor _processor;
    private readonly SlotRecordings? _recordings;
    private readonly Func<int, Task>? _restart;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<int, Active> _active = new();
    private readonly Dictionary<int, LinkedList<ScriptRun>> _recent = new();
    private bool _disposed;

    /// <summary>Raised on the run's own thread when a run is over, teardown included.</summary>
    public event Action<ScriptRun>? Finished;

    /// <param name="restart">Restarts a slot for restart steps; null uses <see cref="Processor.Restart"/>.</param>
    public ScriptRunner(Processor processor, SlotRecordings? recordings = null, Func<int, Task>? restart = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _recordings = recordings; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _restart = restart;
    }

    /// <summary>
    /// Starts a script and returns at once; <see cref="ScriptRun.Completion"/> says when it is over. Throws <see cref="ScriptNotAllowedException"/> when a permission is missing,
    /// <see cref="ArgumentException"/> for a wrong slot or variable, and <see cref="InvalidOperationException"/> when it can't run now (no program, locked, another script is running).
    /// </summary>
    public ScriptRun Start(Script script, int slot, ScriptRunOptions options)
    {
        foreach (var p in script.Needs) if (!options.Allows(p)) throw new ScriptNotAllowedException(p);
        if (!_processor.IsValidSlot(slot)) throw new ArgumentException($"Slot {slot} doesn't exist.");
        if (options.RequireLive && script.Acts && script.Live == null)
            throw new InvalidOperationException("The script changes things in the room and nobody may be watching, so it needs a \"live\" block (docs/scripts.md).");
        var vars = new Dictionary<string, ScriptValue>(script.Vars, StringComparer.Ordinal);
        foreach (var (name, value) in options.Vars ?? new Dictionary<string, ScriptValue>())
            vars[name] = vars.ContainsKey(name) ? value : throw new ArgumentException($"The script has no variable \"{(name.Length > 40 ? name[..40] : name)}\" in its \"vars\".{(script.Vars.Count > 0 ? " It has: " + string.Join(", ", script.Vars.Keys) + "." : "")}");
        var s = _processor.Slot(slot);
        if (s.Runtime == null) throw new InvalidOperationException($"Slot {slot} has no program.");
        if (options.MayAct?.Invoke() is { } no) throw new InvalidOperationException(no);

        var run = new ScriptRun(script, slot, options, _clock());
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active.TryGetValue(slot, out var other)) throw new InvalidOperationException($"The script “{other.Run.Name}” is already running in slot {slot}.");
            var active = new Active(run, new CancellationTokenSource(), options.MayAct);
            _active[slot] = active;
            var list = _recent.TryGetValue(slot, out var l) ? l : _recent[slot] = new();
            list.AddFirst(run);
            while (list.Count > KeptRuns) list.RemoveLast();
            // The run belongs to no request, and to no other script that happened to cause it.
            if (ExecutionContext.IsFlowSuppressed()) _ = Task.Run(() => Go(script, s, vars, active));
            else using (ExecutionContext.SuppressFlow()) _ = Task.Run(() => Go(script, s, vars, active));
        }
        return run;
    }

    private async Task Go(Script script, ProgramSlot slot, Dictionary<string, ScriptValue> vars, Active active)
    {
        var run = active.Run;
        try
        {
            slot.Log("Notice", $"Script “{run.Name}” started{(run.Who.Length > 0 ? " by " + run.Who : "")}.");
            var walk = new ScriptInterpreter(script, run, slot, vars, active.MayAct, _recordings, _restart ?? (n => { _processor.Restart(n); return Task.CompletedTask; }));
            var kinds = new TestStepRegistry();
            kinds.Register(new TestStepKind { Name = BodyKind, Run = walk.Body });
            kinds.Register(new TestStepKind { Name = TeardownKind, Run = walk.Teardown });
            var suite = new TestSuite
            {
                Name = "Script " + run.Name, Tests = [new TestCase { Name = run.Name, Steps = [Only(BodyKind)] }], Teardown = [Only(TeardownKind)],
                // The steps inside are held against the script's own block; here only the wrapper has to be let through.
                Live = script.Live is not { } l ? null : new LiveSettings
                {
                    RequireIdleMinutes = l.RequireIdleMinutes, AbortOnTouch = l.AbortOnTouch, Limits = l.Limits, NeverPress = l.NeverPress, Retries = 0, Allow = new HashSet<string>(l.Allow) { BodyKind, TeardownKind }
                }
            };
            var r = await TestSuiteRunner.RunAsync(suite, slot, new TestRunOptions
            {
                Registry = kinds, AllowFiles = false, Recordings = _recordings, TeardownPermissionsChecked = true, Timeout = TimeSpan.FromSeconds(script.TimeoutSeconds)
            }, active.Cts.Token);

            var clean = walk.CleanUpProblem ?? (r.TeardownFailures is { Count: > 0 } t ? t[0].Failure.Message : null);
            var (status, message, where) = r.Error is { } e ? (ScriptStatus.Error, ScriptRun.Words(e), null)
                : walk.Outcome ?? (r.Aborted is { } a ? (ScriptStatus.Stopped, ScriptRun.Words(a), null)
                : active.Cts.IsCancellationRequested ? (ScriptStatus.Stopped, active.Reason ?? "The script was stopped.", null)
                : (ScriptStatus.Error, $"The script ran out of time ({script.TimeoutSeconds} s).", (string?)null));
            run.End(status, message, where, clean, _clock());
        }
        catch (Exception e) { run.End(ScriptStatus.Error, $"{e.GetType().Name}: {e.Message}", null, null, _clock()); }
        finally
        {
            lock (_gate) _active.Remove(run.Slot);
            active.Cts.Dispose();
        }
        try
        {
            slot.Log(run.Status == ScriptStatus.Done && run.CleanUpProblem == null ? "Notice" : "Warning", $"Script “{run.Name}” {Sentence(run)}");
            Finished?.Invoke(run);
        }
        catch (Exception) { /* whoever listens can't keep a run from ending */ }
        run.Finish();
    }

    private static TestStep Only(string kind) => new(JsonSerializer.SerializeToElement(new Dictionary<string, bool> { [kind] = true }));

    /// <summary>"failed at step 3: …", for logs.</summary>
    public static string Sentence(ScriptRun r) =>
        $"{(r.Status switch { ScriptStatus.Done => "finished", ScriptStatus.Failed => "failed", ScriptStatus.Stopped => "was stopped", ScriptStatus.Error => "went wrong", _ => "is running" })}"
        + $"{(r.Where != null ? " at " + r.Where : "")}{(r.Message is { } m && !(r.Status == ScriptStatus.Done && r.Where == null) ? ": " + m : ".")}{(r.CleanUpProblem is { } c ? $" The room may not be back to normal: the clean-up failed ({c})" : "")}";

    /// <summary>The run going on in a slot, or null.</summary>
    public ScriptRun? Running(int slot) { lock (_gate) return _active.TryGetValue(slot, out var a) ? a.Run : null; }

    /// <summary>The slot's last runs since OpenVP started, newest first, the one going on included.</summary>
    public IReadOnlyList<ScriptRun> Recent(int slot) { lock (_gate) return _recent.TryGetValue(slot, out var l) ? l.ToList() : []; }
    public ScriptRun? Get(int slot, string? id) => Recent(slot).FirstOrDefault(r => r.Id == id);

    /// <summary>Stops the script running in a slot; its teardown still runs. False when none is, or another than <paramref name="runId"/>.</summary>
    /// <param name="reason">A sentence for whoever reads the result.</param>
    public bool Cancel(int slot, string reason, string? runId = null)
    {
        lock (_gate)
        {
            if (!_active.TryGetValue(slot, out var a) || (runId != null && a.Run.Id != runId)) return false;
            Stop(a, reason);
            return true;
        }
    }

    /// <summary>Asks a running script's <see cref="ScriptRunOptions.MayAct"/> again, for a slot that was just locked: a long wait or replay ends now, not at the next step.</summary>
    public void Recheck(int slot)
    {
        Active? a;
        lock (_gate) _active.TryGetValue(slot, out a);
        if (a?.MayAct?.Invoke() is { } no) Cancel(slot, no, a.Run.Id);
    }

    private static void Stop(Active a, string reason)
    {
        if (a.Cts.IsCancellationRequested) return;
        a.Reason = reason;
        _ = a.Cts.CancelAsync(); // not Cancel: what waits on it would go on in this thread
    }

    /// <summary>Stops every script, and waits a moment for their teardowns.</summary>
    public void Dispose()
    {
        List<Active> all;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            all = _active.Values.ToList();
            foreach (var a in all) Stop(a, "OpenVP is shutting down.");
        }
        Task.WaitAll(all.Select(a => (Task)a.Run.Completion).ToArray(), TimeSpan.FromSeconds(5));
    }
}
