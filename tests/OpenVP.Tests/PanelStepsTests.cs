using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The real-panel step kinds (<see cref="PanelSteps"/>) and a suite's "panels": the sample suite walks the sample panel project.</summary>
public static class PanelStepsTests
{
    private static string SampleSuite => Path.Combine(Paths.RepoRoot, "samples", "SmartObjectProgram", "SmartObjectProgram.openvp-test.json");

    private static SuiteResult Run(ProgramSlot slot, string json) =>
        TestSuiteRunner.RunAsync(TestSuite.Parse(json), slot).GetAwaiter().GetResult();

    [Test]
    public static void Sample_suite_walks_the_real_panel_end_to_end()
    {
        using var s = new OpsTestServer();
        s.P.LoadProgram(1, Paths.SmartObjectDll);
        var suite = TestSuite.Load(SampleSuite);
        Assert.Equal(1, suite.Panels.Count, "the sample suite names its panel project");
        Assert.True(TestSuiteValidator.Validate(suite, null).Valid, "the sample suite is valid without a program");
        var r = TestSuiteRunner.RunAsync(suite, s.P.Slot(1), new TestRunOptions { BaseDirectory = suite.BaseDirectory }).GetAwaiter().GetResult();
        Assert.True(r.Passed && r.PassedCount == 7, "the sample suite passes:\n" + TestReports.Text(r));
        Assert.Equal(0x03u, PanelUi.FindSmartGraphics(s.P, 1, null).IpId, "\"panels\" loaded the project for IP ID 03");
        var v = TestSuiteValidator.Validate(suite, s.P.Slot(1));
        Assert.True(v.Valid, "with the panel loaded, every label in the sample suite exists: " + string.Join(" | ", v.Problems.Select(p => p.Message)));
    }

    [Test]
    public static void Cli_runs_the_sample_panel_suite()
    {
        var o = new StringWriter();
        var code = TestCommand.Run(new[] { SampleSuite, "--program", Paths.SmartObjectDll }, o);
        Assert.True(code == 0, "the sample panel suite passes from the CLI (exit 0):\n" + o);
        Assert.True(o.ToString().Contains("PASSED: 7 passed"), "summary printed:\n" + o);

        var dir = Paths.TempData();
        try
        {
            var missing = Path.Combine(dir, "missing-panel.openvp-test.json");
            File.WriteAllText(missing, """{"name":"x","panels":[{"ipId":"03","path":"nope.openvp-sg.json"}],"tests":[{"name":"t","steps":[{"wait":1}]}]}""");
            o = new StringWriter();
            Assert.Equal(2, TestCommand.Run(new[] { missing, "--program", Paths.SmartObjectDll }, o), "a missing panel file means the suite can't run:\n" + o);
            Assert.True(o.ToString().Contains("no panel project at"), "and says so:\n" + o);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Test]
    public static void Failures_say_what_the_panel_shows_instead()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        var r = Run(s.P.Slot(1), """
            {"name":"failing","setup":[{"restart":true}],"tests":[
              {"name":"on","steps":[{"expectPanel":"Projector On","on":true,"timeoutMs":150}]},
              {"name":"level","steps":[{"setPanel":"Volume","value":"25%"},{"expectPanel":"Volume","level":"50%","timeoutMs":150}]},
              {"name":"text","steps":[{"setPanel":"Room name","value":"Lobby"},{"expectPanel":"Room name","text":"Room: Boardroom","timeoutMs":150}]},
              {"name":"page","steps":[{"expectPanelPage":"Sources","timeoutMs":150}]},
              {"name":"no press","steps":[{"pressPanel":"Warming"}]},
              {"name":"unknown","steps":[{"pressPanel":"Projecter On"}]},
              {"name":"spare","steps":[{"pressPanel":"Spare"},{"expectNoExceptions":true}]}]}
            """);
        var t = r.Tests.ToDictionary(x => x.Name);
        var on = t["on"].Failure!;
        Assert.Equal(TestStatus.Fail, t["on"].Status, "a wrong feedback is FAIL");
        Assert.True(on.Kind == "expectPanel" && on.Message.Contains("p1.2 button \"Projector On\" shows on=false (expected true)"), on.Message);
        Assert.True(Equals(on.Expected, "on=true") && Equals(on.Actual, "on=false"), $"expected/actual: {on.Expected} / {on.Actual}");
        Assert.True(t["level"].Failure!.Message.Contains("level=16384 (25%) (expected 32768 (50%))"), t["level"].Failure!.Message);
        Assert.True(t["text"].Failure!.Message.Contains("text=\"Room: Lobby\" (expected \"Room: Boardroom\")"), t["text"].Failure!.Message);
        Assert.True(t["page"].Failure!.Message.Contains("\"Sources\" isn't showing") && t["page"].Failure!.Message.Contains("Showing instead: Home"), t["page"].Failure!.Message);
        Assert.True(t["no press"].Status == TestStatus.Fail && t["no press"].Failure!.Message.Contains("no press join"), "a feedback-only button can't be pressed: " + t["no press"].Failure);
        Assert.True(t["unknown"].Status == TestStatus.Fail && t["unknown"].Failure!.Message.Contains("Did you mean: p1.2 \"Projector On\""), "an unknown label names near matches: " + t["unknown"].Failure);
        Assert.Equal(TestStatus.Pass, t["spare"].Status, "a press the program ignores still passes: " + t["spare"].Failure);

        // No panel project for the slot; and a project at an IP ID the program has no device for.
        s.P.LoadProgram(2, Paths.SmartObjectDll);
        var none = Run(s.P.Slot(2), """{"name":"x","tests":[{"name":"t","steps":[{"pressPanel":"Projector On"}]}]}""");
        Assert.True(none.Tests[0].Status == TestStatus.Fail && none.Tests[0].Failure!.Message.Contains("no panel project") && none.Tests[0].Failure!.Message.Contains("\"panels\""), "no project: " + none.Tests[0].Failure);
        using (var f = File.OpenRead(PanelUiTests.SamplePanel)) new SmartGraphicsStore(s.P.DataDirectory).Install(2, 0x07, f, "SmartObjectPanel.openvp-sg.json");
        var nodev = Run(s.P.Slot(2), """{"name":"x","tests":[{"name":"t","steps":[{"pressPanel":"Projector On","ipId":"07"}]}]}""");
        Assert.True(nodev.Tests[0].Failure?.Message.Contains("no panel device at IP ID 07") == true, "no device: " + nodev.Tests[0].Failure);
    }

