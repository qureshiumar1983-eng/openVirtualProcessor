using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core.Security;
using OpenVP.Hub;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The room model over REST, MCP and the hub against real servers, and above all who can confirm it: a signed-in person or this computer, nobody else.</summary>
public static class RoomApiTests
{
    private const string Room = "/api/slots/1/room-model";
    private static readonly string[] Tools = ["get_room_state", "get_room_model", "propose_room_model", "save_room_model", "check_room_model", "plan_room_action"];

    private static string Token(OpsTestServer s, string name, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name, scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    private static McpClient Connect(string url, string? bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(url + "/mcp"), AdditionalHeaders = bearer == null ? null : new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool Error, string Text) Tool(McpClient c, string tool, Dictionary<string, object?> args)
    {
        try
        {
            var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        catch (ModelContextProtocol.McpException e) { return (true, e.Message); }   // no such tool
    }

    private static void LoadSourceSelect(OpsTestServer s, int slot = 1)
    {
        s.P.LoadProgram(slot, Path.Combine(Paths.RepoRoot, "examples", "programs", "source-select", "SourceSelect.smw"));
        Assert.Eventually(() => s.P.Slot(slot).Runtime!.GetSignals().Any(x => x.Name == "label4" && x.Value is "Laptop"), "the program sent its labels");
    }

    /// <summary>The model with every item marked confirmed by its sender.</summary>
    private static JsonObject Forged(string json)
    {
        var m = JsonNode.Parse(json)!.AsObject();
        void Mark(JsonNode? n) => n!["origin"] = new JsonObject { ["confirmed"] = true, ["confirmedBy"] = "Mallory", ["confirmedAt"] = "2026-01-01T00:00:00Z" };
        foreach (var r in m["roles"]!.AsArray()) Mark(r);
        foreach (var d in m["devices"]!.AsArray()) { Mark(d); foreach (var r in d!["roles"]?.AsArray() ?? []) Mark(r); }
        return m;
    }

    private static int Confirmed(OpsTestServer s) => s.Get(Room).Text.Split("\"confirmed\":true").Length - 1;
    private static long Rev(OpsTestServer s) => s.Get(Room).Json.GetProperty("revision").GetInt64();

    [Test]
    public static void A_person_reviews_a_suggestion_and_reads_the_room()
    {
        using var s = new OpsTestServer(localRequiresKey: false);
        LoadSourceSelect(s);
        using var here = new SecClient(s);   // no key: this computer

        var none = here.Get(Room);
        Assert.True(none.Status == 200 && none.Json.GetProperty("model").ValueKind == JsonValueKind.Null, "no model yet: " + none.Text);
        Assert.Equal(404, here.Get(Room + "/check").Status, "nothing to check");
        Assert.Equal(404, here.Get("/api/slots/99/room-model").Status, "no such slot");
        var p = here.Get(Room + "/proposal");
        Assert.True(p.Status == 200 && p.Text.Contains("evidence") && here.Get(Room).Json.GetProperty("model").ValueKind == JsonValueKind.Null, "a proposal is only shown: " + p.Text);

        Assert.Equal(200, here.Post(Room + "/proposal").Status, "saved");
        var o = here.Get(Room).Json;
        Assert.True(o.GetProperty("unconfirmed").GetInt32() > 3 && o.GetProperty("actions").GetArrayLength() == 0 && o.GetProperty("whyNotConfirm").ValueKind == JsonValueKind.Null, "waiting for a person: " + o);
        Assert.True(here.Get(Room + "/state").Json.GetProperty("text").GetString()!.Contains("confirmed yet"), "says so");
        var plan = here.Post(Room + "/plan", new { action = "select", value = "Apple TV" });
        Assert.True(plan.Status == 200 && !plan.Json.GetProperty("ok").GetBoolean() && plan.Text.Contains("a person has to confirm"), "not used yet: " + plan.Text);

        var rev = o.GetProperty("revision").GetInt64();
        Assert.Equal(400, here.Post(Room + "/confirm", new { refs = new[] { "room/source-command" } }).Status, "say which revision you looked at");
        Assert.Equal(409, here.Post(Room + "/confirm", new { refs = new[] { "room/source-command" }, revision = rev + 5 }).Status, "changed meanwhile");
        Assert.Equal(400, here.Post(Room + "/confirm", new { refs = new[] { "room/nope" }, revision = rev }).Status, "no such item");
        var c = here.Post(Room + "/confirm", new { refs = new[] { "room/source-command", "room/source-feedback" }, revision = rev });
        Assert.True(c.Status == 200 && c.Text.Contains("\"confirmedBy\":\"this computer\""), "confirmed: " + c.Text);

        var before = s.P.Slot(1).Runtime!.GetSignals().First(x => x.Name == "src3_fb").Value;
        plan = here.Post(Room + "/plan", new { action = "select", value = "Apple TV" });
        var step = plan.Json.GetProperty("steps")[0];
        Assert.True(plan.Json.GetProperty("ok").GetBoolean() && step.GetProperty("signal").GetString() == "src3_press" && step.GetProperty("kind").GetString() == "digital", "the plan: " + plan.Text);
        Thread.Sleep(200);
        Assert.Equal(before, s.P.Slot(1).Runtime!.GetSignals().First(x => x.Name == "src3_fb").Value, "and nothing was done");
        Assert.True(s.P.Slot(1).ForcePulse("src3_press"), "somebody presses it");
        Assert.Eventually(() => here.Get(Room + "/state").Json.GetProperty("text").GetString()!.Contains("The source is Apple TV."), "the state follows");
        Assert.True(here.Get(Room + "/check").Json.GetProperty("ok").GetBoolean(), "it fits its program");

        // Editing: the revision counts, and an item that changes is a suggestion again.
        var m = JsonNode.Parse(here.Get(Room).Json.GetProperty("model").GetRawText())!;
        rev = here.Get(Room).Json.GetProperty("revision").GetInt64();
        m["name"] = "Boardroom";
        Assert.Equal(400, here.Put(Room, m).Status, "a revision is needed");
        Assert.Equal(409, here.Put(Room + "?revision=" + (rev - 1), m).Status, "an old one is refused");
        var cmd = m["roles"]!.AsArray().First(r => (string)r!["meaning"]! == "source" && (string)r["direction"]! == "command")!;
        cmd["values"]![0]!["name"] = "PC";
        var saved = here.Put(Room + "?revision=" + rev, m);
        Assert.True(saved.Status == 200 && saved.Text.Contains("Boardroom"), "saved: " + saved.Text);
        Assert.Equal(1, Confirmed(s), "the untouched one stays confirmed, the changed one doesn't");
        Assert.Equal(400, here.Put(Room + "?revision=" + Rev(s), new { roles = new[] { new { meaning = "power", direction = "feedback" } } }).Status, "a role with no signal");
        Assert.Equal(200, here.Post(Room + "/unconfirm", new { refs = new[] { "room/source-feedback" }, revision = Rev(s) }).Status, "taken back");
        Assert.Equal(0, Confirmed(s), "none left");
        Assert.True(s.Get("/api/activity").Text.Contains("room.confirm"), "in the activity feed");
        Assert.Equal(200, here.Delete(Room).Status, "deleted"); Assert.Equal(404, here.Delete(Room).Status, "once");
        Assert.True(here.Get("/room.html").Text.Contains("Room model"), "the page is served");
    }

    [Test]
    public static void Only_a_signed_in_person_or_this_computer_can_confirm()
    {
        using var s = new OpsTestServer(localRequiresKey: false);
        LoadSourceSelect(s);
        s.Post(Room + "/proposal");
        object Body() => new { refs = new[] { "room/source-command" }, revision = Rev(s) };
        void Refused(SecClient c, string who, params (string, string)[] headers)
        {
            var r = c.Call(HttpMethod.Post, Room + "/confirm", Body(), headers);
            Assert.True(r.Status == 403 && (r.Text.Contains("confirm") || r.Text.Contains("needs the LoadProgram")), $"{who}: {r.Status} {r.Text}");
            Assert.Equal(0, Confirmed(s), who + " confirmed nothing");
        }

        // The access key: in either header, and as a browser's login cookie.
        using var key = new SecClient(s, s.Key); Refused(key, "the access key as a bearer");
        Assert.True(key.Get(Room).Json.GetProperty("whyNotConfirm").GetString()!.Length > 20, "and the page is told why");
        using var bare = new SecClient(s);
        Refused(bare, "the access key in its header", ("X-OpenVP-Key", s.Key));
        using var cookie = new SecClient(s);
        Assert.Equal(200, cookie.Post("/api/login", new { key = s.Key }).Status, "key login");
        Refused(cookie, "the access key's cookie");

        // Tokens of every scope that could edit, limited or not, and one that is no good on a computer that needs no login.
        foreach (var scope in new[] { "programmer", "admin", "operator", "read-only" })
        {
            var t = Token(s, "t-" + scope, scope);
            using var c = new SecClient(s, t); Refused(c, "a token of scope " + scope);
            Refused(bare, "that token in the key header", ("X-OpenVP-Key", t));
        }
        using var one = new SecClient(s, Token(s, "one", "programmer", 1)); Refused(one, "a token for this slot");
        using var junk = new SecClient(s, "ovp_not_a_token"); Refused(junk, "an unknown token from this computer");
        // Not this computer: a proxy in front of it (which then needs a login at all).
        Assert.Equal(401, bare.Call(HttpMethod.Post, Room + "/confirm", Body(), ("X-Forwarded-For", "10.0.0.9")).Status, "through a proxy");

        // Saving a model that says it is confirmed doesn't make it so.
        foreach (var c in new[] { key, one, cookie })
        {
            var r = c.Put(Room + "?revision=" + Rev(s), Forged(s.Get(Room).Json.GetProperty("model").GetRawText()));
            Assert.Equal(200, r.Status, "saved: " + r.Text);
            Assert.Equal(0, Confirmed(s), "but unconfirmed");
        }
        // Nor does deleting it first.
        var forged = Forged(s.Get(Room).Json.GetProperty("model").GetRawText());
        Assert.Equal(200, key.Delete(Room).Status, "deleted"); Assert.Equal(200, key.Put(Room, forged).Status, "saved anew"); Assert.Equal(0, Confirmed(s), "still unconfirmed");

        // People: by their role, slots and the lock.
        foreach (var (name, role, slots) in new (string, string, int[]?)[] { ("viewer", "viewer", null), ("tech", "technician", null), ("prog", "programmer", null), ("two", "programmer", [2]) })
            Assert.Equal(200, s.Post("/api/users", new { name, password = name + "-password-1", role, slots }).Status, "create " + name);
        SecClient In(string name) { var c = new SecClient(s); Assert.Equal(200, c.Login(name, name + "-password-1"), "login " + name); return c; }
        using var viewer = In("viewer"); using var tech = In("tech"); using var prog = In("prog"); using var two = In("two");
        foreach (var (c, who) in new[] { (viewer, "a viewer"), (tech, "a technician"), (two, "a programmer of another slot") })
        {
            Assert.Equal(403, c.Post(Room + "/confirm", Body()).Status, who); Assert.Equal(0, Confirmed(s), who);
            Assert.Equal(403, c.Put(Room + "?revision=" + Rev(s), forged).Status, who + " can't save");
            Assert.Equal(403, c.Post(Room + "/proposal").Status, who + " can't add suggestions"); Assert.Equal(403, c.Delete(Room).Status, who + " can't delete");
        }
        Assert.Equal(200, viewer.Get(Room + "/state").Status, "a viewer reads the room"); Assert.Equal(200, viewer.Post(Room + "/plan", new { action = "on" }).Status, "and may ask what would happen");
        foreach (var path in new[] { "", "/state", "/check", "/proposal" }) Assert.Equal(403, two.Get(Room + path).Status, "another slot's room stays hidden: " + path);
        Assert.Equal(403, two.Post(Room + "/plan", new { action = "on" }).Status, "its plans too");

        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.Equal(423, prog.Post(Room + "/confirm", Body()).Status, "a locked slot"); Assert.Equal(423, prog.Post(Room + "/proposal").Status, "nor suggestions"); Assert.Equal(200, prog.Get(Room).Status, "reading is fine");
        s.Delete("/api/slots/1/lock");
        var token = new SecClient(s, Token(s, "beside", "admin"));
        foreach (var ck in prog.Jar.GetAllCookies().Cast<System.Net.Cookie>()) token.Jar.Add(ck);
        Refused(token, "a token next to a person's cookie"); token.Dispose();
        var ok = prog.Post(Room + "/confirm", Body());
        Assert.True(ok.Status == 200 && ok.Text.Contains("\"confirmedBy\":\"prog\""), "a signed-in programmer: " + ok.Text);
        Assert.Equal(1, Confirmed(s), "one item");
    }

    [Test]
    public static void With_the_key_off_only_this_computer_itself_can_confirm()
    {
        using var s = new OpsTestServer(localRequiresKey: false, more: "--OpenVP:ApiKey=off");
        LoadSourceSelect(s);
        using var c = new SecClient(s);
        c.Post(Room + "/proposal");
        var body = new { refs = new[] { "room/source-command" }, revision = 1 };
        Assert.Equal(403, c.Call(HttpMethod.Post, Room + "/confirm", body, ("X-Forwarded-For", "10.0.0.9")).Status, "someone OpenVP can't name");
        Assert.Equal(200, c.Post(Room + "/confirm", body).Status, "this computer");
    }

    [Test]
    public static void Mcp_reads_suggests_and_plans_but_never_confirms_or_acts()
    {
        using var s = new OpsTestServer(localRequiresKey: false);
        LoadSourceSelect(s); LoadSourceSelect(s, 2);
        // The strongest callers an MCP client can be: the access key, an Admin token, and this computer with no login at all.
        foreach (var (who, bearer) in new (string, string?)[] { ("key", s.Key), ("token", Token(s, "ai", "admin")), ("this computer", null) })
        {
            using var c = new Dispose1(Connect(s.Url, bearer));
            var tools = c.C.ListToolsAsync().GetAwaiter().GetResult().ToList();
            foreach (var t in Tools) Assert.True(tools.Any(x => x.Name == t), "tool " + t);
            Assert.True(tools.All(t => !t.Name.Contains("confirm") && t.Name != "do_room_action"), "no tool confirms or acts");
            foreach (var t in new[] { "confirm_room_model", "confirm", "do_room_action" }) Assert.True(Tool(c.C, t, new() { ["slot"] = 1, ["refs"] = new[] { "room/source-command" } }).Error, who + ": there is no " + t);

            var p = Tool(c.C, "propose_room_model", new() { ["slot"] = 1 });
            Assert.True(!p.Error && p.Text.Contains("evidence") && s.Get(Room).Json.GetProperty("model").ValueKind == JsonValueKind.Null, "a suggestion, not saved: " + p.Text);
            Assert.True(Tool(c.C, "check_room_model", new() { ["slot"] = 1 }).Text.Contains("propose_room_model"), "says what to do");
            var saved = Tool(c.C, "save_room_model", new() { ["slot"] = 1 });
            Assert.True(!saved.Error && saved.Text.Contains("Only a person can confirm"), "saved: " + saved.Text);
            var forged = Forged(s.Get(Room).Json.GetProperty("model").GetRawText()).ToJsonString();
            Assert.True(Tool(c.C, "save_room_model", new() { ["slot"] = 1, ["model"] = forged }).Error, "needs the revision");
            Assert.True(Tool(c.C, "save_room_model", new() { ["slot"] = 1, ["model"] = forged, ["revision"] = Rev(s) + 1 }).Text.Contains("Someone else"), "the right one");
            Assert.True(Tool(c.C, "save_room_model", new() { ["slot"] = 1, ["model"] = "{" }).Text.Contains("JSON"), "readable errors");
            saved = Tool(c.C, "save_room_model", new() { ["slot"] = 1, ["model"] = forged, ["revision"] = Rev(s) });
            Assert.True(!saved.Error, "saved: " + saved.Text); Assert.Equal(0, Confirmed(s), who + ": a forged confirmation is dropped");
            var plan = Tool(c.C, "plan_room_action", new() { ["slot"] = 1, ["action"] = "select", ["value"] = "Apple TV" });
            Assert.True(!plan.Error && plan.Text.Contains("\"ok\":false") && plan.Text.Contains("a person has to confirm"), "plan refused: " + plan.Text);
            Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "in the activity feed");
            s.Delete(Room);
        }

        using var here = new SecClient(s);
        here.Post(Room + "/proposal");
        Assert.Equal(200, here.Post(Room + "/confirm", new { refs = new[] { "room/source-command", "room/source-feedback" }, revision = Rev(s) }).Status, "a person confirms");
        using var ai = new Dispose1(Connect(s.Url, Token(s, "one", "programmer", 1)));
        var ok = Tool(ai.C, "plan_room_action", new() { ["slot"] = 1, ["action"] = "select", ["value"] = "Apple TV" });
        Assert.True(ok.Text.Contains("src3_press") && ok.Text.Contains("\"ok\":true"), "now it plans: " + ok.Text);
        Thread.Sleep(200);
        Assert.True(!Tool(ai.C, "get_room_state", new() { ["slot"] = 1 }).Text.Contains("The source is Apple TV"), "and doesn't do it");
        Assert.True(Tool(ai.C, "get_room_state", new() { ["slot"] = 1, ["includeUnconfirmed"] = true }).Text.Contains("\"confirmed\":false"), "suggestions are marked");
        foreach (var t in Tools) Assert.True(Tool(ai.C, t, new() { ["slot"] = 2, ["action"] = "on" }) is { Error: true } r && r.Text.Contains("slot 2"), "another slot is refused: " + t);
        using var ro = new Dispose1(Connect(s.Url, Token(s, "ro", "read-only")));
        Assert.True(!Tool(ro.C, "get_room_state", new() { ["slot"] = 1 }).Error && Tool(ro.C, "save_room_model", new() { ["slot"] = 1 }).Text.Contains("LoadProgram"), "read-only reads and can't save");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.True(Tool(ai.C, "save_room_model", new() { ["slot"] = 1 }).Text.Contains("live event"), "the lock holds");
    }

    private sealed record Dispose1(McpClient C) : IDisposable { public void Dispose() { try { C.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } } }

    [Test]
    public static void A_slot_not_marked_for_testing_keeps_its_model_from_mcp()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        LoadSourceSelect(s);
        using var c = new Dispose1(Connect(s.Url, s.Key));
        Assert.True(Tool(c.C, "save_room_model", new() { ["slot"] = 1 }).Text.Contains("Allow AI testing"), "saving changes the slot");
        foreach (var t in new[] { "get_room_model", "propose_room_model", "get_room_state" }) Assert.True(!Tool(c.C, t, new() { ["slot"] = 1 }).Error, "reading works: " + t);
        Assert.True(!Tool(c.C, "plan_room_action", new() { ["slot"] = 1, ["action"] = "on" }).Error, "so does planning");
    }

