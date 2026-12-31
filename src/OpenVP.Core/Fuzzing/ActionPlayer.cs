using System.Diagnostics;

namespace OpenVP.Core.Fuzzing;

/// <summary>
/// Does <see cref="TestAction"/>s to a slot and asks a <see cref="RuleChecker"/> after each. Waiting is a jump of the slot's clock with its timers fired in
/// order, so hours pass in seconds. Open an <see cref="IsolatedSlot"/> first: this presses whatever it is told to. Use it from one thread, not the slot's.
/// </summary>
public sealed class ActionPlayer(ProgramSlot slot, RuleChecker checker, FuzzLimits? limits = null, Func<string?>? interrupted = null)
{
    private readonly FuzzLimits _limits = limits ?? new();
    private readonly List<string> _notes = new();

    public IReadOnlyList<string> Notes => _notes;

    /// <summary>One action and the wait after it. Returns what broke, or null.</summary>
    /// <exception cref="OperationCanceledException">The test may not go on.</exception>
    public FuzzViolation? Play(TestAction a)
    {
        if (interrupted?.Invoke() is { } why) throw new OperationCanceledException(why);
        checker.NextAction();
        if (a.Kind == ActionKind.Press)
        {
            Force(a.Target, SigValue.True);
            FuzzViolation? held;
            try { held = Done(); held ??= Wait(a.HoldMs); }
            finally { slot.ForceSignal(a.Target, SigValue.False); }
            if (held != null) return held with { WhileHeld = true };
        }
        else Do(a);
        return Done() ?? Wait(a.AfterMs) ?? Backlog();
    }

    /// <summary>Begins an action without waiting after it, for a caller that keeps the time itself. A press goes down and stays down until <see cref="LetGo"/>,
    /// so the presses of several panels can overlap.</summary>
    /// <exception cref="OperationCanceledException">The test may not go on.</exception>
    public FuzzViolation? Begin(TestAction a)
    {
        if (interrupted?.Invoke() is { } why) throw new OperationCanceledException(why);
        checker.NextAction();
        if (a.Kind == ActionKind.Press) Force(a.Target, SigValue.True); else Do(a);
        return Done();
    }

    public FuzzViolation? LetGo(string button)
    {
        checker.NextAction();
        Force(button, SigValue.False);
        return Done();
    }

    /// <summary>How long the program takes until it gets to new work, in ms of its time: 0 when it does at once. What someone at a panel would wait.</summary>
    /// <returns>A violation when it takes longer than <see cref="FuzzLimits.BacklogSeconds"/>, or when something broke meanwhile.</returns>
    public FuzzViolation? Answer(out int ms)
    {
        ms = 0;
        var from = slot.Clock.NowMs();
        if (Ping(20)) return null;
        // Real work first gets real time. After that it is a pause of the program's own, which only ends when its time goes on.
        var free = Ping(500);
        while (!free && slot.Clock.NowMs() - from < _limits.BacklogSeconds * 1000)
        {
            if (Wait(100) is { } v) return v;
            free = Ping(100);
        }
        ms = (int)(slot.Clock.NowMs() - from);
        return free ? null : Stuck();
    }

    private void Do(TestAction a)
    {
        switch (a.Kind)
        {
            case ActionKind.Level: Force(a.Target, PanelControls.ParseValue(SigKind.Analog, a.Value)); break;
            case ActionKind.Text: Force(a.Target, a.Value ?? ""); break;
            case ActionKind.Reply:
            case ActionKind.BadReply:
                if (slot.Io.Ports.Find(a.Target)?.ToProgramRx(SimText.Unescape(a.Value ?? ""), TrafficOrigin.TestSuite) != true) Note($"The program closed {a.Target}, so nothing could be sent on it.");
                break;
            case ActionKind.Fault: Fault(a); break;
            case ActionKind.Link: TestPanel.Set(slot, Convert.ToUInt32(a.Target, 16), a.Value == "online"); break;
            case ActionKind.Wait: break;
            default: throw new ArgumentException($"\"{a.Kind}\" isn't a kind of action.");
        }
    }

