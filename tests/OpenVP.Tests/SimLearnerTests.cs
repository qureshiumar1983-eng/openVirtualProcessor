using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Learning;

namespace OpenVP.Tests;

/// <summary>Simulators learned from recorded traffic: pairing, numbers, state, polling, passwords, held-back traffic, and the REST and MCP sides.</summary>
public static class SimLearnerTests
{
    /// <summary>What a program and one of the built-in made-up devices would say to each other.</summary>
    private static TrafficLog Talk(SimDef device, IEnumerable<string> commands, int gapMs = 1000)
    {
        var lines = new List<TrafficLine>();
        double now = 0;
        SimEngine? e = null;
        var clock = new ImmediateSimClock();
        e = new SimEngine(device, (_, s) => lines.Add(new TrafficLine(now + e!.LastReplyDelayMs, TrafficDir.Rx, s, "", "device")), clock);
        foreach (var c in commands) { now += gapMs; lines.Add(new TrafficLine(now, TrafficDir.Tx, c, "", "program")); e.Receive(0, c); }
        return new TrafficLog("com", "COM-01", lines, true, []);
    }

    private static IEnumerable<string> Evening(int seed, int count)
    {
        var r = new Random(seed);
        for (var i = 0; i < count; i++)
            yield return r.Next(10) switch
            {
                0 => "POWER ON\r", 1 => "POWER OFF\r", 2 or 3 => $"VOL {r.Next(0, 100)}\r", 4 => $"INPUT {r.Next(1, 5)}\r", 5 => r.Next(2) == 0 ? "MUTE ON\r" : "MUTE OFF\r",
                6 => "POWER?\r", 7 => "VOL?\r", 8 => "INPUT?\r", _ => "MUTE?\r"
            };
    }

    private static string Rules(LearnedSimulator l) => string.Join("\n", l.Rules.Select(r => $"{r.Confidence} {r.Rule.Match} -> {r.Rule.Reply} [{string.Join(",", r.Rule.Set.Select(s => s.Key + "=" + s.Value))}] {r.Rule.DelayMs} ms: {r.Why}")) + "\n" + string.Join("\n", l.Notes) + "\n" + l.HeldBackNote
        + "\n" + string.Join("\n", l.HeldBack?.Misses.Select(m => m.ToString()) ?? []);
    private static LearnedRule Rule(LearnedSimulator l, string match) => l.Rules.FirstOrDefault(r => r.Rule.Match == match) ?? throw new AssertException($"no rule {match} in\n{Rules(l)}");

    /// <summary>What the simulator answers to these, one after another.</summary>
    private static string Ask(SimDef d, params string[] texts)
    {
        var said = "";
        using var e = new SimEngine(d, (_, s) => said += s, new ImmediateSimClock());
        foreach (var t in texts) e.Receive(0, t);
        return said;
    }

    [Test]
    public static void Numbers_become_captures_and_what_is_set_is_what_a_question_gets()
    {
        var l = SimLearner.Learn(Talk(SimProfiles.Create("display")!, Evening(1, 200)));
        SimEngine.Validate(l.Simulator);
        Assert.True(!l.Simulator.Enabled && l.Simulator.Com == "COM-01" && l.Simulator.Kind == "com", "switched off, for the right port");
        var vol = Rule(l, @"VOL (\d+)\r");
        Assert.True(vol.Rule.Regex && vol.Rule.Reply == @"VOL={1}\r" && vol.Rule.Set.Single() is { Key: "vol", Value: "{1}" } && vol.Rule.DelayMs == 50 && vol.Confidence == LearnedRule.High, Rules(l));
        Assert.True(Rule(l, @"VOL?\r").Rule.Reply == @"VOL={vol}\r" && Rule(l, @"POWER ON\r").Rule.Set.Single() is { Key: "power", Value: "ON" }, Rules(l));
        Assert.Equal(10, l.Rules.Count, "one rule each: " + Rules(l));
        Assert.True(vol.Examples.Count == 3 && vol.Examples[0].StartsWith("VOL ") && vol.Why.Contains("different numbers"), "evidence: " + vol.Why);
        Assert.Equal("VOL=73\rVOL=73\rPOWER=OFF\rPOWER=OFF\rMUTE=ON\rMUTE=ON\r", Ask(l.Simulator, "VOL 73\r", "VOL?\r", "POWER OFF\r", "POWER?\r", "MUTE ON\r", "MUTE?\r"), "it behaves like the device, also for a level never seen");
        Assert.True(l.HeldBack is { Percent: 100, Tested: 60, New: 0 } && l.HeldBackNote.Contains("(100%)"), Rules(l));
    }

