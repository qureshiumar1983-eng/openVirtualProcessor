using System.ComponentModel;
using ModelContextProtocol.Server;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Ready-made test plans an MCP client can offer its user (in Claude Code they show as slash commands): each fills in the slot and
/// returns a short plan that names the actual tools to call. The wording lives in <see cref="McpPromptText"/>, so it can be edited
/// (or taught about new tools) in one place.
/// </summary>
[McpServerPromptType]
public sealed class OpenVpPrompts(McpBridge bridge)
{
    [McpServerPrompt(Name = "smoke_test_slot", Title = "Smoke test a slot")]
    [Description("Checks a slot's program starts cleanly and every button on its panel does something, without errors or exceptions.")]
    public string SmokeTestSlot([Description("Slot number, 1-based.")] int slot) => Plan(slot, McpPromptText.SmokeTest(slot));

    [McpServerPrompt(Name = "regression_check", Title = "Regression check")]
    [Description("Replays a saved recording to check a changed program still answers the way it used to, and explains any difference.")]
    public string RegressionCheck(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The recording's id from list_recordings; leave out for the newest.")] string? recording = null) =>
        Plan(slot, McpPromptText.Regression(slot, string.IsNullOrWhiteSpace(recording) ? null : recording.Trim()));

    [McpServerPrompt(Name = "test_button", Title = "Test one button")]
    [Description("Presses one button and checks it does what it should, as a pass/fail test.")]
    public string TestButton(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The button: its label, control id or signal name.")] string control,
        [Description("What should happen, e.g. \"the projector input feedback comes on within 2 seconds\".")] string expected) =>
        Plan(slot, McpPromptText.TestButton(slot, control, expected));

    [McpServerPrompt(Name = "investigate_failure", Title = "Investigate a failure")]
    [Description("Finds out why a signal doesn't do what it should: its value, what drives it, the log and exceptions, then a careful re-test.")]
    public string InvestigateFailure(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The signal (or control label) that misbehaves.")] string signal) =>
        Plan(slot, McpPromptText.Investigate(slot, signal));

    [McpServerPrompt(Name = "write_test_suite", Title = "Write a saved test suite")]
    [Description("Explores a slot's program and writes a *.openvp-test.json suite that run_test_suite and the openvp test command (CI) can re-run.")]
    public string WriteTestSuite(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Where to save the suite; leave out for next to the program.")] string? path = null) =>
        Plan(slot, McpPromptText.WriteSuite(slot, string.IsNullOrWhiteSpace(path) ? null : path.Trim()));

    [McpServerPrompt(Name = "test_failure_handling", Title = "Test device failure handling")]
    [Description("Makes a device misbehave (offline, slow, dropped replies, garbage, disconnects, EISC down) and checks the program copes and recovers.")]
    public string TestFailureHandling(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The device: a simulator's name or id, a COM port, or eisc:XX.")] string device) =>
        Plan(slot, McpPromptText.FailureHandling(slot, device));

    [McpServerPrompt(Name = "walk_the_panel", Title = "Walk the real panel")]
    [Description("Visits every page and subpage of the slot's loaded panel project (.vtz, .c3p, .openvp-sg.json), touches every control the way a person would, and reports per page what works, what has no feedback and what does nothing, with suggested fixes.")]
    public string WalkThePanel(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID (two hex digits, e.g. 03); leave out when the slot has only one panel project.")] string? ipId = null) =>
        Plan(slot, McpPromptText.WalkThePanel(slot, Ip(ipId)));

    [McpServerPrompt(Name = "panel_test_plan", Title = "Plan tests from the real panel")]
    [Description("Reads the slot's loaded panel project and its wiring and proposes a test plan, page by page, as a test suite using the panel steps. Presses nothing.")]
    public string PanelTestPlan(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID (two hex digits, e.g. 03); leave out when the slot has only one panel project.")] string? ipId = null) =>
        Plan(slot, McpPromptText.PanelTestPlan(slot, Ip(ipId)));

    private static string? Ip(string? ipId) => string.IsNullOrWhiteSpace(ipId) ? null : ipId.Trim();

    /// <summary>The plan, after the same View check as the read tools, with a warning first when the slot can't be changed over MCP yet.</summary>
    private string Plan(int slot, string plan)
    {
        bridge.Require(Perm.View, slot);
        return bridge.AllowsTesting(bridge.Processor.Slot(slot)) ? plan : McpPromptText.NotATestSlot(slot) + "\n\n" + plan;
    }
}

/// <summary>The text of the MCP prompts (<see cref="OpenVpPrompts"/>). Plain plans that name the tools; edit freely.</summary>
internal static class McpPromptText
{
    public static string NotATestSlot(int slot) =>
        $"Note: slot {slot} isn't marked for AI testing on this OpenVP, so tools that press, set, load or restart will be refused there. " +
        $"Before anything else, ask the user to tick \"Allow AI testing (MCP)\" in slot {slot}'s settings in the web console (only if the slot is safe to test on: presses are real). " +
        "You can't change that setting yourself. Reading still works meanwhile.";

    /// <summary>" ipId XX" for a tool call when an IP ID was given, else nothing.</summary>
    private static string IpArg(string? ipId) => ipId == null ? "" : $" ipId {ipId}";

    public static string WalkThePanel(int slot, string? ipId) => $"""
        Walk the real touch panel{(ipId == null ? "" : $" at IP ID {ipId}")} of OpenVP slot {slot}: visit every page and subpage and touch every control the way
        a person would, to find what works, what shows no feedback and what does nothing. Presses are real: whatever the program drives reacts.
        {(ipId == null ? "If the slot has more than one panel project, the panel tools say which IP IDs there are: ask the user which one, or walk each in turn." : "")}

        1. list_panels {slot}: which panel projects are loaded. If none is, ask the user for the panel file and load_panel {slot}{IpArg(ipId)} with it
           (a CH5 .ch5z project can't be walked control by control: say so and fall back to the smoke_test_slot prompt).
        2. get_slot {slot}: the program must be Running (control_slot start if not). snapshot_state {slot} "before-walk", so the end state can be put back.
           start_coverage {slot} if you want to report what the walk reached.
        3. check_panel_wiring {slot}{IpArg(ipId)} first: note the dead buttons (presses the program never reads), feedback the program never drives,
           and pages or subpages nothing can open. They tell you what to expect before pressing anything.
        4. get_panel_page {slot}{IpArg(ipId)}: the page the panel shows now (the start page) and which subpages are visible.
        5. For every page and subpage, starting from the start page:
           a. list_panel_controls {slot}{IpArg(ipId)} with page <that page>: its controls, ids (like p2.3), labels, joins and what each shows now.
           b. Touch every touchable control: press_panel_button {slot} with the control id (or label) for buttons and list items, set_panel_control {slot}
              for sliders (a level like 50%) and text entries (a sample value). Read what the result says changed on the panel (feedback, page,
              subpages) and in the program (signals, log, exceptions).
           c. Record for each control: what changed on the panel, what changed in the program, whether its own feedback followed, or that it did nothing.
           d. Put things back where you can: press a toggle a second time, set a slider back to its old level, close a subpage you opened.
           e. Skip controls that look dangerous on real equipment (power off all, system off, shutdown, reboot, factory reset, delete, erase, format, lock)
              unless the user confirms slot {slot} is a test bench with nothing real connected. List what you skipped and why.
           f. To reach the next page or subpage, press the button that flips to it (the wiring check and the page joins say which), then wait_for_panel_page
              {slot} "<page>"{IpArg(ipId)} to confirm the panel really went there (it fails, naming the page shown instead, if it didn't). A page no button reaches is a finding: note it and don't force it.
        6. get_exceptions {slot} and read_log {slot} (level Warning): anything the walk caused. get_coverage {slot} if you started coverage.
        7. restore_state {slot} "before-walk", and get_panel_page {slot}{IpArg(ipId)} to check the panel is back on its start page.

        Report, for each page, a table: control (label and id), action (press / set to ...), result (works / no feedback / did nothing / error), and a
        short note of what happened. Then a list of suggested fixes: dead buttons, missing or wrong feedback, pages nothing opens, errors and exceptions,
        controls whose label doesn't match what they do. Finally offer to save the walk as a test suite (the write_test_suite prompt) using the panel steps
        pressPanel, setPanel, expectPanel and expectPanelPage, so the same walk can be re-run with run_test_suite and in CI.
        """;

    public static string PanelTestPlan(int slot, string? ipId) => $"""
        Propose a test plan for the real touch panel{(ipId == null ? "" : $" at IP ID {ipId}")} of OpenVP slot {slot}, page by page. Don't press or set anything: this is read-only.

        1. list_panels {slot}: the loaded panel projects (load_panel first if there is none and the user gave a file; a CH5 project's controls can't be listed).
        2. get_panel_page {slot}{IpArg(ipId)}: the start page. list_panel_controls {slot}{IpArg(ipId)}: every page and subpage with its controls, labels, joins and state now.
        3. check_panel_wiring {slot}{IpArg(ipId)}: which presses the program reads, which feedback it drives, and which pages and subpages buttons open.
        4. Plan, for each page: how to get there (the button that flips to it), and for each touchable control what to do and what should follow
           (its feedback, a page change, a subpage shown, a text or level echoed). Leave out controls the wiring check says are dead, and list them separately.
        5. Write the plan as a test suite JSON (validate_test_suite gives the step kinds and their options): one test per page or behaviour, using
           pressPanel / setPanel (control by label or id, optional page and ipId), expectPanel (a control's on/level/text/visible) and expectPanelPage
           (the page or subpage the panel shows). Start each test from a known state (restoreState after a snapshot_state {slot}).
        6. validate_test_suite with it. Don't run it.

        Report the suite JSON, what each test checks, the controls left out and why (dead, dangerous on real equipment, unclear intent), and the
        questions for the user where the intended behaviour isn't clear. Offer to run it with run_test_suite {slot} or to save it.
        """;

    public static string SmokeTest(int slot) => $"""
        Smoke test the program in OpenVP slot {slot}. Presses are real: whatever the program drives reacts.

        1. get_slot {slot}: check it has a program and is Running. If not, use control_slot (start), or load_program if the user gave a file.
        2. control_slot {slot} restart, for a clean start. Then read_log (slot {slot}, level Warning) and get_exceptions: note anything from start-up,
           and get_unsupported {slot}: anything the program uses that OpenVP doesn't implement (a button tied to it can't work here). start_coverage {slot}.
        3. list_controls {slot}: see the panels (IP IDs) and how many buttons, sliders and text fields there are. If list_panels {slot} shows a real
           panel project loaded, also run check_panel_wiring {slot}: dead buttons and feedback the program never drives (the walk_the_panel prompt tests it page by page).
        4. test_all_buttons {slot} (one panel at a time with search, e.g. IPID03, if there are many). Note noReaction, withErrors and withExceptions.
        5. For each button that did nothing, check list_controls: a button with no feedback signal may still drive something (look at its changes and timeline).
        6. get_exceptions {slot} and read_log {slot} again, and get_slot {slot} to check it is still Running.
        7. get_coverage {slot}: which feedback, signals and (SIMPL Windows) logic symbols no press reached.

        Report: buttons pressed, the ones that did nothing, the ones that logged errors or threw (with the message and stack), whether the program stayed up,
        and the coverage gaps worth a targeted test.
        """;

    public static string Regression(int slot, string? recording) => $"""
        Regression check for OpenVP slot {slot}: does the program still answer the way it did when the recording was made?

        If the project has a test suite (*.openvp-test.json), run_test_suite {slot} with it first: it is the saved regression test.
        1. list_recordings {slot}: {(recording == null ? "pick the newest recording (or ask the user which one if several look relevant)" : $"find recording {recording}")}. Say what it covers.
        2. get_slot {slot}: the program must be Running. control_slot {slot} restart first, so it starts from a clean state like the recording did.
        3. replay_recording {slot}{(recording == null ? "" : $" with id {recording}")}: read PASS or FAIL and each difference.
        4. For each difference: read_signals {slot} with a search for the signal, read_log {slot} and get_exceptions {slot}, to tell a real change in behaviour from timing.
        5. If a difference looks like timing only, replay once more with fast false and compare.

        Report PASS or FAIL, then each difference: the signal, what was expected, what happened, and the likely cause.
        """;

    public static string TestButton(int slot, string control, string expected) => $"""
        Test one button in OpenVP slot {slot}: "{control}". Expected: {expected}

        1. get_slot {slot}: the program must be Running (control_slot start if not).
        2. list_controls {slot} with search "{control}": find the button's id and its feedback signal. If several match, pick the one the user means or ask.
           If a real panel project is loaded (list_panels {slot}), prefer its labels: list_panel_controls {slot} with search "{control}", and in step 4
           press_panel_button {slot} instead, which presses it like a touch and reports what the panel shows afterwards.
        3. read_signals {slot} for the signals the expectation is about, to know where they start. If the expectation is about a device
           (a serial or network command), call list_ports {slot}, note the port and keep the returned mark.
        4. press_button {slot} with the control id. Read its changes, timeline, log and exceptions. For a device: expect_port_tx {slot} with the command
           and sinceMark, then, if a simulator is attached, get_simulator_state; with no simulator, send_port_rx the device's reply to test the feedback path.
        5. wait_for_signal {slot} for each signal the expectation names, with the expected value and a sensible timeoutMs (the time the user gave, else 2000). This is the pass/fail check.
        6. If it failed: read_log {slot}, get_exceptions {slot}, and read_signals {slot} to see what did change; explain_signal {slot} on the signal
           that should have changed shows which input of which symbol is holding it.
        7. Long delay in the expectation (a warm-up)? advance_clock {slot} instead of waiting.

        Report PASS or FAIL, what changed after the press (in order), and for a failure the actual values and anything from the log.
        """;

    public static string WriteSuite(int slot, string? path) => $"""
        Write a saved test suite for the program in OpenVP slot {slot}, so it can be re-run any time (run_test_suite) and in CI (openvp test).

        1. get_slot {slot} and list_controls {slot}: the panels and controls. list_ports {slot} and list_simulators {slot}: devices it talks to.
           If a real panel project is loaded (list_panels {slot}), test through it with the designer's labels: list_panel_controls, press_panel_button /
           set_panel_control, and in the suite the steps pressPanel, setPanel, expectPanel and expectPanelPage (check_panel_wiring shows what's worth testing).
        2. control_slot {slot} restart, then snapshot_state {slot} "start" so every test can begin from the same state (step "restoreState": "start").
        3. start_coverage {slot}. Explore: for each control, press_button / set_value and note what feedback and port traffic it causes.
           Keep the behaviour that looks intended; ask the user when it's unclear.
        4. Write the suite as JSON (see docs/test-suites.md; validate_test_suite tells you the step kinds and their options): one test per behaviour,
           press/set then expect (feedback), expectPortTx (device commands), sendPortRx (device replies), expectNoExceptions.
           Use advanceClock for long delays, and injectFault/clearFaults for a test of how a device failure is handled.
        5. validate_test_suite, then run_test_suite {slot} until it passes for the right reasons. get_coverage {slot}: add tests for what no test reached.
        6. Save it {(path == null ? "next to the program as <Program>.openvp-test.json" : "as " + path)} and tell the user the CLI line: openvp test <suite> --program <file>.

        Report the tests written, what they cover, what they don't (coverage), and any behaviour that looked wrong.
        """;

    public static string FailureHandling(int slot, string device) => $"""
        Test how the program in OpenVP slot {slot} copes when "{device}" fails. Presses are real.

        1. list_simulators {slot} and list_ports {slot}: find the simulator for "{device}" (or the EISC, as eisc:XX). With no simulator, create_simulator from a
           profile and attach_simulator to the program's port (or add_redirect for a network device), then check the happy path works first.
        2. snapshot_state {slot} "healthy".
        3. For each fault in turn — offline, delay (e.g. 3000 ms), drop (50%, seed 1), garbage, disconnect (TCP) or down (EISC) — inject_fault {slot},
           press the controls that use the device, and check: does it time out and retry, does offline/error feedback come on, does it throw (get_exceptions),
           what does it log (read_log)? Then clear_faults {slot} and check it recovers by itself (wait_for_signal on the online feedback).
        4. restore_state {slot} "healthy" between faults.

        Report per fault: what the program did, whether the user would see it, whether it recovered, and anything that should be fixed.
        """;

    public static string Investigate(int slot, string signal) => $"""
        Find out why "{signal}" in OpenVP slot {slot} doesn't do what it should.

        1. get_slot {slot}: is the program Running? Any error or exceptions count?
        2. read_signals {slot} with search "{signal}": its value now, and related signals with similar names. find_signals {slot} "{signal}" gives the exact
           name and what drives and reads it; explain_signal {slot} walks back through the logic to the input that is the reason for its value.
        3. list_controls {slot} with search "{signal}": which button or field drives it and where its feedback is read from.
        4. read_log {slot} (level Warning, then everything) and get_exceptions {slot}: anything that mentions it or happened around it.
        5. run_console_command {slot} with HELP, if the program registered commands that report its state.
        6. Re-test once: trace_signals {slot} (keep the mark), press_button or set_value on the control that drives it, wait_for_signal for the value
           it should reach, then trace_signals with since=mark to see exactly what changed and in which order. get_unsupported {slot} if nothing moves.

        Report what the signal is, what drives it, what it does now versus what it should, and the most likely cause, with the log lines or exception that show it.
        """;
}
