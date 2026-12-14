using System.Runtime.CompilerServices;

namespace OpenVP.Core;

/// <summary>What happened to one signal while coverage was on.</summary>
/// <param name="Writes">Times the signal was written (a trace event), changed or not.</param>
/// <param name="Changes">Times its value actually changed.</param>
/// <param name="Distinct">Analog and serial: how many different values it changed to, up to <see cref="SlotCoverage.MaxDistinct"/>.</param>
public sealed record SignalStat(string Name, SigKind Kind, int Writes, int Changes, bool WentHigh, bool WentLow, int Distinct, bool DistinctCapped,
    DateTimeOffset? FirstChange, DateTimeOffset? LastChange);

/// <summary>What one logic symbol's outputs did while coverage was on (from the trace's <see cref="TraceEvent.Symbol"/>).</summary>
public sealed record SymbolStat(string Id, int OutputWrites, int OutputChanges);

/// <summary>A copy of a coverage session's counters, taken under its lock.</summary>
/// <param name="Joins">What happened on each device join while coverage was on (panel presses and values in, feedback out), from every
/// source: connected panels, MCP, test suites, the debugger. Null from callers that don't record it.</param>
public sealed record CoverageSnapshot(bool Running, DateTimeOffset? Started, DateTimeOffset? Stopped, bool Reloaded, long Events,
    IReadOnlyDictionary<string, SignalStat> Signals, IReadOnlyDictionary<string, SymbolStat> Symbols, IReadOnlyList<DeviceJoinStat>? Joins = null);

/// <summary>One device join while coverage was on. <see cref="FromDevice"/> true: input to the program (a press, level or text from a panel);
/// false: feedback the program sent. <see cref="Changes"/> counts changes of value; <see cref="WentHigh"/> is for digitals.</summary>
public sealed record DeviceJoinStat(uint IpId, JoinKey Key, bool FromDevice, int Changes, bool WentHigh, bool WentLow, DateTimeOffset? First, DateTimeOffset? Last);

/// <summary>
/// A coverage session for one slot: from <see cref="Start"/> on it records, per signal, whether and how often it changed, whether a digital
/// went both high and low, how many different values an analog or serial took, and when it first and last changed; and per logic symbol,
/// whether its outputs changed. It listens to <see cref="ProgramSlot.Traced"/>, so a slot with coverage off pays nothing, and a slot with
/// it on pays what an open debugger does plus one dictionary lookup per change. It also listens to every device of the slot
/// (<see cref="JoinDevice.InputObserved"/>, <see cref="JoinDevice.FeedbackChanged"/>), so panel UI coverage counts touches from any source.
/// <see cref="CoverageReport"/> turns it into the report.
/// </summary>
public sealed class SlotCoverage
{
    /// <summary>Different values remembered per analog or serial signal; past this the count says "at least".</summary>
    public const int MaxDistinct = 64;

    private static readonly ConditionalWeakTable<ProgramSlot, SlotCoverage> All = new();

    /// <summary>The slot's coverage session (made, idle, on first use).</summary>
    public static SlotCoverage For(ProgramSlot slot) => All.GetValue(slot, s => new SlotCoverage(s));

    /// <summary>The slot's session if one was ever made, else null (so a report on a slot nobody covered makes nothing).</summary>
    public static SlotCoverage? Existing(ProgramSlot slot) => All.TryGetValue(slot, out var c) ? c : null;

    private sealed class Stat(SigKind kind)
    {
        public readonly SigKind Kind = kind;
        public bool HasLast, LastD, WentHigh, WentLow, DistinctCapped;
        public ushort LastA;
        public string? LastS;
        public int Writes, Changes;
        public HashSet<int>? Distinct;
        public DateTimeOffset First, Last;

        public void Seed(object value)
        {
            HasLast = true;
            switch (Kind)
            {
                case SigKind.Digital: LastD = value is bool b ? b : (bool)SigValue.Coerce(Kind, value); break;
                case SigKind.Analog: LastA = value is ushort u ? u : (ushort)SigValue.Coerce(Kind, value); break;
                default: LastS = value as string ?? value?.ToString() ?? ""; break;
            }
        }

