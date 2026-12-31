using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;
using OpenVP.Core.KnownIssues;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Reports;
using OpenVP.Core.Rooms;
using OpenVP.Core.Tickets;

namespace OpenVP.Core.Desk;

public sealed record DeskNote(DateTimeOffset Time, string By, string Text);
/// <summary>Somebody said that it is fixed, and OpenVP hasn't seen the proof yet.</summary>
public sealed record DeskFixed(DateTimeOffset At, string By);
/// <param name="Url">A page of this console.</param>
public sealed record DeskEvidence(string Text, string? Url = null);
public sealed record DeskPlaybook(string Id, string Title, PlaybookSituation Facts);

/// <summary>One thing that needs somebody. It is a view of a report, a ticket, a red room or a device's fault; only who looks after it and the notes are the desk's own.</summary>
/// <param name="Ref">The id of the report or ticket, or of the device's error table link or watch.</param>
/// <param name="Rank">0 needs somebody first, 3 is only information.</param>
public sealed record DeskItem(string Id, string Kind, int Slot, string Room, string Title, IReadOnlyList<string> Details, DateTimeOffset? Since, int Rank, string? Ref)
{
    public const string Report = "report", Ticket = "ticket", RedRoom = "room", Fault = "fault", Silent = "silent";
    public IReadOnlyList<DeskEvidence> Evidence { get; init; } = [];
    public PlaybookSituation Facts { get; init; } = new();
    public DeskPlaybook? Playbook { get; init; }
    /// <summary>What happened before with such a trouble, with its numbers.</summary>
    public string? Before { get; init; }
    public string? KnownIssue { get; init; }
    public string? Assignee { get; init; }
    public IReadOnlyList<DeskNote> Notes { get; init; } = [];
    public DeskFixed? Fixed { get; init; }
}

/// <summary>What OpenVP itself sees of something that should be fixed. Null: it can't tell.</summary>
public sealed record DeskProof(bool? Gone, string Text);

/// <summary>
/// The service desk (docs/service-desk.md): one queue of open reports, tickets, red rooms and device faults. It reads them where they are; <c>desk/desk.json</c> only has who
/// looks after what and notes on what has no notes of its own. Closing a report closes it; everything else is only over when the room or the device shows it. Never touches a
/// room. Safe to use from several threads.
/// </summary>
public sealed class DeskService
{
    public const int MaxKept = 500, MaxNotes = 50, MaxText = 1000, MaxName = 60;
    public const string NotThere = "This isn't in the queue any more.";
    /// <summary>Something that comes back within this time is the same thing, with its notes.</summary>
    public static readonly TimeSpan SameThing = TimeSpan.FromHours(1);
    /// <summary>How long something may still be wrong after it was called fixed.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    private sealed record Kept
    {
        public string Id { get; init; } = "";
        public int Slot { get; init; }
        public string? Assignee { get; init; }
        public IReadOnlyList<DeskNote> Notes { get; init; } = [];
        public DeskFixed? Fixed { get; init; }
        public DateTimeOffset Seen { get; init; }
    }
    private sealed class FileShape { public List<Kept?>? Items { get; set; } }

    private readonly Processor _processor;
    private readonly ProblemReportService _problems;
    private readonly TicketService _tickets;
    private readonly RoomStatusService _status;
    private readonly RoomCheckService _checks;
    private readonly NextSteps _next;
    private readonly DeviceFaultEngine _faults;
    private readonly PlaybookEngine _playbooks;
    private readonly FixMemoryService _fixes;
    private readonly RoomModels _rooms;
    private readonly KnownIssueService? _issues;
    private readonly Func<PlaybookSituation, PlaybookSituation> _complete;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private Dictionary<string, Kept> _kept = new(StringComparer.Ordinal);

    public string? Problem { get; private set; }

    public DeskService(Processor processor, ProblemReportService problems, TicketService tickets, RoomStatusService status, RoomCheckService checks, NextSteps next, DeviceFaultEngine faults, PlaybookEngine playbooks, FixMemoryService fixes, RoomModels rooms,
        KnownIssueService? issues = null, Func<PlaybookSituation, PlaybookSituation>? complete = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _problems = problems; _tickets = tickets; _status = status; _checks = checks; _next = next; _faults = faults; _playbooks = playbooks; _fixes = fixes; _rooms = rooms; _issues = issues;
        _complete = complete ?? (w => w); _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    private string FilePath => Path.Combine(_processor.DataDirectory, "desk", "desk.json");

    // ------------------------------------------------------------------ the queue

    private static string IdOf(string kind, int slot, string natural) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}|{slot}|{natural}"))).ToLowerInvariant()[..12];

