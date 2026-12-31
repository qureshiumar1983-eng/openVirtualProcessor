using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenVP.Core.Isolation;
using SR = System.Reflection;

namespace OpenVP.SimplSharp.Interop
{
    /// <summary>
    /// The calls that matter only while a program is kept away from real devices (<see cref="OpenVPBridge.Kept"/>: a throwaway processor, or an automatic test in the slot).
    /// In a room running normally each of these does exactly what the .NET call does. What is refused fails the way a device that is off does, where .NET has such a failure.
    /// </summary>
    public static partial class SystemCalls
    {
        private static bool Kept => OpenVPBridge.Kept != null;

        private static IOException KeptAway(string what) => new($"OpenVP keeps this program away from real devices: {what} isn't a simulator.");

        private static NotSupportedException Refused(string what) => new($"OpenVP keeps this program away from real devices, so it can't use {what} this way.");

        /// <summary>Notes that a plain .NET call went to a real address, so an automatic test of this slot can say so.</summary>
        private static void Reached(string host, int port)
        {
            if (OpenVPBridge.Slot is { } s && !Kept && !s.Io.IsOwn("tcp", host, port) && !s.Io.IsOwn("udp", host, port)) s.Io.Barrier.AddReached($"{host}:{port}");
        }

        // ---------------------------------------------------------------- paths and addresses

        /// <summary>A path of a call that isn't mapped in a room: only looked at while the program is kept in.</summary>
        public static string GuardPath(string path) => !Kept || string.IsNullOrEmpty(path) ? path : OpenVPBridge.Isolated || path.Contains("://") ? MapPath(path) : path;

        /// <summary>The target of a link to make: a throwaway processor makes none, as they could lead out of its folder.</summary>
        public static string GuardLink(string target) => OpenVPBridge.Isolated ? throw new UnauthorizedAccessException("A throwaway processor makes no links.") : target;

        /// <summary>A file or folder object the program goes on to use: it may have climbed out by its Parent.</summary>
        public static void GuardInfo(FileSystemInfo info)
        {
            if (info != null && OpenVPBridge.Isolated) Containment.Require((OpenVPBridge.Slot ?? OpenVPBridge.Kept).Processor.DataDirectory, info.FullName);
        }

        private static string KeptUrl(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.IsFile) return MapPath(u.LocalPath);
            throw KeptAway(url); // XML readers follow redirects by themselves
        }

        private static Uri KeptOther(Uri uri)
        {
            if (uri.IsFile && !uri.IsUnc) return new Uri(MapPath(uri.LocalPath));
            throw KeptAway(uri.ToString());
        }

        public static string GetTempPath()
        {
            if (!OpenVPBridge.Isolated) return Path.GetTempPath();
            return Directory.CreateDirectory(Path.Combine((OpenVPBridge.Slot ?? OpenVPBridge.Kept).Processor.DataDirectory, "temp")).FullName + Path.DirectorySeparatorChar;
        }

        public static string GetTempFileName()
        {
            if (!OpenVPBridge.Isolated) return Path.GetTempFileName();
            var file = Path.Combine(GetTempPath(), "tmp" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(file, Array.Empty<byte>());
            return file;
        }

        public static DirectoryInfo CreateTempSubdirectory(string prefix) =>
            OpenVPBridge.Isolated ? Directory.CreateDirectory(Path.Combine(GetTempPath(), Guid.NewGuid().ToString("N"))) : Directory.CreateTempSubdirectory(prefix);

        /// <summary>OpenVP has one current directory, which a throwaway processor leaves alone.</summary>
        public static void SetCurrentDirectory(string path) { path = MapPath(path); if (!OpenVPBridge.Isolated) Directory.SetCurrentDirectory(path); }
        public static void SetEnvironmentDirectory(string path) { if (!OpenVPBridge.Isolated) Environment.CurrentDirectory = path; }
        public static void SetSwitch(string name, bool on) { if (!Kept) AppContext.SetSwitch(name, on); }

        /// <summary>A name to look up: name servers aren't asked while the program is kept in.</summary>
        public static string MapName(string host)
        {
            if (!Kept || string.IsNullOrEmpty(host) || IPAddress.TryParse(host, out _) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.Equals(Dns.GetHostName(), StringComparison.OrdinalIgnoreCase)) return host;
            throw new SocketException((int)SocketError.HostNotFound);
        }

        public static IPAddress MapNameAddress(IPAddress address) => !Kept || address == null || IPAddress.IsLoopback(address) ? address : throw new SocketException((int)SocketError.HostNotFound);

        public static SR.Assembly LoadDomainAssembly(AppDomain domain, byte[] rawAssembly) => Loader == null ? domain.Load(rawAssembly) : LoadAssembly(rawAssembly);
        public static SR.Assembly LoadDomainAssembly(AppDomain domain, byte[] rawAssembly, byte[] rawSymbolStore) => Loader == null ? domain.Load(rawAssembly, rawSymbolStore) : LoadAssembly(rawAssembly, rawSymbolStore);

        /// <summary>Who to ping: a device that a simulator stands in for is answered by this computer, any other is silent.</summary>
        public static string MapPing(string host)
        {
            if (!Kept || string.IsNullOrEmpty(host) || Core.Fuzzing.NetworkFence.IsThisComputer(host)) return host;
            foreach (var r in OpenVPBridge.Kept.Io.Redirects.List)
                if (r.Enabled && r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase) && Core.NetworkRedirects.ParseEndpoint(r.From).Host.Equals(host, StringComparison.OrdinalIgnoreCase)) return "127.0.0.1";
            throw new PingException(KeptAway(host).Message);
        }

