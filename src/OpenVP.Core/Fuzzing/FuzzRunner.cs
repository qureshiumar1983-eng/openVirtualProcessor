using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Fuzzing;

public sealed record FuzzOptions
{
    public const int MaxActions = 10_000, MaxSecondsLimit = 3600;

    /// <summary>The same seed on the same program gives the same actions. Null: a new one.</summary>
    public int? Seed { get; init; }
    public int Actions { get; init; } = 200;
    /// <summary>What must hold, one <see cref="FuzzRule"/> a line. Exceptions, stops, oscillation and backlog are always looked for.</summary>
    public IReadOnlyList<string>? Rules { get; init; }
    /// <summary>Only these controls; see <see cref="TestSurface.Of"/>.</summary>
    public IReadOnlyList<string>? Controls { get; init; }
    public IReadOnlyList<string>? Exclude { get; init; }
    /// <summary>Only these <see cref="ActionKind"/>s.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }
    /// <summary>The date and time the program sees at the start. Null: now. Give it with the seed to repeat a run of a program that looks at the clock.</summary>
    public DateTime? StartAt { get; init; }
    /// <summary>The whole run ends after this much real time.</summary>
    public int MaxSeconds { get; init; } = 300;
    /// <summary>Look for a shorter way to the same failure.</summary>
    public bool Shrink { get; init; } = true;
    public FuzzLimits? Limits { get; init; }

    /// <exception cref="ArgumentException">A value is out of range or can't be read.</exception>
    public FuzzOptions Validated()
    {
        if (Actions is < 1 or > MaxActions) throw new ArgumentException($"actions is a number from 1 to {MaxActions}.");
        if (MaxSeconds is < 5 or > MaxSecondsLimit) throw new ArgumentException($"maxSeconds is a number from 5 to {MaxSecondsLimit}.");
        if (Controls?.Count > 500 || Exclude?.Count > 500) throw new ArgumentException("At most 500 names in controls and exclude.");
        foreach (var k in Kinds ?? []) if (!ActionKind.All.Contains(k)) throw new ArgumentException($"\"{k}\" isn't a kind of action. Kinds: {string.Join(", ", ActionKind.All)}.");
        if (StartAt is { Year: < 2000 or > 2099 }) throw new ArgumentException("startAt is a date from 2000 to 2099.");
        var l = Limits ?? new();
        if (l.Changes is < 3 or > 100_000 || l.PerBurst is < 2 or > 100_000 || l.WindowMs is < 10 or > 600_000 || l.BacklogSeconds is < 1 or > 600) throw new ArgumentException("A limit is out of range.");
        FuzzRule.ParseAll(Rules);
        return this with { Seed = Seed ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue), Limits = l };
    }
}

public static class FuzzStatus
{
    /// <summary>running; passed (nothing broke); failed (something did: that is what it is for); stopped (by a person, the room or time); error (couldn't run).</summary>
    public const string Running = "running", Passed = "passed", Failed = "failed", Stopped = "stopped", Error = "error";
}

/// <summary>A run and what came of it. Written by one thread; readers see each property whole.</summary>
public sealed class FuzzRun
{
    public string Id { get; init; } = "";
    public int Slot { get; init; }
    public string? Program { get; set; }
    public string Who { get; init; } = "";
    public FuzzOptions Options { get; init; } = new();
    public DateTimeOffset Started { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? Ended { get; set; }
    public string Status { get; set; } = FuzzStatus.Running;
    /// <summary>What it is doing, or how it ended, in a sentence.</summary>
    public string Message { get; set; } = "Starting";
    public DateTime? StartAt { get; set; }
    /// <summary>See <see cref="TestSurface.Fingerprint"/>.</summary>
    public string? Fingerprint { get; set; }
    public int ControlCount { get; set; }
    public int ActionsDone { get; set; }
    /// <summary>How much of the program's time went by.</summary>
    public long ProgramMs { get; set; }
    public FuzzViolation? Violation { get; set; }
    /// <summary>The action after which it broke, counted from 1; 0: while the program started.</summary>
    public int? FailedAt { get; set; }
    /// <summary>It broke again, the same way, when the same actions were done again.</summary>
    public bool? Repeatable { get; set; }
    /// <summary>The shortest way to the failure that was found.</summary>
    public IReadOnlyList<TestAction>? Steps { get; set; }
    public int Replays { get; set; }
    /// <summary>The failure as a test suite.</summary>
    public string? Suite { get; set; }
    /// <summary>The suite was run once and failed at its last step, as it should while the fault is there.</summary>
    public bool? SuiteFails { get; set; }
    public List<string> Notes { get; set; } = new();

    [JsonIgnore] public bool Over => Status != FuzzStatus.Running;
}

/// <summary>
/// Random testing of one slot: does seeded random actions, checks the rules after each, and when one breaks finds a short sequence that breaks it again and
/// writes it as a test suite. Blocks until it is over; the slot is as it was before (its program restarted) when it returns.
/// </summary>
public static class FuzzRunner
{
    private const int MaxReplays = 120;
    /// <summary>What the program gets to start up before the first action, on its own clock.</summary>
    public const int WarmUpMs = 2000;

