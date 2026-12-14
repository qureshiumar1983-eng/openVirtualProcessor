using System.Collections.Concurrent;
using System.Diagnostics;

namespace OpenVP.Core;

/// <summary>Something that waits on a <see cref="SlotClock"/>: a <see cref="TimerSet"/> or a <see cref="ClockTimer"/>.</summary>
internal interface IClockListener
{
    /// <summary>The earliest virtual millisecond it is waiting for, or null when nothing is pending.</summary>
    double? NextDueMs { get; }
    /// <summary>The clock's speed or time changed: re-arm the real timer for the same virtual due time.</summary>
    void ClockChanged();
    /// <summary>Run whatever is due by the clock now (for <see cref="SlotClock.Advance"/>). True if anything was due.</summary>
    bool FireDue();
}

/// <summary>What <see cref="SlotClock.Advance"/> did.</summary>
public sealed record ClockAdvanceResult(double AdvancedMs, int Steps, int Fired, bool Truncated, string? Note);

/// <summary>
/// A slot's clock. Until someone changes it, it is the computer's clock: <see cref="NowMs"/> is the process's monotonic time,
/// <see cref="Now"/> is <see cref="DateTime.Now"/>, and timers wait exactly as long as they are told. A test can run it faster
/// (<see cref="SetScale"/>: at 10, a 90 s delay takes 9 s), set the date and time it reports (<see cref="SetDateTime"/>), or jump
/// ahead (<see cref="Advance"/>: everything due on the way fires in order). Timers armed on it (<see cref="TimerSet"/>,
/// <see cref="ClockTimer"/>) keep their virtual due time when the speed changes and are re-armed for it.
///
/// Monotonic time never goes backwards: <see cref="Reset"/> puts the speed back to 1 and the date back to the computer's, but
/// keeps any distance an <see cref="Advance"/> added to the monotonic count, so pending timers stay valid.
/// </summary>
public sealed class SlotClock
{
    public const double MinScale = 0.1, MaxScale = 1000;
    private static readonly long T0 = Stopwatch.GetTimestamp();
    private static readonly double ToMs = 1000.0 / Stopwatch.Frequency;

    /// <summary>virtual = VirtBase + (real - RealBase) * Scale; wall = DateTime.Now + (virtual - real) + WallShift.</summary>
    private sealed record State(double Scale, double RealBase, double VirtBase, double WallShiftMs, bool Plain);

    private static readonly State Initial = new(1, 0, 0, 0, true);
    private volatile State _s = Initial;
    private readonly object _gate = new();
    private readonly object _advanceGate = new();
    private readonly ConcurrentDictionary<IClockListener, byte> _listeners = new();
    private int _generation, _inflight;

    public SlotClock() => Sim = new SimClockAdapter(this);

    /// <summary>Monotonic real time of this process, in ms.</summary>
    public static double RealMs() => (Stopwatch.GetTimestamp() - T0) * ToMs;

    /// <summary>Monotonic virtual time, in ms: the same as <see cref="RealMs"/> until the clock is changed.</summary>
    public double NowMs()
    {
        var s = _s;
        return s.VirtBase + (RealMs() - s.RealBase) * s.Scale;
    }

    /// <summary>How many times faster than real time the clock runs (1 = real time).</summary>
    public double Scale => _s.Scale;

    /// <summary>True while the clock has never been changed (or was reset without an advance): it is exactly the computer's clock.</summary>
    public bool IsPlain => _s.Plain;

    /// <summary>Goes up on every change, so a timer can tell its real wait was computed under old settings.</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>The local date and time the program sees.</summary>
    public DateTime Now
    {
        get
        {
            var s = _s;
            if (s.Plain) return DateTime.Now;
            var real = RealMs();
            var virt = s.VirtBase + (real - s.RealBase) * s.Scale;
            return DateTime.Now.AddMilliseconds(virt - real + s.WallShiftMs);
        }
    }

    public DateTime UtcNow => IsPlain ? DateTime.UtcNow : Now.ToUniversalTime();

