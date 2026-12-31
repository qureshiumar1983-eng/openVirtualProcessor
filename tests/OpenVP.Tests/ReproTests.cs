using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Learning;
using OpenVP.Core.Ops;
using OpenVP.Core.Repro;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;
using OpenVP.Lpz;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>A failed room check in one file, and played again: what is kept, passwords, the simulators, the verdict, REST, MCP and the command line.</summary>
public static class ReproTests
{
    /// <summary>A real device on the wire.</summary>
    private sealed class Wire(Func<string, string?> answer) : IPortBridge
    {
        public Action<string>? Received;
        public void Open(PortInfo port, Action<string> received) => Received = received;
        public void Close(PortInfo port) { }
        public void SendCom(PortInfo port, string data) { if (answer(data) is { } r) _ = Task.Delay(20).ContinueWith(_ => Received?.Invoke(r)); }
        public void SendIr(PortInfo port, int command, string name) { }
    }

    private static ThrowawayOptions Quick(string data) => ServerThrowaway.Options(data) with { Settle = TimeSpan.FromMilliseconds(100), LoadTimeout = TimeSpan.FromSeconds(30) };

    private const string Ask = """{"set":"tx","value":"PWR?\r","settleMs":0},{"expectPortTx":"COM-01","text":"PWR?\\r"},{"expectPortRx":"COM-01","text":"PWR=1\\r","timeoutMs":700}""";
    // The third question gets another answer, and the test after that is all right again.
    private const string Suite = """{"name":"Projector","live":{"abortOnTouch":false,"retries":0},"tests":[{"name":"Log in","steps":[{"set":"tx","value":"password=hunter22\r"},{"expectPortRx":"COM-01","text":"OK\\r"}]},{"name":"Power","steps":[""" + Ask + "," + Ask + "," + Ask + """]},{"name":"Later","steps":[""" + Ask + "]}]}";

