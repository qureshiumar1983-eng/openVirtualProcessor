using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Care;
using OpenVP.Core.Desk;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Visits;

/// <summary>
/// Guided site visits (docs/site-visits.md): a list made of the service desk's items, the care tasks that are due and a room check for each room. What is ticked off is done where it
/// belongs (the report is closed, the care task ticked, the fix remembered), and OpenVP says of each step what it sees itself. A visit is kept in <c>visits/&lt;id&gt;/</c> with its photos,
/// so it goes on after a lost connection or a restart. Never starts anything in a room by itself. Safe to use from several threads.
/// </summary>
public sealed class VisitService : IDisposable
{
    public const int MaxVisits = 100, MaxOpen = 20, MaxSteps = 200, MaxPhotos = 40, MaxOps = 300, MaxName = 100, MaxNotes = 4000, MaxText = 300, CareAheadDays = 7;
    public const string NotThere = "There's no such visit.", NoStep = "There's no such step in this visit.", Over = "This visit is finished, so it can't be changed.";
    private static readonly Regex OpId = new(@"^[A-Za-z0-9-]{1,40}\z", RegexOptions.CultureInvariant);

    private readonly Processor _processor;
    private readonly DeskService _desk;
    private readonly CareService _care;
    private readonly RoomCheckService _checks;
    private readonly PlaybookEngine _playbooks;
    private readonly Func<int, string> _name;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Visit> _visits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PhotoStore> _photos = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Visits whose file couldn't be read. They are left where they are.</summary>
    public IReadOnlyList<string> Damaged { get; private set; } = [];

    public VisitService(Processor processor, DeskService desk, CareService care, RoomCheckService checks, PlaybookEngine playbooks, Func<int, string> nameOf, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _desk = desk; _care = care; _checks = checks; _playbooks = playbooks; _name = nameOf; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Load();
        playbooks.Finished += OnSession;
    }

    private string Root => Path.Combine(_processor.DataDirectory, "visits");
    // Only ids made here (12 hex digits) ever get near a path.
    private string FolderOf(string id) => ReportStore.IsId(id) ? Path.Combine(Root, id) : throw new ArgumentException(NotThere);
    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    // ------------------------------------------------------------------ reading

    /// <summary>Visits to rooms the caller may all see: open ones first, then the newest.</summary>
    public IReadOnlyList<Visit> List(Func<int, bool>? visible = null) { lock (_gate) return _visits.Values.Where(v => May(v, visible)).OrderBy(v => v.Finished != null).ThenByDescending(v => v.Started).ToList(); }

    private static bool May(Visit v, Func<int, bool>? visible) => visible == null || v.Slots.All(visible);

    /// <summary>A visit as it is now; of an open one with what OpenVP sees of each step at this moment. Null when there is none, or it has a room the caller may not see.</summary>
    public Visit? Get(string? id, Func<int, bool>? visible = null)
    {
        Visit? v;
        lock (_gate) v = id == null ? null : _visits.GetValueOrDefault(id);
        return v == null || !May(v, visible) ? null : v.Finished != null ? v : Seen(v);
    }

    public PhotoStore Photos(Visit v) { lock (_gate) return _photos.TryGetValue(v.Id, out var p) ? p : _photos[v.Id] = new PhotoStore(Path.Combine(FolderOf(v.Id), "photos")); }

    private Visit Seen(Visit v) => v with { Steps = v.Steps.Select(s => { var p = Look(v, s); return s with { Confirmed = p.Gone, Proof = p.Text }; }).ToList() };

