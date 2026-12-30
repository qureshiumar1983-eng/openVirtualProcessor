namespace OpenVP.Core.Rooms;

/// <summary>One thing in a room model that doesn't fit the loaded program.</summary>
/// <param name="Severity"><c>error</c> (the role can't work), <c>warning</c> (it probably doesn't) or <c>info</c>.</param>
/// <param name="Ref">The role (<c>room/power-command</c>) or device it is about.</param>
/// <param name="Problem">missing-signal, wrong-type, not-driven, not-read, not-set-yet, missing-device or missing-port.</param>
/// <param name="Drift">True when it did fit when the model was made: the program changed under it.</param>
public sealed record RoomFinding(string Severity, string Ref, string Problem, string Message, string? Suggestion = null, string? Signal = null, bool Drift = false);

/// <param name="Ok">No errors.</param>
/// <param name="ModelProgram">The program the model was made for, when known.</param>
/// <param name="Text">One sentence that sums it up.</param>
public sealed record RoomCheck(int Slot, bool Ok, string? Program, string? ModelProgram, bool ProgramChanged, int Drifted, string Text, IReadOnlyList<RoomFinding> Findings);

/// <summary>Compares a room model with the program in the slot: signals that are gone, of the wrong type, or that nothing drives or reads.</summary>
public static class RoomModelCheck
{
    internal static RoomCheck Run(ProgramSlot slot, RoomModel model, RoomSignals signals)
    {
        var made = model.Baseline?.Program;
        if (signals.Program == null)
            return new RoomCheck(slot.Number, false, null, made, false, 0, "No program is loaded, so the room model can't be checked.", []);
        var changed = made is { Length: > 0 } && made != signals.Program;
        var findings = new List<RoomFinding>();
        var (driven, read) = Wiring(slot);

        foreach (var (reference, _, role) in model.AllRoles())
        {
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var control in role.Controls())
            {
                var name = RoomSignals.NameOf(control, role.IsCommand);
                if (!reported.Add(name)) continue;
                var was = BaselineKind(model.Baseline, name);
                if (signals.Find(control, role.IsCommand) is not { } s)
                {
                    var near = Near(name, was, signals.All);
                    findings.Add(new RoomFinding("error", reference, "missing-signal",
                        was != null ? $"The program no longer has the signal {name}." : $"The program has no signal {name}.",
                        near.Count > 0 ? $"Similar names: {string.Join(", ", near)}." : null, name, was != null));
                    continue;
                }
                if (WrongType(role, control, s) is { } wrong)
                    findings.Add(new RoomFinding("error", reference, "wrong-type", wrong, null, s.Name, was != null && was != s.Kind));
                else if (was != null && was != s.Kind)
                    findings.Add(new RoomFinding("warning", reference, "wrong-type", $"{s.Name} was {Name(was.Value)} when this was set up and is {Name(s.Kind)} now.", "Check that it still means the same.", s.Name, true));
                if (!role.IsCommand && driven?.Contains(s.Name) == false)
                    findings.Add(new RoomFinding("warning", reference, "not-driven", $"Nothing in the program sets {s.Name}, so it never tells anything.", null, s.Name));
                else if (role.IsCommand && read?.Contains(s.Name) == false)
                    findings.Add(new RoomFinding("warning", reference, "not-read", $"Nothing in the program reads {s.Name}, so setting it does nothing.", null, s.Name));
                else if (!role.IsCommand && signals.Running && !s.Known)
                    findings.Add(new RoomFinding("info", reference, "not-set-yet", $"Nothing has been seen to set {s.Name} yet, so its state is unknown for now.", null, s.Name));
            }
        }
        foreach (var d in model.DeviceList)
        {
            if (d.Connection?.IpId is { } ip && slot.FindDevice(Convert.ToUInt32(ip, 16)) == null)
                findings.Add(new RoomFinding(signals.Running ? "error" : "info", d.Id, "missing-device", $"The program has no device at IP ID {ip}{(signals.Running ? "" : " yet: it isn't running")}."));
            if (d.Connection?.ComPort is { } com && signals.Running && slot.Io.Ports.Find(com) == null)
                findings.Add(new RoomFinding("warning", d.Id, "missing-port", $"The program hasn't opened a COM port {com}."));
        }

        var errors = findings.Count(f => f.Severity == "error");
        var drift = findings.Count(f => f.Drift);
        var text = drift > 0 ? $"The program changed: {drift} {(drift == 1 ? "signal" : "signals")} the room model uses {(drift == 1 ? "is" : "are")} gone or different."
            : errors > 0 ? $"{errors} {(errors == 1 ? "item" : "items")} in the room model {(errors == 1 ? "doesn't" : "don't")} fit the program."
            : "The room model fits the program.";
        if (changed) text += $" It was made for \"{made}\"; the slot now runs \"{signals.Program}\".";
        return new RoomCheck(slot.Number, errors == 0, signals.Program, made, changed, drift, text,
            findings.OrderBy(f => f.Severity switch { "error" => 0, "warning" => 1, _ => 2 }).ToList());
    }

    internal static SigKind? BaselineKind(RoomBaseline? b, string name)
    {
        if (b == null) return null;
        foreach (var (k, v) in b.Signals) if (k.Equals(name, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    private static string Name(SigKind k) => AutoPanel.KindName(k);

    private static string? WrongType(RoomRole role, string control, RoomSignal s)
    {
        if (role.Meaning == RoomMeaning.Volume && control == role.Control)
            return s.Kind == SigKind.Digital ? $"{s.Name} is digital; a volume level needs an analog (or serial) signal." : null;
        if (role.ValueList.Count == 0)
            return s.Kind == SigKind.Digital || (role.Meaning == RoomMeaning.Error && s.Kind == SigKind.Serial) ? null
                : $"{s.Name} is {Name(s.Kind)}; {role.Meaning} without named values needs a digital signal.";
        foreach (var v in role.ValueList)
        {
            if (v.When != null || (v.Control ?? role.Control) != control) continue;
            if (role.IsCommand && v.Action == RoomValue.Pulse)
            {
                if (s.Kind != SigKind.Digital) return $"{s.Name} is {Name(s.Kind)}; \"{v.Name}\" pulses it, which needs a digital signal.";
                continue;
            }
            if (v.Value == null && s.Kind != SigKind.Digital) return $"{s.Name} is {Name(s.Kind)}; say which value means \"{v.Name}\".";
            if (v.Value == null) continue;
            try { PanelControls.ParseValue(s.Kind, v.Value); }
            catch (FormatException e) { return $"{s.Name}, \"{v.Name}\": {e.Message}"; }
        }
        return null;
    }

    /// <summary>The signals some symbol drives and the ones some symbol reads, or nulls when the program can't show its wiring.</summary>
    private static (HashSet<string>? Driven, HashSet<string>? Read) Wiring(ProgramSlot slot)
    {
        if (slot.Runtime is not IProgramGraphSource g) return (null, null);
        try
        {
            var graph = g.GetGraph();
            return (graph.Symbols.SelectMany(s => s.Outputs).ToHashSet(StringComparer.OrdinalIgnoreCase), graph.Symbols.SelectMany(s => s.Inputs).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception) { return (null, null); } // a runtime that can't describe its wiring: only names and types are checked
    }

    /// <summary>Up to three signals whose names share most words with a missing one, the closest first.</summary>
    private static List<string> Near(string name, SigKind? kind, IReadOnlyCollection<RoomSignal> all)
    {
        var want = RoomWords.Split(name).ToHashSet();
        if (want.Count == 0) return [];
        return all.Where(s => kind == null || s.Kind == kind)
            .Select(s => { var w = RoomWords.Split(s.Name).ToHashSet(); return (s.Name, Score: (double)w.Count(want.Contains) / w.Union(want).Count()); })
            .Where(x => x.Score >= 0.5).OrderByDescending(x => x.Score).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(3).Select(x => x.Name).ToList();
    }
}
