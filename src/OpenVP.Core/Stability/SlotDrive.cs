using OpenVP.Core.Fuzzing;

namespace OpenVP.Core.Stability;

/// <summary>Something that went wrong during a long test. The same thing again only counts up.</summary>
/// <param name="Kind">As in <see cref="FuzzViolation"/>: exception, stopped, oscillation, backlog or rule.</param>
/// <param name="AtMs">When it was first seen, in ms of the program's time since the start.</param>
/// <param name="After">What was done just before.</param>
public sealed record SlotFault(string Kind, string Message, long AtMs, string? After, int Count = 1);

/// <summary>
/// Drives an <see cref="IsolatedSlot"/> for a long time. Random testing stops at the first fault; this notes it and goes on, as long as there is a program
/// left to test. The caller says what happens when, on the program's clock. Use it from one thread, not the slot's.
/// </summary>
internal sealed class SlotDrive(IsolatedSlot held, IReadOnlyList<FuzzRule> rules, FuzzLimits limits, CancellationToken cancel) : IDisposable
{
    /// <summary>After this many faults more of them say nothing new.</summary>
    public const int MaxFaults = 200;
    private const int ChunkMs = 30_000; // short enough that a stop is heard, and that every timer in it gets its turn

    private readonly List<FuzzRule> _rules = rules.ToList();
    private readonly Dictionary<string, SlotFault> _faults = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notes = new(StringComparer.Ordinal);
    private RuleChecker? _checker;
    private ActionPlayer _player = null!;
    private double _began;
    private string? _last;
    private int _count;

    public ProgramSlot Slot => held.Slot;
    /// <summary>What went wrong, the first first.</summary>
    public IReadOnlyList<SlotFault> Faults => _faults.Values.OrderBy(f => f.AtMs).ToList();
    public IEnumerable<string> Notes => _notes;
    /// <summary>Ms of the program's time since <see cref="Start"/> was done.</summary>
    public double Now => Slot.Clock.NowMs() - _began;
    /// <summary>Why there is no point in going on (the program stopped or hangs, or everything goes wrong), or null.</summary>
    public string? Over { get; private set; }
    /// <summary>The longest the program took to get to new work after something was done to it, in ms of its time, and what that was. Reset it at will.</summary>
    public (int Ms, string? After) Slowest { get; set; }
    /// <summary>The longest its event queue was when looked at.</summary>
    public int LongestQueue { get; set; }

    /// <summary>The program starts afresh with its panels connected, and gets time to warm up.</summary>
    /// <param name="panels">How many panels at least; more than the program has IP IDs share them.</param>
    public void Start(int panels = 0)
    {
        held.Reset(() => Listen());
        var ids = PanelIds();
        foreach (var d in ids) TestPanel.Set(Slot, d, true);
        for (var i = ids.Count; i < panels && ids.Count > 0; i++) Slot.FindDevice(ids[i % ids.Count])?.AttachConnection(new DeviceConnection(TestPanel.Transport));
        _began = Slot.Clock.NowMs();
        _last = "the start";
        Pass(FuzzRunner.WarmUpMs);
        held.RequireSimulators();
        if (Over == null) _checker!.StartJudging();
        _began = Slot.Clock.NowMs();
    }

    public IReadOnlyList<uint> PanelIds() => Slot.Devices.Where(d => d.Type != "EISC" && !d.UsesComponents).Select(d => d.IpId).Order().ToList();

    private void Listen()
    {
        _checker?.Dispose();
        _checker = new RuleChecker(Slot, _rules, limits);
        _player = new ActionPlayer(Slot, _checker, limits, held.Interrupted);
    }

    /// <summary>Does it now; a button stays down until <see cref="LetGo"/>.</summary>
    public void Do(TestAction a)
    {
        cancel.ThrowIfCancellationRequested();
        if (Over != null) return;
        _last = (a with { AfterMs = 0 }).Describe;
        Took(_player.Begin(a));
        Answer();
    }

    public void LetGo(string button)
    {
        if (Over != null) return;
        _last = $"Let go of {button}";
        Took(_player.LetGo(button));
        Answer();
    }

    private void Answer()
    {
        if (Over != null) return;
        var after = _last;
        LongestQueue = Math.Max(LongestQueue, QueueNow());
        var v = _player.Answer(out var ms);
        if (ms > Slowest.Ms) Slowest = (ms, after);
        Took(v);
    }

    private int QueueNow() => Slot.Dispatcher.GetSnapshot().QueueLength + (Slot.Metrics.Callbacks?.GetSnapshot().QueueLength ?? 0);

    /// <summary>Lets the program's time go on until this moment (see <see cref="Now"/>), firing what comes due.</summary>
    public void PassUntil(double at) { while (Over == null && at - Now >= 1) Pass((int)Math.Min(ChunkMs, at - Now)); }

    private void Pass(int ms)
    {
        cancel.ThrowIfCancellationRequested();
        if (held.Interrupted() is { } why) throw new OperationCanceledException(why);
        // After a fault the rest of the time still has to pass.
        var until = Slot.Clock.NowMs() + ms;
        while (Over == null && until - Slot.Clock.NowMs() is >= 1 and var left) { var v = _player.Wait((int)left); Took(v); if (v == null) break; }
        LongestQueue = Math.Max(LongestQueue, QueueNow());
    }

    private void Took(FuzzViolation? v)
    {
        foreach (var n in _player.Notes) if (_notes.Count < 20) _notes.Add(n);
        if (v == null) return;
        _faults[v.Key] = _faults.TryGetValue(v.Key, out var f) ? f with { Count = f.Count + 1 } : new(v.Kind, v.Message, Math.Max(0, (long)Now), _last);
        if (v.Kind == "stopped") Over = "The program stopped.";
        else if (v.Kind == "backlog") Over = "The program hung.";
        else if (++_count >= MaxFaults) Over = "Too much went wrong to go on.";
        if (Over != null) return;
        // The rest of the time is judged afresh. A broken rule has said what it had to say.
        if (v.Kind == "rule") _rules.RemoveAll(r => "rule " + r.Text == v.Key);
        Listen();
        _checker!.StartJudging();
    }

    public void Dispose() => _checker?.Dispose();
}
