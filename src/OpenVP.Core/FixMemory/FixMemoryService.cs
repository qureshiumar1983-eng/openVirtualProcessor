using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Tickets;

namespace OpenVP.Core.FixMemory;

/// <summary>
/// Remembers what fixed what (docs/fix-memory.md): a playbook that was gone through to its end, a report that was closed, a ticket that was resolved, and what a person wrote
/// down. Asked about a trouble it answers with counts of incidents. Kept in <c>history/fix-memory/cases.json</c>; what other sites share is only in memory. It never touches a
/// room. Safe to use from several threads. Create it after the reports, tickets and playbooks, and dispose it before them.
/// </summary>
public sealed class FixMemoryService : IDisposable
{
    public const int MaxCases = 3000, MaxWords = 300, MaxName = 100;
    /// <summary>Playbooks gone through for the same trouble in the same room within this time are tries at one incident.</summary>
    public static readonly TimeSpan OneIncident = TimeSpan.FromHours(2);

    private sealed class FileShape { public List<FixCase?>? Cases { get; set; } }

    private readonly Processor _processor;
    private readonly ProblemReportService? _problems;
    private readonly TicketService? _tickets;
    private readonly PlaybookEngine? _playbooks;
    private readonly Func<PlaybookSituation, PlaybookSituation> _complete;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private List<FixCase> _cases = new(); // oldest first; replaced, never changed
    private volatile FixSharing _sharing = new();
    private volatile FixShare? _others;
    private bool _disposed;

    /// <summary>What was wrong with the saved file, or null.</summary>
    public string? Problem { get; private set; }

    /// <param name="complete">Fills in a device's kind, maker and model from the room model.</param>
    public FixMemoryService(Processor processor, ProblemReportService? problems = null, TicketService? tickets = null, PlaybookEngine? playbooks = null, Func<PlaybookSituation, PlaybookSituation>? complete = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _problems = problems; _tickets = tickets; _playbooks = playbooks; _complete = w => complete != null && _processor.IsValidSlot(w.Slot) ? complete(w) : w; // asked without a room, there is none to look in
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Reload();
        _sharing = IntegrationFiles.Load<SharingFile>(SharingPath) is var s ? new(s.On, s.Words, s.Name) : new();
        if (problems != null) problems.Settled += OnReport;
        if (tickets != null) tickets.Settled += OnTicket;
        if (playbooks != null) playbooks.Finished += OnSession;
    }

    private string FilePath => Path.Combine(_processor.DataDirectory, "history", "fix-memory", "cases.json");
    // Not with the history: what a person allowed at this site isn't carried to another one with an export.
    private string SharingPath => Path.Combine(_processor.DataDirectory, "fix-sharing.json");

    // ------------------------------------------------------------------ reading

    private List<FixCase> All { get { lock (_gate) return _cases; } }

    /// <summary>The last cases, newest first.</summary>
    public IReadOnlyList<FixCase> List(Func<int, bool>? visible = null, int max = 100) => All.AsEnumerable().Reverse().Where(c => visible?.Invoke(c.Slot) != false).Take(max).ToList();

    public FixCase? Get(int slot, string? id) => All.Find(c => c.Slot == slot && c.Id == id);

    private static List<FixRow> Incidents(IEnumerable<FixCase> cases) => cases.GroupBy(c => c.Incident).Select(g => FixMath.Incident(g.ToList())).ToList();

    /// <summary>What happened before with such a trouble here, or null when nothing did. Only counts the slots the caller may see.</summary>
    public FixCounts? Look(PlaybookSituation where, Func<int, bool>? visible = null)
    {
        where = _complete(where);
        return FixMath.Nearest(Incidents(All.Where(c => visible?.Invoke(c.Slot) != false)), where.Symptoms, where.AlertKind, where.DeviceKind, where.Maker, where.Model) is { } near ? FixMath.Count(near) : null;
    }

