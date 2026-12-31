using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Core.SelfHealing;

/// <summary>
/// Self-healing (docs/self-healing.md): when an alert is raised in a slot where a person allowed it, runs the playbook they allowed for it, with nobody present. It does
/// one thing at a time in a slot, only steps approved for automatic use, never in a locked slot, and only what was allowed while the room is in use. What it does is
/// counted on disk before it is done. After a failure, or when a limit is reached, it stops in that slot and raises an alert, until a person starts it again.
/// <para>With no slot switched on it costs one comparison per alert. Alerts arrive on slots' threads and are only queued there.</para>
/// </summary>
public sealed class SelfHealService : IAutomaticGuard, IDisposable
{
    public const int MaxWaiting = 20, MaxHistory = 50;
    /// <summary>An alert has to last this long first.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);
    /// <summary>After it did something it looks at nothing new for this long: what comes up may only be the echo.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(2);
    /// <summary>How long the alert may stay up after a playbook ended as fixed.</summary>
    public static readonly TimeSpan Verify = TimeSpan.FromMinutes(5);
    /// <summary>How long an alert waits for the room to be free.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromHours(12);
    private static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(30);
    /// <summary>Alerts that are about people's work, or about this very thing.</summary>
    private static readonly HashSet<string> NotForThis = [AlertKinds.SelfHealStopped, AlertKinds.PowerOwed, AlertKinds.Workaround, AlertKinds.CareOverdue, AlertKinds.TicketOpen, AlertKinds.WearLimit, AlertKinds.AutomationOff, AlertKinds.Test, .. AlertKinds.FromPeople];
    private static readonly Perm[] Needs = [Perm.Schedule, Perm.Operate, Perm.Signal];

    private static readonly PlaybookActor DryActor = PlaybookActor.Automatic with { Name = Actors.Auto + " (dry run)", DryRun = true };

    private sealed class Incident
    {
        public required AlertCandidate Alert;
        public required PlaybookSituation Where;
        public DateTimeOffset Since, Due;
        public string? Waiting, Interrupted, Halt, SessionId, PlaybookId, Title;
        public bool Dry, Running;
        public int Acts;
        public DateTimeOffset? VerifyUntil;
        public readonly List<string> Did = [];
    }

    private sealed class Saved
    {
        public List<DateTimeOffset> Tries { get; set; } = [];
        public SelfHealStop? Stopped { get; set; }
        public List<SelfHealRecord> History { get; set; } = []; // newest first
    }

    private sealed class SlotHeal
    {
        public SelfHealSettings Settings = new();
        public Saved State = new(); // its Tries are written from these
        public List<SteadyMark> Tries = [];
        public readonly List<Incident> Waiting = [];
        public Incident? Running;
        public DateTimeOffset QuietUntil;
    }

    private readonly Processor _processor;
    private readonly PlaybookEngine _engine;
    private readonly PlaybookStore _store;
    private readonly AlertEngine _alerts;
    private readonly SlotLocks? _locks;
    private readonly Func<int, TimeSpan, string?, string?> _inUse;
    private readonly Func<int, string?>? _busy;
    private readonly Func<int, string>? _powerSetup;
    private readonly Func<PlaybookSituation, PlaybookSituation> _complete;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SteadyTime _time;
    private readonly Authors? _authors;
    private readonly string _settingsFile, _stateFile;
    // Held for moments only. Never while calling the engine, whose own locks are held when it asks the guard.
    private readonly object _gate = new();
    private readonly SlotHeal[] _slots;
    private readonly Timer? _timer;
    private volatile bool _any;
    private int _ticking;
    private volatile bool _disposed;

    /// <summary>For the activity feed: slot, action, text, detail.</summary>
    public event Action<int, string, string, string?>? Noted;
    /// <summary>Why the settings couldn't be read, or null. Everything is off then.</summary>
    public string? LoadError { get; }
    /// <summary>Why nobody could tell whether somebody is in a room, or null: then it takes no power there and restarts nothing. Slot, the broken device, and whether a program that is down is all right.</summary>
    public Func<int, string?, bool, string?>? CantTell { get; set; }

