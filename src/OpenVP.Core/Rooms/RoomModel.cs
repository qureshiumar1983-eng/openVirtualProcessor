using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Rooms;

/// <summary>What a device in a room is.</summary>
public static class RoomKinds
{
    public const string Display = "display", Projector = "projector", Screen = "screen", Switcher = "switcher", Dsp = "dsp", Microphone = "microphone",
        Camera = "camera", TouchPanel = "touchpanel", Codec = "codec", Other = "other";

    public static readonly IReadOnlyList<string> All = [Display, Projector, Screen, Switcher, Dsp, Microphone, Camera, TouchPanel, Codec, Other];

    /// <summary>The kind as people say it: "display", "touch panel", "DSP".</summary>
    public static string Text(string kind) => kind switch { TouchPanel => "touch panel", Dsp => "DSP", Codec => "video codec", Other => "device", _ => kind };
}

/// <summary>What a role says about the room or a device.</summary>
public static class RoomMeaning
{
    public const string Power = "power", Input = "input", Source = "source", Volume = "volume", Mute = "mute", Online = "online", Position = "position", Error = "error", Occupied = "occupied", Call = "call";

    /// <summary>Meanings the room itself can have.</summary>
    public static readonly IReadOnlyList<string> ForRoom = [Power, Source, Volume, Mute, Error, Occupied, Call];
    /// <summary>Meanings a device can have.</summary>
    public static readonly IReadOnlyList<string> ForDevice = [Power, Input, Volume, Mute, Online, Position, Error, Call];
    /// <summary>Meanings that can only be read.</summary>
    public static bool ReadOnly(string meaning) => meaning is Online or Error or Occupied or Call;

    /// <summary>For a meaning with two states, what a high signal and a low signal mean when the role names no values; null for the others.</summary>
    public static (string High, string Low)? Pair(string meaning) => meaning switch
    {
        Power or Mute => ("on", "off"),
        Online => ("online", "offline"),
        Occupied => ("occupied", "empty"),
        Call => ("in a call", "not in a call"),
        _ => null
    };
}

public static class RoomDirection
{
    /// <summary>Something that can be done: the program acts on the signal.</summary>
    public const string Command = "command";
    /// <summary>Something that can be read: the program sets the signal.</summary>
    public const string Feedback = "feedback";
}

/// <summary>
/// Where a device or role came from. Only a person makes an item confirmed (<see cref="RoomModels.Confirm"/>); until then it is a suggestion:
/// it is marked in what the reader says and never used for an action.
/// </summary>
/// <param name="Confidence">For a proposed item: 0 to 1.</param>
/// <param name="Evidence">For a proposed item: what in the program suggested it, in plain words.</param>
public sealed record RoomOrigin(bool Confirmed = false, string? ConfirmedBy = null, DateTimeOffset? ConfirmedAt = null, double? Confidence = null,
    IReadOnlyList<string>? Evidence = null);

/// <summary>
/// One named state or choice of a role: "on", "HDMI 2", "up".
/// For feedback it holds while <see cref="When"/> (a <see cref="SignalExpression"/>) is true, or while the signal equals <see cref="Value"/>
/// (a digital signal with no value: while it is high). For a command it says what to do: pulse a digital signal, or set one to <see cref="Value"/>.
/// </summary>
/// <param name="Control">The signal or generated-panel control (<c>IPID03.d10</c>); empty = the role's.</param>
/// <param name="Do">For a command: <c>pulse</c> or <c>set</c>; empty = set when there is a value, else pulse.</param>
public sealed record RoomValue(string Name, string? Control = null, string? Value = null, string? When = null, string? Do = null)
{
    public const string Pulse = "pulse", Set = "set";
    [JsonIgnore] public string Action => string.IsNullOrEmpty(Do) ? (Value == null ? Pulse : Set) : Do;
}

/// <summary>
/// What a signal means: power feedback, the input command and so on. The room and each device have at most one role per
/// <see cref="Meaning"/> and <see cref="Direction"/>, so a question has one answer; its reference is <c>room/power-feedback</c> or <c>display-1/input-command</c>.
/// </summary>
/// <param name="Control">The signal or generated-panel control the role is on, when one signal carries all of it.</param>
/// <param name="Values">The states or choices. May be left out for on/off roles on one digital signal (high = on) and for a volume level.</param>
/// <param name="Min">For a volume level: the signal's value at 0 % (default 0). A negative minimum means the analog signal is signed.</param>
/// <param name="Max">For a volume level: the signal's value at 100 % (default 65535).</param>
public sealed record RoomRole(string Meaning, string Direction, string? Control = null, IReadOnlyList<RoomValue>? Values = null, int? Min = null, int? Max = null)
{
    public RoomOrigin Origin { get; init; } = new();
    [JsonIgnore] public string Id => $"{Meaning}-{Direction}";
    [JsonIgnore] public bool IsCommand => Direction == RoomDirection.Command;
    [JsonIgnore] public IReadOnlyList<RoomValue> ValueList => Values ?? [];

