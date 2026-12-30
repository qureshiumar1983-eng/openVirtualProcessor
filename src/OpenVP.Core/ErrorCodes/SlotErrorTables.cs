using System.Text.Json;

namespace OpenVP.Core.ErrorCodes;

/// <summary>One device of a slot: a COM port, or an address the program connects to, and the table that decodes its replies.</summary>
public sealed record ErrorTableLink
{
    public string Id { get; init; } = "";
    /// <summary>What people call the device: "Boardroom projector".</summary>
    public string Name { get; init; } = "";
    /// <summary><c>com</c>, <c>tcp</c> or <c>udp</c>.</summary>
    public string Kind { get; init; } = "com";
    /// <summary>
    /// The COM port (<c>IP-ID-11/Slot-08/COM-01</c>, or <c>COM-01</c> when only one port has that name), or the address as the program spells it:
    /// <c>host:port</c>, or <c>host</c> for any port.
    /// </summary>
    public string Target { get; init; } = "";
    public string TableId { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>What ends a reply on this port, when it isn't what the table says. Null: as in the table.</summary>
    public IReadOnlyList<string>? Terminators { get; init; }

    internal bool SameSource(ErrorTableLink o) => Kind == o.Kind && Target == o.Target && TableId == o.TableId && Enabled == o.Enabled
        && (Terminators == null ? o.Terminators == null : o.Terminators != null && Terminators.SequenceEqual(o.Terminators));
}

/// <summary>
/// Which of a slot's COM ports and sockets are decoded, and with which table. Saved in <c>devices/errortables.json</c> in the slot's folder, so
/// snapshots include it. It only keeps the settings; a <see cref="DeviceFaultEngine"/> does the work.
/// </summary>
public sealed class SlotErrorTables
{
    public const int MaxPerSlot = 50;
    private readonly string _file;
    private readonly object _gate = new();
    private List<ErrorTableLink> _links = new();
    private List<string> _problems = new();
    private bool _keepAside;

    /// <summary>Where received text goes. Null (one check per message) while no engine runs or nothing in the slot is decoded.</summary>
    internal volatile ErrorFeed? Feed;
    /// <summary>Whether received text is being decoded at all.</summary>
    public bool Following => Feed != null;

    internal SlotErrorTables(string file) { _file = file; Load(); }

    /// <summary>Raised (outside the lock) after a change.</summary>
    public event Action? Changed;

    public IReadOnlyList<ErrorTableLink> All { get { lock (_gate) return _links; } }
    /// <summary>What couldn't be read from the file, in plain words.</summary>
    public IReadOnlyList<string> Problems { get { lock (_gate) return _problems; } }
    public ErrorTableLink? Find(string id) => All.FirstOrDefault(l => l.Id == id);

    /// <summary>Decode a port or socket with a table. Throws <see cref="ArgumentException"/> with a plain message. The table needn't exist yet.</summary>
    public ErrorTableLink Add(ErrorTableLink link)
    {
        link = Validated(link) with { Id = Guid.NewGuid().ToString("N")[..8] };
        lock (_gate)
        {
            if (_links.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} devices per slot.");
            Write([.. _links, OnlyOne(link, _links)]);
        }
        RaiseChanged();
        return link;
    }

    /// <summary>Changes a link; null if there is none with that id. Its faults start afresh unless only the name changed.</summary>
    public ErrorTableLink? Update(string id, ErrorTableLink link)
    {
        link = Validated(link) with { Id = id };
        lock (_gate)
        {
            var i = _links.FindIndex(l => l.Id == id);
            if (i < 0) return null;
            var next = _links.ToList();
            next[i] = OnlyOne(link, _links);
            Write(next);
        }
        RaiseChanged();
        return link;
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            if (_links.All(l => l.Id != id)) return false;
            Write(_links.Where(l => l.Id != id).ToList());
        }
        RaiseChanged();
        return true;
    }

    private static ErrorTableLink OnlyOne(ErrorTableLink link, List<ErrorTableLink> others) =>
        others.Any(o => o.Id != link.Id && o.Kind == link.Kind && o.Target.Equals(link.Target, StringComparison.OrdinalIgnoreCase))
            ? throw new ArgumentException($"{link.Target} already has a table.") : link;

