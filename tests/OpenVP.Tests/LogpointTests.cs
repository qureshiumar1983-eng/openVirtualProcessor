using System.Text.Json;
using OpenVP.Core;
using OpenVP.Lpz;

namespace OpenVP.Tests;

/// <summary>Logpoints: what fires one, what its line says, the limits, the time it switches off, and what it costs.</summary>
public static class LogpointTests
{
    /// <summary>A clock the test moves by hand; timers fire on the calling thread when it passes them.</summary>
    private sealed class HandClock : TimeProvider
    {
        private readonly List<HandTimer> _timers = new();
        private long _ticks = 1_000_000_000;
        private readonly DateTimeOffset _start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => _start.AddTicks(GetTimestamp() - 1_000_000_000);
        public int Timers { get { lock (_timers) return _timers.Count; } }

        public void Advance(double seconds)
        {
            var to = GetTimestamp() + TimeSpan.FromSeconds(seconds).Ticks;
            while (true)
            {
                HandTimer? next;
                lock (_timers) { next = _timers.Where(t => t.Due <= to).MinBy(t => t.Due); if (next != null) _timers.Remove(next); }
                if (next == null) break;
                Interlocked.Exchange(ref _ticks, Math.Max(GetTimestamp(), next.Due));
                next.Run();
            }
            Interlocked.Exchange(ref _ticks, to);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new HandTimer(this, GetTimestamp() + dueTime.Ticks, () => callback(state));
            lock (_timers) _timers.Add(t);
            return t;
        }

