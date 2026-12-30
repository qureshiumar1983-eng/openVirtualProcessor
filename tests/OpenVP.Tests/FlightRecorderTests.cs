using System.Diagnostics;
using System.Text;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The flight recorder: what is on the timeline, what triggers a capture, the limits, and what it costs.</summary>
public static class FlightRecorderTests
{
    /// <summary>A clock the test moves by hand; timers fire (on the calling thread) when it passes them.</summary>
    private sealed class HandClock : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<HandTimer> _timers = new();
        private long _ticks = 1_000_000_000;
        private readonly DateTimeOffset _start = new DateTimeOffset(2026, 3, 1, 2, 9, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => _start.AddTicks(GetTimestamp() - 1_000_000_000);

        public void Advance(double seconds)
        {
            var to = GetTimestamp() + TimeSpan.FromSeconds(seconds).Ticks;
            while (true)
            {
                HandTimer? next;
                lock (_gate)
                {
                    next = _timers.Where(t => t.Due <= to).MinBy(t => t.Due);
                    if (next != null) _timers.Remove(next);
                }
                if (next == null) break;
                Interlocked.Exchange(ref _ticks, Math.Max(GetTimestamp(), next.Due));
                next.Run();
            }
            Interlocked.Exchange(ref _ticks, to);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new HandTimer(this, GetTimestamp() + dueTime.Ticks, () => callback(state));
            lock (_gate) _timers.Add(t);
            return t;
        }

        private sealed class HandTimer(HandClock clock, long due, Action run) : ITimer
        {
            public long Due => due;
            public void Run() => run();
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { lock (clock._gate) clock._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class FakeRuntime(string name, bool failStart = false) : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => name;
        public void Start() { if (failStart) throw new InvalidOperationException("no config file"); }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Array.Empty<SignalInfo>();
        public bool TrySetSignal(string n, object value) => false;
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Data = Paths.TempData();
        public readonly HandClock Clock = new();
        public readonly Processor P;
        public readonly ProgramSlot Slot;
        public readonly FlightRecorder F;

        public Rig(Func<FlightSettings, FlightSettings>? settings = null, bool on = true, Func<int, string?>? version = null)
        {
            P = new Processor(Data, 2);
            Slot = P.Slot(1);
            F = new FlightRecorder(P, version, Clock);
            if (on) F.Configure(1, s => (settings?.Invoke(s) ?? s) with { Enabled = true });
        }

        public void Run(string name = "Boardroom") { Slot.Load("Boardroom.lpz", new FakeRuntime(name)); Slot.Start(); }
        public void Signal(string name, object value) =>
            Slot.Trace(name, value is bool ? SigKind.Digital : value is string ? SigKind.Serial : SigKind.Analog, value, "logic");
        public FlightCapture Only() { var l = F.List(1); Assert.Equal(1, l.Count, "captures"); return F.Get(1, l[0].Id)!; }
        public void Dispose() { F.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Everything_lands_on_one_timeline_in_order_with_times_around_the_trigger()
    {
        using var r = new Rig(version: n => $"abc{n}");
        r.Run();
        var panel = r.Slot.RegisterDevice(3, "XPanel", "Lectern");
        r.Slot.FindDevice(3)!.AttachConnection();
        r.Clock.Advance(1);
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 5), true);
        r.Clock.Advance(0.5);
        r.Signal("Proj_On", true);
        var com = r.Slot.Io.Ports.Open("IP-ID-11/Slot-08/COM-01", "Projector", _ => { });
        com.FromProgram("PWR ON\r");
        com.ToProgramRx("OK\r", "device");
        var sock = r.Slot.Io.Sockets.Open("TCPClient", "client", remote: "10.0.0.5:23");
        var bytes = Encoding.Latin1.GetBytes("hello\n");
        sock.Sent(bytes, 0, bytes.Length);
        sock.Received(bytes, 0, 5);
        r.Slot.Log("Notice", "Warming up", fromProgram: true);
        r.P.Slot(2).Log("Notice", "another slot's line");
        r.Clock.Advance(2);

        var t = r.F.Trigger(1, "Picture is\nblack", "Sam");
        Assert.True(t.Accepted && !t.Merged && t.Id != null, "accepted");
        Assert.True(r.F.Get(1, t.Id) == null && r.F.Status(1).PendingId == t.Id, "still collecting");
        r.Clock.Advance(4);
        r.Signal("Proj_On", false);
        r.Clock.Advance(6);

        var c = r.Only();
        Assert.Equal(t.Id, c.Id, "the promised ID");
        Assert.Equal("Picture is black", c.Reason, "reason on one line");
        Assert.Equal("Sam", c.By, "who asked");
        Assert.Equal("Boardroom", c.Program, "program");
        Assert.Equal("abc1", c.ProgramVersion, "version");
        Assert.Equal("Running", c.SlotState.State, "slot state");
        Assert.True(c.SlotState.Devices is [{ IpId: "03", Online: true }], "devices");
        var got = string.Join(",", c.Events.Where(e => e.Kind is not ("log" or "state")).Select(e => e.Kind));
        Assert.Equal("touch,signal,tx,rx,tx,rx,trigger,signal", got, "order");
        Assert.True(c.Events.Zip(c.Events.Skip(1)).All(p => p.First.T <= p.Second.T), "times never go back");
        var touch = c.Events.First(e => e.Kind == "touch");
        Assert.Equal("IPID03.in.d5", touch.Name, "touch"); Assert.Equal("1", touch.Value, "touch value"); Assert.Equal(-2500.0, touch.T, "2.5 s before");
        Assert.Equal(c.TriggeredAt.AddSeconds(-2.5), touch.Time, "clock time");
        Assert.Equal(4000.0, c.Events.Last(e => e.Kind == "signal").T, "the tail is in it");
        Assert.True(c.Events.Any(e => e is { Kind: "tx", Name: "socket:1 TCPClient 10.0.0.5:23", Value: "hello\n" }), "whole socket text, though nobody watches the socket");
        Assert.True(c.Events.Any(e => e is { Kind: "log", Source: "program", Value: "Warming up" }), "log line");
        Assert.True(!c.Events.Any(e => e.Value?.Contains("another slot") == true), "other slots stay out");

        var text = r.F.Text(1, c.Id)!;
        Assert.True(text.Contains("COM-01 sent \"PWR ON\\r\"") && text.Contains("-2.500  02:") && text.Contains("IPID03.in.d5 = 1"), text);
        Assert.True(r.F.Text(1, c.Id, kinds: ["touch"])!.Contains("Timeline (1 events") && !r.F.Text(1, c.Id, kinds: ["touch"])!.Contains("PWR ON"), "one kind only");
    }

    [Test]
    public static void Off_means_nothing_is_subscribed_and_a_traced_change_allocates_nothing()
    {
        using var r = new Rig(on: false);
        r.Run();
        Assert.True(!r.Slot.TraceWanted, "off by default");
        r.Signal("A", SigValue.True);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) r.Signal("A", SigValue.True);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes allocated");
        Assert.Throws<InvalidOperationException>(() => r.F.Trigger(1, "x"));
        r.F.Enable(1);
        Assert.True(r.Slot.TraceWanted && !r.P.Slot(2).TraceWanted, "on for this slot only");
        r.F.Disable(1);
        Assert.True(!r.Slot.TraceWanted, "off again");
        Assert.Equal(0, r.F.Status(1).Events, "nothing held");
        r.Slot.Fault("boom"); r.Clock.Advance(60);
        Assert.Equal(0, r.F.List(1).Count, "no captures while off");
    }

    [Test]
    public static void An_uncaught_exception_that_faults_the_slot_is_one_capture_with_both_and_the_restart()
    {
        using var r = new Rig();
        r.Run();
        r.Slot.UpdateSettings(s => s with { Crash = s.Crash with { FaultOnUnhandled = true } });
        r.Slot.Dispatcher.Post(() => throw new InvalidDataException("bad reply"));
        Assert.Eventually(() => r.Slot.State == SlotState.Error && r.F.Status(1).PendingId != null, "faulted");
        r.Slot.Dispatcher.Invoke(() => { });
        r.Clock.Advance(3);
        r.Run("Boardroom v2"); // what a crash policy does
        r.Signal("After_Reload", true);
        r.Clock.Advance(7);
        var c = r.Only();
        Assert.Equal("exception", c.Trigger, "the first trigger");
        Assert.True(c.Reason.Contains("InvalidDataException") && c.Reason.Contains("bad reply"), c.Reason);
        Assert.True(c.Also is [{ Trigger: "fault" }], "the fault was added");
        Assert.Equal("Boardroom", c.Program, "the program that failed, not the one after");
        var ex = c.Events.Single(e => e.Kind == "exception");
        Assert.True(ex.Detail!.Contains("InvalidDataException"), "stack");
        Assert.True(!c.Events.Any(e => e.Kind == "log" && e.Value!.StartsWith("Unhandled")), "not on the timeline twice");
        Assert.True(c.Events.Any(e => e is { Kind: "state", Value: "Running -> Error" }), "state change");
        Assert.True(c.Events.Any(e => e.Name == "After_Reload"), "recording goes on through a reload");
        Assert.Equal("Running", c.SlotState.StateWhenSaved, "running again");
        Assert.True(FlightText.Render(c).Contains("bad reply"), "text");
    }

    [Test]
    public static void A_failed_start_and_a_watch_trigger_captures_unless_switched_off()
    {
        using var r = new Rig();
        r.Slot.Load("x.lpz", new FakeRuntime("Broken", failStart: true));
        Assert.Throws<InvalidOperationException>(() => r.Slot.Start());
        r.Clock.Advance(10);
        Assert.True(r.Only().Reason.StartsWith("The program failed to load or start:") && r.Only().Reason.Contains("no config file"), r.Only().Reason);

        r.Run();
        r.Slot.Monitor.SetWatches([new WatchDef("w", "Temp > 100", Name: "Too hot")]);
        r.Signal("Temp", (ushort)120);
        r.Clock.Advance(10);
        var c = r.F.Get(1, r.F.List(1)[0].Id)!;
        Assert.True(r.F.List(1).Count == 2 && c.Trigger == "watch" && c.Reason.Contains("Too hot"), "watch capture");
        Assert.True(c.Events.Any(e => e is { Name: "Temp", Value: "120" }), "with the change that did it");

        r.F.Configure(1, s => s with { OnWatch = false });
        r.Signal("Temp", (ushort)0); r.Clock.Advance(3600); r.Signal("Temp", (ushort)130); r.Clock.Advance(10);
        Assert.Equal(2, r.F.List(1).Count, "watch trigger off");
    }

    [Test]
    public static void A_crash_loop_saves_a_few_captures_and_says_how_many_it_skipped()
    {
        using var r = new Rig();
        for (var i = 0; i < 200; i++) { r.Run(); r.Slot.Fault($"lost link {i}"); r.Clock.Advance(30); }
        Assert.Equal(FlightRecorder.MaxSameReasonPerDay, r.F.List(1).Count, "same reason, only the number differs");
        Assert.True(r.F.Status(1).Skipped > 150, "skipped are counted");
        // A person can still capture, and another kind of failure still counts.
        Assert.True(r.F.Trigger(1, "by hand").Accepted, "manual");
        r.Clock.Advance(10);
        Assert.True(r.F.List(1)[0].SkippedBefore > 150, "the next capture says so");

        for (var i = 0; i < 100; i++) { r.Run(); r.Slot.Fault("reason " + (char)('A' + i % 26) + (char)('a' + i / 26)); r.Clock.Advance(20); }
        Assert.True(r.F.List(1).Count <= 4 + FlightRecorder.MaxAutomaticPerHour, $"different reasons: at most so many an hour ({r.F.List(1).Count})");
        var before = r.F.List(1).Count;
        for (var i = 0; i < 40; i++) { r.F.Trigger(1, "again"); r.Clock.Advance(11); }
        Assert.True(r.F.Trigger(1, "again") is { Accepted: false, Id: null }, "manual captures have a limit too");
        Assert.True(r.F.List(1).Count <= 20, "never more than Keep");
    }

    [Test]
    public static void Triggers_while_collecting_join_the_same_capture()
    {
        using var r = new Rig();
        r.Run();
        var a = r.F.Trigger(1, "first");
        r.Clock.Advance(2);
        var b = r.F.Trigger(1, "second", "Kim");
        Assert.True(b.Merged && b.Id == a.Id, "same capture");
        for (var i = 0; i < 500; i++) r.Slot.ReportException("t", new Exception("x"));
        r.Clock.Advance(8);
        var c = r.Only();
        Assert.True(c.Also.Count == 20 && c.Also[0] is { Reason: "second", By: "Kim" }, "listed, up to a limit");
    }

    [Test]
    public static void Old_events_leave_and_a_storm_of_signals_cannot_push_out_the_rest()
    {
        using var r = new Rig(s => s with { WindowSeconds = 60, MaxEvents = 400 });
        r.Run();
        r.Signal("Ancient", true);
        r.Clock.Advance(100);
        r.Slot.Log("Notice", "the clue");
        for (var i = 0; i < 5000; i++) r.Signal("Flicker", i % 2 == 0);
        Assert.True(r.F.Status(1).Events <= 400, "bounded");
        r.F.Trigger(1, "storm");
        for (var i = 0; i < 5000; i++) r.Signal("Flood_After", i % 2 == 0);
        r.Clock.Advance(10);
        var c = r.Only();
        Assert.True(!c.Events.Any(e => e.Name == "Ancient"), "older than the window");
        Assert.True(c.Events.Any(e => e.Value == "the clue"), "the log line is still there");
        Assert.Equal(300, c.Events.Count(e => e.Name == "Flicker"), "history before the trigger isn't pushed out by what follows");
        Assert.Equal(300, c.Events.Count(e => e.Name == "Flood_After"), "the tail is bounded");
        Assert.True(c.Notes.Any(n => n.Contains("signal changes only go back")) && c.Notes.Any(n => n.Contains("after the trigger")), "gaps are told: " + string.Join(" | ", c.Notes));
        var text = FlightText.Render(c, 50);
        Assert.True(text.Contains("the clue") && text.Contains($"50 of {c.Events.Count}"), "short text keeps what matters");
    }

    [Test]
    public static void Memory_is_bounded_by_bytes_and_long_text_is_cut()
    {
        using var r = new Rig(s => s with { MaxKilobytes = 64 });
        r.Run();
        var com = r.Slot.Io.Ports.Open("COM-01", "x", _ => { });
        for (var i = 0; i < 500; i++) { com.FromProgram(new string('x', 5000)); r.Signal("S", new string('y', 5000)); }
        Assert.True(r.F.Status(1).Bytes <= 64 * 1024, $"{r.F.Status(1).Bytes} bytes");
        r.F.Trigger(1, "big"); r.Clock.Advance(10);
        var c = r.Only();
        Assert.True(c.Events.Where(e => e.Kind is "tx" or "signal").All(e => e.Value!.Length == 1024 && e.Length == 5000), "cut, with the real length");
    }

    [Test]
    public static void Only_the_newest_captures_are_kept_and_only_the_owner_can_read_them()
    {
        using var r = new Rig(s => s with { Keep = 3 });
        r.Run();
        var ids = new List<string>();
        for (var i = 0; i < 6; i++) { ids.Add(r.F.Trigger(1, $"n{i}").Id!); r.Clock.Advance(20); }
        Assert.Equal(string.Join(",", ids.TakeLast(3).Reverse()), string.Join(",", r.F.List(1).Select(x => x.Id)), "newest three, newest first");
        var dir = Path.Combine(r.Data, "flight", "slot01");
        Assert.Equal(3, Directory.GetFiles(dir).Length, "no other files");
        if (!OperatingSystem.IsWindows())
        {
            foreach (var f in Directory.GetFiles(dir)) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f), "file");
            foreach (var d in new[] { dir, Path.GetDirectoryName(dir)! })
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(d), "folder");
        }
        Assert.True(r.F.Delete(1, ids[5]) && !r.F.Delete(1, ids[5]) && r.F.List(1).Count == 2, "delete");
        // Nothing but an ID reaches the disk.
        File.WriteAllText(Path.Combine(r.Data, "flight", "x.json"), "{}");
        foreach (var bad in new[] { "../x", "x", "", null, ids[4] + "/../" + ids[4] })
            Assert.True(r.F.Get(1, bad) == null && !r.F.Delete(1, bad) && r.F.Store.ReadFile(1, bad) == null, $"refused: {bad}");
        // Damaged files don't break the list.
        File.WriteAllText(Path.Combine(dir, ids[4] + ".json"), "{ broken");
        File.WriteAllText(Path.Combine(dir, ids[3] + ".json"), "{\"events\":null,\"slotState\":null,\"also\":[null],\"reason\":null}");
        Assert.Equal(1, r.F.List(1).Count, "the unreadable one is left out");
        Assert.True(r.F.Get(1, ids[4]) == null && r.F.Text(1, ids[3])!.Contains("Timeline"), "null lists are survived");
    }

    [Test]
    public static void Settings_are_saved_per_slot_checked_and_survive_a_damaged_file()
    {
        var data = Paths.TempData();
        using (var p = new Processor(data, 2))
        using (var f = new FlightRecorder(p))
        {
            f.Configure(1, s => s with { Enabled = true, WindowSeconds = 120 });
            Assert.Throws<ArgumentException>(() => f.Configure(1, s => s with { WindowSeconds = 1 }));
            Assert.Throws<ArgumentException>(() => f.Trigger(1, " \n "));
            Assert.Throws<ArgumentOutOfRangeException>(() => f.Status(3));
        }
        using (var p = new Processor(data, 2))
        using (var f = new FlightRecorder(p))
        {
            Assert.True(f.Settings(1) is { Enabled: true, WindowSeconds: 120 } && p.Slot(1).TraceWanted && !f.Settings(2).Enabled, "back on after a restart");
            File.WriteAllText(Path.Combine(p.Slot(1).Directory, "flight.json"), "{\"enabled\":true,\"maxEvents\":-5}");
            Directory.CreateDirectory(p.Slot(2).Directory);
            File.WriteAllText(Path.Combine(p.Slot(2).Directory, "flight.json"), "{ nope");
        }
        using (var p = new Processor(data, 2))
        using (var f = new FlightRecorder(p))
        {
            Assert.True(f.Settings(1) is { Enabled: true, MaxEvents: 20_000 }, "a bad number falls back to the defaults");
            Assert.True(!f.Settings(2).Enabled && p.RecentLog(2).Any(l => l.Message.Contains("flight recorder is off")), "damaged: off, and said");
        }
    }

    [Test]
    public static void Switching_off_and_shutting_down_save_a_capture_that_is_still_collecting()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        var f = new FlightRecorder(p); // the real clock: the tail is 10 s away
        f.Enable(1);
        var saved = new List<string>();
        f.Saved += i => { lock (saved) saved.Add(i.Reason); };
        f.Trigger(1, "one");
        f.Disable(1);
        Assert.Equal(1, f.List(1).Count, "saved when switched off");
        f.Enable(1);
        f.Trigger(1, "two");
        f.Dispose();
        Assert.Equal("one,two", string.Join(",", saved), "saved at shutdown");
        Assert.True(!p.Slot(1).TraceWanted, "unsubscribed");
        f.Dispose();
    }

    [Test]
    public static void A_capture_that_cannot_be_written_is_reported_and_recording_goes_on()
    {
        using var r = new Rig();
        r.Run();
        File.WriteAllText(Path.Combine(r.Data, "flight"), "in the way");
        r.F.Trigger(1, "x"); r.Clock.Advance(10);
        Assert.True(r.F.Status(1).LastError != null && r.P.RecentLog(1).Any(l => l.Level == "Warning" && l.Message.Contains("couldn't save a capture")), "reported");
        File.Delete(Path.Combine(r.Data, "flight"));
        r.F.Trigger(1, "y"); r.Clock.Advance(10);
        Assert.True(r.Only().Reason == "y" && r.F.Status(1).LastError == null, "works again");
    }

    [Test]
    public static void Many_threads_at_once_keep_the_order()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        using var f = new FlightRecorder(p);
        f.Configure(1, s => s with { Enabled = true, TailSeconds = 0 });
        var slot = p.Slot(1);
        Parallel.For(0, 4, t =>
        {
            for (var i = 0; i < 3000; i++)
            {
                slot.Trace("T" + t, SigKind.Analog, (ushort)i, "x");
                if (i % 500 == 0) f.Trigger(1, "now");
            }
        });
        Assert.Eventually(() => f.Status(1).PendingId == null && f.List(1).Count > 0, "saved");
        f.Trigger(1, "last");
        Assert.Eventually(() => f.List(1).Any(c => c.Reason == "last") && f.Status(1).PendingId == null, "saved the last");
        var c = f.Get(1, f.List(1).First(x => x.Reason == "last").Id)!;
        Assert.Equal(12000, c.Counts["signal"], "all changes");
        for (var t = 0; t < 4; t++)
        {
            var v = c.Events.Where(e => e.Name == "T" + t).Select(e => int.Parse(e.Value!)).ToList();
            Assert.True(v.SequenceEqual(Enumerable.Range(0, 3000)), "each thread's changes in order");
        }
        Assert.True(c.Events.Zip(c.Events.Skip(1)).All(x => x.First.T <= x.Second.T), "times in order");
    }

    [Test]
    public static void Cost_per_signal_change_is_small()
    {
        using var p = new Processor(Paths.TempData(), 1);
        using var f = new FlightRecorder(p);
        var slot = p.Slot(1);
        const int n = 200_000;
        double Measure()
        {
            var best = double.MaxValue;
            for (var round = 0; round < 5; round++)
            {
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < n; i++) slot.Trace("Some_Signal", SigKind.Digital, (i & 1) == 0 ? SigValue.True : SigValue.False, "logic");
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds * 1e6 / n);
            }
            return best;
        }
        var off = Measure();
        Action<TraceEvent> nothing = _ => { };
        slot.Traced += nothing;
        var listener = Measure();
        slot.Traced -= nothing;
        f.Enable(1);
        var on = Measure();
        var sw2 = Stopwatch.StartNew();
        f.Trigger(1, "cost");
        var trigger = sw2.Elapsed.TotalMilliseconds;
        f.Disable(1);
        Console.WriteLine($"        per change: off {off:0.0} ns, any trace listener {listener:0} ns, flight recorder {on:0} ns; trigger with a full buffer {trigger:0.00} ms; file {new FileInfo(Directory.GetFiles(Path.Combine(p.DataDirectory, "flight", "slot01"))[0]).Length / 1024} KB");
        Assert.True(on < 20_000, $"{on:0} ns per change"); // far above the real figure, so a busy build machine doesn't fail it
    }
}
