using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace OpenVP.Core.Integrations;

/// <summary>OpenVP won't connect to an address; the message says why.</summary>
public sealed class AddressRefusedException(string message) : Exception(message);

/// <summary>Where OpenVP may download from when somebody else wrote the address: a program over MCP, a room's calendar. For <see cref="SocketsHttpHandler.ConnectCallback"/>, without a proxy.</summary>
public static class OutgoingGuard
{
    private const string McpSetting = "OpenVP:McpUrlLoad=public";

    /// <summary>Connects only to addresses the setting allows, checking the address actually connected to (so a name that resolves to a
    /// private address, or changes between look-ups, can't slip through), for the first request and every redirect.</summary>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext ctx, bool allowPrivate, CancellationToken ct, string setting = McpSetting)
    {
        var host = ctx.DnsEndPoint.Host;
        var addrs = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? new[] { ip } : await Dns.GetHostAddressesAsync(host, ct);
        var ok = addrs.Where(a => Refusal(a, allowPrivate, setting) == null).ToArray();
        if (ok.Length == 0)
            throw new AddressRefusedException(addrs.Length == 0 ? $"{host} has no address." : $"{host} is {Refusal(addrs[0], allowPrivate, setting)}");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ok, ctx.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>The IPv4 addresses an IPv6 address stands for, or null when it is only itself: whoever connects to it reaches them, so they are what has to be judged.</summary>
    private static IPAddress[]? Carried(byte[] v6)
    {
        bool Zero(int from, int to) { for (var i = from; i < to; i++) if (v6[i] != 0) return false; return true; }
        IPAddress At(int i) => new(v6.AsSpan(i, 4));
        // 6to4 (2002::/16): in bytes 2 to 5.
        if (v6[0] == 0x20 && v6[1] == 0x02) return [At(2)];
        // Teredo (2001::/32): the relay's server, and the other end with every bit turned over.
        if (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0 && v6[3] == 0) return [At(4), new([(byte)~v6[12], (byte)~v6[13], (byte)~v6[14], (byte)~v6[15]])];
        if (v6[0] == 0 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b)
        {
            // NAT64: 64:ff9b::/96, and the local 64:ff9b:1::/48, whose operator chooses where in it the address is (RFC 6052): after 48, 56, 64 or 96 bits, leaving out byte 8.
            if (Zero(4, 12)) return [At(12)];
            if (v6[4] == 0 && v6[5] == 1)
                return [new([v6[6], v6[7], v6[9], v6[10]]), new([v6[7], v6[9], v6[10], v6[11]]), new(v6.AsSpan(9, 4)), At(12)];
        }
        // IPv4-compatible (::a.b.c.d), but not :: and ::1.
        return Zero(0, 12) && !(Zero(12, 15) && v6[15] <= 1) ? [At(12)] : null;
    }

    /// <summary>Why OpenVP won't connect to this address, or null when it may. Link-local and cloud metadata addresses are always refused;
    /// loopback and private networks unless <paramref name="allowPrivate"/>.</summary>
    public static string? Refusal(IPAddress a, bool allowPrivate, string setting = McpSetting)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = a.GetAddressBytes();
            if (Carried(v6) is { } v4)
            {
                foreach (var x in v4) if (Refusal(x, allowPrivate, setting) is { } no) return no;
                return null;
            }
            if (a.IsIPv6LinkLocal || (v6[0] == 0xfe && (v6[1] & 0xc0) == 0x80)) return "a link-local address, which is never allowed (it reaches cloud metadata services).";
            if (a.Equals(IPAddress.Parse("fd00:ec2::254"))) return "a cloud metadata address, which is never allowed.";
            if (a.IsIPv6Multicast || a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.IPv6None)) return "not an address OpenVP downloads from.";
            if (allowPrivate) return null;
            if (IPAddress.IsLoopback(a)) return $"this computer (loopback), which {setting} doesn't allow.";
            if ((v6[0] & 0xfe) == 0xfc || a.IsIPv6SiteLocal) return $"a private network address, which {setting} doesn't allow.";
            return null;
        }
        var b = a.GetAddressBytes();
        if (b[0] == 169 && b[1] == 254) return "a link-local address, which is never allowed (it reaches cloud metadata services).";
        if ((b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200) || (b[0] == 168 && b[1] == 63 && b[2] == 129 && b[3] == 16))
            return "a cloud metadata address, which is never allowed.";
        if (b[0] == 0 || b[0] >= 224) return "not an address OpenVP downloads from.";
        if (allowPrivate) return null;
        if (b[0] == 127) return $"this computer (loopback), which {setting} doesn't allow.";
        if (b[0] == 10 || (b[0] == 172 && (b[1] & 0xf0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xc0) == 64)
            || (b[0] == 198 && (b[1] & 0xfe) == 18) || (b[0] == 192 && b[1] == 0 && b[2] == 0))
            return $"a private network address, which {setting} doesn't allow.";
        return null;
    }
}
