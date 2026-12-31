using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Crestron.SimplSharp.CrestronSockets;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.SimplSharp;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>Finding the version a test first fails in: the search itself, the throwaway processors it runs in, and REST and MCP on a real server.</summary>
public static class VersionBisectTests
{
    // ------------------------------------------------------------------ the search

    private static (BisectAnswer Answer, List<int> Tried) Search(int count, Func<int, int, BisectTrial> go, int tries = 3)
    {
        var tried = new List<int>();
        var s = new BisectSearch(count, tries, (i, _) => { tried.Add(i); return Task.FromResult(go(i, tried.Count(x => x == i))); });
        return (s.RunAsync().GetAwaiter().GetResult(), tried);
    }

    private static readonly BisectTrial Pass = new(BisectOutcome.Pass), Fail = new(BisectOutcome.Fail, "broken"), Unknown = new(BisectOutcome.Unknown, "won't load");

    [Test]
    public static void Every_step_is_found_with_few_tries()
    {
        for (var n = 2; n <= 30; n++)
            for (var first = 1; first < n; first++)
            {
                var (a, tried) = Search(n, (i, _) => i >= first ? Fail : Pass);
                Assert.True(a.End == BisectEnd.Found && a.LastPass == first - 1 && a.FirstFail == first && a.Doubts.Count == 0, $"{n} versions, broken in {first}: {a}");
                Assert.True(tried.Count(i => i == first) == 2 && tried.Count(i => i == first - 1) == 2, "both sides of the step were tried twice");
                Assert.True(tried.Distinct().Count() <= 2 + Math.Ceiling(Math.Log2(n)), $"{n} versions, {tried.Distinct().Count()} tried");
            }
    }

    [Test]
    public static void Without_a_good_and_a_bad_end_there_is_no_answer()
    {
        Assert.Equal(BisectEnd.NothingToCompare, Search(1, (_, _) => Fail).Answer.End, "one version");
        var (passes, tried) = Search(8, (_, _) => Pass);
        Assert.True(passes.End == BisectEnd.NewestPasses && tried.Count == 1, "the newest passes: no more is tried");
        Assert.Equal(BisectEnd.OldestFails, Search(8, (_, _) => Fail).Answer.End, "all fail");
        Assert.Equal(BisectEnd.NewestUnknown, Search(8, (i, _) => i == 7 ? Unknown : Pass).Answer.End, "the newest can't be tried");
        Assert.Equal(BisectEnd.NothingToCompare, Search(4, (i, _) => i == 3 ? Fail : Unknown).Answer.End, "nothing else can be tried");
        var a = Search(8, (i, _) => i < 2 ? Unknown : i >= 5 ? Fail : Pass).Answer;
        Assert.True(a.End == BisectEnd.Found && a.FirstFail == 5 && a.Doubts.Count == 0, "old versions that can't be tried are passed over");
    }

    [Test]
    public static void Versions_that_cant_be_tried_and_flaky_ones_make_the_answer_uncertain()
    {
        var gap = Search(9, (i, _) => i is 4 or 5 ? Unknown : i > 5 ? Fail : Pass).Answer;
        Assert.True(gap.LastPass == 3 && gap.FirstFail == 6 && gap.Doubts.Single().Contains("2 versions between"), "a gap at the step: " + string.Join(" ", gap.Doubts));
        var elsewhere = Search(9, (i, _) => i == 4 ? Unknown : i > 6 ? Fail : Pass).Answer;
        Assert.True(elsewhere.FirstFail == 7 && elsewhere.Doubts.Count == 0, "one that isn't next to the step doesn't matter");

        // One unlucky failure in a good version is outvoted, and said.
        var unlucky = Search(6, (i, go) => i >= 4 || i == 3 && go == 1 ? Fail : Pass).Answer;
        Assert.True(unlucky.LastPass == 3 && unlucky.FirstFail == 4 && unlucky.Doubts.Single().Contains("passed 2 and failed 1 of 3"), "outvoted: " + string.Join(" ", unlucky.Doubts));
        // One lucky pass in a bad version is found out when it is made sure of, and the search goes on below it.
        var lucky = Search(9, (i, go) => i >= 2 && !(i == 4 && go == 1) ? Fail : Pass).Answer;
        Assert.True(lucky.LastPass == 1 && lucky.FirstFail == 2, "a lucky pass doesn't stand: " + lucky);
        Assert.Equal(BisectEnd.OldestFails, Search(2, (i, go) => i == 1 || go > 1 ? Fail : Pass).Answer.End, "the oldest only passed by luck");
        Assert.True(Search(4, (i, _) => i > 1 ? Fail : Pass, tries: 1).Answer.Doubts.Single().Contains("only once"), "one try each is never certain");
    }