    /// <summary><see cref="Environment.TickCount64"/> as the program sees it: it runs at the clock's speed and includes any advance.</summary>
    public long TickCount64
    {
        get
        {
            var s = _s;
            if (s.Plain) return Environment.TickCount64;
            var real = RealMs();
            return Environment.TickCount64 + (long)(s.VirtBase + (real - s.RealBase) * s.Scale - real);
        }
    }

    /// <summary>Raised after every change (outside the lock).</summary>
    public event Action<SlotClock>? Changed;

    // ------------------------------------------------------------------ changes

    /// <summary>Run at <paramref name="scale"/> times real time (0.1-1000). Pending timers keep their virtual due time.</summary>
    public void SetScale(double scale)
    {
        if (double.IsNaN(scale) || scale < MinScale || scale > MaxScale) throw new ArgumentException($"The scale must be {MinScale} to {MaxScale}.");
        Apply((s, virt, real) => s with { Scale = scale, RealBase = real, VirtBase = virt });
    }

    /// <summary>Report this local date and time from now on (it then runs at the clock's speed). Timers aren't affected.</summary>
    public void SetDateTime(DateTime local)
    {
        if (local.Kind == DateTimeKind.Utc) local = local.ToLocalTime();
        Apply((s, virt, real) =>
        {
            var wallNow = DateTime.Now.AddMilliseconds(virt - real + s.WallShiftMs);
            return s with { RealBase = real, VirtBase = virt, WallShiftMs = s.WallShiftMs + (local - wallNow).TotalMilliseconds };
        });
    }

    /// <summary>Real time again: speed 1 and the computer's date and time. Monotonic time keeps any advance (it never goes back).</summary>
    public void Reset() => Apply((s, virt, real) => new State(1, real, virt, -(virt - real), virt == real));

    private void Apply(Func<State, double, double, State> change)
    {
        lock (_gate)
        {
            var s = _s;
            var real = RealMs();
            var virt = s.VirtBase + (real - s.RealBase) * s.Scale;
            var next = change(s, virt, real);
            var plain = next.Scale == 1 && next.VirtBase - next.RealBase == 0 && next.WallShiftMs == 0;
            _s = next with { Plain = plain };
            Interlocked.Increment(ref _generation);
        }
        foreach (var l in _listeners.Keys) l.ClockChanged();
        Changed?.Invoke(this);
    }

    /// <summary>Move virtual time (and the date) forward by <paramref name="ms"/> at once, without firing anything.</summary>
    private void Jump(double ms)
    {
        if (ms <= 0) return;
        Apply((s, virt, real) => s with { RealBase = real, VirtBase = virt + ms });
    }

    // ------------------------------------------------------------------ advance

    /// <summary>
    /// Jump <paramref name="ms"/> forward, firing everything that comes due on the way in due order: the clock moves to the next
    /// due time, that timer fires, <paramref name="settle"/> waits for the program to run it (and anything it posts), and so on, so
    /// a timer armed by an earlier one also fires if it falls inside the jump. Stops early after <paramref name="maxSteps"/> steps or
    /// <paramref name="budgetMs"/> of real time (an oscillator running for hours); the result says so.
    /// </summary>
    public ClockAdvanceResult Advance(double ms, Action? settle = null, int maxSteps = 100_000, int budgetMs = 30_000)
    {
        if (double.IsNaN(ms) || ms < 0) throw new ArgumentException("Advance by a positive number of milliseconds.");
        lock (_advanceGate)
        {
            var start = NowMs();
            var target = start + ms;
            var sw = Stopwatch.StartNew();
            int steps = 0, fired = 0;
            string? note = null;
            while (true)
            {
                double? next = null;
                foreach (var l in _listeners.Keys)
                    if (l.NextDueMs is { } d && (next == null || d < next)) next = d;
                if (next == null || next > target) break;
                if (steps >= maxSteps || sw.ElapsedMilliseconds > budgetMs)
                {
                    note = $"Stopped after {steps} timer steps ({sw.ElapsedMilliseconds} ms): timers keep coming due (an oscillator or a repeating timer). The clock was moved to the end anyway; what was due on the way and not fired fires now.";
                    break;
                }
                Jump(next.Value - NowMs());
                foreach (var l in _listeners.Keys)
                    if (l.NextDueMs is { } d && d <= NowMs() && l.FireDue()) fired++;
                WaitInflight();
                settle?.Invoke();
                steps++;
            }
            Jump(target - NowMs());
            WaitInflight();
            settle?.Invoke();
            return new ClockAdvanceResult(Math.Round(NowMs() - start), steps, fired, note != null, note);
        }
    }

