using OpenVP.Core.Alerts;

namespace OpenVP.Core.Events;

/// <summary>What a <see cref="SlotEvent"/> is. Signal changes aren't here: they are in the <see cref="SignalJournal"/>.</summary>
public enum SlotEventKind { Log, Exception, Tx, Rx, Alert, Device, Page, State }

/// <summary>Something that happened in a slot, other than a signal change.</summary>
public sealed record SlotEvent(SlotEventKind Kind, string Name, string Text)
{
    public long Seq { get; init; }
    /// <summary>The number the next signal change got: changes with a lower number came before this event.</summary>
    public long Mark { get; init; }
    public DateTimeOffset Time { get; init; }
    public string? Detail { get; init; }
    /// <summary>A port: where the text came from (<see cref="TrafficOrigin"/>). An exception: what was running.</summary>
    public string? Source { get; init; }
    /// <summary>The log level, or the alert's severity.</summary>
    public string? Level { get; init; }
    public uint IpId { get; init; }
    public uint Join { get; init; }
    /// <summary>The device came online, or the page's join went high.</summary>
    public bool On { get; init; }
}

/// <summary>A place in a slot's events: everything up to it has been looked at. Its text is what a caller passes back.</summary>
public readonly record struct EventCursor(string Epoch, long Seq, long Mark, DateTimeOffset Time)
{
    public override string ToString() => FormattableString.Invariant($"{Epoch}-{Seq}-{Mark}-{Time.ToUnixTimeMilliseconds()}");

    public static EventCursor Parse(string text)
    {
        var p = (text ?? "").Trim().Split('-');
        if (p.Length == 4 && p[0].Length is > 0 and <= 16 && Number(p[1], out var seq) && Number(p[2], out var mark) && Number(p[3], out var ms) && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return new(p[0], seq, mark, DateTimeOffset.FromUnixTimeMilliseconds(ms));
        throw new ArgumentException("That isn't a cursor. Pass the cursor of an earlier answer exactly as it was.");
        static bool Number(string s, out long n) => long.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n);
    }
}

/// <summary>
/// The latest events of one slot, numbered, so that a caller who waits for something in several calls misses nothing in between. Signal
/// changes stay in the slot's <see cref="SignalJournal"/>; each event notes the journal's mark, which puts both in one order. Like the journal
/// it listens only while it is wanted: <see cref="Touch"/> starts it, and it stops by itself once nobody has asked for <see cref="IdleTimeout"/>.
/// Each kind of event has its own limits, so a chatty serial port can't push out an exception.
/// </summary>
public sealed class SlotEventFeed(ProgramSlot slot, SignalJournal journal, AlertEngine? alerts = null) : IDisposable
{
    public const int MaxText = 4096, MaxPerKind = 2000, MaxCharsPerKind = 500_000;

    private sealed class Lane
    {
        private readonly Queue<SlotEvent> _q = new();
        private long _chars;
        /// <summary>The newest event that was dropped to make room.</summary>
        public long LostSeq { get; private set; }
        public IEnumerable<SlotEvent> Items => _q;
        private static long Size(SlotEvent e) => e.Name.Length + e.Text.Length + (e.Detail?.Length ?? 0);
        public void Add(SlotEvent e)
        {
            _q.Enqueue(e);
            _chars += Size(e);
            while (_q.Count > MaxPerKind || _chars > MaxCharsPerKind) { var old = _q.Dequeue(); _chars -= Size(old); LostSeq = old.Seq; }
        }
        public void Clear() { _q.Clear(); _q.TrimExcess(); _chars = 0; LostSeq = 0; }
    }

    private readonly object _switch = new();   // starting and stopping
    private readonly object _gate = new();     // the events; held only for moments, also by the slot's thread
    private readonly Lane[] _lanes = Enum.GetValues<SlotEventKind>().Select(_ => new Lane()).ToArray();
    private long _seq;
    private string _epoch = "";
    private volatile bool _on;
    private DateTimeOffset _lastUsed;
    private SlotState _lastState;
    private DeviceTap? _tap;

    public ProgramSlot Slot { get; } = slot;
    public SignalJournal Journal { get; } = journal;
    public bool HasAlerts => alerts != null;
    public TimeSpan IdleTimeout { get; init; } = SignalJournal.IdleTimeout;

    /// <summary>True while it is listening.</summary>
    public bool Recording => _on;