    [Test]
    public static void Channels_steps_and_a_device_that_remembers_per_name()
    {
        var r = new Random(4);
        string Name() => new[] { "Program", "Mic1", "Mic2", "Aux" }[r.Next(4)];
        var talk = Enumerable.Range(0, 300).Select(_ => r.Next(6) switch { 0 => $"SET {Name()} VOL {r.Next(0, 90)}\r", 1 => $"SET {Name()} MUTE {r.Next(2)}\r", 2 => $"UP {Name()}\r", 3 => $"DOWN {Name()}\r", 4 => $"GET {Name()} VOL\r", _ => $"GET {Name()} MUTE\r" }).ToList();
        var l = SimLearner.Learn(Talk(SimProfiles.Create("dsp")!, talk));
        Assert.True(l.HeldBack!.Percent >= 95, Rules(l));
        Assert.Equal("Mic2 VOL 30\rMic1 VOL 12\rMic2 VOL 35\rMic2 VOL 35\rAux VOL 7\rAux VOL 2\r", Ask(l.Simulator, "SET Mic2 VOL 30\r", "SET Mic1 VOL 12\r", "UP Mic2\r", "GET Mic2 VOL\r", "SET Aux VOL 7\r", "DOWN Aux\r"), "each name has its own level, and steps are worked out\n" + Rules(l));
    }

    [Test]
    public static void The_held_back_score_tells_when_a_device_cant_be_learned()
    {
        var r = new Random(5);
        var log = new List<TrafficLine>();
        for (var i = 0; i < 100; i++)
        {
            log.Add(new(i * 1000, TrafficDir.Tx, i % 2 == 0 ? "TEMP?\r" : "NAME?\r"));
            log.Add(new(i * 1000 + 20, TrafficDir.Rx, i % 2 == 0 ? $"TEMP={r.Next(0, 100000)}\r" : "NAME=Rack\r"));
        }
        var l = SimLearner.Learn(new TrafficLog("com", "COM-01", log, true, []));
        Assert.True(l.HeldBack is { Tested: 30, Right: 15, OtherValue: 15, Percent: 50 } h && h.Misses.Count == 10, Rules(l));
        Assert.True(l.Notes.Any(n => n.Contains("No command was found that changes temp")), Rules(l));

        // A command that only comes up later can't be known.
        var late = SimLearner.Learn(Talk(SimProfiles.Create("display")!, Enumerable.Repeat("VOL?\r", 20).Concat(Enumerable.Repeat("POWER?\r", 5))));
        Assert.True(late.HeldBack is { New: 5, Silent: 5, Percent: < 50 }, Rules(late));
        Assert.True(SimLearner.Learn(Talk(SimProfiles.Create("display")!, ["VOL 3\r", "VOL?\r"])).HeldBack == null, "too little to hold back");
        Assert.True(Assert.Throws<ArgumentException>(() => SimLearner.Learn(new TrafficLog("com", "COM-01", [new(0, TrafficDir.Tx, "PWR?\r")], true, []))).Message.Contains("nothing at all"), "no answers at all");
    }

