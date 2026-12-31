using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Core.Power;

/// <summary>
/// Restarts a stuck device by taking its power away for a moment (docs/power-cycle.md). What may be switched is written down per slot by a person, in
/// <c>devices/powercycle.json</c> in the slot's folder; passwords are in the <see cref="SecretStore"/>, each for the places it was entered for. Every run is on disk before
/// the power goes, so the limits hold over a restart of OpenVP, and power that was taken is given back even if OpenVP stopped in between.
/// </summary>
public sealed class PowerCycleService : IDisposable
{
    public const int MaxPerSlot = 40, MaxRuns = 300;
    /// <summary>The least time between two restarts of one device.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(5);
    /// <summary>How long OpenVP goes on trying to switch a device on.</summary>
    public static readonly TimeSpan KeepTrying = TimeSpan.FromMinutes(30);
    /// <summary>For a person: a panel touched this lately means that someone may be there.</summary>
    public static readonly TimeSpan InUseFor = TimeSpan.FromMinutes(15);

    private sealed class DeviceFile { public List<PowerDevice?>? Devices { get; set; } }
    private sealed class RunFile { public List<PowerRun?>? Runs { get; set; } }
    private sealed record Secret(string To, string Value);

    private readonly Processor _processor;
    private readonly SecretStore _secrets;
    private readonly HumanMarks _marks;
    private readonly SlotLocks? _locks;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, string?>? _busy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly string _file;
    private readonly object _gate = new();   // the runs, the tasks and saving
    private readonly object _edit = new();   // the devices' files
    private readonly List<PowerRun> _runs;   // oldest first
    private readonly List<Task> _tasks = [];
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    /// <summary>For the activity feed: slot, action, text, and who (null: OpenVP by itself).</summary>
    public event Action<int, string, string, string?>? Noted;

    public PowerNetwork Network { get; }
    /// <summary>Says that a room is in use: slot, how long it has to have been quiet, and the device it is about.</summary>
    public Func<int, TimeSpan, string?, string?>? InUse { get; set; }
    /// <summary>Whether a device of the room model is a projector, by its name.</summary>
    public Func<int, string, bool>? IsProjector { get; set; }
    /// <summary>Why the record of earlier runs couldn't be read, or null. Then nothing is switched until a person has looked: the limits can't be kept.</summary>
    public string? LoadError { get; private set; }

