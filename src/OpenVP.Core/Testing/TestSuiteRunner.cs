using System.Diagnostics;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Testing;

/// <summary>How a suite runs: the step kinds, which tests, and what the host (server, MCP, CLI) provides for restarts, recordings and files.</summary>
public sealed class TestRunOptions
{
    public TestStepRegistry Registry { get; init; } = TestStepRegistry.Default;
    /// <summary>Only tests whose name contains this (case-insensitive).</summary>
    public string? Filter { get; init; }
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
}

/// <summary>The step that stopped a test: where it was, what it said, and what was expected against what happened.</summary>
public sealed record FailedStep(string Phase, int Index, string Kind, string Step, string Message, object? Expected, object? Actual);

public sealed class TestResult
{
    public string Name { get; init; } = "";
    /// <summary>PASS, FAIL (the program didn't do what a step expected), ERROR (the step couldn't run: a bad step, a missing recording) or SKIPPED.</summary>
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
        var result = new SuiteResult { Suite = suite.Name, Slot = slot.Number, Program = slot.Runtime?.ProgramName, StartedAt = DateTimeOffset.Now };
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (options.Timeout is { } t) cts.CancelAfter(t);
        var tests = suite.Matching(options.Filter).ToList();
        if (slot.Runtime == null) result.Error = $"Slot {slot.Number} has no program. Load one first.";
        else if (tests.Count == 0) result.Error = string.IsNullOrWhiteSpace(options.Filter) ? "The suite has no tests." : $"No test name contains \"{options.Filter}\".";
        else if (LoadPanels(suite, slot, options) is { } panelError) result.Error = panelError;
        else
        {
            foreach (var test in tests)
            {
                TestResult r;
                if (test.Skip) r = new TestResult { Name = test.Name, Status = TestStatus.Skipped, Steps = test.Steps.Count };
                else if (cts.IsCancellationRequested) r = new TestResult { Name = test.Name, Status = TestStatus.Error, Steps = test.Steps.Count, Failure = new FailedStep("test", 0, "", "", Cancelled(options, cancel), null, null) };
                else r = await RunTest(suite, test, slot, options, cts.Token, cancel);
                result.Tests.Add(r);
                options.TestFinished?.Invoke(r);
            }
        }
        result.Total = result.Tests.Count;
        result.PassedCount = result.Tests.Count(x => x.Status == TestStatus.Pass);
        result.Failed = result.Tests.Count(x => x.Status == TestStatus.Fail);
        result.Errors = result.Tests.Count(x => x.Status == TestStatus.Error);
        result.Skipped = result.Tests.Count(x => x.Status == TestStatus.Skipped);
        result.Passed = result.Error == null && result.Failed == 0 && result.Errors == 0;
        result.Program = slot.Runtime?.ProgramName ?? result.Program;
        result.DurationMs = sw.ElapsedMilliseconds;
        return result;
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

    private static string Cancelled(TestRunOptions o, CancellationToken outer) =>
        outer.IsCancellationRequested ? "The run was cancelled." : $"The suite ran out of time ({o.Timeout?.TotalSeconds:0} s).";

    private static async Task<TestResult> RunTest(TestSuite suite, TestCase test, ProgramSlot slot, TestRunOptions options, CancellationToken cancel, CancellationToken outer)
    {
        var steps = suite.Setup.Select((s, i) => (Phase: "setup", Index: i + 1, Step: s)).Concat(test.Steps.Select((s, i) => (Phase: "test", Index: i + 1, Step: s))).ToList();
        var r = new TestResult { Name = test.Name, Steps = steps.Count };
        var started = DateTimeOffset.Now;
        var sw = Stopwatch.StartNew();
        foreach (var (phase, index, step) in steps)
        {
            string kindName = "";
            try
            {
                var kind = step.KindIn(options.Registry);
                kindName = kind.Name;
                var ctx = new TestStepContext(slot, new TestStepArgs(kind.Name, step.Json), started, options, cancel);
                try { await kind.Run(ctx); }
                finally { r.Notes.AddRange(ctx.Notes); }
                r.StepsRun++;
            }
            catch (TestStepFailedException e)
            {
                r.Status = TestStatus.Fail;
                r.Failure = new FailedStep(phase, index, kindName, step.Text, e.Message, e.Expected, e.Actual);
                break;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                r.Status = TestStatus.Error;
                r.Failure = new FailedStep(phase, index, kindName, step.Text, Cancelled(options, outer), null, null);
                break;
            }
            catch (Exception e)
            {
                r.Status = TestStatus.Error;
                r.Failure = new FailedStep(phase, index, kindName, step.Text, e is TestSuiteFormatException ? e.Message : $"{e.GetType().Name}: {e.Message}", null, null);
                break;
            }
        }
        r.DurationMs = sw.ElapsedMilliseconds;
        var log = slot.Processor.RecentLog(slot.Number, 500).Where(l => l.Time >= started).ToList();
        r.Log = (r.Status == TestStatus.Pass ? log.Where(l => l.Level is "Warning" or "Error") : log).TakeLast(20).Select(l => $"{l.Time:HH:mm:ss.fff} {l.Level}: {l.Message}").ToList();
        r.Exceptions = slot.Exceptions.Recent().Where(e => e.Time >= started).Take(10).Select(e => $"{e.Type}: {e.Message} ({e.Source})").ToList();
        return r;
    }
}
