namespace OpenVP.Core.Testing;

/// <summary>One thing wrong with a suite: where (setup or a test, and the step number) and what.</summary>
public sealed record SuiteProblem(string Where, int? Step, string Message);

/// <summary>Whether a suite with "environments" can run in one of them, and what is in the way if it can't.</summary>
public sealed record EnvironmentCheck(string Name, bool CanRun, IReadOnlyList<SuiteProblem> Why);

public sealed class SuiteValidation
{
    public string Suite { get; init; } = "";
    public bool Valid => Problems.Count == 0;
    public int Tests { get; init; }
    public int Steps { get; init; }
    /// <summary>Whether control and signal names were checked against a loaded program.</summary>
    public bool CheckedNames { get; init; }
    public List<SuiteProblem> Problems { get; init; } = new();
    /// <summary>From <see cref="TestSuiteValidator.ValidateFile"/>, for a suite with "environments": "sim" and "live", each with its own problems. Else null.</summary>
    public IReadOnlyList<EnvironmentCheck>? Environments { get; init; }
}

/// <summary>Checks a suite without running it: unknown step kinds, unknown or mistyped options, bad values and, with a loaded program, unknown controls and signals; and, for a live suite, steps the run would refuse.</summary>
public static class TestSuiteValidator
{
    private const int MaxProblems = 200;

    /// <summary>
    /// Checks a file for both of its places. <see cref="SuiteValidation.Problems"/> is what is wrong wherever it runs; what is only in the way of "sim" or of "live" is in
    /// <see cref="SuiteValidation.Environments"/>. Before a run, use <see cref="Validate"/> on the suite as it will run. The same as that for a suite without "environments".
    /// </summary>
    public static SuiteValidation ValidateFile(TestSuite suite, ProgramSlot? slot, TestRunOptions? options = null)
    {
        if (suite.Environments is not { } env) return Validate(suite, slot, options);
        var v = Validate(suite.Nowhere(), slot, options);
        static SuiteProblem Missing(string name) => new(name, null, $"The suite has no \"{name}\" in its \"environments\".");
        List<SuiteProblem> sim = env.Sim == null ? [Missing(SuiteEnvironments.SimName)] : InSim(suite, env.Sim, options?.Registry ?? TestStepRegistry.Default);
        List<SuiteProblem> live = env.Live == null ? [Missing(SuiteEnvironments.LiveName)] : Validate(suite.In(SuiteEnvironments.LiveName), slot, options).Problems.Except(v.Problems).ToList();
        EnvironmentCheck Of(string name, List<SuiteProblem> why) => new(name, v.Valid && why.Count == 0, why);
        return new SuiteValidation
        {
            Suite = v.Suite, Tests = v.Tests, Steps = v.Steps, CheckedNames = v.CheckedNames, Problems = v.Problems, Environments = [Of(SuiteEnvironments.SimName, sim), Of(SuiteEnvironments.LiveName, live)]
        };
    }

    /// <summary>Steps that can't work in a processor that starts with nothing but the "sim" settings.</summary>
    private static List<SuiteProblem> InSim(TestSuite suite, Rigs.TestRig sim, TestStepRegistry registry)
    {
        var found = new List<SuiteProblem>();
        var taken = new HashSet<string>(suite.StepsToRun(null).Select(s => Main(s, "snapshotState")).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        string? Main(TestStep s, string kind) => s.Json.TryGetProperty(kind, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString()!.Trim() : null;
        string? Why(TestStep s)
        {
            try { s.KindIn(registry); } catch (TestSuiteFormatException) { return null; } // said already
            if ((Main(s, "injectFault") ?? Main(s, "clearFaults")) is { } target && !target.StartsWith("eisc:", StringComparison.OrdinalIgnoreCase) && !target.Equals("all", StringComparison.OrdinalIgnoreCase)
                && target != "*" && SuiteEnvironments.Find(sim, target) == null) return $"\"sim\" has no simulator \"{target}\".";
            if (Main(s, "replay") is { } r && !BuiltInSteps.IsFile(r)) return $"The recording \"{r}\" is kept in a slot of OpenVP, and `openvp test` starts with none. Download it and name its .json file.";
            if (Main(s, "restoreState") is { } state && !taken.Contains(state)) return $"No step takes the state snapshot \"{state}\" (snapshotState), and `openvp test` starts with none.";
            return null;
        }
        void Look(string where, IReadOnlyList<TestStep> steps)
        {
            for (var i = 0; i < steps.Count && found.Count < MaxProblems; i++)
                if (Why(steps[i]) is { } why && new SuiteProblem(where, steps[i].FileStep > 0 ? steps[i].FileStep : i + 1, why) is var p && !found.Contains(p)) found.Add(p);
        }
        Look("setup", suite.Setup);
        foreach (var t in suite.Tests) { Look($"test \"{t.Name}\"", t.Steps); Look($"teardown of test \"{t.Name}\"", t.Teardown); }
        Look("teardown", suite.Teardown);
        return found;
    }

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
