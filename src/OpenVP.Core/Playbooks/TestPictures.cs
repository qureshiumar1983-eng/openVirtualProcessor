using System.Text.RegularExpressions;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Playbooks;

/// <summary>A source the room model can select, for the person who opened the test picture to say which one that computer is.</summary>
/// <param name="Id"><c>room|Laptop</c> or <c>display-1|HDMI 2</c>.</param>
public sealed record TestPictureSource(string Id, string Name);

/// <summary>
/// Knows where the test picture page (<c>/testpicture.html</c>) is open: on the computers that say so every few seconds, for as long as they do. With the source a
/// person chose there and the slot's confirmed room model it can say how to put the picture on the display, and whether the room reports that source as selected.
/// In memory only and bounded; it has no timer. Safe to use from any thread.
/// </summary>
public sealed class TestPictures(RoomModels? rooms, Func<DateTimeOffset>? clock = null)
{
    public const int MaxPerSlot = 8;
    /// <summary>A page that hasn't been heard of for this long is closed, hidden, or its computer is asleep.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);

    private static readonly Regex ScreenId = new(@"^[a-z0-9]{8,32}\z", RegexOptions.CultureInvariant);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<(int Slot, string Screen), (string? Source, DateTimeOffset Seen)> _open = new();

    /// <summary>What the room model can select now, from what a person confirmed.</summary>
    public IReadOnlyList<TestPictureSource> Sources(int slot) => rooms == null ? [] :
        rooms.Actions(slot).Where(a => a.Action == "select").SelectMany(a =>
        {
            var owner = a.Ref.Split('/', 2)[0];
            return a.Values.Select(v => new TestPictureSource($"{owner}|{v}", owner == RoomModel.RoomOwner ? v : $"{v} ({a.Target})"));
        }).ToList();

    /// <summary>A page says that it shows the picture (or no longer does). Returns the source it now counts as: null when none was chosen or the room model doesn't have it.</summary>
    public string? Here(int slot, string? screen, string? source, bool visible)
    {
        if (screen == null || !ScreenId.IsMatch(screen)) throw new ArgumentException("\"screen\" is 8 to 32 lower-case letters and digits.");
        if (source != null && Sources(slot).All(s => s.Id != source)) source = null;
        lock (_open)
        {
            var now = _clock();
            foreach (var k in _open.Where(x => Gone(x.Value.Seen, now)).Select(x => x.Key).ToList()) _open.Remove(k);
            _open.Remove((slot, screen));
            if (!visible) return source;
            var mine = _open.Where(x => x.Key.Slot == slot).ToList();
            if (mine.Count >= MaxPerSlot) _open.Remove(mine.MinBy(x => x.Value.Seen).Key);
            _open[(slot, screen)] = (source, now);
        }
        return source;
    }

    private static bool Gone(DateTimeOffset seen, DateTimeOffset now) => now - seen > Fresh || now < seen;

    private List<string?> Now(int slot)
    {
        lock (_open) { var now = _clock(); return _open.Where(x => x.Key.Slot == slot && !Gone(x.Value.Seen, now)).Select(x => x.Value.Source).ToList(); }
    }

    public bool Open(int slot) => Now(slot).Count > 0;

    /// <summary>How to put the picture on the display. Null, with the reason, when nobody said which source it is, two pages say different things, or the room model can't do it.</summary>
    public (RoomPlan? Plan, string? Why) Plan(int slot)
    {
        var open = Now(slot);
        if (open.Count == 0) return (null, "The test picture isn't open on a computer.");
        var sources = open.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (sources.Count == 0) return (null, "Nobody chose on the test picture's page which source that computer is.");
        if (sources.Count > 1) return (null, "The test picture is open on more than one source. Close all but one.");
        var at = sources[0].Split('|', 2);
        var plan = rooms!.Plan(slot, new RoomActionRequest("select", at[0], at[1]));
        return plan.Ok ? (plan, null) : (null, plan.Text);
    }

    /// <summary>Whether the room reports the picture's source as the selected one; null when it can't be told, also when an offline device said it.</summary>
    public bool? Selected(int slot)
    {
        if (rooms == null || Now(slot).OfType<string>().Distinct(StringComparer.Ordinal).ToList() is not [var source]) return null;
        var at = source.Split('|', 2);
        var state = rooms.State(slot);
        var (items, meaning) = at[0] == RoomModel.RoomOwner ? (state.Room, RoomMeaning.Source) : (state.Devices.FirstOrDefault(d => d.Id == at[0])?.Items, RoomMeaning.Input);
        return items?.FirstOrDefault(i => i.Meaning == meaning) is { Known: true, Stale: false } now ? now.Value.Equals(at[1], StringComparison.OrdinalIgnoreCase) : null;
    }
}
