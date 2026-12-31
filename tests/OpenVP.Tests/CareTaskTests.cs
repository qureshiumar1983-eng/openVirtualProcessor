using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Care;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>Care tasks: when they are due, ticking off, reminders, files, suggestions, and on a real server who may do what, the QR page and MCP.</summary>
public static class CareTaskTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 1, 31, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly AlertEngine Alerts;
        public readonly List<string> Raised = new();
        public CareService S;
        public Rig()
        {
            P = new Processor(Dir, 2); Rooms = new RoomModels(P);
            Alerts = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            S = Make();
        }
        public CareService Make() => new(P, Rooms, Alerts, n => $"Room {n}", TimeZoneInfo.Utc, () => Now, autoStart: false);
        public CareView Add(string title = "Batteries", int every = 1, string unit = "month", bool help = false) => S.Save(1, null, new CareChange(title, "Both of them", every, unit, HelpPage: help));
        public CareView Get(string id) => S.List(1).Single(v => v.Task.Id == id);
        public AlertView? Alert => Alerts.Active().SingleOrDefault(a => a.Kind == "care.overdue");
        public string Tasks => Path.Combine(Dir, "program01", "care", "tasks.json");
        public string Log => Path.Combine(Dir, "history", "care", "slot01.json");
        public void Dispose() { S.Dispose(); Alerts.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Due_counts_from_the_day_it_was_done_and_a_person_can_set_another_day()
    {
        using var r = new Rig();
        var id = r.Add().Task.Id;
        Assert.True(r.Get(id) is { State: "due", Days: 0, Last: null }, "due from today");
        Assert.True(r.S.Done(1, id, " Kim ", "New ones", "console") is { State: "later", Last: { Name: "Kim", Note: "New ones" } } v && v.Due == new DateOnly(2026, 2, 28), "a month later, in a short month");
        Assert.True(Assert.Throws<ArgumentException>(() => r.S.Done(1, id, "Kim", null, "console")).Message.Contains("already"), "once a day");
        r.S.Save(1, id, new CareChange(Every: 2, Unit: "week"));
        Assert.Equal(new DateOnly(2026, 2, 14), r.Get(id).Due, "another interval counts from the same day");
        r.S.Save(1, id, new CareChange(Start: new DateOnly(2026, 2, 5)));
        Assert.Equal(new DateOnly(2026, 2, 5), r.Get(id).Due, "a day a person set goes first");
        r.Now += TimeSpan.FromDays(2);
        Assert.Equal(new DateOnly(2026, 2, 16), r.S.Done(1, id, "Lee", null, "console").Due, "done early: counts from then");
        r.Now = new(2026, 2, 18, 0, 30, 0, TimeSpan.Zero);
        Assert.True(r.Get(id) is { State: "overdue", Days: -2 }, "overdue");
        r.S.Save(1, id, new CareChange(Enabled: false));
        Assert.Equal("off", r.Get(id).State, "off");
        Assert.True(r.S.Undo(1, r.S.History(1)[0].Id) is { Name: "Lee" } && r.S.Undo(1, "nope") == null && r.Get(id).Last!.Name == "Kim", "taken back");
        r.S.Dispose(); r.S = r.Make();
        Assert.True(r.Get(id) is { State: "off", Last.Name: "Kim" } && r.S.Problem(1) == null, "after a restart");
        Assert.True(r.S.Delete(1, id) != null && r.S.Delete(1, id) == null && !r.S.Has(1) && r.S.History(1).Single().Title == "Batteries", "deleted, its history stays");
    }

    [Test]
    public static void Wrong_input_is_refused()
    {
        using var r = new Rig();
        var id = r.Add().Task.Id;
        foreach (var c in new CareChange[] { new(" "), new(new string('x', 81)), new(Instructions: new string('x', 2001)), new(Every: 0), new(Every: 61), new(Unit: "year"), new(Start: new DateOnly(1, 1, 1)), new(Photo: "../x"), new(Photo: "A") }) Assert.Throws<ArgumentException>(() => r.S.Save(1, id, c));
        Assert.Equal("photo-1", r.S.Save(1, id, new(Photo: "photo-1")).Task.Photo, "a photo's id is kept"); Assert.True(r.S.Save(1, id, new(Photo: "")).Task.Photo == null, "and taken away");
        Assert.Throws<ArgumentException>(() => r.S.Save(1, null, new("x", Template: "nope"))); Assert.Throws<KeyNotFoundException>(() => r.S.Save(1, "nope", new("x"))); Assert.Throws<ArgumentException>(() => r.S.Save(3, null, new("x")));
        Assert.Throws<ArgumentException>(() => r.S.Done(1, id, " ", null, "console")); Assert.Throws<ArgumentException>(() => r.S.Done(1, id, new string('x', 61), null, "console")); Assert.Throws<KeyNotFoundException>(() => r.S.Done(2, id, "Kim", null, "console"));
        for (var i = 1; i < CareService.MaxTasks; i++) r.Add("t" + i);
        Assert.Throws<ArgumentException>(() => r.Add("one more"));
    }

    [Test]
    public static void One_reminder_a_room_the_day_after_then_weekly_and_over_when_done()
    {
        using var r = new Rig();
        r.Alerts.Raised += c => r.Raised.Add(c.Title);
        var a = r.Add("Batteries").Task.Id; var b = r.Add("Filter").Task.Id;
        r.S.Tick();
        Assert.True(r.Alert == null, "due today isn't overdue");
        r.Now = new(2026, 2, 1, 7, 59, 0, TimeSpan.Zero); r.S.Tick();
        Assert.True(r.Alert == null, "nobody is woken");
        r.Now += TimeSpan.FromMinutes(1); r.S.Tick();
        Assert.True(r.Alert is { Slot: 1, Count: 1 } x && x.Title == "Room 1: 2 care tasks are overdue" && x.Message.Contains("Filter: 1 day overdue"), r.Alert?.Message ?? "none");
        for (var i = 0; i < 6; i++) { r.Now += TimeSpan.FromDays(1); r.S.Tick(); }
        Assert.Equal(1, r.Alert!.Count, "not every day");
        r.S.Dispose(); r.S = r.Make(); r.S.Tick();
        Assert.Equal(1, r.Alert!.Count, "nor after a restart");
        r.Now += TimeSpan.FromDays(1); r.S.Tick();
        Assert.Equal(2, r.Alert!.Count, "but after a week");
        r.S.Done(1, a, "Kim", null, "console");
        Assert.True(r.Alert != null, "one is left");
        r.S.Done(1, b, "Kim", null, "console");
        Assert.True(r.Alert == null && r.Raised.Count == 1, "all done: it is over");
        r.S.Undo(1, r.S.History(1)[0].Id);
        Assert.True(r.Alert != null, "taken back: overdue again");
        r.S.Delete(1, b);
        Assert.True(r.Alert == null, "deleted");
    }

    [Test]
    public static void The_alert_goes_on_after_a_restart_and_nobody_is_told_twice()
    {
        using var r = new Rig();
        var file = Path.Combine(r.Dir, "alerts", "state.json"); var sent = new FakeDispatcher(); var told = 0;
        AlertEngine Engine() { var e = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), sent, file, () => r.Now, TimeZoneInfo.Utc); e.Raised += _ => told++; return e; }
        CareService Care(AlertEngine e) => new(r.P, r.Rooms, e, n => $"Room {n}", TimeZoneInfo.Utc, () => r.Now, autoStart: false);
        var id = r.Add().Task.Id; r.Now += TimeSpan.FromDays(1);
        string first;
        using (var e = Engine()) using (var c = Care(e)) { c.Tick(); first = e.Active().Single().Id; e.Acknowledge(first, "Sam"); }
        var before = sent.Sent.Count;
        Assert.True(before == 1 && told == 1, "told once: " + before);
        r.Now = r.Now.AddHours(-5);   // before 08:00: what goes on needs no hour
        using (var e = Engine()) using (var c = Care(e))
        {
            Assert.Equal(0, e.Active().Count, "not until it was looked at");
            c.Tick(); c.Tick();
            Assert.True(e.Active().Single() is { State: "active", AckBy: "Sam", Count: 1 } a && a.Id == first && e.History().Count == 1, "the same alert, still acknowledged");
            Assert.True(sent.Sent.Count == before && told == 1, "and silent");
            c.Done(1, id, "Kim", null, "console");
            Assert.True(e.Active().Count == 0 && sent.Sent.Count == before + 1, "whoever heard of it hears that it is over");
        }
        using (var e = Engine()) using (var c = Care(e)) { c.Tick(); Assert.Equal(0, e.Active().Count, "over is over"); }
    }

    [Test]
    public static void Suggestions_fit_the_devices_and_go_once_used()
    {
        using var r = new Rig();
        Assert.Equal("room", string.Join(",", r.S.Suggestions(1).Select(s => s.Template)), "without a model");
        r.Rooms.Save(1, new RoomModel("Board", "", null, [new("mic-1", "Lapel", "microphone"), new("mic-2", "Handheld", "microphone"), new("p", "Panel", "touchpanel"), new("d", "Amp", "dsp")]));
        var s = r.S.Suggestions(1);
        Assert.Equal("microphone,touchpanel,room", string.Join(",", s.Select(x => x.Template)), "by kind");
        Assert.Equal("Lapel,Handheld", string.Join(",", s[0].Devices), "which ones");
        foreach (var x in s) r.S.Save(1, null, new CareChange(x.Title, x.Instructions, x.Every, x.Unit, Template: x.Template));
        Assert.Equal(0, r.S.Suggestions(1).Count, "used");
    }

    [Test]
    public static void Damaged_files_start_again_and_the_last_time_is_never_trimmed()
    {
        using var r = new Rig();
        var id = r.Add().Task.Id; r.S.Done(1, id, "Kim", null, "console");
        var day = new DateOnly(2026, 1, 31);
        var many = Enumerable.Range(0, CareService.MaxDone + 50).Select(i => new CareDone("x" + i, "other", "Other", r.Now, "Lee", null, "console", day));
        var kept = r.S.History(1)[0];
        File.WriteAllText(r.Log, JsonSerializer.Serialize(new { done = new[] { kept }.Concat(many) }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        r.S.Reload(1);
        Assert.True(r.S.History(1, 5000).Count == CareService.MaxDone && r.Get(id).Last!.Name == "Kim", "trimmed: " + r.S.History(1, 5000).Count);
        File.WriteAllText(r.Tasks, "{ half"); r.S.Reload(1);
        Assert.True(!r.S.Has(1) && r.S.Problem(1)!.Contains(".bad") && File.Exists(r.Tasks + ".bad"), "said so, and kept");
        File.WriteAllText(r.Tasks, """{"tasks":[null,{"id":"a"},{"id":"b","title":"B","instructions":"","every":-1,"unit":"day","start":"2026-01-01"},{"id":"c","title":"C","instructions":"","every":1,"unit":"day","start":"2026-01-01"},{"id":"c","title":"Again","instructions":"","every":1,"unit":"day","start":"2026-01-01"}]}""");
        File.WriteAllText(r.Log, """{"done":[null,{"id":"x"}],"told":[null]}"""); r.S.Reload(1);
        Assert.True(r.S.List(1).Single().Task.Title == "C" && r.S.History(1).Count == 0, "nonsense is left out");
    }

    // ---------------------------------------------------------------- the server

    private const string Url = "/api/slots/1/care";
    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
    private static string Id(JsonElement j) => j.GetProperty("id").GetString()!;

    [Test]
    public static void Rest_keeps_to_permissions_and_slots()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        Assert.Equal(200, s.Post("/api/users", new { name = "tess", password = "a-long-password-1", role = "technician" }).Status, "a technician");
        using var tess = new SecClient(s); Assert.Equal(200, tess.Login("tess", "a-long-password-1"), "signed in");
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var two = new SecClient(s, Token(s, "admin", 2));
        var body = new { title = "Wipe <b>it", instructions = "Softly", every = 1, unit = "week", start = "2020-01-01", photo = "p-1" };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (tess, 403), (two, 403) }) Assert.Equal(want, c.Post(Url, body).Status, "adding");
        var made = prog.Post(Url, body);
        Assert.True(made.Status == 200 && made.Json.GetProperty("state").GetString() == "overdue" && made.Json.GetProperty("photo").GetString() == "p-1" && !made.Json.GetProperty("helpPage").GetBoolean(), "added: " + made.Text);
        var id = Id(made.Json);
        foreach (var bad in new object[] { new { title = 5 }, new { every = 1.5 }, new { start = "tomorrow" }, new { helpPage = "yes" }, new { unit = "year" } }) Assert.Equal(400, prog.Put($"{Url}/{id}", bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        Assert.True(prog.Put($"{Url}/{id}", new { helpPage = true }) is { Status: 403 } no && no.Text.Contains("person"), "a token can't show it to strangers");
        Assert.True(prog.Post(Url, new { title = "x", helpPage = true }).Status == 403 && prog.Put($"{Url}/nope", new { title = "x" }).Status == 404, "nor a new one");
        Assert.True(ro.Post($"{Url}/{id}/done", new { name = "Kim" }).Status == 403 && two.Post($"{Url}/{id}/done", new { name = "Kim" }).Status == 403 && tess.Post($"{Url}/{id}/done", new { }).Status == 400, "not everyone, not without a name");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        var done = tess.Post($"{Url}/{id}/done", new { name = "Kim", note = "All" });
        Assert.True(done.Status == 200 && done.Json.GetProperty("state").GetString() == "later" && done.Json.GetProperty("last").GetProperty("name").GetString() == "Kim", "a technician, also in a locked room: " + done.Text);
        s.Delete("/api/slots/1/lock");
        Assert.True(ro.Get(Url).Json.GetProperty("history").GetArrayLength() == 1 && two.Get(Url).Status == 403 && !two.Get("/api/health/care").Text.Contains("Wipe") && ro.Get("/api/health/care").Text.Contains("Wipe"), "read");
        var entry = Id(done.Json.GetProperty("last"));
        Assert.True(tess.Delete($"{Url}/done/{entry}").Status == 403 && prog.Delete($"{Url}/done/{entry}").Status == 200 && prog.Delete($"{Url}/done/{entry}").Status == 404, "taken back once");
        Assert.True(prog.Delete($"{Url}/{id}").Status == 200 && prog.Delete($"{Url}/{id}").Status == 404, "deleted");
        var feed = s.Get("/api/activity").Text;
        foreach (var a in new[] { "care.save", "care.done", "care.undo", "care.delete" }) Assert.True(feed.Contains(a), "in the feed: " + a);
        Assert.True(s.Get("/health.html").Text.Contains("tab-care") && s.Get("/help.html").Text.Contains("care.overdue") && s.Get("/api/alerts/config").Text.Contains("care.overdue"), "on the pages");
    }

    [Test]
    public static void On_the_qr_page_only_what_a_person_allowed_and_only_while_it_is_due()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        using var phone = new SecClient(s);
        var page = s.Post("/api/slots/1/help-page").Json.GetProperty("link").GetProperty("path").GetString()!;
        JsonElement? Part() => phone.Get(page + "/now").Json.GetProperty("sections").EnumerateArray().Where(x => Id(x) == "care").Select(x => (JsonElement?)x.GetProperty("data")).FirstOrDefault();
        var hidden = Id(s.Post(Url, new { title = "Hidden one", every = 1, unit = "week" }).Json);
        Assert.True(Part() == null, "nothing is there by itself");
        var made = s.Person.Post(Url, new { title = "Wipe the panel", instructions = "Softly", every = 1, unit = "week", helpPage = true });
        Assert.Equal(200, made.Status, "a person may: " + made.Text);
        var id = Id(made.Json);
        s.Person.Post(Url, new { title = "Not yet", every = 1, unit = "week", helpPage = true, start = "2100-01-01" });
        var other = Id(s.Person.Post("/api/slots/2/care", new { title = "Other room", helpPage = true }).Json);
        var tasks = Part()!.Value.GetProperty("tasks");
        Assert.True(tasks.GetArrayLength() == 1 && Id(tasks[0]) == id && tasks[0].GetProperty("when").GetString() == "Due today", "only that one: " + tasks.GetRawText());
        foreach (var no in new[] { hidden, other, "../x", "" }) Assert.Equal(404, phone.Post(page + "/care/done", new { task = no, name = "Kim" }).Status, "not theirs: " + no);
        Assert.Equal(400, phone.Post(page + "/care/done", new { task = id, name = " " }).Status, "a name"); Assert.Equal(400, phone.Post(page + "/care/done", new { task = id, name = new string('x', 61) }).Status, "a short one");
        Assert.Equal(200, phone.Post(page + "/care/done", new { task = id, name = "Kim <b>" }).Status, "ticked off");
        Assert.Equal(404, phone.Post(page + "/care/done", new { task = id, name = "Kim" }).Status, "once");
        var left = Part()!.Value;
        Assert.True(left.GetProperty("tasks").GetArrayLength() == 0 && !left.GetRawText().Contains("Kim"), "gone, and nobody's name: " + left.GetRawText());
        var h = s.Get(Url).Json.GetProperty("history")[0];
        Assert.True(h.GetProperty("name").GetString() == "Kim <b>" && h.GetProperty("source").GetString() == "help-page", "staff see who, and from where");
        Assert.True(s.Get("/api/activity").Text.Contains("QR code"), "in the feed");
        for (var i = 0; i < 12; i++) phone.Post(page + "/care/done", new { task = "x", name = "Kim" });
        Assert.Equal(429, phone.Post(page + "/care/done", new { task = "x", name = "Kim" }).Status, "only so often");
        s.Person.Put($"{Url}/{id}", new { helpPage = false });
        Assert.True(!phone.Get(page + "/now").Text.Contains("Wipe"), "taken off the page");
    }

    [Test]
    public static void Goes_along_with_an_export_and_over_mcp()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("care_tasks", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var ro = Token(s, "read-only"); var two = Token(s, "admin", 2);
        Assert.True(Ask(ro, new { action = "save", slot = 1, title = "x" }).Error && Ask(two, new { action = "save", slot = 1, title = "x" }).Error && Ask(s.Key, new { action = "save", title = "x" }).Error && Ask(s.Key, new { action = "nope", slot = 1 }).Error, "refused");
        var made = Ask(s.Key, new { action = "save", slot = 1, title = "Batteries", every = 2, unit = "week", start = "2026-01-05" });
        Assert.True(!made.Error && !JsonDocument.Parse(made.Text).RootElement.GetProperty("helpPage").GetBoolean(), made.Text);
        var id = Id(JsonDocument.Parse(made.Text).RootElement);
        Assert.True(Ask(s.Key, new { action = "done", slot = 1, id }).Error, "who?");
        Assert.True(Ask(s.Key, new { action = "done", slot = 1, id, name = "Kim" }) is { Error: false } d && d.Text.Contains("\"mcp\""), "done");
        Assert.True(Ask(ro, new { action = "list" }).Text.Contains("Batteries") && Ask(ro, new { action = "list", slot = 1 }).Text.Contains("suggestions") && !Ask(two, new { action = "list" }).Text.Contains("Batteries") && Ask(two, new { action = "list", slot = 1 }).Error, "listed, for whom it is");
        var zip = Path.Combine(s.Dir, "x.openvp");
        using (var fs = File.Create(zip)) new OpenVP.Core.Ops.ProcessorExporter(s.P.DataDirectory, s.P.Slots.Count, null).Export(fs);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Assert.True(z.Entries.Any(e => e.FullName.EndsWith("care/tasks.json")) && !z.Entries.Any(e => e.FullName.Contains("history/care")), "tasks yes, names only with the history");
        var fresh = Paths.TempData();
        using (var p = new Processor(fresh, 3))
        {
            new OpenVP.Core.Ops.ProcessorImporter(p, new SlotSnapshots(fresh), null, null).Apply(zip, new OpenVP.Core.Ops.ImportRequest());
            using var there = new CareService(p, autoStart: false);
            Assert.True(there.List(1).Single() is { Task.Title: "Batteries", Last: null }, "and imported");
        }
        Assert.True(!Ask(s.Key, new { action = "delete", slot = 1, id }).Error && s.Get(Url).Json.GetProperty("tasks").GetArrayLength() == 0, "deleted");
    }
}
