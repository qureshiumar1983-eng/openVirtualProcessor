using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Tests;

/// <summary>The symptom troubleshooter: each rule against a small fake room, the one fix, and the REST and MCP sides on a real server.</summary>
public static class TroubleshooterTests
{
    // ------------------------------------------------------------------ a room

    /// <summary>A program whose devices do what they are told, unless <see cref="Deaf"/>.</summary>
    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public readonly List<string> Set = new();
        public required ProgramSlot Slot;
        public bool Deaf;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList(); }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : v is ushort ? SigKind.Analog : SigKind.Serial;
        public bool TrySetSignal(string name, object value)
        {
            lock (Values)
            {
                if (!Values.ContainsKey(name)) return false;
                Values[name] = value; Set.Add(name);
            }
            Slot.Trace(name, KindOf(value), value, "logic");
            if (Deaf || value is false) return true;
            switch (name)
            {
                case "Disp_On": TrySetSignal("Disp_Pwr", true); break;
                case "Disp_H1": TrySetSignal("Disp_In", (ushort)1); break;
                case "Disp_H2": TrySetSignal("Disp_In", (ushort)2); break;
                case "Room_On": TrySetSignal("Room_Fb", true); break;
                case "Src_PC": TrySetSignal("Src", (ushort)1); break;
                case "Mute_Tog": TrySetSignal("Mute_Fb", !(bool)Values["Mute_Fb"]); break;
                case "Mic_Off": TrySetSignal("Mic_Fb", false); break;
                case "Vol": TrySetSignal("Vol_Fb", value); break;
            }
            return true;
        }
    }

    private static RoomRole Fb(string meaning, string control, params RoomValue[] v) => new(meaning, "feedback", control, v);
    private static RoomRole Cmd(string meaning, params RoomValue[] v) => new(meaning, "command", null, v);

    private static readonly RoomRole[] DisplayRoles =
    [
        Fb("power", "Disp_Pwr"), Cmd("power", new RoomValue("on", "Disp_On")), Fb("online", "Disp_Online"),
        Fb("input", "Disp_In", new RoomValue("HDMI 1", Value: "1"), new RoomValue("HDMI 2", Value: "2")), Cmd("input", new RoomValue("HDMI 1", "Disp_H1"), new RoomValue("HDMI 2", "Disp_H2"))
    ];

    private sealed class Room : IDisposable
    {
        public readonly Processor P = new(Paths.TempData(), 2);
        public readonly RoomModels Models;
        public readonly PlaybookEngine Books;
        public readonly SlotLocks Locks;
        public readonly Troubleshooter T;
        public readonly Rt R;
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public static readonly Principal Sam = Principal.ForRole(OpenVP.Core.Security.Role.Admin, "Sam", "10.0.0.2");

        public Room(RoomModel? model = null, bool confirm = true)
        {
            Models = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            R = new Rt { Slot = P.Slot(1) };
            foreach (var n in new[] { "Disp_Pwr", "Disp_On", "Disp_Online", "Disp_H1", "Disp_H2", "Room_On", "Room_Fb", "Src_PC", "Mute_Tog", "Mute_Fb", "Mic_Off", "Mic_Fb" }) R.Values[n] = false;
            foreach (var n in new[] { "Disp_In", "Src", "Vol", "Vol_Fb" }) R.Values[n] = (ushort)0;
            P.Slot(1).Load("fake", R); P.Slot(1).Start();
            Models.Save(1, model ?? new RoomModel("Boardroom", "", [Fb("power", "Room_Fb"), Cmd("power", new RoomValue("on", "Room_On"))], [new("display-1", "Display", "display", Roles: DisplayRoles)]));
            if (confirm) Models.Confirm(1, Models.Get(1)!.AllRoles().Select(r => r.Ref), "Sam");
            Locks = new SlotLocks(null);
            Books = new PlaybookEngine(new PlaybookStore(P.DataDirectory), new SlotPlaybookRoom(P, new RoomPlaybookNames(Models)), new SlotPlaybookExecutor(P), Locks);
            T = new Troubleshooter(P, Models, Books, null, () => Now, TimeSpan.FromMilliseconds(600));
        }

        public Room With(params (string Name, object Value)[] v) { foreach (var (n, x) in v) R.TrySetSignal(n, x is int i ? (ushort)i : x); R.Set.Clear(); return this; }
        public Diagnosis Ask(string symptom, string? device = null, string? want = null) => T.Diagnose(new(1, symptom, device, want), PlaybookActor.InTheRoom);
        public FixResult Fix(string symptom, string id, string? want = null, PlaybookActor? by = null) => T.FixAsync(new(1, symptom, null, want), id, by ?? PlaybookActor.InTheRoom).GetAwaiter().GetResult();
        public void Dispose() { Books.Dispose(); Models.Dispose(); P.Dispose(); }
    }

    private static PlaybookRefusal Refused(Action a)
    {
        try { a(); } catch (PlaybookSessionException e) { return e.Reason; }
        throw new AssertException("wasn't refused");
    }
    private static string All(Diagnosis d) => JsonSerializer.Serialize(d);

    // ------------------------------------------------------------------ rules

    [Test]
    public static void Wrong_input_asks_what_is_wanted_then_switches_and_checks()
    {
        using var r = new Room().With(("Room_Fb", true), ("Disp_Online", true), ("Disp_Pwr", true), ("Disp_In", 2));
        var d = r.Ask("cant-share");
        Assert.True(!d.Known && d.Fix == null && d.Question is { Id: "want", Choices.Count: 2 } && d.Checked.Contains("The display is on."), "asks, claims nothing: " + All(d));
        d = r.Ask("cant-share", want: "hdmi1");
        Assert.True(d.Text == "The display is on HDMI 2, but you want HDMI 1." && d.Fix is { Question: "Switch the display to HDMI 1?", Risk: "medium", WhyNot: null }, "names it: " + All(d));
        Assert.True(!All(d).Contains("Disp_"), "no signal names");
        Assert.Equal(0, r.R.Set.Count, "looking sets nothing");
        var f = r.Fix("cant-share", d.Fix!.Id, "hdmi1");
        Assert.True(f.Outcome == FixOutcome.Worked && f.Text == "Done. The display is on HDMI 1." && !f.After.Known, "worked: " + f.Text);
        Assert.True(r.R.Set.Contains("Disp_H1") && !r.R.Set.Contains("Disp_H2") && r.R.Values["Disp_H1"] is false, "pressed that one and let go");
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.Fix("cant-share", d.Fix.Id, "hdmi1")), "once only");
        Assert.True(r.Ask("cant-share", want: "HDMI 2").Fix != null && r.With(("Disp_In", 2)).Ask("cant-share", want: "HDMI 1").Fix != null, "after one that worked, the next is offered at once");
        Assert.Equal(PlaybookRefusal.Invalid, Refused(() => r.Ask("no-picture", want: "HDMI 9")), "not a choice");
        Assert.Equal(PlaybookRefusal.Invalid, Refused(() => r.Ask("headache")), "not a symptom");
    }

    [Test]
    public static void Room_off_comes_before_a_dark_display_and_program_before_all()
    {
        using var r = new Room().With(("Room_Fb", true), ("Room_Fb", false), ("Disp_Online", true), ("Disp_Pwr", true), ("Disp_Pwr", false));
        var d = r.Ask("no-picture");
        Assert.True(d.Causes.Count == 1 && d.Causes[0].Id == "room/off" && d.Fix!.Text == "Turn the room on.", "the room is off: " + All(d));
        Assert.Equal("room/off", r.Ask("wont-turn-on").Causes[0].Id, "also when that is the complaint");
        r.With(("Room_Fb", true));
        d = r.Ask("no-picture");
        Assert.True(d.Causes[0] is { Id: "display-1/off", Certainty: Certainty.Likely } && d.Playbooks[0].Id == "no-picture", "then the display: " + All(d));
        r.P.Slot(1).Stop();
        d = r.Ask("no-sound");
        Assert.True(d.Causes is [{ Id: "program", Certainty: Certainty.Certain }] && d.Fix == null && d.Playbooks.Any(p => p.Id == "program-stopped"), "nothing else counts: " + All(d));
        Assert.Equal("program", r.T.Diagnose(new(2, "program-stopped"), PlaybookActor.InTheRoom).Causes[0].Id, "an empty slot");
    }

    [Test]
    public static void An_offline_device_is_the_cause_and_what_it_last_said_is_not()
    {
        using var r = new Room().With(("Room_Fb", true), ("Disp_Pwr", true), ("Disp_Pwr", false), ("Disp_Online", true), ("Disp_Online", false));
        var d = r.Ask("no-picture");
        Assert.True(d.Causes is [{ Id: "display-1/offline" }] && d.Fix == null && d.Playbooks.Any(p => p.Id == "device-not-answering"), "offline, and no claim that it is off: " + All(d));
    }

    [Test]
    public static void Says_it_does_not_know_and_uses_nothing_unconfirmed()
    {
        using var never = new Room();
        var d = never.Ask("no-picture");
        Assert.True(!d.Known && d.Fix == null && d.Text.StartsWith("OpenVP can't tell what is wrong.") && d.Unknown.Contains("Whether the display is on isn't known.") && d.Playbooks.Count > 0, "never set isn't off: " + All(d));
        Assert.True(!All(d).Contains("Disp_"), "no signal names in what isn't known");
        using var un = new Room(confirm: false).With(("Room_Fb", true), ("Disp_Pwr", true), ("Disp_Pwr", false));
        d = un.Ask("no-picture");
        Assert.True(!d.Known && d.Fix == null && d.Notes.Count == 1, "suggestions count for nothing: " + All(d));
        // The state is confirmed but the way to change it isn't: the cause, and no fix.
        using var half = new Room(confirm: false);
        half.Models.Confirm(1, ["display-1/power-feedback"], "Sam");
        half.With(("Disp_Pwr", true), ("Disp_Pwr", false));
        d = half.Ask("no-picture");
        Assert.True(d.Causes[0].Id == "display-1/off" && d.Fix == null, "no fix from a suggestion: " + All(d));
    }

    [Test]
    public static void Sound_mute_volume_and_microphones()
    {
        var model = new RoomModel("", "", [Fb("mute", "Mute_Fb"), Cmd("mute", new RoomValue("toggle", "Mute_Tog")), Fb("volume", "Vol_Fb"), new RoomRole("volume", "command", "Vol")],
            [new("mic", "Table microphone", "microphone", Roles: [Fb("mute", "Mic_Fb"), Cmd("mute", new RoomValue("off", "Mic_Off"))])]);
        using var r = new Room(model).With(("Mute_Fb", true), ("Vol_Fb", 30000), ("Vol_Fb", 0), ("Mic_Fb", true));
        var d = r.Ask("no-sound");
        Assert.True(d.Causes.Select(c => c.Id).SequenceEqual(["room/muted", "room/quiet"]), "muted first, then the volume: " + All(d));
        Assert.Equal(FixOutcome.Worked, r.Fix("no-sound", d.Fix!.Id).Outcome, "unmuted");
        d = r.Ask("no-sound");
        Assert.True(d.Fix is { Text: "Set the volume to 25%." }, "a careful volume: " + All(d));
        Assert.Equal("Done. The volume is 25%.", r.Fix("no-sound", d.Fix!.Id).Text, "set");
        d = r.Ask("cant-be-heard");
        Assert.True(d.Causes[0].Text == "The table microphone is muted." && d.Fix!.Risk == "medium", "others will hear the room: " + All(d));
    }

    [Test]
    public static void Source_and_input_are_compared_only_by_a_telling_name()
    {
        RoomModel Model(string a, string b) => new("", "", [Fb("source", "Src", new RoomValue(a, Value: "1"), new RoomValue("Apple TV", Value: "2")), Cmd("source", new RoomValue(a, "Src_PC"), new RoomValue("Apple TV", "Room_On"))],
            [new("d", "Display", "display", Roles: [Fb("input", "Disp_In", new RoomValue(b, Value: "1"), new RoomValue("HDMI 2", Value: "2")), Cmd("input", new RoomValue(b, "Disp_H1"), new RoomValue("HDMI 2", "Disp_H2"))])]);
        using var named = new Room(Model("Laptop", "Laptop (HDMI 1)")).With(("Src", 1), ("Disp_In", 2));
        var d = named.Ask("no-picture");
        Assert.True(d.Text == "The display is on HDMI 2, but the source is Laptop." && d.Fix!.Text == "Switch the display to Laptop (HDMI 1).", "told apart by name: " + All(d));
        using var ports = new Room(Model("HDMI 1", "HDMI 1")).With(("Src", 1), ("Disp_In", 2));
        d = ports.Ask("no-picture");
        Assert.True(!d.Known && d.Question?.Id == "want", "HDMI 1 of a switcher isn't HDMI 1 of the display: " + All(d));
        d = ports.Ask("no-picture", want: "Apple TV");
        Assert.True(d.Causes[0].Id == "room/source" && d.Text == "The room is set to HDMI 1, but you want Apple TV.", "the source: " + All(d));
    }

    [Test]
    public static void With_two_displays_it_asks_which_and_only_calls_one_a_possibility()
    {
        RoomDevice D(string id, string pwr) => new(id, id, "display", Roles: [Fb("power", pwr)]);
        using var r = new Room(new RoomModel("", "", null, [D("left", "Disp_Pwr"), D("right", "Mic_Fb")])).With(("Disp_Pwr", true), ("Disp_Pwr", false), ("Mic_Fb", true));
        var d = r.Ask("no-picture");
        Assert.True(d.Question?.Id == "device" && d.Causes[0].Certainty == Certainty.Possible && d.Text.StartsWith("It could be this: "), "asks: " + All(d));
        Assert.True(r.Ask("no-picture", "left").Causes[0].Certainty == Certainty.Likely && !r.Ask("no-picture", "right").Known, "each by its id");
    }

    [Test]
    public static void Panels_and_watched_devices()
    {
        using var r = new Room();
        var panel = r.P.Slot(1).RegisterDevice(3, "TSW-1060", "");
        Assert.True(r.Ask("panel-offline").Causes[0] is { Certainty: Certainty.Possible }, "never connected proves little");
        panel.AttachConnection(); Assert.True(!r.Ask("panel-offline").Known, "connected"); panel.DetachConnection();
        Assert.True(r.Ask("panel-offline").Causes[0].Evidence[0].StartsWith("It lost its connection"), "lost: " + All(r.Ask("panel-offline")));

        var w = r.P.Slot(1).Io.DeviceWatches;
        var t = r.Now; w.UseClock(() => t);
        r.Models.Save(1, r.Models.Get(1)! with { Devices = [new("p", "Projector", "projector", Connection: new RoomConnection(Socket: "10.0.0.5:4352"), Roles: [Fb("power", "Disp_Pwr")])] }, r.Models.Get(1)!.Revision);
        r.Models.Confirm(1, ["p"], "Sam");
        w.Add(new DeviceWatchDef { Name = "X", Kind = "tcp", Target = "10.0.0.5:4352", ClosedForSeconds = 5 });
        w.Add(new DeviceWatchDef { Name = "Blind", Kind = "tcp", Target = "10.0.0.6:23", ClosedForSeconds = 5 });
        foreach (var host in new[] { "10.0.0.5:4352", "10.0.0.6:23" }) r.P.Slot(1).Io.Sockets.Open("TCPClient", "client", "tcp", "", host);
        t += TimeSpan.FromSeconds(6);
        var d = r.Ask("no-picture");
        Assert.True(d.Causes.Select(x => x.Text).SequenceEqual(["The projector isn't answering the room's control system.", "The Blind isn't answering the room's control system."]) && d.Causes[1].Certainty == Certainty.Possible, "its own watch counts, another may: " + All(d));
        Assert.True(!All(d).Contains("10.0.0."), "no addresses");
    }

    // ------------------------------------------------------------------ the fix

    [Test]
    public static void A_fix_that_does_nothing_is_not_repeated_at_once_and_locks_and_changes_stop_it()
    {
        using var r = new Room().With(("Room_Fb", true), ("Disp_Online", true), ("Disp_Pwr", true), ("Disp_Pwr", false));
        r.R.Deaf = true;
        var d = r.Ask("no-picture");
        var f = r.Fix("no-picture", d.Fix!.Id);
        Assert.True(f.Outcome == FixOutcome.NotSeen && f.After.Fix == null && f.After.Causes[0].Id == "display-1/off", "said honestly: " + All(f.After));
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.Fix("no-picture", d.Fix.Id)), "no second press within the minute");
        r.Now += TimeSpan.FromSeconds(61);
        d = r.Ask("no-picture");
        Assert.True(d.Fix != null && d.Notes.Any(n => n.StartsWith("This was already tried")), "then again, with a note: " + All(d));

        r.Locks.Lock(1, Room.Sam, "live event", null);
        d = r.Ask("no-picture");
        r.R.Set.Clear();
        Assert.True(d.Fix!.WhyNot!.Contains("live event") && Refused(() => r.Fix("no-picture", d.Fix.Id)) == PlaybookRefusal.Forbidden && r.R.Set.Count == 0, "a lock stops it");
        r.Locks.Unlock(1, Room.Sam);
        Assert.Equal(PlaybookRefusal.Forbidden, Refused(() => r.Fix("no-picture", d.Fix.Id, by: PlaybookActor.Automatic)), "nor by itself");
        r.Models.Save(1, r.Models.Get(1)! with { Name = "New" }, r.Models.Get(1)!.Revision);
        Assert.Equal(PlaybookRefusal.Stale, Refused(() => r.Fix("no-picture", d.Fix.Id)), "the model changed under it");
        Assert.Equal(0, r.R.Set.Count, "nothing was set");
    }

    // ------------------------------------------------------------------ REST and MCP

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) =>
        new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());

    private static (OpsTestServer, Rt) Server(params string[] more)
    {
        var s = new OpsTestServer(more: more);
        var rt = new Rt { Slot = s.P.Slot(1) };
        rt.Values["Disp_On"] = false; rt.Values["Disp_Pwr"] = true;
        s.P.Slot(1).Load("fake", rt); s.P.Slot(1).Start();
        // Confirmed as an import brings it: over HTTP it takes a person.
        using (var m = new RoomModels(s.P)) { m.Save(1, new RoomModel("", "", null, [new("display-1", "Display <b>", "display", Roles: [Fb("power", "Disp_Pwr"), Cmd("power", new RoomValue("on", "Disp_On"))])])); m.Confirm(1, ["display-1"], "Sam"); }
        s.Get("/api/slots/1/room-model/state");
        rt.TrySetSignal("Disp_Pwr", false);
        rt.Set.Clear();
        return (s, rt);
    }

    [Test]
    public static void Rest_permissions_slots_lock_and_feed()
    {
        var (s, rt) = Server(); using var _ = s;
        using var viewer = Token(s, "read-only"); using var tech = Token(s, "operator"); using var other = Token(s, "programmer", [2]); using var none = new SecClient(s);
        const string Url = "/api/slots/1/troubleshoot";
        var q = new { symptom = "no-picture" };
        Assert.Equal(401, none.Post(Url, q).Status, "signed in only");
        Assert.Equal(403, other.Post(Url, q).Status, "not another slot"); Assert.Equal(403, other.Post(Url + "/fix", q).Status, "nor its fix");
        Assert.Equal(400, viewer.Post(Url, new { symptom = "x" }).Status, "a symptom it doesn't know");
        var v = viewer.Post(Url, q);
        Assert.True(v.Status == 200 && v.Json.GetProperty("fix").GetProperty("whyNot").GetString()!.Contains("permission") && v.Json.GetProperty("causes")[0].GetProperty("certainty").GetString() == "likely", "a viewer sees it and why not: " + v.Text);
        var fix = new { symptom = "no-picture", fix = v.Json.GetProperty("fix").GetProperty("id").GetString() };
        Assert.Equal(403, viewer.Post(Url + "/fix", fix).Status, "and can't do it");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.Equal(423, tech.Post(Url + "/fix", fix).Status, "locked");
        s.Delete("/api/slots/1/lock");
        Assert.Equal(409, tech.Post(Url + "/fix", new { symptom = "no-picture", fix = "guess" }).Status, "only what was offered");
        Assert.Equal(0, rt.Set.Count, "nothing pressed so far");
        var done = tech.Post(Url + "/fix", fix);
        Assert.True(done.Status == 200 && done.Json.GetProperty("outcome").GetString() == "worked", "done: " + done.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("troubleshoot.fix"), "in the feed");
        Assert.True(s.Get("/playbooks.html").Text.Contains("/troubleshoot"), "the page uses it");
    }

    [Test]
    public static void Mcp_looks_freely_and_fixes_only_in_a_test_slot()
    {
        var (s, rt) = Server("--OpenVP:McpRequireTestSlot=true"); using var _ = s;
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        (bool Error, string Text) Call(string tool, Dictionary<string, object?> args)
        {
            var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        var d = Call("troubleshoot_room", new() { ["slot"] = 1, ["symptom"] = "no-picture" });
        Assert.True(!d.Error && d.Text.Contains("display-1/off"), "looks: " + d.Text);
        var args = new Dictionary<string, object?> { ["slot"] = 1, ["symptom"] = "no-picture", ["fix"] = JsonDocument.Parse(d.Text).RootElement.GetProperty("fix").GetProperty("id").GetString() };
        var r = Call("apply_room_fix", args);
        Assert.True(r.Error && r.Text.Contains("Allow AI testing") && rt.Set.Count == 0, "not here: " + r.Text);
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        r = Call("apply_room_fix", args);
        Assert.True(!r.Error && r.Text.Contains("\"worked\"") && s.Get("/api/activity").Text.Contains("It worked. (MCP)"), "in a test slot: " + r.Text);
        Assert.True(Call("troubleshoot_room", new() { ["slot"] = 1, ["symptom"] = "x" }).Error, "a readable error");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
