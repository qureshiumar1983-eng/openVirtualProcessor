using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Problems;

/// <summary>
/// "Something is wrong in this room": saves the last minutes with the flight recorder, writes down what the room was doing and what was already known to be wrong,
/// keeps that as a report and raises an alert. Only reads the room; nothing here changes a signal. A slot accepts one report a minute, and a few an hour, so a button
/// that is hit again and again can't flood anybody. A panel's button can report too (<see cref="SetButton"/>). Dispose it before the flight recorder and the room models.
/// </summary>
public sealed class ProblemReportService : IDisposable
{
    public const int MaxPerHour = 6, MaxPerDay = 20, MaxText = 1000;
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);
    /// <summary>Another report within this time of a capture points to that one: it is about the same minutes, and pressing again and again saves nothing new.</summary>
    public static readonly TimeSpan SameCapture = TimeSpan.FromMinutes(10);
    private const int MaxState = 4000, MaxFaults = 50;

    private sealed class Entry(ProgramSlot slot)
    {
        public readonly ProgramSlot Slot = slot;
        /// <summary>Held while a report is made, so two at once can't both pass the limits.</summary>
        public readonly object Making = new();
        public readonly object ButtonGate = new();
        public volatile ProblemButton? Button;
        public bool Listening;
        public int Pressed, ToldLimit;
        public Action<PanelTouch>? OnTouch;
    }

    private readonly Processor _processor;
    private readonly RoomModels? _rooms;
    private readonly FlightRecorder? _flight;
    private readonly DeviceFaultEngine? _faults;
    private readonly AlertEngine? _alerts;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Entry[] _slots;
    private volatile bool _disposed;

    public ProblemReportService(Processor processor, RoomModels? rooms = null, FlightRecorder? flight = null, DeviceFaultEngine? faults = null, AlertEngine? alerts = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _rooms = rooms; _flight = flight; _faults = faults; _alerts = alerts;
        _clock = clock ?? (() => DateTimeOffset.Now);
        Store = new ProblemReportStore(processor.DataDirectory);
        _slots = processor.Slots.Select(s => new Entry(s)).ToArray();
        foreach (var e in _slots)
        {
            e.OnTouch = t => Touched(e, t);
            Reload(e.Slot.Number);
            e.Slot.StateChanged += OnState;
        }
    }

    public ProblemReportStore Store { get; }

    /// <summary>A problem was reported. Raised on the thread that reported it, after it was saved.</summary>
    public event Action<ProblemReport>? Reported;
    /// <summary>A report was closed or opened again. Raised after it was saved.</summary>
    public event Action<ProblemReport>? Settled;

    /// <summary>The known issue that a report of this slot and symptom belongs to, or null (docs/known-issues.md).</summary>
    public Func<int, string?, KnownIssues.KnownIssueShown?>? Known { get; set; }

    /// <summary>The captures that open reports of a slot point to.</summary>
    public IReadOnlySet<string> CapturesInUse(int slot) => Store.List(slot, ProblemReport.Open).Where(r => r.CaptureId != null).Select(r => r.CaptureId!).ToHashSet();

    private Entry Of(int slot) => _slots[_processor.Slot(slot).Number - 1];

    /// <summary>What people call the room: the room model's name, else the slot's, else "Slot 3".</summary>
    public string RoomName(int slot)
    {
        if (_rooms?.Get(slot)?.Name is { Length: > 0 } room) return room;
        return _processor.Slot(slot).Name is { Length: > 0 } name ? name : $"Slot {slot}";
    }

    /// <summary>Whether the minutes before a problem would be saved now.</summary>
    public bool CanCapture(int slot) => _flight?.Settings(slot).Enabled == true;

    // ------------------------------------------------------------------ reporting

    /// <summary>
    /// Reports a problem. A report that comes too soon isn't saved; the result then has no report and says when to try again. Throws <see cref="ArgumentException"/>
    /// for a choice that doesn't exist or a text that is too long, and <see cref="InvalidOperationException"/> if it can't be saved.
    /// </summary>
    public ProblemResult Report(ProblemRequest request)
    {
        var e = Of(request.Slot);
        var n = e.Slot.Number;
        var what = string.IsNullOrWhiteSpace(request.What) ? null : request.What.Trim();
        if (what != null && PlaybookSymptoms.All.All(s => s.Id != what)) throw new ArgumentException("Choose what went wrong from the list, or leave it out.");
        var text = Words(request.Text);
        ProblemReport r;
        var known = Known?.Invoke(n, what);
        lock (e.Making)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = _clock();
            if (TooSoon(n, now) is { } refused) return refused;
            r = new ProblemReport
            {
                Id = Security.SecurityFiles.NewId(), Slot = n, Room = RoomName(n), Time = now, What = what, Text = text, By = FlightRecorder.OneLine(request.By) is { Length: > 0 } by ? by : Actors.Unknown, Source = request.Source,
                Program = e.Slot.Runtime?.ProgramName, State = StateOf(n), Faults = FaultsOf(e.Slot), Issue = known?.Id
            };
            r = Capture(r);
            try { r = Store.Add(r); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The report couldn't be saved: {x.Message}", x); }
            Interlocked.Exchange(ref e.ToldLimit, 0);
        }
        _alerts?.Raise(Alert(r, known));
        try { Reported?.Invoke(r); } catch { /* a listener's trouble isn't the reporter's */ }
        if (known != null) return new ProblemResult(r, $"Thank you. This is known already, and your report was added to it: {RoomStatusService.Sentence(known.Title.TrimEnd('.'))} {known.Expected}{(known.Workaround.Length > 0 ? $" Meanwhile: {known.Workaround}" : "")}");
        return new ProblemResult(r, r.CaptureProblem == null ? "Thank you. The problem was reported, and the last minutes were saved with it." : $"Thank you. The problem was reported. {r.CaptureProblem}");
    }

    private ProblemResult? TooSoon(int slot, DateTimeOffset now)
    {
        // Times after now are from before the computer's clock was put back; they don't count, or nobody could report until then.
        var times = Store.List(slot).Select(r => r.Time).Where(t => t <= now && now - t < TimeSpan.FromDays(1)).ToList();
        DateTimeOffset? again = null;
        void Limit(int max, TimeSpan span)
        {
            if (times.Count >= max && times[max - 1] + span is var free && free > now && !(again > free)) again = free;
        }
        Limit(1, MinInterval); Limit(MaxPerHour, TimeSpan.FromHours(1)); Limit(MaxPerDay, TimeSpan.FromDays(1));
        return again is not { } at ? null
            : new ProblemResult(null, $"A problem in this room was already reported at {times[0].ToLocalTime():HH:mm}. You can send another one after {at.ToLocalTime():HH:mm:ss}.", at);
    }

    private ProblemReport Capture(ProblemReport r)
    {
        const string gone = "so the minutes before it weren't saved.";
        if (!CanCapture(r.Slot)) return r with { CaptureProblem = $"The flight recorder is off for this room, {gone}" };
        try
        {
            // The first report with it says when it was made; a later one doesn't make it younger.
            if (Store.List(r.Slot).FirstOrDefault(x => x.CaptureId != null)?.CaptureId is { } last && Store.List(r.Slot).Last(x => x.CaptureId == last) is var first
                && first.Time <= r.Time && r.Time - first.Time < SameCapture && (_flight!.Status(r.Slot).PendingId == last || _flight.List(r.Slot).Any(c => c.Id == last)))
                return r with { CaptureId = last, CaptureReadyAt = first.CaptureReadyAt };
            // Not what a stranger typed: the reason is shown and listed where nobody expects their words. The report has them.
            var t = _flight!.Trigger(r.Slot, $"Reported problem {r.Id}" + (r.What == null ? "" : ": " + r.Summary), r.By, report: true);
            return t.Accepted ? r with { CaptureId = t.Id, CaptureReadyAt = t.ReadyAt } : r with { CaptureProblem = $"The flight recorder has made too many captures lately, {gone}" };
        }
        catch (InvalidOperationException) { return r with { CaptureProblem = $"The flight recorder is off for this room, {gone}" }; } // switched off this moment
    }

    /// <summary>What the room is doing, without the reasons a state is unknown: those name signals.</summary>
    private string StateOf(int slot)
    {
        if (_rooms == null) return "What the room was doing is unknown.";
        var s = _rooms.State(slot);
        var items = s.Room.Concat(s.Devices.SelectMany(d => d.Items)).ToList();
        if (s.Problem != null || items.Count == 0) return Cut(s.Text, MaxState);
        return Cut(string.Join("\n", items.Select(i => i.Known || i.Reason == null || i.Text.LastIndexOf(": " + i.Reason.TrimEnd('.'), StringComparison.Ordinal) is not (> 0 and var at) ? i.Text : i.Text[..at] + ".")), MaxState);
    }

    /// <summary>What OpenVP knows is wrong in the room now, in plain words.</summary>
    public IReadOnlyList<ProblemFault> Faults(int slot) => FaultsOf(_processor.Slot(slot));

    private List<ProblemFault> FaultsOf(ProgramSlot slot)
    {
        var list = new List<ProblemFault>();
        // The error itself is for a technician: it is in the capture and the log.
        if (slot.State == SlotState.Error) list.Add(new(null, "The room's program has stopped because of an error."));
        foreach (var d in _faults?.Devices(slot.Number) ?? [])
            foreach (var f in d.Active) list.Add(new(d.Link.Name, DeviceFault.Dot(f.Title), f.Action.Length == 0 ? null : f.Action, f.FirstTime));
        if (slot.Io.DeviceWatches.Active)
            foreach (var (watch, state, _) in slot.Io.DeviceWatches.Check())
                if (state == DeviceWatchState.NotAnswering) list.Add(new(watch.Name, "It isn't answering.", null, slot.Io.DeviceWatches.Find(watch.Id)?.Since));
        return list.Take(MaxFaults).ToList();
    }

    // Every report is an alert of its own, sent once: the report keeps track of whether it is dealt with.
    // One that belongs to a known issue is only information, so nobody is called out for it again.
    private static AlertCandidate Alert(ProblemReport r, KnownIssues.KnownIssueShown? known)
    {
        var lines = new List<string> { r.Text != null && r.What != null ? $"{r.Summary}: {r.Text}" : r.Summary + (r.Text == null && r.What == null ? "." : "") };
        lines.AddRange(r.Faults.Take(10).Select(f => f.Device == null ? f.Text : $"{f.Device}: {f.Text}"));
        lines.Add(r.State);
        if (r.CaptureProblem != null) lines.Add(r.CaptureProblem);
        if (known != null) lines.Insert(1, $"Added to the known issue “{known.Title}”.");
        var facts = new List<KeyValuePair<string, string>> { new("Reported by", r.By), new("Report", r.Id) };
        if (r.CaptureId != null) facts.Add(new("Flight recorder capture", r.CaptureId));
        return new AlertCandidate(AlertKinds.ProblemReported, $"{AlertKinds.ProblemReported}:{r.Slot}:{r.Id}", known == null ? AlertSeverity.Warning : AlertSeverity.Info, $"{r.Room}: somebody reported a problem{(known == null ? "" : " that is known")}", string.Join("\n", lines), r.Slot, true, facts);
    }

    // ------------------------------------------------------------------ following up

    /// <summary>Adds a note. Null when there is no such report. Throws <see cref="ArgumentException"/> for an empty or too long note, or when there are too many.</summary>
    public ProblemReport? AddNote(int slot, string? id, string? text, string by) => Change(slot, id, r => r, Words(text) ?? throw new ArgumentException("Write a note."), by);

    /// <summary>The problem is dealt with. The note is optional. Closing a closed report only adds the note.</summary>
    public ProblemReport? Close(int slot, string? id, string by, string? note = null) =>
        Change(slot, id, r => r.IsOpen ? r with { Status = ProblemReport.Closed, ClosedAt = _clock(), ClosedBy = by } : r, Words(note), by);

    public ProblemReport? Reopen(int slot, string? id, string by, string? note = null) =>
        Change(slot, id, r => r.IsOpen ? r : r with { Status = ProblemReport.Open, ClosedAt = null, ClosedBy = null }, Words(note), by);

    /// <summary>Says which known issue a report belongs to, or that it belongs to none. Null when there is no such report.</summary>
    public ProblemReport? SetIssue(int slot, string? id, string? issue) => Change(slot, id, r => r with { Issue = issue }, null, "");

    private ProblemReport? Change(int slot, string? id, Func<ProblemReport, ProblemReport> change, string? note, string by)
    {
        bool? was = null;
        ProblemReport? now;
        try
        {
            now = Store.Update(_processor.Slot(slot).Number, id, r =>
            {
                was = r.IsOpen;
                if (note != null && r.Notes.Count >= ProblemReportStore.MaxNotes) throw new ArgumentException($"A report can have at most {ProblemReportStore.MaxNotes} notes.");
                r = change(r);
                return note == null ? r : r with { Notes = [.. r.Notes, new ProblemNote(_clock(), by, note)] };
            });
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The report couldn't be saved: {x.Message}", x); }
        if (now != null && was != now.IsOpen) try { Settled?.Invoke(now); } catch { /* a listener's trouble isn't the caller's */ }
        return now;
    }

    /// <summary>A person's text: trimmed, line breaks kept, no other control characters. Null when nothing is left.</summary>
    private static string? Words(string? s)
    {
        s = new string((s ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        if (s.Length > MaxText) throw new ArgumentException($"The text can be at most {MaxText} characters.");
        return s.Length == 0 ? null : s;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ------------------------------------------------------------------ the button on a panel

    private static string ButtonFile(ProgramSlot slot) => Path.Combine(slot.Io.Folder, "problembutton.json");

    /// <summary>The panel button that reports a problem in this slot, or null.</summary>
    public ProblemButton? Button(int slot) => Of(slot).Button;

    /// <summary>
    /// Sets the panel button that reports a problem, or removes it (null). Pick a join the program doesn't use: the press still reaches the program. Throws
    /// <see cref="ArgumentException"/> for a bad IP ID or join and <see cref="InvalidOperationException"/> if it can't be saved.
    /// </summary>
    public ProblemButton? SetButton(int slot, ProblemButton? button)
    {
        var e = Of(slot);
        if (button != null) button = Valid(button);
        lock (e.ButtonGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                if (button == null) File.Delete(ButtonFile(e.Slot)); else IntegrationFiles.Save(ButtonFile(e.Slot), button);
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The button couldn't be saved: {x.Message}", x); }
            Use(e, button);
        }
        return button;
    }

    /// <summary>Reads the slot's button from its file again, after an import or a restored snapshot replaced it.</summary>
    public void Reload(int slot)
    {
        var e = Of(slot);
        lock (e.ButtonGate)
        {
            if (_disposed) return;
            ProblemButton? b = null;
            try { if (IntegrationFiles.Load<ButtonShape>(ButtonFile(e.Slot)) is { IpId: { } ip, Join: { } join }) b = Valid(new(ip, join)); }
            catch (ArgumentException x) { e.Slot.Log("Warning", $"The panel button for reporting a problem was ignored: {x.Message}"); }
            Use(e, b);
        }
    }

    private sealed class ButtonShape { public string? IpId { get; set; } public uint? Join { get; set; } }

    private static ProblemButton Valid(ProblemButton b)
    {
        if (b.Join is < 1 or > 65535) throw new ArgumentException("The join must be 1 to 65535.");
        try { return b with { IpId = PanelUi.ParseIpId(b.IpId ?? "").ToString("X2") }; }
        catch (PanelUiException e) { throw new ArgumentException(e.Message); }
    }

    private static void Use(Entry e, ProblemButton? b)
    {
        e.Button = b;
        if (b != null && !e.Listening) e.Slot.Touches.Touched += e.OnTouch;
        else if (b == null && e.Listening) e.Slot.Touches.Touched -= e.OnTouch;
        e.Listening = b != null;
    }

    private void OnState(ProgramSlot slot) { if (slot.State == SlotState.Loaded) Task.Run(() => Reload(slot.Number)); }

    // On the panel's own thread: only looks whether it is the button, and leaves the rest to another one.
    private void Touched(Entry e, PanelTouch t)
    {
        if (e.Button is not { } b || t.Join != new JoinKey(SigKind.Digital, b.Join) || t.IpId.ToString("X2") != b.IpId) return;
        if (e.Slot.FindDevice(t.IpId)?.GetInput(t.Join) is not true || Interlocked.Exchange(ref e.Pressed, 1) != 0) return;
        Task.Run(() =>
        {
            try
            {
                var r = Report(new ProblemRequest(e.Slot.Number, By: $"the panel at IP ID {b.IpId}", Source: ProblemReport.FromPanel));
                if (r.Report == null && Interlocked.Exchange(ref e.ToldLimit, 1) == 0) e.Slot.Log("Info", $"The report button on the panel was pressed again. {r.Message}");
            }
            catch (ObjectDisposedException) { }
            catch (Exception x) { e.Slot.Log("Warning", $"A problem reported on the panel couldn't be saved: {x.Message}"); }
            finally { Interlocked.Exchange(ref e.Pressed, 0); }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var e in _slots)
        {
            e.Slot.StateChanged -= OnState;
            lock (e.ButtonGate) Use(e, null);
            lock (e.Making) { } // one that is being made is finished first
        }
    }
}
