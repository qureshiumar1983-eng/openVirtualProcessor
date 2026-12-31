using OpenVP.Core;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Stability;

namespace OpenVP.Tests;

/// <summary>Soak tests: the scenario, the verdict, and whole runs on a small room.</summary>
public static class SoakTests
{
    private static readonly string[] Controls = ["a", "b", "volume"];
    private static SoakScenario Day => new() { Days = 0.5, Panels = 2, ActionsPerHour = 40, QuietActionsPerHour = 5, Seed = 7, Controls = Controls, StartAt = new DateTime(2026, 5, 4, 6, 0, 0) };
    private static SoakRun Run(StabilityRig rig, SoakScenario s, CancellationToken cancel = default, SoakRun? into = null)
    {
        var r = into ?? new SoakRun { Id = "x", Slot = 1, Scenario = s.Validated() };
        SoakRunner.Run(rig.Slot, r, rig.Safety, cancel);
        return r;
    }
    private static string Show(SoakRun r) => $"{r.Status}: {r.Message}\n{string.Join("\n", r.Checks)}\n{string.Join("\n", r.Faults)}\n{string.Join(" / ", r.Notes)}\n{string.Join("\n", r.Samples.Select((s, i) => (s, i)).Where(x => x.i % 8 == 0).Select(x => x.s))}";
    private static SoakCheck Check(SoakRun r, string id) => r.Checks.First(c => c.Id == id);

    [Test]
    public static void A_scenario_is_read_or_says_what_is_wrong()
    {
        var s = SoakScenario.Parse("""{ "name": "Office", "days": 5, "workDays": ["monday", "friday"], "workFrom": "09:00", "limits": { "memoryGrowthMb": 5 } } // mine""").Validated();
        Assert.True(s is { Name: "Office", Days: 5, Panels: 3, Limits: { MemoryGrowthMb: 5, ThreadGrowth: 5 }, Seed: not null, StartAt.DayOfWeek: DayOfWeek.Monday } && s.WorkFrom == new TimeOnly(9, 0) && s.WorkDays.Count == 2, s.ToString());
        Assert.Equal(s.Write(), SoakScenario.Parse(s.Write()).Validated().Write(), "a written one reads the same");
        Assert.Equal(3.0, SoakScenario.Parse(" ").Days, "nothing: the usual one");
        foreach (var (bad, word) in new[] { ("{", "valid JSON"), ("""{"dayz":3}""", "no such setting"), ("""{"days":"many"}""", "days"), ("""{"workDays":["someday"]}""", "workDays"), (new string(' ', 70_000) + "{}", "") })
            try { SoakScenario.Parse(bad); Assert.True(bad.Trim() == "{}", "accepted: " + bad); } catch (ArgumentException e) { Assert.True(e.Message.Contains(word), e.Message); }
        foreach (var bad in new[] { Day with { Days = 0 }, Day with { Days = double.NaN }, Day with { Panels = 101 }, Day with { WorkFrom = new(18, 0), WorkTo = new(8, 0) }, Day with { MaxMinutes = 0 }, Day with { Rules = ["sometimes a"] }, Day with { Limits = new() { MemoryGrowthMb = -1 } } })
            Assert.Throws<ArgumentException>(() => bad.Validated());
    }

    [Test]
    public static void People_press_more_in_the_working_day()
    {
        var s = Day with { ActionsPerHour = 100, QuietActionsPerHour = 2 };
        var (t, end, random, work, quiet) = (new DateTime(2026, 5, 4), new DateTime(2026, 5, 11), new Random(1), 0, 0);
        while (s.Next(t, end, random) is { } next) { Assert.True(next > t && next < end, "goes on"); t = next; if (s.RateAt(t).PerHour == 100) work++; else quiet++; }
        Assert.True(work is > 4500 and < 5500 && quiet is > 150 and < 300, $"5 days of 10 h, 118 quiet hours: {work}, {quiet}");
        Assert.True((s with { ActionsPerHour = 0, QuietActionsPerHour = 0 }).Next(t, end, random) == null, "nobody there");
    }

    [Test]
    public static void Growth_is_told_from_warming_up_and_from_odd_samples()
    {
        static List<SoakSample> Of(Func<int, double> memory) => Enumerable.Range(0, 40).Select(i => new SoakSample(i, i * 10, memory(i), null, 10, 0, 3, 0, 0, 0)).ToList();
        static SoakCheck Memory(Func<int, double> memory) => SoakVerdict.Judge(Of(memory), new SoakLimits { MemoryGrowthMb = 10 }, [])[0];
        Assert.True(Memory(i => i < 8 ? 50 + i * 10 : 130) is { Ok: true, Value: 0 }, "warming up isn't growth");
        Assert.True(Memory(i => i == 39 || i == 20 ? 500 : 80) is { Ok: true, Value: 0 }, "odd samples");
        var leak = Memory(i => 50 + i * 2);
        Assert.True(leak is { Ok: false, Value: 40 } && leak.Text.Contains("48 MB a day"), leak.ToString());
        Assert.True(Memory(i => i < 15 ? 50 : 90) is { Ok: false } step && step.Text.Contains("stayed level"), "a step");
        var all = SoakVerdict.Judge(Of(_ => 1).Take(6).ToList(), new(), [new("exception", "It threw", 1, "a", 3)], ("slow one", 5000, 2), (50, "Press a"));
        Assert.True(all.Where(c => c.Id is "memory" or "threads").All(c => c.Ok == null) && all.Single(c => c.Id == "handles").Text.Contains("doesn't say"), "too short to tell");
        Assert.True(all.Where(c => c.Ok == false).Select(c => c.Id).SequenceEqual(["slowest-event", "faults"]), string.Join("\n", all));
    }

