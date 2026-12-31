using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Lpz;
using OpenVP.Simpl;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The device side over MCP: the COM ports and sockets a program has open and what went over them, giving a program COM text as if a
/// device sent it, asserting that the program sent a command, and managing device simulators and network redirects. The work is the same
/// code the REST endpoints in <see cref="DeviceEndpoints"/> use (<see cref="SlotIo"/>, <see cref="PortTraffic"/>), so what is saved and
/// how simulators behave is the same as from the console. Every result carries <c>mark</c>, the newest traffic mark anywhere
/// (<see cref="TrafficMarks"/>): pass it back as <c>sinceMark</c> to see only what came after.
/// </summary>
public sealed partial class OpenVpTools
{
    private static long Mark => TrafficMarks.Current;

    // ------------------------------------------------------------------ ports, sockets and their traffic

    [McpServerTool(Name = "list_ports", Title = "List COM ports and sockets", ReadOnly = true, Idempotent = true)]
    [Description("Lists the COM ports, IR ports and sockets the slot's program has open, and where each goes: a COM port to a device simulator, a serial device server (comports.json) or nowhere (TX is only logged); a socket to the address the program asked for, or through a network redirect to a simulator or another address. Also returns 'mark', the current traffic mark: keep it before pressing a button and pass it as sinceMark to read_port_traffic or expect_port_tx to see only what came after. Start here before testing device control.")]
    public object ListPorts([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var io = s.Io;
        io.Sockets.Watch();   // keep socket text in full from now on, as the Sockets tab does while it is open
        var sims = io.Simulators.All;
        var deviceServerFolders = s.Runtime is LpzRuntime ? new[] { s.Directory, P.DataDirectory } : null;
        var com = io.Ports.All.Select(p =>
        {
            var sim = sims.FirstOrDefault(h => h.MatchesCom(p.Key));
            var server = deviceServerFolders == null ? null : PortTraffic.DeviceServer(deviceServerFolders, p.Key);
            return new
            {
                port = p.Key, label = p.Label, open = p.Open, txBytes = p.TxBytes, rxBytes = p.RxBytes,
                simulator = sim == null ? null : new { id = sim.Def.Id, name = sim.Def.Name, attached = sim.ComActive },
                deviceServer = server,
                goesTo = sim != null ? $"simulator {sim.Def.Name} ({sim.Def.Id})" : server != null ? $"serial device server {server}" : "nothing: TX is only logged; answer it with send_port_rx or attach a simulator",
            };
        }).ToList();
        IEnumerable<PortInfo> irPorts = s.Runtime switch
        {
            LpzRuntime l => l.Ports, SimplRuntime r => r.Ports, _ => Array.Empty<PortInfo>()
        };
        var sockets = io.Sockets.All.OrderBy(x => x.Closed != null).ThenByDescending(x => x.Opened).Take(50).Select(x => SocketView(io, sims, x)).ToList();
        return new
        {
            slot, mark = Mark, program = s.Runtime?.ProgramName, state = s.State.ToString(),
            comPorts = com,
            irPorts = irPorts.Where(p => p.Kind == PortKind.Ir).Select(p => new { port = p.Path, label = p.Label, goesTo = "the slot log (IR commands are logged, not sent anywhere)" }).ToList(),
            sockets,
            note = com.Count == 0 && s.State != SlotState.Running ? "COM ports are listed once the program runs." : null,
        };
    }

    private static object SocketView(SlotIo io, IReadOnlyList<SimHost> sims, SocketRecord x)
    {
        var actual = x.RedirectedTo ?? x.Remote;
        var sim = sims.FirstOrDefault(h => h.Listening && actual == $"127.0.0.1:{h.ListenPort}");
        RedirectEntry? redirect = null;
        if (x.RedirectedTo != null)
        {
            var (host, port) = NetworkRedirects.ParseEndpoint(x.Remote);
            if (port is { } pn) redirect = io.Redirects.Resolve(host, pn, x.Protocol).Entry;
        }
        return new
        {
            socket = $"socket:{x.Id}", kind = x.Kind, role = x.Role, protocol = x.Protocol, local = x.Local, remote = x.Remote, redirectedTo = x.RedirectedTo,
            redirect = redirect?.Id, simulator = sim == null ? null : new { id = sim.Def.Id, name = sim.Def.Name },
            goesTo = sim != null ? $"simulator {sim.Def.Name} ({sim.Def.Id})" : x.RedirectedTo != null ? $"{x.RedirectedTo} (redirected)" : x.Role == "server" ? "clients that connect to it" : x.Remote,
            state = x.State, bytesIn = x.BytesIn, bytesOut = x.BytesOut, opened = x.Opened, closed = x.Closed,
        };
    }

    [McpServerTool(Name = "read_port_traffic", Title = "Read COM port or socket traffic", ReadOnly = true, Idempotent = true)]
    [Description("What the program sent (tx) and received (rx) on a COM port or socket, oldest first, with control characters as escapes (\\r, \\n, \\xNN) and optionally hex. Leave out 'port' to read every port and socket together. Filter with sinceMark (the 'mark' from an earlier call: only what came after it) or since (an ISO time or how long ago, like 5s). Each entry has its own mark; the result's 'mark' is the newest anywhere. Use it to see the commands a button press sent and the replies the program got.")]
    public object ReadPortTraffic(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The COM port (e.g. COM-01 or IP-ID-11/Slot-08/COM-01) or socket (socket:3) from list_ports; leave out for all of them.")] string? port = null,
        [Description("Only entries after this mark (from an earlier result's 'mark').")] long? sinceMark = null,
        [Description("Only entries at or after this time: ISO 8601, or how long ago, like 5s, 500ms or 2m.")] string? since = null,
        [Description("tx (sent by the program), rx (received by it), or leave out for both.")] string? direction = null,
        [Description("Also give each entry's bytes in hex (default false).")] bool hex = false,
        [Description("At most this many entries, the newest (default 200, at most 2000).")] int max = 200)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        io.Sockets.Watch();
        DateTimeOffset? from;
        try { from = PortTraffic.ParseSince(since, DateTimeOffset.Now); }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        var dir = Direction(direction);
        max = Math.Clamp(max, 1, 2000);
        var one = port is { Length: > 0 };
        var sources = one ? new List<TrafficSource> { Source(io, port!) } : AllSources(io);
        var rows = sources
            .SelectMany(src => PortTraffic.Select(src.Traffic, sinceMark, from, dir, max).Select(e => (src, e)))
            .OrderBy(x => x.e.Mark).ToList();
        var truncated = rows.Count > max;
        return new
        {
            slot, mark = Mark, port = one ? sources[0].Key : null, label = one ? sources[0].Label : null,
            open = one ? sources[0].Open : (bool?)null, truncated,
            entries = rows.TakeLast(max).Select(x => new
            {
                mark = x.e.Mark, time = x.e.Time, port = one ? null : x.src.Key, dir = x.e.Dir == TrafficDir.Tx ? "tx" : "rx",
                text = SimText.Escape(x.e.Text), hex = hex ? SimText.Hex(x.e.Text) : null, origin = x.e.Origin,
            }).ToList(),
        };
    }

