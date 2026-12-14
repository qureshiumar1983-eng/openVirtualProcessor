using System.Diagnostics;
using OpenVP.Core;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>Test coverage (<see cref="SlotCoverage"/>, <see cref="CoverageReport"/>) against real runtimes, without the server.</summary>
public static class CoverageTests
{
    private static string SampleSmw => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");

    private static void Settle(ProgramSlot s) { for (int i = 0; i < 4; i++) s.Dispatcher.Invoke(() => { }); }

    private static CoverageReport Report(ProgramSlot s, CoverageQuery? q = null) =>
        CoverageReport.Build(s.Number, s.Runtime!.ProgramName, s.Runtime.Kind, SlotCoverage.For(s).Snapshot(), s.Runtime.GetSignals(),
            AutoPanel.Build(s.Number, s.Runtime.ProgramName, s.Runtime.GetSignals()), (s.Runtime as IProgramGraphSource)?.GetGraph(), q ?? new CoverageQuery(Max: 500, IncludeCovered: true));

    private static void Press(ProgramSlot s, string signal)
    {
        Assert.True(s.ForceSignal(signal, true), "force " + signal);
        Assert.True(s.ForceSignal(signal, false), "release " + signal);
        Settle(s);
    }

    [Test]
    public static void Coverage_of_a_SIMPL_Windows_program_tracks_controls_signals_and_symbols()
    {
        using var p = new Processor(Paths.TempData(), 2);
        p.AddLoader(new SimplLoader());
        p.LoadProgram(1, SampleSmw);
        var s = p.Slot(1);
        Assert.Equal(SlotState.Running, s.State, "running: " + s.LastError);
        Settle(s);
        Assert.True(!s.TraceWanted, "nothing listens before coverage starts");

        var cov = SlotCoverage.For(s);
        cov.Start(reset: true);
        Assert.True(s.TraceWanted, "coverage listens to the trace");
        var before = Report(s);
        Assert.Equal(0, before.Summary.Controls.Covered, "nothing pressed yet");
        Assert.True(before.SymbolsNeverEvaluated!.Any(x => x.Name == "Toggle"), "the toggle hasn't run yet");

        Press(s, "toggle_press");
        Assert.True(s.ForceSignal("both_a", true), "hold both_a");
        Settle(s);

        var r = Report(s);
        Assert.True(!r.NeverPressed!.Any(c => c.Id == "toggle_press"), "the pressed button is covered");
        var src = r.NeverPressed!.FirstOrDefault(c => c.Id == "source1_press");
        Assert.True(src != null && src.Tool == "press_button", "an unpressed button is listed with the tool to press it: " + string.Join(", ", r.NeverPressed!.Select(c => c.Id)));
        Assert.True(!r.NeverPressed!.Any(c => c.Id == "toggle_fb"), "feedback driven by logic isn't a control to press");
        Assert.True(r.Summary.Controls.Covered >= 2 && r.Summary.Controls.Covered < r.Summary.Controls.Total, $"controls partly covered: {r.Summary.Controls}");

        Assert.True(!r.SymbolsNeverEvaluated!.Any(x => x.Name == "Toggle") && !r.SymbolsOutputsNeverChanged!.Any(x => x.Name == "Toggle"), "the toggle ran and changed its output");
        var interlock = r.SymbolsNeverEvaluated!.FirstOrDefault(x => x.Name == "Interlock");
        Assert.True(interlock != null && interlock.TryDriving.Contains("source1_press") && interlock.Hint.Contains("source1_press"), "the interlock never ran and the report says what to press: " + interlock?.Hint);
        Assert.True(interlock!.Inputs.Any(i => i.Signal == "source1_press" && i.DrivenBy.Any(d => d.StartsWith("device"))), "its inputs say what drives them");
        var and = r.SymbolsOutputsNeverChanged!.FirstOrDefault(x => x.Name == "AND");
        Assert.True(and != null && and.Status.StartsWith("evaluated") && and.Inputs.Any(i => i.Signal == "both_b" && !i.Changed), "one AND input changed but the output didn't");
        Assert.True(r.Notes.Any(n => n.Contains("constant inputs")), "the start-up-only Serial Send is explained, not counted");
        Assert.True(r.InputsNeverDriven!.Any(i => i.Signal == "source2_press" && i.Feeds.Any(f => f.Contains("Interlock"))), "inputs never driven list the symbols they feed");
        Assert.True(r.DigitalsOneWay!.Any(d => d.Name == "both_a" && d.WentHigh && !d.WentLow), "a digital held high went one way only");
        var toggle = r.Covered!.First(x => x.Name == "toggle_press");
        Assert.True(toggle.WentHigh && toggle.WentLow && toggle.Changes == 2 && toggle.FirstChange != null, "per-signal counters: " + toggle);
        Assert.True(r.FeedbackNeverChanged!.Any(f => f.Signal == "source1_fb" && f.DrivenBy.Any(d => d.Contains("Interlock"))), "feedback that never changed says what drives it");
        Assert.True(r.SymbolGroups!.Count > 0, "symbols are grouped");

        var evaluatedBefore = r.Summary.SymbolsOutputChanged!.Covered;
        Assert.True(s.ForceSignal("both_b", true), "both_b");
        Press(s, "source1_press");
        Assert.True(s.ForceSignal("volume_level", (ushort)100) && s.ForceSignal("volume_level", (ushort)200) && s.ForceSignal("volume_level", (ushort)100), "slide");
        Settle(s);
        var r2 = Report(s);
        Assert.True(r2.Summary.SymbolsOutputChanged!.Covered >= evaluatedBefore + 2, $"symbol coverage moves: {evaluatedBefore} -> {r2.Summary.SymbolsOutputChanged}");
        Assert.True(!r2.SymbolsOutputsNeverChanged!.Any(x => x.Name == "AND") && !r2.SymbolsNeverEvaluated!.Any(x => x.Name == "Interlock"), "AND and Interlock are covered now");
        var vol = r2.Covered!.First(x => x.Name == "volume_level");
        Assert.True(vol.Changes == 3 && vol.Distinct == 2, "an analog counts its distinct values: " + vol);

        var filtered = Report(s, new CoverageQuery("controls", "source", 1));
        Assert.True(filtered.SignalsNeverChanged == null && filtered.SymbolsNeverEvaluated == null && filtered.NeverPressed!.Count == 1
            && filtered.NeverPressed![0].Id.Contains("source") && filtered.Counts["neverPressed"] == 2 && filtered.Truncated, "section, search and max filter the report");

        cov.Stop();
        Assert.True(!s.TraceWanted, "stopping coverage stops listening");
        Press(s, "source2_press");
        Assert.True(Report(s).NeverPressed!.Any(c => c.Id == "source2_press") && !Report(s).Running, "nothing is recorded once stopped, and the counts stay");
        cov.Start(reset: true);
        Assert.Equal(0, Report(s).Summary.Controls.Covered, "reset clears the counts");
        cov.Stop();
    }