    public static void Run(ProgramSlot slot, FuzzRun run, SlotSafetyOptions safety, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(TimeSpan.FromSeconds(run.Options.MaxSeconds));
        run.Program = slot.Runtime?.ProgramName;
        var (status, message) = (FuzzStatus.Error, "");
        void End(string s, string m) => (status, message) = (s, m);
        try
        {
            using var held = IsolatedSlot.Open(slot, safety, run.Options.StartAt);
            run.StartAt = held.StartAt;
            new Session(held, run, time.Token).Go();
            if (run.Violation == null) End(FuzzStatus.Passed, $"Nothing broke in {run.ActionsDone} actions.");
            foreach (var b in held.Fence.Blocked) Note(run, $"The program tried to reach {b}. It was kept away from it, so what it does with an answer wasn't tested.");
        }
        catch (OperationCanceledException e)
        {
            var why = cancel.IsCancellationRequested ? "Someone stopped it." : time.IsCancellationRequested ? $"The time was up ({run.Options.MaxSeconds} s)." : e.Message;
            if (run.Violation == null) End(FuzzStatus.Stopped, $"{why} Nothing had broken in {run.ActionsDone} actions.");
            else Note(run, $"{why} The way to the failure may not be the shortest.");
        }
        catch (Exception e) when (e is SlotNotSafeException or ArgumentException) { End(FuzzStatus.Error, e.Message); }
        catch (Exception e) { End(FuzzStatus.Error, "It couldn't go on: " + (e is AggregateException { InnerException: { } i } ? i : e).Message); }
        if (run.Violation is { } v) End(FuzzStatus.Failed, v.Message);
        run.Ended = run.Started + sw.Elapsed;
        run.Message = message;
        run.Status = status; // last: whoever sees it over sees the rest too
    }

    private static void Note(FuzzRun run, string n) { if (run.Notes.Count < 30 && !run.Notes.Contains(n)) run.Notes = [.. run.Notes, n]; }

    private sealed class Session(IsolatedSlot held, FuzzRun run, CancellationToken cancel)
    {
        private readonly IReadOnlyList<FuzzRule> _rules = FuzzRule.ParseAll(run.Options.Rules);
        private TestSurface _surface = null!;

        public void Go()
        {
            var o = run.Options;
            var profile = o.Kinds is { Count: > 0 } kinds ? new ActionProfile { Weights = ActionProfile.Random.Where(w => kinds.Contains(w.Key)).ToDictionary() } : new();
            List<TestAction> actions = [];
            var (found, at) = Play(() =>
            {
                held.RequireSimulators();
                _surface = TestSurface.Of(held.Slot, o.Controls, o.Exclude);
                run.ControlCount = _surface.Controls.Count;
                run.Fingerprint = _surface.Fingerprint;
                foreach (var n in _surface.Notes) Note(run, n);
                actions = new ActionGenerator(_surface, o.Seed!.Value, profile).Take(o.Actions).ToList();
                return actions;
            }, first: true);
            if (found == null) return;
            run.FailedAt = at;
            run.Steps = actions.Take(at).ToList();
            run.Violation = found;
            run.Message = "Something broke. Doing the same again";
            var steps = run.Steps;
            FuzzViolation? Again(IReadOnlyList<TestAction> list) { run.Replays++; return Play(() => list).Found is { } f && f.Key == found.Key ? f : null; }
            run.Repeatable = Again(steps) != null;
            if (run.Repeatable == false)
            {
                Note(run, "It didn't break again when the same was done once more: it depends on timing, so there is no short way to it. The actions up to the failure are kept.");
                return;
            }
            if (o.Shrink && steps.Count > 0)
            {
                var most = MaxReplays - run.Replays;
                var tries = 0;
                try
                {
                    Shrinker.Shrink(steps, list =>
                    {
                        run.Message = $"Something broke. Looking for a shorter way to it ({++tries} of at most {most} tries, {run.Steps!.Count} steps left)";
                        if (Again(list) is not { } v) return false;
                        (run.Steps, run.Violation) = (list, v);
                        return true;
                    }, most, Simpler);
                }
                catch (OperationCanceledException)
                {
                    run.Suite = FuzzSuite.Write(run, Panels().ToList());
                    throw;
                }
            }
            WriteSuite();
        }

