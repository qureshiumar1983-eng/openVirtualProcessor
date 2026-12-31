using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Hub;
using OpenVP.Server;
using OpenVP.Server.Mcp;

namespace OpenVP.Tests;

/// <summary>The MCP tools, prompts and texts as one set: names that exist, one name for one thing, sizes, hints, and the prompts for looking after rooms.</summary>
public static partial class McpSetTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string? bearer = null) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + (bearer ?? s.Key) }
    })).GetAwaiter().GetResult());

    private static string Prompt(McpClient c, string name, Dictionary<string, object?> args) =>
        string.Concat(c.GetPromptAsync(name, args).GetAwaiter().GetResult().Messages.Select(m => m.Content).OfType<TextContentBlock>().Select(b => b.Text));

    private static bool Refused(Action a) { try { a(); return false; } catch (Exception) { return true; } }

    [GeneratedRegex(@"(?<![\w/.\\-])[a-z]+(?:_[a-z0-9]+)+(?![\w*])")] private static partial Regex Name();

    /// <summary>Words with an underscore that are no tool: actions, fault kinds, and signal names in examples.</summary>
    private static readonly HashSet<string> NotTools = ["take_down", "who_set", "switch_back", "refuse_connections", "power_fb"];

    /// <summary>A call without an action must not change anything, so a tool's default action is one of these.</summary>
    private static readonly HashSet<string> Reading = ["list", "status", "read", "get", "find", "service", "diff"];

    [Test]
    public static void Every_text_an_assistant_gets_names_only_tools_and_prompts_that_exist()
    {
        using var s = new OpsTestServer();
        using var conn = Connect(s);
        var c = conn.Client;
        var tools = c.ListToolsAsync().GetAwaiter().GetResult();
        var prompts = c.ListPromptsAsync().GetAwaiter().GetResult();
        var known = tools.Select(t => t.Name).Concat(prompts.Select(p => p.Name)).Concat(NotTools).ToHashSet();
        foreach (var name in new[] { "diagnose_room", "morning_review", "commission_room", "investigate_overnight" }) Assert.True(known.Contains(name), "prompt " + name);

        var texts = new List<(string From, string Text)> { ("the instructions", c.ServerInstructions!), ("the guide", McpGuide.Text) };
        texts.AddRange(tools.Select(t => (t.Name, t.Description + " " + t.JsonSchema.GetRawText())));
        foreach (var p in prompts)
        {
            // Every argument filled in, and only those that are needed: both texts have to be right.
            object Value(string n) => n == "slot" ? 1 : "x";
            texts.Add((p.Name, Prompt(c, p.Name, p.ProtocolPrompt.Arguments!.ToDictionary(a => a.Name, a => (object?)Value(a.Name)))));
            texts.Add((p.Name, Prompt(c, p.Name, p.ProtocolPrompt.Arguments!.Where(a => a.Required == true).ToDictionary(a => a.Name, a => (object?)Value(a.Name)))));
        }
        var wrong = texts.SelectMany(t => Name().Matches(t.Text).Select(m => m.Value).Where(n => !known.Contains(n)).Distinct().Select(n => $"{t.From}: {n}")).Distinct().ToList();
        Assert.True(wrong.Count == 0, "names that don't exist: " + string.Join("; ", wrong));

        // Nothing is left out of the guide that an assistant would then never hear of in one place.
        var missing = tools.Select(t => t.Name).Where(n => !Regex.IsMatch(McpGuide.Text, $@"\b{n}\b")).ToList();
        Assert.True(missing.Count == 0, "not in the guide: " + string.Join(", ", missing));
    }

    [Test]
    public static void The_tools_are_one_set()
    {
        using var s = new OpsTestServer();
        using var conn = Connect(s);
        var c = conn.Client;
        var bad = new List<string>();
        foreach (var t in c.ListToolsAsync().GetAwaiter().GetResult())
        {
            var hints = t.ProtocolTool.Annotations;
            if (hints?.ReadOnlyHint != true && hints?.DestructiveHint == null) bad.Add($"{t.Name} says neither that it only reads nor whether it is destructive");
            if (string.IsNullOrWhiteSpace(t.ProtocolTool.Title)) bad.Add($"{t.Name} has no title");
            if (t.Description.Length > McpInstructions.MaxLength) bad.Add($"{t.Name}'s description has {t.Description.Length} characters; some clients cut it at {McpInstructions.MaxLength}");
            if (!t.JsonSchema.TryGetProperty("properties", out var props)) continue;
            foreach (var p in props.EnumerateObject())
            {
                if (p.Name is "limit" or "top" or "count") bad.Add($"{t.Name}: {p.Name} is called max everywhere");
                if (p.Name is "run" or "capture" or "check" or "recording" or "script_id") bad.Add($"{t.Name}: {p.Name} is called {p.Name}Id everywhere");
                if (p.Name == "action" && p.Value.TryGetProperty("default", out var d) && !Reading.Contains(d.GetString()!)) bad.Add($"{t.Name}: {d} is what happens without an action");
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.True(McpInstructions.Text.Length <= McpInstructions.MaxLength && c.ServerInstructions == McpInstructions.Text, $"the instructions are short: {McpInstructions.Text.Length}");
        Assert.True(HubRouter.Instructions.Length <= McpInstructions.MaxLength, $"the hub's own part too: {HubRouter.Instructions.Length}");
        Assert.True(!McpInstructions.Tools.Contains("openvp://") && !McpInstructions.Tools.Contains("prompts"), "the hub has no prompts and resources, so it doesn't promise them");
    }

    [Test]
    public static void The_prompts_for_looking_after_rooms_fit_the_slot_and_the_account()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var conn = Connect(s);
        var c = conn.Client;
        var d = Prompt(c, "diagnose_room", new() { ["slot"] = 1, ["problem"] = "the picture is gone" });
        Assert.True(d.Contains("Allow AI testing (MCP)") && d.Contains("troubleshoot_room 1") && d.Contains("the picture is gone") && d.Contains("only after a yes"), d);
        var all = Prompt(c, "morning_review", new());
        Assert.True(all.Contains("Only look") && !all.Contains("with slot") && !all.Contains("Allow AI testing"), "all rooms: " + all);
        Assert.True(Prompt(c, "morning_review", new() { ["slot"] = 1 }).Contains("service_desk with slot 1"), "or one");
        Assert.True(Prompt(c, "commission_room", new() { ["slot"] = 1 }).Contains("You can't confirm, waive or sign"), "what a person does");
        var night = Prompt(c, "investigate_overnight", new() { ["slot"] = 1, ["from"] = "2d" });
        Assert.True(night.Contains("with slot 1 with from 2d and level Warning") && night.Contains("reproduce_failure 1"), night);
        Assert.True(Prompt(c, "investigate_overnight", new()).Contains("16h"), "the default");

        var token = s.Post("/api/tokens", new { name = "ro2", scope = "read-only", slots = new[] { 2 } }).Json.GetProperty("token").GetString()!;
        using var limited = Connect(s, token);
        var two = limited.Client;
        foreach (var name in new[] { "diagnose_room", "commission_room", "morning_review", "investigate_overnight" })
            Assert.True(Refused(() => Prompt(two, name, new() { ["slot"] = 1 })), name + " for another account's slot");
        Assert.True(Prompt(two, "morning_review", new()).Length > 100, "its own rooms");
        Assert.True(two.ReadResourceAsync("openvp://guide").GetAwaiter().GetResult().Contents.OfType<TextResourceContents>().Single().Text == McpGuide.Text, "the guide");
    }

    [Test]
    public static void What_the_overnight_and_morning_prompts_call_works_for_a_reader_and_changes_nothing()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var token = s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!;
        using var conn = Connect(s, token);
        var c = conn.Client;
        foreach (var (tool, args) in new (string, Dictionary<string, object?>)[]
        {
            ("get_room_health", new() { ["plain"] = true }), ("get_room_health", new() { ["trends"] = true }), ("get_room_health", new() { ["slot"] = 1, ["commissioning"] = true }), ("get_room_health", new() { ["setup"] = true }),
            ("get_health_run", new() { ["slot"] = 1, ["max"] = 5 }), ("service_desk", new() { ["max"] = 5 }), ("list_alerts", new() { ["history"] = 100 }), ("list_schedules", new()), ("room_meetings", new()),
            ("known_issues", new()), ("run_without", new() { ["slot"] = 1 }), ("care_tasks", new()), ("room_assets", new() { ["slot"] = 1 }), ("room_paperwork", new() { ["slot"] = 1, ["action"] = "status" }),
            ("get_metrics", new() { ["view"] = "uptime", ["range"] = "24h", ["slot"] = 1 }), ("summarize_log", new() { ["slot"] = 1, ["from"] = "16h", ["level"] = "Warning" }), ("query_log", new() { ["slot"] = 1, ["oldestFirst"] = true, ["max"] = 5 }),
            ("flight_recorder_status", new() { ["slot"] = 1 }), ("follow_press", new() { ["slot"] = 1, ["action"] = "list" }), ("list_watched_devices", new() { ["slot"] = 1 }), ("list_device_faults", new() { ["slot"] = 1 }),
            ("self_healing", new() { ["slot"] = 1 }), ("list_triggers", new() { ["slot"] = 1 }), ("get_known_good", new() { ["slot"] = 1 }), ("program_versions", new() { ["slot"] = 1 }), ("list_problem_reports", new() { ["status"] = "all" }),
            ("reproduce_failure", new() { ["slot"] = 1 }), ("bisect_versions", new() { ["slot"] = 1 }), ("troubleshoot_room", new() { ["slot"] = 1, ["symptom"] = "no-picture" }), ("find_playbooks", new() { ["slot"] = 1, ["symptom"] = "no-picture" }),
            ("fix_memory", new() { ["symptom"] = "no-picture" }), ("check_device_network", new() { ["slot"] = 1 })
        })
        {
            var r = McpStateTests.CallTool(c, tool, args);
            Assert.True(!r.IsError, tool + ": " + r.Text);
        }
        // Actions are read the same way everywhere, and a wrong one lists the right ones.
        Assert.True(!McpStateTests.CallTool(c, "care_tasks", new() { ["action"] = " List " }).IsError, "any case");
        Assert.True(McpStateTests.CallTool(c, "service_desk", new() { ["action"] = "dance" }).Text.Contains("action must be list, assign, note or close."), "says what it takes");
        Assert.True(McpStateTests.CallTool(c, "script_status", new() { ["slot"] = 1, ["action"] = "dance" }).Text.Contains("action must be status or stop."), "says what it takes");
        Assert.True(McpStateTests.CallTool(c, "room_assets", new() { ["action"] = "SAVE", ["slot"] = 1 }).IsError, "another spelling gets round no permission");
    }

    [Test]
    public static void An_answer_that_is_far_too_long_is_cut_and_says_so()
    {
        var small = new CallToolResult { Content = [new TextContentBlock { Text = "abc" }] };
        Assert.True(ReferenceEquals(small, McpOutput.Cut(small, 3)) && small.Content.Count == 1, "left alone");
        var picture = new ImageContentBlock { Data = new byte[] { 1 }, MimeType = "image/png" };
        var cut = McpOutput.Cut(new CallToolResult { IsError = false, Content = [new TextContentBlock { Text = "abc😀def" }, picture, new TextContentBlock { Text = "ghi" }] }, 4);
        var text = cut.Content.OfType<TextContentBlock>().Select(t => t.Text).ToList();
        Assert.True(text.Count == 2 && text[0].Contains("had 11 characters") && text[1] == "abc" && cut.Content.Contains(picture) && cut.IsError != true, string.Join("|", text));
    }
}