        /// <summary>Count a write; true when it changed the value.</summary>
        public bool Observe(object value, DateTimeOffset time)
        {
            Writes++;
            int key;
            switch (Kind)
            {
                case SigKind.Digital:
                {
                    var v = value is bool b ? b : (bool)SigValue.Coerce(Kind, value);
                    if (HasLast && v == LastD) return false;
                    LastD = v;
                    if (v) WentHigh = true; else WentLow = true;
                    key = -1;
                    break;
                }
                case SigKind.Analog:
                {
                    var v = value is ushort u ? u : (ushort)SigValue.Coerce(Kind, value);
                    if (HasLast && v == LastA) return false;
                    LastA = v;
                    key = v;
                    break;
                }
                default:
                {
                    var v = value as string ?? value?.ToString() ?? "";
                    if (HasLast && string.Equals(v, LastS, StringComparison.Ordinal)) return false;
                    LastS = v;
                    key = StringComparer.Ordinal.GetHashCode(v);
                    break;
                }
            }
            HasLast = true;
            if (Changes++ == 0) First = time;
            Last = time;
            if (Kind != SigKind.Digital && !DistinctCapped)
            {
                Distinct ??= new HashSet<int>();
                if (Distinct.Add(key) && Distinct.Count >= MaxDistinct) DistinctCapped = true;
            }
            return true;
        }

        public SignalStat ToStat(string name) => new(name, Kind, Writes, Changes, WentHigh, WentLow, Distinct?.Count ?? 0, DistinctCapped,
            Changes > 0 ? First : null, Changes > 0 ? Last : null);
    }

    private sealed class SymStat { public int Writes, Changes; }

    private sealed class JoinStat
    {
        public int Changes;
        public bool WentHigh, WentLow;
        public DateTimeOffset First, Last;
    }

    private readonly ProgramSlot _slot;
    private readonly object _gate = new();
    private readonly Dictionary<string, Stat> _signals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SymStat> _symbols = new(StringComparer.Ordinal);
    private readonly Dictionary<(uint IpId, JoinKey Key, bool From), JoinStat> _joins = new();
    private readonly Dictionary<(uint IpId, JoinKey Key), string> _serialLast = new();
    private readonly HashSet<JoinDevice> _watched = new();
    private readonly Action<JoinDevice, JoinKey, object, InputSource> _onInput;
    private readonly Action<JoinDevice, JoinKey, object> _onFeedback;
    private readonly Action<JoinDevice> _onRegistered, _onUnregistered;
    private Dictionary<string, object> _baseline = new(StringComparer.Ordinal);
    private readonly Action<TraceEvent> _onTrace;
    private bool _running;
    private DateTimeOffset? _started, _stopped;
    private int _generation;
    private long _events;

    private SlotCoverage(ProgramSlot slot)
    {
        _slot = slot;
        _onTrace = OnTrace;
        _onInput = (d, k, v, _) => OnJoin(d, k, v, true);
        _onFeedback = (d, k, v) => OnJoin(d, k, v, false);
        _onRegistered = d => { if (d.Slot == _slot.Number) Watch(d); };
        _onUnregistered = d => { if (d.Slot == _slot.Number) Unwatch(d); };
    }

    public bool Running { get { lock (_gate) return _running; } }

    /// <summary>When the counters were last cleared (the session's start); null if it never started.</summary>
    public DateTimeOffset? Started { get { lock (_gate) return _started; } }

