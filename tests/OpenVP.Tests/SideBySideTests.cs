using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;
using static OpenVP.Tests.LpzTests;

namespace OpenVP.Tests;

/// <summary>Two program versions with the same inputs: the comparison itself, real programs in throwaway processors, and REST and MCP.</summary>
public static class SideBySideTests
{
    // ------------------------------------------------------------------ the comparison

    private static RunEvent Sig(double t, string name, string value, bool analog = false) => new(t, RunCapture.Signal, name, value, analog);
    private static RunCapture Side(RunInput[] inputs, params RunEvent[] events) => new()
    {
        Inputs = inputs, Events = events, EndMs = 10_000, Signals = events.Where(e => e.Kind == RunCapture.Signal).Select(e => e.Name).Append("lamp").Append("level").ToHashSet()
    };
    private static RunInput[] In(params (double T, string Text)[] x) => x.Select(i => new RunInput(i.T, i.Text)).ToArray();
    private static SideComparison Cmp(RunCapture a, RunCapture b, CompareOptions? o = null) => SideBySideCompare.Compare(a, b, o ?? new());

    [Test]
    public static void Times_are_measured_from_the_input_before()
    {
        // B waited 3 s longer before the second press; after each press both do the same at the same moment.
        var a = Side(In((100, "x = 1"), (1000, "y = 1")), Sig(110, "lamp", "1"), Sig(1010, "lamp", "0"));
        var b = Side(In((200, "x = 1"), (4000, "y = 1")), Sig(215, "lamp", "1"), Sig(4020, "lamp", "0"));
        Assert.Equal(0, Cmp(a, b).Total, "the wait between is no difference");

        var late = Side(In((100, "x = 1"), (1000, "y = 1")), Sig(110, "lamp", "1"), Sig(1810, "lamp", "0"));
        var c = Cmp(a, late);
        Assert.True(c.Total == 1 && c.First is { What: "timing", DeltaMs: 800, After: "y = 1" } && c.First.Text.Contains("800 ms later in B"), "800 ms later: " + c.First?.Text);
        Assert.Equal(0, Cmp(a, late, new() { ToleranceMs = 1000 }).Total, "within the tolerance");
        Assert.True(Cmp(late, a).First!.Text.Contains("earlier in B"), "and the other way round");

        // B skipped an input: what comes after the next common one is still compared from there.
        var skipped = Side(In((100, "x = 1"), (500, "y = 1")), Sig(110, "lamp", "1"), Sig(510, "lamp", "0"));
        var more = a with { Inputs = In((100, "x = 1"), (600, "z = 1"), (1000, "y = 1")) };
        var s = Cmp(more, skipped);
        Assert.True(s.Total == 0 && s.Notes.Any(n => n.Contains("same inputs")), "lined up again, and said");
    }

    [Test]
    public static void The_first_difference_comes_first_and_everything_is_counted()
    {
        var i = In((0, RunCapture.Started), (100, "x = 1"));
        var a = Side(i, Sig(110, "lamp", "1"), Sig(120, "level", "100", true), new RunEvent(130, RunCapture.Port, "COM-01", "ON\r"), new RunEvent(140, RunCapture.Page, "IPID03", "page \"Home\""));
        var b = Side(i, Sig(120, "level", "104", true), new RunEvent(130, RunCapture.Port, "COM-01", "OFF\r"), Sig(9990, "lamp", "1"));
        var c = Cmp(a, b);
        Assert.True(c.Total == 4 && c.First is { Name: "lamp" }, "four: " + string.Join(" | ", c.Differences.Select(d => d.Text)));
        Assert.True(c.Counts[RunCapture.Signal] == 2 && c.Counts[RunCapture.Port] == 1 && c.Counts[RunCapture.Page] == 1, "by kind");
        var port = c.Differences.Single(d => d.Kind == RunCapture.Port);
        Assert.True(port is { What: "value", A: "ON\\r", B: "OFF\\r" }, "what was sent: " + port.Text);
        Assert.Equal(3, Cmp(a, b, new() { AnalogTolerance = 4 }).Total, "a level close enough");
        Assert.Equal(1, Cmp(a, b, new() { Ignore = ["LAMP", "port:COM*", "signal:l?vel"] }).Total, "names to leave out");
        Assert.Equal(4, Cmp(a, b, new() { Ignore = ["port:lamp", ".*", "(("] }).Total, "of that kind only, and not regular expressions");
        Assert.Throws<ArgumentException>(() => new CompareOptions { ToleranceMs = -1 }.Validate());
        Assert.Throws<ArgumentException>(() => new CompareOptions { Ignore = [" "] }.Validate());
    }

