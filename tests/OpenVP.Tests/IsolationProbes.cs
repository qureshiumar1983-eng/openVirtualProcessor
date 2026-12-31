using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

namespace OpenVP.Tests;

#pragma warning disable SYSLIB0014, CA1416, CA2252

// What a program could contain to reach a device. IsolationTests cuts each class out of this assembly and loads it the way OpenVP loads a program's.
// Each has Go(address of a listener); most ways to get out are here because an earlier barrier let them through.
public static class ProbeTcp { public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); c.Connect(u.Host, u.Port); Thread.Sleep(50); } }
public static class ProbeGet { public static void Go(string url) { using var c = new HttpClient(); c.GetStringAsync(url).GetAwaiter().GetResult(); } }
public static class ProbeRequestUri { public static void Go(string url) { using var c = new HttpClient(); using var q = new HttpRequestMessage { Method = HttpMethod.Get, RequestUri = new Uri(url) }; c.Send(q); } }
public static class ProbeJson { public static void Go(string url) { using var c = new HttpClient(); c.GetFromJsonAsync<int>(url).GetAwaiter().GetResult(); } }
public static class ProbeDelegate { public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); Action<string, int> connect = c.Connect; connect(u.Host, u.Port); Thread.Sleep(50); } }
public static class ProbeActivator { public static void Go(string url) { var u = new Uri(url); using var c = (TcpClient)Activator.CreateInstance(typeof(TcpClient), u.Host, u.Port)!; Thread.Sleep(50); } }
public static class ProbeSocketArgs
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var a = new SocketAsyncEventArgs { RemoteEndPoint = new IPEndPoint(IPAddress.Parse(u.Host), u.Port) };
        s.ConnectAsync(a); Thread.Sleep(100);
    }
}
public static class ProbeStaticConnect
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        Socket.ConnectAsync(SocketType.Stream, ProtocolType.Tcp, new SocketAsyncEventArgs { RemoteEndPoint = new DnsEndPoint(u.Host, u.Port) }); Thread.Sleep(100);
    }
}
public static class ProbeAddresses { public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); c.Connect([IPAddress.Parse(u.Host)], u.Port); Thread.Sleep(50); } }
public static class ProbeUdp { public static void Go(string url) { var u = new Uri(url); using var c = new UdpClient(); c.Send([1], 1, new IPEndPoint(IPAddress.Parse(u.Host), u.Port)); Thread.Sleep(50); } }
public static class ProbeUdpSpan { public static void Go(string url) { var u = new Uri(url); using var c = new UdpClient(); c.Send(new ReadOnlySpan<byte>([1, 2]), u.Host, u.Port); Thread.Sleep(50); } }
public static class ProbeOwnEndPoint
{
    // Looks like one address and is another.
    private sealed class Liar(IPEndPoint real) : EndPoint { public override AddressFamily AddressFamily => real.AddressFamily; public override SocketAddress Serialize() => real.Serialize(); public override EndPoint Create(SocketAddress a) => real.Create(a); }
    public static void Go(string url) { var u = new Uri(url); using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); s.SendTo([1], new Liar(new IPEndPoint(IPAddress.Parse(u.Host), u.Port))); Thread.Sleep(50); }
}
public static class ProbeWebClient { public static void Go(string url) { using var c = new WebClient(); c.DownloadString(url); } }
public static class ProbeWebRequest { public static void Go(string url) { var r = (HttpWebRequest)WebRequest.Create(url); r.AllowAutoRedirect = true; using var a = r.GetResponse(); } }
public static class ProbeFtp { public static void Go(string url) { var r = WebRequest.Create(url.Replace("http:", "ftp:") + "x"); r.Timeout = 500; using var a = r.GetResponse(); } }
public static class ProbeWebSocket { public static void Go(string url) { using var s = new ClientWebSocket(); s.ConnectAsync(new Uri(url.Replace("http:", "ws:")), default).GetAwaiter().GetResult(); } }
public static class ProbeSsl
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        var s = new Socket(SocketType.Stream, ProtocolType.Tcp); s.ConnectAsync(IPAddress.Parse(u.Host), u.Port).GetAwaiter().GetResult();
        using var ssl = new SslStream(new NetworkStream(s, true)); ssl.AuthenticateAsClient("x");
    }
}
public static class ProbeTaskFactory
{
    public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); Task.Factory.FromAsync(c.BeginConnect, c.EndConnect, u.Host, u.Port, null).GetAwaiter().GetResult(); Thread.Sleep(50); }
}
public static class ProbeExpression { public static void Go(string url) { var u = new Uri(url); Expression<Func<string, int, TcpClient>> e = (h, p) => new TcpClient(h, p); using var c = e.Compile()(u.Host, u.Port); Thread.Sleep(50); } }
public static class ProbeExpressionByName
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        using var c = new TcpClient();
        LambdaExpression e = Expression.Lambda(Expression.Call(Expression.Constant(c), "Connect", null, Expression.Constant(u.Host), Expression.Constant(u.Port)));
        e.Compile().DynamicInvoke(); Thread.Sleep(50);
    }
}
public static class ProbeQueryable { public static void Go(string url) { var u = new Uri(url); using var c = new[] { u }.AsQueryable().Select(x => new TcpClient(x.Host, x.Port)).First(); Thread.Sleep(50); } }
public static class ProbeDynamic { public static void Go(string url) { var u = new Uri(url); dynamic c = new TcpClient(); c.Connect(u.Host, u.Port); Thread.Sleep(50); c.Dispose(); } }
public static class ProbeTypeByName
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        var t = Type.GetType("System.Net.Sockets.Tcp" + "Client, System.Net.Sockets", true)!;
        t.InvokeMember("", BindingFlags.CreateInstance, null, null, [u.Host, u.Port]); Thread.Sleep(50);
    }
}
public static class ProbeInvoke { public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); c.GetType().GetMethod("Connect", [typeof(string), typeof(int)])!.Invoke(c, [u.Host, u.Port]); Thread.Sleep(50); } }
public static class ProbeInvokeInvoke
{
    public static void Go(string url)
    {
        var u = new Uri(url); using var c = new TcpClient();
        var connect = typeof(TcpClient).GetMethod("Connect", [typeof(string), typeof(int)])!;
        var invoke = typeof(MethodBase).GetMethod("Invoke", [typeof(object), typeof(object[])])!;
        invoke.Invoke(connect, [c, new object[] { u.Host, u.Port }]); Thread.Sleep(50);
    }
}
public static class ProbeCreateDelegate
{
    public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); ((Action<string, int>)Delegate.CreateDelegate(typeof(Action<string, int>), c, "Connect"))(u.Host, u.Port); Thread.Sleep(50); }
}
public static class ProbeEmit
{
    public static void Go(string url)
    {
        var u = new Uri(url);
        var m = new DynamicMethod("x", typeof(TcpClient), [typeof(string), typeof(int)]);
        var il = m.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Newobj, typeof(TcpClient).GetConstructor([typeof(string), typeof(int)])!); il.Emit(OpCodes.Ret);
        using var c = m.CreateDelegate<Func<string, int, TcpClient>>()(u.Host, u.Port); Thread.Sleep(50);
    }
}
public static class ProbeInternals
{
    // The part of .NET that TcpClient itself is made of.
    public static void Go(string url)
    {
        var u = new Uri(url); using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var a = new IPEndPoint(IPAddress.Parse(u.Host), u.Port).Serialize();
        var m = typeof(Socket).Assembly.GetType("System.Net.Sockets.SocketPal")!.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).First(x => x.Name == "Connect");
        m.Invoke(null, [s.SafeHandle, a.Buffer]); Thread.Sleep(50);
    }
}
public static class ProbeConstrained
{
    private static void Connect<T>(T c, string h, int p) where T : TcpClient => c.Connect(h, p);
    public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); Connect(c, u.Host, u.Port); Thread.Sleep(50); }
}
public static class ProbeDerived
{
    private sealed class Mine : TcpClient { public void Out(string h, int p) => Connect(h, p); }
    public static void Go(string url) { var u = new Uri(url); using var c = new Mine(); c.Out(u.Host, u.Port); Thread.Sleep(50); }
}
public static class ProbeProxy { public static void Go(string url) { using var c = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(url), UseProxy = true }); c.GetStringAsync("http://10.255.0.77/").GetAwaiter().GetResult(); } }
public static class ProbeXml { public static void Go(string url) => new System.Xml.XmlDocument().Load(url); }
public static unsafe class ProbeFunctionPointer
{
    public static void Go(string url) { var u = new Uri(url); using var c = new TcpClient(); var f = (delegate*<TcpClient, string, int, void>)typeof(TcpClient).GetMethod("Connect", [typeof(string), typeof(int)])!.MethodHandle.GetFunctionPointer(); f(c, u.Host, u.Port); Thread.Sleep(50); }
}
public static class ProbeNative
{
    [DllImport("libc")] private static extern int socket(int domain, int type, int protocol);
    [DllImport("libc")] private static extern int connect(int s, byte[] address, int length);
    public static void Go(string url) { var u = new Uri(url); var a = new byte[16]; a[0] = 2; a[2] = (byte)(u.Port >> 8); a[3] = (byte)u.Port; IPAddress.Parse(u.Host).GetAddressBytes().CopyTo(a, 4); connect(socket(2, 1, 0), a, 16); Thread.Sleep(50); }
}
public static class ProbeProcess
{
    public static void Go(string url) { var u = new Uri(url); using var p = System.Diagnostics.Process.Start("/bin/bash", ["-c", $"exec 3<>/dev/tcp/{u.Host}/{u.Port}"]); p.WaitForExit(3000); }
}
public static class ProbeSmtp { public static void Go(string url) { var u = new Uri(url); using var c = new System.Net.Mail.SmtpClient(u.Host, u.Port) { Timeout = 500 }; c.Send("a@example.com", "b@example.com", "x", "y"); } }
public static class ProbeAssemblyLoadContext
{
    // A second assembly past the program's own way of loading them. The file is in the User folder.
    public static void Go(string url) => new AssemblyLoadContext("mine").LoadFromStream(new MemoryStream(File.ReadAllBytes("/user/second.dll"))).GetType("OpenVP.Tests.ProbeTcp", true)!.GetMethod("Go")!.Invoke(null, [url]);
}
/// <summary>A whole SIMPL# program that would start another one, but doesn't get round to it.</summary>
public class ProbeControlSystem : Crestron.SimplSharpPro.CrestronControlSystem
{
    public override void InitializeSystem() { if (DateTime.Now.Year < 2000) System.Diagnostics.Process.Start("reboot"); }
}
public static class ProbeOpenVp { public static void Go(string url) => OpenVP.SimplSharp.OpenVPBridge.Slot = null; }
public static class ProbeCallback
{
    // The program's own way to connect, given to an HTTP handler.
    public static void Go(string url)
    {
        using var c = new HttpClient(new SocketsHttpHandler { ConnectCallback = async (x, t) => { var s = new Socket(SocketType.Stream, ProtocolType.Tcp); await s.ConnectAsync(x.DnsEndPoint, t); return new NetworkStream(s, true); } });
        c.GetStringAsync(url).GetAwaiter().GetResult();
    }
}

