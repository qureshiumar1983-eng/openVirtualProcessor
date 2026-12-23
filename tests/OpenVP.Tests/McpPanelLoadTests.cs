using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>Loading, listing and removing the real touch-panel projects over MCP (load_panel, list_panels, remove_panel).</summary>
public static class McpPanelLoadTests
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

    /// <summary>A tiny CH5 project: a zip with an index.html.</summary>
    private static byte[] TinyCh5()
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var w = new StreamWriter(z.CreateEntry("index.html").Open(), Encoding.UTF8);
            w.Write("<!doctype html><html><body><button>Power</button></body></html>");
        }
        return ms.ToArray();
    }

    [Test]
    public static void Load_panel_by_path_and_base64_lists_and_removes_it()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        using var c = Connect(s, s.Key);

        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "load_panel", "list_panels", "remove_panel" }) Assert.True(tools.Contains(t), "tool " + t);

        // By path, for a panel the program has (03).
        var byPath = Call(c, "load_panel", new() { ["slot"] = 1, ["ipId"] = "03", ["path"] = PanelUiTests.SamplePanel });
        Assert.True(!byPath.IsError, "load by path: " + byPath.Text);
        var j = byPath.Json;
        Assert.Equal("smart-graphics", j.GetProperty("kind").GetString(), "kind");
        Assert.Equal("03", j.GetProperty("ipId").GetString(), "ip id");
        var pages = j.GetProperty("pages").EnumerateArray().ToList();
        Assert.True(pages.Count >= 3 && pages[0].GetProperty("objects").GetInt32() > 0, "pages with object counts: " + byPath.Text);
        Assert.True(pages.Any(p => p.GetProperty("kind").GetString() == "subpage"), "the Lighting subpage is listed");
        Assert.True(j.GetProperty("report").TryGetProperty("unsupported", out _), "the import report is returned");
        Assert.True(j.GetProperty("device").GetProperty("present").GetBoolean(), "the program has a device at 03: " + byPath.Text);
        Assert.True(j.GetProperty("device").GetProperty("type").GetString()!.Length > 0, "and its type");
        Assert.True(j.GetProperty("next").GetString()!.Contains("list_panel_controls"), "says to call list_panel_controls next");
        Assert.Equal("smart-graphics", PanelUi.Find(s.P, 1, "03").Kind, "it is what PanelUi sees");

        // By base64, for an IP ID the program doesn't have (0A): loads, but says so.
        var b64 = Convert.ToBase64String(File.ReadAllBytes(PanelUiTests.SamplePanel));
        var byB64 = Call(c, "load_panel", new() { ["slot"] = 1, ["ipId"] = "0A", ["contentBase64"] = b64, ["fileName"] = "SmartObjectPanel.openvp-sg.json" });
        Assert.True(!byB64.IsError && !byB64.Json.GetProperty("device").GetProperty("present").GetBoolean(), "load by base64, no device at 0A: " + byB64.Text);

        // Loading again replaces it.
        var again = Call(c, "load_panel", new() { ["slot"] = 1, ["ipId"] = "0A", ["contentBase64"] = b64, ["fileName"] = "SmartObjectPanel.openvp-sg.json" });
        Assert.True(!again.IsError && again.Json.GetProperty("replaced").ValueKind == JsonValueKind.Object, "a reload says what it replaced: " + again.Text);

        // CH5 over the smart-graphics project at 0A: one project per IP ID.
        var ch5 = Call(c, "load_panel", new() { ["slot"] = 1, ["ipId"] = "0A", ["contentBase64"] = Convert.ToBase64String(TinyCh5()), ["fileName"] = "Tiny.ch5z" });
        Assert.True(!ch5.IsError && ch5.Json.GetProperty("kind").GetString() == "ch5", "a .ch5z loads as CH5: " + ch5.Text);
        Assert.True(ch5.Json.GetProperty("next").GetString()!.Contains("list_controls"), "and says its controls can't be listed");
        Assert.Equal("ch5", PanelUi.Find(s.P, 1, "0A").Kind, "the CH5 project replaced the smart graphics");

        var list = Call(c, "list_panels", new() { ["slot"] = 1 });
        Assert.True(!list.IsError, "list_panels: " + list.Text);
        var items = list.Json.EnumerateArray().ToList();
        Assert.Equal(2, items.Count, "two projects: " + list.Text);
        Assert.Equal("03", items[0].GetProperty("ipId").GetString(), "by IP ID");
        Assert.True(items[0].GetProperty("objects").GetInt32() > 0 && items[0].GetProperty("uploadedAt").ValueKind == JsonValueKind.String, "objects and load time");
        Assert.True(items[0].GetProperty("device").GetProperty("present").GetBoolean() && !items[0].GetProperty("device").GetProperty("online").GetBoolean(), "device present, no panel online");
        Assert.Equal("ch5", items[1].GetProperty("kind").GetString(), "the CH5 one");
        Assert.Equal(2, Call(c, "list_panels", new()).Json.GetArrayLength(), "every slot");

        // The web console sees the same projects.
        Assert.True(s.Get("/api/panels/sg").Text.Contains("\"ipId\":\"03\""), "the console lists the smart-graphics project");
        Assert.True(s.Get("/api/panels").Text.Contains("\"ipId\":\"0A\""), "and the CH5 one");
        var acts = s.Get("/api/activity").Json.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
        Assert.True(acts.Contains("panel.upload"), "an activity entry like the console's upload");

        var rm = Call(c, "remove_panel", new() { ["slot"] = 1, ["ipId"] = "0A" });
        Assert.True(!rm.IsError && rm.Json.GetProperty("removed").GetBoolean(), "removed: " + rm.Text);
        Assert.True(Call(c, "remove_panel", new() { ["slot"] = 1, ["ipId"] = "0A" }).Text.Contains("03"), "removing again says what is loaded");
        Assert.True(!Call(c, "remove_panel", new() { ["slot"] = 1, ["ipId"] = "3" }).IsError, "one hex digit works");
        Assert.Equal(0, Call(c, "list_panels", new() { ["slot"] = 1 }).Json.GetArrayLength(), "nothing left");
        Assert.True(s.Get("/api/activity").Json.EnumerateArray().Any(e => e.GetProperty("action").GetString() == "panel.remove"), "removal is in the activity feed");
    }

    [Test]
    public static void Load_panel_refuses_bad_input_and_checks_permission_and_test_slots()
    {
        using var s = new OpsTestServer();
        using var c = Connect(s, s.Key);
        var b64 = Convert.ToBase64String(File.ReadAllBytes(PanelUiTests.SamplePanel));
        (bool IsError, string Text, JsonElement Json) Load(Dictionary<string, object?> args) { args["slot"] = 1; args.TryAdd("ipId", "03"); return Call(c, "load_panel", args); }

        var rel = Load(new() { ["path"] = "samples/SmartObjectPanel.openvp-sg.json" });
        Assert.True(rel.IsError && rel.Text.Contains("full path"), "a relative path is refused: " + rel.Text);
        var two = Load(new() { ["path"] = PanelUiTests.SamplePanel, ["contentBase64"] = b64, ["fileName"] = "x.json" });
        Assert.True(two.IsError && two.Text.Contains("one way"), "two sources are refused: " + two.Text);
        Assert.True(Load(new()).Text.Contains("one way"), "no source is refused");
        foreach (var bad in new[] { "00", "FF", "zz", "" })
        {
            var r = Load(new() { ["ipId"] = bad, ["contentBase64"] = b64, ["fileName"] = "x.json" });
            Assert.True(r.IsError && r.Text.Contains("01 to FE"), $"IP ID '{bad}' is refused: " + r.Text);
        }
        var missing = Load(new() { ["path"] = Path.Combine(s.Dir, "nope.vtz") });
        Assert.True(missing.IsError && missing.Text.Contains("no file"), "a missing file: " + missing.Text);
        var dir = Path.Combine(s.Dir, "adir.vtz"); Directory.CreateDirectory(dir);
        Assert.True(Load(new() { ["path"] = dir }).IsError, "a folder isn't a file");
        var junk = Path.Combine(s.Dir, "junk.vtz"); File.WriteAllText(junk, "not a project");
        var unreadable = Load(new() { ["path"] = junk });
        Assert.True(unreadable.IsError && unreadable.Text.Contains("junk.vtz"), "an unreadable project is a clear error: " + unreadable.Text);
        var type = Load(new() { ["contentBase64"] = b64, ["fileName"] = "Room.cpz" });
        Assert.True(type.IsError && type.Text.Contains(".ch5z"), "a program isn't a panel project: " + type.Text);
        var name = Load(new() { ["contentBase64"] = b64, ["fileName"] = "../x.json" });
        Assert.True(name.IsError && name.Text.Contains("plain file name"), "a file name with folders is refused: " + name.Text);
        Assert.True(Load(new() { ["contentBase64"] = "%%%", ["fileName"] = "x.json" }).Text.Contains("base64"), "bad base64");
        Assert.True(Load(new() { ["contentBase64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("<html/>")), ["fileName"] = "Bad.ch5z" }).IsError, "a .ch5z that isn't a zip");
        Assert.True(Load(new() { ["url"] = "file:///etc/passwd" }).Text.Contains("http"), "only http(s) addresses");
        Assert.True(Load(new() { ["url"] = "http://169.254.169.254/x.vtz" }).Text.Contains("link-local"), "the URL rules of load_program_from_url");
        Assert.Equal(0, PanelUi.ForSlot(s.P, 1).Count, "nothing was loaded");

        string Token(object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
        using var op = Connect(s, Token(new { name = "op", scope = "operator" }));
        var denied = Call(op, "load_panel", new() { ["slot"] = 1, ["ipId"] = "03", ["contentBase64"] = b64, ["fileName"] = "x.json" });
        Assert.True(denied.IsError && denied.Text.Contains("LoadProgram"), "an operator can't load panels (the console's upload needs LoadProgram): " + denied.Text);
        Assert.True(!Call(op, "list_panels", new() { ["slot"] = 1 }).IsError, "but may list them");
        Assert.True(Call(op, "remove_panel", new() { ["slot"] = 1, ["ipId"] = "03" }).Text.Contains("LoadProgram"), "or remove them");
    }

    [Test]
    public static void Load_panel_is_a_change_under_the_test_slot_rule()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        using var c = Connect(s, s.Key);
        var b64 = Convert.ToBase64String(File.ReadAllBytes(PanelUiTests.SamplePanel));
        var r = Call(c, "load_panel", new() { ["slot"] = 1, ["ipId"] = "03", ["contentBase64"] = b64, ["fileName"] = "x.openvp-sg.json" });
        Assert.True(r.IsError && r.Text.Contains("Allow AI testing (MCP)"), "refused on an unmarked slot: " + r.Text);
        Assert.True(!Call(c, "list_panels", new() { ["slot"] = 1 }).IsError, "listing still works");
        Assert.True(Call(c, "remove_panel", new() { ["slot"] = 1, ["ipId"] = "03" }).Text.Contains("Allow AI testing"), "removing is refused too");
    }
}
