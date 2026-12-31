using System.Net;
using System.Text.Json;

namespace OpenVP.Core;

/// <summary>
/// Everything about a slot's connections to the outside that OpenVP can watch or replace: the COM ports and sockets the program
/// opens, device simulators, network redirects, the IP ID remap and watched devices. Settings live in <c>devices/</c> inside the slot's folder
/// (<c>simulators.json</c>, <c>redirects.json</c>, <c>ipremap.json</c>, <c>watches.json</c>) and are part of the slot's snapshots.
/// </summary>
public sealed class SlotIo : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public SlotIo(ProgramSlot slot, ISimClock? clock = null)
    {
        Slot = slot;
        Ports = new PortHub(this);
        Sockets = new SocketTable { IsSimulator = IsSimulator, Talk = Talk };
        Simulators = new SlotSimulators(this, Path.Combine(Folder, "simulators.json"), clock);
        Redirects = new NetworkRedirects(Path.Combine(Folder, "redirects.json"));
        Redirects.SimResolver = Simulators.Endpoint;
        Redirects.Isolated = () => slot.Processor.Isolated;
        Redirects.Mine = IsOwnSimulator;
        Redirects.Fence.Mine = IsOwn;
        Diversions = new Workarounds.DeviceDiversions(this);
        Redirects.Temporary = Diversions.Resolve;
        Simulators.StandIn = Diversions.Com;
        Remap = new IpIdRemap(Path.Combine(Folder, "ipremap.json"));
        Sockets.Devices = DeviceWatches = new DeviceWatches(this, Path.Combine(Folder, "watches.json"));
        Sockets.ErrorTables = ErrorTables = new ErrorCodes.SlotErrorTables(Path.Combine(Folder, "errortables.json"));
    }

    public ProgramSlot Slot { get; }
    /// <summary>The sockets opened since then are the loaded program's.</summary>
    public DateTimeOffset Since { get; private set; } = DateTimeOffset.MinValue;
    /// <summary>The slot's <c>devices</c> folder.</summary>
    public string Folder => Path.Combine(Slot.Directory, "devices");
    public PortHub Ports { get; }
    /// <summary>When the program last sent something that isn't its usual polling.</summary>
    public ProgramTalk Talk { get; } = new();
    public SocketTable Sockets { get; }
    public SlotSimulators Simulators { get; }
    public NetworkRedirects Redirects { get; }
    /// <summary>What answers in a device's place for now (<see cref="Workarounds.WorkaroundService"/>). Not saved with the slot.</summary>
    public Workarounds.DeviceDiversions Diversions { get; }
    /// <summary>What is known of the program for keeping it away from real devices.</summary>
    public Isolation.SlotBarrier Barrier { get; } = new();
    public IpIdRemap Remap { get; }
    /// <summary>The devices watched for not answering.</summary>
    public DeviceWatches DeviceWatches { get; }
    /// <summary>The devices whose error replies are decoded, and with which table (<c>errortables.json</c>).</summary>
    public ErrorCodes.SlotErrorTables ErrorTables { get; }
    /// <summary>The web-scripting (CWS) servers the program registered, served at <c>/cws/{slot}/...</c> by the console.</summary>
    public CwsHost Cws { get; } = new();

    /// <summary>Where a connection that network redirects don't apply to (TLS, SSH, a SIMPL Windows TCP symbol) may go: unchanged, except in an isolated processor.</summary>
    public (string Host, int Port) Reach(string host, int port, string protocol = "tcp") =>
        Slot.Processor.Isolated && Redirects.Resolve(host, port, protocol) is var r ? (r.Host, r.Port) : (host, port);

    /// <summary>What a program's server or UDP socket binds to: what it asked for, except in an isolated processor.</summary>
    public IPEndPoint Listen(IPAddress address, int port) => Slot.Processor.Isolated ? new(IPAddress.Loopback, 0) : new(address, port);

    /// <summary>Whether <paramref name="endpoint"/> (<c>host:port</c>) is where a device simulator of any slot listens. They listen on this computer only.</summary>
    public bool IsSimulator(string protocol, string endpoint)
    {
        var (host, port) = NetworkRedirects.ParseEndpoint(endpoint);
        if (port is null or 0) return false;
        var local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));
        return local && Slot.Processor.Slots.Any(s => s.Io.Diversions.IsStandIn(protocol, port.Value) || s.Io.Simulators.All.Any(h => h.ListenPort == port && h.Def.Kind.Equals(protocol, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Whether one of this slot's simulators (or stand-ins) listens there. They listen on 127.0.0.1 only.</summary>
    internal bool IsOwnSimulator(string protocol, string host, int port) =>
        port > 0 && (host == "127.0.0.1" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        && (Diversions.IsStandIn(protocol, port) || Simulators.All.Any(h => h.ListenPort == port && h.Def.Kind.Equals(protocol, StringComparison.OrdinalIgnoreCase)));

    /// <summary>What a program under test may reach: its slot's simulators, and on this computer what it listens on itself.</summary>
    public bool IsOwn(string protocol, string host, int port) =>
        IsOwnSimulator(protocol, host, port) || port > 0 && Fuzzing.NetworkFence.IsThisComputer(host)
        && (Barrier.ListensOn(protocol, port) || Sockets.All.Any(s => s.Closed == null && s.Role == "server" && s.Protocol == protocol && NetworkRedirects.ParseEndpoint(s.Local).Port == port));

    /// <summary>What answers this connection instead of the device it is for (<c>host:port</c>), or null. A device that moved (<see cref="RedirectEntry.Moved"/>) still answers itself.</summary>
    internal string? StandIn(SocketRecord s)
    {
        if (s.RedirectedTo is not { } to) return null;
        var colon = s.Remote.LastIndexOf(':');
        return colon > 0 && int.TryParse(s.Remote[(colon + 1)..], out var port) && Redirects.Saved(s.Remote[..colon].Trim(), port, s.Protocol) is { Entry.Moved: true } r && $"{r.Host}:{r.Port}" == to ? null : to;
    }

    /// <summary>Start the simulators that are enabled (at startup).</summary>
    public void Start() => Simulators.StartAll();

    /// <summary>The program was unloaded: its ports and sockets are gone. Simulators and redirects stay.</summary>
    public void ProgramUnloaded()
    {
        Since = DateTimeOffset.Now;
        Ports.Clear();
        Sockets.CloseAll();
        Barrier.ProgramUnloaded();
        DeviceWatches.ProgramUnloaded();
        Cws.Clear();
    }

    /// <summary>Read the settings from disk again (after a snapshot was restored).</summary>
    public void Reload()
    {
        Simulators.Load();
        Simulators.StartAll();
        Redirects.Load();
        Remap.Load();
        DeviceWatches.Load();
        ErrorTables.Load();
    }

    public void Dispose() { Diversions.Dispose(); Simulators.Dispose(); }
}