        public static IPAddress MapPingAddress(IPAddress address) => !Kept || address == null ? address : IPAddress.Parse(MapPing(Text(address)));

        /// <summary>One of several addresses to try. With a redirect (or while the program is kept in) only the first is.</summary>
        public static void MapAddresses(ref IPAddress[] addresses, ref int port, object owner, string protocol)
        {
            if (addresses is not { Length: > 0 }) return;
            var (first, p) = (addresses[0], port);
            MapAddressPort(ref first, ref p, owner, protocol);
            if (!Kept && ReferenceEquals(first, addresses[0])) return;
            (addresses, port) = (new[] { first }, p);
        }

        public static void MapArgs(SocketAsyncEventArgs args, object owner, string protocol)
        {
            if (args?.RemoteEndPoint is not { } to) return;
            var go = MapEndPoint(to, owner, protocol);
            if (!ReferenceEquals(go, to)) args.RemoteEndPoint = go;
        }

        // ---------------------------------------------------------------- listening

        private static T Listening<T>(T listener) { (OpenVPBridge.Slot ?? OpenVPBridge.Kept)?.Io.Barrier.Listens(listener); return listener; }

        /// <summary>Where a program's own server listens: what it asked for, on this computer only while it is kept in, and in a throwaway processor on a free port.</summary>
        private static IPEndPoint Bind(IPEndPoint at) => Kept && at != null ? new IPEndPoint(at.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, OpenVPBridge.Isolated ? 0 : at.Port) : at;

        public static TcpListener NewListener(int port) => Listening(Kept ? new TcpListener(Bind(new(IPAddress.Any, port))) : new TcpListener(port));
        public static TcpListener NewListener(IPAddress address, int port) => Listening(Kept && address != null ? new TcpListener(Bind(new(address, port))) : new TcpListener(address, port));
        public static TcpListener NewListener(IPEndPoint at) => Listening(new TcpListener(Bind(at)));
        public static TcpListener CreateListener(int port) => Listening(Kept ? new TcpListener(Bind(new(IPAddress.Any, port))) : TcpListener.Create(port));
        public static UdpClient NewUdp(int port) => Listening(Kept ? new UdpClient(Bind(new(IPAddress.Any, port))) : new UdpClient(port));
        public static UdpClient NewUdp(int port, AddressFamily family) =>
            Listening(Kept ? new UdpClient(Bind(new(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, port))) : new UdpClient(port, family));
        public static UdpClient NewUdp(IPEndPoint at) => Listening(new UdpClient(Bind(at)));

        public static void BindSocket(Socket socket, EndPoint at)
        {
            if (at is IPEndPoint ip) at = Bind(ip);
            else if (at != null && Kept) throw KeptAway(at.ToString());
            socket.Bind(at);
            Listening(socket);
        }

        // ---------------------------------------------------------------- HTTP