    [Test]
    public static void A_failure_of_a_real_device_is_kept_played_again_and_made_a_test()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 2);
        ServerThrowaway.Options(data).AddLoaders(p);
        var uploads = DataLayout.Uploads(data, 1);
        Directory.CreateDirectory(uploads);
        File.WriteAllText(Path.Combine(uploads, "ports.smw"), ExpectPortRxTests.Program);
        var versions = new ProgramVersions(data);
        versions.RecordFolder(1, uploads, "ports.smw", "upload", "me");
        var asked = 0;
        LpzRuntime.PortBridgeFactory = _ => new Wire(t => t.StartsWith("password", StringComparison.Ordinal) ? "OK\r" : t == "PWR?\r" ? ++asked == 3 ? "PWR=0\r" : "PWR=1\r" : null);
        try { p.LoadProgram(1, Path.Combine(uploads, "ports.smw")); } finally { LpzRuntime.PortBridgeFactory = null; }
        SlotFiles.EnsureRoots(p.Slot(1).Directory);
        File.WriteAllText(Path.Combine(p.Slot(1).Directory, "nvram", "login.txt"), "user=admin;code hunter22;");
        p.Slot(1).Clock.SetDateTime(new DateTime(2030, 6, 21, 2, 14, 0));

        using var checks = new RoomCheckService(p);
        var check = checks.Store.Add(1, new RoomCheck { Name = "Projector", Suite = Suite }).Check;
        var run = checks.RunAsync(new RoomCheckRequest(1, check.Id)).GetAwaiter().GetResult();
        Assert.True(run.Status == RoomHealth.Red && run.Failed == 1, "it fails: " + run.Reason);
        Assert.Equal(run.Id, checks.Repros.List(1).Single(), "and is kept");
        var saved = Directory.GetFiles(Path.Combine(data, "repro", "slot01")).Single();
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(saved), "for nobody else");
        Assert.True(!File.ReadAllText(saved).Contains("hunter22"), "no password on disk");

        using var service = new ReproService(p, versions, checks.Repros, null, Quick(data));
        var f = service.Export(1, run.Id)!;
        var rig = f.ReadRig();
        var login = Encoding.UTF8.GetString(Convert.FromBase64String(rig.State!.Files!.Single(x => x.Path == "nvram/login.txt").Base64));
        Assert.True(f.Hidden == 1 && !login.Contains("hunter22") && login.Length == 25 && f.Suite.Contains(login.Split(' ')[1].TrimEnd(';')), $"the same stand-in in the file and the suite: {login} {f.Suite}");
        Assert.True(f.Program.Files.Single().Name == "ports.smw" && f.Failures.Single() is { Test: "Power", Step: 9, Kind: "expectPortRx" } && rig.Clock!.DateTime!.StartsWith("2030-06-21T02:14"), JsonSerializer.Serialize(f.Failures));
        Assert.True(f.Traffic.Single() is { Kind: "com" } t && t.Lines.Count(l => l.Dir == "rx") >= 4, "the traffic");

        // On "another computer": only the file.
        var read = ReproFile.Parse(f.ToBytes());
        var r = ReproRunner.RunAsync(read, Quick(Paths.TempData())).GetAwaiter().GetResult();
        Assert.True(r is { Verdict: ReproResult.Same, Tries: 1 } && r.Headline.Contains("step 9") && r.Notes.Any(n => n.Contains("recorded answers")), JsonSerializer.Serialize(r));
        // Had the device answered as it should, it would have passed.
        var good = read with { Traffic = read.Traffic.Select(x => x with { Lines = x.Lines.Select(l => l with { Text = l.Text.Replace("PWR=0", "PWR=1") }).ToList() }).ToList() };
        r = ReproRunner.RunAsync(good, Quick(Paths.TempData()), tries: 1).GetAwaiter().GetResult();
        Assert.True(r.Verdict == ReproResult.Passes && r.Headline.Contains("isn't in the file"), JsonSerializer.Serialize(r));

        // The command line, and the test it writes fails like the room did.
        var dir = Paths.TempData();
        var path = Path.Combine(dir, "night" + ReproFile.Suffix);
        File.WriteAllBytes(path, f.ToBytes());
        var o = new StringWriter();
        Assert.True(ReproCommand.Run([path, "--save-test", Path.Combine(dir, "test")], o) == 0 && o.ToString().Contains("SAME") && o.ToString().Contains("Passwords"), o.ToString());
        o = new StringWriter();
        Assert.Equal(1, TestCommand.Run([Path.Combine(dir, "test", "Projector.openvp-test.json"), "--rig", Path.Combine(dir, "test", "Projector.openvp-rig.json")], o), "the saved test: " + o);
        Assert.True(o.ToString().Contains("FAIL    Power") && o.ToString().Contains("PASS    Later"), o.ToString());
        File.WriteAllBytes(path, (f with { Program = f.Program with { Files = [] } }).ToBytes());
        Assert.True(ReproCommand.Run([path], new StringWriter()) == 2 && ReproCommand.Run([], new StringWriter()) == 2 && ReproCommand.Run([path + "x"], new StringWriter()) == 2, "without a program, or a file");

        // Off, nothing is kept.
        checks.Store.UpdateSettings(new RoomCheckSettings { KeepFailures = 0 });
        asked = 0;
        Assert.True(checks.RunAsync(new RoomCheckRequest(1, check.Id)).GetAwaiter().GetResult().Status == RoomHealth.Red && checks.Repros.List(1).Count == 1, "switched off");
    }

    [Test]
    public static void Recorded_answers_silence_and_messages_of_its_own_are_played_back()
    {
        var lines = new List<TrafficLine>();
        void Say(double t, string tx, string? rx) { lines.Add(new(t, TrafficDir.Tx, tx)); if (rx != null) lines.Add(new(t + 30, TrafficDir.Rx, rx)); }
        for (var i = 0; i < 6; i++) { Say(-60_000 + i * 5000, $"VOL {i * 10}\r", $"VOL={i * 10}\r"); Say(-58_000 + i * 5000, "VOL?\r", $"VOL={i * 10}\r"); }
        Say(1000, "VOL?\r", "VOL=50\r"); Say(6000, "VOL?\r", null); Say(9000, "VOL 7\r", "VOL=7\r"); Say(11_000, "VOL?\r", null);
        lines.Add(new(9700, TrafficDir.Rx, "FAN FAIL\r"));
        var play = DevicePlayback.Of(new TrafficLog("com", "COM-01", lines.OrderBy(l => l.T).ToList(), true, []), 0, "Amp");
        Assert.True(play.PlayedBack == 1 && play.Says.Single() is { T: 9700, Text: "FAN FAIL\r" } && play.Simulator.Enabled && play.Simulator.State["vol"] == "50", JsonSerializer.Serialize(play.Simulator));
        var said = "";
        SimEngine.Validate(play.Simulator);
        using var e = new SimEngine(play.Simulator, (_, s) => said += s, new ImmediateSimClock());
        foreach (var t in new[] { "VOL?\r", "VOL?\r", "VOL 7\r", "VOL?\r", "VOL?\r" }) e.Receive(0, t);
        Assert.Equal("VOL=50\rVOL=7\r", said, "it answered once, then fell silent on that, and stays so");
        e.ResetState(); said = ""; e.Receive(0, "VOL?\r");
        Assert.Equal("VOL=50\r", said, "a reset begins again");
        Assert.Throws<ArgumentException>(() => SimEngine.Validate(new SimDef { Rules = [new SimRule { Match = "a", First = [new SimReply("x", -1)] }] }));
    }

    [Test]
    public static void Verdicts_damaged_files_and_what_the_store_keeps()
    {
        ReproFailure F(string test, int step, string? actual = "0") => new(test, "FAIL", "test", step, "expect", "no", "1", actual);
        ReproResult J(ReproFailure[] then, ReproFailure[] now) => ReproRunner.Judge(then, now, [], 1, false);
        Assert.Equal(ReproResult.Same, J([F("a", 2)], [F("a", 2), F("b", 1)]).Verdict, "same");
        Assert.True(J([F("a", 2)], [F("a", 2, "9")]).Headline.Contains("9 instead of 0"), "another value is said");
        Assert.Equal(ReproResult.Different, J([F("a", 2)], [F("a", 3)]).Verdict, "another step");
        Assert.True(J([F("a", 2), F("b", 1)], [F("b", 1)]) is { Verdict: ReproResult.Different } half && half.Headline.Contains("1 of the 2"), "half of it");
        Assert.Equal(ReproResult.Passes, J([F("a", 2)], []).Verdict, "passes");

        var ok = new ReproFile
        {
            Format = 1, Id = "0123456789ab", Slot = 1, Name = "x", Suite = """{"tests":[{"name":"t","steps":[{"wait":1}]}]}""", Rig = JsonSerializer.Deserialize<JsonElement>("""{"openvpRig":1,"name":"r"}"""),
            Traffic = [new("tcp", "h:1", [new(1, "tx", "a")])]
        };
        ReproFile.Parse(ok.ToBytes());
        foreach (var bad in new[] { "", "{}", "[]", "{\"openvpRepro\":2}", "null" }) Assert.Throws<ReproException>(() => ReproFile.Parse(Encoding.UTF8.GetBytes(bad)));
        foreach (var bad in new[] { ok with { Slot = 0 }, ok with { Suite = "{" }, ok with { Rig = default(JsonElement).Clone2() }, ok with { Traffic = [new("ir", "x", [])] }, ok with { Traffic = [new("com", "x", [new(1, "up", "a")])] }, ok with { Panels = [new("../../x", null!)] } })
            Assert.Throws<ReproException>(() => ReproFile.Parse(bad.ToBytes()));

        var dir = Paths.TempData();
        var store = new ReproStore(dir);
        for (var i = 0; i < 4; i++) { store.Save(ok with { Id = $"00000000000{i}" }, 2); File.SetLastWriteTimeUtc(Path.Combine(dir, "repro", "slot01", $"00000000000{i}.json"), DateTime.UtcNow.AddMinutes(i - 10)); }
        Assert.Equal("000000000003,000000000002", string.Join(",", store.List(1)), "the newest two");
        File.WriteAllText(Path.Combine(dir, "repro", "slot01", "000000000003.json"), "{ half");
        Assert.True(store.Get(1, "000000000003") == null && store.Get(1, "../../auth") == null && store.Get(1, "000000000002") != null, "damaged, and never a path");

        var mask = new SecretMask(["hunter2", "4711"]);
        var json = mask.Json("""{"timeoutMs":47110,"value":4711,"text":"is hunter2"}""");
        Assert.True(!json.Contains("hunter2") && json.Contains("47110") && !json.Contains("4711}") && !json.Contains(":4711,") && JsonDocument.Parse(json) != null, json);
        var bytes = mask.File("a.bin", Encoding.Unicode.GetBytes("xhunter2x"))!;
        Assert.True(bytes.Length == 18 && !Encoding.Unicode.GetString(bytes).Contains("hunter2") && mask.File("a.bin", [1, 2]) == null, "in any file");
    }

    private static JsonElement Clone2(this JsonElement _) => JsonSerializer.Deserialize<JsonElement>("\"no\"");

    // ------------------------------------------------------------------ on a server

    private const string Fails = """{"name":"Toggle","tests":[{"name":"Lamp","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true},{"press":"toggle_press"},{"expect":"toggle_fb","value":true,"timeoutMs":200}]}]}""";

    private static string FailedRun(OpsTestServer s, int slot = 1)
    {
        var c = s.Post($"/api/slots/{slot}/checks", new { name = "Toggle", suite = Fails });
        var id = c.Json.GetProperty("check").GetProperty("id").GetString();
        s.Post($"/api/slots/{slot}/checks/{id}/run");
        JsonElement runs = default;
        Assert.Eventually(() => (runs = s.Get($"/api/slots/{slot}/repro").Json.GetProperty("runs")).GetArrayLength() == 1, "the failure is kept", 20000);
        return runs[0].GetProperty("id").GetString()!;
    }

    [Test]
    public static void Over_rest_download_play_here_or_from_a_file_and_the_permissions()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        const string url = "/api/slots/1/repro";
        var run = FailedRun(s);
        var generation = s.P.Slot(1).Generation;
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var op = Token("operator"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(url).Status, "signed out"); Assert.Equal(403, limited.Get(url).Status, "another slot"); Assert.Equal(200, viewer.Get(url).Status, "the list");
        foreach (var c in new[] { viewer, op, limited })
        {
            Assert.Equal(403, c.Get($"{url}/{run}").Status, "what is in it"); Assert.Equal(403, c.Get($"{url}/{run}/download").Status, "the file"); Assert.Equal(403, c.Get($"{url}/replay/test").Status, "the test");
            Assert.Equal(403, c.Post($"{url}/replay", new { run }).Status, "playing it"); Assert.Equal(403, c.Delete($"{url}/replay").Status, "stopping it");
        }
        Assert.Equal(404, s.Get($"{url}/..%2F..%2Fauth/download").Status, "an id is never a path"); Assert.Equal(404, s.Post($"{url}/replay", new { run = "000000000000" }).Status, "no such run");
        Assert.Equal(400, s.Post($"{url}/replay").Status, "nothing named"); Assert.Equal(404, s.Get($"{url}/replay/test").Status, "no replay yet"); Assert.Equal(409, s.Delete($"{url}/replay").Status, "nothing to stop");
        Assert.True(s.Get($"{url}/{run}").Text.Contains("SampleProgram.smw"), "described");

        JsonElement Done(int slot) { JsonElement r = default; Assert.Eventually(() => (r = s.Get($"/api/slots/{slot}/repro").Json.GetProperty("replay")).TryGetProperty("finished", out var f) && f.ValueKind == JsonValueKind.String, "it ends", 90000); return r; }
        Assert.Equal(202, s.Post($"{url}/replay", new { run }).Status, "started");
        Assert.Equal(409, s.Post($"{url}/replay", new { run }).Status, "one at a time");
        var done = Done(1);
        Assert.Equal("same", done.GetProperty("result").GetProperty("verdict").GetString(), done.ToString());
        Assert.True(s.P.Slot(1).Generation == generation, "the slot wasn't touched");
        Assert.True(!viewer.Get(url).Text.Contains("failed the same way"), "a viewer doesn't get the details");

        // As a file, into another slot by someone who only has that slot.
        var file = s.Http.GetByteArrayAsync($"{s.Url}{url}/{run}/download").GetAwaiter().GetResult();
        var bare = s.Http.GetByteArrayAsync($"{s.Url}{url}/{run}/download?program=false").GetAwaiter().GetResult();
        Assert.True(ReproFile.Parse(file).Program.Files.Count > 0 && ReproFile.Parse(bare).Program.Files.Count == 0, "with and without the program");
        using var theirs = new HttpClient { BaseAddress = new Uri(s.Url) };
        theirs.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", s.Post("/api/tokens", new { name = "two", scope = "programmer", slots = new[] { 2 } }).Json.GetProperty("token").GetString());
        int Send(byte[] b) { using var form = new MultipartFormDataContent { { new ByteArrayContent(b), "file", "x.json" }, { new StringContent("1"), "tries" } }; return (int)theirs.PostAsync("/api/slots/2/repro/replay", form).GetAwaiter().GetResult().StatusCode; }
        Assert.Equal(400, Send(bare), "another slot's program isn't theirs to have"); Assert.Equal(400, Send("{}"u8.ToArray()), "not such a file");
        Assert.Equal(202, Send(file), "with its program");
        Assert.Equal("same", Done(2).GetProperty("result").GetProperty("verdict").GetString(), "the same there");

        using var zip = new ZipArchive(new MemoryStream(s.Http.GetByteArrayAsync($"{s.Url}{url}/replay/test").GetAwaiter().GetResult()));
        var names = string.Join(" ", zip.Entries.Select(e => e.FullName));
        Assert.True(names.Contains("Toggle.openvp-test.json") && names.Contains("Toggle.openvp-rig.json") && names.Contains("SampleProgram.smw"), names);
        Assert.True(s.Get("/api/activity").Json.EnumerateArray().Count(e => e.GetProperty("action").GetString() == "repro") >= 6, "in the activity feed");
        Assert.True(s.Get("/health.html").Text.Contains("openvp-repro.js") && s.Get("/openvp-repro.js").Status == 200, "on the page");
        Assert.Equal(400, s.Put("/api/checks/settings", new { keepFailures = 51 }).Status, "too many"); Assert.True(s.Put("/api/checks/settings", new { keepFailures = 0 }).Text.Contains("\"keepFailures\":0"), "off");
    }

    [Test]
    public static void Over_mcp_on_test_slots()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        var run = FailedRun(s);
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        try
        {
            (bool Error, string Text) Call(string action, string? id = null, int wait = 0)
            {
                var r = client.CallToolAsync("reproduce_failure", new Dictionary<string, object?> { ["slot"] = 1, ["action"] = action, ["runId"] = id, ["waitSeconds"] = wait }).GetAwaiter().GetResult();
                return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
            }
            Assert.True(Call("list").Text.Contains(run) && !Call("describe", run).Error, "reading works anywhere");
            Assert.True(Call("replay", run) is { Error: true } no && no.Text.Contains("AI testing"), "not a test slot");
            s.Put("/api/slots/1/settings", new { mcpTesting = true });
            Assert.True(Call("test").Error && Call("replay", "nope").Error && Call("dance").Error, "clear errors");
            var r = Call("replay", run, 90);
            Assert.True(!r.Error && r.Text.Contains("\"same\""), r.Text);
            Assert.True(Call("test").Text.Contains("Reproduces: Toggle"), "as a test");
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
