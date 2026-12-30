using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>How far "Check now" is, or how it ended, in words for anyone.</summary>
/// <param name="Stage"><c>failed</c> (what failed last time runs again), <c>whole</c> (the whole check runs) or <c>done</c>.</param>
/// <param name="Text">One or two sentences.</param>
/// <param name="Status">When done: green, amber (couldn't be checked) or red. Before that: how what failed last time did, or null.</param>
public sealed record RecheckState(int Slot, string Stage, string Text, string? Status, DateTimeOffset Time)
{
    public const string Failed = "failed", Whole = "whole", Done = "done";
}

/// <summary>
/// "Check now" for someone who has just fixed something: runs again only the tests that failed last time, says how they did, and then runs the whole check,
/// which is the only result that counts. When the first part can't be done (locked, someone in the room, stopped) nothing more is run.
/// The caller sees to the permissions and that one runs at a time per slot. Keeps the last outcome of each slot in memory for a while.
/// </summary>
public sealed class RoomRecheck(RoomCheckService checks, RoomModels? rooms = null, Func<DateTimeOffset>? clock = null)
{
    /// <summary>How long an outcome is shown.</summary>
    public static readonly TimeSpan Shown = TimeSpan.FromMinutes(10);
    private const int MaxNamed = 3;

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<int, RecheckState> _last = new();

    public RecheckState? State(int slot)
    {
        lock (_last) return _last.TryGetValue(slot, out var s) && (s.Stage != RecheckState.Done || _clock() - s.Time < Shown) ? s : null;
    }

    /// <summary>The tests of the check that failed when it last tested the room. Empty when it passed, never ran, or was changed since.</summary>
    public static IReadOnlyList<RoomCheckTest> FailedBefore(RoomCheckHealth h, RoomCheck check) =>
        h.LastTested is { Status: RoomHealth.Red } run && run.Started >= check.SuiteChanged ? run.Tests.Where(Bad).ToList() : [];

    private static bool Bad(RoomCheckTest t) => t.Status is TestStatus.Fail or TestStatus.Error;

    public async Task<RecheckState> RunAsync(int slot, IReadOnlyList<RoomCheck> list, string trigger, string who, Principal? by, CancellationToken cancel = default)
    {
        try { return await Go(slot, list, trigger, who, by, cancel).ConfigureAwait(false); }
        catch (Exception e)
        {
            Say(slot, RecheckState.Done, "The check couldn't be finished.", RoomHealth.Amber);
            if (e is OperationCanceledException or KeyNotFoundException) return State(slot)!; // a check deleted meanwhile, for one
            throw;
        }
    }

    private async Task<RecheckState> Go(int slot, IReadOnlyList<RoomCheck> list, string trigger, string who, Principal? by, CancellationToken cancel)
    {
        RoomCheckRequest Ask(RoomCheck c, IReadOnlyList<string>? only) => new(slot, c.Id, Trigger: trigger, Who: who, By: by, OnlyTests: only);
        var health = checks.Health(slot).Checks;
        var first = new List<(RoomCheck Check, List<string> Tests)>();
        foreach (var c in list)
        {
            var failed = health.FirstOrDefault(h => h.Kind == RoomCheckRun.Suite && h.CheckId == c.Id) is { } h ? FailedBefore(h, c).Select(t => t.Name).ToList() : [];
            // When nothing else is in the check, the whole check is the same thing: don't press everything twice.
            if (failed.Count > 0 && failed.Count < CountTests(c)) first.Add((c, failed));
        }

        var still = new List<string>();
        var again = false;
        if (first.Count > 0)
        {
            Say(slot, RecheckState.Failed, "Checking again what failed last time.", null);
            foreach (var (c, tests) in first)
            {
                var run = await checks.RunAsync(Ask(c, tests), cancel).ConfigureAwait(false);
                if (run.Status == RoomHealth.Amber) return Say(slot, RecheckState.Done, $"It couldn't be checked: {RoomStatusWords.CouldNot(run.Reason, slot)}. Nothing else was run.", RoomHealth.Amber);
                if (run.Status == RoomHealth.Red) still.AddRange(Words(slot, run));
            }
            again = still.Count == 0;
            Say(slot, RecheckState.Whole, again ? "What failed last time works now. The whole check is running." : $"Still wrong: {Join(still)}. The whole check is running.", again ? RoomHealth.Green : RoomHealth.Red);
        }
        else Say(slot, RecheckState.Whole, "The whole check is running.", null);

        var red = new List<string>();
        var amber = new List<string>();
        foreach (var c in list)
        {
            if (cancel.IsCancellationRequested) { amber.Add("the check was stopped"); break; }
            if (checks.Store.Get(slot, c.Id) == null) continue; // deleted meanwhile
            var run = await checks.RunAsync(Ask(c, null), cancel).ConfigureAwait(false);
            if (run.Status == RoomHealth.Red) red.AddRange(Words(slot, run));
            else if (run.Status == RoomHealth.Amber) amber.Add(RoomStatusWords.CouldNot(run.Reason, slot));
        }
        if (red.Count > 0) return Say(slot, RecheckState.Done, $"{(again ? "What failed last time worked, but the whole check found" : first.Count > 0 ? "Still not right" : "The check found a problem")}: {Join(red)}.", RoomHealth.Red);
        if (amber.Count > 0) return Say(slot, RecheckState.Done, $"{(again ? "What failed last time works now, but the whole check couldn't be finished" : "It couldn't be checked")}: {Join(amber)}.", RoomHealth.Amber);
        return Say(slot, RecheckState.Done, still.Count > 0 ? $"The whole check passed, but a moment before it failed: {Join(still)}. It may come and go." : "The whole check passed.", RoomHealth.Green);
    }

    /// <summary>How many tests a run of the check has; 0 when its suite can't be read, which the run then says itself.</summary>
    private static int CountTests(RoomCheck c)
    {
        try { return RoomCheckStore.SuiteOf(c).Tests.Count; }
        catch (ArgumentException) { return 0; }
    }

    private List<string> Words(int slot, RoomCheckRun run)
    {
        var model = rooms?.Get(slot);
        var said = run.Tests.Where(Bad).Select(t => RoomStatusWords.Failed(t, model)).ToList();
        if (run.Reason.StartsWith(RoomCheckService.NotBackToNormal, StringComparison.Ordinal)) said.Insert(0, "the room may have been left on after the check");
        return said.Count > 0 ? said : ["the check ran out of time before it was finished"];
    }

    private static string Join(IEnumerable<string> said)
    {
        var all = said.Distinct().ToList();
        return string.Join("; ", all.Take(MaxNamed)) + (all.Count > MaxNamed ? $"; and {all.Count - MaxNamed} more" : "");
    }

    private RecheckState Say(int slot, string stage, string text, string? status)
    {
        var s = new RecheckState(slot, stage, text, status, _clock());
        lock (_last) _last[slot] = s;
        return s;
    }
}
