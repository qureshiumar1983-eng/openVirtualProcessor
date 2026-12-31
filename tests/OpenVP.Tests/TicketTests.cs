using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Tickets;
using OpenVP.Simpl;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>Tickets: when one is opened, updated and resolved, what a local listener in place of a ticket system gets, tries, templates, files, permissions and MCP.</summary>
public static class TicketTests
{
    /// <summary>Stands in for a ticket system on this computer. Nothing here ever talks to a real one.</summary>
    private sealed class Desk : IDisposable
    {
        public sealed record Got(string Method, string Url, string Body, Dictionary<string, string> Headers) { public JsonElement Json => JsonDocument.Parse(Body).RootElement; }
        private readonly HttpListener _l = new();
        private readonly List<Got> _all = new();
        public readonly int Port = IntegrationServiceTests.FreePort();
        public volatile int Status = 200;
        public volatile string Answer = """{"id":4711}""";
        public string Url => $"http://127.0.0.1:{Port}/desk";
        public Desk()
        {
            _l.Prefixes.Add($"http://127.0.0.1:{Port}/"); _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                    try
                    {
                        var c = await _l.GetContextAsync();
                        var body = await new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
                        lock (_all) _all.Add(new(c.Request.HttpMethod, c.Request.RawUrl!, body, c.Request.Headers.AllKeys.ToDictionary(k => k!, k => c.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase)));
                        c.Response.StatusCode = Status;
                        if (Status is >= 300 and < 400) c.Response.RedirectLocation = $"http://127.0.0.1:{Port}/elsewhere";
                        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Answer)); c.Response.Close();
                    }
                    catch { }
            });
        }
        public List<Got> All { get { lock (_all) return _all.ToList(); } }
        public string Events => string.Join(",", All.Select(g => g.Headers["X-OpenVP-Event"]));
        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    private const string Suite = """{"name":"x","tests":[{"name":"Lights","steps":[{"expect":"toggle_press","value":false,"timeoutMs":100}]}]}""";

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 3, 30, 0, TimeSpan.Zero);
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomCheckService Checks;
        public readonly SecretStore Secrets;
        public readonly AlertEngine Alerts;
        public readonly FakeDispatcher Sent = new();
        public readonly Desk Desk = new();
        public readonly List<string> Feed = new();
        public readonly RoomCheck Check;
        public TicketFacts Facts = new("Boardroom", "The display didn't turn on.", "Go through the steps.", "no-picture", "No picture", ["abcdefabcdef"]);
        public TicketService S;
        public Rig(bool on = true)
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Checks = new RoomCheckService(P, clock: () => Now);
            Check = Add("Night");
            Secrets = new SecretStore(Dir);
            Alerts = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), Sent, null, () => Now, TimeZoneInfo.Utc);
            S = Make();
            if (on) S.Save(new TicketSettingsChange { Enabled = true, Address = Desk.Url + "?key=abc", Secret = "shh", Headers = new() { ["Authorization"] = "Basic eA==" } });
        }
        public TicketService Make()
        {
            var s = new TicketService(P, Checks, Secrets, _ => Facts, Alerts, null, () => "http://openvp.local:8080", TimeZoneInfo.Utc, () => Now, autoStart: false);
            s.Happened += (a, _, _) => Feed.Add(a);
            return s;
        }
        public RoomCheck Add(string name) => Checks.Store.Add(1, new RoomCheck { Name = name, Suite = Suite }).Check;
        public RoomCheckRun Run(bool works, RoomCheck? c = null, string trigger = "schedule")
        {
            var slot = P.Slot(1);
            slot.ForceSignal(PanelControls.Resolve(slot, "toggle_press").Drive, SigValue.Box(!works));
            Thread.Sleep(30);
            Now += TimeSpan.FromHours(2);
            var r = Checks.RunAsync(new RoomCheckRequest(1, (c ?? Check).Id, Trigger: trigger)).GetAwaiter().GetResult();
            Assert.Equal(works ? "green" : "red", r.Status, r.Reason);
            return r;
        }
        public void Send() => S.SendDueAsync().GetAwaiter().GetResult();
        public Ticket One => S.List().First();
        public string File1 => Path.Combine(Dir, "history", "tickets", "tickets.json");
        public void Dispose() { S.Dispose(); Checks.Dispose(); Alerts.Dispose(); P.Dispose(); Desk.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void A_room_that_keeps_failing_gets_one_ticket_until_it_passes()
    {
        using var r = new Rig();
        r.Run(false); r.Run(false, trigger: "mcp"); r.Send();
        Assert.True(r.S.List().Count == 0 && r.Desk.All.Count == 0, "one failure, and an assistant's, aren't enough");
        r.Run(true); r.Run(false);
        Assert.Equal(0, r.S.List().Count, "a pass begins again");
        var run = r.Run(false); r.Send(); r.Send();
        var t = r.One;
        Assert.True(t is { Status: "open", Failures: 2, ExternalId: "4711", Delivery: { Created: true, Error: null } } && r.S.Waiting(t) == null, "open: " + t);
        var got = r.Desk.All.Single();
        Assert.True(got.Method == "POST" && got.Url == "/desk?key=abc" && got.Headers["Authorization"] == "Basic eA==" && got.Headers["X-OpenVP-Ticket"] == t.Id, "as asked: " + got.Url);
        Assert.True(WebhookSigner.Verify("shh", got.Headers["X-OpenVP-Timestamp"], Encoding.UTF8.GetBytes(got.Body), got.Headers["X-OpenVP-Signature"]), "signed");
        var b = got.Json;
        Assert.True(b.GetProperty("event").GetString() == "ticket.open" && b.GetProperty("ticket").GetString() == t.Id && b.GetProperty("title").GetString() == "Boardroom: The display didn't turn on." && b.GetProperty("playbook").GetProperty("id").GetString() == "no-picture"
            && b.GetProperty("evidence").GetProperty("runs")[0].GetProperty("report").GetString() == $"http://openvp.local:8080/api/slots/1/reports/{run.Id}" && b.GetProperty("evidence").GetProperty("problemReports").GetArrayLength() == 1 && b.GetProperty("likelyCause").ValueKind == JsonValueKind.Null, got.Body);
        Assert.True(r.Alerts.Active().Single() is { Kind: "ticket.open", Slot: 1 } a && r.Sent.Sent.Any(x => x.Note.Kind == "ticket.open" && x.Note.Facts.Any(f => f.Value.Contains(run.Id))), "through the channels");

        r.Run(false, trigger: "mcp"); r.Send();
        Assert.Equal(1, r.Desk.All.Count, "an assistant's failure doesn't update it");
        var other = r.Add("Morning");
        r.Run(false, other); r.Send();
        Assert.True(r.S.List().Count == 1 && r.One is { Failures: 3, Checks.Count: 2 } && r.Desk.All[^1].Json is var u && u.GetProperty("event").GetString() == "ticket.update" && u.GetProperty("externalId").GetString() == "4711", "another check: the same ticket");
        r.Run(true); r.Send();
        Assert.True(r.One.IsOpen && r.Desk.All.Count == 2, "one still fails");
        r.Run(true, other); r.Send(); r.Send();
        Assert.True(r.One is { Status: "resolved", Delivery.Closed: true } && r.One.Resolution!.Contains("works again") && r.Alerts.Active().Count == 0, r.One.Resolution!);
        Assert.Equal("ticket.open,ticket.update,ticket.resolve", r.Desk.Events, "three requests");
        Assert.Equal("ticket.open,ticket.resolve", string.Join(",", r.Feed), "in the feed");
        r.Run(false); r.Run(false);
        Assert.True(r.S.List().Count == 2 && r.One.Id != t.Id, "failing again: a new one");
    }

    [Test]
    public static void Off_or_for_other_slots_nothing_happens_and_updates_are_spaced()
    {
        using var r = new Rig(on: false);
        r.Run(false); r.Run(false); r.Run(false); r.Send();
        Assert.True(r.S.List().Count == 0 && r.Desk.All.Count == 0 && !File.Exists(r.File1), "off");
        r.S.Save(new() { Enabled = true, Slots = [2], AfterFailures = 1 });
        r.Run(false);
        Assert.Equal(0, r.S.List().Count, "another slot");
        r.S.Save(new() { Slots = [], UpdateMinutes = 300 });
        r.Run(false); r.Send();
        Assert.True(r.One.IsOpen && r.S.Waiting(r.One) == null && r.Desk.All.Count == 0, "without an address: alerts only");
        r.S.Save(new() { Address = r.Desk.Url }); r.Send();
        r.Run(false); r.Send();
        Assert.True(r.Desk.Events == "ticket.open" && r.S.Waiting(r.One) == "update", "an update waits");
        r.S.SetCause(1, r.One.Id, "The lamp. password=hunter22", "Claude"); r.Send();
        var c = r.Desk.All[^1].Json.GetProperty("likelyCause");
        Assert.True(r.Desk.Events == "ticket.open,ticket.update" && c.GetProperty("aiWritten").GetBoolean() && c.GetProperty("label").GetString() == TicketBody.AiLabel && r.Desk.All[^1].Json.GetProperty("text").GetString()!.Contains(TicketBody.AiLabel + ": The lamp."), "a note doesn't");
        Assert.True(!r.Desk.All[^1].Body.Contains("hunter22"), "without the password");
        r.Run(false); r.Send(); Assert.Equal(2, r.Desk.All.Count, "2 hours later: not yet");
        r.Now += TimeSpan.FromHours(4); r.Send(); r.Send(); Assert.Equal(3, r.Desk.All.Count, "then once");
        r.S.Save(new() { Enabled = false });
        Assert.Equal(0, r.Alerts.Active().Count, "turned off: no alert is left over");
    }

    [Test]
    public static void What_does_not_arrive_is_tried_again_also_after_a_restart()
    {
        using var r = new Rig();
        r.Desk.Status = 503;
        r.Run(false); r.Run(false); r.Send(); r.Send();
        Assert.True(r.Desk.All.Count == 1 && r.One.Delivery is { Tries: 1, GaveUp: false, Error: not null }, "waits before the next try");
        r.Now += TimeSpan.FromSeconds(11); r.Send();
        Assert.Equal(2, r.Desk.All.Count, "after a pause");
        r.S.Dispose(); r.S = r.Make();
        Assert.True(r.One is { IsOpen: true, Delivery.Tries: 2 } && r.S.Settings.Enabled, "kept");
        r.Desk.Status = 200; r.Now += TimeSpan.FromMinutes(1); r.Send(); r.Send();
        Assert.True(r.Desk.All.Count == 3 && r.Desk.All.Select(g => g.Headers["X-OpenVP-Ticket"]).Distinct().Count() == 1 && r.One.ExternalId == "4711", "arrived once, always the same id");

        r.Desk.Status = 400; r.Run(false); r.Send();
        r.Now += TimeSpan.FromDays(1); r.Send();
        Assert.True(r.Desk.All.Count == 4 && r.One.Delivery.GaveUp && r.Feed.Contains("ticket.failed"), "a no is a no");
        r.Desk.Status = 302; r.S.SendAgain(1, r.One.Id); r.Send();
        Assert.True(r.Desk.All.Count == 5 && r.Desk.All.All(g => g.Url.StartsWith("/desk")) && r.One.Delivery.GaveUp, "not redirected, with the login");
        r.Desk.Status = 200; r.S.SendAgain(1, r.One.Id); r.Send();
        Assert.True(r.One.Delivery is { GaveUp: false, Error: null }, "sent again");
        Assert.True(r.S.SendAgain(2, r.One.Id) == null && r.S.SetCause(1, "nope", "x", "y") == null, "only its own slot");

        r.S.Save(new() { Address = $"http://127.0.0.1:{r.Desk.Port}/new" }); r.Send();
        Assert.True(r.Desk.All[^1].Url == "/new" && r.Desk.All[^1].Json is var j && j.GetProperty("event").GetString() == "ticket.open" && j.GetProperty("externalId").ValueKind == JsonValueKind.Null, "another system never gets the old number");
    }

    [Test]
    public static void A_room_that_recovers_before_anybody_was_told_sends_nothing()
    {
        using var r = new Rig();
        r.Desk.Status = 500;
        r.Run(false); r.Run(false); r.Send();
        r.Run(true); r.Desk.Status = 200; r.Now += TimeSpan.FromHours(3); r.Send();
        Assert.True(r.Desk.All.Count == 1 && r.One is { IsOpen: false, Delivery.Error: not null } && r.S.Waiting(r.One) == null, "nothing to resolve");
        r.Run(false); r.Run(false); r.Send();
        r.Checks.Store.Delete(1, r.Check.Id); r.Send();
        Assert.True(r.One is { IsOpen: false } t && t.Resolution!.Contains("nobody knows"), "a deleted check isn't a room that works");
        Assert.Equal("ticket.open,ticket.open,ticket.resolve", r.Desk.Events, "sent");
    }

    [Test]
    public static void Templates_are_filled_in_as_json_and_bad_ones_refused()
    {
        using var r = new Rig();
        // The untested example in the docs, sent only to the listener on this computer.
        var example = JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.RepoRoot, "docs", "tickets-connectwise-example.json"))).RootElement;
        Assert.True(example.GetProperty("_about").GetString()!.StartsWith("UNTESTED EXAMPLE"), "says what it is");
        r.S.Save(new() { UpdateMinutes = 0, IdField = "data.no", Requests = example.GetProperty("requests").Deserialize<Dictionary<string, TicketRequest?>>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) });
        r.Desk.Answer = """{"data":{"no":"T-1#2"}}""";
        r.Facts = r.Facts with { Room = "A \"b\", {{slot}} <x>\n}", Reason = "\"},{\"summary\":\"no" };
        r.Run(false); r.Run(false); r.Send(); r.Run(false); r.Send(); r.Run(true); r.Send();
        var all = r.Desk.All;
        Assert.Equal("/desk/service/tickets?key=abc,/desk/service/tickets/T-1%232/notes?key=abc,/desk/service/tickets/T-1%232/notes?key=abc", string.Join(",", all.Select(g => g.Url)), "addresses");
        Assert.True(all[0].Json.EnumerateObject().Count() == 4 && all[0].Json.GetProperty("summary").GetString()!.Contains("{{slot}}") && all[0].Json.GetProperty("board").GetProperty("name").GetString() == "YOUR SERVICE BOARD", all[0].Body);
        Assert.True(all[2].Json.GetProperty("resolutionFlag").GetBoolean() && all[2].Json.GetProperty("text").GetString()!.Contains("works again"), all[2].Body);

        TicketRequest Req(string body, string path = "", string method = "POST") => new() { Method = method, Path = path, Body = JsonDocument.Parse(body).RootElement };
        var t = r.One;
        Assert.Equal("""{"n":1,"s":"slot 1","none":null,"list":["ticket.open",true]}""", Encoding.UTF8.GetString(TicketBody.Build(Req("""{"n":"{{slot}}","s":"slot {{ slot }}","none":"{{capture}}","list":["{{event}}",true]}"""), "open", t, null, "h", r.Now, TimeZoneInfo.Utc)), "kinds");
        foreach (var (evt, bad) in new[] { ("open", Req("{}", "/x/{{externalId}}")), ("update", Req("{}", "/x/{{room}}")), ("update", Req("{}", "/../x")), ("update", Req("{}", "/x?y=1")), ("update", Req("{}", "x")), ("open", Req("""{"a":["{{nope}}"]}""")), ("open", Req("5")), ("open", Req("{}", "", "DELETE")), ("close", Req("{}")) })
            Assert.Throws<ArgumentException>(() => r.S.Save(new() { Requests = new() { [evt] = bad } }));
        foreach (var bad in new TicketSettingsChange[] { new() { Address = "ftp://x" }, new() { Address = "http://me:pw@x/" }, new() { AfterFailures = 0 }, new() { Slots = [9] }, new() { IdField = "a..b" }, new() { Headers = new() { ["X-OpenVP-Signature"] = "x" } }, new() { Headers = new() { ["Host"] = "x" } }, new() { Headers = new() { ["A"] = "x\r\nB: y" } } })
            Assert.Throws<ArgumentException>(() => r.S.Save(bad));
        foreach (var no in new[] { """{"id":".."}""", """{"id":"a/b"}""", """{"id":{}}""", """{"no":1}""", "[1]", "<html>", "", """{"id":true}""" }) Assert.True(TicketBody.IdIn(no, "id") == null, no);
        Assert.Equal("12", TicketBody.IdIn("""{"id":12}""", "id"), "a number");
    }

    [Test]
    public static void Without_a_number_changes_that_need_one_are_not_sent_and_damaged_files_start_again()
    {
        using var r = new Rig();
        r.Desk.Answer = "ok";
        r.S.Save(new() { UpdateMinutes = 0, Requests = new() { ["update"] = new() { Path = "/{{externalId}}" } } });
        r.Run(false); r.Run(false); r.Send(); r.Run(false); r.Send();
        Assert.True(r.Desk.All.Count == 1 && r.One is { ExternalId: null, Delivery: { Created: true, GaveUp: true } } && r.One.Delivery.Error!.Contains("number"), "says so: " + r.One.Delivery.Error);
        r.S.Dispose();
        File.WriteAllText(r.File1, "{ half");
        r.S = r.Make();
        Assert.True(r.S.List().Count == 0 && r.S.Problem != null && File.Exists(r.File1 + ".bad"), "damaged");
        File.WriteAllText(r.File1, """{"tickets":[null,{"id":"../../x","slot":1},{"id":"0123456789ab","slot":9},{"id":"0123456789ab","slot":1,"checks":[null],"runs":[{"id":"../x","check":"y"}],"delivery":null}]}""");
        r.S.Reload();
        Assert.True(r.S.List().Single() is { Id: "0123456789ab", Room: "Slot 1", Runs.Count: 0, Checks.Count: 0 }, "nonsense is left out");
    }

    // ---------------------------------------------------------------- the server

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rest_and_mcp_keep_to_permissions_slots_and_the_ai_label()
    {
        using var desk = new Desk();
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var two = new SecClient(s, Token(s, "admin", 2));
        const string settings = "/api/tickets/settings";
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (prog, 403), (two, 403) })
        {
            Assert.Equal(want, c.Get(settings).Status, "settings"); Assert.Equal(want, c.Put(settings, new { enabled = true }).Status, "changing them");
            Assert.Equal(want, c.Post("/api/tickets/test", new { }).Status, "a test"); Assert.Equal(want, c.Get("/api/tickets/preview").Status, "the preview");
        }
        Assert.Equal(400, s.Post("/api/tickets/test").Status, "no address yet"); Assert.Equal(400, s.Put(settings, new { afterFailures = "x" }).Status, "wrong type");
        var saved = s.Put(settings, new { enabled = true, afterFailures = 1, address = desk.Url + "/topsecretpath?sig=verysecret", secret = "sign-me-well", headers = new { Authorization = "Basic c2VjcmV0" } });
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("hasAddress").GetBoolean() && !new[] { "topsecretpath", "verysecret", "sign-me-well", "c2VjcmV0" }.Any(saved.Text.Contains), "never shown: " + saved.Text);
        Assert.True(!File.ReadAllText(Path.Combine(s.Dir, "tickets.json")).Contains("secret", StringComparison.OrdinalIgnoreCase), "nor in the settings file");
        Assert.True(s.Post("/api/tickets/test") is { Status: 200 } test && test.Json.GetProperty("externalId").GetString() == "4711" && desk.All.Single().Json.GetProperty("event").GetString() == "ticket.test", "a test");

        var check = s.Post("/api/slots/1/checks", new { name = "Night", suite = JsonDocument.Parse(Suite.Replace("false", "true")).RootElement });
        Assert.True(check.Status is 200 or 201, "a check: " + check.Text);
        var checkId = check.Json.TryGetProperty("check", out var ck) ? ck.GetProperty("id").GetString() : check.Json.GetProperty("id").GetString();
        s.Post($"/api/slots/1/checks/{checkId}/run");
        JsonElement List(Func<string, (int, JsonElement Json, string)> get) => get("/api/tickets").Json.GetProperty("tickets");
        for (var i = 0; i < 100 && (List(s.Get).GetArrayLength() == 0 || List(s.Get)[0].GetProperty("lastSent").ValueKind == JsonValueKind.Null); i++) Thread.Sleep(100);
        var t = List(s.Get)[0]; var id = t.GetProperty("id").GetString()!; var url = $"/api/slots/1/tickets/{id}";
        Assert.True(t.GetProperty("externalId").GetString() == "4711" && desk.Events == "ticket.test,ticket.open", "opened and sent by itself: " + t.GetRawText());
        Assert.True(List(ro.Get).GetArrayLength() == 1 && List(two.Get).GetArrayLength() == 0 && two.Get(url).Status == 403 && ro.Get("/api/slots/2/tickets/" + id).Status == 404 && s.Get("/api/tickets?status=x").Status == 400, "only their slots");
        var ev = ro.Get(url);
        Assert.True(ev.Status == 200 && ev.Json.GetProperty("runs")[0].GetProperty("result").GetProperty("failedTests")[0].GetProperty("name").GetString() == "Lights", "the evidence: " + ev.Text);
        Assert.Equal(200, s.Get(t.GetProperty("report").GetString()!).Status, "the report is there");
        Assert.True(ro.Post(url + "/send", new { }).Status == 403 && two.Post(url + "/send", new { }).Status == 403 && prog.Post(url + "/send", new { }).Status == 200, "sending again");

        (bool Error, string Text) Ask(string key, object args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("room_tickets", args.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(args))).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(ro.Bearer!, new { }).Text.Contains(id) && !Ask(two.Bearer!, new { }).Text.Contains(id) && Ask(two.Bearer!, new { action = "read", slot = 1, id }).Error && Ask(ro.Bearer!, new { action = "read", slot = 1, id }).Text.Contains("failedTests"), "read over MCP");
        foreach (var (key, args) in new (string, object)[] { (ro.Bearer!, new { action = "note", slot = 1, id, cause = "x" }), (two.Bearer!, new { action = "note", slot = 1, id, cause = "x" }), (s.Key, new { action = "note", slot = 1, id }), (s.Key, new { action = "note", slot = 1, id = "nope", cause = "x" }), (s.Key, new { action = "close", slot = 1, id }) })
            Assert.True(Ask(key, args).Error, "refused: " + args);
        var note = Ask(s.Key, new { action = "note", slot = 1, id, cause = "Nothing presses it." });
        Assert.True(!note.Error && note.Text.Contains("aiWritten") && note.Text.Contains("(MCP)"), note.Text);
        for (var i = 0; i < 100 && !desk.Events.EndsWith("ticket.update"); i++) Thread.Sleep(100);
        Assert.True(desk.All[^1].Json.GetProperty("likelyCause").GetProperty("aiWritten").GetBoolean(), "sent, and marked: " + desk.Events);
        var feed = s.Get("/api/activity").Text;
        foreach (var a in new[] { "ticket.settings", "ticket.open", "ticket.note", "ticket.send", "ticket.test" }) Assert.True(feed.Contains(a), "in the feed: " + a);

        var zip = Path.Combine(s.Dir, "x.openvp");
        using (var fs = File.Create(zip)) new ProcessorExporter(s.P.DataDirectory, s.P.Slots.Count, null).Export(fs);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Assert.True(z.Entries.Any(e => e.FullName.EndsWith("/tickets.json")) && !z.Entries.Any(e => e.FullName.Contains("history/tickets")), "the settings go along, the tickets only with the history");
        Assert.True(s.Get("/alerts.html").Text.Contains("pane-tickets") && s.Get("/help.html").Text.Contains("ticket.open") && s.Get("/api/alerts/config").Text.Contains("ticket.open"), "on the pages");
    }

    [Test]
    public static void An_assistant_may_only_write_on_a_slot_marked_for_testing()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        var r = c.CallToolAsync("room_tickets", new Dictionary<string, object?> { ["action"] = "note", ["slot"] = 1, ["id"] = "0123456789ab", ["cause"] = "x" }).GetAwaiter().GetResult();
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(r.IsError == true && string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)).Contains("marked for AI testing"), "the test-slot rule");
    }
}
