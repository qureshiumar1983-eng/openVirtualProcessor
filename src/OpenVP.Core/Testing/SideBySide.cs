using OpenVP.Core.Reports;

namespace OpenVP.Core.Testing;

/// <summary>A program version to compare: what to call it, its id (null for the one that is loaded) and its files, the program first.</summary>
public sealed record SideProgram(string Label, string? Version, IReadOnlyList<(string Name, byte[] Data)> Files);

public sealed record SideBySideRequest(int Slot, string Name, SideProgram A, SideProgram B, CompareInputs Inputs)
{
    public const int DefaultTimeoutSeconds = 300, MaxTimeoutSeconds = 1800;
    public CompareOptions Options { get; init; } = new();
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;
    public string Who { get; init; } = "";
}

/// <param name="Passed">Whether the suite or recording passed there; null when it didn't get that far.</param>
public sealed record SideState(string Label, string? Version, bool? Passed = null, string? Failure = null, int Events = 0, string? Problem = null);

/// <summary>A comparison that is going on, or the last one.</summary>
/// <param name="State"><c>running</c>, <c>same</c>, <c>different</c>, <c>none</c> (one of the two couldn't be tried) or <c>stopped</c>.</param>
public sealed record SideBySideRun(string Id, int Slot, string Kind, string Name, string Who, DateTimeOffset Started, DateTimeOffset? Finished, string State, string Headline,
    SideState A, SideState B, CompareOptions Options, SideComparison? Result) : IThrowawayRun
{
    public const string Running = "running", Same = "same", Different = "different", None = "none", Stopped = "stopped";
    public SideDifference? First => Result?.First;
}

/// <summary>
/// Runs two versions of a program at the same time in two throwaway processors, gives both the same inputs, and says what they did differently (docs/side-by-side.md).
/// The slot goes on undisturbed.
/// </summary>
public sealed class SideBySide : IDisposable
{
    private readonly Processor _processor;
    private readonly ThrowawayOptions _options;
    private readonly RecordingStore? _recordings;
    private readonly Func<DateTimeOffset> _clock;

