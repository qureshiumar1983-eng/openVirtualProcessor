using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>A scheduled check that waits because the room can't be tested now.</summary>
/// <param name="Reason">What is in the way, in a sentence.</param>
/// <param name="NextTry">When it looks again.</param>
/// <param name="Until">When its quiet window ends; after that it gives up.</param>
public sealed record RoomCheckWait(string Kind, string CheckId, string Name, string Reason, DateTimeOffset Since, DateTimeOffset NextTry, DateTimeOffset Until, string Who);

/// <summary>How a scheduled run stays out of people's way.</summary>
/// <param name="IdleMinutes">No panel may have been touched for this long.</param>
/// <param name="StopOnTouch">Stop when a person touches a panel; false when the suite's live block does that itself, or says not to.</param>
internal sealed record RoomCare(QuietWindow? Window, double IdleMinutes, bool StopOnTouch);

/// <summary>
/// Scheduled checks that do something in the room wait for it to be free: they run in their quiet window, once no panel was touched for a while and the room's own signal
/// doesn't say it is in use, and try again later in the window when something is in the way. Checks that only look don't wait, and neither does a person who asks.
/// </summary>
public sealed partial class RoomCheckService
{
    /// <summary>How long until the next try when something other than idle time is in the way, and after a run that a touch stopped.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(5);
    /// <summary>A check that is stopped by a touch this often leaves the room alone for the night.</summary>
    public const int MaxStarts = 3;
    private const string NotIdle = "The room isn't idle"; // RoomStatusWords knows this beginning

    private sealed class Waiting
    {
        public readonly CancellationTokenSource Cts = new();
        public readonly TaskCompletionSource Over = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile string? Cancelled;
        public RoomCheckWait? Info; // under _gate
    }

    private readonly Dictionary<(int Slot, string Kind, string Id), Waiting> _waiting = new(); // under _gate

    /// <summary>Says in a sentence that the room's own signal shows it is in use, or null. Only asked before a scheduled run that does something: the check itself may well turn the signal on.</summary>
    public Func<int, string?>? RoomInUse { get; set; }
    /// <summary>How long a slot's panels haven't been touched.</summary>
    public Func<ProgramSlot, TimeSpan> IdleFor { get; set; } = s => s.Touches.IdleFor;
    /// <summary>Waits; replaced in tests, together with the clock.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;
    /// <summary>The zone the quiet window's times are in.</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <summary>The quiet window and idle time that count for a check (null: for a replay): its own, else the general ones.</summary>
    public (QuietWindow? Window, int IdleMinutes) Manners(RoomCheck? check)
    {
        var s = Store.Settings;
        return (QuietWindow.Of(check?.Window ?? s.Window), check?.IdleMinutes ?? s.IdleMinutes);
    }

    /// <summary>The scheduled checks of a slot that wait for the room now.</summary>
    public IReadOnlyList<RoomCheckWait> WaitingIn(int slot)
    {
        lock (_gate) return _waiting.Where(w => w.Key.Slot == slot).Select(w => w.Value.Info).OfType<RoomCheckWait>().OrderBy(w => w.NextTry).ToList();
    }

    /// <summary>Tells the checks that wait in a slot not to; each is amber with this reason (a sentence). False when none waits.</summary>
    public bool CancelWaiting(int slot, string reason)
    {
        Waiting[] list;
        lock (_gate) list = _waiting.Where(w => w.Key.Slot == slot).Select(w => w.Value).ToArray();
        foreach (var w in list) GiveUp(w, $"The check was stopped while it waited for the room: {reason}");
        return list.Length > 0;
    }

    private static void GiveUp(Waiting w, string reason)
    {
        w.Cancelled ??= reason;
        try { _ = w.Cts.CancelAsync(); } catch (ObjectDisposedException) { } // it stopped waiting this instant
    }

    /// <summary>Null when the check only looks, or can't be read (its run then says why).</summary>
    private RoomCare? CareFor(RoomCheck? check)
    {
        LiveSettings? live = null;
        if (check != null)
        {
            try
            {
                var suite = RoomCheckStore.SuiteOf(check);
                if (QuietCheck.WhyNotQuiet(suite) == null) return null;
                live = suite.Live;
            }
            catch (ArgumentException) { return null; }
        }
        var (window, idle) = Manners(check);
        return new RoomCare(window, Math.Max(idle, live?.RequireIdleMinutes ?? 0), (window != null || idle > 0) && live == null);
    }

