using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Workarounds;

/// <summary>
/// Keeps a few signals of one slot at a value: whenever the program sets one to something else it is put back, just after the change. What the program wanted
/// is remembered, and that is what the signal gets when the hold ends. A program that keeps fighting is left alone after a while. The slot is only
/// listened to while there is a hold, and nothing is set on the slot's own thread.
/// </summary>
internal sealed partial class SignalHold : IDisposable
{
    public const int MaxFixes = 20;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private sealed class Item(string name, string text)
    {
        public string Name = name;   // as the program spells it, once it is known
        public readonly string Text = text;
        public SigKind Kind;
        public object? Held, Program;
        public string? Problem;
        public int Fixes;
        public DateTimeOffset Since;
        public bool GaveUp;
    }

    private readonly ProgramSlot _slot;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Item[] _items;
    private readonly object _gate = new();
    private readonly object _setting = new();   // one change at a time, so a late one can't undo the release; taken before _gate
    private IDisposable? _sub;
    private bool _over;

    public SignalHold(ProgramSlot slot, IEnumerable<(string Signal, string Value)> signals, Func<DateTimeOffset> clock)
    {
        _slot = slot; _clock = clock;
        _items = signals.Select(s => new Item(s.Signal, s.Value)).ToArray();
    }

    [GeneratedRegex(@"^IPID[0-9A-F]{2}\.(in|out)\.(?<k>[da])[1-9]\d{0,4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Join();

    /// <summary>The signal as the program spells it with the value it would get, or why it can't be held.</summary>
    public static (string Name, SigKind Kind, object? Value, string? Problem) Find(IReadOnlyList<SignalInfo> signals, string name, string text)
    {
        SigKind kind;
        if (signals.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } s) { name = s.Name; kind = s.Kind; }
        else if (Join().Match(name) is { Success: true } m) kind = m.Groups["k"].Value is "d" or "D" ? SigKind.Digital : SigKind.Analog; // a join the program hasn't used yet
        else return (name, default, null, $"The program has no signal {name}.");
        if (kind == SigKind.Serial) return (name, kind, null, $"{name} carries text. Only digital and analog signals can be held.");
        return SignalValues.TryParse(kind, text, out var v, out var error) ? (name, kind, v, null) : (name, kind, null, $"{name}: {error}");
    }

    /// <summary>What isn't held as it should be, in sentences.</summary>
    public IReadOnlyList<string> Problems { get { lock (_gate) return _items.Where(i => i.Problem != null).Select(i => i.Problem!).ToList(); } }

    /// <summary>Starts holding, or starts again after the program was loaded or restarted. Does nothing while the program isn't running.</summary>
    public void Apply() => ThreadPool.UnsafeQueueUserWorkItem(_ => { try { ApplyNow(); } catch (Exception e) { _slot.Log("Warning", $"A held signal couldn't be set: {e.Message}"); } }, null);

    private void ApplyNow()
    {
        if (_slot.State != SlotState.Running || _slot.Runtime is not { } rt) return;
        var signals = rt.GetSignals();
        lock (_gate)
        {
            if (_over) return;
            _sub?.Dispose();
            foreach (var i in _items)
            {
                var (name, kind, value, problem) = Find(signals, i.Name, i.Text);
                i.Name = name; i.Kind = kind; i.Held = value; i.Problem = problem; i.Fixes = 0; i.GaveUp = false;
                // Already at the held value: the program set it, or this did while the program started; then what it wanted is known.
                var now = signals.FirstOrDefault(s => s.Name == name)?.Value;
                i.Program = value != null && now != null && SignalValues.Format(now) == SignalValues.Format(value) ? i.Program ?? now : now;
            }
            _sub = _slot.Hub.Subscribe(_items.Where(i => i.Held != null).Select(i => i.Name), Seen);
        }
        foreach (var i in _items) Hold(i);
    }

    /// <summary>Another program was loaded: what the old one wanted counts for nothing.</summary>
    public void Loading() { lock (_gate) foreach (var i in _items) i.Program = null; }

    // On the slot's thread: only look and remember.
    private void Seen(TraceEvent e)
    {
        lock (_gate)
        {
            if (_over) return;
            var i = _items.FirstOrDefault(x => x.Name.Equals(e.Signal, StringComparison.OrdinalIgnoreCase));
            if (i?.Held == null || SignalValues.Format(e.Value) == SignalValues.Format(i.Held)) return;
            i.Program = e.Value;
            if (i.GaveUp) return;
            var now = _clock();
            if (now - i.Since > Window || now < i.Since) { i.Since = now; i.Fixes = 0; }
            if (++i.Fixes > MaxFixes)
            {
                i.GaveUp = true;
                i.Problem = $"The program keeps changing {i.Name}, so it isn't held any more.";
                return;
            }
            ThreadPool.UnsafeQueueUserWorkItem(_ => Hold(i), null);
        }
    }

    private void Hold(Item i)
    {
        lock (_setting)
        {
            lock (_gate) if (_over || i.GaveUp) return;
            Set(i, i.Held);
        }
    }

    private void Set(Item i, object? value)
    {
        if (value == null) return;
        try
        {
            if (!_slot.ForceSignal(i.Name, SignalValues.ForRuntime(value))) lock (_gate) i.Problem ??= $"{i.Name} couldn't be set.";
        }
        catch (Exception e) { lock (_gate) i.Problem ??= $"{i.Name} couldn't be set: {e.Message}"; }
    }

    /// <summary>Ends the hold and gives each signal the value the program wanted.</summary>
    public void Release()
    {
        Stop();
        if (_slot.State != SlotState.Running) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ => { lock (_setting) foreach (var i in _items) if (i.Held != null && !i.GaveUp) Set(i, i.Program ?? (i.Kind == SigKind.Digital ? false : (ushort)0)); }, null);
    }

    private void Stop()
    {
        IDisposable? sub;
        lock (_gate) { if (_over) return; _over = true; sub = _sub; _sub = null; }
        sub?.Dispose();
    }

    /// <summary>Stops without touching the signals.</summary>
    public void Dispose() => Stop();
}
