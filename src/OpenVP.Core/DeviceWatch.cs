using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Alerts;

namespace OpenVP.Core;

/// <summary>
/// One watched device: a COM port (<c>com</c>) or an address the program connects or sends to (<c>tcp</c>, <c>udp</c>), and when to say it
/// isn't answering. OpenVP only listens to what the program and the device already say to each other; it never sends anything itself.
/// </summary>
public sealed record DeviceWatchDef
{
    public string Id { get; set; } = "";
    /// <summary>What people call the device: "Boardroom display".</summary>
    public string Name { get; set; } = "";
    /// <summary><c>com</c>, <c>tcp</c> or <c>udp</c>.</summary>
    public string Kind { get; set; } = "com";
    /// <summary>The COM port (<c>IP-ID-11/Slot-08/COM-01</c>, or <c>COM-01</c> when only one port has that name), or <c>host:port</c> as the program spells it.</summary>
    public string Target { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>How long the device has to answer a send.</summary>
    public int ReplyWithinMs { get; set; } = 3000;
    /// <summary>This many sends in a row without an answer means the device isn't answering.</summary>
    public int Misses { get; set; } = 3;
    /// <summary>TCP: this long without a connection means the device isn't answering. 0 leaves the connection out of it.</summary>
    public int ClosedForSeconds { get; set; } = 60;
    /// <summary>TCP: also count the time after the program itself closed a working connection (off by default: many programs hang up on purpose).</summary>
    public bool ClosedByProgramCounts { get; set; }
    /// <summary>A device that hasn't answered anything for this long, because nobody asked, goes from healthy back to "no data".</summary>
    public int NoDataAfterMinutes { get; set; } = 60;
    /// <summary>How bad the alert is.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AlertSeverity Severity { get; set; } = AlertSeverity.Warning;
}

/// <summary>What a watch knows about its device. <c>NoData</c> is not healthy: nobody has talked to it (lately), so nobody knows.</summary>
public enum DeviceWatchState { Off, Stopped, NoData, Healthy, NotAnswering }

/// <summary>One measured reply. <see cref="Seq"/> goes up by one per reply of a watch, so a reader can ask for what is new.</summary>
public sealed record DeviceReplyTime(long Seq, DateTimeOffset Time, double Ms);

/// <summary>The reply times kept for a watch (the last <see cref="DeviceWatches.MaxReplyTimes"/>). The times are null before the first reply.</summary>
public sealed record DeviceReplySummary(int Count, double? LastMs, double? MedianMs, double? WorstMs, DateTimeOffset? Since);

/// <summary>A watch as the console shows it.</summary>
/// <param name="Reason"><c>no-reply</c> or <c>closed</c> when it isn't answering, else null.</param>
/// <param name="Detail">The state in a sentence.</param>
/// <param name="Since">When it stopped answering.</param>
/// <param name="Connection">TCP: <c>connected</c>, <c>connecting</c>, <c>connect failed</c>, <c>closed by the device</c> or <c>closed by the program</c>; empty when no connection was seen.</param>
/// <param name="Sends">Sends counted since the watch was made or OpenVP started; pieces sent within 50 ms of each other count as one.</param>
/// <param name="Late">Times the device said something after it had already missed its time to answer.</param>
/// <param name="AnsweredBy">What answers instead of the device (a simulator or a network redirect), or null.</param>
public sealed record DeviceWatchView(DeviceWatchDef Watch, DeviceWatchState State, string? Reason, string Detail, DateTimeOffset? Since,
    DateTimeOffset? LastSent, DateTimeOffset? LastReply, int MissedInARow, string Connection, long Sends, long Answered, long Missed, long Late,
    DeviceReplySummary ReplyTimes, string? AnsweredBy);

/// <summary>A COM port or address the program uses that no watch covers yet.</summary>
/// <param name="HasAnswered">Something has come back on it. If not, the device may simply never reply; then a watch would always say it isn't answering.</param>
public sealed record DeviceWatchSuggestion(string Kind, string Target, string Label, bool Open, long BytesSent, long BytesReceived, bool HasAnswered);

/// <summary>The live side of one watch: what was sent and not answered yet, the connection, and the reply times. Its lock is only held for a few steps.</summary>
internal sealed class DeviceWatchItem(DeviceWatchDef def)
{
    /// <summary>Pieces sent this close together are one send: many programs write a command in parts.</summary>
    private const double SameSendMs = 50;
    /// <summary>A socket's send is noted just after it happened, so a fast answer can be noted first. Something heard this shortly before a send may be its answer.</summary>
    private const double EarlyReplyMs = 20;
    private const int MaxOpen = 128;

