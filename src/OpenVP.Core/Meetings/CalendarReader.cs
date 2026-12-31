using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Meetings;

/// <summary>When a room is taken. That is all OpenVP keeps of a calendar: no title, no people, no description.</summary>
public sealed record Meeting(DateTimeOffset Start, DateTimeOffset End, bool AllDay = false);

/// <summary>What a calendar file says about a span of time.</summary>
/// <param name="Until">Up to when it is complete.</param>
/// <param name="Unread">Entries that OpenVP can't read, so the room may be taken at times that aren't in the list.</param>
/// <param name="Organizers">Start of a meeting to the organizer's address, only when it was asked for. Never save it.</param>
public sealed record CalendarContent(IReadOnlyList<Meeting> Meetings, DateTimeOffset Until, int Unread, IReadOnlyDictionary<DateTimeOffset, string> Organizers);

/// <summary>
/// Reads when a room is taken from an iCalendar file (RFC 5545, docs/meetings.md): single and repeating entries, moved and cancelled ones, all-day entries, published free/busy
/// times, and time zones by their IANA or Windows name or as the file describes them. The rest of an entry is passed over where it stands and never kept. A file is a stranger's: everything is bounded.
/// </summary>
public static class CalendarReader
{
    public const int MaxBytes = 5 * 1024 * 1024, MaxEntries = 20_000, MaxMeetings = 2000, MaxZones = 200, MaxZoneParts = 200;
    /// <summary>How long one file may take, whatever is in it. A real calendar takes a small part of a second.</summary>
    public static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(5);
    private const int MaxLine = 64 * 1024;
    private static readonly Regex Mail = new(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]{1,64}@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\z", RegexOptions.CultureInvariant);

    // On Linux a zone's name is looked up as a file, so nothing that could lead elsewhere.
    private static readonly Regex ZoneName = new(@"^[A-Za-z][A-Za-z0-9 _+/().-]{0,99}\z", RegexOptions.CultureInvariant);

    private sealed class Unreadable : Exception;
    private sealed record Line(string Name, IReadOnlyDictionary<string, string> Args, string Value);
    private sealed class Entry
    {
        public readonly Dictionary<string, List<Line>> Lines = new(StringComparer.Ordinal);
        public Line? One(string name) => Lines.TryGetValue(name, out var l) ? l[0] : null;
        public IEnumerable<Line> All(string name) => Lines.TryGetValue(name, out var l) ? l : [];
    }

    // The only properties that are ever looked at.
    private static readonly HashSet<string> Wanted = ["UID", "DTSTART", "DTEND", "DURATION", "RRULE", "RDATE", "EXRULE", "EXDATE", "RECURRENCE-ID", "STATUS", "TRANSP", "X-MICROSOFT-CDO-BUSYSTATUS", "FREEBUSY", "TZID", "TZOFFSETTO", "TZOFFSETFROM"];

