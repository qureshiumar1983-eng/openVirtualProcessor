using OpenVP.Core.Reports;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>What to look for: a test suite or a recording, one of the two, that the newest version fails.</summary>
public sealed record BisectRequest(int Slot, string Name)
{
    public const int DefaultTries = 3, MaxTries = 5, DefaultTimeoutSeconds = 300, MaxTimeoutSeconds = 1800;

    public TestSuite? Suite { get; init; }
    public Recording? Recording { get; init; }
    /// <summary>Play the recording with its long pauses shortened.</summary>
    public bool Fast { get; init; }
    /// <summary>The oldest and the newest version to look at; null for the oldest and newest kept.</summary>
    public string? From { get; init; }
    public string? To { get; init; }
    /// <summary>1, 3 or 5 goes at a version at most.</summary>
    public int Tries { get; init; } = DefaultTries;
    /// <summary>One go at one version is given up after this long.</summary>
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;
    public string Who { get; init; } = "";
}

/// <summary>A version in the search, the oldest first.</summary>
/// <param name="Result">Null when it wasn't tried, else <c>passes</c>, <c>fails</c> or <c>unknown</c> (it couldn't be tried).</param>
/// <param name="Why">What failed, or why it couldn't be tried.</param>
public sealed record BisectVersion(string Id, string Name, string File, DateTimeOffset FirstLoaded, string? Note, string? Result = null, int Passes = 0, int Fails = 0, string? Why = null)
{
    public bool Flaky => Passes > 0 && Fails > 0;
}

/// <summary>A search that is going on, or the last one.</summary>
/// <param name="State"><c>running</c>, <c>found</c>, <c>none</c> (it ran, but there is no step to name) or <c>stopped</c>.</param>
/// <param name="Headline">The answer, or what is being done, in one sentence.</param>
/// <param name="Certain">Found, and nothing speaks against it; <paramref name="Doubts"/> says what does.</param>
/// <param name="LastPass">The id of the last version that passes, and <paramref name="FirstFail"/> of the first that fails: compare these two.</param>
public sealed record BisectRun(string Id, int Slot, string Kind, string Name, string Who, DateTimeOffset Started, DateTimeOffset? Finished, string State, string Headline, bool Certain,
    IReadOnlyList<string> Doubts, string? LastPass, string? FirstFail, IReadOnlyList<BisectVersion> Versions)
{
    public const string Running = "running", Found = "found", None = "none", Stopped = "stopped";
}

/// <summary>
/// Finds the program version a test suite or recording first fails in (docs/version-bisect.md), by trying the slot's kept versions in throwaway processors
/// (<see cref="ThrowawayBench"/>). The slot itself goes on undisturbed. One search at a time, only ever started by somebody; the last result of each slot is kept in memory.
/// </summary>
public sealed class VersionBisect : IDisposable
{
    private sealed class Active(BisectRun run) { public volatile BisectRun Run = run; public readonly CancellationTokenSource Cts = new(); public Task Task = Task.CompletedTask; public volatile string? StoppedBy; }

    private readonly Processor _processor;
    private readonly ProgramVersions _versions;
    private readonly RecordingStore? _recordings;
    private readonly ThrowawayOptions _options;
    private readonly TimeSpan _limit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<int, Active> _runs = new();
    private bool _disposed;

    /// <summary>A search ended, however it went. Raised on its own thread.</summary>
    public event Action<BisectRun>? Finished;

