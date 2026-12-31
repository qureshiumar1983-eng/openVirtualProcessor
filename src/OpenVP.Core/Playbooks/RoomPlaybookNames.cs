using OpenVP.Core.Rooms;

namespace OpenVP.Core.Playbooks;

/// <summary>
/// Answers the named signals of playbooks (<c>@display.on</c>, <c>@room.power-on</c>) from the slot's room model, using only what a person confirmed. It never
/// guesses: with two displays and nothing that says which one is meant, with feedback the program never set, or with a device that is offline, there is no answer,
/// and the playbook asks the person instead. "The display" is the display or projector the fault is about, else the only one; the same goes for the microphone.
/// The room's sound is the room's own mute.
/// </summary>
public sealed class RoomPlaybookNames(RoomModels rooms, TestPictures? pictures = null) : IPlaybookNames
{
    private static readonly string[] Displays = [RoomKinds.Display, RoomKinds.Projector], Mics = [RoomKinds.Microphone];

    public PlaybookNameState? State(PlaybookSituation where, string name)
    {
        switch (name)
        {
            case PlaybookNames.TestPictureOpen: return pictures == null ? null : new(pictures.Open(where.Slot));
            case PlaybookNames.TestPictureSelected: return pictures == null ? null : new(pictures.Selected(where.Slot));
            case PlaybookNames.AudioLow:
                return rooms.Get(where.Slot) == null || rooms.State(where.Slot).Room.FirstOrDefault(i => i.Meaning == RoomMeaning.Volume) is not { } level ? null
                    : new(level is { Known: true, Percent: { } p } ? p <= 5 : null);
        }
        var (kinds, meaning, yes) = name switch
        {
            PlaybookNames.RoomOn => ((string[]?)null, RoomMeaning.Power, "on"),
            PlaybookNames.AudioMuted => (null, RoomMeaning.Mute, "on"),
            PlaybookNames.DisplayOn => (Displays, RoomMeaning.Power, "on"),
            PlaybookNames.DisplayOnline => (Displays, RoomMeaning.Online, "online"),
            PlaybookNames.MicMuted => (Mics, RoomMeaning.Mute, "on"),
            PlaybookNames.DeviceOnline => ([], RoomMeaning.Online, "online"),
            _ => (null, "", "")
        };
        if (meaning.Length == 0 || rooms.Get(where.Slot) is not { } model) return null;
        string? device = null;
        if (kinds != null && (device = (kinds.Length == 0 ? About(model, where) : Pick(model, where, kinds))?.Id) == null) return null;
        var state = rooms.State(where.Slot);
        var items = device == null ? state.Room : state.Devices.FirstOrDefault(d => d.Id == device)?.Items;
        if (items?.FirstOrDefault(i => i.Meaning == meaning) is not { } item) return null;
        // Given by its IP ID, OpenVP's own connection can still tell.
        if (name == PlaybookNames.DeviceOnline && !item.Known && where.DeviceId != device) return null;
        // What an offline device last said isn't how it is now.
        return new(item.Known && !item.Stale ? item.Value == yes : null);
    }

    /// <summary>The button for a command, looked up when it is about to be pressed: the room model may only have a toggle, which is right only while the thing is off.</summary>
    public string? Find(PlaybookSituation where, string name)
    {
        var (kinds, action) = name switch
        {
            PlaybookNames.RoomPowerOn => ((string[]?)null, "on"),
            PlaybookNames.AudioMuteOff => (null, "unmute"),
            PlaybookNames.DisplayPowerOn => (Displays, "on"),
            PlaybookNames.MicMuteOff => (Mics, "unmute"),
            _ => (null, "")
        };
        if (action.Length == 0 || rooms.Get(where.Slot) is not { } model) return null;
        var target = RoomModel.RoomOwner;
        if (kinds != null)
        {
            if (Pick(model, where, kinds) is not { } d) return null;
            target = d.Id;
        }
        // A playbook presses: a command that sets a value and leaves it there isn't a press.
        return rooms.Plan(where.Slot, new RoomActionRequest(action, target)) is { Ok: true, Steps: [{ Do: RoomValue.Pulse } step] } ? step.Signal : null;
    }

    /// <summary>The situation with what the room model knows about its device and room filled in. What the caller gave is kept.</summary>
    public PlaybookSituation Complete(PlaybookSituation where)
    {
        if (rooms.Get(where.Slot) is not { } model) return where;
        // The type has no confirmation of its own; it counts once a person has gone through the model.
        if (string.IsNullOrWhiteSpace(where.RoomType) && model.Type.Length > 0 && (model.RoleList.Any(r => r.Origin.Confirmed) || model.DeviceList.Any(d => d.Origin.Confirmed)))
            where = where with { RoomType = model.Type };
        return About(model, where) is not { } d ? where : where with
        {
            DeviceKind = Given(where.DeviceKind) ?? (d.Kind switch { RoomKinds.TouchPanel => "touch-panel", RoomKinds.Other => null, var k => k }),
            Maker = Given(where.Maker) ?? d.Maker, Model = Given(where.Model) ?? d.Model
        };
        static string? Given(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static RoomDevice? Pick(RoomModel model, PlaybookSituation where, string[] kinds)
    {
        if (About(model, where) is { } d && kinds.Contains(d.Kind)) return d;
        var all = model.DeviceList.Where(x => x.Origin.Confirmed && kinds.Contains(x.Kind)).ToList();
        return all.Count == 1 ? all[0] : null;
    }

    /// <summary>The confirmed device the situation is about: by its id or name in the room model, else by its IP ID.</summary>
    internal static RoomDevice? About(RoomModel model, PlaybookSituation where)
    {
        if (where.DeviceId?.Trim() is not { Length: > 0 } id) return null;
        var devices = model.DeviceList.Where(d => d.Origin.Confirmed).ToList();
        if ((devices.FirstOrDefault(d => d.Id == id) ?? devices.FirstOrDefault(d => d.Name.Equals(id, StringComparison.OrdinalIgnoreCase))) is { } named) return named;
        if (id.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) id = id[2..];
        var at = devices.Where(d => d.Connection?.IpId is { } ip && ip.Equals(id.PadLeft(2, '0'), StringComparison.OrdinalIgnoreCase)).ToList();
        return at.Count == 1 ? at[0] : null;
    }
}
