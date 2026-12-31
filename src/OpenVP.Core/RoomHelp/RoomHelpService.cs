using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Photos;

namespace OpenVP.Core.RoomHelp;

/// <summary>Why the help page says no. <paramref name="message"/> is shown to whoever scanned the code, so it is always one of ours.</summary>
public sealed class RoomHelpRefused(int status, string message, TimeSpan? retry = null) : Exception(message)
{
    public int Status { get; } = status;
    public TimeSpan? Retry { get; } = retry;
    public static RoomHelpRefused Bad(string message = "That didn't work. Open the page again.") => new(400, message);
}

/// <summary>At most this many times per link in a span of time.</summary>
public readonly record struct RoomHelpLimit(int Max, TimeSpan Per);

/// <summary>Somebody at a help page. They have no name and no permissions; <see cref="Link"/> says all they may do.</summary>
public sealed class RoomHelpVisit(RoomHelpLink link, RoomHelpLimits limits, RoomHelpLinks links, string client = "")
{
    public RoomHelpLink Link { get; } = link;
    public int Slot => Link.Slot;
    /// <summary>The phone's address. Only to count what one phone does: never saved or shown.</summary>
    public string Client { get; } = client;
    /// <summary>The phone came through the internet tunnel, so it needn't be in the room.</summary>
    public bool FromInternet { get; init; }
    /// <summary>False once the code was taken back, also while this call is still being answered.</summary>
    public bool StillOpen => links.Get(Slot)?.Id == Link.Id;

    /// <summary>Counts something more precious than a call, such as an action in the room. Refuses with 429 when there were too many.</summary>
    public void Count(string what, RoomHelpLimit limit)
    {
        if (limits.Take($"{what}|{Link.Id}", limit) is { } wait) throw TooMany(wait);
    }

    internal static RoomHelpRefused TooMany(TimeSpan wait) => new(429, $"That was a lot at once. Try again in {(wait.TotalSeconds < 90 ? $"{Math.Max(1, Math.Ceiling(wait.TotalSeconds)):0} seconds" : $"{Math.Ceiling(wait.TotalMinutes):0} minutes")}.", wait);
}

/// <summary>
/// One part of the help page. A new one is a class like this added with <see cref="RoomHelpService.Add"/>, and a part with the same <see cref="Id"/> in <c>share/room-help.html</c>.
/// Nobody signed in to see what it returns: plain words only, no signal names, addresses, people's names or program data, and no text of an exception.
/// </summary>
public interface IRoomHelpSection
{
    /// <summary>Lower-case letters and dashes; part of the address.</summary>
    string Id { get; }
    /// <summary>Where it stands on the page. The status is 10, "what is wrong" 20, the report 90.</summary>
    int Order { get; }
    /// <summary>What can be asked of it, and how often per link. Anything else is refused.</summary>
    IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; }
    /// <summary>What it shows when the page is opened and every half minute; null leaves the part out for this room.</summary>
    object? Read(RoomHelpVisit visit);
    /// <summary>Does one of <see cref="Actions"/>. Refuse with <see cref="RoomHelpRefused"/>.</summary>
    /// <param name="body">Always an object, at most <see cref="RoomHelpService.MaxBody"/> bytes, sent by a stranger.</param>
    object Do(RoomHelpVisit visit, string action, JsonElement body);
}

/// <summary>A part of the page that shows pictures. Its data names them by id, and the page asks for <c>/r/{token}/photo/{id}</c>.</summary>
public interface IRoomHelpPictures
{
    /// <summary>Whether this visitor is shown the picture with this id now. Any other id is refused, whether there is such a photo or not.</summary>
    bool Shows(RoomHelpVisit visit, string id);
}

/// <summary>
/// The page behind the QR code on a room's wall (docs/room-help.md): a narrow front to the room status, the troubleshooter, the playbooks and problem reports for people
/// who don't sign in. A token opens one slot and the listed actions of the page's sections; everything is counted and limited per phone and per link.
/// </summary>
public sealed class RoomHelpService(RoomHelpLinks links, Func<int, string> roomName, RoomHelpLimits limits)
{
    public const int MaxBody = 16 * 1024;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly RoomHelpLimit PerPhone = new(120, Minute), PerLink = new(600, Minute), Unknown = new(30, Minute);
    public const string Gone = "This code doesn't work any more.";

    private volatile IRoomHelpSection[] _sections = [];

    public RoomHelpLinks Links { get; } = links;
    public PhotoLibrary? Photos { get; init; }

    public void Add(IRoomHelpSection section) => _sections = [.. _sections.Append(section).OrderBy(s => s.Order)];

    /// <summary>What to call the room, or null when nobody named it.</summary>
    public string? NameOf(int slot) => roomName(slot) is var n && n != $"Slot {slot}" ? n : null;

    /// <summary>The visit of whoever sent this token. Refuses an unknown one with 410, and anyone who asks too much with 429.</summary>
    /// <param name="client">The phone's address.</param>
    public RoomHelpVisit Enter(string? token, string client, bool fromInternet = false)
    {
        if (Links.Find(token) is not { } link)
            throw limits.Take("unknown|" + client, Unknown) is { } w ? RoomHelpVisit.TooMany(w) : new RoomHelpRefused(410, Gone);
        if ((limits.Take($"phone|{link.Id}|{client}", PerPhone) ?? limits.Take("link|" + link.Id, PerLink)) is { } wait) throw RoomHelpVisit.TooMany(wait);
        Links.Touch(link);
        return new RoomHelpVisit(link, limits, Links, client) { FromInternet = fromInternet };
    }

