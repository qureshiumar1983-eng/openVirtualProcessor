using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Integrations;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.RoomHelp;

namespace OpenVP.Core.Ratings;

/// <summary>What somebody thinks of the room. Nobody is asked who they are.</summary>
/// <param name="What">For a thumbs down: one of <see cref="PlaybookSymptoms.ForPeople"/>, or null.</param>
/// <param name="Text">For a thumbs down: their own words, or null.</param>
/// <param name="Stranger">From the room's QR page: then the evidence keeps to that page's limits.</param>
public sealed record RatingRequest(int Slot, bool Up, string? What = null, string? Text = null, bool Stranger = false);

/// <param name="Saved">False: there were too many ratings; <paramref name="Retry"/> says how long to wait.</param>
/// <param name="ReportId">The problem report with the evidence, or null.</param>
public sealed record RatingResult(bool Saved, string Message, string? ReportId = null, TimeSpan? Retry = null);

/// <summary>The ratings of one day (of the processor's time zone).</summary>
/// <param name="What">For the thumbs down: how often each symptom was chosen.</param>
public sealed record RatingDay(DateOnly Date, int Up, int Down, IReadOnlyDictionary<string, int> What);

/// <summary>A thumbs down.</summary>
/// <param name="Text">Their own words, but only when no report took them.</param>
public sealed record RatingDown(DateTimeOffset Time, string? What, string? ReportId, string? Text = null);

/// <summary>How a room was rated over some days.</summary>
/// <param name="Percent">Thumbs up of all ratings; null without any.</param>
/// <param name="Before">The same for as many days before that; null without any.</param>
/// <param name="Trend"><c>better</c>, <c>worse</c> or <c>same</c>; null when there are too few ratings to say.</param>
/// <param name="Text">The above in a sentence.</param>
/// <param name="Days">Only days with a rating, oldest first.</param>
public sealed record RoomRatingSummary(int Up, int Down, int? Percent, int? Before, string? Trend, string Text, IReadOnlyList<KeyValuePair<string, int>> What,
    IReadOnlyList<RatingDay> Days, IReadOnlyList<RatingDown> Downs, string? Problem);

/// <summary>
/// "Rate this room" (docs/room-ratings.md): a thumbs up is counted, a thumbs down also makes a problem report, which holds the evidence. Kept per day, without a name,
/// an address or the time of a thumbs up. Never touches a room. Safe to use from several threads.
/// </summary>
public sealed class RoomRatingService
{
    /// <summary>For one phone or account in ten minutes, and for a room.</summary>
    public const int MaxPerCaller = 3, MaxPerHour = 30, MaxPerDay = 200;
    public const int KeepDays = 400, MaxDowns = 100;
    /// <summary>With fewer ratings than this on either side nothing is said about a trend, nor for a difference under <see cref="TrendPoints"/> points.</summary>
    public const int TrendRatings = 5, TrendPoints = 10;
    public const string Who = "someone who rated the room";

    private sealed class Day { public int Up { get; set; } public int Down { get; set; } public Dictionary<string, int> What { get; set; } = new(); }
    private sealed class Saved { public SortedDictionary<DateOnly, Day> Days { get; set; } = new(); public List<RatingDown> Downs { get; set; } = new(); }
    private sealed class Room { public readonly object Gate = new(); public Saved? File; public string? Problem; }

    private static readonly RoomHelpLimit PerCaller = new(MaxPerCaller, TimeSpan.FromMinutes(10)), PerHour = new(MaxPerHour, TimeSpan.FromHours(1)), PerDay = new(MaxPerDay, TimeSpan.FromDays(1));
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly string _dir;
    private readonly ProblemReportService _problems;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly RoomHelpLimits _limits;
    private readonly Room[] _rooms;

    public RoomRatingService(string dataDirectory, int slots, ProblemReportService problems, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null)
    {
        _dir = Path.Combine(dataDirectory, "history", "ratings"); // goes along with an export that includes history
        _problems = problems; _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _limits = new RoomHelpLimits(_clock);
        _rooms = Enumerable.Range(0, slots).Select(_ => new Room()).ToArray();
    }