    /// <summary>The same from the other sites that share, or null.</summary>
    public FixCounts? Elsewhere(PlaybookSituation where)
    {
        if (_others is not { Rows: { Count: > 0 } rows } o) return null;
        where = _complete(where);
        if (FixMath.Nearest(rows, where.Symptoms, where.AlertKind, where.DeviceKind, where.Maker, where.Model) is not { } near) return null;
        var c = FixMath.Count(near);
        // One site can be behind several rows, so of several it is only sure how many there are at least.
        var from = Math.Clamp(near.Rows.Max(r => r.Sites), 1, Math.Max(1, o.Sites));
        var exact = near.Rows.Count == 1 || from == o.Sites;
        var sites = o.Sites <= 1 ? "the other site that shares" : from == o.Sites ? $"all {o.Sites} other sites that share" : $"{(exact ? "" : "least ")}{from} of the {o.Sites} other sites that share";
        var most = near.Rows.Any(r => r.Seen >= FixShare.MaxFromSite) ? $" (No site counts for more than {FixShare.MaxFromSite} of a kind.)" : "";
        return c with { Sites = from, Text = $"At {sites}: {char.ToLowerInvariant(c.Text[0])}{c.Text[1..]}{most}" };
    }

    /// <summary>What people at other sites wrote about such a trouble, where they allowed it.</summary>
    public IReadOnlyList<SharedWords> WordsElsewhere(PlaybookSituation where, int max = 10)
    {
        if (_others is not { Words: { Count: > 0 } words }) return [];
        where = _complete(where);
        return words.Where(w => (where.Symptoms.Count == 0 || w.Symptom != null && where.Symptoms.Contains(w.Symptom)) && (w.Model == null || where.Model == null || FixMath.Same(w.Model, where.Model))).Take(max).ToList();
    }

    /// <summary>How each playbook did for such a trouble, by its id, for the order in which they are offered. Only this OpenVP's own rooms count.</summary>
    public IReadOnlyDictionary<string, PlaybookPast> Past(PlaybookSituation where, Func<int, bool>? visible = null)
    {
        var res = new Dictionary<string, PlaybookPast>(StringComparer.Ordinal);
        foreach (var g in All.Where(c => c.Source == FixCase.FromPlaybook && c.PlaybookId != null && c.Worked != null && visible?.Invoke(c.Slot) != false).GroupBy(c => c.PlaybookId!))
        {
            // One row per incident, with how this playbook ended the last time it was tried on it.
            var rows = g.GroupBy(c => c.Incident).Select(i => FixMath.Incident([i.Last()])).ToList();
            if (FixMath.Nearest(rows, where.Symptoms, where.AlertKind, where.DeviceKind, where.Maker, where.Model) is not { } near) continue;
            var (yes, no) = (near.Rows.Sum(r => r.Fixed), near.Rows.Sum(r => r.NotFixed));
            res[g.Key] = new(yes, no, $"It fixed this {yes} of {yes + no} times{near.Scope switch { FixCounts.ByModel => $" on this model ({near.About})", FixCounts.ByKind => $" on this kind of device ({near.About})", _ => " here" }}");
        }
        return res;
    }

    // ------------------------------------------------------------------ writing down

