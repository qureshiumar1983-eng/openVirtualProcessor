using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Lpz;
using static OpenVP.Tests.LpzTests;

namespace OpenVP.Tests;

/// <summary>Watched devices: telling "not answering" from "no data" out of the program's own traffic, connections, reply times, alerts and saving.</summary>
public static class DeviceWatchTests
{
    private const string Com1 = "IP-ID-11/Slot-08/COM-01", Dsp = "10.0.0.5:23";

    private sealed class FakeRuntime : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => "fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Array.Empty<SignalInfo>();
        public bool TrySetSignal(string name, object value) => false;
    }

    /// <summary>A running program with one COM port, a clock wound by hand, and an alert engine.</summary>
    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly FakeDispatcher Sent = new();
        public readonly AlertEngine Engine;
        public readonly DeviceWatchAlerts Alerts;
        public PortChannel Port = null!;

        public Rig()
        {
            P = new Processor(Dir, 2);
            W.UseClock(() => Now);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Engine = new AlertEngine(() => cfg, Sent, null, () => Now, TimeZoneInfo.Utc);
            Alerts = new DeviceWatchAlerts(Engine);
            Run();
        }

        public ProgramSlot Slot => P.Slot(1);
        public SlotIo Io => Slot.Io;
        public DeviceWatches W => Io.DeviceWatches;
        public void Run() { Slot.Load("x", new FakeRuntime()); Slot.Start(); Port = Io.Ports.Open(Com1, "COM 1", _ => { }); }
        public void Ms(int ms) => Now += TimeSpan.FromMilliseconds(ms);
        public void Tick() => Alerts.Tick(P.Slots);
        public DeviceWatchView Get(string name) => W.Find(name) ?? throw new AssertException("no watch " + name);
        public void Dispose() { Engine.Dispose(); P.Dispose(); }
    }

    private static DeviceWatchDef Display(Action<DeviceWatchDef>? change = null)
    {
        var d = new DeviceWatchDef { Name = "Boardroom display", Kind = "com", Target = "COM-01", ReplyWithinMs = 1000, Misses = 3 };
        change?.Invoke(d);
        return d;
    }

    private static DeviceWatchDef DspWatch() => new() { Name = "Rack DSP", Kind = "tcp", Target = Dsp, ReplyWithinMs = 1000, Misses = 3, ClosedForSeconds = 60 };
    private static void Say(SocketRecord r, string text, bool sent) { var b = Encoding.Latin1.GetBytes(text); if (sent) r.Sent(b, 0, b.Length); else r.Received(b, 0, b.Length); }

    [Test]
    public static void Nobody_talking_is_no_data_and_only_sends_in_a_row_without_an_answer_flag_the_device()
    {
        using var r = new Rig();
        r.W.Add(Display());
        r.Ms(3_600_000);
        Assert.Equal(DeviceWatchState.NoData, r.Get("Boardroom display").State, "an hour of silence nobody caused is no data");

        r.Port.FromProgram("PWR?\r"); r.Ms(200); r.Port.RecordRx("ON\r");
        Assert.Equal(DeviceWatchState.Healthy, r.Get("Boardroom display").State, "it answered");

        for (var i = 0; i < 2; i++) { r.Port.FromProgram("PWR?\r"); r.Ms(1500); }
        Assert.Equal(DeviceWatchState.Healthy, r.Get("Boardroom display").State, "two misses aren't three");
        r.Port.FromProgram("PWR?\r"); r.Ms(1000);
        Assert.Equal(DeviceWatchState.Healthy, r.Get("Boardroom display").State, "the third still has its last moment");
        r.Ms(1);
        var v = r.Get("Boardroom display");
        Assert.Equal(DeviceWatchState.NotAnswering, v.State, "third miss");
        Assert.Equal("no-reply", v.Reason, "why");
        Assert.Equal(3, v.MissedInARow, "misses");
        Assert.True(v.Detail.Contains("last 3 sends") && v.Detail.Contains("1 s"), v.Detail);

        r.Port.FromProgram("PWR?\r"); r.Ms(100); r.Port.RecordRx("ON\r");
        v = r.Get("Boardroom display");
        Assert.Equal(DeviceWatchState.Healthy, v.State, "one answer in time clears it");
        Assert.Equal(5L, v.Sends, "sends"); Assert.Equal(2L, v.Answered, "answered"); Assert.Equal(3L, v.Missed, "missed");
    }

    [Test]
    public static void An_answer_between_misses_starts_the_count_again()
    {
        using var r = new Rig();
        r.W.Add(Display());
        for (var i = 0; i < 6; i++)
        {
            r.Port.FromProgram("A"); r.Ms(1500); r.Port.FromProgram("B"); r.Ms(1500);
            r.Port.FromProgram("C"); r.Ms(100); r.Port.RecordRx("ok"); r.Ms(1000);
        }
        var v = r.Get("Boardroom display");
        Assert.Equal(DeviceWatchState.Healthy, v.State, "never three in a row");
        Assert.Equal(12L, v.Missed, "all misses are counted");
    }

    [Test]
    public static void A_late_answer_does_not_clear_it_and_is_counted_as_late()
    {
        using var r = new Rig();
        r.W.Add(Display());
        for (var i = 0; i < 3; i++) { r.Port.FromProgram("A"); r.Ms(1500); r.Port.RecordRx("slow"); r.Ms(1000); }
        var v = r.Get("Boardroom display");
        Assert.Equal(DeviceWatchState.NotAnswering, v.State, "always slower than allowed");
        Assert.Equal(3L, v.Late, "late replies"); Assert.Equal(0, v.ReplyTimes.Count, "no reply time is made up for them");
        Assert.Equal(r.Now.AddMilliseconds(-1000), v.LastReply!.Value, "but it was heard");
    }

    [Test]
    public static void A_command_sent_in_pieces_is_one_send_and_text_typed_by_a_person_is_not_an_answer()
    {
        using var r = new Rig();
        r.W.Add(Display(d => d.Misses = 2));
        foreach (var c in "PWR?\r") { r.Port.FromProgram(c.ToString()); r.Ms(2); }
        r.Ms(1500);
        var v = r.Get("Boardroom display");
        Assert.Equal(1L, v.Sends, "one send"); Assert.Equal(1, v.MissedInARow, "one miss");
        r.Port.FromProgram("PWR?\r");
        Assert.True(r.Port.ToProgramRx("ON\r", "terminal"), "typed in the terminal");
        r.Ms(1500);
        Assert.Equal(DeviceWatchState.NotAnswering, r.Get("Boardroom display").State, "the terminal isn't the display");
        r.Port.FromProgram("PWR?\r"); r.Ms(5); r.Port.ToProgramRx("ON\r", "simulator");
        Assert.Equal(DeviceWatchState.Healthy, r.Get("Boardroom display").State, "a simulator stands in for the device");
    }

    [Test]
    public static void Fast_exchanges_are_separate_sends_and_a_reply_noted_before_its_send_is_not_a_miss()
    {
        using var r = new Rig();
        r.W.Add(DspWatch());
        var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp); s.Connected();
        for (var i = 0; i < 5; i++) { Say(s, "get\r", true); r.Ms(4); Say(s, "ok\r", false); r.Ms(1); }
        Assert.Equal(5L, r.Get("Rack DSP").Answered, "5 ms apart, each answered");
        r.Ms(5000);
        for (var i = 0; i < 4; i++) { Say(s, "ok\r", false); r.Ms(1); Say(s, "get\r", true); r.Ms(5000); }   // the socket thread won the race
        Assert.Equal(0, r.Get("Rack DSP").MissedInARow, "answered all the same");
        for (var i = 0; i < 3; i++) { Say(s, "get\r", true); r.Ms(5000); }
        Assert.Equal(DeviceWatchState.NotAnswering, r.Get("Rack DSP").State, "really silent now");
    }

    [Test]
    public static void Reply_times_give_median_and_worst_over_a_bounded_window_and_can_be_read_from_where_you_left_off()
    {
        using var r = new Rig();
        var id = r.W.Add(Display()).Watch.Id;
        Assert.True(r.Get("Boardroom display").ReplyTimes is { Count: 0, MedianMs: null, WorstMs: null }, "nothing yet");
        foreach (var ms in new[] { 100, 900, 20, 60 }) { r.Port.FromProgram("A"); r.Ms(ms); r.Port.RecordRx("a"); r.Ms(100); }
        var t = r.Get("Boardroom display").ReplyTimes;
        Assert.Equal(80.0, t.MedianMs!.Value, "median of 20 60 100 900"); Assert.Equal(900.0, t.WorstMs!.Value, "worst"); Assert.Equal(60.0, t.LastMs!.Value, "last");
        var got = r.W.ReplyTimes(id);
        Assert.Equal("100,900,20,60", string.Join(",", got.Select(x => x.Ms)), "in order");
        Assert.Equal(1, r.W.ReplyTimes(id, got[2].Seq).Count, "only the newer one");
        for (var i = 0; i < 500; i++) { r.Port.FromProgram("A"); r.Ms(10); r.Port.RecordRx("a"); r.Ms(100); }
        t = r.Get("Boardroom display").ReplyTimes;
        Assert.Equal(DeviceWatches.MaxReplyTimes, t.Count, "bounded"); Assert.Equal(10.0, t.WorstMs!.Value, "the old worst has left the window");
        Assert.Equal(504L, r.W.ReplyTimes(id)[^1].Seq, "numbers keep going up");
        Assert.Equal(0, r.W.ReplyTimes("nope").Count, "unknown watch");
    }

    [Test]
    public static void A_healthy_device_nobody_asks_any_more_goes_back_to_no_data()
    {
        using var r = new Rig();
        r.W.Add(Display(d => d.NoDataAfterMinutes = 10));
        r.Port.FromProgram("A"); r.Ms(50); r.Port.RecordRx("a");
        r.Ms(9 * 60_000);
        Assert.Equal(DeviceWatchState.Healthy, r.Get("Boardroom display").State, "9 min");
        r.Ms(2 * 60_000);
        Assert.Equal(DeviceWatchState.NoData, r.Get("Boardroom display").State, "11 min");
    }

    [Test]
    public static void A_refused_connection_is_flagged_after_its_time_however_often_the_program_tries()
    {
        using var r = new Rig();
        r.W.Add(DspWatch());
        for (var i = 0; i < 11; i++)
        {
            var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp);
            r.Ms(10); s.Close("connect failed"); r.Ms(4990);
        }
        Assert.Equal(DeviceWatchState.NoData, r.Get("Rack DSP").State, "55 s");
        r.Ms(5000);
        var v = r.Get("Rack DSP");
        Assert.Equal(DeviceWatchState.NotAnswering, v.State, "60 s"); Assert.Equal("closed", v.Reason, "why"); Assert.Equal("connect failed", v.Connection, "connection");
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp).Connected();
        v = r.Get("Rack DSP");
        Assert.Equal(DeviceWatchState.NoData, v.State, "connected, but it has said nothing yet"); Assert.Equal("connected", v.Connection, "connection");
    }

    [Test]
    public static void Who_hung_up_matters_and_a_second_connection_keeps_it_up()
    {
        using var r = new Rig();
        var id = r.W.Add(DspWatch()).Watch.Id;
        SocketRecord Up() { var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp); s.Connected(); return s; }

        Up().Close("closed"); r.Ms(120_000);
        Assert.Equal(DeviceWatchState.NoData, r.Get("Rack DSP").State, "the program hung up on purpose");
        var a = Up(); var b = Up(); a.Close("closed by remote"); r.Ms(120_000);
        Assert.Equal("connected", r.Get("Rack DSP").Connection, "the other one is still up");
        b.Close("closed by remote"); r.Ms(61_000);
        Assert.Equal(DeviceWatchState.NotAnswering, r.Get("Rack DSP").State, "the device hung up");

        r.W.Update(id, DspWatch() with { ClosedForSeconds = 0 });
        Assert.Equal(DeviceWatchState.NoData, r.Get("Rack DSP").State, "0 leaves the connection out of it");
        r.W.Update(id, DspWatch() with { ClosedByProgramCounts = true });
        Up().Close("closed"); r.Ms(61_000);
        Assert.Equal(DeviceWatchState.NotAnswering, r.Get("Rack DSP").State, "asked to count that too");
        // An attempt that hangs with no answer at all counts from its start.
        Up(); r.Io.ProgramUnloaded();
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp); r.Ms(61_000);
        Assert.Equal(DeviceWatchState.NotAnswering, r.Get("Rack DSP").State, "connecting for a minute");
    }

    [Test]
    public static void An_alert_is_raised_once_with_the_facts_and_cleared_when_the_device_answers()
    {
        using var r = new Rig();
        var id = r.W.Add(Display(d => d.Severity = AlertSeverity.Critical)).Watch.Id;
        r.Port.FromProgram("PWR?\r"); r.Ms(200); r.Port.RecordRx("ON\r"); r.Tick();
        Assert.Equal(0, r.Sent.Count, "healthy");
        for (var i = 0; i < 3; i++) { r.Port.FromProgram("secret-password\r"); r.Ms(1500); r.Tick(); }
        r.Ms(1000); r.Tick(); r.Tick();
        Assert.Equal(1, r.Sent.Count, "one message, not one a second");
        var n = r.Sent.Sent[0].Note;
        Assert.Equal(AlertKinds.DeviceSilent, n.Kind, "kind"); Assert.Equal($"device.silent:1:{id}", n.Key, "key"); Assert.Equal(AlertSeverity.Critical, n.Severity, "severity");
        Assert.True(n.Title.Contains("Boardroom display isn't answering"), n.Title);
        Assert.Equal("COM-01", n.Facts.First(f => f.Key == "COM port").Value, "port"); Assert.Equal("3", n.Facts.First(f => f.Key == "Unanswered in a row").Value, "misses");
        Assert.True(n.Facts.Any(f => f.Value.Contains("usually 200 ms")), "reply time before");
        Assert.True(!JsonSerializer.Serialize(n).Contains("secret-password"), "what was sent never leaves in an alert");
        Assert.True(AlertKinds.IsKnown(n.Kind), "rules can name the kind");

        r.Port.FromProgram("PWR?\r"); r.Ms(100); r.Port.RecordRx("ON\r"); r.Tick();
        Assert.Equal("resolved", r.Sent.Sent[1].Note.Event, "cleared");
        Assert.True(r.Sent.Sent[1].Note.Text.Contains("answering again"), r.Sent.Sent[1].Note.Text);
        Assert.Equal(0, r.Engine.Active().Count, "none active");
    }

    [Test]
    public static void Unloading_removing_or_turning_a_watch_off_clears_its_alert()
    {
        using var r = new Rig();
        void Silence() { r.Ms(20 * 60_000); /* past the repeat time, so it is sent again */ for (var i = 0; i < 3; i++) { r.Port.FromProgram("A"); r.Ms(1500); } r.Tick(); Assert.Equal(1, r.Engine.Active().Count, "alert is up"); }
        string Last() => r.Sent.Sent[^1].Note.Text;
        var id = r.W.Add(Display()).Watch.Id;

        Silence(); r.Slot.Unload(); r.Tick();
        Assert.Equal(0, r.Engine.Active().Count, "program gone"); Assert.True(Last().Contains("program stopped"), Last());
        Assert.Equal(DeviceWatchState.Stopped, r.Get("Boardroom display").State, "stopped");
        r.Run();
        Assert.Equal(DeviceWatchState.NoData, r.Get("Boardroom display").State, "a new program starts clean");

        Silence(); r.W.Update(id, Display(d => d.Enabled = false)); r.Tick();
        Assert.Equal(0, r.Engine.Active().Count, "turned off"); Assert.Equal(DeviceWatchState.Off, r.Get("Boardroom display").State, "off"); Assert.True(!r.W.Active, "costs nothing");
        r.W.Update(id, Display());
        Assert.Equal(DeviceWatchState.NoData, r.Get("Boardroom display").State, "on again, from nothing");

        Silence(); Assert.True(r.W.Remove(id), "removed"); r.Tick();
        Assert.Equal(0, r.Engine.Active().Count, "removed"); Assert.True(Last().Contains("no longer watched"), Last());
        Assert.True(!r.W.Remove(id), "only once");
    }

    [Test]
    public static void The_monitor_loop_raises_it()
    {
        using var r = new Rig();
        r.W.Add(Display());
        using var loop = new MonitorLoop(r.P, r.Engine, () => new AlertConfig(), null, () => 100_000, () => r.Now, autoStart: false);
        for (var i = 0; i < 3; i++) { r.Port.FromProgram("A"); r.Ms(1500); }
        loop.Tick();
        Assert.True(r.Engine.Active().Any(a => a.Kind == AlertKinds.DeviceSilent && a.Slot == 1), "raised from the once-a-second pass");
    }

    [Test]
    public static void Suggestions_list_what_the_program_uses_and_nobody_watches()
    {
        using var r = new Rig();
        r.Io.Ports.Open("IP-ID-11/Slot-08/COM-02", "COM 2", _ => { });
        r.Port.FromProgram("A"); r.Port.RecordRx("b");
        for (var i = 0; i < 2; i++) { var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp); s.Connected(); Say(s, "hello", true); s.Close(); }
        r.Io.Sockets.Open("UDPServer", "server", "udp", "0.0.0.0:9", "10.0.0.6:9").Connected();
        r.Io.Sockets.Open("UDPServer", "server", "udp", "0.0.0.0:9", "255.255.255.255:9").Connected();
        r.Io.Sockets.Open("UDPServer", "server", "udp", "0.0.0.0:9", "239.1.2.3:9").Connected();
        r.Io.Sockets.Open("TCPServer connection", "server", "tcp", "10.0.0.1:80", "10.0.0.9:51234").Connected();
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", "fe80::5:4999").Connected();
        var got = r.W.Suggest();
        Assert.Equal($"com {Com1}|tcp {Dsp}|udp 10.0.0.6:9|tcp [fe80::5]:4999|com IP-ID-11/Slot-08/COM-02",
            string.Join("|", got.OrderBy(s => s.Target == Com1 ? 0 : s.Target == Dsp ? 1 : s.Kind == "udp" ? 2 : s.Kind == "tcp" ? 3 : 4).Select(s => $"{s.Kind} {s.Target}")), "one line each, no broadcast, multicast or callers");
        Assert.Equal(Com1, got[0].Target, "what answers comes first"); Assert.True(got[0].HasAnswered, "answered");
        Assert.Equal(10L, got.Single(s => s.Target == Dsp).BytesSent, "both connections"); Assert.True(!got.Single(s => s.Target == Dsp).HasAnswered, "never answered");

        foreach (var s in got) r.W.Add(new DeviceWatchDef { Kind = s.Kind, Target = s.Target });
        Assert.Equal(0, r.W.Suggest().Count, "every suggestion can be watched as it is, and then goes away");
        Assert.Equal("connected", r.Get("[fe80::5]:4999").Connection, "a connection that was already up is picked up");
    }

    [Test]
    public static void A_short_port_name_must_be_the_only_one_and_the_problem_is_said()
    {
        using var r = new Rig();
        r.W.Add(Display()); r.W.Add(Display(d => { d.Name = "Typo"; d.Target = "COM-09"; }));
        Assert.True(r.Get("Typo").Detail.Contains("hasn't opened a COM port called COM-09"), r.Get("Typo").Detail);
        r.Io.Ports.Open("IP-ID-12/Slot-08/COM-01", "other", _ => { });
        r.Port.FromProgram("A");
        Assert.Equal(0L, r.Get("Boardroom display").Sends, "not guessed");
        Assert.True(r.Get("Boardroom display").Detail.Contains("more than one port"), r.Get("Boardroom display").Detail);
    }

    [Test]
    public static void Bad_settings_are_refused_with_a_reason_and_change_nothing()
    {
        using var r = new Rig();
        void No(DeviceWatchDef d, string says) { var e = Assert.Throws<ArgumentException>(() => r.W.Add(d)); Assert.True(e.Message.Contains(says), e.Message); }
        No(Display(d => d.Kind = "ir"), "com, tcp or udp"); No(Display(d => d.Target = " "), "Name the COM port");
        No(DspWatch() with { Target = "10.0.0.5" }, "host:port"); No(DspWatch() with { Target = "10.0.0.5:70000" }, "host:port");
        No(Display(d => d.ReplyWithinMs = 5), "100 ms"); No(Display(d => d.Misses = 0), "1 to 100"); No(Display(d => d.Severity = (AlertSeverity)9), "Severity");
        var id = r.W.Add(Display()).Watch.Id;
        No(Display(d => d.Target = "com-01"), "already watched as");
        Assert.Throws<ArgumentException>(() => r.W.Update(id, Display(d => d.Misses = 0)));
        Assert.Equal(3, r.Get("Boardroom display").Watch.Misses, "unchanged");
        Assert.True(r.W.Update("nope", Display(d => d.Target = "COM-02")) == null, "unknown id");
        for (var i = 1; i < DeviceWatches.MaxPerSlot; i++) r.W.Add(DspWatch() with { Target = "10.0.1.1:" + (1000 + i) });
        No(DspWatch(), "At most");
    }

    [Test]
    public static void Watches_are_saved_per_slot_and_come_back_with_a_snapshot()
    {
        using var r = new Rig();
        r.W.Add(Display(d => d.Severity = AlertSeverity.Critical)); r.W.Add(DspWatch() with { Target = "[fe80::5]:23" });
        using (var again = new Processor(r.Dir, 2))
        {
            Assert.Equal(2, again.Slot(1).Io.DeviceWatches.All.Count, "read back"); Assert.Equal(0, again.Slot(2).Io.DeviceWatches.All.Count, "the other slot has none");
            Assert.True(again.Slot(1).Io.DeviceWatches.Find("Boardroom display")!.Watch is { Severity: AlertSeverity.Critical, ReplyWithinMs: 1000 }, "settings");
            Assert.True(again.Slot(1).Io.DeviceWatches.LoadError == null, "no complaints");
        }
        var snaps = new SlotSnapshots(r.Dir);
        var snap = snaps.Take(1, "x", "x.dll", SlotSnapshots.Manual) ?? throw new AssertException("snapshot");
        r.Port.FromProgram("A"); r.Ms(30); r.Port.RecordRx("b");
        r.W.Remove(r.Get("Rack DSP").Watch.Id);
        snaps.Restore(1, snap.Id); r.Io.Reload();
        Assert.Equal(2, r.W.All.Count, "back"); Assert.Equal(1L, r.Get("Boardroom display").Answered, "the one that stayed kept what it saw");
    }

    [Test]
    public static void A_damaged_file_keeps_what_can_be_read_and_never_stops_the_slot()
    {
        using var r = new Rig();
        var f = Path.Combine(r.Io.Folder, "watches.json");
        Directory.CreateDirectory(r.Io.Folder);
        File.WriteAllText(f, "{\"watches\":[null,{\"id\":\"a\",\"name\":\"Good\",\"kind\":\"com\",\"target\":\"COM-01\"},{\"kind\":\"tcp\",\"target\":\"nowhere\"},{\"id\":\"a\",\"kind\":\"udp\",\"target\":\"h:1\"}]}");
        r.Io.Reload();
        Assert.Equal(2, r.W.All.Count, "the good ones"); Assert.Equal(2, r.W.All.Select(v => v.Watch.Id).Distinct().Count(), "with ids of their own");
        Assert.True(r.W.LoadError!.Contains("left out"), "says so");
        foreach (var bad in new[] { "{ not json", "", "null", "{\"watches\":null}" })
        {
            File.WriteAllText(f, bad); r.Io.Reload();
            Assert.Equal(0, r.W.All.Count, "nothing from: " + bad);
        }
        r.W.Add(Display()); r.Io.Reload();
        Assert.Equal(1, r.W.All.Count, "works again"); Assert.True(r.W.LoadError == null, "and reads back");
    }

    [Test]
    public static void Traffic_from_many_threads_while_watches_change_adds_up()
    {
        using var r = new Rig();
        r.W.Add(Display());
        var stop = false;
        var churn = Task.Run(() => { while (!Volatile.Read(ref stop)) { var id = r.W.Add(DspWatch()).Watch.Id; r.W.Remove(id); _ = r.W.All; r.W.Check(); } });
        Parallel.For(0, 4, _ =>
        {
            for (var i = 0; i < 500; i++) { r.Port.FromProgram("A"); r.Port.RecordRx("b"); var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp); s.Connected(); Say(s, "x", true); s.Close(); }
        });
        Volatile.Write(ref stop, true); churn.Wait();
        var v = r.Get("Boardroom display");
        Assert.True(v.Sends > 0 && v.Answered <= v.Sends && v.Missed == 0, $"sends {v.Sends}, answered {v.Answered}, missed {v.Missed}");
        Assert.True(v.ReplyTimes.Count <= DeviceWatches.MaxReplyTimes, "bounded");
    }

    // One network symbol at IP ID 20: a digital input (#10, connect or enable) and a serial input (#11, send); connected, status and received out.
    internal static string NetProgram(int type, int port)
    {
        const int connect = 10, tx = 11, up = 12, status = 13, rx = 14;
        var bin = new List<byte>();
        bin.AddRange(Record(31, "LeadingREM", [], [], Int(15, 1), Str(3, "Program File: net.smw")));
        bin.AddRange(Record(type, "IP-ID-20", [connect, tx], [up, status, rx], Int(15, 1), Int(6, 0x20), Int(10, 1), Int(12, 1), Int(11, 1), Int(13, 2), Int(2, port)));
        var path = Path.Combine(Paths.TempData(), "net.lpz");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Put(string name, byte[] content) { using var s = zip.CreateEntry(name).Open(); s.Write(content); }
        Put("boot.bt", Encoding.ASCII.GetBytes("[LG_BOOT_DATA]\r\nBinFileName=net.bin\r\nSMWFileName=net.smw\r\nRackType=CP4\r\n"));
        Put("net.bin", bin.ToArray());
        Put("net.dip", Encoding.ASCII.GetBytes("[IPTable]\r\nid0=20\r\naddr0=127.0.0.1\r\n"));
        return path;
    }

    [Test]
    public static void A_compiled_programs_udp_symbol_is_seen_sending_and_receiving()
    {
        using var dev = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)dev.Client.LocalEndPoint!).Port;
        using var p = new Processor(Paths.TempData(), 1);
        p.AddLoader(new LpzLoader());
        var w = p.Slot(1).Io.DeviceWatches;
        w.Add(new DeviceWatchDef { Name = "Lights", Kind = "udp", Target = $"127.0.0.1:{port}" });
        p.LoadProgram(1, NetProgram(-242, port));
        p.Slot(1).Runtime!.TrySetSignal("#10", true);
        Assert.Eventually(() => p.Slot(1).Io.Sockets.All.Any(s => s.Protocol == "udp"), "enabled");
        p.Slot(1).Runtime!.TrySetSignal("#11", "get\r");
        var got = dev.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        dev.Send("ok\r"u8.ToArray(), 3, got.RemoteEndPoint);
        Assert.Eventually(() => w.Find("Lights") is { State: DeviceWatchState.Healthy, Sends: 1, Answered: 1 }, "send and answer seen");
        p.Slot(1).Runtime!.TrySetSignal("#10", false);
        Assert.Eventually(() => p.Slot(1).Io.Sockets.All.All(s => s.Closed != null), "disabled");
    }

    [Test]
    public static void The_watch_says_when_something_else_answers()
    {
        using var r = new Rig();
        r.W.Add(DspWatch()); r.W.Add(Display());
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp).Connected();
        Assert.True(r.Get("Rack DSP").AnsweredBy == null, "the real one");
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Dsp).RedirectedTo = "127.0.0.1:5000";
        Assert.True(r.Get("Rack DSP").AnsweredBy!.Contains("127.0.0.1:5000"), "redirected");
        var sim = SimProfiles.Create("projector")!; sim.Name = "Fake display"; sim.Com = "COM-01";
        r.Io.Simulators.Add(sim);
        Assert.True(r.Get("Boardroom display").AnsweredBy!.Contains("Fake display"), "simulated");
    }

    [Test]
    public static void A_compiled_programs_tcp_client_symbol_is_seen_connecting_sending_and_being_hung_up_on()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        var path = NetProgram(-310, port);
        try
        {
            using var p = new Processor(Paths.TempData(), 1);
            p.AddLoader(new LpzLoader());
            var w = p.Slot(1).Io.DeviceWatches;
            w.Add(new DeviceWatchDef { Name = "DSP", Kind = "tcp", Target = $"127.0.0.1:{port}" });
            p.LoadProgram(1, path);
            p.Slot(1).Runtime!.TrySetSignal("#10", true);
            using var dev = l.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.Eventually(() => w.Find("DSP")!.Connection == "connected", "connected");
            p.Slot(1).Runtime!.TrySetSignal("#11", "get\r");
            var buf = new byte[16];
            Assert.Equal(4, dev.GetStream().Read(buf, 0, 16), "the device got it");
            dev.GetStream().Write("ok\r"u8);
            Assert.Eventually(() => w.Find("DSP") is { State: DeviceWatchState.Healthy, Sends: 1, Answered: 1, ReplyTimes.Count: 1 }, "send and answer seen");
            dev.Close();
            Assert.Eventually(() => w.Find("DSP")!.Connection == "closed by the device", "hung up");
        }
        finally { l.Stop(); }
    }
}
