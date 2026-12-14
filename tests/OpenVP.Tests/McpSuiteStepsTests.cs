using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>The device, fault, clock and state step kinds of test suites (DeviceSteps), run through run_test_suite against a real server.</summary>
public static class McpSuiteStepsTests
{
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

    // A SIMPL Windows program: panel button d1 (src2_press) sends "INPUT HDMI2\r" out of processor COM 1; what COM 1 receives is
    // shown on the panel as serial feedback s1 (signal rx). The sample's openvp.json gives the panel (symbol 21) IP ID 03.
    internal const string DeviceProgram =
        "[\nObjTp=Hd\nPgmNm=DeviceTest\n]\n[\nObjTp=Sm\nH=1\nSmC=1\nNm=Central Control Modules\n]\n" +
        "[\nObjTp=Sm\nH=21\nSmC=6840\nNm=XPanel 2.0 Smart Graphics\nDvH=589\nPrH=1\nn1I=1\nn2I=0\nn3I=1\nn1O=1\nn2O=0\nn3O=0\nmI=2\nI1=20\nI2=22\nmO=1\nO1=20\n]\n" +
        "[\nObjTp=Sm\nH=42\nSmC=0\nNm=Serial Send\nmI=1\nI1=20\nmO=1\nO1=21\nmP=1\nP1=\"INPUT HDMI2\\x0D\"\n]\n" +
        "[\nObjTp=Sm\nH=8\nSmC=6581\nNm=CP4 COM\nDvH=516\nPrH=1\n]\n" +
        "[\nObjTp=Sm\nH=9\nSmC=6301\nNm=COM 2-Way Serial Driver\nDvH=518\nPrH=8\nn1I=5\nn1O=3\nmI=5\nmO=3\nI1=21\nO1=22\n]\n" +
        "[\nObjTp=Dv\nNm=COM 2-Way Serial Driver\nH=518\nPrH=517\nAd=01\nSmH=9\n]\n" +
        "[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n[\nObjTp=Sg\nH=20\nNm=src2_press\n]\n[\nObjTp=Sg\nH=21\nNm=tx\n]\n[\nObjTp=Sg\nH=22\nNm=rx\n]\n";

    [Test]
    public static void Suite_steps_reach_ports_faults_clock_and_state()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1, "DeviceTest.smw", DeviceProgram);
        using var c = Connect(s, s.Key);
        var sim = Call(c, "create_simulator", new() { ["slot"] = 1, ["profile"] = "projector", ["name"] = "Proj", ["com"] = "COM-01" });
        Assert.True(!sim.IsError, "simulator: " + sim.Text);

        const string suite = """
            {
              "name": "device steps",
              "tests": [
                { "name": "tx", "steps": [
                  { "snapshotState": "start" },
                  { "press": "src2_press" },
                  { "expectPortTx": "COM-01", "text": "INPUT HDMI2\\r" },
                  { "press": "src2_press" },
                  { "expectPortTx": "COM-01", "text": "INPUT (HDMI\\d)\\r", "regex": true },
                  { "sendPortRx": "COM-01", "text": "PWR=1\\r" },
                  { "expectNoExceptions": true } ] },
                { "name": "consumed", "steps": [
                  { "press": "src2_press" },
                  { "expectPortTx": "COM-01", "text": "INPUT HDMI2\\r" },
                  { "expectPortTx": "COM-01", "text": "INPUT HDMI2\\r", "timeoutMs": 200 } ] },
                { "name": "faults clock state", "steps": [
                  { "injectFault": "Proj", "kind": "delay", "delayMs": 50 },
                  { "clearFaults": "all" },
                  { "setClock": "fast", "scale": 10 },
                  { "advanceClock": 1000 },
                  { "setClock": "reset" },
                  { "restoreState": "start" } ] }
              ]
            }
            """;
        var v = Call(c, "validate_test_suite", new() { ["slot"] = 1, ["suite"] = suite });
        Assert.True(!v.IsError && v.Text.Contains("expectPortTx"), "the new kinds validate and are listed: " + v.Text);

        var run = Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = suite });
        Assert.True(!run.IsError, "ran: " + run.Text);
        var tests = run.Json.GetProperty("result").GetProperty("tests").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t);
        Assert.Equal("PASS", tests["tx"].GetProperty("status").GetString(), "press, TX asserts and RX: " + run.Text);
        Assert.Equal("FAIL", tests["consumed"].GetProperty("status").GetString(), "a second expectPortTx needs a second send: " + run.Text);
        Assert.True(tests["consumed"].GetProperty("failure").GetProperty("kind").GetString() == "expectPortTx", "it fails on expectPortTx");
        Assert.Equal("PASS", tests["faults clock state"].GetProperty("status").GetString(), "faults, clock and state steps: " + run.Text);
        Assert.True(s.P.Slot(1).Clock.IsPlain || s.P.Slot(1).Clock.Scale == 1, "the clock is back to real time");

        var bad = Call(c, "validate_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"expectPortTx":"COM-01"},{"setClock":"faster"}]}]}""" });
        var problems = string.Join(" | ", bad.Json.GetProperty("problems").EnumerateArray().Select(x => x.GetString()));
        Assert.True(problems.Contains("needs \"text\"") && problems.Contains("setClock"), "missing text and a bad clock word are reported: " + bad.Text);
    }
}