    /// <summary>Everything that needs somebody in these rooms: what is worst and has waited longest first, then what waits for its proof.</summary>
    public IReadOnlyList<DeskItem> Queue(Func<int, bool>? visible = null)
    {
        var red = _status.Build(visible).Rooms.ToDictionary(r => r.Slot);
        var open = _tickets.List(Ticket.Open);
        var list = new List<DeskItem>();
        foreach (var s in _processor.Slots.Where(s => visible?.Invoke(s.Number) != false))
        {
            var n = s.Number;
            var room = _status.NameOf(n);
            var ticket = open.FirstOrDefault(t => t.Slot == n);
            if (ticket != null) list.Add(OfTicket(ticket, room));
            // A room with a ticket is red for the reason that is on the ticket.
            else if (red.GetValueOrDefault(n) is { Status: RoomHealth.Red } row) list.Add(OfRoom(row, room));
            list.AddRange(_problems.Store.List(n).Where(r => r.IsOpen).Select(r => OfReport(r, room)));
            list.AddRange(OfDevices(s, room));
        }
        list = list.Select(With).ToList();
        Forget(list, visible);
        return list.OrderBy(i => i.Fixed != null).ThenBy(i => i.Rank).ThenBy(i => i.Since ?? DateTimeOffset.MinValue).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
    }

    public DeskItem? Get(int slot, string? id) => Queue(n => n == slot).FirstOrDefault(i => i.Id == id);

    private DeskItem Suggest(DeskItem i, NextStepGuide? guide = null)
    {
        var facts = _complete(guide?.Facts ?? i.Facts) with { Slot = i.Slot };
        var asks = facts.Symptoms.Count > 0 || facts.AlertKind != null || facts.FailedTest != null;
        var book = guide != null ? new DeskPlaybook(guide.Id, guide.Title, facts) : asks && _playbooks.Match(facts, 1).FirstOrDefault() is { } m ? new(m.Id, m.Title, facts) : null;
        return i with { Facts = facts, Playbook = book, Before = asks ? _fixes.Look(facts, n => Security.Principal.Current?.CanSlot(n) ?? true)?.Text : null };
    }

    private DeskItem OfReport(ProblemReport r, string room)
    {
        var details = new List<string>();
        if (r.Text != null && r.Text != r.Summary) details.Add($"“{r.Text}”");
        details.Add($"Reported by {r.By}.");
        details.AddRange(r.Faults.Take(5).Select(f => $"Known then: {(f.Device == null ? "" : f.Device + ": ")}{f.Text}{(f.Action == null ? "" : " " + f.Action)}"));
        var devices = r.Faults.Where(f => f.Device != null).Select(f => f.Device!).Distinct().ToList();
        var device = devices.Count == 1 ? DeviceNamed(r.Slot, devices[0]) : null;
        var issue = r.Issue == null ? null : _issues?.Get(r.Slot, r.Issue)?.Title;
        var evidence = new List<DeskEvidence> { new("What the room was doing: " + r.State.ReplaceLineEndings(" ")) };
        if (r.CaptureId != null) evidence.Add(new("The minutes before it, in the flight recorder", $"flight.html?slot={r.Slot}"));
        evidence.Add(new("The report", $"problem.html?slot={r.Slot}#reports"));
        return Suggest(new DeskItem(IdOf(DeskItem.Report, r.Slot, r.Id), DeskItem.Report, r.Slot, room, r.Summary, details, r.Time, issue != null ? 3 : 1, r.Id)
        {
            Evidence = evidence, KnownIssue = issue, Notes = r.Notes.Select(n => new DeskNote(n.Time, n.By, n.Text)).ToList(), Facts = new() { Slot = r.Slot, Symptoms = r.What == null ? [] : [r.What], DeviceId = device?.Id }
        });
    }

