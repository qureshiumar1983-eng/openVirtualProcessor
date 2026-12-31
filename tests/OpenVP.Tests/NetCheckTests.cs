using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Reach;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Swaps;
using OpenVP.Core.Troubleshooting;
using OpenVP.Panels;
using PingResult = OpenVP.Core.Reach.PingResult;

namespace OpenVP.Tests;

/// <summary>"AV or IT?": the verdict rules, which addresses may be checked and how often, and the REST, MCP and troubleshooter sides.</summary>
public static class NetCheckTests
{
    private const string Disp = "10.0.0.5:23";
    private static readonly LocalNetwork Here = new(IPAddress.Parse("10.0.0.2"), 24, IPAddress.Parse("10.0.0.1"));

    // ------------------------------------------------------------------ the rules

    private static NetFacts Facts(PingResult ping = PingResult.NoReply, TcpResult tcp = TcpResult.TimedOut, string ip = "10.0.0.5", string? host = null, LookupResult? lookup = null, bool silent = true, double? heard = null, bool none = false, int up = 0, int down = 0, int unknown = 0) =>
        new("tcp", host ?? ip, 23, lookup is LookupResult.NotFound or LookupResult.NoService ? null : IPAddress.Parse(ip), lookup, ping, 1.5, tcp, silent, heard, false, none ? [] : [Here], null, false,
            [.. Enumerable.Range(0, up).Select(i => new NetPeer("U" + i, "10.0.0.6" + i, PeerState.Up, "up.")), .. Enumerable.Range(0, down).Select(i => new NetPeer("D" + i, "10.0.0.7" + i, PeerState.Down, "down.")), .. Enumerable.Range(0, unknown).Select(i => new NetPeer("X" + i, "10.0.0.8" + i, PeerState.Unknown, "?"))]);

    [Test]
    public static void The_verdict_is_careful()
    {
        const string Far = "10.0.9.5";
        foreach (var (what, f, v) in new (string, NetFacts, NetVerdict)[]
        {
            ("heard just now", Facts(silent: false, heard: 5), NetVerdict.Fine), ("open, and nobody complains", Facts(tcp: TcpResult.Open, silent: false), NetVerdict.Fine),
            ("open, but silent", Facts(tcp: TcpResult.Open), NetVerdict.LikelyDevice), ("refused", Facts(tcp: TcpResult.Refused), NetVerdict.LikelyDevice),
            ("ping but no port, same network", Facts(PingResult.Reply), NetVerdict.LikelyDevice), ("ping but no port, through a router: a firewall?", Facts(PingResult.Reply, ip: Far), NetVerdict.Unclear),
            ("no network here", Facts(none: true, up: 1), NetVerdict.LikelyNetwork), ("no route", Facts(tcp: TcpResult.NoRoute), NetVerdict.LikelyNetwork), ("no route, by ping", Facts(PingResult.NoRoute, TcpResult.NotTried), NetVerdict.LikelyNetwork),
            ("a router says nobody has it", Facts(PingResult.Unreachable, TcpResult.HostUnreachable, Far), NetVerdict.Unclear),
            ("no name service", Facts(host: "display.lan", lookup: LookupResult.NoService), NetVerdict.LikelyNetwork), ("an unknown name", Facts(host: "display.lan", lookup: LookupResult.NotFound), NetVerdict.Unclear),
            ("only this one", Facts(up: 1, unknown: 2), NetVerdict.LikelyDevice), ("this and one more", Facts(down: 1), NetVerdict.Unclear), ("all of them", Facts(down: 2, unknown: 1), NetVerdict.LikelyNetwork),
            ("some", Facts(up: 2, down: 2), NetVerdict.Unclear), ("nothing to compare with", Facts(unknown: 3), NetVerdict.Unclear)
        })
        {
            var j = NetJudge.Judge(f);
            Assert.Equal(v, j.Verdict, what);
            Assert.True(!j.Text.Contains("10.0") && !j.Advice.Contains("10.0") && !j.Text.Contains("display.lan"), "no addresses in what everyone reads: " + j.Text);
        }
        var it = Facts(down: 2, ip: Far) is var x ? NetJudge.ForIt("Main display", x, NetJudge.Judge(x), new DateTimeOffset(2026, 3, 4, 10, 0, 0, TimeSpan.FromHours(-5))) : "";
        foreach (var part in new[] { "Main display", "From: the room control computer, 10.0.0.2", "To: 10.0.9.5, TCP port 23", "2026-03-04 10:00 -05:00", "Gateway of the control computer: 10.0.0.1", "D1 (10.0.0.71)", "TCP port 23 from 10.0.0.2 to 10.0.9.5" }) Assert.True(it.Contains(part), part + " in:\n" + it);
        Assert.True(Here.Contains(IPAddress.Parse("10.0.0.255")) && !Here.Contains(IPAddress.Parse("10.0.1.1")) && !Here.Contains(IPAddress.IPv6Loopback), "the same network");
        var arp = SystemNetProbe.ParseNeighbours("IP address       HW type     Flags       HW address            Mask     Device\n10.0.0.5         0x1         0x0         00:00:00:00:00:00     *        eth0\n10.0.0.6         0x1         0x2         00:11:22:33:44:55     *        eth0\n");
        Assert.True(arp.Count == 2 && arp["10.0.0.5"] == null && arp["10.0.0.6"] == "00:11:22:33:44:55", "the ARP table");
    }

