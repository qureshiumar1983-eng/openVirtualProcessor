using System.Security.Cryptography;
using OpenVP.Core.Alerts;
using OpenVP.Core.Scripting;
using OpenVP.Core.Security;

namespace OpenVP.Core.Triggers;

/// <summary>Whoever saves the trigger may not do what one of its actions does.</summary>
public sealed class TriggerNotAllowedException(Perm perm) : Exception($"What the trigger does needs the {perm} permission.") { public Perm Perm { get; } = perm; }

/// <summary>What OpenVP does for a trigger's action: whether it worked (null: it was passed over, which is no failure) and a sentence.</summary>
public sealed record TriggerResult(bool? Ok, string Text);

/// <summary>What a trigger is doing now.</summary>
/// <param name="State">off, expired, on, waiting (for the time after the event) or running.</param>
/// <param name="Problem">Why it can't do its work as it is, though it may be on.</param>
public sealed record TriggerView(TriggerDef Trigger, string State, string? Problem, bool Acts, DateTimeOffset? LastRun, int RunsThisHour, int FailuresInARow);

/// <summary>
/// Triggers (docs/triggers.md): waits for events in the slots and does what people saved for them. Events arrive on slot threads and are judged there, in memory; everything
/// that takes time runs elsewhere. Without a trigger that is on, nothing is listened to.
/// </summary>
public sealed class TriggerService : IDisposable
{
    /// <summary>An event this soon after a trigger's script is taken to be caused by it.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(200);

    private sealed record Happened(string Text, string? AlertKey, DateTimeOffset At, IReadOnlyList<string> Chain);
    private sealed class Pending { public required Happened Event; public required SteadyMark Since; public int Count = 1; }
    private sealed class Live { public readonly List<SteadyMark> Runs = new(); public SteadyMark? Last; public int Failures; public bool Busy; public Pending? Wait; }

