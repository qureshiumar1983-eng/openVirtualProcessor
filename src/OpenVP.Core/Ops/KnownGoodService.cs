using OpenVP.Core.Alerts;
using OpenVP.Core.Security;

namespace OpenVP.Core.Ops;

/// <summary>
/// Keeps each slot's known-good version and goes back to it when the crash policy gives up. A version is marked when a room check goes green while exactly that version is
/// loaded, or by hand. With <see cref="CrashPolicy.FallBackToKnownGood"/> on, a slot whose limited restarts are used up loads it once, through <see cref="Loader"/>. It never loads
/// the version that is crashing, never touches a locked slot, and if the known-good version crashes too the slot stays stopped. An alert stays up until a person
/// acknowledges it or loads another program.
/// Create it before any program is loaded (it proves which version is loaded by watching loads), set <see cref="CrashSupervisor.Fallback"/> to it, and dispose it after the
/// supervisor and before the alerts and the processor.
/// </summary>
public sealed class KnownGoodService : ICrashFallback, IDisposable
{
    /// <summary>A program load, as the files were at that moment.</summary>
    /// <param name="Folder">The slot's upload folder, or null if the program came from anywhere else, or was loaded before this service watched.</param>
    /// <param name="Since">Since when every load in the slot was of these same files.</param>
    private sealed record Load(int Generation, string? Folder, string? Files, DateTimeOffset Since)
    {
        public volatile string? Hash;
    }

    private sealed class Track
    {
        public readonly object Gate = new();
        public Load? Load;
        public KnownGoodFallback? Last;
        public KnownGoodLoad? Falling;
        public string? AlertId;
    }

    private readonly Processor _processor;
    private readonly ProgramVersions _versions;
    private readonly RoomCheckService? _checks;
    private readonly SlotLocks? _locks;
    private readonly AlertEngine? _alerts;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Track[] _tracks;
    private volatile bool _disposed;

    /// <summary>Loads the known-good version (see <see cref="KnownGoodLoad"/>). Runs on the crash supervisor's thread, and returns when the program runs or throws. Null: slots never fall back.</summary>
    public Action<KnownGoodLoad>? Loader { get; set; }

    /// <summary>For the activity log: slot, action (<c>knowngood.mark</c>, <c>knowngood.clear</c>, <c>knowngood.fallback</c>, <c>knowngood.ack</c>), text and who.</summary>
    public event Action<int, string, string, string>? Noted;

    public KnownGoodService(Processor processor, ProgramVersions versions, RoomCheckService? checks = null, SlotLocks? locks = null, AlertEngine? alerts = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _versions = versions; _checks = checks; _locks = locks; _alerts = alerts;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _tracks = processor.Slots.Select(s => new Track { Load = new Load(s.Generation, null, null, _clock()), Last = versions.KnownGood(s.Number).Fallback }).ToArray();
        foreach (var s in processor.Slots) s.StateChanged += StateChanged;
        if (_checks != null) _checks.Finished += CheckFinished;
        // The alert engine forgets what was active when OpenVP stopped.
        foreach (var s in processor.Slots) RaiseAlert(s.Number);
        if (_alerts != null) _alerts.Changed += AlertsChanged;
    }

    private Track Of(int slot) => _tracks[slot - 1];
    private static string Title(string name, string id) => $"“{name}” ({id[..7]})";
    private static string Title(ProgramVersion v) => Title(v.Name, v.Id);
    private static string FirstLine(string? s) => (s ?? "").Split('\n', 2)[0].Trim();
    private void Note(int slot, string action, string text, string who) { try { Noted?.Invoke(slot, action, text, who); } catch { } }

    // ------------------------------------------------------------------ which version is loaded

