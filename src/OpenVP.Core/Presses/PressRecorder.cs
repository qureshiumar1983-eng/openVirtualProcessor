namespace OpenVP.Core.Presses;

/// <summary>What the recorder of a slot is doing.</summary>
/// <param name="State"><c>idle</c>, <c>waiting</c> (for a press) or <c>following</c> (one was made).</param>
/// <param name="Until">When it stops waiting or following.</param>
/// <param name="Last">How the last recording ended when it has no press: nobody touched a panel, it was cancelled, or it failed.</param>
public sealed record PressStatus(string State, DateTimeOffset? Until, string? By, string? IpId, string? Last, IReadOnlyList<PressInfo> Presses);

/// <summary>
/// "Record the next press": listens to one slot until a panel is touched, follows that press for a few seconds and keeps what it did. It only listens: nothing in
/// the room is touched, and a slot nobody records pays nothing. It stops by itself. What it recorded can hold passwords from device traffic, so it stays in
/// memory (the last <see cref="Kept"/> of each slot) and is gone when OpenVP stops.
/// </summary>
public sealed class PressRecorder : IDisposable
{
    public const int Kept = 10, MaxWaitSeconds = 300, MaxFollowSeconds = 30, DefaultWaitSeconds = 60, DefaultFollowSeconds = 5;
    private const int MaxBefore = 2000, MaxAfter = 5000, MaxText = 1024, BeforeSeconds = 30;

    private readonly Processor _processor;
    private readonly Func<ProgramSlot, PressWiring> _wiring;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Session?[] _now;
    private readonly List<PressTrace>[] _done;
    private readonly string?[] _last;
    private bool _disposed;

    /// <param name="wiring">The slot's wiring and names, asked for when a press has been followed; never on the slot's thread.</param>
    public PressRecorder(Processor processor, Func<ProgramSlot, PressWiring>? wiring = null, TimeProvider? time = null)
    {
        _processor = processor;
        _wiring = wiring ?? (s => PressWiring.Of(s));
        _time = time ?? TimeProvider.System;
        _now = new Session?[processor.Slots.Count];
        _done = processor.Slots.Select(_ => new List<PressTrace>()).ToArray();
        _last = new string?[processor.Slots.Count];
    }

    /// <summary>A press was followed. Raised on a background thread.</summary>
    public event Action<PressTrace>? Recorded;