    private readonly object _gate = new();
    private readonly Queue<(double At, bool MaybeAnswered)> _open = new();
    private readonly HashSet<long> _connected = new();
    private readonly Queue<DeviceReplyTime> _times = new();
    private DeviceWatchDef _def = def;
    private double _lastOpenAt, _strayAt = double.NegativeInfinity;
    private double? _downSince, _answeredAt;
    private DateTimeOffset? _lastSent, _lastReply, _since;
    private int _missesInARow;
    private long _sends, _answered, _missed, _late, _seq;
    private string _connection = "";

    public DeviceWatchDef Def { get { lock (_gate) return _def; } }
    public void SetDef(DeviceWatchDef d) { lock (_gate) _def = d; }

    public void Sent(double now, DateTimeOffset wall)
    {
        lock (_gate)
        {
            Expire(now);
            _lastSent = wall;
            if (_open.Count > 0 && now - _lastOpenAt < SameSendMs) return;
            _sends++;
            if (_open.Count >= MaxOpen) return;
            _open.Enqueue((now, now - _strayAt <= EarlyReplyMs));
            _lastOpenAt = now;
        }
    }

    public void Received(double now, DateTimeOffset wall)
    {
        lock (_gate)
        {
            Expire(now);
            _lastReply = wall;
            if (_open.Count == 0)
            {
                _strayAt = now;
                if (_missesInARow > 0) _late++;
                return;
            }
            var ms = Math.Max(0, now - _open.Peek().At);
            _open.Clear();
            _missesInARow = 0;
            _answered++;
            _answeredAt = now;
            _times.Enqueue(new DeviceReplyTime(++_seq, wall, Math.Round(ms, 1)));
            if (_times.Count > DeviceWatches.MaxReplyTimes) _times.Dequeue();
        }
    }

    public void Opening(double now)
    {
        lock (_gate)
        {
            if (_connected.Count > 0) return;
            _downSince ??= now;
            _connection = "connecting";
        }
    }

    public void Connected(long socket)
    {
        lock (_gate) { _connected.Add(socket); _downSince = null; _connection = "connected"; }
    }

    public void Closed(long socket, string how, double now)
    {
        lock (_gate)
        {
            var was = _connected.Remove(socket);
            if (_connected.Count > 0) return;
            if (!was) { _connection = "connect failed"; _downSince ??= now; }
            else if (how == "closed by remote") { _connection = "closed by the device"; _downSince ??= now; }
            else { _connection = "closed by the program"; _downSince = _def.ClosedByProgramCounts ? now : null; }
        }
    }

    /// <summary>The program stopped: forget what was going on. Reply times, counts and the last times stay.</summary>
    public void ProgramGone()
    {
        lock (_gate)
        {
            _open.Clear(); _connected.Clear();
            _missesInARow = 0; _downSince = null; _answeredAt = null; _since = null; _strayAt = double.NegativeInfinity; _connection = "";
        }
    }

    private void Expire(double now)
    {
        while (_open.TryPeek(out var s) && now - s.At > _def.ReplyWithinMs)
        {
            _open.Dequeue();
            if (s.MaybeAnswered) continue;
            _missesInARow++; _missed++;
        }
    }

    public (DeviceWatchState State, string? Reason) Check(double now, DateTimeOffset wall, SlotState slot)
    {
        lock (_gate) return CheckLocked(now, wall, slot);
    }

