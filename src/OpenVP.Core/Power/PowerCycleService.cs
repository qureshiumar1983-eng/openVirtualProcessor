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
/// the power goes, with how the device is switched on again, so the limits hold over a restart of OpenVP, and power that was taken is given back even if OpenVP stopped in
/// between or the slot's files were replaced. While a device may be without power OpenVP goes on trying, with an alert.
/// </summary>
public sealed class PowerCycleService : IDisposable
{
    public const int MaxPerSlot = 40, MaxRuns = 300;
    /// <summary>The least time between two restarts of one device.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(5);
    /// <summary>How long OpenVP tries every minute or faster to switch a device on. After that it tries <see cref="Again"/> and again, until it is on.</summary>
    public static readonly TimeSpan KeepTrying = TimeSpan.FromMinutes(30), Again = TimeSpan.FromMinutes(10);
    /// <summary>For a person: a panel touched this lately means that someone may be there.</summary>
    public static readonly TimeSpan InUseFor = TimeSpan.FromMinutes(15);

    private sealed class DeviceFile { public List<PowerDevice?>? Devices { get; set; } }
    private sealed record Secret(string To, string Value);

    private readonly Processor _processor;
    private readonly SecretStore _secrets;
    private readonly HumanMarks _marks;
    private readonly SlotLocks? _locks;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, string?>? _busy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SteadyTime _time;
    private readonly PowerRecord _record;
    private readonly object _gate = new();   // the runs, the tasks and saving
    private readonly object _edit = new();   // the devices' files
    private readonly List<PowerRun> _runs = [];   // oldest first
    private readonly List<PowerRun> _elsewhere = []; // of slots this processor doesn't have now; kept as they are
    private readonly Dictionary<string, SteadyMark> _began = new(); // of each run, by its id
    private readonly HashSet<string> _unsure = []; // runs whose time can't be right, so nobody knows whether it was minutes ago
    private readonly Dictionary<string, PowerDevice> _how; // how to switch on what is owed, by the run's id
    private readonly Dictionary<(int, string), SteadyMark> _tried = new(); // the last try for a device that is owed its power
    private readonly HashSet<(int, string)> _trying = [];
    private readonly Timer _timer;
    private readonly List<Task> _tasks = [];
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    /// <summary>For the activity feed: slot, action, text, and who (null: OpenVP by itself).</summary>
    public event Action<int, string, string, string?>? Noted;

    public PowerNetwork Network { get; }
    /// <summary>Says that a room is in use: slot, how long it has to have been quiet, and the device it is about.</summary>
    public Func<int, TimeSpan, string?, string?>? InUse { get; set; }
    /// <summary>The same for what OpenVP does by itself, which looks at more; null: <see cref="InUse"/>.</summary>
    public Func<int, TimeSpan, string?, string?>? InUseUnattended { get; set; }
    /// <summary>Why nobody could tell whether somebody is in a room, or null. Then OpenVP doesn't take power by itself there. Slot, and the device it is about.</summary>
    public Func<int, string?, string?>? CantTell { get; set; }
    /// <summary>Whether a device of the room model is a projector, by its name.</summary>
    public Func<int, string, bool>? IsProjector { get; set; }
    /// <summary>Why the record of earlier runs couldn't be read, or null. Then nothing is switched until a person has looked: the limits can't be kept.</summary>
    public string? LoadError { get; private set; }

    private const string RecordKey = AlertKinds.PowerOwed + ":record";

