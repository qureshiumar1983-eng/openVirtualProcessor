using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Reports;

/// <summary>What a report is about, for a list.</summary>
public record ReportInfo
{
    public const string Passed = "passed", Failed = "failed", Unknown = "unknown";
    public const string Check = "check", Replay = "replay", Suite = "suite";

    public string Id { get; init; } = "";
    public int Slot { get; init; }
    /// <summary><c>check</c> (a saved room check), <c>replay</c> (a recording) or <c>suite</c> (a test suite run over MCP or with <c>openvp test</c>).</summary>
    public string Kind { get; init; } = Suite;
    public string Name { get; init; } = "";
    /// <summary><c>passed</c>, <c>failed</c> or <c>unknown</c> (it couldn't be tested).</summary>
    public string Verdict { get; init; } = Unknown;
    public string Reason { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Finished { get; init; }
    public string? Program { get; init; }
    public string Who { get; init; } = "";
    public int PassedCount { get; init; }
    public int FailedCount { get; init; }
    public int SkippedCount { get; init; }
}

public sealed record EvidenceStep(string Phase, int Index, string Text, string Status, long DurationMs)
{
    public string? Place { get; init; }
    public string? Expected { get; init; }
    public string? Received { get; init; }
    public string? Message { get; init; }
    public long? ReplyMs { get; init; }
}

public sealed record EvidenceChange(DateTimeOffset Time, string Signal, string Value);
public sealed record EvidencePicture(string Caption, byte[] Image);

public sealed record EvidenceTest(string Name, string Status, long DurationMs)
{
    public string? Message { get; init; }
    public bool Flaky { get; init; }
    public IReadOnlyList<EvidenceStep> Steps { get; init; } = [];
    public int StepsLeftOut { get; init; }
    /// <summary>What went wrong in the tries before the last one.</summary>
    public IReadOnlyList<string> Earlier { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<string> Log { get; init; } = [];
    public IReadOnlyList<string> Exceptions { get; init; } = [];
    public IReadOnlyList<EvidenceChange> Changes { get; init; } = [];
    public IReadOnlyList<EvidencePicture> Pictures { get; init; } = [];
}

/// <summary>
/// A run of a test suite or a room check as evidence: what was done, what was expected, what came back, and with which program. Passwords are taken out when it
/// is made (<see cref="SecretWords"/>), so nothing that keeps or shows one has to. <see cref="ToHtml"/> writes the file a person signs.
/// </summary>
public sealed record EvidenceReport : ReportInfo
{
    private const int MaxTests = 2000;

    public string? SlotName { get; init; }
    public string? ProgramFile { get; init; }
    public string? ProgramSha256 { get; init; }
    public string? OpenVpVersion { get; init; }
    public string? Trigger { get; init; }
    /// <summary>The steps were kept. False for a run of which only the results are left.</summary>
    public bool Detailed { get; init; }
    public IReadOnlyList<EvidenceTest> Tests { get; init; } = [];
    public int TestsLeftOut { get; init; }
    /// <summary>The steps after all tests that put the room back.</summary>
    public EvidenceTest? CleanUp { get; init; }
    /// <summary>Clean-up steps that failed: the room may have been left on.</summary>
    public IReadOnlyList<string> CleanUpFailures { get; init; } = [];

    /// <summary>The part for a list.</summary>
    public ReportInfo ToInfo() => new()
    {
        Id = Id, Slot = Slot, Kind = Kind, Name = Name, Verdict = Verdict, Reason = Reason, Started = Started, Finished = Finished, Program = Program, Who = Who,
        PassedCount = PassedCount, FailedCount = FailedCount, SkippedCount = SkippedCount
    };

    public static string Version => typeof(EvidenceReport).Assembly.GetName().Version?.ToString(3) ?? "";

    // ------------------------------------------------------------------ making one