    [Test]
    public static void Another_failure_than_the_newest_versions_isnt_followed()
    {
        BisectTrial F(params string[] names) => new(BisectOutcome.Fail, names[0], names);
        var a = Search(8, (i, _) => i >= 6 ? F("volume", "other") : i >= 2 ? F("lights") : Pass).Answer;
        Assert.True(a.FirstFail == 6 && a.Doubts.Count == 0, "the step where volume broke, not lights: " + a);
    }

    // ------------------------------------------------------------------ nothing gets out of a throwaway processor

    [Test]
    public static void An_isolated_processor_reaches_only_its_own_simulators()
    {
        var device = new TcpListener(IPAddress.Loopback, 0); device.Start();
        var port = ((IPEndPoint)device.LocalEndpoint).Port;
        using var p = new Processor(Paths.TempData(), 1) { Isolated = true };
        var slot = p.Slot(1);
        OpenVPBridge.Slot = slot;
        try
        {
            using (var tcp = new TCPClient("127.0.0.1", port, 64)) Assert.True(tcp.ConnectToServer() != SocketErrorCodes.SOCKET_OK, "TCP");
            using (var tls = new SecureTCPClient("127.0.0.1", port, 64)) Assert.True(tls.ConnectToServer() != SocketErrorCodes.SOCKET_OK, "TLS");
            foreach (var url in new[] { $"http://127.0.0.1:{port}/", $"https://127.0.0.1:{port}/", $"wss://127.0.0.1:{port}/" })
                Assert.Equal(1, OpenVP.SimplSharp.Interop.SystemCalls.MapUri(new Uri(url)).Port, "plain .NET: " + url);
            slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.9:23", To = $"127.0.0.1:{port}" });
            Assert.Equal(1, slot.Io.Redirects.Resolve("10.0.0.9", 23).Port, "a redirect to a real address doesn't help");
            Assert.True(!device.Pending(), "nothing knocked at the device");

            var sim = slot.Io.Simulators.Add(new SimDef { Name = "Projector", Kind = "tcp", OnConnect = ["hello"] });
            slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.10:23", To = "sim:" + sim.Def.Id });
            using (var tcp = new TCPClient("10.0.0.10", 23, 64)) Assert.Equal(SocketErrorCodes.SOCKET_OK, tcp.ConnectToServer(), "a simulator answers");

            // The room's program has this port; the copy listens somewhere else instead of failing or taking it.
            using var server = new UDPServer("0.0.0.0", port, 64, port);
            Assert.Equal(SocketErrorCodes.SOCKET_OK, server.EnableUDPServer(), "UDP server");
            Assert.True(server.LocalPortNumber != port, "on a port of its own");
            Assert.True(slot.Io.Listen(IPAddress.Any, port) is { Port: 0 } ep && ep.Address.Equals(IPAddress.Loopback), "and only on this computer");
        }
        finally { OpenVPBridge.Slot = null; device.Stop(); }
        using var normal = new Processor(Paths.TempData(), 1);
        Assert.True(normal.Slot(1).Io.Reach("10.0.0.9", 23) == ("10.0.0.9", 23) && normal.Slot(1).Io.Listen(IPAddress.Any, 5000).Port == 5000 && !normal.Slot(1).Io.Redirects.Resolve("10.0.0.9", 23).Redirected, "a normal processor is as before");
    }