    /// <summary>Names, sizes and times of the files in a folder; null if it can't be read.</summary>
    private static string? Describe(string folder)
    {
        try { return string.Join('|', new DirectoryInfo(folder).GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => $"{f.Name}/{f.Length}/{f.LastWriteTimeUtc.Ticks}")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Runs in the thread that loads or starts the slot, with the slot held.
    private void StateChanged(ProgramSlot slot)
    {
        try
        {
            var t = Of(slot.Number);
            if (slot.State == SlotState.Running) { lock (t.Gate) if (t.Falling is { Begun: true } f) f.Ran = true; }
            if (slot.State != SlotState.Loaded) return;
            Load load;
            KnownGoodFallback? last;
            lock (t.Gate)
            {
                // Settings changes raise this event too; only the first one after a load describes the files the program was read from.
                if (t.Load?.Generation == slot.Generation) return;
                var uploads = Path.GetFullPath(DataLayout.Uploads(_processor.DataDirectory, slot.Number));
                var folder = slot.ProgramPath is { } p && Path.GetDirectoryName(Path.GetFullPath(p)) == uploads ? uploads : null;
                var files = folder == null ? null : Describe(folder);
                var same = files != null && t.Load?.Files == files;
                t.Load = load = new Load(slot.Generation, folder, files, same ? t.Load!.Since : _clock()) { Hash = same ? t.Load!.Hash : null };
                last = t.Last;
            }
            if (last is not { Replaced: null }) return;
            var hash = load.Folder == null ? null : load.Hash ??= ProgramVersions.HashOfFolder(load.Folder);
            if (hash == last.ToHash) { lock (t.Gate) if (t.Falling is { Begun: true } f) f.RightFiles = true; }
            else if (hash != null || load.Folder == null) Replaced(slot.Number, last.Id);
        }
        catch (Exception e) { slot.Log("Warning", $"Known-good versions: {e.Message}"); } // never in the way of a load
    }

    /// <summary>
    /// The version that is loaded in the slot, or null with the reason when that can't be proven: the program must have been loaded from the slot's own copy, those files
    /// must not have changed since, and they must be a version OpenVP keeps.
    /// </summary>
    /// <param name="since">Also require that nothing else was loaded since this time.</param>
    public (ProgramVersion? Version, string? WhyNot) LoadedVersion(int slotNumber, DateTimeOffset? since = null)
    {
        var slot = _processor.Slot(slotNumber);
        var t = Of(slotNumber);
        Load? load;
        lock (t.Gate) load = t.Load;
        if (slot.Runtime == null) return (null, "the slot has no program");
        if (load == null || load.Generation != slot.Generation) return (null, "the program is being replaced");
        if (load.Folder == null || load.Files == null) return (null, "the program wasn't loaded from the slot's own copy");
        if (since != null && load.Since > since) return (null, "another program was loaded meanwhile");
        if (Describe(load.Folder) != load.Files) return (null, "the program's files changed after it was loaded");
        var hash = load.Hash;
        if (hash == null)
        {
            hash = ProgramVersions.HashOfFolder(load.Folder);
            if (hash == null) return (null, "the program's files can't be read");
            if (Describe(load.Folder) != load.Files) return (null, "the program's files changed after it was loaded");
            load.Hash = hash;
        }
        if (slot.Generation != load.Generation) return (null, "the program is being replaced");
        return _versions.Get(slotNumber, hash[..12]) is { } v && v.Hash == hash ? (v, null) : (null, "it isn't one of the versions OpenVP keeps");
    }

    // ------------------------------------------------------------------ marking

    private void CheckFinished(RoomCheckRun run)
    {
        if (_disposed || run.Status != RoomHealth.Green || run.Finished < run.Started) return;
        var slot = _processor.Slot(run.Slot);
        // One check passing says little while another still fails.
        if (_checks!.Health(run.Slot).Checks.FirstOrDefault(c => c.Enabled && c.Status == RoomHealth.Red) is { } red)
        {
            slot.Log("Info", $"“{run.Name}” passed, but the program isn't marked known-good: “{red.Name}” is still failing.");
            return;
        }
        // One that only looks proves less than the full check the room has, so it leaves the mark to that.
        if (run.Depth == RoomCheck.Quiet && _checks.Store.List(run.Slot).Any(c => c is { Enabled: true, Depth: RoomCheck.Full })) return;
        var (v, whyNot) = LoadedVersion(run.Slot, run.Started);
        if (v != null && _versions.FolderOf(run.Slot, v.Id) == null) (v, whyNot) = (null, "OpenVP no longer has its files");
        if (v == null) { slot.Log("Info", $"“{run.Name}” passed, but the program isn't marked known-good: {whyNot}."); return; }
        try { SetMark(run.Slot, v, new KnownGoodMark(v.Id, run.Finished, KnownGoodMark.ByCheck, run.Who, run.Reason, run.Kind, run.CheckId, run.Name, run.Id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or KeyNotFoundException) { slot.Log("Warning", $"Couldn't mark {Title(v)} known-good: {e.Message}"); }
    }

    private void SetMark(int slot, ProgramVersion v, KnownGoodMark mark)
    {
        var was = _versions.KnownGood(slot).Mark;
        _versions.UpdateKnownGood(slot, s => s with { Mark = mark });
        if (was?.VersionId == v.Id && mark.How == KnownGoodMark.ByCheck) return; // the same version passing every night isn't news
        var text = $"{Title(v)} is the known-good version of slot {slot}" + (mark.How == KnownGoodMark.ByCheck ? $": “{mark.CheckName}” passed." : $", marked by {mark.Who}.");
        _processor.Slot(slot).Log("Notice", text);
        Note(slot, "knowngood.mark", text, mark.Who);
    }

    /// <summary>A person says this version is good. Throws <see cref="KeyNotFoundException"/> for an unknown version and <see cref="InvalidOperationException"/> if its files are gone or damaged.</summary>
    /// <param name="versionId">Null: the version that is loaded, which must be provable.</param>
    public KnownGoodMark Mark(int slot, string? versionId, string who, string? note = null)
    {
        CheckSlot(slot);
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note is { Length: > ProgramVersions.MaxNoteLength }) throw new ArgumentException($"A note can be at most {ProgramVersions.MaxNoteLength} characters.");
        if (note != null && note.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) throw new ArgumentException("The note can't contain control characters.");
        ProgramVersion? v;
        if (versionId == null)
        {
            (v, var whyNot) = LoadedVersion(slot);
            if (v == null) throw new InvalidOperationException($"OpenVP can't tell which version is loaded in slot {slot}: {whyNot}.");
        }
        else v = _versions.Get(slot, versionId) ?? throw new KeyNotFoundException("There's no such version.");
        if (GoodFiles(slot, v) == null) throw new InvalidOperationException("The version's files are gone or damaged, so it couldn't be loaded.");
        var mark = new KnownGoodMark(v.Id, _clock(), KnownGoodMark.ByHand, who, note);
        SetMark(slot, v, mark);
        return mark;
    }

    /// <summary>Takes the mark away. The next green check marks the version it tested. False if there was none.</summary>
    public bool Clear(int slot, string who)
    {
        CheckSlot(slot);
        if (_versions.KnownGood(slot).Mark == null) return false;
        _versions.UpdateKnownGood(slot, s => s with { Mark = null });
        Note(slot, "knowngood.clear", $"Slot {slot} has no known-good version any more", who);
        return true;
    }

    private void CheckSlot(int slot) { if (!_processor.IsValidSlot(slot)) throw new KeyNotFoundException($"Slot {slot} doesn't exist."); }

    /// <summary>The version's files if they are still what was loaded back then, else null.</summary>
    private List<(string Name, byte[] Data)>? GoodFiles(int slot, ProgramVersion v) =>
        _versions.ReadFiles(slot, v.Id) is { Count: > 0 } files && ProgramVersions.HashOf(files) == v.Hash ? files : null;

    public KnownGoodStatus Status(int slot)
    {
        CheckSlot(slot);
        var state = _versions.KnownGood(slot);
        var (loaded, unknown) = LoadedVersion(slot);
        var (to, _, whyNot) = Target(slot);
        var on = Allowed(_processor.Slot(slot));
        KnownGoodFallback? last;
        lock (Of(slot).Gate) last = Of(slot).Last;
        if (last is { Open: true }) whyNot = "it already went back, and nobody has acknowledged that yet";
        else if (!on) whyNot = "the slot's crash policy doesn't ask for it";
        return new KnownGoodStatus(slot, on, state.Mark, state.Mark == null ? null : _versions.Get(slot, state.Mark.VersionId), loaded?.Id, loaded == null ? unknown : null, whyNot == null,
            whyNot == null ? $"When the restarts are used up, it goes back to {Title(to!)}." : $"It wouldn't go back to a known-good version: {whyNot}.", last);
    }

    /// <summary>The last time the slot went back, while nobody has acknowledged it or loaded another program; else null. From memory, so lists can ask for every slot.</summary>
    public KnownGoodFallback? OpenFallback(int slot)
    {
        lock (Of(slot).Gate) return Of(slot).Last is { Open: true } f ? f : null;
    }

    // ------------------------------------------------------------------ going back

    private static bool Allowed(ProgramSlot slot) => slot.Settings.Crash is { Mode: CrashPolicy.Limited, FallBackToKnownGood: true };

    /// <summary>What the slot would go back to and what is loaded now, or why it can't.</summary>
    private (ProgramVersion? To, ProgramVersion? Loaded, string? WhyNot) Target(int slot)
    {
        if (Loader == null) return (null, null, "OpenVP isn't set up to load it");
        if (_locks?.Blocking(slot, null) is { } held) return (null, null, $"the slot is locked by {held.By}");
        if (_versions.KnownGood(slot).Mark is not { } mark) return (null, null, "no version is marked known-good");
        if (_versions.Get(slot, mark.VersionId) is not { } to || _versions.FolderOf(slot, to.Id) == null) return (null, null, "the known-good version's files are gone");
        var (loaded, unknown) = LoadedVersion(slot);
        if (loaded == null) return (null, null, $"OpenVP can't tell which version is loaded ({unknown})");
        return loaded.Hash == to.Hash ? (null, null, $"{Title(to)} is loaded, and that is the known-good version") : (to, loaded, null);
    }

    string? ICrashFallback.StaysStopped(ProgramSlot slot, string reason)
    {
        var t = Of(slot.Number);
        KnownGoodFallback? last;
        lock (t.Gate) last = t.Last;
        if (last is not { Open: true }) return null;
        Update(slot.Number, last.Id, f => f with { CrashedToo = f.CrashedToo ?? _clock() });
        RaiseAlert(slot.Number);
        return $"it went back to the known-good version {Title(last.ToName, last.ToVersion)} before and that crashed too, so it stays stopped";
    }

    CrashFallbackPlan ICrashFallback.Plan(ProgramSlot slot, int generation, int crashes, string reason)
    {
        if (_disposed) return new("OpenVP is shutting down");
        var (to, crashed, whyNot) = Target(slot.Number);
        if (whyNot != null) return new(whyNot);
        if (GoodFiles(slot.Number, to!) is not { } files) return new("the known-good version's files are damaged");
        return new($"{CrashSupervisor.GoingBack} {Title(to!)} after {crashes} crashes", () => GoBack(slot, generation, crashes, reason, to!, crashed!, files));
    }

    private CrashFallbackResult GoBack(ProgramSlot slot, int generation, int crashes, string reason, ProgramVersion to, ProgramVersion crashed, IReadOnlyList<(string, byte[])> files)
    {
        var n = slot.Number;
        var t = Of(n);
        var id = Guid.NewGuid().ToString("N")[..12];
        var load = new KnownGoodLoad(n, to, crashed, files, Begin);
        string? error = null;
        lock (t.Gate) t.Falling = load;
        try { Loader!(load); }
        catch (Exception e) { error = FirstLine(e.Message); }
        finally { lock (t.Gate) t.Falling = null; }
        if (!load.Begun) return new(false, load.Changed, load.Refused ?? error ?? "it wasn't loaded");

        var ok = load.RightFiles && load.Ran;
        if (ok && error != null) slot.Log("Warning", $"The known-good version runs, but not everything went well: {error}");
        error ??= FirstLine(slot.LastError) is { Length: > 0 } last ? last : "it didn't start";
        Update(n, id, f => f with { Result = ok ? KnownGoodFallback.Done : KnownGoodFallback.Failed, Error = ok ? null : error });
        RaiseAlert(n);
        var text = $"Slot {n} {(ok ? "went back" : "couldn't go back")} to version {Title(to)} from {Day(to.FirstLoaded)} after {crashes} crashes of {Title(crashed)}{(ok ? "" : $": {error}")}";
        slot.Log(ok ? "Warning" : "Error", text);
        Note(n, "knowngood.fallback", text, Actors.Auto);
        return new(ok, false, ok ? null : error);

        bool Begin(KnownGoodLoad l, string? snapshotId)
        {
            bool No(string why, bool changed = false) { l.Refused = why; l.Changed = changed; return false; }
            if (l.Begun) return No("it was already begun");
            if (_disposed) return No("OpenVP is shutting down");
            if (slot.Generation != generation || slot.State != SlotState.Error) return No("the slot was changed meanwhile, so it is left alone.", true);
            if (!Allowed(slot)) return No("the crash policy was changed meanwhile, so it is left alone.", true);
            if (_locks?.Blocking(n, null) is { } held) return No($"the slot is locked by {held.By}");
            if (snapshotId == null && _versions.FolderOf(n, crashed.Id) == null) return No("what was running couldn't be saved");
            var f = new KnownGoodFallback
            {
                Id = id, Time = _clock(), Crashes = crashes, Reason = reason.Length > 300 ? reason[..299] + "…" : reason, FromVersion = crashed.Id, FromName = crashed.Name, Snapshot = snapshotId,
                ToVersion = to.Id, ToHash = to.Hash, ToName = to.Name, ToDate = to.FirstLoaded
            };
            try
            {
                lock (t.Gate)
                {
                    _versions.UpdateKnownGood(n, s => s with { Fallback = f });
                    t.Last = f;
                    l.Begun = true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return No($"what was running couldn't be written down ({e.Message})"); }
            return true;
        }
    }

    /// <summary>Changes the slot's last fall back, if it is still that one, in memory and on disk.</summary>
    /// <returns>True if this call closed it.</returns>
    private bool Update(int slot, string id, Func<KnownGoodFallback, KnownGoodFallback> change)
    {
        var t = Of(slot);
        string? error = null;
        bool closed;
        lock (t.Gate)
        {
            if (t.Last is not { } f || f.Id != id) return false;
            var next = change(f);
            if (next == f) return false;
            t.Last = next;
            closed = f.Open && !next.Open;
            try { _versions.UpdateKnownGood(slot, s => s with { Fallback = next }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
        }
        if (error != null) _processor.Slot(slot).Log("Warning", $"Couldn't save the known-good state: {error}");
        return closed;
    }

    // ------------------------------------------------------------------ the alert

    private static string AlertKey(int slot) => $"{AlertKinds.CrashFallback}:{slot}";
    private static string Day(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Raises the alert of a fall back that is still open, or brings its text up to date.</summary>
    private void RaiseAlert(int slot)
    {
        if (_alerts == null) return;
        var t = Of(slot);
        KnownGoodFallback? f;
        lock (t.Gate) f = t.Last;
        if (f is not { Open: true }) return;
        var name = _processor.Slot(slot).Name;
        var what = f.Result switch { KnownGoodFallback.Done => "went back", KnownGoodFallback.Failed => "couldn't go back", _ => "was going back" };
        var now = f.Result == KnownGoodFallback.Failed ? $"The known-good version didn't start ({f.Error}), so the slot is stopped."
            : f.CrashedToo != null ? "The known-good version crashed too, so the slot is stopped."
            : f.Result == KnownGoodFallback.Done ? "The known-good version was started instead." : "OpenVP stopped before that was finished, so look at what is loaded.";
        var id = _alerts.Raise(new AlertCandidate(AlertKinds.CrashFallback, AlertKey(slot), AlertSeverity.Warning,
            $"Slot {slot}{(string.IsNullOrWhiteSpace(name) ? "" : $" ({name})")} {what} to version {Title(f.ToName, f.ToVersion)} from {Day(f.ToDate)} after {f.Crashes} crashes",
            $"{Title(f.FromName, f.FromVersion)} kept crashing: {f.Reason}. {now} To undo it, load version {f.FromVersion[..7]} again{(f.Snapshot == null ? "" : $" or roll back to the snapshot from {f.Time.ToLocalTime():yyyy-MM-dd HH:mm}")}. This stays up until someone acknowledges it or loads another program.",
            slot, false, [new("Crashed version", f.FromVersion), new("Known-good version", f.ToVersion), new("Last crash", f.Reason)]));
        bool open;
        lock (t.Gate) { open = t.Last is { Open: true }; t.AlertId = open ? id : null; }
        if (!open) _alerts.Resolve(AlertKey(slot), "It was dealt with."); // closed while it was being raised
        else AlertsChanged();
    }

    /// <summary>Someone acknowledged the alert in the alert list: that closes the fall back. An alert pushed out of the full history is raised again.</summary>
    private void AlertsChanged()
    {
        if (_disposed) return;
        foreach (var slot in _processor.Slots)
        {
            var t = Of(slot.Number);
            string? id;
            lock (t.Gate) id = t.Last is { Open: true } ? t.AlertId : null;
            if (id == null) continue;
            var a = _alerts!.Get(id);
            if (a?.AckTime != null) Acknowledge(slot.Number, a.AckBy ?? Actors.Unknown);
            else if (a is not { State: "active" })
            {
                lock (t.Gate) { if (t.AlertId != id) continue; t.AlertId = null; }
                RaiseAlert(slot.Number);
            }
        }
    }

    /// <summary>A person has seen that the slot went back: clears the alert, and the crash policy works as usual again. False if there is nothing to acknowledge.</summary>
    public bool Acknowledge(int slot, string who)
    {
        CheckSlot(slot);
        string? id;
        lock (Of(slot).Gate) id = Of(slot).Last?.Id;
        if (id == null || !Update(slot, id, f => f.Open ? f with { AckTime = _clock(), AckBy = who } : f)) return false;
        _alerts?.Resolve(AlertKey(slot), $"{who} acknowledged it.");
        Note(slot, "knowngood.ack", $"Acknowledged that slot {slot} went back to its known-good version", who);
        return true;
    }

    private void Replaced(int slot, string id)
    {
        if (Update(slot, id, f => f with { Replaced = _clock() })) _alerts?.Resolve(AlertKey(slot), "Another program was loaded.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_alerts != null) _alerts.Changed -= AlertsChanged;
        if (_checks != null) _checks.Finished -= CheckFinished;
        foreach (var s in _processor.Slots) s.StateChanged -= StateChanged;
    }
}
