namespace OpenVP.Core;

/// <summary>An assistant's time-limited grip on a slot's stepper (see <see cref="SignalStepper.Hold"/>).</summary>
/// <param name="Key">Who holds it (the caller's id); never shown.</param>
/// <param name="By">Who holds it, for people.</param>
/// <param name="Seconds">The program runs again by itself this long after the holder's last call.</param>
/// <param name="Until">When that is, if the holder stays quiet.</param>
public sealed record StepHold(string Key, string By, int Seconds, DateTimeOffset Since, DateTimeOffset Until);

/// <summary>How a hold ended: <see cref="Why"/> is one of the <c>SignalStepper.Hold…</c> constants, <see cref="Text"/> the same in words.</summary>
public sealed record StepHoldEnd(StepHold Hold, string Why, string Text, DateTimeOffset At);

/// <summary>
/// Holds: stepping for a caller that may go away without a word (an AI assistant over MCP). A person in the debugger window sees that the program
/// is stopped; an assistant that lost interest doesn't, so its stepping always ends by itself. The hold lives under the stepper's own lock, so
/// there is no moment at which the program is stopped for an assistant and nothing is counting down.
/// </summary>
public sealed partial class SignalStepper
{
    public const int DefaultHoldSeconds = 60, MinHoldSeconds = 5, MaxHoldSeconds = 600, MaxBreakSignals = 200, KeptSteps = 500;
    public const string HoldTimedOut = "timeout", HoldReleased = "released", HoldTaken = "taken-over", HoldRunByOther = "run", HoldLocked = "locked";

    private sealed record Config(bool OnlyBreakSignals, string[] BreakSignals, List<SignalExpression> Conditions);

    private StepHold? _hold;
    private StepHoldEnd? _lastHoldEnd;
    private Config? _beforeHold;      // the person's own breakpoints, put back when the hold ends
    private long _holdDeadline;       // in Clock milliseconds
    private Timer? _holdTimer;        // exists only while there is a hold
    private readonly List<string> _keepRunning = new();
    private readonly Queue<(StepPause Pause, TraceEvent Event)> _steps = new();

    /// <summary>Milliseconds that only go forward (a corrected wall clock must not keep a room stopped). Replaced by tests.</summary>
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;

    /// <summary>The assistant's hold on this slot, or null.</summary>
    public StepHold? Hold { get { lock (_gate) return _hold; } }
    /// <summary>How the last hold ended, so its owner can be told on its next call.</summary>
    public StepHoldEnd? LastHoldEnd { get { lock (_gate) return _lastHoldEnd; } }

    /// <summary>Raised (outside the lock) when a hold ends, however it ends.</summary>
    public event Action<StepHoldEnd>? HoldEnded;

    /// <summary>The latest pauses, oldest first, with the change each one stopped at (at most <see cref="KeptSteps"/>).</summary>
    public IReadOnlyList<(StepPause Pause, TraceEvent Event)> RecentSteps { get { lock (_gate) return _steps.ToList(); } }

    /// <summary>
    /// Turn stepping on for a holder, or change what its hold stops at. Its breakpoints replace the ones that were set, which come back when the
    /// hold ends. Throws ArgumentException for a bad condition and InvalidOperationException (with a sentence to show) when someone else is
    /// stepping or a live test runs.
    /// </summary>
    /// <param name="everyChange">Stop at every change; false: only at the break signals and conditions.</param>
    public StepHold HoldFor(string key, string by, int seconds, bool everyChange, IEnumerable<string>? breakSignals = null, IEnumerable<string>? conditions = null)
    {
        var parsed = conditions == null ? null : ParseConditions(conditions);
        var names = breakSignals?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        if (names?.Count > MaxBreakSignals) throw new ArgumentException($"At most {MaxBreakSignals} signals.");
        StepHold h;
        lock (_gate)
        {
            if (_hold == null && _enabled) throw new InvalidOperationException("Someone is stepping this slot in the debugger window. Ask them to press Run there first.");
            if (_hold is { } other && other.Key != key) throw new InvalidOperationException($"{other.By} is already holding this slot.");
            if (_keepRunning.Count > 0) throw new InvalidOperationException($"The program can't be stopped now: {_keepRunning[0]}.");
            var now = DateTimeOffset.Now;
            if (_hold == null)
            {
                _beforeHold = new Config(_onlyBreakSignals, _breakOn.ToArray(), _conditions);
                _breakOn.Clear();
                SetConditions(new());
                _forceReason = null;
                _hold = new StepHold(key, by, 0, now, now);
                StartHoldTimer();
            }
            _onlyBreakSignals = !everyChange;
            if (names != null) { _breakOn.Clear(); _breakOn.UnionWith(names); }
            if (parsed != null) SetConditions(parsed);
            RenewLocked(Math.Clamp(seconds, MinHoldSeconds, MaxHoldSeconds));
            _enabled = true;
            _version++;
            h = _hold;
        }
        Changed?.Invoke(this);
        return h;
    }

