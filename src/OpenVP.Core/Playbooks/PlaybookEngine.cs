using System.Security.Cryptography;
using System.Text;
using OpenVP.Core.Security;

namespace OpenVP.Core.Playbooks;

/// <summary>
/// Walks people (or OpenVP itself) through playbooks. <see cref="Start"/> opens a session at the first step; <see cref="Continue"/>, <see cref="Answer"/> and
/// <see cref="Decline"/> move it on; checks and actions run by themselves; it ends as fixed, not fixed, or escalate with a summary of what was tried.
/// <para>Every action goes through one <see cref="IPlaybookExecutor"/>, and only after this class checked, at that moment, that it is approved for the caller, that a
/// signed-in caller has the permission and the slot, and that no slot lock stops them. One action runs at a time in a slot.</para>
/// <para>Sessions are kept in memory only and are bounded in number, age and steps. A session keeps the playbook as it was when it started. With no session
/// open there is no timer and nothing runs. Safe to use from any thread; never touches a slot's thread.</para>
/// </summary>
public sealed class PlaybookEngine : IDisposable
{
    /// <summary>A signal the running program doesn't have may still come for this long (a program that just restarted), then the check can't be done.</summary>
    private static readonly TimeSpan SignalGrace = TimeSpan.FromSeconds(10);

    private const string NothingFromHere = "Nothing in the room may be changed from here.";

    private sealed class Session
    {
        public readonly object Gate = new();
        public required string Id;
        public required Playbook Playbook;
        public required PlaybookSituation Where;
        public required PlaybookActor By;
        public DateTimeOffset Started, Touched, StepSince;
        public DateTimeOffset? Ended, Deadline, TrueSince;
        public PlaybookPhase Phase;
        public PlaybookStep? Step;
        public int Seq;
        public PlaybookResult? Result;
        public string? Message, Summary, LastDone;
        public readonly List<PlaybookHistoryEntry> History = new();
        public readonly Dictionary<string, int> ActRuns = new(StringComparer.Ordinal);
        public CancellationTokenSource? Cancel;
        public volatile bool Over;
    }

    private readonly PlaybookStore _store;
    private readonly IPlaybookRoom _room;
    private readonly IPlaybookExecutor _executor;
    private readonly SlotLocks? _locks;
    private readonly PlaybookEngineOptions _o;
    private readonly Func<DateTimeOffset> _clock;
    // Never take a session's Gate while holding _gate; the other way round is fine.
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<int> _acting = new();
    private readonly Timer? _timer;
    private int _ticking;
    private bool _disposed;

    /// <summary>Has the last word on every action with nobody present. Null: only what the playbook, the slot lock and <see cref="PlaybookEngineOptions"/> say.</summary>
    public IAutomaticGuard? Guard { get; set; }

    /// <summary>How the playbooks did for such a trouble before, by their ids (docs/fix-memory.md). It only changes the order a little.</summary>
    public Func<PlaybookSituation, IReadOnlyDictionary<string, FixMemory.PlaybookPast>>? Memory { get; set; }

    /// <summary>Raised (outside the locks) when a session ends.</summary>
    public event Action<PlaybookSessionView>? Finished;
    /// <summary>Raised (outside the locks) after an action ran or was refused, for the activity feed and the audit log.</summary>
    public event Action<PlaybookSessionView, PlaybookHistoryEntry>? Acted;

