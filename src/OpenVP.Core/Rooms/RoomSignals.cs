using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Rooms;

/// <summary>A signal as the room model sees it.</summary>
/// <param name="Known">False when the value may only be the one a signal starts with: nothing has been seen to set it.</param>
public sealed record RoomSignal(string Name, SigKind Kind, object Value, bool Known);

/// <summary>
/// Remembers which of the signals a room model reads have been set since the program was loaded, because a SIMPL Windows signal at 0 looks the
/// same whether the program set it or never touched it. Listens to the slot's trace stream; the handler is a lookup and, once per signal, an add.
/// </summary>
internal sealed class RoomSignalMemory : IDisposable
{
    private readonly ProgramSlot _slot;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, byte> _seen = new(StringComparer.OrdinalIgnoreCase);
    private volatile FrozenSet<string> _wanted = FrozenSet<string>.Empty;
    private bool _on, _disposed;

    public RoomSignalMemory(ProgramSlot slot) => _slot = slot;

    /// <summary>True while it listens (the slot pays for tracing then).</summary>
    public bool Listening { get { lock (_gate) return _on; } }

    /// <summary>The signals to remember; none stops listening.</summary>
    public void Want(IEnumerable<string> names)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _wanted = names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
            foreach (var k in _seen.Keys) if (!_wanted.Contains(k)) _seen.TryRemove(k, out _);
            var on = _wanted.Count > 0;
            if (on && !_on) _slot.Traced += OnTrace;
            else if (!on && _on) _slot.Traced -= OnTrace;
            _on = on;
        }
    }

    private void OnTrace(TraceEvent e) { if (_wanted.Contains(e.Signal)) _seen.TryAdd(e.Signal, 0); }

    public bool Seen(string name) => _seen.ContainsKey(name);
    public void Forget() => _seen.Clear();

    public void Dispose()
    {
        lock (_gate) { _disposed = true; if (_on) _slot.Traced -= OnTrace; _on = false; }
    }
}

/// <summary>
/// The signals of a slot at one moment, found by the names a room model uses: a signal name, or a control of the generated panel
/// (<c>IPID03.d10</c> stands for <c>IPID03.out.d10</c>, the press, in a command and for <c>IPID03.in.d10</c>, the feedback, when it is read).
/// </summary>
public sealed class RoomSignals
{
    private static readonly Regex Join = new(@"^IPID(?<ip>[0-9A-F]{1,2})\.(?:(?<dir>in|out)\.)?(?<rest>(?:[a-z0-9]+\.)*(?<k>[das])\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, RoomSignal> _signals = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<uint> _devices;
    private readonly bool _joinsAreSignals;

    private RoomSignals(ProgramSlot slot, IProgramRuntime? rt, RoomSignalMemory? memory, IReadOnlySet<string>? only)
    {
        Program = rt?.ProgramName;
        Running = rt != null && slot.State == SlotState.Running;
        Generation = slot.Generation;
        _joinsAreSignals = rt != null && rt is not IProgramGraphSource;
        _devices = slot.Devices.Select(d => d.IpId).ToHashSet();
        foreach (var s in rt?.GetSignals() ?? [])
        {
            if (s.Name is "0" or "1" || (only != null && !only.Contains(s.Name))) continue;
            // A SIMPL# program's joins are only listed once something set them. Any other signal is listed from the start, so at its starting value it proves nothing.
            var known = !SigValue.AreEqual(s.Value, SigValue.Default(s.Kind)) || (_joinsAreSignals && Join.IsMatch(s.Name)) || memory?.Seen(s.Name) == true;
            _signals.TryAdd(s.Name, new RoomSignal(s.Name, s.Kind, s.Value, known));
        }
    }

    /// <summary>Read the slot's signals; <paramref name="only"/> limits it to those names.</summary>
    internal static RoomSignals Read(ProgramSlot slot, RoomSignalMemory? memory = null, IReadOnlySet<string>? only = null) => new(slot, slot.Runtime, memory, only);

    /// <summary>The program's name, or null when the slot is empty.</summary>
    public string? Program { get; }
    public bool Running { get; }
    /// <summary><see cref="ProgramSlot.Generation"/> when it was read.</summary>
    public int Generation { get; }
    public IReadOnlyCollection<RoomSignal> All => _signals.Values;

    /// <summary>The signal name behind a control: a generated-panel join gets its press or its feedback side; anything else is already a signal.</summary>
    public static string NameOf(string control, bool command)
    {
        var m = Join.Match(control.Trim());
        if (!m.Success) return control.Trim();
        var dir = m.Groups["dir"].Success ? m.Groups["dir"].Value.ToLowerInvariant() : command ? "out" : "in";
        return $"IPID{Convert.ToUInt32(m.Groups["ip"].Value, 16):X2}.{dir}.{m.Groups["rest"].Value}";
    }

    /// <summary>The signal a control means, or null when the program doesn't have it. A join of a device the program has exists even before it is first set.</summary>
    public RoomSignal? Find(string control, bool command)
    {
        var name = NameOf(control, command);
        if (_signals.TryGetValue(name, out var s)) return s;
        if (!_joinsAreSignals) return null;
        var m = Join.Match(name);
        if (!m.Success || !_devices.Contains(Convert.ToUInt32(m.Groups["ip"].Value, 16))) return null;
        var kind = JoinKey.ParseKind(m.Groups["k"].Value);
        return new RoomSignal(name, kind, SigValue.Default(kind), false);
    }

    /// <summary>
    /// Whether a condition holds: null when it depends on a signal that is missing or was never set. A never-set digital signal is tried both
    /// ways, so <c>Proj_On=1 or Disp_On=1</c> is true as soon as one of them is known to be high.
    /// </summary>
    internal bool? Evaluate(SignalExpression e)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var open = new List<string>();
        foreach (var name in e.Signals)
        {
            if (Find(name, false) is not { } s) return null;
            values[name] = s.Value;
            if (s.Known) continue;
            if (s.Kind != SigKind.Digital || open.Count >= 6) return null;
            open.Add(name);
        }
        bool? result = null;
        for (var bits = 0; bits < 1 << open.Count; bits++)
        {
            for (var i = 0; i < open.Count; i++) values[open[i]] = SigValue.Box((bits >> i & 1) != 0);
            var r = e.Evaluate(values.GetValueOrDefault);
            if (result != null && result != r) return null;
            result = r;
        }
        return result;
    }

    /// <summary>Whether a signal has the value the model names (none, for a digital signal: high), whether or not the value is known to be set. Null when the text isn't a value of this kind.</summary>
    internal static bool? Matches(RoomSignal s, string? value)
    {
        if (value == null) return s.Kind == SigKind.Digital ? s.Value is true : null;
        if (s.Kind == SigKind.Serial) return string.Equals((s.Value as string ?? "").Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase);
        try { return SigValue.AreEqual(s.Value, PanelControls.ParseValue(s.Kind, value)); }
        catch (FormatException) { return null; }
    }

    internal static string Show(object v) => v switch { bool b => b ? "1" : "0", string s => $"\"{s}\"", _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" };
}