    // ------------------------------------------------------------------ what is checked

    private sealed class FakeProbe : INetProbe
    {
        public readonly List<string> Sent = [];
        public readonly Dictionary<string, PingResult> Pings = [];
        public TcpResult Tcp = TcpResult.TimedOut;
        public string? Name = "10.0.0.5";
        public TaskCompletionSource? Hold;
        private void Note(string s) { lock (Sent) Sent.Add(s); }
        public Task<(LookupResult, IPAddress?)> Lookup(string name, CancellationToken stop) { Note("dns " + name); return Task.FromResult(Name == null ? (LookupResult.NotFound, (IPAddress?)null) : (LookupResult.Found, IPAddress.Parse(Name))); }
        public Task<(PingResult, double)> Ping(IPAddress a, CancellationToken stop) { Note("ping " + a); return Task.FromResult((Pings.GetValueOrDefault(a.ToString(), PingResult.NoReply), 1.0)); }
        public async Task<(TcpResult, double)> Connect(IPAddress a, int port, CancellationToken stop) { Note($"tcp {a}:{port}"); if (Hold != null) await Hold.Task; return (Tcp, 1.0); }
        public IReadOnlyList<LocalNetwork> Networks() => [Here];
        public IReadOnlyDictionary<string, string?> Neighbours() => new Dictionary<string, string?> { ["10.0.0.5"] = null };
    }

    private sealed class Fake : IProgramRuntime
    {
        public string Kind => "fake"; public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P = new(Paths.TempData(), 3);
        public readonly RoomModels Rooms;
        public readonly FakeProbe Probe = new();
        public readonly NetCheckService S;
        public Rig()
        {
            Rooms = new RoomModels(P, TimeSpan.FromMinutes(1)); S = new NetCheckService(P, Rooms, Probe, () => Now);
            P.Slot(1).Load("x", new Fake()); P.Slot(1).Start();
            Io.DeviceWatches.UseClock(() => Now);
        }
        public SlotIo Io => P.Slot(1).Io;
        public SocketRecord Socket(string to, string? answer = null, bool open = true, string kind = "TCPClient")
        {
            var r = Io.Sockets.Open(kind, "client", "tcp", "", to);
            if (open) r.Connected(); else r.Close("connect failed");
            if (answer != null) r.Received(Encoding.ASCII.GetBytes(answer), 0, answer.Length);
            return r;
        }
        public NetCheckResult Check(string target, string kind = "tcp") => S.CheckAsync(1, S.Find(1, kind, target) ?? new NetTarget(kind, target, "?", null)).GetAwaiter().GetResult();
        public void Later(double seconds) => Now += TimeSpan.FromSeconds(seconds);
        public void Dispose() { Rooms.Dispose(); P.Dispose(); }
    }

