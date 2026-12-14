using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The MCP fault-injection tools (inject_fault, clear_faults, list_faults) against a real server, a program with a simulated COM device, and two EISC slots.</summary>
public static class McpFaultsTests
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

    private static readonly JoinKey Rx = new(SigKind.Serial, 1);

    [Test]
    public static void Mcp_faults_on_a_com_simulator_stop_and_delay_replies_and_clear_themselves()
    {
        using var s = new OpsTestServer();
        var made = s.Post("/api/slots/1/simulators", new { profile = "projector", name = "Projector", com = "IP-ID-11/Slot-08/COM-01" });
        Assert.Equal(200, made.Status, "simulator added: " + made.Text);
        var id = made.Json.GetProperty("id").GetString()!;
        s.P.LoadProgram(1, LpzPortTests.Build());
        var slot = s.P.Slot(1);
        var panel = slot.FindDevice(3) ?? throw new AssertException("panel 03");
        void Send(string text) { slot.Runtime!.TrySetSignal("#13", ""); slot.Runtime!.TrySetSignal("#13", text); }
        using var c = Connect(s, s.Key);

        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "inject_fault", "clear_faults", "list_faults" }) Assert.True(tools.Contains(t), "tool " + t);

        // offline: the program gets no reply and its feedback stays empty
        var off = Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = "Projector", ["kind"] = "offline" });
        Assert.True(!off.IsError && off.Json.GetProperty("faults")[0].GetProperty("kind").GetString() == "offline", "offline injected by name: " + off.Text);
        Send("PWR ON\r");
        Thread.Sleep(300);
        Assert.Equal("", (string)panel.GetFeedback(Rx), "no reply while offline");

        var listed = Call(c, "list_faults", new() { ["slot"] = 1 });
        Assert.True(listed.Json[0].GetProperty("faults")[0].GetProperty("target").GetString() == id, "list_faults shows it: " + listed.Text);
        var rest = s.Get("/api/slots/1/simulators");
        Assert.Equal("offline", rest.Json.GetProperty("simulators")[0].GetProperty("faults")[0].GetProperty("kind").GetString(), "and the REST listing has a faults field");

        var cleared = Call(c, "clear_faults", new() { ["slot"] = 1, ["target"] = id });
        Assert.Equal(1, cleared.Json.GetProperty("cleared").GetInt32(), "cleared: " + cleared.Text);
        Send("PWR ON\r");
        Assert.Eventually(() => (string)panel.GetFeedback(Rx) == "PWR=1\r", "answers again");

        // delay: the reply arrives roughly that much later
        Assert.True(!Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = id, ["kind"] = "delay", ["delayMs"] = 500 }).IsError, "delay injected");
        var sw = Stopwatch.StartNew();
        Send("PWR OFF\r");
        Assert.Eventually(() => (string)panel.GetFeedback(Rx) == "PWR=0\r", "the delayed reply arrives");
        Assert.True(sw.ElapsedMilliseconds >= 480, $"about 500 ms + the rule's 50 ms ({sw.ElapsedMilliseconds} ms)");
        Call(c, "clear_faults", new() { ["slot"] = 1 });

        // duration: an offline fault that clears itself
        var timed = Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = id, ["kind"] = "offline", ["durationMs"] = 300 });
        Assert.True(timed.Json.GetProperty("injected").GetProperty("until").ValueKind == JsonValueKind.String, "has an end time: " + timed.Text);
        Assert.Eventually(() => Call(c, "list_faults", new() { ["slot"] = 1 }).Json[0].GetProperty("faults").GetArrayLength() == 0, "gone after its duration");

        // errors are clear
        var bad = Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = "nope", ["kind"] = "offline" });
        Assert.True(bad.IsError && bad.Text.Contains(id), "an unknown simulator lists the real ones: " + bad.Text);
        var badKind = Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = id, ["kind"] = "explode" });
        Assert.True(badKind.IsError && badKind.Text.Contains("offline"), "an unknown kind lists the kinds: " + badKind.Text);
        var com = Call(c, "inject_fault", new() { ["slot"] = 1, ["target"] = id, ["kind"] = "disconnect" });
        Assert.True(com.IsError && com.Text.Contains("COM"), "disconnect on a COM simulator says why not: " + com.Text);

        // permissions: a read-only token can list but not inject
        using var ro = Connect(s, s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!);
        Assert.True(!Call(ro, "list_faults", new()).IsError, "read-only can list");
        var denied = Call(ro, "inject_fault", new() { ["slot"] = 1, ["target"] = id, ["kind"] = "offline" });
        Assert.True(denied.IsError && denied.Text.Contains("Signal"), "but not inject: " + denied.Text);

        Assert.True(s.Get("/api/activity").Text.Contains("Projector") && s.Get("/api/activity").Text.Contains("(MCP)"), "faults are in the activity feed");
    }

    [Test]
    public static void Mcp_takes_an_eisc_link_down_and_the_other_slot_sees_it_go_offline_and_come_back()
    {
        using var s = new OpsTestServer();
        var dir = Path.Combine(Paths.RepoRoot, "examples", "programs");
        s.P.LoadProgram(2, Path.Combine(dir, "eisc-a", "EiscPairA.smw"));
        s.P.LoadProgram(3, Path.Combine(dir, "eisc-b", "EiscPairB.smw"));
        var a = s.P.Slot(2).FindDevice(0x10)!; var b = s.P.Slot(3).FindDevice(0x10)!;
        Assert.True(a.Online && b.Online, "the two slots are linked");
        using var c = Connect(s, s.Key);

        var down = Call(c, "inject_fault", new() { ["slot"] = 2, ["target"] = "eisc:10", ["kind"] = "down" });
        Assert.True(!down.IsError && down.Json.GetProperty("type").GetString() == "eisc", "taken down: " + down.Text);
        Assert.True(!b.Online && !a.Online, "slot 3's EISC is offline");
        s.P.Slot(2).FindDevice(3)!.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        Thread.Sleep(200);
        Assert.True(!(bool)s.P.Slot(3).FindDevice(3)!.GetFeedback(new JoinKey(SigKind.Digital, 1)), "a press in slot 2 doesn't reach slot 3 while down");
        Assert.Equal("eisc:10", Call(c, "list_faults", new() { ["slot"] = 2 }).Json[0].GetProperty("faults")[0].GetProperty("target").GetString(), "listed");

        Assert.Equal(1, Call(c, "clear_faults", new() { ["slot"] = 2, ["target"] = "eisc:10" }).Json.GetProperty("cleared").GetInt32(), "brought up");
        Assert.True(a.Online && b.Online, "online again");
        Assert.Eventually(() => (bool)s.P.Slot(3).FindDevice(3)!.GetFeedback(new JoinKey(SigKind.Digital, 1)), "and the resync brings slot 3 up to date");

        Call(c, "inject_fault", new() { ["slot"] = 3, ["target"] = "eisc:10", ["kind"] = "down", ["durationMs"] = 250 });
        Assert.True(!a.Online, "down again");
        Assert.Eventually(() => a.Online && b.Online, "back by itself after the duration");
    }
}