    [McpServerTool(Name = "send_port_rx", Title = "Send text to the program as if a device sent it", Destructive = true)]
    [Description("Gives the program text on one of its COM ports as if the device on that port had sent it (like the COM terminal's 'Send as RX'): use it to fake a device's reply or an unsolicited message. Escapes \\r, \\n, \\t, \\\\ and \\xNN work (unless raw). Waits for the program to react and reports every signal that changed (in order), log lines and exceptions, plus 'mark'. Only COM ports: a socket's peer is the device or a simulator.")]
    public async Task<object> SendPortRx(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The COM port, e.g. COM-01 or IP-ID-11/Slot-08/COM-01 (see list_ports).")] string port,
        [Description("The text, e.g. PWR=1\\r or \\x02ACK\\x03.")] string text,
        [Description("Send the text exactly as given, without decoding escapes (default false).")] bool raw = false,
        [Description("How long to wait for the program to react, in ms (default 300).")] int settleMs = 300)
    {
        bridge.Require(Perm.Simulator, slot, locks: true);
        var s = Running(slot);
        var src = Source(s.Io, port);
        if (src.Port is not { } ch) throw new McpException($"{src.Key} is a socket. send_port_rx works on COM ports; to answer a socket, attach a simulator to it (create_simulator with kind tcp and add_redirect).");
        var data = raw ? text ?? "" : SimText.Unescape(text ?? "");
        if (data.Length == 0) throw new McpException("Give some text to send.");
        if (data.Length > 8192) throw new McpException("That is too much to send at once (8192 characters).");
        var before = Mark;
        var sent = false;
        var r = await Exercise(s, new Ctl(ch.Key, ch.Label, "serial", SigKind.Serial, ch.Key, ch.Key, null), () =>
        {
            sent = ch.ToProgramRx(data, "MCP");
            return Task.CompletedTask;
        }, settleMs);
        if (!sent) throw new McpException($"{ch.Label} isn't open: the program isn't running or closed the port.");
        bridge.Note?.Invoke("port.send", $"Sent {data.Length} byte(s) to the program's {ch.Label} (slot {slot}) (MCP)", slot);
        return new
        {
            port = ch.Key, label = ch.Label, sent = SimText.Escape(data), bytes = data.Length, markBefore = before, mark = Mark,
            changes = r.Changes, timeline = r.Timeline, timelineTruncated = r.TimelineTruncated, log = r.Log, exceptions = r.Exceptions, state = r.State,
            programSent = PortTraffic.Select(ch.Traffic, before, dir: TrafficDir.Tx, max: 20).Select(e => SimText.Escape(e.Text)).ToList(),
        };
    }