    /// <summary>The holder is still there: start its time again (with a new length when given). False when it no longer has a hold.</summary>
    public bool RenewHold(string key, int? seconds = null)
    {
        lock (_gate)
        {
            if (_hold?.Key != key) return false;
            RenewLocked(Math.Clamp(seconds ?? _hold.Seconds, MinHoldSeconds, MaxHoldSeconds));
            _version++;
        }
        Changed?.Invoke(this);
        return true;
    }

    /// <summary><see cref="Next"/> for a holder: lets the paused change through only while the hold is still its own.</summary>
    public bool NextHeld(string key)
    {
        lock (_gate)
        {
            if (_hold?.Key != key || _paused == null) return false;
            _paused = null;
            _version++;
            Monitor.PulseAll(_gate);
        }
        Changed?.Invoke(this);
        return true;
    }

    /// <summary>End the hold and let the program run. With a <paramref name="key"/>, only that holder's. False when there was none.</summary>
    public bool ReleaseHold(string? key = null, string why = HoldReleased)
    {
        StepHoldEnd? end;
        lock (_gate)
        {
            if (_hold == null || (key != null && _hold.Key != key)) return false;
            end = StopHoldLocked(why);
        }
        RaiseHoldEnded(end);
        return true;
    }

    /// <summary>A person carries on where the assistant was: stepping stays on, with its breakpoints and the person's own, and nothing ends it by itself any more.</summary>
    public bool TakeOver()
    {
        StepHoldEnd? end;
        lock (_gate)
        {
            if (_hold == null) return false;
            if (_beforeHold is { } own)
            {
                _breakOn.UnionWith(own.BreakSignals);
                SetConditions(_conditions.Concat(own.Conditions).DistinctBy(c => c.Text).Take(50).ToList());
            }
            end = EndHoldLocked(HoldTaken, restore: false);
            _version++;
        }
        RaiseHoldEnded(end);
        return true;
    }

    /// <summary>While the handle is open no assistant can stop this slot (a live test must reach its teardown). Null when one is holding it now.</summary>
    /// <param name="why">Completes "The program can't be stopped now: ...".</param>
    public IDisposable? KeepRunning(string why)
    {
        lock (_gate)
        {
            if (_hold != null) return null;
            _keepRunning.Add(why);
        }
        return new KeepRunningLease(this, why);
    }

    private sealed class KeepRunningLease(SignalStepper s, string why) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) lock (s._gate) s._keepRunning.Remove(why); }
    }

    /// <summary>Ends a hold whose time is up. Called by the hold's timer.</summary>
    public void CheckHold()
    {
        StepHoldEnd? end;
        lock (_gate)
        {
            if (_hold == null || Clock() < _holdDeadline) return;
            end = StopHoldLocked(HoldTimedOut);
        }
        RaiseHoldEnded(end);
    }

    private void RenewLocked(int seconds)
    {
        _holdDeadline = Clock() + seconds * 1000L;
        _hold = _hold! with { Seconds = seconds, Until = DateTimeOffset.Now.AddSeconds(seconds) };
    }

    private void StartHoldTimer()
    {
        // The timer belongs to no request: what it causes must not be written down as the caller's doing.
        var flow = ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow();
        try { _holdTimer = new Timer(_ => { try { CheckHold(); } catch { /* the program already runs again; only a listener failed */ } }, null, 250, 250); }
        finally { flow?.Undo(); }
    }

    // The program runs again first; the hold's bookkeeping follows. Held under _gate.
    private StepHoldEnd? StopHoldLocked(string why)
    {
        _enabled = false; _paused = null; _forceReason = null;
        _version++;
        Monitor.PulseAll(_gate);
        return EndHoldLocked(why, restore: true);
    }

    private StepHoldEnd? EndHoldLocked(string why, bool restore)
    {
        if (_hold is not { } h) return null;
        _hold = null;
        _holdTimer?.Dispose(); _holdTimer = null;
        if (restore && _beforeHold is { } c)
        {
            _onlyBreakSignals = c.OnlyBreakSignals;
            _breakOn.Clear(); _breakOn.UnionWith(c.BreakSignals);
            SetConditions(c.Conditions);
        }
        _beforeHold = null;
        var text = why switch
        {
            HoldTimedOut => $"{h.By} went quiet for {h.Seconds} s, so the program runs again by itself.",
            HoldTaken => $"Someone in the debugger window took over the stepping from {h.By}.",
            HoldLocked => $"The slot was locked, so {h.By} no longer holds it and the program runs again.",
            HoldRunByOther => $"The program was let go (Run in the debugger window) or was stopped or replaced, so {h.By} no longer holds it.",
            _ => $"{h.By} let the program run again."
        };
        return _lastHoldEnd = new StepHoldEnd(h, why, text, DateTimeOffset.Now);
    }

    private void RaiseHoldEnded(StepHoldEnd? end)
    {
        if (end == null) return;
        try { Changed?.Invoke(this); }
        finally { HoldEnded?.Invoke(end); }
    }

    private void KeepStep(StepPause p, TraceEvent e)
    {
        if (_steps.Count >= KeptSteps) _steps.Dequeue();
        _steps.Enqueue((p, e));
    }
}
