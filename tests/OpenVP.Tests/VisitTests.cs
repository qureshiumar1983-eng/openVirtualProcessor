using System.Text;
using System.Text.Json;
using OpenVP.Core.Care;
using OpenVP.Core.Problems;
using OpenVP.Core.Visits;

namespace OpenVP.Tests;

/// <summary>Site visits: the list, what is confirmed, changes sent twice, the report, files, and on a real server who may do what.</summary>
public static class VisitTests
{
    private sealed class Rig : IDisposable
    {
        public readonly DeskTests.Rig D = new();
        public readonly CareService Care;
        public VisitService S;
        public Rig()
        {
            Care = new CareService(D.P, clock: () => D.Now, zone: TimeZoneInfo.Utc, autoStart: false);
            S = Make();
        }
        public VisitService Make() => new(D.P, D.S, Care, D.Checks, D.Engine, n => $"Room {n}", () => D.Now);
        public Visit Start(params int[] slots) => S.Start(slots.Length == 0 ? [1] : slots, new(" Kim ", "Ms <b>Lee", "Main St"), "tess");
        public static VisitStep Of(Visit v, string kind) => v.Steps.Single(s => s.Kind == kind);
        public void Later(double minutes = 5) => D.Now += TimeSpan.FromMinutes(minutes);
        public void Dispose() { S.Dispose(); Care.Dispose(); D.Dispose(); }
    }

    [Test]
    public static void The_list_comes_from_what_is_open_and_says_what_openvp_sees()
    {
        using var r = new Rig(); var d = r.D;
        d.Says("ERR 04"); d.Problems.Report(new ProblemRequest(1, "no-picture", null, "Sam")); d.Run(false);
        r.Care.Save(1, null, new("New batteries", "All four")); r.Care.Save(1, null, new("Next year", Start: new DateOnly(2027, 1, 1)));
        var v = r.Start(1, 2);
        Assert.Equal("room,report,fault,care,check|check", string.Join("|", v.Steps.GroupBy(s => s.Slot).Select(g => string.Join(",", g.Select(s => s.Kind)))), "the list");
        Assert.True(v is { Technician: "Kim" } && Rig.Of(v, "report").PlaybookId == "no-picture" && Rig.Of(v, "fault") is { Confirmed: false } && Rig.Of(v, "report").Confirmed == null && Rig.Of(v, "room").Confirmed == false, "with what is seen now");
        r.Later(); d.Says("ERR 00");
        v = r.S.Get(v.Id)!;
        Assert.True(Rig.Of(v, "fault") is { Confirmed: true, State: "open" }, "live: the device says it is over, nobody ticked it off");
        v = r.S.Done(v.Id, Rig.Of(v, "fault").Id, "tess", "worn-part", "cleaned")!;
        Assert.True(Rig.Of(v, "fault") is { State: "done", Said: var said } && said!.Contains("Cleaned it") && d.Fixes.List()[0] is { Fix: "cleaned", Worked: true }, "remembered though it had left the queue");
        v = r.S.Done(v.Id, Rig.Of(v, "report").Id, "tess", null, "cable", "Loose", false)!;
        Assert.True(Rig.Of(v, "report").State == "open" && d.Problems.Store.List(1)[0].IsOpen, "a try that didn't help leaves it open");
        v = r.S.Done(v.Id, Rig.Of(v, "report").Id, "tess", null, "replaced")!;
        Assert.True(!d.Problems.Store.List(1)[0].IsOpen && d.Fixes.Look(new() { Slot = 1, Symptoms = ["no-picture"] }) is { Seen: 1, Fixed: 1 }, "the report is closed, one incident");
        v = r.S.Done(v.Id, Rig.Of(v, "care").Id, "tess", text: "Four AA")!;
        Assert.True(r.Care.History(1)[0] is { Name: "Kim", Note: "Four AA" }, "ticked off with the technician's name");
        var check = v.Steps.First(s => s.Kind == "check");
        Assert.Throws<ArgumentException>(() => r.S.Done(v.Id, check.Id, "tess"));
        Assert.True(v.Steps.First(s => s.Kind == "check").Confirmed == null, "an old result says nothing about this visit");
        r.Later(1); r.S.Checking(v.Id, check.Id, "tess"); d.Run(true);
        v = r.S.Get(v.Id)!;
        Assert.True(v.Steps.First(s => s.Kind == "check") is { Confirmed: true } && Rig.Of(v, "room").Confirmed == true, "the check passed on this visit: " + v.Steps.First(s => s.Kind == "check").Proof);
        r.Later(1); v = r.S.Done(v.Id, Rig.Of(v, "room").Id, "tess")!;
        Assert.True(v.Steps.First(s => s.Kind == "check") is { Confirmed: null, Proof: var p } && p!.Contains("after it"), "something was done after the check");
        d.Says("ERR 04");
        v = r.S.Refresh(v.Id)!;
        Assert.True(v.Steps.Count(s => s.Kind == "fault") == 2 && v.Steps.Where(s => s.Slot == 1).Last().Kind == "check" && r.S.Refresh(v.Id)!.Steps.Count == v.Steps.Count, "what is wrong again is new, once, and before the check");
    }