    // Callbacks of ClockTimers fired by Advance run on the thread pool; wait (a while) for them before the next step.
    private void WaitInflight()
    {
        var sw = Stopwatch.StartNew();
        while (Volatile.Read(ref _inflight) > 0 && sw.ElapsedMilliseconds < 2000) Thread.Sleep(1);
    }

    internal void RunTracked(Action a)
    {
        Interlocked.Increment(ref _inflight);
        ThreadPool.UnsafeQueueUserWorkItem(static st =>
        {
            var (clock, act) = ((SlotClock, Action))st!;
            try { act(); }
            catch { /* the callbacks catch their own; a timer must never take the process down */ }
            finally { Interlocked.Decrement(ref clock._inflight); }
        }, (this, a));
    }

    internal void Register(IClockListener l) => _listeners.TryAdd(l, 0);
    internal void Unregister(IClockListener l) => _listeners.TryRemove(l, out _);

    /// <summary>Timers waiting on this clock right now (a diagnostic).</summary>
    public int PendingTimers => _listeners.Keys.Count(l => l.NextDueMs != null);

    // ------------------------------------------------------------------ services for runtimes

    /// <summary>A timer like <see cref="System.Threading.Timer"/> that follows this clock. Not armed until <see cref="ClockTimer.Change"/>.</summary>
    public ClockTimer CreateTimer(Action callback) => new(this, callback);

    /// <summary>Block for <paramref name="ms"/> of this clock's time (a plain <see cref="Thread.Sleep(int)"/> while the clock is the computer's).</summary>
    public void Sleep(int ms)
    {
        if (ms <= 0 || IsPlain) { Thread.Sleep(Math.Max(0, ms)); return; }
        using var done = new ManualResetEventSlim();
        using var t = CreateTimer(done.Set);
        t.Change(ms, Timeout.Infinite);
        done.Wait();
    }

    /// <summary>The simulators' timers (reply delays, timed messages) on this clock.</summary>
    public ISimClock Sim { get; }

    private sealed class SimClockAdapter(SlotClock clock) : ISimClock
    {
        public IDisposable After(int milliseconds, Action action)
        {
            ClockTimer? t = null;
            t = clock.CreateTimer(() => { try { action(); } catch { } finally { t?.Dispose(); } });
            t.Change(Math.Max(0, milliseconds), Timeout.Infinite);
            return t;
        }

        public IDisposable Every(int milliseconds, Action action)
        {
            var t = clock.CreateTimer(() => { try { action(); } catch { } });
            t.Change(Math.Max(10, milliseconds), Math.Max(10, milliseconds));
            return t;
        }
    }

    // ------------------------------------------------------------------ coverage

    /// <summary>The time sources that follow a slot's clock, in words (get_clock reports them).</summary>
    public static readonly IReadOnlyList<string> Follows =
    [
        "SIMPL Windows and compiled SIMPL Windows logic timers: Delay, One Shot (all kinds), Pulse Stretcher, Debounce, Oscillator, Stepper steps, ramps and the analog rate limiter, and every other symbol timer (one timer service per slot)",
        "SIMPL Windows Clock Driver (time of day)",
        "SIMPL+ WAIT (including PAUSEWAIT/RESUMEWAIT/RETIMEWAIT), Delay, Pulse, GetTicks, and the date and time functions (Time, Date, Day, Month, GetHourNum, GetDateNum, GetYearNum, GetDayOfWeekNum, GetHSeconds...) when called from the slot's module code",
        "SIMPL# CTimer, CrestronEnvironment.GetLocalTime, GetTickCount, TickCount and Sleep, CrestronThread.Thread.Sleep",
        "Device simulators: reply delays and timed (unsolicited) messages",
    ];