    /// <param name="inUse">Why a room counts as in use: slot, how long it has to have been quiet, the device that is broken.</param>
    /// <param name="busy">Why a slot shouldn't be disturbed now, or null.</param>
    /// <param name="powerSetup">How a slot's devices are switched, as a text that changes when that does.</param>
    /// <param name="authors">Whether whoever allowed it may still do that.</param>
    /// <param name="uptime">For tests: how long OpenVP has been running, when that should differ from what <paramref name="clock"/> does.</param>
    /// <param name="autoTick">False: the caller calls <see cref="Tick"/> itself (tests).</param>
    public SelfHealService(Processor processor, PlaybookEngine engine, PlaybookStore store, AlertEngine alerts, SlotLocks? locks, Func<int, TimeSpan, string?, string?> inUse, Func<int, string?>? busy = null,
        Func<int, string>? powerSetup = null, Func<PlaybookSituation, PlaybookSituation>? complete = null, Func<DateTimeOffset>? clock = null, bool autoTick = true, Authors? authors = null, Func<TimeSpan>? uptime = null)
    {
        _processor = processor; _engine = engine; _store = store; _alerts = alerts; _locks = locks; _inUse = inUse; _busy = busy; _powerSetup = powerSetup;
        _complete = complete ?? (w => w);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        (_time, _authors) = (new SteadyTime(clock, uptime), authors);
        _settingsFile = Path.Combine(processor.DataDirectory, "selfheal", "settings.json");
        _stateFile = Path.Combine(processor.DataDirectory, "selfheal", "state.json");
        _slots = processor.Slots.Select(_ => new SlotHeal()).ToArray();
        var (settings, bad) = Read<SelfHealSettings>(_settingsFile);
        if (bad != null) LoadError = $"The self-healing settings can't be read, so it is off everywhere: {bad}";
        foreach (var (n, s) in settings) if (processor.IsValidSlot(n) && s != null) try { _slots[n - 1].Settings = s.Checked() with { Playbooks = (s.Playbooks ?? []).Where(p => p?.Id != null && p.InUseSteps != null).ToList() }; } catch (ArgumentException) { /* stays off */ }
        var (state, lost) = Read<Saved>(_stateFile);
        foreach (var (n, s) in state) if (processor.IsValidSlot(n) && s is { Tries: not null, History: not null }) (_slots[n - 1].State, _slots[n - 1].Tries) = (s, s.Tries.Select(t => new SteadyMark(_time, t)).ToList());
        // Written down as now, so that a time that can't be right ends like any other.
        if (_slots.Any(s => s.State.Tries.Any(t => t > _clock()))) lock (_gate) TrySaveState();
        // Without the count the limits can't be kept.
        if (lost != null) foreach (var s in _slots.Where(s => s.Settings.Mode != SelfHealMode.Off)) s.State.Stopped = new(_clock(), "The record of what was done can't be read, so the limits can't be kept.");
        _engine.Guard = this;
        for (var i = 0; i < _slots.Length; i++) if (_slots[i].State.Stopped is { } stop && _slots[i].Settings.Mode != SelfHealMode.Off && !_alerts.IsActive(KeyOf(i + 1))) RaiseStopped(i + 1, stop, AlertSeverity.Warning);
        if (autoTick)
        {
            // Made at start-up, it belongs to nobody's request.
            _timer = new Timer(_ => { try { Tick(); } catch (Exception) { /* the next one tries again */ } }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        _any = _slots.Any(s => s.Settings.Mode != SelfHealMode.Off);
        _alerts.Raised += OnAlert;
    }

    private static (Dictionary<int, T?> Slots, string? Error) Read<T>(string file)
    {
        try { return (File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<int, T?>>(File.ReadAllText(file), IntegrationFiles.Json) ?? [] : [], null); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Copy(file, file + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return ([], e is JsonException ? "the file is damaged." : e.Message);
        }
    }

    // With the gate held.
    private void SaveState()
    {
        foreach (var s in _slots) s.State.Tries = s.Tries.Select(t => t.When).ToList();
        IntegrationFiles.Save(_stateFile, _slots.Select((s, i) => (s, i)).Where(x => x.s.State.Tries.Count + x.s.State.History.Count > 0 || x.s.State.Stopped != null).ToDictionary(x => x.i + 1, x => x.s.State));
    }
    private void TrySaveState() { try { SaveState(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in memory; the next one tries again */ } }

    private SlotHeal Of(int slot) => _slots[_processor.Slot(slot).Number - 1];
    private static string KeyOf(int slot) => $"{AlertKinds.SelfHealStopped}:{slot}";
    private void Tell(int slot, string action, string text, string? detail = null) { try { Noted?.Invoke(slot, action, text, detail); } catch (Exception) { /* a listener can't stop it */ } }

    // ------------------------------------------------------------------ settings, by a person

    private string FingerprintOf(int slot, Playbook pb) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pb.ToJson() + (pb.Steps.Any(s => s is ActStep { Action.Do: PlaybookAction.PowerCycle }) ? _powerSetup?.Invoke(slot) : ""))));

    private static IEnumerable<ActStep> AutomaticSteps(Playbook pb) => pb.Steps.OfType<ActStep>().Where(a => a.ApprovedFor.HasFlag(PlaybookApproval.Automatic));
    private static bool MayInUse(ActStep a) => a.Action.Do is not (PlaybookAction.Restart or PlaybookAction.PowerCycle);

    /// <summary>
    /// Changes what a slot may do by itself. The caller makes sure that a person asks. Every playbook given is allowed as it is now; it must be the version they looked at.
    /// Throws <see cref="ArgumentException"/> for what can't be, and <see cref="PlaybookConflictException"/> for a playbook that changed meanwhile.
    /// </summary>
    public SelfHealView Save(int slot, SelfHealSettings settings, IReadOnlyList<SelfHealChoice> playbooks, string by, Author? author = null)
    {
        var s = Of(slot);
        var now = _clock();
        settings = settings.Checked();
        if (playbooks.Count > 50) throw new ArgumentException("At most 50 playbooks.");
        var allowed = new List<SelfHealPlaybook>();
        foreach (var c in playbooks.DistinctBy(p => p.Id))
        {
            var pb = _store.Get(c.Id)?.Playbook ?? throw new ArgumentException($"There's no playbook “{c.Id}”.");
            if (pb.Version != c.Version) throw new PlaybookConflictException($"“{pb.Title}” was changed since you looked at it. Look at it again.");
            if (pb.AppliesTo.AlertKinds.Count == 0) throw new ArgumentException($"“{pb.Title}” is for no kind of alert, so nothing would start it.");
            if (!PlaybookValidator.CanRunAutomatically(pb)) throw new ArgumentException($"“{pb.Title}” can't fix anything without a person: it needs steps approved for automatic use that lead to “fixed”.");
            var steps = (c.InUseSteps ?? []).Distinct().ToList();
            foreach (var id in steps)
                if (AutomaticSteps(pb).FirstOrDefault(a => a.Id == id) is not { } a) throw new ArgumentException($"“{pb.Title}” has no automatic step “{id}”.");
                else if (!MayInUse(a)) throw new ArgumentException("Restarting the program and switching a device's power are never done while the room may be in use.");
            allowed.Add(new(pb.Id, FingerprintOf(slot, pb), steps, by, now));
        }
        if (settings.Mode != SelfHealMode.Off && allowed.Count == 0) throw new ArgumentException("Choose at least one playbook, or switch it off.");
        settings = settings with { Playbooks = allowed, By = by, At = now, Author = author, OffReason = null };
        string? running;
        lock (_gate)
        {
            // On disk first: what can't be saved isn't changed.
            SaveSettings(s, settings);
            s.Settings = settings;
            _any = _slots.Any(x => x.Settings.Mode != SelfHealMode.Off);
            if (settings.Mode == SelfHealMode.Off) s.Waiting.Clear();
            running = s.Running?.SessionId;
            if (s.Running is { VerifyUntil: null } i) i.Interrupted = "The settings were changed.";
        }
        // What is going on was allowed by the settings before.
        if (running != null) StopSession(running);
        if (settings.Mode == SelfHealMode.Off) _alerts.Resolve(KeyOf(slot), "Self-healing is off.");
        return View(slot);
    }

    // With the gate held.
    private void SaveSettings(SlotHeal s, SelfHealSettings settings) =>
        IntegrationFiles.Save(_settingsFile, _slots.Select((x, i) => (Settings: x == s ? settings : x.Settings, i)).Where(x => x.Settings.At != null).ToDictionary(x => x.i + 1, x => x.Settings));

    /// <summary>The slots where it is on, and for whom.</summary>
    public IReadOnlyList<(int Slot, Author? Author)> On() { lock (_gate) return _slots.Select((s, i) => (i + 1, s.Settings)).Where(x => x.Settings.Mode != SelfHealMode.Off).Select(x => (x.Item1, x.Settings.Author)).ToList(); }

    /// <summary>Switches it off where whoever allowed it may not do that any more. Call it when accounts have changed; before it acts it looks by itself.</summary>
    public void CheckAuthors() { foreach (var (n, author) in On()) if (_authors?.WhyNot(author, n, Needs) is { } why) SwitchOff(n, why); }

    private void SwitchOff(int slot, string why)
    {
        var s = Of(slot);
        string? running;
        lock (_gate)
        {
            if (s.Settings.Mode == SelfHealMode.Off) return;
            var off = s.Settings with { Mode = SelfHealMode.Off, OffReason = why };
            try { SaveSettings(s, off); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it must stop all the same; the next start finds the same */ }
            s.Settings = off;
            _any = _slots.Any(x => x.Settings.Mode != SelfHealMode.Off);
            s.Waiting.Clear();
            running = s.Running?.SessionId;
        }
        if (running != null) StopSession(running);
        _alerts.Resolve(KeyOf(slot), "Self-healing is off.");
        Tell(slot, "selfheal.stop", $"Self-healing in slot {slot} was switched off. {why}");
        _alerts.Raise(Authors.Alert($"selfheal:{slot}", "Self-healing", why, slot));
    }

    /// <summary>Stops it now, and what it is doing, until someone starts it again.</summary>
    public void Pause(int slot, string by)
    {
        var s = Of(slot);
        string? running;
        lock (_gate)
        {
            s.State.Stopped ??= new(_clock(), $"{by} stopped it.", by);
            s.Waiting.Clear();
            running = s.Running?.SessionId;
            TrySaveState();
        }
        if (running != null) StopSession(running);
    }

    /// <summary>A person has looked: it may go on, with the next alert. The limits still count what was done.</summary>
    public bool Resume(int slot, string by)
    {
        var s = Of(slot);
        lock (_gate)
        {
            if (s.State.Stopped == null) return false;
            s.State.Stopped = null;
            TrySaveState();
        }
        _alerts.Resolve(KeyOf(slot), $"{by} has looked at it and started it again.");
        return true;
    }

    private void StopSession(string id) { try { _engine.Stop(id, PlaybookActor.Automatic); } catch (PlaybookSessionException) { /* it is over */ } }

    public SelfHealView View(int slot)
    {
        var s = Of(slot);
        SelfHealSettings set;
        SelfHealView v;
        lock (_gate)
        {
            set = s.Settings;
            var list = (s.Running == null ? s.Waiting : s.Waiting.Prepend(s.Running)).Select(i => new SelfHealNow(i.Alert.Title, i.Title, i.Running, i.Dry, i.Since, i.VerifyUntil != null ? "It says that it is fixed. Waiting for the alert to end." : i.Waiting, i.SessionId)).ToList();
            v = new(slot, set, s.State.Stopped, LoadError, Count(s, TimeSpan.FromHours(1)), Count(s, TimeSpan.FromDays(1)), list, s.State.History.ToList(), []);
        }
        var could = new List<SelfHealCandidate>();
        foreach (var pb in _store.List().Select(p => p.Playbook))
        {
            var mine = set.Playbooks.FirstOrDefault(p => p.Id == pb.Id);
            var fits = pb.Enabled && pb.AppliesTo.AlertKinds.Count > 0 && PlaybookValidator.CanRunAutomatically(pb);
            if (!fits && mine == null) continue;
            could.Add(new(pb.Id, pb.Title, pb.Version, pb.AppliesTo.AlertKinds, mine != null, mine != null && (!fits || mine.Fingerprint != FingerprintOf(slot, pb)), mine?.By,
                AutomaticSteps(pb).Select(a => new SelfHealStep(a.Id, a.Text, a.Action.Do, a.Action.Control, Playbook.Name(a.Risk), MayInUse(a), mine?.InUseSteps.Contains(a.Id) == true)).ToList()));
        }
        return v with { Playbooks = could, CantTell = CantTell?.Invoke(slot, null, true) };
    }

    private static int Count(SlotHeal s, TimeSpan within) => s.Tries.Count(t => t.Age < within);

    // ------------------------------------------------------------------ alerts

    private void OnAlert(AlertCandidate c)
    {
        if (!_any || _disposed || c.Slot is not { } n || !_processor.IsValidSlot(n) || NotForThis.Contains(c.Kind)) return;
        var s = _slots[n - 1];
        var now = _clock();
        lock (_gate)
        {
            if (s.Settings.Mode == SelfHealMode.Off || s.State.Stopped != null || s.Waiting.Count >= MaxWaiting || s.Running?.Alert.Key == c.Key || s.Waiting.Any(i => i.Alert.Key == c.Key)) return;
            string? Fact(string key) => c.Facts?.FirstOrDefault(f => f.Key == key).Value;
            s.Waiting.Add(new Incident { Alert = c, Since = now, Due = now + Settle, Where = new PlaybookSituation { Slot = n, AlertKind = c.Kind, DeviceId = Fact("Device") ?? Fact("IP ID") } });
        }
        try { _timer?.Change(1000, 1000); } catch (ObjectDisposedException) { }
    }

    /// <summary>Goes on with what waits or runs. The service's own timer calls it while there is any of it.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            for (var n = 1; n <= _slots.Length; n++)
            {
                var s = _slots[n - 1];
                Incident? run, next;
                var now = _clock();
                lock (_gate)
                {
                    ClockSetBack(s, now);
                    run = s.Running;
                    next = run != null || now < s.QuietUntil ? null : s.Waiting.FirstOrDefault(i => i.Due <= now);
                }
                if (run != null) Follow(n, s, run, now);
                else if (next != null) Consider(n, s, next, now);
            }
            lock (_gate) if (_slots.All(s => s.Running == null && s.Waiting.Count == 0)) _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    // Nothing waits longer than it would have, or for years.
    private static void ClockSetBack(SlotHeal s, DateTimeOffset now)
    {
        if (s.QuietUntil - now > Quiet) s.QuietUntil = now + Quiet;
        foreach (var i in s.Running == null ? s.Waiting : s.Waiting.Append(s.Running))
        {
            if (i.Since > now) i.Since = now;
            if (i.Due - now > Settle) i.Due = now + Settle;
            if (i.VerifyUntil - now > Verify) i.VerifyUntil = now + Verify;
        }
    }

    private bool Still(Incident i) => i.Alert.Transient || _alerts.IsActive(i.Alert.Key);

    private void Consider(int n, SlotHeal s, Incident i, DateTimeOffset now)
    {
        SelfHealSettings set;
        lock (_gate)
        {
            set = s.Settings;
            if (set.Mode == SelfHealMode.Off || s.State.Stopped != null) { s.Waiting.Clear(); return; }
        }
        if (!Still(i)) { lock (_gate) s.Waiting.Remove(i); return; } // it went away by itself
        if (_authors?.WhyNot(set.Author, n, Needs) is { } gone) { SwitchOff(n, gone); return; }
        i.Dry = set.Mode == SelfHealMode.DryRun;

        var where = _complete(i.Where);
        SelfHealPlaybook? ok = null;
        Playbook? pb = null;
        string? changed = null;
        foreach (var m in _engine.Match(where, 100))
        {
            if (set.Playbooks.FirstOrDefault(p => p.Id == m.Id) is not { } mine || _store.Get(m.Id)?.Playbook is not { } book || !book.AppliesTo.AlertKinds.Contains(i.Alert.Kind)) continue;
            if (mine.Fingerprint != FingerprintOf(n, book)) { changed ??= book.Title; continue; }
            (ok, pb) = (mine, book);
            break;
        }
        if (ok == null || pb == null)
        {
            if (changed != null) Finish(n, s, i, "left", $"“{changed}” was changed after it was allowed to run by itself. Someone has to look at it and allow it again.", now);
            else lock (_gate) s.Waiting.Remove(i);
            return;
        }
        i.PlaybookId = pb.Id; i.Title = pb.Title;
        // Something that only happened once is old news sooner.
        if (now - i.Since >= (i.Alert.Transient ? TimeSpan.FromHours(1) : GiveUp)) { Finish(n, s, i, "left", $"It waited too long for the room: {i.Waiting}", now); return; }
        if (InTheWay(n, set, where, ok.InUseSteps.Count > 0) is { } why) { Wait(n, i, why, now); return; }
        if (!i.Dry && Limit(s, set, i) is { } limit) { Stop(n, s, i, limit, null, now); return; }

        lock (_gate)
        {
            if (s.Settings != set || s.State.Stopped != null) return; // changed this instant: the next tick looks again
            s.Waiting.Remove(i);
            i.Running = true; i.Waiting = i.Interrupted = i.Halt = null;
            s.Running = i;
        }
        Tell(n, "selfheal.start", $"{(i.Dry ? "Dry run: " : "")}self-healing begins “{pb.Title}” in slot {n}, because: {i.Alert.Title}");
        try
        {
            var v = _engine.Start(pb.Id, where, i.Dry ? DryActor : PlaybookActor.Automatic);
            bool wanted;
            lock (_gate) { i.SessionId = v.Id; wanted = s.Settings == set && s.State.Stopped == null; }
            if (!wanted) StopSession(v.Id);
        }
        catch (PlaybookSessionException e)
        {
            lock (_gate) { s.Running = null; i.Running = false; s.Waiting.Add(i); }
            Wait(n, i, e.Message, now);
        }
    }

    /// <summary>What stops everything now but may pass, or null.</summary>
    private string? InTheWay(int n, SelfHealSettings set, PlaybookSituation where, bool evenInUse) =>
        _locks?.Blocking(n, null) is { } held ? SlotLocks.Message(held) : _busy?.Invoke(n) ?? (evenInUse ? null : _inUse(n, TimeSpan.FromMinutes(set.IdleMinutes), where.DeviceId));

    private void Wait(int n, Incident i, string why, DateTimeOffset now)
    {
        bool first;
        lock (_gate) { first = i.Waiting == null; i.Waiting = why; i.Due = now + LookAgain; }
        if (first) Tell(n, "selfheal.wait", $"Self-healing waits in slot {n}: {why}", i.Alert.Title);
    }

    private string? Limit(SlotHeal s, SelfHealSettings set, Incident i)
    {
        lock (_gate)
            return i.Acts >= set.MaxPerIncident ? $"It did {i.Acts} things for this alert, which is the limit."
                : i.Dry ? null
                : Count(s, TimeSpan.FromHours(1)) >= set.MaxPerHour ? $"It did {set.MaxPerHour} things in an hour, which is the limit."
                : Count(s, TimeSpan.FromDays(1)) >= set.MaxPerDay ? $"It did {set.MaxPerDay} things in 24 hours, which is the limit." : null;
    }

    private void Follow(int n, SlotHeal s, Incident i, DateTimeOffset now)
    {
        if (i.VerifyUntil is { } until)
        {
            if (!Still(i)) Finish(n, s, i, "fixed", $"“{i.Title}” fixed it.", now);
            else if (now >= until) Stop(n, s, i, $"“{i.Title}” ended as fixed, but the alert is still there after {Verify.TotalMinutes:0} minutes.", null, now);
            return;
        }
        if (i.SessionId == null) return; // it is being started
        var v = _engine.Get(i.SessionId);
        if (v is { Phase: not PlaybookPhase.Over }) return;
        string? interrupted, halt; bool on;
        lock (_gate) { (interrupted, halt) = (i.Interrupted, i.Halt); on = s.Settings.Mode != SelfHealMode.Off && s.State.Stopped == null; }
        if (i.Dry) Finish(n, s, i, "dry-run", i.Did.Count == 0 ? "Nothing would have been done." : $"{i.Did.Count} thing{(i.Did.Count == 1 ? "" : "s")} would have been done at most. Nothing was." + (halt != null ? " Then: " + halt : ""), now);
        else if (!on) Finish(n, s, i, "left", "A person stopped it.", now);
        else if (v?.Result == PlaybookResult.Fixed && !i.Alert.Transient && Still(i)) lock (_gate) i.VerifyUntil = now + Verify;
        else if (v?.Result == PlaybookResult.Fixed) Finish(n, s, i, "fixed", $"“{i.Title}” fixed it.", now);
        else if (!Still(i)) Finish(n, s, i, "fixed", $"The alert ended while “{i.Title}” was working on it.", now);
        else if (halt != null) Stop(n, s, i, halt, v?.Summary, now);
        else if (interrupted != null)
        {
            lock (_gate) { s.Running = null; s.QuietUntil = now + Quiet; i.Running = false; i.SessionId = null; s.Waiting.Add(i); }
            Wait(n, i, interrupted, now);
        }
        else Stop(n, s, i, v == null ? "What it was doing got lost." : $"“{i.Title}” didn't fix it: {v.Message}", v?.Summary, now);
    }

    private void Finish(int n, SlotHeal s, Incident i, string outcome, string text, DateTimeOffset now, string? detail = null)
    {
        lock (_gate)
        {
            s.Waiting.Remove(i);
            if (s.Running == i) { s.Running = null; s.QuietUntil = now + Quiet; }
            s.State.History.Insert(0, new(Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), i.Since, now, i.Alert.Title, i.Title, outcome, text, i.Did.ToList()));
            if (s.State.History.Count > MaxHistory) s.State.History.RemoveRange(MaxHistory, s.State.History.Count - MaxHistory);
            TrySaveState();
        }
        Tell(n, "selfheal." + (outcome == "stopped" ? "stop" : "end"), $"{(outcome == "stopped" ? "Self-healing stopped" : i.Dry ? "Dry run of self-healing" : "Self-healing")} in slot {n}: {text}", detail ?? (i.Did.Count > 0 ? string.Join("\n", i.Did) : null));
    }

