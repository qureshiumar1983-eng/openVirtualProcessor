using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OpenVP.Core.Reach;

namespace OpenVP.Panels;

/// <summary>What a network check (<see cref="NetCheckService"/>) does and reads on this computer.</summary>
public sealed class SystemNetProbe : INetProbe
{
    // Longer than the three seconds a computer asks for a hardware address, so that "nobody has it" comes through.
    private static readonly TimeSpan ConnectFor = TimeSpan.FromSeconds(4), LookupFor = TimeSpan.FromSeconds(4);
    private const int PingMs = 1500;

    public async Task<(LookupResult Result, IPAddress? Address)> Lookup(string name, CancellationToken stop)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
        t.CancelAfter(LookupFor);
        try
        {
            var all = await Dns.GetHostAddressesAsync(name, t.Token);
            return (all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault()) is { } a ? (LookupResult.Found, a) : (LookupResult.NotFound, null);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return (LookupResult.NoService, null); }
        catch (SocketException e) { return (e.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData ? LookupResult.NotFound : LookupResult.NoService, null); }
        catch (ArgumentException) { return (LookupResult.NotFound, null); }
    }

    public async Task<(PingResult Result, double Ms)> Ping(IPAddress address, CancellationToken stop)
    {
        try
        {
            using var ping = new Ping();
            var r = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(PingMs), cancellationToken: stop);
            return r.Status switch
            {
                IPStatus.Success => (PingResult.Reply, r.RoundtripTime), IPStatus.TimedOut => (PingResult.NoReply, 0),
                IPStatus.DestinationNetworkUnreachable => (PingResult.NoRoute, 0), IPStatus.DestinationHostUnreachable or IPStatus.DestinationUnreachable => (PingResult.Unreachable, 0),
                _ => (PingResult.NoReply, 0)
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (PingException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.NetworkUnreachable }) { return (PingResult.NoRoute, 0); }
        catch (PingException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.HostUnreachable }) { return (PingResult.Unreachable, 0); }
        catch (Exception e) when (e is PingException or PlatformNotSupportedException or SocketException or InvalidOperationException or NotSupportedException) { return (PingResult.NotAvailable, 0); }
    }

    public async Task<(TcpResult Result, double Ms)> Connect(IPAddress address, int port, CancellationToken stop)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
        t.CancelAfter(ConnectFor);
        using var c = new TcpClient(address.AddressFamily);
        var from = System.Diagnostics.Stopwatch.GetTimestamp();
        double Ms() => System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        try { await c.ConnectAsync(address, port, t.Token); return (TcpResult.Open, Ms()); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return (TcpResult.TimedOut, Ms()); }
        catch (SocketException e)
        {
            return (e.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => TcpResult.Refused, SocketError.TimedOut => TcpResult.TimedOut, SocketError.HostUnreachable or SocketError.HostDown => TcpResult.HostUnreachable,
                SocketError.NetworkUnreachable or SocketError.NetworkDown => TcpResult.NoRoute, _ => TcpResult.Failed
            }, Ms());
        }
    }

    public IReadOnlyList<LocalNetwork> Networks()
    {
        var list = new List<LocalNetwork>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus is not (OperationalStatus.Up or OperationalStatus.Unknown) || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties p;
                try { p = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
                IPAddress? gateway = null;
                try { gateway = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(g => g.AddressFamily == AddressFamily.InterNetwork && !g.Equals(IPAddress.Any)); } catch (PlatformNotSupportedException) { }
                foreach (var a in p.UnicastAddresses)
                    if (!IPAddress.IsLoopback(a.Address) && !a.Address.IsIPv6LinkLocal && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        list.Add(new(a.Address, a.PrefixLength, a.Address.AddressFamily == AddressFamily.InterNetwork ? gateway : null));
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { }
        // The one with a way out first: that is the address others know this computer by.
        return list.OrderByDescending(n => n.Gateway != null).ThenBy(n => n.Address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToList();
    }

    public IReadOnlyDictionary<string, string?> Neighbours() => ParseNeighbours(NetworkDiscovery.ArpText() ?? "");

    /// <summary>The entries of an ARP table. Linux also lists the addresses nobody answered for; those get null.</summary>
    public static IReadOnlyDictionary<string, string?> ParseNeighbours(string text)
    {
        var all = DiscoveryParsing.ParseArp(text).ToDictionary(x => x.Ip, x => (string?)x.Mac);
        foreach (var line in text.Split('\n'))
        {
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 6 && f[2].StartsWith("0x", StringComparison.Ordinal) && int.TryParse(f[2][2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags) && (flags & 2) == 0 && f[3] == "00:00:00:00:00:00" && IPAddress.TryParse(f[0], out _))
                all.TryAdd(f[0], null);
        }
        return all;
    }
}
