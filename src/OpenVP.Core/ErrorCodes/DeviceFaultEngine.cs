using OpenVP.Core.Alerts;

namespace OpenVP.Core.ErrorCodes;

/// <summary>A decoded device, for the console.</summary>
/// <param name="Problem">Why nothing is decoded, or what looks wrong; null when all is well.</param>
/// <param name="Replies">Whole replies read since the link was made or OpenVP started.</param>
/// <param name="Dropped">Pieces of text left out because they came faster than they could be decoded.</param>
/// <param name="Skipped">Replies left out because they were longer than <see cref="ErrorLines.MaxLine"/>.</param>
/// <param name="NotKept">Faults left out because too many were active already.</param>
/// <param name="Simulated">The last reply came from a device simulator, so this says nothing about the real device.</param>
public sealed record FaultDeviceView(int Slot, ErrorTableLink Link, string? TableName, string? Problem, IReadOnlyList<DeviceFault> Active,
    DateTimeOffset? LastReply, long Replies, long Dropped, long Skipped, long NotKept, bool Simulated = false);

/// <summary>
/// Follows what the assigned COM ports and sockets of every slot receive, decodes it with their tables, and keeps each device's active faults
/// and the last ones there were, in memory. A new fault raises an alert of the kind <see cref="AlertKinds.DeviceFault"/>, and it is resolved when
/// the device says the fault is gone. The thread that carries the text only puts it in a bounded queue; the thread pool decodes it. A slot in which
/// nothing is assigned isn't followed at all. OpenVP only listens: it never asks a device anything.
/// </summary>
public sealed class DeviceFaultEngine : IDisposable
{
    public const int MaxQueued = 500;
    private const int MaxQueuedChars = 1_000_000, MaxStreams = 16;
    private const long MaxAllChars = 16_000_000;
    /// <summary>An alert stays at least this long, so a fault that comes and goes doesn't fill the alert history. A one-off is raised again at most this often.</summary>
    public static readonly TimeSpan AlertHold = TimeSpan.FromSeconds(30), OneOffEvery = TimeSpan.FromSeconds(60);

    /// <summary>The live side of a link. The readers belong to whoever decodes (one at a time); the rest is guarded by the engine's locks.</summary>
    internal sealed class Device(ProgramSlot slot, ErrorTableLink link, CompiledErrorTable table)
    {
        public readonly ProgramSlot Slot = slot;
        public ErrorTableLink Link = link;
        public readonly CompiledErrorTable Table = table;
        public readonly FaultBoard Board = new(table);
        public readonly LinkedList<(string Stream, ErrorLines Lines)> Readers = new(); // the one used last is first
        public volatile bool Gone;
        // Guarded by _queueGate.
        public int Queued; public long QueuedChars, Dropped; public bool Gap;
        // Guarded by _gate.
        public long Replies, Skipped; public int Waiting; public DateTimeOffset? LastReply; public bool Simulated;
    }

    private sealed record Piece(Device Device, string Stream, string? Text, bool Simulator, bool AfterGap); // no text: forget half a reply

    private sealed class RaisedAlert { public DateTimeOffset At; public string? Over; }

    private readonly Processor _processor;
    private readonly ErrorTableStore _tables;
    private readonly AlertEngine? _alerts;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new(), _queueGate = new(), _alertGate = new();
    private readonly Dictionary<(int Slot, string Link), Device> _devices = new();
    private readonly Dictionary<string, CompiledErrorTable> _compiled = new();
    private readonly Dictionary<string, RaisedAlert> _raised = new();
    private readonly List<AlertCandidate> _oneOffs = new();
    private readonly Queue<Piece> _queue = new();
    private readonly List<Action> _unhook = new();
    private readonly Timer _timer;
    private long _queuedChars;
    private bool _decoding, _changed, _disposed;

    /// <param name="alerts">Null: faults are listed, but raise no alerts.</param>
    public DeviceFaultEngine(Processor processor, ErrorTableStore tables, AlertEngine? alerts, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _tables = tables; _alerts = alerts;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        foreach (var slot in processor.Slots)
        {
            var s = slot;
            Action links = () => { Rebuild(s); Tick(); };
            Action<ProgramSlot> state = OnState;
            s.Io.ErrorTables.Changed += links; s.StateChanged += state;
            _unhook.Add(() => { s.Io.ErrorTables.Changed -= links; s.StateChanged -= state; });
        }
        tables.Changed += OnTables;
        _unhook.Add(() => tables.Changed -= OnTables);
        foreach (var slot in processor.Slots) Rebuild(slot);
    }

