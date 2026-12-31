namespace OpenVP.Core.Workarounds;

/// <summary>How a workaround names a device the program talks to: <c>com</c> with a port's path, or <c>tcp</c> with <c>host:port</c> as the program spells it.</summary>
public static class DeviceTarget
{
    public const string Com = "com", Tcp = "tcp";

    /// <summary>The kind and target, tidied. Throws <see cref="ArgumentException"/> with a sentence for a person.</summary>
    public static (string Kind, string Target) Check(string? kind, string? target)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (k == "udp") throw new ArgumentException("A device on UDP can't be replaced while the program runs, because the program doesn't connect again. Only COM ports and TCP addresses can.");
        if (k is not (Com or Tcp)) throw new ArgumentException("Say how the program reaches the device: com or tcp.");
        // The same rules as for a watched device, so the two can be compared.
        var d = DeviceWatches.Prepare(new DeviceWatchDef { Kind = k, Target = target ?? "", Name = "x" });
        return (k, d.Target);
    }

    /// <summary>Whether two targets are the same device. A COM port may be given as <c>COM-01</c> or by its whole path.</summary>
    public static bool Same(string kindA, string a, string kindB, string b) =>
        kindA == kindB && (a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || (kindA == Com && (a.EndsWith("/" + b, StringComparison.OrdinalIgnoreCase) || b.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase))));
}

/// <summary>Something that answers in a device's place for now.</summary>
/// <param name="To">For a redirect: the address the program is sent to.</param>
/// <param name="Simulator">For a stand-in: the simulator that answers.</param>
public sealed record Diversion(string Kind, string Target, string Note, string? To, SimHost? Simulator)
{
    /// <summary>For a TCP device: where the program's connections go now (<c>127.0.0.1:50123</c>).</summary>
    public string? Endpoint => Kind != DeviceTarget.Tcp ? null : Simulator is { } s ? $"127.0.0.1:{s.ListenPort}" : To;
}

/// <summary>
/// A slot's temporary stand-ins and redirects. They lie over the slot's own simulators and redirects and are never written into those files, so taking one away
/// leaves nothing behind, and snapshots, exports and rigs don't pick them up. <see cref="WorkaroundService"/> puts them here again after a restart.
/// </summary>
public sealed class DeviceDiversions
{
    private readonly SlotIo _io;
    private readonly object _gate = new();
    private volatile Diversion[] _on = [];

    internal DeviceDiversions(SlotIo io) => _io = io;

    public IReadOnlyList<Diversion> Active => _on;

    /// <summary>Whether something else answers in this device's place.</summary>
    public bool Covers(string kind, string target) => _on.Length > 0 && _on.Any(d => DeviceTarget.Same(d.Kind, d.Target, kind, target));

    /// <summary>The stand-in on a COM port (its whole path), or null.</summary>
    public SimHost? Com(string key)
    {
        foreach (var d in _on) if (d.Simulator is { } s && s.MatchesCom(key)) return s;
        return null;
    }

    internal bool IsStandIn(string protocol, int port) => _on.Any(d => d.Simulator is { } s && s.ListenPort == port && s.Def.Kind.Equals(protocol, StringComparison.OrdinalIgnoreCase));

    internal RedirectResult? Resolve(string host, int port, string protocol)
    {
        var on = _on;
        if (on.Length == 0 || protocol != "tcp") return null;
        foreach (var d in on)
        {
            if (d.Endpoint is not { } to) continue;
            var (h, p) = NetworkRedirects.ParseEndpoint(d.Target);
            if (p != port || !h.Equals(host, StringComparison.OrdinalIgnoreCase)) continue;
            var (th, tp) = NetworkRedirects.ParseEndpoint(to);
            return new RedirectResult(th, tp ?? port, new RedirectEntry { From = d.Target, To = to, Proto = "tcp", Note = d.Note });
        }
        return null;
    }

    /// <summary>Lets a simulator answer in the device's place. Throws <see cref="InvalidOperationException"/> when it can't.</summary>
    internal Diversion StandIn(string kind, string target, SimDef def, string note)
    {
        def = def.Clone();
        def.Kind = kind; def.Com = kind == DeviceTarget.Com ? target : ""; def.Port = 0; def.Enabled = true; def.Id = "";
        SlotSimulators.Prepare(def);
        if (kind == DeviceTarget.Com && _io.Simulators.All.FirstOrDefault(h => h.MatchesCom(_io.Ports.Find(target)?.Key ?? target)) is { } own)
            throw new InvalidOperationException($"The simulator “{own.Def.Name}” already answers on that port.");
        var host = new SimHost(_io, def, null);
        host.Start();
        if (host.Error is { } e) { host.Dispose(); throw new InvalidOperationException($"The stand-in couldn't be started. {e}"); }
        return Add(new Diversion(kind, target, note, null, host));
    }

    internal Diversion Redirect(string target, string to, string note) => Add(new Diversion(DeviceTarget.Tcp, target, note, to, null));

    private Diversion Add(Diversion d)
    {
        lock (_gate) _on = [.. _on, d];
        Switched(d);
        return d;
    }

    internal void Remove(Diversion d)
    {
        lock (_gate)
        {
            if (!_on.Contains(d)) return;
            _on = _on.Where(x => x != d).ToArray();
        }
        d.Simulator?.Dispose();
        Switched(d);
    }

    /// <summary>The program's connection to the device goes the other way from now on, and what a watch knew is about something else.</summary>
    private void Switched(Diversion d)
    {
        if (d.Kind == DeviceTarget.Tcp) foreach (var s in Connections(d.Target)) if (s.Closed == null) s.HangUp?.Invoke();
        _io.DeviceWatches.Forget(d.Kind, d.Target);
    }

    /// <summary>The program's own TCP connections to an address, oldest first.</summary>
    internal IEnumerable<SocketRecord> Connections(string target)
    {
        var (host, port) = NetworkRedirects.ParseEndpoint(target);
        var key = $"{host}:{port}";
        return _io.Sockets.All.Where(s => s is { Protocol: "tcp", Role: "client" } && s.Remote.Trim().Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    internal void Dispose()
    {
        Diversion[] all;
        lock (_gate) { all = _on; _on = []; }
        foreach (var d in all) d.Simulator?.Dispose();
    }
}