    /// <summary>A suite run by hand: over MCP or with <c>openvp test</c>.</summary>
    public static EvidenceReport Of(SuiteResult r, ProgramSlot slot, string who, string? trigger = null)
    {
        var c = new Cleaner(r.Secrets);
        var tests = r.Tests.Count == 1 ? "The test" : $"All {r.Tests.Count} tests";
        var first = r.Tests.FirstOrDefault(t => t.Status is TestStatus.Fail or TestStatus.Error);
        var reason = r.Error ?? (r.TeardownFailures is { Count: > 0 } left ? $"The room may not be back to normal: the clean-up failed ({left[0].Failure.Message})." : null)
            ?? (first != null ? $"{r.Failed + r.Errors} of {r.Tests.Count} tests failed; the first, “{first.Name}”: {first.Failure?.Message}" : null)
            ?? r.Aborted ?? (r.Skipped > 0 ? $"{r.PassedCount} of {r.Tests.Count} tests passed; {r.Skipped} skipped." : $"{tests} passed.");
        if (r is { Outcome: "PASSED", Workaround: { } around }) reason = $"The room was running with a workaround: {around}. {reason} That says nothing about what the workaround replaces.";
        if (r is { Outcome: "PASSED", Environment: SuiteEnvironments.SimName }) reason += " Simulators answered in place of the devices, so this says nothing about the room's equipment.";
        return With(r, c, new EvidenceReport
        {
            Id = Guid.NewGuid().ToString("N")[..12], Slot = r.Slot, Kind = Suite, Name = c.Text(r.Suite, 120), Reason = c.Text(reason),
            Verdict = r.Outcome switch { "PASSED" when r.PassedCount > 0 && r.Workaround == null => Passed, "FAILED" => Failed, _ => Unknown },
            Started = r.StartedAt, Finished = r.StartedAt.AddMilliseconds(r.DurationMs), Program = c.Text(r.Program, 200), Who = who, Trigger = trigger,
            ProgramFile = c.Text(Path.GetFileName(slot.ProgramPath), 200), ProgramSha256 = ProgramHash.Of(slot.ProgramPath),
            PassedCount = r.PassedCount, FailedCount = r.Failed + r.Errors, SkippedCount = r.Skipped + r.AbortedCount
        }, slot, r.Tests.Select(t => (t.Status, t.Failure?.Message)).ToList());
    }

    /// <summary>A run of a room check. Its own verdict and words count, with what the suite's runner saw underneath.</summary>
    /// <param name="r">What the runner kept, or null when only the result is left.</param>
    public static EvidenceReport Of(RoomCheckRun run, SuiteResult? r, ProgramSlot slot)
    {
        var c = new Cleaner(r?.Secrets ?? []);
        var made = new EvidenceReport
        {
            Id = run.Id, Slot = run.Slot, Kind = run.Kind == RoomCheckRun.Replay ? Replay : Check, Name = c.Text(run.Name, 120), Reason = c.Text(run.Reason),
            Verdict = run.Status switch { RoomHealth.Green => Passed, RoomHealth.Red => Failed, _ => Unknown }, Started = run.Started, Finished = run.Finished,
            Program = c.Text(run.Program, 200), Who = run.Who, Trigger = run.Trigger, ProgramFile = c.Text(run.ProgramFile, 200), ProgramSha256 = run.ProgramSha256,
            PassedCount = run.Passed, FailedCount = run.Failed, SkippedCount = run.Skipped
        };
        // The check may have judged a test otherwise than the runner did (cut short by a cancel, for instance); its word goes.
        if (r != null && r.Tests.Count == run.Tests.Count) return With(r, c, made, slot, run.Tests.Select(t => (t.Status, t.Message)).ToList());
        return made with
        {
            SlotName = c.Text(slot.Settings.Name, 120), // the version isn't known: this one may have been installed since
            Tests = run.Tests.Take(MaxTests).Select(t => new EvidenceTest(c.Text(t.Name, 200), t.Status, t.DurationMs) { Message = c.Text(t.Message), Flaky = t.Flaky }).ToList()
        };
    }

    private static EvidenceReport With(SuiteResult r, Cleaner c, EvidenceReport made, ProgramSlot slot, List<(string Status, string? Message)> judged) => made with
    {
        SlotName = c.Text(slot.Settings.Name, 120), OpenVpVersion = Version, Detailed = r.Tests.Any(t => t.Evidence != null),
        Tests = r.Tests.Zip(judged).Take(MaxTests).Select(p => Test(p.First, p.Second.Status, p.Second.Message, c)).ToList(), TestsLeftOut = Math.Max(0, r.Tests.Count - MaxTests),
        CleanUp = r.TeardownEvidence is { Steps.Count: > 0 } e ? Seen(new EvidenceTest("Clean-up", TestStatus.Pass, e.Steps.Sum(s => s.DurationMs)), e, c, false) : null,
        CleanUpFailures = (r.TeardownFailures ?? []).Select(f => c.Text($"{(f.Test == null ? "After all tests" : $"After “{f.Test}”")}, step {f.Failure.Index}: {f.Failure.Message}")).Take(50).ToList()
    };

