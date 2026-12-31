using System.Globalization;
using System.Net.Sockets;
using OpenVP.Core.Alerts;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.Workarounds;

/// <summary>
/// Temporary workarounds (docs/run-without-it.md): stand-ins, redirects and held signals that a person switches on and that always end, at a set time, by hand, or
/// when the device itself is back. Each has an alert that stays up while it is on, and people are reminded before its time is up. They are kept in <c>data/workarounds/active.json</c>, survive a restart and a
/// program reload, and are laid over the slot's own settings, so ending one leaves nothing behind. Create it before saved programs are restored. What is allowed
/// to be asked for, and by whom, is up to the caller.
/// </summary>
public sealed class WorkaroundService : IDisposable
{
    public const int MaxPerSlot = 10, SeenBefore = 3;
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1), Longest = TimeSpan.FromDays(14), LookEvery = TimeSpan.FromSeconds(10);

    /// <summary>How long before the end people are reminded, in minutes: a day and an hour, each only when it is at most half of the whole time; ten minutes for a short one.</summary>
    internal static readonly int[] RemindBefore = [24 * 60, 60], RemindShort = [10];

    private sealed class Live(Workaround w)
    {
        public volatile Workaround W = w;
        public readonly List<Diversion> Diversions = [];
        public SignalHold? Hold;
        public readonly List<string> Failed = [];
        public volatile string? Waiting;
        // Looking for the device: written by one look at a time.
        public DateTimeOffset NextLook;
        public int Looking, Seen, Quiet;
        public bool Missed, UpAllAlong;
        public long Heard = -1;
    }

    private sealed class FileShape { public List<Workaround?>? Active { get; set; } }

    private readonly Processor _processor;
    private readonly SlotLocks? _locks;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, string?>? _busy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, int, CancellationToken, Task<bool>> _probe;
    private readonly TimeZoneInfo _zone;
    private readonly bool _autoStart;
    private readonly string _file;
    private readonly object _change = new();   // starting, ending and saving, one at a time
    private readonly CancellationTokenSource _stop = new();
    private volatile Live[] _live = [];
    private Timer? _timer;
    private int _ticking;
    private bool _disposed;

    /// <summary>Something happened by itself, for the activity feed: slot, action, text.</summary>
    public event Action<int, string, string>? Noted;

    /// <param name="busy">Why a slot shouldn't be changed under what is going on in it (a sentence), or null.</param>
    /// <param name="probe">Whether something accepts a TCP connection there. The default connects and hangs up, and sends nothing.</param>
    public WorkaroundService(Processor processor, SlotLocks? locks = null, AlertEngine? alerts = null, Func<int, string?>? busy = null, Func<DateTimeOffset>? clock = null,
        Func<string, int, CancellationToken, Task<bool>>? probe = null, TimeZoneInfo? zone = null, bool autoStart = true)
    {
        _processor = processor; _locks = locks; _alerts = alerts; _busy = busy; _autoStart = autoStart;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _probe = probe ?? Connects;
        _zone = zone ?? TimeZoneInfo.Local;
        _file = Path.Combine(processor.DataDirectory, "workarounds", "active.json");
        foreach (var s in processor.Slots) s.StateChanged += OnState;
        Load();
    }

    /// <summary>Why the saved workarounds couldn't be read, or null.</summary>
    public string? LoadError { get; private set; }
    /// <summary>Workarounds that ended while OpenVP was off, for the activity feed: slot and text.</summary>
    public IReadOnlyList<(int Slot, string Text)> EndedWhileOff { get; private set; } = [];

    // ------------------------------------------------------------------ reading

    public IReadOnlyList<WorkaroundView> List(int? slot = null) => _live.Where(l => slot == null || l.W.Slot == slot).Select(View).ToList();

    public Workaround? Get(int slot, string id) => Find(slot, id)?.W;

    private Live? Find(int slot, string id) => _live.FirstOrDefault(l => l.W.Slot == slot && l.W.Id == id);

    /// <summary>"Running without the projector until 17:00", for every workaround in the slot, or null when there is none.</summary>
    public string? Summary(int slot)
    {
        var on = _live;
        if (on.Length == 0) return null;
        var t = on.Where(l => l.W.Slot == slot).Select(l => Headline(l.W)).ToList();
        return t.Count == 0 ? null : string.Join("; ", t);
    }

    /// <summary>What someone who helps in the room has to know, or null.</summary>
    public RoomAround? Around(int slot)
    {
        var on = _live.Where(l => l.W.Slot == slot).Select(l => l.W).ToList();
        return on.Count == 0 ? null : new RoomAround(string.Join(" ", on.Select(TextOf)), on.SelectMany(w => w.Plan.HiddenSources).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private string Headline(Workaround w) => $"{w.Plan.Title.TrimEnd('.')} until {When(w.Plan.Until)}";

    private string TextOf(Workaround w)
    {
        var s = Headline(w) + ".";
        if (w.Plan.Guidance is { } g) s += $" {g.TrimEnd('.', ' ')}.";
        if (w.Plan.HiddenSources.Count > 0) s += $" Not available meanwhile: {string.Join(", ", w.Plan.HiddenSources)}.";
        return s;
    }

    private string When(DateTimeOffset t)
    {
        var local = TimeZoneInfo.ConvertTime(t, _zone);
        return local.ToString(local.Date == TimeZoneInfo.ConvertTime(_clock(), _zone).Date ? "HH:mm" : "ddd d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    private WorkaroundView View(Live l)
    {
        var w = l.W; var p = w.Plan;
        var io = _processor.Slot(w.Slot).Io;
        var does = p.Actions.Select(a => a.Do switch
        {
            WorkaroundAction.StandIn => $"The simulator “{a.Simulator!.Name}” answers on {a.Target}",
            WorkaroundAction.Redirect => $"Connections to {a.Target} go to {a.To}",
            _ => $"{a.Signal} is held at {a.Value}"
        }).Concat(p.Switched).ToList();
        var notes = new List<string>();
        var problems = l.Failed.ToList();
        if (l.Hold is { } h) problems.AddRange(h.Problems);
        foreach (var d in l.Diversions)
        {
            if (d.Kind == DeviceTarget.Com)
            {
                notes.Add(d.Simulator!.ComActive ? "The program is using the stand-in." : "The program hasn't opened the port yet.");
                continue;
            }
            var open = io.Diversions.Connections(d.Target).LastOrDefault(s => s.Closed == null && s.State == "connected");
            if (open == null) notes.Add("Waiting for the program to connect again. If it doesn't, restart the program.");
            else if (open.RedirectedTo == d.Endpoint) notes.Add(d.Simulator != null ? "The program is using the stand-in." : "The program is using the spare address.");
            else problems.Add("The program is still connected to the device itself. This kind of connection can't be sent elsewhere, or the program has to be restarted.");
        }
        if (p.Switched.Count > 0) notes.Add("Ending this leaves the room as it is. To put it back, choose Switch back under Fix a problem.");
        if (l.Waiting is { } wait) notes.Add(wait);
        if (p.EndWhenBack) notes.Add(l.UpAllAlong && !l.Missed ? "The device accepted connections all along, so OpenVP can't tell when it is repaired. End this yourself."
            : l.Seen > 0 ? "The device seems to be back. Making sure." : "Ends by itself when the device is back.");
        return new WorkaroundView(w.Id, w.Slot, p.Title, p.Device, TextOf(w), w.By, p.Why, w.Started, p.Until, p.EndWhenBack, p.Guidance, p.HiddenSources, does, notes, problems, p.Source, p.SourceId)
            { Ending = w.Reminded == null || l.Waiting != null ? null : $"It ends soon, at {When(p.Until)}. {Then(p)}" };
    }

    /// <summary>What happens at the end, and what to do about it.</summary>
    private static string Then(WorkaroundPlan p) =>
        (p.Actions.Count > 0 ? $"Then everything it changed is undone{(p.Actions.Any(a => a.Do != WorkaroundAction.Hold) ? ", and the program talks to the device itself again" : "")}. " : p.Switched.Count > 0 ? "The room stays as it is until somebody switches it back. " : "") + "If it isn't repaired by then, give it another end.";

    // ------------------------------------------------------------------ starting

    /// <summary>
    /// Switches a workaround on. Throws <see cref="ArgumentException"/> for a plan that makes no sense and <see cref="WorkaroundException"/> when it can't be now;
    /// then nothing was changed.
    /// </summary>
    /// <param name="by">Who asks, for the slot lock.</param>
    /// <param name="who">Their name, to show.</param>
    /// <param name="evenIfAnswering">Also when the device is seen to answer. It then doesn't end by itself when the device is back.</param>
    public WorkaroundView Start(int slot, WorkaroundPlan plan, Principal? by, string who, bool evenIfAnswering = false)
    {
        var s = _processor.Slot(slot);
        plan = plan.Checked();
        CheckEnd(plan.Until);
        MayChange(slot, by);
        if (plan.Target != null && Answers(s, plan.Kind!, plan.Target) is { } a)
        {
            if (!evenIfAnswering) throw new WorkaroundException(WorkaroundRefusal.Answering, $"{plan.Device} is answering. {a}");
            plan = plan with { EndWhenBack = false };
        }
        foreach (var t in plan.Actions.Where(x => x.Kind == DeviceTarget.Tcp))
            if (s.Io.Diversions.Connections(t.Target!).LastOrDefault() is { Kind: "SecureTCPClient" })
                throw new WorkaroundException(WorkaroundRefusal.Failed, "The program reaches this device over an encrypted connection, and those can't be sent elsewhere.");
        var holds = plan.Actions.Where(x => x.Do == WorkaroundAction.Hold).ToList();
        if (holds.Count > 0 && s is { State: SlotState.Running, Runtime: { } rt })
        {
            var signals = rt.GetSignals();
            if (holds.Select(x => SignalHold.Find(signals, x.Signal!, x.Value!).Problem).FirstOrDefault(p => p != null) is { } bad) throw new WorkaroundException(WorkaroundRefusal.Failed, bad);
        }

        Live l;
        lock (_change)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var here = _live.Where(x => x.W.Slot == slot).Select(x => x.W).ToList();
            if (here.FirstOrDefault(w => Overlap(w.Plan, plan)) is { } other)
                throw new WorkaroundException(WorkaroundRefusal.Taken, $"There is already a workaround for {other.Plan.Device}: {Headline(other)}. End that one first.");
            if (here.Count >= MaxPerSlot) throw new WorkaroundException(WorkaroundRefusal.Taken, $"At most {MaxPerSlot} workarounds in one slot.");
            l = new Live(new Workaround(Guid.NewGuid().ToString("N")[..8], slot, plan, who, _clock()));
            try { Divert(l, s); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Undivert(l, s); throw new WorkaroundException(WorkaroundRefusal.Failed, e.Message); }
            Live[] next = [.. _live, l];
            try { Save(next); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // One that is forgotten in a restart would leave people with a room that changed by itself.
                Undivert(l, s);
                throw new WorkaroundException(WorkaroundRefusal.Failed, $"It couldn't be saved, so it wasn't switched on: {e.Message}");
            }
            _live = next;
            l.Hold?.Apply();
            Run();
        }
        s.Log("Notice", $"Workaround on: {Headline(l.W)} ({who}){(plan.Why != null ? $": {plan.Why}" : "")}");
        Raise(l);
        return View(l);
    }

    private void CheckEnd(DateTimeOffset until)
    {
        var left = until - _clock();
        if (left < Shortest) throw new ArgumentException("The end has to be at least a minute from now.");
        if (left > Longest) throw new ArgumentException($"A workaround can last at most {Longest.TotalDays:0} days. Something that is needed longer belongs in the program or the slot's settings.");
    }

    /// <summary>Throws <see cref="WorkaroundException"/> when the slot is locked by somebody else or something is going on in it.</summary>
    internal void MayChange(int slot, Principal? by)
    {
        if (_locks?.Blocking(slot, by) is { } held) throw new WorkaroundException(WorkaroundRefusal.Locked, SlotLocks.Message(held));
        if (_busy?.Invoke(slot) is { } busy) throw new WorkaroundException(WorkaroundRefusal.Busy, busy);
    }

    /// <summary>What says that the device itself answers now, or null.</summary>
    private static string? Answers(ProgramSlot s, string kind, string target) =>
        s.Io.DeviceWatches.All.FirstOrDefault(v => DeviceTarget.Same(v.Watch.Kind, v.Watch.Target, kind, target)) is { State: DeviceWatchState.Healthy, AnsweredBy: null, MissedInARow: 0 } w
            ? w.Detail : null;

    private static bool Overlap(WorkaroundPlan a, WorkaroundPlan b) =>
        a.Device.Equals(b.Device, StringComparison.OrdinalIgnoreCase) || (a.Target != null && b.Target != null && DeviceTarget.Same(a.Kind!, a.Target, b.Kind!, b.Target))
        || a.Actions.Any(x => b.Actions.Any(x.Clashes));

    private void Divert(Live l, ProgramSlot s)
    {
        var note = l.W.Plan.Title;
        foreach (var a in l.W.Plan.Actions)
            if (a.Do == WorkaroundAction.StandIn) l.Diversions.Add(s.Io.Diversions.StandIn(a.Kind!, a.Target!, a.Simulator!, note));
            else if (a.Do == WorkaroundAction.Redirect) l.Diversions.Add(s.Io.Diversions.Redirect(a.Target!, a.To!, note));
        var holds = l.W.Plan.Actions.Where(a => a.Do == WorkaroundAction.Hold).Select(a => (a.Signal!, a.Value!)).ToList();
        if (holds.Count > 0) l.Hold = new SignalHold(s, holds, _clock);
    }

    private static void Undivert(Live l, ProgramSlot s)
    {
        l.Hold?.Release();
        foreach (var d in l.Diversions) s.Io.Diversions.Remove(d);
    }

    /// <summary>Gives a workaround another end. Null when it isn't on.</summary>
    /// <param name="longest">The furthest from now it may be, when there is a limit below <see cref="Longest"/>.</param>
    public WorkaroundView? Extend(int slot, string id, DateTimeOffset until, Principal? by, string who, TimeSpan? longest = null)
    {
        CheckEnd(until);
        if (longest is { } max && until - _clock() > max) throw new ArgumentException($"This one was approved for at most {max.TotalHours:0.#} hours at a time.");
        if (_locks?.Blocking(slot, by) is { } held) throw new WorkaroundException(WorkaroundRefusal.Locked, SlotLocks.Message(held));
        Live? l;
        lock (_change)
        {
            if ((l = Find(slot, id)) == null) return null;
            var was = l.W;
            l.W = was with { Plan = was.Plan with { Until = until }, EndSet = _clock(), Reminded = null };
            try { Save(_live); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { l.W = was; throw new WorkaroundException(WorkaroundRefusal.Failed, $"The new end couldn't be saved: {e.Message}"); }
            l.Waiting = null;
        }
        _processor.Slot(slot).Log("Notice", $"Workaround: {Headline(l.W)} now ({who})");
        Raise(l);
        return View(l);
    }

    // ------------------------------------------------------------------ ending

    /// <summary>Ends a workaround and undoes all of it. False when it isn't on (any more).</summary>
    public bool End(int slot, string id, Principal? by, string who)
    {
        _processor.Slot(slot);
        if (Find(slot, id) is not { } l) return false;
        MayChange(slot, by);
        return Finish(l, $"{who} ended it.");
    }

    private bool Finish(Live l, string why)
    {
        var s = _processor.Slot(l.W.Slot);
        string? unsaved = null;
        lock (_change)
        {
            if (_disposed || !_live.Contains(l)) return false;
            var next = _live.Where(x => x != l).ToArray();
            // Undone in any case: a full disk must not keep a room on a workaround.
            try { Save(next); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unsaved = e.Message; }
            _live = next;
            Undivert(l, s);
            if (next.Length == 0) { _timer?.Dispose(); _timer = null; }
        }
        s.Log("Notice", $"Workaround over: {l.W.Plan.Title}. {why}");
        if (unsaved != null) s.Log("Warning", $"The end of a workaround couldn't be saved, so it may come back when OpenVP restarts: {unsaved}");
        _alerts?.Resolve(KeyOf(l.W), $"The workaround is over: {why}");
        return true;
    }

    // ------------------------------------------------------------------ the alert

    /// <summary>The alert of one workaround.</summary>
    public static string KeyOf(Workaround w) => $"{AlertKinds.Workaround}:{w.Slot}:{w.Id}";

    private void Raise(Live l)
    {
        if (_alerts == null) return;
        var name = _processor.Slot(l.W.Slot).Name;
        _alerts.Raise(new AlertCandidate(AlertKinds.Workaround, KeyOf(l.W), AlertSeverity.Warning, $"Slot {l.W.Slot}{(string.IsNullOrWhiteSpace(name) ? "" : $" ({name})")}: {Headline(l.W)}",
            $"{l.W.By} switched it on{(l.W.Plan.Why is { } y ? $": {y.TrimEnd('.')}" : "")}. {l.W.Plan.Device} still needs attention.", l.W.Slot, false, [new("Device", l.W.Plan.Device), new("Until", When(l.W.Plan.Until))]));
        // It may have ended between being switched on and this.
        if (!_live.Contains(l)) _alerts.Resolve(KeyOf(l.W), "The workaround is over.");
    }

    // ------------------------------------------------------------------ by itself

    private void Run()
    {
        if (!_autoStart || _timer != null || _live.Length == 0 || _disposed) return;
        // The timer belongs to nobody: what it does must not be written down as the caller's doing.
        var flow = ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow();
        try { _timer = new Timer(_ => Tick(), null, 2000, 2000); }
        finally { flow?.Undo(); }
    }

    /// <summary>Ends what is over and looks for devices that are back. The timer does this while there is a workaround.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            foreach (var l in _live)
            {
                var now = _clock();
                if (_alerts?.IsActive(KeyOf(l.W)) == false) Raise(l);
                Remind(l, now);
                if (l.W.Plan.Until <= now) Over(l, "its time was up.");
                else if (l.W.Plan.EndWhenBack && l.Seen >= SeenBefore) Over(l, "the device is back.");
                else if (l.W.Plan.EndWhenBack && now >= l.NextLook && Interlocked.Exchange(ref l.Looking, 1) == 0)
                {
                    l.NextLook = now + LookEvery;
                    _ = Look(l);
                }
            }
        }
        catch (Exception e) { Console.WriteLine($"Workarounds: {e.Message}"); }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    /// <summary>Reminds people when the end is near. A one-off alert each time, so that an acknowledged "is running with a workaround" doesn't keep it quiet.</summary>
    private void Remind(Live l, DateTimeOffset now)
    {
        Workaround w;
        int before;
        lock (_change)
        {
            w = l.W;
            var left = w.Plan.Until - now;
            if (left <= TimeSpan.Zero || !_live.Contains(l)) return;
            var whole = w.Plan.Until - (w.EndSet ?? w.Started);
            var fits = RemindBefore.Where(m => TimeSpan.FromMinutes(m) * 2 <= whole).ToArray();
            if (fits.Length == 0) fits = RemindShort.Where(m => TimeSpan.FromMinutes(m) * 2 <= whole).ToArray();
            // After a long time off only the nearest counts.
            before = fits.Where(m => left <= TimeSpan.FromMinutes(m)).DefaultIfEmpty(0).Min();
            if (before == 0 || w.Reminded <= before) return;
            w = l.W = w with { Reminded = before };
            // Not saved: at worst the same reminder comes again after a restart.
            try { Save(_live); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var text = $"{Headline(w)}. {Then(w.Plan)}";
        Noted?.Invoke(w.Slot, "workaround.remind", $"Ends soon in slot {w.Slot}: {text}");
        var name = _processor.Slot(w.Slot).Name;
        _alerts?.Raise(new AlertCandidate(AlertKinds.Workaround, $"{KeyOf(w)}:ends:{w.Plan.Until.ToUnixTimeSeconds()}:{before}", AlertSeverity.Warning,
            $"Slot {w.Slot}{(string.IsNullOrWhiteSpace(name) ? "" : $" ({name})")}: a workaround ends soon", $"{text} {w.By} switched it on{(w.Plan.Why is { } y ? $": {y.TrimEnd('.')}" : "")}.",
            w.Slot, true, [new("Device", w.Plan.Device), new("Ends", When(w.Plan.Until))]));
    }

    /// <summary>Ends one by itself, but not under a lock ("live event, don't touch") or a check.</summary>
    private void Over(Live l, string why)
    {
        var n = l.W.Slot;
        var wait = _locks?.Blocking(n, null) != null ? "until the slot is unlocked" : _busy?.Invoke(n) != null ? "until what is running in the slot is done" : null;
        if (wait != null)
        {
            var text = $"It would end now, because {why.TrimEnd('.')}, but it stays on {wait}.";
            if (l.Waiting != text) { l.Waiting = text; Noted?.Invoke(n, "workaround.wait", $"{l.W.Plan.Title}: {text}"); }
            return;
        }
        if (Finish(l, char.ToUpperInvariant(why[0]) + why[1..])) Noted?.Invoke(n, "workaround.end", $"{l.W.Plan.Title} ended in slot {n}: {why}");
    }

    private async Task Look(Live l)
    {
        try
        {
            var p = l.W.Plan;
            var io = _processor.Slot(l.W.Slot).Io;
            if (p.Kind == DeviceTarget.Tcp && l.Diversions.Any(d => DeviceTarget.Same(d.Kind, d.Target, p.Kind, p.Target!)))
            {
                // The program talks to something else, so somebody has to ask whether the device is there.
                var (host, port) = NetworkRedirects.ParseEndpoint(p.Target!);
                if (await _probe(host, port!.Value, _stop.Token)) { if (l.Missed) l.Seen++; else l.UpAllAlong = true; }
                else { l.Missed = true; l.Seen = 0; }
                return;
            }
            // The program still talks to the device itself: listen whether it says something.
            var heard = p.Kind == DeviceTarget.Com
                ? io.Ports.Find(p.Target!)?.Traffic.Since(0, 2000).LastOrDefault(e => e.Dir == TrafficDir.Rx && TrafficOrigin.IsReal(e.Origin))?.Seq ?? 0
                : io.Diversions.Connections(p.Target!).Where(s => s.RedirectedTo == null && s.BytesIn > 0).Select(s => s.Id * 1_000_000_000_000L + s.BytesIn).DefaultIfEmpty(0).Max();
            if (l.Heard >= 0 && heard > l.Heard) { l.Seen++; l.Quiet = 0; }
            else if (++l.Quiet >= 30) l.Seen = 0;   // one word in five minutes isn't a device that is back
            l.Heard = heard;
        }
        catch (Exception) { /* couldn't look: the same as not seen */ }
        finally { Interlocked.Exchange(ref l.Looking, 0); }
    }

    private static async Task<bool> Connects(string host, int port, CancellationToken stop)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(3000);
        using var c = new TcpClient();
        try { await c.ConnectAsync(host, port, cts.Token); return true; }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { return false; }
    }

    private void OnState(ProgramSlot s)
    {
        foreach (var l in _live)
        {
            if (l.W.Slot != s.Number || l.Hold is not { } h) continue;
            if (s.State == SlotState.Loaded) h.Loading();
            else if (s.State == SlotState.Running) h.Apply();
        }
    }

    // ------------------------------------------------------------------ saving

    private void Save(IEnumerable<Live> live) => SecurityFiles.Save(_file, new FileShape { Active = live.Select(l => (Workaround?)l.W).ToList() });

    private void Load()
    {
        List<Workaround?> saved;
        try { saved = SecurityFiles.Load<FileShape>(_file).Active ?? []; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LoadError = $"The workarounds that were on couldn't be read, so none of them is on: {e.Message}";
            try { File.Move(_file, _file + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return;
        }
        var ended = new List<(int, string)>();
        var on = new List<Live>();
        var now = _clock();
        foreach (var w in saved)
        {
            if (w?.Plan == null || string.IsNullOrEmpty(w.Id) || !_processor.IsValidSlot(w.Slot)) continue;
            if (w.Plan.Until <= now) { ended.Add((w.Slot, $"{w.Plan.Title} ended while OpenVP was off: its time was up.")); continue; }
            Live l;
            try { l = new Live(w with { By = w.By ?? "", Plan = w.Plan.Checked() with { Until = w.Plan.Until > now + Longest ? now + Longest : w.Plan.Until } }); }
            catch (ArgumentException e) { ended.Add((w.Slot, $"A saved workaround was left out: {e.Message}")); continue; }
            if (on.Any(x => x.W.Id == w.Id || (x.W.Slot == w.Slot && Overlap(x.W.Plan, l.W.Plan)))) continue;
            try { Divert(l, _processor.Slot(w.Slot)); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { l.Failed.Add(e.Message); }
            on.Add(l);
        }
        EndedWhileOff = ended;
        _live = [.. on];
        if (saved.Count != on.Count) try { Save(_live); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LoadError = $"The workarounds couldn't be saved: {e.Message}"; }
        foreach (var l in on) { Raise(l); l.Hold?.Apply(); }
        Run();
    }

    /// <summary>OpenVP stops. What is on stays on: it comes back with the next start.</summary>
    public void Dispose()
    {
        lock (_change)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose(); _timer = null;
            foreach (var l in _live) l.Hold?.Dispose();
        }
        foreach (var s in _processor.Slots) s.StateChanged -= OnState;
        _stop.Cancel();
        _stop.Dispose();
    }
}
