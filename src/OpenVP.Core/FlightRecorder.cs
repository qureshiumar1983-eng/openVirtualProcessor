using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;

namespace OpenVP.Core;

/// <summary>A slot's flight recorder settings, saved in <c>flight.json</c> in the slot's folder. Off until someone switches it on.</summary>
public sealed record FlightSettings
{
    public bool Enabled { get; init; }
    /// <summary>How far back a capture reaches.</summary>
    public int WindowSeconds { get; init; } = 300;
    /// <summary>How long it keeps collecting after the trigger.</summary>
    public int TailSeconds { get; init; } = 10;
    /// <summary>At most this many events are held; three quarters of the room is for signal changes, the rest for everything else.</summary>
    public int MaxEvents { get; init; } = 20_000;
    /// <summary>About how much memory the held events may take; half is for signal changes.</summary>
    public int MaxKilobytes { get; init; } = 4096;
    /// <summary>Captures kept; the oldest are deleted.</summary>
    public int Keep { get; init; } = 20;
    /// <summary>The shortest time between two automatic captures of the same kind.</summary>
    public int MinIntervalSeconds { get; init; } = 60;
    /// <summary>Capture when the program faults, or fails to load or start.</summary>
    public bool OnFault { get; init; } = true;
    /// <summary>Capture when the program throws an exception nothing catches.</summary>
    public bool OnException { get; init; } = true;
    /// <summary>Capture when one of the slot's watches comes true.</summary>
    public bool OnWatch { get; init; } = true;

    /// <summary>Checks the numbers. Throws ArgumentException.</summary>
    public FlightSettings Validated()
    {
        Check(WindowSeconds, 10, 3600, "The time to look back", " seconds");
        Check(TailSeconds, 0, 120, "The time to keep collecting after the trigger", " seconds");
        Check(MaxEvents, 100, 200_000, "The number of events held", "");
        Check(MaxKilobytes, 64, 65_536, "The memory for events", " KB");
        Check(Keep, 1, 200, "The number of captures to keep", "");
        Check(MinIntervalSeconds, 5, 3600, "The time between automatic captures", " seconds");
        return this;
    }

    private static void Check(int v, int min, int max, string what, string unit)
    {
        if (v < min || v > max) throw new ArgumentException($"{what} must be {min} to {max}{unit}.");
    }
}

/// <summary>What a trigger did.</summary>
/// <param name="Accepted">False if a rate limit refused it.</param>
/// <param name="Id">The capture it will be in; it can be read once <paramref name="ReadyAt"/> has passed.</param>
/// <param name="Merged">Another capture was still collecting, so this trigger was added to that one.</param>
public sealed record FlightTriggerResult(bool Accepted, string? Id, bool Merged, DateTimeOffset? ReadyAt, string Message);

/// <summary>What a slot's flight recorder is doing now.</summary>
/// <param name="Bytes">About how much memory the held events take.</param>
/// <param name="PendingId">The capture that is still collecting its last seconds, if any.</param>
/// <param name="Skipped">Automatic triggers the rate limits refused since the last capture.</param>
/// <param name="LastError">Why the last capture couldn't be saved, or null.</param>
public sealed record FlightStatus(FlightSettings Settings, DateTimeOffset? Since, int Events, long Bytes, DateTimeOffset? Oldest,
    string? PendingId, string? PendingReason, DateTimeOffset? PendingReadyAt, int Skipped, string? LastError);

/// <summary>
/// The flight recorder: for each slot that has it switched on, keeps the last minutes of signal changes, panel touches, COM and socket
/// traffic, log lines and exceptions in memory, on one timeline. When something goes wrong (or someone asks) it collects a few seconds
/// more and saves all of it as a capture, so "what happened before it failed at 2:14 am" has an answer.
/// <para>A slot that has it off pays nothing: nothing is subscribed. It listens to the slot, not to the program, so reloads and
/// restarts are on the timeline instead of ending it. Files are written on a thread of their own, never the slot's.</para>
/// </summary>
public sealed class FlightRecorder : IDisposable
{
    /// <summary>At most this many automatic captures of one kind (fault, exception, watch) an hour per slot.</summary>
    public const int MaxAutomaticPerHour = 6;
    /// <summary>The same reason is captured at most this many times a day per slot, so a crash loop can't push out other captures.</summary>
    public const int MaxSameReasonPerDay = 3;
    /// <summary>At most this many manual captures an hour per slot.</summary>
    public const int MaxManualPerHour = 30;