    /// <summary>
    /// Remembers what a person says was wrong and what fixed it. Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/> for a report or ticket that isn't there,
    /// or <see cref="InvalidOperationException"/> if it can't be saved.
    /// </summary>
    public FixCase Add(FixNote n, string by)
    {
        _ = _processor.Slot(n.Slot);
        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        n = n with { Symptom = Blank(n.Symptom), DeviceId = Blank(n.DeviceId), Cause = Blank(n.Cause), Fix = Blank(n.Fix), Report = Blank(n.Report), Ticket = Blank(n.Ticket) };
        if (n.Fix != null && !FixWords.IsFix(n.Fix)) throw new ArgumentException("Choose what fixed it from the list, or leave it out.");
        if (n.Cause != null && !FixWords.IsCause(n.Cause)) throw new ArgumentException("Choose the cause from the list, or leave it out.");
        if (n.Symptom != null && !Playbook.IsValidId(n.Symptom)) throw new ArgumentException("Choose what people notice from the list, or leave it out.");
        var words = Words(n.Words, MaxWords, "text");
        if (n.Fix == null && n.Cause == null && words == null && n.Worked == null) throw new ArgumentException("Say what the cause was or what fixed it.");
        var c = new FixCase
        {
            Id = NewId(), Time = _clock(), Slot = n.Slot, Symptom = n.Symptom, AlertKind = n.AlertKind, DeviceId = Words(n.DeviceId, MaxName, "device"), DeviceKind = Words(n.DeviceKind, MaxName, "kind of device"), Maker = Words(n.Maker, MaxName, "maker"),
            Model = Words(n.Model, MaxName, "model"), Cause = n.Cause, Fix = n.Fix, Words = words, Worked = n.Worked ?? (n.Fix != null ? true : null), Source = n.Source, SourceId = n.SourceId, By = by
        };
        var since = n.Since;
        if (n.Report != null)
        {
            var r = _problems?.Store.Get(n.Slot, n.Report) ?? throw new KeyNotFoundException("There's no such report in this room.");
            (c, since) = (OfReport(c, r), r.Time);
        }
        else if (n.Ticket != null)
        {
            var t = _tickets?.Get(n.Slot, n.Ticket) ?? throw new KeyNotFoundException("There's no such ticket in this room.");
            (c, since) = (OfTicket(c, t), t.Opened);
        }
        c = Complete(c);
        if ((c.Symptom ?? c.AlertKind ?? c.DeviceKind ?? c.Model) == null) throw new ArgumentException("Say what people noticed, or which device it was.");
        return Put(c, since)!;
    }

    /// <summary>A fix that was written down turned out not to help. Null when nothing was written down for that source.</summary>
    public FixCase? DidNotHold(int slot, string source, string sourceId)
    {
        lock (_gate)
        {
            var at = _cases.FindLastIndex(c => c.Slot == slot && c.Source == source && c.SourceId == sourceId);
            if (at < 0) return null;
            var was = _cases[at];
            var list = new List<FixCase>(_cases);
            // Nothing was known of a blank one but that it was over, and it isn't.
            if (was.Blank) list.RemoveAt(at); else list[at] = was with { Worked = false };
            Write(list);
            return was with { Worked = false };
        }
    }

    /// <summary>Takes back one that was a mistake. Null when there is none.</summary>
    public FixCase? Delete(int slot, string? id)
    {
        lock (_gate)
        {
            if (_cases.Find(c => c.Slot == slot && c.Id == id) is not { } gone) return null;
            Write(_cases.Where(c => c != gone).ToList());
            return gone;
        }
    }

    private FixCase OfReport(FixCase c, ProblemReport r)
    {
        c = c with { Source = c.Source == FixCase.FromNote ? FixCase.FromReport : c.Source, SourceId = c.SourceId ?? r.Id, Symptom = c.Symptom ?? r.What };
        return c;
    }

    private static FixCase OfTicket(FixCase c, Ticket t) => c with
    {
        Source = c.Source == FixCase.FromNote ? FixCase.FromTicket : c.Source, SourceId = c.SourceId ?? t.Id, Symptom = c.Symptom ?? t.About?.Symptom, AlertKind = c.AlertKind ?? AlertKinds.CheckFailed, DeviceId = c.DeviceId ?? t.About?.DeviceId,
        DeviceKind = c.DeviceKind ?? t.About?.DeviceKind, Maker = c.Maker ?? t.About?.Maker, Model = c.Model ?? t.About?.Model
    };

