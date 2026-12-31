using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Power;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>What counts as somebody using a room for what OpenVP does by itself, and that it takes no power where nothing could tell.</summary>
public static class RoomInUseTests
{
    private sealed class Runtime(ProgramSlot slot) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Occ"] = false, ["Disp_On"] = false, ["Room_On"] = false, ["Src"] = (ushort)0, ["In_Call_Fb"] = false, ["Conf_Active"] = false, ["Call_Btn"] = true, ["Relay"] = true };
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : SigKind.Analog;
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList(); }
        public bool TrySetSignal(string name, object value) { lock (Values) { if (!Values.ContainsKey(name)) return false; Values[name] = value; } slot.Trace(name, KindOf(value), value, "logic"); return true; }
    }

    private sealed class Rig : IDisposable
    {
        public readonly Processor P = new(Paths.TempData(), 1);
        public readonly RoomModels Rooms;
        public readonly RoomUse Use;
        public string? Meeting;
        public TimeSpan Quiet = TimeSpan.FromHours(3);
        public Rig()
        {
            var rt = new Runtime(P.Slot(1)); P.Slot(1).Load("x", rt); P.Slot(1).Start();
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            Use = new RoomUse(P, Rooms, _ => Quiet, (_, _) => Meeting);
            foreach (var (n, v) in rt.Values.ToList()) rt.TrySetSignal(n, v);
        }
        public void Set(string n, object v) => P.Slot(1).Runtime!.TrySetSignal(n, v);
        public void Model(bool confirm, IReadOnlyList<RoomRole> room, params RoomDevice[] devices)
        {
            Rooms.Delete(1);
            var m = Rooms.Save(1, new RoomModel("Room", "", room, devices));
            if (confirm) Rooms.Confirm(1, m.AllRoles().Select(r => r.Ref).Concat(m.DeviceList.Select(d => d.Id)).ToList(), "Sam");
            foreach (var s in P.Slot(1).Runtime!.GetSignals()) Set(s.Name, s.Value!); // seen since the model reads it
        }
        public string? Why(string? except = null) => Use.Why(1, TimeSpan.FromMinutes(15), except);
        public void Dispose() { Rooms.Dispose(); P.Dispose(); }
    }

    private static RoomRole Fb(string meaning, string control, params RoomValue[] values) => new(meaning, RoomDirection.Feedback, control, values);
    private static RoomDevice Display(string id = "display") => new(id, "Display", "display", Roles: [Fb("power", "Disp_On")]);

    [Test]
    public static void Every_sign_of_people_counts()
    {
        using var r = new Rig();
        Assert.True(r.Why() == null, "free: " + r.Why());
        void Says(string part, Action on, Action off) { on(); Assert.True(r.Why()?.Contains(part) == true, part + ": " + r.Why()); off(); Assert.True(r.Why() == null, "free again: " + r.Why()); }
        Says("meeting", () => r.Meeting = "By the room's calendar a meeting goes on until 14:00.", () => r.Meeting = null);
        Says("3 minutes", () => r.Quiet = TimeSpan.FromMinutes(3), () => r.Quiet = TimeSpan.FromHours(3));
        Says("call", () => r.Set("In_Call_Fb", true), () => r.Set("In_Call_Fb", false));
        Says("call", () => r.Set("Conf_Active", true), () => r.Set("Conf_Active", false));
        r.Model(true, [Fb("occupied", "Occ"), Fb("source", "Src", new RoomValue("HDMI 1", Value: "1"), new RoomValue("Off", Value: "9"))], Display());
        Says("in use", () => r.Set("Occ", true), () => r.Set("Occ", false));
        Says("on: Display", () => r.Set("Disp_On", true), () => r.Set("Disp_On", false));
        Says("HDMI 1", () => r.Set("Src", (ushort)1), () => r.Set("Src", (ushort)0));
        r.Set("Src", (ushort)9); Assert.True(r.Why() == null, "\"off\" is no source"); r.Set("Src", (ushort)0);
        r.Set("Disp_On", true); Assert.True(r.Why("display") == null, "the broken device doesn't count"); r.Set("Disp_On", false);
        r.Model(true, [Fb("call", "Occ"), Fb("power", "Room_On"), Fb("source", "Src", new RoomValue("HDMI 1", Value: "1"))]);
        Says("in a call", () => r.Set("Occ", true), () => r.Set("Occ", false));
        r.Set("Src", (ushort)1); Assert.True(r.Why() == null, "a source stays chosen in a room that is off: " + r.Why());
        r.Set("Conf_Active", true); Assert.True(r.Use.ForAPerson(1, TimeSpan.FromMinutes(15)) == null, "a person isn't told guesses");
        foreach (var yes in new[] { "Call_Active_Fb", "InCall", "OffHook", "Codec_Off_Hook", "Conference_In_Progress", "call_connected" }) Assert.True(RoomUse.SaysCall(yes), yes);
        foreach (var no in new[] { "Call_Btn", "End_Call_Active", "No_Active_Call", "Callback", "Ceiling_On", "Call", "Active_Input" }) Assert.True(!RoomUse.SaysCall(no), no);
    }

    [Test]
    public static void What_the_program_sends_counts_but_not_its_usual_questions()
    {
        var now = TimeSpan.Zero;
        var talk = new ProgramTalk(() => now);
        for (var i = 0; i < 100; i++) { talk.Sent("COM-01", "PWR?\r"); now += TimeSpan.FromSeconds(3); talk.Sent("COM-01", "INP?\r"); now += TimeSpan.FromSeconds(7); }
        Assert.True(talk.Last()!.Value.Ago > TimeSpan.FromMinutes(16), "asking every ten seconds is nothing new: " + talk.Last());
        talk.Sent("COM-01", "INP 2\r"); now += TimeSpan.FromMinutes(2);
        Assert.True(talk.Last() is { Target: "COM-01", Ago.TotalMinutes: 2 }, "a command is");
        Assert.True(talk.Last(t => t == "COM-01") == null, "unless it goes to the broken device");
        now += TimeSpan.FromHours(1); talk.Sent("COM-01", "INP 2\r");
        Assert.True(talk.Last()!.Value.Ago == TimeSpan.Zero, "the same command another day");
        for (var i = 0; i < 5000; i++) talk.Sent("10.0.0." + i, "x" + i); // bounded

        using var r = new Rig();
        var port = r.P.Slot(1).Io.Ports.Open("IP-ID-11/Slot-08/COM-01", "COM 1", _ => { });
        port.FromProgram("INP 1\r");
        Assert.True(r.Why()!.Contains("sent something new to IP-ID-11/Slot-08/COM-01") && r.Use.ForAPerson(1, TimeSpan.FromMinutes(15)) == null, "for what is automatic: " + r.Why());
        r.P.Slot(1).Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Codec", Kind = "com", Target = "COM-01" });
        Assert.True(r.Why("Codec") == null, "what it sends the broken device isn't people");
    }

    [Test]
    public static void Without_confirmed_feedback_nothing_is_cut_or_restarted_unattended()
    {
        using var r = new Rig();
        string? Cant(string? except = null, bool down = false) => r.Use.CantTell(1, except, down);
        Assert.True(Cant()!.Contains("presentation") && Cant()!.Contains("Room model") && Cant()!.Contains("confirm"), "no model: why, and what to do: " + Cant());
        r.Model(false, [Fb("occupied", "Occ")], Display());
        Assert.True(Cant()!.Contains("nothing confirmed"), "suggestions don't count");
        r.Model(true, [Fb("volume", "Src")]);
        Assert.True(Cant()!.Contains("nothing confirmed"), "nor does a volume");
        r.Model(true, [], Display());
        Assert.True(Cant() == null && Cant("Display")!.Contains("nothing confirmed") && Cant("display") != null, "a display's power does, except about itself: " + Cant());
        r.Model(true, [Fb("occupied", "Nowhere")]);
        Assert.True(Cant()!.Contains("can't be read"), "a signal that isn't there says nothing: " + Cant());
        r.Model(true, [Fb("occupied", "Occ")]);
        Assert.True(Cant() == null, "occupancy does: " + Cant());
        r.P.Slot(1).Stop();
        Assert.True(Cant()!.Contains("isn't running") && Cant(down: true) == null, "a program that is down can only be started again");
    }

    [Test]
    public static void Power_is_only_cut_by_itself_where_that_is_known_and_a_person_is_only_asked()
    {
        using var r = new Rig();
        var s = new PowerCycleService(r.P, new SecretStore(r.P.DataDirectory)) { InUse = r.Use.ForAPerson, InUseUnattended = r.Use.Why, CantTell = (n, d) => r.Use.CantTell(n, d) };
        using (s)
        {
            PowerAction Relay(string v) => new() { Kind = "signal", Control = "Relay", Value = v };
            var d = s.Save(1, new PowerDevice("", "Codec", Relay("0"), Relay("1")), null, "Ingrid")!;
            var tess = Principal.ForRole(Role.Technician, "Tess", "");
            Assert.True(s.WhyNot(1, d, null, true) is { Reason: PowerRefusal.NotReady } no && no.Message.Contains("confirm"), "not by itself");
            Assert.True(s.WhyNot(1, d, tess, false) == null, "a person may");
            r.Model(true, [Fb("occupied", "Occ")]);
            Assert.True(s.WhyNot(1, d, null, true) == null, "with confirmed feedback it may");
            r.Meeting = "By the room's calendar a meeting begins at 14:00.";
            Assert.True(s.WhyNot(1, d, null, true, evenIfInUse: true) is { Reason: PowerRefusal.InUse }, "but not in a meeting");
            Assert.True(s.WhyNot(1, d, tess, false) is { Reason: PowerRefusal.InUse } && s.WhyNot(1, d, tess, false, evenIfInUse: true) == null && s.Warnings(1, d).Any(w => w.Contains("meeting")), "a person is asked, not refused");
        }
    }
}