    [Test]
    public static void A_program_whose_calls_cant_be_kept_in_isnt_run()
    {
        var dll = File.ReadAllBytes(typeof(OpenVpServer).Assembly.Location); // starts other programs
        using var p = new Processor(Paths.TempData(), 1) { Isolated = true };
        Assert.True(Assert.Throws<NotSupportedException>(() => SystemCallRewriter.TryRewrite(p.Slot(1), "Room.dll", dll, null, out _, out _, out _)).Message.Contains("Room.dll"), "refused");
        Assert.True(p.IsolationRefusal != null, "and remembered");
        using var normal = new Processor(Paths.TempData(), 1);
        SystemCallRewriter.TryRewrite(normal.Slot(1), "Room.dll", dll, null, out _, out _, out _);
    }

    // ------------------------------------------------------------------ on real programs

    private static string Sample(string file) => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", file);

    /// <summary>The SIMPL Windows sample, edited; every number is another version. Broken: the toggle's lamp has another name.</summary>
    internal static string Smw(int number, bool broken) => File.ReadAllText(Sample("SampleProgram.smw"), Encoding.Latin1).Replace("Hello from SIMPL", "Hello " + number).Replace(broken ? "Nm=toggle_fb" : "\0", "Nm=toggle_lamp");

    internal static List<(string, byte[])> Files(string smw) => [("SampleProgram.smw", Encoding.Latin1.GetBytes(smw)), ("SampleProgram.openvp.json", File.ReadAllBytes(Sample("SampleProgram.openvp.json")))];

    private const string Suite = """{"name":"Toggle works","live":{"requireIdleMinutes":30},"tests":[{"name":"Toggle","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true,"timeoutMs":1000}]}]}""";

    internal static ThrowawayOptions Quick(string data) => ServerThrowaway.Options(data) with { Settle = TimeSpan.FromMilliseconds(100), LoadTimeout = TimeSpan.FromSeconds(20) };

    internal static int Leftovers(string data) => Directory.GetDirectories(Path.GetTempPath(), "openvp-throwaway*").Length + (Directory.Exists(ThrowawayFolder.RootOf(data)) ? Directory.GetDirectories(ThrowawayFolder.RootOf(data)).Length : 0);

