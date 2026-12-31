using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crestron.SimplSharp.CrestronSockets;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Swaps;
using OpenVP.Panels;
using OpenVP.SimplSharp;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>The swap assistant: what it finds, plans, changes and undoes, whether the program talks to the new device, and its REST and MCP sides.</summary>
public static class DeviceSwapTests
{
    private const string Old = "10.0.0.5:23", New = "10.0.0.6:23";
    private static readonly Principal Pat = Principal.ForRole(Role.Programmer, "Pat", "");

    private sealed class Fake : IProgramRuntime
    {
        public string Kind => "fake"; public string ProgramName => "Fake";
        public void Start() { } public void Stop() { } public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly SlotLocks Locks = new(null);
        public readonly DeviceSwaps S;
        public string? Busy;
        public int HungUp;
        public Rig()
        {
            P = new Processor(Dir, 2); Rooms = new RoomModels(P, TimeSpan.FromMinutes(1)); S = new DeviceSwaps(P, Rooms, Locks, _ => Busy);
            Slot.Load("x", new Fake()); Slot.Start();
        }
        public ProgramSlot Slot => P.Slot(1);
        public SlotIo Io => Slot.Io;
        /// <summary>The program connects, the way a TCPClient does: where redirects say.</summary>
        public SocketRecord Connect(string to = Old, bool ok = true, string? answer = null, string kind = "TCPClient")
        {
            var (h, p) = NetworkRedirects.ParseEndpoint(to);
            var r = Io.Sockets.Open(kind, "client", "tcp", "", to);
            if (Io.Redirects.Resolve(h, p!.Value) is { Redirected: true } go && kind == "TCPClient") r.RedirectedTo = $"{go.Host}:{go.Port}";
            if (!ok) { r.Close("connect failed"); return r; }
            r.HangUp = () => { HungUp++; r.Close("closed by remote"); };
            r.Connected();
            if (answer != null) { var b = Encoding.ASCII.GetBytes(answer); r.Received(b, 0, b.Length); }
            return r;
        }
        public string Check(string id) => S.Get(1, id)!.Check.State;
        public SwapView Swap(SwapRequest q, string? person = "Pat") => S.Apply(1, q, Pat, "Pat", true, person);
        public void Dispose() { Rooms.Dispose(); P.Dispose(); }
    }

    private static SwapRefusal Refused(Action a) { try { a(); } catch (SwapException e) { return e.Reason; } throw new AssertException("not refused"); }

