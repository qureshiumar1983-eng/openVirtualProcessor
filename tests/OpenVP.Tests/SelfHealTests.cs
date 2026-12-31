using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Crestron.SimplSharp.CrestronSockets;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Power;
using OpenVP.Core.Security;
using OpenVP.Core.SelfHealing;
using OpenVP.Server.Mcp;
using OpenVP.SimplSharp;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>Self-healing: off until a person allows it, its limits, when it keeps its hands off, that it stops after a failure, and the dry run.</summary>
public static class SelfHealTests
{
    // Presses, looks, restarts, looks.
    private const string Book = """
        { "id": "heal", "title": "Heal", "appliesTo": { "alertKinds": ["device.silent", "watch"] }, "steps": [
          { "id": "press", "kind": "act", "text": "Press Connect.", "do": "press", "control": "Connect", "risk": "low", "approvedFor": ["automatic"], "onPass": "look", "onFail": "restart" },
          { "id": "look", "kind": "check", "text": "Up?", "condition": "Up=1", "withinSeconds": 10, "onPass": "ok", "onFail": "restart" },
          { "id": "restart", "kind": "act", "text": "Restart the program.", "do": "restart", "risk": "medium", "approvedFor": ["automatic"], "onPass": "look2", "onFail": "nok" },
          { "id": "look2", "kind": "check", "text": "Up now?", "condition": "Up=1", "withinSeconds": 10, "onPass": "ok", "onFail": "nok" },
          { "id": "ok", "kind": "end", "result": "fixed", "text": "Works." }, { "id": "nok", "kind": "end", "result": "escalate", "text": "Call someone." } ] }
        """;

