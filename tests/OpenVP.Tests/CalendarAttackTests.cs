using System.Diagnostics;
using System.Text;
using OpenVP.Core.Meetings;

namespace OpenVP.Tests;

/// <summary>Calendar files made to keep a computer busy: each is read or refused in a few seconds, whatever is in it.</summary>
public static class CalendarAttackTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Begin = "BEGIN:VCALENDAR\r\n", End = "END:VCALENDAR\r\n";
    private static string Part(string rule, string start = "19000101T000000") => $"BEGIN:STANDARD\r\nDTSTART:{start}\r\nTZOFFSETFROM:+0000\r\nTZOFFSETTO:+0100\r\n{(rule == "" ? "" : "RRULE:" + rule + "\r\n")}END:STANDARD\r\n";
    private static string Zone(string id, params string[] parts) => $"BEGIN:VTIMEZONE\r\nTZID:{id}\r\n{string.Concat(parts)}END:VTIMEZONE\r\n";
    private static string Event(string rest, string zone = "X y") => $"BEGIN:VEVENT\r\nUID:1\r\nDTSTART;TZID={zone}:20260101T100000\r\nDURATION:PT1H\r\n{rest}END:VEVENT\r\n";
    private static string Years(string zone = "X y", int from = 1950, int many = 340) => $"EXDATE;TZID={zone}:" + string.Join(",", Enumerable.Range(from, many).Select(y => $"{y}0601T100000")) + "\r\n";
    private static string Many(int n, Func<int, string> make) => string.Concat(Enumerable.Range(0, n).Select(make));

    private static CalendarContent? Read(string text, CancellationToken stop = default)
    {
        try { return CalendarReader.Read(text, Now, Now.AddDays(60), TimeZoneInfo.Utc, cancel: stop); } catch (ArgumentException e) { Assert.True(e.Message.EndsWith('.'), "a sentence: " + e.Message); return null; }
    }

    [Test]
    public static void Nasty_files_are_read_or_refused_in_a_few_seconds()
    {
        const string all = "FREQ=YEARLY;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12;BYDAY=SU,MO,TU,WE,TH,FR,SA";
        foreach (var (what, text) in new (string, string)[]
        {
            ("200 zone parts that repeat daily", Zone("X y", Enumerable.Repeat(Part("FREQ=DAILY;COUNT=1000000"), 200).ToArray()) + Event("RRULE:FREQ=DAILY\r\n" + Years())),
            ("200 yearly parts with a count", Zone("X y", Enumerable.Repeat(Part("FREQ=YEARLY;COUNT=1000000"), 200).ToArray()) + Many(100, _ => Event("RRULE:FREQ=DAILY\r\n" + Years()))),
            ("clocks that change every day", Zone("X y", Enumerable.Repeat(Part(all), 200).ToArray()) + Many(200, _ => Event("RRULE:FREQ=DAILY\r\n" + Years()))),
            ("a zone with 15000 parts", Zone("X y", Enumerable.Repeat(Part("FREQ=YEARLY"), 15_000).ToArray()) + Event("RRULE:FREQ=DAILY\r\n")),
            ("2000 zones", Many(2000, i => Zone("Z " + i, Part("FREQ=YEARLY"))) + Many(2000, i => Event("RRULE:FREQ=DAILY\r\n" + Years("Z " + i, 2000, 200), "Z " + i))),
            ("50000 names of zones", Event(Many(900, i => $"EXDATE;TZID=Q{i}/A:20260101T100000\r\n")) + Many(100, j => Event(Many(500, i => $"EXDATE;TZID=Q{j}/B{i}:20260101T100000\r\n")))),
            ("the 30th of February, for ever", Many(5000, _ => Event("RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30;COUNT=1000000\r\n", "UTC"))),
            ("the most work for each step", Many(15_000, _ => Event("RRULE:FREQ=YEARLY;COUNT=1000000;BYMONTH=1,2,3,4,5,6,7,8,9,10,11,12;BYDAY=" + string.Join(",", new[] { "SU", "MO", "TU", "WE", "TH", "FR", "SA" }.SelectMany(d => Enumerable.Range(1, 5).SelectMany(n => new[] { n + d, "-" + n + d }))) + "\r\n", "UTC"))),
            ("days that begin long ago with a count", Many(15_000, _ => $"BEGIN:VEVENT\r\nDTSTART:19010101T000000Z\r\nDURATION:PT1M\r\nRRULE:FREQ=DAILY;COUNT=1000000;BYMONTHDAY=31;BYMONTH=2\r\nEND:VEVENT\r\n")),
            ("meetings of ten years, daily", Many(2000, _ => "BEGIN:VEVENT\r\nDTSTART:20000101T000000Z\r\nDURATION:P3650D\r\nRRULE:FREQ=DAILY\r\nEND:VEVENT\r\n")),
            ("half a million left-out days", Event("RRULE:FREQ=DAILY\r\n" + Many(100, _ => "EXDATE:" + string.Join(",", Enumerable.Repeat("20260102", 5000)) + "\r\n"), "UTC")),
            ("one line folded a million times", "BEGIN:VEVENT\r\nDTSTART:2026" + Many(1_000_000, _ => "\r\n 0") + "\r\nEND:VEVENT\r\n"),
            ("only the beginnings of parts", Many(300_000, _ => "BEGIN:X\r\nEND:X\r\n"))
        })
        {
            var whole = Begin + text + End;
            if (whole.Length > CalendarReader.MaxBytes) whole = Begin + End; // the service refuses it before
            var clock = Stopwatch.StartNew();
            var t = Task.Factory.StartNew(() => Read(whole), TaskCreationOptions.LongRunning);
            Assert.True(t.Wait(TimeSpan.FromSeconds(30)), $"{what} ({whole.Length / 1024} KB) keeps a thread busy");
            Console.WriteLine($"        {what}, {whole.Length / 1024} KB: {(t.Result == null ? "refused" : t.Result.Unread + " unread")} after {clock.ElapsedMilliseconds} ms");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(12), $"{what}: {clock.Elapsed}"); // 5 s, on a busy computer
        }
    }

    [Test]
    public static void A_zone_changes_its_clocks_once_a_year_and_not_otherwise()
    {
        foreach (var bad in new[] { "FREQ=DAILY", "FREQ=WEEKLY;BYDAY=SU", "FREQ=MONTHLY;BYDAY=1SU", "FREQ=YEARLY;BYMONTH=3;BYDAY=SU" })
            Assert.True(Read(Begin + Zone("X y", Part(bad)) + Event("") + Event("RRULE:FREQ=DAILY;COUNT=200\r\n") + End) is { Meetings.Count: 0, Unread: 2 }, "an entry in such a zone can't be read, so the room isn't called free: " + bad);
        Assert.True(Read(Begin + Zone("X y", Part("FREQ=YEARLY;BYMONTH=3;BYDAY=2SU"), Part("", "19990101T000000")) + Event("RRULE:FREQ=DAILY\r\n") + End) is { Unread: 0, Meetings.Count: 61 or 60 }, "a real one can");
    }

    [Test]
    public static void Reading_stops_when_it_is_told_to()
    {
        var slow = Begin + Many(15_000, _ => "BEGIN:VEVENT\r\nDTSTART:19010101T000000Z\r\nDURATION:PT1M\r\nRRULE:FREQ=DAILY;COUNT=40000\r\nEND:VEVENT\r\n") + End;
        using var stop = new CancellationTokenSource(50);
        var clock = Stopwatch.StartNew();
        try { Read(slow, stop.Token); throw new AssertException("not stopped"); } catch (OperationCanceledException) { }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), "at once: " + clock.Elapsed);
        Assert.True(Assert.Throws<ArgumentException>(() => CalendarReader.Read(slow, Now, Now.AddDays(60), TimeZoneInfo.Utc, limit: TimeSpan.FromMilliseconds(20))).Message.Contains("too long"), "and when its time is over");
    }
}
