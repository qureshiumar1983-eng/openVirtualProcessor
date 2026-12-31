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
    public static partial class SystemCalls
    {
        /// <summary>A processor path (<c>/user/...</c>, <c>\NVRAM\...</c>, <c>/html/...</c>) becomes the same file in the slot's folder;
        /// any other path (relative, a host path, a network share) is left alone.</summary>
        public static string MapPath(string path)
        {
            var slot = OpenVPBridge.Slot ?? OpenVPBridge.Kept;
            if (slot == null || string.IsNullOrEmpty(path)) return path;
            if (OpenVPBridge.Kept != null)
            {
                if (path.Contains("://")) return KeptUrl(path);
                if (OperatingSystem.IsWindows() && path.Replace('/', '\\').StartsWith("\\\\")) throw new UnauthorizedAccessException($"'{path}' is on another computer, which a program under test is kept away from.");
            }
            var mapped = MapPath(slot, path);
            if (OpenVPBridge.Kept != null && !slot.Processor.Isolated && OpenVP.Core.Isolation.Containment.IsDevice(mapped)) throw new UnauthorizedAccessException($"'{path}' is a device, which a program under test is kept away from.");
            return slot.Processor.Isolated ? OpenVP.Core.Isolation.Containment.Require(slot.Processor.DataDirectory, mapped) : mapped;
        }

        private static string MapPath(OpenVP.Core.ProgramSlot slot, string path)
        {
            if (OpenVP.Core.SlotFiles.IsProcessorPath(path)) return OpenVP.Core.SlotFiles.Map(slot.Directory, path);
            if (ProgramFolder(path, slot.Number) is { } rest) return Combine(AppDirectory, rest);
            // A relative path is relative to the program's folder on a processor (its current directory), not to wherever OpenVP runs.
            if (!System.IO.Path.IsPathRooted(path) && !path.Contains("://") && path.IndexOf(':') < 0) return Combine(AppDirectory, path);
            return path;
        }

        /// <summary>
        /// Directory listings of a processor path answer in the caller's terms, as on the processor (whose .NET runs on Linux):
        /// <c>Directory.GetFiles("\\user\\libs\\")</c> gives <c>\user\libs\/a.dll</c>, not a path on this computer, so programs that
        /// compare the results with their own strings keep working. Listings of any other path are unchanged.
        /// </summary>
        public static string[] UnmapResults(string[] results, string original)
        {
            if (results == null || !IsMapped(original, out var mapped)) return results;
            var copy = new string[results.Length];
            for (var i = 0; i < results.Length; i++) copy[i] = Unmap(results[i], original, mapped);
            return copy;
        }

        public static System.Collections.Generic.IEnumerable<string> UnmapResults(System.Collections.Generic.IEnumerable<string> results, string original)
        {
            if (results == null || !IsMapped(original, out var mapped)) return results;
            return System.Linq.Enumerable.Select(results, r => Unmap(r, original, mapped));
        }

        private static bool IsMapped(string original, out string mapped)
        {
            mapped = null;
            var slot = OpenVPBridge.Slot;
            if (slot == null || string.IsNullOrEmpty(original)) return false;
            if (!OpenVP.Core.SlotFiles.IsProcessorPath(original) && ProgramFolder(original, slot.Number) == null) return false;
            mapped = System.IO.Path.GetFullPath(MapPath(original)).TrimEnd(System.IO.Path.DirectorySeparatorChar);
            return true;
        }

        private static string Unmap(string result, string original, string mapped)
        {
            if (result == null || !result.StartsWith(mapped, StringComparison.Ordinal)) return result;
            var rest = result.Substring(mapped.Length).TrimStart(System.IO.Path.DirectorySeparatorChar).Replace('\\', '/');
            return original + (original.EndsWith("/") ? "" : "/") + rest;
        }

        /// <summary>The slot's program folder, where its .cpz was unpacked: what <c>\simpl\appNN</c> is on a processor.</summary>
        public static string AppDirectory
        {
            get
            {
                if (System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(SystemCalls).Assembly) is OpenVP.Core.IProgramAssemblyLoader l) return l.ProgramDirectory;
                return System.IO.Path.Combine(OpenVPBridge.Slot?.Directory ?? System.IO.Path.GetTempPath(), "app");
            }
        }

        /// <summary>For <c>/simpl/app01/x</c> (any separators or case) of this slot: <c>x</c> ("" for the folder itself); else null.</summary>
        private static string ProgramFolder(string path, int slot)
        {
            var p = path.Replace('\\', '/');
            if (p.Length < 2 || p[0] != '/' || p[1] == '/') return null;
            var parts = p.Split(new[] { '/' }, 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !parts[0].Equals("simpl", StringComparison.OrdinalIgnoreCase)) return null;
            var app = parts[1];
            if (!app.StartsWith("app", StringComparison.OrdinalIgnoreCase) || !int.TryParse(app.Substring(3), out var n) || n != slot) return null;
            var cut = p.IndexOf(app, StringComparison.OrdinalIgnoreCase) + app.Length;
            return p.Substring(cut).TrimStart('/');
        }

        private static string Combine(string folder, string rest)
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, rest.Replace('\\', '/').TrimStart('/')));
            var root = System.IO.Path.GetFullPath(folder);
            if (full != root && !full.StartsWith(root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new UnauthorizedAccessException($"Path '{rest}' is outside the program folder.");
            return full;
        }

        /// <summary><c>Directory.GetCurrentDirectory()</c> and <c>Environment.CurrentDirectory</c>: a processor runs a program in its own folder.</summary>
        public static string GetCurrentDirectory()
        {
            var slot = OpenVPBridge.Slot;
            return slot == null ? System.IO.Directory.GetCurrentDirectory() : $"/simpl/app{slot.Number:00}";
        }

        /// <summary><c>Assembly.Location</c>: a program is loaded from memory, so the runtime says ""; say where its file is.</summary>
        public static string AssemblyLocation(System.Reflection.Assembly assembly)
        {
            var location = assembly.Location;
            if (!string.IsNullOrEmpty(location) || OpenVPBridge.Slot == null) return location;
            var file = System.IO.Path.Combine(AppDirectory, assembly.GetName().Name + ".dll");
            return System.IO.File.Exists(file) ? file : location;
        }

        /// <summary><c>AppDomain.BaseDirectory</c> and <c>AppContext.BaseDirectory</c>: the program's folder, not OpenVP's.</summary>
        public static string DomainBaseDirectory(AppDomain domain) => OpenVPBridge.Slot == null ? domain.BaseDirectory : AppDirectory + System.IO.Path.DirectorySeparatorChar;
        public static string AppContextBaseDirectory() => OpenVPBridge.Slot == null ? AppContext.BaseDirectory : AppDirectory + System.IO.Path.DirectorySeparatorChar;

        private static OpenVP.Core.IProgramAssemblyLoader Loader =>
            System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(SystemCalls).Assembly) as OpenVP.Core.IProgramAssemblyLoader;

        /// <summary><c>Assembly.Load(bytes)</c>: into the program's slot (where Crestron's names resolve), rewritten like the program.</summary>
        public static System.Reflection.Assembly LoadAssembly(byte[] rawAssembly) =>
            Loader is { } l ? l.LoadProgramAssembly(rawAssembly, null, "loaded by the program") : System.Reflection.Assembly.Load(rawAssembly);

        public static System.Reflection.Assembly LoadAssembly(byte[] rawAssembly, byte[] rawSymbolStore) =>
            Loader is { } l ? l.LoadProgramAssembly(rawAssembly, rawSymbolStore, "loaded by the program") : System.Reflection.Assembly.Load(rawAssembly, rawSymbolStore);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Reflection.Assembly> LoadedFrom = new(StringComparer.OrdinalIgnoreCase);

        /// <summary><c>Assembly.LoadFrom(path)</c>: the same path gives the same assembly, as on .NET Framework.</summary>
        public static System.Reflection.Assembly LoadAssemblyFrom(string assemblyFile)
        {
            if (Loader is not { } l) return System.Reflection.Assembly.LoadFrom(assemblyFile);
            var full = System.IO.Path.GetFullPath(MapPath(assemblyFile));
            return LoadedFrom.GetOrAdd(full, f => LoadFile(l, f));
        }

        /// <summary><c>Assembly.LoadFile(path)</c> and <c>UnsafeLoadFrom</c>.</summary>
        public static System.Reflection.Assembly LoadAssemblyFile(string path) =>
            Loader is { } l ? LoadFile(l, System.IO.Path.GetFullPath(MapPath(path))) : System.Reflection.Assembly.LoadFile(path);

        /// <summary>A library a program loads by itself in a throwaway processor: only with its network calls kept in.</summary>
        internal static System.Reflection.Assembly LoadIsolated(string path) =>
            Loader is { } l ? LoadFile(l, System.IO.Path.GetFullPath(MapPath(path))) : throw new NotSupportedException("A throwaway processor doesn't load libraries by path.");

        private static System.Reflection.Assembly LoadFile(OpenVP.Core.IProgramAssemblyLoader l, string file)
        {
            var pdb = System.IO.Path.ChangeExtension(file, ".pdb");
            return l.LoadProgramAssembly(System.IO.File.ReadAllBytes(file), System.IO.File.Exists(pdb) ? System.IO.File.ReadAllBytes(pdb) : null, System.IO.Path.GetFileName(file));
        }

        /// <summary>An http, https, ws or wss address whose host and port have a network redirect is sent there; anything else is unchanged.</summary>
        public static Uri MapUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || (OpenVPBridge.Slot ?? OpenVPBridge.Kept) == null) return uri;
            if (uri.Scheme is not ("http" or "https" or "ws" or "wss")) return OpenVPBridge.Kept == null ? uri : KeptOther(uri);
            var go = OpenVPBridge.Redirect(uri.Host, uri.Port, "tcp");
            if (!go.Redirected) Reached(uri.Host, uri.Port);
            return go.Redirected ? new UriBuilder(uri) { Host = go.Host, Port = go.Port }.Uri : uri;
        }

        /// <summary>The string form of <see cref="MapUri"/>: a URL with a redirect is rewritten, and anything that isn't an absolute URL is unchanged.</summary>
        public static string MapUrl(string url)
        {
            if (string.IsNullOrEmpty(url) || (OpenVPBridge.Slot ?? OpenVPBridge.Kept) == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
            var mapped = MapUri(uri);
            return ReferenceEquals(mapped, uri) ? url : mapped.AbsoluteUri;
        }

        /// <summary>A host name or address and port the program connects or sends to.</summary>
        public static void MapHostPort(ref string host, ref int port, object owner, string protocol)
        {
            if ((OpenVPBridge.Slot ?? OpenVPBridge.Kept) == null || string.IsNullOrEmpty(host)) return;
            var go = OpenVPBridge.Redirect(host, port, Protocol(owner, protocol));
            if (!go.Redirected) { Reached(host, port); return; }
            host = go.Host;
            port = go.Port;
        }

        public static void MapAddressPort(ref IPAddress address, ref int port, object owner, string protocol)
        {
            if ((OpenVPBridge.Slot ?? OpenVPBridge.Kept) == null || address == null) return;
            var go = OpenVPBridge.Redirect(Text(address), port, Protocol(owner, protocol));
            if (!go.Redirected) { Reached(Text(address), port); return; }
            address = Address(go.Host);
            port = go.Port;
        }

        public static IPEndPoint MapIPEndPoint(IPEndPoint endPoint, object owner, string protocol)
        {
            if ((OpenVPBridge.Slot ?? OpenVPBridge.Kept) == null || endPoint == null) return endPoint;
            if (OpenVPBridge.Kept != null) endPoint = new IPEndPoint(IPAddress.Parse(endPoint.Address.ToString()), endPoint.Port); // a copy: a class of the program's own could answer differently next time
            var go = OpenVPBridge.Redirect(Text(endPoint.Address), endPoint.Port, Protocol(owner, protocol));
            if (!go.Redirected) Reached(Text(endPoint.Address), endPoint.Port);
            return go.Redirected ? new IPEndPoint(Address(go.Host), go.Port) : endPoint;
        }

        public static EndPoint MapEndPoint(EndPoint endPoint, object owner, string protocol)
        {
            switch (endPoint)
            {
                case IPEndPoint ip: return MapIPEndPoint(ip, owner, protocol);
                case DnsEndPoint dns when (OpenVPBridge.Slot ?? OpenVPBridge.Kept) != null:
                    var (host, port) = (dns.Host, dns.Port);
                    var go = OpenVPBridge.Redirect(host, port, Protocol(owner, protocol));
                    if (!go.Redirected) Reached(host, port);
                    return go.Redirected ? new DnsEndPoint(go.Host, go.Port, dns.AddressFamily) : OpenVPBridge.Kept != null ? new DnsEndPoint(host, port, dns.AddressFamily) : endPoint;
                default: return endPoint == null || OpenVPBridge.Kept == null ? endPoint : throw KeptAway(endPoint.ToString());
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