    [Test]
    public static void Only_addresses_the_slot_uses_and_never_beside_the_programs_own_connection()
    {
        using var r = new Rig();
        Assert.Throws<KeyNotFoundException>(() => r.Check(Disp));
        r.Rooms.Save(1, new RoomModel("B", "", [], [new("display", "Main display", "display", Connection: new RoomConnection(Socket: Disp))]));
        Assert.Throws<KeyNotFoundException>(() => r.Check(Disp));
        r.Rooms.Confirm(1, ["display"], "Sam");
        r.Socket("10.0.0.6:23", open: false); r.Socket("10.0.0.7:23", answer: "OK"); r.Socket("127.0.0.1:9000"); r.Socket("224.0.0.1:23"); r.Socket("255.255.255.255:23");
        Assert.True(r.S.Targets(1).Select(t => t.Target).Order().SequenceEqual([Disp, "10.0.0.6:23", "10.0.0.7:23"]) && r.S.Targets(2).Count == 0, "what may be checked: " + string.Join(" ", r.S.Targets(1).Select(t => t.Target)));
        Assert.Equal(0, r.Probe.Sent.Count, "nothing was sent so far");
        foreach (var no in new[] { "10.0.0.5:24", "10.0.0.8:23", "127.0.0.1:9000", "224.0.0.1:23" }) Assert.Throws<KeyNotFoundException>(() => r.Check(no));

        r.Probe.Pings["10.0.0.6"] = PingResult.Reply;
        var a = r.Check(Disp);
        Assert.True(a.Name == "Main display" && a.Verdict == NetVerdict.LikelyDevice && r.S.Find(1, null, null, "display")!.Target == Disp, "only this one: " + JsonSerializer.Serialize(a));
        Assert.True(a.Evidence.Any(e => e.Contains("Nobody answered")) && a.Evidence.Any(e => e.StartsWith("10.0.0.7:23 (10.0.0.7): the program heard")), "with evidence");
        Assert.True(r.Probe.Sent.Order().SequenceEqual(["ping 10.0.0.5", "ping 10.0.0.6", "tcp 10.0.0.5:23"]), "one port of the device, one ping to those that aren't known: " + string.Join(", ", r.Probe.Sent));

        r.Probe.Sent.Clear();
        var b = r.Check("10.0.0.7:23");
        Assert.True(b.Verdict == NetVerdict.Fine && !r.Probe.Sent.Any(x => x.StartsWith("tcp")), "the program is connected, so no second connection");
        Assert.Equal(NetVerdict.LikelyDevice, r.Check("10.0.0.6:23").Verdict, "the other");
        r.Io.Sockets.Open("SIMPL+ UDP socket", "server", "udp", "", "10.0.0.9:5000").Connected(); r.Probe.Sent.Clear();
        r.Check("10.0.0.9:5000", "udp");
        Assert.True(!r.Probe.Sent.Any(x => x.StartsWith("tcp")), "udp has no port check");
    }

