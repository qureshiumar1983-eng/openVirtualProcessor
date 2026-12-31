using System.Net;
using OpenVP.Core.Hub;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Reach;

/// <summary>An address that may be checked, because the slot's program, a watch or the confirmed room model uses it.</summary>
/// <param name="Key">What it is called in the room: the room model's device id, or <c>watch-ID</c>. Null when neither knows it.</param>
public sealed record NetTarget(string Kind, string Target, string Name, string? Key);

/// <param name="Goes">Where it was really looked for, when a redirect of a device that moved changes that.</param>
/// <param name="ForIt">A text to send to whoever looks after the network.</param>
public sealed record NetCheckResult(int Slot, string Kind, string Target, string Name, string? Goes, DateTimeOffset Time, NetVerdict Verdict, string Text, string Advice, IReadOnlyList<string> Evidence, string ForIt);

/// <summary>What the troubleshooter says about it. No addresses.</summary>
public sealed record NetHint(NetVerdict Verdict, string Text, string Advice, DateTimeOffset Time);

/// <summary>A check that isn't done now; the message is for a person.</summary>
public sealed class NetCheckException(string message, bool tooMany = false) : Exception(message)
{
    /// <summary>Too many checks lately: try again in a moment.</summary>
    public bool TooMany { get; } = tooMany;
}