    private DeskProof Look(Visit v, VisitStep s)
    {
        switch (s.Kind)
        {
            case VisitStep.Own: return new(null, "OpenVP can't see this by itself.");
            case VisitStep.Care: return new(null, s.State == VisitStep.Done ? "Ticked off by the technician. OpenVP can't see it by itself." : "OpenVP can't see this by itself.");
            case VisitStep.Check:
                var on = _checks.Health(s.Slot).Checks.Where(c => c.Enabled).ToList();
                if (on.Count == 0) return new(null, "No check is set up for this room.");
                if (s.At is not { } from) return new(null, "The room hasn't been checked on this visit.");
                var late = v.Steps.Where(x => x.Slot == s.Slot && x.Kind != VisitStep.Check && x.State == VisitStep.Done && x.At > from).ToList();
                var ran = on.Where(c => c.Latest?.Started >= from).ToList();
                if (ran.FirstOrDefault(c => c.Status == RoomHealth.Red) is { } red) return new(false, $"“{red.Name}” failed: {red.Reason}");
                if (_checks.Running(s.Slot) is { } now) return new(null, $"“{now.Name}” is running.");
                if (ran.Count < on.Count) return new(null, ran.Count == 0 ? "The check hasn't given a result yet." : $"{ran.Count} of {on.Count} checks have run.");
                if (ran.FirstOrDefault(c => c.Status != RoomHealth.Green) is { } amber) return new(null, $"“{amber.Name}”: {amber.Reason}");
                return late.Count > 0 ? new(null, "The check passed, but something was done in the room after it. Check it again.") : new(true, on.Count == 1 ? $"“{on[0].Name}” passed." : $"All {on.Count} checks passed.");
            default: return _desk.Proof(s.Kind, s.Slot, s.Item ?? "", s.Ref);
        }
    }

    // ------------------------------------------------------------------ the list

    private List<VisitStep> Found(int slot)
    {
        var list = _desk.Queue(n => n == slot).Select(i => new VisitStep
        {
            Slot = slot, Kind = i.Kind, Title = i.Title, Item = i.Id, Ref = i.Ref, Since = i.Since, Facts = i.Facts, PlaybookId = i.Playbook?.Id, PlaybookTitle = i.Playbook?.Title,
            Details = [.. i.Details, .. i.Before == null ? [] : new[] { i.Before }, .. i.KnownIssue == null ? [] : new[] { $"Known issue: {i.KnownIssue}" }]
        }).ToList();
        list.AddRange(_care.List(slot).Where(c => c.State != "off" && c.Days <= CareAheadDays).Select(c => new VisitStep
        {
            Slot = slot, Kind = VisitStep.Care, Title = c.Task.Title, Item = c.Task.Id, Ref = c.Task.Photo,
            Details = [c.Days switch { < 0 => $"Overdue since {c.Due:yyyy-MM-dd}.", 0 => "Due today.", _ => $"Due on {c.Due:yyyy-MM-dd}." }, .. c.Task.Instructions.Length == 0 ? [] : new[] { c.Task.Instructions }]
        }));
        return list.Select(s => s with { Id = NewId() }).ToList();
    }

    /// <summary>How much there is to do in a room, to choose from.</summary>
    public (int Desk, int Care) Waiting(int slot) => (_desk.Queue(n => n == slot).Count, _care.List(slot).Count(c => c.State != "off" && c.Days <= CareAheadDays));

    /// <summary>Begins a visit; sent again with the same <paramref name="op"/> by the same person for the same rooms, it is the one that was begun. Throws <see cref="ArgumentException"/>, or <see cref="InvalidOperationException"/> if it can't be saved.</summary>
    public Visit Start(IReadOnlyList<int> slots, VisitChange c, string by, string? op = null)
    {
        slots = slots.Distinct().Order().ToList();
        if (slots.Count == 0) throw new ArgumentException("Choose at least one room.");
        foreach (var n in slots) if (!_processor.IsValidSlot(n)) throw new ArgumentException($"There's no slot {n}.");
        var v = Apply(new Visit { Id = NewId(), Slots = slots, Rooms = slots.ToDictionary(n => n, _name), StartedBy = by, Started = _clock(), Ops = Op(op) is { } o ? [o] : [] }, c);
        if (v.Technician.Length == 0) throw new ArgumentException("Write down who the technician is.");
        v = v with { Steps = slots.SelectMany(n => Found(n).Append(new VisitStep { Id = NewId(), Slot = n, Kind = VisitStep.Check, Title = "Check the room" })).Take(MaxSteps).ToList() };
        lock (_gate)
        {
            if (op != null && _visits.Values.FirstOrDefault(x => x.Ops.Contains(op) && x.StartedBy == by && x.Slots.SequenceEqual(slots)) is { } same) return Seen(same);
            if (_visits.Values.Count(x => x.Finished == null) >= MaxOpen) throw new ArgumentException($"There can be {MaxOpen} open visits. Finish one first.");
            foreach (var old in _visits.Values.Where(x => x.Finished != null).OrderBy(x => x.Finished).Take(Math.Max(0, _visits.Count + 1 - MaxVisits)).ToList()) Remove(old.Id);
            Write(v);
        }
        return Seen(v);
    }

