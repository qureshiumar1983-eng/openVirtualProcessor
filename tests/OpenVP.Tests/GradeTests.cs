using OpenVP.Core;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Stability;

namespace OpenVP.Tests;

/// <summary>The stability grade: the rules, and whole passes on a small room whose display fails.</summary>
public static class GradeTests
{
    private static GradeRun Run(StabilityRig rig, GradeOptions? o = null, CancellationToken cancel = default, GradeRun? into = null, Func<string, IReadOnlyList<string>>? unsupported = null)
    {
        var r = into ?? new GradeRun { Id = "x", Slot = 1, Options = (o ?? Quick).Validated() };
        GradeRunner.Run(rig.Slot, r, rig.Safety, cancel, unsupported);
        return r;
    }
    private static GradeOptions Quick => new() { PhaseSeconds = 30, RecoverSeconds = 30, Controls = ["a", "b", "volume"] };
    private static string Show(GradeRun r) => $"{r.Status}, {r.Grade}: {r.Message}\n{string.Join("\n", r.Rules.Select(x => $"{x.Id} {x.Ok}: {string.Join(" | ", x.Reasons)}"))}\n{string.Join("\n", r.Cases)}\n{string.Join(" / ", r.Notes)}";
    private static GradeRule Rule(GradeRun r, string id) => r.Rules.First(x => x.Id == id);

    [Test]
    public static void The_grade_is_the_lowest_letter_of_the_rules_not_held()
    {
        var fine = new GradeCase();
        var failed = new GradeCase { Device = "Display", Failure = "doesn't answer", RecoveredAfterSeconds = 4 };
        var clean = new GradeFindings([], [], []);
        static SlotFault Threw(int n = 1) => new("exception", "The program threw.", 5, "Press a", n);
        (string Grade, IReadOnlyList<GradeRule> Rules) Judge(GradeFindings f, params GradeCase[] c) => GradeRules.Judge(f, c, new());
        Assert.True(Judge(clean, fine, failed) is { Grade: "A" } a && a.Rules.All(r => r.Ok == true), "all held");
        Assert.True(Judge(clean with { Wiring = null }, fine) is { Grade: "A" } n && n.Rules.Single(r => r.Id == "wiring").Ok == null && n.Rules.Single(r => r.Id == "recovers").Ok == null, "what doesn't apply costs nothing, and says so");
        Assert.Equal("B", Judge(clean with { Uncovered = ["COM-02 has no simulator."] }, fine, failed).Grade, "a device that wasn't tested");
        Assert.Equal("B", Judge(clean, fine, failed with { Different = ["03 d1 off instead of on"] }).Grade, "a light that stays wrong");
        Assert.Equal("C", Judge(clean with { Unsupported = ["symbol X"] }, fine, failed with { Faults = [Threw()] }).Grade, "an exception during a failure");
        Assert.Equal("C", Judge(clean, fine, failed with { SlowestAnswerMs = 1001 }).Grade, "slow");
        Assert.Equal("D", Judge(clean, fine, failed with { RecoveredAfterSeconds = null }).Grade, "never back");
        Assert.Equal("D", Judge(clean, fine, failed with { Over = "The program hung.", Faults = [Threw()] }).Grade, "hung");
        var f = Judge(clean, fine with { Faults = [Threw(3)] }, failed);
        Assert.True(f.Grade == "F" && f.Rules.Single(r => r.Ok == false).Reasons.Single() == "Everything works: The program threw. (3 times) After: Press a", f.Rules[0].ToString());
        Assert.True(Judge(clean with { Unsupported = Enumerable.Range(0, 100).Select(i => "s" + i).ToList() }, fine).Rules.Single(r => r.Id == "supported").Reasons.Count == 21, "a long list is cut, and says so");
        foreach (var bad in new[] { Quick with { PhaseSeconds = 1 }, Quick with { AnswerMs = 0 }, Quick with { MaxMinutes = 0 }, Quick with { StartAt = new DateTime(1990, 1, 1) } }) Assert.Throws<ArgumentException>(() => bad.Validated());
    }