    private sealed class Room : IPlaybookRoom
    {
        public readonly Dictionary<string, object> Values = new() { ["Up"] = false };
        public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names) => new(names.Where(Values.ContainsKey).ToDictionary(n => n, n => Values[n]), [], true);
        public string? Control(PlaybookSituation where, string name) => name;
    }

    private sealed class Exec : IPlaybookExecutor
    {
        public readonly List<string> Ran = [];
        public Action<string>? Then;
        public Task<PlaybookActOutcome> RunAsync(PlaybookActRequest q, CancellationToken cancel) { Ran.Add(q.StepId); Then?.Invoke(q.StepId); return Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Done, "ok")); }
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir;
        public readonly Processor P;
        public readonly SlotLocks Locks;
        public readonly AlertEngine Alerts;
        public readonly PlaybookStore Store;
        public readonly Room Room = new();
        public readonly Exec Exec = new();
        public readonly PlaybookEngine Engine;
        public readonly SelfHealService S;
        public readonly List<string> Noted = [];
        public string? Used, Busy;
        public string Power = "a";

        public Rig(string? dir = null, DateTimeOffset? now = null)
        {
            Dir = dir ?? Paths.TempData();
            if (now is { } t) Now = t;
            P = new Processor(Dir, 2);
            Locks = new SlotLocks(null, () => Now);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Store = new PlaybookStore(Dir);
            if (Store.Get("heal") == null) Store.Save(Book);
            Engine = new PlaybookEngine(Store, Room, Exec, Locks, clock: () => Now, autoTick: false);
            S = new SelfHealService(P, Engine, Store, Alerts, Locks, (_, _, _) => Used, _ => Busy, _ => Power, clock: () => Now, autoTick: false);
            S.Noted += (n, a, x, _) => Noted.Add($"{n} {a}: {x}");
        }

        public SelfHealView On(SelfHealMode mode = SelfHealMode.On, Func<SelfHealSettings, SelfHealSettings>? change = null, params string[] inUse)
        {
            var set = new SelfHealSettings { Mode = mode, MaxPerHour = 4 };
            return S.Save(1, change?.Invoke(set) ?? set, [new("heal", Store.Get("heal")!.Playbook.Version, inUse)], "Ingrid");
        }
        public void Silent(string id = "1", int slot = 1) => Alerts.Raise(new AlertCandidate(AlertKinds.DeviceSilent, "silent:" + id, AlertSeverity.Warning, $"Codec {id} isn't answering", "x", slot, false, [new("Device", "Codec")]));
        public void Back(string id = "1") => Alerts.Resolve("silent:" + id);
        public void Pass(double seconds) { for (; seconds > 0; seconds -= 5) { Now = Now.AddSeconds(5); Engine.Tick(); S.Tick(); } }
        public string Ran => string.Join(",", Exec.Ran);
        public SelfHealRecord Last => S.View(1).History[0];
        public bool Called => Alerts.IsActive("selfheal.stopped:1");
        public void Dispose() { S.Dispose(); Engine.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Nothing_happens_until_a_person_allows_it_and_then_it_fixes_the_room()
    {
        using var r = new Rig();
        r.Silent(); r.Pass(120);
        Assert.True(r.Ran == "" && r.S.View(1) is { Settings.Mode: SelfHealMode.Off, History.Count: 0 } v0 && v0.Playbooks.Single() is { Id: "heal", Allowed: false }, "off at first, and it offers the playbook");
        r.Back();
        r.On();
        r.Silent("2", slot: 2); r.Pass(60);
        Assert.Equal("", r.Ran, "another slot isn't switched on");

        r.Silent(); r.Pass(20);
        Assert.Equal("", r.Ran, "it has to last");
        r.Exec.Then = _ => { r.Room.Values["Up"] = true; r.Back(); };
        r.Pass(20);
        Assert.Equal("press", r.Ran, "the first step was enough");
        Assert.True(r.Last is { Outcome: "fixed", Playbook: "Heal" } && r.Last.Steps.Single() == "Press Connect." && !r.Called, r.Last.Text);
        Assert.True(r.Noted.Any(n => n.StartsWith("1 selfheal.start")) && r.Noted.Any(n => n.StartsWith("1 selfheal.end")), "noted: " + string.Join("|", r.Noted));
        r.Pass(180); r.Silent(); r.Back(); r.Pass(60);
        Assert.Equal("press", r.Ran, "one that goes away by itself is left alone");
        r.S.Save(1, new SelfHealSettings(), [], "Ingrid");
        r.Silent(); r.Pass(120);
        Assert.Equal("press", r.Ran, "off again");
    }

    [Test]
    public static void After_a_failure_it_stops_and_calls_for_a_person()
    {
        using var r = new Rig();
        r.On();
        r.Silent(); r.Pass(90);
        Assert.Equal("press,restart", r.Ran, "tried both");
        var v = r.S.View(1);
        Assert.True(v.Stopped!.Why.Contains("didn't fix it") && r.Called && r.Last.Outcome == "stopped" && v.LastHour == 2, v.Stopped.Why);
        r.Back(); r.Pass(600); r.Silent("2"); r.Pass(600);
        Assert.Equal("press,restart", r.Ran, "nothing more until someone looked");
        Assert.True(r.S.Resume(1, "Tess") && !r.Called && !r.S.Resume(1, "Tess"), "started again, once");

        // It says that it is fixed, but the alert stays.
        r.Now += TimeSpan.FromHours(2); r.Room.Values["Up"] = true;
        r.Silent("3"); r.Pass(60);
        Assert.True(r.S.View(1).Now.Single().Waiting!.Contains("Waiting for the alert") && !r.Called, "waits for the alert to end");
        r.Pass(360);
        Assert.True(r.Called && r.S.View(1).Stopped!.Why.Contains("still there"), "not believed: " + r.S.View(1).Stopped?.Why);
    }

    [Test]
    public static void The_limits_hold_over_a_restart_and_damage_never_opens_them()
    {
        var dir = Paths.TempData();
        DateTimeOffset now;
        using (var r = new Rig(dir))
        {
            r.On(change: s => s with { MaxPerHour = 1 });
            r.Silent(); r.Pass(90);
            Assert.True(r.Ran == "press" && r.S.View(1).Stopped!.Why.Contains("in an hour") && r.Called, "one thing an hour, then a person: " + r.S.View(1).Stopped?.Why);
            r.S.Resume(1, "Tess"); r.Back();
            now = r.Now;
        }
        using (var r = new Rig(dir, now.AddMinutes(5)))
        {
            Assert.True(r.S.View(1) is { Settings.Mode: SelfHealMode.On, LastHour: 1 }, "still on, still counted");
            r.Silent(); r.Pass(60);
            Assert.True(r.Ran == "" && r.Called, "the limit is still reached");
            r.Now += TimeSpan.FromHours(2); r.S.Resume(1, "Tess"); r.Back();
            r.On(change: s => s with { MaxPerIncident = 1 });
            r.Silent(); r.Pass(90);
            Assert.True(r.Ran == "press" && r.S.View(1).Stopped!.Why.Contains("for this alert"), "one thing for one alert");
            now = r.Now;
        }
        File.WriteAllText(Path.Combine(dir, "selfheal", "state.json"), "{ torn");
        using (var r = new Rig(dir, now)) Assert.True(r.S.View(1).Stopped!.Why.Contains("can't be read") && r.Called, "without the count it is stopped");
        File.WriteAllText(Path.Combine(dir, "selfheal", "settings.json"), "{ torn");
        using (var r = new Rig(dir, now)) Assert.True(r.S.View(1) is { Settings.Mode: SelfHealMode.Off, Problem: not null }, "unreadable settings are off");
    }

    [Test]
    public static void It_keeps_its_hands_off_a_locked_a_busy_and_a_used_room()
    {
        using var r = new Rig();
        r.On();
        var ann = Principal.ForRole(Role.Admin, "Ann", "");
        r.Locks.Lock(1, ann, "Live event", null);
        r.Silent(); r.Pass(120);
        Assert.True(r.Ran == "" && r.S.View(1).Now.Single().Waiting!.Contains("Ann"), "locked: waits");
        r.Locks.Unlock(1, ann); r.Busy = "A check runs."; r.Pass(60);
        Assert.Equal("", r.Ran, "busy");
        r.Busy = null; r.Used = "The room is on."; r.Pass(60);
        Assert.Equal("", r.Ran, "in use");
        // Free, and somebody comes in while it is looking.
        r.Used = null; r.Exec.Then = _ => r.Used = "A panel was touched.";
        r.Pass(60);
        Assert.True(r.Ran == "press" && !r.Called && r.S.View(1).Now.Single() is { Running: false, Waiting: "A panel was touched." }, "it leaves off at once: " + r.Ran);
        r.Exec.Then = _ => { r.Room.Values["Up"] = true; r.Back(); };
        r.Used = null; r.Pass(300);
        Assert.True(r.Ran == "press,press" && r.Last.Outcome == "fixed", "and goes on when they are gone: " + r.Ran);

        // A step allowed for a room in use is done; a restart never is.
        using var q = new Rig();
        q.On(SelfHealMode.On, null, "press");
        q.Used = "The room is on."; q.Silent(); q.Pass(90);
        Assert.True(q.Ran.StartsWith("press") && !q.Ran.Contains("restart") && !q.Called, "only the allowed step: " + q.Ran);
        Assert.True(Assert.Throws<ArgumentException>(() => q.On(SelfHealMode.On, null, "restart")).Message.Contains("never done while"), "a restart can't be allowed");
        q.Pass(12 * 3600 + 600);
        Assert.True(q.S.View(1).Now.Count == 0, "it doesn't wait for ever");
    }

    [Test]
    public static void What_was_changed_after_it_was_allowed_has_to_be_allowed_again()
    {
        using var r = new Rig();
        r.On();
        r.Store.Save(Book.Replace("Press Connect.", "Press Reset."));
        r.Silent(); r.Pass(60);
        Assert.True(r.Ran == "" && r.Last is { Outcome: "left" } && r.Last.Text.Contains("allow it again") && r.S.View(1).Playbooks.Single() is { Allowed: true, Changed: true }, r.Last.Text);
        Assert.Throws<PlaybookConflictException>(() => r.S.Save(1, new SelfHealSettings { Mode = SelfHealMode.On }, [new("heal", 1)], "Ingrid"));

        // How devices are switched counts when the playbook does that.
        r.Store.Save(Book.Replace("\"do\": \"press\", \"control\": \"Connect\", \"risk\": \"low\"", "\"do\": \"power-cycle\", \"control\": \"@device\", \"risk\": \"medium\""));
        r.On();
        Assert.True(!r.S.View(1).Playbooks.Single().Changed, "allowed again");
        r.Power = "b";
        Assert.True(r.S.View(1).Playbooks.Single().Changed, "the outlet is another one now");

        string Bad(Action a) => Assert.Throws<ArgumentException>(a).Message;
        Assert.True(Bad(() => r.S.Save(1, new SelfHealSettings { Mode = SelfHealMode.On }, [], "x")).Contains("at least one"), "nothing chosen");
        Assert.True(Bad(() => r.S.Save(1, new SelfHealSettings(), [new("no-picture", 1)], "x")).Contains("without a person") || Bad(() => r.S.Save(1, new SelfHealSettings(), [new("no-picture", 1)], "x")).Contains("no kind of alert"), "a built-in one can't");
        foreach (var s in new[] { new SelfHealSettings { MaxPerHour = 5 }, new SelfHealSettings { MaxPerDay = 13 }, new SelfHealSettings { MaxPerIncident = 0 }, new SelfHealSettings { IdleMinutes = 1 } }) Bad(() => r.S.Save(1, s, [], "x"));
    }

    [Test]
    public static void A_dry_run_says_what_it_would_do_and_does_nothing()
    {
        using var r = new Rig();
        r.On(SelfHealMode.DryRun);
        r.Silent(); r.Pass(120);
        Assert.True(r.Ran == "" && r.Last is { Outcome: "dry-run", Steps.Count: 2 } && !r.Called && r.S.View(1) is { LastHour: 0, Stopped: null }, "both named, nothing done: " + r.Last.Text);
        var v = r.Engine.List(1)[0];
        Assert.True(v.DryRun && v.History.Count(h => h.Outcome == "dry-run") == 2, "in the session too");
    }

    [Test]
    public static void A_person_can_stop_it_while_it_works()
    {
        using var r = new Rig();
        r.On();
        r.Silent(); r.Pass(35);
        Assert.True(r.Ran == "press" && r.S.View(1).Now.Single().Running, "at work");
        // Saving the settings starts over with them; that is no failure.
        r.On(change: s => s with { MaxPerIncident = 5 }); r.Pass(60);
        Assert.True(!r.Called && r.S.View(1).Now.Single() is { Running: false, Waiting: "The settings were changed." }, "starts over");
        r.Pass(70);
        Assert.True(r.Ran == "press,press" && r.S.View(1).Now.Single().Running, "at work again: " + r.Ran);
        r.S.Pause(1, "Tess"); r.Pass(60);
        Assert.True(r.Ran == "press,press" && r.Engine.List(1, activeOnly: true).Count == 0 && r.S.View(1).Stopped!.By == "Tess" && r.Last.Outcome == "left", "stopped: " + r.Last.Text);
    }

    [Test]
    public static void A_reconnect_step_makes_the_program_connect_again()
    {
        using var p = new Processor(Paths.TempData(), 1);
        var slot = p.Slot(1);
        slot.Load("x", new Quiet()); slot.Start();
        using var device = new TcpListener(IPAddress.Loopback, 0); device.Start();
        var port = ((IPEndPoint)device.LocalEndpoint).Port;
        slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Codec", Kind = "tcp", Target = $"127.0.0.1:{port}" });
        slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Screen", Kind = "com", Target = "COM-01" });
        var x = new SlotPlaybookExecutor(p);
        PlaybookActOutcome Do(string name) => x.RunAsync(new PlaybookActRequest("s", "b", 1, "go", 1, new PlaybookAction { Do = "reconnect", Control = name }, PlaybookRisk.Low, PlaybookActor.Automatic), default).GetAwaiter().GetResult();
        Assert.True(Do("Codec").Status == PlaybookActStatus.Unavailable && Do("Nope").Status == PlaybookActStatus.Unavailable && Do("Screen").Status == PlaybookActStatus.Unavailable, "nothing to close");
        OpenVPBridge.Slot = slot;
        try
        {
            using var c = new TCPClient("127.0.0.1", port, 1024);
            c.SocketStatusChange += (_, s) => { if (s == SocketStatus.SOCKET_STATUS_BROKEN_REMOTELY) c.ConnectToServer(); };
            Assert.Equal(SocketErrorCodes.SOCKET_OK, c.ConnectToServer(), "connected");
            c.ReceiveDataAsync((_, _) => { });
            using var first = device.AcceptTcpClient();
            var second = device.AcceptTcpClientAsync();
            Assert.Equal(PlaybookActStatus.Done, Do("Codec").Status, "closed");
            Assert.True(second.Wait(5000), "and the program connected again");
            second.Result.Dispose();
        }
        finally { OpenVPBridge.Slot = null; }
    }

    private sealed class Quiet : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    [Test]
    public static void Only_a_person_switches_it_on_and_an_assistant_can_only_read()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        Assert.Equal(200, s.Put("/api/playbooks/heal", JsonDocument.Parse(Book).RootElement.Clone()).Status, "saved");
        string TokenOf(string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString()!;
        using var viewer = new SecClient(s, TokenOf("read-only")); var adminToken = TokenOf("admin"); using var admin = new SecClient(s, adminToken); using var limited = new SecClient(s, TokenOf("programmer", [2]));
        const string Url = "/api/slots/1/self-healing";
        object On(string mode = "on", int version = 1) => new { mode, maxPerHour = 2, playbooks = new[] { new { id = "heal", version, inUseSteps = new[] { "press" } } } };

        Assert.True(admin.Put(Url, On()).Status == 403 && admin.Post(Url + "/resume").Status == 403, "not even an admin's token");
        Assert.True(viewer.Put(Url, On()).Status == 403 && viewer.Post(Url + "/pause").Status == 403 && limited.Get(Url).Status == 403, "permissions and slots");
        Assert.True(s.Person.Put(Url, On(version: 7)).Status == 409 && s.Person.Put(Url, On("always")).Status == 400, "another version, and nonsense");
        var on = s.Person.Put(Url, On());
        Assert.True(on.Status == 200 && on.Json.GetProperty("settings").GetProperty("mode").GetString() == "on" && on.Json.GetProperty("playbooks")[0].GetProperty("steps")[0].GetProperty("inUse").GetBoolean(), "on: " + on.Text);
        Assert.True(viewer.Get(Url).Text.Contains("\"on\""), "a viewer sees it");

        // For real: an alert, OpenVP only just started, so the room counts as in use and only the allowed step may be done.
        s.App.Services.GetRequiredService<McpBridge>().Alerts!.Engine.Raise(new AlertCandidate(AlertKinds.DeviceSilent, "t:1", AlertSeverity.Warning, "Codec isn't answering", "x", 1, false, [new("Device", "Codec")]));
        Assert.Eventually(() => s.Get(Url).Json.GetProperty("now").GetArrayLength() == 1, "it has seen the alert");
        Assert.Equal(200, admin.Post(Url + "/pause").Status, "anyone who operates the room can stop it");
        Assert.True(s.Get(Url).Json.GetProperty("stopped").ValueKind == JsonValueKind.Object && s.Person.Post(Url + "/resume").Json.TryGetProperty("stopped", out var st) && st.ValueKind == JsonValueKind.Null, "and a person starts it again");
        var act = s.Get("/api/activity").Text;
        Assert.True(act.Contains("selfheal.settings") && act.Contains("selfheal.stop") && act.Contains("selfheal.resume"), "noted");
        Assert.True(!File.Exists(Path.Combine(s.P.Slot(1).Io.Folder, "selfheal", "settings.json")) && File.Exists(Path.Combine(s.Dir, "selfheal", "settings.json")), "not in the slot's folder");

        var mcp = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + adminToken } })).GetAwaiter().GetResult();
        var r = mcp.CallToolAsync("self_healing", new Dictionary<string, object?> { ["slot"] = 1 }).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.True(r.IsError != true && text.Contains("\"heal\"") && text.Contains("\"power\""), "an assistant reads it: " + text);
        var tools = mcp.ListToolsAsync().GetAwaiter().GetResult().Where(t => new[] { "self-heal", "self_heal", "power_cycle", "power-cycle" }.Any(w => (t.Name + t.Description).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(tools.All(t => t.ProtocolTool.Annotations?.ReadOnlyHint == true), "no tool that isn't read-only is about it: " + string.Join(",", tools.Select(t => t.Name)));
    }
}
