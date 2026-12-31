using System.Net;
using System.Net.Sockets;
using System.Text;
using Crestron.SimplSharp.CrestronSockets;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Workarounds;
using OpenVP.SimplSharp;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>Temporary workarounds and "run without it": what they change, that all of it is undone, how they end, and what they keep other parts from claiming.</summary>
public static class WorkaroundTests
{
    private const string Com1 = "IP-ID-11/Slot-08/COM-01", Proj = "10.0.0.5:23";
    private static readonly Principal Tess = Principal.ForRole(Role.Technician, "Tess", "");

    private sealed class Fake(ProgramSlot slot) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Online"] = false, ["Level"] = (ushort)5, ["Text"] = "", ["toggle_press"] = false, ["Src"] = false, ["Src2"] = false };
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : v is string ? SigKind.Serial : SigKind.Analog;
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList(); }
        public void Set(string name, object value) { lock (Values) { if (Equals(Values[name], value)) return; Values[name] = value; } slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value) { lock (Values) if (!Values.ContainsKey(name)) return false; Set(name, value is int i ? (ushort)i : value); return true; }
        public object Now(string name) { lock (Values) return Values[name]; }
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir;
        public readonly Processor P;
        public readonly SlotLocks Locks;
        public readonly AlertEngine Alerts;
        public readonly List<string> Noted = [];
        public string? Busy;
        public bool Up;
        public int Probes;
        public WorkaroundService W;
        public RunWithoutService S;
        public Fake Rt = null!;
        public PortChannel Port = null!;
        public readonly List<string> Got = [];

        public Rig(string? dir = null, DateTimeOffset? now = null)
        {
            Dir = dir ?? Paths.TempData();
            if (now is { } t) Now = t;
            P = new Processor(Dir, 2);
            Locks = new SlotLocks(null, () => Now);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Slot.Io.DeviceWatches.UseClock(() => Now);
            W = new WorkaroundService(P, Locks, Alerts, _ => Busy, () => Now, (_, _, _) => { Interlocked.Increment(ref Probes); return Task.FromResult(Up); }, TimeZoneInfo.Utc, autoStart: false);
            W.Noted += (n, a, x) => Noted.Add($"{n} {a} {x}");
            S = new RunWithoutService(P, W, () => Now);
            Load();
        }

        public ProgramSlot Slot => P.Slot(1);
        public SlotIo Io => Slot.Io;
        public void Load() { Rt = new Fake(Slot); Slot.Load("x", Rt); Slot.Start(); Port = Io.Ports.Open(Com1, "COM 1", t => { lock (Got) Got.Add(t); }); }
        public RunWithoutMode Mode(RunWithoutMode m) => S.Save(1, m, "Ingrid")!;
        public WorkaroundView On(RunWithoutMode m, double? hours = null, bool anyway = false) => S.Start(1, Mode(m).Id, hours, "Lamp is broken", Tess, "Tess", anyway);
        public void After(TimeSpan t) { Now += t; W.Tick(); }
        public void Dispose() { W.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    private static RunWithoutMode ComMode => new("", "Projector", Kind: "com", Target: "COM-01", Simulator: SimProfiles.Create("projector"), Hours: 5, MaxHours: 10, EndWhenBack: false);
    private static RunWithoutMode TcpMode => new("", "Projector", Kind: "tcp", Target: Proj, Simulator: SimProfiles.Create("projector"), Hours: 5, MaxHours: 10);
    private static WorkaroundException Refused(Action a) { try { a(); } catch (WorkaroundException e) { return e; } throw new AssertException("not refused"); }
    private static string Bad(Action a) => Assert.Throws<ArgumentException>(a).Message;

    [Test]
    public static void A_stand_in_answers_on_a_COM_port_and_is_gone_without_a_trace_afterwards()
    {
        using var r = new Rig();
        var w = r.On(ComMode with { Guidance = "Use the side display", HiddenSources = ["Laptop"] });
        Assert.Equal("Running without the projector until 17:00. Use the side display. Not available meanwhile: Laptop.", w.Text, "the banner");
        r.Port.FromProgram("PWR?\r");
        Assert.Eventually(() => { lock (r.Got) return r.Got.Contains("PWR=0\r"); }, "the stand-in answers");
        Assert.True(r.Io.Simulators.All.Count == 0 && !File.Exists(Path.Combine(r.Io.Folder, "simulators.json")), "it isn't one of the slot's own simulators");
        Assert.True(r.W.List(1).Single().Notes.Any(n => n.Contains("using the stand-in")), "says that it is used");
        var alert = r.Alerts.Active().Single();
        Assert.True(alert.Kind == "workaround" && alert.Title == "Slot 1: Running without the projector until 17:00" && alert.Message.Contains("Tess switched it on: Lamp is broken"), alert.Title + " " + alert.Message);

        Assert.True(r.W.End(1, w.Id, Tess, "Tess") && !r.W.End(1, w.Id, Tess, "Tess"), "ends once");
        lock (r.Got) r.Got.Clear();
        r.Port.FromProgram("PWR?\r");
        Thread.Sleep(120);
        Assert.True(r.Got.Count == 0 && r.Alerts.Active().Count == 0 && r.W.List().Count == 0 && r.Io.Diversions.Active.Count == 0, "nothing answers and nothing is left");
        Assert.True(!File.ReadAllText(Path.Combine(r.Dir, "workarounds", "active.json")).Contains("Projector"), "not on disk either");
    }

    [Test]
    public static void A_SIMPL_Sharp_client_is_moved_to_the_stand_in_and_back()
    {
        using var r = new Rig();
        using var real = new TcpListener(IPAddress.Loopback, 0); real.Start();
        var target = $"127.0.0.1:{((IPEndPoint)real.LocalEndpoint).Port}";
        OpenVPBridge.Slot = r.Slot;
        try
        {
            using var c = new TCPClient("127.0.0.1", ((IPEndPoint)real.LocalEndpoint).Port, 1024);
            // Like a program: reads all the time, and connects again when the other end hangs up.
            var text = new StringBuilder();
            void Read() => c.ReceiveDataAsync((x, n) => { if (n <= 0) return; lock (text) text.Append(Encoding.ASCII.GetString(x.IncomingDataBuffer, 0, n)); Read(); });
            c.SocketStatusChange += (_, s) => { if (s == SocketStatus.SOCKET_STATUS_BROKEN_REMOTELY) { c.ConnectToServer(); Read(); } };
            Assert.Equal(SocketErrorCodes.SOCKET_OK, c.ConnectToServer(), "connected to the device");
            Read();
            using var first = real.AcceptTcpClient();

            var w = r.On(TcpMode with { Target = target });
            Assert.Eventually(() => r.W.List(1).Single().Notes.Any(n => n.Contains("using the stand-in")), "the program is on the stand-in", 5000);
            c.SendData(Encoding.ASCII.GetBytes("PWR?\r"), 5);
            Assert.Eventually(() => { lock (text) return text.ToString() == "PWR=0\r"; }, "and gets its answers", 5000);
            Assert.True(r.Io.Redirects.List.Count == 0, "the slot's own redirects weren't touched");

            r.W.End(1, w.Id, Tess, "Tess");
            var back = real.AcceptTcpClientAsync();
            Assert.True(back.Wait(5000), "the program is back at the device itself");
            back.Result.Dispose();
        }
        finally { OpenVPBridge.Slot = null; }
    }

    [Test]
    public static void A_spare_address_gets_the_connections_and_an_encrypted_one_is_refused()
    {
        using var r = new Rig();
        var hungUp = 0;
        var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Proj); s.HangUp = () => hungUp++; s.Connected();
        var w = r.On(TcpMode with { Simulator = null, Spare = "10.0.0.6:23" });
        var go = r.Io.Redirects.Resolve("10.0.0.5", 23);
        Assert.True(go.Redirected && go.Host == "10.0.0.6" && go.Port == 23 && !r.Io.Redirects.Resolve("10.0.0.5", 23, "udp").Redirected && !r.Io.Redirects.Resolve("10.0.0.5", 80).Redirected, "only that port, only tcp");
        Assert.Equal(1, hungUp, "the open connection was closed");
        Assert.True(r.W.List(1).Single().Problems.Any(p => p.Contains("still connected to the device itself")), "a connection that stays is said");
        r.W.End(1, w.Id, Tess, "Tess");
        Assert.True(hungUp == 2 && !r.Io.Redirects.Resolve("10.0.0.5", 23).Redirected, "and back");
        s.Close();
        r.Io.Sockets.Open("SecureTCPClient", "client", "tcp", "", Proj);
        Assert.True(Refused(() => r.On(TcpMode with { Name = "b" })).Message.Contains("encrypted"), "not over TLS");
        Assert.True(r.W.List().Count == 0 && r.Alerts.Active().Count == 0, "nothing half on");
    }

    [Test]
    public static void Held_signals_are_put_back_survive_a_reload_and_get_the_programs_own_value_in_the_end()
    {
        using var r = new Rig();
        var m = new RunWithoutMode("", "Projector", Holds: [new("online", "1"), new("Level", "50%")], EndWhenBack: false);
        var w = r.On(m);
        Assert.Eventually(() => r.Rt.Now("Online") is true && r.Rt.Now("Level") is (ushort)32768, "held");
        r.Rt.Set("Online", false); r.Rt.Set("Level", (ushort)7);
        Assert.Eventually(() => r.Rt.Now("Online") is true && r.Rt.Now("Level") is (ushort)32768, "put back after the program changed them");
        r.Load();
        Assert.Eventually(() => r.Rt.Now("Online") is true, "held again in the reloaded program");
        r.Rt.Set("Level", (ushort)9);
        Assert.Eventually(() => r.Rt.Now("Level") is (ushort)32768, "and put back there too");
        r.W.End(1, w.Id, Tess, "Tess");
        Assert.Eventually(() => r.Rt.Now("Online") is false && r.Rt.Now("Level") is (ushort)9, "the program's own values are back");
        r.Rt.Set("Online", true); r.Rt.Set("Online", false);
        Thread.Sleep(50);
        Assert.True(r.Rt.Now("Online") is false && !r.Slot.Hub.Attached, "nobody holds or listens any more");

        Assert.True(Refused(() => r.On(m with { Name = "b", Holds = [new("Nope", "1")] })).Message.Contains("no signal Nope"), "an unknown signal");
        Assert.True(Refused(() => r.On(m with { Name = "c", Holds = [new("Text", "x")] })).Message.Contains("Only digital and analog"), "text");
        Assert.True(Refused(() => r.On(m with { Name = "d", Holds = [new("Online", "maybe")] })).Message.Contains("Online"), "a value that doesn't fit");
    }

    [Test]
    public static void A_program_that_fights_a_held_signal_wins_and_the_page_says_so()
    {
        using var r = new Rig();
        r.On(new RunWithoutMode("", "Projector", Holds: [new("Online", "1")], EndWhenBack: false));
        Assert.Eventually(() => r.Rt.Now("Online") is true, "held");
        for (var i = 0; i <= 20; i++)
        {
            Assert.Eventually(() => r.Rt.Now("Online") is true, "put back " + i);
            r.Rt.Set("Online", false);
        }
        Thread.Sleep(50);
        Assert.True(r.Rt.Now("Online") is false && r.W.List(1).Single().Problems.Any(p => p.Contains("keeps changing Online")), "left alone, and said");
    }

    [Test]
    public static void It_ends_on_time_but_waits_for_a_lock_and_for_a_check()
    {
        using var r = new Rig();
        r.On(ComMode, 2);
        r.After(TimeSpan.FromMinutes(119));
        Assert.Equal(1, r.W.List().Count, "not yet");
        r.Locks.Lock(1, Tess, "gala", null);
        r.After(TimeSpan.FromMinutes(2)); r.After(TimeSpan.FromSeconds(2));
        Assert.True(r.W.List().Count == 1 && r.Noted.Count(n => n.Contains("workaround.wait")) == 1 && r.Noted[^1].Contains("until the slot is unlocked"), "waits, and says so once: " + string.Join("|", r.Noted));
        r.Locks.Unlock(1, Tess);
        r.Busy = "A check is running.";
        r.After(TimeSpan.FromSeconds(2));
        Assert.Equal(1, r.W.List().Count, "not under a check either");
        r.Busy = null;
        r.After(TimeSpan.FromSeconds(2));
        Assert.True(r.W.List().Count == 0 && r.Io.Diversions.Active.Count == 0 && r.Alerts.Active().Count == 0 && r.Noted[^1].Contains("its time was up"), "over: " + r.Noted[^1]);
    }

    [Test]
    public static void It_ends_when_a_device_that_was_away_accepts_connections_three_times()
    {
        using var r = new Rig { Up = true };
        r.On(TcpMode);
        void Look() { var n = r.Probes; r.After(TimeSpan.FromSeconds(11)); Assert.Eventually(() => r.Probes > n, "looked"); Thread.Sleep(5); }
        for (var i = 0; i < 5; i++) Look();
        Assert.True(r.W.List().Count == 1 && r.W.List()[0].Notes.Any(n => n.Contains("can't tell")), "it accepted connections all along: no sign of a repair");
        r.Up = false; Look();
        r.Up = true; Look(); Look();
        r.Up = false; Look();
        r.Up = true; Look(); Look();
        Assert.Equal(1, r.W.List().Count, "two in a row aren't enough");
        Look(); r.After(TimeSpan.FromSeconds(1));
        Assert.True(r.W.List().Count == 0 && r.Noted[^1].Contains("the device is back"), "three are: " + r.Noted.LastOrDefault());
    }

    [Test]
    public static void A_device_that_is_heard_itself_ends_it_and_a_stand_in_doesnt_count()
    {
        using var r = new Rig();
        r.On(ComMode with { EndWhenBack = true });
        void Look() { r.After(TimeSpan.FromSeconds(11)); Thread.Sleep(20); }
        Look();
        for (var i = 0; i < 5; i++) { lock (r.Got) r.Got.Clear(); r.Port.FromProgram("PWR?\r"); Assert.Eventually(() => { lock (r.Got) return r.Got.Count > 0; }, "stand-in"); Look(); }
        Assert.Equal(1, r.W.List().Count, "the stand-in's answers aren't the device");
        for (var i = 0; i < 4; i++) { r.Port.RecordRx("PWR=1\r"); Look(); }
        Assert.Equal(0, r.W.List().Count, "the device's own are");
    }

    [Test]
    public static void Never_two_for_one_device_and_refusals_change_nothing()
    {
        using var r = new Rig();
        var w = r.On(ComMode);
        Assert.True(Refused(() => r.On(ComMode with { Name = "again", Simulator = null, Guidance = "x" })) is { Reason: WorkaroundRefusal.Taken } e && e.Message.Contains("until 17:00"), "same device");
        Assert.Equal(WorkaroundRefusal.Taken, Refused(() => r.On(ComMode with { Device = "Beamer", Target = Com1 })).Reason, "same port under another name");
        r.W.End(1, w.Id, Tess, "Tess");

        r.Locks.Lock(1, Principal.ForRole(Role.Technician, "Olga", ""), null, null);
        Assert.Equal(WorkaroundRefusal.Locked, Refused(() => r.On(ComMode with { Name = "l" })).Reason, "locked by somebody else");
        r.Locks.Unlock(1, Principal.LocalMachine(""));
        r.Busy = "A check is running.";
        Assert.Equal(WorkaroundRefusal.Busy, Refused(() => r.On(ComMode with { Name = "k" })).Reason, "busy");
        r.Busy = null;
        r.Io.Simulators.Add(new SimDef { Name = "Mine", Kind = "com", Com = "COM-01", Rules = SimProfiles.Create("projector")!.Rules });
        Assert.True(Refused(() => r.On(ComMode with { Name = "m" })).Message.Contains("“Mine”"), "a simulator is there already");
        Assert.True(r.W.List().Count == 0 && r.Io.Diversions.Active.Count == 0 && r.Alerts.Active().Count == 0, "nothing half on");
        Assert.True(Bad(() => r.On(ComMode with { Name = "n", Simulator = null, Guidance = "x" }, 11)).Contains("at most 10 hours"), "longer than approved");
        Assert.Throws<KeyNotFoundException>(() => r.S.Start(1, "nope", null, null, Tess, "Tess"));
    }

    [Test]
    public static void An_answering_device_needs_a_second_yes_and_its_alert_stays_up_behind_a_stand_in()
    {
        using var r = new Rig();
        r.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Projector", Kind = "com", Target = "COM-01", ReplyWithinMs = 1000, Misses = 2 });
        var tick = new DeviceWatchAlerts(r.Alerts);
        bool Silent() => r.Alerts.Active().Any(a => a.Kind == "device.silent");
        r.Port.FromProgram("PWR?\r"); r.Port.RecordRx("PWR=1\r");
        Assert.Equal(WorkaroundRefusal.Answering, Refused(() => r.On(ComMode with { EndWhenBack = true })).Reason, "it is answering");
        Assert.True(!r.S.Start(1, r.S.Modes(1).Modes[0].Id, null, null, Tess, "Tess", true).EndsWhenBack, "anyway: then being back is no sign");
        r.W.End(1, r.W.List()[0].Id, Tess, "Tess");

        for (var i = 0; i < 3; i++) { r.Port.FromProgram("PWR?\r"); r.Now += TimeSpan.FromSeconds(2); }
        tick.Tick(r.P.Slots);
        Assert.True(Silent(), "the device went silent");
        var w = r.S.Start(1, r.S.Modes(1).Modes[0].Id, null, null, Tess, "Tess");
        lock (r.Got) r.Got.Clear();
        r.Port.FromProgram("PWR?\r");
        Assert.Eventually(() => { lock (r.Got) return r.Got.Count > 0; }, "the stand-in answers");
        tick.Tick(r.P.Slots);
        Assert.True(Silent() && r.Io.DeviceWatches.All[0].AnsweredBy != null, "that doesn't say that the device is back");
        r.W.End(1, w.Id, Tess, "Tess");
        tick.Tick(r.P.Slots);
        Assert.True(Silent() && r.Io.DeviceWatches.All[0].State == DeviceWatchState.NoData, "nor what the stand-in said before");
        r.Port.FromProgram("PWR?\r"); r.Port.RecordRx("PWR=1\r");
        tick.Tick(r.P.Slots);
        Assert.True(!Silent(), "the device itself does");
    }

    [Test]
    public static void It_survives_a_restart_and_a_torn_file_but_not_its_end()
    {
        var dir = Paths.TempData();
        DateTimeOffset now;
        using (var r = new Rig(dir)) { r.On(ComMode with { Holds = [new("Online", "1")] }); now = r.Now; }
        using (var r = new Rig(dir, now.AddHours(1)))
        {
            var w = r.W.List().Single();
            Assert.True(w.By == "Tess" && w.Why == "Lamp is broken" && w.Until == now.AddHours(5) && r.Alerts.Active().Single().Kind == "workaround", "on again, with its alert");
            r.Port.FromProgram("PWR?\r");
            Assert.Eventually(() => { lock (r.Got) return r.Got.Count > 0; }, "the stand-in answers again");
            Assert.Eventually(() => r.Rt.Now("Online") is true, "and the signal is held again");
        }
        using (var r = new Rig(dir, now.AddHours(6)))
            Assert.True(r.W.List().Count == 0 && r.W.EndedWhileOff.Single().Text.Contains("its time was up") && r.Io.Diversions.Active.Count == 0, "its time was up while OpenVP was off");
        File.WriteAllText(Path.Combine(dir, "workarounds", "active.json"), "{ torn");
        using (var r = new Rig(dir))
        {
            Assert.True(r.W.LoadError != null && r.W.List().Count == 0 && File.Exists(Path.Combine(dir, "workarounds", "active.json.bad")), "a torn file is kept and said");
            r.On(ComMode with { Name = "b" });
        }
        File.WriteAllText(Path.Combine(dir, "workarounds", "active.json"), """{"active":[null,{"id":"x","slot":99,"plan":{}},{"id":"y","slot":1,"plan":{"device":"P","title":"T","until":"2099-01-01T00:00:00Z","actions":[{"do":"explode"}]}}]}""");
        using (var r = new Rig(dir)) Assert.True(r.W.List().Count == 0 && r.W.EndedWhileOff.Any(e => e.Text.Contains("left out")), "what makes no sense is left out");
    }

    [Test]
    public static void Modes_are_checked_approved_by_name_and_survive_damage()
    {
        using var r = new Rig();
        Assert.True(Bad(() => r.Mode(new("", "P"))).Contains("does nothing"), "nothing to do");
        Assert.True(Bad(() => r.Mode(ComMode with { Kind = "udp", Target = "10.0.0.5:23" })).Contains("UDP"), "udp");
        Assert.True(Bad(() => r.Mode(ComMode with { Simulator = null, Spare = "10.0.0.5:1" })).Contains("COM port"), "a COM port has no spare address");
        Assert.True(Bad(() => r.Mode(TcpMode with { Simulator = null, Spare = "sim:x" })).Contains("host:port"), "a spare is an address");
        Assert.True(Bad(() => r.Mode(TcpMode with { Simulator = null, Spare = Proj })).Contains("own address"), "not itself");
        Assert.True(Bad(() => r.Mode(TcpMode with { Spare = "10.0.0.6:1" })).Contains("not both"), "one of the two");
        Assert.True(Bad(() => r.Mode(ComMode with { Hours = 20 })).Contains("not more than"), "usual over longest");
        Assert.True(Bad(() => r.Mode(ComMode with { MaxHours = 1000 })).Contains("336"), "two weeks at most");
        Assert.True(Bad(() => r.Mode(new("", "P", Guidance: "x"))).Contains("when it is back"), "can't see it come back");
        Assert.True(Bad(() => r.Mode(ComMode with { Guidance = "a\nb" })).Contains("line breaks"), "one line");
        Assert.True(Bad(() => r.Mode(ComMode with { Holds = [new("a", "1"), new("A", "0")] })).Contains("twice"), "held twice");

        var m = r.Mode(ComMode);
        Assert.True(m.ApprovedBy == "Ingrid" && m.ApprovedAt == r.Now, "approved");
        Assert.True(Bad(() => r.Mode(ComMode)).Contains("name of its own"), "two of one name");
        Assert.True(r.S.Save(1, m with { Id = "nope" }, "x") == null && r.S.Modes(2).Modes.Count == 0, "only what is there");
        var w = r.S.Start(1, m.Id, 1, null, Tess, "Tess");
        Assert.True(Bad(() => r.S.Extend(1, w.Id, 11, Tess, "Tess")).Contains("at most 10"), "not longer than approved");
        Assert.Equal(r.Now.AddHours(9), r.S.Extend(1, w.Id, 9, Tess, "Tess")!.Until, "another end");
        Assert.True(r.S.Delete(1, m.Id) && r.W.List().Count == 1 && Bad(() => r.S.Extend(1, w.Id, 9, Tess, "Tess")).Contains("deleted"), "what is on goes on, but not for longer");

        r.Mode(ComMode);
        var f = Path.Combine(r.Io.Folder, "runwithout.json");
        File.WriteAllText(f, "{ torn");
        Assert.True(r.S.Modes(1) is { Modes.Count: 0, Error: not null }, "unreadable, and said");
        r.Mode(ComMode);
        Assert.True(File.ReadAllText(f + ".bad") == "{ torn" && r.S.Modes(1) is { Modes.Count: 1, Error: null }, "the old file is kept");
    }

    [Test]
    public static void A_check_that_passes_meanwhile_is_amber_and_the_room_status_says_why()
    {
        using var r = new Rig();
        using var checks = new RoomCheckService(r.P, r.Locks, alerts: r.Alerts, clock: () => r.Now) { WorkingAround = r.W.Summary };
        using var status = new RoomStatusService(r.P, checks, clock: () => r.Now, zone: TimeZoneInfo.Utc, autoStart: false) { WorkingAround = r.W.Summary };
        RoomCheck Check(string name, string expect) => checks.Store.Add(1, new RoomCheck { Name = name, Suite = $$"""{"name":"x","tests":[{"name":"t","steps":[{"expect":"toggle_press","value":{{expect}},"timeoutMs":20}]}]}""" }).Check;
        var good = Check("Good", "false");
        RoomCheckRun Run(RoomCheck c) => checks.RunAsync(new RoomCheckRequest(1, c.Id, Who: "Sam")).GetAwaiter().GetResult();
        Assert.Equal("green", Run(good).Status, "green before");
        var w = r.On(ComMode);
        Assert.True(checks.Health(1) is { Status: "amber" } h && h.Reason.Contains("Running without the projector"), "the old green counts no more");
        var run = Run(good);
        Assert.True(run.Status == "amber" && run.Passed == 1 && run.Reason.Contains("without the projector"), "passed, but amber: " + run.Reason);
        var row = status.Build();
        Assert.True(row.Headline == "The room is running with a workaround" && row.Rooms[0].Text.Single() == "running without the projector until 17:00", row.Headline + ": " + string.Join("|", row.Rooms[0].Text));
        Assert.True(status.Text(row).StartsWith("Running with a workaround"), status.Text(row));
        var bad = Check("Bad", "true");
        Assert.Equal("red", Run(bad).Status, "a failure is still a failure");
        checks.Store.Delete(1, bad.Id);
        r.W.End(1, w.Id, Tess, "Tess");
        Assert.True(checks.Health(1).Status == "amber", "it has to be checked again");
        Assert.Equal("green", Run(good).Status, "and is green again");
        Assert.True(status.Build().AllWell, "all well");
    }

    [Test]
    public static void Sources_that_need_the_device_arent_offered()
    {
        using var r = new Rig();
        using var rooms = new RoomModels(r.P, TimeSpan.FromMilliseconds(1)) { Around = r.W.Around };
        var m = rooms.Save(1, new RoomModel("Boardroom", "", [new("source", "command", null, [new RoomValue("Laptop 1", "Src"), new RoomValue("Camera", "Src2")])]));
        rooms.Confirm(1, m.AllRoles().Select(x => x.Ref).ToList(), "Sam");
        RoomPlan Plan(string s) => rooms.Plan(1, new RoomActionRequest("select", null, s));
        Assert.True(Plan("laptop1").Ok && rooms.State(1).Workaround == null, "before");
        r.On(ComMode with { HiddenSources = ["laptop-1"] });
        Assert.True(!Plan("laptop1").Ok && Plan("laptop1") is { Steps.Count: 0 } p && p.Text.Contains("isn't available now") && Plan("Camera").Ok, "refused, the others not: " + Plan("laptop1").Text);
        Assert.Equal("Camera", string.Join(",", rooms.Actions(1).Single().Values), "not offered");
        Assert.True(rooms.State(1) is { HiddenSources.Count: 1 } s && s.Text.Contains("Running without the projector until 17:00"), "the state says so");
    }

    [Test]
    public static void A_one_off_needs_a_reason_and_an_end_isnt_kept_as_a_mode_and_comes_back_after_a_restart()
    {
        using var r = new Rig();
        Assert.True(Bad(() => r.S.StartOnce(1, ComMode, " ", Tess, "Tess")).Contains("the reason"), "no reason");
        Bad(() => r.S.StartOnce(1, ComMode with { Hours = 15 * 24 }, "x", Tess, "Tess"));
        Bad(() => r.S.StartOnce(1, ComMode with { Hours = double.NaN }, "x", Tess, "Tess"));
        Bad(() => r.S.StartOnce(1, new RunWithoutMode("", "Projector"), "x", Tess, "Tess"));
        Assert.True(r.W.List().Count == 0 && r.Io.Diversions.Active.Count == 0, "nothing was changed");
        var w = r.S.StartOnce(1, ComMode with { Hours = 100, Holds = [new("Online", "1")] }, "Lamp", Tess, "Tess");
        Assert.True(w is { Source: "one-off", SourceId: null, Why: "Lamp", By: "Tess" } && w.Text.StartsWith("Running with a workaround for the projector until Sun 8 Mar 16:00") && r.S.Modes(1).Modes.Count == 0, w.Text);
        Assert.Equal(WorkaroundRefusal.Taken, Refused(() => r.On(ComMode)).Reason, "not next to another one for the device");
        Assert.True(r.S.Extend(1, w.Id, 200, Tess, "Tess") != null, "another end, without a mode's limit");
        Assert.Eventually(() => Equals(r.Rt.Now("Online"), true), "held");
        r.W.Dispose();
        using var again = new Rig(r.Dir, r.Now.AddHours(1));
        Assert.True(again.W.List(1).Single() is { Source: "one-off", Why: "Lamp" } && again.Io.Diversions.Active.Count == 1, "back after a restart");
        Assert.True(again.W.End(1, w.Id, Tess, "Tess") && again.Io.Diversions.Active.Count == 0, "and undone");
    }

    [Test]
    public static void People_are_reminded_before_the_end_once_each_time_and_again_after_another_end()
    {
        using var r = new Rig();
        List<string> Reminders() => r.Alerts.History().Where(a => a.Key.Contains(":ends:")).Select(a => a.Message).ToList();
        var w = r.S.StartOnce(1, ComMode with { Hours = 72 }, "Lamp", Tess, "Tess");
        r.Alerts.Acknowledge(r.Alerts.Active().Single().Id, "Sam");
        r.After(TimeSpan.FromHours(47));
        Assert.True(Reminders().Count == 0 && r.W.List(1).Single().Ending == null, "not yet");
        r.After(TimeSpan.FromHours(1.5)); r.After(TimeSpan.FromMinutes(1));
        Assert.True(Reminders() is { Count: 1 } one && one[0].Contains("talks to the device itself again") && one[0].Contains("Tess switched it on: Lamp"), "a day before, once: " + string.Join("|", Reminders()));
        Assert.True(r.W.List(1).Single().Ending!.Contains("ends soon") && r.Noted.Count(n => n.Contains("workaround.remind")) == 1, "on the page and in the feed");
        r.After(TimeSpan.FromHours(22.75));
        Assert.True(Reminders().Count == 2 && r.Alerts.History()[0].Deliveries.Any(d => d.Status != "suppressed"), "an hour before, though the first alert was acknowledged");
        r.W.Extend(1, w.Id, r.Now.AddHours(5), Tess, "Tess");
        r.After(TimeSpan.FromMinutes(1));
        Assert.True(Reminders().Count == 2 && r.W.List(1).Single().Ending == null, "another end: nothing to remind of");
        r.After(TimeSpan.FromHours(4.2));
        Assert.Equal(3, Reminders().Count, "reminded again");
        r.W.Dispose();
        using var again = new Rig(r.Dir, r.Now.AddMinutes(1));
        again.W.Tick();
        Assert.True(!again.Noted.Any(n => n.Contains("remind")) && again.W.List(1).Single().Ending != null, "not twice after a restart");
        again.After(TimeSpan.FromHours(1));
        Assert.True(again.W.List().Count == 0, "over");
        again.S.StartOnce(1, ComMode with { Hours = 0.5 }, "x", Tess, "Tess");
        again.After(TimeSpan.FromMinutes(19)); Assert.True(!again.Noted.Any(n => n.Contains("remind")), "a short one");
        again.After(TimeSpan.FromMinutes(2)); Assert.True(again.Noted.Any(n => n.Contains("remind")), "ten minutes before");
    }

    [Test]
    public static void What_a_workaround_may_hide_isnt_called_good_by_checks_suites_reports_or_the_fleet_board()
    {
        using var r = new Rig();
        using var checks = new RoomCheckService(r.P, r.Locks, alerts: r.Alerts, clock: () => r.Now) { WorkingAround = r.W.Summary };
        using var status = new RoomStatusService(r.P, checks, clock: () => r.Now, zone: TimeZoneInfo.Utc, autoStart: false) { WorkingAround = r.W.Summary };
        var fleet = new OpenVP.Core.Hub.FleetReporter(r.P, checks, clock: () => r.Now) { WorkingAround = r.W.Summary };
        const string Json = """{"name":"x","tests":[{"name":"t","steps":[{"expect":"toggle_press","value":false,"timeoutMs":20}]}]}""";
        OpenVP.Core.Testing.SuiteResult Suite() => OpenVP.Core.Testing.TestSuiteRunner.RunAsync(OpenVP.Core.Testing.TestSuite.Parse(Json), r.Slot, new() { WorkingAround = r.W.Summary }).GetAwaiter().GetResult();
        Assert.True(Suite().Workaround == null && checks.HeldBack(1).Count == 0, "nothing is on");
        var w = r.S.StartOnce(1, ComMode, "Lamp", Tess, "Tess");
        Assert.True(fleet.Build(null).Rooms!.Single().Reason is var none && none.StartsWith("The room is running with a workaround: Running with a workaround for the projector") && none.EndsWith("No room check is set up."), "the board: " + none);
        var c = checks.Store.Add(1, new RoomCheck { Name = "Morning", Suite = Json }).Check;
        checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult();
        Assert.Equal("Morning", string.Join(",", checks.HeldBack(1)), "held back");
        var s = Suite();
        Assert.True(s.Passed && s.Workaround!.Contains("the projector") && OpenVP.Core.Testing.TestReports.Text(s).Contains("PASSED WITH A WORKAROUND"), "a suite says so");
        var report = OpenVP.Core.Reports.EvidenceReport.Of(s, r.Slot, "Sam", "mcp");
        Assert.True(report.Verdict == OpenVP.Core.Reports.EvidenceReport.Unknown && report.Reason.Contains("workaround"), "its report isn't a pass: " + report.Verdict);
        r.W.End(1, w.Id, Tess, "Tess");
        Assert.True(checks.HeldBack(1).Count == 0 && checks.Health(1) is { Status: "amber" } h && h.Reason.Contains("Run it again") && !h.Reason.Contains("is running with"), "afterwards: " + checks.Health(1).Reason);
        Assert.Equal("it was last checked while a workaround was on, so it has to be checked again", status.Build().Rooms[0].Text.Single(), "in plain words");
    }
}
