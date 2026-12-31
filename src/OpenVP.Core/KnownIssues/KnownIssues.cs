using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.RoomHelp;

namespace OpenVP.Core.KnownIssues;

/// <summary>A fault in a room that people know about, in a person's plain words: what is wrong, what to do meanwhile, and when it should be fixed.</summary>
public sealed record KnownIssue
{
    /// <summary><see cref="State"/>: closed by someone (or by a passed check), not begun yet, showing now, or past its end.</summary>
    public const string Closed = "closed", Planned = "planned", Open = "open", Over = "over";
    public string Id { get; init; } = "";
    public int Slot { get; init; }
    public string Title { get; init; } = "";
    public string Workaround { get; init; } = "";
    /// <summary>What people notice (<see cref="PlaybookSymptoms"/>): new reports of the same are added to it. Null adds none by itself.</summary>
    public string? Symptom { get; init; }
    /// <summary>The day it should be fixed, or null when nobody knows.</summary>
    public DateOnly? Expected { get; init; }
    public DateTimeOffset Start { get; init; }
    /// <summary>From then on it isn't shown any more, whether it is fixed or not. Null: until it is closed.</summary>
    public DateTimeOffset? End { get; init; }
    /// <summary>Close it when the room's checks have all passed since it was opened.</summary>
    public bool AutoClose { get; init; }
    /// <summary>Also on the page behind the room's QR code, where anyone with the code can read it.</summary>
    public bool HelpPage { get; init; }
    public DateTimeOffset Opened { get; init; }
    public string By { get; init; } = "";
    /// <summary>The kind of the alert it was made from, or null.</summary>
    public string? AlertKind { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public string? ClosedBy { get; init; }
    public string? ClosedNote { get; init; }

    public string State(DateTimeOffset now) => ClosedAt != null ? Closed : now < Start ? Planned : End <= now ? Over : Open;
}

/// <summary>What to set; null leaves a field as it is, and an empty text takes a date, the symptom or the workaround away.</summary>
/// <param name="Expected">A day like 2026-03-31.</param>
/// <param name="Start">A time like 2026-03-31T08:00:00-05:00; without an offset it is the server's time zone.</param>
public sealed record KnownIssueChange(string? Title = null, string? Workaround = null, string? Symptom = null, string? Expected = null, string? Start = null, string? End = null, bool? AutoClose = null, bool? HelpPage = null);

/// <summary>An issue as people see it.</summary>
/// <param name="Expected">When it should be fixed, as a sentence.</param>
public sealed record KnownIssueShown(string Id, string Title, string Workaround, string Expected, string? Symptom, DateTimeOffset Since, bool HelpPage);

/// <summary>
/// Known issues (docs/known-issues.md): per slot what is broken now, shown on the status, health, report and QR pages so that nobody has to report it again. Kept in
/// <c>history/known-issues/issues.json</c>. Reports of the same symptom carry the issue's id (<see cref="ProblemReport.Issue"/>). Never touches a room. Safe to use from several threads.
/// Create it after the room checks and the problem reports, and dispose it before them.
/// </summary>
public sealed class KnownIssueService : IDisposable
{
    public const int MaxPerSlot = 50, MaxOpen = 10, MaxTitle = 120, MaxWorkaround = 300, MaxNote = 300;
    public const string NotThere = "There's no such known issue.";

    private sealed class FileShape { public List<KnownIssue?>? Issues { get; set; } }

    private readonly Processor _processor;
    private readonly RoomCheckService? _checks;
    private readonly ProblemReportService? _problems;
    private readonly Func<string, AlertView?>? _alert;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private List<KnownIssue> _issues = new();
    private volatile bool _disposed;

    /// <summary>What was wrong with the saved file, or null.</summary>
    public string? Problem { get; private set; }
    /// <summary>One was closed because the room's checks passed.</summary>
    public event Action<KnownIssue>? ClosedItself;