    [Test]
    public static void A_swap_moves_all_the_devices_ports_updates_the_room_and_is_undone_completely()
    {
        using var r = new Rig();
        r.Rooms.Save(1, new RoomModel("Boardroom", "", [], [new("display", "Main display", "display", "Acme", "X1", new RoomConnection(Socket: Old))]));
        r.Rooms.Confirm(1, ["display"], "Sam");
        r.Io.DeviceWatches.Add(new DeviceWatchDef { Kind = "tcp", Target = Old, Name = "Display" });
        r.Connect(answer: "OK"); r.Connect("10.0.0.5:80"); r.Connect("10.0.0.9:23");
        var d = r.S.Devices(1).Single(x => x.Target == Old);
        Assert.True(d is { Name: "Main display", Model: "X1", Watched: true, Answered: true, WhyNot: null, GoesTo: null, RoomDevice: "display" } && d.Also.SequenceEqual(["10.0.0.5:80"]), "known: " + JsonSerializer.Serialize(d));

        var q = new SwapRequest("tcp", Old, "10.0.0.6", Model: "X2");
        var plan = r.S.Plan(1, q);
        Assert.True(plan is { Possible: true, To: New } && plan.Steps.Any(s => s.Contains("10.0.0.6:80")) && plan.ProgramChange.Single().Contains("from X1 to X2"), "the plan: " + JsonSerializer.Serialize(plan));
        Assert.True(r.Io.Redirects.List.Count == 0 && !File.Exists(Path.Combine(r.Io.Folder, "swaps.json")), "a plan changes nothing");

        var v = r.Swap(q);
        Assert.True(v.Swap.Name == "Main display" && v.WhyNotUndo == null && v.Check.State == "waiting" && r.HungUp == 2, $"done: {v.Check.State}, {r.HungUp} hung up");
        Assert.True(r.Io.Redirects.Resolve("10.0.0.5", 23) is { Host: "10.0.0.6", Port: 23 } && r.Io.Redirects.Resolve("10.0.0.5", 80).Host == "10.0.0.6" && !r.Io.Redirects.Resolve("10.0.0.9", 23).Redirected, "both ports, nothing else");
        var room = r.Rooms.Get(1)!.DeviceList.Single();
        Assert.True(room is { Maker: "Acme", Model: "X2", Origin: { Confirmed: true, ConfirmedBy: "Pat" } } && room.Connection!.Socket == Old, "the room model has the new model and still finds the device by the program's address");

        r.Connect(ok: false); Assert.Equal("no-connection", r.Check(v.Swap.Id), "nothing there");
        var c = r.Connect(); Assert.Equal("connected", r.Check(v.Swap.Id), "connected");
        c.Sent("PWR?"u8.ToArray(), 0, 4); Assert.Equal("silent", r.Check(v.Swap.Id), "asked");
        Assert.True(r.S.Get(1, v.Swap.Id)!.Swap.AnsweredAt == null, "not yet");
        c.Received("OK"u8.ToArray(), 0, 2); Assert.Equal("answering", r.Check(v.Swap.Id), "answers");
        Assert.True(r.S.List(1).Swaps.Single().Swap.AnsweredAt != null, "that is kept");
        var w = r.Io.DeviceWatches.All.Single();
        Assert.True(w is { State: DeviceWatchState.Healthy, AnsweredBy: null }, "the device answers itself, not a stand-in: " + w.AnsweredBy);

        Assert.True(r.S.Undo(1, v.Swap.Id, Pat, "Pat", "Pat")!.Check.State == "undone" && r.Io.Redirects.List.Count == 0 && r.HungUp == 3, "undone");
        Assert.True(r.Rooms.Get(1)!.DeviceList.Single() is { Model: "X1", Origin.Confirmed: true }, "the old model again");
        Assert.Equal(SwapRefusal.Conflict, Refused(() => r.S.Undo(1, v.Swap.Id, Pat, "Pat")), "once");
        Assert.True(r.S.Undo(1, "nope", Pat, "Pat") == null, "no such swap");
    }

    [Test]
    public static void Undo_brings_an_older_redirect_back_newest_first_and_leaves_changes_by_hand_alone()
    {
        using var r = new Rig();
        r.Connect();
        var mine = r.Io.Redirects.Add(new RedirectEntry { From = Old, To = "10.0.0.7:23", Note = "mine" });
        var a = r.Swap(new("tcp", Old, New, Watch: true)).Swap;
        var b = r.Swap(new("tcp", Old, "10.0.0.8:2323", "Projector")).Swap;
        Assert.True(r.Io.Redirects.List.Single() is { To: "10.0.0.8:2323", Moved: true } && r.Io.DeviceWatches.All.Count == 1, "one redirect, one watch");
        Assert.Equal(SwapRefusal.Conflict, Refused(() => r.S.Undo(1, a.Id, Pat, "Pat")), "the later one first");
        r.S.Undo(1, b.Id, Pat, "Pat"); r.S.Undo(1, a.Id, Pat, "Pat");
        Assert.True(r.Io.Redirects.List.Single() is { To: "10.0.0.7:23", Note: "mine", Proto: "any", Moved: false } e && e.Id == mine.Id && r.Io.DeviceWatches.All.Count == 0, "all as it was");

        var c = r.Swap(new("tcp", Old, New)).Swap;
        r.Io.Redirects.Update(mine.Id, new RedirectEntry { From = Old, To = "10.0.0.9:23" });
        var v = r.S.Get(1, c.Id)!;
        Assert.True(v.Check.State == "changed" && v.WhyNotUndo!.Contains("Somebody changed") && Refused(() => r.S.Undo(1, c.Id, Pat, "Pat")) == SwapRefusal.Conflict, "by hand");
        Assert.Equal("10.0.0.9:23", r.Io.Redirects.List.Single().To, "left alone");
    }

