using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Assets;
using OpenVP.Core.Care;
using OpenVP.Core.Commissioning;
using OpenVP.Core.Guides;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Paperwork;
using OpenVP.Core.Photos;
using OpenVP.Core.Problems;
using OpenVP.Core.Ratings;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>The service report's numbers from what was recorded, gaps that stay gaps, the handover pack, sending it, and the API with its permissions.</summary>
public static class PaperworkTests
{
    private static readonly DateTimeOffset March = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    /// <summary>March 2026: day, hour, minute.</summary>
    private static DateTimeOffset At(int day, int hour, int minute = 0) => March.AddDays(day - 1).AddHours(hour).AddMinutes(minute);

    private static RoomCheckRun Run(DateTimeOffset t, string status, string id = "c1") => new() { Id = $"r{t.ToUnixTimeSeconds()}", Slot = 1, CheckId = id, Name = "Nightly", Status = status, Reason = status, Started = t.AddMinutes(-1), Finished = t };
    private static AlertView Alert(string kind, DateTimeOffset sent, string channel = "mail", string status = "sent") =>
        new("a", "k", kind, 1, AlertSeverity.Warning, "t", "m", sent, sent, 1, "active", null, null, null, null, [new(sent, channel, channel, "raised", status, null, 1, 1)]);

    private static ServiceRoom Room(IReadOnlyList<RoomCheckRun>? runs = null, IReadOnlyList<WearFault>? faults = null, IReadOnlyList<(DateTimeOffset, DateTimeOffset, bool)>? running = null, IReadOnlyList<AlertView>? alerts = null,
        IReadOnlyList<ProblemReport>? reports = null, Dictionary<string, FixNote>? fixes = null, bool noUptime = false, DateTimeOffset? alertsSince = null, bool weekdays = true, string checksOn = "c1") =>
        ServiceMath.Room(new(1, "Boardroom", March, March.AddMonths(1), March.AddMonths(1).AddDays(3), TimeZoneInfo.Utc, TimeSpan.FromHours(8), weekdays, noUptime ? null : running ?? [(March.AddDays(-20), March.AddMonths(1).AddDays(3), true)],
            runs ?? [], new HashSet<string> { checksOn }, faults ?? [], id => (id, id != "gone"), alerts ?? [], alertsSince, c => c != "desktop", reports ?? [], fixes ?? new(), []));

    [Test]
    public static void Ready_in_the_morning_counts_only_the_days_somebody_knows()
    {
        // Green every night, except: none on the 10th to 11th, red on the 12th, only "couldn't tell" on the 13th.
        var runs = Enumerable.Range(1, 31).Where(d => d is not (10 or 11 or 12 or 13)).Select(d => Run(At(d, 3), RoomHealth.Green)).Append(Run(At(12, 3), RoomHealth.Red)).Append(Run(At(13, 3), RoomHealth.Amber)).OrderBy(r => r.Finished).ToList();
        var r = Room(runs, [new("proj", WearFault.Silent, At(17, 7), true, At(17, 9)), new("proj", WearFault.Silent, At(18, 7), true, At(18, 9), false)],
            [(March.AddDays(-9), At(19, 7), true), (At(19, 7), At(19, 10), false), (At(19, 10), At(20, 7), true), (At(20, 10), March.AddMonths(1), true)]);
        string State(int day) => r.Days.Single(d => d.Date.Day == day).State;
        Assert.Equal(22, r.Days.Count, "Monday to Friday");
        Assert.True(State(9) == "ready" && State(10) == "unknown" && State(11) == "unknown" && State(12) == "not" && State(13) == "unknown", string.Join(",", r.Days.Select(d => $"{d.Date.Day}:{d.State}")));
        Assert.True(State(17) == "not" && State(18) == "unknown" && State(19) == "not" && State(20) == "unknown", "a fault; one that may have been over; the program; no record");
        Assert.True(r.Known == 17 && r.Ready == 14 && r.ReadyPercent == 82, $"{r.Ready} of {r.Known}: {r.ReadyPercent}");
        Assert.True(Room() is { Known: 0, ReadyPercent: null, Days.Count: 22 } && Room(weekdays: false).Days.Count == 31, "nobody looked");
        Assert.True(Room([Run(At(3, 3), RoomHealth.Red)]) is { Known: > 0, ReadyPercent: null }, "one bad day isn't 0 %");
        Assert.True(Room(runs, noUptime: true) is { Ready: 0, Known: 1, RunningPercent: null }, "without a record of the program only the bad day is known");
    }

