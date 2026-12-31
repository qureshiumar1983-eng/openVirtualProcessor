using System.Diagnostics;
using System.Text.RegularExpressions;
using OpenVP.Core.Security;

namespace OpenVP.Core.Testing;

/// <summary>The step kinds every suite can use. Others are added with <see cref="TestStepRegistry.Register"/>.</summary>
public static class BuiltInSteps
{
    public static IReadOnlyList<TestStepKind> All { get; } = new[]
    {
        new TestStepKind
        {
            Name = "press", Options = new[] { "holdMs", "settleMs" },
            Description = "Press and release a button: { \"press\": \"Power On\", \"holdMs\": 100 }. The control is an id, label or signal name, as list_controls shows.",
            Validate = c => { c.CheckControl(c.Args.MainText("a control name")); c.Args.Int("holdMs", 100, 0, 60_000); c.Args.Int("settleMs", 50, 0, 60_000); },
            Run = async c =>
            {
                c.RequireRunning();
                var ctl = c.Resolve(c.Args.MainText("a control name"));
                if (ctl.SigKind != SigKind.Digital) c.Fail($"{ctl.Label} is {(ctl.Kind == "analog" ? "an" : "a")} {ctl.Kind} control, not a button. Use \"set\".");
                Force(c, ctl.Drive, SigValue.True);
                try { await Task.Delay(c.Args.Int("holdMs", 100, 0, 60_000), c.Cancel); }
                catch (OperationCanceledException) { c.Slot.ForceSignal(ctl.Drive, SigValue.False); throw; } // stopped mid-press: don't leave it held
                Force(c, ctl.Drive, SigValue.False);
                await Task.Delay(c.Args.Int("settleMs", 50, 0, 60_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "set", Options = new[] { "value", "settleMs" },
            Description = "Set a slider, text field or digital and leave it: { \"set\": \"Volume\", \"value\": 32768 } (true/false for digital, 0-65535 or \"50%\" for analog, text for serial).",
            Validate = c =>
            {
                if (!c.Args.Has("value")) c.Problem("\"set\" needs a \"value\".");
                var ctl = c.CheckControl(c.Args.MainText("a control name"));
                if (ctl != null && c.Args.Has("value")) CheckValue(c, ctl.SigKind, "value");
                c.Args.Int("settleMs", 50, 0, 60_000);
            },
            Run = async c =>
            {
                c.RequireRunning();
                var ctl = c.Resolve(c.Args.MainText("a control name"));
                var v = Value(c, ctl.SigKind, "value");
                Force(c, ctl.Drive, v);
                await Task.Delay(c.Args.Int("settleMs", 50, 0, 60_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "wait", OnlyLooks = true,
            Description = "Wait a fixed time, in ms: { \"wait\": 500 }. Prefer \"expect\" with a timeout, which waits only as long as needed.",
            Validate = c => c.Args.MainInt(0, 600_000),
            Run = c => Task.Delay(c.Args.MainInt(0, 600_000), c.Cancel)
        },
        new TestStepKind
        {
            Name = "expect", OnlyLooks = true, Options = new[] { "value", "timeoutMs" },
            Description = "Wait until a signal has a value, or fail with the actual value: { \"expect\": \"power_fb\", \"value\": true, \"timeoutMs\": 2000 }. A control id or label checks its feedback signal.",
            Validate = c =>
            {
                if (!c.Args.Has("value")) c.Problem("\"expect\" needs a \"value\".");
                var ctl = c.CheckControl(c.Args.MainText("a signal name"));
                if (ctl != null && c.Args.Has("value")) CheckValue(c, ctl.SigKind, "value");
                c.Args.Int("timeoutMs", 2000, 0, 60_000);
            },
            Run = async c =>
            {
                if (c.Slot.Runtime == null) c.Fail($"Slot {c.Slot.Number} has no program.");
                var ctl = c.Resolve(c.Args.MainText("a signal name"));
                var want = Value(c, ctl.SigKind, "value");
                var timeout = c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var sw = Stopwatch.StartNew();
                object? actual;
                while (true)
                {
                    actual = PanelControls.ValueOf(c.Slot, ctl.Feedback);
                    if (actual != null && SigValue.AreEqual(SigValue.Coerce(ctl.SigKind, actual), want)) { c.Saw(want, actual); return; }
                    if (sw.ElapsedMilliseconds >= timeout) break;
                    await Task.Delay(20, c.Cancel);
                }
                c.Fail($"{ctl.Feedback} is {Show(actual)}, expected {Show(want)} (waited {timeout} ms).", want, actual);
            }
        },
        new TestStepKind
        {
            Name = "expectLog", OnlyLooks = true, Options = new[] { "level", "timeoutMs" },
            Description = "Wait until the slot's log has a line containing this text (or matching /regex/) since the test started: { \"expectLog\": \"Projector on\", \"level\": \"Notice\" }. level means that level or worse.",
            Validate = c => { LogMatcher(c.Args.MainText("text or /regex/"), c.Args.Kind); Rank(c.Args.String("level"), c.Args.Kind); c.Args.Int("timeoutMs", 1000, 0, 60_000); },
            Run = async c =>
            {
                var text = c.Args.MainText("text or /regex/");
                var match = LogMatcher(text, c.Args.Kind);
                var min = Rank(c.Args.String("level"), c.Args.Kind);
                var timeout = c.Args.Int("timeoutMs", 1000, 0, 60_000);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    if (c.Processor.RecentLog(c.Slot.Number, 500).FirstOrDefault(l => l.Time >= c.TestStarted && Rank(l.Level, null) >= min && match(l.Message)) is { } hit) { c.Saw(text, hit.Message); return; }
                    if (sw.ElapsedMilliseconds >= timeout) break;
                    await Task.Delay(20, c.Cancel);
                }
                var seen = c.Processor.RecentLog(c.Slot.Number, 500).Where(l => l.Time >= c.TestStarted).TakeLast(5).Select(l => $"{l.Level}: {l.Message}").ToList();
                c.Fail($"No log line {(text.Length > 1 && text.StartsWith('/') && text.EndsWith('/') ? "matches" : "contains")} {text}{(min > 0 ? $" at {c.Args.String("level")} or worse" : "")} (waited {timeout} ms).",
                    text, seen.Count == 0 ? "(no log lines in this test)" : string.Join(" | ", seen));
            }
        },
        new TestStepKind
        {
            Name = "expectNoExceptions", OnlyLooks = true,
            Description = "Fail if the program threw an exception nothing caught since the test started: { \"expectNoExceptions\": true }.",
            Run = c =>
            {
                var thrown = c.Slot.Exceptions.Recent().Where(e => e.Time >= c.TestStarted).ToList();
                if (thrown.Count > 0)
                    c.Fail($"The program threw {thrown.Count} exception{(thrown.Count == 1 ? "" : "s")}: {string.Join("; ", thrown.Take(3).Select(e => $"{e.Type}: {e.Message} ({e.Source})"))}", "no exceptions", thrown.Count);
                return Task.CompletedTask;
            }
        },
        new TestStepKind
        {
            Name = "restart", Permission = Perm.Operate,
            Description = "Reload the program from its file and start it, for a clean state: { \"restart\": true }. Usually the first setup step.",
            Run = async c =>
            {
                if (c.Slot.ProgramPath == null) c.Fail($"Slot {c.Slot.Number} has no program to restart.");
                await (c.Options.Restart ?? (n => { c.Processor.Restart(n); return Task.CompletedTask; }))(c.Slot.Number);
                if (c.Slot.State != SlotState.Running) c.Fail($"After the restart the program is {c.Slot.State}{(c.Slot.LastError is { } e ? " (" + e + ")" : "")}.", "Running", c.Slot.State.ToString());
            }
        },
        new TestStepKind
        {
            Name = "replay", Permission = Perm.Recording, Options = new[] { "fast", "includeEisc", "timeoutSeconds" },
            Description = "Replay a saved recording and fail on any difference: { \"replay\": \"<recording id or name>\" } or a file { \"replay\": \"recordings/baseline.openvp-recording.json\" } (relative to the suite).",
            Validate = c =>
            {
                var r = c.Args.MainText("a recording id, name or file");
                c.Args.Int("timeoutSeconds", 120, 1, 600);
                if (IsFile(r))
                {
                    try { var p = c.Options.ResolveFile(r); if (!File.Exists(p)) c.Problem($"There's no recording file at {p}."); }
                    catch (TestStepFailedException e) { c.Problem(e.Message); }
                }
                else if (c.Slot != null && c.Options.Recordings is { } rec && FindRecording(rec, c.Slot.Number, r) == null)
                    c.Problem($"Slot {c.Slot.Number} has no recording \"{r}\".");
            },
            Run = async c =>
            {
                var rec = c.Options.Recordings ?? throw new InvalidOperationException("Recordings aren't available here.");
                var r = c.Args.MainText("a recording id, name or file");
                string? imported = null;
                string id;
                if (IsFile(r))
                {
                    var path = c.FilePath(r);
                    if (!File.Exists(path)) c.Fail($"There's no recording file at {path}.");
                    if (new FileInfo(path).Length > RecordingStore.MaxFileBytes) c.Fail($"{Path.GetFileName(path)} is too large to be a recording.");
                    id = imported = rec.Store.Import(c.Slot.Number, File.ReadAllBytes(path), "test suite: " + Path.GetFileName(path)).Id;
                }
                else id = FindRecording(rec, c.Slot.Number, r)?.Id ?? throw new TestStepFailedException($"Slot {c.Slot.Number} has no recording \"{r}\".");
                try
                {
                    try { rec.StartReplay(c.Slot.Number, id, new ReplayOptions { Fast = c.Args.Bool("fast", true), IncludeEisc = c.Args.Bool("includeEisc", true) }); }
                    catch (InvalidOperationException e) { c.Fail(e.Message); }
                    var limit = TimeSpan.FromSeconds(c.Args.Int("timeoutSeconds", 120, 1, 600));
                    var sw = Stopwatch.StartNew();
                    while (true)
                    {
                        var st = rec.Status(c.Slot.Number).Replay;
                        if (st != null && st.State != "running")
                        {
                            if (st.Report is not { } report) { c.Fail($"The replay {st.State}{(st.Message != null ? ": " + st.Message : "")}."); return; }
                            if (report.Passed) { c.Notes.Add($"replay: {report.Counts.Matched} of {report.Counts.FeedbackExpected} feedback changes matched"); return; }
                            var fails = report.Differences.Where(d => d.Severity == "fail").ToList();
                            c.Fail($"The replay of \"{report.RecordingName}\" FAILED: {report.Counts.Matched} of {report.Counts.FeedbackExpected} feedback changes matched, {fails.Count} difference{(fails.Count == 1 ? "" : "s")}: "
                                + string.Join("; ", fails.Take(5).Select(d => d.Message)), "PASS", "FAIL");
                        }
                        if (sw.Elapsed > limit) { rec.CancelReplay(c.Slot.Number); c.Fail($"The replay didn't finish within {limit.TotalSeconds:0} s and was cancelled."); }
                        try { await Task.Delay(50, c.Cancel); }
                        catch (OperationCanceledException) { rec.CancelReplay(c.Slot.Number); throw; }
                    }
                }
                finally { if (imported != null) { try { rec.Store.Delete(c.Slot.Number, imported); } catch (Exception) { /* best effort */ } } }
            }
        },
    };

    internal static bool IsFile(string r) => r.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || r.Contains('/') || r.Contains('\\');

    internal static RecordingInfo? FindRecording(SlotRecordings rec, int slot, string idOrName) =>
        rec.Store.Get(slot, idOrName) is { } byId && byId.Id == idOrName ? byId
        : rec.Store.List(slot).FirstOrDefault(i => i.Name == idOrName) ?? rec.Store.List(slot).FirstOrDefault(i => i.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));

    private static void Force(TestStepContext c, string signal, object value)
    {
        if (!c.Slot.ForceSignal(signal, value)) c.Fail($"Slot {c.Slot.Number} refused to set {signal}: the program has no such signal.");
    }

    private static object Value(TestStepContext c, SigKind kind, string key)
    {
        if (!c.Args.Json.TryGetProperty(key, out var v)) throw new TestSuiteFormatException($"\"{c.Args.Kind}\" needs a \"{key}\".");
        var text = TestStepArgs.ValueText(v) ?? throw new TestSuiteFormatException($"\"{key}\" in {c.Args.Kind} must be true/false, a number or text.");
        try { return PanelControls.ParseValue(kind, text); }
        catch (FormatException e) { throw new TestSuiteFormatException(e.Message); }
    }

    private static void CheckValue(TestStepCheck c, SigKind kind, string key)
    {
        var text = TestStepArgs.ValueText(c.Args.Json.GetProperty(key));
        if (text == null) { c.Problem($"\"{key}\" in {c.Args.Kind} must be true/false, a number or text."); return; }
        try { PanelControls.ParseValue(kind, text); }
        catch (FormatException e) { c.Problem(e.Message); }
    }

    private static Func<string, bool> LogMatcher(string text, string kind)
    {
        if (text.Length > 1 && text.StartsWith('/') && text.EndsWith('/'))
        {
            try
            {
                var re = new Regex(text[1..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
                return s => { try { return re.IsMatch(s); } catch (RegexMatchTimeoutException) { return false; } };
            }
            catch (ArgumentException e) { throw new TestSuiteFormatException($"The pattern {text} in {kind} isn't a valid regular expression: {e.Message}"); }
        }
        return s => s.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private static int Rank(string? level, string? kind) => (level ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "info" => 0, "notice" => 1, "warning" or "warn" => 2, "error" => 3,
        _ when kind == null => 0,
        _ => throw new TestSuiteFormatException($"\"level\" in {kind} is Info, Notice, Warning or Error, not \"{level}\".")
    };

    internal static string Show(object? v) => v switch { null => "(no such signal)", string s => "\"" + s + "\"", bool b => b ? "true" : "false", _ => v.ToString() ?? "" };
}
