using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Evidence reports: the HTML writer, what a run leaves behind, taking passwords out, the store, the download, MCP and the command line.</summary>
public static class EvidenceReportTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static string SampleSmw => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
    private const string Mixed = """
        {"name":"Room <b>one</b>","tests":[
          {"name":"works","steps":[{"press":"toggle_press","holdMs":10},{"expect":"toggle_press","value":false}]},
          {"name":"breaks","steps":[{"press":"toggle_press","holdMs":10},{"expect":"toggle_press","value":true,"timeoutMs":20},{"wait":1}]}]}
        """;

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public Rig()
        {
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(SampleSmw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
        }
        public SuiteResult Run(string suite, TestRunOptions? o = null) => TestSuiteRunner.RunAsync(TestSuite.Parse(suite), P.Slot(1), o ?? new TestRunOptions { CollectEvidence = true }).GetAwaiter().GetResult();
        public void Dispose() { P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    // ------------------------------------------------------------------ the writer

    [Test]
    public static void Html_escapes_everything_it_is_given()
    {
        const string evil = "<script>alert('x')</script>\"&\u202E\u0007";
        var html = new HtmlReport(evil, evil).Verdict(ReportTone.Bad, evil, evil).Facts((evil, evil), ("empty", null)).Heading(evil, 3, evil).Text(evil).Note(evil)
            .Table([evil], [[new ReportCell(evil, evil)], [new ReportCell(evil, Badge: ReportTone.Good)]]).Lines(evil, [evil]).Picture(Png, evil).SignOff(evil, evil).Build();
        Assert.True(!html.Contains("<script") && !html.Contains("alert('x')"), "no markup gets through");
        Assert.True(!html.Contains('\u202E') && !html.Contains('\u0007') && html.Contains("\\x07"), "nothing hidden: control characters are written out");
        Assert.True(!html.Contains("empty"), "a fact without a value is left out");
        Assert.True(html.Contains("default-src 'none'") && html.Contains("data:image/png;base64,iVBORw0K"), "self-contained, with the picture inside");
        Assert.True(!html.Contains("http://") && !html.Contains("https://") && !html.Contains(" href=") && !html.Contains("onload"), "nothing is loaded from anywhere");
        Assert.True(new HtmlReport("a").Picture(Encoding.UTF8.GetBytes("<svg onload=x>"), "p").Build().Contains("couldn&#39;t be read"), "only pictures");
    }

    [Test]
    public static void Html_stays_within_its_size_and_says_what_is_missing()
    {
        const int max = 200 * 1024;
        var r = new HtmlReport("Big", maxBytes: max).Table(["a"], Enumerable.Range(0, 50_000).Select(i => (IReadOnlyList<ReportCell>)[$"row number {i}"]))
            .Picture([.. Png, .. new byte[max]], "large").Lines("log", ["late line"]).SignOff("I agree");
        var html = r.Build();
        Assert.True(Encoding.UTF8.GetByteCount(html) <= max, "size " + html.Length);
        Assert.True(html.Contains("more rows didn't fit") && html.Contains("This report is not complete") && r.LeftOut > 0, "it says so");
        Assert.True(html.Contains("I agree") && html.EndsWith("</main></body></html>\n"), "the sign-off is there and the file is whole");
        Assert.True(new HtmlReport("t").Text(new string('x', 100_000)).Build().Contains("… (cut)"), "a long text is cut");
    }

    // ------------------------------------------------------------------ what a run leaves

    [Test]
    public static void A_suite_run_becomes_evidence_with_steps_expected_and_received()
    {
        using var rig = new Rig();
        Assert.True(rig.Run(Mixed, new TestRunOptions()).Tests.All(t => t.Evidence == null), "nothing is collected unless asked for");
        Assert.True(!rig.P.Slot(1).TraceWanted, "and nobody listens to the signals");
        var r = rig.Run(Mixed);
        Assert.True(!rig.P.Slot(1).TraceWanted, "nor after a run that did");
        var e = EvidenceReport.Of(r, rig.P.Slot(1), "Sam");
        Assert.Equal(ReportInfo.Failed, e.Verdict, e.Reason);
        Assert.True(e.ProgramSha256 is { Length: 64 } && e.ProgramFile == "SampleProgram.smw" && e.OpenVpVersion!.Length > 0, "program and version: " + e.ProgramSha256);
        var (good, bad) = (e.Tests[0], e.Tests[1]);
        Assert.True(good.Steps.Count == 2 && good.Steps[0].Text == "Press “toggle_press”" && good.Steps[1] is { Expected: "off", Received: "off", Status: TestStatus.Pass }, "a passed step says what it found: " + good.Steps[1]);
        Assert.True(bad.Steps.Count == 2 && bad.Steps[1] is { Expected: "on", Received: "off", Status: TestStatus.Fail }, "a failed one too, and later steps didn't run: " + bad.Steps[^1]);
        Assert.True(good.Changes.Count == 0 && bad.Changes.Any(c => c.Signal == "toggle_press"), "the signals before the failure");
        var html = e.ToHtml(TimeZoneInfo.Utc);
        Assert.True(html.Contains("Room &lt;b&gt;one&lt;/b&gt;") && html.Contains(e.ProgramSha256!) && html.Contains("Sam") && html.Contains("Accepted by"), "the file has them");
        Assert.True(html.IndexOf("What didn&#39;t pass", StringComparison.Ordinal) is > 0 and var i && i < html.IndexOf("What passed", StringComparison.Ordinal), "failures first");
        var nothing = EvidenceReport.Of(rig.Run("""{"name":"x","tests":[{"name":"t","skip":true,"steps":[{"wait":1}]}]}"""), rig.P.Slot(1), "Sam");
        Assert.Equal(ReportInfo.Unknown, nothing.Verdict, "nothing was tested, so it didn't pass");
    }

    [Test]
    public static void Clean_up_steps_and_their_failures_are_in_the_report()
    {
        using var rig = new Rig();
        var e = EvidenceReport.Of(rig.Run("""
            {"name":"x","tests":[{"name":"t","steps":[{"wait":1}],"teardown":[{"wait":2}]}],"teardown":[{"press":"toggle_press","holdMs":5},{"expect":"toggle_press","value":true,"timeoutMs":20}]}
            """), rig.P.Slot(1), "Sam");
        Assert.True(e.Tests[0].Steps[^1].Phase == "teardown" && e.CleanUp!.Steps.Count == 2 && e.CleanUpFailures.Count == 1 && e.Verdict == ReportInfo.Failed, "clean-up: " + e.Reason);
        Assert.True(e.ToHtml(TimeZoneInfo.Utc).Contains("may not have been put back to normal"), "said in the file");
    }

    [Test]
    public static void Passwords_are_taken_out()
    {
        foreach (var n in new[] { "Login Password", "admin_pwd$", "UserPin", "pin", "API Key", "Room_PIN_In$", "auth token" }) Assert.True(SecretWords.IsName(n), n);
        foreach (var n in new[] { "Spinner", "Bypass", "Opinion", "HDMI Input", "Mapping", "SPINDLE", "Passthrough" }) Assert.True(!SecretWords.IsName(n), "not " + n);
        var secrets = new HashSet<string>();
        SecretWords.AddFrom(secrets, "set", JsonDocument.Parse("""{"set":"Login Password","value":"hunter22"}""").RootElement);
        SecretWords.AddFrom(secrets, "set", JsonDocument.Parse("""{"set":"Volume","value":"4711"}""").RootElement);
        Assert.Equal("sent (hidden) at volume 4711", SecretWords.Clean("sent hunter22 at volume 4711", secrets), "only the secret one");
        Assert.True(SecretWords.Clean("password=abc123 from 10.0.0.5", []) is var s && !s.Contains("abc123") && !s.Contains("10.0.0.5"), "what bug reports take out: " + s);

        // Through a whole run: the value is in the step, its result, the log and the signal changes.
        using var rig = new Rig();
        var reg = TestStepRegistry.WithBuiltIns();
        reg.Register(new TestStepKind { Name = "login", Options = ["value"], Run = c => { c.Slot.Log("Notice", "trying hunter22"); c.Fail("it was hunter22x, not hunter22", "hunter22", "hunter22x"); return Task.CompletedTask; } });
        var r = rig.Run("""{"name":"x","tests":[{"name":"t","steps":[{"login":"Password","value":"hunter22"}]}]}""", new TestRunOptions { CollectEvidence = true, Registry = reg });
        r.Tests[0].Evidence!.Changes = [new SignalChange(DateTimeOffset.Now, "Password_In$", "hunt"), new SignalChange(DateTimeOffset.Now, "Password_OK", true)];
        var e = EvidenceReport.Of(r, rig.P.Slot(1), "Sam");
        var all = JsonSerializer.Serialize(e) + e.ToHtml(TimeZoneInfo.Utc);
        Assert.True(!all.Contains("hunt"), "nowhere: " + e.Reason);
        Assert.True(e.Tests[0].Log.Any(l => l.Contains("trying (hidden)")) && e.Tests[0].Changes[1].Value == "on", "the rest stays");
    }

    [Test]
    public static void Screenshot_steps_add_pictures_and_never_fail()
    {
        using var rig = new Rig();
        const string suite = """{"name":"x","live":{},"tests":[{"name":"t","steps":[{"screenshot":"Main page","ipId":"03","page":"Main"},{"screenshot":"Again"}]}]}""";
        Assert.True(TestSuiteValidator.Validate(TestSuite.Parse(suite), null).Valid, "valid, in a live suite too");
        Assert.True(!TestSuiteValidator.Validate(TestSuite.Parse("""{"tests":[{"name":"t","steps":[{"screenshot":"a","ipId":"zz"}]}]}"""), null).Valid, "a bad IP ID isn't");
        var asked = new List<PictureRequest>();
        var r = rig.Run(suite, new TestRunOptions { CollectEvidence = true, TakePicture = (q, _) => { asked.Add(q); return Task.FromResult(q.IpId == 3 ? new PictureResult(Png, null) : new PictureResult(null, "no browser.")); } });
        Assert.True(r.Passed && asked[0] is { Slot: 1, IpId: 3, Page: "Main" }, "passed: " + r.Outcome + " " + r.Error);
        var t = EvidenceReport.Of(r, rig.P.Slot(1), "Sam").Tests[0];
        Assert.True(t.Pictures.Count == 1 && t.Pictures[0].Caption == "Main page" && t.Notes.Single().Contains("no browser"), "one picture and one note");
        Assert.True(rig.Run(suite, new TestRunOptions()).Tests[0].Notes.Count == 2, "without a camera there are only notes");
        var many = "{\"name\":\"x\",\"tests\":[{\"name\":\"t\",\"steps\":[{\"repeat\":15,\"steps\":[{\"screenshot\":\"p\"}]}]}]}";
        var m = rig.Run(many, new TestRunOptions { CollectEvidence = true, TakePicture = (_, _) => Task.FromResult(new PictureResult(Png, null)) }).Tests[0];
        Assert.True(m.Evidence!.Pictures.Count == TestEvidence.MaxPictures && m.Notes.Count == 3, "bounded, and said so");
    }

    // ------------------------------------------------------------------ the store

    [Test]
    public static void Store_keeps_the_newest_and_survives_damage()
    {
        var dir = Paths.TempData();
        var store = new ReportStore(dir);
        string Id(int i) => i.ToString("x12");
        var t0 = new DateTimeOffset(2026, 3, 4, 3, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= ReportStore.MaxPerSlot + 5; i++)
        {
            Assert.True(store.Save(new EvidenceReport { Id = Id(i), Slot = 1, Name = "r" + i, Finished = t0.AddMinutes(i), Tests = [new EvidenceTest("t", "PASS", 5) { Pictures = [new EvidencePicture("p", Png)] }] }) == null, "save");
            File.SetLastWriteTimeUtc(Path.Combine(dir, "reports", "slot01", Id(i) + ".json"), t0.UtcDateTime.AddMinutes(i));
        }
        var list = store.List(1);
        Assert.True(list.Count == ReportStore.MaxPerSlot && list[0].Name == "r55" && store.Get(1, Id(1)) == null, "the oldest are gone: " + list.Count);
        Assert.True(store.Get(1, Id(55))!.Tests[0].Pictures[0].Image.SequenceEqual(Png), "read back whole");
        Assert.True(store.List(2).Count == 0 && store.Get(2, Id(55)) == null, "another slot has none of them");
        File.WriteAllText(Path.Combine(dir, "reports", "slot01", Id(55) + ".json"), "{ broken");
        Assert.True(store.List(1).Count == ReportStore.MaxPerSlot - 1 && store.Get(1, Id(55)) == null, "a damaged file counts as gone");
        foreach (var id in new[] { "../slot01/" + Id(54), "..", "", "ABCDEF123456", Id(54) + ".json" }) Assert.True(store.Get(1, id) == null, "not an id: " + id);
        Assert.Throws<ArgumentException>(() => store.Save(new EvidenceReport { Id = "../../x", Slot = 1 }));
        Directory.Delete(dir, true);
    }

    // ------------------------------------------------------------------ the server

    private static (bool IsError, string Text, JsonElement Json) Mcp(OpsTestServer s, string bearer, string tool, Dictionary<string, object?> args)
    {
        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } })).GetAwaiter().GetResult();
        try
        {
            var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
            return (r.IsError == true, text, j);
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static int StatusAs(OpsTestServer s, string? bearer, string path)
    {
        var q = new HttpRequestMessage(HttpMethod.Get, s.Url + path);
        if (bearer != null) q.Headers.Authorization = new("Bearer", bearer);
        using var http = new HttpClient();
        return (int)http.Send(q).StatusCode;
    }

    [Test]
    public static void Reports_are_downloaded_by_those_who_may_see_the_slot()
    {
        using var s = new OpsTestServer(more: "--OpenVP:ScreenshotBrowser=off");
        s.LoadSample(1); s.LoadSample(2);
        var id = s.Post("/api/slots/1/checks", new { name = "Morning", suite = Mixed }).Json.GetProperty("check").GetProperty("id").GetString();
        s.Post($"/api/slots/1/checks/{id}/run");
        Assert.Eventually(() => !s.Get("/api/slots/1/checks").Json.GetProperty("health").GetProperty("busy").GetBoolean(), "the check finishes", 20000);
        var run = s.Get("/api/slots/1/checks/history").Json[0].GetProperty("id").GetString();
        var path = s.Get($"/api/slots/1/checks/history/{run}").Json.GetProperty("report").GetString()!;
        Assert.Equal($"/api/slots/1/reports/{run}", path, "a result says where its report is");

        var r = s.Http.GetAsync(s.Url + path).GetAwaiter().GetResult();
        var html = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert.True((int)r.StatusCode == 200 && r.Content.Headers.ContentType!.MediaType == "text/html" && r.Content.Headers.ContentDisposition!.DispositionType == "attachment", "a file to save");
        Assert.True(r.Headers.GetValues("Content-Security-Policy").Single().Contains("sandbox"), "that can't act as a page of this site");
        Assert.True(html.Contains("Test report: Morning") && html.Contains("Press “toggle_press”") && html.Contains("SHA-256") && html.Contains("Failed"), "with its steps");
        Assert.True(s.Get("/api/slots/1/reports").Json[0] is var l && l.GetProperty("verdict").GetString() == "failed" && l.GetProperty("url").GetString() == path, "in the list");

        // Only the result is left: still a report, and an honest one.
        File.Delete(Path.Combine(s.Dir, "reports", "slot01", run + ".json"));
        Assert.True(s.Get(path).Text is var brief && brief.Contains("Only the results of this run were kept") && brief.Contains("breaks") && !brief.Contains("Press “"), "without steps");
        foreach (var no in new[] { "0123456789ab", "..%2F..%2Fapikey.txt", "x" }) Assert.Equal(404, s.Get("/api/slots/1/reports/" + no).Status, "no report " + no);
        Assert.Equal(404, s.Get($"/api/slots/2/reports/{run}").Status, "not under another slot");

        var viewer = s.Post("/api/tokens", new { name = "v", scope = "read-only", slots = new[] { 2 } });
        Assert.Equal(200, viewer.Status, viewer.Text);
        var token = viewer.Json.GetProperty("token").GetString();
        Assert.Equal(403, StatusAs(s, token, path), "a slot-limited account doesn't get another slot's");
        Assert.Equal(403, StatusAs(s, token, "/api/slots/1/reports"), "nor its list");
        Assert.Equal(200, StatusAs(s, token, "/api/slots/2/reports"), "but its own");
        Assert.Equal(401, StatusAs(s, null, path), "and nobody without signing in");
    }

    [Test]
    public static void Mcp_returns_the_address_of_the_report()
    {
        using var s = new OpsTestServer(more: "--OpenVP:ScreenshotBrowser=off");
        s.LoadSample(1);
        var r = Mcp(s, s.Key, "run_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"By hand","tests":[{"name":"t","steps":[{"screenshot":"Now"},{"wait":1}]}]}""" });
        Assert.True(!r.IsError && r.Json.GetProperty("passed").GetBoolean() && !r.Text.Contains("\"evidence\"", StringComparison.OrdinalIgnoreCase), "passed, and the answer isn't larger for it: " + r.Text);
        var html = s.Get(r.Json.GetProperty("report").GetString()!).Text;
        Assert.True(html.Contains("Test report: By hand") && html.Contains("(MCP)") && html.Contains("pictures are switched off"), "the report: " + html[^3000..]);
        Assert.Equal("suite", s.Get("/api/slots/1/reports").Json[0].GetProperty("kind").GetString(), "listed as a suite");
        var id = s.Post("/api/slots/1/checks", new { name = "Look", suite = """{"name":"x","tests":[{"name":"t","steps":[{"wait":1}]}]}""" }).Json.GetProperty("check").GetProperty("id").GetString();
        var c = Mcp(s, s.Key, "run_room_check", new() { ["slot"] = 1, ["checkId"] = id });
        Assert.True(!c.IsError && s.Get(c.Json.GetProperty("report").GetString()!).Text.Contains("Test report: Look"), "a room check too: " + c.Text);
    }

    [Test]
    public static void Command_line_writes_the_report()
    {
        var dir = Paths.TempData();
        Directory.CreateDirectory(dir);
        var (suite, file) = (Path.Combine(dir, "a.openvp-test.json"), Path.Combine(dir, "out", "report.html"));
        File.WriteAllText(suite, Mixed);
        var o = new StringWriter();
        Assert.Equal(1, TestCommand.Run([suite, "--program", SampleSmw, "--report", file], o), "the exit code stays: " + o);
        var html = File.ReadAllText(file);
        Assert.True(html.Contains("Failed") && html.Contains("Press “toggle_press”") && html.Contains(ProgramHash.Of(SampleSmw)!), "with the program's hash");
        Assert.Equal(2, TestCommand.Run([suite, "--program", SampleSmw, "--report", dir], new StringWriter()), "a report that can't be written is an error");
        Directory.Delete(dir, true);
    }
}
