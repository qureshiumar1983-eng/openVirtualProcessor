using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using Role = OpenVP.Core.Security.Role;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>Starting a room fresh: what it does in which order, the verdict, who may, and the server around it. The clock is made up, so nothing waits.</summary>
public static class RoomResetTests
{
    /// <summary>A program that does what its room would: Room_Off turns the display off, Disp_Tog flips it.</summary>
    private sealed class Fake(ProgramSlot slot, Rig rig) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Room_Fb"] = false, ["Room_Off"] = false, ["Disp_Fb"] = false, ["Disp_Off"] = false, ["Disp_Tog"] = false, ["Disp_Err"] = "" };
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() => rig.OnStart?.Invoke(this);
        public void Stop() { }
        public void Dispose() { }
        private static SigKind KindOf(object v) => v is bool ? SigKind.Digital : SigKind.Serial;
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, KindOf(v.Value), v.Value)).ToList();
        public void Set(string name, object value) { Values[name] = value; slot.Trace(name, KindOf(value), value, "logic"); }
        public bool TrySetSignal(string name, object value)
        {
            if (!Values.ContainsKey(name)) return false;
            Set(name, value);
            if (value is not true) return true;
            lock (rig.Did) rig.Did.Add(name);
            if (name == "Room_Off") { Set("Room_Fb", false); if (rig.RoomOffWorks) Set("Disp_Fb", false); }
            if (name == "Disp_Off" && rig.DisplayWorks) Set("Disp_Fb", false);
            if (name == "Disp_Tog") Set("Disp_Fb", Values["Disp_Fb"] is not true);
            return true;
        }
    }

    private sealed class Loader(Rig rig) : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith("fake.bin", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => rig.Rt = new Fake(slot, rig);
    }

    private sealed class Rig : IDisposable
    {
        public readonly Processor P = new(Paths.TempData(), 2);
        public readonly RoomModels Rooms;
        public readonly SlotLocks Locks;
        public readonly RoomCheckService Checks;
        public readonly RoomResetService S;
        public readonly List<string> Did = new();
        public bool RoomOffWorks = true, DisplayWorks = true;
        public Action<Fake>? OnStart;
        public Func<Task>? OnRestart;
        public Action? OnDelay;
        public DateTimeOffset Now = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);
        public Fake Rt = null!;
        public ProgramSlot Slot => P.Slot(1);
        public static readonly Principal Tech = Principal.ForRole(Role.Technician, "Tess", ""), Viewer = Principal.ForRole(Role.Viewer, "Vic", "");

        public Rig(bool model = true, bool toggle = false)
        {
            Rooms = new RoomModels(P, TimeSpan.FromMilliseconds(1));
            Locks = new SlotLocks(P.DataDirectory);
            RoomResetService? s = null;
            Checks = new RoomCheckService(P, Locks, inUse: n => s?.Busy(n));
            S = s = new RoomResetService(P, Rooms, Checks, Locks, null, async n =>
            {
                lock (Did) Did.Add("restart");
                if (OnRestart != null) await OnRestart();
                Load();
            }, _ => "Boardroom", null, () => Now, (t, c) => { c.ThrowIfCancellationRequested(); Now += t; OnDelay?.Invoke(); return Task.CompletedTask; });
            var file = Path.Combine(P.DataDirectory, "fake.bin"); File.WriteAllText(file, "x");
            P.AddLoader(new Loader(this));
            Load();
            if (!model) return;
            RoomValue off = toggle ? new("toggle", "Disp_Tog") : new("off", "Disp_Off");
            var m = Rooms.Save(1, new RoomModel("Boardroom", "", [new("power", "feedback", "Room_Fb"), new("power", "command", null, [new RoomValue("off", "Room_Off")])],
                [new RoomDevice("display", "Display", "display", Roles: [new("power", "feedback", "Disp_Fb"), new("power", "command", null, [off]), new("error", "feedback", "Disp_Err")])]));
            Rooms.Confirm(1, m.AllRoles().Select(r => r.Ref).ToList(), "Sam");
            Rt.Set("Room_Fb", true); Rt.Set("Disp_Fb", true);
        }

        private void Load() => P.LoadProgram(1, Path.Combine(P.DataDirectory, "fake.bin"), true);

        public RoomResetRun Run(Principal? who = null, bool sure = true) { S.Start(1, who ?? Tech, (who ?? Tech).Display, sure); return Wait(); }
        public RoomResetRun Wait() { S.WaitAsync(1, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult(); var r = S.Get(1)!; Assert.True(!r.Running, "it ends: " + r.Headline); return r; }
        public string[] Order { get { lock (Did) return Did.ToArray(); } }
        public void Dispose() { S.Dispose(); Checks.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    private static string All(RoomResetRun r) => $"{r.Status} {r.Headline} | {string.Join(" ", r.Notes)} | {string.Join("; ", r.Steps.Select(s => $"{s.Id} {s.Status} {s.Text}"))}";
    private static RoomResetException Refused(Action a) { try { a(); } catch (RoomResetException e) { return e; } throw new AssertException("not refused"); }

    [Test]
    public static void Turns_off_restarts_waits_for_the_panel_and_says_ready()
    {
        using var r = new Rig();
        r.Slot.RegisterDevice(3, "Panel", "Panel").AttachConnection();
        var polls = 0;
        r.OnRestart = () => { r.OnDelay = () => { if (++polls == 12) r.Slot.RegisterDevice(3, "Panel", "Panel").AttachConnection(); }; return Task.CompletedTask; };
        var ended = new List<RoomResetRun>(); r.S.Finished += ended.Add;
        var run = r.Run();
        Assert.True(run.Status == "green" && run.Notes.Count == 0 && run.Steps.All(s => s.Status == "done"), All(run));
        Assert.Equal("Room_Off,restart", string.Join(",", r.Order), "the room's own off is enough, and comes before the restart");
        Assert.True(polls >= 12 && run.Steps.Single(s => s.Id == "connect").Text!.Contains("1 of 1"), "waited for the panel: " + All(run));
        Assert.True(ended.Single().Id == run.Id && run.By == "Tess" && run.Room == "Boardroom", "told");
    }

    [Test]
    public static void What_stays_on_is_turned_off_itself_and_reported_when_that_fails()
    {
        using (var r = new Rig { RoomOffWorks = false })
        {
            var run = r.Run();
            Assert.True(run.Status == "green" && string.Join(",", r.Order) == "Room_Off,Disp_Off,restart", "the display's own off after the room's: " + All(run) + string.Join(",", r.Order));
        }
        using (var r = new Rig { RoomOffWorks = false, DisplayWorks = false })
        {
            var run = r.Run();
            Assert.True(run.Status == "red" && run.Notes.Contains("The display didn't turn off.") && run.Steps[0].Status == "problem" && !All(run).Contains("_"), "still on, without signal names: " + All(run));
        }
        using (var r = new Rig(toggle: true) { RoomOffWorks = false })
        {
            var run = r.Run();
            Assert.True(!r.Order.Contains("Disp_Tog") && run.Status == "red", "a toggle isn't pressed after the room's off: it could turn on what is about to go off. " + All(run));
        }
        using (var r = new Rig { OnStart = p => p.Set("Disp_Fb", true) })
        {
            var run = r.Run();
            Assert.True(run.Notes.Single() == "The display came on again.", "on after the restart: " + All(run));
        }
    }

    [Test]
    public static void Without_a_model_or_a_running_program_it_does_what_it_can_and_says_so()
    {
        using (var r = new Rig(model: false))
        {
            Assert.True(!r.S.CanTurnOff(1), "nothing to turn off with");
            var run = r.Run(sure: false);
            Assert.True(run.Status == "amber" && run.Steps[0].Status == "skipped" && r.Order.Single() == "restart", "restarted, and not called ready: " + All(run));
        }
        using (var r = new Rig { OnStart = p => p.Set("Disp_Fb", true) })
        {
            r.Slot.Stop();
            var run = r.Run();
            Assert.True(run.Steps[0].Id == "restart" && string.Join(",", r.Order) == "restart,Room_Off" && run.Status == "green", "a stopped program is started first, then everything goes off: " + All(run));
        }
    }

    [Test]
    public static void Missing_panels_silent_devices_and_device_errors_are_problems()
    {
        using var r = new Rig { OnStart = p => p.Set("Disp_Err", "Lamp failed") };
        r.Slot.RegisterDevice(3, "Panel", "Panel").AttachConnection();
        r.Slot.Io.DeviceWatches.UseClock(() => r.Now);
        r.Slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Amplifier", Kind = "com", Target = "COM-01", Misses = 1, ReplyWithinMs = 1000 });
        var port = r.Slot.Io.Ports.Open("COM-01", "COM-01", _ => { });
        port.FromProgram("hello\r"); port.RecordRx("ok\r");
        Assert.Equal(DeviceWatchState.Healthy, r.Slot.Io.DeviceWatches.Check().Single().State, "it answered before");
        r.OnRestart = () => { var once = false; r.OnDelay = () => { if (once || r.Slot.State != SlotState.Running) return; once = true; r.Slot.Io.Ports.Open("COM-01", "COM-01", _ => { }).FromProgram("hello\r"); }; return Task.CompletedTask; };
        var t = r.Now;
        var run = r.Run();
        Assert.True(run.Status == "red" && run.Notes.Contains("The touch panel with number 03 isn't connected.") && run.Notes.Contains("Amplifier isn't answering.") && run.Notes.Contains("The display reports an error: Lamp failed."), All(run));
        Assert.True(r.Now - t < TimeSpan.FromMinutes(3), "and it gives up waiting");
    }

    [Test]
    public static void A_program_that_does_not_come_back_is_red()
    {
        using (var r = new Rig { OnRestart = () => throw new IOException("secret path") })
        {
            r.OnRestart = () => { r.Slot.Stop(); throw new IOException("secret path"); };
            var run = r.Run();
            Assert.True(run.Status == "red" && run.Headline.Contains("isn't running") && run.Steps.Last().Text == "Not done." && !All(run).Contains("secret"), All(run));
        }
        using (var r = new Rig())
        {
            r.OnRestart = () => { r.OnDelay = () => { if (r.Slot.State == SlotState.Running) r.Slot.Stop(); }; return Task.CompletedTask; };
            var run = r.Run();
            Assert.True(run.Status == "red" && run.Steps.Last().Text!.Contains("stopped again"), All(run));
        }
    }

    [Test]
    public static void One_at_a_time_and_it_can_be_stopped_or_locked_out()
    {
        using var r = new Rig();
        var gate = new TaskCompletionSource();
        r.OnRestart = () => gate.Task;
        r.S.Start(1, Rig.Tech, "Tess", true);
        Assert.Eventually(() => r.Order.Contains("restart"), "restarting");
        Assert.Equal(RoomResetRefusal.Busy, Refused(() => r.S.Start(1, Rig.Tech, "Tess", true)).Reason, "one at a time");
        var check = r.Checks.Store.Add(1, new RoomCheck { Name = "Look", Suite = Look(false) }).Check;
        Assert.True(r.Checks.RunAsync(new RoomCheckRequest(1, check.Id)).GetAwaiter().GetResult() is { Status: "amber" } c && c.Reason.Contains("being reset"), "no check meanwhile");
        Assert.True(r.S.Stop(1, "Kim"), "stop"); gate.SetResult();
        var run = r.Wait();
        Assert.True(run.Status == "amber" && run.Headline.Contains("stopped") && run.Notes[0].Contains("Kim") && run.Steps.Single(s => s.Id == "restart").Status == "done" && run.Steps.Single(s => s.Id == "connect").Status == "skipped", All(run));
        Assert.True(!r.S.Stop(1, "Kim"), "nothing left to stop");

        // Locked between the off and the restart: the room is left alone from then on.
        r.Did.Clear(); r.OnRestart = null; r.Rt.Set("Room_Fb", true);
        r.OnDelay = () => { if (r.Locks.Get(1) == null) r.Locks.Lock(1, Principal.ForRole(Role.Admin, "Ann", ""), null, null); };
        run = r.Run();
        Assert.True(run.Status == "amber" && !r.Order.Contains("restart") && run.Notes[0].Contains("Ann locked"), All(run));
        Assert.Equal(RoomResetRefusal.Locked, Refused(() => r.S.Start(1, Rig.Tech, "Tess", true)).Reason, "and a locked room is refused");
    }

    [Test]
    public static void Warns_when_the_room_is_used_and_only_the_right_people_may()
    {
        using var r = new Rig();
        r.Slot.RegisterDevice(3, "Panel", "Panel").ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        var w = Refused(() => r.S.Start(1, Rig.Tech, "Tess"));
        Assert.True(w.Reason == RoomResetRefusal.InUse && w.Warnings.Any(x => x.Contains("touch panel")) && w.Warnings.Contains("The room is on.") && r.Order.Length == 0, string.Join(" ", w.Warnings));

        var token = Principal.ForScope(Scope.ReadOnly, "t", "", null, "1");
        var other = Principal.ForRole(Role.Technician, "Olaf", "", [2]);
        var hub = new Principal { Kind = PrincipalKind.User, Name = "h", Perms = new HashSet<Perm> { Perm.View }, ViaHub = true };
        foreach (var p in new[] { Rig.Viewer, token, other, hub }) Assert.Equal(RoomResetRefusal.Forbidden, Refused(() => r.S.Start(1, p, "x", true)).Reason, "not " + p.Display);
        r.S.Save(1, new RoomResetSettings(true));
        foreach (var p in new[] { token, other, hub }) Assert.Equal(RoomResetRefusal.Forbidden, Refused(() => r.S.Start(1, p, "x", true)).Reason, "allowing people doesn't allow " + p.Display);
        Assert.Equal("green", r.Run(Rig.Viewer).Status, "a person who signed in may now");
        File.WriteAllText(Path.Combine(r.Slot.Io.Folder, "roomreset.json"), "{ half");
        Assert.True(!r.S.Settings(1).AllowUsers, "a damaged file allows nothing");
        Assert.Equal(RoomResetRefusal.Unavailable, Refused(() => r.S.Start(2, Rig.Tech, "Tess", true)).Reason, "an empty slot");
    }

    private static string Look(bool on) => $$"""{"name":"x","tests":[{"name":"Display is off","steps":[{"expect":"Disp_Fb","value":{{(on ? "true" : "false")}},"timeoutMs":20}]}]}""";

    [Test]
    public static void The_quiet_check_counts_in_the_verdict()
    {
        using var r = new Rig();
        var good = r.Checks.Store.Add(1, new RoomCheck { Name = "Good", Suite = Look(false) }).Check;
        var bad = r.Checks.Store.Add(1, new RoomCheck { Name = "Bad", Suite = Look(true) }).Check;
        var full = r.Checks.Store.Add(1, new RoomCheck { Name = "Full", Depth = RoomCheck.Full, Suite = Look(false) }).Check;
        Assert.Throws<ArgumentException>(() => r.S.Save(1, new RoomResetSettings(false, full.Id)));
        Assert.Throws<ArgumentException>(() => r.S.Save(1, new RoomResetSettings(false, "../x")));
        r.S.Save(1, new RoomResetSettings(false, good.Id));
        var run = r.Run();
        Assert.True(run.Status == "green" && run.Steps.Last() is { Id: "check", Status: "done" }, All(run));
        r.S.Save(1, new RoomResetSettings(false, bad.Id));
        run = r.Run();
        Assert.True(run.Status == "red" && run.Notes.Contains("The display didn't turn on.") && !All(run).Contains("Disp_Fb"), "in the room's words: " + All(run));
        r.Checks.Store.Delete(1, bad.Id);
        Assert.True(r.Run() is { Status: "amber" } gone && gone.Notes.Any(n => n.Contains("isn't there")), "a check that is gone isn't a pass");
    }

    // ---------------------------------------------------------------- the server

    private const string Url = "/api/slots/1/room-reset";
    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;
    private static JsonElement Done(OpsTestServer s)
    {
        Assert.Eventually(() => s.Get(Url).Json.GetProperty("run") is { ValueKind: JsonValueKind.Object } r && !r.GetProperty("running").GetBoolean(), "the reset ends", 30000);
        return s.Get(Url).Json.GetProperty("run");
    }

    [Test]
    public static void Rest_resets_a_room_and_keeps_to_permissions_slots_and_locks()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        Assert.Equal(200, s.Post("/api/users", new { name = "vic", password = "a-long-password-1", role = "viewer" }).Status, "a viewer");
        using var vic = new SecClient(s); Assert.Equal(200, vic.Login("vic", "a-long-password-1"), "signed in");
        using var ro = new SecClient(s, Token(s, "read-only")); using var op = new SecClient(s, Token(s, "operator")); using var two = new SecClient(s, Token(s, "programmer", 2));
        Assert.Equal(403, vic.Post(Url).Status, "a viewer may not"); Assert.Equal(403, ro.Post(Url).Status, "nor a read-only token");
        Assert.True(!vic.Get(Url).Json.GetProperty("allowed").GetBoolean() && vic.Get(Url).Json.GetProperty("whyNot").GetString()!.Contains("account"), "and is told why");
        Assert.Equal(403, vic.Put(Url + "/settings", new { allowUsers = true }).Status, "or allow it"); Assert.Equal(403, op.Put(Url + "/settings", new { allowUsers = true }).Status, "nor an operator");
        Assert.True(two.Get(Url).Status == 403 && two.Post(Url).Status == 403 && two.Put(Url + "/settings", new { allowUsers = true }).Status == 403, "not another slot's account");
        Assert.Equal(400, s.Put(Url + "/settings", new { allowUsers = "yes" }).Status, "not a yes or no"); Assert.Equal(400, s.Put(Url + "/settings", new { checkId = "nope" }).Status, "no such check");
        Assert.Equal(200, s.Put(Url + "/settings", new { allowUsers = true }).Status, "allowed");
        Assert.Equal(403, ro.Post(Url).Status, "a read-only token stays read-only");

        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.Equal(423, vic.Post(Url).Status, "not in a locked room"); Assert.Equal(423, op.Post(Url).Status, "nor an operator");
        var warned = s.Post(Url);
        Assert.True(warned.Status == 409 && warned.Json.GetProperty("reason").GetString() == "inUse" && warned.Text.Contains("locked"), "whoever may pass the lock is still warned: " + warned.Text);
        s.Delete("/api/slots/1/lock");

        var gen = s.P.Slot(1).Generation;
        var go = vic.Post(Url);
        Assert.True(go.Status == 202 && go.Json.GetProperty("steps").GetArrayLength() == 3, "started: " + go.Text);
        Assert.Equal(409, op.Post(Url).Status, "one at a time");
        var run = Done(s);
        Assert.True(run.GetProperty("status").GetString() == "amber" && s.P.Slot(1).Generation != gen && s.P.Slot(1).State == SlotState.Running, "restarted; with no room model it can't be sure: " + run);
        Assert.Equal(409, op.Post(Url + "/stop").Status, "nothing to stop");
        var feed = s.Get("/api/activity").Json.EnumerateArray().Where(e => e.GetProperty("action").GetString() == "room.reset").ToList();
        Assert.True(feed.Count == 2 && feed.All(e => e.GetProperty("user").GetString() == "vic"), "started and ended in the feed, by name: " + feed.Count);
        Assert.True(s.Get("/problem.html").Text.Contains("Start the room fresh"), "on the page");
    }

    [Test]
    public static void Mcp_resets_only_a_test_slot_with_operate()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        (bool Error, string Text, JsonElement Json) Call(string bearer, Dictionary<string, object?> args)
        {
            var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
            { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
            try
            {
                var r = client.CallToolAsync("reset_room", args).GetAwaiter().GetResult();
                var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
                JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
                return (r.IsError == true, text, j);
            }
            finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        Dictionary<string, object?> A(string action, bool sure = false) => new() { ["slot"] = 1, ["action"] = action, ["evenIfInUse"] = sure, ["waitSeconds"] = 30 };
        Assert.True(!Call(Token(s, "read-only"), A("status")).Error, "looking is fine");
        Assert.True(Call(s.Key, A("start")).Text.Contains("AI testing"), "the test-slot rule");
        s.Put("/api/slots/1/settings", new { mcpTesting = true }); s.Put(Url + "/settings", new { allowUsers = true });
        Assert.True(Call(Token(s, "read-only"), A("start")).Error && Call(s.Key, A("again")).Error && Call(s.Key, A("stop")).Error, "needs Operate, a known action, and something to stop");
        s.P.Slot(1).Devices.First().ReceiveInput(new JoinKey(SigKind.Digital, 900), true);
        var warn = Call(s.Key, A("start"));
        Assert.True(warn.Error && warn.Text.Contains("touch panel") && warn.Text.Contains("Ask the user"), "warned: " + warn.Text);
        var done = Call(s.Key, A("start", true));
        Assert.True(!done.Error && done.Json.GetProperty("run").GetProperty("status").GetString() == "amber" && !done.Json.GetProperty("run").GetProperty("running").GetBoolean(), "done: " + done.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "noted");
    }
}
