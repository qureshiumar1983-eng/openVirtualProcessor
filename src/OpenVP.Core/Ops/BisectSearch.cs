namespace OpenVP.Core.Ops;

public enum BisectOutcome { Pass, Fail, Unknown }

/// <summary>One go at one version.</summary>
/// <param name="Why">What failed, or why the version couldn't be tried.</param>
/// <param name="Failing">What failed, by name: the search follows what fails in the newest version, not another failure.</param>
public sealed record BisectTrial(BisectOutcome Outcome, string? Why = null, IReadOnlyList<string>? Failing = null);

/// <summary>What the goes at one version add up to.</summary>
/// <param name="Passes">How many passed, and <paramref name="Fails"/> how many failed. Both above zero: the result is flaky.</param>
public sealed record BisectVerdict(BisectOutcome Outcome, int Passes, int Fails, string? Why)
{
    public bool Flaky => Passes > 0 && Fails > 0;
}

/// <summary>How a search ended.</summary>
public enum BisectEnd { Found, NewestPasses, NewestUnknown, OldestFails, NothingToCompare }

/// <param name="LastPass">The index of the version before the step, when <see cref="BisectEnd.Found"/>.</param>
/// <param name="FirstFail">The index of the version it first fails in.</param>
/// <param name="Doubts">Why the answer isn't certain, in sentences. Empty: it is.</param>
public sealed record BisectAnswer(BisectEnd End, int LastPass, int FirstFail, IReadOnlyList<string> Doubts);

/// <summary>
/// A binary search for the step where something started to fail, in versions numbered from the oldest (0) to the newest. The newest has to fail and the oldest that can be
/// tried has to pass. A failure is tried again, and the version just before the step is too, so that one lucky or unlucky go doesn't decide. A version that can't be tried is
/// passed over; when that leaves more than one possible step, the answer says so.
/// </summary>
/// <param name="tries">At most this many goes per version (odd); more than half of them decide.</param>
public sealed class BisectSearch(int count, int tries, Func<int, CancellationToken, Task<BisectTrial>> trial)
{
    private readonly Dictionary<int, BisectVerdict> _verdicts = new();
    private readonly HashSet<string> _failing = new(StringComparer.Ordinal); // in the newest version
    private int Need => tries / 2 + 1;

    /// <summary>Raised after every go, with what is known of that version so far.</summary>
    public event Action<int, BisectVerdict>? Judged;

    public async Task<BisectAnswer> RunAsync(CancellationToken cancel = default)
    {
        if (count < 2) return new(BisectEnd.NothingToCompare, -1, -1, []);
        int lo = 0, hi = count - 1;
        switch ((await Judge(hi, false, cancel).ConfigureAwait(false)).Outcome)
        {
            case BisectOutcome.Pass: return new(BisectEnd.NewestPasses, -1, -1, []);
            case BisectOutcome.Unknown: return new(BisectEnd.NewestUnknown, -1, -1, []);
        }
        while (lo < hi && (await Judge(lo, false, cancel).ConfigureAwait(false)).Outcome == BisectOutcome.Unknown) lo++;
        if (lo == hi) return new(BisectEnd.NothingToCompare, -1, hi, []);
        if (_verdicts[lo].Outcome == BisectOutcome.Fail) return new(BisectEnd.OldestFails, -1, lo, []);

        while (true)
        {
            while (Middle(lo, hi) is { } mid)
                switch ((await Judge(mid, false, cancel).ConfigureAwait(false)).Outcome)
                {
                    case BisectOutcome.Pass: lo = mid; break;
                    case BisectOutcome.Fail: hi = mid; break;
                }
            // Everything rests on this one passing: make sure. If it doesn't after all, go on below it.
            if ((await Judge(lo, true, cancel).ConfigureAwait(false)).Outcome == BisectOutcome.Pass) break;
            hi = lo;
            lo = _verdicts.Where(v => v.Key < hi && v.Value.Outcome == BisectOutcome.Pass).Select(v => v.Key).DefaultIfEmpty(-1).Max();
            if (lo < 0) return new(BisectEnd.OldestFails, -1, hi, []);
        }

        var doubts = new List<string>();
        if (hi - lo > 1) doubts.Add(hi - lo == 2 ? "The version between them couldn't be tried, so it may have started there." : $"The {hi - lo - 1} versions between them couldn't be tried, so it may have started in one of those.");
        foreach (var (i, name) in new[] { (lo, "The last version that passes"), (hi, "The first version that fails") })
            if (_verdicts[i] is { Flaky: true } v) doubts.Add($"{name} didn't always give the same result: it passed {v.Passes} and failed {v.Fails} of {v.Passes + v.Fails} times.");
        if (tries == 1) doubts.Add("Each version was tried only once.");
        return new(BisectEnd.Found, lo, hi, doubts);
    }

    /// <summary>The version nearest the middle that hasn't been tried, or null.</summary>
    private int? Middle(int lo, int hi) =>
        Enumerable.Range(lo + 1, hi - lo - 1).Where(i => !_verdicts.ContainsKey(i)).OrderBy(i => Math.Abs(2 * i - lo - hi)).Select(i => (int?)i).FirstOrDefault();

    /// <param name="sure">A pass has to be seen as often as a failure, not just once.</param>
    private async Task<BisectVerdict> Judge(int i, bool sure, CancellationToken cancel)
    {
        var v = _verdicts.GetValueOrDefault(i) ?? new(BisectOutcome.Unknown, 0, 0, null);
        while (v.Fails < Need && v.Passes < (sure || v.Fails > 0 ? Need : 1))
        {
            cancel.ThrowIfCancellationRequested();
            var t = await trial(i, cancel).ConfigureAwait(false);
            if (t.Outcome == BisectOutcome.Unknown)
            {
                // Known from an earlier go? Then that stands.
                if (v.Passes + v.Fails == 0) v = v with { Why = t.Why };
                Save(v);
                break;
            }
            var fails = t.Outcome == BisectOutcome.Fail;
            if (fails && i == count - 1) _failing.UnionWith(t.Failing ?? []);
            else if (fails && _failing.Count > 0 && t.Failing is { } f && !f.Any(_failing.Contains))
            {
                fails = false;
                t = t with { Why = $"Something else fails here: {t.Why}" };
            }
            v = fails ? v with { Fails = v.Fails + 1, Why = t.Why } : v with { Passes = v.Passes + 1, Why = v.Why ?? t.Why };
            Save(v);
        }
        return v;

        void Save(BisectVerdict x)
        {
            v = x with { Outcome = x.Passes + x.Fails == 0 ? BisectOutcome.Unknown : x.Fails > x.Passes ? BisectOutcome.Fail : BisectOutcome.Pass };
            _verdicts[i] = v;
            Judged?.Invoke(i, v);
        }
    }
}
