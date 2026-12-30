using OpenVP.Core.Integrations;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.Ops;

/// <summary>What an integrator chose for a room's reset. Saved in <c>devices/roomreset.json</c> in the slot's folder, and read when it is needed.</summary>
/// <param name="AllowUsers">Signed-in people who may only look (without <see cref="Perm.Operate"/>) may reset this room too. Never tokens or the hub.</param>
/// <param name="CheckId">The quiet room check to run at the end, or null for none.</param>
public sealed record RoomResetSettings(bool AllowUsers = false, string? CheckId = null)
{
    public RoomResetSettings() : this(false) { }
}

/// <summary>One step as a person sees it.</summary>
/// <param name="Status"><c>waiting</c>, <c>running</c>, <c>done</c>, <c>problem</c> or <c>skipped</c>.</param>
public sealed record RoomResetStep(string Id, string Title, string Status, string? Text = null)
{
    public const string Waiting = "waiting", Active = "running", Done = "done", Problem = "problem", Skipped = "skipped";
    public const string Off = "off", Restart = "restart", Connect = "connect", Check = "check";
}

/// <summary>A reset that is going on, or the last one.</summary>
/// <param name="Status">Null while it runs; then <see cref="RoomHealth"/>: green, red (something is wrong) or amber (not everything could be made sure).</param>
/// <param name="Headline">The verdict, or what is being done, in one sentence.</param>
/// <param name="Notes">What is wrong or isn't known, in sentences.</param>
public sealed record RoomResetRun(string Id, int Slot, string Room, string By, DateTimeOffset Started, DateTimeOffset? Finished, string? Status, string Headline,
    IReadOnlyList<string> Notes, IReadOnlyList<RoomResetStep> Steps)
{
    public bool Running => Finished == null;
}

public enum RoomResetRefusal { Forbidden, Locked, Busy, Unavailable, InUse }

/// <summary>Why a reset wasn't started, for a person.</summary>
/// <param name="warnings">For <see cref="RoomResetRefusal.InUse"/>: what says that someone may be using the room.</param>
public sealed class RoomResetException(RoomResetRefusal reason, string message, IReadOnlyList<string>? warnings = null) : Exception(message)
{
    public RoomResetRefusal Reason { get; } = reason;
    public IReadOnlyList<string> Warnings { get; } = warnings ?? [];
}