    /// <summary>Why the room should be left alone now, for a run that is to stay out of the way; else null.</summary>
    private string? InTheWay(RoomCare care, ProgramSlot slot)
    {
        if (RoomInUse?.Invoke(slot.Number) is { } used) return used;
        var idle = IdleFor(slot);
        if (idle >= TimeSpan.FromMinutes(care.IdleMinutes)) return null;
        static string Ago(TimeSpan t) => t.TotalMinutes < 2 ? $"{t.TotalSeconds:0} seconds" : $"{t.TotalMinutes:0} minutes";
        return $"{NotIdle}: {(slot.Touches.Last is { } last ? $"a panel was touched {Ago(idle)} ago ({last})" : $"OpenVP has only watched its panels for {Ago(idle)}")}, and the check waits for {care.IdleMinutes:0.##} idle minutes.";
    }

    private async Task<RoomCheckRun> RunWhenFreeAsync(RoomCheckRequest req, Func<bool>? wanted)
    {
        RoomCheck? Check() => req.CheckId == null ? null : Store.Get(req.Slot, req.CheckId);
        if (!_processor.IsValidSlot(req.Slot) || (req.CheckId != null && Check() == null) || CareFor(Check()) is not { } care) return await RunAsync(req);
        if (care.Window is not { } window) return await RunAsync(req with { Care = care });

        var slot = _processor.Slot(req.Slot);
        var since = _clock();
        var (start, end) = window.At(since, Zone);
        var run = NewRun(req, Check(), since);
        var key = (req.Slot, run.Kind, run.CheckId);
        var me = new Waiting();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_waiting.TryAdd(key, me)) throw new ScheduleSkippedException($"{Title(run)} is already waiting for the room in slot {req.Slot}.");
        }
        try
        {
            var why = $"Its quiet window ({window}) hasn't begun.";
            var next = start;
            for (var starts = 0; ;)
            {
                var now = _clock();
                if (now >= start)
                {
                    var check = Check();
                    if ((req.CheckId != null && check == null) || CareFor(check) is not { } c) return await RunAsync(req); // deleted, or it only looks now
                    req = req with { Care = c, Until = end };
                    if (now >= end) return Record(run, Outcome.CouldNot($"{why} Its quiet window ({window}) is over."));
                    var idleWait = TimeSpan.FromMinutes(c.IdleMinutes) - IdleFor(slot);
                    TimeSpan wait;
                    if (Running(req.Slot) is { } other) (why, wait) = ($"“{other.Name}” is running in slot {req.Slot}.", RetryEvery);
                    else if (WhyNot(req, slot, check) is { Passing: true } held) (why, wait) = (held.Why, held.Why.StartsWith(NotIdle, StringComparison.Ordinal) ? TimeSpan.Zero : RetryEvery);
                    else
                    {
                        var r = await RunAsync(req);
                        if (!r.Blocked || ++starts >= MaxStarts) return r;
                        (now, why, wait) = (_clock(), r.Reason, RetryEvery);
                        idleWait = TimeSpan.FromMinutes(c.IdleMinutes) - IdleFor(slot);
                        if (now + (idleWait > wait ? idleWait : wait) >= end) return r;
                    }
                    if (idleWait > wait) wait = idleWait + TimeSpan.FromSeconds(1);
                    next = now + (wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1));
                    if (next >= end) return Record(run, Outcome.CouldNot($"{why} No other try fits in its quiet window ({window})."));
                }
                lock (_gate) me.Info = new RoomCheckWait(run.Kind, run.CheckId, run.Name, why, since, next, end, run.Who);
                // In short waits, so a changed clock or a computer that slept is noticed.
                try { while (next - _clock() is var left && left > TimeSpan.Zero) await Delay(left < TimeSpan.FromMinutes(1) ? left : TimeSpan.FromMinutes(1), me.Cts.Token); }
                catch (OperationCanceledException) { }
                if (me.Cancelled is { } stopped) return Record(run, Outcome.CouldNot(stopped));
                if (wanted?.Invoke() == false) throw new ScheduleSkippedException($"The schedule was changed or switched off while “{run.Name}” waited for the room.");
                lock (_gate) me.Info = null;
            }
        }
        finally
        {
            lock (_gate) _waiting.Remove(key);
            me.Over.TrySetResult();
            me.Cts.Dispose();
        }
    }
}