    [Test]
    public static void Pieces_pipelined_commands_polling_and_messages_of_its_own()
    {
        var lines = new List<TrafficLine>();
        void Tx(double t, string s) => lines.Add(new(t, TrafficDir.Tx, s));
        void Rx(double t, string s) => lines.Add(new(t, TrafficDir.Rx, s));
        for (var i = 0; i < 12; i++)
        {
            var t = i * 10_000.0;
            Tx(t, "PWR?\r"); Rx(t + 30, "PWR"); Rx(t + 35, "=1\r");           // an answer in two pieces
            Tx(t + 2000, "SRC?\rLVL?\r"); Rx(t + 2040, "SRC=2\rLVL=8\r");         // two commands and two answers at once
            Rx(t + 7000, "ALIVE\r");                                             // by itself, evenly
        }
        Tx(120_500, "REBOOT\r");                                                 // never answered
        Rx(127_000, "LID OPEN\r");                                               // by itself, once
        lines = lines.OrderBy(l => l.T).ToList();
        var l = SimLearner.Learn(new TrafficLog("com", "COM-01", lines, true, []));
        Assert.True(Rule(l, @"SRC?\r").Rule.Reply == @"SRC=2\r" && Rule(l, @"LVL?\r").Rule.Reply == @"LVL=8\r" && Rule(l, @"PWR?\r").Rule is { Reply: @"PWR=1\r", DelayMs: 30 }, Rules(l));
        Assert.True(Rule(l, @"PWR?\r").EverySeconds == 10, "polled every 10 s");
        Assert.True(l.Simulator.Unsolicited.Single() is { EveryMs: 10_000, Text: @"ALIVE\r" }, "it speaks by itself");
        Assert.True(l.Notes.Any(n => n.Contains("REBOOT")) && l.Notes.Any(n => n.Contains("1 message by itself")) && l.SentByItself.Any(s => s.Text == @"LID OPEN\r"), Rules(l));
        Assert.Equal(1, l.Exchanges.Single(e => e.Sent == @"REBOOT\r").Unanswered, "in the summary too");
    }

    [Test]
    public static void Passwords_are_replaced_and_any_is_accepted()
    {
        var log = TrafficLog.Parse("""
            # a login
            10:00:00.000 RX "login: "
            10:00:00.100 TX "admin\r"
            10:00:00.200 RX "Password: "
            10:00:00.300 TX "hunter22\r"
            10:00:00.400 RX "Welcome\r\n"
            10:00:01.000 TX "VER?\r"
            10:00:01.100 RX "VER=3\r\n"
            10:00:02.000 TX "SETKEY token=abc123xyz\r"
            10:00:02.100 RX "OK hunter22\r\n"
            10:00:03.000 TX "{\"user\":\"bob\",\"password\":\"s3cr3t!\"}\r"
            10:00:03.100 RX "OK\r\n"
            """, "tcp", "10.0.0.5:23");
        var l = SimLearner.Learn(log);
        var all = JsonSerializer.Serialize(l);
        foreach (var secret in new[] { "hunter22", "abc123xyz", "s3cr3t" }) Assert.True(!all.Contains(secret), $"{secret} is gone: " + all);
        Assert.True(l.HiddenPasswords == 3 && l.Notes.Any(n => n.StartsWith("3 passwords were taken out")), Rules(l));
        Assert.Equal("login: ", l.Simulator.OnConnect.Single(), "the greeting");
        Assert.Equal("Password: Welcome\r\nVER=3\r\n", Ask(l.Simulator, "admin\r", "another\r", "VER?\r"), "any password is accepted, and commands still get their own answer\n" + Rules(l));
        Assert.True(l.Rules[^1].Rule.Match == @"[^\r\n]+?\r", "the rule that takes any text comes last: " + Rules(l));
    }