    [Test]
    public static void Names_swaps_redirects_and_stand_ins()
    {
        using var r = new Rig();
        r.Socket("display.lan:23", open: false);
        var a = r.Check("display.lan:23");
        Assert.True(r.Probe.Sent.Contains("dns display.lan") && a.Evidence[0].Contains("display.lan is 10.0.0.5") && a.ForIt.Contains("display.lan (10.0.0.5)"), "a name");
        r.Later(20); r.Probe.Name = "127.0.0.1";
        Assert.Throws<NetCheckException>(() => r.Check("display.lan:23"));
        r.Later(20); r.Probe.Name = "10.0.0.2";
        Assert.Throws<NetCheckException>(() => r.Check("display.lan:23"));

        r.Later(60); r.Socket(Disp, open: false); r.Probe.Sent.Clear();
        var red = r.Io.Redirects.Add(new RedirectEntry { From = Disp, To = "10.0.0.6:99" });
        Assert.Throws<NetCheckException>(() => r.Check(Disp));
        Assert.Equal(0, r.Probe.Sent.Count, "a plain redirect: the device isn't in use");
        r.Io.Redirects.Remove(red.Id);
        var swap = new DeviceSwaps(r.P, r.Rooms).Apply(1, new SwapRequest("tcp", Disp, "10.0.0.6:99"), null, "Pat");
        var b = r.Check(Disp);
        Assert.True(b.Goes == "10.0.0.6:99" && r.Probe.Sent.Contains("tcp 10.0.0.6:99") && r.S.Hint(1, "tcp", Disp) != null, "a swapped device is looked for where it is now");
        new DeviceSwaps(r.P, r.Rooms).Undo(1, swap.Swap.Id, null, "Pat");
        Assert.True(r.S.Hint(1, "tcp", Disp) == null, "and that says nothing once it is back");
        using (r.Io.Redirects.Fence.Raise()) Assert.Throws<NetCheckException>(() => r.Check(Disp));
    }

    [Test]
    public static void Few_checks_a_minute_and_one_at_a_time_in_a_slot()
    {
        using var r = new Rig();
        for (var i = 10; i < 18; i++) r.Socket($"10.0.0.{i}:23", open: false);
        var first = r.Check("10.0.0.10:23");
        r.Later(5); r.Probe.Sent.Clear();
        Assert.True(ReferenceEquals(first, r.Check("10.0.0.10:23")) && r.Probe.Sent.Count == 0, "the last result again");
        for (var i = 11; i < 16; i++) r.Check($"10.0.0.{i}:23");
        r.Probe.Sent.Clear();
        Assert.True(Assert.Throws<NetCheckException>(() => r.Check("10.0.0.16:23")).TooMany && r.Probe.Sent.Count == 0, "the seventh waits");
        r.Later(61); r.Probe.Hold = new();
        var going = r.S.CheckAsync(1, r.S.Find(1, "tcp", "10.0.0.16:23")!);
        Assert.True(Assert.Throws<NetCheckException>(() => r.Check("10.0.0.17:23")).TooMany, "one at a time");
        r.Probe.Hold.SetResult(); going.GetAwaiter().GetResult(); r.Probe.Hold = null;
        Assert.True(r.Check("10.0.0.17:23").Verdict == NetVerdict.LikelyNetwork && r.S.Last(1).Count == 8, "then the next: none of them can be reached");
    }

    [Test]
    public static void The_troubleshooter_uses_a_recent_result_and_never_starts_one()
    {
        using var r = new Rig();
        r.Io.DeviceWatches.Add(new DeviceWatchDef { Kind = "tcp", Target = Disp, Name = "Display", ClosedForSeconds = 1 });
        r.Socket(Disp, open: false); r.Socket("10.0.0.7:23", answer: "OK"); r.Later(5);
        using var books = new PlaybookEngine(new PlaybookStore(r.P.DataDirectory), new SlotPlaybookRoom(r.P, new RoomPlaybookNames(r.Rooms)), new SlotPlaybookExecutor(r.P), new SlotLocks(null));
        var t = new Troubleshooter(r.P, r.Rooms, books, null, () => r.Now) { Network = r.S.Hint };
        LikelyCause Cause() => t.Diagnose(new(1, "device-not-answering"), PlaybookActor.InTheRoom).Causes.First(c => c.Id.EndsWith("/offline"));
        var before = Cause();
        Assert.True(before.Evidence.Count == 1 && r.Probe.Sent.Count == 0, "looking checks nothing");
        r.Check(Disp);
        var after = Cause();
        Assert.True(after.Evidence.Count == 2 && after.Evidence[1].Contains("Only this device can't be reached") && after.Advice != before.Advice && !JsonSerializer.Serialize(after).Contains("10.0.0"), "in plain words: " + JsonSerializer.Serialize(after));
        r.Later(16 * 60);
        Assert.Equal(1, Cause().Evidence.Count, "not for long");
    }

