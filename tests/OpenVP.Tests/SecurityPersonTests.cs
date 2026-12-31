using System.Text.Json;
using OpenVP.Core.Security;
using static OpenVP.Tests.BackupPanelTests;

namespace OpenVP.Tests;

/// <summary>"Is this a person?" has one answer everywhere (<see cref="PersonOnly"/>): a signed-in user, or somebody at this computer. Never a token, the access key, MCP or the hub.</summary>
public static class SecurityPersonTests
{
    [Test]
    public static void The_rule()
    {
        Assert.True(PersonOnly.Is(Principal.ForRole(Role.Viewer, "Sam", "")) && PersonOnly.Is(Principal.LocalMachine("")), "a user, this computer");
        var program = Principal.ForRole(Role.Admin, "Sam", ""); program.ByProgram = true;
        foreach (var p in new[] { null, Principal.AccessKey(""), Principal.Anonymous(""), Principal.ForScope(Scope.Admin, "bot", "", null, "1"), program, new Principal { Kind = PrincipalKind.User, Name = "hub", ViaHub = true } })
            Assert.True(PersonOnly.WhyNot(p) is { } no && no.Contains("Only a person can") && no.Contains("Sign in with your own user name") && no.Contains("OpenVP computer"), "refused with what to do: " + p?.Kind);
        Assert.True(PersonOnly.WhyNot(Principal.AccessKey(""))!.Contains("The access key doesn't say who you are"), "and why the key isn't enough");
    }

    [Test]
    public static void The_access_key_decides_nothing_that_takes_a_person()
    {
        using var s = new OpsTestServer();
        Program(s.P, 1, "Room_v1", 3); Project(s.Dir, 1, 3);
        using var phone = new SecClient(s); var qr = Qr(s); using var boss = User(s, "boss", "admin");
        using var cookie = new SecClient(s); Assert.Equal(200, cookie.Post("/api/login", new { key = s.Key }).Status, "signed in with the key");
        using var mixed = User(s, "mixed", "admin"); mixed.Bearer = s.Key;
        foreach (var c in new[] { new SecClient(s, s.Key), cookie, mixed })
        {
            void No(string path, object body, bool post = false)
            {
                var r = post ? c.Post(path, body) : c.Put(path, body);
                Assert.True(r.Status == 403 && r.Text.Contains("your own user name"), $"{path}: {r.Status} {r.Text}");
            }
            No("/api/slots/1/room-model/confirm", new { refs = new[] { "room/power" }, revision = 0 }, true);
            No("/api/slots/1/commissioning/sign", new { name = "x" }, true);
            foreach (var key in new[] { "internet", "actions", "liveHelp" }) No("/api/slots/1/help-page", new Dictionary<string, bool> { [key] = true });
            No("/api/slots/1/backup-panels/03", new { allowed = true });
            No("/api/slots/1/backup-panels/03/open", new { }, true);
            No("/api/power-cycle/allowed", new { allowed = new[] { "10.99.0.0/24" } });
            No("/api/slots/1/self-healing", new { mode = "off" });
            No("/api/slots/1/guide/shown", new { shown = true });
            No("/api/slots/1/care", new { title = "Wipe", helpPage = true }, true);
            No("/api/slots/1/known-issues", new { title = "Lamp", helpPage = true }, true);
            No("/api/meetings/settings", new { organizers = true });
        }
        Assert.Equal(200, boss.Put("/api/slots/1/help-page", new { internet = true, actions = true, liveHelp = true }).Status, "a person can");
        var code = phone.Post(qr + "/support/ask", new { minutes = 15 }).Json.GetProperty("code").ToString();
        Assert.Equal(403, s.Post("/api/slots/1/live-help", new { code }).Status, "the key isn't let in as live help");
        Assert.Equal(200, boss.Post("/api/slots/1/live-help", new { code }).Status, "a person is");
        var made = s.Post("/api/slots/1/known-issues", new { title = "Lamp" });
        Assert.True(made.Status == 200 && !made.Json.GetProperty("helpPage").GetBoolean(), "with the key an issue is only for the people who look after the room");
    }

    [Test]
    public static void Somebody_at_this_computer_is_a_person_without_the_key()
    {
        using var s = new OpsTestServer(localRequiresKey: false);
        Qr(s);
        using var here = new SecClient(s);
        Assert.Equal(200, here.Put("/api/slots/1/help-page", new { internet = true }).Status, "no sign-in needed here");
        here.Post("/api/login", new { key = s.Key });
        var no = here.Put("/api/slots/1/help-page", new { actions = true });
        Assert.True(no.Status == 403 && no.Text.Contains("sign out of the access key"), "with the key it says how: " + no.Text);
        here.Post("/api/logout");
        Assert.Equal(200, here.Put("/api/slots/1/help-page", new { actions = true }).Status, "and that works");
        Assert.Equal(403, s.Put("/api/slots/1/help-page", new { liveHelp = true }).Status, "a program that sends the key isn't a person");
    }

    [Test]
    public static void Only_a_person_switches_on_a_trigger_that_acts()
    {
        using var s = new OpsTestServer(); s.LoadSample(1);
        using var bot = Token(s, "programmer"); using var prog = User(s, "prog", "programmer");
        var script = bot.Post("/api/slots/1/scripts", new { source = """{"name":"S","live":{},"steps":[{"press":"toggle_press"}]}""" }).Json.GetProperty("script").GetProperty("id").ToString();
        object T(bool enabled) => new { name = "Acts", enabled, when = new { type = "alert" }, then = new[] { new { type = "script", scriptId = script } }, cooldownSeconds = 5 };
        Assert.True(bot.Post("/api/slots/1/triggers", T(true)) is { Status: 400 or 403 } no && no.Text.Contains("only a person"), "a token can't, over REST either");
        Assert.True(s.Post("/api/slots/1/triggers", T(true)).Status is 400 or 403, "nor the key");
        var off = bot.Post("/api/slots/1/triggers", T(false));
        Assert.True(off.Status == 200 && !off.Json.GetProperty("enabled").GetBoolean(), "it can prepare one: " + off.Text);
        var path = "/api/slots/1/triggers/" + off.Json.GetProperty("id");
        Assert.True(bot.Put(path, T(true)).Status is 400 or 403, "and not switch it on later");
        Assert.True(prog.Put(path, T(true)) is { Status: 200 } on && on.Json.GetProperty("enabled").GetBoolean(), "a person can");
        Assert.Equal(200, bot.Put(path, new { enabled = false }).Status, "switching off always works");
    }
}