    [Test]
    public static void Incidents_keep_what_was_seen_apart_from_what_was_not()
    {
        var r = Room([Run(At(9, 3), RoomHealth.Green), Run(At(10, 3), RoomHealth.Red), Run(At(11, 3), RoomHealth.Amber), Run(At(12, 3), RoomHealth.Green)],
            [new("proj", WearFault.Silent, At(3, 10), true, At(3, 12), true), new("amp", WearFault.Error, At(3, 11), true, At(3, 14), true, "Hot"), new("proj", WearFault.Offline, At(5, 10), true, At(5, 10, 1), true), new("gone", WearFault.Error, At(20, 9), true), new("proj", WearFault.Silent, At(25, 9), true)],
            [(March.AddDays(-20), At(16, 9), true), (At(16, 9), At(16, 10), false), (At(16, 10), March.AddMonths(1).AddDays(3), true)],
            [Alert(AlertKinds.DeviceSilent, At(3, 10, 1), "desktop"), Alert(AlertKinds.DeviceSilent, At(3, 10, 2), status: "failed"), Alert(AlertKinds.CareOverdue, At(3, 10, 3)), Alert(AlertKinds.DeviceSilent, At(3, 10, 5)), Alert(AlertKinds.CheckFailed, At(10, 3))],
            [new() { Id = "P1", Slot = 1, Time = At(16, 9, 20), Text = "Dead" }, new() { Id = "P2", Slot = 1, Time = At(27, 9), Text = "No sound <b>", Status = ProblemReport.Closed, ClosedAt = At(28, 9) }, new() { Id = "P3", Slot = 1, Time = At(22, 9), Text = "Dark" }],
            new() { [$"d-{At(3, 10).ToUnixTimeSeconds()}"] = new(FixNote.OnSite, "Kim", null, "kim", At(3, 15)) });
        Assert.Equal("03 04:00 seen;10 - byThen;16 01:00 seen;20 - No;22 - open;25 - open", string.Join(";", r.Incidents.Select(i => $"{i.Start.Day:00} {(i.Fixed is { } f ? f.ToString(@"hh\:mm") : "-")} {(i.End == null ? "open" : i.Ended == EndKnown.Seen ? "seen" : i.Ended == EndKnown.ByThen ? "byThen" : "No")}")), "what");
        var (first, check, stop) = (r.Incidents[0], r.Incidents[1], r.Incidents[2]);
        Assert.True(first.What.Count == 2 && first.Detect == TimeSpan.FromMinutes(5) && first.Fix!.How == "onsite", "overlapping is one; only an alert that reached somebody counts: " + first.ToldHow);
        Assert.True(check is { Detect: null, Fixed: null, Told: not null } && check.LastGood == At(9, 3) && check.Working == TimeSpan.FromDays(2), "nobody saw a check's fault begin");
        Assert.True(stop.Detect == TimeSpan.FromMinutes(20) && stop.ToldHow.Contains("person"), "somebody reported it");
        Assert.True(r.Incidents[5].What.Any(w => w.Contains("No sound")) && r.Incidents[5].ToldHow == "a person reported it" && r.Incidents[3].ToldHow == "nobody was told", "told");
        Assert.True(r.ShortStops == 1 && r.Fixed is { Known: 2 } fixedIn && fixedIn.Median == TimeSpan.FromMinutes(150) && fixedIn.Longest == TimeSpan.FromHours(4) && r.Working.Known == 1, "the middle of what is known");
        Assert.True(r.RunningPercent == 99.8 && r.StoppedHours == 1, $"ran {r.RunningPercent}");
        Assert.True(Room(faults: [new("proj", WearFault.Error, At(3, 9), true, At(3, 10))], alertsSince: At(9, 0)).Incidents.Single().ToldHow.StartsWith("not known"), "the alerts of then are gone");
        Assert.True(Room(running: [(At(2, 9), At(2, 9).AddSeconds(5), false), (At(2, 9).AddSeconds(5), At(2, 9, 30), true)]) is { Incidents.Count: 0, ShortStops: 1, RunningPercent: null }, "a program that is just being loaded");
        var over = Room([Run(At(1, 3).AddDays(-3), RoomHealth.Red), Run(At(4, 3), RoomHealth.Green)]);
        Assert.True(over.Incidents.Single() is { Began: false } && !over.Began.Any() && over.Working.Known == 0, "from the month before: shown, in no number");
        Assert.True(Room([Run(At(3, 3), RoomHealth.Red)], checksOn: "other").Incidents.Single() is { Ended: EndKnown.No, Working: null }, "a check that is gone never says it works again");
    }