    /// <param name="autoTick">False: the caller calls <see cref="Tick"/> itself (tests).</param>
    public PlaybookEngine(PlaybookStore store, IPlaybookRoom room, IPlaybookExecutor executor, SlotLocks? locks, PlaybookEngineOptions? options = null, Func<DateTimeOffset>? clock = null, bool autoTick = true)
    {
        _store = store; _room = room; _executor = executor; _locks = locks; _o = options ?? new(); _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (autoTick) _timer = new Timer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // ------------------------------------------------------------------ calls

    /// <summary>The playbooks that fit a situation, best first.</summary>
    public IReadOnlyList<PlaybookMatch> Match(PlaybookSituation where, int max = 20) => PlaybookMatcher.Match(_store.List(), where, _room, max, Memory?.Invoke(where));

    /// <summary>Whether there is such a playbook and it is turned on.</summary>
    public bool Has(string id) => _store.Get(id)?.Playbook.Enabled == true;

    /// <summary>Starts a playbook. Throws <see cref="PlaybookSessionException"/> when there is no such playbook, the caller may not use the slot, or too many are open.</summary>
    public PlaybookSessionView Start(string playbookId, PlaybookSituation where, PlaybookActor by)
    {
        var pb = _store.Get(playbookId)?.Playbook ?? throw new PlaybookSessionException(PlaybookRefusal.NotFound, $"There's no playbook \"{playbookId}\".");
        if (!pb.Enabled) throw new PlaybookSessionException(PlaybookRefusal.Invalid, $"The playbook \"{pb.Title}\" is turned off.");
        if (where.Slot < 1) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "Say which slot the room is in.");
        if (by.Who is { } who && !who.CanSlot(where.Slot)) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, $"{by.Name} may not use slot {where.Slot}.");
        var now = _clock();
        MakeWay(where.Slot, now);
        var s = new Session
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), Playbook = pb, Where = where, By = by, Started = now, Touched = now
        };
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var active = _sessions.Values.Where(x => !x.Over).ToList();
            if (active.Count >= _o.MaxActive || active.Count(x => x.Where.Slot == where.Slot) >= _o.MaxActivePerSlot)
                throw new PlaybookSessionException(PlaybookRefusal.Busy, "Too many fixes are being worked on at the moment. Finish or stop one first.");
            _sessions[s.Id] = s;
            _timer?.Change(_o.TickEvery, _o.TickEvery);
        }
        return Do(s, after => Enter(s, pb.Steps[0].Id, now, after));
    }

    public PlaybookSessionView? Get(string id) { var s = Find(id); if (s == null) return null; lock (s.Gate) return View(s); }

    /// <summary>Sessions, newest first; finished ones too unless <paramref name="activeOnly"/>.</summary>
    public IReadOnlyList<PlaybookSessionView> List(int? slot = null, bool activeOnly = false)
    {
        List<Session> all;
        lock (_gate) all = _sessions.Values.Where(s => (slot == null || s.Where.Slot == slot) && !(activeOnly && s.Over)).ToList();
        return all.Select(s => { lock (s.Gate) return View(s); }).OrderByDescending(v => v.Started).ToList();
    }

    /// <summary>The instruction was followed; or, at an action, go ahead and do it.</summary>
    public PlaybookSessionView Continue(string id, int seq, PlaybookActor by)
    {
        var s = Need(id, by);
        return Do(s, after =>
        {
            var now = At(s, seq);
            switch (s.Step)
            {
                case SayStep say when s.Phase == PlaybookPhase.Read:
                    s.Touched = now;
                    Note(s, now, "done", null, by);
                    Enter(s, say.Next, now, after);
                    break;
                case ActStep act when s.Phase == PlaybookPhase.Agree:
                    if (!BeginAct(s, act, by, now, after)) throw new PlaybookSessionException(PlaybookRefusal.Busy, "Something else is being tried in this room right now. Try again in a moment.");
                    s.Touched = now;
                    break;
                default: throw new PlaybookSessionException(PlaybookRefusal.Invalid, s.Phase == PlaybookPhase.Answer ? "This step needs one of its answers." : "This step goes on by itself.");
            }
        });
    }

    public PlaybookSessionView Answer(string id, int seq, string answerId, PlaybookActor by)
    {
        var s = Need(id, by);
        return Do(s, after =>
        {
            var now = At(s, seq);
            if (s.Step is not AskStep ask || s.Phase != PlaybookPhase.Answer) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "This step isn't a question.");
            var a = ask.Answers.FirstOrDefault(x => x.Id == answerId)
                ?? throw new PlaybookSessionException(PlaybookRefusal.Invalid, $"The question has no such answer. Answers: {string.Join(", ", ask.Answers.Select(x => x.Id))}.");
            s.Touched = now;
            Note(s, now, "answered", a.Text, by);
            Enter(s, a.Next, now, after);
        });
    }

    /// <summary>Doesn't want the action done: goes on as if it couldn't be tried.</summary>
    public PlaybookSessionView Decline(string id, int seq, PlaybookActor by)
    {
        var s = Need(id, by);
        return Do(s, after =>
        {
            var now = At(s, seq);
            if (s.Step is not ActStep act || s.Phase != PlaybookPhase.Agree) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "There's no action to decline at this step.");
            s.Touched = now;
            Note(s, now, "declined", null, by);
            Enter(s, act.OnUnavailable ?? act.OnFail, now, after);
        });
    }

    /// <summary>Ends a session early, as not fixed. An action that is running is cancelled where it can be (a held button is let go; a restart finishes).</summary>
    public PlaybookSessionView Stop(string id, PlaybookActor by)
    {
        var s = Need(id, by, stopping: true);
        return Do(s, after => { if (!s.Over) End(s, PlaybookResult.NotFixed, $"Stopped by {by.Name}.", _clock(), after); });
    }

    private Session? Find(string? id) { if (id == null) return null; lock (_gate) return _sessions.GetValueOrDefault(id); }

    private Session Need(string id, PlaybookActor by, bool stopping = false)
    {
        var s = Find(id) ?? throw new PlaybookSessionException(PlaybookRefusal.NotFound, "This fix isn't open any more. Start it again.");
        if (by.Who is { } who && !who.CanSlot(s.Where.Slot)) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, $"{by.Name} may not use slot {s.Where.Slot}.");
        var automatic = s.By.Caller == PlaybookCaller.Automatic;
        if (stopping && automatic && by.Caller is PlaybookCaller.Technician or PlaybookCaller.Programmer) return s;
        if (automatic != (by.Caller == PlaybookCaller.Automatic)) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, automatic ? "OpenVP is running this by itself. A technician can stop it." : "A person is working through this one.");
        if (by.Caller < s.By.Caller) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, $"This was started for a {s.By.Caller.ToString().ToLowerInvariant()}.");
        return s;
    }

    /// <summary>The caller is looking at the step the session is at.</summary>
    private DateTimeOffset At(Session s, int seq)
    {
        if (s.Over) throw new PlaybookSessionException(PlaybookRefusal.Stale, "This fix is already finished.");
        if (s.Seq != seq) throw new PlaybookSessionException(PlaybookRefusal.Stale, "This step was already done. Look at the step it is at now.");
        return _clock();
    }

    /// <summary>Runs a change under the session's lock, then what it asked to be done afterwards (events, starting an action), and returns the session as it is then.</summary>
    private PlaybookSessionView Do(Session s, Action<List<Action>> change)
    {
        var after = new List<Action>();
        try { lock (s.Gate) change(after); }
        finally { foreach (var a in after) a(); }
        lock (s.Gate) return View(s);
    }

    // ------------------------------------------------------------------ steps (all under the session's Gate)

    private static void Note(Session s, DateTimeOffset now, string outcome, string? detail, PlaybookActor by) =>
        s.History.Add(new PlaybookHistoryEntry(now, s.Step!.Id, s.Step.Kind, s.Step.Text, outcome, Cut(detail, 500), by.Name));

    /// <summary>Goes to a step, and straight on through every step that needs no waiting.</summary>
    private void Enter(Session s, string? id, DateTimeOffset now, List<Action> after)
    {
        while (true)
        {
            var step = s.Playbook.Step(id)!; // the validator made sure of it
            s.Step = step;
            s.StepSince = now;
            s.Deadline = s.TrueSince = null;
            s.Seq++;
            if (step is EndStep end) { End(s, end.Result, end.Text, now, after); return; }
            if (s.Seq > _o.MaxStepsTaken) { End(s, PlaybookResult.Escalate, "It kept going round without fixing it.", now, after); return; }
            switch (step)
            {
                case SayStep say:
                    if (s.By.IsAudience(say.Audience)) { s.Phase = PlaybookPhase.Read; return; }
                    if ((id = NotForThem(s, say.Audience, say.IfNotAudience, now, after)) == null) return;
                    break;
                case AskStep ask:
                    if (s.By.IsAudience(ask.Audience))
                    {
                        s.Phase = PlaybookPhase.Answer;
                        if (ask.TimeoutSeconds is { } t) s.Deadline = now.AddSeconds(t);
                        return;
                    }
                    if ((id = NotForThem(s, ask.Audience, ask.IfNotAudience, now, after)) == null) return;
                    break;
                case CheckStep check:
                    s.Phase = PlaybookPhase.Check;
                    s.Deadline = now.AddSeconds(check.WithinSeconds);
                    if ((id = Look(s, check, now)) == null) return;
                    break;
                case ActStep act:
                    if (s.By.ReadOnly) Note(s, now, "unavailable", NothingFromHere, s.By);
                    else if (_room.Control(s.Where, act.Action.Control ?? "") == null) Note(s, now, "unavailable", "This room has no such control.", s.By);
                    else if (WhyNot(s, act, s.By) is { } why) Refuse(s, why, now, s.By, after);
                    else if (s.By.DryRun)
                    {
                        if (Guard?.Begin(s.Where, act) is { } no) { Refuse(s, no, now, s.By, after); id = act.OnUnavailable ?? act.OnFail; break; }
                        // Goes on as if it had been done. The checks that follow are real, so this shows how far it would have gone.
                        s.ActRuns[act.Id] = s.ActRuns.GetValueOrDefault(act.Id) + 1;
                        Note(s, now, "dry-run", "It would have been done.", s.By);
                        RaiseActed(s, after);
                        id = act.OnPass;
                        break;
                    }
                    else
                    {
                        s.Phase = PlaybookPhase.Agree;
                        if (s.By.Caller == PlaybookCaller.Automatic) BeginAct(s, act, s.By, now, after); // else Tick tries again
                        return;
                    }
                    id = act.OnUnavailable ?? act.OnFail;
                    break;
            }
        }
    }

    private string? NotForThem(Session s, PlaybookAudience audience, string? otherwise, DateTimeOffset now, List<Action> after)
    {
        Note(s, now, "skipped", $"It is for a {Playbook.Name(audience)}.", s.By);
        if (otherwise == null) End(s, PlaybookResult.Escalate, $"The next step needs a {(s.By.Caller == PlaybookCaller.Automatic && audience == PlaybookAudience.User ? "person in the room" : Playbook.Name(audience))}.", now, after);
        return otherwise;
    }

    /// <summary>Looks at a check's condition once. Returns the step to go to, or null to keep waiting.</summary>
    private string? Look(Session s, CheckStep check, DateTimeOffset now)
    {
        PlaybookReading r;
        try { r = _room.Read(s.Where, check.Condition.Signals); }
        catch (Exception) { r = new(new Dictionary<string, object>(), [], false); }
        var late = now >= s.Deadline;
        var took = $"within {check.WithinSeconds} s";
        switch (PlaybookMatcher.Test(check.Condition, r))
        {
            case true:
                s.TrueSince ??= now;
                if ((now - s.TrueSince.Value).TotalMilliseconds >= check.Condition.ForMs) { Note(s, now, "passed", check.Condition.Text, s.By); return check.OnPass; }
                break;
            case false:
                s.TrueSince = null;
                break;
            default:
                s.TrueSince = null;
                if (r.Missing.Count == 0 && !late && !(r.Running && !r.MayCome && now - s.StepSince >= SignalGrace)) return null;
                Note(s, now, "unavailable", r.Missing.Count > 0 ? "This room can't tell: " + string.Join(", ", r.Missing) : !r.Running ? "The program isn't running."
                    : "The program has no signal " + string.Join(", ", check.Condition.Signals.Where(x => !r.Values.ContainsKey(x))) + ".", s.By);
                return check.OnUnavailable ?? check.OnFail;
        }
        if (!late) return null;
        Note(s, now, "failed", check.WithinSeconds == 0 ? $"Not true: {check.Condition.Text}" : $"Didn't become true {took}: {check.Condition.Text}", s.By);
        return check.OnFail;
    }

    /// <summary>What stops this caller from doing this action now, or null.</summary>
    private string? WhyNot(Session s, ActStep act, PlaybookActor by)
    {
        if (!by.IsApproved(act.ApprovedFor)) return $"It isn't approved for {(by.Caller == PlaybookCaller.Automatic ? "automatic use" : "a " + by.Caller.ToString().ToLowerInvariant())}.";
        if (s.ActRuns.GetValueOrDefault(act.Id) >= _o.MaxRunsPerAct) return $"It was already done {_o.MaxRunsPerAct} times.";
        if (by.Caller == PlaybookCaller.Automatic && Guard?.WhyNot(s.Where, act) is { } guarded) return guarded;
        return WhyNotAct(s.Where.Slot, act.Action.Do, by);
    }

    /// <summary>What stops someone from doing something in a slot now, whichever playbook or fix it belongs to: the permission, the slot, or its lock. Null when nothing does.</summary>
    /// <param name="action">A <see cref="PlaybookAction"/> kind: press, set, show, restart, reconnect or power-cycle.</param>
    public string? WhyNotAct(int slot, string action, PlaybookActor by)
    {
        if (by.ReadOnly) return NothingFromHere;
        if (by.Assistant && action == PlaybookAction.PowerCycle) return "An assistant can't switch a device's power. A person does that in the console.";
        if (by.Who is { } who)
        {
            var need = action is PlaybookAction.Restart or PlaybookAction.PowerCycle or PlaybookAction.Reconnect ? Perm.Operate : Perm.Signal;
            if (!who.Has(need) || !who.CanSlot(slot)) return $"{by.Name} doesn't have the permission for it ({need} on slot {slot}).";
        }
        return _locks?.Blocking(slot, by.Caller == PlaybookCaller.Automatic ? null : by.Who) is { } l ? SlotLocks.Message(l) : null;
    }

    /// <summary>
    /// Does one action outside a session, for a fix a person just agreed to, by the same rules: permission, slot and lock are checked now, it takes its turn with
    /// the actions of sessions, and it has the same time limit. Throws <see cref="PlaybookSessionException"/> when it isn't allowed or something else is being tried.
    /// </summary>
    public async Task<PlaybookActOutcome> RunOnceAsync(PlaybookActRequest request)
    {
        if (request.By.Caller == PlaybookCaller.Automatic) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, "A person has to agree to this.");
        if (WhyNotAct(request.Slot, request.Action.Do, request.By) is { } why) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, why);
        lock (_gate) if (_disposed || !_acting.Add(request.Slot)) throw new PlaybookSessionException(PlaybookRefusal.Busy, "Something else is being tried in this room right now. Try again in a moment.");
        using var cancel = new CancellationTokenSource();
        var work = Task.Run(() => _executor.RunAsync(request, cancel.Token));
        _ = work.ContinueWith(_ => { lock (_gate) _acting.Remove(request.Slot); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try { return await work.WaitAsync(_o.ActTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { cancel.Cancel(); return new(PlaybookActStatus.Failed, $"It didn't finish within {_o.ActTimeout.TotalSeconds:0} s."); }
        catch (Exception e) { return new(PlaybookActStatus.Failed, e.Message); }
    }

    private void Refuse(Session s, string why, DateTimeOffset now, PlaybookActor by, List<Action> after)
    {
        Note(s, now, "refused", why, by);
        RaiseActed(s, after);
    }

    private void RaiseActed(Session s, List<Action> after)
    {
        if (Acted == null) return;
        var entry = s.History[^1];
        after.Add(() => { PlaybookSessionView v; lock (s.Gate) v = View(s); Raise(() => Acted?.Invoke(v, entry)); });
    }

    /// <summary>Starts the action, or goes on when it isn't allowed (any more). False when another action is running in the slot.</summary>
    private bool BeginAct(Session s, ActStep act, PlaybookActor by, DateTimeOffset now, List<Action> after)
    {
        if (WhyNot(s, act, by) is { } why)
        {
            Refuse(s, why, now, by, after);
            Enter(s, act.OnUnavailable ?? act.OnFail, now, after);
            return true;
        }
        string? control = null;
        if (act.Action.Control != null && (control = _room.Control(s.Where, act.Action.Control)) == null)
        {
            Note(s, now, "unavailable", "This room has no such control.", by);
            Enter(s, act.OnUnavailable ?? act.OnFail, now, after);
            return true;
        }
        lock (_gate) if (_disposed || !_acting.Add(s.Where.Slot)) return false;
        if (by.Caller == PlaybookCaller.Automatic && Guard?.Begin(s.Where, act) is { } no)
        {
            lock (_gate) _acting.Remove(s.Where.Slot);
            Refuse(s, no, now, by, after);
            Enter(s, act.OnUnavailable ?? act.OnFail, now, after);
            return true;
        }
        s.Phase = PlaybookPhase.Act;
        s.ActRuns[act.Id] = s.ActRuns.GetValueOrDefault(act.Id) + 1;
        var cancel = s.Cancel = new CancellationTokenSource();
        var request = new PlaybookActRequest(s.Id, s.Playbook.Id, s.Playbook.Version, act.Id, s.Where.Slot, act.Action with { Control = control }, act.Risk, by);
        after.Add(() => _ = RunActAsync(s, act, request, cancel));
        return true;
    }

    private async Task RunActAsync(Session s, ActStep act, PlaybookActRequest request, CancellationTokenSource cancel)
    {
        PlaybookActOutcome outcome;
        var limit = _executor.TimeFor(request) is { } longer && longer > _o.ActTimeout ? longer : _o.ActTimeout;
        var work = Work();
        // The slot stays taken until the action is really over, even when we stop waiting for it.
        _ = work.ContinueWith(_ => { lock (_gate) _acting.Remove(request.Slot); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            if (!work.IsCompleted) cancel.CancelAfter(limit);
            outcome = await work.WaitAsync(cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { outcome = new(PlaybookActStatus.Failed, s.Over ? "It was stopped." : $"It didn't finish within {limit.TotalSeconds:0} s."); }
        catch (Exception e) { outcome = new(PlaybookActStatus.Failed, e.Message); }
        Do(s, after =>
        {
            var now = _clock();
            var word = outcome.Status switch { PlaybookActStatus.Done => "done", PlaybookActStatus.Failed => "failed", _ => "unavailable" };
            s.Cancel = null;
            cancel.Dispose();
            if (s.Over)
            {
                // Stopped meanwhile: still say what became of the action.
                s.History.Add(new PlaybookHistoryEntry(now, act.Id, act.Kind, act.Text, word, Cut(outcome.Message, 500), request.By.Name));
                s.Summary = Summarize(s);
                RaiseActed(s, after);
                return;
            }
            Note(s, now, word, outcome.Message, request.By);
            if (outcome.Status == PlaybookActStatus.Done) s.LastDone = act.Action.Do;
            RaiseActed(s, after);
            s.Touched = now;
            Enter(s, outcome.Status switch { PlaybookActStatus.Done => act.OnPass, PlaybookActStatus.Failed => act.OnFail, _ => act.OnUnavailable ?? act.OnFail }, now, after);
        });

        async Task<PlaybookActOutcome> Work() => await _executor.RunAsync(request, cancel.Token).ConfigureAwait(false);
    }

    private void End(Session s, PlaybookResult result, string message, DateTimeOffset now, List<Action> after)
    {
        s.Phase = PlaybookPhase.Over;
        s.Result = result;
        s.Message = message;
        s.Ended = now;
        s.Deadline = null;
        s.Summary = Summarize(s);
        s.Over = true;
        var cancel = s.Cancel;
        after.Add(() =>
        {
            try { cancel?.Cancel(); } catch (ObjectDisposedException) { /* it just finished */ }
            PlaybookSessionView v;
            lock (s.Gate) v = View(s);
            lock (_gate)
                foreach (var old in _sessions.Values.Where(x => x.Over && x != s).OrderByDescending(x => x.Ended).Skip(Math.Max(0, _o.MaxFinished - 1)).ToList()) _sessions.Remove(old.Id);
            Raise(() => Finished?.Invoke(v));
        });
    }

    private static void Raise(Action a) { try { a(); } catch (Exception) { /* a listener's fault must not stop the session */ } }

    // ------------------------------------------------------------------ time

    /// <summary>Looks at waiting checks and at sessions whose time is up. Called by the engine's own timer while a session is open.</summary>
    public void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            List<Session> open;
            lock (_gate)
            {
                open = _sessions.Values.Where(s => !s.Over).ToList();
                if (open.Count == 0) { if (!_disposed) _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); return; }
            }
            foreach (var s in open)
                try { Do(s, after => Tick(s, _clock(), after)); }
                catch (Exception) when (_timer != null) { /* on a timer thread it would take the process down; the next tick tries again, and MaxAge ends it */ }
        }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    private void Tick(Session s, DateTimeOffset now, List<Action> after)
    {
        if (s.Over || s.Phase == PlaybookPhase.Act) return; // an action has its own time limit
        if (now - s.Started >= _o.MaxAge) { End(s, PlaybookResult.Escalate, "It took too long.", now, after); return; }
        switch (s.Step)
        {
            case CheckStep check:
                if (Look(s, check, now) is { } next) { s.Touched = now; Enter(s, next, now, after); }
                return;
            case AskStep { OnTimeout: { } to } when now >= s.Deadline:
                Note(s, now, "timed-out", "Nobody answered.", s.By);
                Enter(s, to, now, after);
                return;
            case ActStep act when s.By.Caller == PlaybookCaller.Automatic:
                BeginAct(s, act, s.By, now, after);
                return;
        }
        if (now - s.Touched >= _o.IdleTimeout) End(s, PlaybookResult.NotFixed, $"Nobody went on with it for {_o.IdleTimeout.TotalMinutes:0} minutes.", now, after);
    }

    /// <summary>When the slot is full, ends the session that has waited longest for a person who seems to have left.</summary>
    private void MakeWay(int slot, DateTimeOffset now)
    {
        List<Session> mine;
        lock (_gate) mine = _sessions.Values.Where(s => !s.Over && s.Where.Slot == slot).ToList();
        if (mine.Count < _o.MaxActivePerSlot) return;
        foreach (var s in mine.OrderBy(s => s.Touched))
        {
            var ended = false;
            Do(s, after =>
            {
                if (s.Over || s.Phase is not (PlaybookPhase.Read or PlaybookPhase.Answer or PlaybookPhase.Agree) || now - s.Touched < _o.MakeWayAfter) return;
                End(s, PlaybookResult.NotFixed, "Nobody went on with it, and a new one was started.", now, after);
                ended = true;
            });
            if (ended) return;
        }
    }

    // ------------------------------------------------------------------ showing

    private PlaybookSessionView View(Session s)
    {
        PlaybookStepView? step = null;
        if (s.Step is { } x)
        {
            var left = s.Deadline is { } d ? (int?)Math.Max(0, (int)Math.Ceiling((d - _clock()).TotalSeconds)) : null;
            step = new(x.Id, x.Kind, x.Text, x switch { SayStep y => y.Photo, AskStep y => y.Photo, _ => null },
                x is AskStep q ? q.Answers.Select(a => new PlaybookAnswerView(a.Id, a.Text)).ToList() : [], x is ActStep act ? Playbook.Name(act.Risk) : null, left, (x as ActStep)?.Action.Do, x is SayStep { TestPicture: true } or AskStep { TestPicture: true });
        }
        return new(s.Id, s.Playbook.Id, s.Playbook.Title, s.Playbook.Version, s.Where, s.By.Caller, s.By.Name, s.Started, s.Ended, s.Phase, s.Seq, step, s.Result, s.Message, s.Summary, s.History.ToList()) { DryRun = s.By.DryRun, ReachedEnd = s.Over && s.Step is EndStep, LastDone = s.LastDone };
    }

    /// <summary>What happened, for whoever takes over: plain text of bounded length.</summary>
    private static string Summarize(Session s)
    {
        var sb = new StringBuilder();
        sb.Append(s.Playbook.Title).Append(": ").Append(s.Result switch { PlaybookResult.Fixed => "fixed", PlaybookResult.NotFixed => "not fixed", _ => "needs someone to look at it" }).Append(".\n");
        sb.Append($"Slot {s.Where.Slot}");
        var device = string.Join(" ", new[] { s.Where.Maker, s.Where.Model, s.Where.DeviceKind, s.Where.DeviceId }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (device.Length > 0) sb.Append(", ").Append(Cut(device, 200));
        sb.Append($". Started by {s.By.Name}, {Took((s.Ended ?? s.Started) - s.Started)}.\n");
        // What this room doesn't have wasn't tried, so it says nothing about the fault.
        var lines = s.History.Where(h => h.Outcome is not ("skipped" or "unavailable")).ToList();
        sb.Append(lines.Count == 0 ? "Nothing was tried.\n" : "What was tried:\n");
        if (lines.Count > 40) sb.Append($"- ({lines.Count - 40} earlier steps left out)\n");
        foreach (var h in lines.TakeLast(40))
            sb.Append("- ").Append(Cut(h.Text.ReplaceLineEndings(" "), 160)).Append(" → ").Append(h.Outcome switch
            {
                "answered" => h.Detail,
                "done" when h.Kind == "say" => "done",
                "passed" => "yes",
                "timed-out" => "nobody answered",
                "declined" => "they didn't want this",
                "refused" => "not done: " + h.Detail,
                "failed" => (h.Kind == "check" ? "no: " : "didn't work: ") + h.Detail,
                _ => h.Detail ?? h.Outcome
            }).Append('\n');
        if (!string.IsNullOrEmpty(s.Message)) sb.Append("In the end: ").Append(s.Message);
        return sb.ToString().TrimEnd();
    }

    private static string Took(TimeSpan t) => t.TotalSeconds < 90 ? $"took {Math.Max(0, t.TotalSeconds):0} s" : $"took {t.TotalMinutes:0} minutes";

    private static string? Cut(string? s, int max) => s is { } t && t.Length > max ? t[..max] + "…" : s;

    /// <summary>Stops the timer and ends open sessions; a held button is let go.</summary>
    public void Dispose()
    {
        List<Session> open;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            open = _sessions.Values.Where(s => !s.Over).ToList();
        }
        _timer?.Dispose();
        foreach (var s in open) Do(s, after => { if (!s.Over) End(s, PlaybookResult.NotFixed, "OpenVP was stopped.", _clock(), after); });
    }
}