    [Test]
    public static void The_hub_reads_and_suggests_but_never_confirms()
    {
        var dir = Directory.CreateTempSubdirectory("openvp-hubroom").FullName;
        var url = "http://127.0.0.1:" + IntegrationServiceTests.FreePort();
        using var s = new OpsTestServer();
        LoadSourceSelect(s);
        var app = HubCommand.Create([$"--urls={url}", $"--Hub:DataDirectory={dir}"]);
        app.StartAsync().GetAwaiter().GetResult();
        try
        {
            var hub = app.Services.GetRequiredService<HubServices>();
            Assert.Equal(200, s.Post("/api/hub-link/enroll", new { url, code = hub.Store.AddSite("Torys").Code, scope = "programmer" }).Status, "joined");
            Assert.Eventually(() => s.Get("/api/hub-link").Json.GetProperty("state").GetString() == "connected", "connects", 8000);
            using var c = new Dispose1(Connect(url, hub.Store.AddPerson("Umar", "programmer", null).Token));
            var tools = c.C.ListToolsAsync().GetAwaiter().GetResult().ToList();
            foreach (var t in Tools) Assert.True(tools.Any(x => x.Name == t), "the hub offers " + t);
            Assert.True(tools.All(t => !t.Name.Contains("confirm")), "and nothing that confirms");
            Dictionary<string, object?> Args(params (string, object?)[] more) { var d = new Dictionary<string, object?> { ["site"] = "torys", ["slot"] = 1 }; foreach (var (k, v) in more) d[k] = v; return d; }
            Assert.True(Tool(c.C, "save_room_model", Args()).Text.Contains("Allow AI testing"), "only a slot marked for testing");
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            var saved = Tool(c.C, "save_room_model", Args());
            Assert.True(!saved.Error, "saved: " + saved.Text);
            saved = Tool(c.C, "save_room_model", Args(("model", Forged(s.Get(Room).Json.GetProperty("model").GetRawText()).ToJsonString()), ("revision", Rev(s))));
            Assert.True(!saved.Error, "saved: " + saved.Text); Assert.Equal(0, Confirmed(s), "a forged confirmation is dropped");
            Assert.True(Tool(c.C, "confirm_room_model", Args(("refs", new[] { "room/source-command" }))).Error, "no such tool");
            Assert.True(Tool(c.C, "get_room_state", Args()).Text.Contains("confirmed yet"), "reads the room");
        }
        finally
        {
            using (var t = new CancellationTokenSource(3000)) try { app.StopAsync(t.Token).GetAwaiter().GetResult(); } catch { }
            app.DisposeAsync().AsTask().GetAwaiter().GetResult(); try { Directory.Delete(dir, true); } catch { }
        }

        // The ticket a relayed call carries opens nothing in the REST API, even one that stands for an Admin.
        var authz = s.App.Services.GetRequiredService<Authz>();
        authz.HubTicket = t => t == "ovticket_x" ? new Principal { Kind = PrincipalKind.Token, Name = "x", Perms = new HashSet<Perm>(Permissions.ForScope(Scope.Admin)), ViaHub = true } : null;
        using var ticket = new SecClient(s, "ovticket_x");
        Assert.Equal(401, ticket.Post(Room + "/confirm", new { refs = new[] { "room/source-command" }, revision = Rev(s) }).Status, "a hub ticket");
        Assert.Equal(0, Confirmed(s), "nothing confirmed");
    }