        /// <summary>Starts the program afresh and plays the actions. Returns what broke and after how many of them.</summary>
        private (FuzzViolation? Found, int At) Play(Func<IReadOnlyList<TestAction>> actions, bool first = false)
        {
            cancel.ThrowIfCancellationRequested();
            RuleChecker? heard = null;
            try
            {
                held.Reset(() => heard = new RuleChecker(held.Slot, _rules, run.Options.Limits));
                return Play(heard!, actions, first);
            }
            finally { heard?.Dispose(); }
        }

        private (FuzzViolation? Found, int At) Play(RuleChecker checker, Func<IReadOnlyList<TestAction>> actions, bool first)
        {
            var player = new ActionPlayer(held.Slot, checker, run.Options.Limits, held.Interrupted);
            foreach (var d in Panels()) TestPanel.Set(held.Slot, d, true);
            var began = held.Slot.Clock.NowMs();
            if (player.Play(new(ActionKind.Wait, AfterMs: WarmUpMs)) is { } early) { if (first) held.RequireSimulators(); return (early, 0); }
            var list = actions();
            checker.StartJudging();
            if (checker.Observe() is { } start) return (start, 0);
            if (first) run.Message = "Trying things";
            try
            {
                for (var i = 0; i < list.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var v = player.Play(list[i]);
                    if (first) { run.ActionsDone = i + 1; run.ProgramMs = (long)(held.Slot.Clock.NowMs() - began); }
                    if (v != null) return (v, i + 1);
                }
                // What the last action started may still have to come true, or come to rest.
                var due = _rules.Select(r => r.WithinMs).Append(2000).Max();
                if (player.Wait(due + 1) is { } late) return (late, list.Count);
                return (null, list.Count);
            }
            finally { foreach (var n in player.Notes) Note(run, n); }
        }

        private IEnumerable<uint> Panels() => held.Slot.Devices.Where(d => d.Type != "EISC" && !d.UsesComponents).Select(d => d.IpId).Order().ToList();

        private static IEnumerable<TestAction> Simpler(TestAction a)
        {
            if (a.AfterMs > 0) yield return a with { AfterMs = 0 };
            if (a.AfterMs > 100) yield return a with { AfterMs = 100 };
            if (a.HoldMs > 100) yield return a with { HoldMs = 100 };
            if (a.Kind == ActionKind.Level && a.Value is not ("0" or "65535")) { yield return a with { Value = "0" }; yield return a with { Value = "65535" }; }
            if (a.Kind == ActionKind.Text && a.Value is { Length: > 1 }) { yield return a with { Value = "" }; yield return a with { Value = "a" }; }
        }

