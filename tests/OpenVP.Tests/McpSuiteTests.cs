using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>The test-suite and recording tools over MCP (run_test_suite, validate_test_suite, start_recording, stop_recording), against a real server.</summary>
public static class McpSuiteTests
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

    private static string SampleSuite => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.openvp-test.json");

    [Test]
    public static void Mcp_runs_the_sample_suite_from_a_file_and_inline()
    {
        using var s = new OpsTestServer();
        using var c = Connect(s, s.Key);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "run_test_suite", "validate_test_suite", "start_recording", "stop_recording" }) Assert.True(tools.Contains(t), "tool " + t);

        // The sample suite names its program, so it can load it itself.
        var run = Call(c, "run_test_suite", new() { ["path"] = SampleSuite, ["loadProgram"] = true });
        Assert.True(!run.IsError && run.Json.GetProperty("passed").GetBoolean(), "the sample suite passes: " + run.Text);
        Assert.Equal(6, run.Json.GetProperty("result").GetProperty("passedCount").GetInt32(), "six tests");
        Assert.True(run.Json.GetProperty("summary").GetString()!.Contains("PASSED"), "with a readable summary");
        Assert.True(s.Get("/api/activity").Text.Contains("test suite"), "the run is in the activity feed");

        var fail = Call(c, "run_test_suite", new()
        {
            ["slot"] = 1,
            ["suite"] = """{"name":"inline","tests":[{"name":"t1","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":false,"timeoutMs":100}]},{"name":"t2","steps":[{"wait":1}]}]}""",
            ["test"] = "t1"
        });
        Assert.True(!fail.IsError && !fail.Json.GetProperty("passed").GetBoolean(), "an inline suite that fails: " + fail.Text);
        var t1 = fail.Json.GetProperty("result").GetProperty("tests");
        Assert.True(t1.GetArrayLength() == 1 && t1[0].GetProperty("status").GetString() == "FAIL" && t1[0].GetProperty("failure").GetProperty("kind").GetString() == "expect", "only t1 ran, and it names the step: " + fail.Text);

        var bad = Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"click":"a"}]}]}""" });
        Assert.True(bad.IsError && bad.Text.Contains("Unknown step") && bad.Text.Contains("nothing was run"), "a bad suite is refused before running: " + bad.Text);

        var v = Call(c, "validate_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"press":"no_such"},{"expect":"toggle_fb","value":true,"timeout":5}]}]}""" });
        var problems = v.Json.GetProperty("problems").EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.True(!v.Json.GetProperty("valid").GetBoolean() && problems.Any(p => p.Contains("no control or signal")) && problems.Any(p => p.Contains("timeoutMs")), "validate names unknown controls and options: " + v.Text);
        Assert.True(v.Json.GetProperty("stepKinds").EnumerateArray().Any(k => k.GetProperty("name").GetString() == "expectLog"), "and lists the step kinds");
        Assert.True(Call(c, "validate_test_suite", new() { ["path"] = SampleSuite }).Json.GetProperty("valid").GetBoolean(), "the sample suite validates");
        Assert.True(Call(c, "run_test_suite", new() { ["path"] = "relative.openvp-test.json" }).IsError, "a relative path is refused");
    }

    [Test]
    public static void Mcp_records_a_baseline_and_replays_it_in_a_suite()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        var start = Call(c, "start_recording", new() { ["slot"] = 1 });
        Assert.True(!start.IsError && start.Text.Contains("recording", StringComparison.OrdinalIgnoreCase), "recording: " + start.Text);
        Assert.True(Call(c, "start_recording", new() { ["slot"] = 1 }).Text.Contains("already recording"), "only one at a time");
        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" }).IsError, "press");
        var stop = Call(c, "stop_recording", new() { ["slot"] = 1, ["name"] = "baseline" });
        Assert.True(!stop.IsError, "stopped: " + stop.Text);
        var id = stop.Json.GetProperty("recording").GetProperty("id").GetString()!;
        Assert.True(stop.Json.GetProperty("recording").GetProperty("counts").GetProperty("feedback").GetInt32() > 0, "feedback was recorded: " + stop.Text);
        Assert.True(Call(c, "stop_recording", new() { ["slot"] = 1 }).IsError, "nothing left to stop");
        Assert.True(s.Get("/api/activity").Text.Contains("Started recording slot 1 (MCP)"), "activity marks MCP");

        var run = Call(c, "run_test_suite", new() { ["slot"] = 1, ["suite"] = "{\"name\":\"regression\",\"setup\":[{\"restart\":true}],\"tests\":[{\"name\":\"baseline\",\"steps\":[{\"replay\":\"" + id + "\"}]}]}" });
        Assert.True(!run.IsError && run.Json.GetProperty("passed").GetBoolean(), "the baseline replays clean: " + run.Text);

        // Permissions follow the steps: a read-only token can check a suite but not run it; an operator can't replay without Recording.
        string Token(object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
        using var ro = Connect(s, Token(new { name = "ro", scope = "read-only" }));
        Assert.True(!Call(ro, "validate_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).IsError, "read-only may validate");
        Assert.True(Call(ro, "run_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).Text.Contains("Signal"), "but not run");
        Assert.True(Call(ro, "start_recording", new() { ["slot"] = 1 }).Text.Contains("Recording"), "or record");

        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "lock slot 1");
        using var op = Connect(s, Token(new { name = "op", scope = "operator" }));
        var locked = Call(op, "run_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" });
        Assert.True(locked.IsError && locked.Text.Contains("locked", StringComparison.OrdinalIgnoreCase), "a locked slot refuses a run: " + locked.Text);
    }
}