    [Test]
    public static void What_says_nothing_isnt_a_difference_and_secrets_are_hidden()
    {
        var i = In((0, RunCapture.Started), (100, "x = 1"));
        RunEvent Tx(double t, string text) => new(t, RunCapture.Port, "COM-01", text);
        Assert.Equal(0, Cmp(Side(i, Tx(110, "PWR ON\r")), Side(i, Tx(110, "PWR "), Tx(112, "ON\r"))).Total, "the same bytes in two pieces");
        // A poll just before the end of A comes just after the end of B.
        Assert.Equal(0, Cmp(Side(i, Tx(110, "Q\r"), Tx(9900, "Q\r")) , Side(i, Tx(110, "Q\r"))).Total, "at the very end");
        // A signal that only one has is listed.
        var only = Cmp(Side(i, Sig(110, "old_name", "1")), Side(i, Sig(110, "new_name", "1")));
        Assert.True(only.Total == 0 && only.OnlyInA.Single() == "old_name" && only.OnlyInB.Single() == "new_name", "renamed");
        // A password by its name, and wherever else it turns up.
        var a = Side(i, Sig(110, "Admin_Password", "hunter22"), Tx(120, "LOGIN hunter22\r"));
        var c = Cmp(a, Side(i, Sig(110, "Admin_Password", "other"), Tx(120, "LOGIN x\r")));
        Assert.True(c.Total == 2 && !JsonSerializer.Serialize(c).Contains("hunter22"), "hidden: " + JsonSerializer.Serialize(c));
    }

    // ------------------------------------------------------------------ real programs

