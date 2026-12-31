using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Commissioning;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Setup;
using Role = OpenVP.Core.Security.Role;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>The commissioning gate: what proves each item, what a person may say, when it goes stale, and the server around it. The clock is made up.</summary>
public static class CommissioningTests
{
    private sealed class Fake(string text) : IProgramRuntime, IPanelJoinSource
    {
        public string Kind => "fake";
        public string ProgramName => text;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
        /// <summary>The program listens to buttons 1 and 2, and says nothing about a third.</summary>
        public ProgramJoinUse? PanelJoins(uint ipId) => new([new(SigKind.Digital, 1, 0, true, "code"), new(SigKind.Digital, 2, 0, true, "code")], [], "high", []);
    }

    private sealed class Loader : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith(".fake", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => new Fake(File.ReadAllText(path));
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P = new(Paths.TempData(), 2);
        public readonly RoomModels Rooms;
        public readonly RoomCheckService Checks;
        public readonly RoomResetService Reset;
        public readonly ProgramVersions Versions;
        public readonly KnownGoodService Known;
        public CommissioningService S;
        public BackupSettings Backup = new();
        public AlertConfig Alerts = new();
        public List<AlertView> History = [];
        public List<ScheduleDef> Schedules = [];
        public PortChannel Port = null!;
        public RoomCheck Check;
        /// <summary>The program asks its device something after a restart, and it answers.</summary>
        public bool Answers;
        public ProgramSlot Slot => P.Slot(1);

        public Rig()
        {
            P.AddLoader(new Loader());
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(1));
            Checks = new RoomCheckService(P, clock: () => Now);
            Versions = new ProgramVersions(P.DataDirectory, clock: () => Now);
            Known = new KnownGoodService(P, Versions, Checks, clock: () => Now);
            Reset = new RoomResetService(P, Rooms, Checks, restart: _ => { Load("one"); return Task.CompletedTask; }, clock: () => Now, delay: (t, _) => { Now += t; if (Answers) { Port.FromProgram("PWR?\r"); Port.RecordRx("ON\r"); } return Task.CompletedTask; });
            Slot.Io.DeviceWatches.UseClock(() => Now);
            Load("one");
            Check = Checks.Store.Add(1, new RoomCheck { Name = "Night", Suite = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).Check;
            S = Make();
        }

        public CommissioningService Make() => new(P, new(Checks)
        {
            KnownGood = Known, Reset = Reset, Schedules = () => Schedules, Backups = () => Backup, AlertConfig = () => Alerts, AlertHistory = () => History, Name = _ => "Boardroom"
        }, TimeZoneInfo.Utc, () => Now, autoStart: false);

        public void Load(string text)
        {
            var dir = DataLayout.Uploads(P.DataDirectory, 1);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "Room.fake");
            File.WriteAllText(file, text);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(Random.Shared.Next(1, 100000)));
            Versions.Record(1, [("Room.fake", Encoding.UTF8.GetBytes(text))], "upload", "Sam");
            P.LoadProgram(1, file, true);
            Slot.RegisterDevice(3, "Panel", "Panel").AttachConnection();
            Port = Slot.Io.Ports.Open("COM-01", "COM 1", _ => { });
        }

        public void Panel(int buttons, uint ip = 3)
        {
            var objects = string.Join(",", Enumerable.Range(1, buttons).Select(i => $$"""{ "type": "button", "name": "b{{i}}", "text": "Button <{{i}}>", "x": 0, "y": 0, "w": 10, "h": 10, "joins": { "press": {{i}} } }"""));
            new SmartGraphicsStore(P.DataDirectory).Install(1, ip, new MemoryStream(Encoding.UTF8.GetBytes($$"""{ "openvpSmartGraphics": 1, "name": "Main", "pages": [ { "name": "Home", "kind": "page", "width": 80, "height": 60, "objects": [ {{objects}} ] } ] }""")), "Main.openvp-sg.json");
        }

        public void Press(uint join) { var d = Slot.FindDevice(3)!; var k = new JoinKey(SigKind.Digital, join); d.ReceiveInput(k, true); d.ReceiveInput(k, false); }
        public RoomCheckRun Run() => Checks.RunAsync(new RoomCheckRequest(1, Check.Id, Who: "Sam")).GetAwaiter().GetResult();
        public string Sha => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Slot.ProgramPath!))).ToLowerInvariant();

        /// <summary>A result of the schedule at 02:00 that many nights ago.</summary>
        public void Night(int ago, string status, string? sha = null)
        {
            var t = new DateTimeOffset(Now.Date, TimeSpan.Zero).AddHours(2).AddDays(-ago);
            Checks.History.Append(new RoomCheckRun { Id = Guid.NewGuid().ToString("N")[..12], Slot = 1, CheckId = Check.Id, Name = "Night", Status = status, Started = t, Finished = t.AddMinutes(1), Trigger = "schedule", ProgramSha256 = sha ?? Sha });
        }

        /// <summary>The device misses three sends, and answers the fourth.</summary>
        public void Drop(bool back = true)
        {
            for (var i = 0; i < 3; i++) { Port.FromProgram("PWR?\r"); Now += TimeSpan.FromSeconds(1.5); }
            S.Tick();
            if (!back) return;
            Port.FromProgram("PWR?\r"); Now += TimeSpan.FromMilliseconds(100); Port.RecordRx("ON\r");
            S.Tick();
        }

        public CommissioningItem Item(string id) => S.View(1).Items.Single(i => i.Id == id);
        public void Dispose() { S.Dispose(); Reset.Dispose(); Known.Dispose(); Checks.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    private static string Say(CommissioningItem i) => $"{i.Id} {i.State}: {i.Text} [{string.Join("; ", i.Missing)}] [{string.Join("; ", i.Evidence)}] {i.Decision?.Lapsed}";
    private static DeviceWatchDef Display => new() { Name = "Display", Kind = "com", Target = "COM-01", ReplyWithinMs = 1000, Misses = 3 };

    private static void Routed(Rig r)
    {
        r.Alerts = new AlertConfig { Channels = [new() { Id = "mail", Name = "Mail", Type = "email" }], Rules = [new() { Id = "r", Name = "all", Channels = ["mail"] }] };
        r.History = [Told("sent", r.Now)];
    }

    private static AlertView Told(string status, DateTimeOffset at, string channel = "mail") => new("a", "k", "test", null, AlertSeverity.Info, "t", "m", at, at, 1, "event", null, null, null, null, [new(at, channel, "Mail", "test", status, null, 1, 5)]);

    [Test]
    public static void Buttons_count_when_touched_while_commissioning_and_survive_a_restart_of_openvp()
    {
        using var r = new Rig();
        r.Panel(2);
        r.Press(1); r.S.Tick();
        Assert.True(r.Item("buttons") is { State: "open", MissingCount: 2 }, "nothing is noted before it starts: " + Say(r.Item("buttons")));
        r.S.Start(1, "Sam");
        Assert.Throws<CommissioningException>(() => r.S.Start(1, "Sam"));
        r.Press(1);
        var i = r.Item("buttons");
        Assert.True(i.State == "open" && i.Missing.Single().Contains("Button <2>") && i.Evidence.Single().Contains("1 of 2"), "one to go: " + Say(i));
        r.S.Dispose(); r.S = r.Make();
        Assert.True(r.S.View(1) is { Recording: true, StartedBy: "Sam" }, "it goes on after a restart");
        r.Press(2);
        Assert.Equal("proven", r.Item("buttons").State, Say(r.Item("buttons")));
        r.Panel(3);
        Assert.Equal(1, r.Item("buttons").MissingCount, "a new button has to be pressed too");
        Assert.True(r.Item("wiring") is { State: "open" } w && w.Missing.Single().Contains("does nothing"), "and it isn't wired: " + Say(r.Item("wiring")));
        Assert.True(r.S.Stop(1) && !r.S.Stop(1), "stopped once");
        r.Press(3);
        Assert.Equal(1, r.Item("buttons").MissingCount, "nothing is noted after it stopped");
    }

    [Test]
    public static void A_panel_without_a_design_and_a_room_without_a_panel()
    {
        using var r = new Rig();
        Assert.True(r.Item("buttons").State == "person" && r.Item("wiring").State == "person", "a person has to go through it: " + Say(r.Item("buttons")));
        r.Panel(1);
        Assert.Equal("proven", r.Item("wiring").State, Say(r.Item("wiring")));
        r.P.LoadProgram(2, r.Slot.ProgramPath!, true);
        Assert.True(r.S.View(2).Items.Single(i => i.Id == "buttons").State == "notNeeded", "no panel, no buttons");
    }

    [Test]
    public static void Every_watched_device_must_drop_and_answer_again()
    {
        using var r = new Rig();
        Assert.True(r.Item("devices") is { State: "open" } none && none.Text.Contains("No device is watched"), "nothing watched isn't fine");
        var w = r.Slot.Io.DeviceWatches.Add(Display);
        r.S.Start(1, "Sam");
        r.Port.FromProgram("PWR?\r"); r.Port.RecordRx("ON\r"); r.S.Tick();
        Assert.Equal("open", r.Item("devices").State, "answering isn't enough");
        r.Drop(back: false);
        Assert.Equal("open", r.Item("devices").State, "nor is dropping");
        r.Drop();
        var i = r.Item("devices");
        Assert.True(i.State == "proven" && i.Evidence.Single().Contains("answered again"), Say(i));
        r.Slot.Io.DeviceWatches.Update(w.Watch.Id, Display with { Target = "COM-02" });
        Assert.Equal("open", r.Item("devices").State, "another port is another device");
    }

    [Test]
    public static void The_restart_drill_is_a_reset_after_which_everything_is_back()
    {
        using var r = new Rig();
        RoomResetRun Go() { r.Reset.Start(1, Principal.ForRole(Role.Technician, "Tess", ""), "Tess", true); r.Reset.WaitAsync(1, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult(); return r.Reset.Get(1)!; }
        Go();
        Assert.True(r.Item("restart").Text.Contains("Not tried"), "before it started");
        r.S.Start(1, "Sam");
        var run = Go();
        Assert.True(run.Status == "amber" && r.Item("restart").State == "proven", "a room OpenVP can't turn off can still come back: " + run.Headline + Say(r.Item("restart")));
        r.Reset.Save(1, new RoomResetSettings(false, r.Checks.Store.Add(1, new RoomCheck { Name = "Bad", Suite = """{"name":"x","tests":[{"name":"t","steps":[{"expectLog":"never","timeoutMs":10}]}]}""" }).Check.Id));
        run = Go();
        Assert.True(run.Status == "red" && r.Item("restart").State == "open", "the last one counts: " + Say(r.Item("restart")));
    }

    [Test]
    public static void Green_nights_in_a_row_with_this_version()
    {
        using var r = new Rig();
        Assert.True(r.Item("nights").Text.Contains("No schedule"), "nothing runs it: " + Say(r.Item("nights")));
        r.Schedules.Add(new ScheduleDef { Id = "s", Name = "n", Mode = "daily", Time = "02:00", Action = new() { Type = ScheduleAction.RunSuite, Slot = 1, CheckId = r.Check.Id } });
        r.Night(5, "green", "other"); r.Night(4, "red"); r.Night(3, "green"); r.Night(2, "amber"); r.Night(0, "green");
        var i = r.Item("nights");
        Assert.True(i.State == "open" && i.Text.Contains("2 of 3") && i.Text.Contains("wasn't green") && i.Text.Contains("2 nights in between"), "the red night ends the row, the untested and the missing one don't count: " + Say(i));
        r.S.Configure(1, 2, null);
        Assert.Equal("proven", r.Item("nights").State, Say(r.Item("nights")));
        r.S.Configure(1, 3, null);
        r.Now += TimeSpan.FromDays(1); r.Night(0, "green");
        Assert.Equal("proven", r.Item("nights").State, "the third: " + Say(r.Item("nights")));
        r.Load("two");
        Assert.True(r.Item("nights").Text.Contains("0 of 3"), "another version starts again: " + Say(r.Item("nights")));
    }

    [Test]
    public static void What_is_set_up_backups_alerts_and_known_good()
    {
        using var r = new Rig();
        var b = new BackupSettings { LastRun = r.Now.AddHours(-9), LastOk = true };
        Assert.True(SetupChecks.Backups(b, r.Now).Ok && !SetupChecks.Backups(b with { Enabled = false }, r.Now).Ok && !SetupChecks.Backups(b with { LastOk = false }, r.Now).Ok
            && !SetupChecks.Backups(b, r.Now.AddDays(3)).Ok && !SetupChecks.Backups(new(), r.Now).Ok, "on, worked and recent");

        Assert.True(SetupChecks.AlertRoutes(new(), 1, []).Text.Contains("own screen"), "the desktop isn't somebody");
        Routed(r);
        Assert.True(SetupChecks.AlertRoutes(r.Alerts, 1, r.History).Ok, "routed and proven");
        Assert.True(!SetupChecks.AlertRoutes(r.Alerts, 1, []).Ok, "never tried");
        Assert.True(!SetupChecks.AlertRoutes(r.Alerts, 1, r.History.Append(Told("failed", r.Now.AddMinutes(1)))).Ok, "the last one failed");
        AlertConfig With(AlertRule rule) => r.Alerts with { Rules = [rule] };
        var rule = r.Alerts.Rules[0];
        Assert.True(!SetupChecks.AlertRoutes(With(rule with { Slots = [2] }), 1, r.History).Ok && !SetupChecks.AlertRoutes(With(rule with { Enabled = false }), 1, r.History).Ok, "another slot's rule, or one that is off");
        Assert.Equal(2, SetupChecks.AlertRoutes(With(rule with { MinSeverity = AlertSeverity.Critical }), 1, r.History).Missing.Count, "warnings go nowhere");
        Assert.Equal(3, SetupChecks.AlertRoutes(With(rule with { Kinds = [AlertKinds.CheckFailed] }), 1, r.History).Missing.Count, "only one kind goes somewhere");

        Assert.Equal("open", r.Item("known-good").State, "nothing marked");
        Assert.Equal("green", r.Run().Status, "the check passes");
        Assert.True(r.Item("known-good").State == "proven" && r.Item("check").State == "proven", Say(r.Item("known-good")) + Say(r.Item("check")));
        r.Load("two");
        Assert.True(r.Item("known-good").State == "open" && r.Item("check") is { State: "open" } c && c.Text.Contains("another version"), "not with another version: " + Say(r.Item("known-good")) + Say(r.Item("check")));
    }

    /// <summary>A room in which everything is done but the two manual items.</summary>
    private static void Finish(Rig r)
    {
        r.Panel(1); r.Slot.Io.DeviceWatches.Add(Display); Routed(r); r.Backup = new BackupSettings { LastRun = r.Now, LastOk = true };
        r.S.Start(1, "Sam");
        r.Press(1); r.Drop(); r.Answers = true;
        r.Reset.Start(1, Principal.ForRole(Role.Technician, "Tess", ""), "Tess", true); r.Reset.WaitAsync(1, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        r.Run();
        r.S.Decide(1, "nights", "waived", "Sam", "The client opens tomorrow", "sam");
    }

    [Test]
    public static void Signs_off_only_when_nothing_is_open_and_goes_stale_with_the_program()
    {
        using var r = new Rig();
        Finish(r);
        var v = r.S.View(1);
        Assert.True(v.Open == 2 && v.Status == "open", string.Join("\n", v.Items.Select(Say)));
        Assert.True(Assert.Throws<CommissioningException>(() => r.S.SignOff(1, "Sam", null, "sam")).Message.Contains("2 items"), "not yet");
        Assert.Throws<CommissioningException>(() => r.S.Decide(1, "backups", "waived", "Sam", "x", "sam"));
        Assert.Throws<ArgumentException>(() => r.S.Decide(1, "shown", "confirmed", "Sam", "  ", "sam"));
        Assert.Throws<ArgumentException>(() => r.S.Decide(1, "shown", "confirmed", "", "x", "sam"));
        Assert.Throws<KeyNotFoundException>(() => r.S.Decide(1, "../x", "waived", "Sam", "x", "sam"));
        r.S.Configure(1, null, ["Somebody who uses the room was shown how it works", "Labels are on"]);
        var own = r.S.View(1).Manual.Single(m => m.Title == "Labels are on").Id;
        r.S.Decide(1, "shown", "confirmed", "Sam", "Showed <b>Kim</b>", "sam");
        r.S.Decide(1, own, "confirmed", "Sam", "All of them", "sam");
        Assert.True(r.S.View(1) is { Status: "ready", Waived: 1 }, r.S.View(1).Text);
        Assert.True(r.S.Report(1, null)!.Contains("Not signed off") && !r.S.Report(1, null)!.Contains("Accepted by"), "a report so far has nothing to sign");

        var s = r.S.SignOff(1, "Sam Lee", "Done", "sam");
        Assert.True(r.S.View(1) is { Status: "signed", Recording: false } now && now.SignOffs.Single() is { Current: true, Waived: 1 }, "signed: " + r.S.View(1).Text);
        var html = r.S.Report(1, s.Id)!;
        Assert.True(html.Contains("Accepted by") && html.Contains("The client opens tomorrow") && html.Contains("Showed &lt;b&gt;Kim") && !html.Contains("<b>Kim") && html.Contains(r.Sha), "the report has it all, escaped");
        Assert.True(r.S.Report(1, "nope") == null, "no such sign-off");

        r.Load("two");
        v = r.S.View(1);
        Assert.True(v.Status == "stale" && !v.SignOffs[0].Current && r.S.Report(1, s.Id)!.Contains("out of date"), v.Text);
        Assert.True(v.Items.Single(i => i.Id == "shown") is { State: "person", Decision.Lapsed: not null } && v.Items.Single(i => i.Id == "buttons").State == "open", "nothing said or seen counts for the new version");
        r.S.Start(1, "Sam"); r.S.Tick();
        r.Load("one"); r.S.Tick();
        Assert.True(r.S.View(1) is { Recording: true } back && back.Items.Single(i => i.Id == "buttons").State == "proven" && back.Items.Single(i => i.Id == "shown").Done, "going back to the signed version brings its proof back");
    }

    [Test]
    public static void A_waiver_covers_only_what_was_missing_then_and_a_confirmation_only_what_nobody_can_see()
    {
        using var r = new Rig();
        r.Panel(2);
        Assert.Throws<CommissioningException>(() => r.S.Decide(1, "buttons", "waived", "Sam", "x", "sam"));
        r.S.Start(1, "Sam");
        Assert.Throws<CommissioningException>(() => r.S.Decide(1, "buttons", "confirmed", "Sam", "I did", "sam"));
        Assert.Equal("waived", r.S.Decide(1, "buttons", "waived", "Sam", "Spare ones", "sam").State, "waived");
        r.Press(1);
        Assert.Equal("waived", r.Item("buttons").State, "less missing is fine");
        r.Panel(3);
        Assert.True(r.Item("buttons") is { State: "open", Decision.Lapsed: { } why } && why.Contains("More is missing"), "a new button isn't covered: " + Say(r.Item("buttons")));
        Assert.True(r.S.Undo(1, "buttons") && !r.S.Undo(1, "buttons") && r.Item("buttons").Decision == null, "taken back");
    }

    [Test]
    public static void A_damaged_file_starts_again_and_is_kept()
    {
        using var r = new Rig();
        r.S.Start(1, "Sam");
        var file = Path.Combine(r.P.DataDirectory, "history", "commissioning", "slot01.json");
        r.S.Dispose();
        File.WriteAllText(file, "{ half");
        r.S = r.Make();
        Assert.True(r.S.View(1) is { Status: "notStarted", Problem: { } p } && p.Contains(".bad") && File.Exists(file + ".bad"), "said so, and kept");
        File.WriteAllText(file, """{"recording":true,"nights":-5,"manual":[null],"proofs":[null,{"program":null}],"decisions":{"x":null},"signOffs":[{"id":"a"}]}""");
        r.S.Reload();
        Assert.True(r.S.View(1) is { Recording: true, Nights: 1, SignOffs.Count: 0 }, "nonsense is left out");
        Assert.Throws<ArgumentException>(() => r.S.Configure(1, 0, null));
        Assert.Throws<ArgumentException>(() => r.S.Configure(1, null, ["a\nb"]));
        Assert.Throws<ArgumentException>(() => r.S.Configure(1, null, ["a", "A"]));
    }

    // ---------------------------------------------------------------- the server

    private const string Url = "/api/slots/1/commissioning";
    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rest_needs_a_person_to_decide_and_keeps_to_permissions_slots_and_locks()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P); s.LoadSample(2);
        foreach (var (name, role) in new[] { ("pat", "programmer"), ("tess", "technician") }) Assert.Equal(200, s.Post("/api/users", new { name, password = "a-long-password-1", role }).Status, name);
        using var pat = new SecClient(s); Assert.Equal(200, pat.Login("pat", "a-long-password-1"), "signed in");
        using var tess = new SecClient(s); Assert.Equal(200, tess.Login("tess", "a-long-password-1"), "signed in");
        using var ro = new SecClient(s, Token(s, "read-only")); using var prog = new SecClient(s, Token(s, "programmer")); using var two = new SecClient(s, Token(s, "programmer", 2));

        Assert.True(ro.Get(Url).Json.GetProperty("status").GetString() == "notStarted" && ro.Post(Url + "/start").Status == 403 && tess.Post(Url + "/start").Status == 403, "looking is for everyone, starting isn't");
        Assert.True(two.Get(Url).Status == 403 && two.Get(Url + "/report").Status == 403 && two.Post(Url + "/start").Status == 403, "not another slot's account");
        Assert.True(two.Get("/api/health/commissioning").Json.GetProperty("rooms").EnumerateArray().Single().GetProperty("slot").GetInt32() == 2, "nor in the list");
        Assert.Equal(200, prog.Post(Url + "/start").Status, "a program may start it"); Assert.Equal(409, prog.Post(Url + "/start").Status, "once");

        var body = new { decision = "waived", name = "Pat", note = "The spare button is for later" };
        foreach (var c in new[] { prog, new SecClient(s, s.Key) }) Assert.True(c.Put(Url + "/items/wiring", body) is { Status: 403 } no && no.Text.Contains("person") && c.Post(Url + "/sign", new { name = "x" }).Status == 403 && c.Delete(Url + "/items/wiring").Status == 403, "but not say anything: a key isn't a person");
        Assert.Equal(403, tess.Put(Url + "/items/wiring", body).Status, "a technician may not either");
        var done = pat.Put(Url + "/items/wiring", body);
        var wiring = done.Json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "wiring");
        Assert.True(done.Status == 200 && wiring.GetProperty("state").GetString() == "waived" && wiring.GetProperty("missing").EnumerateArray().Any(m => m.GetString()!.Contains("Spare")), "a person may: " + done.Text);
        Assert.Equal(409, pat.Post(Url + "/sign", new { name = "Pat" }).Status, "the rest is open");
        Assert.Equal(400, pat.Put(Url + "/items/wiring", new { decision = "waived", name = "Pat", note = 5 }).Status, "not a text"); Assert.Equal(404, pat.Put(Url + "/items/nope", body).Status, "no such item");
        Assert.Equal(400, pat.Put(Url + "/settings", new { nights = 99 }).Status, "too many nights"); Assert.Equal(2, pat.Put(Url + "/settings", new { nights = 2 }).Json.GetProperty("nights").GetInt32(), "two");

        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.Equal(423, pat.Delete(Url + "/items/wiring").Status, "not in a locked room");
        s.Delete("/api/slots/1/lock");
        Assert.True(pat.Delete(Url + "/items/wiring").Status == 200 && pat.Delete(Url + "/items/wiring").Status == 404, "taken back once");
        var report = ro.Get(Url + "/report");
        Assert.True(report.Status == 200 && report.Text.Contains("Not ready") && ro.Get(Url + "/report?signOff=../../x").Status == 404, "the report so far");
        var feed = s.Get("/api/activity").Json.EnumerateArray().Where(e => e.GetProperty("action").GetString()!.StartsWith("commission.")).ToList();
        Assert.True(feed.Count == 4 && feed.Any(e => e.GetProperty("user").GetString() == "pat"), "in the activity feed: " + feed.Count);
        Assert.True(s.Get("/health.html").Text.Contains("tab-com") && s.Get("/help.html").Text.Contains("Commissioning"), "on the page");
    }

    [Test]
    public static void Presses_on_a_real_panel_connection_are_noted_and_mcp_reads_the_list()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P); s.LoadSample(2);
        Assert.Equal(200, s.Post(Url + "/start").Status, "started");
        int Left() => s.Get(Url).Json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "buttons").GetProperty("missingCount").GetInt32();
        var before = Left();
        var p = PanelUi.FindSmartGraphics(s.P, 1, null);
        var c = PanelUi.Controls(p.Project!).First(x => x.Label == "Projector On");
        PanelUi.Push(s.P.Slot(1).FindPanelDevice(p.IpId)!, c, true); PanelUi.Push(s.P.Slot(1).FindPanelDevice(p.IpId)!, c, false);
        Assert.Equal(before - 1, Left(), "one less");

        McpClient Connect(string key) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
        (bool Error, string Text) Ask(McpClient m, Dictionary<string, object?> args) { var r = m.CallToolAsync("get_room_health", args).GetAwaiter().GetResult(); return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
        var all = Connect(s.Key); var two = Connect(Token(s, "read-only", 2));
        var got = Ask(all, new() { ["slot"] = 1, ["commissioning"] = true });
        Assert.True(!got.Error && JsonDocument.Parse(got.Text).RootElement.GetProperty("rooms")[0].GetProperty("status").GetString() == "open", "the list over MCP: " + got.Text);
        Assert.True(Ask(two, new() { ["slot"] = 1, ["commissioning"] = true }).Error, "not another slot");
        Assert.True(Ask(two, new() { ["commissioning"] = true }) is { Error: false } none && JsonDocument.Parse(none.Text).RootElement.GetProperty("rooms").GetArrayLength() == 0, "nor in the list");
        all.DisposeAsync().AsTask().GetAwaiter().GetResult(); two.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
