using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Crestron.SimplSharpPro;
using OpenVP.Core;
using OpenVP.SimplSharp;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>
/// Programs that use plain .NET instead of Crestron's wrappers (SystemCallRewriter), and the compatibility check that compares
/// exact signatures, every assembly in the program folder and .NET Framework calls against .NET 8 (CompatScanner).
/// </summary>
public static class SystemCallTests
{
    private static string ProbeDll =>
        Directory.GetFiles(Path.Combine(Paths.RepoRoot, "samples", "SystemCallsProbe", "bin"), "SystemCallsProbe.dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).First();

    /// <summary>The probe library, rewritten as a program would be, in its own load context, running as slot 1.</summary>
    private sealed class Probe : IDisposable
    {
        public readonly Processor Proc = new(Paths.TempData());
        public ProgramSlot Slot => Proc.Slot(1);
        public readonly int Calls;
        private readonly Type _probe;

        public Probe()
        {
            OpenVPBridge.Slot = Slot;
            SlotFiles.EnsureRoots(Slot.Directory); // as loading a program does
            var dll = File.ReadAllBytes(ProbeDll);
            var pdbPath = Path.ChangeExtension(ProbeDll, ".pdb");
            var pdb = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;
            Assert.True(SystemCallRewriter.TryRewrite(dll, pdb, out var newDll, out var newPdb, out Calls), "the probe's file and network calls are rewritten");
            var alc = new AssemblyLoadContext("probe-" + Guid.NewGuid().ToString("N"), isCollectible: true);
            var asm = newPdb != null ? alc.LoadFromStream(new MemoryStream(newDll!), new MemoryStream(newPdb)) : alc.LoadFromStream(new MemoryStream(newDll!));
            _probe = asm.GetType("SystemCallsProbe.Probe", throwOnError: true)!;
        }

        public object? Call(string method, params object[] args)
        {
            try { return _probe.GetMethod(method)!.Invoke(null, args); }
            catch (TargetInvocationException e) when (e.InnerException != null) { throw e.InnerException; }
        }

        public void Dispose() { OpenVPBridge.Slot = null; Proc.Dispose(); }
    }

    [Test]
    public static void Processor_paths_in_plain_dotnet_calls_open_the_slot_folders()
    {
        using var p = new Probe();
        Assert.True(p.Calls > 0, "calls were rewritten");
        Assert.Equal("hello", p.Call("WriteThenRead", "hello") as string, "File.WriteAllText then StreamReader, /user and \\USER");
        Assert.True(File.Exists(Path.Combine(p.Slot.Directory, "user", "probe", "a.txt")), "the file is in the slot's user folder");
        Assert.Equal("Boardroom", p.Call("XmlRoundTrip") as string, "XDocument.Save and Load with /nvram");
        Assert.True(File.Exists(Path.Combine(p.Slot.Directory, "nvram", "room.xml")), "the XML is in the slot's NVRAM folder");
        Assert.Equal("copied", p.Call("FileInfoCopy") as string, "FileInfo.CopyTo: the instance's path and the destination");
        Assert.True(File.Exists(Path.Combine(p.Slot.Directory, "user", "dst.txt")), "the copy is in the slot's user folder");

        var host = Path.Combine(Paths.TempData(), "host.txt");
        File.WriteAllText(host, "x");
        Assert.True(p.Call("Exists", host) is true, "a host path is left alone");
        var listed = (string[])p.Call("List", "/user/probe")!;
        Assert.True(listed.Length == 1 && listed[0].EndsWith("a.txt") && File.Exists(listed[0]), "Directory.GetFiles returns paths that open");
    }

    [Test]
    public static void Plain_dotnet_connections_follow_network_redirects()
    {
        using var p = new Probe();
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var tcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                using var c = await tcp.AcceptTcpClientAsync();
                var s = c.GetStream();
                if (i == 3)
                {
                    var buf = new byte[1024];
                    await s.ReadAsync(buf);
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
                }
                else await s.WriteAsync(Encoding.ASCII.GetBytes("hello"));
            }
        });
        p.Slot.Io.Redirects.Add(new RedirectEntry { From = "10.255.0.7:4999", To = "127.0.0.1:" + tcpPort, Proto = "tcp" });
        p.Slot.Io.Redirects.Add(new RedirectEntry { From = "10.255.0.9:80", To = "127.0.0.1:" + tcpPort, Proto = "tcp" });

        Assert.Equal("hello", p.Call("TcpHello", "10.255.0.7", 4999) as string, "TcpClient.Connect(host, port)");
        Assert.Equal("hello", p.Call("TcpCtorHello", "10.255.0.7", 4999) as string, "new TcpClient(host, port)");
        Assert.Equal("hello", p.Call("SocketHello", "10.255.0.7", 4999) as string, "Socket.Connect(IPEndPoint)");
        Assert.Equal("ok", p.Call("HttpGet", "http://10.255.0.9/status") as string, "HttpClient.GetStringAsync(url)");
        Assert.True(server.Wait(5000), "the listener served every connection");

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var udpPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        p.Slot.Io.Redirects.Add(new RedirectEntry { From = "10.255.0.8:5000", To = "127.0.0.1:" + udpPort, Proto = "udp" });
        p.Call("UdpSend", "10.255.0.8", 5000, "PWR ON");
        var got = udp.ReceiveAsync().Wait(5000) ? "received" : "nothing";
        Assert.Equal("received", got, "UdpClient.Send(bytes, length, host, port) goes to the redirect");
        Assert.True(p.Proc.RecentLog(1).Any(l => l.Message.Contains("Network redirect: 10.255.0.7:4999")), "the redirect is logged as for Crestron's sockets");
    }

    [Test]
    public static void Compat_check_compares_exact_signatures()
    {
        var comPort = typeof(ComPort);
        Assert.True(CompatScanner.HasMethod(comPort, "add_SerialDataReceived", ["Crestron.SimplSharpPro.ComPortDataReceivedEvent"], "void", true, 0), "the event with its real delegate type");
        Assert.True(!CompatScanner.HasMethod(comPort, "add_SerialDataReceived", ["Crestron.SimplSharpPro.ComPortDataReceivedEventHandler"], "void", true, 0), "the same event name with another delegate type doesn't bind");
        Assert.True(!CompatScanner.HasMethod(typeof(GenericBase), "get_RegistrationFailureReason", [], "Crestron.SimplSharpPro.eDeviceRegistrationUnRegistrationResponse", true, 0), "a property of another type doesn't bind");
        Assert.True(CompatScanner.HasMethod(typeof(GenericBase), "get_RegistrationFailureReason", [], "Crestron.SimplSharpPro.eDeviceRegistrationUnRegistrationFailureReason", true, 0), "the property with its real type");
        Assert.True(!CompatScanner.HasMethod(comPort, "add_SerialDataReceived", ["Crestron.SimplSharpPro.ComPortDataReceivedEvent"], "void", false, 0), "static and instance differ");
        Assert.True(CompatScanner.HasMethod(typeof(List<>), "get_Item", ["int"], "!0"), "generic members are spelled with !0");
        Assert.True(CompatScanner.HasMethod(typeof(EqualityComparer<>), "get_Default", [], "System.Collections.Generic.EqualityComparer`1<!0>"), "a generic type over its own parameters");

        // The text a report lists can be checked again later (docs/unsupported.md rows drop out once supported).
        Assert.True(CompatScanner.IsMemberSupported(comPort, "Crestron.SimplSharpPro.ComPort.add_SerialDataReceived(Crestron.SimplSharpPro.ComPortDataReceivedEvent) : void"), "a report line, parsed back");
        Assert.True(!CompatScanner.IsMemberSupported(comPort, "Crestron.SimplSharpPro.ComPort.add_SerialDataReceived(System.EventHandler) : void"), "a report line that doesn't bind");
        Assert.True(CompatScanner.IsMemberSupported(comPort, "Crestron.SimplSharpPro.ComPort.SetComPortSpec(8 arguments)"), "the older argument-count form still works");
        Assert.Equal("Crestron.SimplSharpPro.ComPort", CompatReport.OwnerOf("Crestron.SimplSharpPro.ComPort.SetComPortSpec(Crestron.SimplSharpPro.ComPort+eComBaudRates, bool) : int"), "the owner of a listed member");
    }

    [Test]
    public static void Compat_check_reports_dotnet_framework_apis_missing_from_dotnet_8()
    {
        var shim = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "OpenVP.SimplSharp.dll"));
        var report = CompatScanner.Scan(ProbeDll, shim);
        Assert.True(report.MissingDotNet.Any(m => m.StartsWith("System.Runtime.Remoting.RemotingConfiguration")), "Remoting isn't in .NET 8:\n" + report);
        Assert.True(report.MissingAssemblies.Any(a => a.StartsWith("System.ServiceModel")), "WCF isn't in .NET 8:\n" + report);
        Assert.Equal(1, report.MissingDotNet.Count, "nothing else is flagged (files, sockets, HttpClient, XDocument all exist):\n" + report);
        Assert.True(ShimSupport.IsSupported(shim, ".NET API", "System.Collections.Generic.List`1 (System.Collections)"), "a .NET type that exists");
        Assert.True(!ShimSupport.IsSupported(shim, ".NET API", "System.Runtime.Remoting.RemotingConfiguration (mscorlib)"), "one that doesn't");
    }
}
