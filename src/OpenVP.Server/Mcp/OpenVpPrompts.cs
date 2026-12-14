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
        2. control_slot {slot} restart, for a clean start. Then read_log (slot {slot}, level Warning) and get_exceptions: note anything from start-up.
        3. list_controls {slot}: see the panels (IP IDs) and how many buttons, sliders and text fields there are.
        4. test_all_buttons {slot} (one panel at a time with search, e.g. IPID03, if there are many). Note noReaction, withErrors and withExceptions.
        5. For each button that did nothing, check list_controls: a button with no feedback signal may still drive something (look at its changes and timeline).
        6. get_exceptions {slot} and read_log {slot} again, and get_slot {slot} to check it is still Running.

        Report: buttons pressed, the ones that did nothing, the ones that logged errors or threw (with the message and stack), and whether the program stayed up.
        """;

    public static string Regression(int slot, string? recording) => $"""
        Regression check for OpenVP slot {slot}: does the program still answer the way it did when the recording was made?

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
        3. read_signals {slot} for the signals the expectation is about, to know where they start.
        4. press_button {slot} with the control id. Read its changes, timeline, log and exceptions.
        5. wait_for_signal {slot} for each signal the expectation names, with the expected value and a sensible timeoutMs (the time the user gave, else 2000). This is the pass/fail check.
        6. If it failed: read_log {slot}, get_exceptions {slot}, and read_signals {slot} to see what did change.

        Report PASS or FAIL, what changed after the press (in order), and for a failure the actual values and anything from the log.
        """;

    public static string Investigate(int slot, string signal) => $"""
        Find out why "{signal}" in OpenVP slot {slot} doesn't do what it should.

        1. get_slot {slot}: is the program Running? Any error or exceptions count?
        2. read_signals {slot} with search "{signal}": its value now, and related signals with similar names.
        3. list_controls {slot} with search "{signal}": which button or field drives it and where its feedback is read from.
        4. read_log {slot} (level Warning, then everything) and get_exceptions {slot}: anything that mentions it or happened around it.
        5. run_console_command {slot} with HELP, if the program registered commands that report its state.
        6. Re-test once: press_button or set_value on the control that drives it, then wait_for_signal for the value it should reach.

        Report what the signal is, what drives it, what it does now versus what it should, and the most likely cause, with the log lines or exception that show it.
        """;
}