    private readonly Processor _processor;
    private readonly SlotFlight[] _slots;

    /// <param name="programVersion">Says which kept version a slot's program is (null if unknown), for the capture. Called on a background thread.</param>
    /// <param name="time">The clock; tests pass their own.</param>
    public FlightRecorder(Processor processor, Func<int, string?>? programVersion = null, TimeProvider? time = null)
    {
        _processor = processor;
        Store = new FlightStore(processor.DataDirectory);
        _slots = processor.Slots.Select(s => new SlotFlight(s, Store, programVersion, time ?? TimeProvider.System, i => Saved?.Invoke(i), n => Needed?.Invoke(n))).ToArray();
        foreach (var s in _slots) s.Load();
    }

    public FlightStore Store { get; }

    /// <summary>A capture was saved. Raised on a background thread.</summary>
    public event Action<FlightCaptureInfo>? Saved;

    private SlotFlight Of(int slot) => _slots[_processor.Slot(slot).Number - 1];

    public FlightSettings Settings(int slot) => Of(slot).Settings;

    /// <summary>Change a slot's settings and save them; switches recording on or off. Throws ArgumentException for a bad value and
    /// InvalidOperationException if they can't be saved. Switching off saves a capture that is still collecting, and forgets the rest.</summary>
    public FlightSettings Configure(int slot, Func<FlightSettings, FlightSettings> change) => Of(slot).Configure(change);

    /// <summary>Reads a slot's settings from its <c>flight.json</c> again, after an import replaced the file, and switches recording on or off to match.</summary>
    public void Reload(int slot) => Of(slot).Reload();

    public FlightSettings Enable(int slot) => Configure(slot, s => s with { Enabled = true });
    public FlightSettings Disable(int slot) => Configure(slot, s => s with { Enabled = false });

    public FlightStatus Status(int slot) => Of(slot).Status();

    /// <summary>Which captures of a slot an open ticket or an open report of a problem points to, so that they aren't deleted to make room. Asked on a background thread.</summary>
    public Func<int, FlightNeeded>? Needed { get; set; }

    /// <summary>
    /// Capture now, with a reason ("Projector didn't come on"). Returns at once; the capture is saved after the settings' tail time.
    /// Throws ArgumentException without a reason and InvalidOperationException if the slot's flight recorder is off.
    /// </summary>
    /// <param name="report">Somebody reported a problem with the room. Such captures have a share of their own of what is kept.</param>
    public FlightTriggerResult Trigger(int slot, string? reason, string? by = null, bool report = false)
    {
        reason = OneLine(reason);
        if (reason.Length == 0) throw new ArgumentException("Say why: what went wrong, or what you were doing.");
        by = OneLine(by);
        var f = Of(slot);
        if (!f.Settings.Enabled) throw new InvalidOperationException("The flight recorder is off for this slot, so there is nothing to save. Switch it on first.");
        return f.Trigger(report ? FlightTriggers.Report : FlightTriggers.Manual, reason, by.Length == 0 ? null : by);
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<FlightCaptureInfo> List(int slot) => Store.List(_processor.Slot(slot).Number);
    public FlightCapture? Get(int slot, string? id) => Store.Get(_processor.Slot(slot).Number, id);
    public bool Delete(int slot, string? id) => Store.Delete(_processor.Slot(slot).Number, id);

    /// <summary>A capture as plain text (see <see cref="FlightText.Render"/>), or null if there's no such capture.</summary>
    public string? Text(int slot, string? id, int maxEvents = FlightText.DefaultMaxEvents, IReadOnlyCollection<string>? kinds = null,
        double? fromSeconds = null, double? toSeconds = null, int? maxCharacters = null) =>
        Get(slot, id) is { } c ? FlightText.Render(c, maxEvents, kinds, fromSeconds, toSeconds, maxCharacters) : null;

    internal static string OneLine(string? s)
    {
        s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return s.Length > 500 ? s[..500] : s;
    }

    /// <summary>Stops recording and saves captures that are still collecting. Dispose it before the processor.</summary>
    public void Dispose() { foreach (var s in _slots) s.Dispose(); }
}

/// <summary>One slot's side of the <see cref="FlightRecorder"/>.</summary>
internal sealed class SlotFlight : IDisposable
{
    private const int MaxText = 1024, MaxDetail = 8192;