    [Test]
    public static void Pasted_logs_in_several_forms()
    {
        var arrows = TrafficLog.Parse("--> PWR?<CR>\n<-- PWR=1<CR>\nsomething else\n");
        Assert.True(!arrows.HasTimes && arrows.Lines[0].Text == "PWR?\r" && arrows.Lines[1] is { Dir: TrafficDir.Rx, Text: "PWR=1\r" } && arrows.Notes.Count == 2, string.Join(" ", arrows.Notes));
        var hex = TrafficLog.Parse("2026-01-02T23:59:59.900Z TX AA 01 0D\n2026-01-03T00:00:00.100Z RX 0x06 0x0D");
        Assert.True(hex.HasTimes && hex.Lines[0].Text == "\xAA\x01\r" && hex.Lines[1].Text == "\x06\r" && Math.Abs(hex.Lines[1].T - hex.Lines[0].T - 200) < 1, "hex and midnight");
        Assert.True(Math.Abs(TrafficLog.Parse("23:59:59 sent: A\n00:00:01 received: B").Lines is var m ? m[1].T - m[0].T - 2000 : 1) < 1, "midnight without a date");

        var capture = new FlightCapture { Id = "x", Events = [new() { T = -500, Kind = "tx", Name = "COM-01", Value = "PWR?\r", Source = "program" }, new() { T = -450, Kind = "rx", Name = "COM-01", Value = "say \"hi\"\r", Source = "device" }, new() { T = -400, Kind = "rx", Name = "socket:3 TCPClient 10.0.0.5:23", Value = "x", Source = "remote" }] };
        var text = TrafficLog.Parse(FlightText.Render(capture) .Split("Timeline")[1]);
        Assert.True(text.Lines.Count == 3 && text.Lines[1].Text == "say \"hi\"\r" && Math.Abs(text.Lines[1].T + 450) < 0.01, "a capture's text can be pasted");
        var logs = TrafficLog.FromCapture(capture);
        Assert.True(logs.Count == 2 && logs[1] is { Kind: "tcp", Target: "10.0.0.5:23" } && logs[1].Lines[0].Connection == "3", "or read");

        foreach (var bad in new[] { "", "nothing here", "TX A\nTX B" }) Assert.Throws<ArgumentException>(() => TrafficLog.Parse(bad));
        // Bytes that only look like digits aren't numbers.
        var bin = SimLearner.Learn(TrafficLog.Parse("TX AA 31 0F\nRX AA 06\nTX AA 32 0F\nRX AA 06\nTX AA 31 0F\nRX AA 06"));
        Assert.True(bin.Rules.Count == 2 && bin.Rules.All(r => !r.Rule.Regex), "binary commands stay as they are: " + Rules(bin));
    }

