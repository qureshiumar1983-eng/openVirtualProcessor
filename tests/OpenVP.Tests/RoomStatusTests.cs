using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Simpl;
using RoomCheck = OpenVP.Core.Ops.RoomCheck;

namespace OpenVP.Tests;

/// <summary>The morning room status: the words, the message and its schedule, and the page's API with its permissions.</summary>
public static class RoomStatusTests
{
    private static string Suite(string test, string value = "true") => $$"""{"name":"x","tests":[{"name":"{{test}}","steps":[{"expect":"toggle_press","value":{{value}},"timeoutMs":10}]}]}""";
    private static readonly RoomOrigin Yes = new(true, "Sam");
    private static RoomRole Fb(string meaning, string? control, params RoomValue[] v) => new(meaning, RoomDirection.Feedback, control, v) { Origin = Yes };
    private static RoomDevice Dev(string id, string name, string kind, RoomConnection? c, params RoomRole[] roles) => new(id, name, kind, null, null, c, roles) { Origin = Yes };

    private static void Says(string want, string got) => Assert.Equal(want, got, "the words");

    [Test]
    public static void Failed_steps_become_plain_words_from_the_room_model()
    {
        var m = new RoomModel("Boardroom", "", [Fb("mute", "Mute_fb"), Fb("volume", "Vol_fb"), Fb("source", null, new RoomValue("Laptop", "Src1_fb"))],
        [
            Dev("d1", "Display", "display", new RoomConnection(ComPort: "COM-01"), Fb("power", "Disp_On_fb"), Fb("input", "Disp_In", new RoomValue("HDMI 2", Value: "2"))),
            Dev("d2", "Screen", "screen", null, Fb("position", null, new RoomValue("up", "Up_fb"), new RoomValue("down", "Down_fb"))),
            Dev("d3", "NEC projector", "projector", null, Fb("power", null, new RoomValue("on", "Proj_fb")), Fb("online", "Proj_Online"), new RoomRole("mute", "feedback", "Proj_Mute")),
        ]);
        string Say(string? what, string? expected, string name = "Morning test") => RoomStatusWords.Failed(new RoomCheckTest(name, "fail", 1, "x", what, expected), m);
        Says("the display didn't turn on", Say("disp_on_FB", "true"));
        Says("the display didn't turn off", Say("Disp_On_fb", "false"));
        Says("the display didn't switch to HDMI 2", Say("Disp_In", "2"));
        Assert.Equal("the display didn't do what was expected", Say("Disp_In", "7"), "a value the model has no name for");
        Says("the display didn't answer as expected", Say("COM-01", null));
        Says("the screen didn't go down", Say("Down_fb", "true"));
        Says("the NEC projector didn't turn off", Say("Proj_fb", "false"));
        Says("the NEC projector was offline", Say("Proj_Online", "true"));
        Says("the sound didn't unmute", Say("Mute_fb", "false"));
        Says("the volume wasn't as expected", Say("Vol_fb", "100"));
        Says("the room didn't switch to Laptop", Say("Src1_fb", "true"));
        Assert.Equal("the test “Morning test” failed", Say("Proj_Mute", "true"), "nobody confirmed that one");
        Says("the test “Lights come on” failed", Say(null, null, "Lights come on"));
        foreach (var n in new[] { "Disp_On works", "IPID03.in.d10", "press d10", "PowerOn", "" }) Assert.Equal("one of its tests failed", Say(null, null, n), n);

        Says("the room is locked by Ada (client meeting)", RoomStatusWords.CouldNot("Slot 1 is locked by Ada (client meeting).", 1));
        Says("someone started using it during the check", RoomStatusWords.CouldNot("A panel was touched during the run (Power_On, at 03:00:00).", 1));
        Assert.True(!RoomStatusWords.CouldNot("Step 1: no control \"Foo_fb\".", 1).Contains("Foo"), "no signal names");
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 3, 30, 0, TimeSpan.Zero);
        public DateTimeOffset? Missed;
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly RoomCheckService Checks;
        public readonly AlertConfigStore Config;
        public readonly AlertEngine Alerts;
        public readonly FakeDispatcher Sent = new();
        public readonly ActivityLog Activity;
        public RoomStatusService S;
        public Rig()
        {
            P = new Processor(Dir, 3);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            Rooms = new RoomModels(P);
            Checks = new RoomCheckService(P, clock: () => Now);
            Config = new AlertConfigStore(Dir, new SecretStore(Dir));
            Config.Save(Config.Current with { Channels = [.. Config.Current.Channels, new AlertChannel { Id = "hook", Name = "Hook", Type = "webhook", Url = "http://127.0.0.1:9/x" }] });
            Alerts = new AlertEngine(() => Config.Current, Sent, null, () => Now, TimeZoneInfo.Utc);
            Activity = new ActivityLog(Dir);
            S = New();
        }
        public RoomStatusService New() => new(P, Checks, Rooms, Config, Alerts, Activity, (_, _, _) => Missed, () => Now, TimeZoneInfo.Utc, autoStart: false);
        public RoomCheck Add(string suite, string name = "Night") => Checks.Store.Add(1, new RoomCheck { Name = name, Suite = suite }).Check;
        public void Run(RoomCheck c) => Checks.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult();
        public RoomStatusRow Room => S.Build().Rooms.Single(r => r.Slot == 1);
        public bool Tick() => S.Tick().GetAwaiter().GetResult();
        public void Dispose() { S.Dispose(); Checks.Dispose(); Rooms.Dispose(); Alerts.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void A_room_is_ok_a_problem_or_not_checked_and_says_why()
    {
        using var r = new Rig();
        Assert.True(r.Room is { Status: "amber", Name: "Slot 1" } && r.Room.Text[0].Contains("no check is set up"), "no check: " + r.Room.Text[0]);
        var c = r.Add(Suite("Toggle_x"));
        Says("it has never been checked", r.Room.Text.Single());

        r.Run(c);
        Assert.True(r.Room.Status == "red" && r.Room.Text.Single() == "one of its tests failed", "without a model: " + r.Room.Text[0]);
        var saved = r.Rooms.Save(1, new RoomModel("Boardroom 6", "", null, [new RoomDevice("", "Display", "display", Roles: [new RoomRole("power", "feedback", "toggle_press")])]));
        Assert.Equal("one of its tests failed", r.Room.Text.Single(), "a suggestion isn't used");
        r.Rooms.Confirm(1, [saved.DeviceList[0].Id], "Sam");
        Says("Boardroom 6: the display didn't turn on", RoomStatusService.Line(r.Room));
        Assert.True(!r.S.Text(r.S.Build()).Contains("toggle", StringComparison.OrdinalIgnoreCase), "no signal names");
        Assert.True(new RoomCheckHistory(r.Dir, () => 90, () => r.Now).Latest(1).Single().Latest.Tests[0] is { What: "toggle_press", Expected: "true" }, "kept in the history on disk");

        r.S.Save(r.S.Settings with { Names = new() { [1] = " <b>Big room</b> " } });
        Says("<b>Big room</b>", r.Room.Name);
        Assert.True(!r.S.Html(r.S.Build()).Contains("<b>Big room"), "escaped in the email");
        r.S.Save(r.S.Settings with { Names = new() { [1] = "" } });
        Assert.Equal("Boardroom 6", r.Room.Name, "back to its own name");

        r.Now = r.Now.AddMinutes(1);
        r.Checks.Store.Update(1, c.Id, x => x with { Suite = Suite("off", "false") });
        Assert.True(r.Room.Status == "amber" && r.Room.Text[0].Contains("changed") && r.Room.Text[0].Contains("found a problem"), r.Room.Text[0]);
        r.Now = r.Now.AddMinutes(1); r.Run(c);
        Assert.True(r.Room.Status == "green" && r.Room.Text.Count == 0 && r.S.Build().AllWell && r.S.Build().Headline == "The room is OK", "green");

        r.Now = r.Now.AddHours(23); r.Missed = r.Now;
        Assert.True(r.Room.Status == "amber" && r.Room.Text[0].Contains("didn't run"), "last night's check was missed, though the old result still counts: " + r.Room.Text.FirstOrDefault());
        r.Now = r.Now.AddMinutes(1); r.Run(c);
        Assert.Equal("green", r.Room.Status, "checked after that");
        r.Now = r.Now.AddHours(40);
        Assert.True(r.Room.Text.Single().StartsWith("it hasn't been checked since 2026-03-05"), r.Room.Text[0]);
        r.Run(c); r.P.Slot(1).Stop();
        Assert.True(r.Room.Status == "red" && r.Room.Text.Single().Contains("isn't running"), "a program that stopped after a good check");
        Assert.Equal(0, r.S.Build(_ => false).Rooms.Count, "only the slots asked for");
    }

    [Test]
    public static void The_message_goes_out_once_a_day_and_skips_a_good_morning_only_if_asked()
    {
        using var r = new Rig();
        Assert.Throws<ArgumentException>(() => r.S.Save(r.S.Settings with { Time = "7" }));
        Assert.Throws<ArgumentException>(() => r.S.Save(r.S.Settings with { Names = new() { [9] = "x" } }));
        Assert.Throws<ArgumentException>(() => r.S.Save(r.S.Settings with { Names = new() { [1] = new string('x', 61) } }));
        var c = r.Add(Suite("off", "false")); r.Run(c);
        r.S.Save(new MorningStatusSettings { Enabled = true, Time = "07:30", Channels = ["hook", "desktop", "gone"], WhenAllWell = false, Names = new() { [1] = "Boardroom 6" } });
        Assert.Equal(2, new AlertConfigStore(r.Dir, new SecretStore(r.Dir)).Current.Morning.Channels.Length, "kept on disk, without the channel that isn't there");
        Assert.True(!r.Tick(), "turned on: waits for the next 07:30");
        r.Now = new DateTimeOffset(2026, 3, 4, 7, 31, 0, TimeSpan.Zero);
        Assert.True(r.Tick() && r.Sent.Sent.Count == 0 && r.Activity.Query(null, 5).Any(a => a.Text.Contains("Every room is OK")), "all well: nothing sent, and that is noted");

        r.Now = r.Now.AddDays(2); // the result is too old by then
        r.S.Dispose(); r.S = r.New(); // a restart doesn't forget when it last went out
        Assert.True(r.Tick() && !r.Tick(), "once");
        Assert.Equal(2, r.Sent.Sent.Count, "both channels");
        var hook = r.Sent.Sent.Single(x => x.Channel == "hook").Note;
        Assert.True(hook.Title.StartsWith("Room status: The room wasn't checked") && hook.Text.Contains("Boardroom 6: it hasn't been checked since 2026-03-04 03:30") && hook.Html!.Contains("Boardroom 6"), hook.Title + "\n" + hook.Text);
        var desk = r.Sent.Sent.Single(x => x.Channel == "desktop").Note;
        var kept = r.Alerts.History(5).First(a => a.Kind == "report");
        Assert.True(!(desk.Text + desk.Title + desk.Html + kept.Title + kept.Message).Contains("Boardroom"), "every account can read these, so they don't name rooms");
        r.S.Save(r.S.Settings with { Channels = [] });
        r.Now = r.Now.AddDays(1);
        r.Tick();
        Assert.True(r.Activity.Query(null, 5).Any(a => a.Text.Contains("couldn't be sent")), "no channel: noted");
    }

    [Test]
    public static void Rest_permissions_slot_limits_and_mcp()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        string Token(string scope, int[]? slots = null) => s.Post("/api/tokens", new { name = scope + Guid.NewGuid().ToString("N")[..4], scope, slots }).Json.GetProperty("token").GetString()!;
        int As(string token, HttpMethod m, string path, out string text)
        {
            var q = new HttpRequestMessage(m, s.Url + path); q.Headers.Authorization = new("Bearer", token);
            if (m != HttpMethod.Get) q.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            var a = s.Http.Send(q); text = a.Content.ReadAsStringAsync().GetAwaiter().GetResult(); return (int)a.StatusCode;
        }
        var saved = s.Put("/api/status/settings", new { enabled = true, time = "06:45", names = new Dictionary<string, string> { ["1"] = "Boardroom", ["2"] = "Lobby" } });
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("time").GetString() == "06:45" && saved.Json.GetProperty("whenAllWell").GetBoolean(), saved.Text);
        s.Put("/api/status/settings", new { names = new Dictionary<string, string> { ["2"] = "Front desk" } });
        var all = s.Get("/api/status/rooms");
        Assert.True(all.Text.Contains("Boardroom") && all.Text.Contains("Front desk") && all.Json.GetProperty("amber").GetInt32() == 2, "one name changed, the other kept: " + all.Text);
        foreach (var bad in new object[] { new { time = "25:00" }, new { time = 5 }, new { names = new Dictionary<string, string> { ["99"] = "x" } }, new { enabled = "yes" } })
            Assert.Equal(400, s.Put("/api/status/settings", bad).Status, JsonSerializer.Serialize(bad));