    private (DeviceWatchState State, string? Reason) CheckLocked(double now, DateTimeOffset wall, SlotState slot)
    {
        if (!_def.Enabled) return (DeviceWatchState.Off, null);
        // Loaded is also the state while the program starts, when it may already be talking.
        if (slot != SlotState.Running) { if (slot != SlotState.Loaded) ProgramGone(); return (DeviceWatchState.Stopped, null); }
        Expire(now);
        var closed = _def is { Kind: "tcp", ClosedForSeconds: > 0 } && _downSince is { } d && now - d >= _def.ClosedForSeconds * 1000.0;
        if (closed || _missesInARow >= _def.Misses)
        {
            _since ??= wall;
            return (DeviceWatchState.NotAnswering, closed ? "closed" : "no-reply");
        }
        _since = null;
        return (_answeredAt is { } a && now - a <= _def.NoDataAfterMinutes * 60_000.0 ? DeviceWatchState.Healthy : DeviceWatchState.NoData, null);
    }

    public DeviceWatchView View(double now, DateTimeOffset wall, SlotState slot, string? answeredBy, string? portProblem)
    {
        DeviceReplyTime[] times;
        DeviceWatchView v;
        lock (_gate)
        {
            var (state, reason) = CheckLocked(now, wall, slot);
            times = _times.ToArray();
            v = new DeviceWatchView(_def with { }, state, reason, Describe(state, reason, now, wall, portProblem), _since, _lastSent, _lastReply, _missesInARow, _connection,
                _sends, _answered, _missed, _late, new DeviceReplySummary(0, null, null, null, null), answeredBy);
        }
        return times.Length == 0 ? v : v with { ReplyTimes = Summarize(times) };
    }

    private static DeviceReplySummary Summarize(DeviceReplyTime[] times)
    {
        var ms = times.Select(t => t.Ms).Order().ToArray();
        var mid = ms.Length / 2;
        var median = ms.Length % 2 == 1 ? ms[mid] : (ms[mid - 1] + ms[mid]) / 2;
        return new DeviceReplySummary(ms.Length, times[^1].Ms, Math.Round(median, 1), ms[^1], times[0].Time);
    }

    private string Describe(DeviceWatchState state, string? reason, double now, DateTimeOffset wall, string? portProblem)
    {
        var last = _lastReply is { } r ? $"It was last heard at {DeviceWatches.Clock(r, wall)}." : "Nothing has been heard from it since OpenVP started watching.";
        return state switch
        {
            DeviceWatchState.Off => "This watch is off.",
            DeviceWatchState.Stopped => "The program isn't running.",
            DeviceWatchState.NotAnswering when reason == "closed" =>
                $"The program has had no connection to {_def.Target} for {DeviceWatches.Span(TimeSpan.FromMilliseconds(now - (_downSince ?? now)))} ({_connection}). {last}",
            DeviceWatchState.NotAnswering =>
                $"The last {_missesInARow} send{(_missesInARow == 1 ? "" : "s")} to {_def.Target} got no answer within {DeviceWatches.Span(TimeSpan.FromMilliseconds(_def.ReplyWithinMs))}. {last}",
            DeviceWatchState.Healthy when _missesInARow > 0 => $"It has answered, but not the last {_missesInARow} send{(_missesInARow == 1 ? "" : "s")}.",
            DeviceWatchState.Healthy => "It is answering.",
            _ => portProblem ?? (_connection is "connecting" or "connect failed" or "closed by the device" ? $"No answer to go by yet. Connection: {_connection}."
                : _lastSent == null ? "The program hasn't sent it anything." : "No recent answer to go by: the program isn't talking to it enough to tell."),
        };
    }

    public List<DeviceReplyTime> TimesAfter(long seq) { lock (_gate) return _times.Where(t => t.Seq > seq).ToList(); }
}

/// <summary>
/// The watched devices of one slot, saved in <c>devices/watches.json</c> in the slot's folder (so snapshots include them). COM ports and
/// sockets report each send, reply and connection change here; with no watches that is a single check for an empty list. Nothing here has
/// a timer: <see cref="DeviceWatchAlerts"/> looks once a second, as the other alerts do.
/// </summary>
public sealed class DeviceWatches
{
    public const int MaxPerSlot = 50, MaxReplyTimes = 200, MaxSuggestions = 100;

    private static readonly Dictionary<string, DeviceWatchItem> None = new();
    private readonly SlotIo _io;
    private readonly string _file;
    private readonly object _gate = new();
    private List<DeviceWatchItem> _items = new();
    // What the traffic hooks look at: the enabled watches only, replaced as a whole on every change.
    private volatile DeviceWatchItem[] _com = [];
    private volatile Dictionary<string, DeviceWatchItem> _tcp = None, _udp = None;
    private volatile Func<DateTimeOffset>? _clock;