public sealed record RoomResetOptions
{
    /// <summary>A panel touched more recently than this means that someone may be using the room.</summary>
    public TimeSpan InUse { get; init; } = TimeSpan.FromMinutes(15);
    /// <summary>How long things may take to say they are off.</summary>
    public TimeSpan OffWait { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>What a room gets to act on an off, whatever it says; and a program to get going.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>How long panels and devices may take to come back.</summary>
    public TimeSpan ConnectWait { get; init; } = TimeSpan.FromSeconds(90);
    /// <summary>A program that stays stopped by an error this long isn't waited for any more (its crash policy may start it again).</summary>
    public TimeSpan ErrorGrace { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// "Start fresh" for a room (docs/room-reset.md): turns everything off that the confirmed room model can turn off, restarts the program, waits for the panels and
/// watched devices, runs the chosen quiet room check, and says in plain words how the room is. Only ever started by a person or an assistant, one at a time per room.
/// The last result is kept in memory. Dispose it before the room checks.
/// </summary>
public sealed class RoomResetService : IDisposable
{
    private const int MaxNotes = 12;

    private sealed class Active(RoomResetRun run, Principal? by)
    {
        public volatile RoomResetRun Run = run;
        public readonly Principal? By = by;
        public readonly CancellationTokenSource Cts = new();
        public volatile string? StoppedBy;
        public volatile bool Checking;
        public Task Task = Task.CompletedTask;
        public readonly List<string> Problems = new(), Unknown = new();
        /// <summary>What was told to turn off and still said it was on: its feedback and its name.</summary>
        public readonly Dictionary<string, string> StillOn = new();
        public bool TurnedOff;
    }

    private sealed class StoppedException(string why) : Exception(why);

    private readonly Processor _processor;
    private readonly RoomModels _rooms;
    private readonly RoomCheckService _checks;
    private readonly SlotLocks? _locks;
    private readonly SlotRecordings? _recordings;
    private readonly Func<int, Task> _restart;
    private readonly Func<int, string> _name;
    private readonly RoomResetOptions _options;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private readonly Dictionary<int, Active> _runs = new(); // the running or the last one of each slot
    private bool _disposed;

    /// <summary>A reset ended, however it went. Raised on its own thread.</summary>
    public event Action<RoomResetRun>? Finished;

    /// <param name="restart">Restarts a slot; null uses <see cref="Processor.Restart"/>.</param>
    /// <param name="name">What people call the room in a slot.</param>
    public RoomResetService(Processor processor, RoomModels rooms, RoomCheckService checks, SlotLocks? locks = null, SlotRecordings? recordings = null, Func<int, Task>? restart = null,
        Func<int, string>? name = null, RoomResetOptions? options = null, Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _processor = processor; _rooms = rooms; _checks = checks; _locks = locks; _recordings = recordings;
        _restart = restart ?? (n => Task.Run(() => processor.Restart(n)));
        _name = name ?? (n => $"Slot {n}");
        _options = options ?? new();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    // ------------------------------------------------------------------ settings

    private string FileOf(int slot) => Path.Combine(_processor.Slot(slot).Io.Folder, "roomreset.json");

    /// <summary>The slot's settings; one that is missing or can't be read allows nothing extra.</summary>
    public RoomResetSettings Settings(int slot) => IntegrationFiles.Load<RoomResetSettings>(FileOf(slot));

    /// <summary>Saves the settings. Throws <see cref="ArgumentException"/> for a check that isn't there or isn't quiet and <see cref="InvalidOperationException"/> when it can't be saved.</summary>
    public RoomResetSettings Save(int slot, RoomResetSettings s)
    {
        s = s with { CheckId = string.IsNullOrWhiteSpace(s.CheckId) ? null : s.CheckId.Trim() };
        if (s.CheckId != null && WhyNotCheck(slot, s.CheckId) is { } no) throw new ArgumentException(no);
        try { IntegrationFiles.Save(FileOf(slot), s); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The settings couldn't be saved: {e.Message}", e); }
        return s;
    }

    private string? WhyNotCheck(int slot, string id) => _checks.Store.Get(slot, id) is not { } c ? "The room check that was chosen isn't there any more."
        : c.Depth != RoomCheck.Quiet ? "The room check that was chosen isn't a quiet one." : null;

    // ------------------------------------------------------------------ may it, and is the room free

    /// <summary>Why this caller can't reset this room, or null. A lock isn't looked at here.</summary>
    public string? WhyNotAllowed(int slot, Principal? who)
    {
        if (who == null || !who.CanSlot(slot)) return "Your account can't use this room.";
        if (who.Has(Perm.Operate)) return null;
        // "End users" are people who signed in. A read-only token or an assistant stays read-only.
        return who.Kind == PrincipalKind.User && !who.ViaHub && who.Has(Perm.View) && Settings(slot).AllowUsers ? null
            : "Your account can't reset this room. Ask the people who look after it.";
    }

    /// <summary>What keeps this room from being reset by anybody now, or null.</summary>
    public string? WhyNotNow(int slot)
    {
        var s = _processor.Slot(slot);
        if (Get(slot) is { Running: true }) return "This room is already being reset.";
        if (s.ProgramPath == null) return "This room has no program to restart.";
        if (s.Stepper.IsPaused || s.Stepper.Hold != null) return "Someone is debugging this room's program.";
        if (_recordings?.Busy(slot) != null) return "A recording is being made or played back in this room.";
        if (_checks.Running(slot) != null) return "This room is being checked right now. Try again when the check is done.";
        return null;
    }

    /// <summary>What says that someone may be using the room, in sentences. Empty when nothing does, which isn't proof that the room is empty.</summary>
    public IReadOnlyList<string> Warnings(int slot)
    {
        var s = _processor.Slot(slot);
        var list = new List<string>();
        if (_locks?.Get(slot) is { } l) list.Add($"This room was locked by {l.By}, so that nobody disturbs it.");
        if (s.Touches.Last != null && s.Touches.IdleFor is var idle && idle < _options.InUse)
            list.Add(idle.TotalMinutes < 1 ? "Someone used a touch panel in this room less than a minute ago." : $"Someone used a touch panel in this room {(int)idle.TotalMinutes} {((int)idle.TotalMinutes == 1 ? "minute" : "minutes")} ago.");
        var state = _rooms.State(slot);
        list.AddRange(state.Room.Concat(state.Devices.SelectMany(d => d.Items)).Where(IsOn).Take(5).Select(i => i.Text));
        return list;
    }

    private static bool IsOn(RoomStateItem i) => i is { Meaning: RoomMeaning.Power, Known: true, Stale: false, Value: "on" };

    /// <summary>Whether the confirmed room model says how to turn anything off.</summary>
    public bool CanTurnOff(int slot) => _rooms.Get(slot) is { } m && Owners(m).Count > 0;

    /// <summary>Why something else shouldn't use the slot now, or null: for the room checks, which a restart would spoil. The reset's own check passes.</summary>
    public string? Busy(int slot) { lock (_gate) return _runs.GetValueOrDefault(slot) is { Run.Running: true, Checking: false } ? "The room is being reset." : null; }

    // ------------------------------------------------------------------ running

    /// <summary>The reset going on in a slot, or the last one since OpenVP started, or null.</summary>
    public RoomResetRun? Get(int slot) { lock (_gate) return _runs.GetValueOrDefault(slot)?.Run; }

    /// <summary>Waits for the reset going on in a slot to end, if there is one, for at most this long.</summary>
    public async Task WaitAsync(int slot, TimeSpan max, CancellationToken cancel = default)
    {
        Task? t;
        lock (_gate) t = _runs.GetValueOrDefault(slot)?.Task;
        if (t != null) try { await t.WaitAsync(max, cancel).ConfigureAwait(false); } catch (TimeoutException) { }
    }

    /// <summary>Starts a reset and returns at once. Throws <see cref="RoomResetException"/> when it may not, can't, or the room seems to be in use.</summary>
    /// <param name="who">The caller, for the permission and the slot lock.</param>
    /// <param name="by">The name to show.</param>
    /// <param name="evenIfInUse">The caller has seen the <see cref="Warnings"/> and wants it anyway.</param>
    public RoomResetRun Start(int slot, Principal who, string by, bool evenIfInUse = false)
    {
        if (WhyNotAllowed(slot, who) is { } no) throw new RoomResetException(RoomResetRefusal.Forbidden, no);
        if (_locks?.Blocking(slot, who) is { } l) throw new RoomResetException(RoomResetRefusal.Locked, $"This room is locked by {l.By}, so it can't be reset now.");
        if (WhyNotNow(slot) is { } why) throw new RoomResetException(_processor.Slot(slot).ProgramPath == null ? RoomResetRefusal.Unavailable : RoomResetRefusal.Busy, why);
        if (!evenIfInUse && Warnings(slot) is { Count: > 0 } w) throw new RoomResetException(RoomResetRefusal.InUse, "Someone may be using this room.", w);

        var running = _processor.Slot(slot).State == SlotState.Running;
        RoomResetStep off = new(RoomResetStep.Off, "Turn everything off", RoomResetStep.Waiting), restart = new(RoomResetStep.Restart, "Restart the room's program", RoomResetStep.Waiting),
            connect = new(RoomResetStep.Connect, "Wait for the panels and devices", RoomResetStep.Waiting);
        // A program that has stopped can't turn anything off, so then it comes first.
        List<RoomResetStep> steps = running ? [off, restart, connect] : [restart, connect, off];
        if (Settings(slot).CheckId != null) steps.Add(new(RoomResetStep.Check, "Check the room quietly", RoomResetStep.Waiting));
        var a = new Active(new RoomResetRun(Guid.NewGuid().ToString("N")[..12], slot, _name(slot), by, _clock(), null, null, "Starting.", [], steps), who);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_runs.GetValueOrDefault(slot) is { Run.Running: true }) throw new RoomResetException(RoomResetRefusal.Busy, "This room is already being reset.");
            _runs[slot] = a;
            a.Task = Task.Run(() => RunAsync(a));
        }
        return a.Run;
    }

    /// <summary>Stops the reset before its next step. A restart that has begun is finished first. False when none is going on.</summary>
    public bool Stop(int slot, string by)
    {
        Active? a;
        lock (_gate) a = _runs.GetValueOrDefault(slot);
        if (a is not { Run.Running: true }) return false;
        a.StoppedBy ??= by;
        _ = a.Cts.CancelAsync(); // not Cancel: what waits on it would go on in this thread
        return true;
    }

    private async Task RunAsync(Active a)
    {
        var slot = _processor.Slot(a.Run.Slot);
        string status, headline;
        try
        {
            slot.Log("Notice", $"The room is being reset ({a.Run.By}).");
            // What was there before is what has to come back.
            var expected = Connections(slot);
            var asked = slot.Io.DeviceWatches.Check().Where(w => w.State != DeviceWatchState.NoData).Select(w => w.Watch.Id).ToHashSet();
            var ok = true;
            foreach (var step in a.Run.Steps.Select(s => s.Id).ToList())
            {
                Guard(a, step is RoomResetStep.Off or RoomResetStep.Restart);
                Set(a, step, RoomResetStep.Active, null);
                switch (step)
                {
                    case RoomResetStep.Off: await TurnOffAsync(a, slot).ConfigureAwait(false); break;
                    case RoomResetStep.Restart: ok = await RestartAsync(a, slot).ConfigureAwait(false); break;
                    case RoomResetStep.Connect: ok = await ConnectAsync(a, slot, expected, asked).ConfigureAwait(false); break;
                    case RoomResetStep.Check: await CheckAsync(a).ConfigureAwait(false); break;
                }
                if (!ok) break;
            }
            if (ok) Look(a);
            (status, headline) = !ok ? (RoomHealth.Red, "The room's program isn't running. A technician needs to look at it.")
                : a.Problems.Count > 0 ? (RoomHealth.Red, "The room was started fresh, but something still needs attention.")
                : a.Unknown.Count > 0 ? (RoomHealth.Amber, "The room was started fresh, but OpenVP couldn't make sure of everything.")
                : (RoomHealth.Green, "The room was started fresh and is ready to use.");
        }
        catch (Exception e) when (e is StoppedException or OperationCanceledException)
        {
            a.Unknown.Insert(0, e is StoppedException ? e.Message : $"It was stopped by {a.StoppedBy ?? "OpenVP"}.");
            (status, headline) = (RoomHealth.Amber, "The reset was stopped before it was finished.");
        }
        catch (Exception e)
        {
            slot.Log("Error", $"The room reset failed: {e.Message}");
            (status, headline) = (RoomHealth.Red, "The reset couldn't be finished. A technician needs to look at the room.");
        }
        var steps = a.Run.Steps.Select(s => s.Status == RoomResetStep.Active ? s with { Status = RoomResetStep.Problem, Text = "Not finished." } : s.Status == RoomResetStep.Waiting ? s with { Status = RoomResetStep.Skipped, Text = "Not done." } : s).ToList();
        var done = a.Run with { Finished = _clock(), Status = status, Headline = headline, Notes = a.Problems.Concat(a.Unknown).Distinct().Take(MaxNotes).ToList(), Steps = steps };
        slot.Log(status == RoomHealth.Green ? "Notice" : "Warning", $"Room reset: {headline} {string.Join(" ", done.Notes)}".TrimEnd());
        lock (_gate) a.Run = done;
        try { Finished?.Invoke(done); } catch { /* a listener's trouble isn't the room's */ }
    }

    /// <summary>Throws when it was stopped, and, before something is done to the room, when someone locked it meanwhile.</summary>
    private void Guard(Active a, bool acts)
    {
        a.Cts.Token.ThrowIfCancellationRequested();
        if (acts && _locks?.Blocking(a.Run.Slot, a.By) is { } l) throw new StoppedException($"{l.By} locked the room meanwhile.");
    }

    private static void Set(Active a, string id, string status, string? text) => a.Run = a.Run with
    {
        Headline = status == RoomResetStep.Active ? a.Run.Steps.First(s => s.Id == id).Title + "." : a.Run.Headline,
        Steps = a.Run.Steps.Select(s => s.Id == id ? s with { Status = status, Text = text } : s).ToList()
    };

    // ------------------------------------------------------------------ everything off

    /// <summary>The room ("room") and the devices a confirmed command can turn off, the room first. Toggle: one command for on and off, with no off of its own.</summary>
    private static List<(string Id, string Name, bool Toggle)> Owners(RoomModel m) =>
        m.AllRoles().Where(r => r.Role is { IsCommand: true, Meaning: RoomMeaning.Power } && r.Role.Origin.Confirmed && r.Device?.Origin.Confirmed != false && r.Role.ValueList.Any(v => v.Name is "off" or "toggle"))
            .Select(r => (r.Device?.Id ?? RoomModel.RoomOwner, r.Device == null ? "the room" : RoomStateReader.Lower(RoomStateReader.The(r.Device.Name)), r.Role.ValueList.All(v => v.Name != "off"))).ToList();

    private List<RoomStateItem> Power(int slot)
    {
        var s = _rooms.State(slot);
        return s.Room.Concat(s.Devices.SelectMany(d => d.Items)).Where(i => i.Meaning == RoomMeaning.Power).ToList();
    }

    private static string RefOf(string owner) => $"{owner}/{RoomMeaning.Power}-{RoomDirection.Feedback}";

    private async Task TurnOffAsync(Active a, ProgramSlot slot)
    {
        var n = slot.Number;
        var owners = _rooms.Get(n) is { } m ? Owners(m) : [];
        if (owners.Count == 0)
        {
            const string none = "OpenVP hasn't been told how to turn this room off, so nothing was turned off.";
            Set(a, RoomResetStep.Off, RoomResetStep.Skipped, none);
            a.Unknown.Add(none);
            return;
        }
        var sent = new List<string>();
        var failed = new List<string>();
        void Off((string Id, string Name, bool Toggle) o)
        {
            Guard(a, true);
            var plan = _rooms.Plan(n, new RoomActionRequest("off", o.Id));
            if (Power(n).Any(i => i.Ref == RefOf(o.Id) && i is { Known: true, Stale: false, Value: "off" })) return; // it says so itself
            if (plan is { Ok: true, Steps.Count: 0 }) return;
            var done = plan.Ok && plan.Generation == slot.Generation && plan.Steps.All(s => s.Do == RoomValue.Pulse ? slot.ForcePulse(s.Signal) : slot.ForceSignal(s.Signal, s.Value!));
            if (done) { sent.Add(o.Name); return; }
            slot.Log("Warning", $"Room reset: couldn't turn off {o.Name}. {(plan.Ok ? "" : plan.Text)}".TrimEnd());
            failed.Add(o.Name);
        }

        var room = owners.FirstOrDefault(o => o.Id == RoomModel.RoomOwner);
        var devices = owners.Where(o => o.Id != RoomModel.RoomOwner).ToList();
        // The room's own off first, because the program knows the right order. Then what is still on, but only with a real off: a toggle could turn on what is about to go off.
        if (room.Id != null) { Off(room); if (sent.Count > 0) await OffAsync(a, n).ConfigureAwait(false); }
        var before = sent.Count;
        var roomDid = sent.Count > 0;
        foreach (var d in devices.Where(d => !(roomDid && d.Toggle))) Off(d);
        if (sent.Count > before) await OffAsync(a, n).ConfigureAwait(false);

        a.TurnedOff = true;
        foreach (var i in Power(n).Where(IsOn)) a.StillOn[i.Ref] = NameOf(n, i.Ref);
        foreach (var f in failed) a.Problems.Add($"{Capital(f)} couldn't be turned off.");
        var text = sent.Count > 0 ? $"Turned off: {string.Join(", ", sent)}." : failed.Count == 0 ? "Everything was off already." : "";
        if (failed.Count > 0) text += $" Couldn't turn off: {string.Join(", ", failed)}.";
        if (a.StillOn.Count > 0) text += $" Still on: {string.Join(", ", a.StillOn.Values)}.";
        Set(a, RoomResetStep.Off, failed.Count + a.StillOn.Count > 0 ? RoomResetStep.Problem : RoomResetStep.Done, text.Trim());
    }

    /// <summary>Gives the room a moment, then waits until nothing says that it is on.</summary>
    private async Task OffAsync(Active a, int slot)
    {
        var start = _clock();
        while (true)
        {
            await _delay(_options.Poll, a.Cts.Token).ConfigureAwait(false);
            var gone = _clock() - start;
            if (gone >= _options.OffWait || (gone >= _options.Settle && !Power(slot).Any(IsOn))) return;
        }
    }

    private string NameOf(int slot, string reference)
    {
        var id = reference.Split('/')[0];
        return _rooms.Get(slot)?.DeviceList.FirstOrDefault(d => d.Id == id) is { } dev ? RoomStateReader.Lower(RoomStateReader.The(dev.Name)) : "the room";
    }

    private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    // ------------------------------------------------------------------ restart, and everybody back

    private async Task<bool> RestartAsync(Active a, ProgramSlot slot)
    {
        try { await _restart(slot.Number).ConfigureAwait(false); }
        catch (Exception e) { slot.Log("Error", $"Room reset: the program didn't restart: {e.Message}"); }
        var ok = slot.State == SlotState.Running;
        Set(a, RoomResetStep.Restart, ok ? RoomResetStep.Done : RoomResetStep.Problem, ok ? "The program is running again." : "The program didn't start again.");
        return ok;
    }

    /// <summary>The panels and other equipment that are connected now, and the ones the confirmed room model says belong here.</summary>
    private Dictionary<uint, string> Connections(ProgramSlot slot)
    {
        var known = (_rooms.Get(slot.Number)?.DeviceList ?? []).Where(d => d.Origin.Confirmed && d.Connection?.IpId != null).GroupBy(d => Convert.ToUInt32(d.Connection!.IpId, 16)).ToDictionary(g => g.Key, g => RoomStateReader.Lower(RoomStateReader.The(g.First().Name)));
        var all = new Dictionary<uint, string>(known);
        foreach (var d in slot.Devices.Where(d => d.Online && !known.ContainsKey(d.IpId)))
            all[d.IpId] = d.Type == "EISC" ? $"the link to another processor (number {d.IpId:X2})" : d.UsesComponents ? $"the device with number {d.IpId:X2}" : $"the touch panel with number {d.IpId:X2}";
        return all;
    }

    private async Task<bool> ConnectAsync(Active a, ProgramSlot slot, Dictionary<uint, string> expected, HashSet<string> asked)
    {
        var start = _clock();
        DateTimeOffset? errorSince = null;
        List<string> away;
        List<(string Name, DeviceWatchState State)> silent;
        while (true)
        {
            var now = _clock();
            away = expected.Where(e => slot.FindDevice(e.Key)?.Online != true).Select(e => e.Value).ToList();
            // A device nobody asked anything lately may stay quiet for hours: only one that doesn't answer counts then.
            silent = slot.Io.DeviceWatches.Check().Where(w => w.State == DeviceWatchState.NotAnswering || (w.State != DeviceWatchState.Healthy && asked.Contains(w.Watch.Id))).Select(w => (w.Watch.Name, w.State)).ToList();
            errorSince = slot.State == SlotState.Running ? null : errorSince ?? now;
            if (errorSince is { } since && now - since >= _options.ErrorGrace) break;
            if (now - start >= _options.ConnectWait || (away.Count + silent.Count == 0 && errorSince == null && now - start >= _options.Settle)) break;
            var names = away.Concat(silent.Select(s => s.Name)).Distinct().ToList();
            Set(a, RoomResetStep.Connect, RoomResetStep.Active, names.Count == 0 ? null : $"Waiting for {string.Join(", ", names.Take(5))}{(names.Count > 5 ? $" and {names.Count - 5} more" : "")}.");
            await _delay(_options.Poll, a.Cts.Token).ConfigureAwait(false);
        }
        if (slot.State != SlotState.Running)
        {
            Set(a, RoomResetStep.Connect, RoomResetStep.Problem, "The program started, but stopped again.");
            return false;
        }
        var bad = silent.Where(s => s.State == DeviceWatchState.NotAnswering).Select(s => s.Name).ToList();
        var quiet = silent.Where(s => s.State != DeviceWatchState.NotAnswering).Select(s => s.Name).ToList();
        a.Problems.AddRange(away.Select(x => $"{Capital(x)} isn't connected."));
        a.Problems.AddRange(bad.Select(x => $"{x} isn't answering."));
        a.Unknown.AddRange(quiet.Select(x => $"{x} hasn't been heard from since the restart, so nobody knows whether it works."));
        var back = expected.Count - away.Count;
        var watched = slot.Io.DeviceWatches.Check().Count(w => w.State == DeviceWatchState.Healthy);
        var text = expected.Count + watched + bad.Count + quiet.Count == 0 ? "OpenVP doesn't know of any panel or device to wait for."
            : string.Join(" ", new[]
            {
                expected.Count > 0 ? $"{back} of {expected.Count} connected." : null, watched > 0 ? $"{watched} watched {(watched == 1 ? "device answers" : "devices answer")}." : null,
                away.Count + bad.Count > 0 ? $"Missing: {string.Join(", ", away.Concat(bad).Take(10))}." : null, quiet.Count > 0 ? $"Not heard from yet: {string.Join(", ", quiet.Take(10))}." : null
            }.OfType<string>());
        Set(a, RoomResetStep.Connect, away.Count + bad.Count > 0 ? RoomResetStep.Problem : RoomResetStep.Done, text);
        return true;
    }

    // ------------------------------------------------------------------ is it all right now

    private async Task CheckAsync(Active a)
    {
        var n = a.Run.Slot;
        var id = Settings(n).CheckId;
        if (id == null || WhyNotCheck(n, id) is not null)
        {
            var why = id == null ? "The check was switched off meanwhile." : WhyNotCheck(n, id)!;
            Set(a, RoomResetStep.Check, RoomResetStep.Skipped, why);
            a.Unknown.Add(why);
            return;
        }
        a.Checking = true;
        RoomCheckRun r;
        try { r = await _checks.RunAsync(new RoomCheckRequest(n, id, Who: a.Run.By, By: a.By), a.Cts.Token).ConfigureAwait(false); }
        finally { a.Checking = false; }
        a.Cts.Token.ThrowIfCancellationRequested();
        if (r.Status == RoomHealth.Green) { Set(a, RoomResetStep.Check, RoomResetStep.Done, "The quiet check found nothing wrong."); return; }
        if (r.Status == RoomHealth.Red)
        {
            var model = _rooms.Get(n);
            var found = r.Tests.Where(t => t.Status is Testing.TestStatus.Fail or Testing.TestStatus.Error).Select(t => Capital(RoomStatusWords.Failed(t, model)) + ".").Distinct().Take(5).ToList();
            if (r.Reason.StartsWith(RoomCheckService.NotBackToNormal, StringComparison.Ordinal)) found.Insert(0, "The room may have been left on after the check.");
            if (found.Count == 0) found.Add("The check ran out of time before it was finished.");
            a.Problems.AddRange(found);
            Set(a, RoomResetStep.Check, RoomResetStep.Problem, string.Join(" ", found));
            return;
        }
        var not = $"The quiet check couldn't be done: {RoomStatusWords.CouldNot(r.Reason, n)}.";
        a.Unknown.Add(not);
        Set(a, RoomResetStep.Check, RoomResetStep.Skipped, not);
    }

    /// <summary>What the room itself says at the end. A device's own words are cut short; they are data.</summary>
    private void Look(Active a)
    {
        var s = _rooms.State(a.Run.Slot);
        var items = s.Room.Concat(s.Devices.SelectMany(d => d.Items)).Where(i => i.Known && !i.Stale).ToList();
        foreach (var (reference, name) in a.StillOn)
            if (!items.Any(i => i.Ref == reference && i.Value == "off")) a.Problems.Add($"{Capital(name)} didn't turn off.");
        if (a.TurnedOff) a.Problems.AddRange(items.Where(i => IsOn(i) && !a.StillOn.ContainsKey(i.Ref)).Select(i => $"{Capital(NameOf(a.Run.Slot, i.Ref))} came on again."));
        a.Problems.AddRange(items.Where(i => i.Meaning == RoomMeaning.Error && i.Value != "none").Select(i => i.Text.Length > 200 ? i.Text[..199] + "…" : i.Text));
        a.Problems.AddRange(items.Where(i => i is { Meaning: RoomMeaning.Online, Value: "offline" } && !i.Ref.EndsWith("/connection", StringComparison.Ordinal)).Select(i => i.Text));
    }

    public void Dispose()
    {
        List<Active> running;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            running = _runs.Values.Where(r => r.Run.Running).ToList();
        }
        foreach (var a in running) Stop(a.Run.Slot, "OpenVP shutting down");
        try { Task.WaitAll(running.Select(a => a.Task).ToArray(), TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }
}
