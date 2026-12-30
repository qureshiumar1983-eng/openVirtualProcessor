namespace OpenVP.Core.Testing;

/// <summary>One thing wrong with a suite: where (setup or a test, and the step number) and what.</summary>
public sealed record SuiteProblem(string Where, int? Step, string Message);

public sealed class SuiteValidation
{
    public string Suite { get; init; } = "";
    public bool Valid => Problems.Count == 0;
    public int Tests { get; init; }
    public int Steps { get; init; }
    /// <summary>Whether control and signal names were checked against a loaded program.</summary>
    public bool CheckedNames { get; init; }
    public List<SuiteProblem> Problems { get; init; } = new();
}

/// <summary>Checks a suite without running it: unknown step kinds, unknown or mistyped options, bad values and, with a loaded program, unknown controls and signals; and, for a live suite, steps the run would refuse.</summary>
public static class TestSuiteValidator
{
    private const int MaxProblems = 200;

    public static SuiteValidation Validate(TestSuite suite, ProgramSlot? slot, TestRunOptions? options = null)
    {
        options ??= new TestRunOptions();
        var problems = new List<SuiteProblem>();
        var steps = 0;
        var said = new HashSet<(string, int, string)>();
        // With a program loaded, a live suite's limits and neverPress are held against what each step would send, as the run does.
        var guard = suite.Live is { } live && slot?.Runtime != null ? new LiveGuard(slot, live) : null;
        void Check(string where, IReadOnlyList<TestStep> list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                steps++;
                var step = list[i];
                var found = new List<string>();
                try
                {
                    var kind = step.KindIn(options.Registry);
                    foreach (var p in step.Json.EnumerateObject())
                        if (p.Name != kind.Name && !TestStep.CommonOptions.Contains(p.Name) && !kind.Options.Contains(p.Name))
                            found.Add($"\"{kind.Name}\" has no option \"{p.Name}\"{(kind.Options.Count > 0 ? $" (it takes: {string.Join(", ", kind.Options)})" : "")}.");
                    kind.Validate?.Invoke(new TestStepCheck(new TestStepArgs(kind.Name, step.Json), slot?.Runtime != null ? slot : null, options, found));
                    if (suite.Live?.RefuseKind(kind.Name, step.Json) is { } unsafeKind) found.Add(unsafeKind);
                    else if (found.Count == 0 && guard?.CheckStep(kind.Name, step.Json, options) is { } refusal) found.Add("Refused in a live run: " + refusal);
                }
                catch (TestSuiteFormatException e) { found.Add(e.Message); }
                // Said with the number in the file, and once for a block, not for every time round.
                var at = step.FileStep > 0 ? step.FileStep : i + 1;
                foreach (var f in found.Distinct())
                    if (!suite.Expanded || said.Add((where, at, f))) problems.Add(new SuiteProblem(where, at, step.Place is { } place && place != $"step {at}" ? $"{f} (at {place})" : f));
            }
        }
        if (suite.Live is { } settings)
        {
            foreach (var a in settings.Allow.Where(a => a != LiveSettings.AllowPanels && options.Registry.Find(a) == null))
                problems.Add(new SuiteProblem("live", null, $"\"allow\" names \"{a}\", which is no step kind (nor \"{LiveSettings.AllowPanels}\")."));
            if (suite.Panels.Count > 0 && !settings.Allow.Contains(LiveSettings.AllowPanels)) problems.Add(new SuiteProblem("live", null, TestSuiteRunner.PanelsRefused));
            foreach (var p in guard?.Problems() ?? Array.Empty<string>()) problems.Add(new SuiteProblem("live", null, p));
            if (guard?.Problems().Count > 0) guard = null; // said once, not for every step
        }
        Check("setup", suite.Setup);
        foreach (var t in suite.Tests)
        {
            if (t.Steps.Count == 0) problems.Add(new SuiteProblem($"test \"{t.Name}\"", null, "The test has no steps."));
            Check($"test \"{t.Name}\"", t.Steps);
            Check($"teardown of test \"{t.Name}\"", t.Teardown);
        }
        Check("teardown", suite.Teardown);
        if (suite.Tests.Count == 0) problems.Add(new SuiteProblem("suite", null, "The suite has no tests."));
        if (suite.Expanded && problems.Count > MaxProblems)
        {
            var more = problems.Count - MaxProblems;
            problems.RemoveRange(MaxProblems, more);
            problems.Add(new SuiteProblem("suite", null, $"And {more} more problems."));
        }
        return new SuiteValidation { Suite = suite.Name, Tests = suite.Tests.Count, Steps = steps, CheckedNames = slot?.Runtime != null, Problems = problems };
    }
}
