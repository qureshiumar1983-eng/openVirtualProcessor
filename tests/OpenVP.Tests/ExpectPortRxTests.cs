using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharp;

namespace OpenVP.Tests;

/// <summary>expectPortRx: a device's reply on a COM port or socket, where it came from and how fast it was (PortExpect and the suite step).</summary>
public static class ExpectPortRxTests
{
    // Processor COM port 1: setting "tx" sends, what arrives is on "rx".
    internal const string Program =
        "[\nObjTp=Hd\nPgmNm=Ports\n]\n[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n[\nObjTp=Sg\nH=20\nNm=tx\n]\n[\nObjTp=Sg\nH=21\nNm=rx\n]\n" +
        "[\nObjTp=Sm\nH=8\nSmC=6581\nNm=CP4 COM\nDvH=516\nPrH=1\n]\n" +
        "[\nObjTp=Sm\nH=9\nSmC=6301\nNm=COM 2-Way Serial Driver\nDvH=518\nPrH=8\nn1I=5\nn1O=3\nmI=5\nmO=3\nI1=20\nO1=21\n]\n" +
        "[\nObjTp=Dv\nNm=COM 2-Way Serial Driver\nH=518\nPrH=517\nAd=01\nSmH=9\n]\n";

    /// <summary>A port bridge standing in for a device on the wire: it answers each command after a delay.</summary>
    private sealed class DeviceBridge(Func<string, string?> answer, int delayMs) : IPortBridge
    {
        private Action<string>? _received;
        public void Open(PortInfo port, Action<string> received) => _received = received;
        public void Close(PortInfo port) { }
        public void SendCom(PortInfo port, string data)
        {
            if (answer(data) is { } reply) _ = Task.Delay(delayMs).ContinueWith(_ => _received?.Invoke(reply));
        }
        public void SendIr(PortInfo port, int command, string name) { }
    }

    private sealed class Rig : IDisposable
    {
        private readonly string _dir = Paths.TempData();
        public readonly Processor P;
        public ProgramSlot Slot => P.Slot(1);
        public PortChannel Port => Slot.Io.Ports.Find("COM-01")!;
        public Rig(IPortBridge? device = null)
        {
            P = new Processor(_dir, 2);
            P.AddLoader(new SimplLoader());
            var path = Path.Combine(_dir, "ports.smw");
            File.WriteAllText(path, Program);
            LpzRuntime.PortBridgeFactory = device == null ? null : _ => device;
            try { P.LoadProgram(1, path); Assert.True(Slot.Io.Ports.Find("COM-01") != null, "the port is open: " + Slot.LastError); }
            finally { LpzRuntime.PortBridgeFactory = null; }
        }
        public TestResult Run(string steps)
        {
            var r = TestSuiteRunner.RunAsync(TestSuite.Parse("{\"tests\":[{\"name\":\"t\",\"steps\":[" + steps + "]}]}"), Slot).GetAwaiter().GetResult();
            Assert.True(r.Error == null, "suite ran: " + r.Error);
            return r.Tests[0];
        }
        public void Dispose() { P.Dispose(); try { Directory.Delete(_dir, true); } catch { } }
    }

    private const string On = """{"set":"tx","value":"PWR ON\r","settleMs":0}""", ExpectOn = """{"expectPortTx":"COM-01","text":"PWR ON\\r"}""";

    private static string Show(TestResult r) => $"{r.Status} {r.Failure?.Message} [{r.Failure?.Actual}] notes: {string.Join(" / ", r.Notes)}";

    private static PortExpectResult Wait(SlotIo io, string port, PortExpectation e) =>
        PortExpect.WaitAsync(io, PortTraffic.Find(io, port) ?? throw new AssertException("no " + port), e).GetAwaiter().GetResult();

    [Test]
    public static void A_device_reply_passes_and_its_time_is_in_the_notes()
    {
        using var rig = new Rig(new DeviceBridge(s => s == "PWR ON\r" ? "PWR=1\r" : null, 60));
        var r = rig.Run($$"""{{On}},{{ExpectOn}},{"expectPortRx":"COM-01","text":"pwr=(\\d)\\r","regex":true,"ignoreCase":true,"real":true,"maxReplyMs":1500}""");
        Assert.Equal(TestStatus.Pass, r.Status, Show(r));
        var note = r.Notes.Single();
        Assert.True(note.Contains(@"PWR=1\r") && note.Contains(@" ms after PWR ON\r") && note.Contains("from the real device") && !note.Contains("not a real"), "note: " + note);
        var ms = int.Parse(note.Split(" ms after")[0].Split(' ')[^1]);
        Assert.True(ms is >= 50 and < 1500, "measured from the command: " + ms);
        var text = TestReports.Text(new SuiteResult { Suite = "s", Tests = { r } });
        Assert.True(text.Contains("note: ") && text.Contains("from the real device"), "the text report shows it: " + text);
    }

