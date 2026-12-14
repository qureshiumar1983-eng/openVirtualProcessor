using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The MCP debugging tools (explain_signal, trace_signals, diff_state, find_signals, panel_screenshot) against a real server.</summary>
public static class McpDebugTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static CallToolResult Raw(Conn c, string tool, Dictionary<string, object?> args) => c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = Raw(c, tool, args);
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static void Set(Conn c, string signal, string value)
    {
        var r = Call(c, "set_value", new() { ["slot"] = 1, ["control"] = signal, ["value"] = value, ["settleMs"] = 50 });
        Assert.True(!r.IsError, $"set {signal}={value}: " + r.Text);
    }

    [Test]
    public static void Explain_signal_walks_back_through_the_logic_and_marks_the_reason()
    {
        // samples/SimplWindows: both_pressed = AND(both_a, both_b).
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "explain_signal", "trace_signals", "diff_state", "find_signals", "panel_screenshot" }) Assert.True(tools.Contains(t), "tool " + t);

        Set(c, "both_a", "1");
        var e = Call(c, "explain_signal", new() { ["slot"] = 1, ["signal"] = "both_pressed" });
        Assert.True(!e.IsError && e.Json.GetProperty("graphAvailable").GetBoolean(), "explained: " + e.Text);
        Assert.Equal("0", e.Json.GetProperty("value").GetString(), "both_pressed is low");
        var and = e.Json.GetProperty("logic").GetProperty("drivers")[0];
        Assert.Equal("AND", and.GetProperty("name").GetString(), "driven by the AND");
        var ins = and.GetProperty("inputs").EnumerateArray().ToDictionary(x => x.GetProperty("signal").GetString()!);
        Assert.True(ins["both_b"].GetProperty("reason").GetBoolean() && ins["both_b"].GetProperty("pin").GetInt32() == 2 && ins["both_b"].GetProperty("value").GetString() == "0", "input 2 (both_b, low) is the reason: " + e.Text);
        Assert.True(!ins["both_a"].GetProperty("reason").GetBoolean() && ins["both_a"].GetProperty("value").GetString() == "1", "both_a is high and not the reason");
        Assert.True(e.Json.GetProperty("summary").GetString()!.Contains("input 2 (both_b) is 0"), "the summary says so: " + e.Text);
        Assert.True(e.Json.GetProperty("note").GetString()!.Contains("started recording"), "the first call starts recording and says so");

        // Now with history: both_b goes high, and the chain leads back to it.
        Set(c, "both_b", "1");
        var e2 = Call(c, "explain_signal", new() { ["slot"] = 1, ["signal"] = "both_pressed" });
        Assert.Equal("1", e2.Json.GetProperty("value").GetString(), "both_pressed is high now: " + e2.Text);
        Assert.True(e2.Json.GetProperty("logic").GetProperty("drivers")[0].GetProperty("inputs").EnumerateArray().All(x => x.GetProperty("reason").GetBoolean()), "every input of the AND is a reason now");
        var steps = e2.Json.GetProperty("history").GetProperty("steps").EnumerateArray().ToList();
        Assert.True(steps.Count >= 2 && steps[0].GetProperty("symbol").GetString() == and.GetProperty("symbol").GetString() && steps.Any(x => x.GetProperty("signal").GetString() == "both_b"),
            "the history goes from the AND back to both_b: " + e2.Text);

        // A signal the logic doesn't drive comes from the panel device.
        var press = Call(c, "explain_signal", new() { ["slot"] = 1, ["signal"] = "toggle_press" });
        Assert.True(press.Json.GetProperty("logic").GetProperty("drivers")[0].GetProperty("device").GetBoolean(), "toggle_press comes from the panel: " + press.Text);
        Assert.True(Call(c, "explain_signal", new() { ["slot"] = 1, ["signal"] = "nope_nothing" }).IsError, "an unknown signal is an error");
    }

    [Test]
    public static void Explain_signal_on_a_SIMPL_sharp_program_says_what_is_known()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        using var c = Connect(s);
        Call(c, "trace_signals", new() { ["slot"] = 1, ["max"] = 0 });
        var press = Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "IPID03.so2.d1" });
        Assert.True(!press.IsError, "press: " + press.Text);
        var e = Call(c, "explain_signal", new() { ["slot"] = 1, ["signal"] = "IPID03.in.so2.d1" });
        Assert.True(!e.IsError && !e.Json.GetProperty("graphAvailable").GetBoolean(), "no graph: " + e.Text);
        Assert.True(e.Json.GetProperty("note").GetString()!.Contains("graph"), "and it says so");
        var join = e.Json.GetProperty("join");
        Assert.True(join.GetProperty("ipId").GetString() == "03" && join.GetProperty("smartObject").GetString() == "2" && join.GetProperty("join").GetString() == "d1", "the join is named: " + e.Text);
        Assert.True(e.Json.GetProperty("lastChange").ValueKind == JsonValueKind.Object, "the last change is known from the trace: " + e.Text);
    }

    [Test]
    public static void Trace_signals_lists_what_changed_since_a_mark()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        var m = Call(c, "trace_signals", new() { ["slot"] = 1, ["max"] = 0 });
        Assert.True(!m.IsError && m.Json.GetProperty("returned").GetInt32() == 0 && m.Json.GetProperty("note").GetString()!.Contains("started"), "a first call takes a mark: " + m.Text);
        var mark = m.Json.GetProperty("mark").GetInt64();

        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 50 }).IsError, "press");
        var t = Call(c, "trace_signals", new() { ["slot"] = 1, ["since"] = mark });
        var sigs = t.Json.GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("signal").GetString()).ToList();
        Assert.True(sigs.Contains("toggle_press") && sigs.Contains("toggle_fb") && sigs.IndexOf("toggle_press") < sigs.IndexOf("toggle_fb"), "the press then the feedback: " + t.Text);
        Assert.True(t.Json.GetProperty("changes").EnumerateArray().All(x => x.GetProperty("seq").GetInt64() >= mark), "only after the mark");
        var fb = t.Json.GetProperty("changes").EnumerateArray().First(x => x.GetProperty("signal").GetString() == "toggle_fb");
        Assert.True(fb.GetProperty("value").GetBoolean() && fb.GetProperty("via").GetString() is { Length: > 0 } && fb.GetProperty("time").ValueKind == JsonValueKind.String, "with value, the symbol and the time: " + fb);
        var mark2 = t.Json.GetProperty("mark").GetInt64();
        Assert.True(mark2 > mark, "a new mark");
        Assert.Equal(0, Call(c, "trace_signals", new() { ["slot"] = 1, ["since"] = mark2 }).Json.GetProperty("returned").GetInt32(), "nothing since the new mark");

        var only = Call(c, "trace_signals", new() { ["slot"] = 1, ["since"] = mark, ["search"] = "fb" });
        Assert.True(only.Json.GetProperty("changes").EnumerateArray().All(x => x.GetProperty("signal").GetString()!.Contains("fb")) && only.Json.GetProperty("returned").GetInt32() >= 1, "filtered by name: " + only.Text);
        var capped = Call(c, "trace_signals", new() { ["slot"] = 1, ["since"] = mark, ["max"] = 1 });
        Assert.True(capped.Json.GetProperty("returned").GetInt32() == 1 && capped.Json.GetProperty("truncated").GetBoolean(), "capped: " + capped.Text);
        var window = Call(c, "trace_signals", new() { ["slot"] = 1, ["lastMs"] = 60_000 });
        Assert.True(window.Json.GetProperty("returned").GetInt32() >= 2, "a time window works too");
    }

    [Test]
    public static void Diff_state_compares_signal_values_with_a_checkpoint()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        Assert.True(Call(c, "diff_state", new() { ["slot"] = 1 }).IsError, "no checkpoint yet is a clear error");
        var save = Call(c, "diff_state", new() { ["slot"] = 1, ["action"] = "save", ["name"] = "before" });
        Assert.True(!save.IsError && save.Json.GetProperty("signals").GetInt32() > 5, "saved: " + save.Text);
        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 50 }).IsError, "press");

        var d = Call(c, "diff_state", new() { ["slot"] = 1, ["name"] = "before" });
        var ch = d.Json.GetProperty("changed").EnumerateArray().ToDictionary(x => x.GetProperty("signal").GetString()!);
        Assert.True(ch.TryGetValue("toggle_fb", out var fb) && !fb.GetProperty("before").GetBoolean() && fb.GetProperty("after").GetBoolean(), "toggle_fb went 0 to 1: " + d.Text);
        Assert.True(!ch.ContainsKey("toggle_press"), "the press came and went, so it isn't a change");
        Assert.Equal(0, d.Json.GetProperty("counts").GetProperty("appeared").GetInt32(), "nothing appeared");

        Call(c, "diff_state", new() { ["slot"] = 1, ["action"] = "save", ["name"] = "after" });
        var two = Call(c, "diff_state", new() { ["slot"] = 1, ["name"] = "before", ["to"] = "after", ["search"] = "toggle" });
        Assert.True(two.Json.GetProperty("to").GetString() == "after" && two.Json.GetProperty("changed").GetArrayLength() == 1, "two checkpoints, filtered: " + two.Text);
        Assert.Equal(2, Call(c, "diff_state", new() { ["slot"] = 1, ["action"] = "list" }).Json.GetProperty("checkpoints").GetArrayLength(), "listed");
        Assert.True(Call(c, "diff_state", new() { ["slot"] = 1, ["action"] = "delete", ["name"] = "after" }).Json.GetProperty("deleted").GetBoolean(), "deleted");
        Assert.True(Call(c, "diff_state", new() { ["slot"] = 1, ["name"] = "after" }).Text.Contains("no checkpoint"), "and gone");
        Assert.True(Call(c, "diff_state", new() { ["slot"] = 2, ["name"] = "before" }).IsError, "checkpoints are per slot");
    }

    [Test]
    public static void Find_signals_lists_drivers_readers_and_symbols()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        var f = Call(c, "find_signals", new() { ["slot"] = 1, ["query"] = "both" });
        Assert.True(!f.IsError, "find: " + f.Text);
        var sigs = f.Json.GetProperty("signals").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
        Assert.True(sigs.ContainsKey("both_a") && sigs.ContainsKey("both_b") && sigs.ContainsKey("both_pressed"), "the three signals: " + f.Text);
        Assert.Equal("AND", sigs["both_pressed"].GetProperty("drivenBy")[0].GetProperty("name").GetString(), "both_pressed is driven by the AND");
        var reader = sigs["both_a"].GetProperty("readBy").EnumerateArray().First(x => x.GetProperty("name").GetString() == "AND");
        Assert.Equal(1, reader.GetProperty("pin").GetInt32(), "both_a is the AND's input 1");
        Assert.True(sigs["both_a"].GetProperty("drivenBy")[0].GetProperty("device").GetBoolean(), "and comes from the panel");

        var sym = Call(c, "find_signals", new() { ["slot"] = 1, ["query"] = "interlock" });
        var il = sym.Json.GetProperty("symbols").EnumerateArray().Single();
        Assert.True(il.GetProperty("outputs").EnumerateArray().Select(x => x.GetProperty("signal").GetString()).SequenceEqual(["source1_fb", "source2_fb", "source3_fb"]), "a symbol by name, with its outputs: " + sym.Text);
        Assert.True(Call(c, "find_signals", new() { ["slot"] = 1, ["query"] = " " }).IsError, "an empty query is refused");
    }

    private const string PanelXml = """
        <Project Name="Room">
          <Page Name="Main" Width="800" Height="480">
            <Button Name="Power" Left="10" Top="20" Width="200" Height="80" Text="Power" DigitalPressJoin="1" DigitalFeedbackJoin="1"/>
            <Slider Name="Volume" X="10" Y="120" Width="400" Height="60" AnalogOutputJoin="1" AnalogFeedbackJoin="1"/>
          </Page>
          <Page Name="Sources" Width="800" Height="480"><Button Name="Src1" X="1" Y="1" Width="100" Height="50" Text="Source 1" DigitalPressJoin="2" DigitalFeedbackJoin="2"/></Page>
        </Project>
        """;

    [Test]
    public static void Panel_screenshot_returns_a_picture_when_a_browser_is_found_and_text_otherwise()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        Assert.True(!Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press", ["holdMs"] = 20, ["settleMs"] = 50 }).IsError, "press");

        var text = Call(c, "panel_screenshot", new() { ["slot"] = 1, ["output"] = "text" });
        Assert.True(!text.IsError && text.Text.Contains("generated panel") && text.Text.Contains("[ON ]"), "the generated panel as text, with the toggle on: " + text.Text);

        // The picture: only when this computer has a Chromium-based browser (the dev container has one in /opt/pw-browsers).
        var browser = HeadlessBrowser.Find(null);
        var shot = Raw(c, "panel_screenshot", new() { ["slot"] = 1, ["settleMs"] = 800 });
        Assert.True(shot.IsError != true, "no tool error");
        var img = shot.Content.OfType<ImageContentBlock>().FirstOrDefault();
        var caption = string.Concat(shot.Content.OfType<TextContentBlock>().Select(b => b.Text));
        if (browser != null)
        {
            Assert.True(img != null, $"a picture with {browser}: " + caption);
            var png = img!.DecodedData.ToArray();
            Assert.True(img.MimeType == "image/png" && png.Length > 1000 && png[0] == 0x89 && png[1] == (byte)'P', "a PNG: " + png.Length + " bytes");
        }
        else
        {
            Console.WriteLine("    (no Chromium-based browser here: only the text fallback is checked)");
            Assert.True(img == null && caption.Contains("No picture"), "the text instead: " + caption);
        }

        // A smart-graphics project for the panel (IP ID 03) is preferred over the generated panel; its feedback comes from the device.
        var f = Path.Combine(s.Dir, "Room.xml");
        File.WriteAllText(f, PanelXml);
        Assert.Equal(200, s.Upload("/api/slots/1/panels/03/sg", f).Status, "upload the project");
        var sg = Call(c, "panel_screenshot", new() { ["slot"] = 1, ["output"] = "text" });
        Assert.True(sg.Text.Contains("smart-graphics project \"Room\"") && sg.Text.Contains("[ON ] \"Power\""), "the project as text, Power on (toggle_fb is d1 of IP ID 03): " + sg.Text);
        var p2 = Call(c, "panel_screenshot", new() { ["slot"] = 1, ["output"] = "text", ["page"] = "2" });
        Assert.True(p2.Text.Contains("Source 1") && !p2.Text.Contains("\"Power\""), "page 2 only: " + p2.Text);
        Assert.True(Call(c, "panel_screenshot", new() { ["slot"] = 1, ["page"] = "9" }).IsError, "no page 9");
        if (browser != null)
        {
            var sgShot = Raw(c, "panel_screenshot", new() { ["slot"] = 1, ["page"] = "Sources", ["settleMs"] = 800 });
            Assert.True(sgShot.Content.OfType<ImageContentBlock>().Any(), "a picture of the project page: " + string.Concat(sgShot.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
    }

    [Test]
    public static void Panel_screenshot_without_a_browser_gives_the_text_and_the_reason()
    {
        using var s = new OpsTestServer(more: "--OpenVP:ScreenshotBrowser=off");
        s.LoadSample(1);
        using var c = Connect(s);
        var r = Raw(c, "panel_screenshot", new() { ["slot"] = 1 });
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.True(r.IsError != true && !r.Content.OfType<ImageContentBlock>().Any(), "no picture, no error");
        Assert.True(text.Contains("No picture") && text.Contains("switched off") && text.Contains("toggle"), "the reason and the panel as text: " + text);
        Assert.Equal(null, HeadlessBrowser.Find("off"), "off finds nothing");
        Assert.Equal(null, HeadlessBrowser.Find("/no/such/browser"), "a wrong path finds nothing");
    }
}