    internal DeviceWatches(SlotIo io, string file)
    {
        _io = io;
        _file = file;
        Load();
    }

    /// <summary>Why the saved watches couldn't be read, or null.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Some watch is on.</summary>
    public bool Active => _com.Length > 0 || _tcp.Count > 0 || _udp.Count > 0;

    /// <summary>Take the time from <paramref name="clock"/> instead of the computer (for tests).</summary>
    public void UseClock(Func<DateTimeOffset> clock) => _clock = clock;

    // Waits are measured on the monotonic clock, so setting the computer's time never makes a device look silent.
    private (double Ms, DateTimeOffset Wall) Now()
    {
        if (_clock is not { } c) return (Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency, DateTimeOffset.Now);
        var t = c();
        return (t.UtcTicks / (double)TimeSpan.TicksPerMillisecond, t);
    }

    // ------------------------------------------------------------------ reading

    private DeviceWatchItem[] Items { get { lock (_gate) return _items.ToArray(); } }
    private DeviceWatchItem? Item(string id) => Items.FirstOrDefault(i => i.Def.Id == id);

    public IReadOnlyList<DeviceWatchView> All => Items.Select(View).ToList();

    public DeviceWatchView? Find(string idOrName) =>
        (Item(idOrName) ?? Items.FirstOrDefault(i => string.Equals(i.Def.Name, idOrName, StringComparison.OrdinalIgnoreCase))) is { } i ? View(i) : null;

    /// <summary>Just the state of every watch that is on: what the alerts look at each second.</summary>
    public IReadOnlyList<(DeviceWatchDef Watch, DeviceWatchState State, string? Reason)> Check()
    {
        if (!Active) return [];
        var (ms, wall) = Now();
        var slot = _io.Slot.State;
        return Items.Select(i => { var (s, r) = i.Check(ms, wall, slot); return (i.Def with { }, s, r); }).Where(x => x.s != DeviceWatchState.Off).ToList();
    }

    /// <summary>
    /// The kept reply times of a watch that are newer than <paramref name="afterSeq"/> (0 for all), oldest first: for trends. Remember the last
    /// <see cref="DeviceReplyTime.Seq"/> and pass it next time. Numbers start again at 1 when OpenVP restarts or the watch gets another target.
    /// </summary>
    public IReadOnlyList<DeviceReplyTime> ReplyTimes(string id, long afterSeq = 0) => Item(id)?.TimesAfter(afterSeq) ?? [];

    private DeviceWatchView View(DeviceWatchItem i)
    {
        var d = i.Def;
        string? by = null, problem = null;
        if (d.Kind == "com")
        {
            var port = _io.Ports.Find(d.Target);
            if (port == null)
                problem = _io.Ports.All.Any(p => Tail(p.Key, d.Target))
                    ? $"The program has more than one port called {d.Target}. Give the whole path." : $"The program hasn't opened a COM port called {d.Target}.";
            if ((_io.Diversions.Com(port?.Key ?? d.Target) ?? _io.Simulators.All.FirstOrDefault(h => h.MatchesCom(port?.Key ?? d.Target))) is { } sim) by = $"the simulator {sim.Def.Name}";
        }
        else
        {
            // Not every kind of socket follows redirects, so go by where the newest one really went.
            var key = SocketKey(d.Target);
            if (_io.Sockets.All.LastOrDefault(r => r.Protocol == d.Kind && IsDevice(r) && string.Equals(r.Remote.Trim(), key, StringComparison.OrdinalIgnoreCase)) is { } newest && _io.StandIn(newest) is { } to)
                by = $"{to} (a network redirect)";
        }
        var (ms, wall) = Now();
        return i.View(ms, wall, _io.Slot.State, by, problem);
    }

