using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.KnownIssues;
using OpenVP.Core.Ops;
using OpenVP.Core.Problems;
using OpenVP.Simpl;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>Known issues: when they show, what happens to new reports, closing by hand and by itself, files, and on a real server who may do what, the pages and MCP.</summary>
public static class KnownIssueTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly RoomCheckService Checks;
        public readonly ProblemReportService Problems;
        public readonly AlertEngine Alerts;
        public KnownIssueService S;
        public Rig()
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Checks = new RoomCheckService(P, clock: () => Now);
            Alerts = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Problems = new ProblemReportService(P, alerts: Alerts, clock: () => Now);
            S = Make();
        }
        public KnownIssueService Make() => new(P, Checks, Problems, Alerts.Get, TimeZoneInfo.Utc, () => Now);
        public KnownIssue Add(KnownIssueChange c, int slot = 1) => S.Save(slot, null, c, "Sam");
        public string State(KnownIssue i) => S.StateOf(S.Get(i.Slot, i.Id)!);
        public ProblemResult Report(string? what, string? text = null) { Now += TimeSpan.FromMinutes(15); return Problems.Report(new ProblemRequest(1, what, text, "Kim")); }
        public RoomCheck Check(string name) => Checks.Store.Add(1, new RoomCheck { Name = name, Suite = """{"name":"x","tests":[{"name":"Lights","steps":[{"expect":"toggle_press","value":false,"timeoutMs":100}]}]}""" }).Check;
        public string Run(RoomCheck c, bool works = true)
        {
            var slot = P.Slot(1);
            slot.ForceSignal(PanelControls.Resolve(slot, "toggle_press").Drive, SigValue.Box(!works));
            Thread.Sleep(30);
            Now += TimeSpan.FromMinutes(5);
            return Checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult().Status;
        }
        public string File1 => Path.Combine(Dir, "history", "known-issues", "issues.json");
        public void Dispose() { S.Dispose(); Problems.Dispose(); Checks.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void Shows_from_its_start_to_its_end_and_never_promises_a_day_that_has_passed()
    {
        using var r = new Rig();
        var i = r.Add(new(" The left\ndisplay is dark ", "Use the right one", "no-picture", "2026-03-05", "2026-03-04T11:00", "2026-03-08T11:00"));
        Assert.True(i.Title == "The left display is dark" && r.State(i) == "planned" && r.S.Now(1).Count == 0, "not yet");
        r.Now += TimeSpan.FromHours(1);
        Assert.True(r.S.Now(1).Single() is { Workaround: "Use the right one", Expected: "It should be fixed by Thu 5 Mar 2026." } && r.S.Now(2).Count == 0, "now, in its own room");
        r.Now += TimeSpan.FromDays(2);
        Assert.True(r.S.Now(1).Single().Expected.Contains("takes longer"), r.S.Now(1).Single().Expected);
        r.S.Save(1, i.Id, new(Expected: ""), "Sam");
        Assert.True(r.S.Now(1).Single().Expected.Contains("no date"), "taken away");
        r.Now += TimeSpan.FromDays(2);
        Assert.True(r.State(i) == "over" && r.S.Now(1).Count == 0, "over");
        Assert.True(r.S.Reopen(1, i.Id) is { End: null } && r.State(i) == "open", "opened again");
        Assert.True(r.S.Close(1, i.Id, "Lee", "New lamp") is { ClosedBy: "Lee", ClosedNote: "New lamp" } && r.S.Now(1).Count == 0 && r.S.Close(2, i.Id, "Lee") == null, "closed");
        Assert.Throws<ArgumentException>(() => r.S.Save(1, i.Id, new("x"), "Sam"));
        r.S.Dispose(); r.S = r.Make();
        Assert.True(r.S.List(1).Single() is { ClosedBy: "Lee" }, "after a restart");
    }

    [Test]
    public static void Wrong_input_is_refused_and_damaged_files_start_again()
    {
        using var r = new Rig();
        foreach (var c in new KnownIssueChange[] { new(), new(" "), new(new string('x', 121)), new("x", new string('x', 301)), new("x", Symptom: "nope"), new("x", Expected: "tomorrow"), new("x", Expected: "0001-01-01"), new("x", Start: "10:00"), new("x", End: "2026-03-01T00:00"), new("x", Start: "2026-03-09T00:00", End: "2026-03-08T00:00") })
            Assert.Throws<ArgumentException>(() => r.Add(c));
        Assert.Throws<KeyNotFoundException>(() => r.S.Save(1, "nope", new("x"), "Sam")); Assert.Throws<KeyNotFoundException>(() => r.S.Save(1, null, new("x"), "Sam", report: "nope")); Assert.Throws<KeyNotFoundException>(() => r.S.Save(1, null, new("x"), "Sam", alert: "nope"));
        for (var n = 0; n < KnownIssueService.MaxOpen; n++) r.Add(new("x" + n));
        Assert.Throws<ArgumentException>(() => r.Add(new("one more")));
        for (var n = 0; n < 60; n++) { r.S.Close(1, r.S.List(1)[0].Id, "Sam"); r.Now += TimeSpan.FromMinutes(1); r.Add(new("y" + n)); }
        Assert.True(r.S.List(1).Count == KnownIssueService.MaxPerSlot && r.S.Now(1).Count == KnownIssueService.MaxOpen, "bounded, and an open one never makes way");
        File.WriteAllText(r.File1, "{ half"); r.S.Reload();
        Assert.True(r.S.List(1).Count == 0 && r.S.Problem!.Contains(".bad") && File.Exists(r.File1 + ".bad"), "damaged");
        File.WriteAllText(r.File1, """{"issues":[null,{"id":"a","slot":1},{"id":"b","slot":9,"title":"x"},{"id":"c","slot":1,"title":"C","workaround":null,"start":"2026-01-01T00:00:00Z","by":null},{"id":"c","slot":1,"title":"D","start":"2026-01-01T00:00:00Z"}]}"""); r.S.Reload();
        Assert.True(r.S.List(1).Single() is { Title: "C", Workaround: "", By: "" }, "nonsense is left out");
    }

    [Test]
    public static void New_reports_of_the_same_symptom_are_added_and_raise_no_warning()
    {
        using var r = new Rig();
        var first = r.Report("no-picture", "Dark").Report!;
        var i = r.S.Save(1, null, new(Workaround: "Use the right one."), "Sam", report: first.Id);
        Assert.True(i is { Title: "There's no picture", Symptom: "no-picture" } && r.S.Reports(i).Single().Id == first.Id, "made from a report: " + i);
        var again = r.Report("no-picture", "Still dark");
        Assert.True(again.Report!.Issue == i.Id && again.Message.Contains("known already") && again.Message.Contains("Use the right one."), again.Message);
        Assert.True(r.Alerts.History()[0] is { Severity: AlertSeverity.Info } a && a.Message.Contains("known issue") && r.Alerts.History()[1].Severity == AlertSeverity.Warning, "nobody is called out twice");
        var other = r.Report("no-sound"); var silent = r.Report(null, "It's dark");
        Assert.True(other.Report!.Issue == null && silent.Report!.Issue == null && r.Alerts.History()[0].Severity == AlertSeverity.Warning, "another fault isn't hidden");
        Assert.True(r.S.Attach(1, i.Id, silent.Report.Id)!.Issue == i.Id && r.S.Reports(i).Count == 3 && r.S.Attach(1, i.Id, silent.Report.Id, false)!.Issue == null && r.S.Attach(1, i.Id, other.Report.Id, false) == null && r.S.Attach(2, i.Id, first.Id) == null, "by hand");
        r.S.Close(1, i.Id, "Lee", closeReports: true);
        Assert.True(r.Problems.Store.Get(1, first.Id)!.Status == "closed" && r.Problems.Store.Get(1, other.Report.Id)!.IsOpen, "its reports are closed with it");
        Assert.True(r.Report("no-picture").Report!.Issue == null, "after that they count again");

        r.Alerts.Raise(new AlertCandidate(AlertKinds.DeviceSilent, "k", AlertSeverity.Warning, "Display at 10.0.0.5 stopped answering", "m", 1));
        var alert = r.Alerts.Active().Single(x => x.Kind == AlertKinds.DeviceSilent).Id;
        Assert.True(r.S.Save(1, null, new(), "Sam", alert: alert) is { AlertKind: "device.silent" } from && !from.Title.Contains("10.0.0.5"), "made from an alert, without the address");
        Assert.Throws<KeyNotFoundException>(() => r.S.Save(2, null, new(), "Sam", alert: alert));
    }

    [Test]
    public static void Closes_itself_only_when_every_check_passed_after_it_was_opened()
    {
        using var r = new Rig();
        var closed = new List<string>(); r.S.ClosedItself += i => closed.Add(i.Id);
        var (a, b) = (r.Check("A"), r.Check("B"));
        Assert.True(r.Run(a) == "green" && r.Run(b) == "green", "both fine before");
        r.Now += TimeSpan.FromMinutes(1);
        var auto = r.Add(new("Lights", AutoClose: true)); var hand = r.Add(new("Chair")); var later = r.Add(new("Painting", Start: "2026-03-09T00:00", AutoClose: true));
        r.Run(a);
        Assert.Equal("open", r.State(auto), "the other check is from before");
        r.Run(b, false); r.Run(a);
        Assert.Equal("open", r.State(auto), "one fails");
        r.Run(b);
        Assert.True(r.State(auto) == "closed" && r.S.Get(1, auto.Id)!.ClosedBy == Actors.Auto && closed.SequenceEqual([auto.Id]), "all passed since");
        Assert.True(r.State(hand) == "open" && r.State(later) == "planned", "only where it was asked for");
    }

    // ---------------------------------------------------------------- the server

    private const string Url = "/api/slots/1/known-issues";
    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
    private static string Id(JsonElement j) => j.GetProperty("id").GetString()!;

    [Test]
    public static void Rest_keeps_to_permissions_and_slots_and_the_pages_show_it()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        s.Post("/api/users", new { name = "tess", password = "a-long-password-1", role = "technician" }); s.Post("/api/users", new { name = "cli", password = "a-long-password-2", role = "client", slots = new[] { 1 } });
        using var tess = new SecClient(s); tess.Login("tess", "a-long-password-1"); using var cli = new SecClient(s); cli.Login("cli", "a-long-password-2");
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var two = new SecClient(s, Token(s, "admin", 2));
        var body = new { title = "The left <b>display is dark at 10.0.0.5", workaround = "Use the right one", symptom = "no-picture", expected = "2100-01-05" };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403), (cli, 403) }) Assert.Equal(want, c.Post(Url, body).Status, "adding");
        var page = s.Post("/api/slots/1/help-page").Json.GetProperty("link").GetProperty("path").GetString()!;
        var byToken = prog.Post(Url, new { title = "From a token" });
        Assert.True(byToken.Status == 200 && !byToken.Json.GetProperty("helpPage").GetBoolean() && prog.Post(Url, new { title = "x", helpPage = true }).Status == 403, "a token's isn't for strangers: " + byToken.Text);
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        var made = tess.Post(Url, body);
        Assert.True(made.Status == 200 && made.Json.GetProperty("helpPage").GetBoolean() && made.Json.GetProperty("state").GetString() == "open", "a technician, also in a locked room: " + made.Text);
        s.Delete("/api/slots/1/lock");
        var id = Id(made.Json);
        foreach (var bad in new object[] { new { title = 5 }, new { autoClose = "yes" }, new { expected = "x" }, new { symptom = "x" } }) Assert.Equal(400, tess.Put($"{Url}/{id}", bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        Assert.True(prog.Put($"{Url}/{id}", new { title = "Words for strangers" }).Status == 403 && tess.Put($"{Url}/nope", new { title = "x" }).Status == 404, "what strangers read takes a person");

        using var phone = new SecClient(s);
        var now = phone.Get(page + "/now").Text;
        Assert.True(now.Contains("Use the right one") && now.Contains("5 Jan 2100") && !now.Contains("From a token") && !now.Contains("10.0.0.5") && !now.Contains("tess"), "the QR page: " + now);
        var said = phone.Post(page + "/report/send", new { what = "no-picture" });
        Assert.True(said.Status == 200 && said.Text.Contains("known already"), "a stranger's report: " + said.Text);
        Assert.True(ro.Get("/api/status/rooms").Text.Contains("Use the right one") && ro.Get("/api/status/rooms").Text.Contains("From a token") && !two.Get("/api/status/rooms").Text.Contains("Use the right one"), "the status");
        Assert.True(cli.Get("/api/status/rooms").Text is var c1 && c1.Contains("Use the right one") && !c1.Contains("10.0.0.5") && cli.Get(Url).Status == 403, "a client: " + c1);
        Assert.True(two.Get(Url).Status == 403 && !two.Get("/api/known-issues").Text.Contains("display"), "only their slots");
        var one = ro.Get(Url).Json;
        Assert.True(one.GetProperty("now").GetArrayLength() == 2 && one.GetProperty("issues").EnumerateArray().Single(i => Id(i) == id).GetProperty("reports").GetArrayLength() == 1, "with its report");
        var report = Id(one.GetProperty("issues").EnumerateArray().Single(i => Id(i) == id).GetProperty("reports")[0]);
        Assert.True(ro.Delete($"{Url}/{id}/reports/{report}").Status == 403 && tess.Delete($"{Url}/{id}/reports/{report}").Status == 200 && tess.Delete($"{Url}/{id}/reports/{report}").Status == 404 && tess.Put($"{Url}/{id}/reports/{report}", new { }).Status == 200, "taken out and put back");
        Assert.True(ro.Post($"{Url}/{id}/close", new { }).Status == 403 && prog.Post($"{Url}/{id}/close", new { note = "Done", closeReports = true }).Status == 200, "closed");
        Assert.True(s.Get($"/api/slots/1/problems/{report}").Json.GetProperty("status").GetString() == "closed" && prog.Post($"{Url}/{id}/reopen", new { }).Status == 403 && tess.Post($"{Url}/{id}/reopen", new { }).Status == 200, "opened again by a person");
        var feed = s.Get("/api/activity").Text;
        foreach (var a in new[] { "issue.save", "issue.close", "issue.reopen", "issue.report" }) Assert.True(feed.Contains(a), "in the feed: " + a);
        foreach (var p in new[] { "status", "health", "problem", "alerts" }) Assert.True(s.Get($"/{p}.html").Text.Contains("openvp-issues.js"), "on the page: " + p);
        Assert.True(s.Get("/openvp-issues.js").Status == 200 && s.Get("/help.html").Text.Contains("known-issues"), "and in the help");
    }

    [Test]
    public static void An_assistant_can_look_after_them_but_not_write_for_strangers()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("known_issues", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var ro = Token(s, "read-only"); var two = Token(s, "admin", 2);
        Assert.True(Ask(ro, new { action = "save", slot = 1, title = "x" }).Error && Ask(two, new { action = "save", slot = 1, title = "x" }).Error && Ask(s.Key, new { action = "save", title = "x" }).Error && Ask(s.Key, new { action = "nope", slot = 1 }).Error, "refused");
        var made = Ask(s.Key, new { action = "save", slot = 1, title = "The projector is away", expected = "2100-01-05" });
        Assert.True(!made.Error && !JsonDocument.Parse(made.Text).RootElement.GetProperty("helpPage").GetBoolean() && made.Text.Contains("(MCP)"), made.Text);
        var id = Id(JsonDocument.Parse(made.Text).RootElement);
        Assert.True(Ask(ro, new { }).Text.Contains("projector") && !Ask(two, new { }).Text.Contains("projector") && Ask(two, new { slot = 1 }).Error, "listed, for whom it is");
        Assert.Equal(200, s.Person.Put($"{Url}/{id}", new { helpPage = true }).Status, "a person puts it there");
        Assert.True(Ask(s.Key, new { action = "save", slot = 1, id, title = "x" }) is { Error: true } no && no.Text.Contains("person"), "not once it is on the QR page");
        Assert.True(!Ask(s.Key, new { action = "close", slot = 1, id, note = "Back" }).Error && Ask(s.Key, new { action = "reopen", slot = 1, id }).Error && Ask(s.Key, new { action = "close", slot = 1, id = "nope" }).Error, "closed");
        var zip = Path.Combine(s.Dir, "x.openvp");
        using (var fs = File.Create(zip)) new ProcessorExporter(s.P.DataDirectory, s.P.Slots.Count, null).Export(fs);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Assert.True(!z.Entries.Any(e => e.FullName.Contains("known-issues")), "only with the history");
    }
}