    /// <param name="limit">The most time a whole search may take (default two hours).</param>
    public VersionBisect(Processor processor, ProgramVersions versions, ThrowawayOptions options, RecordingStore? recordings = null, TimeSpan? limit = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _versions = versions; _options = options; _recordings = recordings;
        _limit = limit ?? TimeSpan.FromHours(2);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The search going on in a slot, or the last one since OpenVP started, or null.</summary>
    public BisectRun? Get(int slot) { lock (_gate) return _runs.GetValueOrDefault(slot)?.Run; }

    /// <summary>Starts a search and returns at once.</summary>
    /// <exception cref="ArgumentException">Something is wrong with the request, or there are fewer than two versions.</exception>
    /// <exception cref="InvalidOperationException">Another search is running.</exception>
    public BisectRun Start(BisectRequest r)
    {
        if (!_processor.IsValidSlot(r.Slot)) throw new ArgumentException("There's no such slot.");
        if ((r.Suite == null) == (r.Recording == null)) throw new ArgumentException("Give a test suite or a recording, one of the two.");
        if (r.Tries is not (1 or 3 or 5)) throw new ArgumentException("A version can be tried 1, 3 or 5 times.");
        if (r.TimeoutSeconds is < 1 or > BisectRequest.MaxTimeoutSeconds) throw new ArgumentException($"One try can take 1 to {BisectRequest.MaxTimeoutSeconds} seconds.");
        // In the order they were first loaded: an old version that was loaded again is still an old version.
        var all = _versions.List(r.Slot).Where(v => _versions.FolderOf(r.Slot, v.Id) != null).OrderBy(v => v.FirstLoaded).ThenBy(v => v.LoadedAt).ToList();
        int At(string? id, int otherwise) => id == null ? otherwise : all.FindIndex(v => v.Id == id) is var i and >= 0 ? i : throw new ArgumentException("There's no such version, or its files are gone.");
        int from = At(r.From, 0), to = At(r.To, all.Count - 1);
        if (all.Count < 2) throw new ArgumentException("This slot has fewer than two program versions to compare.");
        if (from >= to) throw new ArgumentException("The version to start from has to be older than the one that fails.");
        var list = all.GetRange(from, to - from + 1).Select(v => new BisectVersion(v.Id, v.Name, v.File, v.FirstLoaded, v.Note)).ToList();
        Active a;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_runs.Values.Any(x => x.Run.Finished == null)) throw new InvalidOperationException("Another search is running on this OpenVP. Try again when it is done.");
            a = new Active(new BisectRun(Guid.NewGuid().ToString("N")[..10], r.Slot, r.Suite != null ? "suite" : "recording", r.Name, r.Who, _clock(), null, BisectRun.Running, "Starting…", false, [], null, null, list));
            _runs[r.Slot] = a;
            var started = a.Run;
            a.Task = Task.Run(() => RunAsync(a, r));
            return started;
        }
    }

    /// <summary>Stops the search in a slot at once. False when there is none.</summary>
    public bool Stop(int slot, string who)
    {
        lock (_gate)
        {
            if (_runs.GetValueOrDefault(slot) is not { Run.Finished: null } a) return false;
            a.StoppedBy ??= who;
            _ = a.Cts.CancelAsync();
            return true;
        }
    }

    /// <summary>Waits for the search in a slot to end, for at most this long.</summary>
    public async Task WaitAsync(int slot, TimeSpan max, CancellationToken cancel = default)
    {
        Task? t;
        lock (_gate) t = _runs.GetValueOrDefault(slot)?.Task;
        if (t != null) try { await t.WaitAsync(max, cancel).ConfigureAwait(false); } catch (TimeoutException) { }
    }

    private async Task RunAsync(Active a, BisectRequest r)
    {
        BisectRun end;
        try
        {
            a.Cts.CancelAfter(_limit);
            using var bench = new ThrowawayBench(_processor.Slot(r.Slot), _options, _recordings);
            var search = new BisectSearch(a.Run.Versions.Count, r.Tries, async (i, cancel) =>
            {
                var v = a.Run.Versions[i];
                a.Run = a.Run with { Headline = $"Trying {Label(v)}, {(v.Passes + v.Fails == 0 ? "" : "again, ")}version {i + 1} of {a.Run.Versions.Count}." };
                return await TryAsync(bench, r, v.Id, cancel).ConfigureAwait(false);
            });
            search.Judged += (i, v) =>
            {
                var list = a.Run.Versions.ToList();
                list[i] = list[i] with { Result = v.Outcome switch { BisectOutcome.Pass => "passes", BisectOutcome.Fail => "fails", _ => "unknown" }, Passes = v.Passes, Fails = v.Fails, Why = v.Why };
                a.Run = a.Run with { Versions = list };
            };
            var answer = await search.RunAsync(a.Cts.Token).ConfigureAwait(false);
            end = Answer(a.Run, answer); // a.Run as it is now, with every result
        }
        catch (OperationCanceledException) when (a.Cts.IsCancellationRequested)
        {
            end = a.Run with { State = BisectRun.Stopped, Headline = (a.StoppedBy is { } who ? $"Stopped by {who}." : $"Stopped: it took longer than {_limit.TotalMinutes:0} minutes.") + SoFar(a.Run) };
        }
        catch (Exception e)
        {
            end = a.Run with { State = BisectRun.Stopped, Headline = (e is ThrowawayException ? e.Message : $"The search failed: {e.Message}") + SoFar(a.Run) };
        }
        a.Run = end with { Finished = _clock() };
        try { Finished?.Invoke(a.Run); } catch (Exception) { /* a listener's trouble */ }
    }

    private async Task<BisectTrial> TryAsync(ThrowawayBench bench, BisectRequest r, string version, CancellationToken cancel)
    {
        if (_versions.ReadFiles(r.Slot, version) is not { } files) return new(BisectOutcome.Unknown, "Its files are gone.");
        ThrowawayProcessor p;
        try { p = await bench.LoadAsync(files, cancel, suite: r.Suite).ConfigureAwait(false); }
        catch (ThrowawayException e) when (e is not ThrowawayStuckException) { return new(BisectOutcome.Unknown, SecretWords.Clean(e.Message, [], 400)); }
        await using (p.ConfigureAwait(false))
        {
            var limit = TimeSpan.FromSeconds(r.TimeoutSeconds);
            var result = r.Suite != null ? OfSuite(await p.RunSuiteAsync(r.Suite, limit, cancel: cancel).ConfigureAwait(false), limit) : await OfRecording(p, r, limit, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested(); // a run that was cut off says nothing
            return p.Incomplete is { } no ? new(BisectOutcome.Unknown, no) : result;
        }
    }

    private static BisectTrial OfSuite(SuiteResult s, TimeSpan limit)
    {
        string Clean(string? t) => SecretWords.Clean(t, s.Secrets, 400);
        if (s.Outcome == "PASSED") return new(BisectOutcome.Pass);
        if (s.Error != null) return new(BisectOutcome.Unknown, Clean(s.Error));
        if (s.DurationMs >= limit.TotalMilliseconds) return new(BisectOutcome.Unknown, $"It took longer than {limit.TotalSeconds:0} seconds.");
        var bad = s.Tests.Where(t => t.Status is TestStatus.Fail or TestStatus.Error).ToList();
        if (bad.Count == 0) return new(BisectOutcome.Fail, Clean($"Putting things back failed: {s.TeardownFailures?.FirstOrDefault()?.Failure.Message}"), ["\0teardown"]);
        return new(BisectOutcome.Fail, Clean($"“{bad[0].Name}”: {bad[0].Failure?.Message}") + (bad.Count > 1 ? $" And {bad.Count - 1} more." : ""), bad.Select(t => t.Name).ToList());
    }

    private static async Task<BisectTrial> OfRecording(ThrowawayProcessor p, BisectRequest r, TimeSpan limit, CancellationToken cancel)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(limit);
        try
        {
            var report = await p.ReplayAsync(r.Recording!, new ReplayOptions { Fast = r.Fast }, cts.Token).ConfigureAwait(false);
            return report.Passed ? new(BisectOutcome.Pass) : new(BisectOutcome.Fail, SecretWords.Clean(report.Differences.FirstOrDefault(d => d.Severity == "fail")?.Message, [], 400));
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return new(BisectOutcome.Unknown, $"It took longer than {limit.TotalSeconds:0} seconds."); }
    }

    // ------------------------------------------------------------------ in words

    private static string Label(BisectVersion v) => $"{v.Name} ({v.Id[..7]})";

    private static BisectRun Answer(BisectRun run, BisectAnswer a)
    {
        var v = run.Versions;
        var what = run.Kind == "suite" ? "the test suite" : "the recording";
        BisectRun None(string text) => run with { State = BisectRun.None, Headline = text };
        return a.End switch
        {
            BisectEnd.Found => run with
            {
                State = BisectRun.Found, Certain = a.Doubts.Count == 0, Doubts = a.Doubts, LastPass = v[a.LastPass].Id, FirstFail = v[a.FirstFail].Id,
                Headline = $"{(a.Doubts.Count == 0 ? "It first fails" : "It probably first fails")} in {Label(v[a.FirstFail])}. {Label(v[a.LastPass])} still passes."
            },
            BisectEnd.NewestPasses => None($"{Capital(what)} doesn't fail in the newest version here, {Label(v[^1])}. It was tried without the room's devices, so the fault may be in a device, a connection or something the room had been through, not in the program."),
            BisectEnd.NewestUnknown => None($"The newest version, {Label(v[^1])}, couldn't be tried: {v[^1].Why}"),
            BisectEnd.OldestFails => None($"{Capital(what)} already fails in {Label(v[a.FirstFail])}, the oldest version that could be tried. It broke before that, never worked, or needs the room's devices, which aren't here. If a later version did work, start from that one."),
            _ => None("No version but the newest could be tried, so there is nothing to compare it with.")
        };
    }

    private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    private static string SoFar(BisectRun run)
    {
        var v = run.Versions;
        var fail = v.FirstOrDefault(x => x.Result == "fails");
        var pass = fail == null ? null : v.TakeWhile(x => x != fail).LastOrDefault(x => x.Result == "passes");
        return fail == null || pass == null ? "" : $" So far: {Label(pass)} passes and {Label(fail)} fails.";
    }

    public void Dispose()
    {
        List<Active> all;
        lock (_gate) { if (_disposed) return; _disposed = true; all = _runs.Values.ToList(); }
        foreach (var a in all) a.Cts.Cancel();
        try { Task.WaitAll(all.Select(a => a.Task).ToArray(), TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }
}