    [McpServerTool(Name = "expect_port_tx", Title = "Expect the program to send (assert)", ReadOnly = true)]
    [Description("Waits until the program sends text matching a literal (escapes \\r \\n \\xNN work) or a regular expression on a COM port or socket, or the time runs out. Returns passed true/false, the text that matched (and regex groups), and when it failed, what the program sent instead. Pass sinceMark (from list_ports or an earlier result, taken before the press) so older traffic can't make it pass; without it, everything still kept counts. Typical test: list_ports (keep mark) → press_button → expect_port_tx(text 'INPUT HDMI2\\r', sinceMark).")]
    public async Task<object> ExpectPortTx(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The COM port (COM-01, IP-ID-11/Slot-08/COM-01) or socket (socket:3) from list_ports.")] string port,
        [Description("What the program should send: literal text such as INPUT HDMI2\\r, or a regular expression when regex is true.")] string text,
        [Description("Treat text as a .NET regular expression (default false).")] bool regex = false,
        [Description("Ignore upper/lower case (default false).")] bool ignoreCase = false,
        [Description("Only look at what was sent after this mark.")] long? sinceMark = null,
        [Description("How long to wait, in ms (default 2000, at most 60000).")] int timeoutMs = 2000)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        var src = Source(io, port);
        if (src.Socket != null) io.Sockets.Watch();
        if (string.IsNullOrEmpty(text)) throw new McpException("Say what the program should send.");
        if (regex)
        {
            try { PortTraffic.Compile(text, ignoreCase); }
            catch (ArgumentException e) { throw new McpException(e.Message); }
        }
        var sw = Stopwatch.StartNew();
        TrafficMatch m;
        while (true)
        {
            src = PortTraffic.Find(io, src.Key) ?? src;   // a restarted program opens its ports again
            try { m = PortTraffic.Search(PortTraffic.Select(src.Traffic, sinceMark, max: 2000), TrafficDir.Tx, text, regex, ignoreCase); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { throw new McpException("The regular expression took too long to match. Make it simpler."); }
            if (m.Matched || sw.ElapsedMilliseconds >= Math.Clamp(timeoutMs, 0, 60_000)) break;
            await Task.Delay(20);
        }
        var sent = PortTraffic.Select(src.Traffic, sinceMark, dir: TrafficDir.Tx, max: 20);
        return new
        {
            passed = m.Matched, port = src.Key, label = src.Label, expected = text, regex,
            matched = m.Matched ? SimText.Escape(m.Text!) : null, groups = m.Matched && m.Groups.Count > 0 ? m.Groups : null,
            matchMark = m.Matched ? m.Mark : (long?)null, matchTime = m.Time, waitedMs = sw.ElapsedMilliseconds, mark = Mark,
            sentInstead = m.Matched ? null : sent.Select(e => SimText.Escape(e.Text)).ToList(),
            note = m.Matched || sent.Count > 0 ? null : src.Open ? "The program sent nothing on this port in that time." : "The port isn't open: is the program running?",
        };
    }