    /// <summary>The COM ports and addresses the program uses that no watch covers, the busiest first. Broadcast and multicast addresses and the
    /// program's own TCP servers are left out.</summary>
    public IReadOnlyList<DeviceWatchSuggestion> Suggest()
    {
        var defs = Items.Select(i => i.Def).ToList();
        var ports = defs.Where(d => d.Kind == "com").Select(d => _io.Ports.Find(d.Target)).ToHashSet();
        var keys = defs.Where(d => d.Kind != "com").Select(d => d.Kind + "|" + SocketKey(d.Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = _io.Ports.All.Where(p => !ports.Contains(p))
            .Select(p => new DeviceWatchSuggestion("com", p.Key, p.Label, p.Open, p.TxBytes, p.RxBytes, p.RxBytes > 0)).ToList();
        foreach (var g in _io.Sockets.All.Where(IsDevice).GroupBy(s => s.Protocol + "|" + s.Remote.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var newest = g.Last();
            var (host, port) = Split(newest.Remote.Trim());
            if (keys.Contains(g.Key) || port is null or < 1 or > 65535 || host.Length == 0 || !OneDevice(host)) continue;
            long sent = g.Sum(s => s.BytesOut), got = g.Sum(s => s.BytesIn);
            list.Add(new DeviceWatchSuggestion(newest.Protocol, host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}", $"{newest.Kind} to {newest.Remote.Trim()}", g.Any(s => s.Closed == null), sent, got, got > 0));
        }
        return list.OrderByDescending(s => s.HasAnswered).ThenByDescending(s => s.BytesSent).ThenBy(s => s.Target, StringComparer.OrdinalIgnoreCase).Take(MaxSuggestions).ToList();
    }

    private static bool OneDevice(string host) =>
        !System.Net.IPAddress.TryParse(host, out var ip) || !(ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.Broadcast)
            || ip.IsIPv6Multicast || (ip.GetAddressBytes() is { Length: 4 } b && b[0] is >= 224 and <= 239));

    // ------------------------------------------------------------------ changing

    public DeviceWatchView Add(DeviceWatchDef def)
    {
        def = Prepare(def);
        DeviceWatchItem item;
        lock (_gate)
        {
            if (_items.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} watched devices per slot.");
            RefuseTwice(def, null);
            def.Id = NewId();
            item = new DeviceWatchItem(def);
            Commit([.. _items, item]);
        }
        Seed(item);
        return View(item);
    }

    /// <summary>Change a watch. What it has seen is kept unless it now watches something else. Null if there is no such watch.</summary>
    public DeviceWatchView? Update(string id, DeviceWatchDef def)
    {
        def = Prepare(def);
        DeviceWatchItem item;
        var fresh = false;
        lock (_gate)
        {
            var at = _items.FindIndex(i => i.Def.Id == id);
            if (at < 0) return null;
            RefuseTwice(def, id);
            def.Id = id;
            var old = _items[at];
            var was = old.Def;
            fresh = !SameTarget(was, def) || (def.Enabled && !was.Enabled);   // while it was off it heard nothing
            item = fresh ? new DeviceWatchItem(def) : old;
            var next = _items.ToList();
            next[at] = item;
            if (!fresh) old.SetDef(def);
            try { Commit(next); }
            catch { if (!fresh) old.SetDef(was); throw; }
        }
        if (fresh) Seed(item);
        return View(item);
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var next = _items.Where(i => i.Def.Id != id).ToList();
            if (next.Count == _items.Count) return false;
            Commit(next);
            return true;
        }
    }

    private static bool SameTarget(DeviceWatchDef a, DeviceWatchDef b) => a.Kind == b.Kind && string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase);

    private void RefuseTwice(DeviceWatchDef def, string? except)
    {
        if (_items.Select(i => i.Def).FirstOrDefault(d => d.Id != except && SameTarget(d, def)) is { } other)
            throw new ArgumentException($"{def.Target} is already watched as \"{other.Name}\".");
    }

    internal static DeviceWatchDef Prepare(DeviceWatchDef def)
    {
        var d = def with { Name = (def.Name ?? "").Trim(), Kind = (def.Kind ?? "").Trim().ToLowerInvariant(), Target = (def.Target ?? "").Trim(), Id = def.Id ?? "" };
        if (d.Kind is not ("com" or "tcp" or "udp")) throw new ArgumentException("Kind must be com, tcp or udp.");
        if (d.Target.Length is 0 or > 200)
            throw new ArgumentException(d.Kind == "com" ? "Name the COM port, like COM-01 or IP-ID-11/Slot-08/COM-01." : "Give the device's address as the program uses it, like 192.168.1.50:23.");
        if (d.Kind != "com")
        {
            var (host, port) = NetworkRedirects.ParseEndpoint(d.Target);
            if (host.Length == 0 || port is null or < 1 or > 65535) throw new ArgumentException("The address must be host:port, like 192.168.1.50:23.");
            d.Target = host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
        }
        if (d.Name.Length == 0) d.Name = d.Target;
        if (d.Name.Length > 100) throw new ArgumentException("The name can be at most 100 characters.");
        if (d.ReplyWithinMs is < 100 or > 600_000) throw new ArgumentException("The time to answer must be 100 ms to 10 minutes.");
        if (d.Misses is < 1 or > 100) throw new ArgumentException("The number of unanswered sends must be 1 to 100.");
        if (d.ClosedForSeconds is < 0 or > 86_400) throw new ArgumentException("The time without a connection must be 0 (don't look) to 86400 seconds.");
        if (d.NoDataAfterMinutes is < 1 or > 10_080) throw new ArgumentException("The time until \"no data\" must be 1 minute to a week.");
        if (!Enum.IsDefined(d.Severity)) throw new ArgumentException("Severity must be info, warning or critical.");
        return d;
    }

    /// <summary>host:port as a socket's <see cref="SocketRecord.Remote"/> spells it (an IPv6 address without its brackets).</summary>
    private static string SocketKey(string target)
    {
        var (host, port) = NetworkRedirects.ParseEndpoint(target);
        return $"{host}:{port}";
    }

    /// <summary>The host and port of a socket's Remote, where an IPv6 address may have no brackets.</summary>
    private static (string Host, int? Port) Split(string remote)
    {
        var colon = remote.LastIndexOf(':');
        return remote.StartsWith('[') || colon < 1 ? NetworkRedirects.ParseEndpoint(remote)
            : (remote[..colon], int.TryParse(remote[(colon + 1)..], out var p) ? p : null);
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..8];

    // Saves first, so a watch that couldn't be saved isn't half there.
    private void Commit(List<DeviceWatchItem> next)
    {
        Save(next);
        Publish(next);
    }

    private void Publish(List<DeviceWatchItem> next)
    {
        _items = next;
        var on = next.Where(i => i.Def.Enabled).ToList();
        _com = on.Where(i => i.Def.Kind == "com").ToArray();
        _tcp = Index("tcp");
        _udp = Index("udp");
        Dictionary<string, DeviceWatchItem> Index(string kind) =>
            on.Any(i => i.Def.Kind == kind) ? on.Where(i => i.Def.Kind == kind).ToDictionary(i => SocketKey(i.Def.Target), StringComparer.OrdinalIgnoreCase) : None;
    }

    // A watch made while the program runs: pick up the connection it already has.
    private void Seed(DeviceWatchItem item)
    {
        var d = item.Def;
        if (d.Kind != "tcp" || !d.Enabled) return;
        var recs = _io.Sockets.All.Where(r => r.Protocol == "tcp" && IsDevice(r) && string.Equals(r.Remote.Trim(), SocketKey(d.Target), StringComparison.OrdinalIgnoreCase)).ToList();
        var now = Now().Ms;
        foreach (var r in recs.Where(r => r.Closed == null))
        {
            item.Opening(now);
            if (r.State == "connected") item.Connected(r.Id);
            if (r.Closed != null) item.Closed(r.Id, r.State, now);   // it closed just now, perhaps before the watch was listening
        }
        if (recs.Count > 0 && recs.All(r => r.Closed != null) && recs[^1].State == "connect failed") item.Closed(recs[^1].Id, recs[^1].State, now);
    }

    // ------------------------------------------------------------------ what the ports and sockets report (on the program's threads)

    private static bool Tail(string key, string target) => key.EndsWith("/" + target, StringComparison.OrdinalIgnoreCase);

    internal void ComTraffic(PortChannel ch, bool sent)
    {
        var com = _com;
        if (com.Length == 0) return;
        foreach (var i in com)
        {
            var target = i.Def.Target;
            var hit = string.Equals(target, ch.Key, StringComparison.OrdinalIgnoreCase) || (Tail(ch.Key, target) && ReferenceEquals(_io.Ports.Find(target), ch));
            if (hit) Traffic(i, sent);
        }
    }

    internal void SocketTraffic(SocketRecord r, bool sent) { if (Watching(r) is { } i) Traffic(i, sent); }

    private void Traffic(DeviceWatchItem i, bool sent)
    {
        var (ms, wall) = Now();
        if (sent) i.Sent(ms, wall); else i.Received(ms, wall);
    }

    internal void SocketOpening(SocketRecord r) { if (Watching(r) is { } i) i.Opening(Now().Ms); }
    internal void SocketConnected(SocketRecord r) { if (Watching(r) is { } i) i.Connected(r.Id); }
    internal void SocketClosed(SocketRecord r) { if (Watching(r) is { } i) i.Closed(r.Id, r.State, Now().Ms); }

    private DeviceWatchItem? Watching(SocketRecord r)
    {
        var by = r.Protocol == "udp" ? _udp : _tcp;
        return by.Count > 0 && IsDevice(r) && by.TryGetValue(r.Remote.Trim(), out var i) ? i : null;
    }

    // A TCP server's records name whoever called in, from a port that is different every time.
    private static bool IsDevice(SocketRecord r) => r.Remote.Length > 0 && (r.Protocol == "udp" || r.Role == "client");

    /// <summary>Something else answers in this device's place from now on, or no longer does: what was heard so far says nothing any more.</summary>
    internal void Forget(string kind, string target) { foreach (var i in Items) if (Workarounds.DeviceTarget.Same(i.Def.Kind, i.Def.Target, kind, target)) i.ProgramGone(); }

    internal void ProgramUnloaded() { foreach (var i in Items) i.ProgramGone(); }

    // ------------------------------------------------------------------ saving

    private sealed class FileShape { public List<DeviceWatchDef?>? Watches { get; set; } = new(); }

    private void Save(List<DeviceWatchItem> items)
    {
        var tmp = _file + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(new FileShape { Watches = items.Select(i => (DeviceWatchDef?)i.Def).ToList() }, SlotIo.Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Couldn't save the watched devices: {e.Message}", e);
        }
    }

    /// <summary>Read the file again (after a snapshot was restored). A watch that is still there with the same target keeps what it has seen.</summary>
    public void Load()
    {
        List<DeviceWatchItem> fresh = new();
        lock (_gate)
        {
            LoadError = null;
            var next = new List<DeviceWatchItem>();
            try
            {
                var saved = File.Exists(_file) ? JsonSerializer.Deserialize<FileShape>(File.ReadAllText(_file), SlotIo.Json)?.Watches : null;
                foreach (var raw in saved ?? [])
                {
                    if (raw == null || next.Count >= MaxPerSlot) continue;
                    DeviceWatchDef d;
                    try { d = Prepare(raw); } catch (ArgumentException e) { LoadError = $"A saved watch was left out: {e.Message}"; continue; }
                    if (next.Any(i => SameTarget(i.Def, d))) continue;
                    if (d.Id.Length == 0 || next.Any(i => i.Def.Id == d.Id)) d.Id = NewId();
                    if (_items.FirstOrDefault(i => i.Def.Id == d.Id && SameTarget(i.Def, d) && i.Def.Enabled == d.Enabled) is { } old) { old.SetDef(d); next.Add(old); }
                    else { var item = new DeviceWatchItem(d); next.Add(item); fresh.Add(item); }
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { LoadError = $"Couldn't read the watched devices: {e.Message}"; }
            Publish(next);
        }
        foreach (var i in fresh) Seed(i);
    }

    // ------------------------------------------------------------------ words

    /// <summary>A time of day, with the date when it isn't today's.</summary>
    internal static string Clock(DateTimeOffset t, DateTimeOffset now)
    {
        var local = t.ToLocalTime();
        return local.ToString(local.Date == now.ToLocalTime().Date ? "HH:mm:ss" : "MMM d HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string Span(TimeSpan t) => t.TotalSeconds < 1 ? $"{t.TotalMilliseconds:0} ms" : t.TotalSeconds < 120 ? $"{t.TotalSeconds:0.#} s"
        : t.TotalMinutes < 120 ? $"{t.TotalMinutes:0} min" : $"{t.TotalHours:0} h";
}
