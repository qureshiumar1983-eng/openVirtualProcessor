using System.Globalization;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Power;

/// <summary>
/// Whether somebody may be using a room, for what OpenVP does by itself: the room's own signal says so, a meeting is on or near, something in it is on, a source is chosen, there is
/// a call, a panel was touched lately, or the program has just sent something out of the ordinary. When OpenVP has only just started it can't know, so the room counts as in use
/// for the same time.
/// </summary>
/// <param name="idleFor">How long no panel was touched; replaced in tests.</param>
/// <param name="meeting">Says that a meeting goes on or begins within the time, by the room's calendar.</param>
public sealed class RoomUse(Processor processor, RoomModels? rooms, Func<ProgramSlot, TimeSpan>? idleFor = null, Func<int, TimeSpan, string?>? meeting = null)
{
    /// <summary>A meeting that begins this soon counts already.</summary>
    public static readonly TimeSpan Soon = TimeSpan.FromMinutes(30);

    /// <summary>For what nobody has asked for.</summary>
    /// <param name="except">A device that is broken: what it says about itself, and what the program sends it, doesn't count.</param>
    /// <returns>A sentence, or null when nothing says that the room is in use.</returns>
    public string? Why(int slot, TimeSpan idle, string? except = null) => ForAPerson(slot, idle, except) ?? Call(slot) ?? Traffic(slot, idle, except);

    /// <summary>For a person, who is asked and may know better: without what is only a guess.</summary>
    public string? ForAPerson(int slot, TimeSpan idle, string? except = null)
    {
        var s = processor.Slot(slot);
        if (Booked(slot) is { } booked) return booked;
        if (rooms?.State(slot) is { } state)
        {
            static bool Is(RoomStateItem i, string meaning, string value) => i.Meaning == meaning && i is { Known: true, Stale: false } && i.Value == value;
            static bool On(RoomStateItem i) => Is(i, RoomMeaning.Power, "on");
            // A source stays chosen when a room is off, so it says nothing then.
            static RoomStateItem? Chosen(IReadOnlyList<RoomStateItem> items) => items.Any(i => Is(i, RoomMeaning.Power, "off")) ? null
                : items.FirstOrDefault(i => i is { Meaning: RoomMeaning.Source or RoomMeaning.Input, Known: true, Stale: false } && !i.Value.Equals("none", StringComparison.OrdinalIgnoreCase) && !i.Value.Equals("off", StringComparison.OrdinalIgnoreCase));
            var others = state.Devices.Where(d => d.Id != except && !d.Name.Equals(except, StringComparison.OrdinalIgnoreCase)).ToList();
            if (state.Room.Any(On)) return "The room is on.";
            if (others.FirstOrDefault(d => d.Items.Any(On)) is { } on) return $"Something in the room is on: {on.Name}.";
            if (state.Room.Any(i => Is(i, RoomMeaning.Call, "in a call")) || others.Any(d => d.Items.Any(i => Is(i, RoomMeaning.Call, "in a call")))) return "The room is in a call.";
            if (Chosen(state.Room) is { } source) return $"A source is chosen in the room: {source.Value}.";
            if (!state.Room.Any(i => Is(i, RoomMeaning.Power, "off")) && others.FirstOrDefault(d => Chosen(d.Items) != null) is { } showing) return $"Something in the room shows a source: {showing.Name}.";
        }
        var quiet = idleFor?.Invoke(s) ?? s.Touches.IdleFor;
        if (quiet >= idle) return null;
        return s.Touches.Last != null ? $"A panel was touched {For(quiet)} ago." : $"OpenVP has watched the room's panels for only {For(quiet)}.";
    }

    /// <summary>The room's own signal, or its calendar, says that somebody is there or will be soon.</summary>
    public string? Booked(int slot) => rooms?.InUse(slot) == true ? "The room's own signal says that it is in use." : meeting?.Invoke(slot, Soon);

    private static string For(TimeSpan t) => t.TotalMinutes < 2 ? "a moment" : t.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes";

