using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.SimplSharpHost;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>Room checks made from a template and a confirmed room model, and the tests that ship with the SIMPL# starter.</summary>
public static class RoomCheckTemplateTests
{
    /// <summary>A room that does what it is told, and remembers it.</summary>
    private sealed class Fake(ProgramSlot slot) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new()
        {
            ["Room_On"] = false, ["Room_Off"] = false, ["Room_Fb"] = false, ["Disp_On"] = false, ["Disp_Off"] = false, ["Disp_Fb"] = (ushort)0, ["In"] = (ushort)0, ["In_Fb"] = (ushort)0,
            ["Src_Laptop"] = false, ["Src_PC"] = false, ["Src_Fb"] = "", ["Vol"] = (ushort)50000, ["Vol_Fb"] = (ushort)0, ["Vol_Up"] = false, ["Mute_On"] = false, ["Mute_Off"] = false, ["Mute_Fb"] = false,
            ["Scr_Up"] = false, ["Scr_Down"] = false, ["Scr_Fb"] = true, ["Lift_Down"] = false, ["Err"] = "", ["Online"] = true, ["Tog"] = false
        };
        public readonly List<string> Did = [];
        public bool OffWorks = true;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v switch { bool => SigKind.Digital, ushort => SigKind.Analog, _ => SigKind.Serial };
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Did) return Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList(); }
        public void Set(string name, object value) { lock (Did) Values[name] = value; slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value)
        {
            if (!Values.ContainsKey(name)) return false;
            Set(name, value);
            if (value is false) return true;
            lock (Did) Did.Add(value is true ? name : $"{name}={value}");
            switch (name)
            {
                case "Room_On": Set("Room_Fb", true); break;
                case "Room_Off": if (OffWorks) Set("Room_Fb", false); break;
                case "Disp_On": Set("Disp_Fb", (ushort)1); break;
                case "Disp_Off": Set("Disp_Fb", (ushort)2); break;
                case "In": Set("In_Fb", value); break;
                case "Src_Laptop": Set("Src_Fb", "Laptop"); break;
                case "Src_PC": Set("Src_Fb", "PC"); break;
                case "Vol": Set("Vol_Fb", (ushort)((ushort)value * 1000.0 / 65535 + 64536)); break; // signed, -1000 to 0
                case "Mute_On": Set("Mute_Fb", true); break;
                case "Mute_Off": Set("Mute_Fb", false); break;
                case "Scr_Down": Set("Scr_Fb", false); break;
                case "Scr_Up": Set("Scr_Fb", true); break;
            }
            return true;
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly Processor P = new(Paths.TempData(), 1);
        public readonly RoomCheckService S;
        public readonly Fake Rt;
        public ProgramSlot Slot => P.Slot(1);
        public Rig() { S = new RoomCheckService(P); Rt = new Fake(Slot); Slot.Load("fake", Rt); Slot.Start(); }
        public RoomCheckDraft Make(RoomModel? m, string type = "boardroom", int? volume = null) => RoomCheckTemplates.For(Slot, m, RoomCheckTemplates.Find(type)!, volume);
        /// <summary>Saves the draft as the page does and runs it, without waiting for an empty room.</summary>
        public RoomCheckRun Run(RoomCheckDraft d)
        {
            var suite = System.Text.RegularExpressions.Regex.Replace(d.Suite, "\"requireIdleMinutes\": \\d+", "\"requireIdleMinutes\": 0").Replace("30000", "300").Replace("60000", "300").Replace("15000", "300");
            var c = S.Store.Add(1, new RoomCheck { Name = "c" + S.Store.List(1).Count, Suite = suite, Depth = d.Depth, TimeoutSeconds = d.TimeoutSeconds }, Slot);
            Assert.True(c.Warnings.Count == 0, "no warnings: " + string.Join(" ", c.Warnings));
            return S.RunAsync(new RoomCheckRequest(1, c.Check.Id)).GetAwaiter().GetResult();
        }
        public void Dispose() { S.Dispose(); P.Dispose(); }
    }

    private static readonly RoomOrigin Yes = new(true, "Sam");
    private static RoomRole Fb(string meaning, string? control = null, params RoomValue[] values) => new(meaning, RoomDirection.Feedback, control, values) { Origin = Yes };
    private static RoomRole Cmd(string meaning, string? control = null, params RoomValue[] values) => new(meaning, RoomDirection.Command, control, values) { Origin = Yes };
    private static RoomDevice Dev(string id, string name, string kind, params RoomRole[] roles) => new(id, name, kind, Roles: roles) { Origin = Yes };
    private static readonly RoomRole[] RoomPower = [Cmd("power", null, new("on", "Room_On"), new("off", "Room_Off")), Fb("power", "Room_Fb")];

    private static RoomModel Room() => new RoomModel("Boardroom", "Boardroom",
        [
            .. RoomPower, Cmd("source", null, new("Laptop", "Src_Laptop"), new("PC", "Src_PC")), Fb("source", "Src_Fb", new("Laptop", Value: "Laptop"), new("PC", Value: "PC")),
            Cmd("volume", "Vol", new RoomValue("up", "Vol_Up")), Fb("volume", "Vol_Fb") with { Min = -1000, Max = 0 }, Cmd("mute", null, new("on", "Mute_On"), new("off", "Mute_Off")), Fb("mute", "Mute_Fb")
        ],
        [
            Dev("display", "Display", "display", Cmd("power", null, new("on", "Disp_On"), new("off", "Disp_Off")), Fb("power", null, new("on", When: "Disp_Fb=1"), new("off", "Disp_Fb", "2")),
                Cmd("input", "In", new("HDMI 1", Value: "1"), new("HDMI 2", Value: "2")), Fb("input", "In_Fb", new("HDMI 1", Value: "1"), new("HDMI 2", Value: "2")), Fb("error", "Err"), Fb("online", "Online")),
            Dev("screen", "Screen", "screen", Cmd("position", null, new("up", "Scr_Up"), new("down", "Scr_Down")), Fb("position", null, new("up", "Scr_Fb"), new("down", "Scr_Fb", "0"))),
            Dev("lift", "Lift", "other", Cmd("position", null, new RoomValue("down", "Lift_Down")), Fb("online", "Online")),
            Dev("touch-panel", "Touch panel", "touchpanel", Fb("online", "Online"))
        ]).Validated();

    [Test]
    public static void A_full_model_gives_a_check_that_passes_keeps_to_the_cap_and_turns_everything_off()
    {
        using var r = new Rig();
        var d = r.Make(Room());
        Assert.True(d.Depth == "full" && d.Gaps.SequenceEqual(["The Lift isn't moved: a check with nobody watching only moves projection screens."]), "one gap: " + string.Join(" | ", d.Gaps));
        var live = TestSuite.Parse(d.Suite).Live!;
        Assert.True(live is { RequireIdleMinutes: 30, AbortOnTouch: true } && live.Limits.Single() is { Control: "Vol", Max: 19661 or 19660 } && live.NeverPress.SequenceEqual(["Lift_Down", "Vol_Up"]), "the live block: " + d.Suite);
        Assert.True(r.Rt.Did.Count == 0, "making it presses nothing");
        var run = r.Run(d);
        Assert.True(run.Status == RoomHealth.Green && run.Tests.Count(t => t.Status == "PASS") == d.Tests.Count - 1, run.Reason + " " + JsonSerializer.Serialize(run.Tests)); // all but the faults, which nobody reads here
        var did = r.Rt.Did;
        Assert.Equal($"Room_On,Disp_On,In=1,In=2,Src_Laptop,Src_PC,Vol={live.Limits[0].Max / 2},Vol={live.Limits[0].Max},Mute_On,Mute_Off,Mute_Off,Scr_Down,Scr_Up,Scr_Up,Room_Off,Disp_Off", string.Join(",", did), "in this order");

        r.Rt.OffWorks = false;
        run = r.Run(d);
        Assert.True(run.Status == RoomHealth.Red, "a room that stays on is red: " + run.Reason);
        r.Rt.OffWorks = true; r.Rt.Set("Err", "Lamp failed");
        run = r.Run(d);
        Assert.True(run.Status == RoomHealth.Red && run.Reason.Contains("The display reports no error"), "so is a device with an error: " + run.Reason);

        Assert.True(TestSuite.Parse(r.Make(Room(), volume: 10).Suite).Live!.Limits[0].Max is 6553 or 6554, "another cap");
        foreach (var bad in new[] { 0, 101 }) Assert.Throws<ArgumentException>(() => r.Make(Room(), volume: bad));
    }

    [Test]
    public static void What_the_model_lacks_only_suggests_or_gets_wrong_is_a_gap_and_never_pressed()
    {
        using var r = new Rig();
        string Gaps(RoomCheckDraft d) => string.Join(" | ", d.Gaps);
        void Not(RoomCheckDraft d, params string[] signals) { foreach (var s in signals) Assert.True(!d.Suite.Contains($": \"{s}\""), $"{s} isn't sent: {d.Suite}"); }

        var d = r.Make(new RoomModel(Roles: RoomPower), "classroom");
        foreach (var what in new[] { "display or projector", "source or input", "volume", "mute", "touch panel", "microphone" }) Assert.True(d.Gaps.Any(g => g.StartsWith("The room model has no " + what)), what + ": " + Gaps(d));
        Assert.True(d.Depth == "full" && d.Tests.Contains("The room turns on") && !Gaps(r.Make(new RoomModel(Roles: RoomPower), "huddle")).Contains("microphone"), "a huddle room needs less");
        Assert.True(Gaps(r.Make(new RoomModel(Roles: RoomPower), "divisible")).Contains("open or divided"), "a divisible room can't be told");

        // Only suggested.
        d = r.Make(new RoomModel(Roles: [.. RoomPower, Cmd("volume", "Vol") with { Origin = new() }, Fb("volume", "Vol_Fb")]));
        Assert.True(Gaps(d).Contains("only suggests the volume of the room") && Gaps(d).Contains("The volume isn't tested"), Gaps(d));
        Not(d, "Vol");
        Assert.True(TestSuite.Parse(d.Suite).Live!.Limits.Single().Control == "Vol", "the cap holds for it all the same");

        // No sure way off: only a toggle, no off, no feedback, or a signal that is gone. Then nothing is pressed at all.
        foreach (var (power, why) in new (RoomRole[], string)[]
        {
            ([Cmd("power", null, new RoomValue("toggle", "Tog")), Fb("power", "Room_Fb")], "only a toggle"), ([Cmd("power", null, new RoomValue("on", "Room_On")), Fb("power", "Room_Fb")], "turn it off"),
            ([RoomPower[0]], "no feedback"), ([Cmd("power", null, new("on", "Room_On"), new("off", "Gone")), Fb("power", "Room_Fb")], "isn't in the program")
        })
        {
            var full = Room();
            d = r.Make(full with { Roles = [.. power, .. full.RoleList.Skip(2)], Devices = full.DeviceList.Skip(1).ToList() });
            Assert.True(d.Depth == "quiet" && Gaps(d).Contains(why) && Gaps(d).Contains("only looks") && QuietCheck.WhyNotQuiet(TestSuite.Parse(d.Suite)) == null, why + ": " + Gaps(d));
            Assert.True(!Gaps(d).Contains('_'), "no signal names: " + Gaps(d));
        }
        r.Rt.Did.Clear();
        Assert.True(r.Run(d).Status == RoomHealth.Green && r.Rt.Did.Count == 0, "and it runs");

        // A source without a way to turn the room off, one without feedback, and a volume that only goes up and down.
        var dev = Room().DeviceList[0];
        d = r.Make(new RoomModel(Roles: [Cmd("source", null, new RoomValue("PC", "Src_PC")), Fb("source", "Src_Fb", new RoomValue("PC", Value: "PC")), Cmd("volume", null, new RoomValue("up", "Vol_Up")), Fb("volume", "Vol_Fb")],
            Devices: [dev with { Roles = dev.RoleList.Select(x => x.Id == "input-feedback" ? x with { Values = [new("HDMI 1", Value: "1")] } : x).ToList() }]));
        Assert.True(Gaps(d).Contains("selecting one may turn something on") && Gaps(d).Contains("switches to HDMI 2” isn't tested") && Gaps(d).Contains("can't be held to a limit") && d.Tests.Contains("The display switches to HDMI 1"), Gaps(d));
        Not(d, "Src_PC", "Vol_Up");

        foreach (var none in new[] { null, new RoomModel(), new RoomModel(Roles: [Fb("power", "Room_Fb") with { Origin = new() }]) }) Assert.Throws<ArgumentException>(() => r.Make(none));
        r.Slot.Stop();
        Assert.True(Assert.Throws<ArgumentException>(() => r.Make(Room())).Message.Contains("Start the program"), "stopped");
    }

    [Test]
    public static void Odd_names_and_many_devices_still_make_a_valid_check()
    {
        using var r = new Rig();
        r.Rt.Values["Vol*?"] = (ushort)0; r.Rt.Values["odd] \"${x}"] = "";
        var many = Enumerable.Range(1, 100).Select(i => Dev("d" + i, "Same \"${name}\"", "display", Fb("online", "Online"))).ToList();
        var d = r.Make(new RoomModel("A \"room\"", Roles: [.. RoomPower, Cmd("volume", "Vol*?"), Fb("volume", "Vol_Fb"), Fb("error", "odd] \"${x}")], Devices: many));
        var s = TestSuite.Parse(d.Suite);
        Assert.True(s.Tests.Count == 90 && d.Gaps.Any(g => g.Contains("more than fits in one check")), "bounded, and says so: " + s.Tests.Count);
        Assert.True(!d.Gaps.Any(g => g.StartsWith("Look at")), "fits the program: " + string.Join(" | ", d.Gaps));
        Assert.Equal("divisible,classroom,huddle,boardroom,", string.Join(",", new[] { "Combined rooms", "lecture hall", "Huddle", "Meeting room", "Kitchen" }.Select(t => RoomCheckTemplates.Suggested(t)?.Id)), "suggested by the room's type");
    }

    // ------------------------------------------------------------------ through the server

    [Test]
    public static void Rest_and_mcp_make_a_check_that_can_be_saved_and_run_and_save_nothing_themselves()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        const string T = "/api/slots/1/checks/templates";
        Assert.True(s.Get(T).Json.GetProperty("templates").GetArrayLength() == 4 && s.Get(T).Json.GetProperty("suggested").ValueKind == JsonValueKind.Null, s.Get(T).Text);
        var no = s.Get(T + "/huddle");
        Assert.True(no.Status == 409 && no.Text.Contains("no room model yet"), no.Text);
        // The sources of the sample are an interlock, so the second turns the first off.
        var model = new RoomModel("Huddle 1", "Huddle", [Cmd("power", null, new("on", "source1_press"), new("off", "source2_press")), Fb("power", "source1_fb")]);
        var folder = s.P.Slot(1).Io.Folder; Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "room.json"), OpenVP.Core.Security.HumanMarks.Open(s.Dir).Sign(OpenVP.Core.Security.MarkedFile.RoomModel, 1, model.ToJson())); // as a person here confirmed it
        Assert.Equal("huddle", s.Get(T).Json.GetProperty("suggested").GetString(), "by its type");
        Assert.True(s.Get(T + "/palace").Status == 404 && s.Get(T + "/huddle?maxVolume=0").Status == 409, "bad requests");
        var made = s.Get(T + "/huddle");
        Assert.True(made.Status == 200 && made.Json.GetProperty("depth").GetString() == "full" && made.Json.GetProperty("gaps").GetArrayLength() == 3, made.Text);
        Assert.Equal(0, s.Get("/api/slots/1/checks").Json.GetProperty("checks").GetArrayLength(), "nothing saved");

        using var ro = new SecClient(s, s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!);
        Assert.Equal(200, ro.Get(T + "/huddle").Status, "a viewer may look");
        var two = s.Post("/api/tokens", new { name = "two", scope = "programmer", slots = new[] { 2 } }).Json.GetProperty("token").GetString()!;
        using (var o = new SecClient(s, two)) Assert.True(o.Get(T).Status == 403 && o.Get(T + "/huddle").Status == 403, "another slot's room stays hidden");
        using (var other = new QuietCheckTests.Mcp(s, two)) Assert.True(other.Call("list_room_checks", new() { ["slot"] = 1, ["template"] = "huddle" }).Error, "over MCP too");

        using var mcp = new QuietCheckTests.Mcp(s, s.Key);
        var bad = mcp.Call("list_room_checks", new() { ["slot"] = 1, ["template"] = "palace" });
        Assert.True(bad.Error && bad.Text.Contains("huddle, boardroom"), bad.Text);
        var draft = mcp.Call("list_room_checks", new() { ["slot"] = 1, ["template"] = "Huddle", ["maxVolume"] = 25 });
        Assert.True(!draft.Error && draft.Text.Contains("The room turns on"), draft.Text);
        var suite = JsonDocument.Parse(draft.Text).RootElement.GetProperty("suite").GetString()!.Replace("\"requireIdleMinutes\": 15", "\"requireIdleMinutes\": 0");
        var saved = mcp.Call("save_room_check", new() { ["slot"] = 1, ["name"] = "Huddle", ["depth"] = "full", ["suite"] = suite });
        Assert.True(!saved.Error && JsonDocument.Parse(saved.Text).RootElement.GetProperty("warnings").GetArrayLength() == 0, saved.Text);
        var run = mcp.Call("run_room_check", new() { ["slot"] = 1, ["checkId"] = JsonDocument.Parse(saved.Text).RootElement.GetProperty("check").GetProperty("id").GetString() });
        Assert.True(!run.Error && JsonDocument.Parse(run.Text).RootElement.GetProperty("status").GetString() == "green", run.Text);
    }

    // ------------------------------------------------------------------ the starter project

    [Test]
    public static void The_starters_suite_and_room_check_pass_on_the_starter_and_are_in_its_download()
    {
        var bin = Path.Combine(Paths.RepoRoot, "tests", "StarterProgram", "bin");
        var dll = Directory.GetFiles(bin, "StarterProgram.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        var folder = Path.Combine(Paths.RepoRoot, "templates", "simpl-sharp");
        using var p = new Processor(Paths.TempData(), 1);
        p.AddLoader(new SimplSharpLoader());
        p.LoadProgram(1, dll);
        var suite = TestSuite.Load(Path.Combine(folder, "StarterProgram.openvp-test.json"));
        var res = TestSuiteRunner.RunAsync(suite, p.Slot(1)).GetAwaiter().GetResult();
        Assert.True(res.Tests.Count == 6 && res.Tests.All(t => t.Status.ToString().Equals("pass", StringComparison.OrdinalIgnoreCase)), TestReports.Text(res));

        using var s = new RoomCheckService(p);
        var saved = s.Store.Add(1, new RoomCheck { Name = "Starter", Suite = File.ReadAllText(Path.Combine(folder, "StarterRoomCheck.openvp-test.json")) }, p.Slot(1));
        Assert.True(saved.Warnings.Count == 0 && saved.Check.Depth == "full", string.Join(" ", saved.Warnings));
        var run = s.RunAsync(new RoomCheckRequest(1, saved.Check.Id)).GetAwaiter().GetResult();
        Assert.True(run.Status == RoomHealth.Green, run.Reason);
        Assert.Equal((ushort)0, p.Slot(1).FindDevice(3)!.GetFeedback(new JoinKey(SigKind.Analog, 1)), "the level is back at 0");

        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(Templates.Default().SimplSharpZip()));
        foreach (var f in new[] { "StarterProgram.openvp-test.json", "StarterRoomCheck.openvp-test.json" }) Assert.True(zip.GetEntry("StarterProgram/" + f) != null, f);
    }
}
