using System.Diagnostics;
using System.Text;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace OpenVP.Tests;

/// <summary>The slot clock (<see cref="SlotClock"/>): speed, date, advance; and set_clock / get_clock / advance_clock over MCP.</summary>
public static class VirtualClockTests
{
    [Test]
    public static void Clock_is_the_computers_clock_until_changed()
    {
        var c = new SlotClock();
        Assert.True(c.IsPlain && c.Scale == 1, "plain at first");
        Assert.True(Math.Abs(c.NowMs() - SlotClock.RealMs()) < 5, "monotonic time is real time");
        Assert.True(Math.Abs((c.Now - DateTime.Now).TotalMilliseconds) < 50, "the date is the computer's");
        Assert.True(Math.Abs(c.TickCount64 - Environment.TickCount64) < 50, "ticks are the computer's");

        c.SetDateTime(new DateTime(2030, 6, 21, 5, 30, 0));
        Assert.True(!c.IsPlain && c.Now.Year == 2030 && c.Now.Hour == 5 && c.Now.Minute == 30, "date set: " + c.Now);
        c.SetScale(10);
        var before = c.Now;
        Thread.Sleep(100);
        var gained = (c.Now - before).TotalMilliseconds;
        Assert.True(gained > 700 && gained < 3000, "the date runs 10x: " + gained);
        var mono = c.NowMs();
        c.Reset();
        Assert.True(c.Scale == 1 && Math.Abs((c.Now - DateTime.Now).TotalMilliseconds) < 50, "reset: real date and speed");
        Assert.True(c.NowMs() >= mono, "monotonic time never goes back");
        Assert.Throws<ArgumentException>(() => c.SetScale(0));
    }

    [Test]
    public static void Timer_set_runs_at_the_clock_speed_and_re_arms_on_change()
    {
        var clock = new SlotClock();
        using var d = new SlotDispatcher("clocktest", _ => { });
        using var set = new TimerSet(() => d, null, null, clock);
        clock.SetScale(10);
        var fired = new ManualResetEventSlim();
        var sw = Stopwatch.StartNew();
        set.After(1000, fired.Set);
        Assert.True(fired.Wait(1500), "a 1 s timer fires");
        Assert.True(sw.ElapsedMilliseconds < 600, "about 10x faster: " + sw.ElapsedMilliseconds + " ms");

        // A timer armed at speed 1, then sped up while it waits.
        clock.SetScale(1);
        var late = new ManualResetEventSlim();
        sw.Restart();
        set.After(2000, late.Set);
        Thread.Sleep(100);
        clock.SetScale(20);
        Assert.True(late.Wait(1500) && sw.ElapsedMilliseconds < 800, "speeding up re-arms a waiting timer: " + sw.ElapsedMilliseconds + " ms");
    }

    [Test]
    public static void Advance_fires_due_timers_in_order_including_chained_ones()
    {
        var clock = new SlotClock();
        using var d = new SlotDispatcher("clocktest", _ => { });
        using var set = new TimerSet(() => d, null, null, clock);
        var log = new List<string>();
        set.After(60_000, () => { log.Add("a"); set.After(30_000, () => log.Add("c")); });
        set.After(70_000, () => log.Add("b"));
        set.After(200_000, () => log.Add("late"));
        var ticks = 0;
        using var ct = clock.CreateTimer(() => Interlocked.Increment(ref ticks));
        ct.Change(10_000, 10_000);
        var sw = Stopwatch.StartNew();
        var r = clock.Advance(100_000, () => d.Invoke(() => { }));
        Assert.True(sw.ElapsedMilliseconds < 5000, "fast: " + sw.ElapsedMilliseconds);
        lock (log) Assert.Equal("a,b,c", string.Join(",", log), "in due order, the chained one included");
        Assert.True(Volatile.Read(ref ticks) == 10, "a 10 s repeating timer fired 10 times in 100 s: " + ticks);
        // Fired counts only what Advance itself fired: the clock keeps running in real time between steps, so on a slow machine a
        // timer can come due and fire on its own first (it still fires, as the checks above show). So it is at most 13, and not 0.
        Assert.True(r.Fired is > 0 and <= 13 && !r.Truncated && Math.Abs(r.AdvancedMs - 100_000) < 1000, $"result {r}");
        Assert.True(clock.Now > DateTime.Now.AddSeconds(95), "the date moved on too");
    }

    // ------------------------------------------------------------------ a SIMPL Windows program, over MCP