    /// <summary>Reads the file. Throws <see cref="ArgumentException"/> with a sentence when it isn't a whole iCalendar file.</summary>
    /// <param name="local">The zone for times without one, and for whole days.</param>
    /// <param name="cancel">Stops reading, with an <see cref="OperationCanceledException"/>.</param>
    /// <param name="limit">Instead of <see cref="MaxTime"/>.</param>
    public static CalendarContent Read(string text, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local, bool organizers = false, CancellationToken cancel = default, TimeSpan? limit = null)
    {
        // One for the whole file: its lines, its zones and everything that repeats.
        var budget = new Budget(limit ?? MaxTime, cancel);
        var (entries, zones, free) = Split(text, organizers, budget);
        var clock = new Zones(zones, local, budget);
        var found = new List<(Meeting M, string? Organizer)>();
        var unread = 0;

        // What a changed instance replaces: the series' id and the time it would have been at.
        var moved = new Dictionary<string, HashSet<DateTimeOffset>>(StringComparer.Ordinal);
        foreach (var e in entries)
            if (e.One("RECURRENCE-ID") is { } r && e.One("UID") is { } uid)
                try
                {
                    if (r.Args.ContainsKey("RANGE")) throw new Unreadable();
                    if (!moved.TryGetValue(uid.Value, out var set)) moved[uid.Value] = set = new();
                    set.Add(clock.At(r, r.Value).Instant);
                }
                catch (Unreadable) { unread++; }

        foreach (var e in entries)
        {
            budget.Look();
            if (Is(e, "STATUS", "CANCELLED") || Is(e, "TRANSP", "TRANSPARENT") || Is(e, "X-MICROSOFT-CDO-BUSYSTATUS", "FREE")) continue;
            try
            {
                var who = organizers && e.One("ORGANIZER") is { } o && o.Value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && o.Value[7..].Trim() is { Length: <= 254 } a && Mail.IsMatch(a) ? a : null;
                foreach (var m in Times(e, clock, moved, from, to, budget)) found.Add((m, who));
            }
            catch (Unreadable) { unread++; }
            if (found.Count > MaxMeetings * 20) throw new ArgumentException("This calendar has too many entries for OpenVP.");
        }
        foreach (var l in free)
        {
            if (l.Args.TryGetValue("FBTYPE", out var type) && type.Equals("FREE", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var p in l.Value.Split(','))
                try
                {
                    var parts = p.Split('/');
                    if (parts.Length != 2) throw new Unreadable();
                    var s = clock.At(l, parts[0]).Instant;
                    var m = new Meeting(s, parts[1].StartsWith('P') || parts[1].StartsWith('+') ? s + Span(parts[1]) : clock.At(l, parts[1]).Instant);
                    if (m.End > from && m.Start < to && m.End > m.Start) found.Add((m, null));
                }
                catch (Unreadable) { unread++; }
        }

        var all = found.OrderBy(f => f.M.Start).ThenBy(f => f.M.End).DistinctBy(f => f.M).ToList();
        if (all.Count > MaxMeetings) { to = all[MaxMeetings].M.Start; all = all.Take(MaxMeetings).ToList(); }
        var by = new Dictionary<DateTimeOffset, string>();
        foreach (var f in all) if (f is { Organizer: { } who, M.AllDay: false }) by.TryAdd(f.M.Start, who);
        return new(all.Select(f => f.M).ToList(), to, unread, by);
    }

    private static bool Is(Entry e, string name, string value) => e.One(name) is { } l && l.Value.Trim().Equals(value, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ the file

    private static (List<Entry> Events, List<(string Kind, Entry Zone, string Id)> Zones, List<Line> Free) Split(string text, bool organizers, Budget budget)
    {
        var events = new List<Entry>(); var zones = new List<(string, Entry, string)>(); var free = new List<Line>();
        var open = new List<string>(); var now = new List<Entry>();
        bool began = false, ended = false;
        foreach (var raw in Unfold(text))
        {
            budget.Look();
            var colon = raw.IndexOf(':');
            if (raw.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
            {
                if (open.Count >= 8) throw new ArgumentException("This isn't an iCalendar file OpenVP can read.");
                open.Add(raw[6..].Trim().ToUpperInvariant()); now.Add(new Entry());
                began |= open[0] == "VCALENDAR";
                continue;
            }
            if (raw.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
            {
                var kind = raw[4..].Trim().ToUpperInvariant();
                if (open.Count == 0 || open[^1] != kind) throw new ArgumentException("This iCalendar file is damaged.");
                var e = now[^1]; open.RemoveAt(open.Count - 1); now.RemoveAt(now.Count - 1);
                if (kind == "VEVENT") events.Add(e);
                else if (kind == "VFREEBUSY") free.AddRange(e.All("FREEBUSY"));
                else if (kind is "STANDARD" or "DAYLIGHT" && now.Count > 0) { now[^1].Lines.TryAdd("#" + zones.Count, []); zones.Add((kind, e, "")); }
                else if (kind == "VTIMEZONE")
                    foreach (var k in e.Lines.Keys.Where(k => k[0] == '#')) { var i = int.Parse(k[1..], CultureInfo.InvariantCulture); zones[i] = (zones[i].Item1, zones[i].Item2, e.One("TZID")?.Value ?? ""); }
                else if (kind == "VCALENDAR") ended = open.Count == 0;
                if (events.Count + zones.Count + free.Count > MaxEntries) throw new ArgumentException($"This calendar has more than {MaxEntries} entries. Publish a shorter span of time.");
                continue;
            }
            if (colon < 0 || now.Count == 0) continue;
            // The name first: the text of a title or a description isn't even cut into parts.
            var stop = raw.IndexOfAny([';', ':']);
            var name = raw[..stop].ToUpperInvariant();
            if (!Wanted.Contains(name) && !(organizers && name == "ORGANIZER")) continue;
            if (!now[^1].Lines.TryGetValue(name, out var list)) now[^1].Lines[name] = list = [];
            if (list.Count < 1000) list.Add(Parse(name, raw, stop));
        }
        // Half a file would make a room look free.
        if (!began) throw new ArgumentException("This isn't an iCalendar file. It has to begin with BEGIN:VCALENDAR.");
        if (!ended || open.Count > 0) throw new ArgumentException("The end of this iCalendar file is missing.");
        return (events, zones, free);
    }

    private static IEnumerable<string> Unfold(string text)
    {
        var sb = new System.Text.StringBuilder();
        using var r = new StringReader(text.TrimStart('\uFEFF'));
        while (r.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] is ' ' or '\t') { if (sb.Length + line.Length <= MaxLine) sb.Append(line, 1, line.Length - 1); continue; }
            if (sb.Length > 0) yield return sb.ToString();
            sb.Clear().Append(line.Length <= MaxLine ? line : line[..MaxLine]);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static Line Parse(string name, string raw, int at)
    {
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (at < raw.Length && raw[at] == ';')
        {
            int begin = ++at, quoted = 0;
            while (at < raw.Length && (quoted == 1 || raw[at] is not (';' or ':'))) { if (raw[at] == '"') quoted ^= 1; at++; }
            var part = raw[begin..at]; var eq = part.IndexOf('=');
            if (eq > 0) args[part[..eq]] = part[(eq + 1)..].Trim('"');
        }
        return new(name, args, at < raw.Length ? raw[(at + 1)..].Trim() : "");
    }

    // ------------------------------------------------------------------ times

    /// <param name="Wall">The time on the wall there, which is what repeats.</param>
    private readonly record struct Moment(DateTime Wall, DateTimeOffset Instant, IZone Zone, bool Day);

    private interface IZone { DateTimeOffset At(DateTime wall); }

    private sealed class SystemZone(TimeZoneInfo z) : IZone
    {
        public DateTimeOffset At(DateTime t)
        {
            // Skipped when the clocks go forward: counted with the offset from before. There twice: the first one.
            if (z.IsInvalidTime(t)) { var before = z.GetUtcOffset(t.AddDays(-1)); return new DateTimeOffset(t - before, TimeSpan.Zero); }
            var offset = z.IsAmbiguousTime(t) ? z.GetAmbiguousTimeOffsets(t).Max() : z.GetUtcOffset(t);
            return new DateTimeOffset(t - offset, TimeSpan.Zero);
        }
    }

    /// <summary>A zone as the file describes it: from when on which offset counts.</summary>
    private sealed class FileZone : IZone
    {
        private readonly List<(DateTime Start, TimeSpan From, TimeSpan To, Rule? Rule)> _parts; // by their beginning
        private readonly Budget _budget;
        private readonly Dictionary<int, List<(DateTime At, TimeSpan To)>> _years = new();

        public FileZone(IEnumerable<(DateTime Start, TimeSpan From, TimeSpan To, Rule? Rule)> parts, Budget budget) => (_parts, _budget) = (parts.OrderBy(p => p.Start).ToList(), budget);

        public DateTimeOffset At(DateTime t)
        {
            _budget.Take();
            return new DateTimeOffset(t - (Last(Year(t.Year), t) ?? Last(Year(t.Year - 1), t) ?? _parts.Where(p => p.Start <= t).Select(p => (TimeSpan?)p.To).LastOrDefault() ?? _parts[0].From), TimeSpan.Zero);
        }

        private static TimeSpan? Last(List<(DateTime At, TimeSpan To)> year, DateTime t)
        {
            int low = 0, high = year.Count;
            while (low < high) { var mid = (low + high) / 2; if (year[mid].At <= t) low = mid + 1; else high = mid; }
            return low == 0 ? null : year[low - 1].To;
        }

        private List<(DateTime At, TimeSpan To)> Year(int y)
        {
            if (_years.TryGetValue(y, out var known)) return known;
            var list = new List<(DateTime At, TimeSpan To)>();
            if (y is > 1600 and < 9000)
                foreach (var p in _parts)
                {
                    _budget.Take();
                    if (p.Rule == null) { if (p.Start.Year == y) list.Add((p.Start, p.To)); continue; }
                    var changes = 0;
                    foreach (var at in p.Rule.From(p.Start, new DateTime(y, 1, 1), new DateTime(y, 12, 31, 23, 59, 59), t => new DateTimeOffset(t - p.From, TimeSpan.Zero), _budget))
                    {
                        if (at.Year != y) continue;
                        if (++changes > 2) throw new Unreadable(); // clocks don't change like that
                        list.Add((at, p.To));
                    }
                }
            return _years[y] = list.OrderBy(o => o.At).ToList();
        }
    }

    private sealed class Zones(List<(string Kind, Entry Zone, string Id)> described, TimeZoneInfo local, Budget budget)
    {
        private readonly ILookup<string, Entry> _described = described.ToLookup(d => d.Id, d => d.Zone, StringComparer.Ordinal);
        private readonly Dictionary<string, IZone?> _known = new(StringComparer.Ordinal);
        private readonly IZone _local = new SystemZone(local), _utc = new SystemZone(TimeZoneInfo.Utc);

        /// <summary>A date or a time as written in one of the entry's lines.</summary>
        public Moment At(Line l, string value)
        {
            budget.Look();
            value = value.Trim();
            if (value.Length == 8 && DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return new(Sane(day), _local.At(day), _local, true);
            var utc = value.EndsWith('Z');
            if (!DateTime.TryParseExact(utc ? value[..^1] : value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) throw new Unreadable();
            var zone = utc ? _utc : l.Args.TryGetValue("TZID", out var id) ? Find(id) ?? throw new Unreadable() : _local;
            return new(Sane(t), zone.At(t), zone, false);
        }

        private static DateTime Sane(DateTime t) => t.Year is >= 1900 and <= 2300 ? t : throw new Unreadable();

        private IZone? Find(string id)
        {
            if (_known.TryGetValue(id, out var z)) return z;
            if (_known.Count >= MaxZones) throw new ArgumentException($"This calendar names more than {MaxZones} time zones, which is too many for OpenVP.");
            // As it is, and the end of names such as /example.org/America/Toronto.
            foreach (var name in new[] { id, string.Join('/', id.Split('/').TakeLast(2)) })
                if (ZoneName.IsMatch(name) && !name.Contains("..") && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var found)) return _known[id] = new SystemZone(found);
            var parts = new List<(DateTime, TimeSpan, TimeSpan, Rule?)>();
            try
            {
                foreach (var e in _described[id])
                {
                    if (parts.Count == MaxZoneParts) throw new Unreadable();
                    if (e.One("RDATE") != null || !DateTime.TryParseExact(e.One("DTSTART")?.Value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) throw new Unreadable();
                    parts.Add((start, Offset(e.One("TZOFFSETFROM")), Offset(e.One("TZOFFSETTO")), e.One("RRULE") is { } r ? Rule.Parse(r.Value, start, this, zone: true) : null));
                }
            }
            catch (Unreadable) { parts.Clear(); }
            return _known[id] = parts.Count == 0 ? null : new FileZone(parts, budget);
        }

        private static TimeSpan Offset(Line? l)
        {
            var m = Regex.Match(l?.Value ?? "", @"^([+-])(\d\d)([0-5]\d)([0-5]\d)?\z", RegexOptions.CultureInvariant);
            if (!m.Success || int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) > 14) throw new Unreadable();
            var t = new TimeSpan(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0);
            return m.Groups[1].Value == "-" ? -t : t;
        }
    }

    private static TimeSpan Span(string s)
    {
        var m = Regex.Match(s, @"^\+?P(?:(\d{1,4})W)?(?:(\d{1,4})D)?(?:T(?:(\d{1,5})H)?(?:(\d{1,6})M)?(?:(\d{1,7})S)?)?\z", RegexOptions.CultureInvariant);
        if (!m.Success) throw new Unreadable();
        int N(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        return TimeSpan.FromDays(7 * N(1) + N(2)) + TimeSpan.FromHours(N(3)) + TimeSpan.FromMinutes(N(4)) + TimeSpan.FromSeconds(N(5));
    }

    /// <summary>When an entry takes the room between the two times.</summary>
    private static List<Meeting> Times(Entry e, Zones zones, Dictionary<string, HashSet<DateTimeOffset>> moved, DateTimeOffset from, DateTimeOffset to, Budget budget)
    {
        var res = new List<Meeting>();
        if (e.One("EXRULE") != null || e.All("RRULE").Count() > 1) throw new Unreadable();
        if (e.One("DTSTART") is not { } first) throw new Unreadable();
        var start = zones.At(first, first.Value);
        int days = 1; TimeSpan length;
        if (e.One("DTEND") is { } end)
        {
            var until = zones.At(end, end.Value);
            if (until.Day != start.Day) throw new Unreadable();
            length = until.Instant - start.Instant; days = (until.Wall - start.Wall).Days;
        }
        else if (e.One("DURATION") is { } d) { length = Span(d.Value); days = length.Days; }
        else length = start.Day ? TimeSpan.FromDays(1) : TimeSpan.Zero;
        if (length < TimeSpan.Zero || length > TimeSpan.FromDays(3660)) throw new Unreadable();
        if (length == TimeSpan.Zero || (start.Day && days == 0)) return res; // a reminder, not a booking

        void Add(DateTime wall)
        {
            var s = start.Zone.At(wall);
            var m = new Meeting(s, start.Day ? start.Zone.At(wall.AddDays(days)) : s + length, start.Day);
            if (m.End > from && m.Start < to) res.Add(m);
        }

        var single = e.One("RECURRENCE-ID") != null;
        if (single || (e.One("RRULE") == null && e.One("RDATE") == null)) { Add(start.Wall); return res; }

        var gone = new HashSet<DateTimeOffset>(); var goneDays = new HashSet<DateTime>();
        foreach (var l in e.All("EXDATE")) foreach (var v in l.Value.Split(',')) { var x = zones.At(l, v); if (x.Day && !start.Day) goneDays.Add(x.Wall); else gone.Add(x.Instant); }
        if (e.One("UID") is { } uid && moved.TryGetValue(uid.Value, out var elsewhere)) gone.UnionWith(elsewhere);

        // Wide enough in every zone; Add looks at the exact time.
        DateTime low = (from - length).UtcDateTime.AddDays(-2), high = to.UtcDateTime.AddDays(2);
        var walls = new SortedSet<DateTime>();
        if (e.One("RRULE") is { } rule) foreach (var w in Rule.Parse(rule.Value, start.Wall, zones).From(start.Wall, low, high, start.Zone.At, budget)) walls.Add(w);
        else walls.Add(start.Wall);
        foreach (var l in e.All("RDATE"))
            foreach (var v in l.Value.Split(','))
            {
                var x = zones.At(l, v); // a period can't be read, and says so
                if (x.Day != start.Day) throw new Unreadable();
                if (ReferenceEquals(x.Zone, start.Zone)) walls.Add(x.Wall);
                else if (x.Instant + length > from && x.Instant < to && !gone.Contains(x.Instant)) res.Add(new(x.Instant, x.Instant + length));
            }
        foreach (var w in walls) if (!gone.Contains(start.Zone.At(w)) && !goneDays.Contains(w.Date)) Add(w);
        return res;
    }

    // ------------------------------------------------------------------ repeating

    /// <summary>What reading one file may cost: steps, and time, because a step can be small or large.</summary>
    private sealed class Budget(TimeSpan limit, CancellationToken cancel)
    {
        private readonly long _began = System.Diagnostics.Stopwatch.GetTimestamp();
        private int _left = 2_000_000;
        public void Take() { if (--_left < 0) throw new ArgumentException("This calendar has too many repeating entries for OpenVP."); Look(); }
        public void Look()
        {
            cancel.ThrowIfCancellationRequested();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(_began) > limit) throw new ArgumentException("This calendar takes too long to read. Publish a shorter span of time.");
        }
    }

    /// <summary>Every so many days, weeks, months or years. Anything it doesn't know makes the entry unreadable instead of wrong.</summary>
    private sealed class Rule
    {
        private string _freq = ""; private int _interval = 1; private int? _count; private Moment? _until; private bool _untilWall;
        private List<(int Nth, DayOfWeek Day)> _byDay = []; private List<int> _byMonthDay = [], _byMonth = [], _bySetPos = []; private DayOfWeek _week = DayOfWeek.Monday;
        private static readonly string[] Names = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

        /// <param name="zone">For when the clocks change, which is once a year.</param>
        public static Rule Parse(string text, DateTime start, Zones zones, bool zone = false)
        {
            var r = new Rule();
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) throw new Unreadable();
                var v = kv[1].Trim().ToUpperInvariant();
                List<int> Numbers(int most) => v.Split(',').Select(x => int.TryParse(x, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n != 0 && Math.Abs(n) <= most ? n : throw new Unreadable()).Distinct().ToList();
                switch (kv[0].Trim().ToUpperInvariant())
                {
                    case "FREQ": r._freq = v; break;
                    case "INTERVAL": r._interval = Numbers(10_000) is [> 0 and var i] ? i : throw new Unreadable(); break;
                    case "COUNT": r._count = Numbers(1_000_000) is [> 0 and var c] ? c : throw new Unreadable(); break;
                    case "UNTIL":
                        if (string.CompareOrdinal(v, "2300") > 0) break; // for ever
                        r._until = zones.At(new Line("UNTIL", new Dictionary<string, string>(), ""), v); r._untilWall = !v.EndsWith('Z');
                        break;
                    case "BYMONTHDAY": r._byMonthDay = Numbers(31); break;
                    case "BYMONTH": r._byMonth = Numbers(12); if (r._byMonth.Any(m => m < 0)) throw new Unreadable(); break;
                    case "BYSETPOS": r._bySetPos = Numbers(366); break;
                    case "WKST": r._week = Day(v); break;
                    case "BYDAY":
                        r._byDay = v.Split(',').Select(x =>
                        {
                            x = x.Trim();
                            if (x.Length < 2) throw new Unreadable();
                            var n = 0;
                            if (x.Length > 2 && (!int.TryParse(x[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n) || n == 0 || Math.Abs(n) > 5)) throw new Unreadable();
                            return (n, Day(x[^2..]));
                        }).Distinct().ToList();
                        break;
                    default: throw new Unreadable();
                }
            }
            var nth = r._byDay.Any(d => d.Nth != 0);
            var ok = r._freq switch
            {
                not "YEARLY" when zone => false,
                "DAILY" => !nth && r._bySetPos.Count == 0,
                "WEEKLY" => !nth && r._byMonthDay.Count == 0,
                "MONTHLY" => true,
                "YEARLY" => r._byDay.Count == 0 || r._byMonth.Count > 0,
                _ => false
            };
            return ok && !(r._bySetPos.Count > 0 && r._byDay.Count + r._byMonthDay.Count == 0) && !(nth && r._byMonthDay.Count > 0) ? r : throw new Unreadable();
        }

        private static DayOfWeek Day(string s) => Array.IndexOf(Names, s) is >= 0 and var i ? (DayOfWeek)i : throw new Unreadable();

        /// <summary>The times on the wall between the two, in order. The first one always counts, as the standard says.</summary>
        public IEnumerable<DateTime> From(DateTime start, DateTime low, DateTime high, Func<DateTime, DateTimeOffset> at, Budget budget)
        {
            bool Past(DateTime t) => _until is { } u && (u.Day ? t.Date > u.Wall : _untilWall ? t > u.Wall : at(t) > u.Instant);
            var n = 1;
            if (start > high || Past(start)) yield break;
            if (start >= low) yield return start;
            // With a count every one has to be counted; without, it can begin close to the span.
            long skip = 0;
            if (_count == null && low > start)
                skip = Math.Max(0, _freq switch { "DAILY" => (low - start).Days, "WEEKLY" => (low - start).Days / 7, "MONTHLY" => (low.Year - start.Year) * 12 + low.Month - start.Month, _ => low.Year - start.Year } / _interval - 1);
            for (var i = skip; ; i++)
            {
                budget.Take();
                if (Period(start, i * _interval) is not { } p || p.Begin > high) yield break;
                foreach (var t in p.Days.Select(d => d + start.TimeOfDay).Where(t => t > start))
                {
                    if (t > high || Past(t) || (_count is { } c && ++n > c)) yield break;
                    if (t >= low) yield return t;
                }
            }
        }

        private (DateTime Begin, List<DateTime> Days)? Period(DateTime start, long step)
        {
            var d = start.Date;
            if (step > 200_000) return null;
            try
            {
                switch (_freq)
                {
                    case "DAILY":
                        d = d.AddDays(step);
                        return (d, Fits(d) && (_byDay.Count == 0 || _byDay.Any(x => x.Day == d.DayOfWeek)) && (_byMonthDay.Count == 0 || MonthDays(d.Year, d.Month).Contains(d)) ? [d] : []);
                    case "WEEKLY":
                        var monday = d.AddDays(-(((int)d.DayOfWeek - (int)_week + 7) % 7)).AddDays(7 * step);
                        return (monday, Pick(Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).Where(x => Fits(x) && (_byDay.Count == 0 ? x.DayOfWeek == start.DayOfWeek : _byDay.Any(b => b.Day == x.DayOfWeek))).ToList()));
                    case "MONTHLY":
                        var m = new DateTime(d.Year, d.Month, 1).AddMonths((int)step);
                        return (m, Fits(m) ? Pick(Month(m.Year, m.Month, d.Day)) : []);
                    default:
                        var y = new DateTime(d.Year, 1, 1).AddYears((int)step);
                        return (y, Pick((_byMonth.Count > 0 ? _byMonth.Order() : (IEnumerable<int>)[d.Month]).SelectMany(x => Month(y.Year, x, d.Day)).ToList()));
                }
            }
            catch (ArgumentOutOfRangeException) { return null; } // the end of the calendar itself
        }

        private bool Fits(DateTime d) => _byMonth.Count == 0 || _byMonth.Contains(d.Month);

        private List<DateTime> MonthDays(int y, int m)
        {
            var n = DateTime.DaysInMonth(y, m);
            return _byMonthDay.Select(x => x > 0 ? x : n + 1 + x).Where(x => x >= 1 && x <= n).Distinct().Order().Select(x => new DateTime(y, m, x)).ToList();
        }

        private List<DateTime> Month(int y, int m, int day)
        {
            var n = DateTime.DaysInMonth(y, m);
            if (_byDay.Count == 0) return _byMonthDay.Count > 0 ? MonthDays(y, m) : day <= n ? [new DateTime(y, m, day)] : [];
            var days = (_byMonthDay.Count > 0 ? MonthDays(y, m) : Enumerable.Range(1, n).Select(x => new DateTime(y, m, x))).ToList();
            return days.Where(d => _byDay.Any(b => b.Day == d.DayOfWeek && (b.Nth == 0 || b.Nth == (d.Day - 1) / 7 + 1 || b.Nth == -((n - d.Day) / 7 + 1)))).ToList();
        }

        private List<DateTime> Pick(List<DateTime> days) =>
            _bySetPos.Count == 0 ? days : _bySetPos.Select(p => p > 0 ? p - 1 : days.Count + p).Where(i => i >= 0 && i < days.Count).Distinct().Order().Select(i => days[i]).ToList();
    }
}