    // ------------------------------------------------------------------ REST and MCP

    [Test]
    public static void Over_REST_and_MCP_with_permissions_slots_and_locks()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        const string Url = "/api/slots/1/network-check", Far = "192.0.2.10:9"; // an address for documentation: nobody has it
        s.Post("/api/slots/1/watched-devices", new { kind = "tcp", target = Far, name = "Projector <b>" });
        string Token(object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
        void As(string? bearer) => s.Http.DefaultRequestHeaders.Authorization = bearer == null ? null : new AuthenticationHeaderValue("Bearer", bearer);
        string viewer = Token(new { name = "v", scope = "read-only" }), prog = Token(new { name = "p", scope = "programmer" }), two = Token(new { name = "two", scope = "programmer", slots = new[] { 2 } });
        var body = new { kind = "tcp", target = Far };

        As(viewer);
        Assert.True(s.Get(Url) is { Status: 200 } l && l.Json.GetProperty("targets")[0].GetProperty("target").GetString() == Far && s.Post(Url, body).Status == 403, "a viewer reads");
        As(two); Assert.True(s.Get(Url) is { Status: 403 } no && !no.Text.Contains("Projector") && s.Post(Url, body).Status == 403, "another slot stays hidden");
        As(null); Assert.Equal(401, s.Post(Url, body).Status, "signed out");
        As(s.Key); s.Post("/api/slots/1/lock", new { reason = "gala" });
        As(prog); Assert.Equal(423, s.Post(Url, body).Status, "locked");
        As(s.Key); s.Delete("/api/slots/1/lock");
        As(prog);
        Assert.True(s.Post(Url, new { kind = "tcp", target = "192.0.2.11:9" }).Status == 404 && s.Post(Url, new { device = "nope" }).Status == 404 && s.Post(Url, new { }).Status == 400 && s.Post(Url, new[] { 1 }).Status == 400, "nothing else is checked");
        var r = s.Post(Url, body);
        Assert.True(r.Status == 200 && r.Json.GetProperty("verdict").GetString() is "unclear" or "likely-network" or "likely-device" or "fine" && r.Json.GetProperty("textForIt").GetString()!.Contains("192.0.2.10") && r.Json.GetProperty("evidence").GetArrayLength() > 0, "checked: " + r.Text);
        Assert.Equal(1, s.Get(Url).Json.GetProperty("results").GetArrayLength(), "kept");

        (bool Error, string Text) Tool(string bearer, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
            try { var x = c.CallToolAsync("check_device_network", args).GetAwaiter().GetResult(); return (x.IsError == true, string.Concat(x.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
            finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        Assert.True(Tool(viewer, new() { ["slot"] = 1 }) is { Error: false } list && list.Text.Contains(Far) && Tool(viewer, new() { ["slot"] = 1, ["target"] = Far }).Text.Contains("IpTable") && Tool(two, new() { ["slot"] = 1 }).Error, "the same over MCP");
        Assert.True(Tool(prog, new() { ["slot"] = 1, ["target"] = Far }).Text.Contains("AI testing"), "only in a slot marked for it");
        As(s.Key); s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.True(Tool(prog, new() { ["slot"] = 1, ["target"] = "192.0.2.12:9" }).Error && Tool(prog, new() { ["slot"] = 1, ["device"] = "Projector <b>" }) is { Error: false } ok && ok.Text.Contains("textForIt"), "checks what the slot uses, nothing else");
        Assert.True(s.Get("/api/activity").Text.Contains("net.check"), "in the activity feed");
    }
}