    /// <summary>Adds what has come up in the rooms since, before each room's check.</summary>
    public Visit? Refresh(string id, string? op = null) => Change(id, op, v =>
    {
        var steps = new List<VisitStep>();
        foreach (var n in v.Slots)
        {
            var mine = v.Steps.Where(s => s.Slot == n).ToList();
            // One that was done and is wrong again is a new step; one that is open or skipped is there already.
            var fresh = Found(n).Where(f => !mine.Any(s => s.Item == f.Item && s.Kind == f.Kind && !(s.State == VisitStep.Done && f.Kind != VisitStep.Care && (f.Since == null || f.Since > s.At)))).ToList();
            steps.AddRange(mine.Where(s => s.Kind != VisitStep.Check)); steps.AddRange(fresh); steps.AddRange(mine.Where(s => s.Kind == VisitStep.Check));
        }
        return steps.Count > MaxSteps ? throw new ArgumentException($"A visit can have {MaxSteps} steps.") : v with { Steps = steps };
    });

    /// <summary>Something the technician noticed on site.</summary>
    public Visit? AddStep(string id, int slot, string? title, string? op = null)
    {
        var words = Words(title, MaxText, "text").Replace('\n', ' ');
        if (words.Length == 0) throw new ArgumentException("Write what there is to do.");
        return Change(id, op, v =>
        {
            if (!v.Slots.Contains(slot)) throw new ArgumentException("This room isn't part of the visit.");
            if (v.Steps.Count >= MaxSteps) throw new ArgumentException($"A visit can have {MaxSteps} steps.");
            var steps = v.Steps.ToList();
            var at = steps.FindIndex(s => s.Slot == slot && s.Kind == VisitStep.Check);
            steps.Insert(at < 0 ? steps.Count : at, new VisitStep { Id = NewId(), Slot = slot, Title = words });
            return v with { Steps = steps };
        });
    }

    // ------------------------------------------------------------------ doing

    /// <summary>
    /// The technician says that a step is done. A report is closed, a care task ticked off with the technician's name, and a fix remembered. Throws <see cref="ArgumentException"/>,
    /// <see cref="KeyNotFoundException"/> for a step that isn't there, or <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="worked">False: it was tried and didn't help, so the step stays open.</param>
    public Visit? Done(string id, string step, string by, string? cause = null, string? fix = null, string? text = null, bool? worked = null, string? op = null)
    {
        var words = Words(text, MaxText, "text");
        return Change(id, op, v => Step(v, step, s =>
        {
            if (s.State == VisitStep.Done) throw new ArgumentException("This step is done already.");
            if (s.Kind == VisitStep.Check) throw new ArgumentException("A room check can't be ticked off. Run it.");
            string said;
            switch (s.Kind)
            {
                case VisitStep.Own: said = words; break;
                case VisitStep.Care:
                    said = words;
                    // Somebody ticked it off meanwhile, or the task is gone: nothing is left to do, and the visit says so.
                    if (_care.List(s.Slot).FirstOrDefault(c => c.Task.Id == s.Item) is not { } care) said = $"{said} The task isn't in the list any more.".Trim();
                    else if (care is { State: "later", Last: { } last } && last.Time >= v.Started) said = $"{said} It was ticked off already, by {last.Name}.".Trim();
                    else _care.Done(s.Slot, s.Item, v.Technician.Length > CareService.MaxName ? v.Technician[..CareService.MaxName] : v.Technician, words.Length == 0 ? null : words, CareService.FromConsole);
                    break;
                default:
                    var item = new DeskItem(s.Item!, s.Kind, s.Slot, "", s.Title, [], s.Since, 0, s.Ref) { Facts = s.Facts ?? new() { Slot = s.Slot } };
                    // What was fixed has often left the queue before anybody ticks it off. How it was fixed is still worth knowing.
                    if (_desk.Close(s.Slot, s.Item, cause, fix, text, worked, by) == null) said = _desk.Remember(item, cause, fix, text, worked, by); else said = InWords(cause, fix, words, worked);
                    if (worked == false) return s with { Said = $"{said} It didn't help.".Trim(), By = by, At = _clock() };
                    break;
            }
            return s with { State = VisitStep.Done, At = _clock(), By = by, Said = said.Length == 0 ? null : said };
        }));
    }