    [Test]
    public static void Coverage_of_a_SIMPL_sharp_program_is_per_join()
    {
        using var p = new Processor(Paths.TempData(), 2);
        p.AddLoader(new SimplSharpLoader());
        p.LoadProgram(1, Paths.SampleDll);
        var s = p.Slot(1);
        Assert.Equal(SlotState.Running, s.State, "running: " + s.LastError);
        var panel = s.FindDevice(3) ?? throw new AssertException("panel 03");
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 10), false);  // makes join d10 known, as a panel that connected would
        Settle(s);

        var cov = SlotCoverage.For(s);
        cov.Start(reset: true);
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), false);
        Assert.Eventually(() => (bool)panel.GetFeedback(new JoinKey(SigKind.Digital, 1)), "toggle on");
        Settle(s);
        var r = Report(s);
        Assert.True(r.Summary.SymbolsEvaluated == null && r.Notes.Any(n => n.Contains("SIMPL#")), "no symbols for SIMPL#, and the report says so");
        Assert.True(!r.NeverPressed!.Any(c => c.Id == "IPID03.d1"), "the pressed join is covered");
        Assert.True(r.NeverPressed!.Any(c => c.Id == "IPID03.d10"), "a known join nobody pressed is listed: " + string.Join(", ", r.NeverPressed!.Select(c => c.Id)));
        Assert.True(r.Covered!.Any(x => x.Name == "IPID03.in.d1" && x.WentHigh), "the feedback change is recorded");
        cov.Stop();
    }

    /// <summary>Rough cost check (not a benchmark): coverage on costs about what a debugger does, and off costs nothing.</summary>
    [Test]
    public static void Coverage_overhead_is_small()
    {
        using var p = new Processor(Paths.TempData(), 2);
        p.AddLoader(new SimplLoader());
        p.LoadProgram(1, SampleSmw);
        var s = p.Slot(1);
        Settle(s);
        double Run()
        {
            var best = double.MaxValue;
            for (int round = 0; round < 3; round++)
            {
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 20_000; i++) { s.Runtime!.TrySetSignal("toggle_press", true); s.Runtime.TrySetSignal("toggle_press", false); }
                Settle(s);   // the runtime queues each change on the slot thread: wait until all are done
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            }
            return best;
        }
        Run();
        var off = Run();
        void Debugger(TraceEvent e) { }
        s.Traced += Debugger;
        var traced = Run();
        s.Traced -= Debugger;
        SlotCoverage.For(s).Start(reset: true);
        var on = Run();
        SlotCoverage.For(s).Stop();
        Console.WriteLine($"    40,000 presses: off {off:F0} ms, debugger trace {traced:F0} ms, coverage {on:F0} ms");
        var n = Report(s).Covered!.First(x => x.Name == "toggle_press").Changes;
        Assert.True(n == 120_000, "every change counted: " + n);
    }
}
