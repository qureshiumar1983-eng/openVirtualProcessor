using System.Collections.Frozen;
using System.Globalization;
using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Hub;

namespace OpenVP.Core.Rooms;

/// <summary>What a person changes about a device's counters. Null leaves a field as it is; a limit of 0 takes it away.</summary>
/// <param name="Hours">What the hours are now, for instance what the device's own menu says, or 0 after a new lamp.</param>
public sealed record WearChange(double? Hours = null, double? HoursLimit = null, double? Movements = null, double? MovementsLimit = null);

/// <summary>
/// History and wear (docs/history-and-wear.md): hours on, power cycles, source use, movements and faults of the devices in each room, counted from the
/// room model's confirmed feedback. Looks once a second whether something changed and reads the room only then, or every <see cref="Every"/>. Only time in
/// which the program ran and the feedback was known is counted; the rest is a gap, and nothing is filled in. It never acts on a room.
/// <para>To read it: <see cref="Get"/> for a room with its days and faults, <see cref="Days"/> and <see cref="Faults"/> for one of those.</para>
/// </summary>
public sealed class RoomWearService : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(20);
    /// <summary>When two looks are further apart than this (the computer slept, the clock was set), the time between them is a gap.</summary>
    public static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5), UptimeKept = TimeSpan.FromMinutes(5);
    private const string Power = RoomMeaning.Power, Position = RoomMeaning.Position;

    /// <summary>What one look at a room found.</summary>
    private sealed record Look(DateTimeOffset At, Dictionary<string, Now> Devices);
    /// <param name="On">Null: not known.</param>
    private sealed record Now(string Name, string Kind, IReadOnlyList<string> Roles, bool? On, string? Source, string? Position, string? Error, bool? Offline, bool? Silent, string? Why);

    private sealed class Room(ProgramSlot slot)
    {
        public readonly ProgramSlot Slot = slot;
        public readonly object Gate = new();
        public WearFile File = new();
        public string? Problem;
        public Look? Last;
        public Dictionary<string, Now> Shown = new();
        public string? NotCounting;
        public DateTimeOffset LastRead = DateTimeOffset.MinValue, Saved;
        public DateTimeOffset? Running;
        public bool Unsaved, Listening;
        public readonly HashSet<string> Raised = new();
        // Written on the slot's thread.
        public volatile bool Changed, Restarted;
        public volatile FrozenSet<string> Signals = FrozenSet<string>.Empty;
        public Action<TraceEvent>? OnTrace;
        public Action<ProgramSlot>? OnState;
    }

    private readonly Processor _processor;
    private readonly RoomModels _rooms;
    private readonly AlertEngine? _alerts;
    private readonly DeviceFaultEngine? _faults;
    private readonly Func<DateTimeOffset, DateTimeOffset, UptimeReport>? _uptime;
    private readonly Func<int, string>? _nameOf;
    private readonly Func<int, string?>? _busy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _settle;
    private readonly RoomWearStore _store;
    private readonly Room[] _slots;
    private readonly Timer? _timer;
    private readonly object _uptimeGate = new();
    private readonly Dictionary<int, (DateTimeOffset At, UptimeReport Report)> _uptimes = new();
    private int _ticking;
    private volatile bool _disposed;

    public TimeZoneInfo Zone { get; }

    /// <summary>A device reached its service life: slot and a sentence, for the activity feed.</summary>
    public event Action<int, string>? Noted;

    /// <param name="uptime">The uptime history (<see cref="UptimeStore.Report"/>), or null when it isn't kept.</param>
    /// <param name="busy">Says "replaying" while a recording is played into the slot: that isn't the room.</param>
    /// <param name="settle">How long a program may run before its feedback is believed: until then it may still show what it starts with.</param>
    public RoomWearService(Processor processor, RoomModels rooms, AlertEngine? alerts = null, DeviceFaultEngine? faults = null, Func<DateTimeOffset, DateTimeOffset, UptimeReport>? uptime = null,
        Func<int, string>? nameOf = null, Func<int, string?>? busy = null, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null, TimeSpan? settle = null, bool autoStart = true)
    {
        (_processor, _rooms, _alerts, _faults, _uptime, _nameOf, _busy) = (processor, rooms, alerts, faults, uptime, nameOf, busy);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Zone = zone ?? TimeZoneInfo.Local;
        _settle = settle ?? TimeSpan.FromMinutes(1);
        _store = new RoomWearStore(processor.DataDirectory);
        _slots = processor.Slots.Select(s => new Room(s)).ToArray();
        foreach (var r in _slots)
        {
            Load(r);
            r.OnTrace = e => { if (r.Signals.Contains(e.Signal)) r.Changed = true; };
            r.OnState = _ => { r.Restarted = true; r.Changed = true; };
            r.Slot.StateChanged += r.OnState;
        }
        if (autoStart) _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private Room Of(int slot) => _slots[_processor.Slot(slot).Number - 1];
    private DateOnly DayOf(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, Zone).DateTime);
    private DateTimeOffset StartOf(DateOnly d)
    {
        var local = d.ToDateTime(TimeOnly.MinValue);
        while (Zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    private void Load(Room r)
    {
        (r.File, r.Problem) = _store.Load(r.Slot.Number);
        r.Last = null; r.LastRead = DateTimeOffset.MinValue; r.Saved = _clock(); r.Unsaved = false; r.Raised.Clear();
        if (r.Problem != null) r.Slot.Log("Warning", r.Problem);
    }

    /// <summary>Reads everything from disk again (after an import).</summary>
    public void Reload() { foreach (var r in _slots) lock (r.Gate) Load(r); }

    // ------------------------------------------------------------------ counting

    /// <summary>One look at every room that needs one. The timer calls it once a second; never on a slot's thread.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try { foreach (var r in _slots) Try(r, () => Step(r)); }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    private static void Try(Room r, Action a)
    {
        try { a(); }
        catch (Exception e)
        {
            var text = $"History and wear couldn't be counted: {e.Message}";
            if (r.Problem != text) r.Slot.Log("Warning", r.Problem = text);
            r.Last = null;
        }
    }

    private void Step(Room r)
    {
        var now = _clock();
        List<Action> tell = [];
        lock (r.Gate)
        {
            if (_disposed) return;
            if (r.Restarted) { r.Restarted = false; Count(r, now); r.Last = null; r.Running = null; }
            if (!r.Changed && r.Last != null && now >= r.LastRead && now - r.LastRead < Every && DayOf(now) == r.File.Today) return;
            if (!r.Changed && r.Last == null && now >= r.LastRead && now - r.LastRead < TimeSpan.FromSeconds(5)) return;
            r.Changed = false;
            r.LastRead = now;

            Count(r, now);
            var look = LookAt(r, now);
            if (look != null)
            {
                if (r.File.Since == null) { r.File.Since = now; r.File.Today = DayOf(now); }
                Turn(r, now);
                Compare(r, look);
            }
            else if (r.File.Since != null) Turn(r, now);
            r.Last = look;
            Remind(r, tell);
            if (r.Unsaved && (now - r.Saved >= SaveEvery || now < r.Saved)) Save(r, now);
        }
        foreach (var t in tell) t();
    }

    private void Save(Room r, DateTimeOffset now)
    {
        r.Saved = now;
        if (_store.Save(r.Slot.Number, r.File) is { } why)
        {
            var text = $"History and wear couldn't be saved: {why}";
            if (r.Problem != text) r.Slot.Log("Warning", r.Problem = text);
        }
        else { r.Unsaved = false; if (r.Problem?.StartsWith("History and wear", StringComparison.Ordinal) == true) r.Problem = null; }
    }

    /// <summary>Closes the day when another one began.</summary>
    private void Turn(Room r, DateTimeOffset now)
    {
        var f = r.File;
        var today = DayOf(now);
        // A clock set back a little stays in the same day; one set back a lot starts over at the right date.
        if (today == f.Today || (today < f.Today && today.AddDays(1) >= f.Today)) return;
        if ((f.Watched > 0 || f.TodayDevices.Values.Any(t => !t.Empty)) && _store.AppendDay(r.Slot.Number, f.Day()) is { } why) r.Slot.Log("Warning", $"A day of history and wear couldn't be saved: {why}");
        f.Today = today; f.Watched = 0; f.TodayDevices.Clear();
        Save(r, now);
    }

    private static void Add(WearFile f, string id, Action<WearTally> add)
    {
        add(f.Devices[id].Total);
        if (!f.TodayDevices.TryGetValue(id, out var t)) f.TodayDevices[id] = t = new();
        add(t);
    }

    /// <summary>The time since the last look, for what it found then.</summary>
    private static void Count(Room r, DateTimeOffset now)
    {
        if (r.Last is not { } last) return;
        var step = now - last.At;
        r.Last = last with { At = now };
        if (step <= TimeSpan.Zero || step > MaxStep) return;
        var s = step.TotalSeconds;
        r.File.Watched += s;
        r.Unsaved = true;
        foreach (var (id, d) in last.Devices)
        {
            if (d.On is { } on) Add(r.File, id, t => { t.KnownSeconds += s; if (on) t.OnSeconds += s; });
            // A display that is off isn't using its input.
            if (d.Source is { } source && (d.On ?? !d.Roles.Contains(Power))) Add(r.File, id, t => t.Use(source, s));
        }
    }

    /// <summary>What the room says now, or null when it can't be believed; then <see cref="Room.NotCounting"/> says why.</summary>
    private Look? LookAt(Room r, DateTimeOffset now)
    {
        var slot = r.Slot;
        var n = slot.Number;
        var model = _rooms.Get(n);
        var roles = (model?.AllRoles() ?? []).Where(x => !x.Role.IsCommand && x.Role.Origin.Confirmed && x.Device?.Origin.Confirmed != false
            && x.Role.Meaning is not (RoomMeaning.Volume or RoomMeaning.Mute)).ToList();
        Listen(r, roles.SelectMany(x => x.Role.Controls()).Select(c => RoomSignals.NameOf(c, false)));
        if (model == null || (roles.Count == 0 && !model.DeviceList.Any(d => d.Origin.Confirmed)))
        {
            r.Shown = new();
            r.NotCounting = "Nothing in the room model has been confirmed yet.";
            return null;
        }
        if (r.File.Revision != model.Revision)
        {
            // The same signal may mean something else now, so a difference from before isn't an event.
            foreach (var d in r.File.Devices.Values) d.Last.Clear();
            r.File.Revision = model.Revision;
        }
        if (slot.State != SlotState.Running) r.Running = null; else r.Running ??= now;
        r.NotCounting = r.Running is not { } since ? "The program isn't running."
            : now >= since && now - since < _settle ? "The program has just started."
            : !slot.Clock.IsPlain ? "The slot runs on a test clock."
            : slot.Stepper.IsPaused ? "The program is paused in the debugger."
            : _busy?.Invoke(n) == "replaying" ? "A recording is being replayed."
            : null;
        var state = _rooms.State(n);
        r.NotCounting ??= state.Problem;

        var watches = slot.Io.DeviceWatches.Active ? slot.Io.DeviceWatches.Check() : [];
        var tables = slot.Io.ErrorTables.All.Count > 0 ? _faults?.Devices(n) ?? [] : [];
        var found = new Dictionary<string, Now>();
        if (state.Room.Any(i => i.Meaning is Power or RoomMeaning.Source or RoomMeaning.Error))
            found[RoomModel.RoomOwner] = Read(string.IsNullOrWhiteSpace(model.Name) ? "The room" : model.Name, "room", state.Room, null, [], []);
        foreach (var d in state.Devices)
        {
            var def = model.DeviceList.First(x => x.Id == d.Id);
            found[d.Id] = Read(d.Name, d.Kind, d.Items, Simulated(slot, def.Connection),
                watches.Where(w => FleetReporter.SameDevice(slot, w.Watch, def.Connection)).Select(w => w.State).ToList(),
                tables.Where(t => t.Link.Enabled && Same(slot, t.Link, def.Connection)).ToList());
        }
        r.Shown = found;
        return r.NotCounting == null ? new Look(now, found) : null;
    }

    private void Listen(Room r, IEnumerable<string> signals)
    {
        r.Signals = signals.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var on = r.Signals.Count > 0 && !_disposed;
        if (on == r.Listening) return;
        if (on) r.Slot.Traced += r.OnTrace!; else r.Slot.Traced -= r.OnTrace!;
        r.Listening = on;
    }

    private static Now Read(string name, string kind, IReadOnlyList<RoomStateItem> items, string? simulated, IReadOnlyList<DeviceWatchState> watches, IReadOnlyList<FaultDeviceView> tables)
    {
        var roles = items.Where(i => i.Meaning is not (RoomMeaning.Volume or RoomMeaning.Mute)).Select(i => i.Meaning).Distinct().ToList();
        if (simulated != null) return new Now(name, kind, roles, null, null, null, null, null, null, simulated);
        // What an offline device last reported says nothing about now.
        string? Value(params string[] meanings) => items.FirstOrDefault(i => meanings.Contains(i.Meaning) && i is { Known: true, Stale: false })?.Value;
        var active = tables.SelectMany(t => t.Active).FirstOrDefault(f => !f.FromSimulator && f.Lasting);
        var error = Value(RoomMeaning.Error) is { } e && e != "none" ? e : active?.Title ?? (Value(RoomMeaning.Error) != null || tables.Any(t => t.LastReply != null) ? "none" : null);
        var on = Value(Power);
        var pos = Value(Position);
        return new Now(name, kind, roles,
            on == null ? null : on == "on" || on.StartsWith("warm", StringComparison.OrdinalIgnoreCase),
            Value(RoomMeaning.Source, RoomMeaning.Input) is { } s && s != "none" ? s : null,
            pos == null || pos.EndsWith("ing", StringComparison.Ordinal) || pos.StartsWith("stop", StringComparison.Ordinal) ? null : pos,   // on its way
            error,
            // A panel nobody has open is offline, and that isn't a fault.
            kind == RoomKinds.TouchPanel || Value(RoomMeaning.Online) is not { } online ? null : online == "offline",
            watches.Contains(DeviceWatchState.NotAnswering) ? true : watches.Contains(DeviceWatchState.Healthy) ? false : null, null);
    }

    /// <summary>Why this isn't the real device, or null.</summary>
    private static string? Simulated(ProgramSlot slot, RoomConnection? c)
    {
        if (c?.ComPort is { Length: > 0 } com)
        {
            var key = slot.Io.Ports.Find(com)?.Key ?? com;
            if (slot.Io.Diversions.Com(key) != null || slot.Io.Simulators.All.Any(s => s.MatchesCom(key))) return "A simulator answers instead of the device.";
        }
        if (c?.Socket is { Length: > 0 } socket && slot.Io.Sockets.All.LastOrDefault(x => x.Remote.Trim().Equals(socket.Trim(), StringComparison.OrdinalIgnoreCase)) is { } newest && slot.Io.StandIn(newest) != null)
            return "The connection goes somewhere else (a network redirect).";
        return null;
    }

    private static bool Same(ProgramSlot slot, ErrorTableLink l, RoomConnection? c) =>
        FleetReporter.SameDevice(slot, new DeviceWatchDef { Kind = l.Kind, Target = l.Target }, c)
        || (l.Kind != "com" && !l.Target.Contains(':') && c?.Socket?.StartsWith(l.Target + ":", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>What changed since each thing was last known.</summary>
    private static void Compare(Room r, Look look)
    {
        var f = r.File;
        foreach (var (id, d) in look.Devices)
        {
            if (!f.Devices.TryGetValue(id, out var dev))
            {
                if (f.Devices.Count >= RoomWearStore.MaxDevices)
                {
                    if (f.Devices.Where(x => !look.Devices.ContainsKey(x.Key)).OrderBy(x => x.Value.Since).Select(x => x.Key).FirstOrDefault() is not { } old) continue;
                    f.Devices.Remove(old); f.TodayDevices.Remove(old);
                }
                f.Devices[id] = dev = new WearDevice { Since = look.At };
                r.Unsaved = true;
            }
            if (dev.Name != d.Name || dev.Kind != d.Kind) { dev.Name = d.Name; dev.Kind = d.Kind; r.Unsaved = true; }
            if (d.Roles.Contains(Power)) dev.HadPower = true;
            if (d.Roles.Contains(Position)) dev.HadPosition = true;

            // The value before, and whether it was seen just now; null when it is new or the same.
            (string Was, bool Seen)? Change(string what, string? value)
            {
                if (value == null) return null;
                if (!dev.Last.TryGetValue(what, out var last)) dev.Last[what] = last = new();
                var (was, at) = (last.Value, last.At);
                (last.Value, last.At) = (value, look.At);
                if (was == null || was == value) return null;
                r.Unsaved = true;
                return (was, look.At >= at && look.At - at <= MaxStep);
            }
            if (d.On is { } on && Change(Power, on ? "on" : "off") is { Was: "off" }) Add(f, id, t => t.TurnedOn++);
            if (Change(Position, d.Position) != null) Add(f, id, t => t.Movements++);

            void Fault(string kind, bool? bad, string? text, Action<WearTally> count)
            {
                if (bad is not { } b) return;
                var ch = Change(kind, b ? "bad" : "good");
                var open = f.Faults.FindLastIndex(x => x.Device == id && x.Kind == kind && x.End == null);
                if (!b)
                {
                    if (open >= 0) { f.Faults[open] = f.Faults[open] with { End = look.At, EndSeen = ch?.Seen ?? false }; r.Unsaved = true; }
                }
                else if (ch is { } c && open < 0)
                {
                    f.Faults.Add(new WearFault(id, kind, look.At, c.Seen, Text: text is { Length: > 200 } ? text[..200] : text));
                    if (f.Faults.Count > RoomWearStore.MaxFaults) f.Faults.RemoveAt(0);
                    Add(f, id, count);
                }
            }
            Fault(WearFault.Error, d.Error == null ? null : d.Error != "none", d.Error, t => t.Errors++);
            Fault(WearFault.Offline, d.Offline, null, t => t.WentOffline++);
            Fault(WearFault.Silent, d.Silent, null, t => t.StoppedAnswering++);
        }
    }

    // ------------------------------------------------------------------ service life

    private static string AlertKey(int slot, string device, string meter) => $"{AlertKinds.WearLimit}:{slot}:{device}:{meter}";
    private static string Num(double v) => Math.Floor(v).ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>Reminders for what reached its service life, and the end of those that no longer hold. They are told outside the lock.</summary>
    private void Remind(Room r, List<Action> tell)
    {
        var n = r.Slot.Number;
        foreach (var (id, d) in r.File.Devices)
            foreach (var (meter, s, counted, unit) in new[] { ("hours", d.Hours, d.Total.OnSeconds / 3600, "hours"), ("movements", d.Movements, d.Total.Movements, "movements") })
            {
                var key = AlertKey(n, id, meter);
                if (s.Due(counted) && r.Shown.ContainsKey(id))
                {
                    if (r.Raised.Contains(key)) continue;
                    r.Raised.Add(key);
                    var text = $"{d.Name} has reached {Num(s.Value(counted))} of its {Num(s.Limit!.Value)} {unit}.";
                    if (!s.Told) { s.Told = true; r.Unsaved = true; tell.Add(() => Noted?.Invoke(n, text)); }
                    var where = string.IsNullOrWhiteSpace(r.Slot.Name) ? $"Slot {n}" : $"Slot {n} ({r.Slot.Name})";
                    tell.Add(() => _alerts?.Raise(new AlertCandidate(AlertKinds.WearLimit, key, AlertSeverity.Warning, $"{where}: {d.Name} has reached its service life",
                        text + " Once it is serviced or replaced, set its counter again under Room health, History and wear.", n)));
                }
                else
                {
                    if (s.Told && !s.Due(counted)) { s.Told = false; r.Unsaved = true; }
                    if (r.Raised.Remove(key)) tell.Add(() => _alerts?.Resolve(key, $"{d.Name}: the counter or its limit was changed."));
                }
            }
    }

    /// <summary>Sets a device's counters or service life. Throws <see cref="ArgumentException"/> with a plain message, <see cref="KeyNotFoundException"/> when there is no such device.</summary>
    public DeviceWear Set(int slot, string device, WearChange change, string by)
    {
        static double? Ok(double? v, string what) => v is { } x && (!double.IsFinite(x) || x < 0 || x > 1_000_000) ? throw new ArgumentException($"{what} must be a number from 0 to 1,000,000.") : v;
        var (hours, hoursLimit) = (Ok(change.Hours, "The hours"), Ok(change.HoursLimit, "The limit"));
        var (moves, movesLimit) = (Ok(change.Movements, "The movements"), Ok(change.MovementsLimit, "The limit"));
        if (change == new WearChange()) throw new ArgumentException("Say what to set: hours, hoursLimit, movements or movementsLimit.");
        var r = Of(slot);
        List<Action> tell = [];
        lock (r.Gate)
        {
            if (!r.File.Devices.TryGetValue(device, out var d)) throw new KeyNotFoundException("Nothing has been counted for this device yet. It starts a minute after a program runs with the device's feedback confirmed in the room model.");
            if ((hours ?? hoursLimit) != null && !d.HadPower) throw new ArgumentException($"{d.Name} has no confirmed power feedback in the room model, so its hours can't be counted.");
            if ((moves ?? movesLimit) != null && !d.HadPosition) throw new ArgumentException($"{d.Name} has no confirmed up and down feedback in the room model, so its movements can't be counted.");
            var now = _clock();
            Count(r, now);
            void Apply(WearSetting s, double? value, double? limit, double counted)
            {
                if (value is { } v) (s.Set, s.At, s.SetAt, s.SetBy) = (v, counted, now, by);
                if (limit is { } l) s.Limit = l == 0 ? null : l;
            }
            Apply(d.Hours, hours, hoursLimit, d.Total.OnSeconds / 3600);
            Apply(d.Movements, moves, movesLimit, d.Total.Movements);
            Remind(r, tell);
            r.Unsaved = true;
            Save(r, now);
            if (r.Unsaved) throw new InvalidOperationException(r.Problem ?? "The change couldn't be saved.");
        }
        foreach (var t in tell) t();
        return Get(slot, 1).Devices.First(x => x.Id == device);
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Whether something was ever counted in the slot, or its room model has devices to count.</summary>
    public bool Has(int slot) { var r = Of(slot); lock (r.Gate) return r.File.Since != null || r.Shown.Count > 0; }

    /// <summary>The days from <paramref name="from"/> to <paramref name="to"/> that have a record, oldest first, today included. A day that isn't there wasn't watched. Kept for <see cref="RoomWearStore.KeepDays"/> days.</summary>
    public IReadOnlyList<WearDay> Days(int slot, DateOnly from, DateOnly to)
    {
        var r = Of(slot);
        lock (r.Gate)
        {
            Count(r, _clock());
            var list = _store.Days(slot).Where(d => d.Date >= from && d.Date <= to && d.Date != r.File.Today).ToList();
            if (r.File.Since != null && r.File.Today >= from && r.File.Today <= to) list.Add(r.File.Day());
            return list;
        }
    }

    /// <summary>Faults that went on at some time between the two, newest first. The newest <see cref="RoomWearStore.MaxFaults"/> of a slot are kept.</summary>
    public IReadOnlyList<WearFault> Faults(int slot, DateTimeOffset from, DateTimeOffset to, string? device = null)
    {
        var r = Of(slot);
        lock (r.Gate) return r.File.Faults.Where(f => f.Start <= to && (f.End ?? to) >= from && (device == null || f.Device == device)).Reverse().ToList();
    }

    /// <summary>A room's history over the last <paramref name="days"/> days (1 to 400), today included.</summary>
    public RoomWear Get(int slot, int days = 90)
    {
        days = Math.Clamp(days, 1, RoomWearStore.KeepDays);
        var r = Of(slot);
        var now = _clock();
        var today = DayOf(now);
        var first = today.AddDays(1 - days);
        var name = _nameOf?.Invoke(slot) ?? (_rooms.Get(slot)?.Name is { Length: > 0 } m ? m : $"Slot {slot}");
        var uptime = Uptime(slot, days, now);   // reads files of its own, so not while holding up the counting
        lock (r.Gate)
        {
            var from = StartOf(first);
            var kept = Days(slot, first, today).ToDictionary(d => d.Date);
            if (r.File.Since is { } since && since > from) (from, first) = (since, DayOf(since));
            var all = new List<WearDay>();
            if (r.File.Since != null) for (var d = first; d <= today; d = d.AddDays(1)) all.Add(kept.GetValueOrDefault(d) ?? new WearDay(d, 0, new Dictionary<string, WearTally>()));
            var watched = all.Sum(d => d.WatchedSeconds) / 3600;

            var devices = new List<DeviceWear>();
            foreach (var id in r.Shown.Keys.Concat(r.File.Devices.Keys).Distinct().OrderBy(x => x == RoomModel.RoomOwner ? 0 : r.Shown.ContainsKey(x) ? 1 : 2))
            {
                var d = r.File.Devices.GetValueOrDefault(id);
                var s = r.Shown.GetValueOrDefault(id);
                var period = new WearTally();
                foreach (var day in all) if (day.Devices.TryGetValue(id, out var t)) period.Add(t);
                var total = d?.Total.Copy() ?? new();
                static WearMeter? Meter(bool has, WearSetting? x, double counted) => !has ? null : x == null ? new(0, 0, null, null, null, null, false) : new(x.Value(counted), counted, x.Set, x.SetAt, x.SetBy, x.Limit, x.Due(counted));
                devices.Add(new DeviceWear(id, s?.Name ?? d!.Name, s?.Kind ?? d!.Kind, s != null, s?.Roles ?? [],
                    s == null ? "It is no longer in the room model, or no longer confirmed." : s.Why ?? r.NotCounting ?? (s.Roles.Count == 0 ? "The room model has no confirmed feedback for it." : null), d?.Since ?? now,
                    Meter(d?.HadPower == true || s?.Roles.Contains(Power) == true, d?.Hours, total.OnSeconds / 3600),
                    Meter(d?.HadPosition == true || s?.Roles.Contains(Position) == true, d?.Movements, total.Movements), period, total));
            }
            return new RoomWear(slot, name, r.File.Since, from, now, watched, r.File.Since == null ? 0 : Math.Max(0, (now - from).TotalHours - watched), uptime, devices, all,
                Faults(slot, from, now), r.Problem);
        }
    }

    private RoomUptime? Uptime(int slot, int days, DateTimeOffset now)
    {
        if (_uptime == null) return null;
        days = Math.Min(days, UptimeStore.KeepDays);
        UptimeReport report;
        lock (_uptimeGate)
        {
            // It reads every day's file, so not on every request.
            if (_uptimes.TryGetValue(days, out var had) && now >= had.At && now - had.At < UptimeKept) report = had.Report;
            else
            {
                if (_uptimes.Count >= 8) _uptimes.Clear();
                _uptimes[days] = (now, report = _uptime(StartOf(DayOf(now).AddDays(1 - days)), now));
            }
        }
        var e = report.Entities.FirstOrDefault(x => x.Key.Kind == 's' && x.Key.Slot == slot);
        return e == null ? null : new RoomUptime(e.Availability, e.DownSeconds / 3600, e.Drops, report.Since);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _timer?.Dispose();
        foreach (var r in _slots)
        {
            r.Slot.StateChanged -= r.OnState!;
            lock (r.Gate)
            {
                _disposed = true;
                Listen(r, []);
                if (!r.Restarted) Count(r, _clock());
                if (r.Unsaved) Save(r, _clock());
            }
        }
        _disposed = true;
    }
}
