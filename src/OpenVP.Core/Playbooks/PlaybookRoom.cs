using System.Globalization;

namespace OpenVP.Core.Playbooks;

/// <summary>What is known about a fault: which slot, which device, what kind of room, and what made someone look. Leave out what isn't known.</summary>
public sealed record PlaybookSituation
{
    public int Slot { get; init; }
    /// <summary>Which device it is about, in the words of whoever supplies the names: a device id, or the IP ID of a panel or device ("03").</summary>
    public string? DeviceId { get; init; }
    public string? DeviceKind { get; init; }
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public string? RoomType { get; init; }
    public IReadOnlyList<string> Symptoms { get; init; } = [];
    public string? AlertKind { get; init; }
    public string? FailedTest { get; init; }
}

/// <summary>
/// Turns a named signal ("display.online", written <c>@display.online</c> in a playbook) into the signal or control of this program, so one playbook works
/// in every room. This is where a room model plugs in.
/// </summary>
public interface IPlaybookNames
{
    /// <summary>The program's signal, or control id or label, for a name (without the @) in this situation; null when this room has none.</summary>
    string? Find(PlaybookSituation where, string name);
    /// <summary>Whether a name is so, when more than one signal's value says it. Null: not answered here, so <see cref="Find"/> is asked for a signal.</summary>
    PlaybookNameState? State(PlaybookSituation where, string name) => null;
}

/// <param name="IsSo">True or false, or null when it can't be told now.</param>
public readonly record struct PlaybookNameState(bool? IsSo);

/// <summary>The values a condition needs, read at one moment.</summary>
/// <param name="Values">What could be read, by the name asked for (with its @).</param>
/// <param name="Missing">The <c>@names</c> nothing in this room answers to. A name that is in neither list isn't there now but may come (the program is starting).</param>
/// <param name="Running">Whether the slot's program is running.</param>
/// <param name="MayCome">A value that isn't there now can still come as long as the check has time: a watched device nobody has talked to yet.</param>
public sealed record PlaybookReading(IReadOnlyDictionary<string, object> Values, IReadOnlyList<string> Missing, bool Running, bool MayCome = false);

/// <summary>What playbooks read of a room. <see cref="SlotPlaybookRoom"/> is the real one.</summary>
public interface IPlaybookRoom
{
    PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names);
    /// <summary>The program's control for a name in a playbook: a <c>@name</c> is looked up, anything else is returned as it is. Null when this room has none.</summary>
    string? Control(PlaybookSituation where, string name);
}

/// <summary>The named signals the built-in playbooks use, and the ones OpenVP answers by itself. A room model can offer any others.</summary>
public static class PlaybookNames
{
    /// <summary>Answered by OpenVP: the slot's program is running.</summary>
    public const string ProgramRunning = "program.running";
    /// <summary>Answered by OpenVP when the situation's device is an IP ID of the slot: that panel or device is connected.</summary>
    public const string DeviceOnline = "device.online";
    /// <summary>In a <c>reconnect</c> or <c>power-cycle</c> step: the device the fault is about.</summary>
    public const string Device = "device";

    public const string RoomOn = "room.on", RoomPowerOn = "room.power-on", DisplayOnline = "display.online", DisplayOn = "display.on", DisplayPowerOn = "display.power-on",
        AudioMuted = "audio.muted", AudioMuteOff = "audio.mute-off", MicMuted = "mic.muted", MicMuteOff = "mic.mute-off",
        AudioLow = "audio.low", TestPictureOpen = "test-picture.open", TestPictureSelected = "test-picture.selected";