    [Test]
    public static void The_report_is_due_once_a_month()
    {
        var s = new ReportSchedule { Enabled = true, Frequency = "monthly", Day = 5, Time = "08:00" };
        DateTimeOffset? Due(DateTimeOffset now) => ReportScheduler.LastDue(s, now, TimeZoneInfo.Utc);
        Assert.True(Due(At(5, 7)) == March.AddMonths(-1).AddDays(4).AddHours(8) && Due(At(5, 9)) == At(5, 8) && Due(At(31, 9)) == At(5, 8), "the last time it was due");
        foreach (var bad in new[] { new MonthlyReportSettings { Day = 29 }, new MonthlyReportSettings { Day = 0 }, new MonthlyReportSettings { ReadyAt = "8" }, new MonthlyReportSettings { Site = "a\nb" } })
            Assert.Throws<ArgumentException>(() => AlertConfigValidator.Validate(new AlertConfig { Monthly = bad }));
        Assert.Equal(0, AlertConfigValidator.Validate(new AlertConfig { Monthly = new() { Channels = ["nope"] } }).Monthly.Channels.Length, "a channel that is gone");
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = At(1, 9).AddMonths(1);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly FakeDispatcher Sent = new();
        public readonly AlertConfigStore Config;
        public readonly AlertEngine Alerts;
        public readonly RoomCheckService Checks;
        public readonly PaperworkService S;
        public readonly List<string> Said = new();
        private readonly List<IDisposable> _all = new();
        public Rig()
        {
            T Keep<T>(T x) where T : IDisposable { _all.Insert(0, x); return x; }
            P = Keep(new Processor(Dir, 2)); Rooms = Keep(new RoomModels(P, TimeSpan.FromMilliseconds(20)));
            Config = new AlertConfigStore(Dir, new SecretStore(Dir)); Alerts = Keep(new AlertEngine(() => Config.Current, Sent, null, () => Now, TimeZoneInfo.Utc));
            Config.Save(Config.Current with { Channels = [.. Config.Current.Channels, new() { Id = "hook", Name = "Hook", Type = "webhook", Url = "http://127.0.0.1:1/" }] });
            Checks = Keep(new RoomCheckService(P, clock: () => Now));
            var wear = Keep(new RoomWearService(P, Rooms, clock: () => Now, zone: TimeZoneInfo.Utc, autoStart: false));
            var assets = Keep(new AssetService(P, Rooms, wear, zone: TimeZoneInfo.Utc, clock: () => Now, autoStart: false));
            var care = Keep(new CareService(P, Rooms, zone: TimeZoneInfo.Utc, clock: () => Now, autoStart: false));
            var com = Keep(new CommissioningService(P, new(Checks), TimeZoneInfo.Utc, () => Now, false));
            var photos = new PhotoLibrary(Dir, 2);
            var problems = Keep(new ProblemReportService(P, Rooms));
            var uptime = Keep(new UptimeStore(Dir, null, () => Now, false));
            S = Keep(new PaperworkService(new(P, Checks, wear, assets, care, com, new GuideService(P, Rooms, photos, _ => "Board <room>"), photos, problems, new RoomRatingService(Dir, 2, problems, TimeZoneInfo.Utc, () => Now), _ => "Board <room>")
                { Uptime = uptime, Alerts = Alerts, Config = Config }, TimeZoneInfo.Utc, () => Now, false));
            S.Sent += Said.Add;
            assets.Save(1, null, new Dictionary<string, string?> { ["name"] = "Projector", ["serial"] = "SER-7", ["address"] = "10.0.0.5" }, "Kim", "console");
        }
        public void Dispose() { foreach (var d in _all) d.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void It_goes_out_by_itself_with_its_gaps_and_nothing_about_rooms_in_the_history()
    {
        using var r = new Rig();
        r.S.Save(new MonthlyReportSettings { Enabled = true, Day = 2, Channels = ["desktop", "hook"], Site = "Head & office" });
        Assert.True(!r.S.Tick().GetAwaiter().GetResult() && r.Sent.Count == 0, "not for a time that has passed");
        r.Now = r.Now.AddDays(1);
        Assert.True(r.S.Tick().GetAwaiter().GetResult() && !r.S.Tick().GetAwaiter().GetResult(), "once");
        var hook = r.Sent.Sent.Single(x => x.Channel == "hook").Note; var desk = r.Sent.Sent.Single(x => x.Channel == "desktop").Note;
        Assert.True(hook.Title == "Service report, March 2026: Head & office" && hook.Text.Contains("Board <room>: ready at 08:00 on 0 of 0 known days") && hook.HtmlFile == "openvp-service-2026-03.html", hook.Title + " " + hook.Text);
        Assert.True(hook.Html!.Contains("Head &amp; office") && hook.Html.Contains("Board &lt;room&gt;") && !hook.Html.Contains("<room>") && hook.Html.Contains("There is no record of when the program ran in this month.") && hook.Html.Contains("No room check is set up") && hook.Html.Contains("What the numbers mean"), "the gaps and what it means");
        Assert.True(desk.Html == null && !desk.Text.Contains("Board") && !r.Alerts.History(5)[0].Message.Contains("Board") && r.Said.Single().StartsWith("Sent the service report of March 2026 (2 of 2"), r.Said[0]);
        var mail = AlertFormats.Email(hook, "a@b.c", ["d@e.f"]);
        Assert.True(mail.Attachment is { Name: "openvp-service-2026-03.html" } a && a.Html == hook.Html && !mail.Html.Contains("What the numbers mean") && mail.Html.Contains("Board &lt;room&gt;"), "an email has it as a file");
        Assert.True(OpenVP.Server.MailKitEmailSender.Build(mail).Attachments.Count() == 1, "attached");
        Assert.Throws<ArgumentException>(() => r.S.SendAsync("handover", null, r.S.Month(null)).GetAwaiter().GetResult());
        Assert.True(r.S.SendAsync("handover", 1, r.S.Month(null), ["hook"]).GetAwaiter().GetResult().Title == "Handover pack" && r.Sent.Sent[^1].Note.Html!.Contains("SER-7"), "a pack can be sent too");
        foreach (var bad in new[] { "2026-13", "x", "2026-05", "2024-01" }) Assert.Throws<ArgumentException>(() => r.S.Month(bad));
    }

    [Test]
    public static void The_pack_says_what_is_missing_and_a_person_says_how_it_was_fixed()
    {
        using var r = new Rig();
        var html = r.S.Handover(1);
        foreach (var s in new[] { "Not complete", "Nobody to call is written down.", "There is no how-to guide.", "No room check is set up.", "The room was never signed off.", "No care task is set up.", "SER-7", "10.0.0.5", "not known", "Received by" }) Assert.True(html.Contains(s), "in the pack: " + s);
        r.S.SaveContacts(1, [new(" Support ", "Kim <i>", "123", "kim@example.com")]);
        Assert.True(r.S.Handover(1) is var h && h.Contains("Kim &lt;i&gt;") && h.Contains("kim@example.com") && !r.S.Missing(1).Any(m => m.Contains("call")), "written down");
        Assert.Throws<ArgumentException>(() => r.S.SaveContacts(1, [new("x", " ")])); Assert.Throws<ArgumentException>(() => r.S.SaveContacts(1, Enumerable.Repeat(new RoomContact("x", "y"), 21).ToList()));
        r.Now = At(20, 3); Assert.True(r.Checks.History.Append(Run(r.Now, RoomHealth.Red)) == null, "a failed check");
        r.Now = At(21, 3); r.Checks.History.Append(Run(r.Now, RoomHealth.Green));
        r.Now = At(1, 9).AddMonths(1);
        var i = r.S.Incidents(1).Single();
        Assert.Throws<KeyNotFoundException>(() => r.S.SetFix(1, "c-1", "remote", "Kim", null, "kim"));
        foreach (var (how, name) in new[] { ("magic", "Kim"), ("remote", " ") }) Assert.Throws<ArgumentException>(() => r.S.SetFix(1, i.Id, how, name, null, "kim"));
        r.S.SetFix(1, i.Id, "remote", "Kim", "Restarted it", "kim");
        var room = r.S.Numbers(r.S.Month("2026-03"), [1])[0];
        Assert.True(room is { Red: 1, Green: 1 } && room.Began.Single().Fix is { How: "remote", Note: "Restarted it" } && r.S.ServiceReport(r.S.Month(null), [1]).Contains("Restarted it"), "in the report");
        r.S.SetFix(1, i.Id, null, null, null, "kim");
        Assert.True(r.S.Incidents(1).Single().Fix == null, "taken back");
        File.WriteAllText(Path.Combine(DataLayout.SlotFolder(r.P.DataDirectory, 1), "paperwork", "contacts.json"), "{ half");
        Assert.Equal(0, r.S.Contacts(1).Count, "a damaged file is no contacts");
    }

    // ---------------------------------------------------------------- the server

    [Test]
    public static void Rest_and_mcp_keep_to_permissions_and_slots()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        string Token(string scope, params int[] slots) => s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
        using var none = new SecClient(s); using var ro = new SecClient(s, Token("read-only")); using var prog = new SecClient(s, Token("programmer")); using var two = new SecClient(s, Token("admin", 2));
        const string at = "/api/slots/1/paperwork";
        var body = new { contacts = new[] { new { role = "Support", name = "Kim Contact" } } };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403) }) Assert.Equal(want, c.Put(at + "/contacts", body).Status, "contacts");
        Assert.True(prog.Put(at + "/contacts", body).Status == 200 && prog.Put(at + "/contacts", new { contacts = "x" }).Status == 400 && prog.Put(at + "/contacts", new { contacts = new object[] { 5 } }).Status == 400 && prog.Put(at + "/contacts", new { contacts = new[] { new { name = 5 } } }).Status == 400, "saved, when it is right");
        foreach (var part in new[] { "", "/handover", "/service", "/service?format=json" }) Assert.True(ro.Get(at + part).Status == 200 && two.Get(at + part).Status == 403 && none.Get(at + part).Status == 401, "who may read " + part);
        Assert.True(ro.Get(at + "/handover").Text.Contains("Kim Contact"), "the pack");
        Assert.True(ro.LastResponse!.Headers.TryGetValues("Content-Security-Policy", out var csp) && csp.Single().Contains("sandbox"), "never a page of this site");
        Assert.True(!two.Get("/api/health/paperwork").Text.Contains("Kim Contact") && two.Get("/api/health/paperwork/service?format=json").Json.GetProperty("rooms").GetArrayLength() == 1 && ro.Get("/api/health/paperwork/service?format=json").Json.GetProperty("rooms").GetArrayLength() == 2, "only their rooms");
        foreach (var bad in new[] { "?month=soon", "?month=2999-01", "?format=pdf" }) Assert.Equal(400, ro.Get(at + "/service" + bad).Status, bad);
        Assert.True(ro.Put(at + "/incidents/c-1", new { how = "remote", name = "Kim" }).Status == 403 && prog.Put(at + "/incidents/c-1", new { how = "remote", name = "Kim" }).Status == 404, "how it was fixed");
        foreach (var c in new[] { ro, prog, two }) Assert.True(c.Get("/api/paperwork/settings").Status == 403 && c.Put("/api/paperwork/settings", new { day = 2 }).Status == 403 && c.Post("/api/paperwork/send", new { }).Status == 403, "for Admins of every slot");
        Assert.True(s.Put("/api/paperwork/settings", new { day = 3, readyAt = "07:30", site = "HQ" }) is { Status: 200 } saved && saved.Json.GetProperty("settings").GetProperty("day").GetInt32() == 3 && s.Put("/api/paperwork/settings", new { day = 31 }).Status == 400 && s.Put("/api/paperwork/settings", new { day = "x" }).Status == 400, "settings");
        Assert.True(s.Post("/api/paperwork/send", new { }).Status == 400 && s.Post("/api/paperwork/send", new { document = "x" }).Status == 400 && s.Post("/api/paperwork/send", new { channels = new[] { "desktop" } }).Status == 200, "sent only where it can go");
        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var x = c.CallToolAsync("room_paperwork", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (x.IsError == true, string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var got = Ask(ro.Bearer!, new { action = "service", slot = 1 });
        Assert.True(!got.Error && JsonDocument.Parse(got.Text).RootElement is var j && j.GetProperty("readyAt").GetString() == "07:30" && j.GetProperty("definitions").GetArrayLength() > 5 && j.GetProperty("rooms")[0].GetProperty("gaps").GetArrayLength() > 0, got.Text);
        Assert.True(Ask(ro.Bearer!, new { action = "status" }).Text.Contains("Kim Contact") && !Ask(two.Bearer!, new { action = "status" }).Text.Contains("Kim Contact") && Ask(two.Bearer!, new { action = "status", slot = 1 }).Error && Ask(ro.Bearer!, new { action = "fixed", slot = 1, id = "c-1", how = "remote", name = "x" }).Error, "the same over MCP");
        Assert.True(s.Get("/health.html").Text.Contains("tab-paper") && s.Get("/api/activity").Text.Contains("paperwork.contacts"), "on the page and in the feed");
    }
}