    [Test]
    public static void A_change_sent_twice_is_done_once_and_a_visit_survives_a_restart()
    {
        using var r = new Rig();
        var v = r.S.Start([1], new("Kim"), "tess", "start-1");
        Assert.True(r.S.Start([1], new("Kim"), "tess", "start-1").Id == v.Id && r.S.List().Count == 1, "begun once");
        r.S.AddStep(v.Id, 1, "Loose plate", "a"); v = r.S.AddStep(v.Id, 1, "Loose plate", "a")!;
        var own = Rig.Of(v, "own");
        Assert.True(v.Steps[^1].Kind == "check", "before the check");
        r.S.Skip(v.Id, own.Id, "tess", "No tools", "b"); r.S.Done(v.Id, own.Id, "tess", text: "Fixed after all", op: "c");
        Assert.True(Rig.Of(r.S.Skip(v.Id, own.Id, "tess", "No tools", "b")!, "own") is { State: "done", Said: "Fixed after all" }, "an old one that arrives late changes nothing");
        foreach (var bad in new Action[] { () => r.S.Done(v.Id, own.Id, "tess"), () => r.S.Skip(v.Id, own.Id, "tess", " "), () => r.S.AddStep(v.Id, 2, "x"), () => r.S.AddStep(v.Id, 1, " "), () => r.S.Edit(v.Id, new(" ")), () => r.S.Edit(v.Id, new(), "bad op!"), () => r.S.Start([], new("Kim"), "x"), () => r.S.Start([9], new("Kim"), "x"), () => r.S.Start([1], new(), "x") }) Assert.Throws<ArgumentException>(bad);
        Assert.Throws<KeyNotFoundException>(() => r.S.Done(v.Id, "nope", "tess"));
        r.S.Dispose(); r.S = r.Make();
        Assert.True(r.S.Get(v.Id) is { Steps.Count: 2, Technician: "Kim" } && r.S.Skip(v.Id, own.Id, "tess", "x", "b")!.Steps[0].State == "done", "after a restart, the ids too");
        Assert.True(r.S.Get(v.Id, n => n == 2) == null && r.S.List(n => n == 2).Count == 0 && r.S.Get("../x") == null && r.S.Get(null) == null, "not there for others");
        v = r.S.Finish(v.Id, new(Client: "Lee", Notes: "All good"), "f")!;
        Assert.True(v.Finished != null && r.S.Finish(v.Id, new(), "f")!.Finished == v.Finished, "finished once");
        Assert.Throws<ArgumentException>(() => r.S.Edit(v.Id, new(Notes: "x")));
        for (var i = 0; i < VisitService.MaxOpen; i++) r.Start();
        Assert.Throws<ArgumentException>(() => r.Start());
        File.WriteAllText(Path.Combine(r.D.Dir, "visits", v.Id, "visit.json"), "{ half"); r.S.Dispose(); r.S = r.Make();
        Assert.True(r.S.Get(v.Id) == null && r.S.Damaged.Single() == v.Id && r.S.List().Count == VisitService.MaxOpen, "a damaged one is left out");
    }