    /// <param name="alert">Finds an alert by its id, to make an issue from it.</param>
    public KnownIssueService(Processor processor, RoomCheckService? checks = null, ProblemReportService? problems = null, Func<string, AlertView?>? alert = null, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _checks = checks; _problems = problems; _alert = alert; _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Reload();
        if (checks != null) checks.Finished += OnFinished;
        if (problems != null) problems.Known = Match;
    }

    private string FilePath => Path.Combine(_processor.DataDirectory, "history", "known-issues", "issues.json");

    // ------------------------------------------------------------------ reading

    public string StateOf(KnownIssue i) => i.State(_clock());

    /// <summary>A slot's issues: the ones that show now, then what is planned, then the rest; newest first.</summary>
    public IReadOnlyList<KnownIssue> List(int slot)
    {
        var now = _clock();
        lock (_gate) return _issues.Where(i => i.Slot == slot).OrderBy(i => i.State(now) switch { KnownIssue.Open => 0, KnownIssue.Planned => 1, _ => 2 }).ThenByDescending(i => i.Opened).ToList();
    }

    public KnownIssue? Get(int slot, string? id) { lock (_gate) return _issues.Find(i => i.Slot == slot && i.Id == id); }

    /// <summary>What people should see in this room now.</summary>
    public IReadOnlyList<KnownIssueShown> Now(int slot)
    {
        var now = _clock();
        List<KnownIssue> on;
        lock (_gate) on = _issues.Where(i => i.Slot == slot && i.State(now) == KnownIssue.Open).ToList();
        return on.Select(i => new KnownIssueShown(i.Id, i.Title, i.Workaround, ExpectedText(i.Expected), i.Symptom, i.Start, i.HelpPage)).ToList();
    }

    private string ExpectedText(DateOnly? day)
    {
        if (day is not { } d) return "There's no date for the repair yet.";
        var text = d.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);
        return d >= Day(_clock()) ? $"It should be fixed by {text}." : $"It should have been fixed by {text}, but it takes longer.";
    }

