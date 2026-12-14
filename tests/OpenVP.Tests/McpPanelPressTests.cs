using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>press_panel_button and set_panel_control: the real panel's controls by their designed labels, on the sample smart-object program.</summary>
public static class McpPanelPressTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s)
    {
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key };
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = headers });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static List<string> Changes(JsonElement r) => r.GetProperty("panelChanges").EnumerateArray().Select(x => x.GetString()!).ToList();

    private static Dictionary<string, object?> Args(string control, params (string, object?)[] more)
    {
        var d = new Dictionary<string, object?> { ["slot"] = 1, ["control"] = control, ["holdMs"] = 20, ["settleMs"] = 200 };
        foreach (var (k, v) in more) d[k] = v;
        return d;
    }

    [Test]
    public static void Mcp_presses_and_sets_real_panel_controls_by_label_and_says_what_changed()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        Assert.True(tools.Contains("press_panel_button") && tools.Contains("set_panel_control"), "both tools are offered");

        var projector = Call(c, "press_panel_button", Args("Projector On"));
        Assert.True(!projector.IsError, "press Projector On: " + projector.Text);
        Assert.True(projector.Json.GetProperty("before").GetProperty("on").GetBoolean() == false && projector.Json.GetProperty("after").GetProperty("on").GetBoolean(), "its feedback went on: " + projector.Text);
        Assert.True(Changes(projector.Json).Contains("Projector On feedback off -> on"), "and the change is listed: " + projector.Text);
        Assert.Equal("IPID03.out.d10", projector.Json.GetProperty("drives").GetString(), "the press went in on d10 of IP ID 03");
        Assert.True(projector.Json.GetProperty("changes").EnumerateArray().Any(x => x.GetProperty("signal").GetString() == "IPID03.in.d10"), "the signal changes are reported too: " + projector.Text);
        Assert.True(!projector.Json.TryGetProperty("warning", out var w) || w.ValueKind == JsonValueKind.Null, "Home shows, so no warning: " + projector.Text);
        Assert.True(s.Get("/api/activity").Text.Contains("Projector On"), "the press shows in the activity feed");

        var sources = Call(c, "press_panel_button", Args("Sources"));
        Assert.True(!sources.IsError && sources.Json.GetProperty("control").GetString() == "p1.3", "Sources means the button, not the page title: " + sources.Text);
        var sc = Changes(sources.Json);
        Assert.True(sc.Contains("page Sources now shown") && sc.Contains("page Home now hidden"), "the page flip is listed: " + sources.Text);

        var home = Call(c, "press_panel_button", Args("Home", ("page", "Sources"), ("strict", true)));
        Assert.True(!home.IsError && Changes(home.Json).Contains("page Home now shown"), "Home on the Sources page goes back: " + home.Text);

        var hidden = Call(c, "press_panel_button", Args("Home", ("page", "Sources"), ("strict", true)));
        Assert.True(hidden.IsError && hidden.Text.Contains("but the panel shows page \"Home\""), "strict refuses a button on a page that isn't showing: " + hidden.Text);
        var loose = Call(c, "press_panel_button", Args("Home", ("page", "Sources")));
        Assert.True(!loose.IsError && loose.Json.GetProperty("warning").GetString()!.Contains("couldn't press"), "without strict it presses and warns: " + loose.Text);

        var toggle = Call(c, "press_panel_button", Args("Toggle"));
        Assert.True(!toggle.IsError && Changes(toggle.Json).Contains("Toggle feedback off -> on"), "a smart-object button: " + toggle.Text);
        Assert.Equal("IPID03.out.so2.d1", toggle.Json.GetProperty("drives").GetString(), "through smart object 2");

        var lighting = Call(c, "press_panel_button", Args("Lighting"));
        Assert.True(!lighting.IsError && Changes(lighting.Json).Contains("subpage Lighting now shown"), "a subpage shown: " + lighting.Text);

        var vol = Call(c, "set_panel_control", new() { ["slot"] = 1, ["control"] = "Volume", ["value"] = "50%" });
        Assert.True(!vol.IsError && vol.Json.GetProperty("after").GetProperty("level").GetInt32() == 32768, "the slider level echoes: " + vol.Text);
        Assert.True(Changes(vol.Json).Any(x => x.StartsWith("Volume level 0 -> 32768")), "and is listed: " + vol.Text);

        var room = Call(c, "set_panel_control", new() { ["slot"] = 1, ["control"] = "Room name", ["value"] = "Boardroom" });
        Assert.True(!room.IsError && room.Json.GetProperty("after").GetProperty("text").GetString() == "Room: Boardroom", "text entry echoes: " + room.Text);
        Assert.True(Changes(room.Json).Any(x => x.StartsWith("Room name text ") && x.EndsWith("-> \"Room: Boardroom\"")), "and is listed: " + room.Text);

        var spare = Call(c, "press_panel_button", Args("Spare"));
        Assert.True(!spare.IsError && Changes(spare.Json).Count == 0 && spare.Json.TryGetProperty("noVisibleReaction", out var nv) && nv.ValueKind == JsonValueKind.String, "a press the program ignores says so: " + spare.Text);
    }

    [Test]
    public static void Mcp_panel_presses_refuse_what_a_panel_cant_do()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);

        var warming = Call(c, "press_panel_button", Args("Warming"));
        Assert.True(warming.IsError && warming.Text.Contains("no press join"), "a feedback-only button can't be pressed: " + warming.Text);
        var unknown = Call(c, "press_panel_button", Args("Self destruct"));
        Assert.True(unknown.IsError && unknown.Text.Contains("list_panel_controls"), "an unknown label points at list_panel_controls: " + unknown.Text);
        var notSlider = Call(c, "set_panel_control", new() { ["slot"] = 1, ["control"] = "Projector On", ["value"] = "1" });
        Assert.True(notSlider.IsError && notSlider.Text.Contains("press_panel_button"), "a button has no value to set: " + notSlider.Text);
        var badLevel = Call(c, "set_panel_control", new() { ["slot"] = 1, ["control"] = "Volume", ["value"] = "loud" });
        Assert.True(badLevel.IsError && badLevel.Text.Contains("65535"), "a bad level says what a level is: " + badLevel.Text);

        // A panel loaded for an IP ID the program has no device at.
        using (var f = File.OpenRead(PanelUiTests.SamplePanel)) new SmartGraphicsStore(s.P.DataDirectory).Install(1, 0x07, f, Path.GetFileName(PanelUiTests.SamplePanel));
        var noDevice = Call(c, "press_panel_button", Args("Projector On", ("ipId", "07")));
        Assert.True(noDevice.IsError && noDevice.Text.Contains("no device at IP ID 07") && noDevice.Text.Contains("03"), "no device at the IP ID is a clear error: " + noDevice.Text);
        var ambiguous = Call(c, "press_panel_button", Args("Projector On"));
        Assert.True(ambiguous.IsError && ambiguous.Text.Contains("IP ID"), "two panels: say which IP ID: " + ambiguous.Text);

        s.P.Slot(1).Stop();
        var stopped = Call(c, "press_panel_button", Args("Projector On", ("ipId", "03")));
        Assert.True(stopped.IsError && stopped.Text.Contains("control_slot"), "a stopped program says how to start it: " + stopped.Text);
    }
}
