using System.Net;

namespace OpenVP.Core.Reach;

public enum LookupResult { Found, NotFound, NoService }
/// <summary>What became of a ping. <c>NotAvailable</c>: this computer may not send one.</summary>
public enum PingResult { NotTried, Reply, NoReply, Unreachable, NoRoute, NotAvailable }
/// <summary>What became of a TCP connection that was opened and closed again at once. <c>HostUnreachable</c>: a router, or this computer, says nobody has the address.
/// <c>NoRoute</c>: there is no way to that network.</summary>
public enum TcpResult { NotTried, Open, Refused, TimedOut, HostUnreachable, NoRoute, Failed }

/// <summary>A network this computer is in.</summary>
public sealed record LocalNetwork(IPAddress Address, int Prefix, IPAddress? Gateway)
{
    public bool Contains(IPAddress ip)
    {
        var (a, b) = (Address.GetAddressBytes(), ip.GetAddressBytes());
        if (a.Length != b.Length) return false;
        for (var bit = 0; bit < Prefix; bit++) if (((a[bit / 8] ^ b[bit / 8]) >> (7 - bit % 8) & 1) != 0) return false;
        return true;
    }
    public override string ToString() => $"{Address}/{Prefix}";
}

/// <summary>The few things a network check does and reads. Only <see cref="Lookup"/>, <see cref="Ping"/> and <see cref="Connect"/> send anything.</summary>
public interface INetProbe
{
    Task<(LookupResult Result, IPAddress? Address)> Lookup(string name, CancellationToken stop);
    Task<(PingResult Result, double Ms)> Ping(IPAddress address, CancellationToken stop);
    /// <summary>Connects and hangs up without sending anything.</summary>
    Task<(TcpResult Result, double Ms)> Connect(IPAddress address, int port, CancellationToken stop);
    /// <summary>The networks this computer is in, from its own settings.</summary>
    IReadOnlyList<LocalNetwork> Networks();
    /// <summary>This computer's table of hardware addresses: null for one that was asked for and nobody answered. Empty when it can't be read.</summary>
    IReadOnlyDictionary<string, string?> Neighbours();
}