    /// <param name="busy">Why a slot shouldn't be disturbed now (a check runs in it), or null.</param>
    public PowerCycleService(Processor processor, SecretStore secrets, SlotLocks? locks = null, AlertEngine? alerts = null, Func<int, string?>? busy = null, PowerNetwork? network = null,
        Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _marks = HumanMarks.Open(processor.DataDirectory);
        _processor = processor; _secrets = secrets; _locks = locks; _alerts = alerts; _busy = busy;
        Network = network ?? new PowerNetwork(processor.DataDirectory);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
        _file = Path.Combine(processor.DataDirectory, "power", "runs.json");
        _runs = [];
        try
        {
            if (File.Exists(_file)) _runs.AddRange((JsonSerializer.Deserialize<RunFile>(File.ReadAllText(_file), IntegrationFiles.Json)?.Runs ?? []).OfType<PowerRun>().Where(r => r.Id != null && r.DeviceId != null && processor.IsValidSlot(r.Slot)));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { LoadError = "The record of what was switched can't be read, so the limits can't be kept. Delete data/power/runs.json after making sure that every device has power."; }
    }

    // ------------------------------------------------------------------ the devices

    private string FileOf(int slot) => Path.Combine(_processor.Slot(slot).Io.Folder, "devices", "powercycle.json");
    private static string SecretName(int slot, string id) => $"power.{slot}.{id}";

    /// <summary>The slot's devices, and why the file couldn't be read, or null.</summary>
    public (IReadOnlyList<PowerDevice> Devices, string? Error) Devices(int slot)
    {
        var f = FileOf(slot);
        try
        {
            if (!File.Exists(f)) return ([], null);
            var good = new List<PowerDevice>();
            string? error = null;
            foreach (var d in JsonSerializer.Deserialize<DeviceFile>(_marks.Check(MarkedFile.PowerCycle, slot, File.ReadAllText(f), out _), IntegrationFiles.Json)?.Devices ?? [])
            {
                if (d == null || good.Count >= MaxPerSlot) continue;
                try { if (Playbook.IsValidId(d.Id) && good.All(g => g.Id != d.Id)) good.Add(d.Checked()); }
                catch (ArgumentException e) { error = $"A device was left out: {e.Message}"; }
            }
            return (good.OrderBy(d => d.Device, StringComparer.OrdinalIgnoreCase).ToList(), error);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return ([], $"The devices of this slot can't be read: {e.Message}"); }
    }

    /// <summary>By id, else by name.</summary>
    public PowerDevice? Find(int slot, string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        var all = Devices(slot).Devices;
        return all.FirstOrDefault(d => d.Id == idOrName) ?? all.FirstOrDefault(d => d.Device.Equals(idOrName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds a device (no id) or changes one; null when there's none with that id. Saving approves it. Throws <see cref="ArgumentException"/>.</summary>
    /// <param name="password">Null keeps the saved one, as long as it still goes to the same places; empty removes it.</param>
    public PowerDevice? Save(int slot, PowerDevice device, string? password, string by)
    {
        if (password is { Length: > 1000 }) throw new ArgumentException("The password is too long.");
        lock (_edit)
        {
            var (devices, error) = Devices(slot);
            var old = string.IsNullOrEmpty(device.Id) ? null : devices.FirstOrDefault(d => d.Id == device.Id);
            if (old == null && !string.IsNullOrEmpty(device.Id)) return null;
            if (old == null && devices.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} devices per slot.");
            var d = device.Checked() with { Id = old?.Id ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), ApprovedBy = by, ApprovedAt = _clock(), Imported = null };
            if (devices.Any(x => x.Id != d.Id && x.Device.Equals(d.Device, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"There already is a device called “{d.Device}”.");
            if (password is { Length: > 0 } && !d.NeedsPassword) throw new ArgumentException($"Nothing uses the password. Enter a user name, or write {PowerAction.Password} where it belongs.");
            var f = FileOf(slot);
            if (error != null && File.Exists(f)) File.Copy(f, f + ".bad", true);
            Write(slot, [.. devices.Where(x => x.Id != d.Id), d]);
            var name = SecretName(slot, d.Id);
            if (password is { Length: > 0 }) _secrets.Set(name, JsonSerializer.Serialize(new Secret(d.Destinations, password)));
            // One that was entered for another place must not go to this one.
            else if (_secrets.Has(name) && (password != null || !d.NeedsPassword || PasswordOf(slot, d) == null)) _secrets.Set(name, null);
            return d;
        }
    }

    private void Write(int slot, List<PowerDevice?> devices) =>
        IntegrationFiles.SaveText(FileOf(slot), _marks.Sign(MarkedFile.PowerCycle, slot, JsonSerializer.Serialize(new DeviceFile { Devices = devices }, IntegrationFiles.Json)));

    public bool Delete(int slot, string id)
    {
        lock (_edit)
        {
            var (devices, _) = Devices(slot);
            if (devices.All(d => d.Id != id)) return false;
            lock (_gate) if (_runs.Any(r => r.Slot == slot && r.DeviceId == id && (r.Running || r.Owed))) throw new ArgumentException("Its power is being switched, or may still be off. Switch it on first.");
            Write(slot, [.. devices.Where(d => d.Id != id)]);
            _secrets.Set(SecretName(slot, id), null);
            return true;
        }
    }

    public bool HasPassword(int slot, PowerDevice d) => PasswordOf(slot, d) != null;

    private string? PasswordOf(int slot, PowerDevice d)
    {
        try { return _secrets.Get(SecretName(slot, d.Id)) is { } s && JsonSerializer.Deserialize<Secret>(s) is { Value.Length: > 0 } x && x.To == d.Destinations ? x.Value : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>What was set up for a slot as one text: when it changes, whoever allowed it to be used without a person has to look again.</summary>
    public string Fingerprint(int slot) => JsonSerializer.Serialize(Devices(slot).Devices, IntegrationFiles.Json);

    // ------------------------------------------------------------------ may it

    /// <summary>What to think of before switching this device, in sentences.</summary>
    public IReadOnlyList<string> Warnings(int slot, PowerDevice d)
    {
        var list = new List<string>();
        if (d.Caution != null) list.Add(d.Caution);
        if (Projector(slot, d)) list.Add("This looks like a projector. Taking its power while the lamp is hot can damage it: turn it off first and let it cool.");
        if (InUse?.Invoke(slot, InUseFor, d.Device) is { } used) list.Add(used);
        var w = WatchOf(slot, d);
        if (w == null) list.Add("No watched device tells whether it is back, so OpenVP can't check that afterwards.");
        else if (w is { State: DeviceWatchState.Healthy, AnsweredBy: null, MissedInARow: 0 }) list.Add("It is answering now, so it may not be stuck.");
        return list;
    }

    private bool Projector(int slot, PowerDevice d) => d.Device.Contains("projector", StringComparison.OrdinalIgnoreCase) || d.Device.Contains("beamer", StringComparison.OrdinalIgnoreCase) || IsProjector?.Invoke(slot, d.Device) == true;

    /// <summary>What keeps a device from being switched now, or null.</summary>
    /// <param name="automatic">Nobody is asking: a room in use, and anything that has to cool down, then says no too.</param>
    public PowerException? WhyNot(int slot, PowerDevice d, Principal? by, bool automatic, bool evenIfInUse = false)
    {
        if (d.DoNotCycle) return new(PowerRefusal.NotAllowed, $"{d.Device} is marked “do not cycle”.");
        if (d.ApprovedBy == null) return new(PowerRefusal.NotAllowed, d.Imported == true ? $"How {d.Device} is switched came with an import. Look at it again and save it." : $"Nobody has approved how {d.Device} is switched.");
        if (automatic && Projector(slot, d)) return new(PowerRefusal.NotAllowed, $"{d.Device} looks like a projector, and its lamp may be hot. Only a person can switch it.");
        if (LoadError != null) return new(PowerRefusal.NotReady, LoadError);
        if (_locks?.Blocking(slot, automatic ? null : by) is { } held) return new(PowerRefusal.Locked, SlotLocks.Message(held));
        if (_busy?.Invoke(slot) is { } busy) return new(PowerRefusal.Busy, busy);
        if (d.NeedsPassword && PasswordOf(slot, d) == null) return new(PowerRefusal.NotReady, $"The password for switching {d.Device} is missing. Enter it again.");
        var now = _clock();
        lock (_gate)
        {
            var mine = _runs.Where(r => r.Slot == slot && r.DeviceId == d.Id).ToList();
            if (mine.Any(r => r.Running)) return new(PowerRefusal.Busy, $"{d.Device} is being restarted right now.");
            if (mine.Any(r => r.Owed)) return new(PowerRefusal.NotReady, $"{d.Device} may still be without power from the last time. Switch it on first.");
            // A clock that was set back must not open the limit: what lies in the future counts too.
            if (mine.Count(r => now - r.Started < TimeSpan.FromDays(1)) >= d.MaxPerDay) return new(PowerRefusal.Limit, $"{d.Device} was already restarted {d.MaxPerDay} times in 24 hours, which is its limit.");
            if (mine.Any(r => now - r.Started < Gap)) return new(PowerRefusal.Limit, $"{d.Device} was restarted less than {Gap.TotalMinutes:0} minutes ago. Give it time.");
        }
        if ((automatic || !evenIfInUse) && InUse?.Invoke(slot, InUseFor, d.Device) is { } used) return new(PowerRefusal.InUse, used);
        return null;
    }

    // ------------------------------------------------------------------ doing it

    /// <summary>The runs of a slot, newest first.</summary>
    public IReadOnlyList<PowerRun> Runs(int slot) { lock (_gate) return _runs.Where(r => r.Slot == slot).Reverse().ToList(); }

    /// <summary>Starts restarting a device for a person who confirmed it. Throws <see cref="PowerException"/>.</summary>
    public async Task<PowerRun> StartAsync(int slot, string id, Principal? by, string who, bool evenIfInUse = false) => (await Begin(slot, id, by, who, false, evenIfInUse, default).ConfigureAwait(false)).Run;

    /// <summary>Restarts a device and waits until it is over. Cancelling gives the power back at once.</summary>
    public async Task<PowerRun> CycleAsync(int slot, string id, Principal? by, string who, bool automatic, CancellationToken cancel)
    {
        var (run, work) = await Begin(slot, id, by, who, automatic, false, cancel).ConfigureAwait(false);
        await work.ConfigureAwait(false);
        lock (_gate) return _runs.First(r => r.Id == run.Id);
    }

    /// <summary>The longest one restart of a device can take, with a margin.</summary>
    public TimeSpan LongestFor(int slot, string? id) => Find(slot, id) is { } d ? TimeSpan.FromSeconds(d.OffSeconds + d.CheckSeconds + 60) : TimeSpan.FromMinutes(1);

    private async Task<(PowerRun Run, Task Work)> Begin(int slot, string id, Principal? by, string who, bool automatic, bool evenIfInUse, CancellationToken cancel)
    {
        var d = Find(slot, id) ?? throw new PowerException(PowerRefusal.NotFound, "There is no such device whose power can be switched.");
        if (WhyNot(slot, d, by, automatic, evenIfInUse) is { } no) throw no;
        // Nothing is switched off that couldn't be switched on again.
        foreach (var a in new[] { d.Off, d.On }.OfType<PowerAction>())
            if ((a.Kind == PowerAction.Signal ? SignalProblem(slot, a) : await Network.WhyNotAsync(a, cancel).ConfigureAwait(false)) is { } problem) throw new PowerException(PowerRefusal.NotReady, problem);
        PowerRun run;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (WhyNot(slot, d, by, automatic, evenIfInUse) is { } late) throw late;
            run = new PowerRun(Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), slot, d.Id, d.Device, who, automatic, _clock(), "off", Owed: d.On != null);
            _runs.Add(run);
            while (_runs.Count > MaxRuns && _runs.FindIndex(r => !r.Running && !r.Owed) is >= 0 and var i) _runs.RemoveAt(i);
            try { SaveRuns(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _runs.Remove(run); throw new PowerException(PowerRefusal.NotReady, $"It couldn't be written down, so nothing was switched: {e.Message}"); }
        }
        Tell(slot, "power.cycle", $"Restarting {d.Device} in slot {slot}: its power goes off for {(d.On == null ? "a moment" : d.OffSeconds + " s")}", automatic ? null : who);
        return (run, Track(() => Work(run, d, cancel)));
    }

    private Task Track(Func<Task> work)
    {
        // It belongs to nobody's request: what happens later must not be written down as the caller's doing.
        Task t;
        if (ExecutionContext.IsFlowSuppressed()) t = Task.Run(work); else using (ExecutionContext.SuppressFlow()) t = Task.Run(work);
        lock (_gate) { _tasks.RemoveAll(x => x.IsCompleted); _tasks.Add(t); }
        return t;
    }

    // With the gate held.
    private void SaveRuns() => IntegrationFiles.Save(_file, new RunFile { Runs = [.. _runs] });

    private PowerRun Change(string id, Func<PowerRun, PowerRun> to)
    {
        lock (_gate)
        {
            var i = _runs.FindIndex(r => r.Id == id);
            _runs[i] = to(_runs[i]);
            try { SaveRuns(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it is in memory, and the file still says that power is owed */ }
            return _runs[i];
        }
    }

    private async Task Work(PowerRun run, PowerDevice d, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, _stop.Token);
        string result = PowerRun.Failed, text;
        try
        {
            var off = await Send(run.Slot, d, d.Off, _stop.Token).ConfigureAwait(false);
            if (d.On != null)
            {
                if (off == null)
                {
                    Change(run.Id, r => r with { Phase = "waiting" });
                    try { await _delay(TimeSpan.FromSeconds(d.OffSeconds), stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { /* give it back now */ }
                }
                // Also when switching off failed: the command may have arrived and only its answer been lost.
                Change(run.Id, r => r with { Phase = "on" });
                if (await TurnOn(run, d).ConfigureAwait(false) is { } on)
                {
                    End(run, PowerRun.Failed, $"{d.Device} was switched off and couldn't be switched on again: {on}", d);
                    return;
                }
            }
            if (off != null) text = $"The power of {d.Device} couldn't be switched off: {off}";
            else if (stop.IsCancellationRequested) (result, text) = (PowerRun.Unknown, $"{d.Device} has power again. It was stopped before OpenVP could see whether it answers.");
            else (result, text) = await Check(run, d, stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) { text = $"Restarting {d.Device} went wrong: {e.GetType().Name}."; }
        End(run, result, text, d);
    }

    private void End(PowerRun run, string result, string text, PowerDevice d)
    {
        Change(run.Id, r => r with { Phase = "done", Ended = _clock(), Result = result, Text = text });
        _processor.Slot(run.Slot).Log(result is PowerRun.Back or PowerRun.Unknown ? "Notice" : "Warning", text);
        Tell(run.Slot, "power.cycle", $"Slot {run.Slot}: {text}", run.Automatic ? null : run.By);
    }

    /// <summary>Switches a device on, again and again for a while. Null when it worked, else why not; then an alert is up and the power is still owed.</summary>
    private async Task<string?> TurnOn(PowerRun run, PowerDevice d)
    {
        var until = _clock() + KeepTrying;
        for (var n = 1; ; n++)
        {
            // When OpenVP is stopping there is one more try, which must not be cancelled with the rest.
            var last = _stop.IsCancellationRequested;
            var problem = await Send(run.Slot, d, d.On!, default).ConfigureAwait(false);
            if (problem == null) { Settled(run, d); return null; }
            if (n == 3 || (n < 3 && last)) Owed(run, d, problem);
            if (last || _clock() >= until) return problem;
            try { await _delay(TimeSpan.FromSeconds(n < 3 ? 5 : n < 6 ? 20 : 60), _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private static string AlertKey(PowerRun run) => $"{AlertKinds.PowerOwed}:{run.Slot}:{run.DeviceId}";

    private void Owed(PowerRun run, PowerDevice d, string problem) => _alerts?.Raise(new AlertCandidate(AlertKinds.PowerOwed, AlertKey(run), AlertSeverity.Critical, $"Slot {run.Slot}: {d.Device} may be without power",
        $"OpenVP switched it off to restart it and can't switch it on again: {problem} Switch it on by hand, or under Devices, Restart a device.", run.Slot, false, [new("Device", d.Device)]));

    private void Settled(PowerRun run, PowerDevice d)
    {
        lock (_gate)
        {
            for (var i = 0; i < _runs.Count; i++) if (_runs[i].Slot == run.Slot && _runs[i].DeviceId == run.DeviceId && _runs[i].Owed) _runs[i] = _runs[i] with { Owed = false };
            try { SaveRuns(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* at worst it is switched on once more */ }
        }
        _alerts?.Resolve(AlertKey(run), $"{d.Device} was switched on.");
    }

    /// <summary>Only switches a device on, for a person: after a restart that got stuck half-way, or because it is off. Null when it worked, else why not.</summary>
    public async Task<string?> SwitchOnAsync(int slot, string id, Principal? by, string who)
    {
        var d = Find(slot, id) ?? throw new PowerException(PowerRefusal.NotFound, "There is no such device whose power can be switched.");
        if (d.On == null) throw new PowerException(PowerRefusal.NotReady, "Its outlet has one command only, which switches it off first.");
        if (_locks?.Blocking(slot, by) is { } held) throw new PowerException(PowerRefusal.Locked, SlotLocks.Message(held));
        lock (_gate) if (d.DoNotCycle && !_runs.Any(r => r.Slot == slot && r.DeviceId == d.Id && r.Owed)) throw new PowerException(PowerRefusal.NotAllowed, $"{d.Device} is marked “do not cycle”.");
        lock (_gate) if (_runs.Any(r => r.Slot == slot && r.DeviceId == d.Id && r is { Running: true, Phase: not "on" })) throw new PowerException(PowerRefusal.Busy, $"{d.Device} is being restarted right now.");
        var problem = await Send(slot, d, d.On, _stop.Token).ConfigureAwait(false);
        if (problem == null) Settled(new PowerRun("", slot, d.Id, d.Device, who, false, _clock(), "on"), d);
        Tell(slot, "power.on", problem == null ? $"Switched {d.Device} on in slot {slot}" : $"Couldn't switch {d.Device} on in slot {slot}: {problem}", who);
        return problem;
    }

    /// <summary>Gives back the power that OpenVP had taken when it stopped. Call once, after the saved programs were restored.</summary>
    public void FinishOwed()
    {
        List<PowerRun> open;
        lock (_gate) open = _runs.Where(r => r.Owed || r.Running).ToList();
        foreach (var r in open)
        {
            Change(r.Id, x => x with { Phase = "on", Ended = null, Result = null });
            Track(async () =>
            {
                if (Find(r.Slot, r.DeviceId) is not { } d) { Change(r.Id, x => x with { Phase = "done", Owed = false, Ended = _clock(), Result = PowerRun.Failed, Text = "OpenVP stopped while it was being restarted, and it isn't set up any more. Look whether it has power." }); return; }
                var on = r.Owed && d.On != null ? await TurnOn(r, d).ConfigureAwait(false) : null;
                End(r, on == null ? PowerRun.Unknown : PowerRun.Failed, on == null ? r.Owed ? $"OpenVP had stopped while {d.Device} was being restarted, and switched it on now." : $"OpenVP had stopped while {d.Device} was being restarted."
                    : $"{d.Device} was switched off before OpenVP stopped and can't be switched on: {on}", d);
            });
        }
    }

    private async Task<string?> Send(int slot, PowerDevice d, PowerAction a, CancellationToken cancel)
    {
        if (a.Kind != PowerAction.Signal) return await Network.SendAsync(a, d.Username, d.NeedsPassword ? PasswordOf(slot, d) : null, d.AnyCertificate, cancel).ConfigureAwait(false);
        if (SignalProblem(slot, a) is { } problem) return problem;
        var s = _processor.Slot(slot);
        try
        {
            var c = PanelControls.Resolve(s, a.Control!);
            if (!a.Value!.Equals(PowerAction.Pulse, StringComparison.OrdinalIgnoreCase)) return s.ForceSignal(c.Drive, PanelControls.ParseValue(c.SigKind, a.Value)) ? null : $"The program has no {c.Label} any more.";
            if (!s.ForceSignal(c.Drive, SigValue.True)) return $"The program has no {c.Label} any more.";
            try { await Task.Delay(PlaybookAction.DefaultHoldMs, CancellationToken.None).ConfigureAwait(false); } finally { s.ForceSignal(c.Drive, SigValue.False); }
            return null;
        }
        catch (Exception e) when (e is ControlNotFoundException or FormatException) { return e.Message; }
    }

    private string? SignalProblem(int slot, PowerAction a)
    {
        var s = _processor.Slot(slot);
        if (s.State != SlotState.Running) return $"The program in slot {slot} isn't running, so its signal {a.Control} does nothing.";
        try
        {
            var c = PanelControls.Resolve(s, a.Control!);
            if (a.Value!.Equals(PowerAction.Pulse, StringComparison.OrdinalIgnoreCase)) return c.SigKind == SigKind.Digital ? null : $"{c.Label} isn't digital, so it can't be pulsed.";
            PanelControls.ParseValue(c.SigKind, a.Value);
            return null;
        }
        catch (Exception e) when (e is ControlNotFoundException or FormatException) { return e.Message; }
    }

    // ------------------------------------------------------------------ is it back

    private DeviceWatchView? WatchOf(int slot, PowerDevice d) => _processor.Slot(slot).Io.DeviceWatches.Find(d.Watch ?? d.Device);

    private async Task<(string, string)> Check(PowerRun run, PowerDevice d, CancellationToken cancel)
    {
        var since = _clock();
        if (WatchOf(run.Slot, d) == null) return (PowerRun.Unknown, $"{d.Device} has power again. No watched device tells whether it answers.");
        Change(run.Id, r => r with { Phase = "checking" });
        while (true)
        {
            var w = WatchOf(run.Slot, d);
            if (w == null || w.State == DeviceWatchState.Off) return (PowerRun.Unknown, $"{d.Device} has power again. It isn't watched any more, so nothing tells whether it answers.");
            if (w.AnsweredBy is { } other) return (PowerRun.Unknown, $"{d.Device} has power again. Whether it answers can't be told: {other} answers in its place.");
            if (w.State == DeviceWatchState.Healthy && w.LastReply > since) return (PowerRun.Back, $"{d.Device} was restarted and is answering again.");
            if (_clock() - since >= TimeSpan.FromSeconds(d.CheckSeconds))
                return w.State == DeviceWatchState.NotAnswering ? (PowerRun.NotBack, $"{d.Device} was restarted and still isn't answering after {d.CheckSeconds} s.")
                    : (PowerRun.Unknown, $"{d.Device} has power again. The program hasn't talked to it enough to tell whether it answers.");
            try { await _delay(TimeSpan.FromSeconds(2), cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return (PowerRun.Unknown, $"{d.Device} has power again. It was stopped before OpenVP could see whether it answers."); }
        }
    }

    private void Tell(int slot, string action, string text, string? who) { try { Noted?.Invoke(slot, action, text, who); } catch (Exception) { /* a listener can't stop it */ } }

    /// <summary>Gives power that is off now back before OpenVP stops, as far as a few seconds allow. Dispose it before the programs stop.</summary>
    public void Dispose()
    {
        Task[] open;
        lock (_gate) { if (_disposed) return; _disposed = true; open = _tasks.Where(t => !t.IsCompleted).ToArray(); }
        _stop.Cancel();
        try { Task.WaitAll(open, TimeSpan.FromSeconds(12)); } catch (AggregateException) { }
    }
}
