using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Paperwork;

/// <summary>How a room was on one day at the time it had to be ready.</summary>
/// <param name="State"><c>ready</c>, <c>not</c> or <c>unknown</c>.</param>
public sealed record ReadyDay(DateOnly Date, string State, string Why)
{
    public const string Ready = "ready", Not = "not", Unknown = "unknown";
}

/// <summary>How an incident was fixed, as a person said.</summary>
/// <param name="How"><c>remote</c>, <c>onsite</c> or <c>self</c> (it came back by itself).</param>
public sealed record FixNote(string How, string Name, string? Note, string By, DateTimeOffset Time)
{
    public const string Remote = "remote", OnSite = "onsite", Self = "self";
    public static string Text(string? how) => how switch { Remote => "remotely", OnSite => "on site", Self => "by itself", _ => "nobody said" };
}

/// <summary>What is known of an end.</summary>
public enum EndKnown
{
    /// <summary>OpenVP saw it end.</summary>
    Seen,
    /// <summary>It was seen working then; it may have been fixed earlier.</summary>
    ByThen,
    /// <summary>Nothing says that it ever worked again, but nobody looks any more.</summary>
    No
}

/// <summary>One recorded problem.</summary>
/// <param name="StartSeen">False: it may have begun earlier.</param>
/// <param name="LastGood">For a check: when it last passed before.</param>
/// <param name="End">Null: it is still going on.</param>
internal sealed record ServiceProblem(string Key, string Text, DateTimeOffset Start, bool StartSeen, DateTimeOffset? End, EndKnown Ended, DateTimeOffset? LastGood = null);

/// <summary>A time in which at least one recorded problem was going on in a room.</summary>
/// <param name="Began">It began in the month of the report; the others went on from before and are in no number.</param>
/// <param name="Told">When the first message about it arrived somewhere, or somebody reported it.</param>
/// <param name="ToldHow">By what; or why it isn't known.</param>
public sealed record ServiceIncident(string Id, bool Began, DateTimeOffset Start, bool StartSeen, DateTimeOffset? LastGood, DateTimeOffset? End, EndKnown Ended, IReadOnlyList<string> What,
    DateTimeOffset? Told, string ToldHow, FixNote? Fix)
{
    /// <summary>From when it began until somebody was told. Null when one of the two isn't known.</summary>
    public TimeSpan? Detect => StartSeen && Told is { } t ? t > Start ? t - Start : TimeSpan.Zero : null;
    /// <summary>From when it began until it worked again, when OpenVP saw both.</summary>
    public TimeSpan? Fixed => StartSeen && Ended == EndKnown.Seen && End is { } e ? e - Start : null;
    /// <summary>From the first sign until it was seen working, when the exact time isn't known.</summary>
    public TimeSpan? Working => Fixed == null && Ended != EndKnown.No && End is { } e ? e - Start : null;
}

/// <summary>The middle and the longest of some times.</summary>
public sealed record ServiceTimes(int Known, TimeSpan? Median, TimeSpan? Longest)
{
    public static ServiceTimes Of(IEnumerable<TimeSpan?> all)
    {
        var l = all.OfType<TimeSpan>().Order().ToList();
        return l.Count == 0 ? new(0, null, null) : new(l.Count, l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2, l[^1]);
    }
}