    /// <summary>Raised after faults came or went, on the thread that found out. Handlers must be quick.</summary>
    public event Action? Changed;

    // ------------------------------------------------------------------ what is followed

    private void OnTables()
    {
        foreach (var slot in _processor.Slots) Rebuild(slot);
        Tick();
    }

    private void Rebuild(ProgramSlot slot)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var links = slot.Io.ErrorTables.All;
            var devices = new List<Device>();
            foreach (var l in links)
            {
                if (!l.Enabled || Compiled(l.TableId) is not { } table) continue;
                var key = (slot.Number, l.Id);
                if (_devices.TryGetValue(key, out var old) && old.Table == table && old.Link.SameSource(l)) old.Link = l;
                else
                {
                    if (old != null) Retire(old, "The device's error table or its settings were changed.");
                    _devices[key] = new Device(slot, l, table);
                }
                devices.Add(_devices[key]);
            }
            foreach (var (key, d) in _devices.Where(x => x.Key.Slot == slot.Number && !devices.Contains(x.Value)).ToList())
            {
                Retire(d, "The device is no longer decoded.");
                _devices.Remove(key);
            }
            slot.Io.ErrorTables.Feed = devices.Count == 0 ? null : new ErrorFeed(slot.Io, devices, Take);
            _changed = true;
        }
    }

    private CompiledErrorTable? Compiled(string id)
    {
        var t = _tables.Get(id);
        if (t == null) { _compiled.Remove(id); return null; }
        if (!_compiled.TryGetValue(id, out var c) || !ReferenceEquals(c.Table, t)) _compiled[id] = c = new CompiledErrorTable(t);
        return c;
    }

    private void Retire(Device d, string why)
    {
        d.Gone = true;
        foreach (var e in d.Board.Active) Over(d, e, why);
    }

    // The program stopped: half a reply from before doesn't belong to what comes next. Its faults stay, the device still has them.
    private void OnState(ProgramSlot slot)
    {
        if (slot.State == SlotState.Running || slot.Io.ErrorTables.Feed == null) return;
        List<Device> devices;
        lock (_gate) devices = _devices.Values.Where(d => d.Slot == slot).ToList();
        foreach (var d in devices) Put(new Piece(d, "", null, false, false));
    }

    // ------------------------------------------------------------------ the queue

    private void Take(Device d, string stream, string text, bool simulator)
    {
        lock (_queueGate)
        {
            if (d.Queued >= MaxQueued || d.QueuedChars + text.Length > MaxQueuedChars || _queuedChars + text.Length > MaxAllChars) { d.Dropped++; d.Gap = true; return; }
            var gap = d.Gap; d.Gap = false;
            Put(new Piece(d, stream, text, simulator, gap));
        }
    }

    private void Put(Piece p)
    {
        lock (_queueGate)
        {
            if (_disposed) return;
            _queue.Enqueue(p);
            if (p.Text != null) { p.Device.Queued++; p.Device.QueuedChars += p.Text.Length; _queuedChars += p.Text.Length; }
            if (_decoding) return;
            _decoding = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(static e => e.Decode(), this, false);
    }

    private void Decode()
    {
        while (true)
        {
            Piece? p;
            lock (_queueGate)
                if (_queue.TryDequeue(out p) && p.Text != null) { p.Device.Queued--; p.Device.QueuedChars -= p.Text.Length; _queuedChars -= p.Text.Length; }
            try { if (p != null) Decode(p); else Tick(); }
            catch (Exception e) { Log($"Decoding a device's replies failed: {e.Message}"); }
            if (p != null) continue;
            lock (_queueGate)
                if (_queue.Count == 0) { _decoding = false; Monitor.PulseAll(_queueGate); return; }
        }
    }

    private void Decode(Piece p)
    {
        var d = p.Device;
        if (d.Gone) return;
        if (p.Text == null) { d.Readers.Clear(); lock (_gate) d.Waiting = 0; return; }
        // Text was lost somewhere, on whichever connection: none of them may join two halves.
        if (p.AfterGap) foreach (var r in d.Readers) r.Lines.Gap();
        var node = d.Readers.First;
        while (node != null && node.Value.Stream != p.Stream) node = node.Next;
        if (node != null) d.Readers.Remove(node);
        else
        {
            node = new((p.Stream, new ErrorLines(d.Link.Terminators ?? d.Table.Table.Terminators)));
            if (p.AfterGap) node.Value.Lines.Gap();
        }
        d.Readers.AddFirst(node);
        if (d.Readers.Count > MaxStreams) d.Readers.RemoveLast();

        var lines = node.Value.Lines;
        var replies = new List<string>();
        var tooLong = lines.TooLong;
        lines.Feed(p.Text, replies);
        lock (_gate) { d.Waiting = lines.Waiting; d.Skipped += lines.TooLong - tooLong; }
        foreach (var reply in replies)
        {
            HashSet<int> active;
            lock (_gate) active = d.Board.ActiveRules();
            var decoded = d.Table.Decode(reply, active); // may take a while, so without the lock
            var now = _clock();
            lock (_gate)
            {
                if (d.Gone) return;
                d.Replies++; d.LastReply = now; d.Simulated = p.Simulator;
                var (cleared, once) = d.Board.Apply(decoded, now, p.Simulator);
                foreach (var e in cleared) Over(d, e, $"{e.ClearedBy}.");
                foreach (var e in once)
                {
                    if (!e.Alert || (e.Alerted is { } at && now - at < OneOffEvery) || _oneOffs.Count >= 1000) continue;
                    e.Alerted = now;
                    _oneOffs.Add(Alert(d, e));
                }
                if (cleared.Count > 0 || decoded.Hits.Count > 0) _changed = true;
            }
        }
    }

    private void Log(string message) => _processor.WriteLog(new LogEntry(DateTimeOffset.Now, 0, "Error", message));

    /// <summary>Waits until everything received so far is decoded. False if that took longer than <paramref name="timeout"/>.</summary>
    public bool Flush(TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_queueGate)
        {
            while (_decoding)
            {
                var left = end - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.Wait(_queueGate, (int)Math.Min(left, 1000));
            }
            return true;
        }
    }

    // ------------------------------------------------------------------ alerts

    private static string Key(Device d, FaultBoard.Entry e) => $"device.fault:{d.Slot.Number}:{d.Link.Id}:{e.Code.ToUpperInvariant()}";

    // Called with _gate held: the fault is over; its alert is resolved by the next Tick that may.
    private void Over(Device d, FaultBoard.Entry e, string why) { if (_raised.TryGetValue(Key(d, e), out var r)) r.Over = why; }

    private static AlertCandidate Alert(Device d, FaultBoard.Entry e)
    {
        var f = e.View();
        var text = string.Join(" ", new[] { f.Meaning, f.Action }.Where(s => s.Length > 0).Select(DeviceFault.Dot));
        if (f.FromSimulator) text = $"{text} (A device simulator said this, not the real device.)".Trim();
        return new(AlertKinds.DeviceFault, Key(d, e), f.Severity, $"Slot {d.Slot.Number}{(string.IsNullOrWhiteSpace(d.Slot.Name) ? "" : $" ({d.Slot.Name})")}: {d.Link.Name}: {f.Title}",
            text.Length > 0 ? text : f.Title, d.Slot.Number, !f.Lasting,
            [new("Device", d.Link.Name), new("Code", f.Code), new("Reply", f.Reply), new("For", f.Audience == FaultAudience.User ? "anyone in the room" : "a technician")]);
    }

    /// <summary>Brings the alerts in line with the faults. Runs by itself after every change; public for tests with their own clock.</summary>
    public void Tick()
    {
        bool changed;
        lock (_alertGate)
        {
            var raise = new List<AlertCandidate>(); var resolve = new List<(string Key, string? Why)>();
            lock (_gate)
            {
                changed = _changed; _changed = false;
                if (_disposed) return;
                if (_alerts != null && (changed || _raised.Count > 0 || _oneOffs.Count > 0))
                {
                    var now = _clock();
                    var active = new HashSet<string>();
                    foreach (var d in _devices.Values)
                        foreach (var e in d.Board.Active)
                        {
                            if (!e.Alert) continue;
                            var key = Key(d, e);
                            active.Add(key);
                            if (_raised.TryGetValue(key, out var r)) r.Over = null;
                            else { _raised[key] = new RaisedAlert { At = now }; raise.Add(Alert(d, e)); }
                        }
                    TimeSpan? next = null;
                    foreach (var (key, r) in _raised.Where(x => !active.Contains(x.Key)).ToList())
                    {
                        var left = r.At + AlertHold - now;
                        if (left <= TimeSpan.Zero || left > AlertHold) { _raised.Remove(key); resolve.Add((key, r.Over)); } // the second: the clock was set back
                        else if (next == null || left < next) next = left;
                    }
                    raise.AddRange(_oneOffs); _oneOffs.Clear();
                    if (next is { } wait) _timer.Change(wait + TimeSpan.FromMilliseconds(20), Timeout.InfiniteTimeSpan);
                }
            }
            foreach (var c in raise) try { _alerts!.Raise(c); } catch (Exception e) { Log($"Couldn't raise a device alert: {e.Message}"); }
            foreach (var (key, why) in resolve) try { _alerts!.Resolve(key, why); } catch (Exception e) { Log($"Couldn't resolve a device alert: {e.Message}"); }
        }
        if (changed) try { Changed?.Invoke(); } catch { }
    }

    // ------------------------------------------------------------------ reading and clearing

    /// <summary>Every device that has a table, of one slot or of all, with its active faults (worst first).</summary>
    public IReadOnlyList<FaultDeviceView> Devices(int? slot = null) =>
        _processor.Slots.Where(s => slot == null || s.Number == slot).SelectMany(s => s.Io.ErrorTables.All.Select(l => View(s, l))).ToList();

    /// <summary>The slot's faults that haven't gone away, in words ("Boardroom projector: Filter clogged. Clean the filter."), without those a simulator made up. Null when no reply was read, so nobody knows.</summary>
    public IReadOnlyList<string>? Lasting(int slot) => Devices(slot).Where(d => d is { LastReply: not null, Simulated: false }).ToList() is { Count: > 0 } heard
        ? heard.SelectMany(d => d.Active.Where(f => f is { Lasting: true, FromSimulator: false }).Select(f => $"{d.Link.Name}: {f.Summary}")).ToList() : null;

    public FaultDeviceView? Find(int slot, string linkId) =>
        _processor.IsValidSlot(slot) && _processor.Slot(slot).Io.ErrorTables.Find(linkId) is { } l ? View(_processor.Slot(slot), l) : null;

    private FaultDeviceView View(ProgramSlot slot, ErrorTableLink link)
    {
        var table = _tables.Get(link.TableId);
        lock (_gate)
        {
            if (!_devices.TryGetValue((slot.Number, link.Id), out var d))
                return new(slot.Number, link, table?.Name, table == null ? $"There is no error table “{link.TableId}”." : null, [], null, 0, 0, 0, 0);
            long dropped; lock (_queueGate) dropped = d.Dropped;
            var slow = d.Table.TooSlow;
            var problem = slow.Count > 0 ? $"Left out, because the regular expression takes too long: {string.Join(", ", slow.Take(5))}."
                : d.Replies == 0 && d.Waiting > 0 ? "Text arrives, but no whole reply: check the terminators." : null;
            return new(slot.Number, link, d.Table.Table.Name, problem, d.Board.Active.OrderByDescending(e => e.Severity).ThenBy(e => e.First).Select(e => e.View()).ToList(),
                d.LastReply, d.Replies, dropped, d.Skipped, d.Board.NotKept, d.Simulated);
        }
    }

    /// <summary>A device's faults, newest first: active ones, ones that are over and one-offs.</summary>
    public IReadOnlyList<DeviceFault> History(int slot, string linkId, int limit = 50)
    {
        lock (_gate)
            return _devices.TryGetValue((slot, linkId), out var d) ? d.Board.Newest.Take(Math.Clamp(limit, 1, FaultBoard.MaxHistory)).Select(e => e.View()).ToList() : [];
    }

    /// <summary>
    /// Marks a device's active fault (or all of them, with no code) as gone, for a device that never says so itself. If the device reports it
    /// again, it is back. Returns how many there were.
    /// </summary>
    public int Clear(int slot, string linkId, string? code, string who)
    {
        int n;
        lock (_gate)
        {
            if (!_devices.TryGetValue((slot, linkId), out var d)) return 0;
            var gone = d.Board.Active.Where(e => code == null || e.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var e in gone) { d.Board.End(e, _clock(), $"Cleared by {who}"); Over(d, e, $"Cleared by {who}."); }
            n = gone.Count;
            if (n > 0) _changed = true;
        }
        if (n > 0) Tick();
        return n;
    }

    /// <summary>The devices that use a table: look here before deleting it.</summary>
    public IReadOnlyList<(int Slot, ErrorTableLink Link)> UsedBy(string tableId) =>
        _processor.Slots.SelectMany(s => s.Io.ErrorTables.All.Where(l => l.TableId == tableId).Select(l => (s.Number, l))).ToList();

    /// <summary>Stops following. Dispose it before the <see cref="AlertEngine"/>.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            lock (_queueGate) { _disposed = true; _queue.Clear(); _queuedChars = 0; }
            foreach (var s in _processor.Slots) s.Io.ErrorTables.Feed = null;
        }
        foreach (var u in _unhook) u();
        _timer.Dispose();
        Flush(TimeSpan.FromSeconds(2));
        lock (_alertGate) { } // an alert that was on its way is out
    }
}