        /// <summary>
        /// How a kept program's HTTP client connects: every connection asks again, so neither a redirect of a simulator's, a proxy nor an address that was set in
        /// a way nobody saw leads out.
        /// </summary>
        internal static async ValueTask<Stream> ConnectKept(SocketsHttpConnectionContext context, CancellationToken cancel)
        {
            var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
            MapHostPort(ref host, ref port, null, "tcp");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(host, port, cancel).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        }

        private static readonly SR.FieldInfo Underlying = typeof(HttpClientHandler).GetField("_underlyingHandler", SR.BindingFlags.Instance | SR.BindingFlags.NonPublic);

        /// <summary>For a handler that was just made (also by a class based on it).</summary>
        public static void GuardHandler(HttpClientHandler handler)
        {
            if (!Kept) return;
            if (Underlying?.GetValue(handler) is not SocketsHttpHandler inner) throw Refused(nameof(HttpClientHandler)); // another .NET: rather none than one that gets out
            inner.ConnectCallback = ConnectKept;
            handler.UseProxy = false;
            handler.AllowAutoRedirect = false;
        }

        public static HttpClientHandler NewClientHandler() { var h = new HttpClientHandler(); GuardHandler(h); return h; }
        public static HttpClient NewHttpClient() => Kept ? new HttpClient(NewClientHandler()) : new HttpClient();
        /// <summary>What <c>new HttpClient()</c> uses, for a class based on it.</summary>
        public static HttpMessageHandler DefaultHandler() => NewClientHandler();
        public static SocketsHttpHandler NewSocketsHandler() => Kept ? new SocketsHttpHandler { ConnectCallback = ConnectKept, UseProxy = false, AllowAutoRedirect = false } : new SocketsHttpHandler();

        public static void SetAutoRedirect(HttpClientHandler h, bool on) => h.AllowAutoRedirect = on && !Kept;
        public static void SetAutoRedirect(SocketsHttpHandler h, bool on) => h.AllowAutoRedirect = on && !Kept;
        public static void SetConnectCallback(SocketsHttpHandler h, Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect) => h.ConnectCallback = connect ?? (Kept ? ConnectKept : null);
        public static void SetDefaultProxy(IWebProxy proxy) { if (!Kept) HttpClient.DefaultProxy = proxy; }
        public static void SetDefaultWebProxy(IWebProxy proxy) { if (!Kept) WebRequest.DefaultWebProxy = proxy; }

        // HTTP/3 opens its connections by itself, past ConnectCallback.
        private static Version NoQuic(Version v) => Kept && v?.Major >= 3 ? HttpVersion.Version20 : v;
        public static void SetVersion(HttpRequestMessage m, Version v) => m.Version = NoQuic(v);
        public static void SetDefaultVersion(HttpClient c, Version v) => c.DefaultRequestVersion = NoQuic(v);

        public static void GuardWebSocket(ClientWebSocket s) { if (Kept) s.Options.Proxy = null; }

        /// <summary>A WebRequest that was just made.</summary>
        public static void GuardRequest(WebRequest request)
        {
            if (!Kept || request is not HttpWebRequest h) return;
            h.AllowAutoRedirect = false;
            try { h.Proxy = null; } catch (InvalidOperationException) { } // it is on its way already, without one
        }

        /// <summary>A WebRequest that is about to be sent.</summary>
        public static void GuardSend(WebRequest request)
        {
            if (!Kept || request == null) return;
            GuardRequest(request);
            if (request is FileWebRequest f) { MapPath(f.RequestUri.LocalPath); return; }
            if (request is not HttpWebRequest || OpenVPBridge.Redirect(request.RequestUri.Host, request.RequestUri.Port).Redirected)
                throw new WebException(KeptAway(request.RequestUri.Authority).Message, WebExceptionStatus.ConnectFailure);
        }

        public static void SetAutoRedirect(HttpWebRequest r, bool on) => r.AllowAutoRedirect = on && !Kept;
        public static void SetProxy(HttpWebRequest r, IWebProxy proxy) => r.Proxy = Kept ? null : proxy;
        public static void SetProxy(WebRequest r, IWebProxy proxy) => r.Proxy = Kept ? null : proxy;

