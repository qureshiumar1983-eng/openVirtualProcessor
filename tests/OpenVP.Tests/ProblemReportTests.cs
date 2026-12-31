using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>Reported problems: what a report holds, the limits, the store, following up and the button on a panel.</summary>
public static class ProblemReportTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);

    private sealed class Program(ProgramSlot slot) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Disp_Pwr_Fb"] = false, ["Disp_In_Fb"] = (ushort)0 };
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : SigKind.Analog;
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList();
        public void Set(string name, object value) { Values[name] = value; slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value) { Set(name, value); return true; }
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir;
        public DateTimeOffset Now = T0;
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly FlightRecorder Flight;
        public readonly ErrorTableStore Tables;
        public readonly DeviceFaultEngine Faults;
        public readonly FakeDispatcher Sent = new();
        public readonly AlertEngine Alerts;
        public readonly ProblemReportService S;
        public readonly Program Rt;

        public Rig(string? dir = null)
        {
            Dir = dir ?? Paths.TempData();
            P = new Processor(Dir, 2);
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            Flight = new FlightRecorder(P);
            Tables = new ErrorTableStore(Dir);
            Alerts = new AlertEngine(() => AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", Channels = ["a"] }), Sent, null, () => Now, TimeZoneInfo.Utc);
            Faults = new DeviceFaultEngine(P, Tables, null, () => Now);
            S = new ProblemReportService(P, Rooms, Flight, Faults, Alerts, () => Now);
            Rt = new Program(P.Slot(1));
            P.Slot(1).Load("fake", Rt);
            P.Slot(1).Start();
        }

        public void Model()
        {
            var m = Rooms.Save(1, new RoomModel("Boardroom", "boardroom", [], [new RoomDevice("display", "Display", "display", Roles:
            [
                new("power", RoomDirection.Feedback, "Disp_Pwr_Fb", []),
                new("input", RoomDirection.Feedback, "Disp_In_Fb", [new RoomValue("HDMI 1", Value: "1")])
            ])]));
            Rooms.Confirm(1, m.AllRoles().Select(r => r.Ref).Concat(m.DeviceList.Select(d => d.Id)).ToList(), "Sam");
        }

        public ProblemResult Report(string? what = null, string? text = null, int slot = 1) => S.Report(new ProblemRequest(slot, what, text, "Sam"));
        public void Dispose() { S.Dispose(); Faults.Dispose(); Alerts.Dispose(); Flight.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void A_report_holds_the_state_the_faults_and_the_capture_and_raises_an_alert()
    {
        using var r = new Rig();
        r.Model();
        r.Rt.Set("Disp_Pwr_Fb", true);
        r.Flight.Configure(1, s => s with { Enabled = true, TailSeconds = 0 });
        r.Tables.Save(new ErrorTable { Id = "acme", Name = "Acme", Terminators = ["\\r"], ClearedBy = [new ErrorReply { Match = "ERR 00" }],
            Rules = [new ErrorRule { Code = "ERR 04", Match = "ERR 04", Title = "Filter clogged", Action = "Clean the filter." }] });
        var io = r.P.Slot(1).Io;
        var port = io.Ports.Open("COM-01", "COM-01", _ => { });
        io.ErrorTables.Add(new ErrorTableLink { Name = "Projector", Kind = "com", Target = "COM-01", TableId = "acme" });
        port.RecordRx("ERR 04\r");
        Assert.True(r.Faults.Flush(TimeSpan.FromSeconds(5)), "decoded");

        var done = r.Report("no-picture", " The screen went <b>dark</b>\r\nagain\u0007 ");
        var p = done.Report!;
        Assert.True(p.Room == "Boardroom" && p.Slot == 1 && p.Time == T0 && p.By == "Sam" && p.IsOpen && p.Program == "Fake", "who, where, when: " + p);
        Assert.True(p.What == "no-picture" && p.Text == "The screen went <b>dark</b>\nagain" && p.Summary == "There's no picture", "what: " + p.Text);
        Assert.Equal("The display is on.\nThe display's input is unknown.", p.State, "plain words, without the signal's name");
        Assert.True(p.Faults.Count == 1 && p.Faults[0] is { Device: "Projector", Text: "Filter clogged.", Action: "Clean the filter." }, "known faults");
        Assert.True(p.CaptureId != null && p.CaptureProblem == null && done.Message.Contains("last minutes"), "captured: " + done.Message);
        Assert.Eventually(() => r.Flight.Get(1, p.CaptureId) != null, "the capture is saved", 5000);
        Assert.Equal($"Reported problem {p.Id}: There's no picture", r.Flight.Get(1, p.CaptureId)!.Reason, "and says why");

        var n = r.Sent.Sent.Single().Note;
        Assert.True(n.Kind == "problem.reported" && n.Title.StartsWith("Boardroom") && n.Text.Contains("again") && n.Text.Contains("Filter clogged") && n.Text.Contains("The display is on."), "the message: " + n.Text);
        Assert.True(!n.Text.Contains("_Fb") && r.Alerts.Active().Count == 0, "no signal names; the report itself keeps track of whether it is open");
    }

    [Test]
    public static void With_the_recorder_off_it_says_so_and_saves_the_rest()
    {
        using var r = new Rig();
        var done = r.Report();
        Assert.True(done.Report is { CaptureId: null } p && p.CaptureProblem!.Contains("off") && done.Message.Contains("off") && p.State.Length > 0, "said and saved: " + done.Message);
        Assert.Equal("Nobody said what was wrong", done.Report!.Summary, "the question is optional");
        Assert.Equal("Slot 1", done.Report.Room, "no name");
        Assert.True(r.Report(slot: 2).Report!.State.Contains("No program"), "an empty slot too");
        Assert.True(!r.Flight.Settings(1).Enabled, "it isn't switched on");
        Assert.Throws<ArgumentException>(() => r.Report("../x"));
        Assert.Throws<ArgumentException>(() => r.Report(text: new string('x', 1001)));
    }

    [Test]
    public static void Reports_are_limited_per_slot_also_after_a_restart()
    {
        var dir = Paths.TempData();
        using (var r = new Rig(dir))
        {
            Assert.True(r.Report().Report != null, "the first");
            r.Now += TimeSpan.FromSeconds(59);
            var no = r.Report();
            Assert.True(no.Report == null && no.RetryAt == T0 + TimeSpan.FromMinutes(1) && no.Message.Contains("already"), "too soon: " + no.Message);
            Assert.True(r.Report(slot: 2).Report != null, "another room isn't affected");
            for (var i = 1; i < 6; i++) { r.Now = T0 + TimeSpan.FromMinutes(i); Assert.True(r.Report().Report != null, $"number {i + 1}"); }
            r.Now = T0 + TimeSpan.FromMinutes(10);
            Assert.Equal(T0 + TimeSpan.FromHours(1), r.Report().RetryAt, "6 an hour");
        }
        using (var r = new Rig(dir))
        {
            r.Now = T0 + TimeSpan.FromMinutes(20);
            Assert.True(r.Report().Report == null && r.S.Store.List(1).Count == 6, "remembered");
            for (var i = 0; i < 14; i++) { r.Now = T0 + TimeSpan.FromHours(2) + TimeSpan.FromMinutes(20 * i); Assert.True(r.Report().Report != null, $"later {i}"); }
            r.Now = T0 + TimeSpan.FromHours(12);
            Assert.Equal(T0 + TimeSpan.FromDays(1), r.Report().RetryAt, "20 a day");
            r.Now = T0 - TimeSpan.FromHours(1);
            Assert.True(r.Report().Report != null, "a clock that was put back doesn't stop reports");
        }
    }

    [Test]
    public static void Two_at_once_make_one_report()
    {
        using var r = new Rig();
        var saved = 0;
        Parallel.For(0, 8, _ => { if (r.Report().Report != null) Interlocked.Increment(ref saved); });
        Assert.True(saved == 1 && r.S.Store.List(1).Count == 1 && r.Sent.Sent.Count == 1, $"{saved} saved");
    }

    [Test]
    public static void Notes_closing_and_reopening_are_kept()
    {
        var dir = Paths.TempData();
        string id;
        using (var r = new Rig(dir))
        {
            id = r.Report().Report!.Id;
            r.Now += TimeSpan.FromHours(1);
            Assert.Equal("Lamp ordered", r.S.AddNote(1, id, " Lamp ordered ", "Kim")!.Notes.Single().Text, "a note");
            var c = r.S.Close(1, id, "Kim", "Lamp replaced")!;
            Assert.True(!c.IsOpen && c.ClosedBy == "Kim" && c.ClosedAt == r.Now && c.Notes.Count == 2, "closed: " + c);
            Assert.True(r.S.Close(1, id, "Lee")!.ClosedBy == "Kim", "closing it again changes nothing");
            Assert.Throws<ArgumentException>(() => r.S.AddNote(1, id, " ", "Kim"));
            Assert.True(r.S.AddNote(2, id, "x", "Kim") == null && r.S.Close(1, "../" + id, "Kim") == null && r.S.Close(1, null, "Kim") == null, "only in its own slot, by its own id");
        }
        using (var r = new Rig(dir))
        {
            Assert.True(r.S.Store.List(1, "closed").Single().Notes.Count == 2 && r.S.Store.List(1, "open").Count == 0, "kept on disk");
            Assert.True(r.S.Reopen(1, id, "Lee")! is { IsOpen: true, ClosedAt: null, ClosedBy: null }, "open again");
            while (r.S.Store.Get(1, id)!.Notes.Count < ProblemReportStore.MaxNotes) r.S.AddNote(1, id, "x", "Kim");
            Assert.Throws<ArgumentException>(() => r.S.Close(1, id, "Kim", "one more"));
            Assert.True(r.S.Store.Get(1, id)!.IsOpen && !r.S.Close(1, id, "Kim")!.IsOpen, "a full report can still be closed");
        }
    }

    [Test]
    public static void The_store_survives_bad_files_and_drops_the_oldest_closed_ones_first()
    {
        var dir = Paths.TempData();
        var folder = Path.Combine(dir, "problems", "slot01");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "0123456789ab.json"), "{ half");
        File.WriteAllText(Path.Combine(folder, "notes.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "aaaaaaaaaaaa.json"), """{"id":"../../x","slot":9,"faults":[null],"notes":null,"state":null,"status":"odd","time":"2026-01-01T00:00:00Z"}""");
        var store = new ProblemReportStore(dir);
        var odd = store.List(1).Single();
        Assert.True(odd is { Id: "aaaaaaaaaaaa", Slot: 1, IsOpen: true, State: "" } && odd.Faults.Count == 0 && odd.Notes.Count == 0, "what can be read, made whole: " + odd);
        for (var i = 1; i < ProblemReportStore.MaxPerSlot; i++) store.Add(new ProblemReport { Slot = 1, Time = T0.AddMinutes(i), Status = i == 5 ? "closed" : "open" });
        Assert.Equal(ProblemReportStore.MaxPerSlot, store.List(1).Count, "full");
        store.Add(new ProblemReport { Slot = 1, Time = T0.AddDays(1) });
        Assert.True(store.List(1).Count == ProblemReportStore.MaxPerSlot && store.List(1, "closed").Count == 0 && store.Get(1, odd.Id) != null, "the closed one went, not the oldest");
        store.Add(new ProblemReport { Slot = 1, Time = T0.AddDays(2) });
        Assert.True(store.Get(1, odd.Id) == null && new ProblemReportStore(dir).List(1).Count == ProblemReportStore.MaxPerSlot, "then the oldest, on disk too");
        Assert.True(File.Exists(Path.Combine(folder, "0123456789ab.json")), "a file that can't be read is left alone");
    }

    [Test]
    public static void A_panel_button_reports_only_when_it_is_pressed_by_a_person()
    {
        using var r = new Rig();
        var panel = r.P.Slot(1).RegisterDevice(3, "Panel", "Panel");
        var press = new JoinKey(SigKind.Digital, 500);
        panel.ReceiveInput(press, true); panel.ReceiveInput(press, false);
        Assert.Throws<ArgumentException>(() => r.S.SetButton(1, new("zz", 500)));
        Assert.Throws<ArgumentException>(() => r.S.SetButton(1, new("03", 0)));
        Assert.Equal(new ProblemButton("03", 500), r.S.SetButton(1, new("0x3", 500)), "set");
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 501), true);
        panel.ReceiveInput(press, true, InputSource.Device); panel.ReceiveInput(press, false);
        Thread.Sleep(100);
        Assert.Equal(0, r.S.Store.List(1).Count, "off, another join, not a person, a release");
        panel.ReceiveInput(press, true);
        Assert.Eventually(() => r.S.Store.List(1).Count == 1, "reported");
        Assert.True(r.S.Store.List(1)[0] is { Source: "panel", By: "the panel at IP ID 03", What: null }, "by the panel");
        for (var i = 0; i < 5; i++) { panel.ReceiveInput(press, false); panel.ReceiveInput(press, true); }
        Thread.Sleep(100);
        Assert.Equal(1, r.S.Store.List(1).Count, "hitting it again doesn't flood");

        // The file is part of the slot: a replaced one counts after a reload, a bad one is ignored.
        var file = Path.Combine(r.P.Slot(1).Io.Folder, "problembutton.json");
        File.WriteAllText(file, """{"ipId":"04","join":7}"""); r.S.Reload(1);
        Assert.Equal(new ProblemButton("04", 7), r.S.Button(1), "read again");
        File.WriteAllText(file, """{"ipId":"04","join":0}"""); r.S.Reload(1);
        Assert.True(r.S.Button(1) == null, "a bad one is ignored");
        r.S.SetButton(1, new("03", 500)); r.S.SetButton(1, null);
        Assert.True(!File.Exists(file), "removed");
        r.Now += TimeSpan.FromMinutes(5);
        panel.ReceiveInput(press, false); panel.ReceiveInput(press, true);
        Thread.Sleep(100);
        Assert.Equal(1, r.S.Store.List(1).Count, "and it no longer reports");
    }

    [Test]
    public static void Reports_within_ten_minutes_share_one_capture()
    {
        using var r = new Rig();
        r.Flight.Configure(1, f => f with { Enabled = true, TailSeconds = 0 });
        var first = r.Report("no-picture").Report!;
        Assert.Eventually(() => r.Flight.Get(1, first.CaptureId) != null, "saved", 5000);
        Assert.True(r.Flight.Get(1, first.CaptureId)!.Trigger == FlightTriggers.Report && r.S.CapturesInUse(1).SetEquals([first.CaptureId!]), "a capture of a report");
        r.Now += TimeSpan.FromMinutes(5);
        var second = r.Report().Report!;
        r.Now += TimeSpan.FromMinutes(4.5);
        var third = r.Report().Report!;
        Assert.True(second.CaptureId == first.CaptureId && third.CaptureId == first.CaptureId && third.CaptureProblem == null && r.Flight.List(1).Count == 1, "the same one");
        r.Now += TimeSpan.FromMinutes(1);
        var fourth = r.Report().Report!;
        Assert.True(fourth.CaptureId != null && fourth.CaptureId != first.CaptureId, "ten minutes count from when it was made");
        Assert.Eventually(() => r.Flight.Get(1, fourth.CaptureId) != null, "saved", 5000);
        r.Flight.Delete(1, fourth.CaptureId);
        r.Now += TimeSpan.FromMinutes(2);
        Assert.True(r.Report().Report!.CaptureId is { } again && again != fourth.CaptureId, "one that was deleted isn't pointed to");
    }
}
