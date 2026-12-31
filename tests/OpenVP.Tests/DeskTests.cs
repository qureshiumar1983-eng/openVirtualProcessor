using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Desk;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;
using OpenVP.Core.Tickets;
using OpenVP.Core.Troubleshooting;
using OpenVP.Simpl;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>The service desk: what is in the queue, when something is really over, who and notes, files, and on real servers and a hub who may do what.</summary>
public static class DeskTests
{
    private sealed class FakeRoom : IPlaybookRoom
    {
        public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names) => new(new Dictionary<string, object>(), names.ToList(), true);
        public string? Control(PlaybookSituation where, string name) => null;
    }
    private sealed class NoExecutor : IPlaybookExecutor { public Task<PlaybookActOutcome> RunAsync(PlaybookActRequest r, CancellationToken c) => Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Failed, "")); }

    internal sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly RoomCheckService Checks;
        public readonly RoomModels Rooms;
        public readonly DeviceFaultEngine Faults;
        public readonly ProblemReportService Problems;
        public readonly TicketService Tickets;
        public readonly PlaybookEngine Engine;
        public readonly FixMemoryService Fixes;
        public readonly RoomStatusService Status;
        public readonly RoomCheck Check;
        public readonly ErrorTableLink Link;
        public readonly PortChannel Port;
        public readonly NextSteps Next;
        public DeskService S;
        public Rig(bool tickets = false)
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog"); Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            var tables = new ErrorTableStore(Dir);
            tables.Save(new ErrorTable { Id = "acme", Name = "T", Terminators = ["\\r"], Rules = [new ErrorRule { Code = "ERR 04", Match = "ERR 04", Title = "Filter clogged", Action = "Clean the filter", Audience = FaultAudience.User }], ClearedBy = [new ErrorReply { Match = "ERR 00" }] });
            Faults = new DeviceFaultEngine(P, tables, null, () => Now);
            Link = P.Slot(1).Io.ErrorTables.Add(new ErrorTableLink { Name = "Projector", Kind = "com", Target = "COM-01", TableId = "acme" });
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Port = P.Slot(1).Io.Ports.Open("COM-01", "COM-01", _ => { });
            Checks = new RoomCheckService(P, clock: () => Now);
            Rooms = new RoomModels(P);
            Problems = new ProblemReportService(P, Rooms, null, Faults, clock: () => Now);
            var store = new PlaybookStore(Dir);
            Engine = new PlaybookEngine(store, new FakeRoom(), new NoExecutor(), null, null, () => Now, autoTick: false);
            Status = new RoomStatusService(P, Checks, Rooms, clock: () => Now, zone: TimeZoneInfo.Utc);
            Next = new NextSteps(P, Checks, Rooms, Engine, new Troubleshooter(P, Rooms, Engine, Faults, () => Now));
            Tickets = new TicketService(P, Checks, new SecretStore(Dir), TicketService.FromRoom(Status, Next), clock: () => Now, zone: TimeZoneInfo.Utc, autoStart: false);
            if (tickets) Tickets.Save(new TicketSettingsChange { Enabled = true, AfterFailures = 1 });
            Fixes = new FixMemoryService(P, Problems, Tickets, Engine, clock: () => Now);
            Check = Checks.Store.Add(1, new RoomCheck { Name = "Night", Suite = """{"name":"x","tests":[{"name":"Lights","steps":[{"expect":"toggle_press","value":false,"timeoutMs":100}]}]}""" }).Check;
            S = Make();
        }
        public DeskService Make() => new(P, Problems, Tickets, Status, Checks, Next, Faults, Engine, Fixes, Rooms, clock: () => Now);
        public void Run(bool works)
        {
            var slot = P.Slot(1);
            slot.ForceSignal(PanelControls.Resolve(slot, "toggle_press").Drive, SigValue.Box(!works)); Thread.Sleep(30);
            Now += TimeSpan.FromMinutes(1);
            Assert.Equal(works ? "green" : "red", Checks.RunAsync(new RoomCheckRequest(1, Check.Id)).GetAwaiter().GetResult().Status, "the check");
            Now += TimeSpan.FromMinutes(1);
        }
        public void Says(string reply) { Port.RecordRx(reply + "\r"); Assert.True(Faults.Flush(TimeSpan.FromSeconds(5)), "decoded"); }
        public DeskItem? Of(string kind) => S.Queue().SingleOrDefault(i => i.Kind == kind);
        public string File1 => Path.Combine(Dir, "desk", "desk.json");
        public void Dispose() { Fixes.Dispose(); Tickets.Dispose(); Engine.Dispose(); Problems.Dispose(); Status.Dispose(); Checks.Dispose(); Faults.Dispose(); Rooms.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void One_queue_of_everything_open_with_playbooks_and_what_fixed_it_before()
    {
        using var r = new Rig();
        Assert.Equal(0, r.S.Queue().Count, "nothing wrong");
        r.Fixes.Add(new(2, "no-picture", Fix: "cable"), "Sam");
        r.Now += TimeSpan.FromHours(3);
        r.Says("ERR 04"); r.Problems.Report(new ProblemRequest(1, "no-picture", "It went <b>dark", "Kim")); r.Run(false);
        var q = r.S.Queue();
        Assert.Equal("room,report,fault", string.Join(",", q.Select(i => i.Kind)), "the order");
        Assert.True(q[1] is { Playbook.Id: "no-picture", Before: "Seen once with this symptom, whatever the device: 1 fixed by a cable." } && q[1].Details.Any(d => d.Contains("dark")) && q[1].Details.Any(d => d.Contains("Clean the filter")), "a report: " + JsonSerializer.Serialize(q[1]));
        Assert.True(q[0].Evidence.Any(e => e.Url!.StartsWith("/api/slots/1/reports/")) && q[0].Title.Length > 0, "a room, with the failed check: " + q[0]);
        Assert.True(q[2].Title == "Projector: Filter clogged" && q[2].Details.Contains("Clean the filter"), "a fault: " + q[2]);
        Assert.True(r.S.Queue(n => n == 2).Count == 0, "only the rooms the caller may see");
        using var t = new Rig(tickets: true);
        t.Run(false);
        Assert.Equal("ticket", string.Join(",", t.S.Queue().Select(i => i.Kind)), "a room with a ticket is listed once");
        Assert.True(t.S.Proof("ticket", 1, "x", t.S.Queue()[0].Ref) is { Gone: false }, "still open");
        var id = t.S.Queue()[0]; t.S.Close(1, id.Id, null, "setting", null, null, "Sam"); t.Run(true);
        Assert.True(t.S.Queue().Count == 0 && t.S.Proof("ticket", 1, id.Id, id.Ref) is { Gone: true } && t.Fixes.List().Single() is { Source: "ticket", Worked: true, Fix: "setting" }, "resolved by the check, and counted once: " + JsonSerializer.Serialize(t.Fixes.List()));
    }

    [Test]
    public static void Only_proof_ends_what_a_check_or_a_device_can_prove()
    {
        using var r = new Rig();
        r.Says("ERR 04"); r.Run(false);
        var (fault, room) = (r.Of("fault")!, r.Of("room")!);
        Assert.True(r.S.Close(1, fault.Id, "worn-part", "cleaned", "Blew it out", null, "Sam") is { Closed: false, Item.Fixed.By: "Sam" }, "called fixed");
        Assert.True(r.Of("fault") is { Fixed: not null } && r.S.Queue()[^1].Kind == "fault" && r.S.Proof("fault", 1, fault.Id, fault.Ref) is { Gone: false }, "but still there, at the end");
        r.Now += TimeSpan.FromMinutes(10); r.Says("ERR 04");
        Assert.True(r.Of("fault") is { Fixed: null } back && back.Notes[^1].Text.Contains("wasn't fixed") && r.Fixes.List().Single() is { Fix: "cleaned", Worked: false }, "the device says it again: open, and the fix didn't help");
        r.Says("ERR 00");
        Assert.True(r.Of("fault") == null && r.S.Proof("fault", 1, fault.Id, fault.Ref) is { Gone: true }, "over when the device says so");

        r.S.Close(1, room.Id, "setting", "setting", null, null, "Sam"); r.Run(false);
        Assert.True(r.Of("room") is { Fixed: null } && r.S.Proof("room", 1, room.Id, null) is { Gone: false }, "the check failed again");
        r.S.Close(1, room.Id, "cable", "cable", null, null, "Sam"); r.Run(true);
        Assert.True(r.Of("room") == null && r.S.Proof("room", 1, room.Id, null) is { Gone: true }, "the check passed");
        Assert.True(r.Fixes.Look(new() { Slot = 1, AlertKind = AlertKinds.CheckFailed }) is { Seen: 1, Fixed: 1 } c && c.Text.Contains("fixed by a cable") && c.Text.Contains("a changed setting once"), "one incident, two tries: " + r.Fixes.Look(new() { Slot = 1, AlertKind = AlertKinds.CheckFailed })?.Text);
        r.P.Slot(1).Stop();
        Assert.True(r.Of("room") is { Playbook.Id: "program-stopped", Since: null }, "a program that stopped");

        r.Now += TimeSpan.FromHours(1);
        var report = r.Problems.Report(new ProblemRequest(1, "no-sound", null, "Kim")).Report!;
        var item = r.Of("report")!;
        Assert.True(r.S.Close(1, item.Id, null, "cable", null, false, "Sam") is { Closed: false } && r.Of("report")!.Notes[^1].Text.Contains("didn't help") && r.S.Proof("report", 1, item.Id, item.Ref).Gone == null, "a try that didn't help closes nothing");
    }

    [Test]
    public static void Who_looks_after_it_and_notes_stay_with_the_same_thing_only()
    {
        using var r = new Rig();
        r.Says("ERR 04"); r.Problems.Report(new ProblemRequest(1, "no-picture", null, "Kim"));
        var id = r.Of("fault")!.Id;
        Assert.True(r.S.Assign(1, id, " Kim \n") is { Assignee: "Kim" } && r.S.Note(1, id, "Ordered a filter", "Sam")!.Notes.Single().By == "Sam" && r.S.Assign(2, id, "x") == null && r.S.Assign(1, "nope", "x") == null, "kept");
        Assert.True(r.S.Note(1, r.Of("report")!.Id, "Called them", "Sam") != null && r.Problems.Store.List(1)[0].Notes.Single().Text == "Called them", "a report has its own notes");
        foreach (var bad in new Action[] { () => r.S.Note(1, id, " ", "Sam"), () => r.S.Assign(1, id, new string('x', 61)), () => r.S.Close(1, id, null, "magic", null, null, "Sam"), () => r.S.Close(1, id, null, null, null, false, "Sam") }) Assert.Throws<ArgumentException>(bad);
        r.S = r.Make();
        Assert.True(r.Of("fault") is { Assignee: "Kim", Notes.Count: 1 }, "after a restart");
        r.Now += TimeSpan.FromMinutes(10); r.Says("ERR 00"); r.Now += TimeSpan.FromMinutes(10); r.Says("ERR 04");
        Assert.True(r.Of("fault")!.Assignee == "Kim", "back soon: the same");
        r.Says("ERR 00"); r.Now += TimeSpan.FromHours(3); r.Says("ERR 04");
        Assert.True(r.Of("fault") is { Assignee: null, Notes.Count: 0 }, "back later: another one");
        Assert.True(r.S.Assign(1, id, "") is { Assignee: null }, "taken back");
        File.WriteAllText(r.File1, "{ half"); r.S = r.Make();
        Assert.True(r.S.Queue().Count == 2 && r.S.Problem!.Contains(".bad"), "damaged");
    }

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
    private static JsonElement First(JsonElement d) => d.GetProperty("items")[0];

    [Test]
    public static void Rest_mcp_and_the_hub_keep_to_permissions_and_slots()
    {
        using var s = new OpsTestServer(); s.LoadSample(1); s.LoadSample(2);
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var two = new SecClient(s, Token(s, "admin", 2)); using var prog = new SecClient(s, Token(s, "programmer"));
        s.Post("/api/slots/1/problems", new { what = "no-picture", text = "Dark" });
        var item = First(ro.Get("/api/desk").Json); var id = item.GetProperty("id").GetString(); var url = "/api/slots/1/desk/" + id;
        Assert.True(item.GetProperty("playbook").GetProperty("id").GetString() == "no-picture" && two.Get("/api/desk").Json.GetProperty("items").GetArrayLength() == 0 && none.Get("/api/desk").Status == 401, "read: " + item);
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403) }) foreach (var a in new[] { "assign", "note", "close" }) Assert.Equal(want, c.Post($"{url}/{a}", new { to = "x", text = "x" }).Status, a);
        Assert.True(two.Get(url).Status == 403 && ro.Get(url).Status == 200 && ro.Get(url + "x").Status == 404 && prog.Post("/api/slots/2/desk/" + id + "/assign", new { to = "x" }).Status == 404, "its own room");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.True(prog.Post(url + "/assign", new { to = "Kim" }).Json.GetProperty("assignee").GetString() == "Kim" && prog.Post(url + "/note", new { text = "secret words" }).Status == 200 && prog.Post(url + "/note", new { text = 5 }).Status == 400, "in a locked room too");
        s.Delete("/api/slots/1/lock");

        // Read aloud: only the steps for someone in the room, whoever asks.
        var talk = prog.Post("/api/slots/1/playbooks/sessions", new { playbookId = "no-picture", situation = new { symptoms = new[] { "no-picture" } }, @as = "user" });
        Assert.Equal("user", talk.Json.GetProperty("caller").GetString(), "as the person in the room");

        (bool Error, string Text) Ask(string address, string key, string tool, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(address + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(s.Url, ro.Bearer!, "service_desk", new()).Text.Contains("Kim") && !Ask(s.Url, two.Bearer!, "service_desk", new()).Text.Contains("Dark") && Ask(s.Url, ro.Bearer!, "service_desk", new() { ["action"] = "note", ["slot"] = 1, ["id"] = id, ["text"] = "x" }).Error, "an assistant");

        // ---- the hub, with this site and one that is offline
        var dir = Directory.CreateTempSubdirectory("openvp-hubdesk").FullName; var hubUrl = "http://127.0.0.1:" + IntegrationServiceTests.FreePort();
        var app = OpenVP.Server.HubCommand.Create([$"--urls={hubUrl}", $"--Hub:DataDirectory={dir}"]); app.StartAsync().GetAwaiter().GetResult();
        try
        {
            var hub = (OpenVP.Hub.HubServices)app.Services.GetService(typeof(OpenVP.Hub.HubServices))!;
            hub.Store.AddSite("Away");
            Assert.Equal(200, s.Post("/api/hub-link/enroll", new { url = hubUrl, code = hub.Store.AddSite("Torys").Code, scope = "read-only", slots = new[] { 1 } }).Status, "enroll");
            Assert.Eventually(() => hub.Sessions.Online("torys") != null, "connected", 8000);
            using var admin = new SecClient(s, hub.AdminKey, hubUrl);
            var d = admin.Get("/admin/api/desk").Json;
            Assert.True(d.GetProperty("total").GetInt32() == 1 && First(d).GetProperty("title").GetString() == "There's no picture" && First(d).GetProperty("site").GetString() == "torys" && First(d).GetProperty("assignee").GetString() == "Kim" && d.GetProperty("missing")[0].GetProperty("siteName").GetString() == "Away", "one queue, and who isn't in it: " + d);
            var reader = hub.Store.AddPerson("Reader", "read-only", ["torys"]).Token; var other = hub.Store.AddPerson("Other", "programmer", ["away"]).Token;
            Assert.True(Ask(hubUrl, reader, "get_fleet_desk", new()).Text.Contains("no picture") && !Ask(hubUrl, other, "get_fleet_desk", new()).Text.Contains("no picture"), "their sites only");
            var at = $"/admin/api/desk/torys/1/{id}";
            Assert.True(admin.Post(at + "/assign", new { to = "Lee" }) is { Status: 502 } no && no.Text.Contains("AlertAck") && admin.Post(at + "/delete", new { }).Status == 404 && ro.Get(url).Json.GetProperty("assignee").GetString() == "Kim", "a site that only lets the hub read says no");
            s.Put("/api/hub-link", new { scope = "technician" });
            Assert.Eventually(() => hub.Sessions.Online("torys")?.Scope == "technician", "raised", 8000);
            Assert.True(admin.Post(at + "/assign", new { to = "Lee" }) is { Status: 200 } yes && yes.Text.Contains("Lee"), "a technician's access is enough, and the slot needn't be marked for testing: nothing in the room changes");
            var tech = hub.Store.AddPerson("Tech", "technician", ["torys"]).Token;
            Assert.True(!Ask(hubUrl, tech, "service_desk", new() { ["site"] = "torys", ["slot"] = 1, ["action"] = "note", ["id"] = id, ["text"] = "On my way" }).Error, "a note through the hub");
            var press = Ask(hubUrl, tech, "control_slot", new() { ["site"] = "torys", ["slot"] = 1, ["action"] = "restart" });
            Assert.True(press.Error && press.Text.Contains("Allow AI testing"), "what touches the room still needs the mark: " + press.Text);
            var t = admin.Post("/admin/api/talk/torys/1", new { playbook = "no-picture", symptom = "no-picture" });
            Assert.True(t.Status == 200 && t.Json.GetProperty("caller").GetString() == "user", "read aloud from the hub: " + t.Text);
            Assert.True(admin.Post($"/admin/api/talk/torys/1/{t.Json.GetProperty("id").GetString()}", new { seq = 0, action = "stop" }).Status == 200 && new SecClient(s, "wrong", hubUrl).Get("/admin/api/desk").Status == 401, "stopped");
            // What fixed what, over the same link.
            s.Post("/api/fixes/sharing"); s.Post("/api/slots/1/fixes", new { symptom = "no-picture", fix = "cable" }); s.Put("/api/fixes/sharing", new { on = true });
            s.Put("/api/hub-link", new { scope = "read-only" });
            Assert.Eventually(() => hub.Fixes!.Shares("torys"), "the counts arrive", 10000);
            Assert.Eventually(() => s.Get("/api/fixes/sharing").Json.GetProperty("otherSites").ValueKind == JsonValueKind.Number, "and the others' come back", 10000);
        }
        finally { using (var t = new CancellationTokenSource(3000)) try { app.StopAsync(t.Token).GetAwaiter().GetResult(); } catch { } app.DisposeAsync().AsTask().GetAwaiter().GetResult(); try { Directory.Delete(dir, true); } catch { } }

        Assert.True(prog.Post(url + "/close", new { cause = "cable", fix = "cable" }) is { Status: 200 } done && done.Json.GetProperty("closed").GetBoolean() && s.Get("/api/desk").Json.GetProperty("items").GetArrayLength() == 0, "closed");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("desk.close") && feed.Contains("desk.assign") && !feed.Contains("secret words"), "in the feed, without the words");
        Assert.True(s.Get("/desk.html").Status == 200 && s.Get("/help.html").Text.Contains("service-desk"), "the page");
    }
}
