using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.IO.Compression;
using OpenVP.Core;
using OpenVP.Lpz;
using static OpenVP.Tests.LpzTests;

namespace OpenVP.Tests;

/// <summary>The panel wiring check (<see cref="PanelWiring"/>, check_panel_wiring) and panel UI coverage (<see cref="PanelUiCoverage"/>).</summary>
public static class PanelWiringTests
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

    private static string Labels(IEnumerable<PanelWiringFinding> fs) => string.Join("; ", fs.Select(f => $"{f.Label} {f.Join} {f.Message} [{f.Hint}]"));

    [Test]
    public static void Simplsharp_sample_reports_the_spare_button_dead_and_the_warming_feedback_missing()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        var proj = PanelUi.FindSmartGraphics(s.P, 1, null);
        var r = PanelWiring.Check(s.P.Slot(1), proj.IpId, proj.Project!);

        Assert.Equal("medium", r.Confidence, "SIMPL#: found in the code");
        Assert.True(r.ReadsChecked, "the code scan tells which joins the program reads");
        Assert.True(r.Notes.Any(n => n.Contains("SIMPL#")), "notes say how the program side was found: " + string.Join(" | ", r.Notes));
        Assert.True(r.DeadControls.Any(f => f.Label == "Spare" && f.Join == "d99" && f.Control == "p1.8"), "Spare is dead: " + Labels(r.DeadControls));
        Assert.Equal(1, r.DeadControls.Count, "only Spare is dead: " + Labels(r.DeadControls));
        Assert.True(r.MissingFeedback.Any(f => f.Label == "Warming" && f.Join == "d50" && f.Role == "feedback"), "Warming feedback is missing: " + Labels(r.MissingFeedback));
        Assert.Equal(1, r.MissingFeedback.Count, "only Warming is missing: " + Labels(r.MissingFeedback));
        foreach (var ok in new[] { "Projector On", "Sources", "Lighting", "Volume", "Room name", "Toggle", "Home" })
            Assert.True(r.Ok.Any(o => o.EndsWith(" " + ok)), $"{ok} is wired: " + string.Join(", ", r.Ok));
        // The program drives smart object 2's a1 and s1 at start, but the panel draws no object for them.
        Assert.True(r.UnusedProgramJoins.Any(f => f.Join == "so2.a1") && r.UnusedProgramJoins.Any(f => f.Join == "so2.s1"),
            "program joins no panel object uses: " + Labels(r.UnusedProgramJoins));
        Assert.True(r.UnusedProgramJoins.All(f => f.Join is not ("d10" or "d20" or "d21" or "d30" or "d11")), "joins the panel uses aren't unused: " + Labels(r.UnusedProgramJoins));
        Assert.True(r.SmartObjects.Count == 0, "both sides know smart object 2: " + Labels(r.SmartObjects));
    }

    [Test]
    public static void Near_misses_and_unknown_smart_objects_get_hints()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        // Like the sample panel, but the projector button is one join off and an object ID is wrong.
        var json = """
        { "openvpSmartGraphics": 1, "name": "Off by one", "pages": [ { "name": "Home", "kind": "page", "width": 800, "height": 600, "join": 20, "objects": [
          { "type": "button", "name": "b1", "text": "Projector", "x": 0, "y": 0, "w": 100, "h": 50, "joins": { "press": 9, "feedback": 10 } },
          { "type": "button", "name": "b2", "text": "Sources", "x": 0, "y": 60, "w": 100, "h": 50, "joins": { "press": 11 } },
          { "type": "button", "name": "b3", "text": "Home", "x": 0, "y": 120, "w": 100, "h": 50, "joins": { "press": 12 } },
          { "type": "button", "name": "b4", "text": "Lights", "x": 0, "y": 180, "w": 100, "h": 50, "joins": { "press": 13, "feedback": 30 } },
          { "type": "button", "name": "b5", "text": "Keypad", "x": 0, "y": 240, "w": 100, "h": 50, "joins": { "press": 1, "smartObject": 7 } } ] } ] }
        """;
        new SmartGraphicsStore(s.P.DataDirectory).Install(1, 0x03, new MemoryStream(Encoding.UTF8.GetBytes(json)), "OffByOne.openvp-sg.json");
        var proj = PanelUi.FindSmartGraphics(s.P, 1, "03");
        var r = PanelWiring.Check(s.P.Slot(1), proj.IpId, proj.Project!);

        var projector = r.DeadControls.FirstOrDefault(f => f.Label == "Projector");
        Assert.True(projector != null && projector.Hint != null && projector.Hint.Contains("off by one") && projector.Hint.Contains("10"),
            "a press one off from a join the program reads gets a hint: " + Labels(r.DeadControls));
        var d10 = r.UnusedProgramJoins.FirstOrDefault(f => f.Join == "join 10 (kind not known)" || f.Join == "d10");
        Assert.True(d10?.Hint != null && d10.Hint.Contains("Projector"), "the unused program join points back at the panel's control: " + Labels(r.UnusedProgramJoins));
        Assert.True(r.SmartObjects.Any(f => f.Problem == "unknown-smart-object" && f.Join == "so7" && f.Suggestion.Contains('2')),
            "a smart object the program doesn't know, naming the one it does: " + Labels(r.SmartObjects));
        Assert.True(r.SmartObjects.Any(f => f.Problem == "smart-object-not-on-panel" && f.Join == "so2"), "and the other way round: " + Labels(r.SmartObjects));

        // No program device at the IP ID: one clear finding.
        var none = PanelWiring.Check(s.P.Slot(1), 0x22, proj.Project!);
        Assert.True(none.DeadControls.Count == 1 && none.DeadControls[0].Problem == "no-program-device", "no device: " + Labels(none.DeadControls));
    }

    [Test]
    public static void Simpl_windows_wiring_is_read_from_the_device_symbol()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        // The SIMPL Windows sample's XPanel at 03: presses d1-d7 and d10, a1 in; feedback d1-d4, d6, d10, a1, s1, s2 out.
        var json = """
        { "openvpSmartGraphics": 1, "name": "Sample panel", "pages": [ { "name": "Main", "kind": "page", "width": 800, "height": 600, "objects": [
          { "type": "button", "name": "t", "text": "Toggle", "x": 0, "y": 0, "w": 100, "h": 50, "joins": { "press": 1, "feedback": 1 } },
          { "type": "button", "name": "s1", "text": "Source 1", "x": 0, "y": 60, "w": 100, "h": 50, "joins": { "press": 2, "feedback": 2 } },
          { "type": "slider", "name": "v", "text": "Volume", "x": 0, "y": 120, "w": 300, "h": 40, "joins": { "analogIn": 1, "analogOut": 1 } },
          { "type": "button", "name": "w", "text": "Wrong", "x": 0, "y": 180, "w": 100, "h": 50, "joins": { "press": 8 } },
          { "type": "button", "name": "l", "text": "Lamp", "x": 0, "y": 240, "w": 100, "h": 50, "joins": { "feedback": 9 } } ] } ] }
        """;
        new SmartGraphicsStore(s.P.DataDirectory).Install(1, 0x03, new MemoryStream(Encoding.UTF8.GetBytes(json)), "Sample.openvp-sg.json");
        var proj = PanelUi.FindSmartGraphics(s.P, 1, "03");
        var r = PanelWiring.Check(s.P.Slot(1), proj.IpId, proj.Project!);

        Assert.Equal("high", r.Confidence, "SIMPL Windows: read from the wiring");
        foreach (var ok in new[] { "Toggle", "Source 1", "Volume" })
            Assert.True(r.Ok.Any(o => o.EndsWith(" " + ok)), $"{ok} is wired: " + string.Join(", ", r.Ok));
        var wrong = r.DeadControls.FirstOrDefault(f => f.Label == "Wrong");
        Assert.True(wrong?.Hint != null && wrong.Hint.Contains("d7") && wrong.Hint.Contains("both_b"), "Wrong d8 is dead, and d7 is suggested: " + Labels(r.DeadControls));
        Assert.True(r.MissingFeedback.Any(f => f.Label == "Lamp" && f.Join == "d9"), "Lamp d9 is never driven: " + Labels(r.MissingFeedback));
        Assert.True(r.UnusedProgramJoins.Any(f => f.Join == "d3" && f.Signal == "source2_press"), "the program's d3 press has no button: " + Labels(r.UnusedProgramJoins));
        Assert.True(r.UnusedProgramJoins.Any(f => f.Join == "s2" && f.Signal == "status_text"), "nor its s2 text: " + Labels(r.UnusedProgramJoins));
    }

    [Test]
    public static void Compiled_program_wiring_is_read_from_the_device_record()
    {
        // IP-ID-03: feedback d1 from signal 10, press d1 to signal 11 (fields 10-13 split the pins: one digital each way).
        var bin = new List<byte>();
        bin.AddRange(Record(31, "LeadingREM", [], [], Int(15, 1), Str(3, "Program File: w.smw")));
        bin.AddRange(Record(-12, "IP-ID-03", [10], [11], Int(6, 3), Int(10, 1), Int(11, 1), Int(12, 1), Int(13, 1)));
        var path = Path.Combine(Paths.TempData(), "w.lpz");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Put(string name, byte[] content) { using var st = zip.CreateEntry(name).Open(); st.Write(content); }
            Put("boot.bt", Encoding.ASCII.GetBytes("[LG_BOOT_DATA]\r\nBinFileName=w.bin\r\nSMWFileName=w.smw\r\nRackType=CP4\r\n"));
            Put("w.bin", bin.ToArray());
            Put("w.dip", Encoding.ASCII.GetBytes("[IPTable]\r\nid0=03\r\naddr0=127.0.0.1\r\n"));
        }
        using var p = new Processor(Paths.TempData());
        p.AddLoader(new LpzLoader());
        p.LoadProgram(1, path);
        var json = """
        { "openvpSmartGraphics": 1, "name": "W", "pages": [ { "name": "Main", "kind": "page", "width": 800, "height": 600, "objects": [
          { "type": "button", "name": "a", "text": "Power", "x": 0, "y": 0, "w": 100, "h": 50, "joins": { "press": 1, "feedback": 1 } },
          { "type": "button", "name": "b", "text": "Extra", "x": 0, "y": 60, "w": 100, "h": 50, "joins": { "press": 2, "feedback": 2 } } ] } ] }
        """;
        new SmartGraphicsStore(p.DataDirectory).Install(1, 0x03, new MemoryStream(Encoding.UTF8.GetBytes(json)), "W.openvp-sg.json");
        var proj = PanelUi.FindSmartGraphics(p, 1, "03");
        var r = PanelWiring.Check(p.Slot(1), proj.IpId, proj.Project!);
        Assert.Equal("high", r.Confidence, "compiled: read from the wiring");
        Assert.True(r.Ok.Contains("p1.1 Power"), "Power is wired: " + string.Join(", ", r.Ok));
        Assert.True(r.DeadControls.Any(f => f.Label == "Extra" && f.Join == "d2") && r.MissingFeedback.Any(f => f.Label == "Extra" && f.Join == "d2"),
            "Extra is neither read nor driven: " + Labels(r.DeadControls) + " / " + Labels(r.MissingFeedback));
    }

    [Test]
    public static void Mcp_check_panel_wiring_returns_findings_with_control_ids()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        var r = Call(c, "check_panel_wiring", new() { ["slot"] = 1 });
        Assert.True(!r.IsError, "check: " + r.Text);
        var dead = r.Json.GetProperty("deadControls").EnumerateArray().ToList();
        Assert.True(dead.Any(f => f.GetProperty("control").GetString() == "p1.8" && f.GetProperty("label").GetString() == "Spare" && f.GetProperty("page").GetString() == "Home"
            && f.GetProperty("join").GetString() == "d99" && f.GetProperty("suggestion").GetString()!.Length > 0), "Spare in JSON: " + r.Text);
        Assert.True(r.Json.GetProperty("missingFeedback").EnumerateArray().Any(f => f.GetProperty("label").GetString() == "Warming"), "Warming in JSON");
        Assert.Equal("medium", r.Json.GetProperty("confidence").GetString(), "confidence");
        var bad = Call(c, "check_panel_wiring", new() { ["slot"] = 1, ["ipId"] = "44" });
        Assert.True(bad.IsError && bad.Text.Contains("03"), "a wrong IP ID names the loaded one: " + bad.Text);
    }

    [Test]
    public static void Coverage_reports_panel_ui_controls_untouched_until_pushed()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        Assert.True(!Call(c, "start_coverage", new() { ["slot"] = 1 }).IsError, "start");

        JsonElement Panel(JsonElement report) => report.GetProperty("panelUi").EnumerateArray().Single(p => p.GetProperty("ipId").GetString() == "03");
        bool Untouched(JsonElement panel, string label) => panel.GetProperty("untouchedByPage").GetProperty("Home").EnumerateArray().Any(x => x.GetString()!.EndsWith(" " + label));

        var r1 = Call(c, "get_coverage", new() { ["slot"] = 1, ["section"] = "panel" });
        Assert.True(!r1.IsError, "report: " + r1.Text);
        var p1 = Panel(r1.Json);
        Assert.True(Untouched(p1, "Projector On") && Untouched(p1, "Volume"), "nothing touched yet: " + p1);
        Assert.Equal(0, p1.GetProperty("controls").GetProperty("covered").GetInt32(), "no control touched");
        Assert.True(p1.GetProperty("untouched").EnumerateArray().Any(x => x.GetProperty("id").GetString() == "p1.2" && x.GetProperty("tool").GetString() == "press_panel_button"), "detailed list");
        Assert.True(!r1.Json.TryGetProperty("neverPressed", out var np) || np.ValueKind == JsonValueKind.Null, "section=panel leaves the generated panel's lists out");

        var sg = PanelUi.FindSmartGraphics(s.P, 1, null).Project!;
        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        var projector = PanelUi.Resolve(sg, "Projector On");
        PanelUi.Push(dev, projector, true); PanelUi.Push(dev, projector, false);
        Assert.True(PanelUiTests.WaitFor(() => PanelUi.State(dev, projector).On == true), "the program answers");

        var r2 = Call(c, "get_coverage", new() { ["slot"] = 1 });
        var p2 = Panel(r2.Json);
        Assert.True(!Untouched(p2, "Projector On") && Untouched(p2, "Volume"), "Projector On is touched now: " + p2);
        Assert.Equal(1, p2.GetProperty("controls").GetProperty("covered").GetInt32(), "one control touched");
        Assert.True(!p2.GetProperty("feedbackNeverChanged").EnumerateArray().Any(f => f.GetProperty("join").GetString() == "d10"), "its feedback changed");
        Assert.True(p2.GetProperty("feedbackNeverChanged").EnumerateArray().Any(f => f.GetProperty("label").GetString() == "Warming"), "Warming never changed");
        Assert.True(r2.Json.TryGetProperty("neverPressed", out var np2) && np2.ValueKind == JsonValueKind.Array, "the existing lists are still there");

        var sum = Call(c, "get_coverage", new() { ["slot"] = 1, ["section"] = "summary" });
        var ps = Panel(sum.Json);
        Assert.True(ps.GetProperty("controls").GetProperty("covered").GetInt32() == 1 && (!ps.TryGetProperty("untouched", out var u) || u.ValueKind == JsonValueKind.Null), "summary: ratios only: " + ps);
    }
}