    [McpServerTool(Name = "expect_port_rx", Title = "Expect a device reply (assert)", ReadOnly = true)]
    [Description("Waits until a device's reply matching a literal (escapes \\r \\n \\xNN work) or a regular expression arrives on a COM port or socket, or the time runs out. Returns passed true/false, the text that matched (and regex groups), the reply time, whether it came from a real device, and when it failed, what was received instead. Pass sinceMark (taken before the press) so an older reply can't make it pass, and replyToMark (matchMark from expect_port_tx) to measure from that command. real=true doesn't count simulators, the COM terminal or send_port_rx. Typical test: list_ports (keep mark) → press_button → expect_port_tx → expect_port_rx(sinceMark and replyToMark = its matchMark).")]
    public async Task<object> ExpectPortRx(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The COM port (COM-01, IP-ID-11/Slot-08/COM-01) or socket (socket:3) from list_ports.")] string port,
        [Description("What the device should reply: literal text such as PWR=ON\\r, or a regular expression when regex is true.")] string text,
        [Description("Treat text as a .NET regular expression (default false).")] bool regex = false,
        [Description("Ignore upper/lower case (default false).")] bool ignoreCase = false,
        [Description("Only look at what was received after this mark.")] long? sinceMark = null,
        [Description("How long to wait, in ms (default 2000, at most 60000).")] int timeoutMs = 2000,
        [Description("Fail if the reply took longer than this after the command it answers, in ms.")] int? maxReplyMs = null,
        [Description("The mark of the command the reply answers. Default: the last thing the program sent before the reply.")] long? replyToMark = null,
        [Description("Count only a reply from a real device connection (default false).")] bool real = false,
        CancellationToken cancel = default)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        if (maxReplyMs is < 1 or > PortExpect.MaxTimeoutMs) throw new McpException($"maxReplyMs is 1 to {PortExpect.MaxTimeoutMs}.");
        PortExpectResult r;
        try
        {
            r = await PortExpect.WaitAsync(io, Source(io, port), new PortExpectation
            {
                Dir = TrafficDir.Rx, Text = text, Regex = regex, IgnoreCase = ignoreCase, SinceMark = sinceMark,
                TimeoutMs = timeoutMs, RealOnly = real, MaxReplyMs = maxReplyMs, ReplyToMark = replyToMark
            }, cancel);
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        return new
        {
            passed = r.Passed, port = r.Source.Key, label = r.Source.Label, expected = text, regex,
            matched = r.Match.Matched ? SimText.Escape(r.Match.Text!) : null, groups = r.Match.Groups.Count > 0 ? r.Match.Groups : null,
            matchMark = r.Match.Matched ? r.Match.Entries[^1].Mark : (long?)null, matchTime = r.Match.Time, // the reply's last piece, so the next sinceMark skips all of it
            real = r.Real, from = r.Match.Matched ? r.From : null, replyMs = r.ReplyMs, replyTo = r.ReplyTo is { } c ? SimText.Escape(c.Text) : null,
            waitedMs = r.WaitedMs, mark = Mark, problem = r.Problem, receivedInstead = r.Passed ? null : r.Instead, note = r.Note
        };
    }

    private static TrafficSource Source(SlotIo io, string? name)
    {
        var src = PortTraffic.Find(io, name ?? "");
        if (src != null) return src;
        var ports = io.Ports.All.Select(p => p.Key).ToList();
        var socks = io.Sockets.All.Where(x => x.Closed == null).Select(x => $"socket:{x.Id}").ToList();
        throw new McpException($"Slot {io.Slot.Number} has no COM port or socket \"{name}\". "
            + (ports.Count + socks.Count == 0 ? "None is open: is the program running?" : "Open: " + string.Join(", ", ports.Concat(socks).Take(20)) + "."));
    }

    private static List<TrafficSource> AllSources(SlotIo io) =>
        io.Ports.All.Select(p => new TrafficSource("com", p.Key, p.Label, p.Traffic, p.Open, p, null))
            .Concat(io.Sockets.All.Select(x => PortTraffic.Find(io, $"socket:{x.Id}")).OfType<TrafficSource>()).ToList();

    private static TrafficDir? Direction(string? d) => (d ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "both" or "all" => null,
        "tx" or "sent" => TrafficDir.Tx,
        "rx" or "received" => TrafficDir.Rx,
        _ => throw new McpException("direction is tx, rx, or leave it out for both."),
    };

    // ------------------------------------------------------------------ simulators

