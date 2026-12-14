using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>Runtime-state snapshots over MCP (snapshot_state, restore_state, list_state_snapshots, delete_state_snapshot) on the sample program.</summary>
public static class McpStateTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    internal static McpClient ConnectClient(OpsTestServer s)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } });
        return McpClient.CreateAsync(transport).GetAwaiter().GetResult();
    }

    internal static (bool IsError, string Text, JsonElement Json) CallTool(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static bool Fb(OpsTestServer s) => s.P.Slot(1).Runtime!.GetSignals().First(x => x.Name == "toggle_fb").Value is true;

    [Test]
    public static void Mcp_state_snapshot_round_trip_live_and_reload()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = new Conn(ConnectClient(s));
        var nvram = Path.Combine(s.P.Slot(1).Directory, "nvram");
        Directory.CreateDirectory(nvram);
        File.WriteAllText(Path.Combine(nvram, "settings.json"), "{\"a\":1}");

        // Toggle on, then snapshot.
        Assert.True(!CallTool(c.Client, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" }).IsError, "press");
        Assert.True(Fb(s), "toggle on");
        var snap = CallTool(c.Client, "snapshot_state", new() { ["slot"] = 1, ["name"] = "on", ["save"] = true });
        Assert.True(!snap.IsError && snap.Json.GetProperty("signals").GetInt32() > 5 && snap.Json.GetProperty("files").GetInt32() >= 1, "snapshot: " + snap.Text);
        Assert.True(File.Exists(Path.Combine(s.P.Slot(1).Directory, "state", "on.json")), "saved to data/program01/state");

        // Change things: toggle off, a volume level, a file edited and one added.
        CallTool(c.Client, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(!Fb(s), "toggle off after the second press");
        File.WriteAllText(Path.Combine(nvram, "settings.json"), "{\"a\":2}");
        File.WriteAllText(Path.Combine(nvram, "extra.txt"), "x");

        var list = CallTool(c.Client, "list_state_snapshots", new() { ["slot"] = 1 });
        Assert.True(list.Json.EnumerateArray().Any(x => x.GetProperty("name").GetString() == "on" && x.GetProperty("saved").GetBoolean()), "listed: " + list.Text);

        // Live restore: toggle_fb forced back on, files back, extra file removed.
        var live = CallTool(c.Client, "restore_state", new() { ["slot"] = 1, ["name"] = "on" });
        Assert.True(!live.IsError, "restore: " + live.Text);
        Assert.True(Fb(s), "toggle_fb is back on: " + live.Text);
        Assert.True(live.Json.GetProperty("matched").GetBoolean(), "every signal matches: " + live.Text);
        Assert.True(live.Json.GetProperty("signalsForced").GetInt32() >= 1, "forced the toggle output");
        Assert.True(live.Json.GetProperty("notRestored").EnumerateArray().Any(x => x.GetString()!.Contains("toggles")), "says symbol memory isn't restored");
        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(nvram, "settings.json")), "file content back");
        Assert.True(!File.Exists(Path.Combine(nvram, "extra.txt")), "added file removed");

        // A fresh-start snapshot, then reload restore: the toggle comes back off and its memory agrees (the next press turns it on).
        CallTool(c.Client, "control_slot", new() { ["slot"] = 1, ["action"] = "restart" });
        Assert.Eventually(() => s.P.Slot(1).State == OpenVP.Core.SlotState.Running, "restarted", 3000);
        Assert.True(!Fb(s), "fresh start: off");
        Assert.True(!CallTool(c.Client, "snapshot_state", new() { ["slot"] = 1, ["name"] = "fresh" }).IsError, "fresh snapshot");
        CallTool(c.Client, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(Fb(s), "on again");
        var reload = CallTool(c.Client, "restore_state", new() { ["slot"] = 1, ["name"] = "fresh", ["mode"] = "reload" });
        Assert.True(!reload.IsError && reload.Json.GetProperty("mode").GetString() == "reload", "reload restore: " + reload.Text);
        Assert.True(reload.Json.GetProperty("matched").GetBoolean(), "matches the fresh snapshot: " + reload.Text);
        Assert.True(!Fb(s), "off after reload");
        CallTool(c.Client, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(Fb(s), "and one press turns it on: the toggle's memory agrees");

        var del = CallTool(c.Client, "delete_state_snapshot", new() { ["slot"] = 1, ["name"] = "on" });
        Assert.True(!del.IsError, "delete: " + del.Text);
        Assert.True(!File.Exists(Path.Combine(s.P.Slot(1).Directory, "state", "on.json")), "file gone");
        Assert.True(CallTool(c.Client, "restore_state", new() { ["slot"] = 1, ["name"] = "on" }).IsError, "a deleted snapshot can't be restored");
        Assert.True(CallTool(c.Client, "snapshot_state", new() { ["slot"] = 1, ["name"] = "../x" }).IsError, "a bad name is refused");
        Assert.True(s.Get("/api/activity").Text.Contains("runtime state"), "in the activity feed");
    }

    [Test]
    public static void State_snapshot_restores_inputs_and_simulator_state()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = new Conn(ConnectClient(s));
        var slot = s.P.Slot(1);
        var sim = slot.Io.Simulators.Add(new OpenVP.Core.SimDef { Name = "Proj", Kind = "tcp", Port = 0, State = new() { ["power"] = "off" } });
        CallTool(c.Client, "set_value", new() { ["slot"] = 1, ["control"] = "volume_level", ["value"] = "1000" });
        Assert.True(!CallTool(c.Client, "snapshot_state", new() { ["slot"] = 1, ["name"] = "base" }).IsError, "snapshot");

        sim.Engine.SetState("power", "on");
        sim.Engine.SetState("input", "hdmi2");
        CallTool(c.Client, "set_value", new() { ["slot"] = 1, ["control"] = "volume_level", ["value"] = "40000" });

        var r = CallTool(c.Client, "restore_state", new() { ["slot"] = 1, ["name"] = "base" });
        Assert.True(!r.IsError && r.Json.GetProperty("matched").GetBoolean(), "restore: " + r.Text);
        Assert.Equal("off", sim.Engine.Get("power"), "simulator state back");
        Assert.True(sim.Engine.Get("input") == null, "a value added since is gone");
        Assert.True(slot.Runtime!.GetSignals().First(x => x.Name == "volume_level").Value is ushort v && v == 1000, "the level is back");
    }
}
