using System.Collections.Concurrent;
using System.Text;

namespace OpenVP.Core.Testing;

/// <summary>One small change to a program.</summary>
/// <param name="Kind">One of <see cref="Gate"/>, <see cref="Invert"/>, <see cref="Wire"/>, <see cref="Delay"/> and <see cref="Preset"/>.</param>
/// <param name="Symbol">The symbol's name, and <paramref name="Place"/> where it is, as the debugger names it.</param>
/// <param name="Change">What is changed, in words.</param>
/// <param name="Signals">The signals on the symbol, or the one on the wire.</param>
public sealed record Mutation(string Kind, string Symbol, string Place, string Change, IReadOnlyList<string> Signals)
{
    public const string Gate = "gate", Invert = "invert", Wire = "wire", Delay = "delay", Preset = "preset";
    /// <summary>The signals as a trace names them: when none changes while the suite runs, the suite doesn't get here.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Watch { get; init; } = [];
    /// <summary>What <see cref="IProgramMutator.Apply"/> needs.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public object? Edit { get; init; }
}

/// <summary>Finds and makes small changes in program files. The file formats belong to the loaders, so the server supplies it.</summary>
public interface IProgramMutator
{
    /// <summary>Why programs like this can't be changed, or null.</summary>
    string? Refuses(string file);
    /// <summary>Every change that can be made to the parts of the program that <paramref name="running"/>, loaded from these files, really runs.</summary>
    IReadOnlyList<Mutation> Find(IProgramRuntime running);
    /// <summary>The files with this one change. The ones given are left as they are.</summary>
    IReadOnlyList<(string Name, byte[] Data)> Apply(IReadOnlyList<(string Name, byte[] Data)> files, Mutation change);
}

public sealed record MutationRequest(int Slot, string Name, SideProgram Program, TestSuite Suite)
{
    public const int DefaultMax = 30, HighestMax = 300, DefaultMinutes = 15, HighestMinutes = 120;
    /// <summary>At most this many changes are tried, for at most this long.</summary>
    public int Max { get; init; } = DefaultMax;
    public int Minutes { get; init; } = DefaultMinutes;
    /// <summary>The same seed picks the same changes of the same program.</summary>
    public int Seed { get; init; } = 1;
    public string Who { get; init; } = "";
    /// <summary>Let the suite read files next to it (the command line).</summary>
    public bool AllowFiles { get; init; }
}

/// <param name="Result"><c>noticed</c>, <c>unnoticed</c>, <c>unknown</c> (it couldn't be tried), or null: not tried.</param>
/// <param name="By">The test that noticed.</param>
/// <param name="Reached">False when the suite never makes the signals here change, so it couldn't notice.</param>
public sealed record MutationOutcome(Mutation Change, string? Result = null, string? By = null, string? Why = null, bool? Reached = null)
{
    public const string Noticed = "noticed", Unnoticed = "unnoticed", Unknown = "unknown";
}

/// <summary>A run that is going on, or the last one.</summary>
/// <param name="State"><c>running</c>, <c>done</c>, <c>none</c> (nothing to try, or the suite doesn't pass as it is) or <c>stopped</c>.</param>
/// <param name="Possible">How many changes could be made; <paramref name="Changes"/> are the ones picked.</param>
/// <param name="Score">Percent of the changes tried that were noticed; null when none was tried.</param>
public sealed record MutationRun(string Id, int Slot, string Name, string Program, string? Version, string Who, DateTimeOffset Started, DateTimeOffset? Finished, string State, string Headline,
    int Seed, int Possible, IReadOnlyList<MutationOutcome> Changes, IReadOnlyList<string> Doubts) : IThrowawayRun
{
    public const string Running = "running", Done = "done", None = "none", Stopped = "stopped";
    public int Noticed => Changes.Count(c => c.Result == MutationOutcome.Noticed);
    public int Unnoticed => Changes.Count(c => c.Result == MutationOutcome.Unnoticed);
    public int Unknown => Changes.Count(c => c.Result == MutationOutcome.Unknown);
    public int? Score => Noticed + Unnoticed == 0 ? null : (int)Math.Floor(100.0 * Noticed / (Noticed + Unnoticed));

    /// <summary>The report as text.</summary>
    public string Text()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mutation test of “{Name}” on {Program}").AppendLine(Headline);
        foreach (var d in Doubts) sb.AppendLine($"Note: {d}");
        sb.AppendLine($"{Possible} changes possible, {Changes.Count} picked (seed {Seed}): {Noticed} noticed, {Unnoticed} not noticed, {Unknown} couldn't be tried.");
        void List(string title, string result, Func<MutationOutcome, string> more)
        {
            var l = Changes.Where(c => c.Result == result).ToList();
            if (l.Count == 0) return;
            sb.AppendLine().AppendLine(title);
            foreach (var c in l) sb.AppendLine($"  {c.Change.Symbol} ({c.Change.Place}): {c.Change.Change}{(c.Change.Signals.Count > 0 ? $" [{string.Join(", ", c.Change.Signals)}]" : "")}{more(c)}");
        }
        List("NOBODY NOTICED", MutationOutcome.Unnoticed, c => c.Reached == false ? " - the suite never gets here" : "");
        List("Noticed", MutationOutcome.Noticed, c => c.By == null ? "" : $" - by “{c.By}”");
        List("Couldn't be tried", MutationOutcome.Unknown, c => $" - {c.Why}");
        return sb.ToString();
    }
}

