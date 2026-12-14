using System.Collections.Concurrent;
using System.Diagnostics;
using Crestron.SimplSharp.CrestronSockets;
using OpenVP.Core;
using OpenVP.Lpz;

namespace OpenVP.Tests;

/// <summary>Fault injection: the fault set on its own, faults on simulators attached to a real program and to SIMPL# sockets, and EISC links taken down.</summary>
public static class SimFaultTests
{
    // ------------------------------------------------------------------ the fault set on its own

    [Test]
    public static void Offline_drops_everything_and_drop_with_a_seed_hits_the_same_replies_each_run()
    {
        using var f = new SimFaultSet();
        Assert.True(!f.Plan("x").Drop && f.Plan("x").Why == null, "no fault, no change");
        f.Inject(new SimFault("offline"));
        Assert.True(f.Plan("PWR=1\r").Drop && f.IsOffline, "offline drops");
        Assert.Equal(1, f.Clear("offline"), "cleared");

        string Pattern()
        {
            using var g = new SimFaultSet();
            g.Inject(new SimFault("drop", Percent: 50, Seed: 42));
            return string.Concat(Enumerable.Range(0, 40).Select(_ => g.Plan("r").Drop ? 'x' : '.'));
        }
        var a = Pattern();
        Assert.Equal(a, Pattern(), "the same seed drops the same replies");
        Assert.True(a.Contains('x') && a.Contains('.'), "50% drops some and keeps some: " + a);
    }

    [Test]
    public static void Garbage_replaces_corrupts_or_truncates_and_delay_adds_jitter_within_range()
    {
        using var f = new SimFaultSet();
        f.Inject(new SimFault("garbage", Text: "ERR\\x02\\r"));
        Assert.Equal("ERR\x02\r", f.Plan("PWR=1\r").Text, "replace mode is chosen when text is given, and escapes work");
        f.Inject(new SimFault("garbage", Mode: "truncate"));
        Assert.Equal("PWR", f.Plan("PWR=1\r").Text, "truncate cuts it in half");
        f.Inject(new SimFault("corrupt", Seed: 1));
        var c = f.Plan("POWER=ON\r").Text;
        Assert.True(c.Length == 9 && c != "POWER=ON\r", "corrupt changes characters but keeps the length: " + SimText.Escape(c));
        f.Clear("garbage");

        f.Inject(new SimFault("delay", DelayMs: 100, JitterMs: 50, Seed: 3));
        var delays = Enumerable.Range(0, 30).Select(_ => f.Plan("x").DelayMs).ToList();
        Assert.True(delays.All(d => d is >= 100 and <= 150) && delays.Distinct().Count() > 1, "100 ms plus 0-50 ms jitter: " + string.Join(",", delays));

        Assert.True(Assert.Throws<ArgumentException>(() => f.Inject(new SimFault("explode"))) != null, "unknown kind");
        Assert.True(Assert.Throws<ArgumentException>(() => f.Inject(new SimFault("delay"))) != null, "a delay needs delayMs");
        Assert.True(Assert.Throws<ArgumentException>(() => f.Inject(new SimFault("drop", Percent: 101))) != null, "percent 0-100");
        Assert.True(Assert.Throws<ArgumentException>(() => f.Inject(new SimFault("garbage", Mode: "replace"))) != null, "replace needs text");
        Assert.Equal("refuse_connections", f.Inject(new SimFault("Refuse-Connections")).Kind, "kind spellings are normalized");
    }

    [Test]
    public static void A_fault_with_a_duration_clears_itself_and_a_replacement_keeps_its_own_time()
    {
        using var f = new SimFaultSet();
        var changes = 0;
        f.Changed += () => Interlocked.Increment(ref changes);
        var injected = f.Inject(new SimFault("offline"), durationMs: 150);
        Assert.True(injected.Until != null && f.IsOffline, "active, with an end time");
        Assert.Eventually(() => !f.IsOffline, "cleared after its duration");
        Assert.Equal(2, changes, "Changed on inject and on expiry");

        f.Inject(new SimFault("drop", Percent: 10), durationMs: 100);
        f.Inject(new SimFault("drop", Percent: 20)); // replaces it, with no duration
        Thread.Sleep(250);
        Assert.True(f.Has("drop") && f.Active.Single().Percent == 20, "the old timer doesn't clear the replacement");
    }

    // ------------------------------------------------------------------ a simulator on a real program

