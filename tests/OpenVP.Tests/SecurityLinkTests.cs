using static OpenVP.Tests.BackupPanelTests;

namespace OpenVP.Tests;

/// <summary>A link into a room's panels ends with what it was given for: the helper's right to see the room, or the room's QR code.</summary>
public static class SecurityLinkTests
{
    [Test]
    public static void Live_help_ends_when_the_helper_may_no_longer_see_rooms()
    {
        using var s = new OpsTestServer();
        Program(s.P, 1, "Room_v1", 3); Project(s.Dir, 1, 3);
        using var phone = new SecClient(s); var qr = Qr(s); using var boss = User(s, "boss", "admin"); using var viewer = User(s, "viewer", "viewer");
        Assert.Equal(200, boss.Put("/api/slots/1/help-page", new { liveHelp = true }).Status, "allowed");
        var code = phone.Post(qr + "/support/ask", new { minutes = 60 }).Json.GetProperty("code").ToString();
        var link = viewer.Post("/api/slots/1/live-help", new { code }).Json.GetProperty("panels")[0].GetProperty("path").GetString()!;
        Assert.True(viewer.Get(link + "/app/").Text.Contains("THE-PANEL"), "in the panel");
        var id = s.Get("/api/users").Json.EnumerateArray().First(x => x.GetProperty("name").ToString() == "viewer").GetProperty("id").GetString();
        Assert.Equal(200, s.Put("/api/users/" + id, new { role = "technician" }).Status, "another role that sees rooms");
        Thread.Sleep(2500);
        Assert.True(viewer.Get(link + "/app/").Text.Contains("THE-PANEL"), "changes nothing");
        Assert.Equal(200, s.Put("/api/users/" + id, new { role = "client" }).Status, "now a client: may only see how rooms are");
        Assert.Eventually(() => !viewer.Get(link + "/app/").Text.Contains("THE-PANEL"), "out of the panel", 8000);
    }

    [Test]
    public static void A_backup_panel_ends_with_the_QR_code_also_when_staff_opened_it_first()
    {
        using var s = new OpsTestServer(more: ["--OpenVP:BackupPanelAfterSeconds=0"]);
        Program(s.P, 1, "Room_v1", 3); Project(s.Dir, 1, 3);
        using var phone = new SecClient(s); var qr = Qr(s); using var prog = User(s, "prog", "programmer");
        Assert.Equal(200, prog.Put("/api/slots/1/backup-panels/03", new { allowed = true, minutes = 60 }).Status, "allowed");
        Assert.Eventually(() => { Thread.Sleep(300); return prog.Post("/api/slots/1/backup-panels/03/open").Status == 200; }, "staff opened it first", 8000);
        var path = phone.Post(qr + "/panel/open", new { panel = "03" }).Json.GetProperty("path").ToString();
        Assert.True(phone.Get(path + "/app/").Text.Contains("THE-PANEL"), "the stranger has the panel");
        Assert.Equal(200, s.Delete("/api/slots/1/help-page").Status, "the QR code is taken back");
        Assert.True(!phone.Get(path + "/app/").Text.Contains("THE-PANEL"), "and with it the panel");
        Assert.Equal(200, prog.Post("/api/slots/1/backup-panels/03/open").Status, "staff can open it again");
    }
}