    private Room Of(int slot) => slot >= 1 && slot <= _rooms.Length ? _rooms[slot - 1] : throw new ArgumentException($"Slot must be 1 to {_rooms.Length}.");
    private string FileOf(int slot) => Path.Combine(_dir, $"slot{slot:00}.json");
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock(), _zone).DateTime);

    /// <summary>Counts a rating. Throws <see cref="ArgumentException"/> for something that isn't a choice or a text that is too long, <see cref="InvalidOperationException"/> if it can't be saved.</summary>
    /// <param name="caller">Tells one phone or account from another for the limit. Only held in memory, and for ten minutes.</param>
    public RatingResult Rate(RatingRequest r, string caller)
    {
        var room = Of(r.Slot);
        var what = r.Up || string.IsNullOrWhiteSpace(r.What) ? null : r.What.Trim();
        if (what != null && PlaybookSymptoms.ForPeople.All(s => s.Id != what)) throw new ArgumentException("Choose what went wrong from the list, or leave it out.");
        var text = r.Up || string.IsNullOrWhiteSpace(r.Text) ? null : new string(r.Text.Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        if (text?.Length > ProblemReportService.MaxText) throw new ArgumentException($"The text can be at most {ProblemReportService.MaxText} characters.");
        lock (room.Gate)
        {
            if (_limits.Take($"{r.Slot}|{caller}", PerCaller) is { } own) return new(false, "You rated this room a moment ago. Thank you.", null, own);
            if ((_limits.Take($"hour|{r.Slot}", PerHour) ?? _limits.Take($"day|{r.Slot}", PerDay)) is { } wait) return new(false, "This room was rated very often lately. Try again later.", null, wait);
            string? report = null;
            if (!r.Up && !(r.Stranger && RoomHelpReport.TooMany(_problems.Store, r.Slot, _clock())))
                report = _problems.Report(new ProblemRequest(r.Slot, what, text, Who, ProblemReport.FromRating)).Report?.Id;
            var f = Load(r.Slot, room);
            var today = Today;
            if (!f.Days.TryGetValue(today, out var day)) f.Days[today] = day = new();
            if (r.Up) day.Up++;
            else
            {
                day.Down++;
                if (what != null) day.What[what] = day.What.GetValueOrDefault(what) + 1;
                f.Downs.Add(new(_clock(), what, report, report == null ? text : null));
                if (f.Downs.Count > MaxDowns) f.Downs.RemoveRange(0, f.Downs.Count - MaxDowns);
            }
            f.Downs.RemoveAll(d => d.Time < _clock().AddDays(-KeepDays));
            foreach (var old in f.Days.Keys.Where(d => d < today.AddDays(-KeepDays)).ToList()) f.Days.Remove(old);
            try { Save(r.Slot, f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { room.File = null; throw new InvalidOperationException($"The rating couldn't be saved: {e.Message}", e); }
            return new(true, r.Up ? "Thank you!" : report != null ? "Thank you. The people who look after this room will see it, with what the room was doing."
                : "Thank you. It was counted. Problems were already reported here a short while ago, so no new report was made.", report);
        }
    }

    public bool Has(int slot) { var r = Of(slot); lock (r.Gate) return Load(slot, r) is { } f && (f.Days.Count > 0 || r.Problem != null); }

    /// <summary>The room's ratings over the last <paramref name="days"/> days (today included), next to as many days before.</summary>
    public RoomRatingSummary Get(int slot, int days)
    {
        days = Math.Clamp(days, 1, KeepDays);
        var room = Of(slot);
        lock (room.Gate)
        {
            var f = Load(slot, room);
            var from = Today.AddDays(1 - days);
            var now = f.Days.Where(d => d.Key >= from).Select(d => new RatingDay(d.Key, d.Value.Up, d.Value.Down, new Dictionary<string, int>(d.Value.What))).ToList();
            var was = f.Days.Where(d => d.Key < from && d.Key >= from.AddDays(-days)).Select(d => d.Value).ToList();
            int up = now.Sum(d => d.Up), down = now.Sum(d => d.Down), upWas = was.Sum(d => d.Up), downWas = was.Sum(d => d.Down);
            int? percent = Percent(up, down), before = Percent(upWas, downWas);
            var trend = up + down < TrendRatings || upWas + downWas < TrendRatings ? null : percent - before >= TrendPoints ? "better" : before - percent >= TrendPoints ? "worse" : "same";
            var text = percent == null ? $"Nobody rated this room in the last {days} days."
                : $"{up} of {up + down} rating{(up + down == 1 ? " was" : "s were")} good ({percent}%)"
                  + trend switch { "better" => $", better than the {before}% of the {days} days before.", "worse" => $", worse than the {before}% of the {days} days before.", "same" => $", about the same as in the {days} days before.", _ => "." };
            var what = now.SelectMany(d => d.What).GroupBy(w => w.Key).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(w => w.Value))).OrderByDescending(w => w.Value).ThenBy(w => w.Key, StringComparer.Ordinal).ToList();
            var downs = f.Downs.Where(d => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(d.Time, _zone).DateTime) >= from).Reverse().ToList();
            return new(up, down, percent, before, trend, text, what, now, downs, room.Problem);
        }
    }

    private static int? Percent(int up, int down) => up + down == 0 ? null : (int)Math.Round(100.0 * up / (up + down), MidpointRounding.AwayFromZero);

    /// <summary>Reads everything from disk again (after an import).</summary>
    public void Reload() { foreach (var r in _rooms) lock (r.Gate) { r.File = null; r.Problem = null; } }

    private Saved Load(int slot, Room room)
    {
        if (room.File is { } known) return known;
        var path = FileOf(slot);
        try
        {
            if (!File.Exists(path)) return room.File = new();
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new JsonException("It is too big.");
            return room.File = Clean(JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json) ?? throw new JsonException("It is empty."));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            room.Problem = $"The saved ratings couldn't be read, so counting starts again. The old file is kept as {Path.GetFileName(path)}.bad.";
            return room.File = new();
        }
    }

    /// <summary>A file may come from anywhere: nothing missing, negative or endless.</summary>
    private static Saved Clean(Saved f)
    {
        static int N(int v) => Math.Clamp(v, 0, 100_000);
        var res = new Saved { Downs = (f.Downs ?? new()).Where(d => d != null).TakeLast(MaxDowns).Select(d => d with { What = Known(d.What) ? d.What : null, Text = d.Text is { Length: > ProblemReportService.MaxText } t ? t[..ProblemReportService.MaxText] : d.Text }).ToList() };
        foreach (var (date, d) in (f.Days ?? new()).Where(d => d.Value != null).TakeLast(KeepDays + 1))
            res.Days[date] = new() { Up = N(d.Up), Down = N(d.Down), What = (d.What ?? new()).Where(w => Known(w.Key)).ToDictionary(w => w.Key, w => N(w.Value)) };
        return res;
    }

    private static bool Known(string? what) => PlaybookSymptoms.ForPeople.Any(s => s.Id == what);

    private void Save(int slot, Saved f)
    {
        Directory.CreateDirectory(_dir);
        var tmp = FileOf(slot) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(f, Json));
        File.Move(tmp, FileOf(slot), true);
    }
}

/// <summary>"Rate this room" on the page behind the QR code. It shows no results: those are for whoever looks after the room.</summary>
public sealed class RoomHelpRating(RoomRatingService ratings) : IRoomHelpSection
{
    public string Id => "rate";
    public int Order => 80;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit> { ["up"] = new(30, TimeSpan.FromMinutes(1)), ["down"] = new(10, TimeSpan.FromMinutes(1)) };
    public object? Read(RoomHelpVisit visit) => new { choices = RoomHelpTrouble.Choices, max = ProblemReportService.MaxText };

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        var what = RoomHelpService.Text(body, "what");
        var r = new RatingRequest(visit.Slot, action == "up", string.IsNullOrEmpty(what) ? null : RoomHelpTrouble.Symptom(what), RoomHelpService.Text(body, "text", ProblemReportService.MaxText), Stranger: true);
        RatingResult done;
        try { done = ratings.Rate(r, "phone " + visit.Client); }
        catch (ArgumentException) { throw RoomHelpRefused.Bad(); }
        catch (InvalidOperationException) { throw new RoomHelpRefused(500, "The rating couldn't be saved. Please try again later."); }
        return done.Saved ? new { message = done.Message } : throw new RoomHelpRefused(429, done.Message, done.Retry);
    }
}