    public object Page(RoomHelpVisit visit) => new
    {
        room = NameOf(visit.Slot),
        sections = _sections.Select(s => (s.Id, Data: s.Read(visit))).Where(s => s.Data != null).Select(s => new { id = s.Id, data = s.Data }).ToList()
    };

    public (Photo Photo, byte[] Data) Picture(RoomHelpVisit visit, string id) =>
        PhotoStore.IsValidId(id) && _sections.OfType<IRoomHelpPictures>().Any(s => s.Shows(visit, id)) && Photos?.Read(visit.Slot, id) is { } p ? p : throw new RoomHelpRefused(404, "There's no such picture here.");

    public object Do(RoomHelpVisit visit, string section, string action, JsonElement body)
    {
        if (_sections.FirstOrDefault(s => s.Id == section) is not { } s || !s.Actions.TryGetValue(action, out var limit)) throw new RoomHelpRefused(404, "There's no such thing on this page.");
        if (body.ValueKind != JsonValueKind.Object) throw RoomHelpRefused.Bad();
        // Half a surrogate pair in a name is valid JSON, and throws wherever a property is looked up after it.
        try { foreach (var p in body.EnumerateObject()) _ = p.Name; } catch (InvalidOperationException) { throw RoomHelpRefused.Bad(); }
        visit.Count($"{section}/{action}", limit);
        return s.Do(visit, action, body);
    }

    // ------------------------------------------------------------------ for the sections

    /// <summary>A text from the body, or null when it isn't there. Refuses anything but text, and more than <paramref name="max"/> characters.</summary>
    public static string? Text(JsonElement body, string key, int max = 200)
    {
        if (!body.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String) throw RoomHelpRefused.Bad();
        string s;
        try { s = v.GetString()!; } catch (InvalidOperationException) { throw RoomHelpRefused.Bad(); } // half a surrogate pair
        return s.Length <= max ? s : throw RoomHelpRefused.Bad($"That is longer than {max} characters.");
    }

    private const RegexOptions Fast = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly Regex AtIpId = new(@"\s+at IP ID [0-9A-F]{1,2}\b", Fast);
    private static readonly Regex Address = new(@"\b(\d{1,3}(\.\d{1,3}){3}|[0-9a-f]{0,4}(:[0-9a-f]{0,4}){3,7})(:\d{1,5})?\b|\bCOM[- ]?\d+\b", Fast);
    // As written in programs: Disp_On_fb, IPID03.in.d10, [slot], $name.
    private static readonly Regex Signal = new(@"\S*(\w_\w|\w\$|\$\w|\w\.\w+\.\w)\S*", Fast);

    /// <summary>
    /// A sentence OpenVP made, for a stranger: addresses, ports and what looks like a signal's name become "device". A person or a device chose some of the words in it,
    /// so it is only as plain as those are.
    /// </summary>
    public static string Plain(string s)
    {
        if (s.Length > 1000) s = s[..1000];
        s = Signal.Replace(Address.Replace(AtIpId.Replace(s, ""), "device"), "device");
        return s.Length <= 300 ? s : s[..299] + "…";
    }

    /// <summary>What to do, for a stranger: what is meant for a technician becomes that a technician has to look.</summary>
    public static string Advice(string s) =>
        s.IndexOf("For a technician:", StringComparison.Ordinal) is >= 0 and var at ? $"{Plain(s[..at])}A technician has to look at it." : Plain(s);
}

/// <summary>Counts calls in spans of time. Bounded: with too many callers at once, new ones have to wait. Safe to use from several threads.</summary>
public sealed class RoomHelpLimits(Func<DateTimeOffset>? clock = null, int maxKeys = 10_000)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, (DateTimeOffset Start, TimeSpan Per, int Count)> _seen = new(StringComparer.Ordinal);
    private DateTimeOffset _pruned;

    /// <summary>Counts one. Null when it is within the limit, else how long to wait.</summary>
    public TimeSpan? Take(string key, RoomHelpLimit limit)
    {
        lock (_seen)
        {
            var now = _clock();
            // A start in the future: the computer's clock was put back.
            if (_seen.TryGetValue(key, out var s) && now >= s.Start && now - s.Start < s.Per)
            {
                if (s.Count >= limit.Max) return s.Start + s.Per - now;
                _seen[key] = s with { Count = s.Count + 1 };
                return null;
            }
            if (s.Count == 0 && _seen.Count >= maxKeys)
            {
                if (now >= _pruned && now - _pruned < TimeSpan.FromSeconds(1)) return TimeSpan.FromSeconds(10);
                _pruned = now;
                foreach (var k in _seen.Where(x => now < x.Value.Start || now - x.Value.Start >= x.Value.Per).Select(x => x.Key).ToList()) _seen.Remove(k);
                if (_seen.Count >= maxKeys) return TimeSpan.FromSeconds(10);
            }
            _seen[key] = (now, limit.Per, 1);
            return null;
        }
    }
}
