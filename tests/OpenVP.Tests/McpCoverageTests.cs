using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The coverage MCP tools (start_coverage, get_coverage, stop_coverage) and REST endpoints, against a real server.</summary>
public static class McpCoverageTests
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

    private static IEnumerable<string> Ids(JsonElement report, string list, string prop) =>
        report.GetProperty(list).EnumerateArray().Select(x => x.GetProperty(prop).GetString()!);

    [Test]
    public static void Mcp_coverage_lists_pressed_controls_as_covered_and_the_rest_as_not()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s, s.Key);

        var early = Call(c, "get_coverage", new() { ["slot"] = 1 });
        Assert.True(early.IsError && early.Text.Contains("start_coverage"), "reading before starting says what to do: " + early.Text);

        var start = Call(c, "start_coverage", new() { ["slot"] = 1 });
        Assert.True(!start.IsError && start.Json.GetProperty("running").GetBoolean(), "started: " + start.Text);

        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 50 }).IsError, "press toggle");
        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "source2_press", ["holdMs"] = 20, ["settleMs"] = 50 }).IsError, "press source 2");

        var r = Call(c, "get_coverage", new() { ["slot"] = 1, ["max"] = 200 });
        Assert.True(!r.IsError, "report: " + r.Text);
        var never = Ids(r.Json, "neverPressed", "id").ToHashSet();
        Assert.True(!never.Contains("toggle_press") && !never.Contains("source2_press"), "pressed buttons are covered: " + string.Join(", ", never));
        Assert.True(never.Contains("source1_press") && never.Contains("hello_press"), "the others aren't: " + string.Join(", ", never));
        var summary = r.Json.GetProperty("summary");
        Assert.True(summary.GetProperty("controls").GetProperty("covered").GetInt32() == 2, "two controls pressed: " + summary);
        Assert.True(summary.GetProperty("symbolsOutputChanged").GetProperty("covered").GetInt32() >= 2, "toggle and interlock changed outputs: " + summary);
        var symbols = Ids(r.Json, "symbolsNeverEvaluated", "name").ToList();
        Assert.True(symbols.Contains("AND") && symbols.Contains("Serial Send") && !symbols.Contains("Toggle") && !symbols.Contains("Interlock"), "symbol coverage: " + string.Join(", ", symbols));
        var and = r.Json.GetProperty("symbolsNeverEvaluated").EnumerateArray().First(x => x.GetProperty("name").GetString() == "AND");
        Assert.True(and.GetProperty("tryDriving").EnumerateArray().Any(x => x.GetString() == "both_a") && and.GetProperty("hint").GetString()!.Length > 0, "a dead symbol says what to press: " + and);

        // Pressing what the report suggests moves coverage.
        Call(c, "set_value", new() { ["slot"] = 1, ["control"] = "both_a", ["value"] = "true", ["settleMs"] = 20 });
        Call(c, "set_value", new() { ["slot"] = 1, ["control"] = "both_b", ["value"] = "true", ["settleMs"] = 50 });
        var r2 = Call(c, "get_coverage", new() { ["slot"] = 1, ["section"] = "symbols", ["search"] = "AND" });
        Assert.True(!Ids(r2.Json, "symbolsNeverEvaluated", "name").Contains("AND") && !Ids(r2.Json, "symbolsOutputsNeverChanged", "name").Contains("AND"), "the AND is covered now: " + r2.Text);
        Assert.True(!r2.Json.TryGetProperty("neverPressed", out var np) || np.ValueKind == JsonValueKind.Null, "section=symbols leaves the control lists out");

        var bad = Call(c, "get_coverage", new() { ["slot"] = 1, ["section"] = "everything" });
        Assert.True(bad.IsError, "an unknown section is an error");

        // REST twin.
        var rest = s.Get("/api/slots/1/coverage?section=controls&max=5");
        Assert.True(rest.Status == 200 && rest.Json.GetProperty("neverPressed").GetArrayLength() <= 5 && rest.Json.GetProperty("running").GetBoolean(), "GET coverage: " + rest.Text);
        var stop = Call(c, "stop_coverage", new() { ["slot"] = 1 });
        Assert.True(!stop.IsError && !stop.Json.GetProperty("running").GetBoolean(), "stopped: " + stop.Text);
        Assert.Equal(200, s.Post("/api/slots/1/coverage/start", new { reset = true }).Status, "POST start");
        Assert.Equal(0, s.Get("/api/slots/1/coverage").Json.GetProperty("summary").GetProperty("controls").GetProperty("covered").GetInt32(), "reset cleared it");
        Assert.True(!s.Post("/api/slots/1/coverage/stop").Json.GetProperty("running").GetBoolean(), "POST stop");
        Assert.True(s.Get("/api/activity").Text.Contains("coverage"), "start and stop show in the activity feed");
    }

    [Test]
    public static void Mcp_coverage_checks_permissions_like_its_REST_twin()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        string Token(object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
        using var ro = Connect(s, Token(new { name = "ro", scope = "read-only" }));
        var denied = Call(ro, "start_coverage", new() { ["slot"] = 1 });
        Assert.True(denied.IsError && denied.Text.Contains("Signal"), "read-only can't start coverage: " + denied.Text);
        using var c = Connect(s, s.Key);
        Assert.True(!Call(c, "start_coverage", new() { ["slot"] = 1 }).IsError, "the key can");
        Assert.True(!Call(ro, "get_coverage", new() { ["slot"] = 1 }).IsError, "read-only may read the report");
        Assert.True(Call(ro, "stop_coverage", new() { ["slot"] = 1 }).IsError, "but not stop it");

        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "lock slot 1");
        using var op = Connect(s, Token(new { name = "op", scope = "operator" }));
        var locked = Call(op, "start_coverage", new() { ["slot"] = 1 });
        Assert.True(locked.IsError && locked.Text.Contains("locked", StringComparison.OrdinalIgnoreCase), "a locked slot refuses: " + locked.Text);
        Assert.True(EndpointPolicy.For("POST", "/api/slots/{n:int}/coverage/start")!.Locks, "the REST twin is stopped by a lock too");
        Call(c, "stop_coverage", new() { ["slot"] = 1 });
    }
}