    /// <summary>It didn't work, or it may do no more: leaves the slot alone and calls for a person.</summary>
    private void Stop(int n, SlotHeal s, Incident i, string why, string? summary, DateTimeOffset now)
    {
        var stop = new SelfHealStop(now, why);
        lock (_gate) { s.State.Stopped ??= stop; s.Waiting.Clear(); }
        Finish(n, s, i, "stopped", why, now, summary);
        _processor.Slot(n).Log("Warning", $"Self-healing stopped: {why}");
        RaiseStopped(n, stop, i.Alert.Severity > AlertSeverity.Warning ? i.Alert.Severity : AlertSeverity.Warning, i);
    }

    private void RaiseStopped(int n, SelfHealStop stop, AlertSeverity severity, Incident? i = null) =>
        _alerts.Raise(new AlertCandidate(AlertKinds.SelfHealStopped, KeyOf(n), severity, $"Slot {n}: OpenVP stopped fixing this room by itself",
            $"{stop.Why}{(i != null ? $" It began with: {i.Alert.Title}." : "")} Someone has to look at the room, and then start self-healing again under Fix a problem, By itself.", n, false, i == null ? null : [new("Alert", i.Alert.Title), new("Done", i.Did.Count == 0 ? "nothing" : string.Join("; ", i.Did.Take(5)))]));