    [Test]
    public static void A_sound_program_gets_an_A_with_its_evidence()
    {
        using var rig = new StabilityRig();
        var r = Run(rig);
        Assert.True(r is { Grade: "A", Status: FuzzStatus.Passed } && r.Cases.Count == 3, Show(r));
        Assert.True(r.Cases[0].Device == null && r.Cases.Skip(1).All(c => c is { Device: "Display", RecoveredAfterSeconds: >= 0 and <= 10, Actions: 9 }), Show(r));
        Assert.True(rig.Slot is { State: SlotState.Running, Clock.Scale: 1 } && !rig.Slot.Io.Redirects.Fence.IsUp && !rig.Slot.Io.Simulators.All[0].Faults.Any, "put back");
        Assert.True(Run(rig, unsupported: _ => ["Symbol Magic isn't supported yet."]) is { Grade: "B" } b && Rule(b, "supported").Reasons.Single().Contains("Magic"), "what can't run");
    }

    [Test]
    public static void Each_weakness_costs_what_its_rule_says()
    {
        foreach (var (bug, grade, rule, words) in new[]
        {
            ("throws", "F", "works", "a went wrong"), ("hangs", "F", "works", "doesn't get through"), ("gives up", "D", "recovers", "Display doesn't answer"),
            ("trusts replies", "C", "no-faults", "Display sends garbage"), ("waits for the display", "C", "answers", "panels waited"), ("sticks", "B", "same-after", "off instead of on")
        })
        {
            using var rig = new StabilityRig(bug);
            var r = Run(rig);
            Assert.True(r.Grade == grade && Rule(r, rule) is { Ok: false } x && x.Reasons.Any(w => w.Contains(words)), $"{bug}: {Show(r)}");
            Assert.True(r.Status == (grade == "B" ? FuzzStatus.Passed : FuzzStatus.Failed) && rig.Slot.State == SlotState.Running, bug + " status");
        }
    }

    [Test]
    public static void A_network_device_drops_off_hangs_and_sends_garbage()
    {
        foreach (var bug in new[] { "", "never reconnects" })
        {
            var port = IntegrationServiceTests.FreePort();
            using var rig = new StabilityRig($"port {port} {bug}", simulator: false);
            rig.Slot.Io.Simulators.Add(new SimDef { Name = "Display", Kind = "tcp", Port = port, Rules = { new SimRule { Match = "PWR?", Reply = "PWR=1\\r" } } });
            var r = Run(rig);
            Assert.True(r.Cases.Select(c => c.Failure).SequenceEqual([null, "drops off the network", "stays connected but doesn't answer", "sends garbage"]), bug + ": " + Show(r));
            if (bug == "") Assert.True(r.Grade == "A", Show(r));
            else Assert.True(r.Grade == "D" && Rule(r, "recovers").Reasons.Single().Contains("drops off the network"), Show(r));
        }
    }

    [Test]
    public static void What_was_not_tested_is_said()
    {
        using var bare = new StabilityRig(simulator: false);
        var r = Run(bare);
        Assert.True(r.Grade == "B" && Rule(r, "covered").Reasons.Any(x => x.Contains("Nothing answers on COM-01")) && Rule(r, "recovers").Ok == null, "a port without a simulator: " + Show(r));
        using var idle = new StabilityRig("no display");
        idle.Slot.Io.Simulators.Add(new SimDef { Name = "Spare", Kind = "tcp" });
        var i = Run(idle);
        Assert.True(i.Grade == "B" && Rule(i, "covered").Reasons.Any(x => x.Contains("Spare")) && i.Cases.Count == 1, "a simulator the program never talks to: " + Show(i));
        using var none = new StabilityRig("no display");
        Assert.True(Run(none) is { Grade: "A" } a && a.Message.Contains("0 devices"), "a program without devices");
    }

    [Test]
    public static void Stopped_or_locked_there_is_no_grade()
    {
        using var rig = new StabilityRig();
        foreach (var how in new[] { "stop", "lock" })
        {
            var run = new GradeRun { Options = (Quick with { PhaseSeconds = 3600, RecoverSeconds = 3600 }).Validated() };
            using var cancel = new CancellationTokenSource();
            var t = Task.Run(() => Run(rig, null, cancel.Token, run));
            Assert.Eventually(() => run.Cases.Count > 0, how + " begins", 60_000);
            if (how == "stop") cancel.Cancel(); else rig.LockedBy = "Slot 1 is locked by Sam.";
            Assert.True(t.Wait(20_000) && run is { Status: FuzzStatus.Stopped, Grade: null, Cases.Count: > 0 } && run.Message.Contains(how == "stop" ? "Someone" : "Sam"), how + ": " + Show(run));
        }
        Assert.True(Run(rig) is { Status: FuzzStatus.Error, Grade: null }, "locked");
    }
}
