using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Test coverage: which controls, signals and logic symbols testing never exercised (see <see cref="SlotCoverage"/>, <see cref="CoverageEndpoints"/>).</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "start_coverage", Title = "Start test coverage", Destructive = true)]
    [Description("Starts recording test coverage for a slot's program: from now on OpenVP notes every signal change (how often, whether a digital went both high and low, how many values an analog took) and, for SIMPL Windows programs, which logic symbols ran and whether their outputs changed. Call it before testing (press_button, set_value, test_all_buttons, replay_recording), then get_coverage shows what the testing never reached. reset=true clears what earlier testing recorded; without it a stopped session carries on. Costs about what an open debugger does while on.")]
    public object StartCoverage(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Clear what was recorded before (default true).")] bool reset = true)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var s = P.Slot(slot);
        if (s.Runtime == null) throw new McpException($"Slot {slot} has no program. Load one with load_program.");
        SlotCoverage.For(s).Start(reset);
        bridge.Note?.Invoke("coverage", $"Started coverage{(reset ? " (reset)" : "")} in slot {slot} (MCP)", slot);
        return CoverageEndpoints.Report(s, new CoverageQuery("summary"));
    }

    [McpServerTool(Name = "get_coverage", Title = "Get test coverage", ReadOnly = true, Idempotent = true)]
    [Description("The coverage report since start_coverage: summary percentages (signals that changed, panel controls pressed or set, feedback that changed, digitals seen both high and low, and for SIMPL Windows programs logic symbols evaluated and with an output that changed), then what was never exercised: neverPressed (each with the id to pass to press_button or set_value), feedbackNeverChanged (with the logic that drives it), signalsNeverChanged, digitalsOneWay (went high but never low, or the reverse), symbolsNeverEvaluated and symbolsOutputsNeverChanged (each symbol with its folder/macro group, path, inputs with what drives them, and tryDriving: controls upstream to press to reach it, plus a hint), inputsNeverDriven and per-group symbol counts. When a smart-graphics panel project is loaded for the slot (load_panel), panelUi adds real panel UI coverage per IP ID: touchable controls pressed or set by anyone (real panels, MCP, test suites) and feedback joins that changed, pages shown, untouchedByPage (control ids and labels to pass to press_panel_button / set_panel_control) and feedbackNeverChanged. counts gives each list's full size before max. Use it to plan the next tests, then call it again to see coverage go up.")]
    public object GetCoverage(
        [Description("Slot number, 1-based.")] int slot,
        [Description("What to include: all (default), summary, controls, signals, symbols or panel (only the real panel UI coverage).")] string section = "all",
        [Description("Only entries whose name, control id, label, group or symbol path contain this text (case-insensitive).")] string? search = null,
        [Description("At most this many entries per list (default 50).")] int max = 50,
        [Description("Also list every signal that did change, with its counters (default false).")] bool includeCovered = false)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        if (SlotCoverage.Existing(s)?.Started == null) throw new McpException($"Coverage hasn't been started in slot {slot}. Call start_coverage first, then test the program.");
        if (s.Runtime == null) throw new McpException($"Slot {slot} has no program.");
        var sec = (section ?? "all").Trim().ToLowerInvariant();
        if (sec is not ("" or "all" or "summary" or "controls" or "signals" or "symbols" or "panel")) throw new McpException("section must be all, summary, controls, signals, symbols or panel.");
        return CoverageEndpoints.Report(s, new CoverageQuery(sec, search, max, includeCovered));
    }

    [McpServerTool(Name = "stop_coverage", Title = "Stop test coverage", Destructive = false)]
    [Description("Stops recording coverage for a slot (so it costs nothing again) and returns the summary. What was recorded stays readable with get_coverage until start_coverage with reset.")]
    public object StopCoverage([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var s = P.Slot(slot);
        var c = SlotCoverage.Existing(s);
        if (c?.Started == null) throw new McpException($"Coverage hasn't been started in slot {slot}.");
        c.Stop();
        bridge.Note?.Invoke("coverage", $"Stopped coverage in slot {slot} (MCP)", slot);
        return CoverageEndpoints.Report(s, new CoverageQuery("summary"));
    }
}
