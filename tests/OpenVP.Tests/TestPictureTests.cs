using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>The test picture (docs/test-picture.md): where it is open, switching the room to it, and the built-in playbooks that put answers next to the room's state.</summary>
public static class TestPictureTests
{
    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public readonly List<string> Set = new();
        public required ProgramSlot Slot;
        public bool Deaf;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, v.Value is bool ? SigKind.Digital : SigKind.Analog, v.Value)).ToList(); }
        public bool TrySetSignal(string name, object value)
        {
            lock (Values) { if (!Values.ContainsKey(name)) return false; Values[name] = value; Set.Add(name); }
            Slot.Trace(name, value is bool ? SigKind.Digital : SigKind.Analog, value, "logic");
            if (name == "Src_Lap" && value is true && !Deaf) TrySetSignal("Src", (ushort)1);
            return true;
        }
    }

    private static Rt Load(ProgramSlot slot)
    {
        var rt = new Rt { Slot = slot };
        foreach (var n in new[] { "Src_Lap", "Src_PC", "Disp_Pwr", "Disp_H1", "Mute_Fb" }) rt.Values[n] = false;
        foreach (var n in new[] { "Src", "Disp_In", "Vol_Fb" }) rt.Values[n] = (ushort)0;
        slot.Load("fake", rt); slot.Start();
        return rt;
    }

    private static readonly RoomModel Model = new("Boardroom", "", [
        new("source", "command", null, [new RoomValue("Laptop", "Src_Lap"), new RoomValue("Room PC", "Src_PC")]),
        new("source", "feedback", "Src", [new RoomValue("Laptop", Value: "1"), new RoomValue("Room PC", Value: "2")]),
        new("volume", "feedback", "Vol_Fb"), new("mute", "feedback", "Mute_Fb")],
        [new("display-1", "Display", "display", Roles: [new("power", "feedback", "Disp_Pwr"), new("input", "command", null, [new RoomValue("HDMI 1", "Disp_H1")])])]);

    private const string A = "aaaaaaaa", B = "bbbbbbbb", Laptop = "room|Laptop", Pc = "room|Room PC";
    private static readonly PlaybookActor User = PlaybookActor.InTheRoom, Tech = new(PlaybookCaller.Technician, "Sam");

    private sealed class Room : IDisposable
    {
        public readonly Processor P = new(Paths.TempData(), 2);
        public readonly RoomModels Models;
        public readonly TestPictures Pictures;
        public readonly PlaybookEngine Books;
        public readonly SlotLocks Locks = new(null);
        public readonly Rt R;
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public Room(bool confirm = true)
        {
            Models = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            R = Load(P.Slot(1));
            Models.Save(1, Model);
            if (confirm) Models.Confirm(1, Models.Get(1)!.AllRoles().Select(r => r.Ref), "Sam");
            Pictures = new TestPictures(Models, () => Now);
            Books = new PlaybookEngine(new PlaybookStore(P.DataDirectory), new SlotPlaybookRoom(P, new RoomPlaybookNames(Models, Pictures)), new SlotPlaybookExecutor(P, null, Pictures), Locks, null, () => Now, autoTick: false);
        }
        public void Pass(double s) { Now = Now.AddSeconds(s); Books.Tick(); }

        /// <summary>Goes on until the step with this id, or the end: answers in the order given, "Done" to instructions, yes to actions, and lets checks run out.</summary>
        public PlaybookSessionView Walk(string book, PlaybookActor by, string[] answers, Action<PlaybookSessionView>? at = null)
        {
            var left = new Queue<string>(answers);
            var v = Books.Start(book, new PlaybookSituation { Slot = 1 }, by);
            for (var i = 0; i < 200 && v.Phase != PlaybookPhase.Over; i++)
            {
                at?.Invoke(v);
                switch (v.Phase)
                {
                    case PlaybookPhase.Answer: v = Books.Answer(v.Id, v.Seq, left.Dequeue(), by); break;
                    case PlaybookPhase.Read or PlaybookPhase.Agree: v = Books.Continue(v.Id, v.Seq, by); break;
                    case PlaybookPhase.Act: Thread.Sleep(20); v = Books.Get(v.Id)!; break;
                    default: Pass(5); v = Books.Get(v.Id)!; break;
                }
            }
            Assert.Equal(0, left.Count, "every answer was asked for: " + v.Summary);
            return v;
        }
        public void Dispose() { Books.Dispose(); Models.Dispose(); P.Dispose(); }
    }

    private static readonly string[] ToTestPicture = ["no-signal", "no", "yes"];

    [Test]
    public static void Knows_where_it_is_open_and_never_guesses_the_source()
    {
        using var r = new Room();
        var t = r.Pictures;
        Assert.Equal("room|Laptop,room|Room PC,display-1|HDMI 1", string.Join(",", t.Sources(1).Select(s => s.Id)), "the confirmed sources and inputs");
        Assert.True(!t.Open(1) && t.Plan(1).Plan == null && t.Selected(1) == null, "nothing open");
        Assert.Equal(null, t.Here(1, A, "room|<b>", true), "a source the model doesn't have doesn't count");
        Assert.True(t.Open(1) && !t.Open(2) && t.Plan(1).Why!.Contains("Nobody chose"), "open, in this slot only, without a source");
        Assert.Equal(Laptop, t.Here(1, A, Laptop, true), "chosen");
        Assert.True(t.Plan(1).Plan is { Steps: [{ Signal: "Src_Lap" }] } && t.Selected(1) == null, "the exact signal; the feedback was never set, so it isn't known");
        r.R.TrySetSignal("Src", (ushort)2); Assert.True(t.Selected(1) == false, "another one");
        r.R.TrySetSignal("Src", (ushort)1); Assert.True(t.Selected(1) == true, "this one");
        t.Here(1, B, Pc, true);
        Assert.True(t.Plan(1).Why!.Contains("more than one") && t.Selected(1) == null, "two that differ");
        t.Here(1, B, Pc, false);
        Assert.True(t.Plan(1).Plan != null, "hidden is closed");
        t.Here(1, B, "display-1|HDMI 1", true); t.Here(1, A, null, false);
        Assert.True(t.Plan(1).Plan is { Steps: [{ Signal: "Disp_H1" }] } && t.Selected(1) == null, "an input of a display, without feedback");
        r.Now += TestPictures.Fresh + TimeSpan.FromSeconds(1);
        Assert.True(!t.Open(1), "not heard of any more");
        foreach (var bad in new[] { null, "", "short", "AAAAAAAA", "../../etc", new string('a', 33), "aaaaaaaa\n" }) Assert.Throws<ArgumentException>(() => t.Here(1, bad, null, true));
        for (var i = 0; i < 50; i++) { r.Now += TimeSpan.FromMilliseconds(1); t.Here(1, "screen" + i.ToString("00"), i == 0 ? Pc : Laptop, true); }
        Assert.True(t.Plan(1).Plan != null, "bounded: the first one made way");

        using var un = new Room(confirm: false);
        Assert.True(un.Pictures.Sources(1).Count == 0 && un.Pictures.Here(1, A, Laptop, true) == null && un.Pictures.Plan(1).Plan == null, "a suggested role is never used");
    }

    [Test]
    public static void No_picture_tells_source_switching_cable_and_display_apart()
    {
        PlaybookSessionView Go(Room r, bool open, params string[] more) =>
            r.Walk("no-picture", Tech, [.. ToTestPicture, .. more], v => { if (open && v.Step!.Id != "tp-awake") r.Pictures.Here(1, A, Laptop, true); });

        using (var r = new Room())
        {
            r.R.TrySetSignal("Disp_Pwr", true); r.R.Set.Clear();
            var links = 0;
            var v = r.Walk("no-picture", Tech, [.. ToTestPicture, "bars", "no"], v => { if (v.Step!.TestPicture) links++; r.Pictures.Here(1, A, Laptop, true); });
            Assert.Equal("source-fault", v.Step!.Id, v.Summary!);
            Assert.True(links == 1 && r.R.Set.Count(x => x == "Src_Lap") == 2 && !r.R.Set.Contains("Src_PC"), "one step gave the address; the source was pressed and let go");
            Assert.True(v.History.Any(h => h.StepId == "tp-show" && h.Outcome == "done" && h.Detail!.Contains("Select Laptop")), "says what it did");
            Assert.Equal("tp-cable", Go(r, true, "bad").Step!.Id, "damaged bars");
            Assert.Equal("path-fault", Go(r, true, "none", "yes").Step!.Id, "selected, and fine when connected directly");
            Assert.Equal("display-fault", Go(r, true, "none", "no").Step!.Id, "nor directly");
            r.R.Deaf = true; r.R.TrySetSignal("Src", (ushort)2);
            Assert.Equal("not-switched", Go(r, true, "none").Step!.Id, "the room stays on another source");
            Assert.Equal(PlaybookResult.Fixed, Go(r, true, "bars", "yes").Result, "or it is simply fixed");
        }
        using (var r = new Room())
        {
            r.R.TrySetSignal("Disp_Pwr", true); r.R.Set.Clear();
            Assert.Equal("path-fault", Go(r, false, "yes", "none", "yes", "yes").Step!.Id, "page not signed in: asks instead, and nothing is pressed");
            Assert.Equal(0, r.R.Set.Count, "nothing pressed");
            r.Locks.Lock(1, Principal.ForRole(OpenVP.Core.Security.Role.Admin, "Pat", "10.0.0.2"), "live event", null);
            var v = Go(r, true, "bars", "yes");
            Assert.True(r.R.Set.Count == 0 && v.History.Any(h => h.StepId == "tp-show" && h.Outcome == "refused"), "a locked slot: by hand");
        }
        using (var r = new Room(confirm: false))
        {
            var v = Go(r, true, "bars", "yes");
            Assert.True(r.R.Set.Count == 0 && v.History.Any(h => h.StepId == "tp-show" && h.Outcome == "unavailable"), "no confirmed model: by hand");
        }
        using (var r = new Room())
        {
            r.R.TrySetSignal("Disp_Pwr", true);
            Assert.Equal("panel-fault", r.Walk("no-picture", Tech, ["dark", "no", "no"]).Step!.Id, "reports on, dark, no menu");
            var u = r.Walk("no-picture", User, ["no-signal", "no"]);
            Assert.True(u.Step!.Id == "hand-over" && u.History.All(h => !h.StepId.StartsWith("tp-")), "someone in the room gets none of it");
        }
    }

    [Test]
    public static void Sound_and_sharing_put_answers_next_to_the_rooms_state()
    {
        using var r = new Room();
        r.R.TrySetSignal("Mute_Fb", true); r.R.TrySetSignal("Mute_Fb", false);
        r.R.TrySetSignal("Vol_Fb", (ushort)1000);
        Assert.Equal("volume-stuck", r.Walk("no-sound", User, ["no"]).Step!.Id, "turned up, and still at 2%");
        r.R.TrySetSignal("Vol_Fb", (ushort)30000);
        Assert.Equal("laptop-silent", r.Walk("no-sound", User, ["no", "laptop", "no", "no"]).Step!.Id, "the laptop itself");
        Assert.Equal("hand-over", r.Walk("no-sound", User, ["no", "laptop", "no", "yes"]).Step!.Id, "the laptop is fine, so the room");
        Assert.Equal("muted-again", r.Walk("no-sound", User, ["no", "call", "no"], v => { if (v.Step!.Id == "ask-final") r.R.TrySetSignal("Mute_Fb", true); }).Step!.Id, "muted meanwhile");

        r.R.TrySetSignal("Disp_Pwr", true);
        string[] start = ["cable", "no", "no", "none"];
        void Open(PlaybookSessionView v) => r.Pictures.Here(1, A, Laptop, true);
        Assert.Equal("program-fault", r.Walk("laptop-wont-share", Tech, [.. start, "yes", "no"], Open).Step!.Id, "the bars arrive, the program doesn't");
        Assert.Equal("tech-run", r.Walk("laptop-wont-share", Tech, [.. start, "no", "direct"], Open).Step!.Id, "the way to the display");
        r.R.Deaf = true; r.R.TrySetSignal("Src", (ushort)2);
        Assert.Equal("not-switched", r.Walk("laptop-wont-share", Tech, [.. start, "no"], Open).Step!.Id, "the switching");
        Assert.Equal("hand-over", r.Walk("laptop-wont-share", User, start).Step!.Id, "for someone in the room it ends there");
    }

    [Test]
    public static void The_format_takes_show_and_testPicture()
    {
        const string Book = """
            { "id": "tp", "title": "T", "appliesTo": { "symptoms": ["x"] }, "steps": [
              { "id": "a", "kind": "say", "text": "Open it.", "testPicture": true, "next": "b" },
              { "id": "b", "kind": "act", "text": "Show it?", "do": "show", "risk": "medium", "approvedFor": ["technician"], "onPass": "c", "onFail": "n" },
              { "id": "c", "kind": "ask", "text": "Bars?", "testPicture": true, "answers": [ { "id": "y", "text": "Y", "next": "e" }, { "id": "n", "text": "N", "next": "n" } ] },
              { "id": "e", "kind": "end", "result": "fixed", "text": "Ok." }, { "id": "n", "kind": "end", "result": "escalate", "text": "No." } ] }
            """;
        var pb = Playbook.Parse(Book);
        Assert.True(pb.Steps[0] is SayStep { TestPicture: true } && pb.Steps[1] is ActStep { Action.Do: "show" } && pb.Steps[2] is AskStep { TestPicture: true }, "read");
        Assert.Equal(pb.ToJson(), Playbook.Parse(pb.ToJson()).ToJson(), "round trip");
        void Bad(string json, string part) => Assert.True(Assert.Throws<PlaybookFormatException>(() => Playbook.Parse(json)).Message.Contains(part), part);
        Bad(Book.Replace("\"medium\"", "\"low\""), "risk is medium or high");
        Bad(Book.Replace("\"do\": \"show\"", "\"do\": \"show\", \"control\": \"X\""), "takes no \"control\"");
        Bad(Book.Replace("\"testPicture\": true, \"next\"", "\"testPicture\": 1, \"next\""), "must be true or false");
    }

    [Test]
    public static void Rest_and_mcp_permissions_slots_and_the_test_slot_rule()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var rt = Load(s.P.Slot(1));
        // Confirmed as an import brings it: over HTTP it takes a person.
        using (var m = new RoomModels(s.P)) { m.Save(1, Model); m.Confirm(1, m.Get(1)!.AllRoles().Select(r => r.Ref), "Sam"); }
        s.Get("/api/slots/1/room-model/state");
        rt.TrySetSignal("Disp_Pwr", true); rt.Set.Clear();
        string TokenOf(string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString()!;
        var techToken = TokenOf("operator");
        using var viewer = new SecClient(s, TokenOf("read-only")); using var other = new SecClient(s, TokenOf("programmer", [2])); using var none = new SecClient(s);
        const string Url = "/api/slots/1/test-picture";
        var here = new { screen = A, source = Laptop, visible = true };
        Assert.Equal(401, none.Post(Url, here).Status, "signed in only");
        Assert.Equal(403, other.Post(Url, here).Status, "not another slot");
        Assert.Equal(400, viewer.Post(Url, new { screen = "../x", visible = true }).Status, "a bad id");
        Assert.Equal(400, viewer.Post(Url, new[] { 1 }).Status, "not an object");
        var r = viewer.Post(Url, here);
        Assert.True(r.Status == 200 && r.Json.GetProperty("source").GetString() == Laptop && r.Json.GetProperty("sources").GetArrayLength() == 3, "counted: " + r.Text);
        var page = none.Get("/testpicture.html");
        Assert.True(page.Status == 200 && page.Text.Contains("Test picture with colour bars"), "the picture itself needs no sign-in");

        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + techToken } })).GetAwaiter().GetResult();
        (bool Error, string Text, JsonElement Json) Call(string tool, Dictionary<string, object?> args)
        {
            var x = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            var text = string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (x.IsError == true, text, j);
        }
        var v = Call("start_playbook", new() { ["slot"] = 1, ["id"] = "no-picture" });
        var id = v.Json.GetProperty("id").GetString();
        string StepId() => v.Json.GetProperty("step").GetProperty("id").GetString()!;
        void Look() => v = Call("get_playbook_session", new() { ["slot"] = 1, ["sessionId"] = id, ["waitSeconds"] = 10 });
        Dictionary<string, object?> Args(string action, string? answer) => new() { ["slot"] = 1, ["sessionId"] = id, ["seq"] = v.Json.GetProperty("seq").GetInt32(), ["action"] = action, ["answer"] = answer };
        void Step(string action, string? answer = null) { v = Call("playbook_step", Args(action, answer)); Assert.True(!v.Error, action + ": " + v.Text); Look(); }
        Look();
        Step("answer", "no-signal"); Step("continue"); Step("answer", "no"); Step("answer", "yes");
        Assert.True(StepId() == "tp-open" && v.Json.GetProperty("step").GetProperty("testPicture").GetBoolean(), "asks for the test picture: " + v.Text);
        viewer.Post(Url, here); Step("continue");
        Assert.Equal("tp-show", StepId(), "it is open, so it offers to switch");
        var refused = Call("playbook_step", Args("continue", null));
        Assert.True(refused.Error && refused.Text.Contains("Allow AI testing") && rt.Set.Count == 0, "not in this slot: " + refused.Text);
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        viewer.Post(Url, here); Step("continue");
        Assert.True(StepId() == "tp-seen" && rt.Set.Contains("Src_Lap"), "switched: " + v.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("Switch the room to the computer with the test picture"), "in the feed");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