        var viewer = Token("read-only"); var limited = Token("read-only", [2]);
        Assert.Equal(200, As(viewer, HttpMethod.Get, "/api/status/rooms", out _), "a viewer may read it");
        foreach (var (m, path) in new[] { (HttpMethod.Get, "/api/status/settings"), (HttpMethod.Put, "/api/status/settings"), (HttpMethod.Get, "/api/status/preview"), (HttpMethod.Post, "/api/status/send") })
            Assert.Equal(403, As(viewer, m, path, out _), $"{m} {path} needs Admin");
        As(limited, HttpMethod.Get, "/api/status/rooms", out var mine);
        Assert.True(mine.Contains("Front desk") && !mine.Contains("Boardroom") && mine.Contains("\"amber\":1"), "only its own slot, counted alone: " + mine);

        Assert.True(s.Get("/api/status/preview").Json.GetProperty("text").GetString()!.Contains("Boardroom: no check is set up"), "preview");
        Assert.True(s.Get("/api/status/preview?format=html").Text.StartsWith("<!doctype html>"), "preview of the email");
        Assert.Equal(400, s.Post("/api/status/send").Status, "no channel yet");
        var sent = s.Post("/api/status/send", new { channels = new[] { "desktop" } });
        Assert.True(sent.Status == 200 && sent.Json.GetProperty("title").GetString()!.StartsWith("Test: Room status"), sent.Text);
        As(limited, HttpMethod.Get, "/api/alerts", out var alerts);
        Assert.True(alerts.Contains("Test: Room status") && !alerts.Contains("Boardroom"), "the history doesn't tell on other slots");
        s.Put("/api/alerts/config", new { settings = new { repeatMinutes = 20 } });
        Assert.Equal("06:45", s.Get("/api/status/settings").Json.GetProperty("time").GetString(), "saving other alert settings leaves it alone");
        Assert.Equal(200, s.Get("/status.html").Status, "the page is served");

        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + limited } })).GetAwaiter().GetResult();
        try
        {
            (bool, string) Ask(Dictionary<string, object?> a) { var x = client.CallToolAsync("get_room_health", a).GetAwaiter().GetResult(); return (x.IsError == true, string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
            var (err, text) = Ask(new() { ["plain"] = true });
            Assert.True(!err && text.Contains("Front desk") && !text.Contains("Boardroom"), "over MCP, its own slot only: " + text);
            Assert.True(Ask(new() { ["plain"] = true, ["slot"] = 1 }).Item1, "not another slot");
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
