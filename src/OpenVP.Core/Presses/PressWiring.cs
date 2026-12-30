namespace OpenVP.Core.Presses;

/// <summary>
/// What a press is followed with besides the events: which signal is on which join of which device, which signals a symbol reads, and the names people know
/// things by. Everything is optional; what isn't known makes a link "likely" or leaves a step out, never a guess that looks certain.
/// </summary>
public sealed class PressWiring
{
    /// <summary>A device join a signal is wired to.</summary>
    public sealed record Target(uint IpId, JoinKey Join);

    private readonly Dictionary<(uint, JoinKey), string> _pressed = new();
    private readonly Dictionary<string, List<Target>> _shown = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GraphSymbol>> _drivers = new(StringComparer.Ordinal);

    /// <summary>True when the program's wiring is known (SIMPL Windows and compiled programs).</summary>
    public bool Known { get; private init; }
    /// <summary>Type by IP ID.</summary>
    public IReadOnlyDictionary<uint, string> Devices { get; init; } = new Dictionary<uint, string>();
    /// <summary>What a person reads on the control with this join, or null; true for a join the panel sends, false for one it shows.</summary>
    public Func<uint, JoinKey, bool, string?> Label { get; init; } = (_, _, _) => null;
    /// <summary>The device on a COM port or socket, by the name the recorder gives it, or null.</summary>
    public Func<string, string?> DeviceName { get; init; } = _ => null;

    public static readonly PressWiring None = new();

    /// <summary>For a capture: the slot's wiring when it still has the program the capture was made with, else only what the capture itself says.</summary>
    public static PressWiring For(FlightCapture c, ProgramSlot slot, Func<ProgramSlot, PressWiring> now)
    {
        try
        {
            if (slot.ProgramPath is { } path && slot.Runtime?.ProgramName == c.Program && Path.GetFileName(path) == c.ProgramFile
                && new FileInfo(path) is { Exists: true } f && f.Length == c.ProgramFileBytes && new DateTimeOffset(f.LastWriteTime) == c.ProgramFileTime) return now(slot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        var types = new Dictionary<uint, string>();
        foreach (var d in c.SlotState.Devices) if (uint.TryParse(d.IpId, System.Globalization.NumberStyles.HexNumber, null, out var ip)) types[ip] = d.Type ?? "";
        return new PressWiring { Devices = types };
    }

    /// <summary>The wiring of the program that is in the slot now. Never throws: a program that can't describe itself gives an empty one.</summary>
    public static PressWiring Of(ProgramSlot slot, Func<uint, JoinKey, bool, string?>? label = null, Func<string, string?>? deviceName = null)
    {
        ProgramGraph? graph = null;
        var rt = slot.Runtime;
        try { graph = (rt as IProgramGraphSource)?.GetGraph(); } catch { /* followed without it */ }
        var devices = slot.Devices.GroupBy(d => d.IpId).ToDictionary(g => g.Key, g => g.First().Type);
        var w = new PressWiring { Known = graph != null, Devices = devices, Label = label ?? ((_, _, _) => null), DeviceName = deviceName ?? (_ => null) };
        if (graph == null) return w;
        foreach (var s in graph.Symbols.Where(s => !s.Device))
            foreach (var o in s.Outputs.Where(o => o.Length > 0).Distinct())
                Add(w._drivers, o, s);
        if (rt is IPanelJoinSource src)
            foreach (var ip in devices.Keys)
            {
                ProgramJoinUse? use = null;
                try { use = src.PanelJoins(ip); } catch { /* this device without its joins */ }
                foreach (var j in use?.Joins ?? [])
                {
                    if (j.Kind is not { } kind || j.Signal is not { Length: > 0 } signal || signal is "0" or "1" || j.SmartObject == ProgramJoin.AnyObject) continue;
                    var key = new JoinKey(kind, j.Join, j.SmartObject ?? 0);
                    if (j.FromDevice) w._pressed[(ip, key)] = signal; else Add(w._shown, signal, new Target(ip, key));
                }
            }
        return w;

        static void Add<T>(Dictionary<string, List<T>> d, string k, T v) { if (!d.TryGetValue(k, out var l)) d[k] = l = new(); l.Add(v); }
    }

    /// <summary>The signal a device's join drives, or null.</summary>
    public string? PressedSignal(uint ipId, JoinKey key) => _pressed.GetValueOrDefault((ipId, key));
    /// <summary>The device joins that show a signal.</summary>
    public IReadOnlyList<Target> ShownOn(string signal) => _shown.GetValueOrDefault(signal) ?? [];
    /// <summary>The symbols that drive a signal.</summary>
    public IReadOnlyList<GraphSymbol> Drivers(string signal) => _drivers.GetValueOrDefault(signal) ?? [];
}