    /// <summary>Follows the values that expressions read, for one run of one program.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly ProgramSlot _slot;
        private readonly SignalValueCache _values = new();
        private readonly Func<DateTimeOffset> _clock;
        public WatchEngine Watches { get; }
        public Listener(ProgramSlot slot, IEnumerable<TriggerDef> defs, Func<DateTimeOffset> clock, Action<string> fired)
        {
            _slot = slot; _clock = clock; Watches = new WatchEngine(_values);
            Watches.Fired += (hit, _) => fired(hit.WatchId);
            slot.Traced += OnTrace;
            try { if (slot.Runtime is { } rt) _values.Seed(rt.GetSignals()); } catch (Exception) { /* a program that can't list its signals: they fill in as they change */ }
            Watches.Set(defs.Select(d => new WatchDef(d.Id, d.When.Condition!)));
        }
        private void OnTrace(TraceEvent e) { _values.Set(e.Signal, e.Value); Watches.OnChange(e.Signal, _clock()); }
        public bool IsTrue(string id) => Watches.Status().Any(w => w.Id == id && w.State == "true");
        public void Dispose() => _slot.Traced -= OnTrace;
    }

    private sealed class SlotTriggers(ProgramSlot slot)
    {
        public readonly ProgramSlot Slot = slot;
        /// <summary>Held for moments only, and never while calling out: slot threads take it.</summary>
        public readonly object Gate = new();
        /// <summary>Held while (un)subscribing and saving. Never taken on a slot's thread.</summary>
        public readonly object Work = new();
        public List<TriggerDef> Defs = [];
        public readonly Dictionary<string, Live> States = new();
        public readonly LinkedList<TriggerFiring> History = new();
        public string? Problem;
        /// <summary>The triggers whose run has begun, on disk too.</summary>
        public readonly HashSet<string> Open = new();
        public bool HistoryRead;
        public volatile Listener? Listening;
        public bool Exceptions, Crashes, Following;
        /// <summary>The triggers that led to the script running now, or to the last one until it has been over for <see cref="Settle"/>.</summary>
        public IReadOnlyList<string> Chain = [];
        public int Acting;
        public SteadyMark? ChainEnd;
        public Live Of(string id) => States.TryGetValue(id, out var l) ? l : States[id] = new Live();
    }

    private readonly Processor _processor;
    private readonly ScriptRunner _runner;
    private readonly ScriptStore _scripts;
    private readonly SlotLocks _locks;
    private readonly AlertEngine? _alerts;
    private readonly FlightRecorder? _flight;
    private readonly Func<int, string, Task<TriggerResult>>? _snapshot;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SteadyTime _time;
    private readonly Authors? _authors;
    private readonly TriggerStore _store;
    private readonly SlotTriggers[] _slots;
    private readonly Timer? _timer;
    private int _beating;
    private volatile bool _disposed;

    /// <summary>For the activity feed: slot, action and text. <c>trigger.run</c>: it did something; <c>trigger.off</c>: OpenVP switched one off.</summary>
    public event Action<int, string, string>? Noted;

    /// <param name="snapshot">Takes a snapshot of a slot, given the trigger's name.</param>
    /// <param name="authors">Whether whoever saved a trigger may still do what it does.</param>
    /// <param name="uptime">For tests: how long OpenVP has been running, when that should differ from what <paramref name="clock"/> does.</param>
    /// <param name="beat">False: nothing happens by the clock until <see cref="Tick"/> is called (tests).</param>
    public TriggerService(Processor processor, ScriptRunner runner, ScriptStore scripts, SlotLocks locks, AlertEngine? alerts = null, FlightRecorder? flight = null,
        Func<int, string, Task<TriggerResult>>? snapshot = null, Func<DateTimeOffset>? clock = null, bool beat = true, Authors? authors = null, Func<TimeSpan>? uptime = null)
    {
        (_processor, _runner, _scripts, _locks, _alerts, _flight, _snapshot) = (processor, runner, scripts, locks, alerts, flight, snapshot);
        _clock = clock ?? (() => DateTimeOffset.Now);
        (_time, _authors) = (new SteadyTime(clock, uptime), authors);
        _store = new TriggerStore(processor.DataDirectory);
        if (beat) _timer = new Timer(_ => { try { Tick(); } catch (Exception) { /* the next beat tries again */ } }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _slots = processor.Slots.Select(s => new SlotTriggers(s)).ToArray();
        foreach (var t in _slots)
        {
            Read(t);
            foreach (var d in t.Defs.Where(d => d.Enabled && t.States.GetValueOrDefault(d.Id)?.Failures >= TriggerRules.MaxFailures).ToList()) SwitchOff(t, d, TooManyFailures);
            if (t.History.Count > 0) SaveHistory(t);
            Arm(t);
        }
        if (_alerts != null) _alerts.Raised += OnAlert;
    }

    private SlotTriggers Of(int slot) => _slots[_processor.Slot(slot).Number - 1];

    private void Read(SlotTriggers t)
    {
        var (defs, problem) = _store.Load(t.Slot.Number);
        if (problem != null) t.Slot.Log("Warning", problem);
        lock (t.Gate)
        {
            (t.Defs, t.Problem) = (defs, problem);
            if (t.HistoryRead) return;
            t.HistoryRead = true;
            // The limits go on where they were before OpenVP restarted.
            var past = _store.LoadHistory(t.Slot.Number);
            foreach (var f in past.Firings) t.History.AddLast(f);
            foreach (var (id, runs) in past.Runs) t.Of(id).Runs.AddRange(runs.Order().Select(x => new SteadyMark(_time, x)));
            foreach (var (id, last) in past.Last) t.Of(id).Last = new SteadyMark(_time, last);
            foreach (var g in t.History.Where(f => f.Outcome != TriggerOutcome.Skipped).GroupBy(f => f.TriggerId))
                t.Of(g.Key).Failures = past.Failures != null ? past.Failures.GetValueOrDefault(g.Key) : g.TakeWhile(f => f.Outcome == TriggerOutcome.Failed && f.Time > (defs.Find(d => d.Id == g.Key)?.Saved ?? default)).Count();
            // A run that OpenVP didn't outlive counts as a failure: if it is what brings OpenVP down, it ends after a few times.
            foreach (var id in past.Open)
                if (defs.Find(d => d.Id == id) is { } d)
                {
                    t.Of(id).Failures = (past.Failures?.GetValueOrDefault(id) ?? t.Of(id).Failures) + 1;
                    t.History.AddFirst(new TriggerFiring(t.Of(id).Runs.LastOrDefault()?.When ?? _clock(), id, d.Name, "It had begun", TriggerOutcome.Failed, ["OpenVP stopped while it was running, so nobody knows how far it came."]));
                }
        }
    }

    // ------------------------------------------------------------------ reading and changing

    public IReadOnlyList<TriggerView> List(int slot)
    {
        var t = Of(slot);
        List<TriggerDef> defs;
        lock (t.Gate) defs = t.Defs.ToList();
        return defs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => View(t, d)).ToList();
    }

    public TriggerView? Get(int slot, string? id) { var t = Of(slot); return Find(t, id) is { } d ? View(t, d) : null; }

    /// <summary>What happened, newest first.</summary>
    public IReadOnlyList<TriggerFiring> History(int slot) { var t = Of(slot); lock (t.Gate) return t.History.ToList(); }

    /// <summary>What was wrong with the slot's file, or null.</summary>
    public string? LoadProblem(int slot) => Of(slot).Problem;

    private static TriggerDef? Find(SlotTriggers t, string? id) { lock (t.Gate) return t.Defs.Find(d => d.Id == id); }

    private TriggerView View(SlotTriggers t, TriggerDef d)
    {
        var (problem, acts) = Check(t, d);
        var now = _clock();
        lock (t.Gate)
        {
            var l = t.States.GetValueOrDefault(d.Id);
            var state = l?.Busy == true ? "running" : !d.Enabled ? "off" : d.Expires <= now ? "expired" : l?.Wait != null ? "waiting" : "on";
            return new TriggerView(d, state, problem, acts, l?.Last?.When, l?.Runs.Count(r => r.Age < TimeSpan.FromHours(1)) ?? 0, l?.Failures ?? 0);
        }
    }

    private (string? Problem, bool Acts) Check(SlotTriggers t, TriggerDef d)
    {
        string? problem = null;
        var acts = false;
        if (d.When.FromAlerts && _alerts == null) problem = "Alerts are switched off in OpenVP's settings, so this never happens.";
        foreach (var a in d.Then)
            switch (a.Type)
            {
                case TriggerAction.Script:
                    try { acts = Approved(t.Slot.Number, a).Acts; }
                    catch (InvalidOperationException e) { problem ??= e.Message; acts = true; }
                    break;
                case TriggerAction.Flight when _flight?.Settings(t.Slot.Number).Enabled != true: problem ??= "The flight recorder is off for this slot, so there is nothing to capture."; break;
            }
        if (problem == null && d.When.Type == TriggerEvent.Expression && t.Listening?.Watches.Status().FirstOrDefault(w => w.Id == d.Id) is { Unknown: { Count: > 0 } unknown })
            problem = $"The program hasn't shown a signal called {string.Join(", ", unknown.Take(5))} so far. Check the name.";
        return (problem, acts);
    }

    /// <summary>The script, if it is still the one that was allowed.</summary>
    private Script Approved(int slot, TriggerAction a)
    {
        var saved = _scripts.Get(slot, a.ScriptId) ?? throw new InvalidOperationException("Its script was deleted.");
        if (saved.Latest.Version != a.ScriptVersion) throw new InvalidOperationException($"Its script “{saved.Name}” was changed after the trigger was saved. Look at the script, then save the trigger again.");
        try { return Script.Parse(saved.Latest.Source); }
        catch (ScriptFormatException) { throw new InvalidOperationException($"Its script “{saved.Name}” has mistakes in it."); }
    }

    /// <summary>
    /// Adds a trigger (no id) or changes one; null when there is none with that id. Whoever saves it must be allowed to do everything it does, and that is what its runs may do.
    /// Throws <see cref="ArgumentException"/> for a mistake and <see cref="TriggerNotAllowedException"/> when a permission is missing.
    /// </summary>
    /// <param name="person">Whether <see cref="Security.PersonOnly"/> says so. A program or an assistant can't switch on a trigger that changes something in the room.</param>
    public TriggerView? Save(int slot, string? id, TriggerInput input, Func<Perm, bool> allows, string by, bool person, Author? author = null)
    {
        var t = Of(slot);
        TriggerDef? d;
        lock (t.Work)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var old = id == null ? null : Find(t, id);
            if (id != null && old == null) return null;
            if (!allows(Perm.Schedule)) throw new TriggerNotAllowedException(Perm.Schedule);
            if (old == null && t.Defs.Count >= TriggerRules.MaxPerSlot) throw new ArgumentException($"At most {TriggerRules.MaxPerSlot} triggers per slot.");
            var now = _clock();
            if (old != null && input.OnlyOff) d = old with { Enabled = false, OffReason = null }; // always works, whatever became of the script
            else
            {
                d = TriggerRules.Apply(old ?? new TriggerDef { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant() }, input, now);
                if (d.Enabled && d.When.FromAlerts && _alerts == null) throw new ArgumentException("Alerts are switched off in OpenVP's settings, so this would never happen.");
                var needs = new List<Perm> { Perm.Schedule };
                var acts = false;
                var then = new List<TriggerAction>();
                foreach (var a in d.Then)
                {
                    if (a.Type == TriggerAction.Flight) needs.Add(Perm.Debug);
                    if (a.Type == TriggerAction.Snapshot) needs.Add(Perm.Snapshot);
                    if (a.Type != TriggerAction.Script) { then.Add(a); continue; }
                    var saved = _scripts.Get(slot, a.ScriptId) ?? throw new ArgumentException("There is no such script in this slot.");
                    Script script;
                    try { script = Script.Parse(saved.Latest.Source); } catch (ScriptFormatException e) { throw new ArgumentException($"The script “{saved.Name}” has mistakes in it: {e.Message}"); }
                    if (script.Acts && script.Live == null)
                        throw new ArgumentException($"The script “{saved.Name}” changes things in the room and nobody may be watching, so it needs a \"live\" block with its limits (docs/scripts.md).");
                    needs.AddRange(script.Needs);
                    acts |= script.Acts;
                    then.Add(a with { ScriptVersion = saved.Latest.Version });
                }
                foreach (var p in needs) if (!allows(p)) throw new TriggerNotAllowedException(p);
                if (!person && acts && d.Enabled)
                    throw new ArgumentException("This trigger's script changes things in the room while nobody may be watching, so only a person can switch it on, in the console (Scripts tab). Save it with \"enabled\": false and ask them to look at it.");
                d = d with { Then = then, Allowed = needs.Distinct().Select(p => p.ToString()).ToList(), By = by, Author = author, Saved = now, OffReason = null };
            }
            Change(t, old, d);
            bool failed;
            lock (t.Gate) { failed = d.Enabled && t.States.GetValueOrDefault(d.Id)?.Failures > 0; if (failed) t.Of(d.Id).Failures = 0; }
            if (failed) SaveHistory(t);
        }
        return View(t, d);
    }

    public bool Delete(int slot, string? id)
    {
        var t = Of(slot);
        lock (t.Work)
        {
            if (Find(t, id) is not { } old) return false;
            Change(t, old, null);
        }
        return true;
    }

    /// <summary>The triggers that are on, and for whom.</summary>
    public IReadOnlyList<(int Slot, TriggerDef Trigger)> AllOn() => _slots.SelectMany(t => { lock (t.Gate) return t.Defs.Where(On).Select(d => (t.Slot.Number, d)).ToList(); }).ToList();

    // Why whoever saved it may not do any more what it does, or null.
    private string? Gone(SlotTriggers t, TriggerDef d) => _authors?.WhyNot(d.Author, t.Slot.Number, d.Allowed.Select(p => Enum.TryParse<Perm>(p, out var x) ? x : Perm.Admin));

    /// <summary>Switches off what runs for somebody who may not do it any more. Call it when accounts have changed; before a run it is asked anyway.</summary>
    public void CheckAuthors() { foreach (var (n, d) in AllOn()) if (Gone(Of(n), d) is { } why) SwitchOff(Of(n), d, why, person: true); }

    /// <summary>
    /// Reads a slot's triggers again after an import replaced its files. Those that run a script are switched off: the script may be another one now, and nobody here
    /// has said that it may run in this room by itself.
    /// </summary>
    public void Imported(int slot)
    {
        var t = Of(slot);
        bool switchedOff;
        lock (t.Work)
        {
            Read(t);
            var off = t.Defs.Where(d => d.Enabled && d.Then.Any(a => a.Type == TriggerAction.Script)).ToList();
            switchedOff = off.Count > 0;
            if (switchedOff)
            {
                var defs = t.Defs.Select(d => off.Contains(d) ? d with { Enabled = false, OffReason = "The slot was imported. Look at the trigger and its script, then switch it on." } : d).ToList();
                try { _store.Save(slot, defs); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { t.Slot.Log("Warning", $"Couldn't save the slot's triggers: {e.Message}"); }
                lock (t.Gate) t.Defs = defs;
            }
            Arm(t);
        }
        _runner.Recheck(slot);
        if (switchedOff) Note(slot, "trigger.off", $"Triggers of slot {slot} that run a script are off after the import, until someone switches them on");
    }

    // With t.Work held. On disk first: what can't be saved isn't changed.
    private void Change(SlotTriggers t, TriggerDef? old, TriggerDef? now)
    {
        List<TriggerDef> defs;
        lock (t.Gate) defs = t.Defs.Where(d => d.Id != old?.Id).Concat(now == null ? [] : [now]).ToList();
        _store.Save(t.Slot.Number, defs);
        lock (t.Gate)
        {
            t.Defs = defs;
            if (old != null && t.States.TryGetValue(old.Id, out var l)) { l.Wait = null; if (now == null && !l.Busy) t.States.Remove(old.Id); }
        }
        Arm(t);
        _runner.Recheck(t.Slot.Number); // its script stops
    }

    // ------------------------------------------------------------------ listening

    private bool On(TriggerDef d) => d.Enabled && !(d.Expires <= _clock());

    // Subscribes to what the triggers that are on need, and to nothing else.
    private void Arm(SlotTriggers t)
    {
        lock (t.Work)
        {
            List<TriggerDef> on;
            lock (t.Gate) on = _disposed ? [] : t.Defs.Where(On).ToList();
            bool Any(string type) => on.Any(d => d.When.Type == type);
            if (t.Exceptions != Any(TriggerEvent.Exception)) { if (t.Exceptions = !t.Exceptions) t.Slot.Exceptions.Added += OnException; else t.Slot.Exceptions.Added -= OnException; }
            if (t.Crashes != Any(TriggerEvent.Crash)) { if (t.Crashes = !t.Crashes) t.Slot.Faulted += OnCrash; else t.Slot.Faulted -= OnCrash; }
            var watched = on.Where(d => d.When.Type == TriggerEvent.Expression).ToList();
            if (t.Following != watched.Count > 0) { if (t.Following = !t.Following) t.Slot.StateChanged += OnState; else t.Slot.StateChanged -= OnState; }
            t.Listening?.Dispose();
            t.Listening = watched.Count > 0 && t.Slot.State == SlotState.Running
                ? new Listener(t.Slot, watched, _clock, id => { if (Find(t, id) is { } d) Happen(t, d, $"{d.When.Condition} became true", null); }) : null;
        }
        StartBeat();
    }

    // Not on this thread: it can be the slot's own, or hold the slot's lock.
    private void OnState(ProgramSlot slot) => Background(() => Arm(Of(slot.Number)));

    private void OnException(ProgramException e) => Each(e.Slot, d => d.When.Type == TriggerEvent.Exception && d.When.Has($"{e.Type}: {e.Message} in {e.Source}"), $"{e.Type} in {e.Source}: {e.Message}", null);

    private void OnCrash(ProgramSlot slot, string reason) => Each(slot.Number, d => d.When.Type == TriggerEvent.Crash && d.When.Has(reason), $"The program crashed: {reason}", null);

    private void OnAlert(AlertCandidate c)
    {
        if (c.Slot is { } n && _processor.IsValidSlot(n)) Each(n, d => d.When.Matches(c), $"{c.Title}. {c.Message}", c.Transient ? null : c.Key);
    }

    private void Each(int slot, Func<TriggerDef, bool> matches, string text, string? alertKey)
    {
        if (_disposed) return;
        var t = Of(slot);
        List<TriggerDef>? hit = null;
        lock (t.Gate) foreach (var d in t.Defs) if (d.Enabled && matches(d)) (hit ??= new()).Add(d);
        if (hit != null) foreach (var d in hit) Happen(t, d, text, alertKey);
    }

    // ------------------------------------------------------------------ judging

    private void Happen(SlotTriggers t, TriggerDef d, string text, string? alertKey)
    {
        if (_disposed || !On(d)) return;
        var now = _clock();
        lock (t.Gate)
        {
            if (!t.Defs.Contains(d)) return;
            var chain = t.Acting > 0 || t.ChainEnd?.Age < Settle ? t.Chain : [];
            var e = new Happened(FlightRecorder.OneLine(text), alertKey, now, chain);
            var l = t.Of(d.Id);
            if (chain.Contains(d.Id)) Skip(t, d, e, "It happened during this trigger's own script or just after it, so it was taken to be caused by it.");
            else if (d.DebounceSeconds == 0) Decide(t, d, l, e);
            else if (l.Wait is { } w && d.When.Type != TriggerEvent.Expression) w.Count++;
            else l.Wait = new Pending { Event = e, Since = new SteadyMark(_time) }; // an expression that came true again starts over
        }
        StartBeat();
    }

    // With the gate held.
    private void Decide(SlotTriggers t, TriggerDef d, Live l, Happened e)
    {
        l.Runs.RemoveAll(r => r.Age >= TimeSpan.FromHours(1));
        if (l.Busy) Skip(t, d, e, "It was still busy with the time before.");
        else if (l.Last?.Age < TimeSpan.FromSeconds(d.CooldownSeconds)) Skip(t, d, e, $"It ran less than {d.CooldownSeconds} seconds ago.");
        else if (l.Runs.Count >= d.MaxPerHour) Skip(t, d, e, $"It ran {l.Runs.Count} times in the last hour, which is its limit.");
        else
        {
            l.Busy = true;
            l.Runs.Add(new SteadyMark(_time));
            Background(() => Run(t, d, l, e));
        }
    }

    private void Skip(SlotTriggers t, TriggerDef d, Happened e, string why) => Remember(t, new TriggerFiring(e.At, d.Id, d.Name, e.Text, TriggerOutcome.Skipped, [why]));

    // With the gate held. The same thing over and over is one entry, so it doesn't push out the rest.
    private void Remember(SlotTriggers t, TriggerFiring f)
    {
        if (f.Outcome == TriggerOutcome.Skipped && t.History.FirstOrDefault(x => x.TriggerId == f.TriggerId) is { Outcome: TriggerOutcome.Skipped } same && same.Results.SequenceEqual(f.Results))
        {
            t.History.Find(same)!.Value = same with { Count = same.Count + 1, Last = f.Time, Event = f.Event };
            return; // saved with the next real entry
        }
        t.History.AddFirst(f);
        while (t.History.Count > TriggerRules.MaxHistory) t.History.RemoveLast();
        if (f.Outcome == TriggerOutcome.Skipped) Background(() => SaveHistory(t));
    }

    // False when it isn't on disk.
    private bool SaveHistory(SlotTriggers t, bool closing = false)
    {
        lock (t.Work)
        {
            if (_disposed && !closing) return false;
            TriggerStore.Record all;
            lock (t.Gate)
                all = new(t.History.ToList(), t.States.Where(s => s.Value.Runs.Count > 0).ToDictionary(s => s.Key, s => s.Value.Runs.Where(r => r.Age < TimeSpan.FromHours(1)).Select(r => r.When).ToList()),
                    t.States.Where(s => s.Value.Last != null).ToDictionary(s => s.Key, s => s.Value.Last!.When),
                    t.States.Where(s => s.Value.Failures > 0).ToDictionary(s => s.Key, s => s.Value.Failures), closing ? [] : t.Open.ToList());
            try { _store.SaveHistory(t.Slot.Number, all); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; /* it stays in memory */ }
        }
    }

    /// <summary>What goes by the clock: waits that are over, "for 2s" in expressions, and end dates. Runs by itself while there is any of it.</summary>
    public void Tick()
    {
        if (_disposed) return;
        var now = _clock();
        foreach (var t in _slots)
        {
            t.Listening?.Watches.Tick(now);
            List<TriggerDef> defs;
            List<(TriggerDef Def, string? AlertKey)> due;
            lock (t.Gate) (defs, due) = (t.Defs, t.Defs.Where(d => Over(d, t.States.GetValueOrDefault(d.Id))).Select(d => (d, t.States[d.Id].Wait!.Event.AlertKey)).ToList());
            foreach (var (d, key) in due)
            {
                var lasts = d.When.Type == TriggerEvent.Expression ? t.Listening?.IsTrue(d.Id) == true : key == null || _alerts?.IsActive(key) == true;
                lock (t.Gate)
                {
                    var l = t.Of(d.Id);
                    if (l.Wait is not { } w || !Over(d, l)) continue;
                    l.Wait = null;
                    if (!On(d) || !t.Defs.Contains(d)) continue;
                    var e = w.Count > 1 ? w.Event with { Text = $"{w.Event.Text} ({w.Count} times)" } : w.Event;
                    if (lasts) Decide(t, d, l, e); else Skip(t, d, e, $"It was over within {d.DebounceSeconds} seconds.");
                }
            }
            if (t.Listening != null && defs.Any(d => d.Enabled && d.When.Type == TriggerEvent.Expression && !On(d) && t.Listening.Watches.Definitions.Any(w => w.Id == d.Id))) Arm(t); // one has expired: stop following its signals
        }
        if (!Beats()) { Interlocked.Exchange(ref _beating, 0); _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); if (Beats()) StartBeat(); }
    }

    private static bool Over(TriggerDef d, Live? l) => l?.Wait?.Since.Age >= TimeSpan.FromSeconds(d.DebounceSeconds);

    private bool Beats() => !_disposed && _slots.Any(t => { lock (t.Gate) return t.Listening != null || t.States.Values.Any(l => l.Wait != null); });

    private void StartBeat()
    {
        if (_timer == null || !Beats() || Interlocked.Exchange(ref _beating, 1) == 1) return;
        try { _timer.Change(Beat, Beat); } catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ acting

    // On a thread of its own, and for nobody: not for whoever's request happened to cause the event.
    private static void Background(Action work) => Background(() => { work(); return Task.CompletedTask; });
    private static void Background(Func<Task> work)
    {
        if (ExecutionContext.IsFlowSuppressed()) _ = Task.Run(work);
        else using (ExecutionContext.SuppressFlow()) _ = Task.Run(work);
    }

    private async Task Run(SlotTriggers t, TriggerDef d, Live l, Happened e)
    {
        var results = new List<TriggerResult>();
        // Whoever it runs for has to be allowed to, now. And it is on disk that it runs before it does anything: else, if it is what brings OpenVP down, it would do so without end.
        var gone = Gone(t, d);
        var refused = gone;
        if (refused == null)
        {
            lock (t.Gate) t.Open.Add(d.Id);
            if (!SaveHistory(t)) refused = _disposed ? "OpenVP was shutting down." : "It couldn't be written down first, so nothing was done.";
        }
        if (refused != null) results.Add(new(null, refused));
        else foreach (var a in d.Then)
            try
            {
                results.Add(_disposed ? new(null, "OpenVP was shutting down.") : a.Type switch
                {
                    TriggerAction.Script => await RunScript(t, d, a, e),
                    TriggerAction.Flight => Capture(t, d, e),
                    TriggerAction.Snapshot => _snapshot == null ? new(false, "Snapshots aren't available.") : await _snapshot(t.Slot.Number, d.Name),
                    _ => WriteNote(t, d, a, e)
                });
            }
            catch (Exception x) { results.Add(new(false, $"{a.Type}: {x.Message}")); }

        var outcome = results.Any(r => r.Ok == false) ? TriggerOutcome.Failed : results.Any(r => r.Ok == true) ? TriggerOutcome.Done : TriggerOutcome.Skipped;
        var off = false;
        lock (t.Gate)
        {
            l.Busy = false;
            t.Open.Remove(d.Id);
            l.Last = new SteadyMark(_time);
            if (outcome != TriggerOutcome.Skipped) l.Failures = outcome == TriggerOutcome.Failed ? l.Failures + 1 : 0;
            off = l.Failures >= TriggerRules.MaxFailures && t.Defs.Contains(d);
            Remember(t, new TriggerFiring(e.At, d.Id, d.Name, e.Text, outcome, results.Select(r => FlightRecorder.OneLine(r.Text)).ToList()));
            if (!t.Defs.Any(x => x.Id == d.Id)) t.States.Remove(d.Id);
        }
        if (_disposed) return;
        SaveHistory(t);
        // It may have been stopped on the way for that.
        if ((gone ?? Gone(t, d)) is { } lost) { SwitchOff(t, d, lost, person: true); if (gone != null) return; }
        Note(t.Slot.Number, "trigger.run", $"The trigger “{d.Name}” in slot {t.Slot.Number} {(outcome == TriggerOutcome.Done ? "ran" : outcome == TriggerOutcome.Failed ? "failed" : "did nothing")}: {string.Join(" ", results.Select(r => FlightRecorder.OneLine(r.Text)))}");
        if (off) SwitchOff(t, d, TooManyFailures);
    }

    private static readonly string TooManyFailures = $"It failed {TriggerRules.MaxFailures} times in a row.";

    /// <param name="person">Because of whoever it ran for: then somebody is told to take it over.</param>
    private void SwitchOff(SlotTriggers t, TriggerDef d, string why, bool person = false)
    {
        lock (t.Work)
        {
            if (_disposed || Find(t, d.Id) != d) return; // someone changed it meanwhile
            var off = d with { Enabled = false, OffReason = why };
            try { Change(t, d, off); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The disk doesn't take it, but it must stop all the same.
                lock (t.Gate) t.Defs = t.Defs.Select(x => x == d ? off : x).ToList();
                Arm(t);
            }
        }
        t.Slot.Log("Warning", $"The trigger “{d.Name}” is switched off. {why}");
        if (person) _alerts?.Raise(Authors.Alert($"trigger:{t.Slot.Number}:{d.Id}", $"The trigger “{d.Name}”", why, t.Slot.Number));
        Note(t.Slot.Number, "trigger.off", $"Switched off the trigger “{d.Name}” in slot {t.Slot.Number}: {char.ToLowerInvariant(why[0])}{why[1..].TrimEnd('.')}");
    }

    private async Task<TriggerResult> RunScript(SlotTriggers t, TriggerDef d, TriggerAction a, Happened e)
    {
        var n = t.Slot.Number;
        if (t.Slot.State != SlotState.Running) return new(null, "The script wasn't run: the program isn't running.");
        Script script;
        try { script = Approved(n, a); } catch (InvalidOperationException x) { return new(false, x.Message); }
        IReadOnlyList<string> before;
        SteadyMark? until;
        if (script.Acts) lock (t.Gate) { (before, until) = (t.Chain, t.ChainEnd); t.Chain = [.. e.Chain, d.Id]; t.Acting++; }
        else (before, until) = ([], null);
        var started = false;
        try
        {
            ScriptRun run;
            try
            {
                run = _runner.Start(script, n, new ScriptRunOptions
                {
                    Allows = p => d.Allowed.Contains(p.ToString()), Who = $"Trigger “{d.Name}”", Trigger = "trigger", ScriptId = a.ScriptId, Version = a.ScriptVersion, RequireLive = true,
                    Vars = script.Vars.ContainsKey("event") ? new Dictionary<string, ScriptValue> { ["event"] = ScriptValue.Of(e.Text, fromRoom: true) } : null,
                    MayAct = () => _locks.Blocking(n, null) is { } held ? SlotLocks.Message(held) : _disposed || Find(t, d.Id) != d ? "The trigger was changed or switched off." : Gone(t, d)
                });
            }
            catch (InvalidOperationException x) { return new(null, $"The script wasn't run: {x.Message}"); } // locked, or another one is running
            started = true;
            await run.Completion;
            return new(run.CleanUpProblem != null ? false : run.Status switch { ScriptStatus.Done => true, ScriptStatus.Stopped => null, _ => false }, $"The script “{run.Name}” {ScriptRunner.Sentence(run)}");
        }
        finally
        {
            if (script.Acts)
                lock (t.Gate)
                {
                    t.Acting--;
                    if (started) t.ChainEnd = new SteadyMark(_time); else if (t.Acting == 0) (t.Chain, t.ChainEnd) = (before, until);
                }
        }
    }

    private TriggerResult Capture(SlotTriggers t, TriggerDef d, Happened e)
    {
        if (_flight == null) return new(false, "The flight recorder isn't available.");
        try
        {
            var r = _flight.Trigger(t.Slot.Number, e.Text, $"Trigger “{d.Name}”");
            return new(r.Accepted ? true : null, r.Accepted ? $"Took flight capture {r.Id}." : r.Message);
        }
        catch (InvalidOperationException x) { return new(false, x.Message); }
    }

    private static TriggerResult WriteNote(SlotTriggers t, TriggerDef d, TriggerAction a, Happened e)
    {
        t.Slot.Log("Notice", $"Trigger “{d.Name}”: {a.Text} ({e.Text})");
        return new(true, "Wrote the note in the log.");
    }

    private void Note(int slot, string action, string text) { try { Noted?.Invoke(slot, action, text); } catch (Exception) { /* a listener can't stop a trigger */ } }

    /// <summary>Stops listening. Dispose it before the script runner, which ends the scripts.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_alerts != null) _alerts.Raised -= OnAlert;
        _timer?.Dispose();
        // Written as over: OpenVP ends as it should, so a run that is cut short now is no failure. And with the times as the computer's clock has them now.
        foreach (var t in _slots) { Arm(t); bool any; lock (t.Gate) any = t.States.Values.Any(l => l.Runs.Count > 0); if (any) SaveHistory(t, closing: true); }
    }
}
