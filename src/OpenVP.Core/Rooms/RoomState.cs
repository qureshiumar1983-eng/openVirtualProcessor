using System.Globalization;

namespace OpenVP.Core.Rooms;

/// <summary>One thing known (or not known) about the room or a device now.</summary>
/// <param name="Ref">The role it was read from (<c>display-1/power-feedback</c>), or <c>display-1/connection</c>.</param>
/// <param name="Known">False when it can't be told: <paramref name="Value"/> is then "unknown" and <paramref name="Reason"/> says why.</param>
/// <param name="Value">"on", "HDMI 2", "40%", an error's text, "none", or "unknown".</param>
/// <param name="Text">A sentence for a person: "The display is on HDMI 2."</param>
/// <param name="Percent">For a volume.</param>
/// <param name="Stale">The device is offline, so this is only the last thing it reported.</param>
public sealed record RoomStateItem(string Ref, string Meaning, bool Known, string Value, string Text, string? Reason, int? Percent, IReadOnlyList<string> Signals,
    bool Confirmed, bool Stale = false);

public sealed record RoomDeviceState(string Id, string Name, string Kind, bool Confirmed, IReadOnlyList<RoomStateItem> Items);

/// <param name="Text">The whole state as sentences, one per line.</param>
/// <param name="Problem">Why nothing can be read (no program, not running, no model), or null.</param>
/// <param name="Unconfirmed">Feedback roles left out because nobody confirmed them (0 when they were asked for).</param>
public sealed record RoomState(int Slot, string? Program, string Name, string Type, bool Running, string Text, IReadOnlyList<RoomStateItem> Room,
    IReadOnlyList<RoomDeviceState> Devices, string? Problem, int Unconfirmed)
{
    /// <summary>A temporary workaround the room is running with, in sentences, or null. It is also in <see cref="Text"/>.</summary>
    public string? Workaround { get; init; }
    /// <summary>Sources nobody should be offered meanwhile, or null.</summary>
    public IReadOnlyList<string>? HiddenSources { get; init; }
}

/// <summary>What a temporary workaround changes for people in the room.</summary>
/// <param name="Text">In sentences: what the room is running without, until when, and what to do meanwhile.</param>
public sealed record RoomAround(string Text, IReadOnlyList<string> HiddenSources);

/// <summary>
/// Says what a room is doing now, from its model and the live signals. It never guesses: a missing signal, one that was never set, two states
/// at once or a value the model has no name for all read as "unknown", with the reason.
/// </summary>
public static class RoomStateReader
{
    public const string Unknown = "unknown";

