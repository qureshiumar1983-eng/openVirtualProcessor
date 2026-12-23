using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The MCP prompts and resources for the real panel UI: walk_the_panel, panel_test_plan, openvp://slot/{slot}/panels and .../panel/{ipId}.</summary>
public static class McpPanelPromptsTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key }
        });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static string Prompt(Conn c, string name, Dictionary<string, object?> args) =>
        string.Concat(c.Client.GetPromptAsync(name, args).GetAwaiter().GetResult().Messages.Select(m => m.Content).OfType<TextContentBlock>().Select(b => b.Text));

    private static (bool Ok, string Text) Read(Conn c, string uri)
    {
        try
        {
            var r = c.Client.ReadResourceAsync(uri).GetAwaiter().GetResult();
            return (true, string.Concat(r.Contents.OfType<TextResourceContents>().Select(x => x.Text)));
        }
        catch (Exception e) { return (false, e.Message); }
    }

    [Test]
    public static void Panel_prompts_list_and_render_with_the_slot_and_ip_id()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        var prompts = c.Client.ListPromptsAsync().GetAwaiter().GetResult().Select(p => p.Name).ToHashSet();
        Assert.True(prompts.Contains("walk_the_panel") && prompts.Contains("panel_test_plan"), "panel prompts listed: " + string.Join(", ", prompts));

        var walk = Prompt(c, "walk_the_panel", new() { ["slot"] = 1, ["ipId"] = "03" });
        foreach (var t in new[] { "list_panels 1", "load_panel 1 ipId 03", "check_panel_wiring 1 ipId 03", "get_panel_page 1 ipId 03", "list_panel_controls 1 ipId 03",
                     "press_panel_button 1", "set_panel_control 1", "snapshot_state 1", "restore_state 1", "write_test_suite", "pressPanel", "expectPanelPage",
                     "no feedback", "did nothing", "factory reset" })
            Assert.True(walk.Contains(t), $"walk_the_panel mentions \"{t}\": " + walk);
        Assert.True(walk.Contains("IP ID 03"), "and names the panel");

        var walkAny = Prompt(c, "walk_the_panel", new() { ["slot"] = 1 });
        Assert.True(walkAny.Contains("check_panel_wiring 1\n") || walkAny.Contains("check_panel_wiring 1 first"), "without an IP ID the calls have none: " + walkAny);
        Assert.True(!walkAny.Contains("ipId 03"), "and no IP ID is invented");

        var plan = Prompt(c, "panel_test_plan", new() { ["slot"] = 1, ["ipId"] = "05" });
        foreach (var t in new[] { "list_panel_controls 1 ipId 05", "check_panel_wiring 1 ipId 05", "pressPanel", "setPanel", "expectPanel", "expectPanelPage", "validate_test_suite", "Don't press" })
            Assert.True(plan.Contains(t), $"panel_test_plan mentions \"{t}\": " + plan);

        Assert.True(Prompt(c, "test_button", new() { ["slot"] = 1, ["control"] = "Toggle", ["expected"] = "on" }).Contains("press_panel_button"), "test_button prefers the real panel when one is loaded");
        Assert.True(Prompt(c, "write_test_suite", new() { ["slot"] = 1 }).Contains("pressPanel"), "write_test_suite knows the panel steps");
    }

    [Test]
    public static void Panel_resources_list_and_read_the_loaded_project_with_live_feedback()
    {
        using var s = new OpsTestServer();
        s.LoadSample(2);   // a slot with a program but no panel project
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        var templates = c.Client.ListResourceTemplatesAsync().GetAwaiter().GetResult().Select(r => r.UriTemplate).ToHashSet();
        Assert.True(templates.Contains("openvp://slot/{slot}/panels") && templates.Contains("openvp://slot/{slot}/panel/{ipId}"), "templates: " + string.Join(", ", templates));

        var list = Read(c, "openvp://slot/1/panels");
        Assert.True(list.Ok, "panels: " + list.Text);
        var j = JsonDocument.Parse(list.Text).RootElement;
        var p = j.GetProperty("panels")[0];
        Assert.Equal("03", p.GetProperty("ipId").GetString(), "the project's IP ID");
        Assert.Equal("smart-graphics", p.GetProperty("kind").GetString(), "kind");
        Assert.True(p.GetProperty("deviceInProgram").GetBoolean(), "the program has a panel at 03");
        Assert.True(p.GetProperty("pages").GetArrayLength() >= 3 && p.GetProperty("touchable").GetInt32() > 0, "pages and controls counted: " + list.Text);
        Assert.Equal("openvp://slot/1/panel/03", p.GetProperty("resource").GetString(), "points at the controls resource");

        var none = Read(c, "openvp://slot/2/panels");
        Assert.True(none.Ok && JsonDocument.Parse(none.Text).RootElement.GetProperty("panels").GetArrayLength() == 0 && none.Text.Contains("no panel project loaded"),
            "a slot without a project says so: " + none.Text);

        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        var sg = PanelUi.FindSmartGraphics(s.P, 1, "03").Project!;
        var projector = PanelUi.Resolve(sg, "Projector On");
        PanelUi.Push(dev, projector, true); PanelUi.Push(dev, projector, false);
        Assert.True(PanelUiTests.WaitFor(() => PanelUi.State(dev, projector).On == true), "projector feedback comes on");

        var text = Read(c, "openvp://slot/1/panel/03");
        Assert.True(text.Ok && text.Text.Contains("Projector On") && text.Text.Contains("Sources") && text.Text.Contains("Volume"), "the controls by label: " + text.Text);
        Assert.True(text.Text.Contains("[ON ] \"Projector On\""), "with live feedback: " + text.Text);
        Assert.True(text.Text.Contains("press_panel_button"), "and what to call next");

        var missing = Read(c, "openvp://slot/1/panel/07");
        Assert.True(!missing.Ok && missing.Text.Contains("no panel project for IP ID 07"), "an IP ID without a project is a clear error: " + missing.Text);
        var noneText = Read(c, "openvp://slot/2/panel/03");
        Assert.True(!noneText.Ok && noneText.Text.Contains("None is loaded"), "and so is a slot without any: " + noneText.Text);
    }
}
