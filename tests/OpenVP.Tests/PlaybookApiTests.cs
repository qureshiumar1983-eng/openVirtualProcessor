using System.IO.Compression;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Fix playbooks over REST and MCP against a real server (who gets which steps, slots, locks, saving), and the room model answering their names.</summary>
public static class PlaybookApiTests
{
    // A press for anyone, then steps that only a technician or a programmer may get.
    private const string Book = """
        { "id": "house-book", "title": "House <b>book</b>", "appliesTo": { "symptoms": ["no-picture"] }, "steps": [
          { "id": "press", "kind": "act", "text": "Switch it.", "do": "press", "control": "toggle_press", "risk": "low", "approvedFor": ["user"], "onPass": "restart", "onFail": "bad", "onUnavailable": "restart" },
          { "id": "restart", "kind": "act", "text": "Restart the program.", "do": "restart", "risk": "medium", "approvedFor": ["technician"], "onPass": "tech", "onFail": "bad", "onUnavailable": "tech" },
          { "id": "tech", "kind": "say", "audience": "technician", "text": "Measure the cable.", "next": "good", "ifNotAudience": "call" },
          { "id": "good", "kind": "end", "result": "fixed", "text": "Fixed." },
          { "id": "call", "kind": "end", "result": "escalate", "text": "Call a technician." },
          { "id": "bad", "kind": "end", "result": "not-fixed", "text": "No luck." } ] }
        """;

    private static object Body(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private const string Sessions = "/api/slots/1/playbooks/sessions";

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null)
    {
        var r = s.Post("/api/tokens", new { name = scope + (slots == null ? "" : " limited"), scope, slots });
        Assert.Equal(200, r.Status, "token: " + r.Text);
        return new SecClient(s, r.Json.GetProperty("token").GetString());
    }

    private static string S(JsonElement j, string key) => j.GetProperty(key).ValueKind == JsonValueKind.String ? j.GetProperty(key).GetString()! : j.GetProperty(key).GetRawText();
    private static string StepId(JsonElement v) => S(v.GetProperty("step"), "id");
    private static bool Pressed(OpsTestServer s) => s.Get("/api/activity").Text.Contains("playbook.act") && s.Get("/api/activity").Text.Contains("Pressed");

    private static JsonElement Until(SecClient c, JsonElement v, Func<JsonElement, bool> done, string what)
    {
        var last = v;
        Assert.Eventually(() => done(last = c.Get($"{Sessions}/{S(v, "id")}").Json), what, 15000);
        return last;
    }

    [Test]
    public static void A_user_never_gets_or_runs_technician_steps_whatever_the_request_says()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Assert.Equal(200, s.Put("/api/playbooks/house-book", Body(Book)).Status, "saved");
        using var viewer = Token(s, "read-only"); using var tech = Token(s, "operator");

        foreach (var up in new[] { "technician", "programmer", "Technician" })
            Assert.Equal(403, viewer.Post(Sessions, new { playbookId = "house-book", @as = up }).Status, "a user can't ask to be a " + up);
        Assert.Equal(400, viewer.Post(Sessions, new { playbookId = "house-book", @as = "automatic" }).Status, "nor automatic");
        Assert.Equal(403, tech.Post(Sessions, new { playbookId = "house-book", @as = "programmer" }).Status, "nor a technician a programmer");

        // Parameters with other likely names do nothing; both actions are refused and the technician's step is skipped.
        var v = viewer.Post(Sessions, new { playbookId = "house-book", caller = "Programmer", audience = "programmer", role = "admin", by = new { caller = 2 } });
        Assert.Equal(200, v.Status, "started: " + v.Text);
        Assert.True(S(v.Json, "caller") == "user" && S(v.Json, "phase") == "over" && S(v.Json, "result") == "escalate" && S(v.Json, "message") == "Call a technician.", "straight to the end: " + v.Text);
        var h = v.Json.GetProperty("history").EnumerateArray().Select(e => S(e, "stepId") + ":" + S(e, "outcome")).ToList();
        Assert.Equal("press:refused,restart:refused,tech:skipped", string.Join(",", h), "what happened");
        Assert.True(!Pressed(s), "nothing was pressed");