    // ------------------------------------------------------------------ before each step (the playbook engine asks, with its session locked)

    string? IAutomaticGuard.WhyNot(PlaybookSituation where, ActStep act)
    {
        var s = Of(where.Slot);
        Incident? i;
        SelfHealSettings set;
        lock (_gate)
        {
            (i, set) = (s.Running, s.Settings);
            if (i == null || i.VerifyUntil != null || _disposed) return "Self-healing isn't at work in this slot.";
            if (set.Mode == SelfHealMode.Off || s.State.Stopped != null || (set.Mode == SelfHealMode.DryRun) != i.Dry) return "Self-healing was switched off.";
        }
        if (set.Playbooks.FirstOrDefault(p => p.Id == i.PlaybookId) is not { } ok) return "This playbook may not run by itself in this slot any more.";
        // It waits again then, and is switched off when it is looked at next.
        if (_authors?.WhyNot(set.Author, where.Slot, Needs) is { } gone) { lock (_gate) i.Interrupted = gone; return gone; }
        if (!MayInUse(act) && CantTell?.Invoke(where.Slot, where.DeviceId, act.Action.Do == PlaybookAction.Restart) is { } blind) { lock (_gate) i.Halt = blind; return blind; }
        if (InTheWay(where.Slot, set, where, MayInUse(act) && ok.InUseSteps.Contains(act.Id)) is { } why) { lock (_gate) i.Interrupted = why; return why; }
        if (Limit(s, set, i) is { } limit) { lock (_gate) i.Halt = limit; return limit; }
        return null;
    }

    string? IAutomaticGuard.Begin(PlaybookSituation where, ActStep act)
    {
        if (((IAutomaticGuard)this).WhyNot(where, act) is { } why) return why;
        var s = Of(where.Slot);
        lock (_gate)
        {
            if (s.Running is not { } i) return "Self-healing isn't at work in this slot.";
            if (!i.Dry)
            {
                s.Tries.RemoveAll(t => t.Age >= TimeSpan.FromDays(1));
                s.Tries.Add(new SteadyMark(_time));
                try { SaveState(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    s.Tries.RemoveAt(s.Tries.Count - 1);
                    return i.Halt = "What it does can't be written down, so the limits can't be kept.";
                }
            }
            i.Acts++;
            i.Did.Add(act.Text.ReplaceLineEndings(" "));
        }
        return null;
    }

    /// <summary>Dispose it before the playbook engine.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _alerts.Raised -= OnAlert;
        _timer?.Dispose();
        foreach (var id in _slots.Select(s => s.Running?.SessionId).OfType<string>()) StopSession(id);
        // With the times as the computer's clock has them now.
        lock (_gate) if (_slots.Any(s => s.Tries.Count > 0)) TrySaveState();
    }
}