/// <summary>The numbers of one room in one month. A null is something nobody knows.</summary>
/// <param name="Gaps">What the records don't cover.</param>
/// <param name="ShortStops">Interruptions under two minutes, which are no incidents.</param>
public sealed record ServiceRoom(int Slot, string Room, IReadOnlyList<ReadyDay> Days, IReadOnlyList<ServiceIncident> Incidents, int ShortStops, double RunningHours, double StoppedHours, double UnrecordedHours,
    int Green, int Amber, int Red, IReadOnlyList<string> Gaps)
{
    public int Ready => Days.Count(d => d.State == ReadyDay.Ready);
    public int Known => Days.Count(d => d.State != ReadyDay.Unknown);
    /// <summary>Null when fewer than half of the days are known: a bad day shows without a check and a good one doesn't, so the number would mislead.</summary>
    public int? ReadyPercent => Known == 0 || Known * 2 < Days.Count ? null : (int)Math.Floor(100.0 * Ready / Known);
    /// <summary>Null when less than an hour was recorded.</summary>
    public double? RunningPercent => RunningHours + StoppedHours < 1 ? null : Math.Floor(1000 * RunningHours / (RunningHours + StoppedHours)) / 10;
    public IEnumerable<ServiceIncident> Began => Incidents.Where(i => i.Began);
    public ServiceTimes Detect => ServiceTimes.Of(Began.Select(i => i.Detect));
    public ServiceTimes Fixed => ServiceTimes.Of(Began.Select(i => i.Fixed));
    public ServiceTimes Working => ServiceTimes.Of(Began.Select(i => i.Working));
}

/// <summary>What was recorded, for <see cref="ServiceMath.Room"/>. Everything may reach further than the month.</summary>
/// <param name="Running">Stretches of time in which the program ran (true) or didn't, in order; what isn't in it wasn't recorded. Null: no such record is kept.</param>
/// <param name="Runs">Of the room checks, oldest first.</param>
/// <param name="ChecksOn">The checks that exist and are on now.</param>
/// <param name="Device">A device's name, and whether it is still watched.</param>
/// <param name="Alerts">Null: no alerts are kept.</param>
/// <param name="AlertsSince">From when on every alert is kept; null: all.</param>
public sealed record ServiceInput(int Slot, string Room, DateTimeOffset From, DateTimeOffset To, DateTimeOffset Now, TimeZoneInfo Zone, TimeSpan ReadyAt, bool Weekdays,
    IReadOnlyList<(DateTimeOffset From, DateTimeOffset To, bool Up)>? Running, IReadOnlyList<RoomCheckRun> Runs, IReadOnlySet<string> ChecksOn, IReadOnlyList<WearFault> Faults, Func<string, (string Name, bool Watched)> Device,
    IReadOnlyList<AlertView>? Alerts, DateTimeOffset? AlertsSince, Func<string, bool> Reaches, IReadOnlyList<ProblemReport> Reports, IReadOnlyDictionary<string, FixNote> Fixes, IReadOnlyList<string> Gaps);

/// <summary>Works the numbers out of what was recorded (docs/paperwork.md says how). Nothing is estimated.</summary>
public static class ServiceMath
{
    public static readonly TimeSpan Short = TimeSpan.FromMinutes(2), CheckCounts = TimeSpan.FromHours(24);
    private static readonly HashSet<string> Telling = [AlertKinds.SlotFault, AlertKinds.SlotStuck, AlertKinds.CrashRestart, AlertKinds.CrashGiveUp, AlertKinds.CrashFallback, AlertKinds.RestoreFailed,
        AlertKinds.DeviceOffline, AlertKinds.DeviceSilent, AlertKinds.DeviceFault, AlertKinds.CheckFailed, AlertKinds.ProblemReported, AlertKinds.TicketOpen];

    public static ServiceRoom Room(ServiceInput x)
    {
        var problems = Problems(x, out var brief);
        var to = x.To < x.Now ? x.To : x.Now;
        double Hours(bool up) => (x.Running ?? []).Where(r => r.Up == up).Sum(r => Math.Max(0, ((r.To < to ? r.To : to) - (r.From > x.From ? r.From : x.From)).TotalHours));
        var (on, off) = (Hours(true), Hours(false));
        var runs = x.Runs.Where(r => r.Finished >= x.From && r.Finished < x.To).ToList();
        return new(x.Slot, x.Room, Days(x), Incidents(x, problems), brief, on, off, Math.Max(0, (to - x.From).TotalHours - on - off),
            runs.Count(r => r.Status == RoomHealth.Green), runs.Count(r => r.Status == RoomHealth.Amber), runs.Count(r => r.Status == RoomHealth.Red), x.Gaps);
    }

    // ------------------------------------------------------------------ ready in the morning

