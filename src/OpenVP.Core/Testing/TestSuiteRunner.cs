using System.Diagnostics;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Testing;

/// <summary>How a suite runs: the step kinds, which tests, and what the host (server, MCP, CLI) provides for restarts, recordings and files.</summary>
public sealed class TestRunOptions
{
    public TestStepRegistry Registry { get; init; } = TestStepRegistry.Default;
    /// <summary>Only tests whose name contains this (case-insensitive).</summary>
    public string? Filter { get; init; }
    /// <summary>Only tests with one of these tags (null or empty: any).</summary>
    public IReadOnlyList<string>? Tags { get; init; }
    /// <summary>No tests with one of these tags.</summary>
    public IReadOnlyList<string>? ExcludeTags { get; init; }
    /// <summary>Restarts a slot; defaults to <see cref="Processor.Restart"/>. The server passes its own, which also clears crash history.</summary>
    public Func<int, Task>? Restart { get; init; }
    /// <summary>Recordings, for replay steps. Without them a replay step is an ERROR.</summary>
    public SlotRecordings? Recordings { get; init; }
    /// <summary>The folder relative paths in steps are taken from (the suite file's folder).</summary>
    public string? BaseDirectory { get; init; }
    /// <summary>Whether steps may read files (replay files). Off for callers that aren't on the OpenVP computer.</summary>
    public bool AllowFiles { get; init; } = true;
    /// <summary>The whole run is cancelled after this long (null for no limit).</summary>
    public TimeSpan? Timeout { get; init; }
    /// <summary>
    /// The caller checked permissions for the teardown steps too (<see cref="TestSuite.StepsToRun"/>), or there is nobody to check. Without it a
    /// suite whose teardown needs a permission that its setup and tests don't is not run.
    /// </summary>
    public bool TeardownPermissionsChecked { get; init; }
    /// <summary>Keep every step with what it found, the last signal changes of failed tests and pictures (<see cref="TestResult.Evidence"/>), for a report.</summary>
    public bool CollectEvidence { get; init; }
    /// <summary>Takes the pictures of screenshot steps. Without it they only leave a note.</summary>
    public Func<PictureRequest, CancellationToken, Task<PictureResult>>? TakePicture { get; init; }
    /// <summary>The faults the slot's devices report now, in words, for expectHealthy. Null, or a null answer: no device's replies are read for faults.</summary>
    public Func<int, IReadOnlyList<string>?>? DeviceFaults { get; init; }
    /// <summary>The temporary workaround a slot is running with, or null: the result then says so (<see cref="SuiteResult.Workaround"/>).</summary>
    public Func<int, string?>? WorkingAround { get; init; }
    /// <summary>Stop the run when a person touches a panel, for a suite without a "live" block (which says it itself). It ends as aborted, and its teardowns run.</summary>
    public bool AbortOnTouch { get; init; }
    /// <summary>Called as each test finishes (the CLI prints progress with it).</summary>
    public Action<TestResult>? TestFinished { get; init; }

    /// <summary>A path named in a step, made absolute against <see cref="BaseDirectory"/>. Fails the step when files aren't allowed.</summary>
    public string ResolveFile(string path)
    {
        if (!AllowFiles) throw new TestStepFailedException("This run can't read files from the OpenVP computer (the caller isn't on that computer). Use a recording id instead.");
        if (Path.IsPathFullyQualified(path)) return path;
        if (BaseDirectory == null) throw new TestStepFailedException($"\"{path}\" is relative, but the suite wasn't read from a file. Give a full path.");
        return Path.GetFullPath(Path.Combine(BaseDirectory, path));
    }
}

public static class TestStatus
{
    public const string Pass = "PASS", Fail = "FAIL", Error = "ERROR", Skipped = "SKIPPED";
    /// <summary>A live run was stopped, or never started, because the room was in use: the test says nothing about the program.</summary>
    public const string Aborted = "ABORTED";
}

/// <summary>The step that stopped a test: where it was, what it said, and what was expected against what happened.</summary>
public sealed record FailedStep(string Phase, int Index, string Kind, string Step, string Message, object? Expected, object? Actual)
{
    /// <summary>Where the step is in the file, for a step from a repeat or forEach block (or after one): "step 3, source = HDMI 2, step 1".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Place { get; init; }
}

/// <summary>A teardown step that failed: the room may not be back to normal. <see cref="Test"/> is null for the suite's own teardown.</summary>
public sealed record TeardownFailure(string? Test, FailedStep Failure);