    /// <param name="busy">Why a slot shouldn't be disturbed now (a check runs in it), or null.</param>
    /// <param name="uptime">For tests: how long OpenVP has been running, when that should differ from what <paramref name="clock"/> does.</param>
    public PowerCycleService(Processor processor, SecretStore secrets, SlotLocks? locks = null, AlertEngine? alerts = null, Func<int, string?>? busy = null, PowerNetwork? network = null,
        Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<TimeSpan>? uptime = null)
    {
        _marks = HumanMarks.Open(processor.DataDirectory);
        _processor = processor; _secrets = secrets; _locks = locks; _alerts = alerts; _busy = busy;
        Network = network ?? new PowerNetwork(processor.DataDirectory);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _time = new SteadyTime(clock, uptime);
        _delay = delay ?? Task.Delay;
        _record = new PowerRecord(processor.DataDirectory);
        var loaded = _record.Load();
        _how = loaded.How;
        foreach (var r in loaded.Runs) (processor.IsValidSlot(r.Slot) ? _runs : _elsewhere).Add(r);
        var now = _clock();
        foreach (var r in _runs) { _began[r.Id] = new SteadyMark(_time, r.Started); if (r.Started > now) _unsure.Add(r.Id); }
        if (loaded.Lost)
        {
            LoadError = "The record of what OpenVP switched can't be read, and neither can its second copy. So OpenVP doesn't know which devices it left without power, and it can't keep the limits: it switches nothing. Look whether every device has power, then say so under Devices, Restart a device.";
            _alerts?.Raise(new AlertCandidate(AlertKinds.PowerOwed, RecordKey, AlertSeverity.Critical, "OpenVP doesn't know which devices it left without power", LoadError + " Keep the files power/runs.json and power/runs.copy.json: they may still show it."));
        }
        else lock (_gate) if (loaded.Second || _unsure.Count > 0) { Straighten(); TrySaveRuns(); }
        _timer = new Timer(_ => { try { Tick(); } catch (Exception) { /* the next one tries again */ } }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>A person has looked whether every device has power, after neither copy of the record could be read: OpenVP may switch again, with a new record. False when there was nothing to say.</summary>
    public bool StartOver(string who)
    {
        lock (_gate)
        {
            if (LoadError == null) return false;
            _record.StartOver();
            LoadError = null;
        }
        _alerts?.Resolve(RecordKey, $"{who} looked whether every device has power.");
        return true;
    }

    // With the gate held. The computer's clock was set, so the times of the runs are moved with it: a limit neither lasts for years nor ends early, also after a restart.
    private void Straighten()
    {
        var now = _clock();
        var moved = false;
        for (var i = 0; i < _runs.Count; i++)
        {
            var r = _runs[i];
            var when = now - _began[r.Id].Age;
            if (r.Started <= now && (r.Started - when).Duration() < TimeSpan.FromMinutes(2)) continue;
            _runs[i] = r with { Started = when, Ended = r.Ended is not { } e ? null : when + (e - r.Started) is var end && end > now ? now : end };
            moved = true;
        }
        if (moved) TrySaveRuns();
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
            var owed = OwedRun(slot, d.Id);
            if (owed != null && d.On == null) throw new ArgumentException("Its power may be off, and OpenVP still has to switch it on. Say how, or switch it on first.");
            if (owed != null && d.NeedsPassword && string.IsNullOrEmpty(password) && PasswordOf(slot, d) == null) throw new ArgumentException("Its power may be off, and OpenVP still has to switch it on. Enter the password too.");
            var f = FileOf(slot);
            if (error != null && File.Exists(f)) File.Copy(f, f + ".bad", true);
            Write(slot, [.. devices.Where(x => x.Id != d.Id), d]);
            var name = SecretName(slot, d.Id);
            if (password is { Length: > 0 }) _secrets.Set(name, JsonSerializer.Serialize(new Secret(d.Destinations, password)));
            // One that was entered for another place must not go to this one.
            else if (_secrets.Has(name) && (password != null || !d.NeedsPassword || PasswordOf(slot, d) == null)) _secrets.Set(name, null);
            // What a person corrects now is how it is switched on from now on.
            if (owed != null) lock (_gate) { foreach (var r in _runs.Where(r => r.Slot == slot && r.DeviceId == d.Id && r.Owed)) _how[r.Id] = d; TrySaveRuns(); }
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
        lock (_gate)
        {
            Straighten();
            var mine = _runs.Where(r => r.Slot == slot && r.DeviceId == d.Id).ToList();
            if (mine.Any(r => r.Running)) return new(PowerRefusal.Busy, $"{d.Device} is being restarted right now.");
            if (mine.Any(r => r.Owed)) return new(PowerRefusal.NotReady, $"{d.Device} may still be without power from the last time. Switch it on first.");
            if (mine.Count(r => _began[r.Id].Age < TimeSpan.FromDays(1)) >= d.MaxPerDay) return new(PowerRefusal.Limit, $"{d.Device} was already restarted {d.MaxPerDay} times in 24 hours, which is its limit.");
            // When the clock was wrong it counts for the day; that it was minutes ago is held against OpenVP only, not against a person.
            if (mine.Any(r => _began[r.Id].Age < Gap && (automatic || !_unsure.Contains(r.Id)))) return new(PowerRefusal.Limit, $"{d.Device} was restarted less than {Gap.TotalMinutes:0} minutes ago. Give it time.");
        }
        if (automatic && CantTell?.Invoke(slot, d.Device) is { } blind) return new(PowerRefusal.NotReady, blind);
        if ((automatic || !evenIfInUse) && (automatic ? InUseUnattended ?? InUse : InUse)?.Invoke(slot, InUseFor, d.Device) is { } used) return new(PowerRefusal.InUse, used);
        return null;
    }

    // ------------------------------------------------------------------ doing it

    /// <summary>The runs of a slot, newest first.</summary>
    public IReadOnlyList<PowerRun> Runs(int slot) { lock (_gate) { Straighten(); return _runs.Where(r => r.Slot == slot).Reverse().ToList(); } }

    // The last run that owes this device its power.
    private PowerRun? OwedRun(int slot, string id) { lock (_gate) return _runs.LastOrDefault(r => r.Slot == slot && r.Owed && r.DeviceId == id); }

    /// <summary>The devices of a slot that may be without power because of OpenVP, also those that aren't set up any more.</summary>
    public IReadOnlyList<PowerRun> Owing(int slot) { lock (_gate) return _runs.Where(r => r.Slot == slot && r.Owed).GroupBy(r => r.DeviceId).Select(g => g.Last()).ToList(); }

    /// <summary>Why a slot's files mustn't be replaced now, or null.</summary>
    public string? WhyKeep(int slot) => Owing(slot) is { Count: > 0 } owing
        ? $"OpenVP switched off {string.Join(" and ", owing.Select(r => r.Device))} in slot {slot} and hasn't been able to switch {(owing.Count == 1 ? "it" : "them")} on again yet. Switch {(owing.Count == 1 ? "it" : "them")} on first, under Devices, Restart a device, or say there that {(owing.Count == 1 ? "it has" : "they have")} power." : null;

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
            _began[run.Id] = new SteadyMark(_time);
            if (run.Owed) _how[run.Id] = d;
            // What a limit still counts stays.
            while (_runs.Count > MaxRuns && _runs.FindIndex(r => !r.Running && !r.Owed && _began[r.Id].Age > TimeSpan.FromDays(1)) is >= 0 and var i) { _began.Remove(_runs[i].Id); _unsure.Remove(_runs[i].Id); _runs.RemoveAt(i); }
            try { SaveRuns(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _runs.Remove(run); _began.Remove(run.Id); _how.Remove(run.Id); throw new PowerException(PowerRefusal.NotReady, $"It couldn't be written down, so nothing was switched: {e.Message}"); }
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
    private void SaveRuns() { if (LoadError == null) _record.Save([.. _elsewhere, .. _runs], _how); } // what can't be read isn't written over
    private void TrySaveRuns() { try { SaveRuns(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it is in memory, and at worst a device is switched on once more */ } }

    private PowerRun Change(string id, Func<PowerRun, PowerRun> to)
    {
        lock (_gate)
        {
            var i = _runs.FindIndex(r => r.Id == id);
            _runs[i] = to(_runs[i]);
            TrySaveRuns();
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
                if (await TurnOn(run).ConfigureAwait(false) is { } on)
                {
                    End(run, PowerRun.Failed, $"{d.Device} was switched off and couldn't be switched on again: {on} OpenVP tries again every {Again.TotalMinutes:0} minutes.");
                    return;
                }
            }
            if (off != null) text = $"The power of {d.Device} couldn't be switched off: {off}";
            else if (stop.IsCancellationRequested) (result, text) = (PowerRun.Unknown, $"{d.Device} has power again. It was stopped before OpenVP could see whether it answers.");
            else (result, text) = await Check(run, d, stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) { text = $"Restarting {d.Device} went wrong: {e.GetType().Name}."; }
        End(run, result, text);
    }

    private void End(PowerRun run, string result, string text)
    {
        lock (_gate) if (Change(run.Id, r => r with { Phase = "done", Ended = _clock(), Result = result, Text = text }).Owed) _tried[(run.Slot, run.DeviceId)] = new SteadyMark(_time);
        Arm();
        _processor.Slot(run.Slot).Log(result is PowerRun.Back or PowerRun.Unknown ? "Notice" : "Warning", text);
        Tell(run.Slot, "power.cycle", $"Slot {run.Slot}: {text}", run.Automatic ? null : run.By);
    }

    /// <summary>Switches a device on, again and again for a while. Null when it worked, else why not; then an alert is up and the power is still owed.</summary>
    private async Task<string?> TurnOn(PowerRun run)
    {
        var began = new SteadyMark(_time);
        for (var n = 1; ; n++)
        {
            // When OpenVP is stopping there is one more try, which must not be cancelled with the rest.
            var last = _stop.IsCancellationRequested;
            var (problem, lost) = await TryOn(run).ConfigureAwait(false);
            if (problem == null) return null;
            if (n == 3 || (n < 3 && (last || lost))) Owed(run, problem);
            if (last || lost || began.Age >= KeepTrying) return problem;
            try { await _delay(TimeSpan.FromSeconds(n < 3 ? 5 : n < 6 ? 20 : 60), _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>One try. Null: it is on, or somebody has said so meanwhile. Lost: nothing says how, so trying at once again is no use.</summary>
    private async Task<(string? Problem, bool Lost)> TryOn(PowerRun run)
    {
        if (OwedRun(run.Slot, run.DeviceId) == null) return (null, false);
        if (HowOn(run.Slot, run.DeviceId) is not { } d) return ("It isn't set up any more, so OpenVP doesn't know how.", true);
        string? problem;
        try { problem = await Send(run.Slot, d, d.On!, default).ConfigureAwait(false); }
        catch (Exception e) { problem = $"{e.GetType().Name}."; }
        if (problem == null) Settled(run.Slot, run.DeviceId, $"{run.Device} was switched on.");
        return (problem, false);
    }

    // What was written down when it was switched off; runs from before that was kept have only the slot's file.
    private PowerDevice? HowOn(int slot, string id)
    {
        lock (_gate) if (_runs.LastOrDefault(r => r.Slot == slot && r.DeviceId == id && r.Owed && _how.ContainsKey(r.Id)) is { } run && _how[run.Id].On != null) return _how[run.Id];
        return Devices(slot).Devices.FirstOrDefault(d => d.Id == id) is { On: not null } now ? now : null;
    }

    private static string AlertKey(int slot, string device) => $"{AlertKinds.PowerOwed}:{slot}:{device}";

    private void Owed(PowerRun run, string problem)
    {
        if (OwedRun(run.Slot, run.DeviceId) == null) return; // somebody has said meanwhile that it has power
        _alerts?.Raise(new AlertCandidate(AlertKinds.PowerOwed, AlertKey(run.Slot, run.DeviceId), AlertSeverity.Critical, $"Slot {run.Slot}: {run.Device} may be without power",
        $"OpenVP switched it off to restart it and can't switch it on again: {problem} It goes on trying. Switch it on by hand and say so under Devices, Restart a device.", run.Slot, false, [new("Device", run.Device)]));
    }

    private void Settled(int slot, string device, string text)
    {
        lock (_gate)
        {
            for (var i = 0; i < _runs.Count; i++) if (_runs[i].Slot == slot && _runs[i].DeviceId == device && _runs[i].Owed) { _how.Remove(_runs[i].Id); _runs[i] = _runs[i] with { Owed = false }; }
            _tried.Remove((slot, device));
            TrySaveRuns();
        }
        _alerts?.Resolve(AlertKey(slot, device), text);
        Arm();
    }

    // Without a device that is owed its power nothing runs.
    private void Arm()
    {
        bool any; lock (_gate) any = !_disposed && _runs.Any(r => r is { Owed: true, Running: false });
        var every = any ? TimeSpan.FromSeconds(30) : Timeout.InfiniteTimeSpan;
        try { _timer.Change(every, every); } catch (ObjectDisposedException) { }
    }

    /// <summary>Tries again for every device that is still owed its power and whose last try is <see cref="Again"/> ago. The service's own timer calls it while there is one.</summary>
    public void Tick()
    {
        var due = new List<PowerRun>();
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var g in _runs.Where(r => r.Owed).GroupBy(r => (r.Slot, r.DeviceId)))
            {
                if (g.Any(r => r.Running) || _trying.Contains(g.Key) || (_tried.TryGetValue(g.Key, out var last) && last.Age < Again)) continue;
                _trying.Add(g.Key);
                due.Add(g.Last());
            }
        }
        foreach (var r in due)
            Track(async () =>
            {
                try
                {
                    var (problem, _) = await TryOn(r).ConfigureAwait(false);
                    if (problem != null) Owed(r, problem);
                    else Tell(r.Slot, "power.on", $"Switched {r.Device} on in slot {r.Slot}, after it had been without power", null);
                }
                finally { lock (_gate) { _trying.Remove((r.Slot, r.DeviceId)); if (OwedRun(r.Slot, r.DeviceId) != null) _tried[(r.Slot, r.DeviceId)] = new SteadyMark(_time); } }
            });
    }

    /// <summary>A person says that a device has power, because they looked or switched it on by hand: OpenVP stops trying. False when it wasn't owed any.</summary>
    public bool HasPower(int slot, string id, string who)
    {
        if (OwedRun(slot, id) is not { } run) return false;
        lock (_gate) if (_runs.Any(r => r.Slot == slot && r.DeviceId == id && r is { Running: true, Phase: not "on" })) throw new PowerException(PowerRefusal.Busy, $"{run.Device} is being restarted right now.");
        Settled(slot, id, $"{who} says that {run.Device} has power.");
        Tell(slot, "power.on", $"{who} says that {run.Device} in slot {slot} has power", who);
        return true;
    }

    /// <summary>Only switches a device on, for a person: after a restart that got stuck half-way, or because it is off. Null when it worked, else why not.</summary>
    public async Task<string?> SwitchOnAsync(int slot, string id, Principal? by, string who)
    {
        // For one that may be off: as it was when it was switched off, whatever the slot's files say now.
        var d = Owing(slot).FirstOrDefault(r => r.DeviceId == id) is { } owed ? HowOn(slot, id) ?? throw new PowerException(PowerRefusal.NotFound, $"{owed.Device} isn't set up any more, so OpenVP can't switch it on. Switch it on by hand, then say here that it has power.")
            : Find(slot, id) ?? throw new PowerException(PowerRefusal.NotFound, "There is no such device whose power can be switched.");
        if (d.On == null) throw new PowerException(PowerRefusal.NotReady, "Its outlet has one command only, which switches it off first.");
        if (_locks?.Blocking(slot, by) is { } held) throw new PowerException(PowerRefusal.Locked, SlotLocks.Message(held));
        if (d.DoNotCycle && OwedRun(slot, d.Id) == null) throw new PowerException(PowerRefusal.NotAllowed, $"{d.Device} is marked “do not cycle”.");
        lock (_gate) if (_runs.Any(r => r.Slot == slot && r.DeviceId == d.Id && r is { Running: true, Phase: not "on" })) throw new PowerException(PowerRefusal.Busy, $"{d.Device} is being restarted right now.");
        var problem = await Send(slot, d, d.On, _stop.Token).ConfigureAwait(false);
        if (problem == null) Settled(slot, d.Id, $"{d.Device} was switched on.");
        Tell(slot, "power.on", problem == null ? $"Switched {d.Device} on in slot {slot}" : $"Couldn't switch {d.Device} on in slot {slot}: {problem}", who);
        return problem;
    }

    /// <summary>Gives back the power that OpenVP had taken when it stopped. Call once, after the saved programs were restored.</summary>
    public void FinishOwed()
    {
        List<PowerRun> open;
        lock (_gate) open = _runs.Where(r => r.Owed || r.Running).GroupBy(r => (r.Slot, r.DeviceId)).SelectMany(g =>
        {
            foreach (var old in g.SkipLast(1).Where(r => r.Running).ToList()) Change(old.Id, x => x with { Phase = "done", Ended = _clock(), Result = PowerRun.Unknown, Text = $"OpenVP had stopped while {old.Device} was being restarted." });
            return g.TakeLast(1);
        }).ToList();
        foreach (var r in open)
        {
            var owed = OwedRun(r.Slot, r.DeviceId) != null;
            Change(r.Id, x => x with { Phase = "on", Ended = null, Result = null });
            Track(async () =>
            {
                var on = owed ? await TurnOn(r).ConfigureAwait(false) : null;
                End(r, on == null ? PowerRun.Unknown : PowerRun.Failed, on == null ? owed ? $"OpenVP had stopped while {r.Device} was being restarted, and it was switched on now." : $"OpenVP had stopped while {r.Device} was being restarted."
                    : $"{r.Device} was switched off before OpenVP stopped and can't be switched on: {on} Look whether it has power.");
            });
        }
    }

    private async Task<string?> Send(int slot, PowerDevice d, PowerAction a, CancellationToken cancel)
    {
        if (d.NeedsPassword && PasswordOf(slot, d) == null) return $"The password for switching {d.Device} is missing. Enter it again.";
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
        _timer.Dispose();
        _stop.Cancel();
        try { Task.WaitAll(open, TimeSpan.FromSeconds(12)); } catch (AggregateException) { }
        lock (_gate) Straighten();
    }
}
