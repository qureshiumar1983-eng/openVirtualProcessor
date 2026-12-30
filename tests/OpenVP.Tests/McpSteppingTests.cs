using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>debug_control, set_breakpoints, debug_watches and read_history_at against a real server.</summary>
public static class McpSteppingTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public (bool IsError, string Text, JsonElement Json) Call(string tool, object args)
        {
            var d = JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
            var r = client.CallToolAsync(tool, d).GetAwaiter().GetResult();
            var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (r.IsError == true, text, j);
        }
        public JsonElement Ok(string tool, object args) { var r = Call(tool, args); Assert.True(!r.IsError, tool + ": " + r.Text); return r.Json; }
        public string Refused(string tool, object args) { var r = Call(tool, args); Assert.True(r.IsError, tool + " should be refused: " + r.Text); return r.Text; }
        public void Dispose() { try { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string? bearer = null) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + (bearer ?? s.Key) }
    })).GetAwaiter().GetResult());

    private static string Token(OpsTestServer s, object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
    private static string Str(JsonElement e, string p) => e.GetProperty(p).ToString();

    [Test]
    public static void Break_press_step_look_back_and_resume()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        var set = c.Ok("set_breakpoints", new { slot = 1, signals = new[] { "toggle_press", "no_such" }, autoResumeSeconds = 120 });
        Assert.True(Str(set, "state") == "armed" && Str(set, "heldBy") == "you" && Str(set, "unknownSignals").Contains("no_such"), "armed: " + set);
        var held = s.Get("/api/slots/1/step").Json.GetProperty("hold");
        Assert.True(held.GetProperty("by").GetString()!.Contains("MCP") && held.GetProperty("secondsLeft").GetDouble() > 60 && !held.TryGetProperty("key", out _), "the debugger window is told: " + held);

        c.Ok("press_button", new { slot = 1, control = "toggle_press", holdMs = 0, settleMs = 50 });
        var at = c.Ok("debug_control", new { slot = 1, waitMs = 5000 });
        Assert.True(Str(at, "state") == "paused" && Str(at.GetProperty("paused"), "signal") == "toggle_press", "stopped at the press: " + at);
        var first = at.GetProperty("paused").GetProperty("step").GetInt64();

        c.Ok("debug_control", new { slot = 1, action = "pause" }); // from here on, every change
        var step = c.Ok("debug_control", new { slot = 1, action = "step", steps = 2, waitMs = 5000 });
        Assert.True(Str(step, "state") == "paused" && step.GetProperty("paused").GetProperty("step").GetInt64() == first + 2, "two on: " + step);
        Assert.Equal(2, step.GetProperty("letThrough").GetArrayLength(), "and it lists what went through");

        var back = c.Ok("debug_control", new { slot = 1, action = "back", steps = 2, search = "toggle_press" });
        Assert.True(back.GetProperty("step").GetInt64() == first && back.GetProperty("signals")[0].GetProperty("then").GetBoolean(), "looking back: " + back);
        var same = c.Ok("read_history_at", new { slot = 1, seq = back.GetProperty("seq").GetInt64() });
        Assert.Equal(first, same.GetProperty("step").GetInt64(), "the same point by its change number");
        Assert.True(c.Ok("read_history_at", new { slot = 1, time = DateTimeOffset.Now.ToString("O") }).GetProperty("differentNow").GetInt32() == 0, "now is now");
        Assert.True(s.P.Slot(1).Stepper.IsPaused, "looking doesn't move the program");

        var run = c.Ok("debug_control", new { slot = 1, action = "resume" });
        Assert.True(Str(run, "state") == "running" && s.P.Slot(1).Stepper.BreakSignals.Count == 0, "running, breakpoints gone: " + run);
        var feed = s.Get("/api/activity?slot=1").Text;
        Assert.True(feed.Contains("Set breakpoints in slot 1") && feed.Contains("Let the program in slot 1 run again"), "in the activity feed: " + feed);
        c.Refused("read_history_at", new { slot = 1 });
        c.Refused("read_history_at", new { slot = 1, step = 9999 });
        c.Refused("read_history_at", new { slot = 1, time = "yesterday-ish" });
        c.Refused("set_breakpoints", new { slot = 1 });
        c.Refused("set_breakpoints", new { slot = 1, conditions = new[] { "((" } });
        c.Refused("debug_control", new { slot = 1, action = "pause", autoResumeSeconds = 3600 });
        c.Refused("debug_control", new { slot = 2, action = "pause" });
    }

    [Test]
    public static void Going_quiet_ends_it_and_the_assistant_and_the_feed_are_told()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var st = s.P.Slot(1).Stepper;
        long now = 0; st.Clock = () => Interlocked.Read(ref now);
        using var c = Connect(s);
        c.Ok("debug_control", new { slot = 1, action = "pause", waitMs = 0 });
        Assert.Equal(60, st.Hold!.Seconds, "60 s unless asked otherwise");
        Interlocked.Exchange(ref now, 60_000);
        Assert.Eventually(() => !st.Enabled, "runs by itself");
        Assert.Eventually(() => s.Get("/api/activity?slot=1").Json.ToString().Contains("went quiet for 60 s"), "in the activity feed");
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "step" }).Contains("went quiet"), "the next step says what happened");
    }

    [Test]
    public static void A_person_in_the_debugger_window_takes_over_or_lets_it_run()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var st = s.P.Slot(1).Stepper;
        using var c = Connect(s);
        c.Ok("debug_control", new { slot = 1, action = "pause", waitMs = 0 });
        var take = s.Post("/api/slots/1/step", new { });
        Assert.True(take.Status == 200 && take.Json.GetProperty("enabled").GetBoolean() && take.Json.GetProperty("hold").ValueKind == JsonValueKind.Null, "taken over: " + take.Text);
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "step" }).Contains("took over"), "the assistant is told");
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "pause" }).Contains("debugger window"), "and can't stop it again");
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "resume" }).Contains("debugger window"), "or let the person's program run");
        Assert.Equal(200, s.Post("/api/slots/1/step/run").Status, "the person lets it run");
        c.Ok("debug_control", new { slot = 1, action = "pause", waitMs = 0 });
        Assert.Equal(200, s.Post("/api/slots/1/step/run").Status, "a person's Run");
        Assert.True(st.Hold == null && !st.Enabled, "ends the assistant's hold");
    }

    [Test]
    public static void Permissions_slot_limits_locks_and_test_slots()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        s.LoadSample(2);
        using var c = Connect(s);
        foreach (var (tool, args) in new (string, object)[]
        {
            ("debug_control", new { slot = 1, action = "pause" }), ("debug_control", new { slot = 1, action = "resume" }),
            ("set_breakpoints", new { slot = 1, signals = new[] { "toggle_press" } }), ("debug_watches", new { slot = 1, action = "add", expression = "toggle_fb = 1" })
        })
            Assert.True(c.Refused(tool, args).Contains("AI testing"), tool + " needs a test slot");
        c.Ok("debug_control", new { slot = 1, waitMs = 0 });
        c.Ok("debug_watches", new { slot = 1 });
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "mark slot 1");

        using var op = Connect(s, Token(s, new { name = "op", scope = "operator" }));
        Assert.True(op.Refused("debug_control", new { slot = 1, action = "pause" }).Contains("Debug permission"), "an operator can't stop a slot");
        op.Refused("set_breakpoints", new { slot = 1, signals = new[] { "toggle_press" } });
        op.Refused("debug_watches", new { slot = 1, action = "add", expression = "toggle_fb = 1" });
        op.Ok("debug_control", new { slot = 1, waitMs = 0 });

        using var two = Connect(s, Token(s, new { name = "two", scope = "programmer", slots = new[] { 2 } }));
        foreach (var action in new[] { "status", "pause", "step", "back", "resume" }) Assert.True(two.Refused("debug_control", new { slot = 1, action }).Contains("allowed to use slot 1"), action + " in another slot");
        two.Refused("read_history_at", new { slot = 1, seq = 1 });
        two.Refused("debug_watches", new { slot = 1 });

        using var dev = Connect(s, Token(s, new { name = "dev", scope = "programmer" }));
        dev.Ok("debug_control", new { slot = 1, action = "pause", waitMs = 0 });
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "pause" }).Contains("already holding"), "one assistant at a time");
        Assert.True(c.Refused("debug_control", new { slot = 1, action = "resume" }).Contains("not you"), "and only its own hold");
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "lock");
        Assert.True(!s.P.Slot(1).Stepper.Enabled, "locking the slot lets it run at once");
        Assert.True(dev.Refused("debug_control", new { slot = 1, action = "pause" }).Contains("locked", StringComparison.OrdinalIgnoreCase), "and keeps assistants out");
        dev.Refused("set_breakpoints", new { slot = 1, signals = new[] { "toggle_press" } });
    }

    [Test]
    public static void Watches_are_added_reported_and_removed_next_to_a_persons_own()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        using var c = Connect(s);
        s.Put("/api/slots/1/watches", new { watches = new[] { new { expression = "both_pressed = 1", pauseStep = true, name = "mine" } } });
        var add = c.Ok("debug_watches", new { slot = 1, action = "add", expression = "toggle_press = 1", name = "pressed" });
        var id = Str(add, "added");
        Assert.Equal(2, add.GetProperty("watches").GetArrayLength(), "added to the list: " + add);
        c.Ok("press_button", new { slot = 1, control = "toggle_press", holdMs = 20, settleMs = 50 });
        Assert.Eventually(() => c.Ok("debug_watches", new { slot = 1 }).GetProperty("hits").ToString().Contains("pressed"), "a hit is reported");
        Assert.True(!s.P.Slot(1).Stepper.Enabled, "without stopping the program");
        var left = c.Ok("debug_watches", new { slot = 1, action = "remove", id }).GetProperty("watches");
        Assert.True(left.GetArrayLength() == 1 && left[0].GetProperty("stopsTheProgram").GetBoolean(), "the person's watch is untouched: " + left);
        c.Refused("debug_watches", new { slot = 1, action = "remove", id });
        c.Refused("debug_watches", new { slot = 1, action = "add", expression = "((" });
    }

    [Test]
    public static void A_press_comes_back_while_a_compiled_program_is_stopped_at_it()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        using var c = Connect(s);
        c.Ok("set_breakpoints", new { slot = 1, signals = new[] { "IPID03.out.so2.d1" } });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        c.Ok("press_button", new { slot = 1, control = "IPID03.so2.d1", holdMs = 0, settleMs = 50 });
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), "the press doesn't wait for the hold to run out");
        Assert.Equal("paused", Str(c.Ok("debug_control", new { slot = 1, waitMs = 5000 }), "state"), "stopped at the press");
        c.Ok("debug_control", new { slot = 1, action = "resume" });
        Assert.Eventually(() => !s.P.Slot(1).Stepper.IsPaused, "running");
    }
}