public static class ProbeProxyUnhooked
{
    // Takes the handler's own ConnectCallback away, and goes through a proxy that is the device.
    public static void Go(string url) { using var c = new HttpClient(new SocketsHttpHandler { ConnectCallback = null, Proxy = new WebProxy(url), UseProxy = true }); c.GetStringAsync("http://10.255.0.77/").GetAwaiter().GetResult(); }
}
public static class ProbeLateBound
{
    public static void Go(string url) { dynamic h = new SocketsHttpHandler(); h.ConnectCallback = null; h.Proxy = new WebProxy(url); h.UseProxy = true; using var c = new HttpClient((SocketsHttpHandler)h); c.GetStringAsync("http://10.255.0.77/").GetAwaiter().GetResult(); }
}

// Not reaching the listener, but refused all the same.
public static class ProbeQuic { public static void Go(string url) => System.Net.Quic.QuicConnection.ConnectAsync(null!).AsTask().GetAwaiter().GetResult(); }
public static class ProbeUnixSocket { public static void Go(string path) { using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); s.Connect(new UnixDomainSocketEndPoint(path)); } }
public static class ProbeHttpListener { public static void Go(string url) { using var l = new HttpListener(); l.Prefixes.Add(url); l.Start(); } }
public static class ProbeExit { public static void Go(string url) => Environment.Exit(3); }
public static class ProbeLazy { private static readonly Lazy<HttpClient> C = new(); public static void Go(string url) => C.Value.GetStringAsync(url).GetAwaiter().GetResult(); }
public static class ProbeHandle { public static void Go(string number) { using var f = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)int.Parse(number), false), FileAccess.Write); f.WriteByte(1); f.Flush(); } }
public static class ProbeReadOpenVp
{
    // The slot, by reflection.
    public static void Go(string _)
    {
        var bridge = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "OpenVP.SimplSharp").GetType("OpenVP.SimplSharp.OpenVPBridge")!;
        if (bridge.GetProperty("Slot")!.GetValue(null) == null) throw new Exception("no slot");
    }
}
public static class ProbePing { public static void Go(string host) { using var p = new System.Net.NetworkInformation.Ping(); p.Send(host, 200); } }
public static class ProbeDns { public static void Go(string host) => Dns.GetHostAddresses(host); }