    [Test]
    public static void It_says_when_the_program_has_to_change_and_refuses_what_makes_no_sense()
    {
        using var r = new Rig();
        r.Io.Ports.Open("COM-01", "COM 1", _ => { });
        r.Connect("10.0.0.20:443", kind: "SecureTCPClient"); r.Connect("10.0.0.21:23", kind: "TCP/IP Client symbol"); r.Connect();
        foreach (var (kind, target, says) in new[] { ("com", "COM-01", "same port"), ("tcp", "10.0.0.20:443", "encrypted"), ("tcp", "10.0.0.21:23", "IP table") })
        {
            var p = r.S.Plan(1, new(kind, target, "10.0.0.6"));
            Assert.True(!p.Possible && p.Steps.Count == 0 && p.ProgramChange[0].Contains(says), $"{target}: {JsonSerializer.Serialize(p)}");
            Assert.Equal(SwapRefusal.Conflict, Refused(() => r.Swap(new(kind, target, "10.0.0.6"))), target);
        }
        var sim = SimProfiles.Create("projector")!; sim.Kind = "tcp"; sim.Port = 0;
        var host = r.Io.Simulators.Add(sim);
        foreach (var to in new[] { "", Old, "10.0.0.5", "a b", "10.0.0.6:99999", "x:y:z", "sim:" + host.Def.Id, $"127.0.0.1:{host.ListenPort}", "http://10.0.0.6/" })
            Assert.Throws<ArgumentException>(() => r.Swap(new("tcp", Old, to)));
        Assert.Throws<ArgumentException>(() => r.Swap(new("smtp", Old, New)));
        Assert.Throws<ArgumentException>(() => r.Swap(new("tcp", Old, New, Model: "a\nb")));
        r.Busy = "A check is running."; Assert.Equal(SwapRefusal.Busy, Refused(() => r.Swap(new("tcp", Old, New))), "busy"); r.Busy = null;
        r.Locks.Lock(1, Principal.ForRole(Role.Admin, "Sam", ""), "gala", null);
        Assert.Equal(SwapRefusal.Locked, Refused(() => r.Swap(new("tcp", Old, New))), "locked"); r.Locks.Unlock(1, Principal.ForRole(Role.Admin, "Sam", ""));
        Assert.True(r.Io.Redirects.List.Count == 0, "nothing was changed");

        // The program goes straight to the old address after all: that shows.
        var id = r.Swap(new("tcp", Old, New)).Swap.Id;
        r.Io.Sockets.Open("TCPClient", "client", "tcp", "", Old).Connected();
        Assert.Equal("not-followed", r.Check(id), "seen");
        File.WriteAllText(Path.Combine(r.Io.Folder, "swaps.json"), "{ broken");
        Assert.True(r.S.List(1) is { Swaps.Count: 0, Error: not null } && Refused(() => r.Swap(new("tcp", Old, "10.0.0.7"))) == SwapRefusal.Failed, "a damaged file isn't written over");
        File.WriteAllText(Path.Combine(r.Io.Folder, "swaps.json"), """{"swaps":[null,{"id":"a"},{"id":"b","kind":"ipid","target":"zz","to":"1","name":"","by":"","at":"2026-01-01T00:00:00Z"}]}""");
        Assert.True(r.S.List(1) is { Swaps.Count: 0, Error: null }, "nonsense is left out");
    }

    [Test]
    public static void Candidates_are_ranked_and_leave_out_devices_in_use()
    {
        using var r = new Rig();
        r.Rooms.Save(1, new RoomModel("B", "", [], [new("display", "Display", "display", "Acme", "X1", new RoomConnection(Socket: Old))]));
        r.Connect(); r.Connect("10.0.0.9:23");
        var c = r.S.Candidates(1, "tcp", Old, [new("10.0.1.4"), new("10.0.0.9", Ports: [23]), new("10.0.0.40", Ports: [80]), new("10.0.0.30", Ports: [23]), new("10.0.0.31", "acme-x1", Ports: [23], Mac: "00:11:22:33:44:55"), new("<b>")]);
        Assert.True(c.Select(x => x.To).SequenceEqual(["10.0.0.31", "10.0.0.30", "10.0.0.40", "10.0.1.4"]), "order: " + string.Join(" ", c.Select(x => x.To)));
        Assert.True(c[0].Why.Count == 3 && c[^1].Why.Count == 0, "with the reasons");
        r.Slot.RegisterDevice(3, "TSW-770", "Panel"); r.Slot.RegisterDevice(5, JoinDevice.Waiting, "").AttachConnection(new DeviceConnection("CIP", "10.0.0.50") { Model = "New panel" });
        Assert.True(r.S.Candidates(1, "ipid", "03", []).Single() is { To: "05", Model: "New panel" }, "a panel the program doesn't know");
    }