    private static (Processor P, ProgramSlot Slot, SimHost Sim, JoinDevice Panel) ComProgram()
    {
        var p = new Processor(Paths.TempData());
        p.AddLoader(new LpzLoader());
        var slot = p.Slot(1);
        var def = SimProfiles.Create("projector")!;
        def.Com = "IP-ID-11/Slot-08/COM-01";
        var sim = slot.Io.Simulators.Add(def);
        p.LoadProgram(1, LpzPortTests.Build());
        var panel = slot.FindDevice(3) ?? throw new AssertException("panel 03");
        Assert.True(sim.ComActive, "the simulator answers the program's COM port");
        return (p, slot, sim, panel);
    }

    private static readonly JoinKey Rx = new(SigKind.Serial, 1);

    [Test]
    public static void Offline_stops_a_com_simulator_answering_the_program_until_cleared()
    {
        var (p, slot, sim, panel) = ComProgram();
        using var _ = p;
        sim.Faults.Inject(new SimFault("offline"));
        slot.Runtime!.TrySetSignal("#13", "PWR ON\r");
        Thread.Sleep(300);
        Assert.Equal("", (string)panel.GetFeedback(Rx), "no reply reached the program");
        Assert.Equal("0", sim.Engine.Get("power")!, "an offline device ignores what it is sent");
        Assert.True(sim.Engine.Recent().Any(e => e.Kind == "fault"), "the activity list says why");

        sim.Faults.Clear();
        slot.Runtime!.TrySetSignal("#13", "");
        slot.Runtime!.TrySetSignal("#13", "PWR ON\r");
        Assert.Eventually(() => (string)panel.GetFeedback(Rx) == "PWR=1\r", "answers again once cleared");
    }

    [Test]
    public static void Delay_holds_replies_back_and_resetting_state_clears_faults()
    {
        var (p, slot, sim, panel) = ComProgram();
        using var _ = p;
        sim.Faults.Inject(new SimFault("delay", DelayMs: 400));
        var sw = Stopwatch.StartNew();
        slot.Runtime!.TrySetSignal("#13", "PWR ON\r");
        Thread.Sleep(150);
        Assert.Equal("", (string)panel.GetFeedback(Rx), "not yet");
        Assert.Eventually(() => (string)panel.GetFeedback(Rx) == "PWR=1\r", "arrives after the delay");
        Assert.True(sw.ElapsedMilliseconds >= 380, $"about 400 ms later ({sw.ElapsedMilliseconds} ms)");

        sim.Engine.ResetState();
        Assert.True(!sim.Faults.Any, "resetting the simulator clears its faults");
    }

    // ------------------------------------------------------------------ a TCP simulator and a SIMPL# TCPClient

    [Test]
    public static void Disconnect_makes_a_simpl_sharp_tcp_client_see_broken_remotely()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var def = SimProfiles.Create("projector")!;
        def.Kind = "tcp"; def.Port = 0;
        var h = p.Slot(1).Io.Simulators.Add(def);
        var statuses = new ConcurrentQueue<SocketStatus>();
        using var client = new TCPClient("127.0.0.1", h.ListenPort, 1024);
        client.SocketStatusChange += (_, st) => statuses.Enqueue(st);
        Assert.Equal(SocketErrorCodes.SOCKET_OK, client.ConnectToServer(), "connect");
        Assert.Eventually(() => h.Connections == 1, "the simulator has the client");
        var closed = new ConcurrentQueue<int>();
        client.ReceiveDataAsync((_, n) => closed.Enqueue(n));

