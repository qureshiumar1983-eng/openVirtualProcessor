using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>
/// Page navigation of a loaded panel project: page-flip, subpage and object visibility/enable joins read from XML and JSON exports,
/// <see cref="PanelPages"/> on the sample program, and the get_panel_page / wait_for_panel_page MCP tools.
/// </summary>
public static class PanelPagesTests
{
    private static MemoryStream B(string s) => new(Encoding.UTF8.GetBytes(s));

    // ------------------------------------------------------------------ parsing

    private const string NavXml = """
        <Project Name="Room">
          <Page Name="Home" Width="1024" Height="600" PageFlipJoin="20">
            <Button Name="Go" X="1" Y="1" Width="50" Height="50" Text="Go" DigitalPressJoin="11" VisibilityJoin="40" EnableJoin="41"/>
            <Button Name="Deep" X="60" Y="1" Width="50" Height="50" DigitalPressJoin="12" DigitalVisibilityJoin="42" DigitalEnableJoin="43"/>
            <Button Name="Plain" X="120" Y="1" Width="50" Height="50" DigitalPressJoin="13"/>
          </Page>
          <Page Name="Sources" Width="1024" Height="600" DigitalJoin="21"><Text Name="T" X="1" Y="1" Width="50" Height="20" Text="Sources"/></Page>
          <Page Name="Setup" Width="1024" Height="600"><Text Name="T" X="1" Y="1" Width="50" Height="20" Text="Setup"/></Page>
          <Subpage Name="Lighting" Width="400" Height="300" SubpageJoin="30"><Button Name="Off" X="1" Y="1" Width="50" Height="50" DigitalPressJoin="31" ShowJoin="44"/></Subpage>
          <Popup Name="Help" Width="400" Height="300" VisibilityJoin="32"><Text Name="H" X="1" Y="1" Width="50" Height="20" Text="Help"/></Popup>
        </Project>
        """;

    [Test]
    public static void Page_flip_subpage_and_object_visibility_joins_are_read_from_XML()
    {
        var p = SmartGraphics.Read(B(NavXml), "room.xml");
        SgPage Pg(string n) => p.Pages.First(x => x.Name == n);
        Assert.Equal(20u, Pg("Home").Join, "PageFlipJoin on a page");
        Assert.Equal(21u, Pg("Sources").Join, "DigitalJoin on a page");
        Assert.Equal(0u, Pg("Setup").Join, "no join");
        Assert.True(Pg("Lighting") is { Kind: "subpage", Join: 30 }, "SubpageJoin on a subpage");
        Assert.True(Pg("Help") is { Kind: "subpage", Join: 32 }, "VisibilityJoin on a popup");
        var go = Pg("Home").Objects.First(o => o.Name == "Go").Joins;
        Assert.True(go is { Press: 11, Visibility: 40, Enable: 41 }, "VisibilityJoin and EnableJoin on a button: " + go);
        var deep = Pg("Home").Objects.First(o => o.Name == "Deep").Joins;
        Assert.True(deep is { Press: 12, Visibility: 42, Enable: 43 }, "Digital*VisibilityJoin is not mistaken for a press join: " + deep);
        Assert.True(Pg("Home").Objects.First(o => o.Name == "Plain").Joins is { Visibility: 0, Enable: 0 }, "none when not given");
        Assert.Equal(44u, Pg("Lighting").Objects.Single().Joins.Visibility, "ShowJoin on an object");
    }

    [Test]
    public static void Page_and_visibility_joins_are_read_from_JSON_and_the_native_format()
    {
        var q = SmartGraphics.Read(B("""
            {"Pages":[
              {"Name":"Home","PageJoin":5,"Objects":[{"Type":"Button","Name":"A","Left":1,"Top":2,"Width":30,"Height":40,"PressJoin":12,"VisibilityJoin":7,"EnableJoin":8}]},
              {"Type":"Subpage","Name":"Pop","VisibilityJoin":9,"Objects":[{"Type":"Button","Name":"B","Left":1,"Top":2,"Width":30,"Height":40,"PressJoin":13}]}
            ]}
            """), "proj.json");
        Assert.Equal(5u, q.Pages.First(x => x.Name == "Home").Join, "PageJoin");
        Assert.True(q.Pages.First(x => x.Name == "Pop") is { Kind: "subpage", Join: 9 }, "subpage VisibilityJoin");
        Assert.True(q.Pages.First(x => x.Name == "Home").Objects.Single().Joins is { Press: 12, Visibility: 7, Enable: 8 }, "object joins from generic JSON");

        var n = SmartGraphics.Read(B("""{"openvpSmartGraphics":1,"pages":[{"name":"P","kind":"page","join":4,"objects":[{"type":"button","name":"B","x":1,"y":1,"w":9,"h":9,"joins":{"press":3,"visibility":6,"enable":7}}]}]}"""), "x.openvp-sg.json");
        Assert.Equal(4u, n.Pages.Single().Join, "native page join");
        Assert.True(n.Pages.Single().Objects.Single().Joins is { Press: 3, Visibility: 6, Enable: 7 }, "native visibility and enable joins");
    }