        private void WriteSuite()
        {
            run.Suite = FuzzSuite.Write(run, Panels().ToList());
            run.Message = "Something broke. Checking the test suite made from it";
            cancel.ThrowIfCancellationRequested();
            try
            {
                var suite = TestSuite.Parse(run.Suite);
                var r = held.Lend(() => TestSuiteRunner.RunAsync(suite, held.Slot, new TestRunOptions { Restart = held.RestartForSuite, AllowFiles = false, TeardownPermissionsChecked = true, Timeout = TimeSpan.FromMinutes(2) }, cancel).GetAwaiter().GetResult());
                var t = r.Tests.FirstOrDefault();
                run.SuiteFails = t is { Status: TestStatus.Fail, Failure: { Phase: "test" } f } && f.Index == suite.Tests[0].Steps.Count;
                if (run.SuiteFails == false) Note(run, "The test suite made from it didn't fail in the same place when it was run once: a suite does each step in real time. Use the seed to repeat it.");
            }
            catch (TestSuiteFormatException e) { run.Suite = null; Note(run, "No test suite could be made from it: " + e.Message); }
        }
    }
}

/// <summary>A failure as a test suite: the program fresh, the actions, and a last step that fails as long as the fault is there.</summary>
public static class FuzzSuite
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(FuzzRun run, IReadOnlyList<uint> panels)
    {
        var v = run.Violation!;
        var steps = new List<Dictionary<string, object?>>();
        void Pass(int ms) { if (ms > 0) steps.Add(Step("advanceClock", ms, ("settleMs", 20))); }
        var actions = run.Steps ?? [];
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            // The last wait goes on just until the rule was broken.
            var after = i == actions.Count - 1 ? v.AfterMs : a.AfterMs;
            switch (a.Kind)
            {
                case ActionKind.Press:
                    steps.Add(Step("set", a.Target, ("value", true), ("settleMs", 20)));
                    if (i == actions.Count - 1 && v.WhileHeld) break; // it broke before the button was let go; the teardown does that
                    Pass(a.HoldMs);
                    steps.Add(Step("set", a.Target, ("value", false), ("settleMs", 20)));
                    break;
                case ActionKind.Level: steps.Add(Step("set", a.Target, ("value", int.Parse(a.Value!, System.Globalization.CultureInfo.InvariantCulture)), ("settleMs", 20))); break;
                case ActionKind.Text: steps.Add(Step("set", a.Target, ("value", a.Value), ("settleMs", 20))); break;
                case ActionKind.Reply:
                case ActionKind.BadReply: steps.Add(Step("sendPortRx", a.Target, ("text", a.Value), ("settleMs", 20))); break;
                case ActionKind.Link: steps.Add(Step("panelLink", a.Target, ("online", a.Value == "online"))); break;
                case ActionKind.Fault when a.Value == "clear": steps.Add(Step("clearFaults", a.Target)); break;
                case ActionKind.Fault:
                    var f = ActionPlayer.FaultOf(a);
                    var s = Step("injectFault", a.Target, ("kind", f.Kind));
                    if (f.DelayMs > 0) s["delayMs"] = f.DelayMs;
                    if (f.Seed is { } seed) { s["percent"] = f.Percent; s["seed"] = seed; }
                    if (f.Mode.Length > 0) s["mode"] = f.Mode;
                    steps.Add(s);
                    break;
            }
            Pass(after);
        }
        if (actions.Count == 0) Pass(Math.Max(0, v.AfterMs - FuzzRunner.WarmUpMs));
        steps.Add(v.Kind switch
        {
            "rule" => Step("expectTrue", v.Holds, ("timeoutMs", 0)),
            "exception" => Step("expectNoExceptions", true),
            _ => Step("expectSteady", 1500)
        });
        var links = panels.Select(p => $"{p:X2}").ToList();
        var start = run.StartAt ?? run.Started.LocalDateTime;
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["name"] = $"Random test {run.Options.Seed}",
            ["description"] = $"Found by random testing with seed {run.Options.Seed} on {run.Started:yyyy-MM-dd}: {v.Message}",
            ["setup"] = new List<object> { Step("setClock", "date", ("dateTime", start.ToString("yyyy-MM-dd'T'HH:mm:ss"))), Step("restart", true) }
                .Concat(links.Select(l => Step("panelLink", l, ("online", true)))).Append(Step("advanceClock", FuzzRunner.WarmUpMs, ("settleMs", 50))),
            ["tests"] = new[] { new Dictionary<string, object?> { ["name"] = Name(v), ["steps"] = steps } },
            ["teardown"] = (v.WhileHeld ? [Step("set", actions[^1].Target, ("value", false))] : new List<object>()).Append(Step("clearFaults", "all")).Concat(links.Select(l => Step("panelLink", l, ("online", false)))).Append(Step("setClock", "reset"))
        }, Json);
    }

    private static string Name(FuzzViolation v) => v.Kind switch
    {
        "rule" => v.Key["rule ".Length..], "exception" => "No exceptions", "stopped" => "Keeps running", "oscillation" => "Comes to rest", _ => "Gets through its work"
    };

    private static Dictionary<string, object?> Step(string kind, object? value, params (string Name, object? Value)[] options)
    {
        var s = new Dictionary<string, object?> { [kind] = value };
        foreach (var (n, v) in options) s[n] = v;
        return s;
    }
}
