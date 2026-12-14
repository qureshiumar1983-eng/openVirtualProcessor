using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>list_panel_controls and get_panel_control: the real panel project (the sample smart-object panel) over MCP.</summary>
public static class McpPanelListTests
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
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key }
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

    private static List<JsonElement> Controls(JsonElement j) => j.GetProperty("controls").EnumerateArray().ToList();
    private static JsonElement ById(JsonElement j, string id) => Controls(j).First(x => x.GetProperty("id").GetString() == id);
    private static List<string> Joins(JsonElement c) => c.GetProperty("joins").EnumerateArray().Select(x => x.GetString()!).ToList();

    [Test]
    public static void Mcp_lists_the_real_panels_pages_and_controls_with_labels_joins_and_state()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);

        var all = Call(c, "list_panel_controls", new() { ["slot"] = 1 });
        Assert.True(!all.IsError, "list_panel_controls: " + all.Text);
        Assert.Equal("03", all.Json.GetProperty("project").GetProperty("ipId").GetString(), "the only project is used");
        Assert.True(all.Json.GetProperty("device").GetProperty("present").GetBoolean(), "the program has a device at 03");
        var pages = all.Json.GetProperty("pages").EnumerateArray().ToList();
        Assert.Equal(3, pages.Count, "three pages: " + all.Text);
        Assert.Equal("d20", pages[0].GetProperty("join").GetString(), "Home's page join");
        Assert.Equal("d21", pages[1].GetProperty("join").GetString(), "Sources' page join");
        Assert.Equal("subpage", pages[2].GetProperty("kind").GetString(), "Lighting is a subpage");
        Assert.Equal("d30", pages[2].GetProperty("join").GetString(), "Lighting's visibility join");

        var projector = ById(all.Json, "p1.2");
        Assert.Equal("Projector On", projector.GetProperty("label").GetString(), "labelled as drawn");
        Assert.Equal("btnProjector", projector.GetProperty("name").GetString(), "with its object name");
        Assert.True(Joins(projector).SequenceEqual(new[] { "press d10", "feedback d10" }), "only its non-zero joins: " + string.Join(", ", Joins(projector)));
        Assert.True(projector.GetProperty("pressable").GetBoolean() && !projector.TryGetProperty("settable", out _), "a button is pressable");
        Assert.True(projector.GetProperty("state").GetProperty("on").ValueKind == JsonValueKind.False, "projector feedback starts off");
        Assert.Equal(200, projector.GetProperty("position").GetProperty("w").GetInt32(), "with its position");

        var vol = ById(all.Json, "p1.5");
        Assert.True(Joins(vol).SequenceEqual(new[] { "sets a10", "level a10" }), "slider joins: " + string.Join(", ", Joins(vol)));
        Assert.True(vol.GetProperty("settable").GetBoolean(), "a slider is settable");
        Assert.True(Joins(ById(all.Json, "p1.6")).SequenceEqual(new[] { "sends s10", "text s10" }), "text entry joins");
        var toggle = ById(all.Json, "p1.7");
        Assert.True(Joins(toggle).SequenceEqual(new[] { "press so2.d1", "feedback so2.d1" }) && toggle.GetProperty("smartObject").GetInt32() == 2, "smart-object joins");
        Assert.True(Joins(ById(all.Json, "p1.4")).Contains("feedback d30"), "Lighting's feedback is the subpage join");
        Assert.True(!ById(all.Json, "p1.9").TryGetProperty("pressable", out _), "Warming is feedback only");
        Assert.True(Controls(all.Json).Any(x => x.GetProperty("label").GetString() == "Conference Room"), "headings are kept: they say where you are");

        var search = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["search"] = "volume" });
        Assert.True(Controls(search.Json).Select(x => x.GetProperty("id").GetString()).SequenceEqual(new[] { "p1.5" }), "search matches the label or name: " + search.Text);
        var byType = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["search"] = "slider" });
        Assert.Equal(1, Controls(byType.Json).Count, "search matches the type");

        var touch = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["touchableOnly"] = true });
        var touchIds = Controls(touch.Json).Select(x => x.GetProperty("id").GetString()).ToList();
        Assert.True(touchIds.Contains("p1.2") && touchIds.Contains("p1.5") && touchIds.Contains("p2.2") && !touchIds.Contains("p1.1") && !touchIds.Contains("p1.9"),
            "touchableOnly keeps what a person can use: " + string.Join(", ", touchIds));

        var sources = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["page"] = "sources" });
        Assert.True(Controls(sources.Json).Select(x => x.GetProperty("id").GetString()).SequenceEqual(new[] { "p2.1", "p2.2" }), "page filter by name: " + sources.Text);
        Assert.Equal(2, Controls(Call(c, "list_panel_controls", new() { ["slot"] = 1, ["page"] = "2" }).Json).Count, "page filter by number");
        var badPage = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["page"] = "Kitchen" });
        Assert.True(badPage.IsError && badPage.Text.Contains("Pages:"), "an unknown page lists the pages: " + badPage.Text);

        // State follows the program after a real press.
        var sg = PanelUi.FindSmartGraphics(s.P, 1, null).Project!;
        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        foreach (var label in new[] { "Projector On", "Sources" })
        {
            var ctl = PanelUi.Resolve(sg, label);
            PanelUi.Push(dev, ctl, true); PanelUi.Push(dev, ctl, false);
        }
        PanelUi.SetValue(dev, PanelUi.Resolve(sg, "Volume"), "50%");
        Assert.True(PanelUiTests.WaitFor(() =>
        {
            var j = Call(c, "list_panel_controls", new() { ["slot"] = 1 }).Json;
            return ById(j, "p1.2").GetProperty("state").GetProperty("on").ValueKind == JsonValueKind.True
                && ById(j, "p1.5").GetProperty("state").GetProperty("level").GetInt32() == 32768
                && j.GetProperty("pages")[1].GetProperty("showing").GetBoolean();
        }), "feedback, level and the shown page follow the program");
        var after = Call(c, "list_panel_controls", new() { ["slot"] = 1 }).Json;
        Assert.Equal(50.0, ById(after, "p1.5").GetProperty("state").GetProperty("percent").GetDouble(), "level as a percentage too");
        Assert.True(!after.GetProperty("pages")[0].GetProperty("showing").GetBoolean(), "Home no longer shows: " + after.GetProperty("pages"));
    }

    [Test]
    public static void Mcp_gets_one_panel_control_with_the_program_signals_behind_its_joins()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);

        var byLabel = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "projector on" });
        Assert.True(!byLabel.IsError, "get_panel_control: " + byLabel.Text);
        Assert.Equal("p1.2", byLabel.Json.GetProperty("id").GetString(), "found by label");
        Assert.Equal("Home", byLabel.Json.GetProperty("page").GetProperty("name").GetString(), "with its page");
        var joins = byLabel.Json.GetProperty("joinDetail").EnumerateArray().ToList();
        Assert.Equal("IPID03.out.d10", joins[0].GetProperty("signal").GetString(), "the press join's program signal (SIMPL#): " + byLabel.Text);
        Assert.Equal("panel to program", joins[0].GetProperty("direction").GetString(), "direction of a press");
        Assert.Equal("IPID03.in.d10", joins[1].GetProperty("signal").GetString(), "the feedback join's program signal");
        Assert.True(joins[1].GetProperty("value").ValueKind == JsonValueKind.False, "its current value");
        Assert.True(byLabel.Json.GetProperty("signals").GetString()!.Contains("SIMPL#"), "says how signals are named");

        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        var sg = PanelUi.FindSmartGraphics(s.P, 1, null).Project!;
        var toggle = PanelUi.Resolve(sg, "Toggle");
        PanelUi.Push(dev, toggle, true); PanelUi.Push(dev, toggle, false);
        Assert.True(PanelUiTests.WaitFor(() => PanelUi.State(dev, toggle).On == true), "toggle turns on");
        var byId = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "p1.7" });
        Assert.Equal("Toggle", byId.Json.GetProperty("label").GetString(), "found by id");
        var tj = byId.Json.GetProperty("joinDetail").EnumerateArray().ToList();
        Assert.Equal("IPID03.out.so2.d1", tj[0].GetProperty("signal").GetString(), "smart-object press signal");
        Assert.True(tj[1].GetProperty("value").ValueKind == JsonValueKind.True && byId.Json.GetProperty("state").GetProperty("on").GetBoolean(), "and its live feedback: " + byId.Text);

        Assert.Equal("p2.2", Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "Home", ["page"] = "Sources" }).Json.GetProperty("id").GetString(), "narrowed by page");

        var ambiguous = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "Title" });
        Assert.True(ambiguous.IsError && ambiguous.Text.Contains("match") && ambiguous.Text.Contains("p1.1"), "an ambiguous label names the candidates: " + ambiguous.Text);
        var none = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "nothing like it" });
        Assert.True(none.IsError && none.Text.Contains("list_panel_controls"), "an unknown control points at the list: " + none.Text);
    }

    [Test]
    public static void Mcp_panel_controls_explain_ch5_projects_and_missing_projects()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        using var c = Connect(s);

        var none = Call(c, "list_panel_controls", new() { ["slot"] = 1 });
        Assert.True(none.IsError && none.Text.Contains("no panel project"), "no project is a clear error: " + none.Text);
        Assert.True(Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "p1.1" }).IsError, "get_panel_control too");

        new Ch5Panels(s.P.DataDirectory).Install(1, 0x05, new MemoryStream(Templates.Default().Ch5Zip()), "starter.ch5z");
        var ch5 = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["ipId"] = "05" });
        Assert.True(ch5.IsError && ch5.Text.Contains("CH5") && ch5.Text.Contains("list_controls"), "a CH5 project points at list_controls: " + ch5.Text);

        var wrong = Call(c, "list_panel_controls", new() { ["slot"] = 1, ["ipId"] = "07" });
        Assert.True(wrong.IsError && wrong.Text.Contains("05"), "a missing IP ID names the loaded ones: " + wrong.Text);
    }

    [Test]
    public static void Mcp_names_the_simpl_windows_signals_wired_to_a_panels_digital_joins()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);   // SIMPL Windows sample: an XPanel at IP ID 03, toggle_press on output 1, toggle_fb on input 1
        const string panel = """
            { "openvpSmartGraphics": 1, "name": "Simpl Room", "pages": [ { "name": "Main", "kind": "page", "width": 800, "height": 480, "objects": [
              { "type": "button", "name": "btnToggle", "text": "Toggle", "x": 0, "y": 0, "w": 100, "h": 50, "joins": { "press": 1, "feedback": 1 } },
              { "type": "button", "name": "btnLoose", "text": "Loose", "x": 0, "y": 60, "w": 100, "h": 50, "joins": { "press": 8, "feedback": 5 } },
              { "type": "slider", "name": "sldVol", "text": "Volume", "x": 0, "y": 120, "w": 300, "h": 40, "joins": { "analogIn": 1, "analogOut": 1 } } ] } ] }
            """;
        new SmartGraphicsStore(s.P.DataDirectory).Install(1, 0x03, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(panel)), "simpl.openvp-sg.json");
        using var c = Connect(s);

        var t = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "Toggle" });
        Assert.True(!t.IsError, "get_panel_control: " + t.Text);
        var tj = t.Json.GetProperty("joinDetail").EnumerateArray().ToList();
        Assert.Equal("toggle_press", tj[0].GetProperty("signal").GetString(), "the press join is the signal on the symbol's output 1: " + t.Text);
        Assert.Equal("toggle_fb", tj[1].GetProperty("signal").GetString(), "the feedback join is the signal on input 1");
        Assert.True(t.Json.GetProperty("signals").GetString()!.Contains("SIMPL Windows"), "says what is mapped");

        var loose = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "Loose" }).Json.GetProperty("joinDetail").EnumerateArray().ToList();
        Assert.True(loose.All(j => j.GetProperty("signal").ValueKind == JsonValueKind.Null && !j.GetProperty("wired").GetBoolean()), "unwired pins say so");

        var vol = Call(c, "get_panel_control", new() { ["slot"] = 1, ["control"] = "Volume" }).Json.GetProperty("joinDetail").EnumerateArray().ToList();
        Assert.True(vol.All(j => j.GetProperty("signal").ValueKind == JsonValueKind.Null && !j.TryGetProperty("wired", out _)), "analog joins aren't guessed");
    }
}