    private DeskItem OfTicket(Ticket t, string room)
    {
        var details = new List<string> { $"Failed {(t.Failures == 1 ? "once" : $"{t.Failures} times")}." };
        if (t.NextStep != null) details.Add(t.NextStep);
        if (t.ExternalId != null) details.Add($"Number in the ticket system: {t.ExternalId}.");
        if (t.Cause != null) details.Add($"{TicketBody.AiLabel}: {t.Cause.Text}");
        var evidence = t.Runs.Reverse().Take(3).Select(r => new DeskEvidence($"“{r.Check}” failed {When(r.Time)}", TicketBody.ReportOf(t, r, null))).ToList();
        if (t.Capture != null) evidence.Add(new("The minutes before the ticket, in the flight recorder", $"flight.html?slot={t.Slot}"));
        var a = t.About;
        var facts = new PlaybookSituation { Slot = t.Slot, Symptoms = a?.Symptom == null ? [] : [a.Symptom], DeviceId = a?.DeviceId, DeviceKind = a?.DeviceKind, Maker = a?.Maker, Model = a?.Model, AlertKind = AlertKinds.CheckFailed };
        return Suggest(new DeskItem(IdOf(DeskItem.Ticket, t.Slot, t.Id), DeskItem.Ticket, t.Slot, room, t.Reason, details, t.FirstFailed, 0, t.Id) { Evidence = evidence, Facts = facts },
            t.PlaybookId is { } id && _playbooks.Has(id) ? new(id, t.PlaybookTitle ?? id, facts) : null);
    }

    private DeskItem OfRoom(RoomStatusRow row, string room)
    {
        var step = _next.For(row);
        var failed = _checks.Health(row.Slot).Checks.Where(c => c.Enabled && c.Status == RoomHealth.Red && c.Latest != null).ToList();
        var stopped = _processor.Slot(row.Slot).State != SlotState.Running;
        var since = stopped ? null : failed.Select(c => (DateTimeOffset?)RedSince(row.Slot, c)).Min();
        var evidence = failed.Take(3).Select(c => new DeskEvidence($"“{c.Name}” failed {When(c.Latest!.Finished)}", $"/api/slots/{row.Slot}/reports/{c.Latest.Id}")).ToList();
        evidence.Add(new("Room health", "health.html"));
        var details = new List<string>();
        if (step != null) { details.Add(step.Text); details.AddRange(step.Because.Take(4)); }
        // The words say what is wrong now; the item stays the same one while they change.
        return Suggest(new DeskItem(IdOf(DeskItem.RedRoom, row.Slot, stopped ? "stopped" : "red"), DeskItem.RedRoom, row.Slot, room, string.Join(" ", row.Text.Select(RoomStatusService.Sentence)), details, since, 0, null)
        {
            Evidence = evidence, KnownIssue = row.Issues.FirstOrDefault()?.Title, Facts = step?.Guide?.Facts ?? new() { Slot = row.Slot, Symptoms = stopped ? [PlaybookSymptoms.ProgramStopped] : [], AlertKind = stopped ? null : AlertKinds.CheckFailed }
        }, step?.Guide);
    }

    private DateTimeOffset RedSince(int slot, RoomCheckHealth c)
    {
        var first = c.Latest!.Finished;
        foreach (var r in _checks.History.Query(slot, 200, c.CheckId).Where(r => r.Kind == c.Kind)) { if (r.Status == RoomHealth.Green) break; if (r.Status == RoomHealth.Red) first = r.Finished; }
        return first;
    }

