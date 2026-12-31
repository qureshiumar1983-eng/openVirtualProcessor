using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace OpenVP.Core.Testing;

/// <summary>A suite result as plain text (for a terminal) or JUnit XML (for CI systems that show test results).</summary>
public static class TestReports
{
    /// <param name="passing">List passed and skipped tests too; off when they were already printed as the run went (the CLI).</param>
    public static string Text(SuiteResult r, bool passing = true)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Suite: {r.Suite}  (slot {r.Slot}{(r.Program != null ? ", " + r.Program : "")}{(r.Environment == null ? "" : r.Environment == SuiteEnvironments.SimName ? ", with simulators" : ", live")})");
        if (r.Error != null) sb.AppendLine($"  ERROR  {r.Error}");
        if (r.Aborted != null) sb.AppendLine($"  ABORTED  {r.Aborted}");
        foreach (var t in r.Tests.Where(t => passing || t.Status is TestStatus.Fail or TestStatus.Error or TestStatus.Aborted || t.Flaky))
        {
            sb.AppendLine($"  {t.Status,-7} {t.Name}  ({t.DurationMs} ms)");
            var attempt = 0;
            foreach (var a in t.FailedAttempts ?? new())
                sb.AppendLine($"          {(t.Flaky ? "FLAKY: " : "")}attempt {++attempt} failed at {a.Phase} step {a.Index}{(a.Kind.Length > 0 ? " (" + a.Kind + ")" : "")}: {a.Message}");
            if (t.Status == TestStatus.Aborted) sb.AppendLine($"          {(t.Failure is { Index: > 0 } at ? $"stopped at {at.Phase} step {at.Index}" : "not run")}");
            else if (t.Failure is { } f)
            {
                sb.AppendLine($"          at {f.Phase} step {f.Index}{(f.Kind.Length > 0 ? " (" + f.Kind + ")" : "")}: {f.Step}");
                if (f.Place != null) sb.AppendLine($"          in the file: {f.Place}");
                sb.AppendLine($"          {f.Message}");
                if (f.Expected != null || f.Actual != null) sb.AppendLine($"          expected: {BuiltInSteps.Show(f.Expected)}   actual: {BuiltInSteps.Show(f.Actual)}");
                foreach (var l in t.Log.TakeLast(8)) sb.AppendLine($"          | {l}");
            }
            foreach (var note in t.Notes) sb.AppendLine($"          note: {note}");
            foreach (var e in t.Exceptions) sb.AppendLine($"          exception: {e}");
        }
        if (r.TeardownFailures is { Count: > 0 } left)
        {
            sb.AppendLine();
            sb.AppendLine("  !! TEARDOWN FAILED: the room may not be back to normal. Check it.");
            foreach (var d in left) sb.AppendLine($"     {(d.Test == null ? "suite" : $"test \"{d.Test}\"")}, step {d.Failure.Index}{(d.Failure.Place is { } p ? $" (in the file: {p})" : "")}: {d.Failure.Step}\n       {d.Failure.Message}");
        }
        if (r.Workaround != null) sb.AppendLine($"  WORKAROUND  {r.Workaround}. A pass says nothing about what the workaround replaces.");
        sb.AppendLine();
        sb.AppendLine($"{(r.Outcome == "ABORTED" ? "ABORTED (couldn't test)" : r.Passed ? r.Workaround != null ? "PASSED WITH A WORKAROUND" : "PASSED" : "FAILED")}: {r.PassedCount} passed{(r.FlakyCount > 0 ? $" ({r.FlakyCount} flaky)" : "")}, {r.Failed} failed, {r.Errors} errors{(r.Skipped > 0 ? $", {r.Skipped} skipped" : "")}{(r.AbortedCount > 0 ? $", {r.AbortedCount} aborted" : "")}{(r.TeardownFailures is { Count: > 0 } n ? $", {n.Count} teardown failure{(n.Count == 1 ? "" : "s")}" : "")} in {r.DurationMs / 1000.0:0.0} s");
        return sb.ToString();
    }

    /// <summary>
    /// JUnit XML. JUnit has no words for two things a live run can say, so: an aborted test is &lt;skipped&gt; with the reason (couldn't test, not a
    /// failure), and a flaky one passes with a &lt;flakyFailure&gt; per failed attempt, as Maven Surefire writes it. Each failed teardown step is a
    /// test case of its own with an &lt;error&gt;.
    /// </summary>
    public static string JUnit(SuiteResult r)
    {
        static string Secs(long ms) => (ms / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
        var teardowns = r.TeardownFailures ?? new();
        var extra = (r.Error != null ? 1 : 0) + teardowns.Count;
        var suite = new XElement("testsuite",
            new XAttribute("name", r.Suite), new XAttribute("tests", r.Tests.Count + extra),
            new XAttribute("failures", r.Failed), new XAttribute("errors", r.Errors + extra), new XAttribute("skipped", r.Skipped + r.AbortedCount),
            new XAttribute("time", Secs(r.DurationMs)), new XAttribute("timestamp", r.StartedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement("properties",
                new XElement("property", new XAttribute("name", "slot"), new XAttribute("value", r.Slot)),
                new XElement("property", new XAttribute("name", "program"), new XAttribute("value", r.Program ?? ""))));
        if (r.Environment != null) suite.Element("properties")!.Add(new XElement("property", new XAttribute("name", "environment"), new XAttribute("value", r.Environment)));
        if (r.Aborted != null) suite.Element("properties")!.Add(new XElement("property", new XAttribute("name", "aborted"), new XAttribute("value", r.Aborted)));
        if (r.FlakyCount > 0) suite.Element("properties")!.Add(new XElement("property", new XAttribute("name", "flaky"), new XAttribute("value", r.FlakyCount)));
        if (r.Error != null)
            suite.Add(new XElement("testcase", new XAttribute("name", "(suite)"), new XAttribute("classname", r.Suite), new XAttribute("time", "0"),
                new XElement("error", new XAttribute("message", r.Error), r.Error)));
        foreach (var t in r.Tests)
        {
            var c = new XElement("testcase", new XAttribute("name", t.Name), new XAttribute("classname", r.Suite), new XAttribute("time", Secs(t.DurationMs)));
            if (t.Tags != null) c.Add(new XElement("properties", t.Tags.Select(g => new XElement("property", new XAttribute("name", "tag"), new XAttribute("value", g)))));
            if (t.Status == TestStatus.Skipped) c.Add(new XElement("skipped"));
            else if (t.Status == TestStatus.Aborted) c.Add(new XElement("skipped", new XAttribute("message", "ABORTED, couldn't test: " + (t.Failure?.Message ?? r.Aborted))));
            else if (t.Failure is { } f)
            {
                c.Add(Problem(t.Status == TestStatus.Fail ? "failure" : "error", f));
            }
            foreach (var a in t.FailedAttempts ?? new()) c.Add(Problem(t.Flaky ? "flakyFailure" : "rerunFailure", a));
            var output = t.Log.Concat(t.Exceptions.Select(e => "exception: " + e)).Concat(t.Notes).ToList();
            if (output.Count > 0) c.Add(new XElement("system-out", string.Join("\n", output)));
            suite.Add(c);
        }
        foreach (var d in teardowns)
            suite.Add(new XElement("testcase", new XAttribute("name", $"(teardown{(d.Test == null ? "" : " of " + d.Test)}, step {d.Failure.Index})"), new XAttribute("classname", r.Suite), new XAttribute("time", "0"),
                Problem("error", d.Failure with { Message = "The room may not be back to normal: " + d.Failure.Message })));
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + new XElement("testsuites", suite) + "\n";
    }

    private static XElement Problem(string element, FailedStep f)
    {
        var body = new StringBuilder();
        body.AppendLine($"{f.Phase} step {f.Index}: {f.Step}");
        if (f.Place != null) body.AppendLine($"in the file: {f.Place}");
        body.AppendLine(f.Message);
        if (f.Expected != null || f.Actual != null) body.AppendLine($"expected: {BuiltInSteps.Show(f.Expected)}  actual: {BuiltInSteps.Show(f.Actual)}");
        return new XElement(element, new XAttribute("message", f.Message), new XAttribute("type", f.Kind), body.ToString());
    }
}