    public SideBySide(Processor processor, ThrowawayOptions options, RecordingStore? recordings = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _options = options; _recordings = recordings; _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public ThrowawayJobs<SideBySideRun> Jobs { get; } = new();

    /// <exception cref="ArgumentException">Something is wrong with the request.</exception>
    /// <exception cref="InvalidOperationException">Something else is running.</exception>
    public SideBySideRun Start(SideBySideRequest r)
    {
        if (!_processor.IsValidSlot(r.Slot)) throw new ArgumentException("There's no such slot.");
        if ((r.Inputs.Suite == null) == (r.Inputs.Recording == null)) throw new ArgumentException("Give a test suite or a recording, one of the two.");
        if (r.TimeoutSeconds is < 1 or > SideBySideRequest.MaxTimeoutSeconds) throw new ArgumentException($"The run can take 1 to {SideBySideRequest.MaxTimeoutSeconds} seconds.");
        r.Options.Validate();
        return Jobs.Start(new SideBySideRun(Guid.NewGuid().ToString("N")[..10], r.Slot, r.Inputs.Suite != null ? "suite" : "recording", r.Name, r.Who, _clock(), null, SideBySideRun.Running,
            "Running both programs.", new SideState(r.A.Label, r.A.Version), new SideState(r.B.Label, r.B.Version), r.Options, null), job => RunAsync(job, r));
    }

    private async Task<SideBySideRun> RunAsync(ThrowawayJobs<SideBySideRun>.Job job, SideBySideRequest r)
    {
        var run = job.Run;
        SideBySideRun End(string state, string headline) => run with { State = state, Headline = headline, Finished = _clock() };
        try
        {
            using var bench = new ThrowawayBench(_processor.Slot(r.Slot), _options, _recordings);
            var (a, b) = await CaptureAsync(new ThrowawaySource(bench, r.A.Label, r.A.Files, r.Inputs.Suite), new ThrowawaySource(bench, r.B.Label, r.B.Files, r.Inputs.Suite), r.Inputs, r.Options, TimeSpan.FromSeconds(r.TimeoutSeconds), job.Cancel).ConfigureAwait(false);
            run = run with { A = Side(run.A, a), B = Side(run.B, b) };
            if (a.Capture == null || b.Capture == null)
            {
                var bad = a.Problem != null ? run.A : run.B;
                return End(SideBySideRun.None, $"{bad.Label} couldn't be tried: {bad.Problem}");
            }
            var c = SideBySideCompare.Compare(a.Capture, b.Capture, r.Options);
            run = run with { Result = c };
            return End(c.Total == 0 ? SideBySideRun.Same : SideBySideRun.Different, Headline(run, c));
        }
        catch (OperationCanceledException) when (job.Cancel.IsCancellationRequested) { return End(SideBySideRun.Stopped, job.StoppedBy is { } who ? $"Stopped by {who}." : "Stopped."); }
        catch (Exception e) { return End(SideBySideRun.Stopped, e is ThrowawayException ? e.Message : $"The comparison failed: {e.Message}"); }
    }

    private static SideState Side(SideState s, (RunCapture? Capture, string? Problem) x) =>
        s with { Passed = x.Capture?.Passed, Failure = x.Capture?.Failure is { } f ? SecretWords.Clean(f, x.Capture.Secrets, 400) : null, Events = x.Capture?.Events.Count ?? 0, Problem = x.Problem };

    private static string Headline(SideBySideRun run, SideComparison c)
    {
        var what = run.Kind == "suite" ? "suite" : "recording";
        var verdict = run.A.Passed == run.B.Passed ? "" : $" The {what} passes only in {(run.A.Passed == true ? "A" : "B")}.";
        return (c.Total == 0 ? $"No difference: both did the same with this {what}." : $"{c.Total} difference{(c.Total == 1 ? "" : "s")}. The first: {c.First!.Text}") + verdict;
    }

    /// <summary>
    /// Gets both sources ready, gives them the inputs at the same time and returns what each did, or why it couldn't be tried. What a source is doesn't matter here
    /// (<see cref="ICompareSource"/>).
    /// </summary>
    /// <exception cref="ThrowawayStuckException">One can't be stopped.</exception>
    public static async Task<((RunCapture? Capture, string? Problem) A, (RunCapture? Capture, string? Problem) B)> CaptureAsync(ICompareSource a, ICompareSource b, CompareInputs inputs, CompareOptions options,
        TimeSpan limit, CancellationToken cancel)
    {
        async Task<(ICompareSession? Session, string? Problem)> Open(ICompareSource s)
        {
            try { return (await s.OpenAsync(cancel).ConfigureAwait(false), null); }
            catch (ThrowawayException e) when (e is not ThrowawayStuckException) { return (null, SecretWords.Clean(e.Message, [], 400)); }
        }
        async Task<(RunCapture?, string?)> Run(ICompareSession s)
        {
            // Longer than the tolerance: what one does within it after the last input must have been waited for in the other.
            try { return (await s.RunAsync(inputs, limit, TimeSpan.FromMilliseconds(options.ToleranceMs + 500), cancel).ConfigureAwait(false), null); }
            catch (ThrowawayException e) when (e is not ThrowawayStuckException) { return (null, SecretWords.Clean(e.Message, [], 400)); }
        }
        var opening = new[] { Open(a), Open(b) };
        try
        {
            await Task.WhenAll(opening).ConfigureAwait(false);
            var (oa, ob) = (opening[0].Result, opening[1].Result);
            if (oa.Session == null || ob.Session == null) return ((null, oa.Problem), (null, ob.Problem));
            var runs = new[] { Run(oa.Session), Run(ob.Session) };
            await Task.WhenAll(runs).ConfigureAwait(false);
            return (runs[0].Result, runs[1].Result);
        }
        finally
        {
            ThrowawayStuckException? stuck = null;
            foreach (var o in opening)
                if (o is { IsCompletedSuccessfully: true, Result.Session: { } s })
                    try { await s.DisposeAsync().ConfigureAwait(false); } catch (ThrowawayStuckException e) { stuck = e; }
            if (stuck != null) throw stuck;
        }
    }

    public void Dispose() => Jobs.Dispose();
}