    /// <summary>Every signal or control the role names, each with whether it is driven (a command) or read.</summary>
    public IEnumerable<string> Controls()
    {
        if (!string.IsNullOrEmpty(Control)) yield return Control;
        foreach (var v in ValueList)
        {
            if (!string.IsNullOrEmpty(v.Control)) yield return v.Control;
            if (!string.IsNullOrEmpty(v.When) && SignalExpression.TryParse(v.When, out var e, out _))
                foreach (var s in e!.Signals) yield return s;
        }
    }
}

/// <summary>How the program reaches a device: a COM port key (<c>IP-ID-11/Slot-08/COM-01</c>), a socket endpoint (<c>10.0.0.5:4352</c>) or an IP ID (<c>03</c>).</summary>
public sealed record RoomConnection(string? ComPort = null, string? Socket = null, string? IpId = null)
{
    [JsonIgnore] public bool Empty => string.IsNullOrEmpty(ComPort) && string.IsNullOrEmpty(Socket) && string.IsNullOrEmpty(IpId);
}

public sealed record RoomDevice(string Id, string Name, string Kind, string? Maker = null, string? Model = null, RoomConnection? Connection = null,
    IReadOnlyList<RoomRole>? Roles = null)
{
    public RoomOrigin Origin { get; init; } = new();
    [JsonIgnore] public IReadOnlyList<RoomRole> RoleList => Roles ?? [];
}

/// <summary>The signals the model used and their kinds when they were bound, so a changed program can be told from a mistake.</summary>
public sealed record RoomBaseline(string Program, IReadOnlyDictionary<string, SigKind> Signals);

