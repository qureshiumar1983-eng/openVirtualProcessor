using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Power;
using OpenVP.Core.Security;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>An "outlet" on this computer: takes HTTP requests or plain text, remembers what came and gives the answer a test chose.</summary>
public sealed class FakeOutlet : IDisposable
{
    private readonly TcpListener _l = new(IPAddress.Loopback, 0);
    public readonly ConcurrentQueue<string> Got = new();
    public Func<string, string> Answer = _ => "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;

    public FakeOutlet()
    {
        _l.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await _l.AcceptTcpClientAsync(); } catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using (c)
                        try
                        {
                            var b = new byte[8192]; var n = await c.GetStream().ReadAsync(b);
                            var text = Encoding.UTF8.GetString(b, 0, n);
                            Got.Enqueue(text);
                            await c.GetStream().WriteAsync(Encoding.UTF8.GetBytes(Answer(text)));
                        }
                        catch (Exception) { }
                });
            }
        });
    }

    public PowerAction Http(string path, string? method = null, string? body = null, string? type = null, string? header = null) => new() { Kind = "http", Url = $"http://127.0.0.1:{Port}{path}", Method = method, Body = body, ContentType = type, Header = header };
    public void Dispose() => _l.Stop();
}

/// <summary>Restarting a device by its power: where commands may go, that power comes back, the limits, passwords, and who may do it.</summary>
public static class PowerCycleTests
{
    private const string Com1 = "IP-ID-11/Slot-08/COM-01";
    private static readonly Principal Tess = Principal.ForRole(Role.Technician, "Tess", "");

    private sealed class Runtime(ProgramSlot slot) : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Relay"] = true, ["Level"] = (ushort)5 };
        public Action<string, object>? Changed;
        public string Kind => "fake";
        public string ProgramName => "Fake";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() { lock (Values) return Values.Select(v => new SignalInfo(v.Key, v.Value is bool ? SigKind.Digital : SigKind.Analog, v.Value)).ToList(); }
        public bool TrySetSignal(string name, object value)
        {
            lock (Values) { if (!Values.ContainsKey(name)) return false; Values[name] = value; }
            slot.Trace(name, value is bool ? SigKind.Digital : SigKind.Analog, value, "logic");
            Changed?.Invoke(name, value);
            return true;
        }
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        public readonly string Dir;
        public readonly Processor P;
        public readonly SlotLocks Locks;
        public readonly AlertEngine Alerts;
        public readonly SecretStore Secrets;
        public readonly PowerCycleService S;
        public readonly List<string> Noted = [];
        public readonly List<string> Did = [];
        public string? Busy, Used;
        public Action? OnDelay;
        public Runtime Rt = null!;
        public PortChannel Port = null!;

        public Rig(string? dir = null, DateTimeOffset? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            Dir = dir ?? Paths.TempData();
            if (now is { } t) Now = t;
            P = new Processor(Dir, 2);
            Locks = new SlotLocks(null, () => Now);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Secrets = new SecretStore(Dir);
            Slot.Io.DeviceWatches.UseClock(() => Now);
            S = new PowerCycleService(P, Secrets, Locks, Alerts, _ => Busy, clock: () => Now, delay: delay ?? (async (d, c) => { await Task.Yield(); c.ThrowIfCancellationRequested(); Now += d; OnDelay?.Invoke(); })) { InUse = (_, _, _) => Used };
            S.Network.Never = ip => IPAddress.IsLoopback(ip) ? null : "not in a test.";
            S.Noted += (n, a, x, who) => { lock (Noted) Noted.Add($"{n} {a} {who ?? "auto"}: {x}"); };
            Load();
        }