        // A session a technician opened can't be taken over by a user either, nor by one on the person's behalf beyond their permissions.
        var t = tech.Post(Sessions, new { playbookId = "house-book" }).Json;
        Assert.True(S(t, "caller") == "technician" && S(t, "phase") == "agree" && S(t.GetProperty("step"), "do") == "press", "a technician is offered it: " + t.GetRawText());
        var at = new { seq = t.GetProperty("seq").GetInt32(), @as = "programmer" };
        foreach (var what in new[] { "continue", "decline", "stop" }) Assert.Equal(403, viewer.Post($"{Sessions}/{S(t, "id")}/{what}", at).Status, "a user can't " + what + " it");
        Assert.True(!Pressed(s), "still nothing pressed");

        // As the person in the room, a technician gets only the user's steps, and their own permission to press.
        var u = tech.Post(Sessions, new { playbookId = "house-book", @as = "user" }).Json;
        Assert.True(S(u, "caller") == "user" && StepId(u) == "press", "walks through as a user");
        var refused = viewer.Post($"{Sessions}/{S(u, "id")}/continue", new { seq = u.GetProperty("seq").GetInt32() });
        Assert.True(refused.Status == 200 && S(refused.Json, "message") == "Call a technician." && !Pressed(s), "someone who may not set signals presses nothing: " + refused.Text);
    }

    [Test]
    public static void A_technician_works_through_it_and_a_lock_and_old_steps_are_respected()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        s.Put("/api/playbooks/house-book", Body(Book));
        using var tech = Token(s, "operator");
        var v = tech.Post(Sessions, new { playbookId = "house-book" }).Json;
        var id = S(v, "id"); var seq = v.GetProperty("seq").GetInt32();
        Assert.Equal(400, tech.Post($"{Sessions}/{id}/answer", new { seq, answer = "yes" }).Status, "it isn't a question");
        Assert.Equal(400, tech.Post($"{Sessions}/{id}/continue", new { }).Status, "a step needs its seq");
        Assert.Equal(200, tech.Post($"{Sessions}/{id}/continue", new { seq }).Status, "press");
        v = Until(tech, v, x => StepId(x) == "restart" && S(x, "phase") == "agree", "pressed, and offers the restart");
        Assert.True(Pressed(s), "the press is in the activity feed");
        Assert.Equal(409, tech.Post($"{Sessions}/{id}/continue", new { seq }).Status, "an old page can't press the next one");
        var generation = s.P.Slot(1).Generation;
        tech.Post($"{Sessions}/{id}/continue", new { seq = v.GetProperty("seq").GetInt32() });
        v = Until(tech, v, x => StepId(x) == "tech", "restarted");
        Assert.True(s.P.Slot(1).Generation != generation && s.P.Slot(1).State == SlotState.Running, "the program really restarted");
        v = tech.Post($"{Sessions}/{id}/continue", new { seq = v.GetProperty("seq").GetInt32() }).Json;
        Assert.True(S(v, "result") == "fixed" && S(v, "summary").Contains("Measure the cable."), "fixed, with a summary: " + v.GetRawText());
        Assert.True(s.Get("/api/activity").Text.Contains("slot 1: fixed"), "the end is in the feed");

        // A locked slot: reading along works, pressing doesn't.
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        v = tech.Post(Sessions, new { playbookId = "house-book" }).Json;
        Assert.True(StepId(v) == "tech" && v.GetProperty("history").EnumerateArray().All(e => S(e, "outcome") == "refused" && S(e, "detail").Contains("live event")), "both actions refused: " + v.GetRawText());
        Assert.Equal("not-fixed", S(tech.Post($"{Sessions}/{S(v, "id")}/stop").Json, "result"), "stopped");
        Assert.Equal(404, tech.Post(Sessions, new { playbookId = "nope" }).Status, "no such playbook");
        Assert.Equal(400, tech.Post("/api/slots/1/playbooks/match", new { deviceId = new string('x', 300) }).Status, "a silly detail");
    }

    [Test]
    public static void Only_an_account_for_all_slots_that_may_load_programs_changes_playbooks_and_slots_stay_apart()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        using var viewer = Token(s, "read-only"); using var tech = Token(s, "operator"); using var prog = Token(s, "programmer"); using var limited = Token(s, "programmer", [2]);
        using var none = new SecClient(s);
        Assert.Equal(401, none.Get("/api/playbooks").Status, "signed in only");
        foreach (var c in new[] { viewer, tech, limited })
        {
            Assert.Equal(200, c.Get("/api/playbooks").Status, "everyone may read them");
            Assert.Equal(403, c.Put("/api/playbooks/house-book", Body(Book)).Status, "but not save");
            Assert.Equal(403, c.Delete("/api/playbooks/no-picture").Status, "or delete");
        }
        var saved = prog.Call(HttpMethod.Put, "/api/playbooks/house-book?expectedVersion=0", "// a comment\n" + Book);
        Assert.True(saved.Status == 200 && S(saved.Json, "source") == "own", "a programmer saves, comments and all: " + saved.Text);
        Assert.Equal(409, prog.Call(HttpMethod.Put, "/api/playbooks/house-book?expectedVersion=0", Book).Status, "it is there already");
        Assert.Equal(400, prog.Put("/api/playbooks/other", Body(Book)).Status, "the ids differ");
        var bad = prog.Call(HttpMethod.Put, "/api/playbooks/house-book", Book.Replace("\"next\": \"good\"", "\"next\": \"gone\""));
        Assert.True(bad.Status == 400 && bad.Json.GetProperty("problems").EnumerateArray().Any(p => S(p, "step") == "tech"), "the problems, by step: " + bad.Text);
        var check = viewer.Call(HttpMethod.Post, "/api/playbooks/check", "{ nonsense");
        Assert.True(check.Status == 200 && S(check.Json, "valid") == "false", "a check says what is wrong: " + check.Text);
        Assert.Equal(400, prog.Call(HttpMethod.Put, "/api/playbooks/house-book", "\"" + new string('x', Playbook.MaxBytes) + "\"").Status, "too large");
        Assert.Equal(404, prog.Delete("/api/playbooks/no-picture").Status, "a built-in one can't be deleted");
        Assert.True(viewer.Get("/api/playbooks/no-picture").Json.GetProperty("playbook").GetProperty("steps").GetArrayLength() > 3, "read one");
        var m = viewer.Post("/api/slots/1/playbooks/match", new { symptoms = new[] { "no-picture" } });
        Assert.True(m.Json.GetProperty("matches").EnumerateArray().Select(x => S(x, "id")).Order().SequenceEqual(["house-book", "no-picture"]) && S(m.Json, "you") == "user", "both fit: " + m.Text);

        // Another slot's sessions don't exist for a token limited to slot 2, on whatever path.
        var id = S(tech.Post(Sessions, new { playbookId = "house-book" }).Json, "id");
        foreach (var path in new[] { Sessions, $"{Sessions}/{id}" }) Assert.Equal(403, limited.Get(path).Status, path);
        Assert.Equal(403, limited.Post(Sessions, new { playbookId = "no-picture" }).Status, "nor started");
        Assert.Equal(403, limited.Post("/api/slots/1/playbooks/match", new { symptoms = new[] { "no-picture" } }).Status, "nor matched");
        Assert.Equal(404, limited.Get($"/api/slots/2/playbooks/sessions/{id}").Status, "nor through its own slot");
        Assert.Equal(404, limited.Post($"/api/slots/2/playbooks/sessions/{id}/stop").Status, "nor stopped");
        Assert.Equal("[]", limited.Get("/api/slots/2/playbooks/sessions").Text, "its own list is empty");
        Assert.Equal(200, prog.Delete("/api/playbooks/house-book").Status, "deleted");
        Assert.True(s.Get("/api/activity").Text.Contains("playbook.delete"), "noted");
        var page = s.Get("/playbooks.html");
        Assert.True(page.Status == 200 && page.Text.Contains("Fix a problem"), "the page is served");
    }

    // ------------------------------------------------------------------ MCP

    private static McpClient Mcp(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool Error, string Text, JsonElement Json) Call(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    [Test]
    public static void Mcp_saves_finds_and_works_through_a_playbook_within_the_callers_role()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1); s.LoadSample(2);
        var key = Mcp(s, s.Key);
        Assert.True(!Call(key, "check_playbook", new() { ["playbook"] = Book }).Error, "check");
        var r = Call(key, "save_playbook", new() { ["playbook"] = Book });
        Assert.True(r.Error && r.Text.Contains("Allow AI testing"), "not while a slot isn't marked for testing: " + r.Text);
        s.Put("/api/slots/1/settings", new { mcpTesting = true }); s.Put("/api/slots/2/settings", new { mcpTesting = true });
        r = Call(key, "save_playbook", new() { ["playbook"] = Book, ["expectedVersion"] = 0 });
        Assert.True(!r.Error && S(r.Json, "version") == "1", "saved: " + r.Text);
        r = Call(key, "save_playbook", new() { ["playbook"] = Book.Replace("House", "Our"), ["expectedVersion"] = 0 });
        Assert.True(r.Error && r.Text.Contains("already is"), "a conflict: " + r.Text);
        Assert.True(Call(key, "list_playbooks", new()).Text.Contains("house-book") && Call(key, "get_playbook", new() { ["id"] = "house-book" }).Text.Contains("Measure the cable."), "list and read");
        s.Put("/api/slots/1/settings", new { mcpTesting = false });

        string TokenOf(string scope, int[]? slots = null) => S(s.Post("/api/tokens", new { name = "t-" + scope + slots?.Length, scope, slots }).Json, "token");
        var viewer = Mcp(s, TokenOf("read-only")); var tech = Mcp(s, TokenOf("operator")); var limited = Mcp(s, TokenOf("programmer", [2]));
        Assert.True(Call(viewer, "save_playbook", new() { ["playbook"] = Book }).Error && Call(limited, "save_playbook", new() { ["playbook"] = Book }).Text.Contains("limited to some slots"), "who may save");
        Assert.True(Call(limited, "find_playbooks", new() { ["slot"] = 1, ["symptom"] = "no-picture" }).Text.Contains("slot 1"), "another slot is refused");
        Assert.True(Call(viewer, "find_playbooks", new() { ["slot"] = 1, ["symptom"] = "no-picture" }).Text.Contains("house-book"), "find");
        r = Call(viewer, "start_playbook", new() { ["slot"] = 1, ["id"] = "house-book", ["as"] = "technician" });
        Assert.True(r.Error && r.Text.Contains("as a user"), "a user can't raise themselves: " + r.Text);
        r = Call(viewer, "start_playbook", new() { ["slot"] = 1, ["id"] = "house-book" });
        Assert.Equal("escalate", S(r.Json, "result"), "and gets no technician's step: " + r.Text);

        r = Call(tech, "start_playbook", new() { ["slot"] = 1, ["id"] = "house-book" });
        var id = S(r.Json, "id"); var seq = r.Json.GetProperty("seq").GetInt32();
        Dictionary<string, object?> Step(string action, int n, int slot = 1) => new() { ["slot"] = slot, ["sessionId"] = id, ["seq"] = n, ["action"] = action };
        r = Call(tech, "playbook_step", Step("continue", seq));
        Assert.True(r.Error && r.Text.Contains("Allow AI testing"), "a press needs a slot marked for testing: " + r.Text);
        Assert.True(Call(limited, "playbook_step", Step("stop", seq, 2)).Error && Call(limited, "get_playbook_session", new() { ["slot"] = 2, ["sessionId"] = id }).Error, "not through another slot");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(Call(tech, "playbook_step", Step("continue", seq + 1)).Error, "nor with a guessed seq");
        r = Call(tech, "playbook_step", Step("continue", seq));
        Assert.True(!r.Error, "pressed: " + r.Text);
        r = Call(tech, "get_playbook_session", new() { ["slot"] = 1, ["sessionId"] = id, ["waitSeconds"] = 10 });
        Assert.True(StepId(r.Json) == "restart" && r.Text.Contains("Pressed"), "waited for the press: " + r.Text);
        var act = s.Get("/api/activity").Json;
        Assert.True(act.GetRawText().Contains("playbook.act") && act.EnumerateArray().First(e => S(e, "action") == "playbook.act" && S(e, "text").Contains("done")).GetProperty("text").GetString()!.EndsWith("(MCP)"), "marked as MCP: " + act.GetRawText());
        r = Call(tech, "playbook_step", Step("decline", r.Json.GetProperty("seq").GetInt32()));
        Assert.True(StepId(r.Json) == "tech", "declined, on to the next: " + r.Text);
        r = Call(tech, "playbook_step", Step("continue", r.Json.GetProperty("seq").GetInt32()));
        Assert.Equal("fixed", S(r.Json, "result"), "done");
        Assert.True(Call(viewer, "get_playbook_session", new() { ["slot"] = 1 }).Text.Contains(id), "the list of sessions");
        foreach (var c in new[] { key, viewer, tech, limited }) c.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    // ------------------------------------------------------------------ export, import, git

    [Test]
    public static void Playbooks_travel_with_export_import_and_git()
    {
        using var a = new OpsTestServer(); using var b = new OpsTestServer();
        a.Put("/api/playbooks/house-book", Body(Book));
        File.WriteAllText(Path.Combine(a.Dir, "playbooks", "old.json.bad"), "x");
        var file = Path.Combine(a.Dir, "out.openvp");
        using (var f = File.Create(file)) Assert.True(new ProcessorExporter(a.Dir, 3, null).Export(f).Settings.Contains("playbooks"), "in the manifest");
        using (var zip = ZipFile.OpenRead(file)) Assert.Equal("processor/playbooks/house-book.json", string.Join(",", zip.Entries.Select(e => e.FullName).Where(n => n.Contains("playbooks"))), "only the playbook");
        b.Put("/api/playbooks/mine", Body(Book.Replace("house-book", "mine")));
        var im = b.Upload("/api/import", file, null, ("replaceSettings", "true"));
        Assert.Equal(200, im.Status, "import: " + im.Text);
        Assert.Equal(200, b.Get("/api/playbooks/house-book").Status, "there at once");
        Assert.Equal(200, b.Get("/api/playbooks/mine").Status, "and the one that was here stays");
        using var git = new GitConfigSync(a.Dir, 3);
        Assert.True(git.Plan(new GitSettings(), []).Keys.Where(k => k.Contains("playbooks")).SequenceEqual(["processor/playbooks/house-book.json"]), "in git too");
    }

    // ------------------------------------------------------------------ the room model's names

    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public required ProgramSlot Slot;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, v.Value is bool ? SigKind.Digital : SigKind.Analog, v.Value)).ToList();
        public bool TrySetSignal(string name, object value)
        {
            if (!Values.ContainsKey(name)) return false;
            Values[name] = value; Slot.Trace(name, value is bool ? SigKind.Digital : SigKind.Analog, value, "logic");
            if (name == "Tog" && value is true) TrySetSignal("Pwr", (ushort)(Values["Pwr"] is (ushort)1 ? 0 : 1)); // the display follows
            return true;
        }
    }

    private static RoomRole Role(string meaning, string direction, string? control, params RoomValue[] values) => new(meaning, direction, control, values);
    private static RoomDevice Display(string id, string pwr, string tog) => new(id, id, "display", "Acme", "D-55", new RoomConnection(IpId: id == "left" ? "0A" : null), [
        Role("power", "feedback", pwr, new RoomValue("on", Value: "1"), new RoomValue("off", Value: "0")), Role("power", "command", null, new RoomValue("toggle", tog)), Role("online", "feedback", "Online")]);

    [Test]
    public static void Room_model_answers_names_with_confirmed_roles_only()
    {
        using var p = new Processor(Paths.TempData(), 2);
        using var rooms = new RoomModels(p, TimeSpan.FromMilliseconds(20));
        var rt = new Rt { Slot = p.Slot(1) };
        foreach (var n in new[] { "Tog", "Tog2", "Online", "Room_On", "Room_Fb", "Mute_Fb", "Mute_Set" }) rt.Values[n] = false;
        rt.Values["Pwr"] = (ushort)0; rt.Values["Pwr2"] = (ushort)0;
        p.Slot(1).Load("fake", rt); p.Slot(1).Start();
        var names = new RoomPlaybookNames(rooms);
        var room = new SlotPlaybookRoom(p, names);
        var where = new PlaybookSituation { Slot = 1 };
        PlaybookReading Read(string name, PlaybookSituation? w = null) => room.Read(w ?? where, [name]);
        bool Missing(string name, PlaybookSituation? w = null) => Read(name, w).Missing.Count == 1;
        bool Unknown(string name, PlaybookSituation? w = null) => Read(name, w) is { Missing.Count: 0, Values.Count: 0 };

        Assert.True(Missing("@display.on") && room.Control(where, "@display.power-on") == null, "no model");
        rooms.Save(1, new RoomModel("Boardroom", "boardroom",
            [Role("power", "feedback", "Room_Fb"), Role("power", "command", null, new RoomValue("on", "Room_On")), Role("mute", "feedback", "Mute_Fb"), Role("mute", "command", null, new RoomValue("off", "Mute_Set", "0"))],
            [Display("left", "Pwr", "Tog")]));
        Assert.True(Missing("@display.on") && Missing("@room.on") && room.Control(where, "@display.power-on") == null && room.Control(where, "@room.power-on") == null, "a suggestion answers nothing");
        Assert.True(names.Complete(where with { DeviceId = "left" }) is { DeviceKind: null, Maker: null, RoomType: null }, "nor fills anything in");

        rooms.Confirm(1, ["room/power-feedback", "room/power-command", "room/mute-command", "left"], "Sam");
        Assert.True(Unknown("@display.on") && room.Control(where, "@display.power-on") == null, "never set: not known, and a toggle could do the opposite");
        rt.TrySetSignal("Pwr", (ushort)1); rt.TrySetSignal("Online", true);
        Assert.True(Read("@display.on").Values["@display.on"] is true && Read("@display.online").Values["@display.online"] is true, "an analog 1 is on");
        Assert.True(room.Control(where, "@display.power-on") == null, "on already: toggling would turn it off");
        rt.TrySetSignal("Pwr", (ushort)0);
        Assert.True(Read("@display.on").Values["@display.on"] is false && room.Control(where, "@display.power-on") == "Tog", "off, so the toggle turns it on");
        rt.TrySetSignal("Online", false);
        Assert.True(Unknown("@display.on"), "what an offline display last said isn't how it is now");
        Assert.True(Read("@device.online", where with { DeviceId = "left" }).Values["@device.online"] is false && Missing("@device.online", where with { DeviceId = "right" }), "the device it is about");
        rt.TrySetSignal("Online", true);
        Assert.True(room.Control(where, "@room.power-on") == "Room_On" && Missing("@audio.muted") && Missing("@mic.muted"), "the room; an unconfirmed role and no microphone");
        Assert.True(room.Control(where, "@audio.mute-off") == null, "a command that sets a value isn't a press");
        var full = names.Complete(where with { DeviceId = "0A", Maker = "Given" });
        Assert.True(full is { DeviceKind: "display", Maker: "Given", Model: "D-55", RoomType: "boardroom" }, "filled in by IP ID, keeping what was given: " + full);

        // The built-in playbook turns the display on through the room model.
        using var e = new PlaybookEngine(new PlaybookStore(p.DataDirectory), room, new SlotPlaybookExecutor(p), null);
        var v = e.Start("no-picture", where, PlaybookActor.InTheRoom);
        Assert.Eventually(() => (v = e.Get(v.Id)!).Phase == PlaybookPhase.Agree, "the display is off, so it offers to turn it on", 8000);
        e.Continue(v.Id, v.Seq, PlaybookActor.InTheRoom);
        Assert.Eventually(() => e.Get(v.Id)!.Step!.Id == "ask-fixed-early", "and sees it come on", 8000);

        // Two displays: only the one the fault is about.
        var m = rooms.Get(1)!;
        rooms.Save(1, m with { Devices = [.. m.DeviceList, Display("right", "Pwr2", "Tog2")] });
        rooms.Confirm(1, ["right"], "Sam");
        Assert.True(Missing("@display.on") && room.Control(where, "@display.power-on") == null, "which one isn't known");
        rt.TrySetSignal("Pwr2", (ushort)1); rt.TrySetSignal("Pwr2", (ushort)0);
        Assert.True(room.Control(where with { DeviceId = "right" }, "@display.power-on") == "Tog2" && Read("@display.on", where with { DeviceId = "left" }).Values["@display.on"] is true, "each by its id");
    }
}
