using System.Globalization;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Paperwork;

/// <summary>The service report as one HTML file to print or send (<see cref="HtmlReport"/>), and as a few lines for a chat.</summary>
public static class ServiceHtml
{
    /// <summary>What a room's report has besides the numbers.</summary>
    /// <param name="Devices">Name, hours on, and hours in which that was known.</param>
    /// <param name="CareDone">When, what and who.</param>
    /// <param name="Changes">When, device and what.</param>
    public sealed record Extras(double WatchedHours, IReadOnlyList<(string Name, double On, double Known)> Devices, IReadOnlyList<(DateTimeOffset Time, string Title, string Name)> CareDone, IReadOnlyList<string> CareLate,
        IReadOnlyList<(string When, string Name, string What)> Changes, IReadOnlyList<string> Warranties, (int Up, int Down)? Ratings);

    public const string NotKnown = "not known";

    public static string Length(TimeSpan? t) => t switch
    {
        null => NotKnown,
        { TotalMinutes: < 1 } x => $"{Math.Floor(x.TotalSeconds)} s",
        { TotalHours: < 1 } x => $"{x.Minutes} min",
        { TotalDays: < 2 } x => $"{Math.Floor(x.TotalHours)} h {x.Minutes} min",
        { } x => $"{x.Days} days {x.Hours} h"
    };
    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    private static string T(string? s) => SecretWords.Clean(s, []);
    private static string Rooms(int n) => n == 1 ? "1 room" : $"{n} rooms";
    private static ReportCell Times(ServiceTimes t, int all) => all == 0 ? new("–") : t.Known == 0 ? new(NotKnown) : new($"{Length(t.Median)}", $"known for {t.Known} of {all}");

    public static ReportCell Ready(ServiceRoom r) => new(r.ReadyPercent is { } p ? $"{p} %" : NotKnown, $"{r.Ready} of {r.Known} known days" + (r.Days.Count > r.Known ? $"; {r.Days.Count - r.Known} not known" : ""));