    [Test]
    public static void A_slow_reply_fails_with_the_time_it_took()
    {
        using var rig = new Rig(new DeviceBridge(_ => "PWR=1\r", 120));
        var r = rig.Run($$"""{{On}},{{ExpectOn}},{"expectPortRx":"COM-01","text":"PWR=1\\r","maxReplyMs":20}""");
        Assert.Equal(TestStatus.Fail, r.Status, Show(r));
        Assert.True(r.Failure!.Message.Contains(@" ms after PWR ON\r, more than the 20 ms allowed"), Show(r));
        Assert.True((string)r.Failure.Actual! == @"PWR=1\r", "what came is shown: " + Show(r));
    }

    [Test]
    public static void Injected_replies_are_labelled_and_real_refuses_them()
    {
        using var rig = new Rig();
        const string inject = """{"sendPortRx":"COM-01","text":"PWR=1\\r","settleMs":0}""";
        var ok = rig.Run(inject + "," + """{"expectPortRx":"COM-01","text":"PWR=1\\r"}""");
        Assert.Equal(TestStatus.Pass, ok.Status, Show(ok));
        Assert.True(ok.Notes.Single().Contains("from sendPortRx, not a real device"), Show(ok));

        var real = rig.Run(inject + "," + """{"expectPortRx":"COM-01","text":"PWR=1\\r","real":true,"timeoutMs":40}""");
        Assert.Equal(TestStatus.Fail, real.Status, Show(real));
        Assert.True(real.Failure!.Message.Contains("from sendPortRx") && real.Failure.Message.Contains("only a real device"), Show(real));

        foreach (var (origin, says) in new[] { (TrafficOrigin.Terminal, "the COM terminal"), (TrafficOrigin.Mcp, "send_port_rx"), (TrafficOrigin.Simulator, "a simulator"), ("something new", "something new") })
        {
            var mark = TrafficMarks.Current;
            Assert.True(rig.Port.ToProgramRx("X\r", origin), "delivered");
            var e = new PortExpectation { Dir = TrafficDir.Rx, Text = "X\\r", SinceMark = mark, TimeoutMs = 0 };
            var any = Wait(rig.Slot.Io, "COM-01", e);
            Assert.True(any.Passed && any.Real == false && any.Note!.Contains(says + ", not a real device"), origin + ": " + any.Note);
            Assert.True(!Wait(rig.Slot.Io, "COM-01", e with { RealOnly = true }).Passed, origin + " isn't real");
        }
    }

    [Test]
    public static void A_com_simulator_is_labelled_as_one()
    {
        using var rig = new Rig();
        var def = SimProfiles.Create("projector")!;
        def.Com = "COM-01";
        rig.Slot.Io.Simulators.Add(def);
        var r = rig.Run($$"""{{On}},{{ExpectOn}},{"expectPortRx":"COM-01","text":"PWR=1\\r"}""");
        Assert.True(r.Status == TestStatus.Pass && r.Notes.Single().Contains("from a simulator, not a real device"), Show(r));
    }

    [Test]
    public static void Only_traffic_since_the_test_or_the_last_match_counts()
    {
        using var rig = new Rig();
        rig.Port.FromProgram("OLD\r");
        rig.Port.RecordRx("PWR=1\r");
        Thread.Sleep(20);
        const string expect = """{"expectPortRx":"COM-01","text":"PWR=1\\r","timeoutMs":40}""";
        const string send = """{"sendPortRx":"COM-01","text":"PWR=1\\r","settleMs":0}""";
        var old = rig.Run(expect);
        Assert.True(old.Status == TestStatus.Fail && (string)old.Failure!.Actual! == "(nothing received on this port)", "before the test: " + Show(old));
        var twice = rig.Run($"{send},{expect},{expect}");
        Assert.True(twice.Status == TestStatus.Fail && twice.StepsRun == 2, "one reply passes once: " + Show(twice));
        var again = rig.Run($"{send},{expect},{send},{expect}");
        Assert.Equal(TestStatus.Pass, again.Status, "two replies pass twice: " + Show(again));
        var stale = rig.Run($"{send},{On},{ExpectOn},{expect}");
        Assert.Equal(TestStatus.Fail, stale.Status, "a reply from before the matched command doesn't answer it: " + Show(stale));
        var tx = rig.Run($"{On},{send},{expect},{ExpectOn}");
        Assert.Equal(TestStatus.Pass, tx.Status, "expectPortRx doesn't use up what expectPortTx looks for: " + Show(tx));
    }

