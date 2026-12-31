using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;
using OpenVP.Core.Workarounds;

namespace OpenVP.Tests;

/// <summary>Another display, microphone or source instead of a broken one: what is offered and when, switching, going back, and the REST and MCP sides on a real server.</summary>
public static class RouteAroundTests
{
    /// <summary>A program whose devices do what they are told, unless <see cref="Deaf"/>.</summary>
    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public readonly List<string> Set = new();
        public required ProgramSlot Slot;
        public bool Deaf;
        public string? Refuses;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList(); }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : SigKind.Analog;
        private static readonly Dictionary<string, (string, object)> Does = new()
        {
            ["Side_On"] = ("Side_Fb", true), ["Side_Off"] = ("Side_Fb", false), ["Side_H1"] = ("Side_In", (ushort)1), ["Side_H2"] = ("Side_In", (ushort)2),
            ["Src_1"] = ("Src", (ushort)1), ["Src_2"] = ("Src", (ushort)2), ["Mic2_Off"] = ("Mic2_Fb", false), ["Mic2_On"] = ("Mic2_Fb", true)
        };
        public bool TrySetSignal(string name, object value)
        {
            lock (Values) { if (!Values.ContainsKey(name) || name == Refuses) return false; Values[name] = value; Set.Add(name); }
            Slot.Trace(name, KindOf(value), value, "logic");
            if (!Deaf && value is true && Does.TryGetValue(name, out var d)) TrySetSignal(d.Item1, d.Item2);
            return true;
        }
        public static Rt In(ProgramSlot slot)
        {
            var r = new Rt { Slot = slot };
            foreach (var n in new[] { "Proj_Online", "Side_Online", "Side_On", "Side_Off", "Side_Fb", "Side_H1", "Side_H2", "Src_1", "Src_2", "Mic1_Online", "Mic2_On", "Mic2_Off", "Mic2_Fb", "Rx_Online", "Dock_Online", "Room_Fb" }) r.Values[n] = false;
            foreach (var n in new[] { "Side_In", "Src" }) r.Values[n] = (ushort)0;
            slot.Load("fake", r); slot.Start();
            return r;
        }
    }

    private static RoomRole Fb(string meaning, string control, params RoomValue[] v) => new(meaning, "feedback", control, v);
    private static RoomRole Cmd(string meaning, params RoomValue[] v) => new(meaning, "command", null, v);

    private static readonly RoomModel Model = new("Boardroom", "",
        [Fb("power", "Room_Fb"), Fb("source", "Src", new RoomValue("Wireless", Value: "1"), new RoomValue("Table dock", Value: "2")), Cmd("source", new RoomValue("Wireless", "Src_1"), new RoomValue("Table dock", "Src_2"))],
        [
            new("projector", "Projector", "projector", Roles: [Fb("online", "Proj_Online")]),
            new("side", "Side display", "display", Roles: [Fb("online", "Side_Online"), Fb("power", "Side_Fb"), Cmd("power", new RoomValue("on", "Side_On"), new RoomValue("off", "Side_Off")),
                Fb("input", "Side_In", new RoomValue("HDMI 1", Value: "1"), new RoomValue("HDMI 2", Value: "2")), Cmd("input", new RoomValue("HDMI 1", "Side_H1"), new RoomValue("HDMI 2", "Side_H2"))]),
            new("mic1", "Table microphone", "microphone", Roles: [Fb("online", "Mic1_Online")]),
            new("mic2", "Ceiling microphone", "microphone", Roles: [Fb("mute", "Mic2_Fb"), Cmd("mute", new RoomValue("off", "Mic2_Off"), new RoomValue("on", "Mic2_On"))]),
            new("rx", "Wireless receiver", "other", Roles: [Fb("online", "Rx_Online")]),
            new("dock", "Table dock", "other", Roles: [Fb("online", "Dock_Online")])
        ]);

    private static readonly RouteAlternative Side = new("", "projector", "Side display", [new("on", "side"), new("select", "side", "HDMI 1")], "side", Guidance: "Turn the chairs");
    private static readonly RouteAlternative Dock = new("", "rx", "Table dock", [new("select", null, "Table dock")], "dock", ["Wireless"]);

    private sealed class Room : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public Processor P;
        public RoomModels Models;
        public PlaybookEngine Books;
        public SlotLocks Locks = new(null);
        public WorkaroundService Marks;
        public RouteAroundService Routes;
        public Troubleshooter T;
        public Rt R;
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public static readonly PlaybookActor Sam = PlaybookActor.For(Principal.ForRole(OpenVP.Core.Security.Role.Admin, "Sam", "10.0.0.2"));