    /// <summary>The time sources that don't follow it.</summary>
    public static readonly IReadOnlyList<string> DoesNotFollow =
    [
        "Plain .NET calls in a SIMPL# program or library: DateTime.Now/UtcNow, Stopwatch, Environment.TickCount, Thread.Sleep, Task.Delay, System.Threading.Timer, System.Timers.Timer",
        "SIMPL+ date and time functions called outside module code (no current module), which use the computer's clock",
        "Network and socket timeouts, SSH keep-alives, reconnect waits and OpenVP's own timers (NVRAM save batching, start-up turn timeouts)",
        "Schedules (they run on the processor's real clock) and recordings/replays (real time)",
    ];
}

/// <summary>
/// A timer with the shape of <see cref="System.Threading.Timer"/> (<see cref="Change"/>, <see cref="Dispose"/>) that waits on a
/// <see cref="SlotClock"/>: its due time is a virtual millisecond, and a real OS timer is set for it at the clock's speed. While the
/// clock is plain it waits exactly as long as a System.Threading.Timer would. The callback runs on a thread-pool thread.
/// </summary>
public sealed class ClockTimer : IDisposable, IClockListener
{
    private readonly SlotClock _clock;
    private readonly Action _callback;
    private readonly object _gate = new();
    private Timer? _real;
    private double _due = double.NaN;
    private long _period = -1;
    private int _armedGeneration;
    private bool _disposed;

    internal ClockTimer(SlotClock clock, Action callback)
    {
        _clock = clock;
        _callback = callback;
    }

    /// <summary>Arm for <paramref name="dueMs"/> of clock time, then every <paramref name="periodMs"/> (≤ 0 or Infinite: once). A negative due time disarms it.</summary>
    public void Change(long dueMs, long periodMs)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (dueMs < 0) { Disarm(); return; }
            _period = periodMs > 0 ? periodMs : -1;
            _due = _clock.NowMs() + dueMs;
            _armedGeneration = _clock.Generation;
            SetReal((long)Math.Ceiling(dueMs / _clock.Scale));
            _clock.Register(this);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _due = double.NaN;
            _real?.Dispose();
            _real = null;
        }
        _clock.Unregister(this);
    }

    private void SetReal(long wait)
    {
        _real ??= new Timer(static s => ((ClockTimer)s!).OnReal(), this, Timeout.Infinite, Timeout.Infinite);
        _real.Change(Math.Clamp(wait, 0, 4_294_967_294), Timeout.Infinite);
    }

    private void Rearm() => SetReal((long)Math.Ceiling(Math.Max(0, _due - _clock.NowMs()) / _clock.Scale));

    private void Disarm()
    {
        _due = double.NaN;
        _real?.Change(Timeout.Infinite, Timeout.Infinite);
        _clock.Unregister(this);
    }

    private void OnReal()
    {
        lock (_gate)
        {
            if (_disposed || double.IsNaN(_due)) return;
            // Armed under the same clock settings: the OS timer's wait was right, fire (as a System.Threading.Timer would).
            // Otherwise check the virtual time and wait on if this wake was set for an earlier speed.
            // (Advance may also have fired it meanwhile, and moved a repeating one on: then it isn't due yet either.)
            if ((_armedGeneration != _clock.Generation || !_clock.IsPlain) && _clock.NowMs() < _due - 0.5) { _armedGeneration = _clock.Generation; Rearm(); return; }
            Next();
        }
        _callback();
    }

    /// <summary>Under the lock: the timer fired now; set up the next period or disarm.</summary>
    private void Next()
    {
        if (_period > 0)
        {
            var now = _clock.NowMs();
            _due += _period;
            if (_due < now) _due = now + _period;
            _armedGeneration = _clock.Generation;
            Rearm();
        }
        else Disarm();
    }

    double? IClockListener.NextDueMs { get { lock (_gate) return double.IsNaN(_due) ? null : _due; } }

    void IClockListener.ClockChanged()
    {
        lock (_gate)
        {
            if (_disposed || double.IsNaN(_due)) return;
            _armedGeneration = _clock.Generation;
            Rearm();
        }
    }

    bool IClockListener.FireDue()
    {
        lock (_gate)
        {
            if (_disposed || double.IsNaN(_due) || _due > _clock.NowMs()) return false;
            Next();
        }
        _clock.RunTracked(_callback);
        return true;
    }
}