    /// <summary>The sample program plus a 2 s Delay from toggle_fb to delayed_fb (panel feedback d5) and a Clock Driver on 'tod'.</summary>
    private static string ClockProgram()
    {
        var smw = File.ReadAllText(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"), Encoding.Latin1);
        var nl = smw.Contains("\r\n") ? "\r\n" : "\n";
        smw = smw.Replace("I4=13" + nl, "I4=13" + nl + "I5=50" + nl);
        var symbols = string.Join(nl, "[", "ObjTp=Sm", "H=60", "SmC=0", "Nm=Delay", "mI=1", "I1=10", "mO=1", "O1=50", "mP=1", "P1=200t", "]",
            "[", "ObjTp=Sm", "H=61", "SmC=0", "Nm=Clock Driver", "mO=1", "O1=51", "]", "");
        var i = smw.IndexOf("[" + nl + "ObjTp=Sg", StringComparison.Ordinal);
        smw = smw[..i] + symbols + smw[i..];
        return smw.TrimEnd() + nl + string.Join(nl, "[", "ObjTp=Sg", "H=50", "Nm=delayed_fb", "]", "[", "ObjTp=Sg", "H=51", "Nm=tod", "]") + nl;
    }

    private static object? Sig(OpsTestServer s, string name) => s.P.Slot(1).Runtime!.GetSignals().FirstOrDefault(x => x.Name == name)?.Value;

    [Test]
    public static void Mcp_clock_speeds_up_a_simpl_delay_jumps_ahead_and_sets_the_date()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1, smwText: ClockProgram());
        var mcp = McpStateTests.ConnectClient(s);
        try
        {
            Assert.True(Sig(s, "delayed_fb") is false, "the delay output exists and is low");

            // Real time: 0.5 s after the press it is still low.
            McpStateTests.CallTool(mcp, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["settleMs"] = 0 });
            Thread.Sleep(500);
            Assert.True(Sig(s, "delayed_fb") is false, "a 2 s delay hasn't ended after 0.5 s at real speed");
            Assert.Eventually(() => Sig(s, "delayed_fb") is true, "and ends after 2 s", 4000);
            McpStateTests.CallTool(mcp, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["settleMs"] = 50 });
            Assert.True(Sig(s, "delayed_fb") is false, "toggle off drops it");

            // Speed 10: the 2 s delay takes about 0.2 s.
            var set = McpStateTests.CallTool(mcp, "set_clock", new() { ["slot"] = 1, ["scale"] = 10.0 });
            Assert.True(!set.IsError && set.Json.GetProperty("scale").GetDouble() == 10, "set_clock: " + set.Text);
            var sw = Stopwatch.StartNew();
            McpStateTests.CallTool(mcp, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 0 });
            Assert.Eventually(() => Sig(s, "delayed_fb") is true, "the delay ends", 2000);
            Assert.True(sw.ElapsedMilliseconds < 1000, "about 10x faster: " + sw.ElapsedMilliseconds + " ms");

            // Back to speed 1, then jump: advance_clock ends the delay at once.
            McpStateTests.CallTool(mcp, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["settleMs"] = 50 });
            McpStateTests.CallTool(mcp, "set_clock", new() { ["slot"] = 1, ["reset"] = true });
            McpStateTests.CallTool(mcp, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 0 });
            var adv = McpStateTests.CallTool(mcp, "advance_clock", new() { ["slot"] = 1, ["ms"] = 2500.0, ["settleMs"] = 50 });
            Assert.True(!adv.IsError && adv.Json.GetProperty("timersFired").GetInt32() >= 1, "advance: " + adv.Text);
            Assert.True(Sig(s, "delayed_fb") is true, "the delay ended without waiting: " + adv.Text);

            // The date: the Clock Driver shows the time that was set.
            McpStateTests.CallTool(mcp, "set_clock", new() { ["slot"] = 1, ["dateTime"] = "2030-06-21T05:30:00" });
            Assert.Eventually(() => Sig(s, "tod") is string t && t.StartsWith("05:30:", StringComparison.Ordinal), "Clock Driver shows 05:30: " + Sig(s, "tod"), 3000);
            var get = McpStateTests.CallTool(mcp, "get_clock", new() { ["slot"] = 1 });
            Assert.True(get.Json.GetProperty("now").GetString()!.StartsWith("2030-06-21T05:3", StringComparison.Ordinal), "get_clock: " + get.Text);
            Assert.True(get.Json.GetProperty("doesNotFollow").GetArrayLength() > 0 && get.Text.Contains("DateTime.Now"), "says what doesn't follow");
            Assert.True(McpStateTests.CallTool(mcp, "set_clock", new() { ["slot"] = 1, ["scale"] = 0.0 }).IsError, "a bad scale is refused");
        }
        finally { mcp.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void Simpl_sharp_time_calls_follow_the_slot_clock()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var slot = p.Slot(1);
        OpenVPBridge.Slot = slot;
        try
        {
            Assert.True(Math.Abs((Crestron.SimplSharp.CrestronEnvironment.GetLocalTime() - DateTime.Now).TotalSeconds) < 1, "real time at first");
            slot.Clock.SetDateTime(new DateTime(2031, 1, 2, 3, 4, 5));
            var t = Crestron.SimplSharp.CrestronEnvironment.GetLocalTime();
            Assert.True(t.Year == 2031 && t.Month == 1 && t.Day == 2 && t.Hour == 3, "GetLocalTime follows the slot clock: " + t);

            slot.Clock.SetScale(10);
            var fired = new ManualResetEventSlim();
            var sw = Stopwatch.StartNew();
            using var timer = new Crestron.SimplSharp.CTimer(_ => fired.Set(), 1000);
            Assert.True(fired.Wait(2000) && sw.ElapsedMilliseconds < 700, "a 1 s CTimer at 10x: " + sw.ElapsedMilliseconds + " ms");
            var t0 = Crestron.SimplSharp.CrestronEnvironment.GetTickCount();
            sw.Restart();
            Crestron.SimplSharp.CrestronEnvironment.Sleep(1000);
            Assert.True(sw.ElapsedMilliseconds < 700, "Sleep(1000) at 10x: " + sw.ElapsedMilliseconds);
            Assert.True(Crestron.SimplSharp.CrestronEnvironment.GetTickCount() - t0 >= 990, "ticks count clock time");
        }
        finally { OpenVPBridge.Slot = null; }
    }
}