        private sealed class KeptWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                var r = base.GetWebRequest(MapUri(address));
                GuardSend(r);
                return r;
            }
        }

        public static WebClient NewWebClient() => Kept ? new KeptWebClient() : new WebClient();

        // ---------------------------------------------------------------- certificates: a revocation check goes to the address the certificate names

        public static bool BuildChain(X509Chain chain, X509Certificate2 certificate)
        {
            if (Kept) { chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; chain.ChainPolicy.DisableCertificateDownloads = true; }
            return chain.Build(certificate);
        }

        public static bool VerifyCertificate(X509Certificate2 certificate)
        {
            if (!Kept) return certificate.Verify();
            using var chain = new X509Chain();
            return BuildChain(chain, certificate);
        }

        // ---------------------------------------------------------------- reflection

        /// <summary>The same member or type, unless the program is kept in and this would get around what its own calls go through.</summary>
        public static T Checked<T>(T member) where T : SR.MemberInfo
        {
            GuardMember(member);
            return member;
        }

        public static void GuardMember(SR.MemberInfo member)
        {
            if (Kept && ProgramBarrier.WhyNotMember(member) is { } why) throw Refused(why);
        }

        /// <summary>Reading a value by reflection is harmless, except OpenVP's own: the slot's objects would be a way out.</summary>
        public static void GuardRead(SR.MemberInfo member)
        {
            if (Kept && ProgramBarrier.WhyNotRead(member) is { } why) throw Refused(why);
        }

        public static void GuardDelegate(Delegate made) { if (made != null) GuardMember(made.Method); }

        public static T CreateInstance<T>() { if (Kept) GuardMember(typeof(T)); return Activator.CreateInstance<T>(); }

        public static object CreateInstance(SR.Assembly assembly, string typeName) => CreateInstance(assembly, typeName, false);

        public static object CreateInstance(SR.Assembly assembly, string typeName, bool ignoreCase)
        {
            if (Kept) GuardMember(assembly.GetType(typeName, false, ignoreCase));
            return assembly.CreateInstance(typeName, ignoreCase);
        }

        public static T CreateDelegate<T>(SR.MethodInfo method) where T : Delegate => Checked(method).CreateDelegate<T>();
        public static T CreateDelegate<T>(SR.MethodInfo method, object target) where T : Delegate => Checked(method).CreateDelegate<T>(target);

        /// <summary>Code the program puts together from an expression: each call in it is looked at.</summary>
        public static void GuardExpression(Expression e) { if (e != null && Kept) new Calls().Visit(e); }

        public static T CompileExpression<T>(Expression<T> e) { GuardExpression(e); return e.Compile(); }
        public static T CompileExpression<T>(Expression<T> e, bool interpret) { GuardExpression(e); return e.Compile(interpret); }

        private sealed class Calls : ExpressionVisitor
        {
            protected override Expression VisitMethodCall(MethodCallExpression n) { GuardMember(n.Method); return base.VisitMethodCall(n); }
            protected override Expression VisitNew(NewExpression n) { GuardMember((SR.MemberInfo)n.Constructor ?? n.Type); return base.VisitNew(n); }
            protected override Expression VisitUnary(UnaryExpression n) { GuardMember(n.Method); return base.VisitUnary(n); }
            protected override Expression VisitBinary(BinaryExpression n)
            {
                GuardMember(n.Method);
                if (n.NodeType == ExpressionType.Assign && n.Left is MemberExpression m) GuardMember(m.Member);
                return base.VisitBinary(n);
            }
            protected override MemberBinding VisitMemberBinding(MemberBinding n) { GuardMember(n.Member); return base.VisitMemberBinding(n); }
            protected override Expression VisitDynamic(DynamicExpression n) => n.Binder is KeptBinder ? n : throw Refused("a dynamic expression");
        }

        /// <summary>For <c>dynamic</c>: which method is called is only known as it happens.</summary>
        public static CallSiteBinder GuardBinder(CallSiteBinder binder) => Kept && binder is not KeptBinder ? new KeptBinder(binder) : binder;

        private sealed class KeptBinder(CallSiteBinder inner) : CallSiteBinder
        {
            public override Expression Bind(object[] args, System.Collections.ObjectModel.ReadOnlyCollection<ParameterExpression> parameters, LabelTarget returnLabel)
            {
                // The object, or for a static method or a constructor the type.
                if (args is { Length: > 0 } && ProgramBarrier.WhyNotType(args[0] as Type ?? args[0]?.GetType()) is { } why) throw Refused(why);
                return inner.Bind(args, parameters, returnLabel);
            }
        }
    }
}