        public ProgramSlot Slot => P.Slot(1);
        public void Load() { Rt = new Runtime(Slot) { Changed = (n, v) => { lock (Did) Did.Add($"{n}={v}"); } }; Slot.Load("x", Rt); Slot.Start(); Port = Slot.Io.Ports.Open(Com1, "COM 1", _ => { }); }
        public PowerDevice Save(PowerDevice d, string? password = null) => S.Save(1, d, password, "Ingrid")!;
        public PowerRun Cycle(PowerDevice d, bool automatic = false, CancellationToken c = default) => S.CycleAsync(1, d.Id, Tess, "Tess", automatic, c).GetAwaiter().GetResult();
        public void Watch(string name) => Slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = name, Kind = "com", Target = "COM-01", ReplyWithinMs = 100, Misses = 1 });
        public void Replies() { Port.FromProgram("?\r"); Port.RecordRx("ok\r"); }
        public void Dispose() { S.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    private static PowerAction Relay(string v) => new() { Kind = "signal", Control = "Relay", Value = v };
    private static PowerDevice Codec => new("", "Codec", Relay("0"), Relay("1"), OffSeconds: 10, CheckSeconds: 60);
    private static string Bad(Action a) => Assert.Throws<ArgumentException>(a).Message;
    private static PowerException Refused(Func<object?> a) { try { a(); } catch (PowerException e) { return e; } throw new AssertException("not refused"); }

    [Test]
    public static void Power_goes_off_and_comes_back_and_the_watched_device_says_whether_it_works()
    {
        using var r = new Rig();
        var d = r.Save(Codec);
        var run = r.Cycle(d);
        Assert.True(run is { Result: "unknown", Owed: false, Phase: "done", By: "Tess" } && run.Text!.Contains("No watched device"), run.Text!);
        Assert.Equal("Relay=False,Relay=True", string.Join(",", r.Did), "off, then on");
        Assert.True(r.Now - run.Started >= TimeSpan.FromSeconds(10), "stayed off");
        Assert.True(r.Noted.Count == 2 && r.Noted.All(n => n.StartsWith("1 power.cycle Tess")), string.Join("|", r.Noted));

        r.Watch("Codec");
        r.Now += TimeSpan.FromHours(1);
        r.OnDelay = () => { if (r.Did.Count == 4) r.Replies(); };
        Assert.Equal("back", r.Cycle(d).Result, "answers again");
        r.Now += TimeSpan.FromHours(1);
        r.OnDelay = () => r.Port.FromProgram("?\r");
        run = r.Cycle(d);
        Assert.True(run.Result == "not-back" && run.Text!.Contains("still isn't answering"), "asked, no answer: " + run.Text);
    }

    [Test]
    public static void Limits_hold_over_a_restart_and_some_devices_are_never_switched()
    {
        var dir = Paths.TempData();
        DateTimeOffset now;
        PowerDevice d;
        using (var r = new Rig(dir))
        {
            d = r.Save(Codec with { MaxPerDay = 2 });
            r.Cycle(d);
            Assert.Equal(PowerRefusal.Limit, Refused(() => r.Cycle(d)).Reason, "too soon");
            r.Now += TimeSpan.FromMinutes(6);
            r.Cycle(d);
            now = r.Now + TimeSpan.FromHours(2);
        }
        using (var r = new Rig(dir, now))
        {
            Assert.True(Refused(() => r.Cycle(d)) is { Reason: PowerRefusal.Limit } e && e.Message.Contains("2 times"), "the day's limit, after a restart too");
            r.Now += TimeSpan.FromDays(1);
            r.Busy = "A check runs."; Assert.Equal(PowerRefusal.Busy, Refused(() => r.Cycle(d)).Reason, "busy"); r.Busy = null;
            r.Used = "The room is on."; Assert.Equal(PowerRefusal.InUse, Refused(() => r.Cycle(d)).Reason, "in use");
            Assert.Equal(PowerRefusal.InUse, r.S.WhyNot(1, d, null, automatic: true, evenIfInUse: true)!.Reason, "by itself never while it is in use");
            Assert.True(r.S.WhyNot(1, d, Tess, automatic: false, evenIfInUse: true) == null, "a person may insist"); r.Used = null;
            r.Locks.Lock(1, Principal.ForRole(Role.Admin, "Ann", ""), "Live event", null);
            Assert.Equal(PowerRefusal.Locked, Refused(() => r.Cycle(d)).Reason, "locked");
            r.Locks.Unlock(1, Principal.ForRole(Role.Admin, "Ann", ""));
            var p = r.Save(Codec with { Device = "Projector" });
            Assert.True(r.S.Warnings(1, p).Any(w => w.Contains("lamp")), "warned about the lamp");
            Assert.Equal(PowerRefusal.NotAllowed, Refused(() => r.Cycle(p, automatic: true)).Reason, "a projector never by itself");
            var never = r.Save(Codec with { Device = "Server", DoNotCycle = true });
            Assert.Equal(PowerRefusal.NotAllowed, Refused(() => r.Cycle(never)).Reason, "do not cycle");
            Assert.True(r.Did.Count == 0, "nothing was switched");
        }
        foreach (var f in new[] { "runs.json", "runs.copy.json" }) File.WriteAllText(Path.Combine(dir, "power", f), "{ torn");
        using (var r = new Rig(dir, now.AddDays(9))) Assert.Equal(PowerRefusal.NotReady, Refused(() => r.Cycle(d)).Reason, "without the record there are no limits, so nothing is switched");
    }

    [Test]
    public static void Power_is_given_back_after_failures_a_stop_and_a_crash()
    {
        using var o = new FakeOutlet();
        var dir = Paths.TempData();
        DateTimeOffset now;
        PowerDevice d;
        using (var r = new Rig(dir))
        {
            r.S.Network.SetAllowed([$"127.0.0.1:{o.Port}"]);
            d = r.Save(new PowerDevice("", "Codec", o.Http("/off"), o.Http("/on"), OffSeconds: 5));
            // "On" fails a few times: it goes on trying, says so, and takes the alert back.
            var fails = 4; var alerted = false;
            o.Answer = t => { if (t.StartsWith("GET /on") && fails-- > 0) { alerted |= r.Alerts.Active().Any(a => a.Kind == "power.owed"); return "HTTP/1.1 500 No\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"; } return "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"; };
            var run = r.Cycle(d);
            Assert.True(run is { Result: "unknown", Owed: false } && alerted && r.Alerts.Active().Count == 0 && o.Got.Count(x => x.StartsWith("GET /on")) == 5, "in the end it is on: " + run.Text);

            // It never works: the power stays owed, and nothing else is done to the device until it is on.
            r.Now += TimeSpan.FromHours(1); fails = int.MaxValue;
            run = r.Cycle(d);
            Assert.True(run is { Result: "failed", Owed: true } && r.Alerts.Active().Single() is { Kind: "power.owed", Severity: AlertSeverity.Critical }, "owed: " + run.Text);
            r.Now += TimeSpan.FromHours(1);
            Assert.Equal(PowerRefusal.NotReady, Refused(() => r.Cycle(d)).Reason, "not again while it may be off");
            Assert.True(Bad(() => r.S.Delete(1, d.Id)).Contains("still be off"), "nor deleted");
            Assert.True(r.S.SwitchOnAsync(1, d.Id, Tess, "Tess").Result!.Contains("500"), "a person tries: still not");
            now = r.Now;
        }
        o.Answer = _ => "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        using (var r = new Rig(dir, now))
        {
            r.S.FinishOwed();
            Assert.Eventually(() => !r.S.Runs(1)[0].Running && !r.S.Runs(1)[0].Owed, "switched on after OpenVP came back", 5000);
        }

        // A stop while it is off gives the power back at once; so does the end of OpenVP.
        foreach (var ending in new[] { false, true })
        {
            var r = new Rig(delay: (t, c) => Task.Delay(Timeout.Infinite, c));
            using var stop = new CancellationTokenSource();
            var x = r.Save(Codec);
            var work = r.S.CycleAsync(1, x.Id, Tess, "Tess", false, stop.Token);
            Assert.Eventually(() => r.S.Runs(1).FirstOrDefault()?.Phase == "waiting", "off", 5000);
            if (ending) r.S.Dispose(); else stop.Cancel();
            Assert.True(work.Wait(5000) && r.Did[^1] == "Relay=True" && work.Result is { Owed: false, Result: "unknown" }, "given back: " + string.Join(",", r.Did));
            r.Dispose();
        }
    }

    [Test]
    public static void Nothing_is_switched_off_that_could_not_be_switched_on()
    {
        using var o = new FakeOutlet();
        using var r = new Rig();
        r.S.Network.SetAllowed([$"127.0.0.1:{o.Port}"]);
        var d = r.Save(new PowerDevice("", "A", o.Http("/off"), new PowerAction { Kind = "tcp", Address = "127.0.0.1:9", Text = "on\\r" }));
        Assert.True(Refused(() => r.Cycle(d)).Message.Contains("isn't on the list"), "on isn't allowed");
        d = r.Save(new PowerDevice("", "B", o.Http("/off"), new PowerAction { Kind = "signal", Control = "Nope", Value = "1" }));
        Assert.Equal(PowerRefusal.NotReady, Refused(() => r.Cycle(d)).Reason, "no such signal");
        d = r.Save(new PowerDevice("", "C", o.Http("/off"), o.Http("/on"), Username: "admin"));
        Assert.True(Refused(() => r.Cycle(d)).Message.Contains("password"), "no password");
        Assert.True(o.Got.IsEmpty && r.S.Runs(1).Count == 0, "nothing was sent");
    }

    [Test]
    public static void Only_private_addresses_on_the_list_are_used()
    {
        foreach (var bad in new[] { "127.0.0.1", "8.8.8.8", "169.254.169.254", "::1", "fe80::1", "172.32.0.1", "0.0.0.0", "::ffff:127.0.0.1", "224.0.0.1" }) Assert.True(PowerNetwork.WhyNever(IPAddress.Parse(bad)) != null, bad);
        using var r = new Rig();
        var net = new PowerNetwork(Paths.TempData());
        foreach (var ok in new[] { "10.99.0.40", "10.99.0.40:80", "192.168.250.0/24", "fd00:1::5", "[fd00:1::5]:80" }) net.SetAllowed([ok]);
        foreach (var bad in new[] { "8.8.8.8", "127.0.0.1", "10.0.0.0/8", "outlet.local", "10.1", "10.0.0.5/24", "http://10.0.0.5", "0.0.0.0/0" }) Assert.True(Bad(() => net.SetAllowed([bad])).Length > 0, bad);
        net.SetAllowed(["10.99.0.40:80"]);
        string? Why(string url) => net.WhyNotAsync(new PowerAction { Url = url }.Checked2(), default).Result;
        Assert.True(Why("http://10.99.0.40/x") == null && Why("http://10.99.0.40:81/")!.Contains("isn't on the list") && Why("http://10.99.0.41/")!.Contains("isn't on the list") && Why("http://localhost/")!.Contains("private"), "address and port both count");

        // A redirect isn't followed, and an empty list sends nothing.
        using var o = new FakeOutlet(); using var other = new FakeOutlet();
        Assert.True(r.S.Network.SendAsync(o.Http("/a").Checked2(), null, null, false, default).Result!.Contains("isn't on the list") && o.Got.IsEmpty, "an empty list");
        r.S.Network.SetAllowed(["127.0.0.0/24"]);
        o.Answer = _ => $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{other.Port}/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        Assert.True(r.S.Network.SendAsync(o.Http("/a").Checked2(), null, null, false, default).Result!.Contains("302") && other.Got.IsEmpty, "a redirect");
    }

    // The rules a saved action goes through, for a bare action.
    private static PowerAction Checked2(this PowerAction a) { using var r = new Rig(); return r.Save(new PowerDevice("", "x", a)).Off; }

    [Test]
    public static void Requests_texts_and_passwords_go_out_as_written_and_the_password_stays_secret()
    {
        using var o = new FakeOutlet();
        using var r = new Rig();
        r.S.Network.SetAllowed(["127.0.0.1"]);
        const string Pass = "p&\"w 1";
        var off = o.Http("/set?pw={password}", "POST", "{\"p\":\"{password}\"}", "application/json", "X-Key: {password}");
        var d = r.Save(new PowerDevice("", "Codec", off, new PowerAction { Kind = "tcp", Address = $"127.0.0.1:{o.Port}", Text = "on {password}\\r", Expect = "ok" }), Pass);
        o.Answer = t => t.StartsWith("POST") ? "HTTP/1.1 204 Done\r\nConnection: close\r\n\r\n" : "OK\r\n";
        var run = r.Cycle(d);
        Assert.True(run.Result == "unknown", run.Text!);
        var got = o.Got.ToArray();
        Assert.True(got[0].StartsWith("POST /set?pw=p%26%22w%201 ") && got[0].Contains("X-Key: " + Pass), got[0]);
        Assert.True(got[^1] == $"on {Pass}\r", got[^1]);

        // Not in the slot's file, the record or the log; and not sent to another address.
        foreach (var f in Directory.EnumerateFiles(r.Dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("secrets.json"))) Assert.True(!File.ReadAllText(f).Contains("w 1"), f);
        Assert.True(r.S.HasPassword(1, d), "saved");
        d = r.Save(d with { OffSeconds = 20 });
        Assert.True(r.S.HasPassword(1, d), "kept for the same places");
        using var thief = new FakeOutlet();
        d = r.Save(d with { On = thief.Http("/{password}") });
        Assert.True(!r.S.HasPassword(1, d) && !r.Secrets.Has($"power.1.{d.Id}"), "gone when the address changed");
        // The same when somebody edits the file instead.
        d = r.Save(new PowerDevice("", "Two", o.Http("/{password}")), Pass);
        var file = Path.Combine(r.Slot.Io.Folder, "devices", "powercycle.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace($":{o.Port}/{{password}}", $":{thief.Port}/{{password}}"));
        Assert.True(Refused(() => r.Cycle(r.S.Find(1, "Two")!)).Message.Contains("Look at it again") && thief.Got.IsEmpty && !r.S.HasPassword(1, r.S.Find(1, "Two")!), "a changed file isn't approved any more, and gets no password");

        foreach (var (a, part) in new (PowerAction, string)[] {
            (new() { Url = "http://admin:x@10.0.0.5/" }, "before the host"), (new() { Url = "http://{password}.x/" }, "before the host"), (new() { Url = "file:///etc/passwd" }, "http://"), (new() { Url = "http://10.0.0.5/?password=abc" }, "into the address"),
            (new() { Url = "http://10.0.0.5/", Header = "Authorization: Basic abc" }, "is a secret"), (new() { Url = "http://10.0.0.5/", Header = "Host: x" }, "can't be set"), (new() { Url = "http://10.0.0.5/", Header = "A: b\r\nC: d" }, "one line"),
            (new() { Url = "http://10.0.0.5/", Method = "BREW" }, "method"), (new() { Kind = "tcp", Address = "10.0.0.5", Text = "x" }, "host:port"), (new() { Kind = "shell" }, "the kind") })
            Assert.True(Bad(() => r.Save(new PowerDevice("", "Bad", a))).Contains(part), part + ": " + Bad(() => r.Save(new PowerDevice("", "Bad", a))));
        Assert.True(Bad(() => r.Save(Codec with { MaxPerDay = 99 })).Contains("10") && Bad(() => r.Save(Codec with { OffSeconds = 0 })).Contains("seconds") && Bad(() => r.Save(Codec with { Device = "Other" }, "x")).Contains("Nothing uses"), "limits");
    }

    [Test]
    public static void A_playbook_step_can_do_it_for_a_technician_but_not_for_a_user_or_an_assistant()
    {
        static string Book(string approved, string risk = "medium") => $$"""
          { "id": "pc", "title": "PC", "appliesTo": { "symptoms": ["no-picture"] }, "steps": [
          { "id": "go", "kind": "act", "text": "Restart it.", "do": "power-cycle", "control": "@device", "risk": "{{risk}}", "approvedFor": ["{{approved}}"], "onPass": "ok", "onFail": "nok" },
          { "id": "ok", "kind": "end", "result": "fixed", "text": "Ok." }, { "id": "nok", "kind": "end", "result": "escalate", "text": "No." } ] }
          """;
        Assert.True(Assert.Throws<PlaybookFormatException>(() => Playbook.Parse(Book("user"))).Message.Contains("can't be approved for a user"), "not for a user");
        Assert.True(Assert.Throws<PlaybookFormatException>(() => Playbook.Parse(Book("technician", "low"))).Message.Contains("medium or high"), "not low risk");
        using var r = new Rig();
        r.Save(Codec);
        var store = new PlaybookStore(r.Dir); store.Save(Book("technician"));
        using var e = new PlaybookEngine(store, new SlotPlaybookRoom(r.P), new SlotPlaybookExecutor(r.P, power: () => r.S), r.Locks, clock: () => r.Now, autoTick: false);
        var where = new PlaybookSituation { Slot = 1, DeviceId = "codec" };
        var tess = PlaybookActor.For(Tess);
        var v = e.Start("pc", where, tess with { Assistant = true });
        Assert.True(v.Result == PlaybookResult.Escalate && v.History[0].Detail!.Contains("assistant") && r.Did.Count == 0, "refused to an assistant");
        v = e.Start("pc", where, tess);
        e.Continue(v.Id, v.Seq, tess);
        Assert.Eventually(() => e.Get(v.Id)!.Result == PlaybookResult.Fixed, "done", 5000);
        Assert.True(r.Did.Count == 2 && r.S.Runs(1).Single().By == "Tess", "switched for Tess");
    }

    [Test]
    public static void The_API_keeps_to_permissions_slots_locks_and_people()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var prog = Token("programmer"); using var limited = Token("programmer", [2]);
        const string Url = "/api/slots/1/power-cycle";
        object Dev(string name, string? password = null) => new { device = name, off = new { kind = "signal", signal = "toggle_press", value = "0" }, on = new { kind = "signal", signal = "toggle_press", value = "1" }, offSeconds = 3, username = password == null ? null : "admin", password };

        Assert.True(prog.Post(Url, Dev("Codec")).Status == 403 && prog.Put("/api/power-cycle/allowed", new { allowed = new[] { "10.0.0.1" } }).Status == 403, "a token can't approve");
        Assert.Equal(400, s.Person.Put("/api/power-cycle/allowed", new { allowed = new[] { "127.0.0.1" } }).Status, "this computer is never allowed");
        Assert.Equal(200, s.Person.Put("/api/power-cycle/allowed", new { allowed = new[] { "10.99.0.1" } }).Status, "an Admin sets the list");
        var made = s.Person.Post(Url, Dev("Codec", "hunter2"));
        Assert.True(made.Status == 200 && !made.Text.Contains("hunter2"), "made: " + made.Text);
        var id = made.Json.GetProperty("id").GetString();
        Assert.True(viewer.Get(Url).Json.GetProperty("devices")[0].GetProperty("setup").ValueKind == System.Text.Json.JsonValueKind.Null, "a viewer doesn't see how");
        Assert.True(limited.Get(Url).Status == 403 && limited.Delete($"{Url}/{id}").Status == 403 && viewer.Delete($"{Url}/{id}").Status == 403, "slots and permissions");
        Assert.Equal(403, prog.Post($"{Url}/{id}/start", new { confirm = true }).Status, "a token isn't a person");
        Assert.Equal(400, s.Person.Post($"{Url}/{id}/start").Status, "it has to be confirmed");
        // OpenVP has only just started, so it can't tell that nobody is there.
        var used = s.Person.Post($"{Url}/{id}/start", new { confirm = true });
        Assert.True(used.Status == 409 && used.Json.GetProperty("reason").GetString() == "inUse", used.Text);
        Assert.Equal(200, s.Person.Post($"{Url}/{id}/start", new { confirm = true, evenIfInUse = true }).Status, "started");
        Assert.Eventually(() => s.Get(Url).Json.GetProperty("runs")[0].TryGetProperty("result", out var x) && x.GetString() == "unknown", "done", 10000);
        var act = s.Get("/api/activity").Text;
        Assert.True(act.Contains("power.cycle") && act.Contains("power.approve") && act.Contains("power.allowed") && !act.Contains("hunter2"), "all of it is noted");
        Assert.Equal(404, s.Person.Put($"{Url}/nope", Dev("X")).Status, "no such device");
        Assert.Equal(200, s.Delete($"{Url}/{id}").Status, "deleted");
        Assert.True(!File.ReadAllText(Path.Combine(s.Dir, "integrations", "secrets.json")).Contains("power.1"), "and its password");
        Assert.True(s.Get("/openvp-power.js").Status == 200, "the page's script is served");
    }
}
