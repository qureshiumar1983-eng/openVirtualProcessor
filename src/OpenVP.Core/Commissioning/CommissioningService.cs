using System.Collections.Concurrent;
using System.Globalization;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;
using OpenVP.Core.Setup;

namespace OpenVP.Core.Commissioning;

/// <summary>Where the gate looks. What isn't given counts as not set up.</summary>
public sealed record CommissioningSources(RoomCheckService Checks)
{
    public KnownGoodService? KnownGood { get; init; }
    public RoomResetService? Reset { get; init; }
    public Func<IEnumerable<ScheduleDef>>? Schedules { get; init; }
    public Func<BackupSettings>? Backups { get; init; }
    public Func<AlertConfig>? AlertConfig { get; init; }
    public Func<IEnumerable<AlertView>>? AlertHistory { get; init; }
    /// <summary>What people call the room in a slot.</summary>
    public Func<int, string>? Name { get; init; }
}

/// <summary>Thrown when a room can't be signed off, or an item can't be decided, as things are.</summary>
public sealed class CommissioningException(string message) : Exception(message);

/// <summary>
/// The commissioning gate (docs/commissioning.md): a list per room that has to be complete before the room is handed over. Most of it is proven from what OpenVP
/// already knows. While a room is being commissioned it also notes which panel buttons were pressed, which watched devices dropped and came back, and the result
/// of restart drills; otherwise it does nothing at all. What was proven, decided or signed counts for one version of the program only.
/// It never touches a room. Dispose it before the room reset, the checks and the processor.
/// </summary>
public sealed class CommissioningService : IDisposable
{
    public const int DefaultNights = 3, MaxNights = 30, MaxManual = 20, MaxPrograms = 3, MaxPressed = 20_000, MaxSignOffs = 20, MaxListed = 200, MaxTitle = 120, MaxName = 80, MaxNote = 500;
    private const int MaxQueue = 5000, MaxCovers = 10_000;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2), SaveEvery = TimeSpan.FromSeconds(10);
    private static readonly CommissioningManualItem[] FirstManual =
        [new("picture-sound", "Picture and sound are good from every seat"), new("shown", "Somebody who uses the room was shown how it works")];

    private sealed class Room(ProgramSlot slot)
    {
        public readonly object Gate = new();
        public readonly ProgramSlot Slot = slot;
        public CommissioningFile File = new();
        public string? Problem;
        public bool Listening, Unsaved;
        public DateTimeOffset Saved;
        public Action<PanelTouch>? OnTouch;
        public readonly ConcurrentQueue<(int Generation, string Key)> Touches = new();
        public (int Generation, CommissionedProgram Program)? Now;
        /// <summary>Watched devices that stopped answering and haven't come back, with what was watched and since when.</summary>
        public readonly Dictionary<string, (string Target, DateTimeOffset At)> Down = new();
    }

    private readonly Processor _processor;
    private readonly CommissioningSources _from;
    private readonly CommissioningStore _store;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly bool _auto;
    private readonly Room[] _rooms;
    private readonly object _timerGate = new();
    private Timer? _timer;
    private int _busy;
    private volatile bool _disposed;

    public TimeZoneInfo Zone => _zone;

    /// <param name="autoStart">False: only <see cref="Tick"/> looks (for tests).</param>
    public CommissioningService(Processor processor, CommissioningSources from, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _processor = processor; _from = from; _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow); _auto = autoStart;
        _store = new CommissioningStore(processor.DataDirectory);
        _rooms = processor.Slots.Select(s => new Room(s)).ToArray();
        if (_from.Reset != null) _from.Reset.Finished += Drilled;
        Reload();
    }

    /// <summary>Reads everything from disk again (after an import).</summary>
    public void Reload()
    {
        foreach (var r in _rooms) lock (r.Gate) { (r.File, r.Problem) = _store.Load(r.Slot.Number); r.Unsaved = false; r.Down.Clear(); Listen(r); }
        Clock();
    }

    private Room Of(int slot) => _processor.IsValidSlot(slot) ? _rooms[slot - 1] : throw new KeyNotFoundException($"Slot {slot} doesn't exist.");

    /// <summary>Call with the room's gate held.</summary>
    private void Listen(Room r)
    {
        var on = r.File.Recording && !_disposed;
        if (on == r.Listening) return;
        r.Listening = on;
        if (on) r.Slot.Touches.Touched += r.OnTouch ??= t => Touched(r, t);
        else { r.Slot.Touches.Touched -= r.OnTouch; r.Touches.Clear(); r.Down.Clear(); }
    }

    /// <summary>The timer runs only while some room is being commissioned.</summary>
    private void Clock()
    {
        lock (_timerGate)
        {
            if (!_disposed && _auto && _rooms.Any(r => r.Listening)) _timer ??= new Timer(_ => Tick(), null, Every, Every);
            else { _timer?.Dispose(); _timer = null; }
        }
    }

    /// <summary>Call with the room's gate held.</summary>
    private void Save(Room r, bool mustWork = false)
    {
        var error = _store.Save(r.Slot.Number, r.File);
        r.Saved = _clock();
        r.Unsaved = error != null;
        var text = error == null ? null : $"The commissioning couldn't be saved: {error}";
        if (text != null && r.Problem != text) r.Slot.Log("Warning", text);
        r.Problem = text;
        if (error != null && mustWork) throw new IOException(text);
    }

    // ------------------------------------------------------------------ what is seen while a room is being commissioned

    // On the panel's own thread: only writes down what was touched.
    private static void Touched(Room r, PanelTouch t)
    {
        if (r.Touches.Count >= MaxQueue) return;
        // A press, not its release: a finger that was down before we listened says nothing.
        if (t.Join.Kind == SigKind.Digital && r.Slot.FindDevice(t.IpId)?.GetInput(t.Join) is not true) return;
        r.Touches.Enqueue((r.Slot.Generation, Key(t.IpId, t.Join)));
    }

    private static string Key(uint ipId, JoinKey join) => $"{ipId:X2}:{join}";

    /// <summary>The program that is loaded, or null. Reads the program's files when they are new: not for a slot's thread.</summary>
    private CommissionedProgram? Loaded(ProgramSlot slot)
    {
        if (slot.Runtime is not { } rt || ProgramHash.Of(slot.ProgramPath) is not { } sha) return null;
        return new CommissionedProgram(rt.ProgramName, Path.GetFileName(slot.ProgramPath), sha, _from.KnownGood?.LoadedVersion(slot.Number).Version?.Id);
    }

    /// <summary>What was seen with this program, newest last. Call with the room's gate held.</summary>
    private static ProgramProof ProofOf(Room r, CommissionedProgram p, DateTimeOffset now)
    {
        var list = r.File.Proofs;
        var at = list.FindLastIndex(x => x.Program.Same(p));
        var proof = at >= 0 ? list[at] : new ProgramProof { Program = p, Since = now };
        if (at >= 0 && at == list.Count - 1 && (proof.Program.Version != null || p.Version == null)) return proof;
        if (at >= 0) list.RemoveAt(at);
        if (proof.Program.Version == null) proof.Program = p;
        list.Add(proof);
        while (list.Count > MaxPrograms) list.RemoveAt(0);
        r.Unsaved = true;
        return proof;
    }

    /// <summary>Notes the presses and device drops since the last time. Every two seconds while a room is being commissioned.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            foreach (var r in _rooms)
                try { if (r.Listening) Look(r); }
                catch (Exception e) { r.Slot.Log("Warning", $"Commissioning: {e.Message}"); }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private void Look(Room r)
    {
        var slot = r.Slot;
        var generation = slot.Generation;
        var program = Loaded(slot);
        if (slot.Generation != generation) return; // being replaced; next time
        var now = _clock();
        lock (r.Gate)
        {
            if (!r.Listening) return;
            var was = r.Now;
            r.Now = program == null ? null : (generation, program);
            while (r.Touches.TryDequeue(out var t))
            {
                // A touch just before a reload belongs to the program that was there.
                var p = t.Generation == generation ? program : was?.Generation == t.Generation ? was.Value.Program : null;
                if (p == null) continue;
                var pressed = ProofOf(r, p, now).Pressed;
                if (pressed.Count < MaxPressed && pressed.TryAdd(t.Key, now)) r.Unsaved = true;
            }
            if (program != null) Devices(r, ProofOf(r, program, now), now);
            if (r.Unsaved && (now - r.Saved).Duration() >= SaveEvery) Save(r);
        }
    }

    private static string TargetOf(DeviceWatchDef w) => $"{w.Kind}|{w.Target}";

    private static void Devices(Room r, ProgramProof proof, DateTimeOffset now)
    {
        var watches = r.Slot.Io.DeviceWatches;
        var seen = watches.Check();
        foreach (var gone in r.Down.Keys.Where(id => seen.All(s => s.Watch.Id != id)).ToList()) r.Down.Remove(gone);
        foreach (var (w, state, _) in seen)
        {
            var target = TargetOf(w);
            if (state == DeviceWatchState.Stopped || (r.Down.TryGetValue(w.Id, out var down) && down.Target != target)) { r.Down.Remove(w.Id); continue; }
            // A simulator that is switched off says nothing about the real device.
            if (state == DeviceWatchState.NotAnswering && !r.Down.ContainsKey(w.Id) && watches.Find(w.Id)?.AnsweredBy == null) r.Down[w.Id] = (target, now);
            if (state != DeviceWatchState.Healthy || !r.Down.TryGetValue(w.Id, out down)) continue;
            if (watches.Find(w.Id) is not { State: DeviceWatchState.Healthy } v || v.LastReply is not { } reply || reply < down.At) continue; // connected again, but it hasn't said anything yet
            r.Down.Remove(w.Id);
            if (v.AnsweredBy != null) continue;
            if (proof.Devices.Count >= DeviceWatches.MaxPerSlot * 2) foreach (var old in proof.Devices.Keys.Where(id => seen.All(s => s.Watch.Id != id)).ToList()) proof.Devices.Remove(old);
            proof.Devices[w.Id] = new DeviceProof { Name = w.Name, Target = target, Dropped = down.At, Back = now };
            r.Unsaved = true;
        }
    }

    private void Drilled(RoomResetRun run)
    {
        if (_disposed || !_processor.IsValidSlot(run.Slot)) return;
        var r = _rooms[run.Slot - 1];
        if (!r.Listening || Loaded(r.Slot) is not { } program) return;
        string? Step(string id) => run.Steps.FirstOrDefault(s => s.Id == id)?.Status;
        // A room OpenVP can't turn off can still pass: this is about coming back after a restart. Anything else that isn't sure isn't a pass.
        var onlyOff = run.Status == RoomHealth.Amber && Step(RoomResetStep.Off) == RoomResetStep.Skipped && run.Notes.Count <= 1;
        var ok = (run.Status == RoomHealth.Green || onlyOff) && Step(RoomResetStep.Restart) == RoomResetStep.Done && Step(RoomResetStep.Connect) == RoomResetStep.Done
            && Step(RoomResetStep.Check) is null or RoomResetStep.Done;
        lock (r.Gate)
        {
            if (!r.Listening) return;
            ProofOf(r, program, _clock()).Drill = new DrillProof { Time = run.Finished ?? _clock(), By = run.By, Ok = ok, Text = run.Headline, Notes = run.Notes.Take(12).ToList() };
            Save(r);
        }
    }

    // ------------------------------------------------------------------ what a person does

    /// <summary>Starts commissioning a room, or starts again after a sign-off. What was proven with the loaded version still counts.</summary>
    public void Start(int slot, string by)
    {
        var r = Of(slot);
        if (Loaded(r.Slot) == null) throw new CommissioningException("Load the room's program first.");
        lock (r.Gate)
        {
            if (r.File.Recording) throw new CommissioningException("This room is already being commissioned.");
            r.File.Recording = true; r.File.Started = _clock(); r.File.StartedBy = by;
            try { Save(r, true); } catch { r.File.Recording = false; throw; }
            Listen(r);
        }
        Clock();
    }

    /// <summary>Stops noting presses and drops, without a sign-off. What was noted is kept. False if the room isn't being commissioned.</summary>
    public bool Stop(int slot)
    {
        var r = Of(slot);
        if (r.Listening) Look(r); // what was pressed a moment ago
        lock (r.Gate)
        {
            if (!r.File.Recording) return false;
            r.File.Recording = false;
            Save(r, true);
            Listen(r);
        }
        Clock();
        return true;
    }

    /// <summary>How many nights must be green, and the manual items. An item whose title stays the same keeps what was decided about it. Null leaves a part as it is.</summary>
    public void Configure(int slot, int? nights, IReadOnlyList<string>? manual)
    {
        var r = Of(slot);
        if (nights is < 1 or > MaxNights) throw new ArgumentException($"The number of nights is 1 to {MaxNights}.");
        var titles = manual?.Select(m => Line(m, MaxTitle, "An item")).ToList();
        if (titles?.Count > MaxManual) throw new ArgumentException($"At most {MaxManual} items of your own.");
        if (titles != null && titles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != titles.Count) throw new ArgumentException("Two items have the same words.");
        lock (r.Gate)
        {
            if (nights is { } n) r.File.Nights = n;
            if (titles != null)
            {
                var old = (IReadOnlyList<CommissioningManualItem>?)r.File.Manual ?? FirstManual;
                r.File.Manual = titles.Select(t => old.FirstOrDefault(o => o.Title == t) ?? new CommissioningManualItem("m-" + Guid.NewGuid().ToString("N")[..8], t)).ToList();
                foreach (var gone in old.Where(o => r.File.Manual.All(m => m.Id != o.Id))) r.File.Decisions.Remove(gone.Id);
            }
            Save(r, true);
        }
    }

    private static string Line(string? s, int max, string what)
    {
        s = (s ?? "").Trim();
        if (s.Length == 0) throw new ArgumentException($"{what} can't be empty.");
        if (s.Length > max) throw new ArgumentException($"{what} can be at most {max} characters.");
        if (s.Any(char.IsControl)) throw new ArgumentException($"{what} must be one line of plain text.");
        return s;
    }

    private static string? Note(string? s, bool needed)
    {
        s = (s ?? "").Replace("\r\n", "\n").Trim();
        if (s.Length == 0) return needed ? throw new ArgumentException("Write a note: what was looked at, or why it needn't be done.") : null;
        if (s.Length > MaxNote) throw new ArgumentException($"The note can be at most {MaxNote} characters.");
        if (s.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) throw new ArgumentException("The note can't contain control characters.");
        return s;
    }

    /// <summary>
    /// A person confirms an item only a person can judge, or waives one that isn't done. It counts for the loaded version, and only for what is missing now.
    /// Whether the caller is a person is for the host to check. Throws <see cref="KeyNotFoundException"/>, <see cref="ArgumentException"/> or <see cref="CommissioningException"/>.
    /// </summary>
    public CommissioningItem Decide(int slot, string item, string kind, string name, string? note, string by)
    {
        if (kind is not (CommissioningState.Confirmed or CommissioningState.Waived)) throw new ArgumentException("The decision is confirmed or waived.");
        name = Line(name, MaxName, "The name");
        var text = Note(note, true)!;
        var r = Of(slot);
        var (items, program) = Evaluate(r);
        var bare = items.FirstOrDefault(i => i.Item.Id == item) ?? throw new KeyNotFoundException("There's no such item on this room's list.");
        if (program == null) throw new CommissioningException("The slot has no program.");
        lock (r.Gate) if (!r.File.Recording) throw new CommissioningException("Start commissioning the room first.");
        if (bare.Item.Done) throw new CommissioningException("OpenVP has already seen that this is done.");
        if (kind == CommissioningState.Confirmed && bare.Item.State != CommissioningState.Person) throw new CommissioningException("OpenVP can see that this isn't done, so it can't be confirmed. Do it, or waive it with a reason.");
        if (bare.Missing.Count > MaxCovers) throw new CommissioningException("Too much is missing here to decide it in one go.");
        var d = new CommissioningDecision(item, kind, name, text, by, _clock(), program, bare.Missing.Select(CommissioningDecision.Print).Distinct().ToList());
        lock (r.Gate)
        {
            r.File.Decisions[item] = d;
            Save(r, true);
        }
        return Apply(bare, d, program);
    }

    /// <summary>Takes a decision back. False if there was none.</summary>
    public bool Undo(int slot, string item)
    {
        var r = Of(slot);
        lock (r.Gate)
        {
            if (!r.File.Recording) throw new CommissioningException("Start commissioning the room first.");
            if (!r.File.Decisions.Remove(item)) return false;
            Save(r, true);
            return true;
        }
    }

    /// <summary>Signs the room off when nothing is open, and stops noting. Throws <see cref="CommissioningException"/> when it isn't ready.</summary>
    public CommissioningSignOff SignOff(int slot, string name, string? note, string by)
    {
        name = Line(name, MaxName, "The name");
        note = Note(note, false);
        var r = Of(slot);
        var v = View(slot);
        if (!v.Recording) throw new CommissioningException("Start commissioning the room first.");
        if (v.Program == null || v.Open > 0) throw new CommissioningException(v.Text);
        var s = new CommissioningSignOff(Guid.NewGuid().ToString("N")[..12], _clock(), name, note, by, v.Room, v.Program, v.Items);
        if (!v.Program.Same(Loaded(r.Slot))) throw new CommissioningException("The program was replaced just now. Look at the list again.");
        lock (r.Gate)
        {
            if (!r.File.Recording) throw new CommissioningException("Somebody else has just signed this room off or stopped its commissioning.");
            r.File.SignOffs.Add(s);
            if (r.File.SignOffs.Count > MaxSignOffs) r.File.SignOffs.RemoveAt(0);
            r.File.Recording = false;
            try { Save(r, true); } catch { r.File.SignOffs.Remove(s); r.File.Recording = true; throw; }
            Listen(r);
        }
        Clock();
        return s;
    }

    // ------------------------------------------------------------------ the list now

    /// <summary>An item before a person's decision, with everything that is missing.</summary>
    private sealed record Bare(CommissioningItem Item, IReadOnlyList<string> Missing);

    /// <summary>The room's commissioning as it is now. Reads files: not for a slot's thread.</summary>
    public CommissioningView View(int slot)
    {
        var r = Of(slot);
        if (r.Listening) Look(r); // what was pressed a moment ago
        var (bare, program) = Evaluate(r);
        CommissioningFile f;
        string? problem;
        List<CommissioningItem> items;
        lock (r.Gate)
        {
            f = new CommissioningFile { Recording = r.File.Recording, Started = r.File.Started, StartedBy = r.File.StartedBy, Nights = r.File.Nights, Manual = r.File.Manual, SignOffs = r.File.SignOffs.ToList() };
            problem = r.Problem;
            items = bare.Select(b => Apply(b, r.File.Decisions.GetValueOrDefault(b.Item.Id), program)).ToList();
        }
        int open = items.Count(i => !i.Done), waived = items.Count(i => i.State == CommissioningState.Waived);
        var last = f.SignOffs.LastOrDefault();
        var list = open == 1 ? "1 item is" : $"{open} items are";
        var (status, text) = program == null ? (CommissioningView.NoProgram, "The slot has no program.")
            : f.Recording ? open > 0 ? (CommissioningView.InProgress, $"Not ready to hand over: {list} still open.") : (CommissioningView.Ready, "Everything on the list is done. The room can be signed off.")
            : last == null ? (CommissioningView.NotStarted, "This room isn't being commissioned.")
            : !last.Program.Same(program) ? (CommissioningView.Stale, $"The program has changed since {last.Name} signed the room off on {Day(last.Time)}, so the sign-off is out of date.")
            : (CommissioningView.Signed, $"Signed off by {last.Name} on {Day(last.Time)}.{(open > 0 ? $" Since then {list} no longer in order." : "")}");
        return new CommissioningView(slot, NameOf(slot), status, text, f.Recording, f.Started, f.StartedBy, program, f.Nights, open, waived, items, f.Manual ?? (IReadOnlyList<CommissioningManualItem>)FirstManual,
            Enumerable.Reverse(f.SignOffs).Select(s => new CommissioningSignOffInfo(s.Id, s.Time, s.Name, s.Note, s.By, s.Program.Name, s.Program.Version, s.Items.Count(i => i.State == CommissioningState.Waived), s.Program.Same(program))).ToList(), problem);
    }

    /// <summary>Commissioning was started in this slot at some time.</summary>
    public bool Has(int slot) { var r = Of(slot); lock (r.Gate) return r.File.Started != null; }

    /// <summary>The last sign-off, and whether it was for the program that is loaded now. Null when the room was never signed off.</summary>
    public (CommissioningSignOff SignOff, bool Current)? LastSignOff(int slot)
    {
        var r = Of(slot);
        CommissioningSignOff? s;
        lock (r.Gate) s = r.File.SignOffs.LastOrDefault();
        return s == null ? null : (s, s.Program.Same(Loaded(r.Slot)));
    }

    /// <summary>The report of a sign-off, or without an id how far the room is now. Null when there's no such sign-off.</summary>
    public string? Report(int slot, string? signOff)
    {
        var r = Of(slot);
        if (string.IsNullOrEmpty(signOff)) return CommissioningReport.Of(View(slot), _clock(), _zone);
        CommissioningSignOff? s;
        lock (r.Gate) s = r.File.SignOffs.FirstOrDefault(x => x.Id == signOff);
        return s == null ? null : CommissioningReport.Of(slot, s, !s.Program.Same(Loaded(r.Slot)), _zone);
    }

    private string NameOf(int slot) => _from.Name?.Invoke(slot) is { Length: > 0 } n ? n : $"Slot {slot}";
    private string At(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private string Day(DateTimeOffset t) => At(t)[..10];

    private static CommissioningItem Apply(Bare b, CommissioningDecision? d, CommissionedProgram? program)
    {
        if (d == null || b.Item.Done) return b.Item;
        var lapsed = !d.Program.Same(program) ? "It was for another version of the program."
            : b.Missing.Select(CommissioningDecision.Print).Except(d.Covers).Any() ? "More is missing now than when it was decided."
            : d.Kind == CommissioningState.Confirmed && b.Item.State != CommissioningState.Person ? "OpenVP can see now that it isn't done." : null;
        return b.Item with { State = lapsed == null ? d.Kind : b.Item.State, Decision = new(d.Kind, d.Name, d.Note, d.By, d.Time, lapsed) };
    }

    private static Bare Make(string id, string title, string state, string text, string? page, IReadOnlyList<string>? missing = null, IEnumerable<string>? evidence = null, bool manual = false)
    {
        var m = CommissioningState.Done(state) ? [] : missing ?? [];
        return new Bare(new CommissioningItem(id, title, manual, state, text, m.Take(MaxListed).ToList(), m.Count, (evidence ?? []).Take(MaxListed).ToList(), page), m);
    }

    private static Bare From(string id, string title, SetupResult s, string page) =>
        Make(id, title, s.State switch { SetupState.Ok => CommissioningState.Proven, SetupState.Unknown => CommissioningState.Person, _ => CommissioningState.Open }, s.Text, page, s.Missing);

    private (List<Bare> Items, CommissionedProgram? Program) Evaluate(Room r)
    {
        var slot = r.Slot;
        var n = slot.Number;
        var program = Loaded(slot);
        HashSet<string> pressed = [];
        Dictionary<string, DeviceProof> devices = [];
        DrillProof? drill = null;
        int nights;
        IReadOnlyList<CommissioningManualItem> manual;
        lock (r.Gate)
        {
            if (r.File.Proofs.LastOrDefault(p => p.Program.Same(program)) is { } proof) { pressed = [.. proof.Pressed.Keys]; devices = new(proof.Devices); drill = proof.Drill; }
            nights = r.File.Nights;
            manual = r.File.Manual ?? (IReadOnlyList<CommissioningManualItem>)FirstManual;
        }
        IReadOnlyList<PanelUiProject> projects;
        try { projects = PanelUi.ForSlot(_processor, n); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { projects = []; }
        var known = projects.Select(p => slot.FindPanelDevice(p.IpId)).ToHashSet();
        // Panels of which OpenVP hasn't the design: a person has to go through those.
        var unlisted = projects.Where(p => !p.IsSmartGraphics).Select(p => $"The panel with number {p.IpId:X2} (“{p.Name}”) is a web app whose buttons OpenVP can't list")
            .Concat(slot.Devices.Where(d => d.Type != "EISC" && !d.UsesComponents && !known.Contains(d)).OrderBy(d => d.IpId).Select(d => $"The panel with number {d.IpId:X2} has no design loaded, so OpenVP doesn't know its buttons")).ToList();

        var items = new List<Bare>
        {
            ChecksItem(n, program), ButtonsItem(slot, projects, unlisted, pressed), WiringItem(slot, projects, unlisted), DevicesItem(slot, devices), DrillItem(n, drill), NightsItem(n, program, nights),
            From(CommissioningItems.Backups, "Backups are on", _from.Backups == null ? new(SetupChecks.BackupsId, SetupState.Missing, "Backups aren't available.", ["Backups"]) : SetupChecks.Backups(_from.Backups(), _clock()), "backup.html#backups"),
            From(CommissioningItems.Alerts, "Alerts reach somebody", _from.AlertConfig == null ? new(SetupChecks.AlertRoutesId, SetupState.Missing, "Alerts are switched off on this OpenVP.", ["Alerts"])
                : SetupChecks.AlertRoutes(_from.AlertConfig(), n, _from.AlertHistory?.Invoke() ?? []), "alerts.html"),
            From(CommissioningItems.KnownGood, "The loaded version is marked known-good", _from.KnownGood == null ? new(SetupChecks.KnownGoodId, SetupState.Missing, "Known-good versions aren't available.", ["Known-good version"])
                : SetupChecks.KnownGood(_from.KnownGood.Status(n)), $"versions.html?slot={n}")
        };
        items.AddRange(manual.Select(m => Make(m.Id, m.Title, CommissioningState.Person, "A person has to say so.", null, [m.Title], manual: true)));
        return (items, program);
    }

    private Bare ChecksItem(int slot, CommissionedProgram? program)
    {
        const string title = "The room checks pass";
        var health = _from.Checks.Health(slot);
        var on = health.Checks.Where(c => c.Enabled).ToList();
        if (on.Count == 0) return Make(CommissioningItems.Check, title, CommissioningState.Open, "No room check is set up and turned on.", "health.html", ["A room check"]);
        var old = on.Where(c => c.Status == RoomHealth.Green && c.Latest?.ProgramSha256 != program?.Sha256).ToList();
        var missing = on.Where(c => c.Status != RoomHealth.Green).Select(c => (c.Name, c.Reason)).Concat(old.Select(c => (c.Name, Reason: "It passed, but with another version of the program."))).ToList();
        var good = on.Where(c => c.Status == RoomHealth.Green && !old.Contains(c)).Select(c => $"“{c.Name}” passed at {At(c.Latest!.Finished)} (result {c.Latest.Id}). {c.Latest.Reason}");
        return missing.Count == 0 ? Make(CommissioningItems.Check, title, CommissioningState.Proven, on.Count == 1 ? $"“{on[0].Name}” passed with this version." : $"All {on.Count} room checks passed with this version.", "health.html", evidence: good)
            : Make(CommissioningItems.Check, title, CommissioningState.Open, $"“{missing[0].Name}”: {missing[0].Reason}{(missing.Count > 1 ? $" And {missing.Count - 1} more." : "")}", "health.html", missing.Select(m => $"“{m.Name}” passing").ToList(), good);
    }

    private static IEnumerable<JoinKey> Sends(PanelUiControl c)
    {
        var j = c.Joins;
        if (c.Type == "list") for (var i = 1; i <= Math.Clamp(c.Object.Items?.Count ?? 1, 1, 200); i++) yield return PanelUi.Key(c, SigKind.Digital, PanelUi.ListItemJoins(c.Object, i).Press);
        else if (j.Press != 0) yield return PanelUi.Key(c, SigKind.Digital, j.Press);
        if (j.AnalogOut != 0) yield return PanelUi.Key(c, SigKind.Analog, j.AnalogOut);
        if (j.SerialOut != 0) yield return PanelUi.Key(c, SigKind.Serial, j.SerialOut);
    }

    private static string Where(string? label, string? type, string? page, string ipId) => $"“{(string.IsNullOrWhiteSpace(label) ? type ?? "a control" : label)}” on page “{page}” of panel {ipId}";

    private static Bare ButtonsItem(ProgramSlot slot, IReadOnlyList<PanelUiProject> projects, List<string> unlisted, HashSet<string> pressed)
    {
        const string title = "Every panel button was pressed";
        var missing = new List<string>();
        var evidence = new List<string>();
        var total = 0;
        foreach (var p in projects.Where(p => p.IsSmartGraphics))
        {
            var device = slot.FindPanelDevice(p.IpId);
            var all = PanelUi.Controls(p.Project!).Where(PanelUi.Touchable).ToList();
            var not = all.Where(c => device == null || !Sends(c).Any(k => pressed.Contains(Key(device.IpId, k)))).ToList();
            total += all.Count;
            missing.AddRange(not.Select(c => $"{Where(c.Label, c.Type, c.PageName, p.IpId.ToString("X2"))} ({string.Join(", ", Sends(c).Take(2))})"));
            evidence.Add($"Panel {p.IpId:X2} “{p.Name}”: {all.Count - not.Count} of {all.Count} pressed");
        }
        if (missing.Count > 0)
            return Make(CommissioningItems.Buttons, title, CommissioningState.Open, $"{total - missing.Count} of {total} buttons, sliders and lists were touched on a panel.{(unlisted.Count > 0 ? $" {unlisted.Count} more {(unlisted.Count == 1 ? "panel has" : "panels have")} buttons OpenVP can't list." : "")}", null, missing.Concat(unlisted).ToList(), evidence);
        if (unlisted.Count > 0) return Make(CommissioningItems.Buttons, title, CommissioningState.Person, $"OpenVP can't list the buttons of {(unlisted.Count == 1 ? "1 panel" : $"{unlisted.Count} panels")}. Go through every button by hand, then confirm it.", null, unlisted, evidence);
        return total == 0 ? Make(CommissioningItems.Buttons, title, CommissioningState.NotNeeded, "The program has no panel with buttons.", null)
            : Make(CommissioningItems.Buttons, title, CommissioningState.Proven, total == 1 ? "The only button was pressed." : $"All {total} buttons, sliders and lists were touched on a panel.", null, evidence: evidence);
    }

    private static Bare WiringItem(ProgramSlot slot, IReadOnlyList<PanelUiProject> projects, List<string> unlisted)
    {
        const string title = "Panel and program fit together";
        if (slot.Runtime == null) return Make(CommissioningItems.Wiring, title, CommissioningState.Open, "The slot has no program.", null, ["A program"]);
        var found = new List<string>();
        var unsure = new List<string>(unlisted);
        var evidence = new List<string>();
        foreach (var p in projects.Where(p => p.IsSmartGraphics))
        {
            var ip = p.IpId.ToString("X2");
            PanelWiringReport w;
            try { w = PanelWiring.Check(slot, p.IpId, p.Project!); }
            catch (Exception e) when (e is PanelUiException or InvalidOperationException or IOException) { unsure.Add($"Panel {ip} couldn't be checked: {e.Message}"); continue; }
            var bad = w.DeadControls.Concat(w.MissingFeedback).Concat(w.SmartObjects).Where(f => f.Severity != "info").ToList();
            found.AddRange(bad.Select(f => f.Problem switch
            {
                "dead-control" => $"{Where(f.Label, f.Type, f.Page, ip)}: touching it does nothing in the program ({f.Join})",
                "missing-feedback" => $"{Where(f.Label, f.Type, f.Page, ip)}: the program never changes it ({f.Join}, {f.Role})",
                "no-program-device" => $"Panel {ip}: the program has no panel with this number",
                _ => $"Panel {ip}: the program doesn't know object {f.Join}"
            }));
            if (!w.ReadsChecked && bad.Count == 0) unsure.Add($"Panel {ip}: OpenVP can't tell which buttons this program listens to");
            evidence.Add($"Panel {ip} “{p.Name}”: {w.Summary.Ok} of {w.Summary.Checked} controls fit");
        }
        if (found.Count > 0) return Make(CommissioningItems.Wiring, title, CommissioningState.Open, found.Count == 1 ? $"{found[0]}." : $"{found.Count} things on the panels don't fit the program.", null, found.Concat(unsure).ToList(), evidence);
        if (unsure.Count > 0) return Make(CommissioningItems.Wiring, title, CommissioningState.Person, "OpenVP can't compare every panel with the program. Look at it by hand, then confirm it.", null, unsure, evidence);
        return evidence.Count == 0 ? Make(CommissioningItems.Wiring, title, CommissioningState.NotNeeded, "The program has no panel.", null)
            : Make(CommissioningItems.Wiring, title, CommissioningState.Proven, "Every control on the panels is used by the program.", null, evidence: evidence);
    }

    private Bare DevicesItem(ProgramSlot slot, Dictionary<string, DeviceProof> proofs)
    {
        const string title = "Every watched device was disconnected and came back", page = "devices.html";
        var setup = SetupChecks.Watches(slot.Io.DeviceWatches);
        if (!setup.Ok) return From(CommissioningItems.Devices, title, setup, page);
        var watched = slot.Io.DeviceWatches.All.Select(v => v.Watch).Where(w => w.Enabled).ToList();
        bool Done(DeviceWatchDef w) => proofs.TryGetValue(w.Id, out var p) && p.Target == TargetOf(w);
        var not = watched.Where(w => !Done(w)).Select(w => w.Name).ToList();
        var evidence = watched.Where(Done).Select(w => $"{w.Name}: stopped answering at {At(proofs[w.Id].Dropped)}, answered again at {At(proofs[w.Id].Back)}").ToList();
        return not.Count == 0 ? Make(CommissioningItems.Devices, title, CommissioningState.Proven, watched.Count == 1 ? $"{watched[0].Name} stopped answering and came back." : $"All {watched.Count} stopped answering and came back.", page, evidence: evidence)
            : Make(CommissioningItems.Devices, title, CommissioningState.Open, $"{evidence.Count} of {watched.Count} done. Unplug each device until OpenVP says it isn't answering, then plug it in again.", page, not, evidence);
    }

    private Bare DrillItem(int slot, DrillProof? d)
    {
        const string title = "The room comes back after a restart";
        var page = $"problem.html?slot={slot}#reset";
        if (d == null) return Make(CommissioningItems.Restart, title, CommissioningState.Open, "Not tried yet. Start the room fresh once and wait for the verdict.", page, ["A restart after which everything comes back"]);
        var evidence = d.Notes.Prepend($"Started fresh by {d.By}, finished at {At(d.Time)}: {d.Text}");
        return d.Ok ? Make(CommissioningItems.Restart, title, CommissioningState.Proven, $"The program restarted and everything came back at {At(d.Time)}.", page, evidence: evidence)
            : Make(CommissioningItems.Restart, title, CommissioningState.Open, $"The last try at {At(d.Time)} didn't pass: {d.Text}{(d.Notes.Count > 0 ? " " + d.Notes[^1] : "")}", page, ["A restart after which everything comes back"], evidence);
    }

    private Bare NightsItem(int slot, CommissionedProgram? program, int nights)
    {
        var title = nights == 1 ? "The last night was green" : $"{nights} nights in a row were green";
        const string page = "schedules.html";
        var checks = _from.Checks.Store.List(slot);
        var on = checks.Where(c => c.Enabled).Select(c => c.Id).ToHashSet();
        var (green, untested, red) = program == null ? (0, 0, null) : Nights(Runs(slot, on), program.Sha256, nights);
        string? extra = red is { } night ? $" {night:yyyy-MM-dd} wasn't green." : null;
        if (untested > 0) extra += $" {(untested == 1 ? "1 night" : $"{untested} nights")} in between couldn't be tested and {(untested == 1 ? "doesn't" : "don't")} count.";
        if (green >= nights) return Make(CommissioningItems.Nights, title, CommissioningState.Proven, $"The scheduled room checks passed {(green == 1 ? "last night" : $"{green} nights in a row")} with this version.{(untested > 0 ? extra : "")}", page);
        var scheduled = SetupChecks.NightlyCheck(slot, checks, _from.Schedules?.Invoke() ?? []);
        return Make(CommissioningItems.Nights, title, CommissioningState.Open, scheduled.Ok ? $"{green} of {nights} so far with this version.{extra}" : scheduled.Text, page, scheduled.Ok ? ["Green nights"] : ["Green nights", .. scheduled.Missing]);
    }

    /// <summary>The results of the scheduled room checks that are on, newest first.</summary>
    private IEnumerable<RoomCheckRun> Runs(int slot, HashSet<string> on)
    {
        DateTimeOffset? before = null;
        for (var page = 0; page < 4; page++)
        {
            var runs = _from.Checks.History.Query(slot, RoomCheckHistory.MaxQuery, before: before);
            foreach (var r in runs) if (r is { Kind: RoomCheckRun.Suite, Trigger: RoomCheckRequest.Schedule } && on.Contains(r.CheckId)) yield return r;
            if (runs.Count < RoomCheckHistory.MaxQuery) yield break;
            before = runs[^1].Finished;
        }
    }

    /// <summary>
    /// The green nights in a row, counted back from the last one. A night goes from noon to noon. It is green when every check that ran in it passed the last time it ran and
    /// none was red; a night in which the room couldn't be tested neither counts nor ends the row.
    /// </summary>
    private (int Green, int Untested, DateOnly? Red) Nights(IEnumerable<RoomCheckRun> newestFirst, string sha, int enough)
    {
        int green = 0, untested = 0, between = 0;
        DateOnly? last = null;
        foreach (var night in Together(newestFirst))
        {
            if (night.Runs.Any(r => r.ProgramSha256 != sha)) break;
            if (last is { } l) between += l.DayNumber - night.Date.DayNumber - 1;
            last = night.Date;
            if (night.Runs.Any(r => r.Status == RoomHealth.Red)) return (green, untested, night.Date);
            if (night.Runs.GroupBy(r => r.CheckId).Any(g => g.First().Status != RoomHealth.Green)) { between++; continue; }
            green++;
            if (green > 1) untested += between;
            between = 0;
            if (green >= enough) break;
        }
        return (green, untested, null);
    }

    private IEnumerable<(DateOnly Date, List<RoomCheckRun> Runs)> Together(IEnumerable<RoomCheckRun> runs)
    {
        (DateOnly Date, List<RoomCheckRun> Runs)? now = null;
        foreach (var r in runs)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.Started, _zone).DateTime.AddHours(-12));
            if (now is { } n && n.Date == date) { n.Runs.Add(r); continue; }
            if (now != null) yield return now.Value;
            now = (date, [r]);
        }
        if (now != null) yield return now.Value;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_from.Reset != null) _from.Reset.Finished -= Drilled;
        Clock();
        foreach (var r in _rooms)
        {
            if (r.Listening) try { Look(r); } catch (Exception e) { r.Slot.Log("Warning", $"Commissioning: {e.Message}"); }
            lock (r.Gate) { if (r.Unsaved) Save(r); Listen(r); }
        }
    }
}
