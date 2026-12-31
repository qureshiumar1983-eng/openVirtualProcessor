using System.Text.Json;
using OpenVP.Core.RoomAccess;

namespace OpenVP.Core.RoomHelp;

/// <summary>
/// "Let support in": the room's side of <see cref="LiveHelp"/>, and the only place where it can be asked for. Off until a person turns it on for the room. Through the internet
/// nobody can ask, because then nothing says that they are in the room; ending it is always possible.
/// </summary>
public sealed class RoomHelpSupport(LiveHelp help) : IRoomHelpSection
{
    /// <summary>Somebody in the room asked or ended it: what happened, the slot and a sentence.</summary>
    public event Action<string, int, string>? Happened;

    public string Id => "support";
    public int Order => 80;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit> { ["ask"] = new(6, TimeSpan.FromMinutes(10)), ["end"] = new(60, TimeSpan.FromMinutes(1)) };

    public object? Read(RoomHelpVisit visit)
    {
        var now = help.Get(visit.Slot);
        if (now == null && (!visit.Link.LiveHelp || visit.FromInternet)) return null;
        // Who it is stays out, as on the rest of this page; the room heard it on the phone.
        return new { state = now == null ? "off" : now.Active ? "active" : "waiting", id = now?.Id, until = now?.Until, choices = LiveHelp.Choices, minutes = LiveHelp.DefaultMinutes };
    }

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        if (action == "end")
        {
            if (help.EndFromRoom(visit.Slot) is { } was) Happened?.Invoke("share.help.end", visit.Slot, was.Active ? $"Someone in the room of slot {visit.Slot} ended the live help by {was.By}" : $"Someone in the room of slot {visit.Slot} took back the request for live help");
            return new { state = "off" };
        }
        if (visit.FromInternet) throw new RoomHelpRefused(403, "Support can only be let in from the room's own network. Connect to its Wi-Fi and open the page again.");
        var minutes = !body.TryGetProperty("minutes", out var m) ? LiveHelp.DefaultMinutes : m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out var i) ? i : throw RoomHelpRefused.Bad();
        try
        {
            var (view, code) = help.Ask(visit.Slot, visit.Link.Id, minutes);
            Happened?.Invoke("share.help.ask", visit.Slot, $"Someone in the room of slot {visit.Slot} asked for live help, for {minutes} minutes");
            return new { id = view.Id, code, until = view.Until, minutes };
        }
        catch (RoomAccessException e) { throw new RoomHelpRefused(e.Status, e.Message); }
    }
}
