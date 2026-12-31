using System.Net;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Integrations;
using OpenVP.Core.RoomAccess;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using static OpenVP.Tests.BackupPanelTests;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>Live help: only the room can consent, only a person with its code gets in, only to that room's panels, only for that long.</summary>
public static class LiveHelpTests
{
    private static Principal Person(string name, Role role = Role.Viewer, int[]? slots = null) => Principal.ForRole(role, name, "10.0.0.7", slots, "id-" + name);
    private static string Wrong(string code) => code == "000000" ? "000001" : "000000";

    [Test]
    public static void Needs_the_rooms_code_and_ends_by_itself_from_the_room_and_with_everything_it_rests_on()
    {
        var dir = Paths.TempData();
        var now = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var p = new Processor(dir, 3);
        using var rooms = new RoomModels(p);
        var shares = new ShareStore(dir, () => now);
        var links = new RoomHelpLinks(new SecretStore(dir), 3, () => now);
        var locks = new SlotLocks(dir, () => now);
        Program(p, 1, "Room_v1", 3, 4); Program(p, 2, "Room_v2", 3); p.Slot(1).RegisterDevice(0x20, "DM-NVX-350", "Not a panel");
        var may = true;
        using var h = new LiveHelp(p, shares, rooms, links, locks, (_, _) => may, () => now, timer: false);
        var ended = new List<string>(); h.Ended += (n, t) => ended.Add($"{n}: {t}");
        void Pass(double minutes) { now += TimeSpan.FromMinutes(minutes); h.Tick(); }
        int No(Action a) => Assert.Throws<RoomAccessException>(a).Status;
        var qr = links.Create(1, "Sam").Id;
        var sam = Person("Sam");

        Assert.Equal(403, No(() => h.Ask(1, qr, 30)), "off until it is turned on");
        links.Change(1, liveHelp: true); links.Create(2, "Sam"); links.Change(2, liveHelp: true);
        Assert.Equal(403, No(() => h.Ask(1, "another", 30)), "not with another code");
        foreach (var m in new[] { 0, -5, 31, 1440 }) Assert.Equal(400, No(() => h.Ask(1, qr, m)), "not on the list");
        Assert.Equal(404, No(() => h.Claim(1, "000000", sam)), "nobody asked");

        var (asked, code) = h.Ask(1, qr, 30);
        Assert.True(!asked.Active && code.Length == 6 && code.All(char.IsAsciiDigit) && shares.Active().Count == 0, "a request opens nothing");
        Assert.Equal(409, No(() => h.Ask(1, qr, 30)), "one at a time");
        Assert.True(h.List(Person("Kim", slots: [2])).Count == 0 && h.List(sam).Single().Slot == 1, "seen by who may see the room");
        foreach (var who in new[] { Principal.ForScope(Scope.Admin, "CI", "1", null, "t"), Principal.Anonymous("1"), new Principal { Kind = PrincipalKind.User, Name = "Hub", ViaHub = true, Perms = new HashSet<Perm>(Permissions.ForRole(Role.Admin)) }, Person("Kim", Role.Admin, [2]) })
            Assert.Equal(403, No(() => h.Claim(1, code, who)), "not for " + who.Display);
        locks.Lock(1, Person("Boss", Role.Technician), "event", null);
        Assert.Equal(423, No(() => h.Claim(1, code, sam)), "locked"); locks.Unlock(1, Person("Boss", Role.Technician));
        for (var i = 0; i < 4; i++) Assert.Equal(400, No(() => h.Claim(1, i == 0 ? "" : Wrong(code), sam)), "wrong");
        Assert.True(h.Get(1) != null && ended.Count == 0, "still waiting");
        Assert.Equal(400, No(() => h.Claim(1, Wrong(code), sam)), "wrong for the fifth time");
        Assert.True(h.Get(1) == null && ended.Single().Contains("wrong code") && No(() => h.Claim(1, code, sam)) == 404, "the right one is worth nothing now");

        (_, code) = h.Ask(1, qr, 30); Pass(11);
        Assert.True(ended[^1].Contains("nobody typed") && No(() => h.Claim(1, code, sam)) == 404, "a request doesn't wait for ever");

        (_, code) = h.Ask(1, qr, 30); now += TimeSpan.FromMinutes(5);
        var v = h.Claim(1, $" {code[..3]}-{code[3..]} ", sam);
        Assert.True(v is { Active: true, Mine: true, By: "Sam", Panels.Count: 2 } && v.Until == now.AddMinutes(30), "in, for 30 minutes from now");
        Assert.True(shares.Active() is { Count: 2 } all && all.All(l => l is { Slot: 1, Internet: false, Purpose: ShareLink.LiveHelp, Owner: "user:Sam" }) && all.Select(l => l.IpId).Order().SequenceEqual([3u, 4u]), "this room's panels, for Sam alone, not from the internet");
        Assert.True(h.List(Person("Kim")).Single() is { Mine: false, By: "Sam", Panels.Count: 0 }, "others see who, not the links");
        Assert.Equal(409, No(() => h.Claim(1, code, Person("Kim"))), "the code works once");
        Assert.True(!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f) is var t && (t.Contains(v.Panels[0].Path[3..]) || t.Contains(code))), "nothing is written down");
        Pass(29); Assert.Equal(2, shares.Active().Count, "still in"); Pass(1.1);
        Assert.True(shares.Active().Count == 0 && h.Get(1) == null && ended[^1].Contains("the time was up"), "time is up");

        void In() { (_, var c) = h.Ask(1, links.Get(1)!.Id, 15); h.Claim(1, c, sam); Assert.Equal(2, shares.Active().Count, "in again"); }
        void Out(string why) => Assert.True(shares.Active().Count == 0 && h.Get(1) == null && ended[^1].Contains(why), $"{why}: {ended[^1]}");
        In(); Assert.True(h.EndFromRoom(1)?.By == "Sam" && h.EndFromRoom(1) == null && shares.Active().Count == 0, "from the room, at once");
        In(); Assert.Equal(403, No(() => h.EndBy(1, Person("Kim"))), "not by any viewer"); Assert.Equal(404, No(() => h.EndBy(1, Person("Kim", Role.Admin, [2]))), "nor from another room");
        h.EndBy(1, sam); Assert.True(shares.Active().Count == 0, "by Sam");
        In(); h.EndBy(1, Person("Tech", Role.Technician)); Assert.True(shares.Active().Count == 0, "by who may revoke links");
        In(); foreach (var l in shares.Active()) shares.Revoke(l.Id); h.Tick(); Out("revoked");
        In(); may = false; h.Tick(); Out("may no longer see"); may = true;
        In(); links.Change(1, liveHelp: false); h.Tick(); Out("turned off"); links.Change(1, liveHelp: true);
        In(); links.Create(1, "Sam"); Out("new QR code");
        In(); p.Slot(1).Load("fake", new Rt("Another_room")); h.Tick(); Out("program was changed");
        _ = p.Slot(1).RegisterDevice(3, "TSW-1070", "Panel"); _ = p.Slot(1).RegisterDevice(4, "TSW-1070", "Panel"); In(); h.Dispose(); Assert.True(shares.Active().Count == 0 && ended[^1].Contains("stopped"), "OpenVP stops");
    }

    // ------------------------------------------------------------------ a real server

    private static string Str(JsonElement j, string key) => j.GetProperty(key).GetString()!;

    [Test]
    public static void The_room_lets_a_person_in_to_its_panels_and_can_throw_them_out_at_once()
    {
        var port = Free();
        using var s = new OpsTestServer(more: [$"--OpenVP:TunnelPort={port}"]);
        var panel = Program(s.P, 1, "Room_v1", 3)[0]; Program(s.P, 2, "Room_v2", 3);
        panel.AttachConnection(new DeviceConnection("CIP", "10.0.0.5"));
        Project(s.Dir, 1, 3);
        using var phone = new SecClient(s); using var viewer = User(s, "viewer", "viewer"); using var other = User(s, "other", "admin", [2]); using var tech = User(s, "tech", "technician");
        var qr = Qr(s);
        Assert.True(Section(phone, qr, "support") == null && phone.Post(qr + "/support/ask", new { minutes = 30 }).Status == 403, "off by default");
        using (var token = Token(s, "admin")) Assert.Equal(403, token.Put("/api/slots/1/help-page", new { liveHelp = true }).Status, "a token can't turn it on");
        Assert.True(s.Person.Put("/api/slots/1/help-page", new { liveHelp = true, internet = true }).Json.GetProperty("link").GetProperty("liveHelp").GetBoolean(), "a person can");

        using var outside = new SecClient(s, url: $"http://127.0.0.1:{port}");
        Assert.True(outside.Get(qr + "/now").Status == 200 && Section(outside, qr, "support") == null && outside.Post(qr + "/support/ask", new { minutes = 30 }).Status == 403, "nobody consents from the internet");
        Assert.Equal(400, phone.Post(qr + "/support/ask", new { minutes = "30" }).Status, "rubbish"); Assert.Equal(400, phone.Post(qr + "/support/ask", new { minutes = 600 }).Status, "too long");
        var ask = phone.Post(qr + "/support/ask");
        Assert.Equal(200, ask.Status, "asked: " + ask.Text);
        var code = Str(ask.Json, "code");
        Assert.Equal(30, ask.Json.GetProperty("minutes").GetInt32(), "30 minutes by itself");
        Assert.True(phone.Get(qr + "/now").Text is var page && page.Contains("waiting") && !page.Contains(code), "the code is only on the phone that asked");

        var seen = viewer.Get("/api/live-help");
        Assert.True(seen.Json.GetProperty("rooms").GetArrayLength() == 1 && !seen.Text.Contains(code), "support sees a request, without the code: " + seen.Text);
        Assert.True(other.Get("/api/live-help").Json.GetProperty("rooms").GetArrayLength() == 0 && other.Post("/api/slots/1/live-help", new { code }).Status == 403 && other.Delete("/api/slots/1/live-help").Status == 403, "another room's admin sees and gets nothing");
        using (var none = new SecClient(s)) Assert.True(none.Get("/api/live-help").Status == 401 && none.Post("/api/slots/1/live-help", new { code }).Status == 401, "nobody without signing in");
        using (var token = Token(s, "admin")) Assert.Equal(403, token.Post("/api/slots/1/live-help", new { code }).Status, "nor a token");
        foreach (var bad in new object[] { new { }, new { code = 5 }, new { code = Wrong(code) } }) Assert.Equal(400, viewer.Post("/api/slots/1/live-help", bad).Status, "wrong");

        var got = viewer.Post("/api/slots/1/live-help", new { code });
        Assert.Equal(200, got.Status, "in: " + got.Text);
        var link = Str(got.Json.GetProperty("panels")[0], "path");
        Assert.True(viewer.Get(link + "/app/").Text.Contains("THE-PANEL"), "sees the panel");
        // The link is for the viewer alone, and their other rights are what they were.
        using (var none = new SecClient(s)) foreach (var x in new[] { "", "/app/", "/status" }) Assert.Equal(410, none.Get(link + x).Status, "nobody else: " + x);
        Assert.Equal(410, tech.Get(link).Status, "nor another account"); Assert.Equal(410, outside.Get(link).Status, "nor through the tunnel");
        Assert.True(viewer.Post("/api/slots/1/stop").Status == 403 && viewer.Get("/api/shares").Status == 403 && viewer.Post("/api/shares", new { slot = 1, ipId = "03" }).Status == 403, "a viewer still");
        Assert.True(tech.Get("/api/live-help").Text is var t1 && t1.Contains("viewer") && !t1.Contains(link[3..]) && !tech.Get("/api/shares").Text.Contains(link[3..]), "others see who is in, not the link");
        var state = Section(phone, qr, "support")!.Value;
        Assert.True(Str(state, "state") == "active" && !state.GetRawText().Contains("viewer"), "the room's page says so, without a name: " + state.GetRawText());

        var cookies = string.Join("; ", viewer.Jar.GetCookies(new Uri(s.Url)).Select(c => $"{c.Name}={c.Value}"));
        Assert.Throws<System.Net.WebSockets.WebSocketException>(() => Socket(s.Url + link + "/ws"));
        using var ws = Socket(s.Url + link + "/ws", ("Cookie", cookies));
        Send(ws, "{\"t\":\"b\",\"j\":21,\"v\":true}");
        var held = new JoinKey(SigKind.Digital, 21);
        Assert.Eventually(() => panel.GetInput(held) is true, "controls it");

        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        var said = string.Concat(c.CallToolAsync("get_room_health", new Dictionary<string, object?> { ["plain"] = true }).GetAwaiter().GetResult().Content.OfType<TextContentBlock>().Select(b => b.Text));
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(said.Contains("liveHelp") && said.Contains("active") && !said.Contains(link[3..]) && !said.Contains(code), "an assistant sees that it is on, no more: " + said);

        Assert.Equal(200, phone.Post(qr + "/support/end").Status, "the room ends it");
        Assert.Equal(410, viewer.Get(link).Status, "the link is dead");
        Assert.Eventually(() => panel.GetInput(held) is false && panel.ConnectionCount == 1, "the connection is cut and the button let go", 3000);
        Assert.Equal("off", Str(Section(phone, qr, "support")!.Value, "state"), "and the banner is gone");
        var feed = s.Get("/api/activity").Text;
        foreach (var x in new[] { "share.help.ask", "share.help.refused", "share.help.start", "share.open", "share.help.end" }) Assert.True(feed.Contains(x), x + " is in the feed");
        Assert.True(!feed.Contains(link[3..]) && !feed.Contains(code) && !s.Get("/api/audit").Text.Contains(code), "without the secrets");

        // An account that is switched off while it helps.
        code = Str(phone.Post(qr + "/support/ask", new { minutes = 15 }).Json, "code");
        link = Str(viewer.Post("/api/slots/1/live-help", new { code }).Json.GetProperty("panels")[0], "path");
        var id = s.Get("/api/users").Json.EnumerateArray().First(u => Str(u, "name") == "viewer").GetProperty("id").GetString();
        Assert.Equal(200, s.Put("/api/users/" + id, new { disabled = true }).Status, "disabled");
        Assert.Eventually(() => Str(Section(phone, qr, "support")!.Value, "state") == "off", "its access ends too", 5000);
    }
}
