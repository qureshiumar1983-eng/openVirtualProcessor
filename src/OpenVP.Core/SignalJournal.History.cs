namespace OpenVP.Core;

/// <summary>A signal's value at an earlier point. <see cref="Known"/> is false when it changed later and nothing says what it was before.</summary>
public sealed record PastValue(string Signal, SigKind Kind, object? Then, object Now, bool Known, bool Differs);

/// <summary>
/// Looking back: what every signal was just after a recorded change. The debugger window's Back does this from the changes it has seen itself; this is
/// the same for a caller without a window. Values are kept from when recording started, and a change that drops out of the journal moves
/// into them, so nothing has to be guessed.
/// </summary>
public sealed partial class SignalJournal
{
    private readonly Dictionary<string, object> _base = new(StringComparer.Ordinal); // values just before _baseSeq
    private long _baseSeq = 1;
    private int _generation = -1;

    /// <summary>The earliest point <see cref="ValuesAt"/> can show: the state just before the first change it still has.</summary>
    public long EarliestPoint { get { lock (_gate) return FirstUsable() - 1; } }

    private long FirstUsable() => _count == 0 ? _next : Math.Max(_baseSeq, _ring[(_head - _count + Capacity) % Capacity]!.Seq);

    // Recording just started (the trace is already coming in): keep every value, except of what has changed since, whose old value is gone.
    private void KeepStartValues()
    {
        int generation;
        lock (_gate) { _base.Clear(); _baseSeq = StartedAtSeq; generation = _generation = _slot.Generation; }
        IReadOnlyList<SignalInfo> now;
        try { now = _slot.Runtime?.GetSignals() ?? Array.Empty<SignalInfo>(); }
        catch { return; } // a program that can't list its signals: earlier values are reported as unknown
        lock (_gate)
        {
            if (_generation != generation || _baseSeq != StartedAtSeq) return;
            var changed = new HashSet<string>(Entries().Where(e => e.Seq >= _baseSeq).Select(e => e.Event.Signal), StringComparer.Ordinal);
            foreach (var s in now) if (!changed.Contains(s.Name)) _base[s.Name] = s.Value;
        }
    }

    // Before a change goes into the ring. Held under _gate.
    private void KeepHistory()
    {
        if (_slot.Generation is var g && g != _generation) { _generation = g; _base.Clear(); _baseSeq = _next; } // another program: its signals start here
        if (_count == Capacity && _ring[_head] is { } dropped && dropped.Seq >= _baseSeq) _base[dropped.Event.Signal] = dropped.Event.Value;
    }

    private IEnumerable<JournalEntry> Entries()
    {
        for (var i = 0; i < _count; i++) yield return _ring[(_head - _count + i + Capacity) % Capacity]!;
    }

    /// <summary>
    /// Every signal as it was just after change <paramref name="seq"/> (<see cref="EarliestPoint"/>: before the first change). Null when that is before
    /// what is kept, or belongs to a program that is no longer loaded. A signal that never changed while recording has the value it has now.
    /// </summary>
    public IReadOnlyList<PastValue>? ValuesAt(long seq)
    {
        // Now first, then the journal: a change that lands in between is in the journal, so it counts as later.
        var now = _slot.Runtime?.GetSignals() ?? Array.Empty<SignalInfo>();
        Dictionary<string, object> then;
        var later = new Dictionary<string, object>(StringComparer.Ordinal);
        lock (_gate)
        {
            if (_slot.Generation != _generation || seq < FirstUsable() - 1 || seq >= _next) return null;
            then = new(_base, StringComparer.Ordinal);
            foreach (var e in Entries())
            {
                if (e.Seq < _baseSeq) continue;
                if (e.Seq <= seq) then[e.Event.Signal] = e.Event.Value; else later[e.Event.Signal] = e.Event.Value;
            }
        }
        return now.Select(s =>
        {
            var current = later.GetValueOrDefault(s.Name, s.Value);
            if (then.TryGetValue(s.Name, out var v)) return new PastValue(s.Name, s.Kind, v, current, true, !SigValue.AreEqual(SigValue.Coerce(s.Kind, v), SigValue.Coerce(s.Kind, current)));
            return later.ContainsKey(s.Name) ? new PastValue(s.Name, s.Kind, null, current, false, true) : new PastValue(s.Name, s.Kind, current, current, true, false);
        }).ToList();
    }
}