    internal static HashSet<string> SignalNames(RoomModel m) =>
        m.AllRoles().Where(r => !r.Role.IsCommand).SelectMany(r => r.Role.Controls()).Select(c => RoomSignals.NameOf(c, false)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="includeUnconfirmed">Also read suggested roles nobody confirmed; each is marked as such.</param>
    internal static RoomState Read(ProgramSlot slot, RoomModel model, RoomSignals signals, bool includeUnconfirmed = false)
    {
        var problem = signals.Program == null ? "No program is loaded, so the room's state is unknown."
            : !signals.Running ? "The program isn't running, so the room's state is unknown."
            : model.Empty ? "This slot has no room model yet." : null;
        bool Use(RoomDevice? d, RoomRole r) => !r.IsCommand && (includeUnconfirmed || (r.Origin.Confirmed && d?.Origin.Confirmed != false));

        var room = model.RoleList.Where(r => Use(null, r)).Select(r => Item(null, r, signals, problem)).ToList();
        var devices = new List<RoomDeviceState>();
        foreach (var d in model.DeviceList)
        {
            if (!d.Origin.Confirmed && !includeUnconfirmed) continue;
            var items = d.RoleList.Where(r => Use(d, r)).Select(r => Item(d, r, signals, problem)).ToList();
            if (problem == null && items.All(i => i.Meaning != RoomMeaning.Online) && Connection(slot, d) is { } c) items.Insert(0, c);
            if (items.Any(i => i.Meaning == RoomMeaning.Online && i.Known && i.Value == "offline"))
                items = items.Select(i => i.Meaning == RoomMeaning.Online || !i.Known ? i
                    : i with { Stale = true, Text = $"{i.Text.TrimEnd('.')}, going by what it last reported." }).ToList();
            devices.Add(new RoomDeviceState(d.Id, d.Name, d.Kind, d.Origin.Confirmed, items));
        }
        var skipped = includeUnconfirmed ? 0 : model.AllRoles().Count(r => !r.Role.IsCommand && !Use(r.Device, r.Role));
        var lines = problem != null ? [problem] : room.Concat(devices.SelectMany(d => d.Items)).Select(i => i.Confirmed ? i.Text : $"{i.Text} (Not confirmed.)").ToList();
        if (lines.Count == 0) lines.Add(skipped > 0 ? "Nothing in the room model has been confirmed yet, so the room's state is unknown." : "The room model has no feedback to read, so the room's state is unknown.");
        return new RoomState(slot.Number, signals.Program, model.Name, model.Type, signals.Running, string.Join("\n", lines), room, devices, problem, skipped);
    }

    /// <summary>Online or offline from OpenVP's own connection at the device's IP ID, for a device with no online signal.</summary>
    private static RoomStateItem? Connection(ProgramSlot slot, RoomDevice d)
    {
        if (d.Connection?.IpId is not { } id || slot.FindDevice(Convert.ToUInt32(id, 16)) is not { } dev) return null;
        var v = dev.Online ? "online" : "offline";
        return new RoomStateItem($"{d.Id}/connection", RoomMeaning.Online, true, v, $"{The(d.Name)} is {v}.", null, null, [], d.Origin.Confirmed);
    }

    internal static RoomStateItem Item(RoomDevice? device, RoomRole role, RoomSignals signals, string? problem = null)
    {
        var names = role.Controls().Select(c => RoomSignals.NameOf(c, false)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var (value, reason, percent) = problem != null ? (null, problem, null) : ReadRole(role, signals);
        return new RoomStateItem($"{device?.Id ?? RoomModel.RoomOwner}/{role.Id}", role.Meaning, value != null, value ?? Unknown, Sentence(device, role.Meaning, value, reason), reason, percent, names,
            role.Origin.Confirmed && device?.Origin.Confirmed != false);
    }

    private static (string? Value, string? Reason, int? Percent) ReadRole(RoomRole role, RoomSignals signals)
    {
        if (role.Meaning == RoomMeaning.Volume) return Level(role, signals);
        if (role.ValueList.Count == 0) return Bare(role, signals);

        var on = new List<string>();
        string? open = null;
        foreach (var v in role.ValueList)
        {
            var (holds, why) = Holds(role, v, signals);
            if (holds == true) on.Add(v.Name);
            else if (holds == null) open ??= why;
        }
        if (on.Count > 1) return (null, $"the program shows {string.Join(" and ", on)} at the same time", null);
        if (on.Count == 1) return (on[0], null, null);
        if (open != null) return (null, open, null);
        // Every named state is known not to hold.
        var control = role.Control;
        if (control != null && role.ValueList.All(v => v.When == null && v.Control == null) && signals.Find(control, false) is { } s)
            return (null, $"{s.Name} is {RoomSignals.Show(s.Value)}, which the room model has no name for", null);
        if (role.Meaning is RoomMeaning.Input or RoomMeaning.Source or RoomMeaning.Error) return ("none", null, null);
        // "On" alone, and it doesn't hold: that is off.
        if (role.ValueList.Count == 1 && RoomMeaning.Pair(role.Meaning) is { } p)
        {
            var n = role.ValueList[0].Name;
            if (n == p.High) return (p.Low, null, null);
            if (n == p.Low) return (p.High, null, null);
        }
        return (null, $"the program shows none of {string.Join(", ", role.ValueList.Select(v => v.Name))}", null);
    }

    private static (bool? Holds, string? Why) Holds(RoomRole role, RoomValue v, RoomSignals signals)
    {
        if (v.When != null)
        {
            if (!SignalExpression.TryParse(v.When, out var e, out var err)) return (null, $"the condition for {v.Name} can't be read: {err}");
            if (signals.Evaluate(e!) is { } r) return (r, null);
            var missing = e!.Signals.FirstOrDefault(n => signals.Find(n, false) == null);
            return (null, missing != null ? Missing(missing) : NeverSet(e.Signals.First(n => signals.Find(n, false) is { Known: false })));
        }
        var control = v.Control ?? role.Control!;
        if (signals.Find(control, false) is not { } s) return (null, Missing(control));
        if (RoomSignals.Matches(s, v.Value) is not { } m) return (null, $"{s.Name} can't be compared with \"{v.Value}\"");
        return s.Known ? (m, null) : (null, NeverSet(s.Name));
    }

    private static (string?, string?, int?) Bare(RoomRole role, RoomSignals signals)
    {
        if (signals.Find(role.Control!, false) is not { } s) return (null, Missing(role.Control!), null);
        if (!s.Known) return (null, NeverSet(s.Name), null);
        if (role.Meaning == RoomMeaning.Error && s.Kind == SigKind.Serial) return ((s.Value as string)?.Trim() is { Length: > 0 } t ? t : "none", null, null);
        if (s.Kind != SigKind.Digital) return (null, $"{s.Name} isn't a digital signal", null);
        if (role.Meaning == RoomMeaning.Error) return (s.Value is true ? "an error" : "none", null, null);
        var p = RoomMeaning.Pair(role.Meaning);
        return p == null ? (null, "the room model names no values for it", null) : (s.Value is true ? p.Value.High : p.Value.Low, null, null);
    }

    private static (string?, string?, int?) Level(RoomRole role, RoomSignals signals)
    {
        if (role.Control == null) return (null, "the room model names no signal for it", null);
        if (signals.Find(role.Control, false) is not { } s) return (null, Missing(role.Control), null);
        if (!s.Known) return (null, NeverSet(s.Name), null);
        double min = role.Min ?? 0, max = role.Max ?? 65535, raw;
        if (s.Value is ushort u) raw = min < 0 && u > short.MaxValue ? u - 65536 : u;
        else if (s.Value is not string t || !double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out raw) || !double.IsFinite(raw))
            return (null, $"{s.Name} is {RoomSignals.Show(s.Value)}, which isn't a level", null);
        if (raw < min || raw > max) return (null, $"{s.Name} is {raw.ToString(CultureInfo.InvariantCulture)}, outside the range {min} to {max}", null);
        var pct = (int)Math.Round((raw - min) / (max - min) * 100, MidpointRounding.AwayFromZero);
        return ($"{pct}%", null, pct);
    }

    private static string Missing(string name) => $"the program has no signal {RoomSignals.NameOf(name, false)}";
    private static string NeverSet(string name) => $"nothing has been seen to set {RoomSignals.NameOf(name, false)} yet";

    private static string Sentence(RoomDevice? d, string meaning, string? value, string? reason)
    {
        var it = d == null ? "The room" : The(d.Name);
        var none = value == "none";
        if (value == null)
        {
            var what = meaning switch
            {
                RoomMeaning.Power => $"Whether {Lower(it)} is on",
                RoomMeaning.Mute => d == null ? "Whether the sound is muted" : $"Whether {Lower(it)} is muted",
                RoomMeaning.Online => $"Whether {Lower(it)} is online",
                RoomMeaning.Position => $"Whether {Lower(it)} is up or down",
                RoomMeaning.Error => $"Whether {Lower(it)} has an error",
                RoomMeaning.Occupied => "Whether the room is in use",
                RoomMeaning.Call => $"Whether {Lower(it)} is in a call",
                RoomMeaning.Source => "The room's source",
                RoomMeaning.Input => $"{it}'s input",
                _ => d == null ? "The volume" : $"{it}'s volume"
            };
            return $"{what} is unknown: {(reason ?? "it can't be read").TrimEnd('.')}.";
        }
        return meaning switch
        {
            RoomMeaning.Mute when value is "on" or "off" => d == null ? $"The sound is {(value == "on" ? "muted" : "not muted")}." : $"{it} is {(value == "on" ? "muted" : "not muted")}.",
            RoomMeaning.Input => none ? $"{it} has no input selected." : $"{it} is on {value}.",
            RoomMeaning.Source => none ? "No source is selected." : $"The source is {value}.",
            RoomMeaning.Volume => d == null ? $"The volume is {value}." : $"{it}'s volume is {value}.",
            RoomMeaning.Error => none ? $"{it} reports no error." : value == "an error" ? $"{it} reports an error." : $"{it} reports an error: {value.TrimEnd('.')}.",
            _ => $"{it} is {value}."
        };
    }

    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal)
    {
        "Display", "Projector", "Screen", "Switcher", "Microphone", "Camera", "Touch", "Video", "Left", "Right", "Front", "Rear", "Back", "Main", "Side", "Centre", "Center",
        "Wall", "Ceiling", "Table", "Lobby", "Wireless", "Lectern", "Confidence", "Audio", "Matrix", "Upper", "Lower", "First", "Second"
    };

    /// <summary>"The display", "The left projector", "The NEC projector": a common word loses its capital inside the sentence, a name keeps it.</summary>
    internal static string The(string name)
    {
        if (name.StartsWith("the ", StringComparison.OrdinalIgnoreCase)) return "The " + name[4..];
        var first = name.Split(' ', 2)[0];
        return "The " + (Plain.Contains(first) ? char.ToLowerInvariant(name[0]) + name[1..] : name);
    }

    internal static string Lower(string sentence) => char.ToLowerInvariant(sentence[0]) + sentence[1..];
}
