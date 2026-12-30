using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>A test that gives different answers about the same room: how often, and what it said the last time it failed.</summary>
/// <param name="Runs">Kept runs in which it passed or failed.</param>
/// <param name="Failed">Runs in which it failed, also after its retries.</param>
/// <param name="Retried">Runs in which it passed, but only on a retry.</param>
/// <param name="Changes">How often it went from passing to failing or back while the program stayed the same.</param>
public sealed record FlakyTest(string Name, int Runs, int Failed, int Retried, int Changes, DateTimeOffset LastTrouble, string? Message);

/// <summary>
/// Finds flaky tests in the runs that are kept. A test that starts failing, or stops, once isn't flaky: something broke, or was fixed. It is when that
/// happened at least twice, or it needed a retry at least twice, or one of each. A change of program in between isn't held against the test.
/// </summary>
public static class FlakyTests
{
    public const int MaxRuns = 50, MaxFound = 50;

    /// <param name="runs">Runs of one check, in any order.</param>
    public static IReadOnlyList<FlakyTest> Find(IEnumerable<RoomCheckRun> runs)
    {
        var seen = new Dictionary<string, State>(StringComparer.Ordinal);
        foreach (var r in runs.OrderByDescending(r => r.Finished).Take(MaxRuns).Reverse())
            foreach (var t in r.Tests)
            {
                bool failed;
                if (t.Status is TestStatus.Fail or TestStatus.Error) failed = true;
                else if (t.Status == TestStatus.Pass) failed = false;
                else continue; // skipped, or the room was in use: no answer
                if (!seen.TryGetValue(t.Name, out var s)) seen[t.Name] = s = new State();
                var program = (r.Program, r.ProgramFile);
                s.Runs++;
                if (s.Runs > 1 && s.Failing != failed && s.Program == program) s.Changes++;
                (s.Failing, s.Program) = (failed, program);
                if (failed) s.Failed++;
                else if (t.Flaky) s.Retried++;
                else continue;
                s.Last = r.Finished;
                if (failed || s.Message == null) s.Message = t.Message;
            }
        return seen.Where(p => p.Value.Changes + p.Value.Retried >= 2).OrderByDescending(p => p.Value.Changes + p.Value.Retried).ThenBy(p => p.Key, StringComparer.Ordinal).Take(MaxFound)
            .Select(p => new FlakyTest(p.Key, p.Value.Runs, p.Value.Failed, p.Value.Retried, p.Value.Changes, p.Value.Last, p.Value.Message)).ToList();
    }

    private sealed class State
    {
        public int Runs, Failed, Retried, Changes;
        public bool Failing;
        public (string?, string?) Program;
        public DateTimeOffset Last;
        public string? Message;
    }
}
