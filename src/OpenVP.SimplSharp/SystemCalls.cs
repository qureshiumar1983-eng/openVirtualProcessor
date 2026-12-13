using System;
using System.Net;
using System.Net.Sockets;

namespace OpenVP.SimplSharp.Interop
{
    /// <summary>
    /// What a program's plain .NET file and network calls go through. Programs written for a processor often skip Crestron's
    /// wrappers and call <c>System.IO.File.ReadAllText("/user/room.json")</c> or <c>new TcpClient().Connect("10.0.0.5", 1710)</c>
    /// directly. When OpenVP loads a program it rewrites those calls (see OpenVP.SimplSharpHost's SystemCallRewriter) to pass
    /// their path, address or URL through these methods first, so processor folders land in the slot's folders and network
    /// redirects (to a simulator, say) apply, exactly as they do for Crestron's own classes. Everything else is returned unchanged.
    /// Not meant to be called by programs.
    /// </summary>
    public static class SystemCalls
    {
        /// <summary>A processor path (<c>/user/...</c>, <c>\NVRAM\...</c>, <c>/html/...</c>) becomes the same file in the slot's folder;
        /// any other path (relative, a host path, a network share) is left alone.</summary>
        public static string MapPath(string path)
        {
            var slot = OpenVPBridge.Slot;
            if (slot == null || !OpenVP.Core.SlotFiles.IsProcessorPath(path)) return path;
            return OpenVP.Core.SlotFiles.Map(slot.Directory, path);
        }

        /// <summary>An http, https, ws or wss address whose host and port have a network redirect is sent there; anything else is unchanged.</summary>
        public static Uri MapUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || OpenVPBridge.Slot == null) return uri;
            if (uri.Scheme is not ("http" or "https" or "ws" or "wss")) return uri;
            var go = OpenVPBridge.Redirect(uri.Host, uri.Port, "tcp");
            return go.Redirected ? new UriBuilder(uri) { Host = go.Host, Port = go.Port }.Uri : uri;
        }

        /// <summary>The string form of <see cref="MapUri"/>: a URL with a redirect is rewritten, and anything that isn't an absolute URL is unchanged.</summary>
        public static string MapUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || OpenVPBridge.Slot == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
            var mapped = MapUri(uri);
            return ReferenceEquals(mapped, uri) ? url : mapped.AbsoluteUri;
        }

        /// <summary>A host name or address and port the program connects or sends to.</summary>
        public static void MapHostPort(ref string host, ref int port, object owner, string protocol)
        {
            if (OpenVPBridge.Slot == null || string.IsNullOrEmpty(host)) return;
            var go = OpenVPBridge.Redirect(host, port, Protocol(owner, protocol));
            if (!go.Redirected) return;
            host = go.Host;
            port = go.Port;
        }

        public static void MapAddressPort(ref IPAddress address, ref int port, object owner, string protocol)
        {
            if (OpenVPBridge.Slot == null || address == null) return;
            var go = OpenVPBridge.Redirect(Text(address), port, Protocol(owner, protocol));
            if (!go.Redirected) return;
            address = Address(go.Host);
            port = go.Port;
        }

        public static IPEndPoint MapIPEndPoint(IPEndPoint endPoint, object owner, string protocol)
        {
            if (OpenVPBridge.Slot == null || endPoint == null) return endPoint;
            var go = OpenVPBridge.Redirect(Text(endPoint.Address), endPoint.Port, Protocol(owner, protocol));
            return go.Redirected ? new IPEndPoint(Address(go.Host), go.Port) : endPoint;
        }

        public static EndPoint MapEndPoint(EndPoint endPoint, object owner, string protocol)
        {
            switch (endPoint)
            {
                case IPEndPoint ip: return MapIPEndPoint(ip, owner, protocol);
                case DnsEndPoint dns when OpenVPBridge.Slot != null:
                    var go = OpenVPBridge.Redirect(dns.Host, dns.Port, Protocol(owner, protocol));
                    return go.Redirected ? new DnsEndPoint(go.Host, go.Port, dns.AddressFamily) : endPoint;
                default: return endPoint;
            }
        }

        /// <summary>"socket" means: ask the socket itself.</summary>
        private static string Protocol(object owner, string hint) =>
            hint != "socket" ? hint : owner is Socket s && s.ProtocolType == ProtocolType.Udp ? "udp" : "tcp";

        private static string Text(IPAddress a) => (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString();

        private static IPAddress Address(string host)
        {
            if (IPAddress.TryParse(host, out var ip)) return ip;
            foreach (var a in Dns.GetHostAddresses(host))
                if (a.AddressFamily == AddressFamily.InterNetwork) return a;
            return Dns.GetHostAddresses(host)[0];
        }
    }
}
