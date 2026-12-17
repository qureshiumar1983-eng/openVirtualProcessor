using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Panels;

namespace OpenVP.Tests;

/// <summary>
/// The CIP device probe (Labs: cip-device-probe): <see cref="CipProbeManager"/>, its REST endpoints and its MCP tools, each driven against a
/// tiny fake processor on loopback (the test is the processor, OpenVP is the device).
/// </summary>
public static class CipProbeTests
{
    /// <summary>A fake Crestron processor: accepts one device, asks WhoAreYou, reads the sign-on, accepts (or refuses) it, then collects feedback.</summary>
    private sealed class FakeProcessor : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private TcpClient? _conn;
        private NetworkStream? _stream;
        private readonly object _writeGate = new();
        private readonly TaskCompletionSource _signedOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Port { get; }
        public uint? SignedOnAs { get; private set; }
        public byte SignOnFrame { get; private set; }
        public ConcurrentQueue<(JoinKey Key, object Value)> Received { get; } = new();
        public volatile bool Closed;

        public FakeProcessor(bool accept = true)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    _conn = await _listener.AcceptTcpClientAsync();
                    _stream = _conn.GetStream();
                    Send(Cip.WhoAreYouPacket());
                    var (t, p) = await Read() ?? throw new IOException("closed before the sign-on");
                    SignOnFrame = t;
                    SignedOnAs = Cip.DecodeConnectIpId(t, p);
                    Send(accept ? Cip.ConnectOk(SignedOnAs ?? 0) : Cip.ConnectRefused());
                    _signedOn.TrySetResult();
                    while (await Read() is var (type, payload))
                        if (Cip.DecodeJoin(type, payload) is var (k, v)) Received.Enqueue((k, v));
                }
                catch { }
                finally { Closed = true; _signedOn.TrySetResult(); }
            });
        }

        public void WaitSignedOn() => Assert.True(_signedOn.Task.Wait(5000), "the device signed on");

        public void Send(byte[] packet) { lock (_writeGate) _stream!.Write(packet); }

        public void Hangup() { try { _conn?.Close(); } catch { } }

        private async Task<(byte, byte[])?> Read()
        {
            var h = new byte[3];
            try { await _stream!.ReadExactlyAsync(h); } catch { return null; }
            var payload = new byte[(h[1] << 8) | h[2]];
            await _stream!.ReadExactlyAsync(payload);
            return (h[0], payload);
        }

        public void Dispose() { Hangup(); _listener.Stop(); }
    }

    // ------------------------------------------------------------------ the manager

    [Test]
    public static void Manager_starts_a_probe_records_commands_sends_feedback_and_removes_it()
    {
        var on = true;
        using var proc = new FakeProcessor();
        using var m = new CipProbeManager(() => on);

        var p = m.StartAsync("127.0.0.1", proc.Port, 0x2A, longSignOn: true, "test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.Equal("registered", p.State, "accepted: " + p);
        Assert.Equal("2A", p.IpId, "IP ID shown in hex");
        proc.WaitSignedOn();
        Assert.Equal((uint?)0x2A, proc.SignedOnAs, "signed on as the IP ID asked for");
        Assert.Equal(Cip.ConnectRequest, proc.SignOnFrame, "long form is frame 0x01");

        // The processor drives the device; the probe records it, in order, with sequence numbers to page by.
        proc.Send(Cip.Serial(1, "rtsp://10.0.0.5/live.sdp"));
        proc.Send(Cip.Digital(3, true));
        proc.Send(Cip.Analog(4, 1234));
        proc.Send(Cip.Frame(0x42, 0xCA, 0xFE));
        Assert.Eventually(() => m.Get(p.Id)!.Records >= 4, "four records");
        var page = m.Records(p.Id, 0, 100)!;
        Assert.Equal(4, page.Records.Count, "all four");
        Assert.Equal("s1", page.Records[0].Join, "serial first");
        Assert.Equal("rtsp://10.0.0.5/live.sdp", page.Records[0].Value, "serial value");
        Assert.Equal("true", page.Records[1].Value, "digital shown as true");
        Assert.Equal("1234", page.Records[2].Value, "analog value");
        Assert.True(page.Records[3].Join == null && page.Records[3].Hex == "CAFE" && page.Records[3].FrameType == "42", "unknown frame kept raw");
        Assert.True(page.Log.Any(l => l.Contains("unknown frame type 42")), "and logged: " + string.Join(" | ", page.Log));
        Assert.Equal(3, page.CommandJoins.Count, "three command joins");
        Assert.Equal(page.Records[^1].Seq, page.Next, "next is the last seq");
        Assert.Equal(0, m.Records(p.Id, page.Next, 100)!.Records.Count, "nothing after next");
        Assert.Equal(2, m.Records(p.Id, 0, 2)!.Records.Count, "max is honoured");

        // Feedback goes to the processor and is recorded as to-processor.
        m.SendJoin(p.Id, new JoinKey(SigKind.Analog, 2), (ushort)7).GetAwaiter().GetResult();
        m.SendJoin(p.Id, new JoinKey(SigKind.Digital, 5), SigValue.True).GetAwaiter().GetResult();
        Assert.Eventually(() => proc.Received.Count >= 2, "the processor received both feedback joins");
        Assert.True(proc.Received.Contains((new JoinKey(SigKind.Analog, 2), (object)(ushort)7)), "analog 2 = 7");
        Assert.True(m.Records(p.Id, page.Next, 100)!.Records.All(r => r.Direction == "to-processor"), "feedback recorded as sent");

        Assert.True(m.Remove(p.Id), "removed");
        Assert.True(m.Get(p.Id) == null, "gone from the list");
        Assert.Eventually(() => proc.Closed, "the processor sees the device disconnect");
        Assert.True(!m.Remove(p.Id), "removing twice says no");
    }

    [Test]
    public static void Manager_refuses_when_switched_off_and_checks_its_input()
    {
        var on = false;
        using var m = new CipProbeManager(() => on);
        Assert.Throws<InvalidOperationException>(() => m.StartAsync("127.0.0.1", 41794, 0x11, true, "test", TimeSpan.Zero).GetAwaiter().GetResult());
        on = true;
        Assert.Throws<ArgumentException>(() => m.StartAsync("", 41794, 0x11, true, "test", TimeSpan.Zero).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => m.StartAsync("127.0.0.1", 0, 0x11, true, "test", TimeSpan.Zero).GetAwaiter().GetResult());
        Assert.Throws<ArgumentException>(() => m.StartAsync("127.0.0.1", 41794, 0x02, true, "test", TimeSpan.Zero).GetAwaiter().GetResult());
        Assert.Equal(0, m.List().Count, "nothing kept");

        Assert.True(CipProbeManager.TryIpId("0x1f", out var id) && id == 0x1F, "0x prefix");
        Assert.True(CipProbeManager.TryIpId("11", out id) && id == 0x11, "plain hex");
        Assert.True(!CipProbeManager.TryIpId("FF", out _) && !CipProbeManager.TryIpId("zz", out _), "FF and junk refused");

        Assert.True(CipProbeManager.TryJoin(null, "so5.a2", null, out var k, out _) && k == new JoinKey(SigKind.Analog, 2, 5), "short form with a smart object");
        Assert.True(CipProbeManager.TryJoin("serial", "7", "", out k, out _) && k == new JoinKey(SigKind.Serial, 7), "kind and number");
        Assert.True(!CipProbeManager.TryJoin("digital", "0", null, out _, out _) && !CipProbeManager.TryJoin(null, "x9", null, out _, out _), "join 0 and junk refused");

        Assert.True(CipProbeManager.TryValue(SigKind.Digital, "High", out var v, out _) && (bool)v, "digital high");
        Assert.True(CipProbeManager.TryValue(SigKind.Analog, "65535", out v, out _) && (ushort)v == 65535, "analog max");
        Assert.True(!CipProbeManager.TryValue(SigKind.Analog, "70000", out _, out _) && !CipProbeManager.TryValue(SigKind.Digital, "maybe", out _, out _), "out of range refused");
    }

    // Sub-packets an RMC4 sent OpenVP's probe signed on as a DM-NVX-360 (tools/CipProbeSweep runs, docs/devices/dm-nvx-joins.md).
    private static List<(JoinKey key, object value)> DecodeDevice(byte type, string subPacketsHex, List<(byte, byte[])>? unknown = null) =>
        Cip.Decode(type, Convert.FromHexString("0000" + subPacketsHex), unknown, components: true);

    [Test]
    public static void Component_sub_packets_decode_as_component_joins_for_a_device_but_not_for_a_panel()
    {
        var a = DecodeDevice(Cip.Data, "08200105140000040B");                       // SourceTransmit.RtspPort = 1035
        Assert.Equal("c01.a1", a.Single().key.ToString(), "one-byte component, analog");
        Assert.Equal((ushort)1035, (ushort)a.Single().value, "analog value");

        var d = DecodeDevice(Cip.Data, "06200103000280");                            // SourceTransmit.ResetStatistics, low
        Assert.True(d.Single().key == new JoinKey(SigKind.Digital, 3) { Component = "c01" } && !(bool)d.Single().value, "digital low");

        var n = DecodeDevice(Cip.Data, "0B2012082001051400630463");                  // DmNaxRouting.DmNaxTransmit.TxCompensation
        Assert.Equal("c12.c01.a100", n.Single().key.ToString(), "nested components");

        var x = DecodeDevice(Cip.Data, "0941000003E803007E84");                      // XioRouting.EnableNaxAudioFollowsVideo, low
        Assert.Equal("x3E8.d1151", x.Single().key.ToString(), "four-byte component, digital");

        var s = DecodeDevice(Cip.SerialData, "0015351200113521000D3400CC03733132382D74657374"); // DmNaxReceive.SessionName
        Assert.Equal("c12.c21.s205", s.Single().key.ToString(), "nested serial in an extended frame");
        Assert.Equal("s128-test", (string)s.Single().value, "serial text");

        var unknown = new List<(byte, byte[])>();
        Assert.Equal(0, Cip.Decode(Cip.Data, Convert.FromHexString("000008200105140000040B"), unknown).Count, "a panel does not decode components");
        Assert.Equal((byte)0x20, unknown.Single().Item1, "... it reports them as unknown, as before");
    }

    [Test]
    public static void Component_joins_encode_to_the_bytes_the_processor_sends()
    {
        static string Sub(byte[] frame) => Convert.ToHexString(frame[5..]); // after type, length and the two zero bytes
        Assert.Equal("08200105140000040B", Sub(Cip.Encode(new JoinKey(SigKind.Analog, 1) { Component = "c01" }, (ushort)1035)), "analog");
        Assert.Equal("06200103000280", Sub(Cip.Encode(new JoinKey(SigKind.Digital, 3) { Component = "c01" }, false)), "digital");
        Assert.Equal("0B2012082001051400630463", Sub(Cip.Encode(new JoinKey(SigKind.Analog, 100) { Component = "c12.c01" }, (ushort)1123)), "nested");
        Assert.Equal("0941000003E803007E84", Sub(Cip.Encode(new JoinKey(SigKind.Digital, 1151) { Component = "x3E8" }, false)), "four-byte");
        var serial = Cip.Encode(new JoinKey(SigKind.Serial, 205) { Component = "c12.c21" }, "s128-test");
        Assert.Equal(Cip.SerialData, serial[0], "serial goes in an extended frame");
        Assert.Equal("0015351200113521000D3400CC03733132382D74657374", Sub(serial), "nested serial");

        Assert.True(CipProbeManager.TryJoin(null, "C6.a21", null, out var k, out _) && k == new JoinKey(SigKind.Analog, 21) { Component = "c06" }, "short form, written as decoded");
        Assert.True(CipProbeManager.TryJoin("digital", "1151", null, out k, out _, "x3e8") && k.ToString() == "x3E8.d1151", "component given apart");
        Assert.True(!CipProbeManager.TryJoin(null, "c100.d1", null, out _, out var err) && err!.Contains("component"), "one-byte ID over FF refused");
    }

    [Test]
    public static void Manager_reports_refused_and_failed_connections_and_stops_everything_when_switched_off()
    {
        var on = true;
        using var refusing = new FakeProcessor(accept: false);
        using var m = new CipProbeManager(() => on);
        var r = m.StartAsync("127.0.0.1", refusing.Port, 0x11, longSignOn: false, "test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.Equal("refused", r.State, "refused: " + r);
        refusing.WaitSignedOn();
        Assert.Equal(Cip.ConnectRequestAlt, refusing.SignOnFrame, "short form is frame 0x0A");

        // Nothing listens on this port: the probe fails, and says why.
        var free = new TcpListener(IPAddress.Loopback, 0); free.Start(); var deadPort = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        var f = m.StartAsync("127.0.0.1", deadPort, 0x12, true, "test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.Equal("failed", f.State, "failed: " + f);
        Assert.True(!string.IsNullOrEmpty(f.Ended), "with a reason");
        Assert.Throws<InvalidOperationException>(() => m.SendJoin(f.Id, new JoinKey(SigKind.Digital, 1), SigValue.True).GetAwaiter().GetResult());

        using var live = new FakeProcessor();
        var l = m.StartAsync("127.0.0.1", live.Port, 0x13, true, "test", TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.Equal("registered", l.State, "a live one");
        Assert.Equal(3, m.List().Count, "three listed");

        // The processor hangs up: the probe stays listed, ended, with what it recorded.
        live.Hangup();
        Assert.Eventually(() => m.Get(l.Id)!.State == "ended", "ended when the processor closes");

        on = false;
        m.RemoveAll("switched off");
        Assert.Equal(0, m.List().Count, "all removed when switched off");
    }

    // ------------------------------------------------------------------ REST

    [Test]
    public static void Rest_probe_needs_the_labs_switch_and_drives_a_processor()
    {
        using var s = new OpsTestServer();
        using var proc = new FakeProcessor();

        var list = s.Get("/api/cip-probes");
        Assert.Equal(200, list.Status, "listed");
        Assert.True(!list.Json.GetProperty("labsOn").GetBoolean(), "off by default");
        Assert.Equal(409, s.Post("/api/cip-probes", new { host = "127.0.0.1", port = proc.Port, ipId = "11" }).Status, "refused while off");

        Assert.Equal(200, s.Put("/api/labs/cip-device-probe", new { enabled = true }).Status, "switch on");
        Assert.Equal(400, s.Post("/api/cip-probes", new { host = "127.0.0.1", port = proc.Port, ipId = "zz" }).Status, "bad IP ID");
        Assert.Equal(400, s.Post("/api/cip-probes", new { host = "127.0.0.1", port = proc.Port, ipId = "11", signOn = "medium" }).Status, "bad sign-on form");

        var start = s.Post("/api/cip-probes", new { host = "127.0.0.1", port = proc.Port, ipId = "11" });
        Assert.Equal(200, start.Status, "started: " + start.Text);
        Assert.Equal("registered", start.Json.GetProperty("state").GetString(), "registered");
        var id = start.Json.GetProperty("id").GetString()!;
        proc.WaitSignedOn();

        proc.Send(Cip.Serial(2, "hello"));
        Assert.Eventually(() => s.Get($"/api/cip-probes/{id}").Json.GetProperty("records").GetArrayLength() == 1, "the command shows up");
        var page = s.Get($"/api/cip-probes/{id}?since=0&max=10").Json;
        Assert.Equal("s2", page.GetProperty("records")[0].GetProperty("join").GetString(), "join name");
        Assert.Equal("from-processor", page.GetProperty("records")[0].GetProperty("direction").GetString(), "direction");
        Assert.Equal("s2", page.GetProperty("commandJoins")[0].GetProperty("join").GetString(), "command joins");

        Assert.Equal(200, s.Post($"/api/cip-probes/{id}/joins", new { kind = "digital", join = 9, value = true }).Status, "send digital (JSON bool)");
        Assert.Equal(200, s.Post($"/api/cip-probes/{id}/joins", new { join = "a3", value = "42" }).Status, "send analog (short form)");
        Assert.Equal(400, s.Post($"/api/cip-probes/{id}/joins", new { kind = "analog", join = 3, value = "loud" }).Status, "bad value");
        Assert.Equal(404, s.Post("/api/cip-probes/999/joins", new { kind = "digital", join = 1, value = true }).Status, "no such probe");
        Assert.Eventually(() => proc.Received.Count >= 2, "the processor got both");
        Assert.True(proc.Received.Contains((new JoinKey(SigKind.Digital, 9), (object)true)) && proc.Received.Contains((new JoinKey(SigKind.Analog, 3), (object)(ushort)42)), "the right joins");

        Assert.Equal(1, s.Get("/api/cip-probes").Json.GetProperty("probes").GetArrayLength(), "one probe listed");

        // Switching Labs off stops and removes every probe.
        Assert.Equal(200, s.Put("/api/labs/cip-device-probe", new { enabled = false }).Status, "switch off");
        Assert.Eventually(() => proc.Closed, "the probe disconnected");
        Assert.Equal(0, s.Get("/api/cip-probes").Json.GetProperty("probes").GetArrayLength(), "and is gone");
        Assert.Equal(404, s.Get($"/api/cip-probes/{id}").Status, "its records too");
        Assert.Equal(404, s.Delete($"/api/cip-probes/{id}").Status, "nothing to delete");
    }

    [Test]
    public static void Rest_probe_is_admin_only()
    {
        using var s = new OpsTestServer();
        Assert.Equal(200, s.Put("/api/labs/cip-device-probe", new { enabled = true }).Status, "switch on");
        var token = s.Post("/api/tokens", new { name = "op", scope = "operator" }).Json.GetProperty("token").GetString()!;
        foreach (var (method, path) in new[] { (HttpMethod.Get, "/api/cip-probes"), (HttpMethod.Post, "/api/cip-probes"), (HttpMethod.Get, "/api/cip-probes/1"), (HttpMethod.Post, "/api/cip-probes/1/joins"), (HttpMethod.Delete, "/api/cip-probes/1") })
        {
            var req = new HttpRequestMessage(method, s.Url + path);
            if (method == HttpMethod.Post) req.Content = new StringContent("{\"host\":\"127.0.0.1\",\"ipId\":\"11\"}", System.Text.Encoding.UTF8, "application/json");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(403, (int)s.Http.Send(req).StatusCode, $"an operator can't {method} {path}");
        }
    }

    // ------------------------------------------------------------------ MCP

    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    [Test]
    public static void Mcp_probe_tools_start_read_send_and_stop()
    {
        using var s = new OpsTestServer();
        using var proc = new FakeProcessor();
        using var c = Connect(s, s.Key);

        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "list_cip_probes", "start_cip_probe", "read_cip_probe", "send_cip_probe_join", "stop_cip_probe" })
            Assert.True(tools.Contains(t), "tool " + t);

        Assert.True(!Call(c, "list_cip_probes", new()).Json.GetProperty("labsOn").GetBoolean(), "off by default");
        var off = Call(c, "start_cip_probe", new() { ["host"] = "127.0.0.1", ["ipId"] = "11", ["port"] = proc.Port });
        Assert.True(off.IsError && off.Text.Contains("Labs"), "refused while off, and says where to switch it on: " + off.Text);

        Assert.Equal(200, s.Put("/api/labs/cip-device-probe", new { enabled = true }).Status, "switch on");
        var start = Call(c, "start_cip_probe", new() { ["host"] = "127.0.0.1", ["ipId"] = "0x21", ["port"] = proc.Port });
        Assert.True(!start.IsError, "started: " + start.Text);
        Assert.Equal("registered", start.Json.GetProperty("probe").GetProperty("state").GetString(), "registered");
        var id = start.Json.GetProperty("probe").GetProperty("id").GetString()!;
        proc.WaitSignedOn();
        Assert.Equal((uint?)0x21, proc.SignedOnAs, "signed on as 21");

        proc.Send(Cip.Digital(12, true));
        proc.Send(Cip.SmartAnalog(4, 1, 99));
        (bool IsError, string Text, JsonElement Json) read = default;
        Assert.Eventually(() => (read = Call(c, "read_cip_probe", new() { ["id"] = id })).Json.GetProperty("records").GetArrayLength() == 2, "both commands read");
        Assert.Equal("d12", read.Json.GetProperty("records")[0].GetProperty("join").GetString(), "digital");
        Assert.Equal("so4.a1", read.Json.GetProperty("records")[1].GetProperty("join").GetString(), "smart object analog");
        var next = read.Json.GetProperty("next").GetInt64();
        Assert.Equal(0, Call(c, "read_cip_probe", new() { ["id"] = id, ["since"] = next }).Json.GetProperty("records").GetArrayLength(), "nothing newer");

        Assert.True(!Call(c, "send_cip_probe_join", new() { ["id"] = id, ["join"] = "s4", ["value"] = "ready" }).IsError, "send serial");
        Assert.True(Call(c, "send_cip_probe_join", new() { ["id"] = id, ["join"] = "7", ["value"] = "1" }).IsError, "a bare number needs a kind");
        Assert.True(!Call(c, "send_cip_probe_join", new() { ["id"] = id, ["join"] = "7", ["kind"] = "digital", ["value"] = "1" }).IsError, "with a kind");
        Assert.Eventually(() => proc.Received.Count >= 2, "the processor got both");
        Assert.True(proc.Received.Contains((new JoinKey(SigKind.Serial, 4), (object)"ready")), "serial 4 = ready");

        var stop = Call(c, "stop_cip_probe", new() { ["id"] = id });
        Assert.True(!stop.IsError, "stopped: " + stop.Text);
        Assert.Eventually(() => proc.Closed, "disconnected");
        Assert.True(Call(c, "read_cip_probe", new() { ["id"] = id }).IsError, "gone");
    }

    [Test]
    public static void Mcp_probe_tools_need_admin()
    {
        using var s = new OpsTestServer();
        Assert.Equal(200, s.Put("/api/labs/cip-device-probe", new { enabled = true }).Status, "switch on");
        var token = s.Post("/api/tokens", new { name = "op", scope = "operator" }).Json.GetProperty("token").GetString()!;
        using var c = Connect(s, token);
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
                 {
                     ("list_cip_probes", new()), ("start_cip_probe", new() { ["host"] = "127.0.0.1", ["ipId"] = "11" }), ("read_cip_probe", new() { ["id"] = "1" }),
                     ("send_cip_probe_join", new() { ["id"] = "1", ["join"] = "d1", ["value"] = "1" }), ("stop_cip_probe", new() { ["id"] = "1" })
                 })
        {
            var r = Call(c, tool, args);
            Assert.True(r.IsError && r.Text.Contains("Admin"), $"{tool} refused for an operator: {r.Text}");
        }
    }
}