public sealed class TestResult
{
    public string Name { get; init; } = "";
    /// <summary>PASS, FAIL (the program didn't do what a step expected), ERROR (the step couldn't run: a bad step, a missing recording), SKIPPED, or ABORTED (a live run stopped because the room was in use).</summary>
    public string Status { get; set; } = TestStatus.Pass;
    public long DurationMs { get; set; }
    public int StepsRun { get; set; }
    public int Steps { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FailedStep? Failure { get; set; }
    /// <summary>Log lines written during the test (a failed test: the last 20; a passed one: warnings and errors only).</summary>
    public List<string> Log { get; set; } = new();
    /// <summary>Exceptions the program threw during the test.</summary>
    public List<string> Exceptions { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? Tags { get; set; }
    /// <summary>Passed, but only on a retry (live suites): <see cref="FailedAttempts"/> says what went wrong before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Flaky { get; set; }
    /// <summary>The failures of the attempts before the last one, or null when the test ran once.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<FailedStep>? FailedAttempts { get; set; }
    [JsonIgnore] public TestEvidence? Evidence { get; set; }
}

public sealed class SuiteResult
{
    public string Suite { get; init; } = "";
    public int Slot { get; init; }
    public string? Program { get; set; }
    public bool Passed { get; set; }
    public int Total { get; set; }
    public int PassedCount { get; set; }
    public int Failed { get; set; }
    public int Errors { get; set; }
    public int Skipped { get; set; }
    public long DurationMs { get; set; }
    public DateTimeOffset StartedAt { get; init; }
    /// <summary>Why the suite couldn't run at all (no program, cancelled), or null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Error { get; set; }
    public List<TestResult> Tests { get; init; } = new();
    /// <summary>The suite has a "live" block.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Live { get; set; }
    /// <summary>"sim" (simulators answered, no device did) or "live", for a suite with "environments"; else null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Environment { get; init; }
    /// <summary>Why a live run was stopped or didn't start (the room was in use), or null. Not a failure: the rest couldn't be tested.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Aborted { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int AbortedCount { get; set; }
    /// <summary>The temporary workaround the slot was running with ("Running without the projector until 17:00"), or null. A pass then says nothing about what it replaces.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Workaround { get; set; }
    /// <summary>Tests that passed only on a retry (counted in <see cref="PassedCount"/> too).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int FlakyCount { get; set; }
    /// <summary>Teardown steps that failed, or null. The run doesn't pass with any: the room may not be back to normal.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<TeardownFailure>? TeardownFailures { get; set; }
    /// <summary>The suite's own teardown, for a report.</summary>
    [JsonIgnore] public TestEvidence? TeardownEvidence { get; set; }
    /// <summary>Values the run used that a report must not show (see <see cref="Reports.SecretWords"/>).</summary>
    [JsonIgnore] public HashSet<string> Secrets { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The run in one word: PASSED; ERROR (couldn't run); FAILED (a test failed or errored, or a teardown did); ABORTED (nothing failed, but the
    /// room was in use, so not everything was tested). <see cref="Passed"/> is false for an aborted run; use this to tell it from a failed one.
    /// </summary>
    [JsonIgnore] public string Outcome =>
        Error != null ? "ERROR" : Failed > 0 || Errors > 0 || TeardownFailures is { Count: > 0 } ? "FAILED" : Aborted != null ? "ABORTED" : "PASSED";
}

/// <summary>
/// Runs a <see cref="TestSuite"/> against a slot: for each test, the suite's setup steps then the test's steps, in order, stopping the test at
/// its first failed step. The program must already be loaded (the CLI and run_test_suite load it first when asked).
/// </summary>
public static class TestSuiteRunner
{
    public static async Task<SuiteResult> RunAsync(TestSuite suite, ProgramSlot slot, TestRunOptions? options = null, CancellationToken cancel = default)
    {
        options ??= new TestRunOptions();
        var result = new SuiteResult { Suite = suite.Name, Slot = slot.Number, Program = slot.Runtime?.ProgramName, StartedAt = DateTimeOffset.Now, Live = suite.Live != null, Environment = suite.Environment, Workaround = options.WorkingAround?.Invoke(slot.Number) };
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (options.Timeout is { } t) cts.CancelAfter(t);
        var selection = new TestSelection(options.Filter, options.Tags, options.ExcludeTags);
        var nothing = selection.Problem(suite);
        suite = suite.Only(selection);
        var tests = suite.Tests;
        if (slot.Runtime == null) result.Error = $"Slot {slot.Number} has no program. Load one first.";
        else if (suite.Environment == SuiteEnvironments.SimName && !slot.Processor.Isolated) result.Error = SuiteEnvironments.NotInARoom + " Nothing was run.";
        else if (nothing != null) result.Error = nothing;
        else if (Unchecked(suite, options) is { } unchecked_) result.Error = unchecked_;
        else
        {
            // A live run must reach its teardown, so no assistant may stop the program under it, and it doesn't start on a stopped one.
            using var running = suite.Live == null ? null : slot.Stepper.KeepRunning("a live test is running");
            if (suite.Live != null && running == null) result.Error = $"{slot.Stepper.Hold?.By ?? "An assistant"} is holding slot {slot.Number} in the debugger. Let the program run again first.";
            else
            {
                using var run = new SuiteRun(suite, slot, options, result, cts, cancel);
                await run.Go(tests);
            }
        }
        result.Workaround ??= options.WorkingAround?.Invoke(slot.Number);   // switched on during the run
        result.Total = result.Tests.Count;
        result.PassedCount = result.Tests.Count(x => x.Status == TestStatus.Pass);
        result.Failed = result.Tests.Count(x => x.Status == TestStatus.Fail);
        result.Errors = result.Tests.Count(x => x.Status == TestStatus.Error);
        result.Skipped = result.Tests.Count(x => x.Status == TestStatus.Skipped);
        result.AbortedCount = result.Tests.Count(x => x.Status == TestStatus.Aborted);
        result.FlakyCount = result.Tests.Count(x => x.Flaky);
        result.Passed = result.Error == null && result.Failed == 0 && result.Errors == 0 && result.Aborted == null && result.TeardownFailures == null;
        result.Program = slot.Runtime?.ProgramName ?? result.Program;
        result.DurationMs = sw.ElapsedMilliseconds;
        return result;
    }

    internal const string PanelsRefused = "A live suite may not replace the room's panel projects (\"panels\"). Remove \"panels\" to use the ones that are loaded, or add \"panels\" to \"allow\" in the \"live\" block.";

    /// <summary>Teardown steps need permissions too, and a host written before there were any doesn't look at them: don't let them slip through.</summary>
    private static string? Unchecked(TestSuite suite, TestRunOptions options)
    {
        if (options.TeardownPermissionsChecked) return null;
        TestStepKind? Kind(TestStep s) { try { return s.KindIn(options.Registry); } catch (TestSuiteFormatException) { return null; } }
        var seen = suite.Setup.Concat(suite.Matching(options.Filter).SelectMany(t => t.Steps)).Select(s => Kind(s)?.Permission).ToHashSet();
        var kind = suite.Teardown.Concat(suite.Matching(options.Filter).SelectMany(t => t.Teardown)).Select(Kind)
            .FirstOrDefault(k => k?.Permission is { } p && p != Security.Perm.Signal && !seen.Contains(p));
        return kind == null ? null : $"The teardown's \"{kind.Name}\" step needs the {kind.Permission} permission, which wasn't checked here, so nothing was run.";
    }

    /// <summary>
    /// Loads the suite's <see cref="TestSuite.Panels"/> into the slot (smart graphics for .vtz, .c3p, .xml and .json, CH5 for .ch5z), replacing
    /// what was loaded for those IP IDs. Returns why it couldn't, or null.
    /// </summary>
    public static string? LoadPanels(TestSuite suite, ProgramSlot slot, TestRunOptions options)
    {
        foreach (var p in suite.Panels)
        {
            if (!options.AllowFiles) return "The suite loads panel projects from files, but this run can't read files from the OpenVP computer. Load the panels first (load_panel, or Panels in the web console) and remove \"panels\" from the suite.";
            var dir = options.BaseDirectory ?? suite.BaseDirectory;
            if (!Path.IsPathFullyQualified(p.Path) && dir == null) return $"The panel \"{p.Path}\" is relative, but the suite wasn't read from a file. Give a full path.";
            var file = Path.IsPathFullyQualified(p.Path) ? p.Path : Path.GetFullPath(Path.Combine(dir!, p.Path));
            if (!File.Exists(file)) return $"There's no panel project at {file} (panel for IP ID {p.IpId:X2}).";
            try
            {
                using var f = File.OpenRead(file);
                if (file.EndsWith(".ch5z", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    new SmartGraphicsStore(slot.Processor.DataDirectory).Remove(slot.Number, p.IpId);
                    new Ch5Panels(slot.Processor.DataDirectory).Install(slot.Number, p.IpId, f, Path.GetFileNameWithoutExtension(file));
                }
                else new SmartGraphicsStore(slot.Processor.DataDirectory).Install(slot.Number, p.IpId, f, Path.GetFileName(file));
            }
            catch (Exception e) when (e is Ch5Exception or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
            {
                return $"Couldn't load the panel project {Path.GetFileName(file)} for IP ID {p.IpId:X2}: {e.Message}";
            }
        }
        return null;
    }
}