    private static EvidenceTest Test(TestResult t, string status, string? message, Cleaner c)
    {
        var made = new EvidenceTest(c.Text(t.Name, 200), status, t.DurationMs)
        {
            Message = c.Text(message), Flaky = t.Flaky, Earlier = (t.FailedAttempts ?? []).Select(f => c.Text(f.Message)).ToList(), Notes = t.Notes.Take(100).Select(n => c.Text(n)).ToList(),
            Log = t.Log.Select(l => c.Text(l, 500)).ToList(), Exceptions = t.Exceptions.Select(e => c.Text(e)).ToList()
        };
        return t.Evidence is { } e ? Seen(made, e, c, t.Status == TestStatus.Aborted) : made;
    }

    private static EvidenceTest Seen(EvidenceTest t, TestEvidence e, Cleaner c, bool aborted) => t with
    {
        Steps = e.Steps.Select((s, i) => Step(s, c, aborted && i == e.Steps.Count - 1)).ToList(), StepsLeftOut = e.StepsLeftOut,
        Changes = e.Changes.Select(x => new EvidenceChange(x.Time, c.Text(x.Signal, 200), SecretWords.IsName(x.Signal) && x.Value is not bool ? SecretWords.Hidden : c.Text(Show(x.Value), 200))).ToList(),
        Pictures = e.Pictures.Select(p => new EvidencePicture(c.Text(p.Caption, 200), p.Image)).ToList()
    };

    private static EvidenceStep Step(StepRecord s, Cleaner c, bool aborted)
    {
        var secret = s.Kind.Length > 0 && SecretWords.IsName(TestStepArgs.ValueText(s.Json.GetProperty(s.Kind)));
        string? Value(object? v) => v == null ? null : secret && v is not bool ? SecretWords.Hidden : c.Text(Show(v), 500);
        return new EvidenceStep(s.Phase, s.Index, c.Text(StepWords.Of(s.Kind, s.Json), 400), aborted ? TestStatus.Aborted : s.Status, s.DurationMs)
        {
            Place = c.Text(s.Place, 200), Expected = Value(s.Expected), Received = Value(s.Actual), ReplyMs = s.ReplyMs,
            Message = s.Message == null ? null : secret && s.Actual is not (null or bool) ? "Not as expected. The values are hidden because the name says they are secret." : c.Text(s.Message)
        };
    }

    private static string Show(object? v) => v switch { null => "nothing", bool b => b ? "on" : "off", string s => s.Length == 0 ? "(empty)" : s, IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };

    private sealed class Cleaner(IEnumerable<string> secrets)
    {
        private readonly string[] _secrets = secrets.ToArray();
        public string Text(string? s, int max = 1000) => SecretWords.Clean(s, _secrets, max);
    }

    // ------------------------------------------------------------------ the file