/// <summary>What a slot's signals mean in the room it runs: the room's name and type, its devices, and the roles of signals on both.</summary>
/// <param name="Revision">Goes up with every save, so an editor (or a plan) can tell the model changed under it.</param>
public sealed record RoomModel(string Name = "", string Type = "", IReadOnlyList<RoomRole>? Roles = null, IReadOnlyList<RoomDevice>? Devices = null,
    RoomBaseline? Baseline = null, long Revision = 0)
{
    public const int CurrentVersion = 1, MaxDevices = 100, MaxValues = 64, MaxNameLength = 60, MaxControlLength = 300, MaxEvidence = 8;
    public const string RoomOwner = "room";

    public int Version { get; init; } = CurrentVersion;
    [JsonIgnore] public IReadOnlyList<RoomRole> RoleList => Roles ?? [];
    [JsonIgnore] public IReadOnlyList<RoomDevice> DeviceList => Devices ?? [];
    [JsonIgnore] public bool Empty => RoleList.Count == 0 && DeviceList.Count == 0;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    /// <summary>Reads a model from JSON and checks it. Throws <see cref="ArgumentException"/> with a readable message.</summary>
    public static RoomModel FromJson(string json)
    {
        try { return (JsonSerializer.Deserialize<RoomModel>(json, Json) ?? throw new ArgumentException("The room model is empty.")).Validated(); }
        catch (JsonException e) { throw new ArgumentException($"The room model isn't valid JSON: {e.Message}"); }
    }

    /// <summary>Every role with its reference (<c>room/power-command</c>) and the device it is on (null for the room).</summary>
    public IEnumerable<(string Ref, RoomDevice? Device, RoomRole Role)> AllRoles()
    {
        foreach (var r in RoleList) yield return ($"{RoomOwner}/{r.Id}", null, r);
        foreach (var d in DeviceList)
            foreach (var r in d.RoleList) yield return ($"{d.Id}/{r.Id}", d, r);
    }

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The model with names trimmed and missing device ids made. Throws <see cref="ArgumentException"/> for anything that has no clear meaning.
    /// Whether the signals exist is not checked here: see <see cref="RoomModelCheck"/>.
    /// </summary>
    public RoomModel Validated()
    {
        if (Version is < 1 or > CurrentVersion) throw new ArgumentException($"This room model is version {Version}; this OpenVP reads version {CurrentVersion}.");
        var devices = new List<RoomDevice>();
        var ids = new HashSet<string>(StringComparer.Ordinal) { RoomOwner };
        if (DeviceList.Count > MaxDevices) throw new ArgumentException($"At most {MaxDevices} devices.");
        // Ids that were given are taken first, so a made-up one can't collide with a later one.
        foreach (var d in DeviceList)
        {
            if (d == null) throw new ArgumentException("A device is empty.");
            if (string.IsNullOrWhiteSpace(d.Id)) continue;
            if (!IdPattern.IsMatch(d.Id)) throw new ArgumentException($"\"{d.Id}\" isn't a device id: use small letters, digits and dashes (up to 40).");
            if (!ids.Add(d.Id)) throw new ArgumentException($"Two devices have the id \"{d.Id}\" (\"{RoomOwner}\" is taken by the room).");
        }
        foreach (var d in DeviceList)
        {
            var kind = (d.Kind ?? "").Trim().ToLowerInvariant();
            if (!RoomKinds.All.Contains(kind)) throw new ArgumentException($"\"{d.Kind}\" isn't a kind of device. Use one of: {string.Join(", ", RoomKinds.All)}.");
            var name = Clean(d.Name, "device name");
            if (name.Length == 0) throw new ArgumentException("Give every device a name.");
            var id = string.IsNullOrWhiteSpace(d.Id) ? UniqueId(name, ids) : d.Id;
            devices.Add(d with
            {
                Id = id, Name = name, Kind = kind, Maker = Optional(d.Maker, "maker"), Model = Optional(d.Model, "model"),
                Connection = Check(d.Connection, name), Roles = CheckRoles(d.RoleList, name, RoomMeaning.ForDevice), Origin = Check(d.Origin)
            });
        }
        var twice = devices.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (twice != null) throw new ArgumentException($"Two devices are called \"{twice.Key}\". Give them different names, so it is clear which one is meant.");
        return this with
        {
            Version = CurrentVersion, Name = Clean(Name, "room name"), Type = Clean(Type, "room type"), Roles = CheckRoles(RoleList, "the room", RoomMeaning.ForRoom),
            Devices = devices, Revision = Math.Max(0, Revision),
            Baseline = Baseline?.Signals == null ? null : Baseline with { Program = Baseline.Program ?? "" }
        };
    }

    internal static string UniqueId(string name, HashSet<string> taken)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = "device";
        if (slug.Length > 34) slug = slug[..34].Trim('-');
        var id = slug;
        for (var n = 2; !taken.Add(id); n++) id = $"{slug}-{n}";
        return id;
    }

    private static RoomOrigin Check(RoomOrigin? o) => o == null ? new() : o with
    {
        Confidence = o.Confidence is { } c && double.IsFinite(c) ? Math.Clamp(c, 0, 1) : null,
        Evidence = o.Evidence?.Where(e => !string.IsNullOrWhiteSpace(e)).Take(MaxEvidence).Select(e => e.Length > 300 ? e[..300] : e).ToList()
    };

    private static RoomConnection? Check(RoomConnection? c, string device)
    {
        if (c == null) return null;
        var ip = Optional(c.IpId, "IP ID");
        if (ip != null)
        {
            try { ip = PanelUi.ParseIpId(ip).ToString("X2", CultureInfo.InvariantCulture); }
            catch (PanelUiException) { throw new ArgumentException($"{device}: an IP ID is two hex digits, 01 to FE."); }
        }
        var next = new RoomConnection(Optional(c.ComPort, "COM port", MaxControlLength), Optional(c.Socket, "socket endpoint", MaxControlLength), ip);
        return next.Empty ? null : next;
    }

    private static List<RoomRole> CheckRoles(IReadOnlyList<RoomRole> roles, string owner, IReadOnlyList<string> meanings)
    {
        var res = new List<RoomRole>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in roles)
        {
            if (r == null) throw new ArgumentException($"A role of {owner} is empty.");
            var meaning = (r.Meaning ?? "").Trim().ToLowerInvariant();
            var dir = (r.Direction ?? "").Trim().ToLowerInvariant();
            if (!meanings.Contains(meaning)) throw new ArgumentException($"\"{r.Meaning}\" isn't something {owner} can have. Use one of: {string.Join(", ", meanings)}.");
            if (dir is not (RoomDirection.Command or RoomDirection.Feedback)) throw new ArgumentException($"The {meaning} role of {owner} needs a direction: command or feedback.");
            var what = $"The {meaning} {dir} of {owner}";
            var command = dir == RoomDirection.Command;
            if (command && RoomMeaning.ReadOnly(meaning)) throw new ArgumentException($"{what}: {meaning} can only be read, so it has to be feedback.");
            if (!seen.Add(meaning + dir)) throw new ArgumentException($"{owner} has two {meaning} {dir} roles. Put all the choices in one.");
            var control = Optional(r.Control, "signal", MaxControlLength);
            if (r.ValueList.Count > MaxValues) throw new ArgumentException($"{what} has more than {MaxValues} values.");

            var values = new List<RoomValue>();
            foreach (var v in r.ValueList)
            {
                if (v == null) throw new ArgumentException($"{what} has an empty value.");
                var n = Clean(v.Name, "value name");
                if (n.Length == 0) throw new ArgumentException($"{what}: give every value a name, such as \"on\" or \"HDMI 1\".");
                if (values.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"{what} has two values called \"{n}\".");
                if (RoomMeaning.Pair(meaning) is not null || meaning == RoomMeaning.Position) n = n.ToLowerInvariant();
                var c = Optional(v.Control, "signal", MaxControlLength);
                var when = string.IsNullOrWhiteSpace(v.When) ? null : v.When.Trim();
                var act = string.IsNullOrWhiteSpace(v.Do) ? null : v.Do.Trim().ToLowerInvariant();
                if (v.Value is { Length: > MaxControlLength }) throw new ArgumentException($"{what}, \"{n}\": the value is too long.");
                if (command)
                {
                    if (when != null) throw new ArgumentException($"{what}, \"{n}\": a condition belongs on feedback; a command needs a signal.");
                    if ((c ?? control) == null) throw new ArgumentException($"{what}, \"{n}\": say which signal does it.");
                    if (act is not (null or RoomValue.Pulse or RoomValue.Set)) throw new ArgumentException($"{what}, \"{n}\": do is pulse or set, not \"{v.Do}\".");
                    if (act == RoomValue.Set && v.Value == null) throw new ArgumentException($"{what}, \"{n}\": say which value to set.");
                }
                else
                {
                    act = null;
                    if (when != null)
                    {
                        if (!SignalExpression.TryParse(when, out var e, out var err)) throw new ArgumentException($"{what}, \"{n}\": {err}");
                        if (e!.ForMs > 0) throw new ArgumentException($"{what}, \"{n}\": \"for\" can't be used here, because the state is read at one moment.");
                        if (e.Signals.Count == 0) throw new ArgumentException($"{what}, \"{n}\": the condition reads no signal.");
                    }
                    else if ((c ?? control) == null) throw new ArgumentException($"{what}, \"{n}\": give a condition, or a signal and its value.");
                }
                values.Add(new RoomValue(n, c, v.Value, when, act));
            }

            int? min = null, max = null;
            if (meaning == RoomMeaning.Volume)
            {
                min = r.Min; max = r.Max;
                if ((min ?? 0) >= (max ?? 65535)) throw new ArgumentException($"{what}: the minimum has to be below the maximum.");
                if ((min ?? 0) < short.MinValue || (max ?? 65535) > (min < 0 ? short.MaxValue : ushort.MaxValue)) throw new ArgumentException($"{what}: the range doesn't fit an analog signal.");
                if (!command && (control == null || values.Count > 0)) throw new ArgumentException($"{what} needs one signal with the level, and no values.");
                if (command && control == null && values.Count == 0) throw new ArgumentException($"{what} needs a level signal, or up and down.");
            }
            else if (values.Count == 0)
            {
                if (control == null) throw new ArgumentException($"{what} names no signal.");
                var bare = !command && (RoomMeaning.Pair(meaning) != null || meaning == RoomMeaning.Error);
                if (!bare) throw new ArgumentException($"{what} needs named values, such as {(meaning is RoomMeaning.Input or RoomMeaning.Source ? "\"HDMI 1\"" : meaning == RoomMeaning.Position ? "\"up\" and \"down\"" : "\"on\" and \"off\"")}.");
            }
            res.Add(new RoomRole(meaning, dir, control, values.Count == 0 ? null : values, min, max) { Origin = Check(r.Origin) });
        }
        return res;
    }

    private static string? Optional(string? s, string what, int max = MaxNameLength) => Clean(s, what, max) is { Length: > 0 } t ? t : null;

    private static string Clean(string? s, string what, int max = MaxNameLength)
    {
        var t = (s ?? "").Trim();
        if (t.Length > max) throw new ArgumentException($"A {what} can be at most {max} characters.");
        if (t.Any(char.IsControl)) throw new ArgumentException($"A {what} can't have line breaks or control characters.");
        return t;
    }
}