    /// <summary>The fault an action stands for, as the simulators know it.</summary>
    internal static SimFault FaultOf(TestAction a) => a.Value switch
    {
        SimFaultSet.Delay => new(SimFaultSet.Delay, DelayMs: 3000),
        SimFaultSet.Drop => new(SimFaultSet.Drop, Percent: 50, Seed: a.Seed),
        SimFaultSet.Garbage => new(SimFaultSet.Garbage, Seed: a.Seed, Mode: "corrupt"),
        var kind => new(kind ?? "")
    };

    private void Fault(TestAction a)
    {
        if (slot.Io.Simulators.Find(a.Target) is not { } sim) { Note($"There is no simulator {a.Target} any more."); return; }
        if (a.Value == "clear") sim.Faults.Clear();
        else if (a.Value == SimFaultSet.Disconnect) sim.DisconnectClients();
        else sim.Faults.Inject(FaultOf(a));
    }

    private void Force(string signal, object value) { if (!slot.ForceSignal(signal, value)) Note($"The program has no {signal} now."); }

    private void Note(string n) { if (_notes.Count < 20 && !_notes.Contains(n)) _notes.Add(n); }

    private FuzzViolation? Done()
    {
        checker.ActionDone();
        Settle(true);
        return Own(checker.Observe());
    }

    /// <summary>A program that fails ends in Error. One that is stopped, unloaded or on its way back up without that was stopped by somebody: that ends the test and is no fault of the program.</summary>
    private FuzzViolation? Own(FuzzViolation? v) =>
        v is { Kind: "stopped" } && slot.State != SlotState.Error ? throw new OperationCanceledException(interrupted?.Invoke() ?? "Someone stopped the program.") : v;

    /// <summary>Lets this much of the program's time pass, firing what comes due, and looks after each timer.</summary>
    public FuzzViolation? Wait(int ms)
    {
        if (ms <= 0) return null;
        FuzzViolation? found = null;
        var r = slot.Clock.Advance(ms, () => { if (found == null) { Settle(false); found = checker.Observe(); } }, budgetMs: 5000);
        if (r.Truncated) Note("The program has timers that come due so often that not all of them could be fired while time was moved forward.");
        return Own(found);
    }

    /// <summary>The program has to get through its work: an event that never ends, or more and more waiting, is a failure.</summary>
    private FuzzViolation? Backlog()
    {
        if (Ping(100)) return null;
        for (var i = 0; i < _limits.BacklogSeconds; i++) // it may be in a pause of its own, which only ends when time goes on
        {
            if (Wait(1000) is { } v) return v;
            if (Ping(300)) return null;
        }
        return Stuck();
    }

    private FuzzViolation Stuck()
    {
        var s = slot.Dispatcher.GetSnapshot();
        return new("backlog", "backlog", $"The program doesn't get through its work: after {_limits.BacklogSeconds} s it is still in {s.CurrentLabel ?? "an event"} and {s.QueueLength} more {(s.QueueLength == 1 ? "event is" : "events are")} waiting.", _limits.BacklogSeconds * 1000);
    }

    /// <summary>Whether the slot's thread gets to a new event within this real time.</summary>
    private bool Ping(int ms)
    {
        var reached = new ManualResetEventSlim(); // not disposed: the slot may still set it after this gave up
        slot.Dispatcher.Post(reached.Set, "automatic test");
        return reached.Wait(ms);
    }

    /// <summary>Waits until nothing changes any more: real time, a few ms, more when the program talks over sockets (those run beside the clock).</summary>
    private void Settle(bool thorough)
    {
        var sockets = slot.Io.Sockets.All.Any(s => s.Closed == null);
        var sw = Stopwatch.StartNew();
        var before = (checker.Changes, TrafficMarks.Current);
        while (Ping(thorough ? 100 : 20) && sw.ElapsedMilliseconds < 250)
        {
            if (sockets) Thread.Sleep(4); else if (thorough) Thread.Sleep(1);
            if (!Ping(20)) return;
            var now = (checker.Changes, TrafficMarks.Current);
            if (now == before) return;
            before = now;
        }
    }
}
