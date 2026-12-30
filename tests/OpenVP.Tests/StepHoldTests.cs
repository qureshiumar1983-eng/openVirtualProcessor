using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Time-limited stepping for an assistant (<see cref="SignalStepper.HoldFor"/>) and looking back in the journal, on a real slot with a hand-driven clock.</summary>
public static class StepHoldTests
{
    // press -> AND -> mid -> AND -> fb: one press makes three changes.
    private const string Smw = "[\nObjTp=Hd\nPgmNm=Chain\n]\n[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n" +
        "[\nObjTp=Sg\nH=10\nNm=press\n]\n[\nObjTp=Sg\nH=11\nNm=mid\n]\n[\nObjTp=Sg\nH=12\nNm=fb\n]\n" +
        "[\nObjTp=Sm\nH=5\nSmC=6840\nNm=XPanel\nDvH=589\nn1I=1\nn1O=1\nmI=1\nmO=1\nI1=12\nO1=10\n]\n" +
        "[\nObjTp=Sm\nH=20\nSmC=0\nNm=AND\nmI=2\nmO=1\nI1=10\nI2=2\nO1=11\n]\n" +
        "[\nObjTp=Sm\nH=21\nSmC=0\nNm=AND\nmI=2\nmO=1\nI1=11\nI2=2\nO1=12\n]\n";

    private sealed class Rig : IDisposable
    {
        public readonly Processor P = new(Paths.TempData());
        public long Now;
        public readonly List<StepHoldEnd> Ended = new();
        public ProgramSlot Slot => P.Slot(1);
        public SignalStepper St => Slot.Stepper;

        public Rig()
        {
            P.AddLoader(new SimplLoader());
            Load();
            St.Clock = () => Interlocked.Read(ref Now);
            St.HoldEnded += e => { lock (Ended) Ended.Add(e); };
        }

        public void Load()
        {
            var path = Path.Combine(Paths.TempData(), "chain.smw");
            File.WriteAllText(path, Smw);
            File.WriteAllText(Path.ChangeExtension(path, ".openvp.json"), "{ \"ipids\": { \"5\": \"03\" } }");
            P.LoadProgram(1, path);
        }