    public static string MonthName(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public static string Build(DateOnly month, string site, string readyAt, bool weekdays, DateTimeOffset now, bool running, IReadOnlyList<(ServiceRoom Room, Extras More)> rooms, TimeZoneInfo zone, int maxBytes = HtmlReport.DefaultMaxBytes)
    {
        string When(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var one = rooms.Count == 1 ? rooms[0].Room : null;
        var h = new HtmlReport($"Service report, {MonthName(month)}", string.Join(" · ", new[] { site, one?.Room ?? Rooms(rooms.Count) }.Where(s => s.Length > 0)), maxBytes);
        if (running) h.Note($"The month isn't over: this is what was recorded until {When(now)}.");
        h.Facts(("Written", HtmlReport.When(now, zone)), ("Time zone", zone.Id), ("Written by", $"OpenVP {EvidenceReport.Version}, from what it recorded"));
        if (rooms.Count == 0) h.Text("There is no room to report on.");
        if (rooms.Count > 1)
            h.Heading("All rooms").Table(["Room", $"Ready at {readyAt}", "Incidents", "Time to detect (middle)", "Time to fix (middle)", "Program ran"], rooms.Select(x => (IReadOnlyList<ReportCell>)
                [T(x.Room.Room), Ready(x.Room), x.Room.Began.Count().ToString(), Times(x.Room.Detect, x.Room.Began.Count()), Times(x.Room.Fixed, x.Room.Began.Count()), x.Room.RunningPercent is { } p ? $"{N(p)} %" : NotKnown]));
        foreach (var (r, more) in rooms)
        {
            if (rooms.Count > 1) h.PageBreak().Heading(T(r.Room));
            Part(h, r, more, readyAt, rooms.Count > 1 ? 3 : 2, When);
        }
        h.PageBreak().Heading("What the numbers mean").Table(["Number", "How it is made"], Definitions(readyAt, weekdays).Select(d => (IReadOnlyList<ReportCell>)[d.Name, d.Text]));
        return h.Build();
    }

    private static void Part(HtmlReport h, ServiceRoom r, Extras more, string readyAt, int level, Func<DateTimeOffset, string> when)
    {
        var began = r.Began.ToList();
        ReportCell By(string how) => new(began.Count(i => i.Fix?.How == how).ToString());
        foreach (var g in r.Gaps) h.Note(g);
        h.Table(["Number", "This month", "Longest"],
        [
            [$"Ready at {readyAt}", Ready(r), ""],
            ["Incidents that began", new(began.Count.ToString(), r.Incidents.Count > began.Count ? $"{r.Incidents.Count - began.Count} more went on from before" : null), ""],
            ["Time to detect (middle)", Times(r.Detect, began.Count), r.Detect.Longest is { } a ? Length(a) : ""],
            ["Time to fix (middle)", Times(r.Fixed, began.Count), r.Fixed.Longest is { } b ? Length(b) : ""],
            ["First sign to seen working (middle), where the exact times aren't known", Times(r.Working, began.Count), r.Working.Longest is { } c ? Length(c) : ""],
            ["Fixed remotely", By(FixNote.Remote), ""], ["Fixed on site", By(FixNote.OnSite), ""], ["Came back by itself", By(FixNote.Self), ""],
            ["Nobody said how it was fixed, or it isn't", began.Count(i => i.Fix == null).ToString(), ""],
            ["Interruptions under 2 minutes", r.ShortStops.ToString(), ""],
            ["The program ran", new(r.RunningPercent is { } p ? $"{N(p)} %" : NotKnown, $"{N(r.RunningHours)} h of {N(r.RunningHours + r.StoppedHours)} h recorded" + (r.UnrecordedHours >= 0.1 ? $"; {N(r.UnrecordedHours)} h not recorded" : "")), ""],
            ["Room checks", new($"{r.Green + r.Red + r.Amber}", $"{r.Green} passed, {r.Red} failed, {r.Amber} couldn't tell"), ""],
            ["Watched for faults and hours", new(more.WatchedHours > 0 ? $"{N(more.WatchedHours)} h" : "not at all", more.WatchedHours > 0 ? "of the month; nothing is known of the rest" : null), ""],
            .. more.Ratings is { } rate ? new IReadOnlyList<ReportCell>[] { ["Ratings", rate.Up + rate.Down == 0 ? "none" : $"{rate.Up} good, {rate.Down} not good", ""] } : []
        ]);

        h.Heading("Incidents", level);
        if (r.Incidents.Count == 0) h.Text(r.Known == 0 && r.RunningHours + r.StoppedHours <= 0 && more.WatchedHours <= 0 ? "None on record, but nobody was watching." : "None on record.");
        else h.Table(["Began", "What", "Told", "Working again", "How it was fixed"], r.Incidents.Select(i => (IReadOnlyList<ReportCell>)
        [
            new(when(i.Start), i.StartSeen ? i.Began ? null : "before this month" : i.LastGood is { } g ? $"noticed then; it last passed {when(g)}" : "noticed then; it may have begun earlier"),
            new(T(i.What[0]), i.What.Count == 1 ? null : string.Join("\n", i.What.Skip(1).Take(7).Select(T)) + (i.What.Count > 8 ? $"\nand {i.What.Count - 8} more" : "")),
            i.Told is { } t ? new(when(t), T(i.ToldHow) + (i.Detect is { } d ? $", after {Length(d)}" : "")) : new(T(i.ToldHow)),
            i.End is not { } e ? new("not yet") : i.Ended == EndKnown.No ? new(NotKnown, $"last seen {when(e)}; nothing looked after that") : new(when(e), i.Fixed is { } f ? $"after {Length(f)}" : "seen working then; the exact times aren't known"),
            i.Fix is { } x ? new(FixNote.Text(x.How), T($"{x.Name}{(x.Note == null ? "" : $": {x.Note}")}")) : new(i.End == null ? "" : "nobody said")
        ]));
        // Days in a row with the same answer are one line.
        var bad = new List<(ReadyDay First, ReadyDay Last, int Count)>();
        for (var i = 0; i < r.Days.Count; i++)
        {
            var d = r.Days[i];
            if (d.State == ReadyDay.Ready) continue;
            if (i > 0 && r.Days[i - 1].State == d.State && r.Days[i - 1].Why == d.Why) bad[^1] = (bad[^1].First, d, bad[^1].Count + 1); else bad.Add((d, d, 1));
        }
        if (bad.Count > 0)
            h.Heading($"Days on which the room wasn't ready at {readyAt}, or nobody knows", level).Table(["Day", "Ready", "Why"], bad.Select(d => (IReadOnlyList<ReportCell>)
                [d.Count == 1 ? new ReportCell(d.First.Date.ToString("yyyy-MM-dd")) : new ReportCell($"{d.First.Date:yyyy-MM-dd} to {d.Last.Date:yyyy-MM-dd}", $"{d.Count} days"), d.First.State == ReadyDay.Not ? new("No", Badge: ReportTone.Bad) : new("Not known", Badge: ReportTone.Unsure), T(d.First.Why)]));
        if (more.Devices.Count > 0)
            h.Heading("Hours on", level).Table(["Device", "Hours on", "Known for"], more.Devices.Select(d => (IReadOnlyList<ReportCell>)[T(d.Name), $"{N(d.On)} h", $"{N(d.Known)} h"]));
        if (more.CareDone.Count + more.CareLate.Count > 0)
        {
            h.Heading("Care", level);
            if (more.CareDone.Count > 0) h.Table(["Done", "Task", "By"], more.CareDone.Select(c => (IReadOnlyList<ReportCell>)[when(c.Time), T(c.Title), T(c.Name)]));
            if (more.CareLate.Count > 0) h.Note($"Overdue when this was written: {T(string.Join("; ", more.CareLate))}.");
        }
        if (more.Changes.Count > 0) h.Heading("Changes to the devices", level).Table(["When", "Device", "What"], more.Changes.Select(c => (IReadOnlyList<ReportCell>)[c.When, T(c.Name), c.What]));
        if (more.Warranties.Count > 0) h.Heading("Warranties", level);
        foreach (var w in more.Warranties) h.Text(w);
    }

    public static IReadOnlyList<(string Name, string Text)> Definitions(string readyAt, bool weekdays) =>
    [
        ($"Ready at {readyAt}", $"Of the {(weekdays ? "days from Monday to Friday (public holidays count too)" : "days")} for which it is known: how many the room was ready at {readyAt}. Ready: the program ran, no device had a fault that OpenVP knew of, and the last run of each room check in the 24 hours before had passed. Not ready: one of those was wrong. Not known: anything else, for instance when no check tested the room; such a day isn't counted. A bad day can show without a check and a good one can't, so a room with few checks looks worse than it is; when fewer than half of the days are known, no percentage is given."),
        ("Incident", "A time in which at least one of these went on: the program didn't run (OpenVP being off counts too, and so does a stop on purpose), a device reported an error, was offline or didn't answer, or a room check failed and hadn't passed again. What overlaps is one incident. What a person reported while none of these went on is an incident of its own, until the report was closed. Less than two minutes is an interruption, not an incident. An incident counts in the month in which it began."),
        ("Time to detect", "From when OpenVP saw the incident begin until the first alert about the room arrived in a channel (the OpenVP computer's own screen doesn't count), or somebody reported it. Only for incidents whose beginning was seen; a failed check shows only that it began earlier."),
        ("Time to fix", "From when OpenVP saw the incident begin until it saw the end. Only for incidents where it saw both."),
        ("First sign to seen working", "For the others: from the first sign, such as a failed check, until the room was seen working, such as the next check that passed. The problem may have begun earlier, and may have been fixed earlier. These times aren't mixed with the time to fix."),
        ("Middle", "The median: half of the known times are shorter, half are longer."),
        ("Remotely, on site, by itself", "As a person wrote it down with the incident. OpenVP can't see that, so it says how often nobody did."),
        ("The program ran", "The part of the recorded time in which the room's program ran. Time in which OpenVP was off counts as not running. Time without a program, or before the record began, isn't counted, and with less than an hour on record there is no percentage."),
        ("Watched for faults and hours", "How long the feedback that a person confirmed in the room model could be believed. Faults and hours on are only known for that time."),
    ];

    /// <summary>For chat channels.</summary>
    public static string Summary(IReadOnlyList<ServiceRoom> rooms, string readyAt) => rooms.Count == 0 ? "There is no room to report on." : string.Join("\n", rooms.Take(40).Select(r =>
        $"{r.Room}: ready at {readyAt} on {r.Ready} of {r.Known} known days{(r.ReadyPercent is { } p ? $" ({p} %)" : "")}, {(r.Began.Count() == 1 ? "1 incident" : $"{r.Began.Count()} incidents")}{(r.Fixed.Median is { } m ? $", fixed in {Length(m)} (middle)" : "")}{(r.Days.Count > r.Known ? $"; {r.Days.Count - r.Known} days nobody knows" : "")}"))
        + (rooms.Count > 40 ? $"\nAnd {rooms.Count - 40} more." : "");
}
