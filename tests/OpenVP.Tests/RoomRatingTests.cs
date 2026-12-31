using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Problems;
using OpenVP.Core.Ratings;

namespace OpenVP.Tests;

/// <summary>Thumbs up and down: what is counted and kept, the limits, the trend, and on a real server who may rate and that nobody is named.</summary>
public static class RoomRatingTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly ProblemReportService Problems;
        public RoomRatingService S;
        private int _callers;
        public Rig() { P = new Processor(Dir, 2); Problems = new ProblemReportService(P, clock: () => Now); S = Make(); }
        public RoomRatingService Make() => new(Dir, 2, Problems, TimeZoneInfo.Utc, () => Now);
        public RatingResult Rate(bool up, string? what = null, string? text = null, string? caller = null, bool stranger = false) => S.Rate(new(1, up, what, text, stranger), caller ?? "c" + _callers++);
        public string File => Path.Combine(Dir, "history", "ratings", "slot01.json");
        public void Dispose() { Problems.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void A_down_makes_a_report_and_an_up_only_a_count()
    {
        using var r = new Rig();
        Assert.True(!r.S.Has(1) && r.S.Get(1, 30) is { Percent: null, Trend: null }, "nothing yet");
        Assert.True(r.Rate(true) is { Saved: true, ReportId: null } && r.Problems.Store.List(1).Count == 0, "up");
        var d = r.Rate(false, "no-sound", "It hums");
        var report = r.Problems.Store.Get(1, d.ReportId)!;
        Assert.True(report is { What: "no-sound", Text: "It hums", Source: "rating", By: RoomRatingService.Who }, "the evidence, and nobody's name");
        // A minute hasn't passed: the report service refuses, the rating counts and keeps the words.
        var second = r.Rate(false, null, "Still humming");
        Assert.True(second is { Saved: true, ReportId: null } && second.Message.Contains("already reported"), second.Message);
        var g = r.S.Get(1, 30);
        Assert.True(g is { Up: 1, Down: 2, Percent: 33 } && g.What.Single() is { Key: "no-sound", Value: 1 } && g.Downs.Count == 2 && g.Downs[0].Text == "Still humming" && g.Downs[1].Text == null, g.Text);
        Assert.Throws<ArgumentException>(() => r.Rate(false, "program-stopped")); Assert.Throws<ArgumentException>(() => r.Rate(false, null, new string('x', 1001))); Assert.Throws<ArgumentException>(() => r.S.Rate(new(3, true), "x"));
        Assert.True(!File.ReadAllText(r.File).Contains("\"c0\""), "no caller on disk");
        Assert.True(r.Make().Get(1, 30) is { Up: 1, Down: 2 }, "after a restart");
    }

    [Test]
    public static void Limits_per_caller_and_per_room_and_strangers_leave_reports_for_others()
    {
        using var r = new Rig();
        for (var i = 0; i < RoomRatingService.MaxPerCaller; i++) Assert.True(r.Rate(true, caller: "a").Saved, "a few");
        Assert.True(r.Rate(true, caller: "a") is { Saved: false, Retry: { } w } && w <= TimeSpan.FromMinutes(10), "then not");
        Assert.True(r.Rate(true, caller: "b").Saved, "somebody else may");
        while (r.S.Get(1, 1).Up < RoomRatingService.MaxPerHour) Assert.True(r.Rate(true).Saved, "up to the room's limit");
        Assert.True(!r.Rate(true).Saved && r.S.Rate(new(2, true), "z").Saved, "full, but not the other room");
        r.Now += TimeSpan.FromHours(1);
        for (var i = 0; i < 6; i++) { r.Now += TimeSpan.FromMinutes(2); Assert.True(r.Rate(false, stranger: true).Saved, "all count"); }
        Assert.Equal(4, r.Problems.Store.List(1).Count, "but strangers make only four reports an hour");
        r.Now += TimeSpan.FromMinutes(2);
        Assert.True(r.Rate(false).ReportId != null, "who signed in still can");
    }

    [Test]
    public static void The_trend_needs_enough_ratings_and_old_days_go()
    {
        using var r = new Rig();
        void Day(int up, int down) { for (var i = 0; i < up + down; i++) r.Rate(i < up); }
        Day(8, 2);
        r.Now += TimeSpan.FromDays(10);
        Day(1, 3);
        Assert.True(r.S.Get(1, 10) is { Percent: 25, Before: 80, Trend: null }, "four are too few");
        Day(0, 1);
        Assert.True(r.S.Get(1, 10) is { Percent: 20, Before: 80, Trend: "worse" } g && g.Text.Contains("worse than the 80%"), r.S.Get(1, 10).Text);
        Assert.True(r.S.Get(1, 30) is { Up: 9, Down: 6, Before: null, Trend: null } all && all.Days.Count == 2, "one period");
        r.Now += TimeSpan.FromDays(RoomRatingService.KeepDays - 5);
        Day(1, 0);
        Assert.True(!File.ReadAllText(r.File).Contains("2026-03-02") && File.ReadAllText(r.File).Contains("2026-03-12"), "days older than the limit are gone");
    }

    [Test]
    public static void A_damaged_file_starts_again_and_is_kept()
    {
        using var r = new Rig();
        r.Rate(true);
        File.WriteAllText(r.File, "{ half");
        r.S.Reload();
        Assert.True(r.S.Get(1, 30) is { Up: 0, Problem: { } p } && p.Contains(".bad") && File.Exists(r.File + ".bad"), "said so");
        File.WriteAllText(r.File, """{"days":{"2026-03-02":{"up":-4,"down":3,"what":{"<b>":5,"no-sound":2}},"2026-03-01":null},"downs":[null,{"time":"2026-03-02T09:00:00Z","what":"nope"}]}""");
        r.S.Reload();
        Assert.True(r.S.Get(1, 30) is { Up: 0, Down: 3 } g && g.What.Single().Key == "no-sound" && g.Downs.Single().What == null, "nonsense is left out");
    }

    // ---------------------------------------------------------------- the server

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rated_from_the_status_page_and_the_qr_page_and_read_in_the_history()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        using var nobody = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var two = new SecClient(s, Token(s, "admin", 2));
        const string url = "/api/slots/1/ratings";
        Assert.True(nobody.Post(url, new { up = true }).Status == 401 && two.Post(url, new { up = true }).Status == 403, "not without signing in, nor for another slot");
        Assert.Equal(200, ro.Post(url, new { up = true }).Status, "whoever sees the room may");
        Assert.Equal(200, s.Post("/api/users", new { name = "zelda", password = "a-long-password-1", role = "viewer" }).Status, "a user");
        using var zelda = new SecClient(s); Assert.Equal(200, zelda.Login("zelda", "a-long-password-1"), "signed in");
        var before = s.Get("/api/audit").Text.Split("zelda").Length;
        var down = zelda.Post(url, new { up = false, what = "no-picture", text = "Black <b>screen" });
        var id = down.Json.GetProperty("report").GetString();
        Assert.True(down.Status == 200 && id != null, "down: " + down.Text);
        var report = s.Get($"/api/slots/1/problems/{id}");
        Assert.True(report.Json.GetProperty("source").GetString() == "rating" && !report.Text.Contains("zelda"), "a report without the name: " + report.Text);
        var feed = s.Get("/api/activity").Json.EnumerateArray().Single(e => e.GetProperty("text").GetString()!.Contains("thumbs down")).GetRawText();
        Assert.True(!feed.Contains("zelda") && !feed.Contains("127.0.0.1") && s.Get("/api/audit").Text.Split("zelda").Length == before, "nor in the feed or the audit log: " + feed);
        foreach (var bad in new object[] { new { }, new { up = "yes" }, new { up = false, what = "nope" }, new { up = false, text = 5 } }) Assert.Equal(400, s.Post(url, bad).Status, "bad: " + JsonSerializer.Serialize(bad));

        using var phone = new SecClient(s);
        var page = s.Post("/api/slots/1/help-page").Json.GetProperty("link").GetProperty("path").GetString()!;
        var now = phone.Get(page + "/now").Text;
        Assert.True(now.Contains("\"rate\"") && !now.Contains("Black"), "on the page, without what others said");
        Assert.Equal(200, phone.Post(page + "/rate/up", new { }).Status, "up");
        Assert.True(phone.Post(page + "/rate/down", new { what = "no-sound", slot = 2 }) is { Status: 200 } d && !d.Text.Contains("slot"), "down");
        Assert.Equal(400, phone.Post(page + "/rate/down", new { what = "device-not-answering" }).Status, "not a choice"); Assert.Equal(404, phone.Post(page + "/rate/list", new { }).Status, "nothing else");
        phone.Post(page + "/rate/up", new { });
        Assert.Equal(429, phone.Post(page + "/rate/up", new { }).Status, "enough from one phone");

        var h = s.Get("/api/health/wear?days=30").Json.GetProperty("rooms").EnumerateArray().Single(x => x.GetProperty("slot").GetInt32() == 1).GetProperty("ratings");
        Assert.True(h.GetProperty("up").GetInt32() == 3 && h.GetProperty("down").GetInt32() == 2 && h.GetProperty("days").GetArrayLength() == 1, "in the health history: " + h.GetRawText());
        Assert.True(two.Get("/api/health/wear").Json.GetProperty("rooms").GetArrayLength() == 0 && two.Get("/api/slots/1/wear").Status == 403, "not for another slot's account");

        (bool Error, string Text) Ask(string key) { var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult(); var r = c.CallToolAsync("get_room_health", new Dictionary<string, object?> { ["historyDays"] = 30 }).GetAwaiter().GetResult(); c.DisposeAsync().AsTask().GetAwaiter().GetResult(); return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
        Assert.True(Ask(s.Key) is { Error: false } m && m.Text.Contains("3 of 5 ratings were good (60%)"), "over MCP: " + Ask(s.Key).Text);
        Assert.True(!Ask(two.Bearer!).Text.Contains("ratings were good"), "not over MCP either");
        Assert.True(s.Get("/status.html").Text.Contains("/ratings") && s.Get("/health.html").Text.Contains("function rates"), "on the pages");
    }
}