    [Test]
    public static void Validation_checks_labels_and_pages_when_the_panel_is_loaded()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        const string json = """
            {"name":"x","tests":[{"name":"t","steps":[
              {"pressPanel":"Projector On"},
              {"pressPanel":"Projecter On"},
              {"expectPanelPage":"Kitchen"},
              {"expectPanel":"Spare","on":true},
              {"expectPanel":"Projector On"},
              {"setPanel":"Volume","value":"loud"},
              {"pressPanel":"Volume"},
              {"expectPanel":"Volume","level":"50%","ipId":"zz"}]}]}
            """;
        var v = TestSuiteValidator.Validate(TestSuite.Parse(json), s.P.Slot(1));
        var msgs = v.Problems.Select(p => $"{p.Step}: {p.Message}").ToList();
        var all = string.Join(" | ", msgs);
        Assert.True(!msgs.Any(m => m.StartsWith("1:")), "a real label is fine: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("2:") && m.Contains("No control \"Projecter On\"") && m.Contains("Did you mean: p1.2 \"Projector On\"")), "unknown label with near matches: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("3:") && m.Contains("no page \"Kitchen\"")), "unknown page: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("4:") && m.Contains("no feedback join")), "on for a control without feedback: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("5:") && m.Contains("at least one of")), "expectPanel with nothing to check: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("6:") && m.Contains("0-65535")), "a slider value that isn't a level: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("7:") && m.Contains("no press join")), "pressing a slider: " + all);
        Assert.True(msgs.Any(m => m.StartsWith("8:") && m.Contains("ipId")), "a bad IP ID: " + all);

        // Without a loaded panel the names are checked when the steps run, not reported now.
        s.P.LoadProgram(2, Paths.SmartObjectDll);
        var later = TestSuiteValidator.Validate(TestSuite.Parse("""{"name":"x","tests":[{"name":"t","steps":[{"pressPanel":"Projecter On"},{"expectPanelPage":"Kitchen"}]}]}"""), s.P.Slot(2));
        Assert.True(later.Valid, "deferred to run time: " + string.Join(" | ", later.Problems.Select(p => p.Message)));

        Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"name":"x","panels":[{"ipId":"GG","path":"a.vtz"}],"tests":[]}"""));
        Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"name":"x","panels":[{"ipId":"03"}],"tests":[]}"""));
        Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse("""{"name":"x","panels":[{"ipId":"03","path":"a.vtz","extra":1}],"tests":[]}"""));
        var noFiles = TestSuiteRunner.RunAsync(TestSuite.Parse("""{"name":"x","panels":[{"ipId":"03","path":"/tmp/a.vtz"}],"tests":[{"name":"t","steps":[{"wait":1}]}]}"""),
            s.P.Slot(1), new TestRunOptions { AllowFiles = false }).GetAwaiter().GetResult();
        Assert.True(noFiles.Error?.Contains("can't read files") == true, "panels need file access: " + noFiles.Error);
    }

    [Test]
    public static void Mcp_validates_and_runs_panel_steps()
    {
        using var s = new OpsTestServer();
        PanelUiTests.LoadSample(s.P);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } });
        var client = McpClient.CreateAsync(transport).GetAwaiter().GetResult();
        try
        {
            string Call(string tool, Dictionary<string, object?> args)
            {
                var r = client.CallToolAsync(tool, args).GetAwaiter().GetResult();
                return string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
            }
            var v = JsonDocument.Parse(Call("validate_test_suite", new() { ["slot"] = 1, ["suite"] = """{"name":"x","tests":[{"name":"t","steps":[{"pressPanel":"Projecter On"}]}]}""" })).RootElement;
            Assert.True(!v.GetProperty("valid").GetBoolean() && v.GetProperty("problems")[0].GetString()!.Contains("Projector On"), "validate_test_suite names the near match: " + v);
            Assert.True(v.GetProperty("stepKinds").EnumerateArray().Any(k => k.GetProperty("name").GetString() == "expectPanelPage"), "the panel step kinds are listed");

            var run = JsonDocument.Parse(Call("run_test_suite", new() { ["slot"] = 1, ["suite"] = """
                {"name":"x","tests":[{"name":"t","steps":[{"pressPanel":"Sources"},{"expectPanelPage":"Sources"},{"pressPanel":"Home","page":"Sources"},{"expectPanelPage":"Home"}]}]}
                """ })).RootElement;
            Assert.True(run.GetProperty("passed").GetBoolean(), "run_test_suite runs panel steps: " + run);
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