    [Test]
    public static void A_panel_with_another_IP_ID_reaches_the_programs_device()
    {
        using var r = new Rig();
        var dev = r.Slot.RegisterDevice(3, "TSW-770", "Wall panel"); r.Slot.RegisterDevice(4, "TSW-770", "Other");
        dev.AttachConnection(new DeviceConnection("CIP", "10.0.0.49"));
        var waiting = DeviceDirectory.Resolve(r.P, 0x0A, 1)!; waiting.AttachConnection(new DeviceConnection("CIP", "10.0.0.50"));
        Assert.True(r.S.Devices(1).Count(d => d.Kind == "ipid") == 2, "a waiting panel isn't one of the program's");
        Assert.Equal(SwapRefusal.Failed, Refused(() => r.Swap(new("ipid", "03", "04"))), "that one is the program's own");
        JoinDevice? gone = null; r.P.DeviceUnregistered += d => gone = d;
        var v = r.Swap(new("ipid", "3", "0a"));
        Assert.True(v.Check.State == "waiting" && ReferenceEquals(gone, waiting), "the old panel's connection doesn't count, and the waiting panel is told to connect again");
        var now = DeviceDirectory.Resolve(r.P, 0x0A, 1)!; now.AttachConnection(new DeviceConnection("CIP", "10.0.0.50") { Hostname = "tsw" });
        Assert.True(ReferenceEquals(now, dev) && r.Check(v.Swap.Id) == "answering", "it drives the program's device");
        r.S.Undo(1, v.Swap.Id, Pat, "Pat");
        Assert.True(r.Io.Remap.Entries.Count == 0, "undone");
    }

    [Test]
    public static void A_real_SIMPL_Sharp_client_moves_to_the_new_device_and_back()
    {
        using var r = new Rig();
        using var old = new TcpListener(IPAddress.Loopback, 0); old.Start();
        using var fresh = new TcpListener(IPAddress.Loopback, 0); fresh.Start();
        static int Port(TcpListener l) => ((IPEndPoint)l.LocalEndpoint).Port;
        OpenVPBridge.Slot = r.Slot;
        try
        {
            using var c = new TCPClient("127.0.0.1", Port(old), 1024);
            void Read() => c.ReceiveDataAsync((x, n) => { if (n > 0) Read(); });
            c.SocketStatusChange += (_, s) => { if (s == SocketStatus.SOCKET_STATUS_BROKEN_REMOTELY) { c.ConnectToServer(); Read(); } };
            c.ConnectToServer(); Read();
            using var first = old.AcceptTcpClient();
            var id = r.Swap(new("tcp", $"127.0.0.1:{Port(old)}", $"127.0.0.1:{Port(fresh)}")).Swap.Id;
            var moved = fresh.AcceptTcpClientAsync();
            Assert.True(moved.Wait(5000), "the program connected to the new device");
            moved.Result.GetStream().Write("HI\r"u8);
            Assert.Eventually(() => r.Check(id) == "answering", "and is answered", 5000);
            r.S.Undo(1, id, Pat, "Pat");
            var back = old.AcceptTcpClientAsync();
            Assert.True(back.Wait(5000), "and back");
            moved.Result.Dispose(); back.Result.Dispose();
        }
        finally { OpenVPBridge.Slot = null; }
    }

    // ------------------------------------------------------------------ REST and MCP