    [Test]
    public static void The_report_never_calls_a_tick_a_proof()
    {
        using var r = new Rig(); var d = r.D;
        d.Says("ERR 04");
        var v = r.Start();
        Assert.True(VisitReport.Verdict(v).Word == "Something is still wrong", "a fault");
        v = r.S.Done(v.Id, Rig.Of(v, "fault").Id, "tess", null, "cleaned")!;
        string Html(Visit x) => VisitReport.Html(x, r.S.Photos(x), TimeZoneInfo.Utc);
        Assert.True(VisitReport.Verdict(v).Word == "Something is still wrong" && Html(v).Contains("still wrong") && Html(v).Contains("isn&#39;t finished"), "ticked off, but the device still says it");
        d.Says("ERR 00"); v = r.S.Get(v.Id)!;
        Assert.Equal("Not everything was done", VisitReport.Verdict(v).Word, "no check yet");
        r.Later(1); r.S.Checking(v.Id, Rig.Of(v, "check").Id, "tess"); d.Run(true);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        r.S.AddPhoto(v.Id, "p-1", Rig.Of(v, "fault").Id, png, "The <i>filter", "tess"); r.S.AddPhoto(v.Id, "p-1", Rig.Of(v, "fault").Id, png, "The <i>filter", "tess");
        Assert.Throws<ArgumentException>(() => r.S.AddPhoto(v.Id, "../x", null, png, null, "tess")); Assert.Throws<KeyNotFoundException>(() => r.S.AddPhoto(v.Id, "p-2", "nope", png, null, "tess"));
        v = r.S.Finish(v.Id, new(Notes: "See <script>you"))!;
        d.Says("ERR 04"); d.Run(false);
        var html = Html(r.S.Get(v.Id)!);
        Assert.True(VisitReport.Verdict(v).Tone == Core.Reports.ReportTone.Good && v.Photos.Count == 1 && html.Contains("data:image/png") && html.Contains("Ms &lt;b&gt;Lee") && html.Contains("The &lt;i&gt;filter") && !html.Contains("<script") && html.Contains("as typed"), "good, as it was when the visit ended, and escaped");
        Assert.True(r.S.Delete(v.Id) && !Directory.Exists(Path.Combine(d.Dir, "visits", v.Id)) && !r.S.Delete(v.Id), "deleted with its photos");
    }

