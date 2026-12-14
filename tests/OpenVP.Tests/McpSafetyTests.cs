using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>MCP test slots (OpenVP:McpRequireTestSlot and the slot's "Allow AI testing" box), prompts and resources.</summary>
public static class McpSafetyTests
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
            Endpoint = new Uri(s.Url + "/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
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

    /// <summary>The text of a resource, or the error message when reading it fails.</summary>
    private static (bool Ok, string Text) Read(Conn c, string uri)
    {
        try
        {
            var r = c.Client.ReadResourceAsync(uri).GetAwaiter().GetResult();
            return (true, string.Concat(r.Contents.OfType<TextResourceContents>().Select(x => x.Text)));
        }
        catch (Exception e) { return (false, e.Message); }
    }

    private static string Token(OpsTestServer s, object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Test_slot_required_refuses_changes_on_unmarked_slots_until_the_user_ticks_the_box()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var c = Connect(s, s.Key);

        var slots = Call(c, "list_slots", new());
        Assert.True(!slots.IsError && !slots.Json[0].GetProperty("aiTesting").GetBoolean(), "list_slots says slot 1 can't be changed: " + slots.Text);
        var slot = Call(c, "get_slot", new() { ["slot"] = 1 });
        Assert.True(!slot.Json.GetProperty("mcpTesting").GetBoolean() && !slot.Json.GetProperty("mcpTestingAllowed").GetBoolean(), "and so does get_slot: " + slot.Text);

        var press = Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(press.IsError && press.Text.Contains("Allow AI testing (MCP)") && press.Text.Contains("can't change this setting yourself"), "a press is refused with what to ask the user: " + press.Text);
        Assert.True(Call(c, "set_value", new() { ["slot"] = 1, ["control"] = "toggle_press", ["value"] = "1" }).IsError, "set_value too");
        Assert.True(Call(c, "control_slot", new() { ["slot"] = 1, ["action"] = "start" }).IsError, "start too (Operate, no lock)");
        Assert.True(Call(c, "control_slot", new() { ["slot"] = 1, ["action"] = "restart" }).IsError, "restart too");
        Assert.True(Call(c, "test_all_buttons", new() { ["slot"] = 1 }).IsError, "the button sweep too");
        Assert.True(Call(c, "run_console_command", new() { ["slot"] = 1, ["command"] = "HELP" }).IsError, "console commands too");
        Assert.True(Call(c, "replay_recording", new() { ["slot"] = 1 }).Text.Contains("AI testing"), "replays too");
        Assert.True(s.Get("/api/audit").Text.Contains("isn't marked for AI testing"), "refusals are in the audit log");

        // Reading works either way.
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
        {
            ("list_controls", new() { ["slot"] = 1 }), ("read_signals", new() { ["slot"] = 1 }), ("read_log", new() { ["slot"] = 1 }),
            ("get_exceptions", new() { ["slot"] = 1 }), ("list_recordings", new() { ["slot"] = 1 }),
            ("wait_for_signal", new() { ["slot"] = 1, ["signal"] = "toggle_fb", ["expected"] = "0", ["timeoutMs"] = 50 })
        })
            Assert.True(!Call(c, tool, args).IsError, tool + " still reads");

        // The user ticks the box (REST, as the console does): presses work, and the setting is saved in slot.json.
        var put = s.Put("/api/slots/1/settings", new { mcpTesting = true });
        Assert.Equal(200, put.Status, "mark slot 1 for testing");
        Assert.True(put.Json.GetProperty("mcpTesting").GetBoolean() && put.Json.GetProperty("mcpTestingAllowed").GetBoolean(), "reported: " + put.Text);
        var ok = Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(!ok.IsError, "now the press works: " + ok.Text);
        Assert.True(Call(c, "list_slots", new()).Json[0].GetProperty("aiTesting").GetBoolean(), "and list_slots says so");
        Assert.True(File.ReadAllText(Path.Combine(s.P.Slot(1).Directory, "slot.json")).Contains("\"mcpTesting\": true"), "saved in slot.json, which backups and exports copy");

        // The slot lock still applies on a test slot.
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "lock slot 1");
        using var op = Connect(s, Token(s, new { name = "op", scope = "operator" }));
        var locked = Call(op, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        Assert.True(locked.IsError && locked.Text.Contains("locked", StringComparison.OrdinalIgnoreCase), "a locked test slot still refuses presses: " + locked.Text);
        Assert.Equal(200, s.Delete("/api/slots/1/lock").Status, "unlock");

        // Unticked again: refused again.
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = false }).Status, "unmark");
        Assert.True(Call(c, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" }).IsError, "refused again");
    }

    [Test]
    public static void Test_slot_flag_cant_be_set_over_mcp_and_is_off_by_default()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        // No tool takes the setting: nothing an assistant can call mentions it.
        foreach (var t in c.Client.ListToolsAsync().GetAwaiter().GetResult())
        {
            var schema = t.JsonSchema.GetRawText();
            Assert.True(!(schema.Contains("mcpTesting", StringComparison.OrdinalIgnoreCase) || t.Name.Contains("setting", StringComparison.OrdinalIgnoreCase)),
                $"tool {t.Name} could change slot settings: {schema}");
        }
        // Even a console command can't be used to get round it (refused before it runs).
        Assert.True(Call(c, "run_console_command", new() { ["slot"] = 1, ["command"] = "HELP" }).IsError, "console refused on an unmarked slot");
        Assert.True(!s.Get("/api/slots/1").Json.GetProperty("mcpTesting").GetBoolean(), "still not marked");

        // Changing it over REST needs the same permission as the other slot settings (LoadProgram): an operator token can't.
        var req = new HttpRequestMessage(HttpMethod.Put, s.Url + "/api/slots/1/settings") { Content = new StringContent("{\"mcpTesting\":true}", System.Text.Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token(s, new { name = "op", scope = "operator" }));
        Assert.Equal(403, (int)s.Http.Send(req).StatusCode, "an operator can't mark a slot");

        // With the setting off (the default), every slot may be changed, as before.
        using var d = new OpsTestServer();
        d.LoadSample(1);
        using var dc = Connect(d, d.Key);
        Assert.True(!Call(dc, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" }).IsError, "default: presses work on any slot");
        Assert.True(Call(dc, "list_slots", new()).Json[0].GetProperty("aiTesting").GetBoolean(), "and list_slots says so");
    }

    [Test]
    public static void Test_slot_flag_survives_a_restart()
    {
        var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "mark slot 1");
        s.App.StopAsync().GetAwaiter().GetResult();
        s.App.DisposeAsync().AsTask().GetAwaiter().GetResult();
        using var again = new OpsTestServer(existingData: s.Dir, more: "--OpenVP:McpRequireTestSlot=true");
        Assert.True(again.Get("/api/slots/1").Json.GetProperty("mcpTesting").GetBoolean(), "still marked after a restart");
        using var c = Connect(again, again.Key);
        Assert.True(Call(c, "list_slots", new()).Json[0].GetProperty("aiTesting").GetBoolean(), "and MCP sees it");
        Assert.True(!Call(c, "list_slots", new()).Json[1].GetProperty("aiTesting").GetBoolean(), "slot 2 still isn't");
    }

    [Test]
    public static void Mcp_prompts_list_and_return_plans_that_name_the_tools()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var c = Connect(s, s.Key);
        var prompts = c.Client.ListPromptsAsync().GetAwaiter().GetResult().Select(p => p.Name).ToHashSet();
        foreach (var name in new[] { "smoke_test_slot", "regression_check", "test_button", "investigate_failure" })
            Assert.True(prompts.Contains(name), "prompt " + name);

        string Get(string name, Dictionary<string, object?> args) =>
            string.Concat(c.Client.GetPromptAsync(name, args).GetAwaiter().GetResult().Messages.Select(m => m.Content).OfType<TextContentBlock>().Select(b => b.Text));

        var smoke = Get("smoke_test_slot", new() { ["slot"] = 1 });
        Assert.True(smoke.Contains("test_all_buttons 1") && smoke.Contains("get_exceptions"), "the smoke test names the tools: " + smoke);
        Assert.True(smoke.Contains("Allow AI testing (MCP)"), "and warns that slot 1 isn't marked yet");
        var reg = Get("regression_check", new() { ["slot"] = 1, ["recording"] = "abc" });
        Assert.True(reg.Contains("replay_recording 1 with id abc"), "the regression check uses the recording: " + reg);
        Assert.True(Get("regression_check", new() { ["slot"] = 1 }).Contains("newest"), "or the newest");
        var button = Get("test_button", new() { ["slot"] = 1, ["control"] = "Toggle", ["expected"] = "toggle_fb comes on" });
        Assert.True(button.Contains("press_button") && button.Contains("wait_for_signal") && button.Contains("toggle_fb comes on"), "test_button: " + button);
        Assert.True(Get("investigate_failure", new() { ["slot"] = 1, ["signal"] = "toggle_fb" }).Contains("read_signals 1 with search \"toggle_fb\""), "investigate_failure");

        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "mark slot 1");
        Assert.True(!Get("smoke_test_slot", new() { ["slot"] = 1 }).Contains("Allow AI testing"), "no warning on a marked slot");
    }

    [Test]
    public static void Mcp_resources_list_read_and_respect_a_slot_limited_token()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        s.LoadSample(2);
        using var c = Connect(s, s.Key);
        var direct = c.Client.ListResourcesAsync().GetAwaiter().GetResult().Select(r => r.Uri).ToHashSet();
        Assert.True(direct.Contains("openvp://slots"), "openvp://slots is listed: " + string.Join(", ", direct));
        var templates = c.Client.ListResourceTemplatesAsync().GetAwaiter().GetResult().Select(r => r.UriTemplate).ToHashSet();
        foreach (var t in new[] { "openvp://slot/{slot}", "openvp://slot/{slot}/log", "openvp://slot/{slot}/signals", "openvp://slot/{slot}/controls", "openvp://slot/{slot}/exceptions" })
            Assert.True(templates.Contains(t), "template " + t + " in " + string.Join(", ", templates));

        var all = Read(c, "openvp://slots");
        Assert.True(all.Ok && JsonDocument.Parse(all.Text).RootElement.GetArrayLength() >= 2, "slots: " + all.Text);
        var one = Read(c, "openvp://slot/1");
        Assert.True(one.Ok && JsonDocument.Parse(one.Text).RootElement.GetProperty("state").GetString() == "Running", "slot 1: " + one.Text);
        var sigs = Read(c, "openvp://slot/1/signals");
        Assert.True(sigs.Ok && sigs.Text.Contains("toggle_fb"), "signals: " + sigs.Text[..Math.Min(300, sigs.Text.Length)]);
        var controls = Read(c, "openvp://slot/1/controls");
        Assert.True(controls.Ok && controls.Text.Contains("toggle_press"), "controls");
        Assert.True(Read(c, "openvp://slot/1/log").Ok, "log");
        var ex = Read(c, "openvp://slot/1/exceptions");
        Assert.True(ex.Ok && JsonDocument.Parse(ex.Text).RootElement.ValueKind == JsonValueKind.Array, "exceptions: " + ex.Text);
        Assert.True(!Read(c, "openvp://slot/99").Ok, "an unknown slot is an error");

        using var limited = Connect(s, Token(s, new { name = "ro2", scope = "read-only", slots = new[] { 2 } }));
        Assert.True(Read(limited, "openvp://slot/2/signals").Ok, "a token for slot 2 reads slot 2");
        var denied = Read(limited, "openvp://slot/1/signals");
        Assert.True(!denied.Ok, "but not slot 1: " + denied.Text);
        Assert.True(!Read(limited, "openvp://slot/1").Ok, "or slot 1's summary");
        var visible = JsonDocument.Parse(Read(limited, "openvp://slots").Text).RootElement.EnumerateArray().Select(x => x.GetProperty("slot").GetInt32()).ToList();
        Assert.True(visible.SequenceEqual(new[] { 2 }), "and the slot list only shows slot 2: " + string.Join(",", visible));
    }
}
