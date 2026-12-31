using System.Globalization;
using System.Text.Json;
using OpenVP.Core.RoomAccess;
using OpenVP.Core.Security;

namespace OpenVP.Core.RoomHelp;

/// <summary>"Use this phone as the touch panel": only there while a panel that an integrator allowed is offline.</summary>
public sealed class RoomHelpBackup : IRoomHelpSection
{
    private readonly BackupPanels _panels;
    private readonly SlotLocks _locks;

    public RoomHelpBackup(BackupPanels panels, SlotLocks locks, RoomHelpLinks links)
    {
        _panels = panels; _locks = locks;
        links.Ended += panels.EndFrom;
    }

    /// <summary>A phone became the panel: the slot and the panel's name.</summary>
    public event Action<int, string, DateTimeOffset>? Opened;

    public string Id => "panel";
    public int Order => 15;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit> { ["open"] = new(10, TimeSpan.FromMinutes(10)) };

    public object? Read(RoomHelpVisit visit)
    {
        var offers = _panels.Offers(visit.Slot, visit.FromInternet);
        if (offers.Count == 0) return null;
        return new { locked = _locks.Get(visit.Slot) != null, panels = offers.Select(o => new { id = o.IpId.ToString("X2", CultureInfo.InvariantCulture), name = RoomHelpService.Plain(o.Name), until = o.Until }).ToList() };
    }

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        if (!uint.TryParse(RoomHelpService.Text(body, "panel"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ipId)) throw RoomHelpRefused.Bad();
        // Whoever locked the room didn't mean strangers with a phone.
        if (_locks.Get(visit.Slot) != null) throw new RoomHelpRefused(423, "This room is locked right now, so its panel can't be opened from here. Call the person who looks after the room.");
        try
        {
            var (link, name, made) = _panels.Open(visit.Slot, ipId, visit.FromInternet, visit.Link.Id);
            if (!visit.StillOpen) { _panels.EndFrom(visit.Link.Id); throw new RoomHelpRefused(410, RoomHelpService.Gone); }
            if (made) Opened?.Invoke(visit.Slot, name, link.ExpiresAt!.Value);
            return new { path = "/s/" + link.Token, until = link.ExpiresAt };
        }
        catch (RoomAccessException e) { throw new RoomHelpRefused(e.Status, e.Message); }
    }
}