    private static List<ReadyDay> Days(ServiceInput x)
    {
        var res = new List<ReadyDay>();
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.From, x.Zone).DateTime);
        for (; ; day = day.AddDays(1))
        {
            var at = At(day, x.ReadyAt, x.Zone);
            if (at >= x.To || at > x.Now) return res;
            if (x.Weekdays && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var (state, why) = Ready(x, at);
            res.Add(new(day, state, why));
        }
    }

    internal static DateTimeOffset At(DateOnly day, TimeSpan time, TimeZoneInfo zone)
    {
        var t = day.ToDateTime(TimeOnly.MinValue) + time;
        while (zone.IsInvalidTime(t)) t = t.AddMinutes(30);
        return new(t, zone.GetUtcOffset(t));
    }

    private static (string State, string Why) Ready(ServiceInput x, DateTimeOffset at)
    {
        var program = x.Running?.Where(r => r.From <= at && at < r.To).Select(r => (bool?)r.Up).FirstOrDefault();
        if (program == false) return (ReadyDay.Not, "The room's program wasn't running.");
        var open = x.Faults.Where(f => f.Start <= at && (f.End is { } e ? at < e : x.Device(f.Device).Watched)).ToList();
        if (open.FirstOrDefault(f => f.End == null || f.EndSeen) is { } fault) return (ReadyDay.Not, $"{Words(x, fault)}.");
        var last = x.Runs.Where(r => r.Tested && r.Finished <= at && r.Finished > at - CheckCounts).GroupBy(r => r.CheckId).Select(g => g.MaxBy(r => r.Finished)!).ToList();
        if (last.FirstOrDefault(r => r.Status == RoomHealth.Red) is { } red) return (ReadyDay.Not, $"The check “{red.Name}” had failed.");
        if (program == null) return (ReadyDay.Unknown, "It wasn't recorded whether the program ran.");
        if (open.Count > 0) return (ReadyDay.Unknown, $"{Words(x, open[0])} earlier, and nobody saw when that ended.");
        return last.Count == 0 ? (ReadyDay.Unknown, "No check had tested the room in the 24 hours before.") : (ReadyDay.Ready, "The check passed, the program ran and no fault was known.");
    }

    private static string Words(ServiceInput x, WearFault f)
    {
        var name = x.Device(f.Device).Name;
        return f.Kind switch { WearFault.Offline => $"{name} was offline", WearFault.Silent => $"{name} didn't answer", _ => $"{name} reported an error{(string.IsNullOrWhiteSpace(f.Text) ? "" : $" ({f.Text})")}" };
    }

    // ------------------------------------------------------------------ incidents

    private static string Stamp(DateTimeOffset t) => t.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static List<ServiceProblem> Problems(ServiceInput x, out int brief)
    {
        var res = new List<ServiceProblem>();
        var few = 0;
        void Add(ServiceProblem p)
        {
            if ((p.StartSeen || p.Key[0] == 'p') && p is { Ended: EndKnown.Seen, End: { } e } && e - p.Start < Short) { if (p.Start >= x.From && p.Start < x.To) few++; }
            else res.Add(p);
        }
        var run = x.Running ?? [];
        for (var i = 0; i < run.Count; i++)
        {
            if (run[i].Up) continue;
            var going = i == run.Count - 1 && x.Now - run[i].To < TimeSpan.FromMinutes(1);
            Add(new($"p-{Stamp(run[i].From)}", "The room's program wasn't running", run[i].From, i > 0 && run[i - 1].Up && run[i - 1].To == run[i].From, going ? null : run[i].To,
                going || i + 1 < run.Count && run[i + 1].Up && run[i + 1].From == run[i].To ? EndKnown.Seen : EndKnown.No));
        }
        foreach (var f in x.Faults)
        {
            var gone = f.End == null && !x.Device(f.Device).Watched;
            Add(new($"d-{Stamp(f.Start)}", Words(x, f), f.Start, f.StartSeen, gone ? f.Start : f.End, gone ? EndKnown.No : f.End == null || f.EndSeen ? EndKnown.Seen : EndKnown.ByThen));
        }
        foreach (var g in x.Runs.Where(r => r.Tested).GroupBy(r => r.CheckId))
        {
            RoomCheckRun? first = null, last = null, good = null;
            foreach (var r in g)
                if (r.Status == RoomHealth.Red) { first ??= r; last = r; }
                else { if (first != null) Add(Failed(first, good, r.Finished, EndKnown.ByThen)); first = null; good = r; }
            if (first != null) Add(x.ChecksOn.Contains(g.Key) ? Failed(first, good, null, EndKnown.Seen) : Failed(first, good, last!.Finished, EndKnown.No)); // nobody checks that any more
        }
        brief = few;
        return res;
        static ServiceProblem Failed(RoomCheckRun r, RoomCheckRun? good, DateTimeOffset? end, EndKnown ended) => new($"c-{Stamp(r.Finished)}", $"The check “{r.Name}” failed: {r.Reason}", r.Finished, false, end, ended, good?.Finished);
    }

    private static List<ServiceIncident> Incidents(ServiceInput x, List<ServiceProblem> problems)
    {
        // Problems that overlap are one incident.
        var groups = new List<List<ServiceProblem>>();
        DateTimeOffset? until = null;
        foreach (var p in problems.OrderBy(p => p.Start))
        {
            if (groups.Count > 0 && (until == null || p.Start <= until)) groups[^1].Add(p); else { groups.Add([p]); until = p.End; continue; }
            until = until == null || p.End == null ? null : p.End > until ? p.End : until;
        }
        var res = new List<ServiceIncident>();
        var taken = new HashSet<string>();
        foreach (var g in groups)
        {
            var end = g.Any(p => p.End == null) ? null : g.Max(p => p.End);
            var last = g.Where(p => p.End == end).MaxBy(p => p.Ended)!;
            var reports = x.Reports.Where(r => r.Time >= g[0].Start && (end == null || r.Time <= end)).OrderBy(r => r.Time).ToList();
            foreach (var r in reports) taken.Add(r.Id);
            var begin = g.Where(p => p.Start == g[0].Start).OrderByDescending(p => p.StartSeen).First();
            Take(new(g[0].Key, false, g[0].Start, begin.StartSeen, begin.LastGood, end, last.Ended, g.Select(p => p.Text).Concat(reports.Select(r => $"Somebody reported: {r.Summary}")).Distinct().ToList(), null, "", null), reports);
        }
        // What only a person noticed.
        foreach (var r in x.Reports.Where(r => !taken.Contains(r.Id)))
            Take(new($"r-{r.Id}", false, r.Time, false, null, r.IsOpen ? null : r.ClosedAt, r.ClosedAt == null && !r.IsOpen ? EndKnown.No : EndKnown.ByThen, [$"Somebody reported: {r.Summary}"], null, "", null), [r]);
        return res.OrderBy(i => i.Start).ToList();

        void Take(ServiceIncident i, List<ProblemReport> reports)
        {
            if (i.Start >= x.To || i.End < x.From) return;
            var (told, how) = Told(x, i, reports);
            res.Add(i with { Began = i.Start >= x.From, Told = told, ToldHow = how, Fix = x.Fixes.GetValueOrDefault(i.Id) });
        }
    }

    private static (DateTimeOffset?, string) Told(ServiceInput x, ServiceIncident i, List<ProblemReport> reports)
    {
        var end = i.End ?? x.Now;
        var sent = (x.Alerts ?? []).Where(a => a.Slot == x.Slot && Telling.Contains(a.Kind)).SelectMany(a => a.Deliveries)
            .Where(d => d.Status == "sent" && d.Event is "raised" or "reminder" && x.Reaches(d.ChannelId) && d.Time >= i.Start.AddSeconds(-5) && d.Time <= end + Short).MinBy(d => d.Time);
        var said = reports.FirstOrDefault();
        if (sent != null && !(said?.Time < sent.Time)) return (sent.Time, $"an alert through {sent.ChannelName}");
        if (said != null) return (said.Time, "a person reported it");
        return (null, x.Alerts == null || i.Start < x.AlertsSince ? "not known: no record of alerts from then" : "nobody was told");
    }
}