    /// <summary>
    /// Start recording (again). <paramref name="reset"/> clears what was recorded so far; without it a stopped session carries on where it was.
    /// The current signal values become the baseline, so the first trace of a signal only counts as a change if it differs from it.
    /// </summary>
    public void Start(bool reset = false)
    {
        var baseline = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var s in _slot.Runtime?.GetSignals() ?? Array.Empty<SignalInfo>()) baseline[s.Name] = s.Value;
        bool subscribe;
        lock (_gate)
        {
            _baseline = baseline;
            if (reset || _started == null)
            {
                _signals.Clear();
                _symbols.Clear();
                _joins.Clear();
                _events = 0;
                _started = DateTimeOffset.Now;
                _generation = _slot.Generation;
            }
            subscribe = !_running;
            _running = true;
            _stopped = null;
        }
        if (subscribe)
        {
            _slot.Traced += _onTrace;
            _slot.Processor.DeviceRegistered += _onRegistered;
            _slot.Processor.DeviceUnregistered += _onUnregistered;
            foreach (var d in _slot.Devices) Watch(d);
        }
    }

    private void Watch(JoinDevice d)
    {
        lock (_gate)
        {
            if (!_running || !_watched.Add(d)) return;
            foreach (var (k, v) in d.FeedbackSnapshot())
                if (k.Kind == SigKind.Serial) _serialLast[(d.IpId, k)] = v as string ?? "";
        }
        d.InputObserved += _onInput;
        d.FeedbackChanged += _onFeedback;
    }

    private void Unwatch(JoinDevice d)
    {
        lock (_gate) if (!_watched.Remove(d)) return;
        d.InputObserved -= _onInput;
        d.FeedbackChanged -= _onFeedback;
    }

    private void OnJoin(JoinDevice d, JoinKey key, object value, bool fromDevice)
    {
        var now = DateTimeOffset.Now;
        lock (_gate)
        {
            if (!_running) return;
            if (!fromDevice && key.Kind == SigKind.Serial)
            {
                // Serial feedback fires on every set: only a new value is a change.
                var text = value as string ?? value?.ToString() ?? "";
                if (_serialLast.TryGetValue((d.IpId, key), out var last) && last == text) return;
                _serialLast[(d.IpId, key)] = text;
            }
            if (!_joins.TryGetValue((d.IpId, key, fromDevice), out var st)) _joins.Add((d.IpId, key, fromDevice), st = new JoinStat());
            if (st.Changes++ == 0) st.First = now;
            st.Last = now;
            if (key.Kind == SigKind.Digital)
            {
                if (value is true) st.WentHigh = true; else st.WentLow = true;
            }
        }
    }

    /// <summary>Stop recording. What was recorded stays for <see cref="Snapshot"/> until the next reset.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            _stopped = DateTimeOffset.Now;
        }
        _slot.Traced -= _onTrace;
        _slot.Processor.DeviceRegistered -= _onRegistered;
        _slot.Processor.DeviceUnregistered -= _onUnregistered;
        List<JoinDevice> watched;
        lock (_gate) { watched = _watched.ToList(); }
        foreach (var d in watched) Unwatch(d);
    }

    private void OnTrace(TraceEvent e)
    {
        lock (_gate)
        {
            if (!_running) return;
            _events++;
            if (!_signals.TryGetValue(e.Signal, out var st))
            {
                st = new Stat(e.Kind);
                if (_baseline.TryGetValue(e.Signal, out var b)) st.Seed(b);
                _signals.Add(e.Signal, st);
            }
            var changed = st.Observe(e.Value, e.Time);
            if (e.Symbol is { } sym)
            {
                if (!_symbols.TryGetValue(sym, out var ss)) _symbols.Add(sym, ss = new SymStat());
                ss.Writes++;
                if (changed) ss.Changes++;
            }
        }
    }

    public CoverageSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new CoverageSnapshot(_running, _started, _stopped, _started != null && _slot.Generation != _generation, _events,
                _signals.ToDictionary(kv => kv.Key, kv => kv.Value.ToStat(kv.Key), StringComparer.Ordinal),
                _symbols.ToDictionary(kv => kv.Key, kv => new SymbolStat(kv.Key, kv.Value.Writes, kv.Value.Changes), StringComparer.Ordinal),
                _joins.Select(kv => new DeviceJoinStat(kv.Key.IpId, kv.Key.Key, kv.Key.From, kv.Value.Changes, kv.Value.WentHigh, kv.Value.WentLow,
                    kv.Value.Changes > 0 ? kv.Value.First : null, kv.Value.Changes > 0 ? kv.Value.Last : null)).ToList());
        }
    }
}