    /// <summary>
    /// Wait for the next press. Throws <see cref="ArgumentException"/> for a number out of range and <see cref="InvalidOperationException"/> when no program runs
    /// or a recording is already going on.
    /// </summary>
    /// <param name="ipId">Only a press on this panel (the program's IP ID); null for any panel, or a signal set by hand.</param>
    public PressStatus Start(int slot, uint? ipId = null, int waitSeconds = DefaultWaitSeconds, int followSeconds = DefaultFollowSeconds, string? by = null)
    {
        if (waitSeconds is < 5 or > MaxWaitSeconds) throw new ArgumentException($"The time to wait for a press must be 5 to {MaxWaitSeconds} seconds.");
        if (followSeconds is < 1 or > MaxFollowSeconds) throw new ArgumentException($"The time to follow a press must be 1 to {MaxFollowSeconds} seconds.");
        var s = _processor.Slot(slot);
        if (s.State != SlotState.Running) throw new InvalidOperationException("The program in this slot isn't running, so a press would do nothing.");
        if (ipId is { } ip && s.FindDevice(ip) == null) throw new ArgumentException($"The program has no device at IP ID {ip:X2}.");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_now[s.Number - 1] is { } busy) throw new InvalidOperationException($"A press is already being recorded in this slot{(busy.By is { } who ? $", started by {who}" : "")}.");
            _last[s.Number - 1] = null;
            _now[s.Number - 1] = new Session(this, s, ipId, TimeSpan.FromSeconds(waitSeconds), TimeSpan.FromSeconds(followSeconds), by);
        }
        return Status(slot);
    }

    /// <summary>Stop waiting. False when nothing was being recorded. A press that is being followed is kept as far as it got.</summary>
    public bool Cancel(int slot)
    {
        Session? s;
        lock (_gate) s = _now[_processor.Slot(slot).Number - 1];
        s?.End(cancelled: true);
        return s != null;
    }

    public PressStatus Status(int slot)
    {
        var i = _processor.Slot(slot).Number - 1;
        lock (_gate)
        {
            var list = _done[i].Select(t => t.Press).Reverse().ToList();
            return _now[i] is { } s ? s.Look(list) : new PressStatus("idle", null, null, null, _last[i], list);
        }
    }

    public PressTrace? Get(int slot, string? id) { var i = _processor.Slot(slot).Number - 1; lock (_gate) return _done[i].Find(t => t.Press.Id == id); }

    /// <summary>Forget what was recorded in a slot.</summary>
    public void Clear(int slot) { var i = _processor.Slot(slot).Number - 1; lock (_gate) _done[i].Clear(); }

    private void Ended(Session s, PressTrace? trace, string? why)
    {
        lock (_gate)
        {
            var i = s.Slot.Number - 1;
            if (_now[i] == s) _now[i] = null;
            _last[i] = why;
            if (_disposed) return;
            if (trace != null)
            {
                _done[i].Add(trace);
                if (_done[i].Count > Kept) _done[i].RemoveAt(0);
            }
        }
        if (trace != null) try { Recorded?.Invoke(trace); } catch { }
    }

    public void Dispose()
    {
        List<Session> open;
        lock (_gate) { if (_disposed) return; _disposed = true; open = _now.OfType<Session>().ToList(); }
        foreach (var s in open) s.End(cancelled: true);
    }

    /// <summary>One recording: a short look back while it waits, then the press and what follows.</summary>
    private sealed class Session
    {
        private readonly PressRecorder _owner;
        private readonly uint? _ipId;
        private readonly TimeSpan _follow;
        private readonly object _lock = new(); // held only for moments, also by the slot's thread
        private readonly List<(long Ts, FlightEvent E)> _after = new();
        private readonly Queue<(long Ts, FlightEvent E)> _before = new();
        private readonly DeviceTap _tap;
        private readonly ITimer _timer;
        private readonly long _startTs;
        private readonly string? _by;
        private long _pressTs;
        private DateTimeOffset _until, _pressed;
        private bool _following, _over, _cut;

        public ProgramSlot Slot { get; }
        public string? By => _by;

        public Session(PressRecorder owner, ProgramSlot slot, uint? ipId, TimeSpan wait, TimeSpan follow, string? by)
        {
            _owner = owner; Slot = slot; _ipId = ipId; _follow = follow; _by = by;
            _startTs = owner._time.GetTimestamp();
            _until = owner._time.GetLocalNow() + wait;
            // First, so a press that comes at once finds it; it can't fire before the rest is set, seconds from now.
            _timer = owner._time.CreateTimer(_ => End(), null, wait, Timeout.InfiniteTimeSpan);
            slot.Traced += OnTrace;
            slot.StateChanged += OnState;
            slot.Processor.LogWritten += OnLog;
            slot.Exceptions.Added += OnException;
            slot.Io.Ports.TrafficSeen += OnTraffic;
            slot.Io.Sockets.TrafficSeen += OnTraffic;
            _tap = new DeviceTap(slot, OnInput, null);
        }

        public PressStatus Look(List<PressInfo> done) { lock (_lock) return new PressStatus(_following ? "following" : "waiting", _until, _by, _ipId?.ToString("X2"), null, done); }

        private void OnTrace(TraceEvent e) => Add(new FlightEvent
        {
            Kind = FlightKinds.Signal, Name = e.Signal, Type = AutoPanel.KindName(e.Kind), Value = Text(e.Value), Source = e.Source, Symbol = e.Symbol, Cause = e.Cause,
            Depth = e.Depth == 0 ? null : e.Depth, Chain = e.Chain == 0 ? null : e.Chain
        });
        private void OnInput(JoinDevice d, JoinKey key, object value, InputSource source)
        {
            if (source == InputSource.Device) return; // nobody touched it: a device's own status, or a button freed because its panel went away
            Add(new FlightEvent
            {
                Kind = source == InputSource.Eisc ? FlightKinds.Eisc : FlightKinds.Touch, Name = $"IPID{d.IpId:X2}.in.{key}", Type = AutoPanel.KindName(key.Kind), Value = Text(value),
                Source = ForceScope.Active ? "debugger" : null
            }, d.IpId);
        }
        private void OnTraffic(string port, TrafficDir dir, string text, string origin) => Add(new FlightEvent { Kind = dir == TrafficDir.Tx ? FlightKinds.Tx : FlightKinds.Rx, Name = port, Value = text, Source = origin });
        private void OnLog(LogEntry e) { if (e.Slot == Slot.Number && e.FromProgram) Add(new FlightEvent { Kind = FlightKinds.Log, Name = e.Level, Value = e.Message, Source = "program" }); }
        private void OnException(ProgramException e) => Add(new FlightEvent { Kind = FlightKinds.Exception, Name = e.Type, Value = e.Message, Source = e.Source });
        private void OnState(ProgramSlot s) { if (s.State != SlotState.Running) Add(new FlightEvent { Kind = FlightKinds.State, Value = s.State.ToString() }); }
        private static string Text(object? v) => v is bool b ? (b ? "1" : "0") : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";

        private void Add(FlightEvent e, uint? ip = null)
        {
            if (e.Value is { Length: > MaxText } v) e = e with { Value = v[..MaxText], Length = v.Length };
            lock (_lock)
            {
                if (_over) return;
                var ts = _owner._time.GetTimestamp(); // read inside the lock, so the order and the times agree
                if (_following)
                {
                    if (_after.Count < MaxAfter) _after.Add((ts, e)); else _cut = true;
                    return;
                }
                if (PressFollower.Starts(e) && (_ipId == null || _ipId == ip))
                {
                    _following = true;
                    _pressTs = ts;
                    _pressed = _owner._time.GetLocalNow();
                    _until = _pressed + _follow;
                    _after.Add((ts, e));
                    _timer.Change(_follow, Timeout.InfiniteTimeSpan);
                    return;
                }
                _before.Enqueue((ts, e));
                while (_before.Count > MaxBefore || (_before.TryPeek(out var old) && _owner._time.GetElapsedTime(old.Ts, ts).TotalSeconds > BeforeSeconds)) _before.Dequeue();
            }
        }

        public void End(bool cancelled = false)
        {
            bool pressed;
            long now;
            lock (_lock)
            {
                if (_over) return;
                now = _owner._time.GetTimestamp();
                // The wait ran out in the same moment as the press: its own time starts now.
                if (!cancelled && _following && _owner._time.GetElapsedTime(_pressTs, now) < _follow - TimeSpan.FromMilliseconds(50)) return;
                _over = true;
                pressed = _following;
            }
            Slot.Traced -= OnTrace;
            Slot.StateChanged -= OnState;
            Slot.Processor.LogWritten -= OnLog;
            Slot.Exceptions.Added -= OnException;
            Slot.Io.Ports.TrafficSeen -= OnTraffic;
            Slot.Io.Sockets.TrafficSeen -= OnTraffic;
            _tap.Dispose();
            _timer.Dispose();
            if (!pressed) { _owner.Ended(this, null, cancelled ? "It was cancelled before a panel was touched." : "Nobody touched a panel in time."); return; }
            PressTrace? trace = null;
            string? why = null;
            try
            {
                // Nothing is added any more, so the lists can be read without the lock.
                double Ms(long ts) => Math.Round(_owner._time.GetElapsedTime(_pressTs, ts).TotalMilliseconds, 3);
                var events = _before.Concat(_after).Select(x => x.E with { T = Ms(x.Ts), Time = _pressed.AddMilliseconds(Ms(x.Ts)) }).ToList();
                var notes = new List<string>();
                if (_owner._time.GetElapsedTime(_startTs, _pressTs).TotalSeconds < 5) notes.Add("The press came less than 5 s after recording began, so something the program does regularly may show up as likely.");
                if (_cut) notes.Add($"The slot was very busy: only the first {MaxAfter} events after the press were kept.");
                trace = PressFollower.Follow(RecordingIds.NewId(_pressed), Slot.Number, events, _before.Count, _owner._wiring(Slot), Math.Min(_follow.TotalMilliseconds, Ms(now)), notes: notes);
            }
            catch (Exception e) { why = $"The press couldn't be followed: {e.Message}"; }
            _owner.Ended(this, trace, why);
        }
    }
}