#pragma warning disable CS8618 // set by Open
        public Room()
#pragma warning restore CS8618
        {
            Open();
            Models!.Save(1, Model);
            Models.Confirm(1, Models.Get(1)!.AllRoles().Select(r => r.Ref), "Sam");
            Up();
        }

        private void Open()
        {
            P = new Processor(Dir, 2);
            Models = new RoomModels(P, TimeSpan.FromMilliseconds(20), () => Now);
            Books = new PlaybookEngine(new PlaybookStore(P.DataDirectory), new SlotPlaybookRoom(P, new RoomPlaybookNames(Models)), new SlotPlaybookExecutor(P), Locks);
            Marks = new WorkaroundService(P, Locks, clock: () => Now, autoStart: false);
            Models.Around = Marks.Around;
            T = new Troubleshooter(P, Models, Books, null, () => Now, TimeSpan.FromMilliseconds(400));
            T.Routes = Routes = new RouteAroundService(P, Models, Marks, Books, () => Now, TimeSpan.FromMilliseconds(400));
            R = Rt.In(P.Slot(1));
        }

        private void Up() => With(("Room_Fb", true), ("Proj_Online", true), ("Side_Online", true), ("Side_Fb", true), ("Side_Fb", false), ("Side_In", 2), ("Mic1_Online", true), ("Mic2_Fb", true), ("Rx_Online", true), ("Dock_Online", true), ("Src", 1));
        public void Restart() { Close(); Open(); Up(); }
        public Room With(params (string Name, object Value)[] v) { foreach (var (n, x) in v) R.TrySetSignal(n, x is int i ? (ushort)i : x); R.Set.Clear(); return this; }
        public Diagnosis Ask(string symptom, string? device = null) => T.Diagnose(new(1, symptom, device), Sam);
        public FixResult Fix(string symptom, string id, PlaybookActor? by = null) => T.FixAsync(new(1, symptom), id, by ?? Sam).GetAwaiter().GetResult();
        public RouteBack Back() => Routes.Back(1, Sam)[0];
        public (FixOutcome Outcome, string Text) GoBack(RouteBack b, PlaybookActor? by = null) => Routes.BackAsync(1, b.Id, b.Plan, by ?? Sam).GetAwaiter().GetResult();
        private void Close() { Marks.Dispose(); Books.Dispose(); Models.Dispose(); P.Dispose(); }
        public void Dispose() => Close();
    }

    private static PlaybookRefusal Refused(Action a)
    {
        try { a(); } catch (PlaybookSessionException e) { return e.Reason; }
        throw new AssertException("wasn't refused");
    }
    private static string Bad(Action a)
    {
        try { a(); } catch (ArgumentException e) { return e.Message; }
        throw new AssertException("wasn't refused");
    }
    private static string All(object d) => JsonSerializer.Serialize(d);

    [Test]
    public static void A_broken_projector_is_replaced_by_the_side_display_and_back()
    {
        using var r = new Room();
        r.With(("Proj_Online", false));
        Assert.True(r.Ask("device-not-answering", "projector") is { Fix: null }, "nothing is confirmed, so nothing is offered");
        r.Routes.Save(1, Side, "Sam");
        Assert.True(r.Ask("no-picture") is { Question.Id: "device", Fix: null }, "which display comes first");
        var d = r.T.Diagnose(new(1, "device-not-answering"), Room.Sam);
        Assert.True(d.Fix is { Question: "Use the side display instead of the projector?", WhyNot: null, Risk: "medium" } && d.Fix.Steps!.SequenceEqual(["Turn the side display on.", "Switch the side display to HDMI 1."]) && d.Fix.Note!.Contains("Turn the chairs"), "a plan: " + All(d));
        Assert.True(r.R.Set.Count == 0 && r.Marks.List().Count == 0, "looking changes nothing");
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.Fix("device-not-answering", "guess")), "only what was shown");
        Assert.Equal(PlaybookRefusal.Forbidden, Refused(() => r.Fix("device-not-answering", d.Fix.Id, PlaybookActor.Automatic)), "never by itself");
        r.Locks.Lock(1, Principal.ForRole(OpenVP.Core.Security.Role.Admin, "Kim", ""), "gala", null);
        Assert.Equal(PlaybookRefusal.Forbidden, Refused(() => r.Fix("device-not-answering", d.Fix.Id, PlaybookActor.InTheRoom)), "locked");
        Assert.True(r.R.Set.Count == 0 && r.Marks.List().Count == 0, "still nothing");
    }

    [Test]
    public static void Switching_marks_the_room_and_going_back_undoes_it()
    {
        using var r = new Room();
        r.Routes.Save(1, Side, "Sam");
        r.With(("Proj_Online", false));
        var d = r.Ask("device-not-answering");
        var f = r.Fix("device-not-answering", d.Fix!.Id);
        Assert.True(f.Outcome == FixOutcome.Worked && r.R.Values["Side_Fb"] is true && r.R.Values["Side_In"] is (ushort)1, "switched: " + f.Text);
        Assert.True(f.After.Fix == null && f.After.Notes.Any(n => n.StartsWith("The side display is used instead since")), "not offered twice: " + All(f.After));
        var mark = r.Marks.List(1).Single();
        Assert.True(mark.Text.StartsWith("Using the side display instead of the projector until ") && mark.By == "Sam" && mark.Does.Count == 2 && mark.Source == "route-around", "marked: " + All(mark));
        Assert.True(!All(mark).Contains("Side_") && !All(d).Contains("Side_"), "no signal names");

        // The device is back, and time goes by: nothing switches by itself.
        r.With(("Proj_Online", true));
        r.R.Set.Clear();
        r.Now += TimeSpan.FromHours(9); r.Marks.Tick();
        Assert.True(r.Marks.List().Count == 0 && r.R.Set.Count == 0 && r.R.Values["Side_Fb"] is true, "only the mark is over");
        var b = r.Back();
        Assert.True(!b.On && b.Steps.SequenceEqual(["Switch the side display to HDMI 2.", "Turn the side display off."]) && b.Notes.Contains("The projector is answering again."), "still undoable, last first: " + All(b));
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.GoBack(b with { Plan = "x" })), "only what was shown");
        Assert.Equal(PlaybookRefusal.Forbidden, Refused(() => r.GoBack(b, PlaybookActor.Automatic)), "never by itself");
        Assert.Equal(0, r.R.Set.Count, "nothing so far");
        Assert.Equal(FixOutcome.Worked, r.GoBack(b).Outcome, "back");
        Assert.True(r.R.Values["Side_Fb"] is false && r.R.Values["Side_In"] is (ushort)2 && r.Routes.Back(1, Room.Sam).Count == 0, "as it was");
    }

    [Test]
    public static void Undo_survives_a_restart_and_leaves_alone_what_somebody_changed()
    {
        using var r = new Room();
        r.Routes.Save(1, Side, "Sam");
        r.With(("Proj_Online", false));
        r.Fix("device-not-answering", r.Ask("device-not-answering").Fix!.Id);
        r.Restart();
        r.With(("Proj_Online", false), ("Side_Fb", true), ("Side_In", 2));
        var b = r.Back();
        Assert.True(b.On && b.Steps.SequenceEqual(["Turn the side display off."]) && b.Notes.Contains("The projector still isn't answering."), "after a restart: " + All(b));
        r.With(("Side_Fb", false));
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.GoBack(b)), "changed meanwhile");
        b = r.Back();
        Assert.True(b.On && b.Steps.Count == 0 && r.GoBack(b).Outcome == FixOutcome.Worked && r.R.Set.Count == 0 && r.Marks.List().Count == 0, "only the mark was left: " + All(b));
        // A damaged file is put aside.
        r.Fix("device-not-answering", r.Ask("device-not-answering").Fix!.Id);
        File.WriteAllText(Path.Combine(r.P.DataDirectory, "workarounds", "routes.json"), "{");
        r.Restart();
        Assert.True(r.Routes.Back(1, Room.Sam).Count == 0 && r.Marks.List().Count == 1, "no crash, and the mark is still there");
    }

    [Test]
    public static void A_source_counts_only_while_it_is_selected_and_isnt_offered_meanwhile()
    {
        using var r = new Room();
        r.Routes.Save(1, Dock, "Sam");
        r.With(("Rx_Online", false), ("Src", 2));
        Assert.True(r.Ask("cant-share", "projector").Causes.All(c => c.Id != "rx/offline") && r.Ask("device-not-answering", "rx") is { Known: true, Fix: null }, "not in use");
        r.With(("Src", 1));
        var d = r.Ask("cant-share", "projector");
        Assert.True(d.Causes[0].Id == "rx/offline" && d.Fix is { Steps: ["Select Table dock."] }, "in use, so it matters for the picture: " + All(d));
        r.With(("Dock_Online", false));
        d = r.Ask("cant-share", "projector");
        Assert.True(d.Fix == null && d.Notes.Contains("The table dock could be used instead, but it isn't answering either."), "that one is down too: " + All(d));
        r.With(("Dock_Online", true), ("Room_Fb", false));
        Assert.True(r.Ask("device-not-answering", "rx").Fix == null, "the room is off");
        r.With(("Room_Fb", true));
        var id = r.Ask("device-not-answering", "rx").Fix!.Id;
        Assert.Equal(FixOutcome.Worked, r.T.FixAsync(new(1, "device-not-answering", "rx"), id, Room.Sam).GetAwaiter().GetResult().Outcome, "switched");
        Assert.True(!r.Models.Plan(1, new("select", "room", "Wireless")).Ok, "nobody is sent to the broken one");
        Assert.True(r.GoBack(r.Back()).Outcome == FixOutcome.Worked && r.R.Values["Src"] is (ushort)1, "but going back works");
    }

    [Test]
    public static void A_room_that_does_nothing_is_said_honestly_and_a_microphone_that_works_is_unknown()
    {
        using var r = new Room();
        r.Routes.Save(1, new("", "mic1", "Ceiling microphone", [new("unmute", "mic2")], "mic2"), "Sam");
        r.With(("Mic1_Online", false));
        r.R.Deaf = true;
        var d = r.Ask("cant-be-heard");
        Assert.True(d.Causes[0].Id == "mic1/offline" && d.Fix!.Note!.StartsWith("OpenVP can't tell whether the ceiling microphone works."), "says what it doesn't know: " + All(d));
        var f = r.Fix("cant-be-heard", d.Fix.Id);
        Assert.True(f.Outcome == FixOutcome.NotSeen && r.Marks.List().Count == 1, "not seen: " + f.Text);
        Assert.True(r.Back().Steps.SequenceEqual(["Mute the ceiling microphone."]), "taken back all the same: " + All(r.Back()));
    }

    [Test]
    public static void Only_what_the_confirmed_room_can_do_is_saved_and_suggestions_stay_suggestions()
    {
        using var r = new Room();
        var s = r.Routes.Suggestions(1);
        Assert.True(s.Any(a => a is { Device: "projector", Uses: "side" }) && s.Any(a => a is { Device: "mic1", Uses: "mic2" }) && s.Any(a => a is { Device: "rx", Uses: "dock" } && a.WhileSources!.SequenceEqual(["Wireless"])), "from the same kind: " + All(s));
        Assert.True(s.All(a => a.Uses != "mic1" && a.Uses != "projector") && r.Routes.Alternatives(1).List.Count == 0, "only what can be switched, and nothing is saved");
        Assert.True(Bad(() => r.Routes.Save(1, Side with { Steps = [new("select", "side", "HDMI 9")] }, "Sam")).Contains("HDMI 9"), "no such input");
        Assert.True(Bad(() => r.Routes.Save(1, Side with { Steps = [new("mute", "side")] }, "Sam")).Contains("no confirmed way"), "no such command");
        Assert.True(Bad(() => r.Routes.Save(1, Side with { Steps = [new("on", "projector")] }, "Sam")).Contains("broken"), "not the broken one");
        Assert.True(Bad(() => r.Routes.Save(1, Side with { Steps = [] }, "Sam")).Contains("what to switch") && Bad(() => r.Routes.Save(1, Side with { Hours = 1000 }, "Sam")).Contains("336"), "limits");
        var a = r.Routes.Save(1, Side, "Sam")!;
        Assert.True(a.ConfirmedBy == "Sam" && r.Routes.Suggestions(1).All(x => x is not { Device: "projector", Uses: "side" }) && r.Routes.Save(1, Side with { Id = "nope" }, "Sam") == null, "saved");
        r.Models.Unconfirm(1, ["side/power-command"]);
        r.With(("Proj_Online", false));
        Assert.True(r.Routes.Problem(1, a) != null && r.Ask("device-not-answering", "projector").Fix == null, "not when the model isn't confirmed any more");
        var file = Path.Combine(r.P.Slot(1).Io.Folder, "alternatives.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"confirmedBy\": \"Sam\",", ""));
        Assert.True(r.Routes.Alternatives(1) is { List.Count: 0, Error: not null }, "one nobody confirmed isn't used");
        File.WriteAllText(file, "nonsense");
        Assert.True(r.Routes.Alternatives(1) is { List.Count: 0, Error: not null }, "a damaged file");
    }

    [Test]
    public static void A_step_that_fails_stops_it_and_what_was_done_can_be_undone()
    {
        using var r = new Room();
        r.Routes.Save(1, Side, "Sam");
        r.With(("Proj_Online", false));
        r.R.Refuses = "Side_On";
        var f = r.Fix("device-not-answering", r.Ask("device-not-answering").Fix!.Id);
        Assert.True(f.Outcome == FixOutcome.Failed && f.Text.Contains("nothing was switched") && r.Marks.List().Count == 0 && r.Routes.Back(1, Room.Sam).Count == 0, "the first: " + f.Text);
        r.R.Refuses = "Side_H1";
        f = r.Fix("device-not-answering", r.Ask("device-not-answering").Fix!.Id);
        Assert.True(f.Outcome == FixOutcome.Failed && f.Text.StartsWith("Only a part could be done: Turn the side display on.") && !f.Text.Contains("Side_"), "the second: " + f.Text);
        Assert.True(r.Marks.List().Count == 1 && r.GoBack(r.Back()).Outcome == FixOutcome.Worked && r.R.Values["Side_Fb"] is false && r.Marks.List().Count == 0, "undone");
    }

    // ------------------------------------------------------------------ REST and MCP

    [Test]
    public static void Rest_and_Mcp_with_permissions_slots_and_lock()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var rt = Rt.In(s.P.Slot(1));
        using (var m = new RoomModels(s.P)) { m.Save(1, Model); m.Confirm(1, m.Get(1)!.AllRoles().Select(r => r.Ref), "Sam"); }
        s.Get("/api/slots/1/room-model/state");
        foreach (var (n, v) in new (string, object)[] { ("Room_Fb", true), ("Proj_Online", true), ("Proj_Online", false), ("Side_Online", true), ("Side_Fb", true), ("Side_Fb", false), ("Side_In", (ushort)2) }) rt.TrySetSignal(n, v);
        const string Url = "/api/slots/1/alternatives";
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var tech = Token("operator"); using var other = Token("programmer", [2]); using var prog = Token("programmer");
        var body = new { device = "projector", name = "Side <b>", uses = "side", steps = new[] { new { action = "on", target = "side" } } };
        Assert.Equal(403, tech.Post(Url, body).Status, "takes LoadProgram"); Assert.Equal(403, other.Get(Url).Status, "not another slot");
        Assert.True(prog.Post(Url, body) is { Status: 403 } t && t.Text.Contains("Only a person") && s.Post(Url, body).Status == 403, "a token or key confirms nothing");
        var got = viewer.Get(Url);
        Assert.True(got.Status == 200 && got.Json.GetProperty("suggestions").GetArrayLength() >= 2 && got.Json.GetProperty("alternatives").GetArrayLength() == 0 && got.Json.GetProperty("whyNotConfirm").GetString() != null && got.Text.Contains("Turn") == false, "a viewer reads: " + got.Text);

        Assert.True(s.Post("/api/users", new { name = "ina", password = "correct horse battery", role = "Programmer" }).Status is 200 or 201, "a person");
        using var ina = new SecClient(s);
        Assert.Equal(200, ina.Post("/api/login", new { user = "ina", password = "correct horse battery" }).Status, "signs in");
        var saved = ina.Post(Url, body);
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("confirmedBy").GetString() == "ina", "a person confirms: " + saved.Text);
        Assert.Equal(400, ina.Post(Url, new { device = 5 }).Status, "a wrong type"); Assert.Equal(404, ina.Put(Url + "/nope", body).Status, "no such one");

        var q = new { symptom = "device-not-answering", device = "projector" };
        var fix = tech.Post("/api/slots/1/troubleshoot", q).Json.GetProperty("fix");
        var agreed = new { q.symptom, q.device, fix = fix.GetProperty("id").GetString() };
        Assert.True(fix.GetProperty("steps").GetArrayLength() == 1 && viewer.Post("/api/slots/1/troubleshoot/fix", agreed).Status == 403, "a viewer can't: " + fix);
        var done = tech.Post("/api/slots/1/troubleshoot/fix", agreed);
        Assert.True(done.Status == 200 && done.Json.GetProperty("outcome").GetString() == "worked" && rt.Values["Side_Fb"] is true, "switched: " + done.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("troubleshoot.fix") && s.Get("/api/slots/1").Json.GetProperty("workarounds").GetArrayLength() == 1, "in the feed, and marked");

        var back = tech.Get(Url).Json.GetProperty("switchBack")[0];
        var go = $"{Url}/switch-back/{back.GetProperty("id").GetString()}";
        var plan = new { plan = back.GetProperty("plan").GetString() };
        Assert.Equal(403, viewer.Post(go, plan).Status, "a viewer doesn't"); Assert.Equal(403, other.Post(go, plan).Status, "nor from another slot");
        Assert.Equal(409, tech.Post(go, new { }).Status, "not unseen"); Assert.Equal(404, tech.Post($"{Url}/switch-back/x", plan).Status, "unknown");
        s.Post("/api/slots/1/lock", new { reason = "gala" }); Assert.Equal(423, tech.Post(go, plan).Status, "locked"); s.Delete("/api/slots/1/lock");
        Assert.True(rt.Values["Side_Fb"] is true, "nothing so far");

        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        (bool Error, string Text) Call(Dictionary<string, object?> args)
        {
            var r = c.CallToolAsync("run_without", args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var listed = Call(new() { ["slot"] = 1 });
        var entry = JsonDocument.Parse(listed.Text).RootElement.GetProperty("switchBack")[0];
        var args = new Dictionary<string, object?> { ["slot"] = 1, ["action"] = "switch-back", ["id"] = entry.GetProperty("id").GetString(), ["plan"] = entry.GetProperty("plan").GetString() };
        Assert.True(Call(args) is { Error: true } no && no.Text.Contains("AI testing"), "only in a test slot");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(Call(new(args) { ["plan"] = null }).Error && Call(new(args) { ["plan"] = "x" }).Error, "only an agreed plan");
        var r2 = Call(args);
        Assert.True(!r2.Error && r2.Text.Contains("\"worked\"") && rt.Values["Side_Fb"] is false && s.Get("/api/slots/1").Json.GetProperty("workarounds").GetArrayLength() == 0, "back: " + r2.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("alternative.back"), "in the feed");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.Equal(200, ina.Delete($"{Url}/{saved.Json.GetProperty("id").GetString()}").Status, "deleted");
        Assert.True(s.Get("/openvp-routes.js").Status == 200, "the page's script");
    }
}