    [Test]
    public static void Rubbish_doesnt_break_it()
    {
        var r = new Random(9);
        for (var n = 0; n < 60; n++)
        {
            var alphabet = n % 2 == 0 ? "A?1 2=\r\n{}(3" : "\0\x01\xFF\xFB\x18{1}*\r9";
            var lines = Enumerable.Range(0, 120).Select(i => new TrafficLine(i * r.Next(1, 300), (TrafficDir)r.Next(2), string.Concat(Enumerable.Range(0, r.Next(1, 9)).Select(_ => alphabet[r.Next(alphabet.Length)])))).OrderBy(l => l.T).ToList();
            try { SimEngine.Validate(SimLearner.Learn(new TrafficLog("tcp", "h:1", lines, true, [])).Simulator); }
            catch (ArgumentException e) when (e.Message.Contains("nothing to learn")) { }
        }
        var big = Talk(SimProfiles.Create("display")!, Evening(2, 9000), 50);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SimLearner.Learn(big);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"9000 commands took {sw.Elapsed}");
    }

    // ------------------------------------------------------------------ on a server

    private const string Pasted = "10:00:00.000 TX PWR ON\\r\n10:00:00.050 RX PWR=1\\r\n10:00:01.000 TX PWR?\\r\n10:00:01.050 RX PWR=1\\r\n10:00:02.000 TX PWR OFF\\r\n10:00:02.050 RX PWR=0\\r\n10:00:03.000 TX PWR?\\r\n10:00:03.050 RX PWR=0\\r\n";
    private static string? Str(JsonElement e, string k) => e.GetProperty(k).GetString();

    [Test]
    public static void Over_rest_with_the_permissions_and_saved_like_any_other()
    {
        using var s = new OpsTestServer();
        const string url = "/api/slots/1/simulators/learn";
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(url).Status, "signed out");
        Assert.Equal(403, limited.Get(url).Status, "another slot"); Assert.Equal(403, limited.Post(url, new { log = Pasted }).Status, "another slot");
        Assert.Equal(200, viewer.Get(url).Status, "a viewer sees what there is"); Assert.Equal(403, viewer.Post(url, new { log = Pasted }).Status, "but proposes nothing");
        Assert.Equal(400, s.Post(url).Status, "no traffic"); Assert.Equal(400, s.Post(url, new { log = "x" }).Status, "no log"); Assert.Equal(400, s.Post(url, new { log = 3 }).Status, "wrong type");
        Assert.Equal(404, s.Post(url, new { captureId = "../../auth" }).Status, "an id is never a path");

        var got = s.Post(url, new { log = Pasted, port = "COM-01", name = "Projector" });
        Assert.True(got.Status == 200 && got.Json.GetProperty("rules").GetArrayLength() == 3, got.Text);
        Assert.Equal(0, s.P.Slot(1).Io.Simulators.All.Count, "nothing was saved");
        var saved = s.Post("/api/slots/1/simulators", got.Json.GetProperty("simulator"));
        Assert.True(saved.Status == 200 && !saved.Json.GetProperty("enabled").GetBoolean() && Str(saved.Json, "com") == "COM-01" && Str(saved.Json, "name") == "Projector", "saved, switched off: " + saved.Text);

        // Traffic of now.
        var port = s.P.Slot(1).Io.Ports.Open("COM-02", "COM 2", _ => { });
        port.FromProgram("LAMP?\r"); port.ToProgramRx("LAMP=7\r", "device"); port.ToProgramRx("typed\r", "terminal");
        Assert.Equal("COM-02", Str(s.Get(url).Json.GetProperty("ports")[0], "port"), "listed");
        var live = s.Post(url, new { });
        Assert.True(live.Status == 200 && Str(live.Json.GetProperty("rules")[0], "match") == @"LAMP?\r" && !live.Text.Contains(@"typed\\r"), live.Text);
        Assert.True(s.Get("/devices.html").Text.Contains("openvp-learn.js") && s.Get("/openvp-learn.js").Status == 200, "on the page");
    }

    [Test]
    public static void Over_mcp_a_proposal_and_a_test_of_ones_own_rules()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        try
        {
            (bool Error, string Text) Call(Dictionary<string, object?> args)
            {
                var r = client.CallToolAsync("learn_simulator", args).GetAwaiter().GetResult();
                return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
            }
            var got = Call(new() { ["slot"] = 1, ["log"] = Pasted });
            Assert.True(!got.Error, "it changes nothing, so any slot will do: " + got.Text);
            var j = JsonDocument.Parse(got.Text).RootElement;
            Assert.True(j.GetProperty("exchanges").GetArrayLength() == 3 && j.GetProperty("simulator").GetProperty("rules").GetArrayLength() == 3, got.Text);
            var mine = Call(new() { ["slot"] = 1, ["log"] = Pasted, ["rules"] = """[{"match":"PWR ON\\r","reply":"PWR=1\\r"},{"match":"PWR?\\r","reply":"PWR=1\\r"}]""" });
            var t = JsonDocument.Parse(mine.Text).RootElement.GetProperty("test");
            Assert.True(!mine.Error && t.GetProperty("tested").GetInt32() == 4 && t.GetProperty("right").GetInt32() == 2 && t.GetProperty("silent").GetInt32() == 1 && t.GetProperty("otherValue").GetInt32() == 1, mine.Text);
            Assert.True(Call(new() { ["slot"] = 1, ["log"] = Pasted, ["rules"] = "nope" }).Error && Call(new() { ["slot"] = 1 }).Error, "clear errors");
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