    private const string Base = "/api/slots/1/swaps";
    private static string Token(OpsTestServer s, object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
    private static void As(OpsTestServer s, string? bearer) => s.Http.DefaultRequestHeaders.Authorization = bearer == null ? null : new AuthenticationHeaderValue("Bearer", bearer);

    private static (bool Error, string Text) Tool(OpsTestServer s, string bearer, Dictionary<string, object?> args)
    {
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
        try
        {
            var r = c.CallToolAsync("plan_device_swap", args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void Over_REST_and_MCP_with_permissions_slots_and_locks()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        Assert.Equal(200, s.Post("/api/slots/1/watched-devices", new { kind = "tcp", target = Old, name = "Projector <b>" }).Status, "watched");
        string viewer = Token(s, new { name = "v", scope = "read-only" }), op = Token(s, new { name = "o", scope = "operator" }), prog = Token(s, new { name = "p", scope = "programmer" }), two = Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } });
        var body = new { kind = "tcp", target = Old, to = "10.0.0.6" };

        As(s, viewer);
        Assert.True(s.Get(Base) is { Status: 200 } l && l.Json.GetProperty("devices")[0].GetProperty("name").GetString() == "Projector <b>" && s.Post(Base + "/plan", body).Status == 200, "a viewer looks");
        Assert.True(s.Post(Base, body).Status == 403 && s.Get(Base + "/candidates?kind=tcp&target=" + Old).Status == 403 && s.Post(Base + "/x/undo").Status == 403, "and nothing else");
        As(s, op); Assert.Equal(403, s.Post(Base, body).Status, "nor an operator");
        As(s, two); Assert.True(s.Get(Base) is { Status: 403 } hidden && !hidden.Text.Contains("Projector") && s.Post(Base, body).Status == 403, "another slot stays hidden");
        Assert.True(Tool(s, two, new() { ["slot"] = 1 }) is { Error: true } no && !no.Text.Contains("Projector"), "also over MCP");
        As(s, null); Assert.Equal(401, s.Get(Base).Status, "signed out");

        As(s, s.Key); s.Post("/api/slots/1/lock", new { reason = "gala" });
        As(s, prog); Assert.Equal(423, s.Post(Base, body).Status, "locked");
        As(s, s.Key); s.Delete("/api/slots/1/lock");
        As(s, prog);
        Assert.True(s.Get(Base + "/candidates?kind=tcp&target=" + Old) is { Status: 200 } c && c.Json.GetProperty("searched").ValueKind == JsonValueKind.Null, "no search was started");
        foreach (var bad in new object[] { new { kind = "tcp", target = Old }, new { kind = "tcp", target = Old, to = 5 }, new[] { 1 }, new { kind = "x", target = Old, to = "a" } }) Assert.Equal(400, s.Post(Base, bad).Status, "bad: " + JsonSerializer.Serialize(bad));

        var plan = Tool(s, prog, new() { ["slot"] = 1, ["target"] = Old, ["to"] = "10.0.0.6" });
        Assert.True(!plan.Error && plan.Text.Contains("10.0.0.6:23") && s.Get("/api/slots/1/redirects").Json.GetProperty("redirects").GetArrayLength() == 0, "a plan over MCP, also in a slot not marked for testing: " + plan.Text);
        Assert.True(Tool(s, viewer, new() { ["slot"] = 1 }).Error && Tool(s, prog, new() { ["slot"] = 1, ["target"] = "03" }).Text.Contains("kind"), "needs the permission, and a kind");

        var v = s.Post(Base, body);
        Assert.True(v.Status == 200 && v.Json.GetProperty("swap").GetProperty("to").GetString() == New && v.Json.GetProperty("check").GetProperty("state").GetString() == "stopped", "swapped: " + v.Text);
        var id = v.Json.GetProperty("swap").GetProperty("id").GetString();
        Assert.Equal(404, s.Post($"/api/slots/2/swaps/{id}/undo").Status, "not in another slot");
        Assert.Equal(200, s.Post($"{Base}/{id}/undo").Status, "undone");
        Assert.Equal(409, s.Post($"{Base}/{id}/undo").Status, "once");
        As(s, s.Key);
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("device.swap") && feed.Contains("device.swap.undo"), "in the activity feed");
    }
}
