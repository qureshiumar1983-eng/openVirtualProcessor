using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.KnownIssues;
using OpenVP.Core.Meetings;
using OpenVP.Core.Ops;
using OpenVP.Simpl;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>Heads-up before a meeting: reading calendars (repeats, zones, changes, what can't be read), fetching them safely, who is told what, what is kept, and on a real server who may do what.</summary>
public static class MeetingTests
{
    private static readonly TimeZoneInfo Toronto = TimeZoneInfo.FindSystemTimeZoneById("America/Toronto");
    private static DateTimeOffset T(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    private static string Cal(params string[] events) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("", events) + "END:VCALENDAR\r\n";
    private static string Ev(params string[] lines) => "BEGIN:VEVENT\r\n" + string.Join("", lines.Select(l => l + "\r\n")) + "END:VEVENT\r\n";
    private static CalendarContent Read(string ics, string from = "2026-01-01", string to = "2027-01-01", bool organizers = false) => CalendarReader.Read(ics, T(from), T(to), Toronto, organizers);
    private static string Starts(CalendarContent c, TimeZoneInfo? zone = null, string format = "MM-dd HH:mm") => string.Join(", ", c.Meetings.Select(m => TimeZoneInfo.ConvertTime(m.Start, zone ?? TimeZoneInfo.Utc).ToString(format, CultureInfo.InvariantCulture)));

    // ---------------------------------------------------------------- the file

    [Test]
    public static void Repeating_entries_fall_on_the_right_days()
    {
        foreach (var (start, rule, want) in new[]
        {
            ("20260105T140000Z", "FREQ=DAILY;COUNT=3", "01-05, 01-06, 01-07"),
            ("20260105T140000Z", "FREQ=DAILY;INTERVAL=2;UNTIL=20260109T140000Z", "01-05, 01-07, 01-09"),
            ("20260105T140000Z", "FREQ=DAILY;UNTIL=20260107", "01-05, 01-06, 01-07"),
            ("20260109T140000Z", "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=3", "01-09, 01-12, 01-13"),
            ("20260106T140000Z", "FREQ=WEEKLY;BYDAY=TU,TH;COUNT=4", "01-06, 01-08, 01-13, 01-15"),
            ("20260106T140000Z", "FREQ=WEEKLY;INTERVAL=2;WKST=SU;BYDAY=TU,SU;COUNT=4", "01-06, 01-18, 01-20, 02-01"),
            ("20260106T140000Z", "FREQ=WEEKLY;INTERVAL=2;WKST=MO;BYDAY=TU,SU;COUNT=4", "01-06, 01-11, 01-20, 01-25"),
            ("20260131T140000Z", "FREQ=MONTHLY;COUNT=3", "01-31, 03-31, 05-31"),
            ("20260112T140000Z", "FREQ=MONTHLY;BYDAY=2MO;COUNT=3", "01-12, 02-09, 03-09"),
            ("20260112T140000Z", "FREQ=MONTHLY;BYDAY=MO;BYSETPOS=2;COUNT=3", "01-12, 02-09, 03-09"),
            ("20260130T140000Z", "FREQ=MONTHLY;BYDAY=-1FR;COUNT=3", "01-30, 02-27, 03-27"),
            ("20260130T140000Z", "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3", "01-30, 02-27, 03-31"),
            ("20260131T140000Z", "FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=3", "01-31, 02-28, 03-31"),
            ("20260213T140000Z", "FREQ=MONTHLY;BYDAY=FR;BYMONTHDAY=13;COUNT=3", "02-13, 03-13, 11-13"),
            ("20260315T140000Z", "FREQ=YEARLY", "03-15"),
            ("20200229T140000Z", "FREQ=YEARLY", ""),
            ("20250310T140000Z", "FREQ=YEARLY;BYMONTH=3;BYDAY=2MO", "03-09"),
            ("19990104T140000Z", "FREQ=MONTHLY;INTERVAL=6;BYMONTHDAY=4;WKST=MO", "01-04, 07-04"),
            ("20251230T140000Z", "FREQ=WEEKLY;COUNT=3", "01-06, 01-13"),
        })
        {
            var c = Read(Cal(Ev("DTSTART:" + start, "DURATION:PT1H", "RRULE:" + rule)));
            Assert.True(c.Unread == 0 && Starts(c, format: "MM-dd") == want, $"{rule}: {Starts(c, format: "MM-dd")} ({c.Unread} unread)");
        }
        var far = Read(Cal(Ev("DTSTART:19010101T140000Z", "DURATION:PT1H", "RRULE:FREQ=DAILY")), "2026-06-01", "2026-06-03");
        Assert.Equal("06-01 14:00, 06-02 14:00", Starts(far), "one that began long ago, without counting through it");
    }

    [Test]
    public static void Times_keep_to_the_wall_clock_of_their_zone()
    {
        const string weekly = "RRULE:FREQ=WEEKLY;COUNT=3";
        // The clocks go forward on 8 March 2026 in Toronto.
        foreach (var id in new[] { "America/Toronto", "Eastern Standard Time", "\"America/Toronto\"", "/example.org/20260101_1/America/Toronto" })
            Assert.Equal("03-02 14:00, 03-09 13:00, 03-16 13:00", Starts(Read(Cal(Ev($"DTSTART;TZID={id}:20260302T090000", $"DTEND;TZID={id}:20260302T100000", weekly)))), id);
        Assert.Equal("03-02 14:00, 03-09 13:00, 03-16 13:00", Starts(Read(Cal(Ev("DTSTART:20260302T090000", "DTEND:20260302T100000", weekly)))), "without a zone: the building's");
        Assert.Equal("03-02 14:00, 03-09 14:00, 03-16 14:00", Starts(Read(Cal(Ev("DTSTART:20260302T140000Z", "DURATION:PT1H", weekly)))), "UTC stays");

        // As Outlook writes a zone that has no name anybody knows.
        const string zone = "BEGIN:VTIMEZONE\r\nTZID:Customized Time Zone\r\nBEGIN:STANDARD\r\nDTSTART:16010101T020000\r\nTZOFFSETFROM:-0400\r\nTZOFFSETTO:-0500\r\nRRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=1SU;BYMONTH=11\r\nEND:STANDARD\r\nBEGIN:DAYLIGHT\r\nDTSTART:16010101T020000\r\nTZOFFSETFROM:-0500\r\nTZOFFSETTO:-0400\r\nRRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=2SU;BYMONTH=3\r\nEND:DAYLIGHT\r\nEND:VTIMEZONE\r\n";
        var own = Read(Cal(zone, Ev("DTSTART;TZID=Customized Time Zone:20260302T090000", "DTEND;TZID=Customized Time Zone:20260302T100000", weekly), Ev("DTSTART;TZID=Customized Time Zone:20261102T090000", "DURATION:PT1H")));
        Assert.True(own.Unread == 0 && Starts(own) == "03-02 14:00, 03-09 13:00, 03-16 13:00, 11-02 14:00", "described in the file: " + Starts(own));
        const string flat = "BEGIN:VTIMEZONE\r\nTZID:Desk\r\nBEGIN:STANDARD\r\nDTSTART:19700101T000000\r\nTZOFFSETFROM:+0530\r\nTZOFFSETTO:+0530\r\nEND:STANDARD\r\nEND:VTIMEZONE\r\n";
        Assert.Equal("06-01 03:30", Starts(Read(Cal(flat, Ev("DTSTART;TZID=Desk:20260601T090000", "DURATION:PT1H")))), "a zone without summer time");

        Assert.Equal("03-07 07:30, 03-08 07:30, 03-09 06:30", Starts(Read(Cal(Ev("DTSTART;TZID=America/Toronto:20260307T023000", "DURATION:PT1H", "RRULE:FREQ=DAILY;COUNT=3")))), "a time that is skipped");
        Assert.Equal("11-01 05:30", Starts(Read(Cal(Ev("DTSTART;TZID=America/Toronto:20261101T013000", "DURATION:PT1H")))), "a time that is there twice: the first");
        Assert.Equal("03-02 14:00, 03-09 13:00", Starts(Read(Cal(Ev("DTSTART;TZID=America/Toronto:20260302T090000", "DURATION:PT1H", "RRULE:FREQ=WEEKLY;UNTIL=20260309T130000Z")))), "an end in UTC");
        foreach (var id in new[] { "Nowhere/Land", "../../../etc/passwd", "/dev/zero", "" })
            Assert.True(Read(Cal(Ev($"DTSTART;TZID={id}:20260302T090000", "DURATION:PT1H"))) is { Unread: 1, Meetings.Count: 0 }, "an unknown zone isn't guessed: " + id);
    }

    [Test]
    public static void Changes_whole_days_and_free_time_are_understood_and_nothing_else_is_kept()
    {
        var series = Ev("UID:a", "DTSTART;TZID=America/Toronto:20260302T090000", "DTEND;TZID=America/Toronto:20260302T100000", "RRULE:FREQ=WEEKLY;COUNT=5", "EXDATE;TZID=America/Toronto:20260309T090000", "SUMMARY:Secret merger; with: Ada",
            "DESCRIPTION:Very", "  long", "BEGIN:VALARM", "TRIGGER:-PT15M", "DURATION:PT5M", "END:VALARM", "ATTENDEE;CN=\"Ada; Lovelace\":mailto:ada@example.com", "ORGANIZER;CN=\"X: Y\":mailto:sam@example.com");
        var changed = Ev("UID:a", "RECURRENCE-ID;TZID=America/Toronto:20260316T090000", "DTSTART;TZID=America/Toronto:20260317T110000", "DURATION:PT30M");
        var off = Ev("UID:a", "RECURRENCE-ID:20260323T130000Z", "STATUS:CANCELLED", "DTSTART:20260323T130000Z", "DURATION:PT1H");
        var c = Read(Cal(series, changed, off), organizers: true);
        Assert.Equal("03-02 14:00, 03-17 15:00, 03-30 13:00", Starts(c), "one left out, one moved, one cancelled");
        Assert.True(c.Meetings[1].End - c.Meetings[1].Start == TimeSpan.FromMinutes(30) && c.Unread == 0, "the moved one is shorter");
        Assert.True(c.Organizers.Count == 2 && c.Organizers.Values.All(o => o == "sam@example.com") && Read(Cal(series)).Organizers.Count == 0, "the organizer only when asked for");
        foreach (var bad in new[] { "mailto:a@b.c, d@e.f", "mailto:a@b", "tel:123", "mailto:a b@example.com", "mailto:<x@example.com>" }) Assert.Equal(0, Read(Cal(Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", "ORGANIZER:" + bad)), organizers: true).Organizers.Count, bad);

        var day = Read(Cal(Ev("DTSTART;VALUE=DATE:20260307", "DTEND;VALUE=DATE:20260309"), Ev("DTSTART;VALUE=DATE:20260401")));
        Assert.True(day.Meetings.All(m => m.AllDay) && Starts(day) == "03-07 05:00, 04-01 04:00" && day.Meetings[0].End == T("2026-03-09T04:00"), "whole days are the building's days, also when the clocks change");
        Assert.Equal(0, Read(Cal(Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", "TRANSP:TRANSPARENT"), Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", "X-MICROSOFT-CDO-BUSYSTATUS:FREE"), Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", "STATUS:CANCELLED"), Ev("DTSTART:20260302T090000Z"))).Meetings.Count, "these don't take the room");
        var busy = Read(Cal("BEGIN:VFREEBUSY\r\nFREEBUSY;FBTYPE=BUSY:20260302T090000Z/20260302T100000Z,20260303T090000Z/PT2H\r\nFREEBUSY;FBTYPE=FREE:20260304T090000Z/PT2H\r\nEND:VFREEBUSY\r\n"));
        Assert.True(Starts(busy) == "03-02 09:00, 03-03 09:00" && busy.Meetings[1].End == T("2026-03-03T11:00"), "published free and busy times");
        Assert.Equal("03-02 09:00, 03-05 09:00", Starts(Read(Cal(Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", "RDATE:20260305T090000Z")))), "extra days");
        Assert.Equal(1, Read(Cal(Ev("DTSTART:20251231T230000Z", "DTEND:20260101T010000Z"))).Meetings.Count, "one that goes on into the span");
    }

    [Test]
    public static void What_it_can_not_read_is_counted_and_half_a_file_refused()
    {
        foreach (var bad in new[] { "RRULE:FREQ=HOURLY", "RRULE:FREQ=WEEKLY;BYWEEKNO=3", "RRULE:FREQ=YEARLY;BYYEARDAY=100", "RRULE:FREQ=DAILY;BYHOUR=9,14", "RRULE:FREQ=YEARLY;BYDAY=20MO", "RRULE:FREQ=WEEKLY;BYDAY=XX", "RRULE:FREQ=DAILY;INTERVAL=0", "RRULE:FREQ=WEEKLY;BYDAY=2MO", "RRULE:nonsense", "RDATE;VALUE=PERIOD:20260305T090000Z/PT1H", "EXRULE:FREQ=WEEKLY", "RRULE:FREQ=DAILY\r\nEXDATE:soon" })
            Assert.True(Read(Cal(Ev("DTSTART:20260302T090000Z", "DURATION:PT1H", bad), Ev("DTSTART:20260601T090000Z", "DURATION:PT1H"))) is { Unread: 1, Meetings.Count: 1 }, bad);
        foreach (var e in new[] { Ev("DTSTART:20260302T090000Z", "DTEND:20260302T080000Z"), Ev("DTEND:20260302T080000Z"), Ev("DTSTART:20261399T090000Z", "DURATION:PT1H"), Ev("DTSTART:00010101T000000Z", "DURATION:PT1H"), Ev("DTSTART:20260302T090000Z", "DURATION:1h"), Ev("UID:a", "RECURRENCE-ID;RANGE=THISANDFUTURE:20260302T090000Z", "DTSTART:20270302T090000Z", "DURATION:PT1H") })
            Assert.True(Read(Cal(e)) is { Unread: 1, Meetings.Count: 0 }, e);
        var whole = Cal(Ev("DTSTART:20260302T090000Z", "DURATION:PT1H"));
        foreach (var no in new[] { "", "<html>Sign in</html>", whole[..^20], whole.Replace("END:VEVENT\r\n", ""), "BEGIN:VEVENT\r\nEND:VEVENT\r\n", string.Concat(Enumerable.Repeat("BEGIN:VCALENDAR\r\n", 50)) }) Assert.Throws<ArgumentException>(() => Read(no));
        var many = Read(Cal(Ev("DTSTART:20200101T000000Z", "DURATION:PT1M", "RRULE:FREQ=DAILY"), string.Concat(Enumerable.Range(0, 3000).Select(i => Ev($"DTSTART:20260601T{i / 60 % 24:00}{i % 60:00}{i / 1440:00}Z", "DURATION:PT1M")))));
        Assert.True(many.Meetings.Count == CalendarReader.MaxMeetings && many.Until < T("2026-06-02"), "more than it keeps: known for a shorter time, until " + many.Until);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<ArgumentException>(() => Read(Cal(string.Concat(Enumerable.Repeat(Ev("DTSTART:19010101T000000Z", "DURATION:PT1M", "RRULE:FREQ=DAILY;COUNT=1000000"), 2000)))));
        Assert.Throws<ArgumentException>(() => Read(Cal(string.Concat(Enumerable.Repeat(Ev("DTSTART:20260101T000000Z"), CalendarReader.MaxEntries + 1)))));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "bounded: " + clock.Elapsed);
    }

    // ---------------------------------------------------------------- the service

    /// <summary>Stands in for a calendar server on this computer.</summary>
    private sealed class Server : IDisposable
    {
        private readonly HttpListener _l = new();
        public readonly int Port = IntegrationServiceTests.FreePort();
        public volatile int Status = 200, Asked;
        public volatile string Body = Cal();
        public volatile string? Path;
        public string Url => $"http://127.0.0.1:{Port}/topsecret/basic.ics?key=hunter22";
        public Server()
        {
            _l.Prefixes.Add($"http://127.0.0.1:{Port}/"); _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                    try
                    {
                        var c = await _l.GetContextAsync(); Asked++; Path = c.Request.RawUrl;
                        c.Response.StatusCode = Status; if (Status is >= 300 and < 400) c.Response.RedirectLocation = $"http://127.0.0.1:{Port}/elsewhere";
                        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Body)); c.Response.Close();
                    }
                    catch { }
            });
        }
        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    private sealed class Mails : IAlertDispatcher
    {
        public readonly List<(string To, Notification Note)> Sent = new();
        public void Enqueue(AlertChannel channel, Notification n, bool retry, Action<DeliveryOutcome> done) { Sent.Add((channel.To!, n)); done(new(true, 1, 1, "for " + channel.To)); }
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = T("2026-03-04T13:30");   // 08:30 in Toronto
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomCheckService Checks;
        public readonly SecretStore Secrets;
        public readonly AlertConfigStore Config;
        public readonly AlertEngine Alerts;
        public readonly FakeDispatcher Sent = new();
        public readonly Mails Mail = new();
        public readonly KnownIssueService Issues;
        public readonly RoomStatusService Status;
        public readonly List<string> Feed = new();
        public MeetingService S;
        public Rig(bool allowPrivate = true)
        {
            P = new Processor(Dir, 4);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            Checks = new RoomCheckService(P, clock: () => Now);
            for (var n = 1; n <= 4; n++)
            {
                var prog = Path.Combine(Dir, "prog" + n); Directory.CreateDirectory(prog);
                foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
                P.LoadProgram(n, Path.Combine(prog, "SampleProgram.smw"));
                Check(n, n != 1);
            }
            Secrets = new SecretStore(Dir);
            Config = new AlertConfigStore(Dir, Secrets);
            Config.Save(Config.Current with { Channels = [.. Config.Current.Channels, new AlertChannel { Id = "hook", Name = "Hook", Type = "webhook", Url = "http://127.0.0.1:9/x" }, new AlertChannel { Id = "mail", Name = "Mail", Type = "email", Host = "127.0.0.1", From = "openvp@example.com", To = "staff@example.com" }] });
            Alerts = new AlertEngine(() => Config.Current, Sent, null, () => Now, TimeZoneInfo.Utc);
            Issues = new KnownIssueService(P, zone: Toronto, clock: () => Now);
            Status = new RoomStatusService(P, Checks, clock: () => Now, zone: Toronto, autoStart: false) { Known = Issues.Now };
            S = Make(allowPrivate);
        }
        public MeetingService Make(bool allowPrivate = true)
        {
            var s = new MeetingService(P, Secrets, Status, _ => "Look at the cable.", Alerts, () => Config.Current, Mail, allowPrivate, Toronto, () => Now, autoStart: false);
            s.Noted += (a, t, n) => { lock (Feed) Feed.Add($"{a} {n}: {t}"); };
            return s;
        }
        public void Check(int slot, bool works)
        {
            var c = Checks.Store.List(slot).FirstOrDefault() ?? Checks.Store.Add(slot, new RoomCheck { Name = "Night", Suite = "{\"name\":\"x\",\"tests\":[{\"name\":\"Lights\",\"steps\":[{\"expect\":\"toggle_press\",\"value\":false,\"timeoutMs\":50}]}]}" }).Check;
            var s = P.Slot(slot); s.ForceSignal(PanelControls.Resolve(s, "toggle_press").Drive, SigValue.Box(!works)); Thread.Sleep(30);
            var r = Checks.RunAsync(new RoomCheckRequest(slot, c.Id)).GetAwaiter().GetResult();
            Assert.Equal(works ? "green" : "red", r.Status, r.Reason);
        }
        public void Take(int slot, params string[] events) => S.Import(slot, Encoding.UTF8.GetBytes(Cal(events)));
        public void Tick() => S.TickAsync().GetAwaiter().GetResult();
        public void Dispose() { S.Dispose(); Status.Dispose(); Issues.Dispose(); Checks.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static string At(string start, string length = "PT1H", params string[] more) => Ev([$"DTSTART:202603{start}00Z", "DURATION:" + length, "SUMMARY:Secret merger", "ATTENDEE:mailto:ada@example.com", "LOCATION:Room", .. more]);

    [Test]
    public static void A_red_room_before_a_meeting_is_told_once_with_what_is_free()
    {
        using var r = new Rig();
        r.Take(1, At("04T1500"), At("04T1430"), At("06T1500"));   // 10:00 and 09:30 in Toronto
        r.Take(2); r.Take(3, At("04T1515"));
        r.S.SaveRoom(1, true, ["hook", "desktop"]);
        r.Now = T("2026-03-04T13:29"); r.Tick();
        Assert.True(r.S.Now(1) == null && r.Sent.Count == 0, "more than an hour before: nothing");
        r.Now = T("2026-03-04T13:35");
        r.Issues.Save(1, null, new("The left display is dark", "Use the right one"), "Sam");
        r.Tick(); r.Tick();
        var hook = r.Sent.Sent.Single(x => x.Channel == "hook").Note; var desk = r.Sent.Sent.Single(x => x.Channel == "desktop").Note;
        Assert.True(hook.Title == "Slot 1 has a problem, and a meeting begins there at 09:30", hook.Title);
        Assert.True(hook.Text.Contains("What is wrong: The test “Lights” failed.") && hook.Text.Contains("Meanwhile: Use the right one") && hook.Text.Contains("What to do: Look at the cable.") && hook.Text.Contains("Meeting 09:30 to 10:30. Free by their calendar, and OK when last checked: Slot 2."), hook.Text);
        Assert.True(!hook.Text.Contains("Slot 3") && !hook.Text.Contains("Slot 4"), "one is taken, of one nobody knows");
        Assert.True(!(desk.Title + desk.Text).Contains("Slot") && r.Alerts.History().All(a => !(a.Title + a.Message).Contains("Slot ")), "accounts that see only some rooms aren't told which");
        r.S.Dispose(); r.S = r.Make(); r.Tick();
        Assert.Equal(2, r.Sent.Count, "not again after a restart");
        r.Now = T("2026-03-04T14:05"); r.Tick();
        var second = r.Sent.Sent.Last(x => x.Channel == "hook").Note;
        Assert.True(r.Sent.Count == 4 && second.Title.Contains("10:00") && second.Text.Contains("Slot 2.") && !second.Text.Contains("09:30"), "the next meeting, once: " + second.Text);
        r.Now = T("2026-03-04T15:01"); Assert.True(r.S.Now(1) == null, "one that has begun is too late");
        r.Now = T("2026-03-06T14:30"); r.Check(1, true); r.Tick();
        Assert.True(r.Sent.Count == 4 && r.S.Now(1) == null, "a room that is OK");
        Assert.True(r.Feed.Any(f => f.StartsWith("meeting.headsup 1:") && f.Contains("2 of 2 channels ok")), string.Join("|", r.Feed));
    }

    [Test]
    public static void A_room_is_only_called_free_when_that_is_known()
    {
        using var r = new Rig();
        string Free(string start = "2026-03-04T15:00", string end = "2026-03-04T16:00") => string.Join(",", r.S.Free(T(start), T(end)).Select(f => f.Slot));
        Assert.Equal("", Free(), "no calendar, no idea");
        r.Take(1); r.Take(2, At("04T1400"), At("04T1600")); r.Take(3, Ev("DTSTART;VALUE=DATE:20260304")); r.Take(4, Ev("DTSTART:20260304T200000Z", "DURATION:PT1H", "RRULE:FREQ=HOURLY"));
        Assert.Equal("2", Free(), "1 is red, 2 is free in between, 3 is taken all day, 4 has something unreadable");
        Assert.Equal("", Free("2026-03-04T15:00", "2026-03-04T16:01"), "a minute too long");
        Assert.Equal("", Free("2026-06-04T15:00", "2026-06-04T16:00"), "further than it was read");
        r.Issues.Save(2, null, new("No chairs"), "Sam"); Assert.Equal("", Free(), "a known issue"); r.Issues.Close(2, r.Issues.List(2)[0].Id, "Sam");
        r.Now += TimeSpan.FromHours(23); r.Check(2, true); Assert.Equal("2,3", Free("2026-03-06T15:00", "2026-03-06T16:00"), "still fresh");
        r.Now += TimeSpan.FromHours(2); r.Check(2, true); Assert.Equal("", Free("2026-03-06T15:00", "2026-03-06T16:00"), "a file from the day before yesterday may have missed a booking");
    }

    [Test]
    public static void Only_times_are_kept_and_an_address_stays_secret()
    {
        using var r = new Rig(); using var web = new Server();
        web.Body = Cal(At("04T1430", "PT1H", "ORGANIZER;CN=Sam Smith:mailto:sam@example.com"));
        r.Take(2, At("04T1430", "PT1H", "ORGANIZER;CN=Sam Smith:mailto:sam@example.com"));
        r.S.SaveRoom(1, true, ["hook"], web.Url);
        var s = r.S.RefreshAsync(1).GetAwaiter().GetResult();
        Assert.True(s is { Source: "address", Error: null, Unread: 0 } && s.Meetings.Single().Start == T("2026-03-04T14:30") && r.S.Host(1) == "127.0.0.1" && web.Path!.EndsWith("key=hunter22"), "read: " + s);
        r.S.Save(organizers: true, mail: "mail"); r.Tick();
        var m = r.Mail.Sent.Single();
        Assert.True(m.To == "sam@example.com" && m.Note.Title.Contains("before your meeting at 09:30") && m.Note.Text.Contains("hasn't booked") && !m.Note.Text.Contains("What to do"), m.Note.Text);
        Assert.True(!r.Feed.Any(f => f.Contains("sam@")) && r.Feed.Any(f => f.StartsWith("meeting.organizer 1:")), string.Join("|", r.Feed));
        r.Tick(); Assert.Equal(1, r.Mail.Sent.Count, "once");
        r.S.Dispose();
        foreach (var f in Directory.EnumerateFiles(r.Dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains("prog")))
        {
            var text = File.ReadAllText(f);
            foreach (var no in new[] { "merger", "ada@", "sam@", "Sam Smith" }) Assert.True(!text.Contains(no), $"{no} in {f}");
            if (!f.EndsWith("secrets.json")) Assert.True(!text.Contains("topsecret") && !text.Contains("hunter22"), "the address in " + f);
        }
        r.S = r.Make();
        Assert.True(r.S.State(2).Meetings.Count == 1 && r.S.State(1) is { Source: "address", ReadAt: null }, "a file's times are still there; an address is asked again");
        r.S.SaveRoom(1, address: ""); Assert.True(r.S.State(1).Source == null && !r.Secrets.Has("calendar.slot01"), "taken away");
        Assert.True(r.S.Remove(2) && !r.S.Remove(3) && !File.Exists(Path.Combine(r.Dir, "history", "meetings", "slot02.json")), "and the file's times");
    }

    [Test]
    public static void Organizers_are_only_written_to_when_that_is_on()
    {
        using var r = new Rig(); using var web = new Server();
        web.Body = Cal(At("04T1430", "PT1H", "ORGANIZER:mailto:sam@example.com"));
        r.S.SaveRoom(1, true, ["hook"], web.Url); r.Tick();
        Assert.True(r.Mail.Sent.Count == 0 && r.Sent.Count == 1, "off by default");
        Assert.Throws<ArgumentException>(() => r.S.Save(organizers: true)); Assert.Throws<ArgumentException>(() => r.S.Save(organizers: true, mail: "hook")); Assert.Throws<ArgumentException>(() => r.S.Save(4)); Assert.Throws<ArgumentException>(() => r.S.SaveRoom(1, channels: ["nope"]));
    }

    [Test]
    public static void Fetching_keeps_to_the_guards()
    {
        using var web = new Server();
        using (var strict = new Rig(allowPrivate: false))
        {
            foreach (var url in new[] { web.Url, web.Url.Replace("127.0.0.1", "localhost"), "http://10.0.0.1/x.ics", "http://169.254.169.254/latest/meta-data", "http://[::1]:1/x" })
            {
                strict.S.SaveRoom(1, address: url);
                Assert.True(strict.S.RefreshAsync(1).GetAwaiter().GetResult() is { ReadAt: null, Error: { } e } && e.Contains("won't read") && !e.Contains("hunter22"), url + ": " + strict.S.State(1).Error);
            }
            Assert.Equal(0, web.Asked, "never asked");
            foreach (var bad in new[] { "file:///etc/passwd", "ftp://x/y", "nonsense", "https://me:pw@example.com/x.ics", "https://x/" + new string('a', 2001) }) Assert.Throws<ArgumentException>(() => strict.S.SaveRoom(1, address: bad));
        }
        using var r = new Rig();
        r.S.SaveRoom(1, address: "http://169.254.169.254/x"); Assert.True(r.S.RefreshAsync(1).GetAwaiter().GetResult().Error!.Contains("never allowed"), "not even when private ones are");
        r.S.SaveRoom(1, true, ["hook"], web.Url); web.Body = Cal(At("04T1530"));
        CalendarState Get() => r.S.RefreshAsync(1).GetAwaiter().GetResult();
        Assert.True(Get() is { Error: null, Meetings.Count: 1 }, "read");
        web.Status = 302; Assert.True(Get() is { Meetings.Count: 1, ReadAt: not null } s && s.Error!.Contains("doesn't follow") && !web.Path!.Contains("elsewhere"), "not redirected; what was read stays");
        web.Status = 404; Assert.True(Get().Error!.Contains("404"), "gone");
        web.Status = 200; web.Body = "<html>Sign in</html>"; Assert.True(Get().Error!.Contains("isn't an iCalendar"), "a sign-in page");
        web.Body = "BEGIN:VCALENDAR\r\n" + new string('x', CalendarReader.MaxBytes); Assert.True(Get().Error!.Contains("5 MB"), "too big");
        var asked = web.Asked; web.Body = Cal(At("04T1530")); r.Now += TimeSpan.FromMinutes(5); r.Tick(); Assert.Equal(asked, web.Asked, "not all the time");
        r.Now += TimeSpan.FromMinutes(11); r.Tick(); Assert.True(web.Asked == asked + 1 && r.S.State(1).Error == null, "every quarter of an hour");
        web.Dispose(); r.Now += TimeSpan.FromHours(3); Assert.True(Get().Error!.Contains("couldn't be reached") && !r.S.State(1).Error!.Contains("hunter22"), "nobody there: " + r.S.State(1).Error);
        r.Check(1, true); Assert.Equal(0, r.S.Free(T("2026-03-04T20:00"), T("2026-03-04T21:00")).Count, "too old to call it free");
    }

    // ---------------------------------------------------------------- the server

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rest_and_mcp_keep_to_permissions_and_slots_and_never_tell_the_address()
    {
        using var web = new Server(); using var s = new OpsTestServer(more: "--OpenVP:CalendarPrivateAddresses=true");
        s.LoadSample(1); s.LoadSample(2);
        var soon = DateTime.UtcNow.AddMinutes(30).ToString("yyyyMMdd'T'HHmm00'Z'", CultureInfo.InvariantCulture);
        web.Body = Cal(Ev("DTSTART:" + soon, "DURATION:PT1H", "SUMMARY:Secret merger"));
        const string settings = "/api/meetings/settings", cal = "/api/slots/1/calendar";
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var admin = new SecClient(s, Token(s, "admin")); using var two = new SecClient(s, Token(s, "admin", 2));
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (prog, 403), (two, 403) })
        {
            Assert.Equal(want, c.Get(settings).Status, "settings"); Assert.Equal(want, c.Put(settings, new { minutesBefore = 30 }).Status, "changing them"); Assert.Equal(want, c.Put(cal, new { enabled = true }).Status, "the room's");
            Assert.Equal(want, c.Post(cal + "/file", "x").Status, "a file"); Assert.Equal(want, c.Post(cal + "/refresh", new { }).Status, "asking"); Assert.Equal(want, c.Delete(cal).Status, "taking away");
        }
        var made = s.Put(cal, new { enabled = true, channels = new[] { "desktop" }, address = web.Url });
        Assert.True(made.Status == 200 && made.Json.GetProperty("calendar").GetString() == "address" && made.Json.GetProperty("error").ValueKind == JsonValueKind.Null && made.Json.GetProperty("host").GetString() == "127.0.0.1", "read at once: " + made.Text);
        Assert.Equal(200, two.Put("/api/slots/2/calendar", new { enabled = false }).Status, "an Admin of one slot, there");
        var file = new HttpRequestMessage(HttpMethod.Post, s.Url + "/api/slots/2/calendar/file") { Content = new StringContent(Cal(Ev("DTSTART:" + soon, "DURATION:PT1H", "SUMMARY:Secret merger")), Encoding.UTF8, "text/calendar") };
        Assert.Equal(200, (int)s.Http.Send(file).StatusCode, "a file"); Assert.Equal(400, s.Post("/api/slots/2/calendar/file", new { }).Status, "not one");
        foreach (var bad in new object[] { new { address = 5 }, new { address = "ftp://x" }, new { channels = new[] { "nope" } }, new { enabled = "yes" } }) Assert.Equal(400, s.Put(cal, bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        Assert.True(s.Put(settings, new { minutesBefore = 45 }).Json.GetProperty("minutesBefore").GetInt32() == 45 && s.Put(settings, new { minutesBefore = 1 }).Status == 400, "minutes");
        Assert.True(admin.Put(settings, new { organizers = true }) is { Status: 403 } no && no.Text.Contains("person") && s.Person.Put(settings, new { organizers = true }) is { Status: 400 } needs && needs.Text.Contains("email"), "organizers take a person, and an email channel");
        var list = ro.Get("/api/meetings");
        Assert.True(list.Json.GetProperty("rooms").GetArrayLength() == 2 && list.Json.GetProperty("rooms")[0].GetProperty("meetings").GetArrayLength() == 1 && !two.Get("/api/meetings").Text.Contains("\"slot\":1"), "read: " + list.Text);
        Assert.True(ro.Get("/api/meetings?start=2026-03-04T10:00:00Z&end=2026-03-04T11:00:00Z").Json.GetProperty("free").GetArrayLength() == 0 && ro.Get("/api/meetings?start=x&end=y").Status == 400, "nobody checked these rooms, so none is free and OK");

        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("room_meetings", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var asked = Ask(ro.Bearer!, new { start = "2026-03-04T10:00:00Z", end = "2026-03-04T11:00:00Z" });
        Assert.True(!asked.Error && asked.Text.Contains("\"free\"") && !Ask(two.Bearer!, new { }).Text.Contains("\"slot\":1") && Ask(two.Bearer!, new { slot = 1 }).Error && Ask(ro.Bearer!, new { start = "x" }).Error, "over MCP: " + asked.Text);
        foreach (var text in new[] { made.Text, list.Text, asked.Text, s.Get(settings).Text, s.Get("/api/activity").Text, s.Get("/api/audit").Text, File.ReadAllText(Path.Combine(s.Dir, "calendars.json")) })
            Assert.True(!text.Contains("topsecret") && !text.Contains("hunter22") && !text.Contains("merger"), "never told: " + text[..Math.Min(300, text.Length)]);
        Assert.True(s.Get("/api/activity").Text.Contains("meeting.settings") && s.Get("/health.html").Text.Contains("tab-meet") && s.Get("/help.html").Text.Contains("docs/meetings.md"), "in the feed and on the pages");
        var zip = Path.Combine(s.Dir, "x.openvp");
        using (var fs = File.Create(zip)) new ProcessorExporter(s.P.DataDirectory, s.P.Slots.Count, null).Export(fs);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Assert.True(z.Entries.Any(e => e.FullName.EndsWith("/calendars.json")) && !z.Entries.Any(e => e.FullName.Contains("history/meetings")), "the settings go along, the times only with the history");
        Assert.True(s.Delete(cal).Status == 200 && s.Delete(cal).Status == 404, "taken away");
    }

    [Test]
    public static void A_calendar_on_a_private_network_takes_a_setting_on_the_server()
    {
        using var web = new Server(); using var s = new OpsTestServer();
        var r = s.Put("/api/slots/1/calendar", new { address = web.Url });
        Assert.True(r.Status == 200 && r.Json.GetProperty("error").GetString()!.Contains("CalendarPrivateAddresses") && web.Asked == 0, r.Text);
    }
}
