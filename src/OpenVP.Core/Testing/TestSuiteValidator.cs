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

/// <summary>Checks a suite without running it: unknown step kinds, unknown or mistyped options, bad values and, with a loaded program, unknown controls and signals.</summary>
public static class TestSuiteValidator
{
    public static SuiteValidation Validate(TestSuite suite, ProgramSlot? slot, TestRunOptions? options = null)
    {
        options ??= new TestRunOptions();
        var problems = new List<SuiteProblem>();
        var steps = 0;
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
                }
                catch (TestSuiteFormatException e) { found.Add(e.Message); }
                foreach (var f in found.Distinct()) problems.Add(new SuiteProblem(where, i + 1, f));
            }
        }
        Check("setup", suite.Setup);
        foreach (var t in suite.Tests)
        {
            if (t.Steps.Count == 0) problems.Add(new SuiteProblem($"test \"{t.Name}\"", null, "The test has no steps."));
            Check($"test \"{t.Name}\"", t.Steps);
        }
        if (suite.Tests.Count == 0) problems.Add(new SuiteProblem("suite", null, "The suite has no tests."));
        return new SuiteValidation { Suite = suite.Name, Tests = suite.Tests.Count, Steps = steps, CheckedNames = slot?.Runtime != null, Problems = problems };
    }
}