    // ------------------------------------------------------------------ PanelPages on the sample program

    private static void Tap(JoinDevice dev, PanelUiControl c) { PanelUi.Push(dev, c, true); PanelUi.Push(dev, c, false); }

    [Test]
    public static void The_current_page_and_subpages_follow_the_program()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        var sg = PanelUi.FindSmartGraphics(s.P, 1, null).Project!;
        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        Assert.True(dev != null, "device");

        Assert.True(PanelUiTests.WaitFor(() => PanelPages.Current(sg, dev).CurrentPage?.Name == "Home"), "starts on Home");
        var v = PanelPages.Current(sg, dev);
        Assert.Equal(0, v.VisibleSubpages.Count, "no subpage at start");
        Assert.Equal(0, v.Notes.Count, "nothing uncertain: " + string.Join(" | ", v.Notes));
        Assert.True(v.Pages[0] is { High: true, Showing: true } && v.Pages[1] is { High: false, Showing: false }, "page states");

        var lighting = PanelUi.Resolve(sg, "Lighting", "Home");
        var title2 = PanelUi.Resolve(sg, "p3.1");
        Assert.True(!(PanelPages.CanTouch(sg, dev, title2).Ok), "the Lighting subpage's text isn't on screen yet");
        Assert.True(PanelPages.CanTouch(sg, dev, lighting).Ok, "the Lighting button on Home is");
        Tap(dev!, lighting);
        Assert.True(PanelUiTests.WaitFor(() => PanelPages.Current(sg, dev).VisibleSubpages.Any(x => x.Name == "Lighting")), "Lighting shows");
        Assert.True(PanelPages.CanTouch(sg, dev, title2).Ok, "and its text is on screen: " + PanelPages.CanTouch(sg, dev, title2).Reason);
        Assert.True(PanelPages.OnScreen(sg, dev).Any(c => c.Id == "p3.1"), "listed on screen");
        Tap(dev!, lighting);
        Assert.True(PanelUiTests.WaitFor(() => PanelPages.Current(sg, dev).VisibleSubpages.Count == 0), "Lighting hides again");

        var homeBtn = PanelUi.Resolve(sg, "Home", "Sources");
        var (ok, why) = PanelPages.CanTouch(sg, dev, homeBtn);
        Assert.True(!ok && why.Contains("Sources") && why.Contains("Home"), "the Home button is on Sources, which isn't showing: " + why);