/// <summary>
/// "AV or IT?" (docs/network-check.md): looks at one device when a person asks, and compares it with the slot's other devices in the same part of the network. It only
/// ever goes to addresses the slot already uses, one port of the device in question and pings to at most <see cref="MaxPeers"/> others; it is no scanner. Keeps the last results
/// in memory. Nothing runs by itself, and an idle one costs nothing.
/// </summary>
public sealed class NetCheckService(Processor processor, RoomModels rooms, INetProbe probe, Func<DateTimeOffset>? clock = null)
{
    public const int MaxPeers = 5, PerSlotPerMinute = 6, PerMinute = 20;
    /// <summary>The same device isn't looked at again within this time: the last result is given.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromSeconds(15);
    /// <summary>How long a result is worth mentioning elsewhere.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(12);
    private const int MaxKept = 300;

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);
    private readonly object _gate = new();
    private readonly Dictionary<(int Slot, string Kind, string Target), NetCheckResult> _last = new();
    private readonly List<(int Slot, DateTimeOffset At)> _done = new();
    private readonly HashSet<int> _busy = new();

    // ------------------------------------------------------------------ what may be checked

    /// <summary>The addresses that may be checked in a slot. Broadcast, multicast and this computer's own are left out.</summary>
    public IReadOnlyList<NetTarget> Targets(int slot)
    {
        var s = processor.Slot(slot);
        var devices = (rooms.Get(slot)?.DeviceList ?? []).Where(d => d.Connection?.Socket != null).ToList();
        var list = new List<NetTarget>();
        void Add(string kind, string target, string? name, string? key)
        {
            string clean;
            try { clean = DeviceWatches.Prepare(new DeviceWatchDef { Kind = kind, Target = target, Name = "x" }).Target; } catch (ArgumentException) { return; }
            if (!OneOther(NetworkRedirects.ParseEndpoint(clean).Host) || list.Any(t => t.Kind == kind && t.Target.Equals(clean, StringComparison.OrdinalIgnoreCase))) return;
            var room = devices.FirstOrDefault(d => FleetReporter.SameDevice(s, new DeviceWatchDef { Kind = kind, Target = clean }, d.Connection));
            list.Add(new(kind, clean, room?.Name ?? (string.IsNullOrWhiteSpace(name) ? clean : name), room?.Id ?? key));
        }
        foreach (var w in s.Io.DeviceWatches.All.Select(v => v.Watch).Where(w => w.Kind != "com")) Add(w.Kind, w.Target, w.Name, "watch-" + w.Id);
        foreach (var g in s.Io.DeviceWatches.Suggest().Where(g => g.Kind != "com")) Add(g.Kind, g.Target, null, null);
        // A model can come from an assistant or a guess; only what a person confirmed counts as entered by someone.
        foreach (var d in devices.Where(d => d.Origin.Confirmed))
            if (!list.Any(t => t.Key == d.Id)) Add("tcp", d.Connection!.Socket!, d.Name, d.Id);
        return list;
    }

    private static bool OneOther(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
        return !IPAddress.TryParse(host, out var ip) || OneOther(ip);
    }

    /// <summary>The address of one other computer or device: not this one, not a group, not everybody.</summary>
    private static bool OneOther(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6Multicast) return false;
        return ip.GetAddressBytes() is not { Length: 4 } b || b[0] is > 0 and < 224;
    }

    /// <summary>The target a caller means: by kind and address, or by a room model device's id or name or <c>watch-ID</c>. Null when the slot doesn't use it.</summary>
    public NetTarget? Find(int slot, string? kind, string? target, string? device = null)
    {
        var all = Targets(slot);
        if (!string.IsNullOrWhiteSpace(device)) return all.FirstOrDefault(t => t.Key == device.Trim()) ?? all.FirstOrDefault(t => t.Name.Equals(device.Trim(), StringComparison.OrdinalIgnoreCase));
        var k = (kind ?? "").Trim().ToLowerInvariant();
        return all.FirstOrDefault(t => (k.Length == 0 || t.Kind == k) && t.Target.Equals((target ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ the last results

    public IReadOnlyList<NetCheckResult> Last(int slot) { lock (_gate) return _last.Values.Where(r => r.Slot == slot).OrderByDescending(r => r.Time).ToList(); }

    /// <summary>What a recent check said about the device behind a target, or null. Not when it is reached somewhere else by now.</summary>
    public NetHint? Hint(int slot, string kind, string target)
    {
        NetCheckResult? r;
        lock (_gate) if (_last.Count == 0) return null; else r = _last.Values.FirstOrDefault(x => x.Slot == slot && x.Kind == kind && x.Target.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (r == null || _now() - r.Time > Fresh || r.Verdict == NetVerdict.Fine || Where(processor.Slot(slot), r.Kind, r.Target).Goes != r.Goes) return null;
        return new(r.Verdict, r.Text, r.Advice, r.Time);
    }

    // ------------------------------------------------------------------ checking

    /// <summary>Where the device really is: at the address the program uses, or where a swap sends it.</summary>
    private static (string Host, int Port, string? Goes, bool Replaced) Where(ProgramSlot s, string kind, string target)
    {
        var (host, port) = NetworkRedirects.ParseEndpoint(target);
        if (s.Io.Redirects.Saved(host, port!.Value, kind) is not { Redirected: true } r) return (host, port.Value, null, false);
        return (r.Host, r.Port, $"{(r.Host.Contains(':') ? $"[{r.Host}]" : r.Host)}:{r.Port}", r.Entry!.Moved != true);
    }

    /// <summary>
    /// Looks at one device. Throws <see cref="KeyNotFoundException"/> for an address the slot doesn't use and <see cref="NetCheckException"/> when it can't be done now.
    /// Whether the caller may is up to the caller.
    /// </summary>
    public async Task<NetCheckResult> CheckAsync(int slot, NetTarget t, CancellationToken cancel = default)
    {
        var s = processor.Slot(slot);
        // Looked up again: only what the slot uses at this moment.
        t = Find(slot, t.Kind, t.Target) ?? throw new KeyNotFoundException("OpenVP only checks addresses that this slot's program, its watched devices or its confirmed room model use.");
        if (processor.Isolated || s.Io.Redirects.Fence.IsUp) throw new NetCheckException("A test keeps this slot away from real devices now. Try again when it is done.");
        var (host, port, goes, replaced) = Where(s, t.Kind, t.Target);
        if (replaced) throw new NetCheckException("A network redirect sends the program somewhere else, so this device isn't in use. Turn the redirect off first.");
        if (!OneOther(host)) throw new NetCheckException("This device is reached on OpenVP's own computer, so there is no network to check.");
        var key = (slot, t.Kind, t.Target.ToLowerInvariant());
        lock (_gate)
        {
            var now = _now();
            if (_last.TryGetValue(key, out var r) && now - r.Time is var age && age >= TimeSpan.Zero && age < Again && r.Goes == goes) return r;
            _done.RemoveAll(d => now - d.At >= TimeSpan.FromMinutes(1) || d.At > now);
            if (_done.Count >= PerMinute || _done.Count(d => d.Slot == slot) >= PerSlotPerMinute) throw new NetCheckException("That was a lot of checks in a short time. Wait a minute.", true);
            if (_busy.Count >= 2 || !_busy.Add(slot)) throw new NetCheckException("Another network check is going on. Try again in a few seconds.", true);
            _done.Add((slot, now));
        }
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stop.CancelAfter(Longest);
            var facts = await LookAsync(s, t, host, port, stop.Token).ConfigureAwait(false);
            var j = NetJudge.Judge(facts);
            var time = _now();
            var result = new NetCheckResult(slot, t.Kind, t.Target, t.Name, goes, time, j.Verdict, j.Text, j.Advice, j.Evidence, NetJudge.ForIt(OneLine(t.Name), facts, j, time));
            lock (_gate)
            {
                if (_last.Count >= MaxKept && !_last.ContainsKey(key)) _last.Remove(_last.MinBy(x => x.Value.Time).Key);
                _last[key] = result;
            }
            return result;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new NetCheckException("The check took too long, so it was stopped. Try again."); }
        finally { lock (_gate) _busy.Remove(slot); }
    }

    private static string OneLine(string s) => new(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private async Task<NetFacts> LookAsync(ProgramSlot s, NetTarget t, string host, int port, CancellationToken stop)
    {
        var networks = probe.Networks();
        LookupResult? lookup = null;
        if (!IPAddress.TryParse(host, out var ip))
        {
            var (result, address) = await probe.Lookup(host, stop).ConfigureAwait(false);
            lookup = result;
            ip = result == LookupResult.Found ? address : null;
            if (ip != null && !OneOther(ip)) throw new NetCheckException("The device's name leads to OpenVP's own computer or to no single device, so there is nothing to check.");
        }
        if (ip != null && networks.Any(n => n.Address.Equals(ip))) throw new NetCheckException("This address is OpenVP's own computer, so there is no network to check.");
        // A stand-in's answers say nothing about the device.
        var covered = s.Io.Diversions.Covers(t.Kind, t.Target);
        var watch = s.Io.DeviceWatches.All.FirstOrDefault(v => v.Watch.Kind == t.Kind && v.Watch.Target.Equals(t.Target, StringComparison.OrdinalIgnoreCase));
        var silent = !covered && watch?.State == DeviceWatchState.NotAnswering;
        var (heard, open) = covered ? (null, false) : Program(s, t.Kind, t.Target);
        var ping = (Result: PingResult.NotTried, Ms: 0.0);
        var tcp = (Result: TcpResult.NotTried, Ms: 0.0);
        if (ip != null && networks.Count > 0)
        {
            var p = probe.Ping(ip, stop);
            // Many devices allow a single control connection: never take it from the program.
            if (t.Kind == "tcp" && !open) tcp = await probe.Connect(ip, port, stop).ConfigureAwait(false);
            ping = await p.ConfigureAwait(false);
        }
        var peers = ip == null || networks.Count == 0 ? [] : await PeersAsync(s, t, ip, stop).ConfigureAwait(false);
        string? mac = null;
        var nobody = false;
        if (ip != null && networks.Any(n => n.Contains(ip)) && probe.Neighbours().TryGetValue(ip.ToString(), out mac)) nobody = mac == null;
        return new(t.Kind, host, port, ip, lookup, ping.Result, ping.Ms, tcp.Result, silent, heard, open, networks, mac, nobody, peers);
    }

    /// <summary>What the program's own connections say: seconds since it heard something, and whether a TCP connection is open.</summary>
    private (double? Heard, bool Open) Program(ProgramSlot s, string kind, string target)
    {
        var (host, port) = NetworkRedirects.ParseEndpoint(target);
        var records = s.Io.Sockets.All.Where(r => r.Protocol == kind && (kind == "udp" || r.Role == "client") && r.Remote.Trim().Equals($"{host}:{port}", StringComparison.OrdinalIgnoreCase) && s.Io.StandIn(r) == null).ToList();
        var last = records.Select(r => r.Traffic.Since(0, 2000).LastOrDefault(e => e.Dir == TrafficDir.Rx)?.Time).Max();
        // The traffic has the computer's own time, whatever the clock of this service says.
        return (last is { } at ? Math.Max(0, (DateTimeOffset.Now - at).TotalSeconds) : null, kind == "tcp" && records.Any(r => r is { Closed: null, State: "connected" }));
    }

    /// <summary>The slot's other devices in the same part of the network. What the program or a panel says is used as it is; the others get one ping.</summary>
    private async Task<IReadOnlyList<NetPeer>> PeersAsync(ProgramSlot s, NetTarget t, IPAddress ip, CancellationToken stop)
    {
        var part = Swaps.DeviceSwaps.NetworkOf(ip.ToString());
        if (part == null) return [];
        var seen = new HashSet<string> { ip.ToString() };
        var known = new List<NetPeer>();
        var ask = new List<(NetPeer Peer, bool Missing)>();
        foreach (var d in s.Devices)
            foreach (var c in d.Connections)
                if (Swaps.DeviceSwaps.NetworkOf(c.RemoteAddress) == part && seen.Add(c.RemoteAddress)) known.Add(new($"IP ID {d.IpId:X2}", c.RemoteAddress, PeerState.Up, "it is connected to OpenVP."));
        foreach (var other in Targets(s.Number))
        {
            var (host, _, _, replaced) = Where(s, other.Kind, other.Target);
            // Names aren't looked up for a comparison.
            if (replaced || Swaps.DeviceSwaps.NetworkOf(host) != part || s.Io.Diversions.Covers(other.Kind, other.Target) || !seen.Add(host)) continue;
            var (heard, _) = Program(s, other.Kind, other.Target);
            if (heard <= NetJudge.RecentSeconds * 2) { known.Add(new(other.Name, host, PeerState.Up, "the program heard from it just now.")); continue; }
            var watch = s.Io.DeviceWatches.All.FirstOrDefault(v => v.Watch.Kind == other.Kind && v.Watch.Target.Equals(other.Target, StringComparison.OrdinalIgnoreCase));
            var (h, p) = NetworkRedirects.ParseEndpoint(other.Target);
            var newest = s.Io.Sockets.All.Where(r => r.Protocol == "tcp" && r.Role == "client" && r.Remote.Trim().Equals($"{h}:{p}", StringComparison.OrdinalIgnoreCase)).MaxBy(r => r.Id);
            ask.Add((new(other.Name, host, PeerState.Unknown, ""), watch?.State == DeviceWatchState.NotAnswering || newest?.State == "connect failed"));
        }
        // One that is known to be up is as good as another; the pings are for what isn't known.
        var up = known.Take(MaxPeers).ToList();
        var pinged = await Task.WhenAll(ask.OrderByDescending(a => a.Missing).Take(MaxPeers - Math.Min(up.Count, MaxPeers - 2)).Select(async a =>
        {
            var (result, _) = await probe.Ping(IPAddress.Parse(a.Peer.Address), stop).ConfigureAwait(false);
            return result switch
            {
                PingResult.Reply => a.Peer with { State = PeerState.Up, How = "it answers ping." },
                // No answer to ping alone proves little: some devices never do.
                PingResult.NoReply or PingResult.Unreachable or PingResult.NoRoute when a.Missing => a.Peer with { State = PeerState.Down, How = "the program can't reach it, and it doesn't answer ping." },
                PingResult.NotAvailable or PingResult.NotTried => a.Peer with { How = a.Missing ? "the program can't reach it; ping can't be used here." : "not known: ping can't be used here." },
                _ => a.Peer with { How = "it doesn't answer ping, which some devices never do." }
            };
        })).ConfigureAwait(false);
        return [.. up, .. pinged];
    }
}
