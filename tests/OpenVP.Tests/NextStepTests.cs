using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;
using OpenVP.Server;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>The next step for a room that isn't OK, and "Check now" that begins with what failed last time.</summary>
public static class NextStepTests
{
    /// <summary>A program that only keeps values, and remembers which were set, in order.</summary>
    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Disp_Pwr"] = false, ["Disp_Online"] = false, ["Lights"] = true, ["Go_A"] = false, ["Go_B"] = false };
        public readonly List<string> Pressed = new();
        public required ProgramSlot Slot;
        public Action<string>? OnPress;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, SigKind.Digital, v.Value)).ToList(); }
        public bool TrySetSignal(string name, object value)
        {
            lock (Values) { if (!Values.ContainsKey(name)) return false; Values[name] = value; if (value is true && name.StartsWith("Go_")) Pressed.Add(name); }
            Slot.Trace(name, SigKind.Digital, value, "logic");
            if (value is true && name.StartsWith("Go_")) OnPress?.Invoke(name);
            return true;
        }
    }

    // "Display" presses Go_A and looks at the display; "Lights work" presses Go_B and looks at the lights.
    private const string Two = """{"name":"x","tests":[{"name":"Disp_Pwr test","steps":[{"press":"Go_A","holdMs":1},{"expect":"Disp_Pwr","value":true,"timeoutMs":10}]},{"name":"Lights work","steps":[{"press":"Go_B","holdMs":1},{"expect":"Lights","value":true,"timeoutMs":10}]}]}""";

    private static RoomModel Model => new("Boardroom", "", null,
        [new("display-1", "Display", "display", Connection: new RoomConnection(ComPort: "Slot-01/COM-01"), Roles: [new("power", "feedback", "Disp_Pwr"), new("online", "feedback", "Disp_Online")])]);

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 3, 30, 0, TimeSpan.Zero);
        public readonly Processor P = new(Paths.TempData(), 2);
        public readonly Rt R;
        public readonly SlotLocks Locks = new(null);
        public readonly RoomModels Rooms;
        public readonly RoomCheckService Checks;
        public readonly PlaybookStore Store;
        public readonly PlaybookEngine Books;
        public readonly ErrorTableStore Tables;
        public readonly DeviceFaultEngine Faults;
        public readonly RoomStatusService Status;
        public readonly RoomRecheck Recheck;
        public readonly NextSteps Next;
        public string? InUse;
        public Rig(bool confirm = true)
        {
            R = new Rt { Slot = P.Slot(1) };
            P.Slot(1).Load("fake", R); P.Slot(1).Start();
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(20));
            Rooms.Save(1, Model);
            if (confirm) Rooms.Confirm(1, ["display-1", .. Rooms.Get(1)!.AllRoles().Select(r => r.Ref)], "Sam");
            Checks = new RoomCheckService(P, Locks, inUse: _ => InUse, clock: () => Now);
            Store = new PlaybookStore(P.DataDirectory);
            Books = new PlaybookEngine(Store, new SlotPlaybookRoom(P, new RoomPlaybookNames(Rooms)), new SlotPlaybookExecutor(P), Locks);
            Tables = new ErrorTableStore(P.DataDirectory);
            Faults = new DeviceFaultEngine(P, Tables, null, () => Now);
            Status = new RoomStatusService(P, Checks, Rooms, clock: () => Now, zone: TimeZoneInfo.Utc);
            Recheck = new RoomRecheck(Checks, Rooms, () => Now);
            Next = new NextSteps(P, Checks, Rooms, Books, new Troubleshooter(P, Rooms, Books, Faults, () => Now));
            Rooms.State(1);
        }
        public RoomCheck Add(string suite = Two) => Checks.Store.Add(1, new RoomCheck { Name = "Night", Suite = suite }).Check;
        public RoomCheckRun Run(RoomCheck c) { var r = Checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult(); R.Pressed.Clear(); return r; }
        public RecheckState Again(params RoomCheck[] c) => Recheck.RunAsync(1, c, RoomCheckRequest.Manual, "Sam", null).GetAwaiter().GetResult();
        public NextStep? Step => Next.For(Status.Build().Rooms.Single(r => r.Slot == 1));
        public string Pressed => string.Join(",", R.Pressed);
        public void Dispose() { Status.Dispose(); Faults.Dispose(); Checks.Dispose(); Books.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    private static string Json(object? o) => JsonSerializer.Serialize(o);

    [Test]
    public static void What_failed_runs_first_and_only_the_whole_check_counts()
    {
        using var r = new Rig();
        var c = r.Add();
        var parts = new List<RoomCheckRun>(); var whole = new List<RoomCheckRun>();
        r.Checks.PartFinished += parts.Add;
        r.Run(c);
        r.Checks.Finished += whole.Add;
        Assert.Equal("red", r.Checks.Health(1).Status, "starts red");

        var s = r.Again(c);
        Assert.True(s is { Stage: "done", Status: "red" } && s.Text == "Still not right: the display didn't turn on.", s.Text);
        Assert.Equal("Go_A,Go_A,Go_B", r.Pressed, "the failed test, then everything");

        r.R.Pressed.Clear(); r.R.TrySetSignal("Disp_Pwr", true);
        string? between = null; var health = "";
        r.R.OnPress = n => { if (n == "Go_B") { between = r.Recheck.State(1)!.Text; health = r.Checks.Health(1).Status; } };
        s = r.Again(c);
        Assert.True(s is { Status: "green", Text: "The whole check passed." }, s.Text);
        Assert.True(between == "What failed last time works now. The whole check is running." && health == "red", "the first part alone doesn't make it green: " + between + " " + health);
        Assert.True(parts.Count == 2 && whole.Count == 2 && r.Checks.History.Query(1, 50).Count() == 3, "a part isn't a result");
        Assert.True(r.Checks.Reports.Get(1, parts[1].Id) == null, "nor a report");

        r.R.Pressed.Clear(); r.Again(c);
        Assert.Equal("Go_A,Go_B", r.Pressed, "nothing failed: the whole check, once");
        r.Now += TimeSpan.FromMinutes(11);
        Assert.True(r.Recheck.State(1) == null, "forgotten after a while");
    }

    [Test]
    public static void A_flicker_a_new_fault_and_a_check_with_one_test_are_told_apart()
    {
        using var r = new Rig();
        var c = r.Add(); r.Run(c);
        var n = 0;
        r.R.OnPress = p => { if (p == "Go_A" && ++n == 2) r.R.TrySetSignal("Disp_Pwr", true); };
        var s = r.Again(c);
        Assert.True(s.Status == "green" && s.Text.Contains("may come and go"), s.Text);

        r.R.TrySetSignal("Disp_Pwr", false); r.R.OnPress = null; r.Run(c); // red again
        r.R.TrySetSignal("Disp_Pwr", true); r.R.TrySetSignal("Lights", false);
        s = r.Again(c);
        Assert.True(s.Status == "red" && s.Text == "What failed last time worked, but the whole check found: the test “Lights work” failed.", s.Text);

        r.Now += TimeSpan.FromMinutes(1);
        c = r.Checks.Store.Update(1, c.Id, x => x with { Suite = """{"tests":[{"name":"Lights work","steps":[{"press":"Go_B","holdMs":1},{"expect":"Lights","value":true,"timeoutMs":10}]}]}""" })!.Check;
        r.R.Pressed.Clear(); s = r.Again(c);
        Assert.True(r.Pressed == "Go_B" && s.Text.StartsWith("The check found a problem"), "changed since: only the whole check. " + r.Pressed + " " + s.Text);
        r.R.Pressed.Clear(); r.Again(c);
        Assert.Equal("Go_B", r.Pressed, "its only test isn't run twice");
    }

    [Test]
    public static void A_locked_or_used_room_isnt_touched_and_stays_red()
    {
        using var r = new Rig();
        var c = r.Add(); r.Run(c);
        r.InUse = "The room isn't idle: a panel was touched 2 minutes ago (Go_A).";
        var s = r.Again(c);
        Assert.True(s.Status == "amber" && s.Text.Contains("wasn't empty") && s.Text.EndsWith("Nothing else was run.") && !s.Text.Contains("Go_A"), s.Text);
        r.InUse = null;
        r.Locks.Lock(1, Principal.ForRole(OpenVP.Core.Security.Role.Admin, "Ada", "10.0.0.2"), "client meeting", null);
        s = r.Again(c);
        Assert.True(s.Text.Contains("locked by Ada"), s.Text);
        Assert.True(r.Pressed == "" && r.Checks.Health(1).Status == "red", "nothing pressed, and still known to be red");
    }

    [Test]
    public static void Stopping_in_the_first_part_ends_it()
    {
        using var r = new Rig();
        var c = r.Add(); r.Run(c);
        using var stop = new CancellationTokenSource();
        r.R.OnPress = _ => stop.Cancel();
        var s = r.Recheck.RunAsync(1, [c], RoomCheckRequest.Manual, "Sam", null, stop.Token).GetAwaiter().GetResult();
        Assert.True(s.Stage == "done" && !r.R.Pressed.Contains("Go_B"), s.Text + " " + r.Pressed);
    }

    [Test]
    public static void The_next_step_comes_from_the_playbook_that_fits_what_failed()
    {
        using var r = new Rig();
        Assert.True(r.Step is { Guide: null } a && a.Text.Contains("set up a check"), "no check: " + Json(r.Step));
        var c = r.Add();
        Assert.True(r.Step is { Guide: null, First.Count: 0 } b && b.Text.StartsWith("Check the room now"), "never checked: " + Json(r.Step));
        r.Run(c);
        var s = r.Step!;
        Assert.True(s.Guide is { Id: "no-picture" } g && g.Facts is { DeviceId: "display-1", DeviceKind: "display", FailedTest: "Disp_Pwr test", AlertKind: "check.failed" } && g.Facts.Symptoms.Single() == "no-picture", Json(s));
        Assert.True(s.First.Single() == "the display didn't turn on" && s.Because.Count == 0, Json(s));
        Assert.True(!(s.Text + s.Guide!.Title + Json(s.First) + Json(s.Also)).Contains("Disp_"), "no signal names in what is shown");
        var session = r.Books.Start(s.Guide.Id, s.Guide.Facts, PlaybookActor.InTheRoom);
        Assert.Equal("display-1", session.Situation.DeviceId, "the session has the facts");

        r.Now += TimeSpan.FromDays(3);
        s = r.Step!;
        Assert.True(s.Text.StartsWith("Check the room again first") && s.Guide?.Id == "no-picture" && s.First.Count == 1, "too old to count, but not forgotten: " + Json(s));

        r.R.TrySetSignal("Disp_Pwr", true); r.Again(c);
        Assert.True(r.Step == null, "green: nothing to do");
        r.P.Slot(1).Stop();
        Assert.True(r.Step!.Guide?.Id == "program-stopped", Json(r.Step));
        using var plain = new Rig(confirm: false);
        plain.Run(plain.Add());
        Assert.True(plain.Step is { Guide: null } p && p.Text.Contains("ask someone"), "nothing confirmed and no playbook: says so. " + Json(plain.Step));
    }

    [Test]
    public static void A_device_that_is_silent_or_reports_a_fault_comes_first()
    {
        using var r = new Rig();
        var c = r.Add(); r.Run(c);
        r.R.TrySetSignal("Disp_Online", true); r.R.TrySetSignal("Disp_Online", false);
        var s = r.Step!;
        Assert.True(s.Guide?.Id == "device-not-answering" && s.Guide.Facts.DeviceId == "display-1" && s.Text.Contains("power") && s.Because[0].Contains("isn't answering"), Json(s));
        r.R.TrySetSignal("Disp_Online", true);
        Assert.Equal("no-picture", r.Step!.Guide?.Id, "it answers again");

        r.Tables.Save(new ErrorTable { Id = "acme", Name = "Test", Terminators = ["\\r"], ClearedBy = [new ErrorReply { Match = "ERR 00" }], Rules = [new ErrorRule { Code = "ERR 04", Match = "ERR 04", Title = "Filter clogged", Action = "Clean the filter", Audience = FaultAudience.User }] });
        var io = r.P.Slot(1).Io;
        var port = io.Ports.Open("Slot-01/COM-01", "Slot-01/COM-01", _ => { });
        io.ErrorTables.Add(new ErrorTableLink { Name = "Display", Kind = "com", Target = "Slot-01/COM-01", TableId = "acme" });
        port.RecordRx("ERR 04\r");
        Assert.True(r.Faults.Flush(TimeSpan.FromSeconds(5)), "decoded");
        s = r.Step!;
        Assert.True(s.Text == "Clean the filter." && s.Because[0].Contains("Filter clogged") && s.Guide is { Id: "no-picture" } g && g.Facts.AlertKind == "device.fault", "the table's action, with the playbook for what failed: " + Json(s));
        r.Rooms.Save(1, r.Rooms.Get(1)! with { Devices = [r.Rooms.Get(1)!.DeviceList[0] with { Connection = null }] }, r.Rooms.Get(1)!.Revision);
        r.Rooms.Confirm(1, ["display-1"], "Sam");
        s = r.Step!;
        Assert.True(s.Guide?.Facts.AlertKind == "check.failed" && s.Also.Single().EndsWith("Clean the filter."), "a minor fault of who knows which device is only mentioned: " + Json(s));
    }

    // ------------------------------------------------------------------ REST and MCP

    private static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) =>
        new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());

    private static (OpsTestServer, Rt) Server(params string[] more)
    {
        var s = new OpsTestServer(more: more);
        var rt = new Rt { Slot = s.P.Slot(1) };
        s.P.Slot(1).Load("fake", rt); s.P.Slot(1).Start();
        using (var m = new RoomModels(s.P)) { m.Save(1, Model); m.Confirm(1, ["display-1", .. m.Get(1)!.AllRoles().Select(r => r.Ref)], "Sam"); }
        s.Get("/api/slots/1/room-model/state");
        return (s, rt);
    }

    private static JsonElement Room(string json) => JsonDocument.Parse(json).RootElement.GetProperty("rooms").EnumerateArray().First(x => x.GetProperty("slot").GetInt32() == 1).Clone();
    private static bool Has(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null;

    private static JsonElement Done(Func<string> status)
    {
        for (var i = 0; i < 200; i++)
        {
            var r = Room(status());
            if (!r.GetProperty("checking").GetBoolean() && Has(r, "recheck")) return r;
            Thread.Sleep(50);
        }
        throw new AssertException("the check didn't finish");
    }

    [Test]
    public static void Rest_shows_it_to_who_may_check_and_starts_the_fix_with_the_facts()
    {
        var (s, rt) = Server(); using var _ = s;
        using var viewer = Token(s, "read-only"); using var tech = Token(s, "operator"); using var other = Token(s, "operator", [2]);
        Assert.Equal(200, s.Post("/api/slots/1/checks", new { name = "Night", suite = Two }).Status, "saved");
        const string Run = "/api/slots/1/checks/run?failedFirst=true", Status = "/api/status/rooms";
        Assert.Equal(403, viewer.Post(Run).Status, "a viewer can't check"); Assert.Equal(403, other.Post(Run).Status, "nor another slot's account");
        Assert.Equal(202, tech.Post(Run).Status, "started");
        var room = Done(() => tech.Get(Status).Text);
        var next = room.GetProperty("next");
        Assert.True(room.GetProperty("status").GetString() == "red" && next.GetProperty("canCheck").GetBoolean() && next.GetProperty("unattended").GetBoolean() && next.GetProperty("first")[0].GetString() == "The display didn't turn on.", room.ToString());
        Assert.True(!Has(Room(viewer.Get(Status).Text), "next") && !Has(Room(viewer.Get(Status).Text), "recheck"), "a viewer sees the status only");
        Assert.True(!other.Get(Status).Text.Contains("Boardroom"), "nor does it show other slots");

        var guide = next.GetProperty("guide");
        var session = tech.Post("/api/slots/1/playbooks/sessions", new { playbookId = guide.GetProperty("id").GetString(), situation = guide.GetProperty("facts") });
        Assert.True(session.Status == 200 && session.Json.GetProperty("situation").GetProperty("deviceId").GetString() == "display-1", session.Text);

        rt.TrySetSignal("Disp_Pwr", true); rt.Pressed.Clear();
        Assert.Equal(202, tech.Post(Run).Status, "again");
        room = Done(() => tech.Get(Status).Text);
        Assert.True(room.GetProperty("status").GetString() == "green" && !Has(room, "next") && room.GetProperty("recheck").GetProperty("status").GetString() == "green" && string.Join(",", rt.Pressed) == "Go_A,Go_A,Go_B", room + string.Join(",", rt.Pressed));
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("only what failed last time, passed"), "in the feed");

        // A check that takes a snapshot needs more than an operator may do.
        Assert.Equal(200, s.Post("/api/slots/1/checks", new { name = "S", suite = """{"tests":[{"name":"t","steps":[{"snapshotState":"a"}]}]}""" }).Status, "saved by an admin");
        next = Room(tech.Get(Status).Text).GetProperty("next");
        Assert.True(!next.GetProperty("canCheck").GetBoolean() && next.GetProperty("whyNot").GetString()!.Contains("isn't allowed") && tech.Post(Run).Status == 403, "says why not: " + next);
        foreach (var page in new[] { "/status.html", "/health.html" }) Assert.True(s.Get(page).Text.Contains("openvp-next.js"), page);
        Assert.Equal(200, s.Get("/openvp-next.js").Status, "served");
    }

    [Test]
    public static void Mcp_checks_failed_first_only_in_a_test_slot()
    {
        var (s, rt) = Server("--OpenVP:McpRequireTestSlot=true"); using var _ = s;
        s.Post("/api/slots/1/checks", new { name = "Night", suite = Two });
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        (bool Error, string Text) Call(string tool, Dictionary<string, object?> args)
        {
            var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        try
        {
            var run = new Dictionary<string, object?> { ["slot"] = 1, ["failedFirst"] = true };
            var r = Call("run_room_check", run);
            Assert.True(r.Error && r.Text.Contains("Allow AI testing") && rt.Pressed.Count == 0, "not here: " + r.Text);
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            r = Call("run_room_check", run);
            Assert.True(!r.Error && r.Text.Contains("The check found a problem"), r.Text);
            r = Call("get_room_health", new() { ["plain"] = true });
            Assert.True(!r.Error && r.Text.Contains("\"guide\"") && r.Text.Contains("no-picture"), r.Text);
            Assert.True(Call("run_room_check", new() { ["slot"] = 1, ["failedFirst"] = true, ["recordingId"] = "x" }).Error, "not for recordings");
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