    /// <summary>Start listening if it isn't already, and go on for another <see cref="IdleTimeout"/>.</summary>
    public void Touch()
    {
        lock (_switch)
        {
            lock (_gate) _lastUsed = DateTimeOffset.UtcNow;
            Journal.Touch();
            if (_on) return;
            lock (_gate)
            {
                foreach (var l in _lanes) l.Clear();
                _epoch = Guid.NewGuid().ToString("N")[..8];
                _lastState = Slot.State;
                _on = true;
            }
            Slot.StateChanged += OnState;
            Slot.Processor.LogWritten += OnLog;
            Slot.Exceptions.Added += OnException;
            Slot.Io.Ports.TrafficSeen += OnTraffic;
            Slot.Io.Sockets.TrafficSeen += OnTraffic;
            if (alerts != null) alerts.Raised += OnAlert;
            _tap = new DeviceTap(Slot, null, OnFeedback, OnOnline);
        }
    }

    private void Stop(bool onlyIfIdle)
    {
        lock (_switch)
        {
            if (!_on || (onlyIfIdle && !Idle())) return;
            Slot.StateChanged -= OnState;
            Slot.Processor.LogWritten -= OnLog;
            Slot.Exceptions.Added -= OnException;
            Slot.Io.Ports.TrafficSeen -= OnTraffic;
            Slot.Io.Sockets.TrafficSeen -= OnTraffic;
            if (alerts != null) alerts.Raised -= OnAlert;
            _tap?.Dispose();
            _tap = null;
            lock (_gate) { _on = false; foreach (var l in _lanes) l.Clear(); }
        }
    }

    private bool Idle() { lock (_gate) return DateTimeOffset.UtcNow - _lastUsed > IdleTimeout; }

    public void Dispose() => Stop(false);

    // ------------------------------------------------------------------ what happens, on whatever thread it happens

    private void Add(SlotEvent e)
    {
        lock (_gate)
        {
            if (!_on) return;
            // The mark is read inside the lock, as the events are, so the events and the signal changes have one order (see ReadAfter).
            _lanes[(int)e.Kind].Add(e with { Text = Cut(e.Text), Detail = e.Detail is { } d ? Cut(d) : null, Seq = ++_seq, Mark = Journal.Mark, Time = DateTimeOffset.Now });
        }
        if (Idle()) Stop(true);
    }

    private static string Cut(string s) => s.Length > MaxText ? s[..MaxText] : s;

    private void OnLog(LogEntry e) { if (e.Slot == Slot.Number) Add(new(SlotEventKind.Log, e.FromProgram ? "program" : "OpenVP", e.Message) { Level = e.Level, Detail = e.Detail }); }

    private void OnException(ProgramException e) => Add(new(SlotEventKind.Exception, e.Type, e.Message) { Source = e.Source, Detail = e.Stack });

    private void OnTraffic(string port, TrafficDir dir, string text, string origin) =>
        Add(new(dir == TrafficDir.Tx ? SlotEventKind.Tx : SlotEventKind.Rx, port, text) { Source = origin });

    private void OnAlert(AlertCandidate a)
    {
        if (a.Slot is { } n && n != Slot.Number) return;
        Add(new(SlotEventKind.Alert, a.Kind, a.Title) { Detail = a.Message, Level = a.Severity.ToString().ToLowerInvariant() });
    }

    private void OnOnline(JoinDevice d, bool on) => Add(new(SlotEventKind.Device, $"{d.IpId:X2}", d.Description) { IpId = d.IpId, On = on });

    private void OnFeedback(JoinDevice d, JoinKey key, object value)
    {
        if (key.Kind != SigKind.Digital || key.SmartObject != 0 || key.Component != null) return;
        var on = value is true;
        Add(new(SlotEventKind.Page, $"{d.IpId:X2}", on ? "high" : "low") { IpId = d.IpId, Join = key.Join, On = on });
    }

    private void OnState(ProgramSlot s)
    {
        SlotState now;
        lock (_gate)
        {
            now = s.State;
            if (now == _lastState) return;   // a name or a setting changed
            _lastState = now;
        }
        Add(new(SlotEventKind.State, "program", now.ToString()));
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Now, as a cursor.</summary>
    public EventCursor Now() { lock (_gate) return new(_epoch, _seq, Journal.Mark, DateTimeOffset.Now); }

    /// <summary>The events after <paramref name="seq"/>, oldest first.</summary>
    public List<SlotEvent> ReadAfter(long seq)
    {
        lock (_gate) return seq >= _seq ? [] : _lanes.SelectMany(l => l.Items).Where(e => e.Seq > seq).OrderBy(e => e.Seq).ToList();
    }

    /// <summary>The kept events of one kind up to and including <paramref name="seq"/>, oldest first.</summary>
    public List<SlotEvent> UpTo(SlotEventKind kind, long seq) { lock (_gate) return _lanes[(int)kind].Items.Where(e => e.Seq <= seq).ToList(); }

    /// <summary>True if events of this kind after <paramref name="seq"/> had to be dropped.</summary>
    public bool Lost(SlotEventKind kind, long seq) { lock (_gate) return _lanes[(int)kind].LostSeq > seq; }
}