    // A room model may say nothing about calls. Then the names of the program's signals do, and only for what nobody asked for.
    private string? Call(int slot)
    {
        IReadOnlyList<SignalInfo> all;
        try { if (processor.Slot(slot) is not { State: SlotState.Running, Runtime: { } rt }) return null; all = rt.GetSignals(); }
        catch (Exception) { return "The program doesn't say what its signals are now, so there may be a call."; }
        return all.Any(s => s is { Kind: SigKind.Digital, Value: true } && SaysCall(s.Name)) ? "A signal of the program says that there is a call." : null;
    }

    /// <summary>Whether a digital signal of this name, when it is high, says that a call is going on.</summary>
    public static bool SaysCall(string name)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])").Select(m => m.Value.ToLowerInvariant()).ToList();
        bool Has(params string[] any) => any.Any(words.Contains);
        if (Has("no", "not", "idle", "end", "press", "button", "btn", "enable", "enabled", "missed")) return false;
        return Has("offhook", "incall") || (Has("off") && Has("hook")) || (Has("call", "conference", "conf") && Has("in", "active", "connected", "progress", "ongoing"));
    }

    private string? Traffic(int slot, TimeSpan idle, string? except)
    {
        var io = processor.Slot(slot).Io;
        var broken = except == null ? null : (io.DeviceWatches.Find(except) ?? (rooms?.Get(slot)?.DeviceList.FirstOrDefault(d => d.Id == except) is { } d ? io.DeviceWatches.Find(d.Name) : null))?.Watch.Target;
        bool Broken(string target) => broken != null && (target.Equals(broken, StringComparison.OrdinalIgnoreCase) || target.EndsWith("/" + broken, StringComparison.OrdinalIgnoreCase) || target.Equals(broken.Replace("[", "").Replace("]", ""), StringComparison.OrdinalIgnoreCase));
        return io.Talk.Last(Broken) is { } last && last.Ago < idle ? $"The program sent something new to {(last.Target.Length == 0 ? "a device" : last.Target)} {For(last.Ago)} ago, as it does when somebody uses the room." : null;
    }

    /// <summary>
    /// Why nobody could tell whether somebody is in the room, or null: no confirmed feedback says whether it is occupied or whether anything in it is on. A long presentation touches
    /// no panel, so then OpenVP takes no power and restarts no program by itself.
    /// </summary>
    /// <param name="except">The broken device: what it says about itself is no answer.</param>
    /// <param name="programDown">A program that isn't running can't say anything, and restarting it takes nothing away.</param>
    public string? CantTell(int slot, string? except = null, bool programDown = false)
    {
        const string how = " Open the room model (Monitor, Room model), and confirm the signal that says whether the room is in use, or whether its display is on.";
        var m = rooms?.Get(slot);
        var roles = m == null ? [] : m.AllRoles().Where(r => r.Role is { IsCommand: false, Origin.Confirmed: true } && r.Device?.Origin.Confirmed != false && r.Device?.Id != except && r.Device?.Name.Equals(except, StringComparison.OrdinalIgnoreCase) != true
            && r.Role.Meaning is RoomMeaning.Occupied or RoomMeaning.Power).ToList();
        if (roles.Count == 0) return "OpenVP doesn't do this by itself here, because nothing confirmed tells it whether somebody is in the room: a long presentation touches no panel." + how;
        if (processor.Slot(slot).State != SlotState.Running) return programDown ? null : "The program isn't running, so nothing tells whether somebody is in the room.";
        var state = rooms!.State(slot);
        return state.Room.Concat(state.Devices.Where(d => d.Id != except && !d.Name.Equals(except, StringComparison.OrdinalIgnoreCase)).SelectMany(d => d.Items))
            .Any(i => i is { Meaning: RoomMeaning.Occupied or RoomMeaning.Power, Known: true, Stale: false, Confirmed: true }) ? null
            : "The signals that say whether somebody is in the room can't be read now, so OpenVP doesn't do this by itself.";
    }
}

/// <summary>Things that only a person may allow: not an assistant, a script with a token, or a call through the hub.</summary>
public static class PersonOnly
{
    public static bool Is(Security.Principal? p) => p is { ViaHub: false, Kind: Security.PrincipalKind.User or Security.PrincipalKind.Local or Security.PrincipalKind.Key };
    public const string Message = "Only a person can do this, signed in to the console. An API token can't.";
}