    [Test]
    public static void Failures_say_what_came_instead_or_that_the_port_is_closed()
    {
        using var rig = new Rig();
        var other = rig.Run("""{"sendPortRx":"COM-01","text":"ERR 3\\r"},{"expectPortRx":"COM-01","text":"PWR=1\\r","timeoutMs":0}""");
        Assert.True(other.Status == TestStatus.Fail && (string)other.Failure!.Actual! == @"ERR 3\r (from sendPortRx)", Show(other));
        Assert.True(other.Failure!.Message.Contains(@"didn't receive PWR=1\r"), Show(other));

        var src = PortTraffic.Find(rig.Slot.Io, "COM-01")!;
        rig.Slot.Io.Ports.Close(src.Key);
        var closed = Wait(rig.Slot.Io, "COM-01", new PortExpectation { Dir = TrafficDir.Rx, Text = "PWR", SinceMark = TrafficMarks.Current, TimeoutMs = 0 });
        Assert.True(!closed.Passed && closed.Actual(TrafficDir.Rx) == "(the port isn't open)", closed.Actual(TrafficDir.Rx));
        rig.Slot.Io.Ports.Clear();   // unloaded while a caller still holds the port
        var gone = PortExpect.WaitAsync(rig.Slot.Io, src, new PortExpectation { Dir = TrafficDir.Tx, Text = "PWR", SinceMark = TrafficMarks.Current, TimeoutMs = 0 }).GetAwaiter().GetResult();
        Assert.True(gone.Actual(TrafficDir.Tx) == "(the port isn't open)", gone.Actual(TrafficDir.Tx));
        var none = rig.Run("""{"expectPortRx":"COM-09","text":"x"}""");
        Assert.True(none.Status == TestStatus.Fail && none.Failure!.Message.Contains("no COM port or socket \"COM-09\""), Show(none));
    }

    [Test]
    public static void Reply_time_is_from_the_named_command_to_the_last_piece()
    {
        using var rig = new Rig();
        var io = rig.Slot.Io;
        var start = TrafficMarks.Current;
        var e = new PortExpectation { Dir = TrafficDir.Rx, Text = "PWR=1\\r", SinceMark = start, TimeoutMs = 0, MaxReplyMs = 30 };
        rig.Port.RecordRx("PWR=1\r");
        var alone = Wait(io, "COM-01", e);
        Assert.True(!alone.Passed && alone.ReplyMs == null && alone.Problem!.Contains("no command"), "nothing to measure from: " + alone.Problem);

        start = TrafficMarks.Current;
        rig.Port.FromProgram("PWR?\r");
        var command = TrafficMarks.Current;
        Thread.Sleep(60);
        rig.Port.FromProgram("POLL\r");
        rig.Port.RecordRx("PW");
        rig.Port.RecordRx("R=1\r");
        e = e with { SinceMark = start };
        var last = Wait(io, "COM-01", e);
        Assert.True(last.Passed && last.ReplyTo!.Text == "POLL\r" && last.Match.Entries.Count == 2, "by default the last command sent: " + last.Problem + last.Note);
        var named = Wait(io, "COM-01", e with { ReplyToMark = command });
        Assert.True(!named.Passed && named.ReplyMs >= 50 && named.ReplyTo!.Text == "PWR?\r", "the named command: " + named.Problem);
    }

