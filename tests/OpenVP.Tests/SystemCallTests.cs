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
            Directory.CreateDirectory(Path.Combine(Slot.Directory, "app")); // where the program is unpacked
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
        Assert.Equal("/user/probe/a.txt", listed.Single(), "Directory.GetFiles of a processor path lists processor paths, as on the processor");
        Assert.True(p.Call("Exists", listed[0]) is true, "and those paths open");
        // .NET on Linux joins the folder as given and the name with '/': programs written for that strip the '/' and compare.
        Assert.Equal("\\user\\probe\\/a.txt", ((string[])p.Call("List", "\\user\\probe\\")!).Single(), "backslash folder, as given");
        Assert.Equal("/user/probe/a.txt", ((string[])p.Call("ListLinq", "/user/probe")!).Single(), "Directory.EnumerateFiles too");
    }

    [Test]
    public static void Relative_paths_and_the_current_directory_are_the_programs_folder()
    {
        using var p = new Probe();
        Assert.Equal("/simpl/app01", p.Call("CurrentDirectory") as string, "Directory.GetCurrentDirectory is the program's folder, \\simpl\\appNN");
        Assert.Equal("cfg", p.Call("WriteRelative", "settings.txt", "cfg") as string, "a relative path and GetCurrentDirectory()+name agree");
        Assert.True(File.Exists(Path.Combine(p.Slot.Directory, "app", "settings.txt")), "and the file is in the slot's app folder");
        Assert.True(p.Call("Exists", "/simpl/app01/settings.txt") is true, "\\simpl\\app01 opens the same folder");
        Assert.True(p.Call("Exists", "/simpl/app02/settings.txt") is false, "another program's folder is not this slot's");
    }

    [Test]
    public static void Assemblies_a_program_loads_itself_go_into_the_slot()
    {
        var programDir = Paths.TempData();
        var probe = Path.Combine(programDir, "SystemCallsProbe.dll");
        File.Copy(ProbeDll, probe);
        var slot = new SlotLoadContext(1, programDir, Path.GetDirectoryName(typeof(OpenVP.SimplSharp.Interop.SystemCalls).Assembly.Location)!);
        try
        {
            var type = slot.LoadWithSymbols(probe).GetType("SystemCallsProbe.Probe", throwOnError: true)!;
            var load = type.GetMethod("LoadPlugin")!;
            var bytes = File.ReadAllBytes(ProbeDll);
            var a = (Type)load.Invoke(null, [bytes, "SystemCallsProbe.Probe"])!;
            var b = (Type)load.Invoke(null, [bytes, "SystemCallsProbe.Probe"])!;
            var ctx = AssemblyLoadContext.GetLoadContext(a.Assembly)!;
            Assert.Equal("openvp-slot01-loaded", ctx.Name, "Assembly.Load(bytes) loads into a context that belongs to the slot");
            Assert.True(a != b && a != type, "each load is its own copy, as on .NET Framework");
            Assert.True(slot.Rewritten.Count(r => r.Assembly.StartsWith("SystemCallsProbe")) >= 2, "its plain .NET calls are rewritten like the program's");
            var shim = a.GetMethod("CurrentDirectory")!.MethodHandle; // binds its references through the slot
            Assert.True(shim.Value != IntPtr.Zero, "the loaded copy resolves its references");
        }
        finally { slot.Unload(); }
    }

    [Test]
    public static void The_runtime_copy_of_a_framework_package_wins_over_the_programs()
    {
        Assert.True(SlotLoadContext.RuntimeCovers(new AssemblyName("System.Memory, Version=4.0.1.2")), "an old System.Memory a program ships gives way to .NET 8's");
        Assert.True(SlotLoadContext.RuntimeCovers(new AssemblyName("System.Text.Json, Version=8.0.0.0")), "System.Text.Json at the runtime's version");
        Assert.True(!SlotLoadContext.RuntimeCovers(new AssemblyName("System.Text.Json, Version=99.0.0.0")), "a newer one than the runtime's comes from the program");
        Assert.True(!SlotLoadContext.RuntimeCovers(new AssemblyName("Newtonsoft.Json, Version=13.0.0.0")), "a library .NET doesn't include comes from the program");
    }

    sealed class CpzLoader : IProgramLoader
    {
        public readonly List<string> Loads = new();
        public bool CanLoad(string path) => path.EndsWith(".cpz", StringComparison.OrdinalIgnoreCase);
        public IProgramRuntime Load(string path, ProgramSlot slot) { lock (Loads) Loads.Add(path); return new NullRuntime(); }
    }

    sealed class NullRuntime : IProgramRuntime
    {
        public string Kind => "test";
        public string ProgramName => "test";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Array.Empty<SignalInfo>();
        public bool TrySetSignal(string name, object value) => false;
    }

    [Test]
    public static void A_program_can_update_itself_with_PROGLOAD()
    {
        using var proc = new Processor(Paths.TempData());
        var loader = new CpzLoader();
        proc.AddLoader(loader);
        var s = proc.Slot(1);
        var app = Path.Combine(s.Directory, "app");
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, "Updated.cpz"), "new program");

        // What CrestronConsole.SendControlSystemCommand("PROGLOAD -P:1") does: the reload waits for the call to return.
        var reply = s.RunProcessorCommand("PROGLOAD -P:1");
        Assert.True(reply.Contains("accepted"), "the command is accepted at once: " + reply);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until) { lock (loader.Loads) if (loader.Loads.Count > 0) break; Thread.Sleep(50); }
        Assert.Equal("Updated.cpz", Path.GetFileName(loader.Loads.Single()), "the .cpz dropped in \\simpl\\app01 is loaded");
        Assert.True(!File.Exists(Path.Combine(app, "Updated.cpz")), "and moved out of the program's folder");
        Assert.True(File.Exists(Path.Combine(proc.DataDirectory, "uploads", "slot01", "Updated.cpz")), "into the slot's uploads, so a restart loads it again");
        Assert.True(s.RunProcessorCommand("ver").Length > 0, "other commands answer straight away");
    }

    [Test]
    public static void Newtonsoft_stand_in_follows_a_contract_resolver()
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(OpenVP.SimplSharp.Interop.SystemCalls).Assembly.Location)!, "SimplSharpNewtonsoft.dll");
        var asm = Assembly.LoadFrom(path);
        var convert = asm.GetType("Newtonsoft.Json.JsonConvert", true)!;
        var settingsType = asm.GetType("Newtonsoft.Json.JsonSerializerSettings", true)!;
        var settings = Activator.CreateInstance(settingsType)!;
        settingsType.GetProperty("ContractResolver")!.SetValue(settings, Activator.CreateInstance(asm.GetType("Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver", true)!));
        var serialize = convert.GetMethods().Single(m => m.Name == "SerializeObject" && m.GetParameters().Select(x => x.ParameterType).SequenceEqual([typeof(object), settingsType]));
        var json = (string)serialize.Invoke(null, [new { Results = new[] { new { Id = "r1", URLPath = "x" } }, Map = new Dictionary<string, int> { ["KeyOne"] = 1 } }, settings])!;
        Assert.Equal("""{"results":[{"id":"r1","urlPath":"x"}],"map":{"keyOne":1}}""", json, "camelCase names and dictionary keys, as Newtonsoft writes them");

        var deserialize = convert.GetMethods().Single(m => m.Name == "DeserializeObject" && !m.IsGenericMethod && m.GetParameters().Select(x => x.ParameterType).SequenceEqual([typeof(string), typeof(Type), settingsType]));
        var back = (Probe2)deserialize.Invoke(null, ["""{"someValue":7}""", typeof(Probe2), settings])!;
        Assert.Equal(7, back.SomeValue, "and reads camelCase back");
    }

    public sealed class Probe2 { public int SomeValue { get; set; } }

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
