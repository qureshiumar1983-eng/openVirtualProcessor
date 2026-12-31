namespace OpenVP.Core;

/// <summary>A panel control (or plain signal) resolved to the signals behind it: what a press drives and where its feedback is read.</summary>
public sealed record ResolvedControl(string Id, string Label, string Kind, SigKind SigKind, string Drive, string Feedback, string? Device);

/// <summary>A control name that matches nothing (or more than one thing) in the slot; the message says what to use instead.</summary>
public sealed class ControlNotFoundException(string message) : Exception(message);

/// <summary>
/// The controls of a slot's generated test panel (<see cref="AutoPanel"/>), and finding one by id, signal name or label. Shared by the web
/// console's generated panel, the MCP tools and the test-suite runner, so a name means the same control everywhere.
/// </summary>
public static class PanelControls
{
    /// <summary>The generated panel for the slot's program, or null when the slot is empty.</summary>
    public static AutoPanelModel? ForSlot(ProgramSlot slot)
    {
        var rt = slot.Runtime;
        if (rt == null) return null;
        var signals = rt.GetSignals();
        var types = slot.Devices.ToDictionary(d => d.IpId, d => d.Type);
        Func<string, string?>? deviceOf = null;
        if (rt is IProgramGraphSource g)
        {
            try
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var sym in g.GetGraph().Symbols.Where(s => s.Device))
                    foreach (var pin in sym.Inputs.Concat(sym.Outputs))
                        if (pin.Length > 0 && pin is not ("0" or "1")) map.TryAdd(pin, sym.Name);
                deviceOf = map.GetValueOrDefault;
            }
            catch (Exception) { /* a runtime that can't describe its wiring just gets prefix groups */ }
        }
        return AutoPanel.Build(slot.Number, rt.ProgramName, signals, types, deviceOf);
    }

    /// <summary>
    /// A control by id, drive or feedback signal name (exact first, then ignoring case), then by label; else a plain signal name the
    /// program has. Throws <see cref="ControlNotFoundException"/> with near matches when nothing fits.
    /// </summary>
    public static ResolvedControl Resolve(ProgramSlot s, string control)
    {
        var q = (control ?? "").Trim();
        if (q.Length == 0) throw new ControlNotFoundException("Say which control: an id or label from list_controls, or a signal name.");
        var model = ForSlot(s) ?? throw new ControlNotFoundException($"Slot {s.Number} has no program.");
        var all = model.Groups.SelectMany(g => g.Controls).ToList();
        var hit = all.FirstOrDefault(c => c.Id == q || c.DriveName == q || c.FeedbackName == q)
            ?? all.FirstOrDefault(c => c.Id.Equals(q, StringComparison.OrdinalIgnoreCase) || c.DriveName.Equals(q, StringComparison.OrdinalIgnoreCase) || c.FeedbackName.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (hit == null)
        {
            var byLabel = all.Where(c => c.Label.Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byLabel.Count > 1) throw new ControlNotFoundException($"{byLabel.Count} controls are labelled \"{q}\": {string.Join(", ", byLabel.Take(10).Select(c => c.Id))}. Use the id.");
            hit = byLabel.FirstOrDefault();
        }
        if (hit != null) return new ResolvedControl(hit.Id, hit.Label, hit.Kind, KindOf(hit.Kind), hit.DriveName, hit.FeedbackName, hit.Device);
        var sig = s.Runtime!.GetSignals().FirstOrDefault(x => x.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (sig != null) return new ResolvedControl(sig.Name, sig.Name, AutoPanel.KindName(sig.Kind), sig.Kind, sig.Name, sig.Name, null);
        // A SIMPL# program lists a join only once it has been used; a panel can press it before that.
        if (s.Runtime is not IProgramGraphSource && Testing.LiveGuard.TryJoinName(q, out var ip, out var key) && s.FindDevice(ip) != null)
            return new ResolvedControl($"IPID{ip:X2}.{key}", $"IP ID {ip:X2} {key}", AutoPanel.KindName(key.Kind), key.Kind, $"IPID{ip:X2}.out.{key}", $"IPID{ip:X2}.in.{key}", $"IPID{ip:X2}");
        var near = all.Where(c => c.Id.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(8).Select(c => c.Id).ToList();
        throw new ControlNotFoundException($"Slot {s.Number} has no control or signal \"{q}\".{(near.Count > 0 ? " Did you mean: " + string.Join(", ", near) + "?" : " See list_controls.")}");
    }

    public static SigKind KindOf(string kind) => kind switch { "digital" => SigKind.Digital, "analog" => SigKind.Analog, _ => SigKind.Serial };

    /// <summary>
    /// A value for a signal of this kind from text: true/false, 1/0, on/off, high/low for digital; 0-65535 or a percentage (50%) for analog;
    /// anything for serial. Throws <see cref="FormatException"/> with a plain message otherwise.
    /// </summary>
    public static object ParseValue(SigKind kind, string? value)
    {
        var v = (value ?? "").Trim();
        switch (kind)
        {
            case SigKind.Digital:
                if (v is "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("on", StringComparison.OrdinalIgnoreCase) || v.Equals("high", StringComparison.OrdinalIgnoreCase)) return SigValue.True;
                if (v is "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase) || v.Equals("low", StringComparison.OrdinalIgnoreCase)) return SigValue.False;
                throw new FormatException($"A digital value is true or false (1 or 0), not \"{value}\".");
            case SigKind.Analog:
                if (ushort.TryParse(v, out var u)) return u;
                if (v.EndsWith('%') && double.TryParse(v[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct) && pct is >= 0 and <= 100)
                    return (ushort)Math.Round(pct / 100 * 65535);
                throw new FormatException($"An analog value is a whole number from 0 to 65535 (or a percentage like 50%), not \"{value}\".");
            default:
                return value ?? "";
        }
    }

    /// <summary>The signal's current value, or null when the program has no such signal.</summary>
    public static object? ValueOf(ProgramSlot s, string signal) => s.Runtime?.GetSignals().FirstOrDefault(x => x.Name == signal)?.Value;
}
