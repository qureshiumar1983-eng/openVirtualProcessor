using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The device-side MCP tools (ports, traffic, COM RX, TX assertions, simulators, redirects) against a real server, and the core helpers behind them.</summary>
public static class McpDevicesTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
        });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    // A SIMPL Windows program: panel button d1 (src2_press) sends "INPUT HDMI2\r" out of processor COM 1; what COM 1 receives is
    // shown on the panel as serial feedback s1 (signal rx). The sample's openvp.json gives the panel (symbol 21) IP ID 03.
    internal const string Program =
        "[\nObjTp=Hd\nPgmNm=DeviceTest\n]\n[\nObjTp=Sm\nH=1\nSmC=1\nNm=Central Control Modules\n]\n" +
        "[\nObjTp=Sm\nH=21\nSmC=6840\nNm=XPanel 2.0 Smart Graphics\nDvH=589\nPrH=1\nn1I=1\nn2I=0\nn3I=1\nn1O=1\nn2O=0\nn3O=0\nmI=2\nI1=20\nI2=22\nmO=1\nO1=20\n]\n" +
        "[\nObjTp=Sm\nH=42\nSmC=0\nNm=Serial Send\nmI=1\nI1=20\nmO=1\nO1=21\nmP=1\nP1=\"INPUT HDMI2\\x0D\"\n]\n" +
        "[\nObjTp=Sm\nH=8\nSmC=6581\nNm=CP4 COM\nDvH=516\nPrH=1\n]\n" +
        "[\nObjTp=Sm\nH=9\nSmC=6301\nNm=COM 2-Way Serial Driver\nDvH=518\nPrH=8\nn1I=5\nn1O=3\nmI=5\nmO=3\nI1=21\nO1=22\n]\n" +
        "[\nObjTp=Dv\nNm=COM 2-Way Serial Driver\nH=518\nPrH=517\nAd=01\nSmH=9\n]\n" +
        "[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n[\nObjTp=Sg\nH=20\nNm=src2_press\n]\n[\nObjTp=Sg\nH=21\nNm=tx\n]\n[\nObjTp=Sg\nH=22\nNm=rx\n]\n";

    private const string Com = "CP4 COM/COM-01";

    [Test]
    public static void Mcp_press_expects_tx_simulator_replies_and_rx_drives_feedback()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1, "DeviceTest.smw", Program);
        using var c = Connect(s, s.Key);

        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "list_ports", "read_port_traffic", "send_port_rx", "expect_port_tx", "list_simulators", "create_simulator", "update_simulator",
                     "attach_simulator", "detach_simulator", "delete_simulator", "get_simulator_state", "set_simulator_state", "reset_simulator",
                     "add_redirect", "list_redirects", "remove_redirect" })
            Assert.True(tools.Contains(t), "tool " + t);

        // The port is listed, going nowhere yet.
        var ports = Call(c, "list_ports", new() { ["slot"] = 1 });
        Assert.True(!ports.IsError, "list_ports: " + ports.Text);
        var port = ports.Json.GetProperty("comPorts").EnumerateArray().Single(p => p.GetProperty("port").GetString() == Com);
        Assert.True(port.GetProperty("goesTo").GetString()!.StartsWith("nothing"), "no simulator yet: " + ports.Text);

        // A projector simulator on COM-01, from the built-in profile.
        var sim = Call(c, "create_simulator", new() { ["slot"] = 1, ["profile"] = "projector", ["name"] = "Proj", ["com"] = "COM-01" });
        Assert.True(!sim.IsError && sim.Json.GetProperty("simulator").GetProperty("comActive").GetBoolean(), "attached to the open port: " + sim.Text);
        var simId = sim.Json.GetProperty("simulator").GetProperty("id").GetString()!;
        ports = Call(c, "list_ports", new() { ["slot"] = 1 });
        Assert.True(ports.Text.Contains("simulator Proj"), "list_ports says where the port goes: " + ports.Text);
        var mark = ports.Json.GetProperty("mark").GetInt64();

        // Press -> the program sends INPUT HDMI2\r -> the simulator answers -> the feedback shows it.
        var press = Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "src2_press" });
        Assert.True(!press.IsError, "press: " + press.Text);
        var tx = Call(c, "expect_port_tx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "INPUT HDMI2\\r", ["sinceMark"] = mark });
        Assert.True(!tx.IsError && tx.Json.GetProperty("passed").GetBoolean(), "the press sent the command: " + tx.Text);
        Assert.Equal("INPUT HDMI2\\r", tx.Json.GetProperty("matched").GetString(), "the match, escaped");
        var re = Call(c, "expect_port_tx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = @"INPUT (HDMI\d)\r", ["regex"] = true, ["sinceMark"] = mark });
        Assert.Equal("HDMI2", re.Json.GetProperty("groups")[0].GetString(), "regex groups: " + re.Text);
        var wrong = Call(c, "expect_port_tx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "INPUT HDMI3\\r", ["sinceMark"] = mark, ["timeoutMs"] = 200 });
        Assert.True(!wrong.Json.GetProperty("passed").GetBoolean(), "a different command fails: " + wrong.Text);
        Assert.True(wrong.Json.GetProperty("sentInstead").EnumerateArray().Any(x => x.GetString() == "INPUT HDMI2\\r"), "and says what was sent: " + wrong.Text);
        var later = Call(c, "expect_port_tx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "INPUT HDMI2\\r", ["sinceMark"] = tx.Json.GetProperty("mark").GetInt64() + 1000, ["timeoutMs"] = 100 });
        Assert.True(!later.Json.GetProperty("passed").GetBoolean(), "sinceMark hides older traffic: " + later.Text);

        var fb = Call(c, "wait_for_signal", new() { ["slot"] = 1, ["signal"] = "rx", ["expected"] = "INPUT=HDMI2\r", ["timeoutMs"] = 2000 });
        Assert.True(fb.Json.GetProperty("passed").GetBoolean(), "the simulator's reply reached the feedback: " + fb.Text);
        var state = Call(c, "get_simulator_state", new() { ["slot"] = 1, ["simulator"] = "Proj" });
        Assert.Equal("HDMI2", state.Json.GetProperty("simulator").GetProperty("state").GetProperty("input").GetString(), "the simulator's state followed: " + state.Text);

        var traffic = Call(c, "read_port_traffic", new() { ["slot"] = 1, ["port"] = "COM-01", ["sinceMark"] = mark, ["hex"] = true });
        var entries = traffic.Json.GetProperty("entries").EnumerateArray().ToList();
        Assert.True(entries.Any(e => e.GetProperty("dir").GetString() == "tx" && e.GetProperty("text").GetString() == "INPUT HDMI2\\r" && e.GetProperty("hex").GetString()!.EndsWith("0D")), "tx with hex: " + traffic.Text);
        Assert.True(entries.Any(e => e.GetProperty("dir").GetString() == "rx" && e.GetProperty("origin").GetString() == "simulator"), "rx from the simulator: " + traffic.Text);
        Assert.True(entries.Select(e => e.GetProperty("mark").GetInt64()).All(m => m > mark), "only entries after the mark");
        var all = Call(c, "read_port_traffic", new() { ["slot"] = 1, ["sinceMark"] = mark, ["direction"] = "rx" });
        Assert.True(all.Json.GetProperty("entries").EnumerateArray().All(e => e.GetProperty("dir").GetString() == "rx" && e.GetProperty("port").GetString() == Com), "every port, rx only: " + all.Text);
        Assert.True(Call(c, "read_port_traffic", new() { ["slot"] = 1, ["port"] = "COM-01", ["since"] = "1m" }).Json.GetProperty("entries").GetArrayLength() >= 2, "since as how long ago");

        // RX typed in by the assistant drives the program.
        var rx = Call(c, "send_port_rx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "INPUT=HDMI4\\r" });
        Assert.True(!rx.IsError, "send_port_rx: " + rx.Text);
        Assert.True(rx.Json.GetProperty("changes").EnumerateArray().Any(x => x.GetProperty("signal").GetString() == "rx" && x.GetProperty("after").GetString() == "INPUT=HDMI4\r"), "the program received it: " + rx.Text);
        Assert.True(Call(c, "send_port_rx", new() { ["slot"] = 1, ["port"] = "COM-09", ["text"] = "x" }).IsError, "an unknown port is an error");

        // State by hand, reset.
        var set = Call(c, "set_simulator_state", new() { ["slot"] = 1, ["simulator"] = simId, ["values"] = "{\"power\":\"1\",\"lamp\":\"99\"}" });
        Assert.Equal("99", set.Json.GetProperty("simulator").GetProperty("state").GetProperty("lamp").GetString(), "set state: " + set.Text);
        var reset = Call(c, "reset_simulator", new() { ["slot"] = 1, ["simulator"] = simId });
        Assert.Equal("1234", reset.Json.GetProperty("simulator").GetProperty("state").GetProperty("lamp").GetString(), "reset state: " + reset.Text);

        // New rules: the next press gets the new reply.
        var upd = Call(c, "update_simulator", new() { ["slot"] = 1, ["simulator"] = simId, ["rules"] = "[{\"match\":\"INPUT HDMI2\\\\r\",\"reply\":\"OK2\\\\r\"}]" });
        Assert.True(!upd.IsError && upd.Json.GetProperty("rules").GetInt32() == 1, "rules replaced: " + upd.Text);
        Assert.True(Call(c, "update_simulator", new() { ["slot"] = 1, ["simulator"] = simId, ["rules"] = "[{\"match\":\"(\",\"regex\":true}]" }).IsError, "a bad regex is refused");
        Assert.True(Call(c, "update_simulator", new() { ["slot"] = 1, ["simulator"] = simId, ["rules"] = "not json" }).IsError, "bad JSON is refused");
        Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "src2_press" });
        Assert.True(Call(c, "wait_for_signal", new() { ["slot"] = 1, ["signal"] = "rx", ["expected"] = "OK2\r" }).Json.GetProperty("passed").GetBoolean(), "the new rule answered");

        // Detached, it stays quiet; attached again, it answers.
        var det = Call(c, "detach_simulator", new() { ["slot"] = 1, ["simulator"] = simId });
        Assert.True(!det.IsError && !det.Json.GetProperty("simulator").GetProperty("enabled").GetBoolean(), "detached: " + det.Text);
        Call(c, "send_port_rx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "cleared" });
        Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "src2_press" });
        Assert.True(!Call(c, "wait_for_signal", new() { ["slot"] = 1, ["signal"] = "rx", ["expected"] = "OK2\r", ["timeoutMs"] = 300 }).Json.GetProperty("passed").GetBoolean(), "a detached simulator doesn't answer");
        var att = Call(c, "attach_simulator", new() { ["slot"] = 1, ["simulator"] = simId, ["com"] = Com });
        Assert.True(!att.IsError && att.Json.GetProperty("simulator").GetProperty("comActive").GetBoolean(), "attached again: " + att.Text);

        // A TCP simulator behind a redirect.
        var net = Call(c, "create_simulator", new() { ["slot"] = 1, ["profile"] = "display", ["name"] = "Disp", ["kind"] = "tcp", ["listenPort"] = 0 });
        Assert.True(!net.IsError && net.Json.GetProperty("simulator").GetProperty("listening").GetBoolean(), "tcp simulator listens: " + net.Text);
        var listenPort = net.Json.GetProperty("simulator").GetProperty("listenPort").GetInt32();
        var red = Call(c, "add_redirect", new() { ["slot"] = 1, ["from"] = "192.168.1.50:23", ["to"] = "Disp", ["proto"] = "tcp" });
        Assert.True(!red.IsError && red.Json.GetProperty("goesTo").GetString() == $"127.0.0.1:{listenPort}", "redirect resolves to the simulator: " + red.Text);
        Assert.True(Call(c, "add_redirect", new() { ["slot"] = 1, ["from"] = "10.0.0.1:23", ["to"] = "Proj" }).IsError, "a COM simulator can't be a redirect target");
        var redId = red.Json.GetProperty("redirect").GetProperty("id").GetString()!;
        Assert.Equal(1, Call(c, "list_redirects", new() { ["slot"] = 1 }).Json.GetProperty("redirects").GetArrayLength(), "listed");
        Assert.True(!Call(c, "remove_redirect", new() { ["slot"] = 1, ["id"] = redId }).IsError, "removed");
        Assert.Equal(0, s.P.Slot(1).Io.Redirects.List.Count, "really removed");

        Assert.Equal(2, Call(c, "list_simulators", new() { ["slot"] = 1 }).Json.GetProperty("simulators").GetArrayLength(), "two simulators");
        Assert.True(!Call(c, "delete_simulator", new() { ["slot"] = 1, ["simulator"] = "Disp" }).IsError, "delete by name");
        Assert.True(File.ReadAllText(Path.Combine(s.P.Slot(1).Io.Folder, "simulators.json")).Contains("OK2"), "saved like the console's");

        // Permissions: a read-only token reads but can't inject or manage.
        var token = s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!;
        using var ro = Connect(s, token);
        Assert.True(!Call(ro, "list_ports", new() { ["slot"] = 1 }).IsError, "read-only may list ports");
        Assert.True(!Call(ro, "expect_port_tx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "INPUT", ["timeoutMs"] = 10 }).IsError, "and assert");
        var denied = Call(ro, "send_port_rx", new() { ["slot"] = 1, ["port"] = "COM-01", ["text"] = "x" });
        Assert.True(denied.IsError && denied.Text.Contains("Simulator"), "but not send RX: " + denied.Text);
        Assert.True(Call(ro, "create_simulator", new() { ["slot"] = 1, ["profile"] = "dsp" }).IsError, "or create simulators");

        Assert.True(s.Get("/api/activity").Text.Contains("simulator “Proj” (com) to slot 1 (MCP)"), "changes show in the activity feed");
    }

    [Test]
    public static void Port_traffic_search_joins_pieces_and_marks_order_every_port()
    {
        var a = new TrafficBuffer();
        var b = new TrafficBuffer();
        var m0 = TrafficMarks.Current;
        a.Add(TrafficDir.Tx, "PWR", "program");
        b.Add(TrafficDir.Tx, "other", "program");
        a.Add(TrafficDir.Rx, "ignored\r", "simulator");
        a.Add(TrafficDir.Tx, " ON\rVOL 5\r", "program");
        var entries = a.Since();
        Assert.True(entries[0].Mark > m0 && entries[1].Mark > entries[0].Mark && b.Since()[0].Mark < entries[1].Mark, "one counter for every buffer");

        var hit = PortTraffic.Search(entries, TrafficDir.Tx, "PWR ON\\r");
        Assert.True(hit.Matched && hit.Text == "PWR ON\r" && hit.Mark == entries[0].Mark, "a command split in two matches, from the entry it starts in");
        var vol = PortTraffic.Search(entries, TrafficDir.Tx, @"VOL (\d+)\r", regex: true);
        Assert.True(vol.Matched && vol.Groups[0] == "5" && vol.Mark == entries[2].Mark, "a regex finds the second command in one piece");
        Assert.True(!PortTraffic.Search(entries, TrafficDir.Tx, "ignored").Matched, "rx is not tx");
        Assert.True(PortTraffic.Search(entries, TrafficDir.Tx, "pwr on", ignoreCase: true).Matched, "ignore case");
        Assert.Equal(1, PortTraffic.Select(a, sinceMark: entries[1].Mark).Count, "entries after a mark");
        Assert.Equal(2, PortTraffic.Select(a, dir: TrafficDir.Tx).Count, "one direction");
        Assert.True(Throws(() => PortTraffic.Compile("(", false)), "a bad regex says so");

        var now = DateTimeOffset.Now;
        Assert.Equal(now.AddSeconds(-5), PortTraffic.ParseSince("5s", now)!.Value, "5s ago");
        Assert.Equal(now.AddMilliseconds(-500), PortTraffic.ParseSince("-500ms", now)!.Value, "500ms ago");
        Assert.Equal(now.AddMinutes(-2), PortTraffic.ParseSince("2m", now)!.Value, "2m ago");
        Assert.Equal(DateTimeOffset.Parse("2026-01-02T10:00:00Z"), PortTraffic.ParseSince("2026-01-02T10:00:00Z", now)!.Value, "ISO time");
        Assert.True(PortTraffic.ParseSince(null, now) == null && Throws(() => PortTraffic.ParseSince("soon", now)), "empty and nonsense");

        var dir = Directory.CreateTempSubdirectory("openvp-comports").FullName;
        File.WriteAllText(Path.Combine(dir, "comports.json"), "{ \"COM-02\": \"10.0.0.5:4999\" }");
        Assert.Equal("10.0.0.5:4999", PortTraffic.DeviceServer(new[] { dir }, "IP-ID-11/Slot-08/COM-02"), "found by the port's last part");
        Assert.True(PortTraffic.DeviceServer(new[] { dir }, "IP-ID-11/Slot-08/COM-01") == null, "and not for another port");
    }

    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
}