    [Test]
    public static void The_version_that_broke_the_suite_is_named_and_the_slot_isnt_touched()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 2);
        ServerThrowaway.Options(data).AddLoaders(p);
        var t = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var versions = new ProgramVersions(data, clock: () => t = t.AddDays(1));
        var ids = new List<string>();
        for (var i = 0; i < 5; i++) ids.Add(versions.Record(2, Files(Smw(i, i >= 3)), "upload", "me").Id);
        var damaged = versions.Record(2, [("SampleProgram.lpz", "not a program"u8.ToArray())], "upload", "me").Id; // the newest: can't be tried
        versions.Record(2, Files(Smw(0, false)), "version", "me"); // loading the oldest again doesn't make it new

        var program = Path.Combine(data, "now", "SampleProgram.smw");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        foreach (var (n, d) in Files(Smw(4, true))) File.WriteAllBytes(Path.Combine(data, "now", n), d);
        p.LoadProgram(2, program);
        File.WriteAllText(Path.Combine(p.Slot(2).Directory, "nvram", "keep.txt"), "room");
        var (generation, before) = (p.Slot(2).Generation, Leftovers(data));

        using var bisect = new VersionBisect(p, versions, Quick(data));
        BisectRun? told = null;
        bisect.Finished += r => told = r;
        var suite = TestSuite.Parse(Suite);
        Assert.Throws<ArgumentException>(() => bisect.Start(new BisectRequest(1, "x") { Suite = suite })); // slot 1 has no versions
        Assert.Throws<ArgumentException>(() => bisect.Start(new BisectRequest(2, "x")));
        Assert.Throws<ArgumentException>(() => bisect.Start(new BisectRequest(2, "x") { Suite = suite, From = ids[3], To = ids[1] }));
        Assert.Throws<ArgumentException>(() => bisect.Start(new BisectRequest(2, "x") { Suite = suite, Tries = 2 }));

        bisect.Start(new BisectRequest(2, "Toggle works") { Suite = suite, To = ids[4], Who = "me" });
        Assert.Throws<InvalidOperationException>(() => bisect.Start(new BisectRequest(2, "again") { Suite = suite }));
        bisect.WaitAsync(2, TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        var run = bisect.Get(2)!;
        Assert.True(run is { State: BisectRun.Found, Certain: true } && run.LastPass == ids[2] && run.FirstFail == ids[3], "found: " + JsonSerializer.Serialize(run));
        Assert.True(run.Versions[3].Why?.Contains("Toggle") == true && run.Versions[0].Id == ids[0], "why, and the oldest first: " + JsonSerializer.Serialize(run));
        Assert.Eventually(() => told?.Id == run.Id, "told");

        Assert.True(p.Slot(2).Generation == generation && p.Slot(2).State == SlotState.Running && File.ReadAllText(Path.Combine(p.Slot(2).Directory, "nvram", "keep.txt")) == "room", "the slot is as it was");
        Assert.True(p.Slot(2).Runtime!.GetSignals().First(s => s.Name == "toggle_lamp").Value is not true, "nothing was pressed in it");
        Assert.True(Leftovers(data) <= before, "nothing is left in the temp folder");

        // Ends without an answer, in words.
        bisect.Start(new BisectRequest(2, "Toggle works") { Suite = suite, From = ids[3], To = ids[4] });
        bisect.WaitAsync(2, TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Assert.True(bisect.Get(2) is { State: BisectRun.None } r2 && r2.Headline.Contains("already fails"), "the oldest fails: " + bisect.Get(2)!.Headline);
        bisect.Start(new BisectRequest(2, "Toggle works") { Suite = suite, To = damaged });
        bisect.WaitAsync(2, TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Assert.True(bisect.Get(2) is { State: BisectRun.None } r3 && r3.Headline.Contains("couldn't be tried"), "the newest doesn't load: " + bisect.Get(2)!.Headline);
    }

    [Test]
    public static void A_bench_starts_every_program_from_the_same_state_with_its_own_simulators()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        var slot = p.Slot(1);
        SlotFiles.EnsureRoots(slot.Directory);
        File.WriteAllText(Path.Combine(slot.Directory, "nvram", "a.txt"), "as it was");
        var taken = IntegrationServiceTests.FreePort();
        var sim = slot.Io.Simulators.Add(new SimDef { Name = "Projector", Kind = "tcp", Port = taken });
        slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.5:23", To = $"127.0.0.1:{taken}" });
        using (var bench = new ThrowawayBench(slot, Quick(data)))
        {
            File.WriteAllText(Path.Combine(slot.Directory, "nvram", "a.txt"), "changed since");
            for (var i = 0; i < 2; i++)
            {
                var t = bench.LoadAsync(Files(Smw(i, false))).GetAwaiter().GetResult();
                var file = Path.Combine(t.Slot.Directory, "nvram", "a.txt");
                Assert.Equal("as it was", File.ReadAllText(file), "the state when the bench was made");
                File.WriteAllText(file, "changed by a test");
                var own = t.Slot.Io.Simulators.All.Single();
                Assert.True(own.Listening && own.ListenPort != taken && sim.Listening, "both simulators listen");
                foreach (var host in new[] { "10.0.0.5:23", $"127.0.0.1:{taken}" })
                    Assert.Equal(own.ListenPort, t.Slot.Io.Redirects.Resolve(host.Split(':')[0], int.Parse(host.Split(':')[1])).Port, host + " goes to its own");
                Assert.True(t.RunSuiteAsync(TestSuite.Parse(Suite), TimeSpan.FromSeconds(20)).GetAwaiter().GetResult().Passed, "the suite passes, live block or not");
                t.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Assert.True(!File.Exists(file), "gone");
            }
            Assert.True(Assert.Throws<ThrowawayException>(() => bench.LoadAsync([("Room.xyz", [1])]).GetAwaiter().GetResult()).Message.Contains("doesn't load"), "a file that isn't a program");
        }
        Assert.True(Assert.Throws<ThrowawayException>(() => new ThrowawayBench(slot, Quick(data) with { MaxStateBytes = 3 })).Message.Contains("too large"), "a limit on what is copied");
    }

    [Test]
    public static void A_sharp_program_runs_in_one_too()
    {
        using var p = new Processor(Paths.TempData(), 1);
        using var bench = new ThrowawayBench(p.Slot(1), Quick(p.DataDirectory));
        var folder = Path.GetDirectoryName(Paths.SampleDll)!;
        var files = Directory.GetFiles(folder).OrderBy(f => f != Path.GetFullPath(Paths.SampleDll) && Path.GetFileName(f) != Path.GetFileName(Paths.SampleDll)).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))).ToList();
        var t = bench.LoadAsync(files).GetAwaiter().GetResult();
        Assert.True(t.Slot.State == SlotState.Running && t.Slot.Devices.Any() && t.Incomplete == null, "it runs, with its devices");
        t.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed class HangingLoader(ManualResetEventSlim go) : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith(".hang", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) { go.Wait(); throw new InvalidOperationException("let go"); }
    }

    [Test]
    public static void A_program_that_hangs_ends_the_search_and_says_so()
    {
        using var go = new ManualResetEventSlim();
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        var versions = new ProgramVersions(data);
        for (byte i = 0; i < 3; i++) versions.Record(1, [("Room.hang", [i])], "upload", "me");
        var short_ = TimeSpan.FromMilliseconds(300);
        using var bisect = new VersionBisect(p, versions, new ThrowawayOptions { AddLoaders = x => x.AddLoader(new HangingLoader(go)), LoadTimeout = short_, StopTimeout = short_ });
        var before = Leftovers(data);
        bisect.Start(new BisectRequest(1, "x") { Suite = TestSuite.Parse(Suite) });
        bisect.WaitAsync(1, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        Assert.True(bisect.Get(1) is { State: BisectRun.Stopped } r && r.Headline.Contains("can't be stopped"), "said: " + bisect.Get(1)!.Headline);
        go.Set();
        Assert.Eventually(() => Leftovers(data) < before + 1, "its folder goes when it lets go", 5000);
    }

    // ------------------------------------------------------------------ REST and MCP

    private static string Url(int slot) => $"/api/slots/{slot}/versions/bisect";
    private static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement Done(OpsTestServer s, int slot = 1)
    {
        JsonElement run = default;
        Assert.Eventually(() => (run = s.Get(Url(slot)).Json.GetProperty("run")).TryGetProperty("finished", out var f) && f.ValueKind == JsonValueKind.String, "it ends", 90000);
        return run;
    }

    [Test]
    public static void A_recording_and_a_room_check_over_rest_with_the_permissions()
    {
        using var s = new OpsTestServer();
        for (var i = 0; i < 4; i++)
        {
            s.LoadSample(1, smwText: Smw(i, false));
            if (i > 0) continue;
            Assert.Equal(200, s.Post("/api/slots/1/recording/start").Status, "recording");
            var panel = s.P.Slot(1).FindDevice(3)!;
            var d = new JoinKey(SigKind.Digital, 1);
            Thread.Sleep(100); panel.ReceiveInput(d, true); Thread.Sleep(200); panel.ReceiveInput(d, false); Thread.Sleep(200);
            Assert.Equal(200, s.Post("/api/slots/1/recording/stop", new { name = "Press" }).Status, "recorded");
        }
        var rec = s.Get("/api/slots/1/recordings").Json.EnumerateArray().Single();
        s.LoadSample(1, smwText: Smw(9, true));
        var generation = s.P.Slot(1).Generation;

        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var op = Token("operator"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(Url(1)).Status, "signed out");
        Assert.Equal(403, limited.Get(Url(1)).Status, "another slot can't be seen");
        Assert.Equal(200, viewer.Get(Url(1)).Status, "a viewer may look");
        foreach (var c in new[] { viewer, op, limited }) { Assert.Equal(403, c.Post(Url(1)).Status, "but not start"); Assert.Equal(403, c.Delete(Url(1)).Status, "or stop"); }

        Assert.Equal(400, s.Post(Url(1)).Status, "nothing to look for");
        Assert.Equal(400, s.Post(Url(1), new { suite = Suite, recordingId = Str(rec, "id") }).Status, "two things");
        Assert.Equal(400, s.Post(Url(1), new { suite = Suite, tries = "3" }).Status, "a number that isn't one");
        Assert.Equal(400, s.Post(Url(1), new { suite = Suite, from = "../../slot02" }).Status, "an id is never a path");
        Assert.Equal(404, s.Post(Url(1), new { recordingId = "nope" }).Status, "no such recording");
        Assert.Equal(404, s.Post(Url(1), new { checkId = "nope" }).Status, "no such check");
        Assert.Equal(409, s.Delete(Url(1)).Status, "nothing to stop");

        // The recording still passes in the newest version (the lamp's name changed, not what the panel sees).
        Assert.Equal(202, s.Post(Url(1), new { recordingId = Str(rec, "id"), fast = true }).Status, "started");
        Assert.Equal(409, s.Post(Url(1), new { suite = Suite }).Status, "one at a time");
        var run = Done(s);
        Assert.True(Str(run, "state") == "none" && Str(run, "headline")!.Contains("doesn't fail in the newest"), "the recording: " + run);

        var check = s.Post("/api/slots/1/checks", new { name = "Toggle check", depth = "full", suite = Suite });
        Assert.True(check.Status is 200 or 201, "a check: " + check.Text);
        var id = s.Get("/api/slots/1/checks").Json.GetProperty("checks").EnumerateArray().Single().GetProperty("id").GetString();
        Assert.Equal(202, s.Post(Url(1), new { checkId = id }).Status, "started");
        run = Done(s);
        var versions = run.GetProperty("versions").EnumerateArray().ToList();
        Assert.True(Str(run, "state") == "found" && run.GetProperty("certain").GetBoolean() && Str(run, "firstFail") == Str(versions[4], "id") && Str(run, "lastPass") == Str(versions[3], "id"), "the check: " + run);
        Assert.Equal(200, s.Post("/api/slots/1/versions/diff", new { a = Str(run, "lastPass"), b = Str(run, "firstFail") }).Status, "the step can be compared");
        Assert.True(s.P.Slot(1).Generation == generation, "the slot wasn't touched");
        Assert.True(s.Get("/api/activity").Json.EnumerateArray().Count(e => Str(e, "action") == "version.bisect") == 4, "started and ended, twice, in the feed");
        Assert.Eventually(() => s.Get("/api/slots/1/versions").Json.GetProperty("versions").GetArrayLength() == 5, "no versions were added");

        Assert.Equal(202, s.Post(Url(1), new { checkId = id }).Status, "again");
        Assert.Equal(200, s.Delete(Url(1)).Status, "stopped");
        Assert.Equal("stopped", Str(Done(s), "state"), "and it says so");
    }

    [Test]
    public static void The_mcp_tool_finds_the_step_shows_what_changed_and_keeps_to_test_slots()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        for (var i = 0; i < 3; i++) s.LoadSample(1, smwText: Smw(i, i == 2));
        s.LoadSample(2);
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key }
        })).GetAwaiter().GetResult();
        try
        {
            (bool Error, string Text) Call(Dictionary<string, object?> args)
            {
                var r = client.CallToolAsync("bisect_versions", args).GetAwaiter().GetResult();
                return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
            }
            var found = Call(new() { ["slot"] = 1, ["action"] = "start", ["suite"] = Suite, ["waitSeconds"] = 90 });
            Assert.True(!found.Error, found.Text);
            var j = JsonDocument.Parse(found.Text).RootElement;
            Assert.True(Str(j.GetProperty("run"), "state") == "found" && j.GetProperty("compare").ToString().Contains("toggle_lamp"), "found, with what changed: " + found.Text);
            Assert.True(!Call(new() { ["slot"] = 2 }).Error, "any slot can be read");
            var refused = Call(new() { ["slot"] = 2, ["action"] = "start", ["suite"] = Suite });
            Assert.True(refused.Error && refused.Text.Contains("AI testing"), "a slot that isn't for testing: " + refused.Text);
            var bad = Call(new() { ["slot"] = 1, ["action"] = "start" });
            Assert.True(bad.Error && bad.Text.Contains("one of"), "a clear error: " + bad.Text);
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