    [McpServerTool(Name = "list_simulators", Title = "List device simulators", ReadOnly = true, Idempotent = true)]
    [Description("Lists the slot's device simulators (fake devices that answer the program's COM port or TCP/UDP connection with canned replies): id, name, kind (com, tcp, udp), what it is attached to, whether it is active, its live state and counters. Also the built-in profiles create_simulator can start from (projector, display, dsp, switcher) and the COM ports the program has open.")]
    public object ListSimulators([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        return new
        {
            slot, mark = Mark,
            simulators = io.Simulators.All.Select(h => DeviceEndpoints.SimDto(h, full: false)).ToList(),
            profiles = SimProfiles.All.Select(p => new { id = p.Id, name = p.Name, description = p.Description }).ToList(),
            ports = io.Ports.All.Select(p => p.Key).ToList(),
            max = SlotSimulators.MaxPerSlot,
        };
    }

    [McpServerTool(Name = "create_simulator", Title = "Create a device simulator", Destructive = false)]
    [Description("Creates a device simulator in the slot, from a built-in profile (projector, display, dsp, switcher: made-up plain-text protocols like PWR ON\\r → PWR=1\\r) and/or with your own rules, and attaches it to a COM port or a local TCP/UDP listener. A rule is {\"match\":\"PWR ON\\\\r\",\"reply\":\"PWR=1\\\\r\",\"delayMs\":50,\"set\":{\"power\":\"1\"}} with optional \"regex\":true and \"ignoreCase\":true; in a reply {1} is a regex group and {name} a state value. Saved with the slot like one made in the console. Returns the simulator (id, listenPort for tcp/udp). For a program that connects to a device's address, follow with add_redirect to sim:<id>.")]
    public object CreateSimulator(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Start from this built-in profile: projector, display, dsp or switcher. Leave out to start empty.")] string? profile = null,
        [Description("A name for it, e.g. Lobby projector.")] string? name = null,
        [Description("com (a COM port of the program), tcp or udp (listens on 127.0.0.1). Default com, or tcp when listenPort is given.")] string? kind = null,
        [Description("For com: the COM port to attach to, e.g. COM-01 or IP-ID-11/Slot-08/COM-01 (see list_ports).")] string? com = null,
        [Description("For tcp/udp: the local port to listen on (0 picks a free one).")] int? listenPort = null,
        [Description("Rules as a JSON array (see above). With a profile, these replace the profile's rules.")] string? rules = null,
        [Description("Starting state as a JSON object, e.g. {\"power\":\"0\",\"input\":\"HDMI1\"}.")] string? initialState = null,
        [Description("Texts it sends when the program opens the COM port or a client connects, as a JSON array of strings.")] string? onConnect = null,
        [Description("Timed messages as a JSON array of {\"everyMs\":5000,\"text\":\"HEARTBEAT\\\\r\"}.")] string? unsolicited = null)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var start = new SimDef();   // laid over field by field, so camelCase names such as initialState read the same as from the console
        if (!string.IsNullOrWhiteSpace(profile))
            start = SimProfiles.Create(profile.Trim().ToLowerInvariant()) ?? throw new McpException($"There's no profile called {profile}. Use projector, display, dsp or switcher.");
        var body = Body(name, kind ?? (listenPort != null && com == null ? "tcp" : null), com, listenPort, null, rules, initialState, onConnect, unsolicited);
        try
        {
            var def = DeviceEndpoints.ReadDef(body, start);
            var h = io.Simulators.Add(def);
            bridge.Note?.Invoke("simulator.add", $"Added the simulator “{h.Def.Name}” ({h.Def.Kind}) to slot {slot} (MCP)", slot);
            if (h.Error != null) io.Slot.Log("Warning", $"Simulator {h.Def.Name}: {h.Error}");
            return SimResult(io, h);
        }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "update_simulator", Title = "Change a device simulator's rules", Destructive = true)]
    [Description("Changes a simulator: its rules (a JSON array that replaces all of them), name, starting state, connect messages or timed messages. Fields you leave out stay as they are. Its live state is kept unless resetState. Use attach_simulator to change what it is attached to.")]
    public object UpdateSimulator(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The simulator's id or name (see list_simulators).")] string simulator,
        [Description("The new rules as a JSON array, replacing all of them (see create_simulator).")] string? rules = null,
        [Description("A new name.")] string? name = null,
        [Description("New starting state as a JSON object (the values reset_simulator goes back to).")] string? initialState = null,
        [Description("New connect messages, a JSON array of strings.")] string? onConnect = null,
        [Description("New timed messages, a JSON array of {\"everyMs\":..,\"text\":..}.")] string? unsolicited = null,
        [Description("Put the live state back to the starting values too (default false).")] bool resetState = false)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var existing = Sim(io, simulator);
        var body = Body(name, null, null, null, null, rules, initialState, onConnect, unsolicited);
        return Change(io, existing, body, resetState, $"Changed the simulator “{{0}}” of slot {slot} (MCP)");
    }

    [McpServerTool(Name = "attach_simulator", Title = "Attach a simulator to a COM port or listener", Destructive = true)]
    [Description("Attaches a simulator to one of the program's COM ports (com), or makes it listen on a local TCP or UDP port (listen) that the program connects to directly or through add_redirect. Also switches it on if it was detached. Returns the simulator with comActive (the program has the port open) or listenPort.")]
    public object AttachSimulator(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The simulator's id or name.")] string simulator,
        [Description("The COM port to attach to, e.g. COM-01 or IP-ID-11/Slot-08/COM-01.")] string? com = null,
        [Description("Instead of com: tcp or udp, to listen on 127.0.0.1.")] string? listen = null,
        [Description("With listen: the local port (0 or left out picks a free one).")] int port = 0)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var existing = Sim(io, simulator);
        JsonElement body;
        if (!string.IsNullOrWhiteSpace(com)) body = Body(null, "com", com.Trim(), null, true, null, null, null, null);
        else if (listen?.Trim().ToLowerInvariant() is "tcp" or "udp") body = Body(null, listen.Trim().ToLowerInvariant(), "", port, true, null, null, null, null);
        else throw new McpException("Give com (a COM port) or listen (tcp or udp).");
        return Change(io, existing, body, false, $"Attached the simulator “{{0}}” of slot {slot} to {(string.IsNullOrWhiteSpace(com) ? listen + " port " + port : com)} (MCP)");
    }

    [McpServerTool(Name = "detach_simulator", Title = "Detach a simulator", Destructive = true)]
    [Description("Detaches a simulator: it stops answering its COM port or listening, but is kept with its rules and state (attach_simulator switches it on again). Use delete_simulator to remove it.")]
    public object DetachSimulator([Description("Slot number, 1-based.")] int slot, [Description("The simulator's id or name.")] string simulator)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        return Change(io, Sim(io, simulator), Body(null, null, null, null, false, null, null, null, null), false, $"Detached the simulator “{{0}}” of slot {slot} (MCP)");
    }

    [McpServerTool(Name = "delete_simulator", Title = "Delete a simulator", Destructive = true)]
    [Description("Deletes a simulator from the slot (and from its saved settings).")]
    public object DeleteSimulator([Description("Slot number, 1-based.")] int slot, [Description("The simulator's id or name.")] string simulator)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var h = Sim(io, simulator);
        if (!io.Simulators.Remove(h.Def.Id)) throw new McpException("That simulator is already gone.");
        bridge.Note?.Invoke("simulator.remove", $"Removed the simulator “{h.Def.Name}” from slot {slot} (MCP)", slot);
        return new { deleted = h.Def.Id, name = h.Def.Name };
    }

    [McpServerTool(Name = "get_simulator_state", Title = "Get a simulator's state", ReadOnly = true, Idempotent = true)]
    [Description("A simulator's live state (power, input, levels...), how many messages matched a rule and how many didn't, its connections and its recent activity (what it received, replied and changed). Use it to check what the program told the device.")]
    public object GetSimulatorState([Description("Slot number, 1-based.")] int slot, [Description("The simulator's id or name.")] string simulator)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        return SimResult(io, Sim(io, simulator), activity: true);
    }

    [McpServerTool(Name = "set_simulator_state", Title = "Set a simulator's state", Destructive = true)]
    [Description("Sets one or more of a simulator's live state values, as if the device changed on its own (say the projector was switched off at the wall); later replies use the new values. Give key and value, or values as a JSON object.")]
    public object SetSimulatorState(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The simulator's id or name.")] string simulator,
        [Description("The state key, e.g. power.")] string? key = null,
        [Description("Its new value, e.g. 0.")] string? value = null,
        [Description("Several at once, as a JSON object, e.g. {\"power\":\"1\",\"input\":\"HDMI2\"}.")] string? values = null)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var h = Sim(io, simulator);
        var set = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(values))
        {
            try
            {
                foreach (var kv in JsonDocument.Parse(values).RootElement.EnumerateObject())
                    set[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString()! : kv.Value.ToString();
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new McpException("values must be a JSON object, like {\"power\":\"1\"}."); }
        }
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (value == null) throw new McpException("Give a value for " + key + ".");
            set[key.Trim()] = value;
        }
        if (set.Count == 0) throw new McpException("Give key and value, or values.");
        foreach (var kv in set) h.Engine.SetState(kv.Key, kv.Value);
        bridge.Note?.Invoke("simulator.edit", $"Set {string.Join(", ", set.Select(kv => kv.Key + "=" + kv.Value))} on the simulator “{h.Def.Name}” of slot {slot} (MCP)", slot);
        return SimResult(io, h);
    }

    [McpServerTool(Name = "reset_simulator", Title = "Reset a simulator's state", Destructive = true)]
    [Description("Puts a simulator's live state back to its starting values (use between test runs).")]
    public object ResetSimulator([Description("Slot number, 1-based.")] int slot, [Description("The simulator's id or name.")] string simulator)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var h = Sim(io, simulator);
        h.Engine.ResetState();
        bridge.Note?.Invoke("simulator.edit", $"Reset the state of the simulator “{h.Def.Name}” of slot {slot} (MCP)", slot);
        return SimResult(io, h);
    }

    private static SimHost Sim(SlotIo io, string? idOrName)
    {
        var q = (idOrName ?? "").Trim();
        if (q.Length > 0 && io.Simulators.Find(q) is { } h) return h;
        var all = io.Simulators.All;
        throw new McpException($"Slot {io.Slot.Number} has no simulator \"{q}\"."
            + (all.Count == 0 ? " It has none: create one with create_simulator." : " It has: " + string.Join(", ", all.Select(x => $"{x.Def.Name} ({x.Def.Id})")) + "."));
    }

    private object Change(SlotIo io, SimHost existing, JsonElement body, bool resetState, string noteFormat)
    {
        try
        {
            var def = DeviceEndpoints.ReadDef(body, existing.Def.Clone());
            var h = io.Simulators.Update(existing.Def.Id, def, resetState) ?? throw new McpException("That simulator is gone.");
            bridge.Note?.Invoke("simulator.edit", string.Format(CultureInfo.InvariantCulture, noteFormat, h.Def.Name), io.Slot.Number);
            if (h.Error != null) io.Slot.Log("Warning", $"Simulator {h.Def.Name}: {h.Error}");
            return SimResult(io, h);
        }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException) { throw new McpException(e.Message); }
    }

    /// <summary>A request body for <see cref="DeviceEndpoints.ReadDef"/>, from the tools' arguments. JSON arguments are checked here.</summary>
    private static JsonElement Body(string? name, string? kind, string? com, int? port, bool? enabled, string? rules, string? initialState, string? onConnect, string? unsolicited)
    {
        var o = new JsonObject();
        if (name != null) o["name"] = name;
        if (kind != null) o["kind"] = kind;
        if (com != null) o["com"] = com;
        if (port != null) o["port"] = port.Value;
        if (enabled != null) o["enabled"] = enabled.Value;
        void Json(string key, string? text, JsonValueKind want, string example)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            JsonNode? n;
            try { n = JsonNode.Parse(text); }
            catch (JsonException e) { throw new McpException($"{key} isn't valid JSON ({e.Message}). Example: {example}"); }
            if (n?.GetValueKind() != want) throw new McpException($"{key} must be a JSON {(want == JsonValueKind.Array ? "array" : "object")}. Example: {example}");
            o[key] = n;
        }
        Json("rules", rules, JsonValueKind.Array, "[{\"match\":\"PWR ON\\\\r\",\"reply\":\"PWR=1\\\\r\",\"set\":{\"power\":\"1\"}}]");
        Json("initialState", initialState, JsonValueKind.Object, "{\"power\":\"0\"}");
        Json("onConnect", onConnect, JsonValueKind.Array, "[\"READY\\\\r\"]");
        Json("unsolicited", unsolicited, JsonValueKind.Array, "[{\"everyMs\":5000,\"text\":\"HEARTBEAT\\\\r\"}]");
        return JsonSerializer.SerializeToElement(o);
    }

    private static object SimResult(SlotIo io, SimHost h, bool activity = false)
    {
        string? hint = null;
        if (!h.Def.Enabled) hint = "Detached: attach_simulator switches it on.";
        else if (h.Def.Kind == "com" && h.Def.Com.Length == 0) hint = "Not attached to a COM port yet: use attach_simulator.";
        else if (h.Def.Kind == "com" && !h.ComActive)
            hint = $"The program hasn't opened {h.Def.Com} (yet). Open COM ports: {(io.Ports.All.Count == 0 ? "none" : string.Join(", ", io.Ports.All.Select(p => p.Key)))}.";
        else if (h.Def.Kind != "com" && h.Listening)
            hint = $"Listening on 127.0.0.1:{h.ListenPort}. A program that connects to a device's address reaches it through add_redirect (to sim:{h.Def.Id}).";
        return new
        {
            simulator = DeviceEndpoints.SimDto(h, full: false),
            rules = h.Def.Rules.Count,
            activity = activity ? h.Engine.Recent().TakeLast(30).Select(a => new { time = a.Time, kind = a.Kind, text = a.Text }).ToList() : null,
            hint, mark = Mark,
        };
    }

    // ------------------------------------------------------------------ network redirects

    [McpServerTool(Name = "list_redirects", Title = "List network redirects", ReadOnly = true, Idempotent = true)]
    [Description("Lists the slot's network redirects (when the program connects to this address, connect to that one instead), and the simulators that listen on a TCP/UDP port and so can be a redirect's target.")]
    public object ListRedirects([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var io = P.Slot(slot).Io;
        return new
        {
            redirects = io.Redirects.List,
            simulators = io.Simulators.All.Where(h => h.Def.Kind != "com").Select(h => new { id = h.Def.Id, name = h.Def.Name, kind = h.Def.Kind, listenPort = h.ListenPort }).ToList(),
        };
    }

    [McpServerTool(Name = "add_redirect", Title = "Add a network redirect", Destructive = true)]
    [Description("Adds a network redirect: when the program connects to 'from' (host:port, or host for any port, * for any host), it connects to 'to' instead: a simulator (sim:<id or name>, or just the simulator's id or name) or another host:port. Applies to connections the program opens from now on (restart the slot with control_slot to make it reconnect). Saved with the slot.")]
    public object AddRedirect(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The address the program connects to, e.g. 192.168.1.50:23.")] string from,
        [Description("Where it should go instead: sim:<id or name>, a simulator's id or name, or host:port.")] string to,
        [Description("tcp, udp or any (default any).")] string proto = "any",
        [Description("An optional note.")] string? note = null)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        var target = (to ?? "").Trim();
        var simName = target.StartsWith("sim:", StringComparison.OrdinalIgnoreCase) ? target[4..].Trim() : target;
        if (io.Simulators.Find(simName) is { } h)
        {
            if (h.Def.Kind == "com") throw new McpException($"The simulator {h.Def.Name} answers a COM port; a redirect needs one that listens on TCP or UDP (attach_simulator with listen).");
            target = "sim:" + h.Def.Id;
        }
        else if (target.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) throw new McpException($"Slot {slot} has no simulator \"{simName}\".");
        try
        {
            var added = io.Redirects.Add(new RedirectEntry { From = from ?? "", To = target, Proto = proto ?? "any", Note = note ?? "" });
            bridge.Note?.Invoke("redirect.add", $"Slot {slot}: the program's connections to {added.From} now go to {added.To} (MCP)", slot);
            var (host, port) = NetworkRedirects.ParseEndpoint(added.From);
            var now = port is { } pn && host != "*" ? io.Redirects.Resolve(host, pn, added.Proto == "udp" ? "udp" : "tcp") : null;
            return new
            {
                redirect = added,
                goesTo = now == null ? null : now.Redirected ? $"{now.Host}:{now.Port}" : null,
                hint = now is { Redirected: false } ? "The target simulator isn't listening now, so connections would go to the real address. Attach it with listen." : null,
            };
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "remove_redirect", Title = "Remove a network redirect", Destructive = true)]
    [Description("Removes a network redirect by its id (see list_redirects).")]
    public object RemoveRedirect([Description("Slot number, 1-based.")] int slot, [Description("The redirect's id.")] string id)
    {
        bridge.Require(Perm.Simulator, slot);
        var io = P.Slot(slot).Io;
        bool removed;
        try { removed = io.Redirects.Remove((id ?? "").Trim()); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
        if (!removed) throw new McpException($"Slot {slot} has no redirect \"{id}\". See list_redirects.");
        bridge.Note?.Invoke("redirect.remove", $"Removed a network redirect of slot {slot} (MCP)", slot);
        return new { deleted = id };
    }
}