    private FixCase Complete(FixCase c)
    {
        var w = _complete(new PlaybookSituation { Slot = c.Slot, DeviceId = c.DeviceId, DeviceKind = c.DeviceKind, Maker = c.Maker, Model = c.Model });
        return c with { DeviceKind = Cut(w.DeviceKind), Maker = Cut(w.Maker), Model = Cut(w.Model) };
        static string? Cut(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is { Length: > MaxName } x ? x[..MaxName] : s.Trim();
    }

    /// <summary>Two are about the same trouble when the symptom (or, without one, the alert) is the same and they don't name different devices.</summary>
    private static bool Same(FixCase a, FixCase b) => a.Slot == b.Slot && (a.DeviceId == null || b.DeviceId == null || a.DeviceId == b.DeviceId)
        && (a.Symptom != null || b.Symptom != null ? a.Symptom == b.Symptom : a.AlertKind != null && a.AlertKind == b.AlertKind);

    /// <summary>Adds a case to the incident it belongs to: what was written down in the room about the same trouble since it began. A blank one is only kept when nothing else is known.</summary>
    private FixCase? Put(FixCase c, DateTimeOffset? since)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            var from = since ?? c.Time;
            var mine = _cases.Where(x => x.Time >= from && Same(x, c) || (c.SourceId != null && x.Slot == c.Slot && x.Source == c.Source && x.SourceId == c.SourceId)).ToList();
            c = c with { Incident = mine.LastOrDefault()?.Incident ?? c.Id };
            if (c.Blank && mine.Count > 0) return mine[^1];
            var ids = mine.Select(x => x.Incident).ToHashSet(StringComparer.Ordinal);
            var list = _cases.Where(x => !(x.Blank && ids.Contains(x.Incident))).Select(x => ids.Contains(x.Incident) && x.Incident != c.Incident ? x with { Incident = c.Incident } : x).Append(c).ToList();
            Write(list.Count > MaxCases ? list[^MaxCases..] : list);
            return c;
        }
    }

    // ------------------------------------------------------------------ by itself

    private void OnReport(ProblemReport r)
    {
        if (r.IsOpen) { Try(r.Slot, () => DidNotHold(r.Slot, FixCase.FromReport, r.Id)); return; }
        if (r.What != null) Try(r.Slot, () => Put(OfReport(new FixCase { Id = NewId(), Time = _clock(), Slot = r.Slot, By = r.ClosedBy ?? "" }, r), r.Time));
    }

    private void OnTicket(Ticket t) => Try(t.Slot, () => Put(Complete(OfTicket(new FixCase { Id = NewId(), Time = _clock(), Slot = t.Slot, By = Actors.Auto }, t)), t.Opened));

    private void OnSession(PlaybookSessionView v)
    {
        // Stopped, forgotten or handed over half-way says nothing about the playbook.
        if (v.DryRun || !v.ReachedEnd) return;
        var worked = v.Result == PlaybookResult.Fixed;
        var did = v.History.LastOrDefault(h => h.Outcome == "done");
        if (!worked && did == null) return;
        var fix = did == null ? null : did.Kind != "act" ? FixWords.Steps : v.LastDone switch
        {
            PlaybookAction.PowerCycle => FixWords.PowerCycle, PlaybookAction.Restart => FixWords.RestartProgram, PlaybookAction.Reconnect => FixWords.Reconnect, _ => FixWords.Control
        };
        var w = v.Situation;
        Try(w.Slot, () => Put(Complete(new FixCase
        {
            Id = NewId(), Time = _clock(), Slot = w.Slot, Symptom = w.Symptoms.FirstOrDefault(Playbook.IsValidId), AlertKind = w.AlertKind, DeviceId = w.DeviceId, DeviceKind = w.DeviceKind, Maker = w.Maker, Model = w.Model, Fix = fix, Worked = worked,
            Source = FixCase.FromPlaybook, SourceId = v.Id, PlaybookId = v.PlaybookId, PlaybookTitle = v.Title, By = v.StartedBy
        }), v.Started - OneIncident));
    }

    private void Try(int slot, Action work)
    {
        try { work(); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { _processor.Slot(slot).Log("Warning", $"What fixed a problem couldn't be remembered: {e.Message}"); }
    }

    // ------------------------------------------------------------------ sharing

    public FixSharing Sharing => _sharing;
    /// <summary>How many other sites share, or null while this one doesn't or the hub hasn't said.</summary>
    public int? OtherSites => _others?.Sites;

    private sealed class SharingFile { public bool On { get; set; } public bool Words { get; set; } public bool Name { get; set; } }

    public FixSharing Share(FixSharing s)
    {
        if (!s.On) s = new();
        try { IntegrationFiles.Save(SharingPath, new SharingFile { On = s.On, Words = s.Words, Name = s.Name }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The setting couldn't be saved: {e.Message}", e); }
        _sharing = s;
        if (!s.On) _others = null;
        return s;
    }

    /// <summary>What goes to the hub now; null when sharing was never switched on here.</summary>
    /// <param name="slots">The slots the hub may see; null means all.</param>
    public FixShare? Outgoing(IReadOnlyList<int>? slots, IEnumerable<string?> names)
    {
        var s = _sharing;
        if (!s.On) return File.Exists(SharingPath) ? new FixShare(FixShare.Version, false) : null;
        var mine = All.Where(c => slots == null || slots.Contains(c.Slot)).ToList();
        return FixShare.Make(s, Incidents(mine), mine, names.Concat(_processor.Slots.Select(x => x.Name)));
    }

    /// <summary>What the hub says the other sites know. An older hub doesn't cap what one site counts for, so it is done here too.</summary>
    public void Incoming(JsonElement body) { if (_sharing.On && FixShare.Read(body) is { On: true } s) _others = s with { Rows = s.Rows?.Select(r => FixMath.Cap(r, Math.Max(1, r.Sites) * FixShare.MaxFromSite)).ToList() }; }

    // ------------------------------------------------------------------ files

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    private static string? Words(string? s, int max, string what)
    {
        s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length <= max ? s : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }

    private void Write(List<FixCase> list)
    {
        try { IntegrationFiles.Save(FilePath, new FileShape { Cases = [.. list] }, ownerOnly: true); } // names and people's own words
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The fix memory couldn't be saved: {e.Message}", e); }
        _cases = list;
    }

    /// <summary>Reads the file again, after an import.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Problem = null;
            _cases = new();
            if (!File.Exists(FilePath)) return;
            try
            {
                if (new FileInfo(FilePath).Length > 16 * 1024 * 1024) throw new JsonException("It is too big.");
                _cases = (JsonSerializer.Deserialize<FileShape>(File.ReadAllText(FilePath), IntegrationFiles.Json)?.Cases ?? []).OfType<FixCase>()
                    .Where(c => c.Id is { Length: > 0 and <= 40 } && _processor.IsValidSlot(c.Slot) && (c.Fix == null || FixWords.IsFix(c.Fix)) && (c.Cause == null || FixWords.IsCause(c.Cause)) && !(c.Words?.Length > MaxWords)).DistinctBy(c => c.Id)
                    .Select(c => c with { Incident = c.Incident is { Length: > 0 } ? c.Incident : c.Id, By = c.By ?? "", Source = c.Source ?? FixCase.FromNote }).OrderBy(c => c.Time).TakeLast(MaxCases).ToList();
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                try { File.Copy(FilePath, FilePath + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                Problem = "The saved fix memory couldn't be read, so it starts again. The old file is kept as cases.json.bad.";
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        if (_problems != null) _problems.Settled -= OnReport;
        if (_tickets != null) _tickets.Settled -= OnTicket;
        if (_playbooks != null) _playbooks.Finished -= OnSession;
    }
}