        Tap(dev!, PanelUi.Resolve(sg, "Sources", "Home"));
        Assert.True(PanelUiTests.WaitFor(() => PanelPages.Current(sg, dev).CurrentPage?.Name == "Sources"), "Sources shows");
        Assert.True(PanelPages.CanTouch(sg, dev, homeBtn).Ok, "now Home can be pressed");
        Assert.True(!(PanelPages.CanTouch(sg, dev, PanelUi.Resolve(sg, "Projector On")).Ok), "and Projector On can't");
        Assert.True(PanelPages.IsShowing(sg, dev, "sources").Showing && !PanelPages.IsShowing(sg, dev, "1").Showing, "IsShowing by name and number");
        Tap(dev!, homeBtn);
        Assert.True(PanelUiTests.WaitFor(() => PanelPages.Current(sg, dev).CurrentPage?.Name == "Home"), "back to Home");
    }

    [Test]
    public static void Uncertain_pages_and_hidden_or_disabled_controls_are_explained()
    {
        var proj = SmartGraphics.Read(B("""
            {"openvpSmartGraphics":1,"pages":[
              {"name":"A","kind":"page","join":1,"objects":[{"type":"button","name":"V","x":1,"y":1,"w":9,"h":9,"joins":{"press":5,"visibility":6,"enable":7}}]},
              {"name":"B","kind":"page","join":2,"objects":[]},
              {"name":"S","kind":"subpage","objects":[]}
            ]}
            """), "x.openvp-sg.json");
        var none = PanelPages.Current(proj, null);
        Assert.Equal("A", none.CurrentPage?.Name ?? "", "no device: the first page");
        Assert.True(none.Notes.Any(n => n.Contains("no device")) && none.Notes.Any(n => n.Contains("\"S\"")), "says why, and that S has no join: " + string.Join(" | ", none.Notes));

        var dev = new JoinDevice(1, 0x03, "test", "test");
        dev.SetFeedback(new JoinKey(SigKind.Digital, 1), true);
        dev.SetFeedback(new JoinKey(SigKind.Digital, 2), true);
        var both = PanelPages.Current(proj, dev);
        Assert.True(both.CurrentPage?.Name == "A" && both.Notes.Any(n => n.Contains("2 pages")), "two pages high is reported");
        dev.SetFeedback(new JoinKey(SigKind.Digital, 1), false);
        Assert.Equal("B", PanelPages.Current(proj, dev).CurrentPage?.Name ?? "", "B alone");
        dev.SetFeedback(new JoinKey(SigKind.Digital, 2), false);
        dev.SetFeedback(new JoinKey(SigKind.Digital, 1), true);

        var v = PanelUi.Resolve(proj, "V");
        var (ok, why) = PanelPages.CanTouch(proj, dev, v);
        Assert.True(!ok && why.Contains("hidden") && why.Contains("d6"), "hidden: " + why);
        Assert.True(!(PanelPages.OnScreen(proj, dev).Any()), "not on screen while hidden");
        dev.SetFeedback(new JoinKey(SigKind.Digital, 6), true);
        (ok, why) = PanelPages.CanTouch(proj, dev, v);
        Assert.True(!ok && why.Contains("disabled") && why.Contains("d7"), "disabled: " + why);
        dev.SetFeedback(new JoinKey(SigKind.Digital, 7), true);
        Assert.True(PanelPages.CanTouch(proj, dev, v).Ok, "visible and enabled");
    }

    // ------------------------------------------------------------------ MCP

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

    [Test]
    public static void Mcp_get_panel_page_and_wait_for_panel_page_follow_page_flips()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        using var c = Connect(s);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        Assert.True(tools.Contains("get_panel_page") && tools.Contains("wait_for_panel_page"), "tools listed");

        var w = Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "Home" });
        Assert.True(!(w.IsError), w.Text);
        var g = Call(c, "get_panel_page", new() { ["slot"] = 1 });
        Assert.True(!(g.IsError), g.Text);
        Assert.Equal("Home", g.Json.GetProperty("currentPage").GetProperty("name").GetString() ?? "", "current page");
        Assert.Equal("d20", g.Json.GetProperty("currentPage").GetProperty("join").GetString() ?? "", "its join");
        Assert.Equal(3, g.Json.GetProperty("pages").GetArrayLength(), "every page listed");
        var labels = g.Json.GetProperty("controls").EnumerateArray().Select(x => x.GetProperty("label").GetString()).ToList();
        Assert.True(labels.Contains("Projector On") && !labels.Contains("Home"), "only what's on Home: " + string.Join(", ", labels));

        // Sources: press it as a panel does, then wait for the page.
        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        var sg = PanelUi.FindSmartGraphics(s.P, 1, "03").Project!;
        var timeout = Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "Sources", ["timeoutMs"] = 100 });
        Assert.True(timeout.IsError && timeout.Text.Contains("Home"), "times out naming the page showing: " + timeout.Text);
        Tap(dev, PanelUi.Resolve(sg, "Sources", "Home"));
        w = Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "Sources", ["ipId"] = "03" });
        Assert.True(!(w.IsError), w.Text);
        Assert.True(w.Json.GetProperty("waitedMs").GetInt64() >= 0 && w.Json.GetProperty("currentPage").GetString() == "Sources", w.Text);
        g = Call(c, "get_panel_page", new() { ["slot"] = 1, ["ipId"] = "03" });
        labels = g.Json.GetProperty("controls").EnumerateArray().Select(x => x.GetProperty("label").GetString()).ToList();
        Assert.True(labels.Contains("Home") && !labels.Contains("Projector On"), "Sources' controls: " + string.Join(", ", labels));

        // Back home, then the Lighting subpage.
        Tap(dev, PanelUi.Resolve(sg, "Home", "Sources"));
        Assert.True(!(Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "1" }).IsError), "Home by number");
        Tap(dev, PanelUi.Resolve(sg, "Lighting", "Home"));
        w = Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "lighting" });
        Assert.True(!(w.IsError), w.Text);
        g = Call(c, "get_panel_page", new() { ["slot"] = 1 });
        Assert.Equal("Lighting", g.Json.GetProperty("visibleSubpages")[0].GetProperty("name").GetString() ?? "", "subpage visible");
        var light = g.Json.GetProperty("controls").EnumerateArray().First(x => x.GetProperty("label").GetString() == "Lighting" && x.GetProperty("type").GetString() == "button");
        Assert.True(light.GetProperty("on").GetBoolean(), "the Lighting button's feedback is on");

        Assert.True(Call(c, "wait_for_panel_page", new() { ["slot"] = 1, ["page"] = "Kitchen" }) is { IsError: true } k && k.Text.Contains("Pages:"), "unknown page lists the pages");
        Assert.True(Call(c, "get_panel_page", new() { ["slot"] = 2 }) is { IsError: true } e && e.Text.Contains("no panel project"), "slot without a project");
    }
}