        Assert.Equal(1, h.DisconnectClients(), "one client closed");
        Assert.Eventually(() => statuses.Contains(SocketStatus.SOCKET_STATUS_BROKEN_REMOTELY), "BROKEN_REMOTELY");
        Assert.True(!h.Faults.Any, "disconnect is an action, not a fault that stays");
        Assert.Equal(SocketErrorCodes.SOCKET_OK, client.ConnectToServer(), "the program can connect again");
    }

    [Test]
    public static void Refusing_connections_fails_a_connect_and_listens_again_on_the_same_port()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var def = SimProfiles.Create("projector")!;
        def.Kind = "tcp"; def.Port = 0;
        var h = p.Slot(1).Io.Simulators.Add(def);
        var port = h.ListenPort;
        h.Faults.Inject(new SimFault("refuse_connections"));
        Assert.True(h.Refusing && !h.Listening, "stopped listening");
        Assert.True(p.Slot(1).Io.Redirects.SimResolver!(h.Def.Id) is { } ep && ep.Port == port, "a sim:ID redirect still points at its port, so the program is refused rather than sent elsewhere");
        using (var c = new TCPClient("127.0.0.1", port, 256))
            Assert.Equal(SocketErrorCodes.SOCKET_CONNECT_FAILED, c.ConnectToServer(), "connecting fails");

        h.Faults.Clear();
        Assert.True(h.Listening && h.ListenPort == port, "listening again on the same port: " + h.Error);
        using var ok = new System.Net.Sockets.TcpClient("127.0.0.1", port);
        var s = ok.GetStream(); s.ReadTimeout = 3000;
        s.Write("PWR ON\r"u8);
        var buf = new byte[64];
        Assert.Equal("PWR=1\r", System.Text.Encoding.ASCII.GetString(buf, 0, s.Read(buf)), "and answering");
    }

    [Test]
    public static void An_offline_tcp_simulator_drops_new_connections_and_ignores_existing_ones()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var def = SimProfiles.Create("projector")!;
        def.Kind = "tcp"; def.Port = 0;
        var h = p.Slot(1).Io.Simulators.Add(def);
        using var before = new System.Net.Sockets.TcpClient("127.0.0.1", h.ListenPort);
        Assert.Eventually(() => h.Connections == 1, "connected before the fault");
        h.Faults.Inject(new SimFault("offline"));
        var s = before.GetStream(); s.ReadTimeout = 400;
        s.Write("PWR ON\r"u8);
        Assert.True(Assert.Throws<IOException>(() => s.Read(new byte[16])) != null, "an existing connection gets no reply");

        using var after = new System.Net.Sockets.TcpClient("127.0.0.1", h.ListenPort);
        var s2 = after.GetStream(); s2.ReadTimeout = 3000;
        int n;
        try { n = s2.Read(new byte[16]); } catch (IOException) { n = 0; }
        Assert.Equal(0, n, "a new connection is dropped at once");
    }

    // ------------------------------------------------------------------ EISC links

    private static JoinKey D(uint j) => new(SigKind.Digital, j);

    [Test]
    public static void An_eisc_taken_down_goes_offline_on_both_sides_and_resyncs_when_back_up()
    {
        using var p = new Processor(Paths.TempData(), 2);
        var a = new JoinDevice(1, 0x10, "EISC", "a");
        var b = new JoinDevice(2, 0x10, "EISC", "b");
        p.Bus.Attach(a); p.Bus.Attach(b);
        var onlineEvents = new ConcurrentQueue<bool>();
        b.OnlineChanged += (_, on) => onlineEvents.Enqueue(on);
        Assert.True(a.Online && b.Online, "linked");

        var downEvents = new List<(int, uint, bool)>();
        p.Bus.LinkDownChanged += (s, i, d) => downEvents.Add((s, i, d));
        p.Bus.TakeDown(1, 0x10);
        Assert.True(!a.Online && !b.Online, "both ends offline");
        Assert.Equal(0, p.Bus.PeerCount(b), "no peers while down");
        a.SetFeedback(D(1), true);
        Assert.True(!(bool)b.GetInput(D(1)), "joins don't flow while down");

        // A reloaded program stays down.
        var a2 = new JoinDevice(1, 0x10, "EISC", "a reloaded");
        a2.SetFeedback(D(1), true);
        p.Bus.Attach(a2);
        Assert.True(!a2.Online && !b.Online, "a program reloaded while down stays unlinked");

        Assert.True(p.Bus.BringUp(1, 0x10), "brought up");
        Assert.True(a2.Online && b.Online, "online again");
        Assert.True((bool)b.GetInput(D(1)), "what changed while down arrives on resync");
        Assert.Equal("False,True", string.Join(",", onlineEvents), "the other slot's program saw offline then online");
        Assert.Equal(2, downEvents.Count, "LinkDownChanged both ways");
        Assert.True(!p.Bus.BringUp(1, 0x10), "bringing up twice is a no-op");
    }

    [Test]
    public static void An_eisc_fault_with_a_duration_comes_back_by_itself()
    {
        using var p = new Processor(Paths.TempData(), 2);
        var a = new JoinDevice(1, 0x10, "EISC", "a");
        var b = new JoinDevice(2, 0x10, "EISC", "b");
        p.Bus.Attach(a); p.Bus.Attach(b);
        var f = p.Bus.TakeDown(2, 0x10, durationMs: 200);
        Assert.True(f.Until != null && !a.Online && p.Bus.Faults.Count == 1, "down, with an end time");
        Assert.Eventually(() => a.Online && b.Online, "back up after the duration");
        Assert.Equal(0, p.Bus.Faults.Count, "no fault left");
    }
}