    private DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, _zone).DateTime);

    /// <summary>The issue that a new report of this symptom belongs to, or null.</summary>
    private KnownIssueShown? Match(int slot, string? symptom) => symptom == null ? null : Now(slot).FirstOrDefault(i => i.Symptom == symptom);

    public IReadOnlyList<ProblemReport> Reports(KnownIssue i) => _problems?.Store.List(i.Slot).Where(r => r.Issue == i.Id).ToList() ?? [];

    // ------------------------------------------------------------------ changing

    /// <summary>
    /// Adds an issue (no <paramref name="id"/>) or changes one that isn't closed. A new one can come from a report, which is added to it, or from an alert; without a title it takes theirs.
    /// Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>, or <see cref="InvalidOperationException"/> if it can't be saved.
    /// </summary>
    public KnownIssue Save(int slot, string? id, KnownIssueChange c, string by, string? report = null, string? alert = null)
    {
        _ = _processor.Slot(slot);
        var r = string.IsNullOrWhiteSpace(report) ? null : _problems?.Store.Get(slot, report.Trim()) ?? throw new KeyNotFoundException("There's no such report in this room.");
        var a = string.IsNullOrWhiteSpace(alert) ? null : _alert?.Invoke(alert.Trim()) is { } found && found.Slot == slot ? found : throw new KeyNotFoundException("There's no such alert for this room.");
        KnownIssue now;
        lock (_gate)
        {
            var t = _clock();
            var at = id == null ? -1 : _issues.FindIndex(i => i.Slot == slot && i.Id == id);
            if (id != null && at < 0) throw new KeyNotFoundException(NotThere);
            if (at < 0 && _issues.Count(i => i.Slot == slot && i.State(t) is KnownIssue.Open or KnownIssue.Planned) >= MaxOpen) throw new ArgumentException($"A room can have at most {MaxOpen} known issues at once. Close one first.");
            var was = at >= 0 ? _issues[at] : new KnownIssue
            {
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Slot = slot, Opened = t, Start = t, By = by, AlertKind = a?.Kind, Symptom = r?.What,
                Title = Cut(r != null ? r.Summary : a != null ? RoomHelpService.Plain(a.Title) : "")
            };
            if (was.ClosedAt != null) throw new ArgumentException("This one is closed. Open it again first.");
            now = Valid(was with
            {
                Title = c.Title ?? was.Title, Workaround = c.Workaround ?? was.Workaround, Symptom = c.Symptom == null ? was.Symptom : c.Symptom.Trim() is { Length: > 0 } s ? s : null,
                Expected = c.Expected == null ? was.Expected : DayIn(c.Expected), Start = c.Start == null ? was.Start : TimeIn(c.Start) ?? t, End = c.End == null ? was.End : TimeIn(c.End),
                AutoClose = c.AutoClose ?? was.AutoClose, HelpPage = c.HelpPage ?? was.HelpPage
            });
            if (at < 0 && now.End <= t) throw new ArgumentException("The end is in the past.");
            var list = new List<KnownIssue>(_issues);
            if (at >= 0) list[at] = now; else list.Add(now);
            Write(Trim(list, t));
        }
        if (r != null) _problems!.SetIssue(slot, r.Id, now.Id);
        return now;
    }

    /// <summary>The fault is dealt with. Closing a closed one changes nothing. Null when there is none.</summary>
    /// <param name="closeReports">Also close the open reports that were added to it.</param>
    public KnownIssue? Close(int slot, string? id, string by, string? note = null, bool closeReports = false)
    {
        var words = Words(note, MaxNote, "note");
        var i = Change(slot, id, i => i.ClosedAt != null ? i : i with { ClosedAt = _clock(), ClosedBy = by, ClosedNote = words.Length == 0 ? null : words });
        if (i != null && closeReports) foreach (var r in Reports(i).Where(r => r.IsOpen)) _problems!.Close(slot, r.Id, by, $"Closed with the known issue “{i.Title}”.");
        return i;
    }

    /// <summary>It isn't fixed after all. An end that has passed is taken away. Null when there is none.</summary>
    public KnownIssue? Reopen(int slot, string? id) => Change(slot, id, i =>
    {
        var t = _clock();
        if (i.State(t) is KnownIssue.Open or KnownIssue.Planned) return i;
        if (_issues.Count(x => x.Slot == slot && x.State(t) is KnownIssue.Open or KnownIssue.Planned) >= MaxOpen) throw new ArgumentException($"A room can have at most {MaxOpen} known issues at once. Close one first.");
        return i with { ClosedAt = null, ClosedBy = null, ClosedNote = null, Opened = t, End = i.End <= t ? null : i.End };
    });

    /// <summary>Adds a report to an issue, or takes it out. Null when one of them isn't there.</summary>
    public ProblemReport? Attach(int slot, string? id, string? report, bool on = true) =>
        Get(slot, id) is not { } i || _problems?.Store.Get(slot, report) is not { } r || (!on && r.Issue != i.Id) ? null : _problems.SetIssue(slot, r.Id, on ? i.Id : null);

    private KnownIssue? Change(int slot, string? id, Func<KnownIssue, KnownIssue> change)
    {
        lock (_gate)
        {
            var at = _issues.FindIndex(i => i.Slot == slot && i.Id == id);
            if (at < 0) return null;
            var now = change(_issues[at]);
            if (now == _issues[at]) return now;
            Write(new List<KnownIssue>(_issues) { [at] = now });
            return now;
        }
    }

    // ------------------------------------------------------------------ closing by itself

    private void OnFinished(RoomCheckRun run)
    {
        if (_disposed) return;
        try
        {
            List<KnownIssue> wait;
            lock (_gate) wait = _issues.Where(i => i.Slot == run.Slot && i.AutoClose && StateOf(i) == KnownIssue.Open).ToList();
            if (wait.Count == 0) return;
            var health = _checks!.Health(run.Slot);
            if (health.Status != RoomHealth.Green) return;
            foreach (var i in wait)
            {
                // A check that passed before the fault was written down says nothing about it.
                var since = i.Opened > i.Start ? i.Opened : i.Start;
                if (health.Checks.Any(c => c.Enabled && !(c.Latest?.Started >= since))) continue;
                if (Close(i.Slot, i.Id, Actors.Auto, "Every check of the room has passed since.") is { } done) ClosedItself?.Invoke(done);
            }
        }
        catch (Exception e) { _processor.Slot(run.Slot).Log("Warning", $"The room's known issues couldn't be looked after: {e.Message}"); }
    }

    // ------------------------------------------------------------------ words and files

    private static string Cut(string s) => s.Length <= MaxTitle ? s : s[..(MaxTitle - 1)] + "…";

    private static string Words(string? s, int max, string what)
    {
        s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return s.Length <= max ? s : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }

    private static KnownIssue Valid(KnownIssue i)
    {
        i = i with { Title = Words(i.Title, MaxTitle, "text"), Workaround = Words(i.Workaround, MaxWorkaround, "workaround") };
        if (i.Title.Length == 0) throw new ArgumentException("Say what is wrong.");
        if (i.Symptom != null && PlaybookSymptoms.All.All(s => s.Id != i.Symptom)) throw new ArgumentException("Choose what people notice from the list, or leave it out.");
        if (i.Expected is { Year: < 2000 or > 2200 } || i.Start.Year is < 2000 or > 2200 || i.End is { Year: < 2000 or > 2200 }) throw new ArgumentException("Choose a day in this century.");
        if (i.End <= i.Start) throw new ArgumentException("The end has to be after the start.");
        return i;
    }

    private static DateOnly? DayIn(string s) => string.IsNullOrWhiteSpace(s) ? null
        : DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new ArgumentException("Write the day like 2026-03-31.");

    private DateTimeOffset? TimeIn(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.Length < 16 || s[10] != 'T' || !DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) throw new ArgumentException("Write the time like 2026-03-31T08:00.");
        try
        {
            if (t.Kind == DateTimeKind.Unspecified) return new DateTimeOffset(t, _zone.GetUtcOffset(t)).ToUniversalTime();
            return DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
        }
        catch (ArgumentException) { throw new ArgumentException("Choose a day in this century."); }
    }

    private static List<KnownIssue> Trim(List<KnownIssue> all, DateTimeOffset now)
    {
        // The oldest that are over make way.
        var drop = all.GroupBy(i => i.Slot).SelectMany(g => g.OrderBy(i => i.State(now) is KnownIssue.Open or KnownIssue.Planned).ThenBy(i => i.Opened).Take(g.Count() - MaxPerSlot)).Select(i => i.Id).ToHashSet();
        return drop.Count == 0 ? all : all.Where(i => !drop.Contains(i.Id)).ToList();
    }

    private void Write(List<KnownIssue> list)
    {
        try { IntegrationFiles.Save(FilePath, new FileShape { Issues = [.. list] }, ownerOnly: true); } // names of people
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The known issues couldn't be saved: {e.Message}", e); }
        _issues = list;
    }

    /// <summary>Reads the file again, after an import.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Problem = null;
            _issues = new();
            if (!File.Exists(FilePath)) return;
            try
            {
                if (new FileInfo(FilePath).Length > 8 * 1024 * 1024) throw new JsonException("It is too big.");
                var all = JsonSerializer.Deserialize<FileShape>(File.ReadAllText(FilePath), IntegrationFiles.Json)?.Issues ?? [];
                _issues = Trim(all.OfType<KnownIssue>().Where(i => i.Id is { Length: > 0 and <= 40 } && _processor.IsValidSlot(i.Slot)).DistinctBy(i => i.Id)
                    .Select(i => { try { return Valid(i with { By = i.By ?? "" }); } catch (ArgumentException) { return null; } }).OfType<KnownIssue>().ToList(), _clock());
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                try { File.Copy(FilePath, FilePath + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                Problem = "The saved known issues couldn't be read, so the list starts again. The old file is kept as issues.json.bad.";
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        if (_checks != null) _checks.Finished -= OnFinished;
        if (_problems != null) _problems.Known = null;
    }
}
