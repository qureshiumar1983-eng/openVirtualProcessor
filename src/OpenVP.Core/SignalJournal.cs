namespace OpenVP.Core;

/// <summary>A traced change with its place in the journal.</summary>
public sealed record JournalEntry(long Seq, TraceEvent Event);

/// <summary>
/// The signal changes of one slot, numbered, for "what changed since my mark?" (the MCP tools use it). It listens to the slot's trace
/// stream only while it is wanted: <see cref="Touch"/> starts it, and it stops by itself once nobody has asked for <see cref="IdleTimeout"/>,
/// so a slot nobody is testing pays nothing. Keeps the last <see cref="Capacity"/> changes.
/// </summary>
public sealed partial class SignalJournal : IDisposable
{
    public const int Capacity = 20_000;
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);

    private readonly ProgramSlot _slot;
    private readonly object _gate = new();
    private readonly JournalEntry?[] _ring = new JournalEntry?[Capacity];
    private int _head, _count;
    private long _next = 1;
    private bool _on;
    private DateTimeOffset _lastUsed;

    public SignalJournal(ProgramSlot slot) => _slot = slot;

    /// <summary>True while the journal is listening.</summary>
    public bool Recording { get { lock (_gate) return _on; } }

    /// <summary>When it started listening (this time round), or null.</summary>
    public DateTimeOffset? Since { get; private set; }

    /// <summary>The number of the first change of the current recording: a mark below it was taken before the journal last (re)started, so changes in between weren't seen.</summary>
    public long StartedAtSeq { get; private set; } = 1;

    /// <summary>The number the next change will get: a mark. Changes with this number or higher happened after the mark was taken.</summary>
    public long Mark { get { lock (_gate) return _next; } }

    /// <summary>The oldest number still kept (older changes have been dropped), or <see cref="Mark"/> when empty.</summary>
    public long Oldest { get { lock (_gate) return _count == 0 ? _next : _ring[(_head - _count + Capacity) % Capacity]!.Seq; } }

    /// <summary>Start listening if not already, and keep listening for another <see cref="IdleTimeout"/>. Returns true if it just started.</summary>
    public bool Touch()
    {
        lock (_gate)
        {
            _lastUsed = DateTimeOffset.UtcNow;
            if (_on) return false;
            _on = true;
            Since = DateTimeOffset.Now;
            StartedAtSeq = _next;
        }
        _slot.Traced += OnTrace;
        KeepStartValues();
        return true;
    }

    public void Stop()
    {
        lock (_gate) { if (!_on) return; _on = false; }
        _slot.Traced -= OnTrace;
    }

    private void OnTrace(TraceEvent e)
    {
        bool idle;
        lock (_gate)
        {
            KeepHistory();
            _ring[_head] = new JournalEntry(_next++, e);
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
            idle = DateTimeOffset.UtcNow - _lastUsed > IdleTimeout;
        }
        if (idle) Stop();
    }

    /// <summary>Changes from <paramref name="fromSeq"/> on (all kept when null), oldest first.</summary>
    public IReadOnlyList<JournalEntry> Read(long? fromSeq = null)
    {
        lock (_gate)
        {
            var list = new List<JournalEntry>();
            // The numbers have no gaps, so the first one wanted is found without looking at the rest.
            var first = fromSeq is { } from ? (int)Math.Clamp(from - (_next - _count), 0, _count) : 0;
            for (var i = first; i < _count; i++) list.Add(_ring[(_head - _count + i + Capacity) % Capacity]!);
            return list;
        }
    }

    public void Dispose() => Stop();
}

/// <summary>A named copy of every signal's value at one moment.</summary>
public sealed record SignalCheckpoint(string Name, DateTimeOffset Taken, string Program, IReadOnlyDictionary<string, object> Values);

/// <summary>The difference between two sets of signal values.</summary>
public sealed record StateDiff(IReadOnlyList<(string Signal, object? Before, object? After)> Changed,
    IReadOnlyList<(string Signal, object? Value)> Appeared, IReadOnlyList<(string Signal, object? Value)> Disappeared);

/// <summary>Named checkpoints of one slot's signal values, kept in memory (not saved), at most <see cref="MaxPerSlot"/>; the oldest goes first.</summary>
public sealed class SignalCheckpoints
{
    public const int MaxPerSlot = 20;
    private readonly List<SignalCheckpoint> _list = new();
    private readonly object _gate = new();

    public SignalCheckpoint Save(string name, string program, IReadOnlyDictionary<string, object> values)
    {
        var cp = new SignalCheckpoint(name, DateTimeOffset.Now, program, new Dictionary<string, object>(values, StringComparer.Ordinal));
        lock (_gate)
        {
            _list.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            _list.Add(cp);
            while (_list.Count > MaxPerSlot) _list.RemoveAt(0);
        }
        return cp;
    }

    public SignalCheckpoint? Get(string name) { lock (_gate) return _list.LastOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); }
    public bool Delete(string name) { lock (_gate) return _list.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) > 0; }
    public IReadOnlyList<SignalCheckpoint> List() { lock (_gate) return _list.ToList(); }

    public static StateDiff Diff(IReadOnlyDictionary<string, object> before, IReadOnlyDictionary<string, object> after)
    {
        var changed = new List<(string, object?, object?)>();
        var appeared = new List<(string, object?)>();
        foreach (var (k, v) in after.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!before.TryGetValue(k, out var old)) appeared.Add((k, v));
            else if (!SigValue.AreEqual(old, v)) changed.Add((k, old, v));
        }
        var gone = before.Where(kv => !after.ContainsKey(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, (object?)kv.Value)).ToList();
        return new StateDiff(changed, appeared, gone);
    }
}