    private IEnumerable<DeskItem> OfDevices(ProgramSlot s, string room)
    {
        var n = s.Number;
        foreach (var d in _faults.Devices(n))
            foreach (var f in d.Active.Where(f => f.Lasting))
            {
                var device = DeviceNamed(n, d.Link.Name) ?? _rooms.Get(n)?.DeviceList.FirstOrDefault(x => x.Origin.Confirmed && FleetReporter.SameDevice(s, new DeviceWatchDef { Kind = d.Link.Kind, Target = d.Link.Target }, x.Connection));
                var details = new List<string>();
                if (f.Meaning.Length > 0) details.Add(f.Meaning);
                if (f.Action.Length > 0) details.Add((f.Audience == FaultAudience.Technician ? "For a technician: " : "") + f.Action);
                if (f.FromSimulator) details.Add("A simulator says so, not the real device.");
                yield return Suggest(new DeskItem(IdOf(DeskItem.Fault, n, $"{d.Link.Id}|{f.Code}"), DeskItem.Fault, n, room, $"{d.Link.Name}: {f.Title}", details, f.FirstTime, f.Severity == AlertSeverity.Critical ? 0 : f.Severity == AlertSeverity.Warning ? 2 : 3, d.Link.Id)
                {
                    Evidence = [new($"The device said so {(f.Count == 1 ? "once" : $"{f.Count} times")}, last {When(f.LastTime)}", "devices.html")], Facts = new() { Slot = n, AlertKind = AlertKinds.DeviceFault, DeviceId = device?.Id }
                });
            }
        if (!s.Io.DeviceWatches.Active) yield break;
        foreach (var w in s.Io.DeviceWatches.All.Where(w => w.Watch.Enabled && w.State == DeviceWatchState.NotAnswering))
        {
            var device = _rooms.Get(n)?.DeviceList.FirstOrDefault(x => x.Origin.Confirmed && FleetReporter.SameDevice(s, w.Watch, x.Connection)) ?? DeviceNamed(n, w.Watch.Name);
            yield return Suggest(new DeskItem(IdOf(DeskItem.Silent, n, w.Watch.Id), DeskItem.Silent, n, room, $"{device?.Name ?? w.Watch.Name}: it isn't answering", w.LastReply is { } last ? [$"It last answered {When(last)}."] : ["It hasn't answered since OpenVP started."], w.Since, 1, w.Watch.Id)
            {
                Evidence = [new("Watched devices", "devices.html")], Facts = new() { Slot = n, Symptoms = [device?.Kind == RoomKinds.TouchPanel ? PlaybookSymptoms.PanelOffline : PlaybookSymptoms.DeviceNotAnswering], DeviceId = device?.Id }
            });
        }
    }