    /// <summary>A held event. A signal change keeps the trace's own record; everything else is a <see cref="FlightEvent"/> without its times.</summary>
    private readonly record struct Item(long Ts, long Seq, object Data, int Bytes, int CutFrom);

    /// <summary>A queue with a time, count and byte limit. Signal changes have one of their own, so a storm of them can't push out the touches and log lines that explain it.</summary>
    private sealed class Lane
    {
        private readonly Queue<Item> _q = new();
        public long Bytes { get; private set; }
        public int Count => _q.Count;
        /// <summary>The newest event dropped because the lane was full (not because it was old).</summary>
        public long LostTs { get; private set; } = long.MinValue;
        public long LostSeq { get; private set; }

        public void Add(in Item i, long cutoff, int maxCount, long maxBytes)
        {
            while (_q.TryPeek(out var old) && old.Ts < cutoff) { _q.Dequeue(); Bytes -= old.Bytes; }
            _q.Enqueue(i);
            Bytes += i.Bytes;
            while (_q.Count > maxCount || (Bytes > maxBytes && _q.Count > 1))
            {
                var lost = _q.Dequeue();
                Bytes -= lost.Bytes;
                LostTs = lost.Ts;
                LostSeq = lost.Seq;
            }
        }

        public long? OldestTs => _q.TryPeek(out var i) ? i.Ts : null;
        public Item[] ToArray() => _q.ToArray();
        public void Clear() { _q.Clear(); _q.TrimExcess(); Bytes = 0; LostTs = long.MinValue; LostSeq = 0; }
    }

    private sealed class Pending
    {
        public required FlightCaptureInfo Info;
        public required FlightSlotState State;
        public required long Ts, Seq, Cutoff;
        public required Item[] Signals, Others;
        public required DateTimeOffset ReadyAt;
        public required List<string> Notes;
        public required Task<FlightCaptureInfo> Program;
        public List<FlightAlso> Also = new();
        public ITimer? Timer;
    }

    private readonly ProgramSlot _slot;
    private readonly FlightStore _store;
    private readonly Func<int, string?>? _version;
    private readonly TimeProvider _time;
    private readonly Action<FlightCaptureInfo> _saved;
    private readonly Func<int, FlightNeeded?> _needed;
    private readonly object _config = new();   // switching on and off
    private readonly object _writing = new();  // finishing a capture
    private readonly object _gate = new();     // the timeline; held only for moments, also by the slot's thread
    private readonly Lane _signals = new(), _others = new();
    private readonly Dictionary<string, List<long>> _byKind = new(), _byReason = new();
    private volatile FlightSettings _settings = new();
    private volatile bool _on;
    private bool _disposed;
    private long _seq;
    private DateTimeOffset _since;
    private SlotState _lastState;
    private DeviceTap? _tap;
    private Pending? _pending;
    private int _skipped;
    private string? _lastError;

    public SlotFlight(ProgramSlot slot, FlightStore store, Func<int, string?>? version, TimeProvider time, Action<FlightCaptureInfo> saved, Func<int, FlightNeeded?> needed)
    {
        _slot = slot; _store = store; _version = version; _time = time; _saved = saved; _needed = needed;
    }

    public FlightSettings Settings => _settings;
    private string SettingsPath => Path.Combine(_slot.Directory, "flight.json");

    public void Load()
    {
        if (Read() is not { } s) return;
        lock (_config) { _settings = s; if (s.Enabled) Start(); }
    }

    public void Reload()
    {
        var s = Read() ?? new FlightSettings();
        lock (_config)
        {
            if (_disposed) return;
            _settings = s;
            if (s.Enabled && !_on) Start();
            else if (!s.Enabled && _on) Stop();
        }
    }