    /// <summary>A compiled program: a press sends text out of a COM port, and presses 2 and 3 choose the panel's page.</summary>
    private static List<(string, byte[])> Compiled(string command, bool pagesSwapped = false)
    {
        var bin = new List<byte>();
        bin.AddRange(Record(31, "LeadingREM", [], [], Int(15, 1), LpzTests.Str(3, "Program File: room.smw")));
        bin.AddRange(Record(-204, "Slot-01", [], [], Int(6, 1)));
        bin.AddRange(Record(-205, "Slot-02", [], [], Int(6, 2)));
        bin.AddRange(Record(-12, "IP-ID-11", [], [], Int(6, 17), Int(7, 2), Int(10, 0), Int(11, 0), Int(12, 0), Int(13, 0)));
        bin.AddRange(Record(-201, "Slot-08", [], [], Int(6, 8), Int(7, 3)));
        bin.AddRange(Record(-200, "COM-01", [20, 1], [21], Int(15, 2), Int(6, 0), Int(7, 4)));
        bin.AddRange(Record(-12, "IP-ID-03", pagesSwapped ? [14, 13] : [13, 14], [10, 11, 12], Int(6, 3), Int(10, 2), Int(11, 3), Int(12, 2), Int(13, 3)));
        bin.AddRange(Record(58, "S-1", [10], [20], Int(15, 1), LpzTests.Str(3, command)));
        bin.AddRange(Record(11, "S-2", [11, 12, 0], [13, 14]));
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string name, byte[] content) { using var s = zip.CreateEntry(name).Open(); s.Write(content); }
            Put("boot.bt", Encoding.ASCII.GetBytes("[LG_BOOT_DATA]\r\nBinFileName=room.bin\r\nSMWFileName=room.smw\r\nRackType=CP4\r\n"));
            Put("room.bin", bin.ToArray());
            Put("room.dip", Encoding.ASCII.GetBytes("[IPTable]\r\nid0=03\r\naddr0=127.0.0.1\r\n"));
        }
        return [("room.lpz", ms.ToArray())];
    }

    private const string Pages = """{"openvpSmartGraphics":1,"name":"Room","pages":[{"name":"Home","kind":"page","width":800,"height":480,"join":1,"objects":[]},{"name":"Lights","kind":"page","width":800,"height":480,"join":2,"objects":[]}]}""";

    private static SideBySideRun Run(SideBySide s, SideBySideRequest r)
    {
        s.Start(r);
        s.Jobs.WaitAsync(r.Slot, TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        return s.Jobs.Get(r.Slot)!;
    }

    private static CompareInputs Suite(string steps) => new() { Suite = TestSuite.Parse($$"""{"name":"Presses","live":{"requireIdleMinutes":30},"tests":[{"name":"One","steps":[{{steps}}]}]}""") };

    [Test]
    public static void Port_text_and_panel_pages_of_two_versions()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        new SmartGraphicsStore(data).Install(1, 3, new MemoryStream(Encoding.UTF8.GetBytes(Pages)), "Room.openvp-sg.json");
        using var side = new SideBySide(p, VersionBisectTests.Quick(data));
        SideBySideRun Go(List<(string, byte[])> a, List<(string, byte[])> b, string steps) => Run(side, new SideBySideRequest(1, "Presses", new SideProgram("old", "1", a), new SideProgram("new", "2", b), Suite(steps)));
        var before = VersionBisectTests.Leftovers(data);
        var same = Go(Compiled("PWR ON\r"), Compiled("PWR ON\r"), Joins);
        Assert.True(same is { State: SideBySideRun.Same, Result.Total: 0, A.Passed: true, B.Passed: true } && same.Result.Compared > 4, "a version against itself: " + JsonSerializer.Serialize(same));
        Assert.True(same.Result.Notes.Any(n => n.Contains(".sig")), "unnamed signals are said to be left out");

        var port = Go(Compiled("PWR ON\r"), Compiled("PWR OFF\r"), Joins);
        Assert.True(port is { State: SideBySideRun.Different, First: { Kind: RunCapture.Port, A: "PWR ON\\r", B: "PWR OFF\\r" } } && port.Result!.Total == 1, "the command: " + port.Headline);
        var pages = Go(Compiled("PWR ON\r"), Compiled("PWR ON\r", pagesSwapped: true), Joins);
        Assert.True(pages.Result!.Counts.GetValueOrDefault(RunCapture.Page) > 0 && pages.Result.Counts.GetValueOrDefault(RunCapture.Panel) > 0, "another page shows: " + JsonSerializer.Serialize(pages));
        Assert.True(VersionBisectTests.Leftovers(data) <= before, "nothing is left in the temp folder");

        var broken = Go(Compiled("PWR ON\r"), [("room.lpz", [1, 2, 3])], Joins);
        Assert.True(broken.State == SideBySideRun.None && broken.Headline.StartsWith("new couldn't be tried", StringComparison.Ordinal), "one that doesn't load: " + broken.Headline);
    }

    // Presses by signal number, which a program without a .sig has instead of names.
    private const string Joins = """{"press":"#10"},{"wait":100},{"press":"#11"},{"wait":100},{"press":"#12"},{"wait":100}""";

    [Test]
    public static void A_change_in_the_logic_is_the_first_difference_and_the_slot_isnt_touched()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 2);
        using var side = new SideBySide(p, VersionBisectTests.Quick(data));
        var good = VersionBisectTests.Smw(1, false);
        var or = good.Replace("Nm=AND", "Nm=OR");
        SideProgram A = new("old", "1", VersionBisectTests.Files(good)), B = new("new", "2", VersionBisectTests.Files(or));
        var suite = Suite("""{"press":"toggle_press"},{"expect":"toggle_fb","value":true},{"set":"both_a","value":true},{"wait":50},{"expect":"both_pressed","value":false}""");
        Assert.Throws<ArgumentException>(() => side.Start(new SideBySideRequest(9, "x", A, B, suite)));
        Assert.Throws<ArgumentException>(() => side.Start(new SideBySideRequest(2, "x", A, B, new CompareInputs())));
        side.Start(new SideBySideRequest(2, "Presses", A, B, suite) { Who = "me" });
        Assert.Throws<InvalidOperationException>(() => side.Start(new SideBySideRequest(2, "again", A, B, suite)));
        side.Jobs.WaitAsync(2, TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var run = side.Jobs.Get(2)!;
        Assert.True(run is { State: SideBySideRun.Different, First: { Name: "both_pressed", B: "1", After: "both_a = 1", Symbol: "S43" } }, "the gate: " + JsonSerializer.Serialize(run));
        Assert.True(run is { A.Passed: true, B.Passed: false } && run.Headline.Contains("passes only in A"), "and the test's verdict: " + run.Headline);
        Assert.True(p.Slot(2).Runtime == null, "nothing was loaded into the slot");

        // Two starts of the same program do the same, timers, start-up and all.
        Assert.Equal(SideBySideRun.Same, Run(side, new SideBySideRequest(2, "Same", A, A, suite)).State, "the same version twice: " + JsonSerializer.Serialize(side.Jobs.Get(2)));
    }

    private sealed class FakeSource(RunCapture? capture, string? problem = null, bool stuck = false) : ICompareSource, ICompareSession
    {
        public bool Closed;
        public string Label => "fake";
        public Task<ICompareSession> OpenAsync(CancellationToken cancel) => problem != null ? throw new ThrowawayException(problem) : Task.FromResult<ICompareSession>(this);
        public Task<RunCapture> RunAsync(CompareInputs inputs, TimeSpan limit, TimeSpan linger, CancellationToken cancel) => Task.FromResult(capture!);
        public ValueTask DisposeAsync() { Closed = true; return stuck ? throw new ThrowawayStuckException("hangs") : ValueTask.CompletedTask; }
    }

    [Test]
    public static void Anything_that_takes_inputs_can_be_a_side()
    {
        var c = Side(In((0, "x = 1")), Sig(5, "lamp", "1"));
        var inputs = Suite("""{"wait":1}""");
        FakeSource a = new(c), b = new(c with { Events = [] });
        var both = SideBySide.CaptureAsync(a, b, inputs, new(), TimeSpan.FromSeconds(1), default).GetAwaiter().GetResult();
        Assert.True(Cmp(both.A.Capture!, both.B.Capture!).First is { What: "onlyA", Name: "lamp" } && a.Closed && b.Closed, "compared, and closed");
        a = new(c);
        var one = SideBySide.CaptureAsync(a, new FakeSource(null, "isn't there"), inputs, new(), TimeSpan.FromSeconds(1), default).GetAwaiter().GetResult();
        Assert.True(one.B.Problem == "isn't there" && one.A.Capture == null && a.Closed, "one that can't be opened ends it, and the other is closed");
        FakeSource stuck = new(c, stuck: true), other = new(c);
        Assert.Throws<ThrowawayStuckException>(() => SideBySide.CaptureAsync(stuck, other, inputs, new(), TimeSpan.FromSeconds(1), default).GetAwaiter().GetResult());
        Assert.True(other.Closed, "one that hangs doesn't keep the other open");
    }

    // ------------------------------------------------------------------ REST and MCP

    private const string Url = "/api/slots/1/versions/side-by-side";
    internal static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static JsonElement Done(OpsTestServer s, string url)
    {
        JsonElement run = default;
        Assert.Eventually(() => (run = s.Get(url).Json.GetProperty("run")).TryGetProperty("finished", out var f) && f.ValueKind == JsonValueKind.String, "it ends", 120000);
        return run;
    }

    internal static (bool Error, string Text) Mcp(OpsTestServer s, string tool, Dictionary<string, object?> args)
    {
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key }
        })).GetAwaiter().GetResult();
        try
        {
            var r = client.CallToolAsync(tool, args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    [Test]
    public static void Over_rest_and_mcp_with_the_permissions()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        var good = VersionBisectTests.Smw(1, false);
        s.LoadSample(1, smwText: good);
        Assert.Equal(200, s.Post("/api/slots/1/recording/start").Status, "recording");
        var panel = s.P.Slot(1).FindDevice(3)!;
        var d6 = new JoinKey(SigKind.Digital, 6);
        Thread.Sleep(100); panel.ReceiveInput(d6, true); Thread.Sleep(200); panel.ReceiveInput(d6, false); Thread.Sleep(200);
        Assert.Equal(200, s.Post("/api/slots/1/recording/stop", new { name = "Press" }).Status, "recorded");
        var rec = Str(s.Get("/api/slots/1/recordings").Json.EnumerateArray().Single(), "id");
        s.LoadSample(1, smwText: good.Replace("Nm=AND", "Nm=OR"));
        s.LoadSample(2);
        var generation = s.P.Slot(1).Generation;
        var old = Str(s.Get("/api/slots/1/versions").Json.GetProperty("versions").EnumerateArray().Single(v => !v.GetProperty("current").GetBoolean()), "id");

        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var op = Token("operator"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(Url).Status, "signed out");
        Assert.Equal(403, limited.Get(Url).Status, "another slot can't be seen");
        Assert.Equal(200, viewer.Get(Url).Status, "a viewer may look");
        foreach (var c in new[] { viewer, op, limited }) { Assert.Equal(403, c.Post(Url).Status, "but not start"); Assert.Equal(403, c.Delete(Url).Status, "or stop"); }

        Assert.Equal(400, s.Post(Url, new { a = old, b = "loaded" }).Status, "nothing to give them");
        Assert.Equal(400, s.Post(Url, new { a = old, recordingId = rec }).Status, "one program");
        Assert.Equal(400, s.Post(Url, new { a = old, b = "loaded", recordingId = rec, toleranceMs = 99999 }).Status, "a tolerance out of range");
        Assert.Equal(400, s.Post(Url, new { a = old, b = "loaded", recordingId = rec, ignore = "x" }).Status, "not a list");
        Assert.Equal(404, s.Post(Url, new { a = "../../slot02", b = "loaded", recordingId = rec }).Status, "an id is never a path");
        Assert.Equal(404, s.Post(Url, new { a = old, b = "loaded", recordingId = "nope" }).Status, "no such recording");
        Assert.Equal(409, s.Delete(Url).Status, "nothing to stop");

        Assert.Equal(202, s.Post(Url, new { a = old, b = "loaded", recordingId = rec }).Status, "started");
        Assert.Equal(409, s.Post(Url, new { a = old, b = "loaded", recordingId = rec }).Status, "one at a time");
        var run = Done(s, Url);
        Assert.True(Str(run, "state") == "different" && Str(run.GetProperty("first"), "name") == "both_pressed", "the recording: " + run);
        Assert.True(s.P.Slot(1).Generation == generation, "the slot wasn't touched");
        Assert.Equal(2, s.Get("/api/activity").Json.EnumerateArray().Count(e => Str(e, "action") == "version.sidebyside"), "started and ended, in the feed");

        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        const string suite = """{"name":"T","tests":[{"name":"t","steps":[{"press":"toggle_press"},{"wait":100}]}]}""";
        var same = Mcp(s, "run_side_by_side", new() { ["slot"] = 1, ["action"] = "start", ["a"] = old, ["b"] = "loaded", ["suite"] = suite, ["waitSeconds"] = 90 });
        Assert.True(!same.Error && Str(JsonDocument.Parse(same.Text).RootElement.GetProperty("run"), "state") == "same", "over MCP, a press that both take the same way: " + same.Text);
        var refused = Mcp(s, "run_side_by_side", new() { ["slot"] = 2, ["action"] = "start", ["a"] = "loaded", ["b"] = "loaded", ["suite"] = suite });
        Assert.True(refused.Error && refused.Text.Contains("AI testing"), "a slot that isn't for testing: " + refused.Text);

        Assert.Equal(202, s.Post(Url, new { a = old, b = "loaded", suite }).Status, "again");
        Assert.Equal(200, s.Delete(Url).Status, "stopped");
        Assert.Equal("stopped", Str(Done(s, Url), "state"), "and it says so");
    }
}
