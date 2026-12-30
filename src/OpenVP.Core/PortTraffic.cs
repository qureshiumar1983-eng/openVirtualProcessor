using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core;

/// <summary>
/// One counter shared by every COM port's and socket's traffic: each entry gets the next number (<see cref="TrafficEntry.Mark"/>),
/// so "everything since mark 1234" means the same thing on every port. A test reads <see cref="Current"/>, presses a button, and then
/// asks for what came after.
/// </summary>
public static class TrafficMarks
{
    private static long _last;

    /// <summary>The mark of the newest traffic entry anywhere (0 before any).</summary>
    public static long Current => Interlocked.Read(ref _last);

    internal static long Next() => Interlocked.Increment(ref _last);
}

/// <summary>A COM port or a socket of a slot's program, found by name: its label and the traffic it carries.</summary>
public sealed record TrafficSource(string Kind, string Key, string Label, TrafficBuffer Traffic, bool Open, PortChannel? Port, SocketRecord? Socket);

/// <summary>The result of looking for text in traffic: whether it was found, the text that matched and the entry it starts in.</summary>
public sealed record TrafficMatch(bool Matched, string? Text, long Mark, DateTimeOffset? Time, IReadOnlyList<string> Groups)
{
    public static readonly TrafficMatch None = new(false, null, 0, null, Array.Empty<string>());

    /// <summary>The entries the match lies in, oldest first: one, or more when the text came in pieces. Empty when nothing matched.</summary>
    public IReadOnlyList<TrafficEntry> Entries { get; init; } = Array.Empty<TrafficEntry>();
}

/// <summary>
/// Reading a program's COM port and socket traffic for tests (the MCP device tools): find a port or socket by name, pick the entries
/// after a mark or a time, and look for a literal or a regular expression in what the program sent.
/// </summary>
public static class PortTraffic
{
    /// <summary>
    /// A COM port by its key (<c>IP-ID-11/Slot-08/COM-01</c>, or <c>COM-01</c> when only one port has that name), or a socket by its id
    /// (<c>socket:3</c>, <c>socket 3</c> or just <c>3</c>). Null if there's none.
    /// </summary>
    public static TrafficSource? Find(SlotIo io, string name)
    {
        var q = (name ?? "").Trim();
        if (q.Length == 0) return null;
        if (SocketId(q) is { } id)
        {
            var s = io.Sockets.Find(id);
            return s == null ? null : new TrafficSource("socket", $"socket:{s.Id}", $"{s.Kind} {s.Remote}".Trim(), s.Traffic, s.Closed == null, null, s);
        }
        var p = io.Ports.Find(q);
        return p == null ? null : new TrafficSource("com", p.Key, p.Label, p.Traffic, p.Open, p, null);
    }

    private static long? SocketId(string q)
    {
        var t = q;
        if (t.StartsWith("socket", StringComparison.OrdinalIgnoreCase)) t = t[6..].TrimStart(':', ' ', '#');
        return long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>Entries after <paramref name="sinceMark"/> and at or after <paramref name="since"/>, in one direction or both, oldest first, at most <paramref name="max"/> (the newest).</summary>
    public static List<TrafficEntry> Select(TrafficBuffer buffer, long? sinceMark = null, DateTimeOffset? since = null, TrafficDir? dir = null, int max = 1000) =>
        buffer.Since(0, int.MaxValue)
            .Where(e => (sinceMark == null || e.Mark > sinceMark) && (since == null || e.Time >= since) && (dir == null || e.Dir == dir))
            .TakeLast(Math.Max(1, max)).ToList();

    /// <summary>
    /// Looks for <paramref name="pattern"/> in the entries going <paramref name="dir"/>, joined in order, so a command the program sent in
    /// two pieces still matches and one piece holding two commands matches either. A literal may use <c>\r \n \t \0 \\ \xNN</c>; a regular
    /// expression is .NET syntax (where <c>\r</c> and <c>\x0D</c> work as they are). The first match wins.
    /// </summary>
    public static TrafficMatch Search(IReadOnlyList<TrafficEntry> entries, TrafficDir dir, string pattern, bool regex = false, bool ignoreCase = false)
    {
        var parts = entries.Where(e => e.Dir == dir).ToList();
        if (parts.Count == 0 || string.IsNullOrEmpty(pattern)) return TrafficMatch.None;
        var all = new StringBuilder();
        var starts = new List<int>(parts.Count);
        foreach (var e in parts) { starts.Add(all.Length); all.Append(e.Text); }
        var text = all.ToString();

        int index, length;
        IReadOnlyList<string> groups = Array.Empty<string>();
        if (regex)
        {
            var m = Compile(pattern, ignoreCase).Match(text);
            if (!m.Success) return TrafficMatch.None;
            index = m.Index; length = m.Length;
            groups = m.Groups.Cast<Group>().Skip(1).Select(g => g.Value).ToList();
        }
        else
        {
            var lit = SimText.Unescape(pattern);
            index = text.IndexOf(lit, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (index < 0) return TrafficMatch.None;
            length = lit.Length;
        }
        var at = starts.FindLastIndex(s => s <= index);
        var hit = parts[Math.Max(0, at)];
        var first = Math.Max(0, at);
        var end = Math.Max(first, starts.FindLastIndex(s => s < index + length));
        return new TrafficMatch(true, text.Substring(index, length), hit.Mark, hit.Time, groups) { Entries = parts.GetRange(first, end - first + 1) };
    }

    /// <summary>A regular expression for <see cref="Search"/>, or an <see cref="ArgumentException"/> that says what is wrong with it.</summary>
    public static Regex Compile(string pattern, bool ignoreCase)
    {
        try { return new Regex(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : 0), TimeSpan.FromMilliseconds(250)); }
        catch (ArgumentException e) { throw new ArgumentException($"The pattern isn't a valid regular expression ({e.Message})."); }
    }

    /// <summary>
    /// A time to read traffic from: an ISO 8601 time (<c>2026-01-02T10:00:00Z</c>) or how long ago (<c>5s</c>, <c>500ms</c>, <c>2m</c>,
    /// with or without a leading minus). Null for empty text; an <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static DateTimeOffset? ParseSince(string? text, DateTimeOffset now)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        var ago = t.TrimStart('-').Trim().ToLowerInvariant();
        foreach (var (suffix, ms) in new[] { ("ms", 1.0), ("s", 1000.0), ("m", 60_000.0), ("h", 3_600_000.0) })
        {
            if (ago.EndsWith(suffix) && double.TryParse(ago[..^suffix.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 0
                && !(suffix == "s" && ago.EndsWith("ms")))
                return now - TimeSpan.FromMilliseconds(n * ms);
        }
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at)) return at;
        throw new ArgumentException($"\"{text}\" isn't a time: give an ISO time like 2026-01-02T10:00:00Z, or how long ago, like 5s or 500ms.");
    }

    /// <summary>
    /// The serial device server a compiled program's COM port is bridged to by <c>comports.json</c> (in the program folder, then the data
    /// folder), as <c>host:port</c>, or null. Looks the port up by its full key and by its last part (<c>COM-01</c>), as the runtime does.
    /// </summary>
    public static string? DeviceServer(IEnumerable<string> folders, string key)
    {
        var tail = key.Contains('/') ? key[(key.LastIndexOf('/') + 1)..] : key;
        foreach (var dir in folders)
        {
            var f = Path.Combine(dir, "comports.json");
            if (!File.Exists(f)) continue;
            try
            {
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f));
                if (map != null && (map.TryGetValue(key, out var t) || map.TryGetValue(tail, out t))) return t;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }
}
