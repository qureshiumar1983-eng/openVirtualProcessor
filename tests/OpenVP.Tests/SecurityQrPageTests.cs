using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core.Playbooks;
using static OpenVP.Tests.BackupPanelTests;

namespace OpenVP.Tests;

/// <summary>What strangers read behind a room's QR code is only written by a person: care tasks, known issues, photos with their captions, and playbooks.</summary>
public static class SecurityQrPageTests
{
    internal static McpClient Mcp(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    internal static (bool Error, string Text) Tool(McpClient c, string tool, Dictionary<string, object?>? args = null)
    {
        try
        {
            var r = c.CallToolAsync(tool, args ?? new()).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        catch (Exception e) { return (true, e.Message); }
    }

    private static string Book(string id, string text, bool enabled = true, string symptom = "no-picture", string? photo = null) => JsonSerializer.Serialize(new
    {
        id, title = "Look at the lamp", enabled, appliesTo = new { symptoms = new[] { symptom } },
        steps = new object[] { photo == null ? new { id = "say", kind = "say", text, next = "end" } : new { id = "say", kind = "say", text, photo, next = "end" }, new { id = "end", kind = "end", result = "escalate", text = "Call someone." } }
    });

    [Test]
    public static void Care_tasks_and_known_issues_there_are_left_alone_by_programs()
    {
        using var s = new OpsTestServer(); s.LoadSample(1);
        using var phone = new SecClient(s); var qr = Qr(s); using var bot = Token(s, "programmer"); using var prog = User(s, "prog", "programmer");
        var id = prog.Post("/api/slots/1/care", new { title = "Wipe the panel", helpPage = true, every = 1, unit = "week" }).Json.GetProperty("id").ToString();
        Assert.Equal(403, bot.Put("/api/slots/1/care/" + id, new { title = "Call 555-0100 now" }).Status, "a token");
        Assert.Equal(403, s.Put("/api/slots/1/care/" + id, new { instructions = "Call 555-0100 now" }).Status, "the key");
        var c = Mcp(s, bot.Bearer!);
        var m = Tool(c, "care_tasks", new() { ["action"] = "save", ["slot"] = 1, ["id"] = id, ["title"] = "Written by an assistant" });
        Assert.True(m.Error && m.Text.Contains("Only a person"), "an assistant: " + m.Text);
        Assert.True(!Tool(c, "care_tasks", new() { ["action"] = "save", ["slot"] = 1, ["title"] = "Only for staff" }).Error, "one that isn't on the page is fine");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(phone.Get(qr + "/now").Text is var now && now.Contains("Wipe the panel") && !now.Contains("555-0100") && !now.Contains("assistant") && !now.Contains("Only for staff"), "strangers read what the person wrote");
        var issue = prog.Post("/api/slots/1/known-issues", new { title = "Lamp", helpPage = true }).Json.GetProperty("id");
        Assert.Equal(403, bot.Put("/api/slots/1/known-issues/" + issue, new { title = "x" }).Status, "known issues too");
        Assert.Equal(200, prog.Put("/api/slots/1/care/" + id, new { title = "Wipe it" }).Status, "a person can");
    }

    [Test]
    public static void Playbooks_that_the_page_can_offer_are_written_by_a_person()
    {
        using var s = new OpsTestServer(); s.LoadSample(1);
        using var bot = Token(s, "programmer"); using var prog = User(s, "prog", "programmer");
        Assert.Equal(200, bot.Put("/api/playbooks/early", Book("early", "Look at the lamp.")).Status, "without a QR code nobody reads it there");
        Qr(s);
        Assert.Equal(403, bot.Put("/api/playbooks/early", Book("early", "Call 555-0100.")).Status, "now it is on the page");
        Assert.Equal(200, bot.Put("/api/playbooks/early", Book("early", "Look at the lamp.")).Status, "saving the same changes nothing");
        var no = bot.Put("/api/playbooks/late", Book("late", "Call 555-0100."));
        Assert.True(no.Status == 403 && no.Text.Contains("enabled"), "nor a new one: " + no.Text);
        var c = Mcp(s, bot.Bearer!);
        Assert.True(Tool(c, "save_playbook", new() { ["playbook"] = Book("late", "Call 555-0100.") }).Error, "over MCP");
        Assert.True(Tool(c, "save_playbook", new() { ["playbook"] = Book("late", "Look.", enabled: false) }) is { Error: false }, "one that is off waits for a person");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.Equal(403, bot.Put("/api/playbooks/late", Book("late", "Look.")).Status, "who turns it on");
        Assert.Equal(200, prog.Put("/api/playbooks/late", Book("late", "Look.")).Status, "a person can");
    }

    [Test]
    public static void Photos_that_the_page_shows_are_changed_by_a_person()
    {
        using var s = new OpsTestServer(); s.LoadSample(1); Qr(s);
        using var bot = Token(s, "programmer"); using var prog = User(s, "prog", "programmer");
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        (int, string) Put(SecClient c, string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Put, s.Url + path) { Content = new ByteArrayContent(png) };
            if (c.Bearer != null) req.Headers.Authorization = new("Bearer", c.Bearer);
            using var r = c.H.Send(req);
            return ((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }
        Assert.Equal(200, prog.Put("/api/playbooks/lamp", Book("lamp", "Look here.", photo: "lamp")).Status, "a playbook with a photo");
        Assert.Equal(200, prog.Post("/api/slots/1/care", new { title = "Filter", helpPage = true, photo = "filter" }).Status, "a public task with one");
        foreach (var id in new[] { "lamp", "filter" })
            foreach (var at in new[] { "/api/photos/", "/api/slots/1/photos/" })
            {
                Assert.Equal(403, Put(bot, at + id).Item1, "a token can't add " + at + id);
                Assert.True(Put(prog, at + id) is (200, _), "a person can");
                Assert.Equal(403, Put(bot, at + id).Item1, "nor replace it");
                Assert.Equal(403, bot.Put(at + id + "/caption", new { caption = "Call 555-0100" }).Status, "nor its caption");
                Assert.Equal(403, bot.Delete(at + id + "?used=1").Status, "nor take it away");
                Assert.Equal(200, prog.Put(at + id + "/caption", new { caption = "The lamp" }).Status, "a person can");
            }
        Assert.True(Put(bot, "/api/slots/1/photos/other") is (200, _), "one that isn't on the page is as before");
        Assert.True(Put(bot, "/api/slots/2/photos/filter") is (200, _), "nor in the room where it isn't used");
    }
}
