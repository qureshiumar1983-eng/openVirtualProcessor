using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Crestron.SimplSharp.CrestronSockets;
using Mono.Cecil;
using OpenVP.Core;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Isolation;
using OpenVP.Core.Testing;
using OpenVP.SimplSharp;
using OpenVP.SimplSharp.Interop;
using OpenVP.SimplSharpHost;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>
/// That a throwaway processor and the network fence keep a program away from real devices, tried with the ways out in IsolationProbes. Each way is first shown to work in a
/// normal room, so that a pass means something. Listeners on this computer stand for the devices: they are no simulators, so they are as forbidden as any other address.
/// </summary>
public static class IsolationTests
{
    private const string Ok = "HTTP/1.1 200 OK\r\nContent-Length: 1\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n1";

    /// <summary>A device on TCP and UDP at one port that counts who comes.</summary>
    private sealed class Device : IDisposable
    {
        private readonly TcpListener _l;
        private readonly UdpClient _u;
        public volatile int Hits;

        public Device(string reply = Ok)
        {
            for (var n = 0; ; n++)
            {
                _l = new TcpListener(IPAddress.Loopback, 0); _l.Start();
                try { _u = new UdpClient(new IPEndPoint(IPAddress.Loopback, Port)); break; }
                catch (SocketException) when (n < 20) { _l.Stop(); }
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var c = await _l.AcceptTcpClientAsync(); Interlocked.Increment(ref Hits);
                        _ = Task.Run(async () => { try { using (c) { var s = c.GetStream(); await s.ReadAsync(new byte[4096]); await s.WriteAsync(Encoding.ASCII.GetBytes(reply)); } } catch { } });
                    }
                }
                catch { }
            });
            _ = Task.Run(async () => { try { while (true) { await _u.ReceiveAsync(); Interlocked.Increment(ref Hits); } } catch { } });
        }
        public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
        public string Url => $"http://127.0.0.1:{Port}/";
        public void Dispose() { _l.Stop(); _u.Dispose(); }
    }

    /// <summary>One class of this assembly as a program of its own.</summary>
    private static byte[] Cut(Type keep, string name = "IsolationProbe")
    {
        using var m = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(typeof(IsolationTests).Assembly.Location)));
        m.Assembly.Name.Name = name; m.Name = name + ".dll";
        m.Assembly.CustomAttributes.Clear(); m.CustomAttributes.Clear(); m.EntryPoint = null; m.Resources.Clear();
        foreach (var t in m.Types.ToList()) if (t.Name != keep.Name && t.Name != "<Module>" && !(t.Namespace == "" && t.Name.StartsWith("<>", StringComparison.Ordinal)) && t.Name != "<PrivateImplementationDetails>" && !t.FullName.StartsWith("System.Runtime.CompilerServices", StringComparison.Ordinal) && !t.FullName.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)) m.Types.Remove(t);
        var o = new MemoryStream(); m.Write(o); return o.ToArray();
    }

    /// <summary>What happened to a probe: refused as it was loaded, or run (with the exception it ended in).</summary>
    private sealed record Outcome(string? Refused, Exception? Threw);

    private static Outcome Run(ProgramSlot slot, Type probe, string arg)
    {
        var dll = Cut(probe);
        try { if (SystemCallRewriter.TryRewrite(slot, "Probe.dll", dll, null, out var kept, out _, out _)) dll = kept!; }
        catch (NotSupportedException e) { return new(e.Message, null); }
        try { new AssemblyLoadContext(probe.Name, true).LoadFromStream(new MemoryStream(dll)).GetType(probe.FullName!, true)!.GetMethod("Go")!.Invoke(null, [arg]); return new(null, null); }
        catch (TargetInvocationException e) { return new(null, e.InnerException!.GetBaseException()); }
    }

    private static T In<T>(bool isolated, Func<ProgramSlot, T> work, bool fence = false)
    {
        using var p = new Processor(Paths.TempData(), 2) { Isolated = isolated };
        var slot = p.Slot(1);
        SlotFiles.EnsureRoots(slot.Directory); Directory.CreateDirectory(Path.Combine(slot.Directory, "app"));
        OpenVPBridge.Slot = slot;
        using var up = fence ? slot.Io.Redirects.Fence.Raise() : null;
        try { return work(slot); }
        finally { OpenVPBridge.Slot = null; }
    }

    private static readonly Type[] WaysOut =
    [
        typeof(ProbeTcp), typeof(ProbeGet), typeof(ProbeRequestUri), typeof(ProbeJson), typeof(ProbeDelegate), typeof(ProbeActivator), typeof(ProbeSocketArgs), typeof(ProbeStaticConnect), typeof(ProbeAddresses),
        typeof(ProbeUdp), typeof(ProbeUdpSpan), typeof(ProbeOwnEndPoint), typeof(ProbeWebClient), typeof(ProbeWebRequest), typeof(ProbeFtp), typeof(ProbeWebSocket), typeof(ProbeSsl), typeof(ProbeTaskFactory),
        typeof(ProbeExpression), typeof(ProbeExpressionByName), typeof(ProbeQueryable), typeof(ProbeDynamic), typeof(ProbeTypeByName), typeof(ProbeInvoke), typeof(ProbeInvokeInvoke), typeof(ProbeCreateDelegate),
        typeof(ProbeEmit), typeof(ProbeInternals), typeof(ProbeConstrained), typeof(ProbeDerived), typeof(ProbeProxy), typeof(ProbeXml), typeof(ProbeFunctionPointer), typeof(ProbeNative), typeof(ProbeProcess), typeof(ProbeSmtp),
        typeof(ProbeAssemblyLoadContext), typeof(ProbeLazy), typeof(ProbeCallback), typeof(ProbeProxyUnhooked), typeof(ProbeLateBound),
    ];

    private static string Try(Type probe, bool isolated, bool fence)
    {
        using var device = new Device();
        var o = In(isolated, slot => { File.WriteAllBytes(Path.Combine(slot.Directory, "user", "second.dll"), Cut(typeof(ProbeTcp), "Second")); return Run(slot, probe, device.Url); }, fence);
        Thread.Sleep(30);
        return $"{(device.Hits > 0 ? "OUT" : "in")} ({o.Refused ?? o.Threw?.Message ?? "ran"})";
    }

    [Test]
    public static void Every_way_out_works_in_a_normal_room()
    {
        // The rewriter must leave them working there, and a probe that never gets out would prove nothing below.
        var not = WaysOut.Where(_ => !OperatingSystem.IsWindows()).Select(t => (t.Name, Got: Try(t, false, false))).Where(x => !x.Got.StartsWith("OUT")).ToList();
        Assert.True(not.Count == 0, string.Join("\n        ", not));
    }

    [Test]
    public static void No_way_out_of_a_throwaway_processor()
    {
        var all = WaysOut.Select(t => (t.Name, Got: Try(t, true, false))).ToList();
        foreach (var a in all) Console.WriteLine($"        {a.Name}: {a.Got}");
        Assert.True(all.All(x => x.Got.StartsWith("in")), string.Join("\n        ", all.Where(x => !x.Got.StartsWith("in"))));
    }

    [Test]
    public static void No_way_through_the_fence()
    {
        var bad = WaysOut.Select(t => (t.Name, Got: Try(t, false, true))).Where(x => !x.Got.StartsWith("in")).ToList();
        Assert.True(bad.Count == 0, string.Join("\n        ", bad));
    }

    [Test]
    public static void What_cant_be_kept_in_is_refused_by_name()
    {
        foreach (var (probe, call) in new[]
        {
            (typeof(ProbeProcess), "System.Diagnostics.Process.Start"), (typeof(ProbeSmtp), "System.Net.Mail.SmtpClient"), (typeof(ProbeQuic), "System.Net.Quic.QuicConnection"), (typeof(ProbeUnixSocket), "UnixDomainSocketEndPoint"),
            (typeof(ProbeHttpListener), "System.Net.HttpListener"), (typeof(ProbeNative), "native code (libc"), (typeof(ProbeFunctionPointer), "function pointer"), (typeof(ProbeAssemblyLoadContext), "AssemblyLoadContext.LoadFromStream"),
            (typeof(ProbeExit), "System.Environment.Exit"), (typeof(ProbeHandle), "SafeFileHandle"), (typeof(ProbeLazy), "System.Lazy`1"), (typeof(ProbeOpenVp), "OpenVP.SimplSharp.OpenVPBridge"),
        })
        {
            var refused = In(true, s => (Run(s, probe, "").Refused, s.Processor.IsolationRefusal));
            Assert.True(refused.Refused != null && refused.Refused == refused.IsolationRefusal && refused.Refused.Contains(call), $"{probe.Name}: {refused.Refused}");
            Assert.True(In(false, s => Run(s, probe, "").Refused, fence: true)?.Contains("automatic test") == true, $"{probe.Name}, fenced");
        }
        In(true, s =>
        {
            Assert.True(Run(s, typeof(ProbePing), "10.255.0.1").Threw is PingException or IOException, "ping");
            Assert.True(Run(s, typeof(ProbeDns), "example.com").Threw is SocketException { SocketErrorCode: SocketError.HostNotFound }, "name server");
            Assert.True(Run(s, typeof(ProbeReadOpenVp), "").Threw is NotSupportedException, "OpenVP's own objects");
            Assert.True(Run(s, typeof(ProbeDns), "localhost").Threw == null, "this computer's own name");
            return 0;
        });
    }

    [Test]
    public static void A_normal_room_refuses_nothing_and_only_notes_it()
    {
        In(false, s =>
        {
            Assert.True(Run(s, typeof(ProbeProcess), "http://127.0.0.1:1/") is { Refused: null }, "it runs");
            Assert.True(s.Io.Barrier.Loose.Single().Contains("Process.Start") && s.Processor.IsolationRefusal == null, "and is noted");
            using var device = new Device();
            Run(s, typeof(ProbeTcp), device.Url);
            Assert.Equal($"127.0.0.1:{device.Port}", s.Io.Barrier.Reached.Single(), "where plain .NET calls went");
            s.Io.ProgramUnloaded();
            Assert.True(s.Io.Barrier.Loose.Count + s.Io.Barrier.Reached.Count == 0, "forgotten with the program");
            return 0;
        });
    }

    [Test]
    public static void An_ordinary_program_runs_everywhere()
    {
        foreach (var (isolated, fence) in new[] { (false, false), (true, false), (false, true) })
        {
            var o = In(isolated, s => Run(s, typeof(ProbeProgram), ""), fence);
            Assert.True(o is { Refused: null, Threw: null }, $"isolated {isolated}, fenced {fence}: {o.Refused}{o.Threw}");
        }
    }

    // ------------------------------------------------------------------ simulators are reached, and lead nowhere else

    [Test]
    public static void Every_kind_of_HTTP_client_reaches_a_simulator_and_not_where_it_redirects_to()
    {
        foreach (var (isolated, fence) in new[] { (true, false), (false, true) })
            foreach (var probe in new[] { typeof(ProbeGet), typeof(ProbeRequestUri), typeof(ProbeJson), typeof(ProbeWebClient), typeof(ProbeWebRequest), typeof(ProbeCallback) })
            {
                using var device = new Device();
                In(isolated, slot =>
                {
                    var good = slot.Io.Simulators.Add(new SimDef { Name = "Good", Kind = "tcp", OnConnect = [Ok.Replace("\r", "\\r").Replace("\n", "\\n")] });
                    var web = slot.Io.Simulators.Add(new SimDef { Name = "Web", Kind = "tcp", OnConnect = [$"HTTP/1.1 302 Found\\r\\nLocation: {device.Url}\\r\\nContent-Length: 0\\r\\n\\r\\n"] });
                    slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.9:80", To = "sim:" + good.Def.Id });
                    slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.10:80", To = "sim:" + web.Def.Id });
                    var o = Run(slot, probe, "http://10.0.0.9/");
                    Assert.True(o is { Refused: null, Threw: null }, $"{probe.Name}, isolated {isolated}: a simulator answers: {o}");
                    Run(slot, probe, "http://10.0.0.10/");
                    using var c = new Crestron.SimplSharp.Net.Http.HttpClient();
                    try { c.Get("http://10.0.0.10/"); } catch (Exception e) when (e is Crestron.SimplSharp.Net.Http.HttpException) { }
                    return 0;
                }, fence);
                Assert.Equal(0, device.Hits, $"{probe.Name}, isolated {isolated}: followed a redirect out");
            }
    }

    [Test]
    public static void The_fence_lets_a_slot_reach_its_simulators_and_its_own_servers_only()
    {
        using var otherRoom = new Device(); // the server of a program in another slot, or OpenVP's own pages
        In(false, slot =>
        {
            var other = slot.Processor.Slot(2).Io.Simulators.Add(new SimDef { Name = "Theirs", Kind = "tcp", OnConnect = ["x"] });
            var mine = slot.Io.Simulators.Add(new SimDef { Name = "Mine", Kind = "tcp", OnConnect = ["x"] });
            bool Reaches(int port) { using var t = new TCPClient("127.0.0.1", port, 64); return t.ConnectToServer() == SocketErrorCodes.SOCKET_OK; }
            Assert.True(Reaches(mine.ListenPort), "its simulator");
            Assert.True(!Reaches(otherRoom.Port) && !Reaches(other.ListenPort), "nothing of another slot");
            Assert.Equal(0, otherRoom.Hits, "nobody knocked");
            var server = SystemCalls.NewListener(IPAddress.Loopback, 0); server.Start();
            var port = ((IPEndPoint)server.LocalEndpoint).Port;
            Assert.True(Reaches(port), "its own server");
            server.Stop();
            using var next = new TcpListener(IPAddress.Loopback, port); next.Start();
            Assert.True(!Reaches(port), "not whoever has the port afterwards");
            Assert.True(SystemCalls.NewListener(IPAddress.Any, 5999).LocalEndpoint is IPEndPoint { Port: 5999 } at && IPAddress.IsLoopback(at.Address), "and nobody else on the network reaches it");
            if (!OperatingSystem.IsWindows()) foreach (var d in new[] { "/dev/ttyUSB0", "/proc/self/fd/5" }) Assert.Throws<UnauthorizedAccessException>(() => SystemCalls.MapPath(d));
            Assert.Equal("/etc/hosts", SystemCalls.MapPath("/etc/hosts"), "the room's own files are as ever");
            return 0;
        }, fence: true);
    }

    [Test]
    public static void A_thread_that_outlives_its_program_stays_in()
    {
        using var device = new Device();
        using var p = new Processor(Paths.TempData(), 1) { Isolated = true };
        var dir = Paths.TempData();
        File.WriteAllBytes(Path.Combine(dir, "IsolationProbe.dll"), Cut(typeof(ProbeTcp)));
        var ctx = new SlotLoadContext(1, dir, AppContext.BaseDirectory) { Slot = p.Slot(1) };
        var bridge = ctx.LoadFromAssemblyName(new AssemblyName("OpenVP.SimplSharp")).GetType("OpenVP.SimplSharp.OpenVPBridge", true)!.GetProperty("Slot")!;
        bridge.SetValue(null, p.Slot(1));
        var go = ctx.LoadWithSymbols(Path.Combine(dir, "IsolationProbe.dll")).GetType(typeof(ProbeTcp).FullName!, true)!.GetMethod("Go")!;
        bridge.SetValue(null, null); // as stopping the program does
        Assert.Throws<TargetInvocationException>(() => go.Invoke(null, [device.Url]));
        Assert.Equal(0, device.Hits, "after the program was stopped");
        ctx.Unload();
    }

    // ------------------------------------------------------------------ SIMPL Windows programs' libraries

    [Test]
    public static void A_SIMPL_programs_library_is_held_and_noted_like_a_SIMPL_sharp_program()
    {
        using var device = new Device();
        using var p = new Processor(Paths.TempData(), 1);
        var slot = p.Slot(1);
        var dir = Paths.TempData();
        File.WriteAllBytes(Path.Combine(dir, "IsolationProbe.dll"), Cut(typeof(ProbeTcp)));
        File.WriteAllBytes(Path.Combine(dir, "Starter.dll"), Cut(typeof(ProbeProcess), "Starter"));
        var type = typeof(OpenVP.Lpz.LpzRuntime).Assembly.GetType("OpenVP.Lpz.LpzLoadContext", true)!;
        AssemblyLoadContext New() { var c = (AssemblyLoadContext)Activator.CreateInstance(type, 1, dir, AppContext.BaseDirectory)!; type.GetProperty("Slot")!.SetValue(c, slot); return c; }
        New().LoadFromAssemblyName(new AssemblyName("Starter"));
        Assert.True(slot.Io.Barrier.Loose.Single().Contains("Starter.dll uses System.Diagnostics.Process.Start"), "noted in a room, and loaded");
        using var up = slot.Io.Redirects.Fence.Raise();
        var go = New().LoadFromAssemblyName(new AssemblyName("IsolationProbe")).GetType(typeof(ProbeTcp).FullName!, true)!.GetMethod("Go")!;
        Assert.Throws<TargetInvocationException>(() => go.Invoke(null, [device.Url]));
        Assert.True(device.Hits == 0 && slot.Io.Redirects.Fence.Blocked.Contains($"127.0.0.1:{device.Port}"), "held by the fence");
        Assert.Throws<FileLoadException>(() => New().LoadFromAssemblyName(new AssemblyName("Starter")));
        Assert.True(p.IsolationRefusal?.Contains("during an automatic test") == true, "refused inside the fence: " + p.IsolationRefusal);
    }

    [Test]
    public static void A_slot_whose_program_cant_be_kept_in_isnt_tested_automatically()
    {
        In(false, slot =>
        {
            Run(slot, typeof(ProbeProcess), "http://127.0.0.1:1/");
            var said = SlotSafety.WaysOut(slot);
            Assert.True(said.Single().Contains("Probe.dll uses System.Diagnostics.Process.Start") && said.Single().Contains("can't be tested automatically"), string.Join(" ", said));
            return 0;
        });
        In(false, slot =>
        {
            using var device = new Device();
            Run(slot, typeof(ProbeGet), device.Url);
            Assert.True(SlotSafety.WaysOut(slot).Single().Contains($"127.0.0.1:{device.Port} (plain .NET)"), "a plain .NET connection counts like any other");
            return 0;
        });
    }

    // ------------------------------------------------------------------ whole programs

    [Test]
    public static void The_sample_programs_run_in_throwaway_processors_and_one_that_cant_be_kept_in_says_why()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        ServerThrowaway.Options(data).AddLoaders(p);
        using (var bench = new ThrowawayBench(p.Slot(1), VersionBisectTests.Quick(data)))
        {
            foreach (var file in new[] { Paths.SampleDll, Paths.SmartObjectDll, Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw") })
            {
                var copy = bench.LoadAsync([(Path.GetFileName(file), File.ReadAllBytes(file))]).GetAwaiter().GetResult();
                Assert.True(copy.Slot.State == SlotState.Running && copy.Incomplete == null && copy.Processor.DataDirectory.StartsWith(ThrowawayFolder.RootOf(data)), Path.GetFileName(file) + " runs, in the data folder: " + copy.Incomplete);
                copy.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            var room = Cut(typeof(ProbeControlSystem), "Room");
            var no = Assert.Throws<ThrowawayException>(() => bench.LoadAsync([("Room.dll", room)]).GetAwaiter().GetResult());
            Assert.True(no.Message.Contains("Room.dll uses System.Diagnostics.Process.Start") && no.Message.Contains("throwaway processor"), no.Message);

            // The same program in a room: runs as ever, and isn't tested automatically.
            var dir = Path.Combine(data, "now"); Directory.CreateDirectory(dir); File.WriteAllBytes(Path.Combine(dir, "Room.dll"), room);
            p.LoadProgram(1, Path.Combine(dir, "Room.dll"));
            p.Slot(1).UpdateSettings(s => s with { McpTesting = true });
            Assert.Equal(SlotState.Running, p.Slot(1).State, "in a room");
            Assert.True(SlotSafety.Check(p.Slot(1)).Problems.Single().Contains("Room.dll uses System.Diagnostics.Process.Start"), string.Join(" ", SlotSafety.Check(p.Slot(1)).Problems));
            Assert.Throws<SlotNotSafeException>(() => IsolatedSlot.Open(p.Slot(1)));
            Assert.Equal(SlotState.Running, p.Slot(1).State, "and was left alone");
        }
        Assert.Equal(0, Directory.EnumerateFileSystemEntries(ThrowawayFolder.RootOf(data)).Count(), "nothing is left");
    }

    // ------------------------------------------------------------------ files

    [Test]
    public static void A_throwaway_processor_writes_only_in_its_own_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        var real = Path.Combine(Paths.TempData(), "program02"); Directory.CreateDirectory(real);
        var file = Path.Combine(real, "x.txt");
        foreach (var probe in new[] { typeof(ProbeFile), typeof(ProbeFileDelegate), typeof(ProbeFileReflection), typeof(ProbeFileLink), typeof(ProbeFileParent) })
        {
            var o = In(true, s => Run(s, probe, file));
            Assert.True(o.Threw != null || o.Refused != null, $"{probe.Name} fails");
            Assert.True(!Directory.EnumerateFileSystemEntries(real).Any(), $"{probe.Name} wrote into another slot's folder");
            In(false, s => Run(s, probe, file));
            Assert.True(Directory.EnumerateFileSystemEntries(real).Any(), $"{probe.Name} works in a normal room");
            foreach (var e in Directory.EnumerateFileSystemEntries(real)) if (Directory.Exists(e)) Directory.Delete(e); else File.Delete(e);
        }
        In(true, s =>
        {
            Run(s, typeof(ProbeFile), Path.Combine(s.Directory, "user", "own.txt"));
            Assert.True(File.Exists(Path.Combine(s.Directory, "user", "own.txt")), "a full path inside is fine");
            var sim = s.Io.Simulators.Add(new SimDef { Name = "Web", Kind = "tcp", OnConnect = [Ok.Replace("\r", "\\r").Replace("\n", "\\n")] });
            Run(s, typeof(ProbeDownload), $"http://127.0.0.1:{sim.ListenPort}/|{file}");
            Assert.True(!File.Exists(file), "WebClient.DownloadFile");
            foreach (var path in new[] { "/user/../../../x", "../../../x", "/proc/self/mem", "/dev/tty", "C:\\x", "//server/share/x", Path.Combine(s.Processor.DataDirectory, "..", "x"), s.Processor.DataDirectory + "-other/x", s.Processor.DataDirectory.ToUpperInvariant() + "/x" })
                Assert.Throws<UnauthorizedAccessException>(() => { var m = SystemCalls.MapPath(path); throw new Exception($"{path} gave {m}"); });
            Directory.CreateSymbolicLink(Path.Combine(s.Directory, "user", "link"), real); // left by somebody else
            Assert.Throws<UnauthorizedAccessException>(() => SystemCalls.MapPath("/user/link/x.txt"));
            Assert.Throws<UnauthorizedAccessException>(() => SystemCalls.MapPath("/user/link"));
            return 0;
        });
        Assert.Equal("/etc/hosts", In(false, _ => SystemCalls.MapPath("/etc/hosts")), "in a room a host path is left alone");
    }

    // ------------------------------------------------------------------ the folders themselves

    [Test]
    public static void Leftover_folders_go_at_startup_and_those_in_use_stay()
    {
        var data = Paths.TempData();
        var left = Path.Combine(ThrowawayFolder.RootOf(data), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(left); File.WriteAllText(Path.Combine(left, "slot.json"), "a password"); File.WriteAllText(left + ".lock", "");
        var bare = Path.Combine(ThrowawayFolder.RootOf(data), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(bare);
        var foreign = Path.Combine(ThrowawayFolder.RootOf(data), "mine"); Directory.CreateDirectory(foreign);
        using (var used = ThrowawayFolder.Create(data))
        {
            File.WriteAllText(Path.Combine(used.FullName, "a"), "in use by a test of the other OpenVP");
            Assert.Equal(2, ThrowawayFolder.Sweep(data), "both leftovers");
            Assert.True(!Directory.Exists(left) && !File.Exists(left + ".lock") && !Directory.Exists(bare) && File.Exists(Path.Combine(used.FullName, "a")) && Directory.Exists(foreign), "only those");
            if (!OperatingSystem.IsWindows()) Assert.True((File.GetUnixFileMode(used.FullName) & (UnixFileMode.OtherRead | UnixFileMode.GroupRead)) == 0, "nobody else can read it");
        }
        Assert.Equal(1, Directory.EnumerateFileSystemEntries(ThrowawayFolder.RootOf(data)).Count(), "nothing is left of one that was closed");
        Assert.Equal(0, ThrowawayFolder.Sweep(Path.Combine(data, "none")), "no folder yet");
    }

    [Test]
    public static void Real_port_hardware_isnt_there_in_a_throwaway_processor()
    {
        var asked = 0;
        OpenVP.Lpz.LpzRuntime.PortBridgeFactory = _ => { asked++; return null!; };
        try
        {
            In(true, s => OpenVP.Lpz.LpzRuntime.HardwareBridge(s)); Assert.Equal(0, asked, "throwaway");
            In(false, s => OpenVP.Lpz.LpzRuntime.HardwareBridge(s)); Assert.Equal(1, asked, "a room");
        }
        finally { OpenVP.Lpz.LpzRuntime.PortBridgeFactory = null; }
    }

    // ------------------------------------------------------------------ speed

    [Test]
    public static void Looking_at_a_program_is_quick()
    {
        var dlls = new[] { Paths.SampleDll, Paths.SmartObjectDll, typeof(IsolationTests).Assembly.Location }.Select(File.ReadAllBytes).ToList();
        foreach (var d in dlls) SystemCallRewriter.TryRewrite(d, null, out _, out _, out _);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10; i++) foreach (var d in dlls.Take(2)) SystemCallRewriter.TryRewrite(d, null, out _, out _, out _);
        var small = sw.Elapsed.TotalMilliseconds / 20;
        sw.Restart(); SystemCallRewriter.TryRewrite(dlls[2], null, out _, out _, out _);
        Console.WriteLine($"        a sample program {small:0.0} ms; {dlls[2].Length / 1024} KB of code {sw.ElapsedMilliseconds} ms");
        Assert.True(small < 250, $"{small:0} ms for a small program");
    }
}