    private static ErrorTableLink Validated(ErrorTableLink l)
    {
        l = l with { Id = l.Id ?? "", Name = (l.Name ?? "").Trim(), Kind = (l.Kind ?? "").Trim().ToLowerInvariant(), Target = (l.Target ?? "").Trim(), TableId = (l.TableId ?? "").Trim().ToLowerInvariant() };
        if (l.Kind is not ("com" or "tcp" or "udp")) throw new ArgumentException("The kind must be com, tcp or udp.");
        if (l.Target.Length is 0 or > 200) throw new ArgumentException(l.Kind == "com" ? "Name the COM port, like COM-01." : "Give the address the program connects to, like 192.168.1.50:23.");
        if (l.Kind != "com")
        {
            var (host, port) = NetworkRedirects.ParseEndpoint(l.Target);
            if (host.Length == 0 || host.Any(char.IsWhiteSpace) || port is < 1 or > 65535) throw new ArgumentException("The address must be host or host:port.");
        }
        if (l.Name.Length > 80 || l.Name.Any(char.IsControl)) throw new ArgumentException("The name can have at most 80 characters, and no control characters.");
        if (l.Name.Length == 0) l = l with { Name = l.Target.Length > 80 ? l.Target[..80] : l.Target };
        if (!ErrorTableFormat.IsId(l.TableId)) throw new ArgumentException("Choose an error table.");
        if (l.Terminators != null)
        {
            var errors = new List<string>();
            if (l.Terminators.Count > ErrorTableFormat.MaxTerminators) errors.Add($"At most {ErrorTableFormat.MaxTerminators} terminators.");
            foreach (var t in l.Terminators) ErrorTableFormat.CheckTerminator(t ?? "", errors);
            if (errors.Count > 0) throw new ArgumentException(errors[0]);
            l = l with { Terminators = l.Terminators.ToArray() };
        }
        return l;
    }

    // Called with the lock held.
    private void Write(List<ErrorTableLink> next)
    {
        try { ErrorFiles.Write(_file, JsonSerializer.Serialize(new { devices = next }, ErrorTableFormat.Json), ref _keepAside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"Couldn't save the slot's error tables: {e.Message}", e); }
        _links = next;
        _problems = new();
    }

    /// <summary>Reads the file again (after a snapshot was restored).</summary>
    public void Load()
    {
        var links = new List<ErrorTableLink>(); var problems = new List<string>();
        var bad = !ErrorFiles.Read(_file, "devices", (item, i) =>
        {
            var l = Validated(item.Deserialize<ErrorTableLink>(ErrorTableFormat.Json) ?? throw new ArgumentException($"Device {i + 1} is empty."));
            if (l.Id.Length is 0 or > 40 || links.Any(x => x.Id == l.Id)) l = l with { Id = Guid.NewGuid().ToString("N")[..8] };
            if (links.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} devices per slot.");
            links.Add(OnlyOne(l, links));
        }, problems);
        lock (_gate) { _links = links; _problems = problems; _keepAside = bad; }
        RaiseChanged();
    }

    private void RaiseChanged() { try { Changed?.Invoke(); } catch { } }
}

/// <summary>Finds the device a piece of received text is from, on the thread that carried it, and hands it over. Never changes once made.</summary>
internal sealed class ErrorFeed
{
    private readonly SlotIo _io;
    private readonly Action<DeviceFaultEngine.Device, string, string, bool> _take;
    private readonly Dictionary<string, DeviceFaultEngine.Device> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Kind, string Part, DeviceFaultEngine.Device Device)> _loose = new();

    public ErrorFeed(SlotIo io, IEnumerable<DeviceFaultEngine.Device> devices, Action<DeviceFaultEngine.Device, string, string, bool> take)
    {
        _io = io; _take = take;
        foreach (var d in devices)
        {
            var l = d.Link;
            if (l.Kind == "com") { _exact["com|" + l.Target] = d; _loose.Add(("com", "/" + l.Target, d)); continue; }
            var (host, port) = NetworkRedirects.ParseEndpoint(l.Target);
            // A socket's Remote has an IPv6 address without its brackets.
            if (port != null) _exact[$"{l.Kind}|{host}:{port}"] = d; else _loose.Add((l.Kind, host.Trim('[', ']') + ":", d));
        }
    }

    // Text a person or a test typed isn't the device talking. A simulator stands in for one, and what it says is marked.
    private static bool FromDevice(string origin) => TrafficOrigin.IsReal(origin) || origin == TrafficOrigin.Simulator;

    public void Port(PortChannel ch, string text, string origin)
    {
        if (!FromDevice(origin)) return;
        if (!_exact.TryGetValue("com|" + ch.Key, out var d))
            foreach (var (kind, tail, device) in _loose)
                if (kind == "com" && ch.Key.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && _io.Ports.Find(tail[1..]) == ch) { d = device; break; }
        if (d != null) _take(d, ch.Key, text, origin == TrafficOrigin.Simulator);
    }

    public void Socket(SocketRecord s, string text, string origin)
    {
        if (s.Remote.Length == 0 || !FromDevice(origin)) return;
        if (!_exact.TryGetValue($"{s.Protocol}|{s.Remote}", out var d))
            foreach (var (kind, host, device) in _loose)
                if (kind == s.Protocol && s.Remote.LastIndexOf(':') == host.Length - 1 && s.Remote.StartsWith(host, StringComparison.OrdinalIgnoreCase)) { d = device; break; }
        if (d != null) _take(d, "socket:" + s.Id, text, origin == TrafficOrigin.Simulator);
    }
}