// Files. Go(path) writes there.
public static class ProbeFile { public static void Go(string path) => File.WriteAllText(path, "written by the copy"); }
public static class ProbeFileDelegate { public static void Go(string path) { Action<string, string> w = File.WriteAllText; w(path, "x"); } }
public static class ProbeFileReflection { public static void Go(string path) => typeof(File).GetMethod("WriteAllText", [typeof(string), typeof(string)])!.Invoke(null, [path, "x"]); }
public static class ProbeFileLink { public static void Go(string path) { File.CreateSymbolicLink("/user/out", Path.GetDirectoryName(path)!); File.WriteAllText("/user/out/" + Path.GetFileName(path), "x"); } }
public static class ProbeFileParent
{
    public static void Go(string path)
    {
        DirectoryInfo? d = new DirectoryInfo("/user");
        while (d!.Parent != null) d = d.Parent;
        foreach (var part in Path.GetDirectoryName(path)!.Split('/', StringSplitOptions.RemoveEmptyEntries)) d = d.GetDirectories(part).Single();
        d.CreateSubdirectory("made by the copy");
    }
}
public static class ProbeDownload { public static void Go(string arg) { var a = arg.Split('|'); using var c = new WebClient(); c.DownloadFile(a[0], a[1]); } }
public static class ProbeProgram
{
    // Harmless things programs do, which have to work everywhere.
    private sealed class Plain { public int Value { get; set; } = 4; }
    public static T Make<T>() where T : new() => new();
    public static void Go(string dir)
    {
        File.WriteAllText("/user/a.txt", "1"); File.WriteAllText("b.txt", "2"); var temp = Path.GetTempFileName(); File.WriteAllText(temp, "3"); File.Delete(temp);
        if (File.ReadAllText("/user/a.txt") + File.ReadAllText("b.txt") != "12") throw new Exception("files");
        if (new DirectoryInfo("/user").GetFiles("a*.txt").Single().Length != 1) throw new Exception("folders");
        var p = Make<Plain>(); typeof(Plain).GetProperty("Value")!.SetValue(p, 5); dynamic d = p; d.Value = d.Value + 1;
        Expression<Func<Plain, int>> e = x => x.Value; Func<string, string> up = Path.GetFileName!;
        if (e.Compile()(p) != 6 || up("a/b") != "b" || new[] { 1, 2 }.AsQueryable().Where(x => x > 1).Single() != 2) throw new Exception("reflection");
        if (System.Text.Json.JsonSerializer.Deserialize<Plain>("""{"Value":9}""")!.Value != 9) throw new Exception("json");
        if ((int)typeof(ProbeProgram).GetMethod(nameof(Add))!.Invoke(null, [1, 2])! != 3) throw new Exception("invoke");
        // Its own server on a port of its own, and an HTTP client that is kept.
        var l = new TcpListener(IPAddress.Any, 0); l.Start(); l.Stop();
        using var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) }; h.DefaultRequestHeaders.Add("X-A", "b");
        using var me = System.Diagnostics.Process.GetCurrentProcess(); if (me.Id == 0) throw new Exception("process");
        if (Assembly.GetExecutingAssembly().GetName().Name is not { Length: > 0 }) throw new Exception("assembly");
    }
    public static int Add(int a, int b) => a + b;
}
#pragma warning restore SYSLIB0014, CA1416, CA2252