    /// <summary>The report as one HTML file, with times in this zone.</summary>
    public string ToHtml(TimeZoneInfo zone, int maxBytes = HtmlReport.DefaultMaxBytes)
    {
        var place = string.IsNullOrWhiteSpace(SlotName) ? $"Slot {Slot}" : $"{SlotName} (slot {Slot})";
        var (word, tone) = Verdict switch { Passed => ("Passed", ReportTone.Good), Failed => ("Failed", ReportTone.Bad), _ => ("Not tested to the end", ReportTone.Unsure) };
        var h = new HtmlReport($"Test report: {Name}", $"{place} · {HtmlReport.When(Started, zone)}", maxBytes);
        h.Verdict(tone, word, Reason);
        h.Facts(("Room", place), ("Program", Program), ("Program file", ProgramFile), ("Program file SHA-256", ProgramSha256), ("OpenVP version", OpenVpVersion),
            ("Started", HtmlReport.When(Started, zone)), ("Finished", $"{HtmlReport.When(Finished, zone)} ({HtmlReport.Duration(Math.Max(0, (long)(Finished - Started).TotalMilliseconds))})"),
            ("Run by", string.IsNullOrWhiteSpace(Who) ? "unknown" : Who), ("What ran", Kind switch { Check => "A saved room check", Replay => "A recording, played again", _ => "A test suite" }),
            ("Tests", $"{PassedCount} passed, {FailedCount} failed{(SkippedCount > 0 ? $", {SkippedCount} not tested" : "")}"), ("Report number", Id));
        if (CleanUpFailures.Count > 0) { h.Note("The room may not have been put back to normal: these clean-up steps failed.", ReportTone.Bad); foreach (var f in CleanUpFailures) h.Text(f); }
        if (!Detailed) h.Note("Only the results of this run were kept, not its steps.");
        if (Tests.Count > 0)
        {
            h.Heading("Results").Table(["Test", "Result", "Time", "What happened"], Tests.Select(t => (IReadOnlyList<ReportCell>)
                [t.Name, Badge(t.Status, t.Flaky), HtmlReport.Duration(t.DurationMs), t.Flaky ? "Passed only on a second try." : t.Message]));
            if (TestsLeftOut > 0) h.Note($"{TestsLeftOut} more tests ran and aren't in this report.");
        }
        var replies = Tests.SelectMany(t => t.Steps.Where(s => s.ReplyMs != null).Select(s => (Test: t.Name, Step: s))).ToList();
        if (replies.Count > 0)
            h.Heading("Reply times").Table(["Test", "Reply", "Received", "Time after the command"], replies.Select(r => (IReadOnlyList<ReportCell>)[r.Test, r.Step.Text, new(r.Step.Received, Mono: true), HtmlReport.Duration(r.Step.ReplyMs!.Value)]));
        // What failed comes first: it is what a reader looks for, and what must be in the file if not everything fits.
        foreach (var (title, some) in new[] { ("What didn't pass", Tests.Where(t => t.Status != TestStatus.Pass && Worth(t))), ("What passed", Tests.Where(t => t.Status == TestStatus.Pass && Worth(t))) })
        {
            var list = some.ToList();
            if (list.Count > 0) h.Heading(title);
            foreach (var t in list) Write(h, t, zone);
        }
        if (CleanUp != null) { h.Heading("Clean-up after the tests"); Body(h, CleanUp, zone); }
        h.SignOff($"I have read this report of “{Name}” in {place}, run on {HtmlReport.When(Started, zone)}. Its result is: {word.ToLowerInvariant()}.", "Tested by", "Accepted by");
        return h.Build();
    }

    private static bool Worth(EvidenceTest t) => t.Steps.Count + t.Log.Count + t.Exceptions.Count + t.Notes.Count + t.Pictures.Count + t.Earlier.Count > 0;

    private static void Write(HtmlReport h, EvidenceTest t, TimeZoneInfo zone)
    {
        var b = Badge(t.Status, t.Flaky);
        h.Heading(t.Name, 3, b.Text, b.Badge ?? ReportTone.Plain);
        if (t.Status != TestStatus.Pass) h.Text(t.Message);
        for (var i = 0; i < t.Earlier.Count; i++) h.Note($"Try {i + 1} failed: {t.Earlier[i]}");
        Body(h, t, zone);
    }

    private static void Body(HtmlReport h, EvidenceTest t, TimeZoneInfo zone)
    {
        if (t.Steps.Count > 0)
            h.Table(["Step", "What was done", "Expected", "Received", "Result", "Time"], t.Steps.Select(s => (IReadOnlyList<ReportCell>)
            [
                (s.Phase switch { "setup" => "Setup ", "teardown" => "Clean-up ", _ => "" }) + s.Index, new(s.Text, s.Message ?? s.Place), new(s.Expected, Mono: true),
                new(s.Received, s.ReplyMs is { } ms ? $"{HtmlReport.Duration(ms)} after the command" : null, Mono: true), Badge(s.Status, false), HtmlReport.Duration(s.DurationMs)
            ]));
        if (t.StepsLeftOut > 0) h.Note($"{t.StepsLeftOut} more steps ran and aren't listed.");
        foreach (var n in t.Notes) h.Text("Note: " + n);
        foreach (var p in t.Pictures) h.Picture(p.Image, p.Caption);
        h.Lines("Errors the program threw", t.Exceptions);
        h.Lines(t.Status == TestStatus.Pass ? "Warnings and errors in the log" : "The log during the test (last lines)", t.Log);
        h.Lines("Signals that changed before it stopped (last ones)", t.Changes.Select(x => $"{TimeZoneInfo.ConvertTime(x.Time, zone):HH:mm:ss.fff}  {x.Signal} = {x.Value}"));
    }