    // The saved settings, or null if there are none or they can't be read.
    private FlightSettings? Read()
    {
        FlightSettings s;
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            s = JsonSerializer.Deserialize<FlightSettings>(File.ReadAllText(SettingsPath), IntegrationFiles.Json) ?? new FlightSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _slot.Log("Warning", $"Ignoring unreadable {SettingsPath}, so the flight recorder is off: {e.Message}");
            return null;
        }
        try { s = s.Validated(); }
        catch (ArgumentException e)
        {
            _slot.Log("Warning", $"Some settings in {SettingsPath} were ignored: {e.Message}");
            s = new FlightSettings { Enabled = s.Enabled, OnFault = s.OnFault, OnException = s.OnException, OnWatch = s.OnWatch };
        }
        return s;
    }

    public FlightSettings Configure(Func<FlightSettings, FlightSettings> change)
    {
        lock (_config)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(FlightRecorder));
            var s = change(_settings).Validated();
            try { IntegrationFiles.Save(SettingsPath, s); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Couldn't save the flight recorder's settings: {e.Message}", e);
            }
            _settings = s;
            if (s.Enabled && !_on) Start();
            else if (!s.Enabled && _on) Stop();
            return s;
        }
    }

    // ---------- on and off ----------

    private void Start()
    {
        lock (_gate)
        {
            _signals.Clear(); _others.Clear();
            _since = _time.GetLocalNow();
            _lastState = _slot.State;
            _on = true;
        }
        _slot.Traced += OnTrace;
        _slot.StateChanged += OnState;
        _slot.Processor.LogWritten += OnLog;
        _slot.Exceptions.Added += OnException;
        _slot.Monitor.Watches.Fired += OnWatch;
        _slot.Io.Ports.TrafficSeen += OnTraffic;
        _slot.Io.Sockets.TrafficSeen += OnTraffic;
        _tap = new DeviceTap(_slot, OnInput, null);
    }

    private void Stop()
    {
        _slot.Traced -= OnTrace;
        _slot.StateChanged -= OnState;
        _slot.Processor.LogWritten -= OnLog;
        _slot.Exceptions.Added -= OnException;
        _slot.Monitor.Watches.Fired -= OnWatch;
        _slot.Io.Ports.TrafficSeen -= OnTraffic;
        _slot.Io.Sockets.TrafficSeen -= OnTraffic;
        _tap?.Dispose();
        _tap = null;
        lock (_gate) _on = false; // nothing is added and nothing triggers from here on
        Finish();
        lock (_gate) { _signals.Clear(); _others.Clear(); }
    }

    public void Dispose()
    {
        lock (_config)
        {
            if (_disposed) return;
            _disposed = true;
            if (_on) Stop();
        }
    }

    // ---------- what is recorded ----------

    private long Ticks(int seconds) => seconds * _time.TimestampFrequency;

    private void OnTrace(TraceEvent e)
    {
        var bytes = 160;
        var cut = 0;
        if (e.Value is string s)
        {
            if (s.Length > MaxText) { cut = s.Length; e = e with { Value = s[..MaxText] }; }
            bytes += 2 * Math.Min(s.Length, MaxText);
        }
        Add(_signals, e, bytes, cut);
    }

    private long Add(Lane lane, object data, int bytes, int cut)
    {
        var set = _settings;
        var signals = ReferenceEquals(lane, _signals);
        var maxCount = signals ? set.MaxEvents - set.MaxEvents / 4 : set.MaxEvents / 4;
        lock (_gate)
        {
            if (!_on) return 0;
            // Stamped inside the lock, from a clock that never goes back, so the order and the times always agree.
            var ts = _time.GetTimestamp();
            lane.Add(new Item(ts, ++_seq, data, bytes, cut), ts - Ticks(set.WindowSeconds), maxCount, set.MaxKilobytes * 512L);
            return _seq;
        }
    }

    private long Note(FlightEvent e)
    {
        var cut = 0;
        if (e.Value is { Length: > MaxText } v) { cut = v.Length; e = e with { Value = v[..MaxText] }; }
        if (e.Detail is { Length: > MaxDetail } d) e = e with { Detail = d[..MaxDetail] + "\n(cut)" };
        return Add(_others, e, 240 + 2 * ((e.Name?.Length ?? 0) + (e.Value?.Length ?? 0) + (e.Detail?.Length ?? 0)), cut);
    }

    private void OnInput(JoinDevice d, JoinKey key, object value, InputSource source) => Note(new FlightEvent
    {
        Kind = source == InputSource.Eisc ? FlightKinds.Eisc : FlightKinds.Touch,
        Name = $"IPID{d.IpId:X2}.in.{key}", Type = TypeName(key.Kind), Value = ValueText(value),
        Source = ForceScope.Active ? "debugger" : null
    });

    private void OnTraffic(string port, TrafficDir dir, string text, string origin) =>
        Note(new FlightEvent { Kind = dir == TrafficDir.Tx ? FlightKinds.Tx : FlightKinds.Rx, Name = port, Value = text, Source = origin });

    private void OnLog(LogEntry e)
    {
        if (e.Slot != _slot.Number) return;
        if (!e.FromProgram && e.Detail != null && e.Level == "Error" && e.Message.StartsWith("Unhandled ", StringComparison.Ordinal)) return; // it is on the timeline as an exception
        Note(new FlightEvent { Kind = FlightKinds.Log, Name = e.Level, Value = e.Message, Detail = e.Detail, Source = e.FromProgram ? "program" : null });
    }

    private void OnException(ProgramException e)
    {
        Note(new FlightEvent { Kind = FlightKinds.Exception, Name = e.Type, Value = e.Message, Source = e.Source, Detail = e.Stack });
        if (_settings.OnException) Trigger(FlightTriggers.Exception, FlightRecorder.OneLine($"Unhandled {e.Type} in {e.Source}: {e.Message}"), null);
    }

    private void OnWatch(WatchHit hit, WatchDef def) { if (_settings.OnWatch) Trigger(FlightTriggers.Watch, FlightRecorder.OneLine(hit.Message), null); }

    private void OnState(ProgramSlot slot)
    {
        SlotState was, now;
        lock (_gate)
        {
            now = slot.State;
            was = _lastState;
            if (now == was) return; // a name or a setting changed
            _lastState = now;
        }
        Note(new FlightEvent { Kind = FlightKinds.State, Value = $"{was} -> {now}" });
        if (now != SlotState.Error || !_settings.OnFault) return;
        var why = FlightText.FirstLine(slot.LastError) ?? "no reason given";
        Trigger(FlightTriggers.Fault, FlightRecorder.OneLine(was == SlotState.Running ? $"The program faulted: {why}" : $"The program failed to load or start: {why}"), null);
    }

    private static string TypeName(SigKind k) => k switch { SigKind.Digital => "digital", SigKind.Analog => "analog", _ => "serial" };
    private static string ValueText(object? v) => v is bool b ? (b ? "1" : "0") : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";

    // ---------- triggers ----------

    public FlightTriggerResult Trigger(string kind, string reason, string? by)
    {
        lock (_gate)
        {
            if (!_on) return new(false, null, false, null, "The flight recorder is off for this slot.");
            var set = _settings;
            var now = _time.GetTimestamp();
            var mark = new FlightEvent { Kind = FlightKinds.Trigger, Name = kind, Value = reason, Source = by };
            if (_pending is { } p)
            {
                if (p.Also.Count < (Asked(kind) ? 50 : 20)) { Note(mark); p.Also.Add(new FlightAlso(kind, reason, _time.GetLocalNow(), by)); }
                return new(true, p.Info.Id, true, p.ReadyAt, "A capture is already being made; this was added to it.");
            }
            if (Refusal(kind, reason, now, set) is { } no)
            {
                if (!Asked(kind)) _skipped++;
                return new(false, null, false, null, no);
            }

            var seq = Note(mark);
            var at = _time.GetLocalNow();
            var cutoff = now - Ticks(set.WindowSeconds);
            var notes = new List<string>();
            if (_signals.LostTs >= cutoff) notes.Add(CutNote("signal changes", _signals.OldestTs ?? now, now, set));
            if (_others.LostTs >= cutoff) notes.Add(CutNote("touches, traffic and log lines", _others.OldestTs ?? now, now, set));
            var rt = _slot.Runtime;
            var path = _slot.ProgramPath;
            var info = new FlightCaptureInfo
            {
                Id = RecordingIds.NewId(at), Slot = _slot.Number, Trigger = kind, Reason = reason, By = by, TriggeredAt = at, RecordingSince = _since,
                Program = rt?.ProgramName, ProgramKind = rt?.Kind, ProgramFile = path is null ? null : Path.GetFileName(path),
                OpenVpVersion = typeof(FlightRecorder).Assembly.GetName().Version?.ToString(3), SkippedBefore = _skipped
            };
            _skipped = 0;
            var number = _slot.Number;
            _pending = p = new Pending
            {
                Info = info, Ts = now, Seq = seq, Cutoff = cutoff, ReadyAt = at.AddSeconds(set.TailSeconds), Notes = notes, State = Look(),
                // The history is copied now: a flood in the seconds to come must not push it out.
                Signals = _signals.ToArray(), Others = _others.ToArray(),
                Program = Task.Run(() => WithFile(info, path, number))
            };
            p.Timer = _time.CreateTimer(_ => Finish(p), null, TimeSpan.FromSeconds(set.TailSeconds), Timeout.InfiniteTimeSpan);
            return new(true, info.Id, false, p.ReadyAt, $"Saving a capture; it is ready in {set.TailSeconds} s.");
        }
    }

    private string CutNote(string what, long oldest, long now, FlightSettings set) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"The slot was busy: {what} only go back {(now - oldest) / (double)_time.TimestampFrequency:0.0} s, not {set.WindowSeconds} s, because the recorder was full ({set.MaxEvents} events, {set.MaxKilobytes} KB).");

    private static bool Asked(string kind) => kind is FlightTriggers.Manual or FlightTriggers.Report;

    /// <summary>Why a trigger isn't taken now, or null (and it is counted).</summary>
    private string? Refusal(string kind, string reason, long now, FlightSettings set)
    {
        List<long> Recent(Dictionary<string, List<long>> d, string key, int seconds)
        {
            if (!d.TryGetValue(key, out var l)) d[key] = l = new();
            l.RemoveAll(t => now - t > Ticks(seconds));
            return l;
        }
        var kinds = Recent(_byKind, kind, 3600);
        if (Asked(kind))
        {
            if (kinds.Count >= FlightRecorder.MaxManualPerHour) return $"There were {kinds.Count} manual captures of this slot in the last hour. Try again later.";
            kinds.Add(now);
            return null;
        }
        if (kinds.Count > 0 && now - kinds[^1] < Ticks(set.MinIntervalSeconds)) return $"There was a capture like this less than {set.MinIntervalSeconds} s ago.";
        if (kinds.Count >= FlightRecorder.MaxAutomaticPerHour) return $"There were {kinds.Count} captures like this in the last hour.";
        // The numbers in a reason ("stuck for 30.2 s") don't make it a different one.
        var key = kind + " " + Regex.Replace(reason, "[0-9]+", "#");
        if (_byReason.Count > 200)
            foreach (var old in _byReason.Where(r => r.Value.Count == 0 || now - r.Value[^1] > Ticks(86_400)).Select(r => r.Key).ToList()) _byReason.Remove(old);
        var same = Recent(_byReason, key, 86_400);
        if (same.Count >= FlightRecorder.MaxSameReasonPerDay) return $"The same reason was captured {same.Count} times in the last day.";
        kinds.Add(now);
        same.Add(now);
        return null;
    }

    private FlightSlotState Look()
    {
        var d = _slot.Dispatcher.GetSnapshot();
        return new FlightSlotState
        {
            State = _slot.State.ToString(), LastError = _slot.LastError is { Length: > MaxDetail } e ? e[..MaxDetail] : _slot.LastError,
            Running = d.CurrentLabel, RunningSeconds = d.CurrentRunningSeconds, Queued = d.QueueLength,
            Devices = _slot.Devices.OrderBy(x => x.IpId).Take(256).Select(x => new FlightDevice(x.IpId.ToString("X2"), x.Type, x.Description, x.Online, x.ConnectionCount)).ToList()
        };
    }

    private FlightCaptureInfo WithFile(FlightCaptureInfo info, string? path, int slot)
    {
        try
        {
            if (path != null && new FileInfo(path) is { Exists: true } f) info = info with { ProgramFileBytes = f.Length, ProgramFileTime = f.LastWriteTime };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        try { if (info.Program != null && _version?.Invoke(slot) is { } v) info = info with { ProgramVersion = v }; }
        catch { /* a capture without a version is better than none */ }
        return info;
    }

    // ---------- saving ----------

    /// <summary>Saves the capture that is collecting (only <paramref name="only"/>, when given). Never runs on the slot's thread.</summary>
    private void Finish(Pending? only = null)
    {
        FlightCaptureInfo? saved = null;
        string level, message;
        lock (_writing)
        {
            Pending p;
            Item[] signals, others;
            FlightSettings set;
            lock (_gate)
            {
                if (_pending is not { } x || (only != null && x != only)) return;
                p = x;
                _pending = null;
                p.Timer?.Dispose();
                set = _settings;
                signals = _signals.ToArray();
                others = _others.ToArray();
                if (_signals.LostSeq > p.Seq || _others.LostSeq > p.Seq) p.Notes.Add("The slot was very busy after the trigger, so part of what followed is missing.");
            }
            try
            {
                var info = p.Program.Wait(TimeSpan.FromSeconds(2)) ? p.Program.Result : p.Info;
                var events = p.Signals.Concat(p.Others).Where(i => i.Ts >= p.Cutoff && i.Seq <= p.Seq)
                    .Concat(signals.Concat(others).Where(i => i.Seq > p.Seq)).OrderBy(i => i.Seq).Select(i => Event(i, p)).ToList();
                var capture = new FlightCapture(info)
                {
                    SavedAt = _time.GetLocalNow(), Also = p.Also, Notes = p.Notes, Counts = events.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count()),
                    SlotState = p.State with { StateWhenSaved = _slot.State.ToString() }, Events = events
                };
                FlightNeeded? needed = null;
                try { needed = _needed(_slot.Number); } catch (Exception) { /* a capture is saved whatever a list of reports does */ }
                _store.Save(capture, set.Keep, needed);
                _lastError = null;
                saved = capture.ToInfo();
                level = "Notice";
                message = $"The flight recorder saved a capture of {events.Count} events: {capture.Reason}";
            }
            catch (Exception e)
            {
                _lastError = e.Message;
                level = "Warning";
                message = $"The flight recorder couldn't save a capture ({p.Info.Reason}): {e.Message}";
            }
        }
        // Outside the lock: whoever listens may call the recorder again.
        _slot.Log(level, message);
        if (saved != null) try { _saved(saved); } catch { }
    }

    private FlightEvent Event(in Item i, Pending p)
    {
        var ms = Math.Round((i.Ts - p.Ts) * 1000.0 / _time.TimestampFrequency, 3);
        var e = i.Data as FlightEvent;
        if (i.Data is TraceEvent t)
            e = new FlightEvent
            {
                Kind = FlightKinds.Signal, Name = t.Signal, Type = TypeName(t.Kind), Value = ValueText(t.Value), Source = t.Source, Symbol = t.Symbol, Cause = t.Cause,
                Depth = t.Depth == 0 ? null : t.Depth, Chain = t.Chain == 0 ? null : t.Chain
            };
        return e! with { T = ms, Time = p.Info.TriggeredAt.AddMilliseconds(ms), Length = i.CutFrom == 0 ? null : i.CutFrom };
    }

    public FlightStatus Status()
    {
        lock (_gate)
        {
            if (!_on) return new(_settings, null, 0, 0, null, null, null, null, _skipped, _lastError);
            var oldest = Math.Min(_signals.OldestTs ?? long.MaxValue, _others.OldestTs ?? long.MaxValue);
            return new(_settings, _since, _signals.Count + _others.Count, _signals.Bytes + _others.Bytes,
                oldest == long.MaxValue ? null : _time.GetLocalNow() - _time.GetElapsedTime(oldest),
                _pending?.Info.Id, _pending?.Info.Reason, _pending?.ReadyAt, _skipped, _lastError);
        }
    }
}