    public static readonly (string Name, string Meaning)[] All =
    [
        (ProgramRunning, "The room's program is running (OpenVP knows this itself)"),
        (Device, "Only in a reconnect or power-cycle step: the device the fault is about"),
        (DeviceOnline, "The device the fault is about is connected (OpenVP knows this itself for a device in the IP table and for a watched device)"),
        (RoomOn, "High while the room is on"),
        (RoomPowerOn, "The button that turns the room on"),
        (DisplayOnline, "High while the display answers"),
        (DisplayOn, "High while the display is on"),
        (DisplayPowerOn, "The button that turns the display on"),
        (AudioMuted, "High while the room's sound is muted"),
        (AudioMuteOff, "The button that unmutes the room's sound"),
        (MicMuted, "High while the room's microphones are muted"),
        (MicMuteOff, "The button that unmutes the room's microphones"),
        (AudioLow, "The room's volume is at 5% or less"),
        (TestPictureOpen, "The test picture page is open and visible on a computer for this room (OpenVP knows this itself)"),
        (TestPictureSelected, "The room reports the source with the test picture as the selected one"),
    ];
}

/// <summary>Reads a slot's program for playbooks. It only looks: nothing runs in the slot and nothing is traced.</summary>
/// <param name="names">Looks up <c>@names</c>; null when nothing supplies them, so only the two OpenVP knows itself are there.</param>
public sealed class SlotPlaybookRoom(Processor processor, IPlaybookNames? names = null) : IPlaybookRoom
{
    public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> wanted)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        if (!processor.IsValidSlot(where.Slot)) return new(values, wanted.ToList(), false);
        var slot = processor.Slot(where.Slot);
        var running = slot.State == SlotState.Running;
        var missing = new List<string>();
        var mayCome = false;
        var fromProgram = new Dictionary<string, List<string>>(StringComparer.Ordinal); // the program's signal -> the names it was asked for as
        foreach (var name in wanted)
        {
            var signal = name;
            if (name.StartsWith('@'))
            {
                if (State(where, name[1..]) is { } state) { if (state.IsSo is { } so) values[name] = so; continue; }
                signal = Find(where, name[1..]);
                if (signal == null)
                {
                    if (!Known(slot, where, name[1..], out var v)) missing.Add(name); else if (v != null) values[name] = v; else mayCome = true;
                    continue;
                }
            }
            if (!fromProgram.TryGetValue(signal, out var asked)) fromProgram[signal] = asked = new();
            asked.Add(name);
        }
        if (fromProgram.Count > 0)
        {
            try { if (slot.Runtime is { } rt) foreach (var s in rt.GetSignals()) if (fromProgram.TryGetValue(s.Name, out var asked)) foreach (var n in asked) values[n] = s.Value; }
            catch (Exception) { /* a runtime that can't list its signals (being unloaded, for instance) has none to read now */ }
        }
        return new(values, missing, running, mayCome);
    }

    public string? Control(PlaybookSituation where, string name) => name == "@" + PlaybookNames.Device ? where.DeviceId : name.StartsWith('@') ? Find(where, name[1..]) : name;

    private string? Find(PlaybookSituation where, string name)
    {
        try { return names?.Find(where, name) is { Length: > 0 } s ? s : null; }
        catch (Exception) { return null; /* a lookup that fails has nothing to offer */ }
    }

    private PlaybookNameState? State(PlaybookSituation where, string name)
    {
        try { return names?.State(where, name); }
        catch (Exception) { return null; }
    }

    /// <summary>What OpenVP knows without a map of the room. The value is null when it can't be told now (the program hasn't registered the device yet).</summary>
    private static bool Known(ProgramSlot slot, PlaybookSituation where, string name, out object? value)
    {
        value = null;
        if (name == PlaybookNames.ProgramRunning) { value = slot.State == SlotState.Running; return true; }
        if (name != PlaybookNames.DeviceOnline || where.DeviceId is not { } id) return false;
        if (slot.Io.DeviceWatches.Find(id) is { State: not DeviceWatchState.Off, AnsweredBy: null } watch)
        {
            value = watch.State switch { DeviceWatchState.Healthy => true, DeviceWatchState.NotAnswering => false, _ => null };
            return true;
        }
        if (id.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) id = id[2..];
        if (id.Length is < 1 or > 2 || !uint.TryParse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var ip)) return false;
        value = slot.FindDevice(ip)?.Online;
        return true;
    }
}