    private static string InWords(string? cause, string? fix, string words, bool? worked) => string.Join(" ", new[]
    {
        string.IsNullOrWhiteSpace(cause) ? null : $"Cause: {FixMemory.FixWords.CauseText(cause.Trim())}.", string.IsNullOrWhiteSpace(fix) ? null : $"{(worked == false ? "Tried" : "Fix")}: {FixMemory.FixWords.Fixes.FirstOrDefault(f => f.Id == fix.Trim()).Label}.", words.Length == 0 ? null : words
    }.OfType<string>());

    public Visit? Skip(string id, string step, string by, string? why, string? op = null)
    {
        var words = Words(why, MaxText, "reason");
        if (words.Length == 0) throw new ArgumentException("Say why it is skipped.");
        return Change(id, op, v => Step(v, step, s => s.State == VisitStep.Done && s.Kind != VisitStep.Check ? throw new ArgumentException("This step is done already.") : s with { State = VisitStep.Skipped, At = s.Kind == VisitStep.Check ? null : _clock(), By = by, Said = words }));
    }

    /// <summary>The room's checks are being started for this step: only results from now on count for it.</summary>
    public Visit? Checking(string id, string step, string by) => Change(id, null, v => Step(v, step, s => s.Kind != VisitStep.Check ? throw new ArgumentException("This step isn't a room check.") : s with { State = VisitStep.Done, At = _clock(), By = by, Said = null }));

    /// <summary>A playbook session was opened for this step.</summary>
    public Visit? Working(string id, string step, string session) => Change(id, null, v => Step(v, step, s => s with { Session = session, SessionResult = null, SessionSummary = null }));