        public void Press(bool on) => Slot.FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Digital, 1), on);
        public object Value(string n) => Slot.Runtime!.GetSignals().Single(s => s.Name == n).Value;
        public void Dispose() => P.Dispose();
    }

    [Test]
    public static void A_hold_lets_the_program_run_when_its_owner_goes_quiet()
    {
        using var r = new Rig();
        r.St.Configure(onlyBreakSignals: true, breakSignals: new[] { "press" }, conditions: new[] { "fb = 1" }); // a person's own, not switched on
        r.St.HoldFor("a", "Assistant", 60, everyChange: false, new[] { "mid" });
        Assert.Equal("mid", string.Join(",", r.St.BreakSignals), "the assistant's breakpoints replace the person's");
        Assert.Equal(0, r.St.Conditions.Count, "conditions too");
        r.Press(true);
        Assert.Eventually(() => r.St.IsPaused, "stopped");
        Assert.Equal("mid", r.St.Paused!.Signal, "at mid");
        Assert.True(r.Value("fb") is false, "what mid drives waits");

        r.Now = 50_000;
        Assert.True(r.St.RenewHold("a"), "a sign of life");
        r.Now = 109_000; r.St.CheckHold();
        Assert.True(r.St.IsPaused, "59 s after the last call it is still held");
        r.Now = 110_000; r.St.CheckHold();
        Assert.True(!r.St.Enabled && r.St.Hold == null, "60 s after it, let go");
        Assert.Eventually(() => r.Value("fb") is true, "and the program goes on");
        Assert.Equal(SignalStepper.HoldTimedOut, r.Ended.Single().Why, "said why");
        Assert.Equal("press", string.Join(",", r.St.BreakSignals), "the person's breakpoints are back");
        Assert.Equal("fb = 1", string.Join(",", r.St.Conditions), "and conditions");
        Assert.True(r.St.OnlyBreakSignals && !r.St.RenewHold("a") && !r.St.NextHeld("a"), "nothing left of the hold");
    }

    [Test]
    public static void The_timer_ends_a_hold_without_any_call()
    {
        using var r = new Rig();
        r.St.HoldFor("a", "Assistant", 5, everyChange: true);
        r.Press(true);
        Assert.Eventually(() => r.St.IsPaused, "stopped");
        r.Now = 5_000; // nothing else calls: the hold's own timer has to notice
        Assert.Eventually(() => !r.St.Enabled && r.Value("fb") is true, "runs again");
    }

    [Test]
    public static void Armed_breakpoints_end_too_so_a_later_press_cant_freeze_the_room()
    {
        using var r = new Rig();
        r.St.HoldFor("a", "Assistant", 10, everyChange: false, conditions: new[] { "mid = 1" });
        r.Now = 10_000; r.St.CheckHold();
        r.Press(true);
        Assert.Eventually(() => r.Value("fb") is true, "a person's press runs straight through");
        Assert.True(!r.St.IsPaused, "never stopped");
    }

    [Test]
    public static void Only_the_owner_steps_and_a_person_can_take_over_or_let_it_run()
    {
        using var r = new Rig();
        r.St.Configure(breakSignals: new[] { "fb" });
        r.St.HoldFor("a", "Assistant", 60, everyChange: true);
        Assert.Throws<InvalidOperationException>(() => r.St.HoldFor("b", "Other", 60, true));
        r.Press(true);
        Assert.Eventually(() => r.St.Paused?.Signal == "press", "stopped at press");
        Assert.True(!r.St.NextHeld("b") && !r.St.ReleaseHold("b"), "another assistant can't step or resume");
        Assert.True(r.St.NextHeld("a"), "the owner can");
        Assert.Eventually(() => r.St.Paused?.Signal == "mid", "the next change");

        Assert.True(r.St.TakeOver(), "a person takes over");
        r.Now = 1_000_000; r.St.CheckHold();
        Assert.True(r.St.IsPaused && r.St.BreakSignals.Contains("fb"), "it stays stopped for the person, whose own marks are kept");
        Assert.True(!r.St.NextHeld("a"), "the assistant can't step any more");
        Assert.True(Assert.Throws<InvalidOperationException>(() => r.St.HoldFor("a", "Assistant", 60, true)).Message.Contains("debugger window"), "nor start again");
        r.St.Run();
        Assert.Eventually(() => r.Value("fb") is true, "Run lets it go");

        r.St.HoldFor("a", "Assistant", 60, everyChange: true);
        r.St.Run();
        Assert.True(r.St.Hold == null && r.St.LastHoldEnd!.Why == SignalStepper.HoldRunByOther, "a person's Run ends a hold");
        r.St.HoldFor("a", "Assistant", 60, everyChange: true);
        r.P.Slot(1).Stop();
        Assert.True(r.St.Hold == null && !r.St.Enabled, "stopping the program ends it as well");
    }

    [Test]
    public static void A_bad_condition_changes_nothing_and_limits_are_kept()
    {
        using var r = new Rig();
        Assert.Throws<ArgumentException>(() => r.St.HoldFor("a", "Assistant", 60, false, conditions: new[] { "((" }));
        Assert.Throws<ArgumentException>(() => r.St.HoldFor("a", "Assistant", 60, false, Enumerable.Range(0, 201).Select(i => "s" + i)));
        Assert.True(r.St.Hold == null && !r.St.Enabled, "no hold");
        Assert.Equal(SignalStepper.MaxHoldSeconds, r.St.HoldFor("a", "Assistant", 99_999, true).Seconds, "never longer than the limit");
    }

    [Test]
    public static void A_live_suite_and_a_hold_keep_out_of_each_others_way()
    {
        using var r = new Rig();
        using (var live = r.St.KeepRunning("a live test is running"))
        {
            Assert.True(live != null, "a live test starts");
            Assert.True(Assert.Throws<InvalidOperationException>(() => r.St.HoldFor("a", "Assistant", 60, true)).Message.Contains("live test"), "no hold while it runs");
        }
        r.St.HoldFor("a", "Assistant", 60, everyChange: false, new[] { "mid" });
        var suite = TestSuite.Parse("{\"name\":\"t\",\"live\":{},\"tests\":[{\"name\":\"x\",\"steps\":[{\"wait\":1}]}]}");
        var res = TestSuiteRunner.RunAsync(suite, r.Slot).GetAwaiter().GetResult();
        Assert.True(res.Error?.Contains("holding slot 1") == true && res.Tests.Count == 0, "and a live test doesn't start on a held slot: " + res.Error);
    }

    [Test]
    public static void Conditions_know_all_values_when_a_debugger_was_already_open()
    {
        using var r = new Rig();
        using var window = r.Slot.Monitor.AcquireTrace(); // an open window listens, but keeps no values
        r.Press(true);
        Assert.Eventually(() => r.Value("fb") is true, "on");
        r.St.HoldFor("a", "Assistant", 60, everyChange: false, conditions: new[] { "mid = 0 && fb = 1" });
        r.Press(false);
        Assert.Eventually(() => r.St.Paused?.Signal == "mid", "fb's value was known although it hadn't changed since");
        r.St.Run();
    }

    [Test]
    public static void The_journal_gives_the_values_at_an_earlier_change()
    {
        using var r = new Rig();
        using var j = new SignalJournal(r.Slot);
        Assert.True(j.ValuesAt(0) == null, "nothing before recording");
        j.Touch();
        r.Press(true); Assert.Eventually(() => r.Value("fb") is true, "on");
        r.Press(false); Assert.Eventually(() => r.Value("fb") is false, "off");
        Assert.Eventually(() => j.Read().Count(e => e.Event.Signal == "fb") == 2, "six changes recorded");
        var mid = j.Read().First(e => e.Event.Signal == "mid").Seq;
        var at = j.ValuesAt(mid)!.ToDictionary(v => v.Signal);
        Assert.True(at["press"].Then is true && at["mid"].Then is true && at["fb"].Then is false, "just after mid came on fb wasn't on yet");
        Assert.True(at["press"].Differs && !at["fb"].Differs && at.Values.All(v => v.Known), "compared with now");
        Assert.True(j.ValuesAt(j.EarliestPoint)!.All(v => v.Then is not true || v.Signal == "1"), "before the first change everything was off");
        Assert.True(j.ValuesAt(j.Mark) == null, "the future isn't known");
        r.Load();
        Assert.True(j.ValuesAt(mid) == null, "another program's history isn't shown for this one");
    }

    [Test]
    public static void Values_stay_right_after_old_changes_drop_out_of_the_journal()
    {
        using var r = new Rig();
        using var j = new SignalJournal(r.Slot);
        j.Touch();
        r.Slot.Trace("press", SigKind.Digital, true, "test");
        for (var i = 0; i < SignalJournal.Capacity; i++) r.Slot.Trace("mid", SigKind.Digital, i % 2 == 0, "test");
        Assert.True(j.Read().All(e => e.Event.Signal == "mid"), "the change of press is gone from the list");
        Assert.True(j.ValuesAt(j.EarliestPoint)!.Single(v => v.Signal == "press").Then is true, "its value is not");
        Assert.True(j.ValuesAt(j.EarliestPoint - 1) == null, "earlier than that isn't kept");
    }
}