    private RoomDevice? DeviceNamed(int slot, string name) => _rooms.Get(slot)?.DeviceList.FirstOrDefault(d => d.Origin.Confirmed && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    private static string When(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm") + " UTC";

    // ------------------------------------------------------------------ is it really over?

    /// <summary>What OpenVP sees now of an item, also when it isn't in the queue any more. It only looks.</summary>
    public DeskProof Proof(string kind, int slot, string id, string? reference)
    {
        var s = _processor.Slot(slot);
        switch (kind)
        {
            case DeskItem.Report: return new(null, "OpenVP can't see this by itself. Look, or ask the person who reported it.");
            case DeskItem.Ticket when _tickets.Get(slot, reference) is not { } t: return new(null, "The ticket isn't kept any more.");
            case DeskItem.Ticket when _tickets.Get(slot, reference)!.IsOpen: return new(false, "The ticket stays open until the room's checks pass.");
            case DeskItem.Ticket: return new(true, "The room's checks passed again.");
            case DeskItem.RedRoom:
                var row = _status.Build(n => n == slot).Rooms.FirstOrDefault();
                return row == null ? new(null, "Nothing is known about the room.") : row.Status == RoomHealth.Green ? new(true, "The room's checks passed.")
                    : new(row.Status == RoomHealth.Red ? false : null, string.Join(" ", row.Text.Select(RoomStatusService.Sentence)));
            case DeskItem.Fault:
                if (_faults.Find(slot, reference ?? "") is not { LastReply: not null } d) return new(null, "Nothing has been heard from the device, so nobody knows.");
                if (d.Active.FirstOrDefault(f => IdOf(DeskItem.Fault, slot, $"{d.Link.Id}|{f.Code}") == id) is { } still) return new(false, $"The device still reports it: {still.Title}.");
                return d.Simulated ? new(null, "A simulator answers, so this says nothing about the real device.") : new(true, "The device doesn't report it any more.");
            case DeskItem.Silent:
                if (s.Io.DeviceWatches.All.FirstOrDefault(w => w.Watch.Id == reference) is not { } v) return new(null, "The device isn't watched any more.");
                return v.State == DeviceWatchState.NotAnswering ? new(false, "The device still isn't answering.") : v.State != DeviceWatchState.Healthy ? new(null, "Nobody has asked the device anything lately, so nobody knows.")
                    : v.AnsweredBy != null ? new(null, "A simulator answers, so this says nothing about the real device.") : new(true, "The device answers again.");
            default: return new(null, "OpenVP can't see this by itself.");
        }
    }

    /// <summary>Whether it is wrong again, or still, after somebody called it fixed.</summary>
    private string? StillWrong(DeskItem i, DeskFixed f)
    {
        var late = _clock() - f.At > Grace;
        switch (i.Kind)
        {
            case DeskItem.Ticket: return _tickets.Get(i.Slot, i.Ref)?.LastFailed > f.At ? "The room failed its check again." : null;
            case DeskItem.RedRoom:
                if (_processor.Slot(i.Slot).State != SlotState.Running) return late ? "The program still isn't running." : null;
                return _checks.Health(i.Slot).Checks.Any(c => c is { Enabled: true, Status: RoomHealth.Red } && c.Latest!.Started > f.At) ? "The room failed its check again." : null;
            case DeskItem.Fault:
                return _faults.Find(i.Slot, i.Ref!)?.Active.Any(x => x.LastTime > f.At && IdOf(DeskItem.Fault, i.Slot, $"{i.Ref}|{x.Code}") == i.Id) == true ? "The device reported it again." : null;
            case DeskItem.Silent: return late ? "The device still isn't answering." : null;
            default: return null;
        }
    }

    // ------------------------------------------------------------------ who, notes, closing

    private DeskItem With(DeskItem i)
    {
        lock (_gate)
        {
            if (!_kept.TryGetValue(i.Id, out var k)) return i;
            // It was over in between, so this is another one.
            if (i.Since > k.Seen + SameThing) { _kept.Remove(i.Id); return i; }
            if (k.Fixed is { } f && StillWrong(i, f) is { } why)
            {
                k = k with { Fixed = null, Notes = [.. k.Notes.TakeLast(MaxNotes - 1), new DeskNote(_clock(), Actors.Auto, $"{why} So it wasn't fixed.")] };
                try { _fixes.DidNotHold(i.Slot, i.Kind == DeskItem.Ticket ? FixCase.FromTicket : FixCase.FromDesk, i.Kind == DeskItem.Ticket ? i.Ref! : i.Id); } catch (InvalidOperationException) { }
                Keep(k, quiet: true);
            }
            _kept[i.Id] = k = k with { Seen = _clock() };
            return i with { Assignee = k.Assignee, Notes = i.Kind == DeskItem.Report ? i.Notes : k.Notes, Fixed = k.Fixed };
        }
    }

    /// <summary>Drops what was kept about things that have been gone for a while.</summary>
    private void Forget(List<DeskItem> now, Func<int, bool>? visible)
    {
        var ids = now.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        lock (_gate)
        {
            var old = _kept.Values.Where(k => !ids.Contains(k.Id) && visible?.Invoke(k.Slot) != false && _clock() - k.Seen > SameThing).Select(k => k.Id).ToList();
            foreach (var id in old) _kept.Remove(id);
            if (old.Count > 0) Write(quiet: true);
        }
    }

    /// <summary>Says who looks after it; an empty name takes it back. Null when it isn't in the queue.</summary>
    public DeskItem? Assign(int slot, string? id, string? to)
    {
        var name = Words(to, MaxName, "name").Replace('\n', ' ');
        return Change(slot, id, k => k with { Assignee = name.Length == 0 ? null : name });
    }

    /// <summary>Adds a note. On a report it is a note of the report.</summary>
    public DeskItem? Note(int slot, string? id, string? text, string by)
    {
        var words = Words(text, MaxText, "note");
        if (words.Length == 0) throw new ArgumentException("Write a note.");
        if (Get(slot, id) is not { } i) return null;
        if (i.Kind == DeskItem.Report) return _problems.AddNote(slot, i.Ref, words, by) == null ? null : Get(slot, id);
        return Change(slot, id, k => k.Notes.Count >= MaxNotes ? throw new ArgumentException($"At most {MaxNotes} notes.") : k with { Notes = [.. k.Notes, new(_clock(), by, words)] });
    }

    /// <summary>
    /// Somebody says that it is fixed, and how: remembered in the fix memory. A report is closed. Anything else waits until the room or the device shows it; if it doesn't, it is back
    /// in the queue. A fix that didn't work is remembered and closes nothing. Null when it isn't in the queue.
    /// </summary>
    public (DeskItem Item, bool Closed)? Close(int slot, string? id, string? cause, string? fix, string? text, bool? worked, string by)
    {
        if (Get(slot, id) is not { } i) return null;
        var said = Remember(i, cause, fix, text, worked, by);
        if (worked == false) return (Note(slot, id, said + " It didn't help.", by) ?? i, false);
        if (i.Kind == DeskItem.Report) return _problems.Close(slot, i.Ref, by, said.Length == 0 ? null : said) == null ? null : (i, true);
        var now = Change(slot, id, k => k with { Fixed = new(_clock(), by), Notes = said.Length == 0 ? k.Notes : [.. k.Notes.TakeLast(MaxNotes - 1), new(_clock(), by, said)] });
        return now == null ? null : (now, false);
    }

    /// <summary>Puts what fixed an item in the fix memory, also when it has left the queue since. Returns it in words. Throws like <see cref="FixMemoryService.Add"/>.</summary>
    public string Remember(DeskItem i, string? cause, string? fix, string? text, bool? worked, string by)
    {
        var words = Words(text, FixMemoryService.MaxWords, "text");
        if (worked == false && string.IsNullOrWhiteSpace(fix)) throw new ArgumentException("Say what was tried.");
        if (!string.IsNullOrWhiteSpace(cause) || !string.IsNullOrWhiteSpace(fix) || (words.Length > 0 && (i.Facts.Symptoms.Count > 0 || i.Facts.AlertKind != null)))
        {
            var n = new FixNote(i.Slot, i.Facts.Symptoms.FirstOrDefault(), i.Facts.DeviceId, i.Facts.DeviceKind, i.Facts.Maker, i.Facts.Model, cause, fix, words, worked) { AlertKind = i.Facts.AlertKind };
            // Nobody knew the symptom of this report, and nothing can be counted without one.
            if (i.Kind != DeskItem.Report || n.Symptom != null || n.DeviceId != null)
                _fixes.Add(i.Kind switch { DeskItem.Report => n with { Report = i.Ref }, DeskItem.Ticket => n with { Ticket = i.Ref }, _ => n with { Source = FixCase.FromDesk, SourceId = i.Id, Since = i.Since } }, by);
        }
        return string.Join(" ", new[] { string.IsNullOrWhiteSpace(cause) ? null : $"Cause: {FixWords.CauseText(cause.Trim())}.", string.IsNullOrWhiteSpace(fix) ? null : $"{(worked == false ? "Tried" : "Fix")}: {FixWords.Fixes.FirstOrDefault(f => f.Id == fix.Trim()).Label}.", words.Length == 0 ? null : words }.OfType<string>());
    }

    private DeskItem? Change(int slot, string? id, Func<Kept, Kept> change)
    {
        if (Get(slot, id) is not { } i) return null;
        lock (_gate) Keep(change(_kept.GetValueOrDefault(i.Id) ?? new Kept { Id = i.Id, Slot = slot }) with { Seen = _clock() });
        return With(i);
    }

    private static string Words(string? s, int max, string what)
    {
        s = new string((s ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        return s.Length <= max ? s : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }

    // ------------------------------------------------------------------ the file (under the gate)

    private void Keep(Kept k, bool quiet = false)
    {
        var was = _kept.GetValueOrDefault(k.Id);
        _kept[k.Id] = k;
        while (_kept.Count > MaxKept) _kept.Remove(_kept.Values.Where(x => x.Id != k.Id).MinBy(x => x.Seen)!.Id);
        try { Write(quiet); }
        catch (InvalidOperationException) { if (was == null) _kept.Remove(k.Id); else _kept[k.Id] = was; throw; }
    }

    private void Write(bool quiet)
    {
        try { IntegrationFiles.Save(FilePath, new FileShape { Items = [.. _kept.Values] }, ownerOnly: true); } // names and notes
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!quiet) throw new InvalidOperationException($"It couldn't be saved: {e.Message}", e); }
    }

    private void Load()
    {
        if (!File.Exists(FilePath)) return;
        try
        {
            if (new FileInfo(FilePath).Length > 32 * 1024 * 1024) throw new JsonException("It is too big.");
            _kept = (JsonSerializer.Deserialize<FileShape>(File.ReadAllText(FilePath), IntegrationFiles.Json)?.Items ?? []).OfType<Kept>().Where(k => ReportStore.IsId(k.Id) && _processor.IsValidSlot(k.Slot)).DistinctBy(k => k.Id).Take(MaxKept)
                .ToDictionary(k => k.Id, k => k with { Notes = (k.Notes ?? []).Where(x => x is { Text: not null, By: not null }).Take(MaxNotes).ToList() }, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            Problem = "Who looks after what, and the desk's notes, couldn't be read, so they start again. The old file is kept as desk.json.bad.";
        }
    }
}