    private void OnSession(PlaybookSessionView s)
    {
        string? id;
        lock (_gate) id = _visits.Values.FirstOrDefault(v => v.Finished == null && v.Steps.Any(x => x.Session == s.Id))?.Id;
        if (id == null) return;
        try
        {
            Change(id, null, v => v with
            {
                Steps = v.Steps.Select(x => x.Session != s.Id ? x : x with { SessionResult = s.Result switch { PlaybookResult.Fixed => "fixed", PlaybookResult.NotFixed => "not fixed", _ => "someone has to look at it" }, SessionSummary = s.Summary is { Length: > 6000 } t ? t[..6000] + "…" : s.Summary }).ToList()
            });
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
    }

    public Visit? Edit(string id, VisitChange c, string? op = null) => Change(id, op, v => Apply(v, c));

    /// <summary>Ends the visit and writes down what OpenVP sees of each step now. It can end with steps open; the report says so.</summary>
    public Visit? Finish(string id, VisitChange c, string? op = null) => Change(id, op, v =>
    {
        if (v.Slots.FirstOrDefault(n => _checks.Running(n) != null) is var busy and > 0) throw new ArgumentException($"The check of {v.Rooms.GetValueOrDefault(busy) ?? $"slot {busy}"} is still running. Wait for it, or stop it.");
        return Seen(Apply(v, c)) with { Finished = _clock() };
    });

    /// <summary>Deletes a visit with its photos. False when there is none.</summary>
    public bool Delete(string id) { lock (_gate) { if (!_visits.ContainsKey(id)) return false; Remove(id); return true; } }

    // ------------------------------------------------------------------ photos

    /// <summary>Adds a photo, or replaces the one with this id. Where and when it was taken is removed. Throws <see cref="PhotoException"/> too.</summary>
    public Visit? AddPhoto(string id, string photo, string? step, ReadOnlySpan<byte> data, string? caption, string by)
    {
        if (!PhotoStore.IsValidId(photo)) throw new ArgumentException("A photo's name is 1 to 64 lower-case letters, digits and dashes.");
        lock (_gate)
        {
            if (_visits.GetValueOrDefault(id) is not { } v) return null;
            if (v.Finished != null) throw new ArgumentException(Over);
            if (step != null && v.Steps.All(s => s.Id != step)) throw new KeyNotFoundException(NoStep);
            if (v.Photos.Count >= MaxPhotos && v.Photos.All(p => p.Id != photo)) throw new ArgumentException($"A visit can have {MaxPhotos} photos.");
            Photos(v).Save(photo, data, by, caption ?? "");
            v = v with { Photos = [.. v.Photos.Where(p => p.Id != photo), new VisitPhoto(photo, step)] };
            Write(v);
            return Seen(v);
        }
    }

    public Visit? DeletePhoto(string id, string photo) => Change(id, null, v =>
    {
        if (v.Photos.All(p => p.Id != photo)) throw new KeyNotFoundException("There's no such photo.");
        Photos(v).Delete(photo);
        return v with { Photos = v.Photos.Where(p => p.Id != photo).ToList() };
    });

    // ------------------------------------------------------------------ inside

    private static Visit Step(Visit v, string id, Func<VisitStep, VisitStep> change) =>
        v.Steps.All(s => s.Id != id) ? throw new KeyNotFoundException(NoStep) : v with { Steps = v.Steps.Select(s => s.Id == id ? change(s) : s).ToList() };

    private static Visit Apply(Visit v, VisitChange c) => v with
    {
        Technician = c.Technician == null ? v.Technician : Words(c.Technician, MaxName, "technician's name").Replace('\n', ' ') is { Length: > 0 } t ? t : throw new ArgumentException("Write down who the technician is."),
        Client = c.Client == null ? v.Client : Words(c.Client, MaxName, "client's name").Replace('\n', ' '), Place = c.Place == null ? v.Place : Words(c.Place, MaxName, "place").Replace('\n', ' '), Notes = c.Notes == null ? v.Notes : Words(c.Notes, MaxNotes, "notes")
    };

    private static string Words(string? s, int max, string what)
    {
        s = new string((s ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        return s.Length <= max ? s : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }

    private static string? Op(string? op) => string.IsNullOrEmpty(op) ? null : OpId.IsMatch(op) ? op : throw new ArgumentException("\"op\" is 1 to 40 letters, digits and dashes.");

    /// <summary>One change at a time. One that was done already, by its op, isn't done again. Null when there is no such visit.</summary>
    private Visit? Change(string id, string? op, Func<Visit, Visit> change)
    {
        op = Op(op);
        lock (_gate)
        {
            if (_disposed || _visits.GetValueOrDefault(id) is not { } v) return null;
            if (op != null && v.Ops.Contains(op)) return v.Finished != null ? v : Seen(v);
            if (v.Finished != null) throw new ArgumentException(Over);
            v = change(v);
            if (op != null) v = v with { Ops = [.. v.Ops.TakeLast(MaxOps - 1), op] };
            Write(v);
            return v.Finished != null ? v : Seen(v);
        }
    }

    private void Write(Visit v)
    {
        try { IntegrationFiles.Save(Path.Combine(FolderOf(v.Id), "visit.json"), v, ownerOnly: true); } // names, notes
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The visit couldn't be saved: {e.Message}", e); }
        _visits[v.Id] = v;
    }

    private void Remove(string id)
    {
        _visits.Remove(id); _photos.Remove(id);
        try { Directory.Delete(FolderOf(id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Load()
    {
        var bad = new List<string>();
        if (Directory.Exists(Root))
            foreach (var d in Directory.EnumerateDirectories(Root).Where(d => ReportStore.IsId(Path.GetFileName(d))).Take(MaxVisits * 2).ToList())
            {
                var (id, file) = (Path.GetFileName(d), Path.Combine(d, "visit.json"));
                try
                {
                    if (new FileInfo(file).Length > 8 * 1024 * 1024 || JsonSerializer.Deserialize<Visit>(File.ReadAllText(file), IntegrationFiles.Json) is not { } v || v.Id != id || v.Slots is not { Count: > 0 } || !v.Slots.All(_processor.IsValidSlot)) { bad.Add(id); continue; }
                    _visits[id] = v with
                    {
                        Rooms = v.Rooms ?? new Dictionary<int, string>(), Place = v.Place ?? "", Technician = v.Technician ?? "", Client = v.Client ?? "", Notes = v.Notes ?? "", StartedBy = v.StartedBy ?? "", Ops = v.Ops ?? [], Photos = (v.Photos ?? []).Where(p => p != null && PhotoStore.IsValidId(p.Id)).ToList(),
                        Steps = (v.Steps ?? []).Where(s => s is { Id: not null, Title: not null, Kind: not null } && v.Slots.Contains(s.Slot)).Take(MaxSteps).Select(s => s with { Details = s.Details ?? [] }).ToList()
                    };
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { bad.Add(id); }
            }
        Damaged = bad;
    }

    public void Dispose() { _playbooks.Finished -= OnSession; lock (_gate) _disposed = true; }
}