    private static ReportCell Badge(string status, bool flaky) => status switch
    {
        TestStatus.Pass => new(flaky ? "Passed, second try" : "Passed", Badge: flaky ? ReportTone.Unsure : ReportTone.Good),
        TestStatus.Fail => new("Failed", Badge: ReportTone.Bad),
        TestStatus.Error => new("Couldn't run", Badge: ReportTone.Bad),
        TestStatus.Aborted => new("Stopped", Badge: ReportTone.Unsure),
        _ => new("Not tested", Badge: ReportTone.Plain)
    };
}

/// <summary>A suite's step in words: "Press “Power On”".</summary>
public static class StepWords
{
    public static string Of(string kind, JsonElement step)
    {
        string? Get(string key) => step.ValueKind == JsonValueKind.Object && step.TryGetProperty(key, out var v) ? TestStepArgs.ValueText(v) ?? v.GetRawText() : null;
        if (kind.Length == 0) return Get("name") ?? "A step OpenVP doesn't know";
        var main = Get(kind) ?? "";
        // The value given to a control with a secret name is taken out of the text later, with every other place it is in; a short one only here.
        var value = SecretWords.IsName(main) && Get("value") is { } v && v is not ("true" or "false") ? SecretWords.Hidden : Get("value") switch { "true" => "on", "false" => "off", var x => x };
        var page = Get("page") is { } p ? $" on page “{p}”" : "";
        var words = kind switch
        {
            "press" or "pressPanel" => $"Press “{main}”{page}",
            "set" or "setPanel" => $"Set “{main}”{page} to {value}",
            "wait" => $"Wait {(long.TryParse(main, out var ms) ? HtmlReport.Duration(ms) : main)}",
            "expect" => $"“{main}” becomes {value}",
            "expectPanel" => $"“{main}”{page} shows what it should",
            "expectPanelPage" => $"The page “{main}” shows",
            "expectLog" => $"The log says “{main}”",
            "expectNoExceptions" => "The program had no errors",
            "expectTrue" => $"This holds: {main}",
            "expectSteady" => $"The program stays steady for {main} ms",
            "panelLink" => $"The panel at IP ID {main} {(Get("online") == "false" ? "drops off" : "connects")}",
            "expectPortTx" => $"The program sends the command on {main}",
            "expectPortRx" => $"The reply arrives on {main}{(Get("maxReplyMs") is { } max ? $" within {max} ms" : "")}{(Get("real") == "true" ? ", from the real device" : "")}",
            "sendPortRx" => $"Give the program a made-up reply on {main}: {Get("text")}",
            "restart" => "Restart the program",
            "replay" => $"Play the recording “{main}” again and compare",
            "capture" => $"Remember what “{main}” is",
            "snapshotState" => $"Remember the program's state as “{main}”",
            "restoreState" => $"Put the program back to the state “{main}”",
            "injectFault" => $"Break {main} on purpose{(Get("kind") is { } k ? $" ({k})" : "")}",
            "clearFaults" => "End the faults made on purpose",
            "setClock" => "Change the program's clock",
            "advanceClock" => $"Move the program's clock forward: {main}",
            ScreenshotStep.KindName => $"Take a picture: {main}",
            _ => $"{kind}: {main}"
        };
        return Get("name") is { Length: > 0 } name ? $"{name} ({words})" : words;
    }
}

/// <summary>The SHA-256 of a program file, so a report says which program it is about. Kept while the file stays the same.</summary>
public static class ProgramHash
{
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, string Hash)> Known = new(StringComparer.Ordinal);

    /// <summary>In lower case, or null when there is no such file or it can't be read. Reads the whole file: not for a slot's thread.</summary>
    public static string? Of(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists) return null;
            if (Known.TryGetValue(f.FullName, out var k) && k.Length == f.Length && k.Written == f.LastWriteTimeUtc) return k.Hash;
            using var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
            if (Known.Count > 200) Known.Clear();
            Known[f.FullName] = (f.Length, f.LastWriteTimeUtc, hash);
            return hash;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