        private sealed class HandTimer(HandClock clock, long due, Action run) : ITimer
        {
            public long Due => due;
            public void Run() => run();
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { lock (clock._timers) clock._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    /// <summary>Signals and two symbols; the test makes the changes itself.</summary>
    private sealed class FakeRuntime(ProgramSlot slot) : IProgramRuntime, IProgramGraphSource
    {
        public readonly Dictionary<string, object> Values = new() { ["Room_On"] = false, ["Vol"] = (ushort)5, ["Src$"] = "", ["Late"] = false, ["Shared"] = false };
        public string Kind => "fake";
        public string ProgramName => "fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, v.Value is bool ? SigKind.Digital : v.Value is string ? SigKind.Serial : SigKind.Analog, v.Value)).ToList();
        public bool TrySetSignal(string n, object value) => false;
        public ProgramGraph GetGraph() => new("fake", [
            new("S1", "AND", "S1", "", false, ["Room_On"], ["Late", "Shared"]),
            new("S2", "OR", "S2", "", false, ["Vol"], ["Shared"])], []);

        public void Change(string name, object value, string source = "x", string? symbol = null)
        {
            Values[name] = value;
            if (slot.TraceWanted) slot.Trace(name, value is bool ? SigKind.Digital : value is string ? SigKind.Serial : SigKind.Analog, value, source, symbol);
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Data;
        public readonly HandClock Clock = new();
        public readonly Processor P;
        public readonly ProgramSlot Slot;
        public FakeRuntime Rt;
        public Logpoints L;
        public Rig()
        {
            Data = Paths.TempData();
            P = new Processor(Data);
            L = new Logpoints(P, Clock);
            Slot = P.Slot(1);
            Rt = Load();
        }
        public FakeRuntime Load() { Rt = new FakeRuntime(Slot); Slot.Load("fake.x", Rt); Slot.Start(); return Rt; }
        public string[] Lines => P.RecentLog(1, 5000).Where(l => l.Message.StartsWith("Logpoint")).Select(l => l.Message).ToArray();
        public LogpointStatus Only => L.List(1).Single();
        public void Dispose() { L.Dispose(); P.Dispose(); }
    }

    private static LogpointDef On(string on, string target, string text = "") => new() { On = on, Target = target, Text = text };

    private static bool Refused(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }

    [Test]
    public static void A_signal_writes_its_line_with_live_values_that_cannot_fake_a_log_line()
    {
        using var r = new Rig();
        Assert.True(!r.Slot.TraceWanted, "nothing listens before");
        var p = r.L.Add(1, On("signal", "src$", "Source {Src$}, volume {vol}, {{x}} {$signal}={$value} {Nope}") with { Name = "src", Level = "notice" });
        Assert.True(p.Problem!.Contains("Nope") && !p.Problem.Contains("rc$"), "only the unknown one is flagged: " + p.Problem);
        r.Rt.Change("Vol", (ushort)40);
        r.Rt.Change("Src$", "HDMI\r\n2026 Error fake");
        Assert.Equal("Logpoint src: Source HDMI\\x0D\\x0A2026 Error fake, volume 40, {x} Src$=HDMI\\x0D\\x0A2026 Error fake ?", r.Lines.Single(), "the line");
        Assert.Equal("Notice", r.P.RecentLog(1, 10).Last(l => l.Message.StartsWith("Logpoint")).Level, "its level");
        r.Rt.Change("Src$", new string('a', 5000));
        Assert.True(r.Lines[^1].Length < 700, "a long value is cut");
        Assert.Equal(1, r.L.Remove(1, p.Point.Id).Count, "removed");
        Assert.True(!r.Slot.TraceWanted && r.Slot.FunctionRan == null && r.Clock.Timers == 0, "and nothing is left running");
        r.Rt.Change("Src$", "x");
        Assert.Equal(2, r.Lines.Length, "no more lines");
    }

    [Test]
    public static void An_expression_fires_when_it_becomes_true_and_after_its_time()
    {
        using var r = new Rig();
        r.Rt.Change("Room_On", true);
        r.L.Add(1, On("expression", "Room_On=1 && Vol<10"));
        r.Rt.Change("Vol", (ushort)6);
        Assert.Equal(0, r.Lines.Length, "it was true already");
        r.Rt.Change("Vol", (ushort)50);
        r.Rt.Change("Vol", (ushort)7);
        r.Rt.Change("Vol", (ushort)8);
        Assert.Equal("Logpoint Room_On=1 && Vol<10 [Room_On=1, Vol=7]", r.Lines.Single(), "once, with the standard line");

        r.L.Remove(1, null);
        r.L.Add(1, On("expression", "Late for 2s", "late"));
        r.Rt.Change("Late", true); r.Clock.Advance(1); r.Rt.Change("Late", false); r.Clock.Advance(5);
        Assert.Equal(1, r.Lines.Length, "not long enough");
        r.Rt.Change("Late", true); r.Clock.Advance(1);
        r.L.Add(1, On("signal", "Vol")); // another logpoint doesn't start the wait again
        r.Clock.Advance(1.1);
        Assert.Equal("Logpoint late", r.Lines[^1], "true for two seconds");
        r.Clock.Advance(10);
        Assert.Equal(2, r.Lines.Length, "once");
    }

    [Test]
    public static void A_symbol_fires_for_its_own_outputs_only()
    {
        using var r = new Rig();
        r.L.Add(1, On("symbol", "S1"));
        r.Rt.Change("Late", true, symbol: "S1");
        r.Rt.Change("Late", false, "AND");                // after a delay the change doesn't name the symbol
        r.Rt.Change("Late", true, "debugger");            // forced
        r.Rt.Change("Late", false, "IPID03");             // a panel
        r.Rt.Change("Shared", true, "OR");                // the other symbol on that signal
        r.Rt.Change("Shared", false, symbol: "S2");
        r.Rt.Change("Shared", true, "AND");
        Assert.Equal("Logpoint Late = 1|Logpoint Late = 0|Logpoint Shared = 1", string.Join("|", r.Lines), "its own changes");
        Assert.True(r.L.Add(1, On("symbol", "S9")).Problem!.Contains("no logic symbol S9"), "an unknown one says so");
        Assert.True(r.L.Add(1, On("function", "X_OnPush_0")).Problem!.Contains("no compiled SIMPL+"), "and a function without modules");
        Assert.Equal("S1", r.L.Find(1, "symbol", "late").Single().Target, "found by the signal it drives");
        Assert.Equal("Vol", r.L.Find(1, "signal", "VO").Single().Target, "a signal by part of its name");
    }

    [Test]
    public static void Limits_count_what_they_leave_out()
    {
        using var r = new Rig();
        r.L.Add(1, On("signal", "Vol") with { MaxPerMinute = 3 });
        for (var i = 0; i < 10; i++) r.Rt.Change("Vol", (ushort)(100 + i));
        Assert.True(r.Lines.Length == 3 && r.Lines[2].Contains("limit of 3 a minute"), string.Join("|", r.Lines));
        Assert.True(r.Only is { Hits: 10, Written: 3, Skipped: 7 }, "counted: " + r.Only);
        r.Clock.Advance(61);
        r.Rt.Change("Vol", (ushort)1);
        Assert.True(r.Lines[^1].Contains("= 1  (7 more since the last line"), r.Lines[^1]);

        r.L.Remove(1, null);
        r.Clock.Advance(61);
        for (var i = 0; i < 2; i++) r.L.Add(1, On("signal", "Vol", "all " + i) with { MaxPerMinute = 600 });
        var before = r.Lines.Length;
        for (var i = 0; i < 500; i++) r.Rt.Change("Vol", (ushort)i);
        Assert.Equal(Logpoints.MaxLinesPerMinute, r.Lines.Length - before, "all together");
        for (var i = 2; i < Logpoints.MaxPerSlot; i++) r.L.Add(1, On("signal", "Vol"));
        Assert.True(Refused(() => r.L.Add(1, On("signal", "Vol"))), "at most 50");
    }

    [Test]
    public static void It_switches_itself_off_and_stays_off()
    {
        using var r = new Rig();
        var id = r.L.Add(1, On("signal", "Vol") with { Minutes = 10 }).Point.Id;
        r.L.Add(1, On("signal", "Room_On") with { Minutes = 30 });
        r.Clock.Advance(599); r.Rt.Change("Vol", (ushort)1);
        r.Clock.Advance(2); r.Rt.Change("Vol", (ushort)2);
        Assert.True(r.Lines[^1].Contains("Vol switched itself off") && r.Lines[^1].Contains("1 hit, 1 line"), "it says so and writes no more: " + r.Lines[^1]);
        Assert.True(!r.L.List(1)[0].Point.Enabled && r.L.List(1)[1].Point.Enabled, "only that one");
        var on = r.L.Change(1, id, d => d with { Enabled = true }, restart: true)!;
        Assert.True(on.Point.Until == r.Clock.GetUtcNow().AddMinutes(10) && on.Hits == 1, "its time starts again, its counts stay");
        r.L.Change(1, id, d => d with { Text = "v {Vol}" });
        r.Clock.Advance(300);
        Assert.True(r.L.Change(1, id, d => d with { Name = "n" })!.Point.Until == on.Point.Until, "other changes don't add time");

        // After a restart of OpenVP: what is still on goes on until its time, a broken file or entry is no trouble.
        r.L.Dispose();
        using (var again = new Logpoints(r.P, r.Clock))
        {
            Assert.True(again.List(1).Count == 2 && again.List(1).All(p => p.Point.Enabled), "loaded");
            r.Rt.Change("Vol", (ushort)9);
            Assert.Equal("Logpoint n: v 9", r.Lines[^1], "and working");
            r.Clock.Advance(3600);
            Assert.True(again.List(1).All(p => !p.Point.Enabled) && !r.Slot.TraceWanted, "all over");
        }
        var file = Path.Combine(r.Slot.Directory, "logpoints.json");
        File.WriteAllText(file, """{"logpoints":[null,{"on":"nonsense"},{"id":"a","on":"signal","target":"Vol","enabled":true,"until":"2099-01-01T00:00:00Z"}]}""");
        using (var odd = new Logpoints(r.P, r.Clock))
            Assert.True(odd.List(1).Single().Point.Until == r.Clock.GetUtcNow().AddMinutes(60), "never longer than its minutes");
        File.WriteAllText(file, "{ not json");
        using (var broken = new Logpoints(r.P, r.Clock)) Assert.Equal(0, broken.List(1).Count, "a broken file");
    }

    [Test]
    public static void Bad_ones_are_refused()
    {
        foreach (var d in new[]
        {
            On("nope", "Vol"), On("signal", ""), On("signal", null!), On("expression", "((") , On("signal", "Vol", "a {Vol"), On("signal", "Vol", "a {}"), On("signal", "Vol", "a\nb"),
            On("signal", "Vol", new string('x', 501)), On("signal", new string('x', 301)), On("signal", "Vol") with { Minutes = 0 }, On("signal", "Vol") with { Minutes = 10081 },
            On("signal", "Vol") with { MaxPerMinute = 601 }, On("signal", "Vol") with { Level = "Error" }
        })
            Assert.True(Refused(() => d.Validated()), JsonSerializer.Serialize(d));
    }

    [Test]
    public static void They_follow_the_program_in_the_slot()
    {
        using var r = new Rig();
        r.L.Add(1, On("signal", "Vol", "{Vol} {Room_On}"));
        r.Rt.Change("Room_On", true);
        r.Slot.Unload();
        Assert.True(!r.Slot.TraceWanted, "no program: nothing listens");
        r.Load();
        r.Rt.Change("Vol", (ushort)3);
        Assert.Equal("Logpoint 3 0", r.Lines.Single(), "the new program's values, not the old one's");
        r.Slot.Stop(); r.Slot.Start();
        r.Rt.Change("Vol", (ushort)4);
        Assert.Equal("Logpoint 4 0", r.Lines[^1], "and after a restart");
    }

    [Test]
    public static void A_compiled_simplplus_handler_is_caught()
    {
        using var p = new Processor(Paths.TempData());
        p.AddLoader(new LpzLoader());
        using var l = new Logpoints(p);
        l.Add(1, On("function", "FunctionMain"));
        p.LoadProgram(1, SplusTests.BuildProgram());
        string[] Lines() => p.RecentLog(1, 1000).Where(x => x.Message.StartsWith("Logpoint")).Select(x => x.Message).ToArray();
        Assert.Eventually(() => Lines().Contains("Logpoint S-1 FunctionMain ran"), "Function Main at start-up: " + string.Join("|", Lines()));
        var found = l.Find(1, "function", "level").Single();
        Assert.Equal("S-1 LEVEL_OnChange_1", found.Target, "listed by name");
        Assert.True(l.Add(1, On("function", found.Target, "level is {#12}, doubled was {#21}")).Problem == null, "known");
        Assert.True(l.Add(1, On("function", "S-2 LEVEL_OnChange_1", "wrong module")).Problem != null, "another module isn't it");
        var panel = p.Slot(1).FindDevice(4)!;
        panel.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)21);
        Assert.Eventually(() => (ushort)panel.GetFeedback(new JoinKey(SigKind.Analog, 1)) == 42, "the handler ran");
        Assert.True(Lines().Contains("Logpoint level is 21, doubled was 0"), "with the values as it started: " + string.Join("|", Lines()));
        Assert.True(!Lines().Any(x => x.Contains("wrong")), "only the module asked for");
        // The module's own output, which reaches the logic without saying which symbol made it.
        l.Add(1, On("symbol", "S-1"));
        panel.ReceiveInput(new JoinKey(SigKind.Analog, 1), (ushort)4);
        Assert.Eventually(() => Lines().Contains("Logpoint #21 = 8"), "the module as a symbol");
        l.Remove(1, null);
        Assert.True(p.Slot(1).FunctionRan == null && !p.Slot(1).TraceWanted, "off costs nothing");
    }
}