    [Test]
    public static void The_model_is_there_after_a_restart_and_a_changed_program_is_noticed()
    {
        var dir = Directory.CreateTempSubdirectory("openvp-room").FullName;
        using (var s = new OpsTestServer(localRequiresKey: false, existingData: Path.Combine(dir, "a")))
        {
            s.LoadSample(1);
            using var here = new SecClient(s);
            Assert.Equal(200, here.Put(Room, new { roles = new[] { new { meaning = "error", direction = "feedback", control = "status_text" } } }).Status, "saved");
            Assert.Equal(200, here.Post(Room + "/confirm", new { refs = new[] { "room/error-feedback" }, revision = 1 }).Status, "confirmed");
            s.App.StopAsync().GetAwaiter().GetResult();
            CopyTo(s.Dir, Path.Combine(dir, "b"));
        }
        using (var s = new OpsTestServer(existingData: Path.Combine(dir, "b")))
        {
            Assert.Eventually(() => s.Get("/api/slots/1").Json.GetProperty("state").GetString() == "Running", "restored", 10000);
            Assert.Eventually(() => s.Get(Room + "/state").Text.Contains("SIMPL program running"), "read back, still confirmed", 5000);
            // Another program: the drift is noticed and noted.
            LoadSourceSelect(s);
            Assert.Eventually(() => s.Get("/api/activity").Text.Contains("room.drift"), "drift in the activity feed", 10000);
            Assert.True(s.Get(Room + "/check").Json.GetProperty("drifted").GetInt32() == 1, "one signal is gone");
        }
        try { Directory.Delete(dir, true); } catch { }
    }

    private static void CopyTo(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t);
        }
    }
}
