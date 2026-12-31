using System.Globalization;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Power;

/// <summary>
/// Whether somebody may be using a room, for what OpenVP does by itself: the room's own signal says so, something in it is on, or a panel was touched lately. When
/// OpenVP has only just started it can't know, so the room counts as in use for the same time.
/// </summary>
/// <param name="idleFor">How long no panel was touched; replaced in tests.</param>
public sealed class RoomUse(Processor processor, RoomModels? rooms, Func<ProgramSlot, TimeSpan>? idleFor = null)
{
    /// <param name="except">A device that is broken: what it says about itself doesn't count.</param>
    /// <returns>A sentence, or null when nothing says that the room is in use.</returns>
    public string? Why(int slot, TimeSpan idle, string? except = null)
    {
        var s = processor.Slot(slot);
        if (rooms?.InUse(slot) == true) return "The room's own signal says that it is in use.";
        if (rooms?.State(slot) is { } state)
        {
            static bool On(RoomStateItem i) => i is { Meaning: RoomMeaning.Power, Known: true, Stale: false, Value: "on" };
            if (state.Room.Any(On)) return "The room is on.";
            if (state.Devices.FirstOrDefault(d => d.Id != except && !d.Name.Equals(except, StringComparison.OrdinalIgnoreCase) && d.Items.Any(On)) is { } on) return $"Something in the room is on: {on.Name}.";
        }
        var quiet = idleFor?.Invoke(s) ?? s.Touches.IdleFor;
        if (quiet >= idle) return null;
        var ago = quiet.TotalMinutes < 2 ? "a moment" : quiet.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes";
        return s.Touches.Last != null ? $"A panel was touched {ago} ago." : $"OpenVP has watched the room's panels for only {ago}.";
    }
}

/// <summary>Things that only a person may allow: not an assistant, a script with a token, or a call through the hub.</summary>
public static class PersonOnly
{
    public static bool Is(Security.Principal? p) => p is { ViaHub: false, Kind: Security.PrincipalKind.User or Security.PrincipalKind.Local or Security.PrincipalKind.Key };
    public const string Message = "Only a person can do this, signed in to the console. An API token can't.";
}
