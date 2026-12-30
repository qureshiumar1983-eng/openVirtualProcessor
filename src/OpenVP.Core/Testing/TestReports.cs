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
        sb.AppendLine($"Suite: {r.Suite}  (slot {r.Slot}{(r.Program != null ? ", " + r.Program : "")})");
        if (r.Error != null) sb.AppendLine($"  ERROR  {r.Error}");
        foreach (var t in r.Tests.Where(t => passing || t.Status is TestStatus.Fail or TestStatus.Error))
        {
            sb.AppendLine($"  {t.Status,-7} {t.Name}  ({t.DurationMs} ms)");
            if (t.Failure is { } f)
            {
                sb.AppendLine($"          at {f.Phase} step {f.Index}{(f.Kind.Length > 0 ? " (" + f.Kind + ")" : "")}: {f.Step}");
                sb.AppendLine($"          {f.Message}");
                if (f.Expected != null || f.Actual != null) sb.AppendLine($"          expected: {BuiltInSteps.Show(f.Expected)}   actual: {BuiltInSteps.Show(f.Actual)}");
                foreach (var l in t.Log.TakeLast(8)) sb.AppendLine($"          | {l}");
            }
            foreach (var n in t.Notes) sb.AppendLine($"          note: {n}");
            foreach (var e in t.Exceptions) sb.AppendLine($"          exception: {e}");
        }
        sb.AppendLine();
        sb.AppendLine($"{(r.Passed ? "PASSED" : "FAILED")}: {r.PassedCount} passed, {r.Failed} failed, {r.Errors} errors{(r.Skipped > 0 ? $", {r.Skipped} skipped" : "")} in {r.DurationMs / 1000.0:0.0} s");
        return sb.ToString();
    }

    public static string JUnit(SuiteResult r)
    {
        static string Secs(long ms) => (ms / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
        var suite = new XElement("testsuite",
            new XAttribute("name", r.Suite), new XAttribute("tests", r.Tests.Count + (r.Error != null ? 1 : 0)),
            new XAttribute("failures", r.Failed), new XAttribute("errors", r.Errors + (r.Error != null ? 1 : 0)), new XAttribute("skipped", r.Skipped),
            new XAttribute("time", Secs(r.DurationMs)), new XAttribute("timestamp", r.StartedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement("properties",
                new XElement("property", new XAttribute("name", "slot"), new XAttribute("value", r.Slot)),
                new XElement("property", new XAttribute("name", "program"), new XAttribute("value", r.Program ?? ""))));
        if (r.Error != null)
            suite.Add(new XElement("testcase", new XAttribute("name", "(suite)"), new XAttribute("classname", r.Suite), new XAttribute("time", "0"),
                new XElement("error", new XAttribute("message", r.Error), r.Error)));
        foreach (var t in r.Tests)
        {
            var c = new XElement("testcase", new XAttribute("name", t.Name), new XAttribute("classname", r.Suite), new XAttribute("time", Secs(t.DurationMs)));
            if (t.Status == TestStatus.Skipped) c.Add(new XElement("skipped"));
            else if (t.Failure is { } f)
            {
                var body = new StringBuilder();
                body.AppendLine($"{f.Phase} step {f.Index}: {f.Step}");
                body.AppendLine(f.Message);
                if (f.Expected != null || f.Actual != null) body.AppendLine($"expected: {BuiltInSteps.Show(f.Expected)}  actual: {BuiltInSteps.Show(f.Actual)}");
                c.Add(new XElement(t.Status == TestStatus.Fail ? "failure" : "error", new XAttribute("message", f.Message), new XAttribute("type", f.Kind), body.ToString()));
            }
            var output = t.Log.Concat(t.Exceptions.Select(e => "exception: " + e)).Concat(t.Notes).ToList();
            if (output.Count > 0) c.Add(new XElement("system-out", string.Join("\n", output)));
            suite.Add(c);
        }
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + new XElement("testsuites", suite) + "\n";
    }
}