    [Test]
    public static void Validation_reports_bad_options()
    {
        var suite = TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"expectPortRx":"COM-01"},{"expectPortRx":"COM-01","text":"(","regex":true},{"expectPortRx":"COM-01","text":"x","real":"yes"},{"expectPortRx":"COM-01","text":"x","maxReplyMs":0},{"expectPortTx":"COM-01","text":"x","real":true},{"expectPortRx":"COM-01","text":"x","real":true,"maxReplyMs":500}]}]}""");
        var v = TestSuiteValidator.Validate(suite, null);
        var all = string.Join(" | ", v.Problems.Select(p => p.Step + ": " + p.Message));
        Assert.True(all.Contains("1: \"expectPortRx\" needs \"text\"") && all.Contains("2: \"text\" in expectPortRx isn't a valid regular") && all.Contains("3: \"real\"")
            && all.Contains("4: \"maxReplyMs\"") && all.Contains("5: \"expectPortTx\" has no option \"real\"") && !all.Contains("6:"), all);
        using var rig = new Rig();
        Assert.Throws<ArgumentException>(() => Wait(rig.Slot.Io, "COM-01", new PortExpectation { Dir = TrafficDir.Rx, Text = "" }));
    }

    [Test]
    public static void A_socket_to_a_simulator_is_not_real_and_one_to_a_device_is()
    {
        using var p = new Processor(Paths.TempData(), 2);
        var def = SimProfiles.Create("projector")!;
        def.Kind = "tcp"; def.Port = 0;
        var port = p.Slot(2).Io.Simulators.Add(def).ListenPort;   // another slot's simulator is a simulator too
        var io = p.Slot(1).Io;
        PortExpectResult Get(string remote, string? redirected, string protocol = "tcp", string? from = null)
        {
            var s = io.Sockets.Open("TCPClient", "client", protocol, "", remote);
            s.RedirectedTo = redirected;
            s.Received(Encoding.ASCII.GetBytes("OK\r"), 0, 3, from);
            return Wait(io, "socket:" + s.Id, new PortExpectation { Dir = TrafficDir.Rx, Text = "OK\\r", TimeoutMs = 0 });
        }
        Assert.Equal(false, Get("192.168.1.50:23", $"127.0.0.1:{port}").Real!.Value, "redirected to a simulator");
        Assert.Equal(false, Get($"localhost:{port}", null).Real!.Value, "connected straight to it");
        Assert.Equal(true, Get("192.168.1.50:23", null).Real!.Value, "a device");
        Assert.Equal(true, Get($"192.168.1.50:{port}", null).Real!.Value, "a device on the same port number");
        Assert.Equal(true, Get($"127.0.0.1:{port}", null, "udp").Real!.Value, "another protocol");
        Assert.Equal(false, Get("192.168.1.50:23", null, from: $"[::ffff:127.0.0.1]:{port}").Real!.Value, "the sender counts, not the address asked for");
    }

    [Test]
    public static void A_udp_reply_from_a_simulator_is_told_from_a_real_one()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var def = SimProfiles.Create("projector")!;
        def.Kind = "udp"; def.Port = 0;
        var sim = p.Slot(1).Io.Simulators.Add(def);
        OpenVPBridge.Slot = p.Slot(1);
        try
        {
            using var udp = new Crestron.SimplSharp.CrestronSockets.UDPServer();
            Assert.Equal(Crestron.SimplSharp.CrestronSockets.SocketErrorCodes.SOCKET_OK, udp.EnableUDPServer("0.0.0.0", 0, 0), "enabled");
            var ask = Encoding.ASCII.GetBytes("PWR ON\r");
            var t = Task.Run(() => udp.ReceiveData());
            udp.SendData(ask, ask.Length, "127.0.0.1", sim.ListenPort);
            Assert.True(t.Wait(3000), "a reply arrived");
            var id = p.Slot(1).Io.Sockets.All.Single().Id;
            var e = new PortExpectation { Dir = TrafficDir.Rx, Text = "PWR=1\\r", TimeoutMs = 500 };
            var r = Wait(p.Slot(1).Io, "socket:" + id, e);
            Assert.True(r.Passed && r.Real == false, "from a simulator: " + r.Problem + r.Note);
            Assert.True(!Wait(p.Slot(1).Io, "socket:" + id, e with { RealOnly = true, TimeoutMs = 0 }).Passed, "not real");
        }
        finally { OpenVPBridge.Slot = null; }
    }

    [Test]
    public static void A_serial_device_server_is_real_unless_it_is_a_simulator()
    {
        foreach (var fake in new[] { false, true })
        {
            var dir = Paths.TempData();
            using var p = new Processor(dir, 1);
            p.AddLoader(new LpzLoader());
            var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            try
            {
                var port = ((IPEndPoint)server.LocalEndpoint).Port;
                if (fake)
                {
                    var def = SimProfiles.Create("projector")!;
                    def.Kind = "tcp"; def.Port = 0; def.OnConnect.Add("HELLO\\r");
                    port = p.Slot(1).Io.Simulators.Add(def).ListenPort;
                }
                File.WriteAllText(Path.Combine(dir, "comports.json"), $$"""{ "IP-ID-11/Slot-08/COM-01": "127.0.0.1:{{port}}" }""");
                p.LoadProgram(1, LpzPortTests.Build());
                using var c = fake ? null : server.AcceptTcpClient();
                c?.GetStream().Write(Encoding.ASCII.GetBytes("HELLO\r"));
                var r = Wait(p.Slot(1).Io, "COM-01", new PortExpectation { Dir = TrafficDir.Rx, Text = "HELLO\\r" });
                Assert.True(r.Passed && r.Real == !fake, $"simulator {fake}: {r.Problem}{r.Note}");
            }
            finally { server.Stop(); }
        }
    }
}