/// <summary>
/// Scores a test suite (docs/mutation-testing.md): makes one small change at a time in copies of a SIMPL Windows program, runs the suite on each in a throwaway processor, and
/// lists the changes that no test noticed. The slot is only read.
/// </summary>
public sealed class MutationTesting : IDisposable
{
    private readonly Processor _processor;
    private readonly ThrowawayOptions _options;
    private readonly IProgramMutator _mutator;
    private readonly RecordingStore? _recordings;
    private readonly Func<DateTimeOffset> _clock;

    public MutationTesting(Processor processor, ThrowawayOptions options, IProgramMutator mutator, RecordingStore? recordings = null, Func<DateTimeOffset>? clock = null)
    {
        _processor = processor; _options = options; _mutator = mutator; _recordings = recordings; _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public ThrowawayJobs<MutationRun> Jobs { get; } = new();

    /// <exception cref="ArgumentException">Something is wrong with the request, or it is a SIMPL# program.</exception>
    /// <exception cref="InvalidOperationException">Something else is running.</exception>
    public MutationRun Start(MutationRequest r)
    {
        if (!_processor.IsValidSlot(r.Slot)) throw new ArgumentException("There's no such slot.");
        if (r.Max is < 1 or > MutationRequest.HighestMax) throw new ArgumentException($"At most 1 to {MutationRequest.HighestMax} changes can be tried.");
        if (r.Minutes is < 1 or > MutationRequest.HighestMinutes) throw new ArgumentException($"The run can take 1 to {MutationRequest.HighestMinutes} minutes.");
        if (r.Program.Files.Count == 0) throw new ArgumentException("There's no program.");
        if (_mutator.Refuses(r.Program.Files[0].Name) is { } no) throw new ArgumentException(no);
        return Jobs.Start(new MutationRun(Guid.NewGuid().ToString("N")[..10], r.Slot, r.Name, r.Program.Label, r.Program.Version, r.Who, _clock(), null, MutationRun.Running,
            "Running the suite on the unchanged program.", r.Seed, 0, [], []), job => RunAsync(job, r));
    }

    /// <summary>Picks at most <paramref name="max"/>, in turn from every kind there is, always the same ones for the same seed.</summary>
    public static IReadOnlyList<Mutation> Pick(IReadOnlyList<Mutation> all, int max, int seed)
    {
        var random = new Random(seed);
        var kinds = all.GroupBy(m => m.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => { var a = g.ToArray(); random.Shuffle(a); return a; }).ToList();
        var picked = new List<Mutation>();
        for (var i = 0; picked.Count < max && kinds.Any(k => i < k.Length); i++)
            foreach (var k in kinds)
                if (i < k.Length && picked.Count < max) picked.Add(k[i]);
        return picked;
    }

    private sealed record Trial(SuiteResult? Suite, string? Problem)
    {
        public bool Passed => Suite?.Outcome == "PASSED";
    }

    private async Task<MutationRun> RunAsync(ThrowawayJobs<MutationRun>.Job job, MutationRequest r)
    {
        MutationRun End(string state, string headline) => job.Run with { State = state, Headline = headline, Finished = _clock() };
        void Doubt(string text) => job.Run = job.Run with { Doubts = [.. job.Run.Doubts, text] };
        using var time = CancellationTokenSource.CreateLinkedTokenSource(job.Cancel);
        time.CancelAfter(TimeSpan.FromMinutes(r.Minutes));
        try
        {
            using var bench = new ThrowawayBench(_processor.Slot(r.Slot), _options, _recordings);
            var files = r.Program.Files;
            var limit = TimeSpan.FromMinutes(r.Minutes);
            IReadOnlyList<Mutation> all = [];
            var changing = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            string? why = null;

            // The unchanged program, twice: a suite that doesn't always pass says nothing about a change.
            long took = 0;
            for (var i = 0; i < 2 && why == null; i++)
            {
                var first = i == 0;
                var t = await TryAsync(bench, r, files, limit, time.Token, p =>
                {
                    if (!first) return;
                    all = _mutator.Find(p.Slot.Runtime!);
                    p.Slot.Traced += e => changing.TryAdd(e.Signal, true);
                }).ConfigureAwait(false);
                took = Math.Max(took, t.Suite?.DurationMs ?? 0);
                if (t.Problem != null) why = $"The unchanged program couldn't be tried: {t.Problem}";
                else if (!t.Passed)
                    why = (first ? "The suite doesn't pass on the unchanged program" : "The suite passed on the unchanged program once and failed the next time") + $": {SuiteWords.Failure(t.Suite!).Why} The copy has the slot's simulators but no real devices. Make the suite pass there first.";
            }
            if (why != null) return End(MutationRun.None, why);
            if (all.Count == 0) return End(MutationRun.None, "There's nothing in this program that can be changed: no gate, wire, delay or preset that OpenVP runs.");

            job.Run = job.Run with { Possible = all.Count, Changes = Pick(all, r.Max, r.Seed).Select(m => new MutationOutcome(m)).ToList() };
            var each = TimeSpan.FromMilliseconds(took * 3 + 20_000);
            try
            {
                for (var i = 0; i < job.Run.Changes.Count; i++)
                {
                    var c = job.Run.Changes[i];
                    job.Run = job.Run with { Headline = $"Trying change {i + 1} of {job.Run.Changes.Count}: {c.Change.Symbol}, {c.Change.Change}." };
                    var t = await TryAsync(bench, r, _mutator.Apply(files, c.Change), each, time.Token).ConfigureAwait(false);
                    var o = t.Problem != null ? c with { Result = MutationOutcome.Unknown, Why = t.Problem }
                        : t.Passed ? c with { Result = MutationOutcome.Unnoticed, Reached = c.Change.Watch.Any(changing.ContainsKey) }
                        : c with { Result = MutationOutcome.Noticed, By = SuiteWords.Failure(t.Suite!).Test, Why = SuiteWords.Failure(t.Suite!).Why };
                    var list = job.Run.Changes.ToList();
                    list[i] = o;
                    job.Run = job.Run with { Changes = list };
                }
                // Noticing only counts when the suite would still have passed without the change.
                if (job.Run.Noticed > 0 && await TryAsync(bench, r, files, each, time.Token).ConfigureAwait(false) is { Problem: null, Passed: false } last)
                    Doubt($"The suite sometimes fails without any change ({SuiteWords.Failure(last.Suite!).Why}), so some changes may only seem noticed.");
            }
            catch (OperationCanceledException) when (time.IsCancellationRequested && !job.Cancel.IsCancellationRequested)
            {
                Doubt($"The time ran out after {job.Run.Changes.Count(c => c.Result != null)} of {job.Run.Changes.Count} changes.");
            }
            if (job.Run.Unknown > 0) Doubt($"{job.Run.Unknown} of the changes couldn't be tried and don't count.");
            return End(MutationRun.Done, Headline(job.Run));
        }
        catch (OperationCanceledException) when (time.IsCancellationRequested)
        {
            return End(MutationRun.Stopped, (job.StoppedBy is { } who ? $"Stopped by {who}." : job.Cancel.IsCancellationRequested ? "Stopped." : $"It took longer than {r.Minutes} minutes to run the suite on the unchanged program twice.") + SoFar(job.Run));
        }
        catch (Exception e) { return End(MutationRun.Stopped, (e is ThrowawayException ? e.Message : $"The run failed: {e.Message}") + SoFar(job.Run)); }
    }

    private static string SoFar(MutationRun run) => run.Score == null ? "" : " So far: " + Headline(run);

    private static string Headline(MutationRun run)
    {
        var tried = run.Noticed + run.Unnoticed;
        if (tried == 0) return "None of the changes could be tried.";
        return run.Unnoticed == 0 ? $"The suite noticed all {tried} changes." : $"The suite noticed {run.Noticed} of {tried} changes ({run.Score}%). Nobody noticed the other {run.Unnoticed}.";
    }

    private static async Task<Trial> TryAsync(ThrowawayBench bench, MutationRequest r, IReadOnlyList<(string Name, byte[] Data)> files, TimeSpan limit, CancellationToken cancel, Action<ThrowawayProcessor>? loaded = null)
    {
        ThrowawayProcessor p;
        try { p = await bench.LoadAsync(files, cancel, suite: r.Suite).ConfigureAwait(false); }
        catch (ThrowawayException e) when (e is not ThrowawayStuckException) { return new(null, Reports.SecretWords.Clean(e.Message, [], 400)); }
        await using (p.ConfigureAwait(false))
        {
            loaded?.Invoke(p);
            var s = await p.RunSuiteAsync(r.Suite, limit, r.AllowFiles, cancel: cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested(); // a run that was cut off says nothing
            return s.Error != null ? new(null, SuiteWords.Failure(s).Why) : p.Incomplete is { } no ? new(null, no) : new(s, null);
        }
    }

    public void Dispose() => Jobs.Dispose();
}