    [Test]
    public static void A_sound_program_passes_and_the_seed_repeats_it()
    {
        using var rig = new StabilityRig();
        var r = Run(rig, Day with { PanelDropsPerDay = 6, DeviceDropsPerDay = 6 });
        Assert.True(r.Status == FuzzStatus.Passed && r.ActionsDone > 300 && Math.Abs(r.HoursDone - 12) < 0.1 && r.Samples.Count is >= 20 and <= SoakRunner.MostSamples, Show(r));
        Assert.True(r.Samples.Zip(r.Samples.Skip(1)).All(p => p.First.Hours < p.Second.Hours && p.First.Actions <= p.Second.Actions), "samples in order");
        Assert.True(rig.Slot is { State: SlotState.Running, Clock.Scale: 1 } && !rig.Slot.Io.Redirects.Fence.IsUp && !rig.Slot.Io.Simulators.All[0].Faults.Any && rig.Slot.Dispatcher.SlowEvent == null, "put back");
        Assert.Equal(r.ActionsDone, Run(rig, Day with { PanelDropsPerDay = 6, DeviceDropsPerDay = 6 }).ActionsDone, "the same again");
    }

    [Test]
    public static void Each_kind_of_leak_is_named()
    {
        foreach (var (bug, id) in new[] { ("memory leak", "memory"), ("thread leak", "threads"), ("timer leak", "timers") })
        {
            using var rig = new StabilityRig(bug);
            var r = Run(rig, Day with { Limits = new() { MemoryGrowthMb = 20 } });
            Assert.True(r.Status == FuzzStatus.Failed && Check(r, id) is { Ok: false } c && c.Text.Contains("kept growing"), bug + " " + Show(r));
        }
    }

    [Test]
    public static void Slow_events_waits_and_faults_are_counted_and_it_goes_on()
    {
        using var rig = new StabilityRig("slow, throws");
        var r = Run(rig, Day with { Days = 0.25, Limits = new() { SlowestEventMs = 20 } });
        Assert.True(r.Status == FuzzStatus.Failed && r.Faults.Single() is { Kind: "exception", Count: > 20 } && r.HoursDone > 5.9, Show(r));
        Assert.True(Check(r, "slowest-event").Ok == false && r.SlowEvents[0] is { Name: "press a", Ms: >= 25 }, Show(r));

        using var asleep = new StabilityRig("sleeps");
        var s = Run(asleep, Day with { Days = 0.2 });
        Assert.True(Check(s, "slowest-answer") is { Ok: false, Value: > 2500 and < 5000 } w && w.Text.Contains("Press a"), "a pause of the program's own counts in its time: " + Show(s));

        using var hung = new StabilityRig("hangs");
        var h = Run(hung, Day);
        Assert.True(h.Status == FuzzStatus.Failed && h.Message.Contains("hung") && Check(h, "faults").Ok == false && hung.Slot.State == SlotState.Running, "a program that hangs ends it: " + Show(h));
    }

    [Test]
    public static void Stopping_a_lock_and_a_slot_that_is_not_safe()
    {
        using var rig = new StabilityRig();
        foreach (var how in new[] { "stop", "lock" })
        {
            var run = new SoakRun { Scenario = (Day with { Days = 30 }).Validated() };
            using var cancel = new CancellationTokenSource();
            var t = Task.Run(() => Run(rig, Day, cancel.Token, run));
            Assert.Eventually(() => run.ActionsDone > 5, how + " begins", 20_000);
            if (how == "stop") cancel.Cancel(); else rig.LockedBy = "Slot 1 is locked by Sam.";
            Assert.True(t.Wait(20_000) && run.Status == FuzzStatus.Stopped && run.Checks.Count == 0 && run.Message.Contains(how == "stop" ? "Someone" : "Sam"), how + ": " + Show(run));
        }
        Assert.True(Run(rig, Day) is { Status: FuzzStatus.Error } l && l.Message.Contains("Sam"), "locked");
        rig.LockedBy = null;
        Assert.True(Run(rig, Day with { Controls = ["ghost"] }) is { Status: FuzzStatus.Error } g && g.Message.Contains("ghost"), "a name that is nothing");
    }
}