    [Test]
    public static void Rest_keeps_to_permissions_and_slots()
    {
        using var s = new OpsTestServer(); s.LoadSample(1); s.LoadSample(2);
        string Token(string scope, params int[] slots) => s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
        s.Post("/api/users", new { name = "tess", password = "a-long-password-1", role = "technician" }); using var tess = new SecClient(s); tess.Login("tess", "a-long-password-1");
        using var none = new SecClient(s); using var ro = new SecClient(s, Token("read-only")); using var two = new SecClient(s, Token("programmer", 2));
        s.Post("/api/slots/1/problems", new { what = "no-picture", text = "Dark" });
        var body = new { slots = new[] { 1, 2 }, technician = "Kim", client = "Lee" };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403) }) Assert.Equal(want, c.Post("/api/visits", body).Status, "beginning one");
        foreach (var bad in new object[] { new { technician = "Kim" }, new { slots = new[] { "1" }, technician = "Kim" }, new { slots = new[] { 1 } }, new { slots = new[] { 1 }, technician = 5 } }) Assert.Equal(400, tess.Post("/api/visits", bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        var made = tess.Post("/api/visits", body); Assert.Equal(200, made.Status, made.Text);
        var url = "/api/visits/" + made.Json.GetProperty("visit").GetProperty("id").GetString();
        JsonElement Step(JsonElement v, string kind) => v.GetProperty("steps").EnumerateArray().First(x => x.GetProperty("kind").GetString() == kind);
        string Id(string kind) => Step(tess.Get(url).Json, kind).GetProperty("id").GetString()!;
        Assert.True(two.Get(url).Status == 404 && two.Put(url, new { notes = "x" }).Status == 404 && two.Get(url + "/report").Status == 404 && ro.Get(url).Status == 403 && two.Get("/api/visits").Json.GetProperty("visits").GetArrayLength() == 0 && !two.Get("/api/visits").Text.Contains("\"slot\":1"), "a visit with a room they may not use isn't there");
        Assert.True(two.Post($"{url}/steps/{Id("report")}/done", new { }).Status == 404 && two.Post($"{url}/finish", new { }).Status == 404 && tess.Post($"{url}/steps/nope/done", new { }).Status == 404, "nor can it be changed");

        var play = tess.Post($"{url}/steps/{Id("report")}/playbook", new { });
        Assert.True(play.Status == 200 && tess.Get($"/api/slots/1/playbooks/sessions/{play.Json.GetProperty("session").GetString()}").Json.GetProperty("caller").GetString() == "technician" && tess.Post($"{url}/steps/{Id("report")}/playbook", new { }).Json.GetProperty("session").GetString() == play.Json.GetProperty("session").GetString(), "the technician's steps, one session: " + play.Text);
        tess.Post($"/api/slots/1/playbooks/sessions/{play.Json.GetProperty("session").GetString()}/stop", new { });
        Assert.True(Step(tess.Get(url).Json, "report").GetProperty("session").GetProperty("result").GetString() == "not fixed", "how it ended");
        Assert.Equal(409, tess.Post($"{url}/steps/{Id("check")}/check", new { }).Status, "no check is set up");
        var check = s.Post("/api/slots/1/checks", new { name = "Quick", suite = """{"name":"x","tests":[{"name":"Waits","steps":[{"wait":1}]}]}""" }); Assert.True(check.Status is 200 or 201, check.Text);
        Assert.Equal(200, tess.Post($"{url}/steps/{Id("check")}/check", new { }).Status, "started");
        Assert.Eventually(() => Step(tess.Get(url).Json, "check").GetProperty("confirmed").ValueKind == JsonValueKind.True, "and confirmed when it passed", 10000);
        Assert.True(tess.Post($"{url}/steps/{Id("report")}/done", new { fix = "cable", op = "x1" }).Status == 200 && tess.Post($"{url}/steps/{Id("report")}/done", new { fix = "cable", op = "x1" }).Status == 200 && tess.Post($"{url}/steps/{Id("report")}/done", new { fix = "cable" }).Status == 400, "once");
        Assert.True(s.Get("/api/problems?status=open").Json.GetProperty("open").GetInt32() == 0, "the report is closed");

        (int Status, string Text) Photo(SecClient c, string name, byte[] data) { using var m = new HttpRequestMessage(HttpMethod.Put, $"{s.Url}{url}/photos/{name}?caption=Plate") { Content = new ByteArrayContent(data) }; if (c.Bearer != null) m.Headers.Authorization = new("Bearer", c.Bearer); var a = c.H.Send(m); return ((int)a.StatusCode, a.Content.ReadAsStringAsync().GetAwaiter().GetResult()); }
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        Assert.True(Photo(tess, "p-1", png).Status == 200 && Photo(tess, "p-2", Encoding.UTF8.GetBytes("<svg>")).Status == 400 && Photo(two, "p-3", png).Status == 404 && Photo(tess, "p-4", new byte[6 * 1024 * 1024]).Status == 413, "photos");
        Assert.True(tess.Get(url + "/photos/p-1/image").Status == 200 && two.Get(url + "/photos/p-1/image").Status == 404 && tess.Get(url + "/photos/p-9/image").Status == 404, "and who sees them");
        Assert.Equal(200, tess.Post(url + "/finish", new { notes = "Private words" }).Status, "finished");
        var report = tess.Get(url + "/report");
        Assert.True(report.Status == 200 && report.Text.Contains("Private words") && tess.LastResponse!.Content.Headers.ContentDisposition!.DispositionType == "attachment", "the report is a file");
        Assert.True(tess.Post(url + "/steps", new { slot = 1, title = "x" }).Status == 400 && tess.Delete(url).Status == 403 && s.Delete(url).Status == 200 && tess.Get(url).Status == 404, "over");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("Finished a site visit") && !feed.Contains("Private words") && !feed.Contains("Lee"), "in the feed, without names and words");
        Assert.True(s.Get("/visit.html").Status == 200 && s.Get("/help.html").Text.Contains("site-visit"), "the page");
    }
}
