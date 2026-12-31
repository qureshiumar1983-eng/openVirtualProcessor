using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.RoomAccess;
using OpenVP.Core.Rooms;

namespace OpenVP.Tests;

/// <summary>A phone as the touch panel that is offline: when it is offered, what ends it, and on a real server who may allow it, open it and use its link.</summary>
public static class BackupPanelTests
{
    internal sealed class Rt(string name = "Room_v1") : IProgramRuntime
    {
        public string Kind => "fake";
        public string ProgramName => name;
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string signal, object value) => false;
    }

    /// <summary>A running program with these panels in the slot.</summary>
    internal static JoinDevice[] Program(Processor p, int slot, string name, params uint[] panels)
    {
        var s = p.Slot(slot);
        s.Load("fake", new Rt(name)); s.Start();
        return panels.Select(i => s.RegisterDevice(i, "TSW-1070", "Panel")).ToArray();
    }

    internal static void Project(string data, int slot, uint ipId)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) { using var e = z.CreateEntry("index.html").Open(); e.Write("<html><head></head><body>THE-PANEL</body></html>"u8); }
        ms.Position = 0;
        new Ch5Panels(data).Install(slot, ipId, ms, "room.ch5z");
    }

    private static readonly DeviceConnection Real = new("CIP", "10.0.0.5");

    [Test]
    public static void Offered_only_while_an_allowed_panel_is_really_gone_and_ended_when_it_is_back()
    {
        var dir = Paths.TempData();
        var now = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var p = new Processor(dir, 3);
        using var rooms = new RoomModels(p);
        var shares = new ShareStore(dir, () => now);
        var panel = Program(p, 1, "Room_v1", 3, 4)[0];
        var other = Program(p, 2, "Room_v2", 3)[0];
        var project = true;
        using var b = new BackupPanels(p, shares, rooms, (_, _) => project, () => now, timer: false);
        var ended = new List<string>(); b.Ended += (n, t) => ended.Add($"{n}: {t}");
        void Pass(double seconds) { now += TimeSpan.FromSeconds(seconds); b.Tick(); }

        b.Tick(); Pass(100);
        Assert.True(b.Offers(1).Count == 0 && b.List(1).Count == 2 && b.List(1).All(v => v.Rule == null), "nothing is allowed by itself");
        Assert.Equal(403, Assert.Throws<RoomAccessException>(() => b.Open(1, 3)).Status, "nor can it be opened");
        Assert.Throws<RoomAccessException>(() => b.Allow(1, 9, new()));
        foreach (var bad in new[] { 0, 4, 241 }) Assert.Throws<RoomAccessException>(() => b.Allow(1, 3, new() { Minutes = bad }));

        panel.AttachConnection(Real);
        b.Allow(1, 3, new() { Minutes = 10, By = "Sam" }); b.Tick(); Pass(100);
        Assert.True(b.Offers(1).Count == 0, "the panel is there");
        Assert.Throws<RoomAccessException>(() => b.Open(1, 3));
        panel.DetachConnection(Real); b.Tick(); Pass(29);
        Assert.True(b.Offers(1).Count == 0, "gone for a moment");
        Pass(2);
        Assert.True(b.Offers(1).Single() is { IpId: 3, Offered: true, Until: null } && b.Offers(2).Count == 0, "offered, in this room only");
        Assert.True(b.Offers(1, fromInternet: true).Count == 0 && Assert.Throws<RoomAccessException>(() => b.Open(1, 3, fromInternet: true)).Status == 403, "not to the internet");
        project = false; Assert.Throws<RoomAccessException>(() => b.Open(1, 3)); project = true;

        var (link, _, made) = b.Open(1, 3, source: "qr");
        Assert.True(made && link is { Slot: 1, IpId: 3, Internet: false, Purpose: ShareLink.BackupPanel } && link.ExpiresAt == now.AddMinutes(10), "one panel, ten minutes");
        Assert.True(!b.Open(1, 3).Made && b.Open(1, 3).Link.Token == link.Token, "a second phone gets the same link");
        Assert.True(!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains(link.Token)), "the link is never written down");
        var phone = new DeviceConnection("Web panel", "10.0.0.9"); phone.SetDetail(DeviceConnection.SharedLink, "x");
        panel.AttachConnection(phone); Pass(60);
        Assert.True(shares.IsActive(link.Id) && !b.List(1)[0].Connected, "the phone itself isn't the panel being back");
        panel.AttachConnection(Real); b.Tick(); Pass(3);
        Assert.True(shares.IsActive(link.Id), "back for a moment");
        Pass(3);
        Assert.True(!shares.IsActive(link.Id) && ended.Single().Contains("the touch panel is back"), "back: " + string.Join("; ", ended));
        Assert.True(shares.Undo(link.Id) == null, "and can't be brought back");

        panel.DetachConnection(Real); panel.DetachConnection(phone); b.Tick(); Pass(31);
        link = b.Open(1, 3).Link; Pass(599); Assert.True(shares.IsActive(link.Id), "almost"); Pass(2);
        Assert.True(!shares.IsActive(link.Id) && ended[^1].Contains("the time was up"), "time is up: " + ended[^1]);
        link = b.Open(1, 3).Link; b.EndFrom("another"); Assert.True(shares.IsActive(link.Id), "not that code's");
        shares.Revoke(link.Id); b.Tick(); Assert.True(ended[^1].Contains("revoked"), "revoked with the other links");
        link = b.Open(1, 3, source: "qr").Link; b.EndFrom("qr"); Assert.True(!shares.IsActive(link.Id), "the code was taken back");
        link = b.Open(1, 3).Link; Assert.True(b.End(1, 3) && !b.End(1, 3) && !shares.IsActive(link.Id), "ended by hand");
        link = b.Open(1, 3).Link; b.Allow(1, 3, new() { Minutes = 10, Internet = true }); Assert.True(!shares.IsActive(link.Id), "a change ends it");
        Assert.True(b.Offers(1, fromInternet: true).Count == 1 && b.Open(1, 3, true).Link.Internet, "opened to the internet by a person");
        p.Slot(1).Load("fake", new Rt("Another_room")); p.Slot(1).Start(); b.Tick();
        Assert.True(ended[^1].Contains("program was changed") && shares.Active().Count == 0, "another program: " + ended[^1]);
        _ = other;

        using (var again = new BackupPanels(p, shares, rooms, (_, _) => true, () => now, timer: false)) Assert.True(again.List(1).Single(v => v.IpId == 3).Rule is { Minutes: 10, Internet: true }, "kept");
        b.Allow(1, 3, null);
        File.WriteAllText(Path.Combine(dir, "security", "backup-panels.json"), "[{\"slot\":1,");
        using (var damaged = new BackupPanels(p, shares, rooms, (_, _) => true, () => now, timer: false)) Assert.True(damaged.LoadError != null && damaged.List(1).All(v => v.Rule == null), "a damaged file allows nothing");
    }

    // ------------------------------------------------------------------ a real server

    private const string At = "/api/slots/1/backup-panels";
    internal static int Free() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    internal static SecClient Token(OpsTestServer s, string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
    internal static SecClient User(OpsTestServer s, string name, string role, int[]? slots = null)
    {
        var made = s.Post("/api/users", new { name, password = "correct horse battery 1", role, slots });
        Assert.Equal(200, made.Status, "user: " + made.Text);
        var c = new SecClient(s);
        Assert.Equal(200, c.Login(name, "correct horse battery 1"), "signed in");
        return c;
    }
    internal static string Qr(OpsTestServer s, int slot = 1) => s.Post($"/api/slots/{slot}/help-page").Json.GetProperty("link").GetProperty("path").GetString()!;
    internal static JsonElement? Section(SecClient c, string page, string id)
    {
        var r = c.Get(page + "/now");
        foreach (var x in r.Json.GetProperty("sections").EnumerateArray()) if (x.GetProperty("id").GetString() == id) return x.GetProperty("data");
        return null;
    }
    internal static ClientWebSocket Socket(string url, params (string, string)[] headers)
    {
        var ws = new ClientWebSocket();
        foreach (var (k, v) in headers) ws.Options.SetRequestHeader(k, v);
        ws.ConnectAsync(new Uri(url.Replace("http://", "ws://")), CancellationToken.None).GetAwaiter().GetResult();
        return ws;
    }
    internal static void Send(ClientWebSocket ws, string json) => ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None).GetAwaiter().GetResult();

    [Test]
    public static void A_phone_becomes_the_panel_and_stops_when_it_is_back_without_leaving_a_button_pressed()
    {
        var port = Free();
        using var s = new OpsTestServer(more: ["--OpenVP:BackupPanelAfterSeconds=0", $"--OpenVP:TunnelPort={port}"]);
        var panel = Program(s.P, 1, "Room_v1", 3)[0];
        Program(s.P, 2, "Room_v2", 3);
        Project(s.Dir, 1, 3);
        using var phone = new SecClient(s);
        var qr = Qr(s);
        Thread.Sleep(1500);
        Assert.True(Section(phone, qr, "panel") == null && phone.Post(qr + "/panel/open", new { panel = "03" }).Status == 403, "off by default");

        // Who may allow it.
        using (var tech = User(s, "tech", "technician")) Assert.Equal(403, tech.Put(At + "/03", new { allowed = true }).Status, "a technician can't");
        using (var token = Token(s, "admin")) Assert.Equal(403, token.Put(At + "/03", new { allowed = true }).Status, "a token can't");
        using (var wrong = User(s, "wrong", "programmer", [2])) foreach (var m in new[] { HttpMethod.Get, HttpMethod.Put }) Assert.Equal(403, wrong.Call(m, m == HttpMethod.Get ? At : At + "/03", m == HttpMethod.Get ? null : new { allowed = true }).Status, "another room's programmer can't");
        foreach (var (path, body, want) in new (string, object, int)[] { ("/zz", new { allowed = true }, 400), ("/09", new { allowed = true }, 404), ("/03", new { allowed = "yes" }, 400), ("/03", new { allowed = true, minutes = 1000 }, 400), ("/03", new { allowed = true, minutes = "x" }, 400) })
            Assert.Equal(want, s.Person.Put(At + path, body).Status, path + JsonSerializer.Serialize(body));
        using var prog = User(s, "prog", "programmer");
        Assert.Equal(200, prog.Put(At + "/03", new { allowed = true, minutes = 30 }).Status, "a programmer can");
        using (var token = Token(s, "programmer")) Assert.True(token.Put(At + "/03", new { internet = true }).Status == 403 && token.Put(At + "/03", new { minutes = 200 }).Status == 403, "nor make it more");

        Assert.Eventually(() => { Thread.Sleep(300); return Section(phone, qr, "panel") != null; }, "offered", 8000);
        var opened = phone.Post(qr + "/panel/open", new { panel = "03" });
        Assert.Equal(200, opened.Status, "opened: " + opened.Text);
        var path1 = opened.Json.GetProperty("path").GetString()!;
        Assert.True(phone.Get(path1 + "/app/").Text.Contains("THE-PANEL"), "the panel's own project");
        // Not from the internet: neither the link nor an offer, although the room's page is.
        s.Person.Put("/api/slots/1/help-page", new { internet = true });
        using (var outside = new SecClient(s, url: $"http://127.0.0.1:{port}"))
        {
            foreach (var x in new[] { "", "/app/", "/status", "/openvp-crcomlib.js" }) Assert.Equal(410, outside.Get(path1 + x).Status, "not through the tunnel: " + x);
            Assert.True(Section(outside, qr, "panel") == null && outside.Post(qr + "/panel/open", new { panel = "03" }).Status == 403, "nor offered there");
            Assert.True(outside.Get(qr + "/now").Status == 200, "the page itself is");
        }
        // The console lists it without its address, and only for its room.
        var list = s.Get("/api/shares");
        Assert.True(list.Text.Contains("backup-panel") && !list.Text.Contains(path1[3..]), "listed: " + list.Text);
        using (var wrong = User(s, "wrong2", "technician", [2]))
        {
            Assert.Equal(0, wrong.Get("/api/shares").Json.GetArrayLength(), "another room's");
            Assert.Equal(404, wrong.Delete("/api/shares/" + list.Json[0].GetProperty("id").GetString()).Status, "can't revoke it");
            Assert.Equal(403, wrong.Post("/api/shares", new { slot = 1, ipId = "03" }).Status, "nor make one there");
        }

        var held = new JoinKey(SigKind.Digital, 21);
        using var ws = Socket(s.Url + path1 + "/ws");
        Send(ws, "{\"t\":\"b\",\"j\":21,\"v\":true}");
        Assert.Eventually(() => panel.GetInput(held) is true, "a press on the phone reaches the program");
        var real = new DeviceConnection("CIP", "10.0.0.5"); panel.AttachConnection(real);
        Assert.Eventually(() => phone.Get(path1 + "/status").Status == 410, "ended when the panel is back", 12000);
        Assert.Eventually(() => panel.GetInput(held) is false && panel.ConnectionCount == 1, "the phone is gone and its button let go", 8000);
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("share.backup.allow") && feed.Contains("share.backup.open") && feed.Contains("the touch panel is back") && !feed.Contains(path1[3..]), "all in the feed, without the secret");

        // Signed in, from the Room status page.
        panel.DetachConnection(real);
        using var viewer = User(s, "viewer", "viewer"); using var tech2 = User(s, "tech2", "technician");
        JsonElement Offer(SecClient c) => c.Get("/api/status/rooms").Json.GetProperty("rooms").EnumerateArray().First(r => r.GetProperty("slot").GetInt32() == 1).GetProperty("backupPanels");
        Assert.Eventually(() => { Thread.Sleep(200); return Offer(tech2).ValueKind == JsonValueKind.Array; }, "on the status page", 8000);
        Assert.True(Offer(viewer).ValueKind == JsonValueKind.Null && viewer.Post(At + "/03/open").Status == 403, "not for somebody who may only look");
        s.Post("/api/slots/1/lock", new { reason = "Umar's event" });
        Assert.Equal(423, tech2.Post(At + "/03/open").Status, "locked");
        var no = phone.Post(qr + "/panel/open", new { panel = "03" });
        Assert.True(no.Status == 423 && !no.Text.Contains("Umar"), "nor with the code: " + no.Text);
        s.Delete("/api/slots/1/lock");
        using (var token = Token(s, "operator")) Assert.Equal(403, token.Post(At + "/03/open").Status, "a token can't");

        var path2 = phone.Post(qr + "/panel/open", new { panel = "03" }).Json.GetProperty("path").GetString()!;
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        var said = string.Concat(c.CallToolAsync("get_room_health", new Dictionary<string, object?> { ["plain"] = true }).GetAwaiter().GetResult().Content.OfType<TextContentBlock>().Select(t => t.Text));
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(said.Contains("backupPanels") && said.Contains("\"ipId\":\"03\"") && !said.Contains(path2[3..]), "an assistant sees that, not the address: " + said);
        Qr(s);
        Assert.Eventually(() => phone.Get(path2 + "/status").Status == 410, "a new code on the wall ends what the old one opened");
        Assert.Equal(200, prog.Put(At + "/03", new { allowed = false }).Status, "taken back");
        Assert.Equal(403, tech2.Post(At + "/03/open").Status, "and over");
    }
}
