using System.IO.Compression;
using System.Text;
using OpenVP.Core;
using OpenVP.Core.Rooms;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>The room model: saving and confirming it, reading the room's state, planning actions, checking it against a program, and proposing one.</summary>
public static class RoomModelTests
{
    /// <summary>Signals in a dictionary; a "graph" runtime lists all of them from the start, as SIMPL Windows does.</summary>
    private class Named : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new();
        public required ProgramSlot Slot;
        public Action? OnStart;
        public string Kind => "fake";
        public string ProgramName { get; init; } = "Fake";
        public void Start() => OnStart?.Invoke();
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList();
        public static SigKind KindOf(object v) => v switch { bool => SigKind.Digital, ushort => SigKind.Analog, _ => SigKind.Serial };
        /// <summary>The program sets a signal (traced, as a runtime does on a change).</summary>
        public void Set(string name, object value) { Values[name] = value; Slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value) { if (!Values.ContainsKey(name)) return false; Set(name, value); return true; }
    }

    private sealed class Fixture : IDisposable
    {
        public readonly Processor P = new(Paths.TempData());
        public readonly RoomModels Rooms;
        public Named Rt = null!;
        public ProgramSlot Slot => P.Slot(1);
        public Fixture(params (string, object)[] signals) { Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20)); Load("Fake", null, signals); }
        public void Load(string program, Action<Named>? onStart, params (string, object)[] signals)
        {
            Rt = new Named { Slot = Slot, ProgramName = program };
            foreach (var (n, v) in signals) Rt.Values[n] = v;
            var rt = Rt;
            if (onStart != null) rt.OnStart = () => onStart(rt);
            Slot.Load("fake", rt);
            Slot.Start();
        }
        public RoomModel SaveConfirmed(RoomModel m)
        {
            var s = Rooms.Save(1, m);
            return Rooms.Confirm(1, s.AllRoles().Select(r => r.Ref).Concat(s.DeviceList.Select(d => d.Id)).ToList(), "Sam");
        }
        public void Dispose() { Rooms.Dispose(); P.Dispose(); }
    }

    private static RoomRole Fb(string meaning, string? control = null, params RoomValue[] values) => new(meaning, RoomDirection.Feedback, control, values);
    private static RoomRole Cmd(string meaning, string? control = null, params RoomValue[] values) => new(meaning, RoomDirection.Command, control, values);

    private static readonly (string, object)[] RoomSignals =
    [
        ("Room_On_Fb", false), ("Room_On", false), ("Room_Off", false), ("Disp_Pwr_Fb", false), ("Disp_Tog", false), ("Disp_In_Fb", (ushort)0), ("Disp_In", (ushort)0),
        ("Vol_Fb", (ushort)0), ("Vol", (ushort)0), ("Mute_Fb", false), ("Mute_Tog", false), ("Disp_Err", ""), ("Disp_Online", false)
    ];

    private static RoomModel Room() => new("Boardroom", "boardroom",
        [
            Fb("power", "Room_On_Fb"), Cmd("power", null, new RoomValue("on", "Room_On"), new RoomValue("off", "Room_Off")),
            Fb("volume", "Vol_Fb"), Cmd("volume", "Vol"), Fb("mute", "Mute_Fb"), Cmd("mute", null, new RoomValue("toggle", "Mute_Tog"))
        ],
        [new RoomDevice("display", "Display", "display", Roles:
        [
            Fb("power", null, new RoomValue("on", When: "Disp_Pwr_Fb=1")), Cmd("power", null, new RoomValue("toggle", "Disp_Tog")),
            Fb("input", "Disp_In_Fb", new RoomValue("HDMI 1", Value: "1"), new RoomValue("HDMI 2", Value: "2")),
            Cmd("input", "Disp_In", new RoomValue("HDMI 1", Value: "1"), new RoomValue("HDMI 2", Value: "2")),
            Fb("error", "Disp_Err"), Fb("online", "Disp_Online")
        ])]);

    private static RoomStateItem Of(RoomState s, string reference) =>
        s.Room.Concat(s.Devices.SelectMany(d => d.Items)).FirstOrDefault(i => i.Ref == reference) ?? throw new AssertException($"no {reference} in: {s.Text}");

    // ---------------------------------------------------------------- state

    [Test]
    public static void The_rooms_own_signal_says_it_is_in_use_once_a_person_confirmed_it()
    {
        using var f = new Fixture(("Occ_Fb", false));
        Assert.True(!f.Rooms.InUse(1), "no model");
        f.Rooms.Save(1, new RoomModel("Boardroom", "boardroom", [Fb("occupied", "Occ_Fb")]));
        f.Rt.Set("Occ_Fb", true);
        Assert.True(!f.Rooms.InUse(1), "a suggestion doesn't count");
        f.Rooms.Confirm(1, ["room/occupied-feedback"], "Sam");
        Assert.True(f.Rooms.InUse(1) && f.Rooms.State(1).Text == "The room is occupied.", f.Rooms.State(1).Text);
        f.Rt.Set("Occ_Fb", false);
        Assert.True(!f.Rooms.InUse(1) && f.Rooms.State(1).Text == "The room is empty.", f.Rooms.State(1).Text);
        f.Slot.Stop();
        Assert.True(!f.Rooms.InUse(1), "can't be read: doesn't hold a check back");
        Assert.Throws<ArgumentException>(() => f.Rooms.Save(1, new RoomModel("a", "b", [Cmd("occupied", "Occ_Fb")])));
    }

    [Test]
    public static void State_is_unknown_until_the_program_sets_a_signal_and_then_plain_words()
    {
        using var f = new Fixture(RoomSignals);
        f.SaveConfirmed(Room());
        var s = f.Rooms.State(1);
        Assert.True(s.Room.Concat(s.Devices[0].Items).All(i => !i.Known && i.Value == "unknown"), "nothing was ever set: " + s.Text);
        Assert.True(Of(s, "display/power-feedback").Reason!.Contains("Disp_Pwr_Fb"), "says which signal");

        f.Rt.Set("Disp_Online", true); f.Rt.Set("Disp_Pwr_Fb", true); f.Rt.Set("Disp_In_Fb", (ushort)2); f.Rt.Set("Vol_Fb", (ushort)26214); f.Rt.Set("Disp_Err", "Lamp failed");
        f.Rt.Set("Room_On_Fb", true); f.Rt.Set("Room_On_Fb", false);
        s = f.Rooms.State(1);
        Assert.Equal("The display is on HDMI 2.", Of(s, "display/input-feedback").Text, "input");
        Assert.Equal("The display is on.", Of(s, "display/power-feedback").Text, "power");
        Assert.Equal(40, Of(s, "room/volume-feedback").Percent, "volume");
        Assert.Equal("The display reports an error: Lamp failed.", Of(s, "display/error-feedback").Text, "error text");
        Assert.Equal("The room is off.", Of(s, "room/power-feedback").Text, "off, because the program was seen to turn it off");
        Assert.True(!Of(s, "room/mute-feedback").Known, "mute was never set");

        f.Rt.Set("Disp_In_Fb", (ushort)9);
        var odd = Of(f.Rooms.State(1), "display/input-feedback");
        Assert.True(!odd.Known && odd.Reason!.Contains("no name for"), "an input without a name isn't guessed: " + odd.Text);

        f.Rt.Set("Disp_Online", false);
        s = f.Rooms.State(1);
        Assert.Equal("offline", Of(s, "display/online-feedback").Value, "offline");
        Assert.True(Of(s, "display/power-feedback") is { Stale: true, Text: "The display is on, going by what it last reported." }, "stale: " + s.Text);
    }

    [Test]
    public static void State_says_unknown_for_missing_signals_two_states_at_once_and_a_stopped_program()
    {
        using var f = new Fixture(("Src1", true), ("Src2", true), ("Level", (ushort)500), ("A", true), ("B", false));
        f.SaveConfirmed(new RoomModel(Roles:
        [
            Fb("source", null, new RoomValue("Laptop", "Src1"), new RoomValue("PC", "Src2")), Fb("power", "Gone"), Fb("volume", "Level") with { Min = 0, Max = 100 },
            Fb("mute", null, new RoomValue("on", When: "B=1 or A=1"), new RoomValue("off", When: "A=1 and B=1"))
        ]));
        var s = f.Rooms.State(1);
        Assert.True(Of(s, "room/source-feedback") is { Known: false } two && two.Reason!.Contains("Laptop and PC"), "two at once: " + s.Text);
        Assert.True(Of(s, "room/power-feedback").Reason!.Contains("no signal Gone"), "missing");
        Assert.True(Of(s, "room/volume-feedback") is { Known: false } v && v.Reason!.Contains("outside"), "out of range");
        Assert.Equal("The sound is muted.", Of(s, "room/mute-feedback").Text, "A is high, so \"B or A\" holds whatever B is");
        f.Rt.Set("A", false);
        Assert.True(!Of(f.Rooms.State(1), "room/mute-feedback").Known, "now it hangs on B, which was never set");
        f.Rt.Set("B", true); f.Rt.Set("A", true);
        Assert.True(Of(f.Rooms.State(1), "room/mute-feedback").Reason!.Contains("on and off"), "both conditions hold");
        f.Rt.Set("Src1", false); f.Rt.Set("Src2", false);
        Assert.Equal("No source is selected.", Of(f.Rooms.State(1), "room/source-feedback").Text, "both known low");

        f.Slot.Stop();
        s = f.Rooms.State(1);
        Assert.True(s.Problem!.Contains("isn't running") && s.Room.All(i => !i.Known), "stopped: " + s.Text);
        f.Slot.Unload();
        Assert.True(f.Rooms.State(1).Problem!.Contains("No program"), "empty slot");
    }

    [Test]
    public static void Signals_set_while_the_program_starts_are_remembered_and_forgotten_on_reload()
    {
        using var f = new Fixture(RoomSignals);
        f.SaveConfirmed(Room());
        f.Load("Fake", rt => { rt.Set("Room_On_Fb", true); rt.Set("Room_On_Fb", false); }, RoomSignals);
        Assert.Equal("off", Of(f.Rooms.State(1), "room/power-feedback").Value, "set during start-up");
        f.Load("Fake", null, RoomSignals);
        Assert.Equal("unknown", Of(f.Rooms.State(1), "room/power-feedback").Value, "a new load starts over");
    }

    [Test]
    public static void Slot_is_traced_only_while_a_model_reads_signals()
    {
        using var f = new Fixture(RoomSignals);
        Assert.True(!f.Slot.TraceWanted, "no model: no tracing");
        f.Rooms.Save(1, new RoomModel(Roles: [Cmd("power", null, new RoomValue("on", "Room_On"))]));
        Assert.True(!f.Slot.TraceWanted, "commands alone need none");
        f.Rooms.Save(1, Room());
        Assert.True(f.Slot.TraceWanted, "feedback does");
        Assert.True(f.Rooms.Delete(1) && !f.Slot.TraceWanted && f.Rooms.Get(1) == null, "deleting it stops");
        Assert.True(!f.Rooms.Delete(1), "nothing left to delete");
        f.Rooms.Save(1, Room());
        f.Rooms.Dispose();
        Assert.True(!f.Slot.TraceWanted, "disposing stops");
    }

    // ---------------------------------------------------------------- confirming

    [Test]
    public static void Only_confirm_confirms_and_a_changed_role_has_to_be_confirmed_again()
    {
        using var f = new Fixture(RoomSignals);
        var claimed = Room();
        claimed = claimed with { Roles = claimed.RoleList.Select(r => r with { Origin = new(true, "an assistant") }).ToList() };
        var m = f.Rooms.Save(1, claimed);
        Assert.True(m.AllRoles().All(r => !r.Role.Origin.Confirmed), "a caller can't save something as confirmed");
        Assert.True(f.Rooms.State(1) is { Unconfirmed: 7 } none && none.Room.Count == 0 && none.Text.Contains("confirmed"), "nothing unconfirmed is read: " + f.Rooms.State(1).Text);
        f.Rt.Set("Room_On_Fb", true);
        var all = f.Rooms.State(1, includeUnconfirmed: true);
        Assert.True(!Of(all, "room/power-feedback").Confirmed && all.Text.Contains("The room is on. (Not confirmed.)"), "marked when asked for: " + all.Text);
        var refused = f.Rooms.Plan(1, new("on", "room"));
        Assert.True(!refused.Ok && refused.Steps.Count == 0 && refused.Text.Contains("confirm"), "no action from a suggestion: " + refused.Text);
        Assert.Equal(0, RoomActions.Available(m).Count, "nor offered");

        m = f.Rooms.Confirm(1, ["room/power-command", "display/power-command"], "Sam");
        Assert.True(m.DeviceList[0].Origin is { Confirmed: true, ConfirmedBy: "Sam" }, "confirming a role confirms its device");
        Assert.True(!m.DeviceList[0].RoleList.First(r => r.Id == "input-command").Origin.Confirmed, "but not its other roles");
        Assert.True(f.Rooms.Plan(1, new("on", "room")).Ok, "now it can be done");
        Assert.Throws<ArgumentException>(() => f.Rooms.Confirm(1, ["room/nothing"], "Sam"));
        Assert.Throws<ArgumentException>(() => f.Rooms.Confirm(1, ["display"], " "));

        var edited = m with { Roles = m.RoleList.Select(r => r.Id == "power-command" ? r with { Values = [new RoomValue("on", "Room_Off")] } : r).ToList() };
        m = f.Rooms.Save(1, edited);
        Assert.True(!m.RoleList.First(r => r.Id == "power-command").Origin.Confirmed, "changed: a person looks again");
        Assert.True(m.DeviceList[0].RoleList.First(r => r.Id == "power-command").Origin.Confirmed, "untouched: stays");
        Assert.True(!f.Rooms.Unconfirm(1, ["display"]).DeviceList[0].Origin.Confirmed, "and back");
        Assert.Throws<RoomModelConflictException>(() => f.Rooms.Save(1, edited, expectedRevision: 1));
    }

    [Test]
    public static void Model_is_saved_with_the_slots_devices_and_a_broken_file_is_kept_aside()
    {
        using var f = new Fixture(RoomSignals);
        var m = f.SaveConfirmed(Room());
        var file = Path.Combine(f.Slot.Io.Folder, "room.json");
        using (var again = new RoomModels(f.P)) Assert.Equal(m.ToJson(), again.Get(1)!.ToJson(), "read back by another instance");

        File.WriteAllText(file, m.ToJson().Replace("Boardroom", "Restored room"));
        Assert.Equal("Restored room", f.Rooms.Get(1)!.Name, "a file replaced on disk (a snapshot restore) is noticed");
        File.WriteAllText(file, "{ not json");
        Assert.True(f.Rooms.Get(1) == null && f.Rooms.LoadError(1)!.Contains("couldn't be read"), "broken: no model, and why");
        Assert.True(f.Rooms.State(1).Text.Contains("no room model"), "the state still answers");
        f.Rooms.Save(1, Room());
        Assert.True(f.Rooms.LoadError(1) == null && File.ReadAllText(file + ".bad") == "{ not json", "the broken file is kept beside the new one");
        File.WriteAllText(file, """{ "roles": [null], "devices": null }""");
        Assert.True(f.Rooms.Get(1) == null && f.Rooms.LoadError(1) != null, "valid JSON that isn't a model");
    }

    [Test]
    public static void Models_without_a_clear_meaning_are_refused()
    {
        void Bad(string part, RoomModel m) { var e = Assert.Throws<ArgumentException>(() => m.Validated()); Assert.True(e.Message.Contains(part), $"\"{part}\" in: {e.Message}"); }
        Bad("isn't a kind", new RoomModel(Devices: [new("a", "A", "toaster")]));
        Bad("called", new RoomModel(Devices: [new("a", "TV", "display"), new("b", "tv", "display")]));
        Bad("device id", new RoomModel(Devices: [new("../x", "TV", "display")]));
        Bad("the id", new RoomModel(Devices: [new("room", "TV", "display")]));
        Bad("IP ID", new RoomModel(Devices: [new("a", "TV", "display", Connection: new(IpId: "ZZ"))]));
        Bad("only be read", new RoomModel(Roles: [Cmd("error", "X")]));
        Bad("two power feedback", new RoomModel(Roles: [Fb("power", "X"), Fb("power", "Y")]));
        Bad("needs named values", new RoomModel(Roles: [Cmd("power", "X")]));
        Bad("needs named values", new RoomModel(Roles: [Fb("source", "X")]));
        Bad("at character", new RoomModel(Roles: [Fb("power", null, new RoomValue("on", When: "X = ("))]));
        Bad("\"for\"", new RoomModel(Roles: [Fb("power", null, new RoomValue("on", When: "X=1 for 2s"))]));
        Bad("pulse or set", new RoomModel(Roles: [Cmd("power", "X", new RoomValue("on", Do: "explode"))]));
        Bad("minimum", new RoomModel(Roles: [Fb("volume", "X") with { Min = 9, Max = 3 }]));
        Bad("isn't something", new RoomModel(Roles: [Fb("online", "X")]));
        var made = new RoomModel(Devices: [new("", "Left TV", "display"), new("left-tv", "Other", "display")]).Validated();
        Assert.Equal("left-tv-2,left-tv", string.Join(",", made.DeviceList.Select(d => d.Id)), "made ids avoid the given ones");
    }

    // ---------------------------------------------------------------- actions

    [Test]
    public static void Actions_become_exact_steps_and_nothing_is_carried_out()
    {
        using var f = new Fixture(RoomSignals);
        var m = f.SaveConfirmed(Room());
        string Now() => string.Join(",", f.Rt.Values.Select(v => $"{v.Key}={v.Value}"));
        RoomPlan Do(string action, string? target = null, string? value = null) => f.Rooms.Plan(1, new(action, target, value));
        string Step(RoomPlan p) => p.Ok && p.Steps.Count == 1 ? $"{p.Steps[0].Do} {p.Steps[0].Signal} {p.Steps[0].Value}".Trim() : $"[{p.Ok}] {p.Text}";

        Assert.Equal("pulse Room_On", Step(Do("turn on")), "no target: the room, though the display has power too");
        Assert.Equal("set Disp_In 2", Step(Do("select", "the display", "hdmi2")), "an input by a loosely written name");
        Assert.True(Do("select", "Display", "HDMI 2").Steps[0].Value is ushort, "the value has the signal's own type");
        Assert.Equal("set Vol 26214", Step(Do("volume", null, "40%")), "a level");
        Assert.True(Do("select", null, "HDMI 1") is { Ok: true, Text: "Switch the display to HDMI 1." }, "the only thing that can select");

        Assert.True(!Do("mute").Ok && Do("mute").Text.Contains("opposite"), "a toggle isn't pressed blind: " + Do("mute").Text);
        f.Rt.Set("Mute_Fb", true); f.Rt.Set("Mute_Fb", false);
        Assert.Equal("pulse Mute_Tog", Step(Do("mute")), "known off: toggling mutes");
        Assert.True(Do("unmute") is { Ok: true, Steps.Count: 0 }, "already unmuted: nothing to do");
        f.Rt.Values.Remove("Room_Off");
        var before = Now();

        Assert.True(!Do("volume", null, "140").Ok && !Do("volume", null, "loud").Ok && !Do("volume").Ok, "no such level");
        Assert.True(Do("select", "display", "VGA").Text.Contains("HDMI 1, HDMI 2"), "lists the choices");
        Assert.True(Do("on", "projector").Text.Contains("no \"projector\"") && !Do("dance").Ok, "unknown target and action");
        Assert.True(Do("on").Revision == m.Revision && Do("on").Generation == f.Slot.Generation, "says what it was planned against");
        Assert.True(RoomActions.Available(m).Any(a => a is { Action: "select", Target: "Display" } && a.Values.Contains("HDMI 2")), "offered");
        Assert.True(!Do("off").Ok && Do("off").Text.Contains("Room_Off"), "a signal that is gone");
        Assert.Equal(before, Now(), "no signal was touched by planning");
        f.Slot.Stop();
        Assert.True(!Do("on").Ok, "not running");
    }

    [Test]
    public static void Signed_levels_and_ambiguous_targets()
    {
        using var f = new Fixture(("L", (ushort)0), ("LFb", (ushort)65136), ("A", false), ("B", false));
        f.SaveConfirmed(new RoomModel(Roles: [Cmd("volume", "L") with { Min = -800, Max = 0 }, Fb("volume", "LFb") with { Min = -800, Max = 0 }],
            Devices: [new("d1", "Left TV", "display", Roles: [Cmd("power", null, new RoomValue("on", "A"))]), new("d2", "Right TV", "display", Roles: [Cmd("power", null, new RoomValue("on", "B"))])]));
        Assert.Equal(50, Of(f.Rooms.State(1), "room/volume-feedback").Percent, "-400 is halfway from -800 to 0");
        Assert.True(f.Rooms.Plan(1, new("volume", Value: "50")).Steps[0].Value is (ushort)65136, "and back");
        Assert.True(f.Rooms.Plan(1, new("on")) is { Ok: false } q && q.Text.Contains("Left TV or Right TV"), "asks which one");
        Assert.True(!f.Rooms.Plan(1, new("on", "display")).Ok && f.Rooms.Plan(1, new("on", "right tv")).Steps[0].Signal == "B", "by kind is ambiguous, by name isn't");
    }

    // ---------------------------------------------------------------- checking

    [Test]
    public static void Check_reports_wrong_types_and_drift_after_a_program_change()
    {
        using var f = new Fixture(RoomSignals);
        f.SaveConfirmed(Room());
        var c = f.Rooms.Check(1)!;
        Assert.True(c.Ok && c.Drifted == 0 && !c.ProgramChanged && c.Findings.All(x => x.Problem == "not-set-yet"), "fits: " + c.Text);
        f.Rooms.Save(1, Room() with { Roles = [Fb("volume", "Room_On_Fb"), Fb("power", "Vol_Fb"), Cmd("power", null, new RoomValue("on", "Never_Was"))] });
        c = f.Rooms.Check(1)!;
        Assert.True(c.Findings.Count(x => x.Problem == "wrong-type") == 2 && c.Drifted == 0, "wrong from the start isn't drift: " + string.Join("; ", c.Findings));

        f.SaveConfirmed(Room());
        RoomCheck? heard = null;
        f.Rooms.Drifted += x => heard = x;
        f.Load("Fake v2", null, RoomSignals.Where(s => s.Item1 != "Room_On_Fb").Append(("Room_On_Feedback", false)).Select(s => s.Item1 == "Disp_In_Fb" ? ("Disp_In_Fb", (object)"") : s).ToArray());
        Assert.Eventually(() => heard != null, "the new program is checked by itself");
        Assert.True(heard is { Ok: false, ProgramChanged: true, ModelProgram: "Fake", Drifted: 2 }, "drift: " + heard!.Text + string.Join("; ", heard.Findings));
        var gone = heard.Findings.First(x => x.Problem == "missing-signal");
        Assert.True(gone.Drift && gone.Ref == "room/power-feedback" && gone.Suggestion!.Contains("Room_On_Feedback"), "names a likely replacement: " + gone);
        Assert.True(f.P.RecentLog(1).Any(l => l.Level == "Warning" && l.Message.StartsWith("Room model:")), "and the slot log says so");
        f.Rooms.Save(1, f.Rooms.Get(1)! with { Name = "Renamed" });
        Assert.Equal(2, f.Rooms.Check(1)!.Drifted, "saving something else doesn't hide the drift");
    }

    // ---------------------------------------------------------------- proposing

    private static Processor RealProcessor()
    {
        var p = new Processor(Paths.TempData());
        p.AddLoader(new SimplSharpLoader());
        p.AddLoader(new SimplLoader());
        return p;
    }

    private static string Show(RoomModel m) => string.Join("\n", m.AllRoles().Select(r => $"{r.Ref} {r.Role.Control} [{string.Join(", ", r.Role.ValueList.Select(v => $"{v.Name}={v.Control}"))}] {r.Role.Origin.Confidence} {string.Join(" ", r.Role.Origin.Evidence ?? [])}"))
        + "\n" + string.Join("\n", m.DeviceList.Select(d => $"{d.Id} {d.Name} {d.Kind} {d.Connection}"));

    [Test]
    public static void Proposes_the_source_select_example_and_it_works_once_confirmed()
    {
        using var p = RealProcessor();
        using var rooms = new RoomModels(p);
        p.LoadProgram(1, Path.Combine(Paths.RepoRoot, "examples", "programs", "source-select", "SourceSelect.smw"));
        Assert.Eventually(() => p.Slot(1).Runtime!.GetSignals().Any(s => s.Name == "label4" && s.Value is "Laptop"), "the program sent its labels");
        var m = rooms.AddProposal(1);
        Assert.True(m.AllRoles().All(r => r.Role.Origin is { Confirmed: false, Confidence: > 0 and < 1, Evidence.Count: > 0 }) && m.DeviceList.All(d => !d.Origin.Confirmed), "all unconfirmed, each with its reasons: " + Show(m));
        var src = m.RoleList.First(r => r.Id == "source-command");
        Assert.Equal("HDMI 1=src1_press,HDMI 2=src2_press,Apple TV=src3_press,Laptop=src4_press", string.Join(",", src.ValueList.Select(v => $"{v.Name}={v.Control}")), "named by the texts: " + Show(m));
        Assert.Equal("toggle=power_press", string.Join(",", m.RoleList.First(r => r.Id == "power-command").ValueList.Select(v => $"{v.Name}={v.Control}")), "power_press works a Toggle");
        Assert.Equal("power_fb", m.RoleList.First(r => r.Id == "power-feedback").Control!, "power feedback");
        Assert.True(m.RoleList.Any(r => r.Id == "volume-command" && r.Control == "volume") && m.RoleList.Any(r => r.Id == "volume-feedback" && r.Control == "volume"), "one signal both ways");
        Assert.True(m.DeviceList is [{ Kind: "touchpanel", Connection.IpId: "03" }], "the panel is the only device: " + Show(m));
        Assert.True(rooms.Check(1)!.Ok, "a proposal fits its own program: " + string.Join("; ", rooms.Check(1)!.Findings));

        Assert.True(!rooms.Plan(1, new("select", Value: "Apple TV")).Ok, "not before a person confirms");
        rooms.Confirm(1, ["room/source-command", "room/source-feedback"], "Sam");
        var plan = rooms.Plan(1, new("select", Value: "Apple TV"));
        Assert.True(plan is { Ok: true, Steps: [{ Do: "pulse", Signal: "src3_press" }] }, plan.Text);
        Assert.True(p.Slot(1).ForcePulse(plan.Steps[0].Signal), "carry it out");
        Assert.Eventually(() => Of(rooms.State(1), "room/source-feedback").Text == "The source is Apple TV.", "the state follows");
        Assert.Equal(rooms.Get(1)!.AllRoles().Count(), rooms.AddProposal(1).AllRoles().Count(), "proposing again adds nothing twice");
        Assert.True(rooms.Get(1)!.RoleList.First(r => r.Id == "source-command").Origin.Confirmed, "and leaves what is confirmed alone");
    }

    [Test]
    public static void Proposes_little_for_samples_that_say_little()
    {
        using var p = RealProcessor();
        p.LoadProgram(1, Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"));
        var m = RoomModelProposer.Propose(p.Slot(1));
        Assert.Equal("source-command,source-feedback,volume-command,volume-feedback", string.Join(",", m.RoleList.Select(r => r.Id).Order(StringComparer.Ordinal)), "sources and volume only (toggle_press, both_a and hello_press aren't roles): " + Show(m));
        foreach (var name in new[] { "logic-gates/LogicGates.smw", "eisc-a/EiscPairA.smw", "eisc-b/EiscPairB.smw" })
        {
            p.LoadProgram(1, Path.Combine(Paths.RepoRoot, "examples", "programs", name));
            m = RoomModelProposer.Propose(p.Slot(1));
            Assert.True(m.RoleList.Count == 0 && m.DeviceList.All(d => d.Kind == "touchpanel"), $"{name} has nothing to propose but its panel: " + Show(m));
        }
        p.Slot(1).Unload();
        Assert.True(RoomModelProposer.Propose(p.Slot(1)).Empty, "an empty slot");
    }

    [Test]
    public static void Proposes_from_panel_labels_for_a_simplsharp_program()
    {
        using var p = RealProcessor();
        using var rooms = new RoomModels(p);
        p.LoadProgram(1, Paths.SmartObjectDll);
        using (var file = File.OpenRead(Path.Combine(Paths.RepoRoot, "samples", "SmartObjectProgram", "SmartObjectPanel.openvp-sg.json")))
            new SmartGraphicsStore(p.DataDirectory).Install(1, 0x03, file, "SmartObjectPanel.openvp-sg.json");
        Assert.Eventually(() => p.Slot(1).Devices.Count == 2, "panels registered");
        var m = rooms.AddProposal(1);
        var projector = m.DeviceList.FirstOrDefault(d => d.Kind == "projector") ?? throw new AssertException("no projector: " + Show(m));
        Assert.Equal("on=IPID03.out.d10", string.Join(",", projector.RoleList.First(r => r.IsCommand).ValueList.Select(v => $"{v.Name}={v.Control}")), "Projector On");
        Assert.Equal("volume-command,volume-feedback", string.Join(",", m.RoleList.Select(r => r.Id).Order(StringComparer.Ordinal)), "Sources, Lighting, Spare, Warming and Home aren't roles: " + Show(m));
        Assert.Equal(2, m.DeviceList.Count(d => d.Kind == "touchpanel"), "both panels");

        rooms.Confirm(1, [projector.Id, "room/volume-feedback"], "Sam");
        Assert.Equal("The projector is off.", Of(rooms.State(1), "projector/power-feedback").Text, "a SIMPL# join the program set to 0 is known");
        var plan = rooms.Plan(1, new("on", "projector"));
        Assert.True(plan.Ok, plan.Text);
        Assert.True(p.Slot(1).ForcePulse(plan.Steps[0].Signal), "press");
        Assert.Eventually(() => Of(rooms.State(1), "projector/power-feedback").Value == "on", "on");
        var missing = rooms.Save(1, new RoomModel(Roles: [Fb("power", "IPID03.d77"), Fb("mute", "IPID44.d1")]));
        Assert.Equal("missing-signal room/mute-feedback,not-set-yet room/power-feedback", string.Join(",", rooms.Check(1)!.Findings.Select(x => $"{x.Problem} {x.Ref}")), "a join not set yet isn't missing; one on a device the program lacks is");
    }

    [Test]
    public static void Proposes_devices_from_usual_names_and_leaves_look_alikes_alone()
    {
        using var f = new Fixture(
            ("Display_1_Power_On", false), ("Display_1_Power_Off", false), ("Display_1_Power_FB", false), ("Display_1_Input_HDMI1", false), ("Display_1_Input_HDMI2", false),
            ("LeftProjPwrTog_Press", false), ("Left_Projector_Online_FB", false), ("Screen_Up", false), ("Screen_Down", false), ("Mic2_Mute_Toggle", false), ("Mic2_Mute_FB", false),
            ("Display_1_Error_Text", ""), ("Vol_Up_Press", false), ("Vol_Down_Press", false), ("System_On_FB", false));
        var m = f.Rooms.Propose(1);
        string Values(string device, string role) => m.DeviceList.FirstOrDefault(d => d.Name == device)?.RoleList.FirstOrDefault(r => r.Id == role) is { } r
            ? r.Control ?? string.Join(",", r.ValueList.Select(v => $"{v.Name}={v.Control}")) : "none in: " + Show(m);
        Assert.Equal("off=Display_1_Power_Off,on=Display_1_Power_On", Values("Display 1", "power-command"), "display power");
        Assert.Equal("Display_1_Power_FB", Values("Display 1", "power-feedback"), "display power feedback");
        Assert.Equal("HDMI 1=Display_1_Input_HDMI1,HDMI 2=Display_1_Input_HDMI2", Values("Display 1", "input-command"), "inputs");
        Assert.Equal("Display_1_Error_Text", Values("Display 1", "error-feedback"), "error text");
        Assert.Equal("toggle=LeftProjPwrTog_Press", Values("Left projector", "power-command"), "camel case and short words");
        Assert.Equal("Left_Projector_Online_FB", Values("Left projector", "online-feedback"), "online");
        Assert.Equal("down=Screen_Down,up=Screen_Up", Values("Screen", "position-command"), "screen");
        Assert.Equal("toggle=Mic2_Mute_Toggle", Values("Microphone 2", "mute-command"), "microphone");
        Assert.True(m.RoleList.Any(r => r.Id == "power-feedback" && r.Control == "System_On_FB") && m.RoleList.Any(r => r.Id == "volume-command" && r.ValueList.Count == 2), "the room: " + Show(m));
        Assert.True(m.AllRoles().All(r => !r.Role.Origin.Confirmed), "all unconfirmed");

        f.Load("Look-alikes", null, new[]
        {
            "PowerPoint_Start", "Power_Supply_On", "Rack_Power_On", "Volunteer_On", "Commute_On", "Display_Page_3", "Screen_Saver_On", "Screen_1_Subpage", "Source_Page_Visible", "Source_Selected",
            "Volume_Popup_FB", "Mute_Icon_Show", "Projector_Lamp_Hours_On", "Monitor_Temperature_On", "Camera_Preset_1", "Mic_Battery_Low_FB", "Input_Voltage_On", "Onboarding", "Offline_Timer_Press",
            "Display_Warming_FB", "Audio_Monitor_Mute", "Recording_On", "TVA_Tax_On", "Lights_On", "on", "off", "toggle_press", "1", "0", "", "Source_1"
        }.Select(n => (n, (object)false)).Concat([("Display_Count", (object)(ushort)3), ("Volume_Label", ""), ("Input_Voltage", (ushort)2)]).ToArray());
        m = f.Rooms.Propose(1);
        Assert.True(m.Empty, "none of these is a role: " + Show(m));
    }

    [Test]
    public static void Proposes_for_a_compiled_program_from_its_sig_names_and_wiring()
    {
        var bin = LpzTests.Record(31, "LeadingREM", [], [], LpzTests.Int(15, 1), LpzTests.Str(3, "Program File: room.smw"))
            .Concat(LpzTests.Record(-12, "IP-ID-03", [11, 14], [10, 13], LpzTests.Int(6, 3), LpzTests.Int(10, 2), LpzTests.Int(13, 2)))
            .Concat(LpzTests.Record(0, "S-1", [10, 1], [11])).ToArray();
        var sig = new List<byte>(Encoding.ASCII.GetBytes("[LOGOSSIG001.000]"));
        foreach (var (name, index) in new[] { ("Projector_On", 10), ("Projector_Lit_Fb", 11), ("Display_On", 12), ("Camera_Preset_1", 13) })
        {
            var text = Encoding.Unicode.GetBytes(name);
            sig.AddRange(BitConverter.GetBytes((ushort)(text.Length + 8))); sig.AddRange(text); sig.AddRange(BitConverter.GetBytes(index)); sig.Add(0); sig.Add(1);
        }
        var path = Path.Combine(Paths.TempData(), "room.lpz");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Put(string name, byte[] content) { using var z = zip.CreateEntry(name).Open(); z.Write(content); }
            Put("boot.bt", Encoding.ASCII.GetBytes("[LG_BOOT_DATA]\r\nBinFileName=room.bin\r\nSMWFileName=room.smw\r\nRackType=CP4\r\n"));
            Put("room.bin", bin);
            Put("room.dip", Encoding.ASCII.GetBytes("[IPTable]\r\nid0=03\r\naddr0=127.0.0.1\r\n"));
            Put("room.dsc", Encoding.ASCII.GetBytes("[DSC0003]\r\nSlot : 2.IP-ID : 03;3;Touchpanels(Enet);TS-1080;;TS-1080;-12\r\n"));
        }
        File.WriteAllBytes(Path.ChangeExtension(path, ".sig"), sig.ToArray());
        using var p = new Processor(Paths.TempData());
        p.AddLoader(new LpzLoader());
        p.LoadProgram(1, path);
        var m = RoomModelProposer.Propose(p.Slot(1));
        var on = m.DeviceList.FirstOrDefault(d => d.Kind == "projector")?.RoleList.FirstOrDefault() ?? throw new AssertException("no projector: " + Show(m) + string.Join(",", p.Slot(1).Runtime!.GetSignals()));
        Assert.True(on.Id == "power-command" && on.Origin.Evidence!.Contains("A panel sets it."), "a panel press, by the wiring: " + Show(m));
        Assert.True(m.DeviceList.Any(d => d.Kind == "touchpanel" && d.Model == "TS-1080"), "the panel by its model: " + Show(m));
        var idle = m.DeviceList.FirstOrDefault(d => d.Kind == "display")?.RoleList[0].Origin.Confidence ?? 0;
        Assert.True(idle < on.Origin.Confidence, "a signal nothing uses is less sure: " + Show(m));
    }

    [Test]
    public static void Comments_and_simulators_back_up_or_place_a_name()
    {
        using var p = RealProcessor();
        var file = Path.Combine(Paths.TempData(), "Commented.smw");
        static string Sg(int h, string n) => $"[\nObjTp=Sg\nH={h}\nNm={n}\n]\n";
        File.WriteAllText(file, "[\nObjTp=Hd\nPgmNm=Commented\n]\n" + Sg(1, "0") + Sg(2, "1") + Sg(10, "Power_On") + Sg(11, "Power_FB") + Sg(12, "x") +
            "[\nObjTp=Sm\nH=20\nSmC=13\nNm=Toggle\nCmn1=Projector RS-232 power\nmI=3\nmO=1\nI1=10\nI3=12\nO1=11\n]\n");
        p.LoadProgram(1, file);
        p.Slot(1).Io.Simulators.Add(new SimDef { Name = "Projector", Kind = "com", Com = "COM-01" });
        var m = RoomModelProposer.Propose(p.Slot(1));
        var d = m.DeviceList.FirstOrDefault(x => x.Kind == "projector") ?? throw new AssertException("no projector: " + Show(m));
        Assert.True(d.RoleList.Select(r => r.Id).Order(StringComparer.Ordinal).SequenceEqual(["power-command", "power-feedback"]) && m.RoleList.Count == 0, "the comment says whose power it is: " + Show(m));
        Assert.True(d.RoleList[0].Origin.Evidence!.Any(e => e.Contains("Projector RS-232 power")), "and is given as the reason");
        Assert.Equal("COM-01", d.Connection?.ComPort ?? "none", "the simulator's port");
    }
}
