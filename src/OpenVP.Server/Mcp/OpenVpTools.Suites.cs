using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Saved test suites (<c>*.openvp-test.json</c>, see docs/test-suites.md) and recording over MCP: an assistant writes a suite once, runs it
/// here, and the same file runs in CI with <c>openvp test</c>. The runner and the step kinds live in <see cref="OpenVP.Core.Testing"/>.
/// </summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "run_test_suite", Title = "Run a test suite", Destructive = true)]
    [Description("Runs a saved test suite (the *.openvp-test.json format, see validate_test_suite) against a slot's program and returns PASS/FAIL/ERROR per test with the failing step, expected vs actual, duration, and log lines and exceptions from that test. "
        + "Each test runs the suite's setup steps, then its own steps, and stops at its first failed step. Step kinds: press, set, wait, expect, expectLog, expectNoExceptions, restart, replay, and for the real loaded panel project pressPanel, setPanel, expectPanel, expectPanelPage (see validate_test_suite for all of them). "
        + "Write a suite for behaviour you've checked by hand so it can be run again after every change, and saved next to the program for CI (openvp test). Presses are real, like press_button. "
        + "\"teardown\" steps run after a test (or after the whole suite) whatever happened, to put things back. In a room people use, give the suite a \"live\" block: it then only starts when no panel was touched for a while, stops when someone touches one, and keeps to its limits. A suite with \"environments\" always runs with its \"live\" rules here; its \"sim\" is for openvp test. "
        + "outcome is PASSED, FAILED, ERROR, or ABORTED: couldn't test because the room was in use, which isn't a failure (try later, don't remove the live block). result.workaround means the room was running with a temporary workaround (run_without): a pass then says nothing about the device it replaces, so don't call the room good. A flaky test passed only on a second try. teardownFailures means the room may not be back to normal: tell the user at once. "
        + "report is the address, on this OpenVP, of a printable report with every step and a place to sign: give it to the user. {\"screenshot\":\"<caption>\"} steps put pictures of the panel in it.")]
    public async Task<object> RunTestSuite(
        [Description("Slot number, 1-based. Default: the suite's \"slot\", else 1.")] int? slot = null,
        [Description("The suite as JSON text, e.g. {\"name\":\"Room\",\"setup\":[{\"restart\":true}],\"tests\":[{\"name\":\"Power on\",\"steps\":[{\"press\":\"Power On\"},{\"expect\":\"power_fb\",\"value\":true}]}]}. Give this or path.")] string? suite = null,
        [Description("Full path of a .openvp-test.json file on the OpenVP computer (only when the MCP client runs on that computer). Relative paths in it are taken from its folder.")] string? path = null,
        [Description("Only tests whose name contains this text (case-insensitive).")] string? test = null,
        [Description("Only tests with one of these tags, comma-separated.")] string? tags = null,
        [Description("Leave out tests with one of these tags, comma-separated.")] string? excludeTags = null,
        [Description("Load the suite's \"program\" file into the slot first (needs the LoadProgram permission, and the client on the OpenVP computer). Default false: test what's loaded.")] bool loadProgram = false,
        [Description("Give up after this many seconds (default 300, at most 1800).")] int timeoutSeconds = 300,
        CancellationToken cancel = default)
    {
        var s0 = ReadSuite(suite, path);
        var n = slot ?? s0.Slot ?? 1;
        bridge.Require(Perm.Signal, n, locks: true);
        if (s0.Environment == SuiteEnvironments.SimName) throw new McpException(SuiteEnvironments.NotInARoom + " Nothing was run.");
        var check = TestSuiteValidator.Validate(s0, null);
        if (!check.Valid) throw new McpException("The suite has problems; nothing was run:\n" + string.Join("\n", check.Problems.Select(Problem)));
        try
        {
            var selection = new TestSelection(test, TestSelection.ParseTags(tags), TestSelection.ParseTags(excludeTags));
            if (selection.Problem(s0) is { } none) throw new McpException(none);
            s0 = s0.Only(selection); // from here on, the suite is what will run
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        // A step kind may need more than pressing (restart needs Operate, replay needs Recording): check those before anything runs.
        var kinds = s0.StepsToRun(null).Select(st => st.KindIn(TestStepRegistry.Default)).Distinct();
        foreach (var perm in kinds.Select(k => k.Permission).OfType<Perm>().Distinct()) bridge.Require(perm, n, locks: true);
        var local = http.HttpContext is { } ctx && ApiAuth.IsDirectLocal(ctx);
        if (s0.Panels.Count > 0)
        {
            // "panels" replaces the slot's panel projects for those IP IDs, which is loading, not pressing.
            bridge.Require(Perm.LoadProgram, n, locks: true);
            if (!local) throw new McpException("The suite loads panel projects from files (\"panels\"), which only works when the MCP client runs on the computer OpenVP runs on. Load the panels with load_panel and remove \"panels\" from the suite.");
        }
        if (loadProgram)
        {
            if (s0.Live != null) throw new McpException("A live suite tests the program that is running; it doesn't load one. Leave out loadProgram, or remove \"live\" from the suite.");
            bridge.Require(Perm.LoadProgram, n, locks: true);
            if (!local) throw new McpException("loadProgram only works when the MCP client runs on the computer OpenVP runs on. Load the program in the web console, then run the suite.");
            if (s0.Program == null) throw new McpException("The suite has no \"program\" to load.");
            var file = Path.IsPathFullyQualified(s0.Program) ? s0.Program : s0.BaseDirectory != null ? Path.GetFullPath(Path.Combine(s0.BaseDirectory, s0.Program)) : throw new McpException("The suite's \"program\" is relative, but the suite wasn't read from a file. Give the suite as a path, or a full program path.");
            if (!File.Exists(file)) throw new McpException($"There's no program at {file}.");
            var load = bridge.LoadFromPath ?? throw new McpException("Loading isn't available.");
            if (await load(n, file, true, bridge.Who(http.HttpContext)) is { } error) throw new McpException($"Couldn't load {Path.GetFileName(file)} into slot {n}: {error}");
        }
        var s = P.Slot(n);
        if (s.Runtime == null) throw new McpException($"Slot {n} has no program. Load one with load_program (or pass loadProgram with a suite that names its program).");
        var result = await TestSuiteRunner.RunAsync(s0, s, new TestRunOptions
        {
            Recordings = bridge.Recordings, BaseDirectory = s0.BaseDirectory, AllowFiles = local,
            CollectEvidence = true, TakePicture = Pictures(), DeviceFaults = bridge.DeviceFaults == null ? null : bridge.DeviceFaults.Lasting, WorkingAround = bridge.WorkingAround,
            TeardownPermissionsChecked = true, Restart = bridge.Restart, Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 1800))
        }, cancel);   // the caller gave up: stop pressing, and run the teardown
        bridge.Note?.Invoke("test", $"Ran the test suite \"{s0.Name}\" in slot {n} (MCP): {result.Outcome}, {result.PassedCount} passed, {result.Failed} failed, {result.Errors} errors"
            + $"{(result.AbortedCount > 0 ? $", {result.AbortedCount} aborted" : "")}{(result.FlakyCount > 0 ? $", {result.FlakyCount} flaky" : "")}{(result.TeardownFailures is { Count: > 0 } left ? $", {left.Count} clean-up steps failed" : "")}", n);
        return new { passed = result.Passed, outcome = result.Outcome, summary = TestReports.Text(result), report = KeepReport(result, s), result };
    }

    /// <summary>Takes a suite's pictures with the caller's own access, as panel_screenshot does.</summary>
    private Func<PictureRequest, CancellationToken, Task<PictureResult>> Pictures(bool forGuests = false)
    {
        var (url, headers) = BrowserAccess();
        var browser = (http.HttpContext?.RequestServices.GetService(typeof(IConfiguration)) as IConfiguration)?["OpenVP:ScreenshotBrowser"];
        return (r, _) => SuitePictures.Take(P, browser, url, headers, r, uploadedPages: true, forGuests);
    }

    /// <summary>Keeps the run as a report and returns where to download it, or null when it couldn't be kept (the log says why).</summary>
    private string? KeepReport(SuiteResult result, ProgramSlot s)
    {
        if (bridge.RoomChecks is not { } checks || result.Tests.Count == 0) return null;
        var who = (Principal.Current?.ActivityUser ?? bridge.Who(http.HttpContext)) + " (MCP)";
        string? error;
        try
        {
            var report = Core.Reports.EvidenceReport.Of(result, s, who, "mcp");
            error = checks.Service.Reports.Save(report);
            if (error == null) return ReportEndpoints.Link(s.Number, report.Id);
        }
        catch (Exception e) { error = e.Message; }
        s.Log("Warning", $"Couldn't keep the report of the test suite \"{result.Suite}\": {error}");
        return null;
    }

    [McpServerTool(Name = "validate_test_suite", Title = "Check a test suite", ReadOnly = true, Idempotent = true)]
    [Description("Checks a test suite without running it: JSON shape, unknown step kinds, unknown or mistyped options (e.g. timeout instead of timeoutMs), bad values, and, against the slot's loaded program, controls and signals that don't exist and recordings that aren't there. "
        + "Format: { \"name\", \"program\"?, \"slot\"?, \"setup\": [steps], \"tests\": [{ \"name\", \"steps\": [steps], \"teardown\"?: [steps] }], \"teardown\"?: [steps], \"teardownTimeoutSeconds\"?: 30, "
        + "\"live\"?: { \"requireIdleMinutes\": 30, \"abortOnTouch\": true, \"limits\": {\"Volume\": \"40%\"}, \"neverPress\": [\"*Evacuate*\"], \"retries\": 1, \"allow\": [step kinds] } }. Suites can have \"vars\": {\"vol\": 100} used as ${vol}, {\"capture\":\"<signal>\",\"as\":\"before\"} to put ${before} back in a teardown, blocks {\"repeat\":3,\"steps\":[...]} and {\"forEach\":[\"HDMI 1\",\"HDMI 2\"],\"as\":\"source\",\"steps\":[...]}, and per test \"rows\": [{\"source\":\"HDMI 1\"}] (one test each) and \"tags\": [\"smoke\"]. With a live block, every step a live run would refuse is listed too. One file for CI and the room: instead of \"live\", \"environments\": { \"sim\": { \"simulators\": [], \"redirects\": [], \"clock\": {\"speed\": 10}, \"faults\": [] }, \"live\": {...} }; the answer then says for each whether the file can run there, and why not. A step is one object named by its kind: "
        + "{\"press\":\"<control>\",\"holdMs\":100}, {\"set\":\"<control>\",\"value\":32768}, {\"wait\":500}, {\"expect\":\"<signal or control>\",\"value\":true,\"timeoutMs\":2000}, "
        + "{\"expectLog\":\"<text or /regex/>\",\"level\":\"Warning\"}, {\"expectNoExceptions\":true}, {\"expectPortTx\":\"<port>\",\"text\":\"PWR ON\\\\r\"}, {\"expectPortRx\":\"<port>\",\"text\":\"OK\",\"real\":true}, {\"restart\":true}, {\"replay\":\"<recording id, name or file>\"}. Controls are ids, labels or signal names from list_controls.")]
    public object ValidateTestSuite(
        [Description("Slot whose program names are checked against. Default: the suite's \"slot\", else 1. Names aren't checked if the slot is empty.")] int? slot = null,
        [Description("The suite as JSON text. Give this or path.")] string? suite = null,
        [Description("Full path of a .openvp-test.json file on the OpenVP computer (only when the MCP client runs on that computer).")] string? path = null)
    {
        var s0 = ReadSuite(suite, path);
        var n = slot ?? s0.Slot ?? 1;
        bridge.Require(Perm.View, n);
        var local = http.HttpContext is { } ctx && ApiAuth.IsDirectLocal(ctx);
        var v = TestSuiteValidator.ValidateFile(s0, P.Slot(n), new TestRunOptions { Recordings = bridge.Recordings, BaseDirectory = s0.BaseDirectory, AllowFiles = local });
        return new
        {
            valid = v.Valid && v.Environments?.Any(e => e.CanRun) != false, suite = v.Suite, slot = n, tests = v.Tests, steps = v.Steps, checkedNames = v.CheckedNames,
            problems = v.Problems.Select(Problem).ToList(),
            environments = v.Environments?.Select(e => new { name = e.Name, canRun = e.CanRun, why = e.Why.Select(Problem).ToList() }),
            stepKinds = TestStepRegistry.Default.Kinds.Select(k => new { name = k.Name, description = k.Description, options = k.Options })
        };
    }

    [McpServerTool(Name = "start_recording", Title = "Start recording a slot", Destructive = false)]
    [Description("Starts recording the slot: every panel press, force and EISC input, and the feedback the program sends back. Do the presses (press_button, set_value), then stop_recording to save it. "
        + "The saved recording is a baseline: replay_recording, or a {\"replay\": \"<id>\"} step in a test suite, checks later that the program still answers the same way. "
        + "Start from a state you can get back to (control_slot restart first), because a replay only sends the inputs.")]
    public object StartRecording([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.Recording, slot);
        var rec = bridge.Recordings ?? throw new McpException("Recordings aren't available.");
        try { rec.StartRecording(slot); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
        P.Slot(slot).Log("Notice", "Recording started.");
        bridge.Note?.Invoke("recording.start", $"Started recording slot {slot} (MCP)", slot);
        return rec.Status(slot);
    }

    [McpServerTool(Name = "stop_recording", Title = "Stop recording and save", Destructive = false)]
    [Description("Stops recording the slot and saves the recording. Returns its id (use it with replay_recording or a suite's replay step), name, length and how many inputs and feedback changes it holds.")]
    public object StopRecording(
        [Description("Slot number, 1-based.")] int slot,
        [Description("A name for the recording; default: the program name and time.")] string? name = null)
    {
        bridge.Require(Perm.Recording, slot);
        var rec = bridge.Recordings ?? throw new McpException("Recordings aren't available.");
        RecordingInfo saved;
        try { saved = rec.StopRecording(slot, name); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException) { throw new McpException(e.Message); }
        bridge.Note?.Invoke("recording.stop", $"Stopped recording slot {slot} and saved “{saved.Name}” (MCP)", slot);
        return new { recording = saved, status = rec.Status(slot) };
    }

    private TestSuite ReadSuite(string? suite, string? path)
    {
        if (string.IsNullOrWhiteSpace(suite) == string.IsNullOrWhiteSpace(path)) throw new McpException("Give the suite either as JSON text (suite) or as a file path (path).");
        try
        {
            if (!string.IsNullOrWhiteSpace(suite)) return TestSuite.Parse(suite);
            var ctx = http.HttpContext;
            if (ctx == null || !ApiAuth.IsDirectLocal(ctx)) throw new McpException("Reading a suite from a path only works when the MCP client runs on the computer OpenVP runs on. Pass the suite's JSON as suite instead.");
            var p = path!.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(p)) throw new McpException("Give the suite file's full path.");
            return TestSuite.Load(p);
        }
        catch (TestSuiteFormatException e) { throw new McpException(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new McpException(e.Message); }
    }

    private static string Problem(SuiteProblem p) => $"{p.Where}{(p.Step is { } i ? $", step {i}" : "")}: {p.Message}";
}
