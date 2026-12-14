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

    public static string SmokeTest(int slot) => $"""
        Smoke test the program in OpenVP slot {slot}. Presses are real: whatever the program drives reacts.

        1. get_slot {slot}: check it has a program and is Running. If not, use control_slot (start), or load_program if the user gave a file.
        2. control_slot {slot} restart, for a clean start. Then read_log (slot {slot}, level Warning) and get_exceptions: note anything from start-up,
           and get_unsupported {slot}: anything the program uses that OpenVP doesn't implement (a button tied to it can't work here). start_coverage {slot}.
        3. list_controls {slot}: see the panels (IP IDs) and how many buttons, sliders and text fields there are.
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
