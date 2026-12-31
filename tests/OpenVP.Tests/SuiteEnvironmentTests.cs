using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;
using OpenVP.Server;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>One suite file for simulators and the real room ("environments"): reading it, which place it runs in, that "sim" never gets near a room, and what the validator says.</summary>
public static class SuiteEnvironmentTests
{
    private static string Example => Path.Combine(Paths.RepoRoot, "examples", "suites", "projector", "Projector.openvp-test.json");
    private const string Tests = """ "tests":[{"name":"t","steps":[{"set":"tx","value":"PWR ON\r","settleMs":0},{"expectPortTx":"COM-01","text":"PWR ON\\r"},{"expectPortRx":"COM-01","text":"PWR=1\\r","real":true,"timeoutMs":1500}]}]""";
    private const string Sim = """ "sim":{"simulators":[{"name":"Projector","profile":"projector","com":"COM-01"}],"clock":{"speed":10}}""";
    private const string Live = """ "live":{"requireIdleMinutes":0,"limits":{},"neverPress":[],"retries":0}""";
    private static string Suite(string environments, string tests = Tests, string more = "") => $$"""{"name":"Both",{{more}}"environments":{{{environments}}},{{tests}}}""";
    private static string Message(string json) => Assert.Throws<TestSuiteFormatException>(() => TestSuite.Parse(json)).Message;

    private sealed class Lab : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public ProgramSlot Slot => P.Slot(1);
        public Lab(bool isolated = false)
        {
            P = new Processor(Dir, 1) { Isolated = isolated };
            P.AddLoader(new SimplLoader());
        }
        public void Load() { var f = Path.Combine(Dir, "ports.smw"); File.WriteAllText(f, ExpectPortRxTests.Program); P.LoadProgram(1, f); }
        public SuiteResult Run(TestSuite s) => TestSuiteRunner.RunAsync(s, Slot).GetAwaiter().GetResult();
        public void Dispose() { P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static (int Code, string Text) Cli(params string[] args) { var o = new StringWriter(); var code = TestCommand.Run(args, o); return (code, o.ToString()); }

    // ------------------------------------------------------------------ the file

    [Test]
    public static void A_file_is_live_until_someone_asks_for_sim()
    {
        var s = TestSuite.Parse(Suite(Sim + "," + """ "live":{"requireIdleMinutes":30,"limits":{"Volume":"40%"},"neverPress":["*Evacuate*"],"retries":2}"""));
        Assert.True(s.Environment == "live" && s.Live is { RequireIdleMinutes: 30, Retries: 2, Limits.Count: 1, NeverPress.Count: 1 }, "code that knows nothing of environments keeps every rule of the live block");
        var sim = s.In("sim");
        Assert.True(sim.Environment == "sim" && sim.Live == null && sim.Environments!.Sim!.Clock!.Speed == 10 && sim.Tests.Count == 1, "sim has no live rules");
        Assert.True(sim.In("live").Live != null && s.WithoutLive().Environment == "sim" && s.Only(new TestSelection("t")).Environment == "live", "and back; copies keep the place");
        Assert.True(sim.Only(new TestSelection("nothing")) is { Environment: "sim", Live: null, Environments: not null }, "a filtered copy too");
        Assert.True(TestSuite.Parse(Suite(Sim)) is { Environment: "sim", Live: null } only && Assert.Throws<TestSuiteFormatException>(() => only.In("live")).Message.Contains("no \"live\""), "only sim");

        var old = TestSuite.Parse($$"""{ {{Live}},{{Tests}} }""");
        Assert.True(old is { Environment: null, Environments: null, Live: not null } && old.In("live") == old && old.WithoutLive().Live == null, "a live block by itself is as before");
        Assert.Throws<TestSuiteFormatException>(() => old.In("sim"));
    }

    [Test]
    public static void Mistakes_in_the_block_are_named()
    {
        foreach (var (block, says) in new[]
        {
            ("", "is an object with"), (""" "simm":{}""", "Unknown environment \"simm\""), (""" "sim":[]""", "is an object with"), (""" "live":{"limit":{}}""", "Unknown property \"limit\""),
            (""" "live":{"neverPress":["*Evacuate*"]},"live":{}""", "\"live\" twice"),
            (""" "sim":{"program":{"file":"x"}}""", "Unknown property \"program\""), (""" "sim":{"clock":{"speed":100000}}""", "the speed must be"),
            (""" "sim":{"simulators":[{"name":"A","kind":"tcp"},{"name":"a","kind":"tcp"}]}""", "there twice"), (""" "sim":{"simulators":[{"nam":"A"}]}""", "\"nam\" isn't something"),
            (""" "sim":{"redirects":[{"from":"10.0.0.5:23","to":"192.168.1.9:23"}]}""", "goes to a simulator"),
            (""" "sim":{"redirects":[{"from":"10.0.0.5:23","to":"sim:Gone"}]}""", "\"Gone\", which isn't in"),
            (""" "sim":{"simulators":[{"name":"A","com":"COM-01"}],"redirects":[{"from":"10.0.0.5:23","to":"sim:A"}]}""", "answers a COM port"),
            (""" "sim":{"faults":[{"simulator":"Gone","kind":"offline"}]}""", "\"Gone\", which isn't in"),
        })
            Assert.True(Message(Suite(block)) is var m && m.Contains(says), $"{block}: {m}");
        Assert.True(Message(Suite(Sim, more: Live + ",")).Contains("both \"live\" and \"environments\""), "two live blocks leave no doubt which one counts");
    }

    // ------------------------------------------------------------------ never in a room

    [Test]
    public static void Sim_settings_are_refused_in_any_processor_that_reaches_devices()
    {
        using var room = new Lab();
        room.Load();
        var sim = TestSuite.Parse(Suite(Sim + "," + Live)).In("sim");
        var r = room.Run(sim);
        Assert.True(r.Outcome == "ERROR" && r.Tests.Count == 0 && r.Error!.Contains("never used in a room") && r.Error.Contains("Nothing was run"), "the runner refuses: " + r.Error);
        Assert.Throws<InvalidOperationException>(() => SuiteEnvironments.SetUp(room.P, 1, sim.Environments!.Sim!));
        Assert.True(room.Slot.Io.Simulators.All.Count == 0 && room.Slot.Clock.IsPlain && room.Slot.State == SlotState.Running && !Directory.Exists(Path.Combine(room.Dir, "rigs")), "and nothing in the slot changed");

        Assert.True(Assert.Throws<ArgumentException>(() => new RoomCheckStore(room.Dir).Add(1, new RoomCheck { Name = "x", Suite = Suite(Sim) })).Message.Contains("never used in a room"), "not saved as a room check");
    }

    [Test]
    public static void Live_from_the_block_keeps_every_rule()
    {
        using var room = new Lab();
        room.Load();
        SuiteResult Run(string live, string steps) => room.Run(TestSuite.Parse(Suite(Sim + $",\"live\":{live}", $$""" "tests":[{"name":"t","steps":[{{steps}}]}]""")));
        var idle = Run("""{"requireIdleMinutes":30}""", """{"wait":1}""");
        Assert.True(idle.Outcome == "ABORTED" && idle.Live && idle.Environment == "live" && idle.Aborted!.Contains("isn't idle"), "it waits for an empty room: " + TestReports.Text(idle));
        var never = Run("""{"neverPress":["tx"],"retries":0}""", """{"set":"tx","value":"PWR ON\r"}""");
        Assert.True(never.Tests.Single().Failure?.Message.Contains("neverPress") == true, "neverPress: " + TestReports.Text(never));
        foreach (var step in new[] { """{"advanceClock":1000}""", """{"injectFault":"Projector","kind":"offline"}""", """{"sendPortRx":"COM-01","text":"x"}""", """{"restart":true}""" })
            Assert.True(Run("{}", step).Tests.Single().Failure?.Message.Contains("isn't allowed in a live suite") == true, "refused: " + step);
        Assert.True(room.Slot.Io.Simulators.All.Count == 0 && room.Slot.Clock.IsPlain, "no simulator and no fast clock came along");

        var simulator = SimProfiles.Create("projector")!;
        simulator.Com = "COM-01";
        room.Slot.Io.Simulators.Add(simulator);
        var real = room.Run(TestSuite.Parse(Suite(Sim + "," + Live)));
        Assert.True(real.Outcome == "FAILED" && real.Tests[0].Failure!.Message.Contains("only a real device"), "\"real\" counts live: " + TestReports.Text(real));
    }

    [Test]
    public static void Sim_runs_against_its_simulators_and_nothing_else()
    {
        using var own = new Lab(isolated: true);
        var suite = TestSuite.Parse(Suite(Sim + "," + Live)).In("sim");
        SuiteEnvironments.SetUp(own.P, 1, suite.Environments!.Sim!);
        own.Load();
        Assert.True(own.Slot.Clock.Scale == 10, "the fast clock is on when the program starts");
        var r = own.Run(suite);
        Assert.True(r.Passed && r.Environment == "sim" && !r.Live, TestReports.Text(r));
        Assert.True(r.Tests[0].Notes.Any(n => n.Contains("only checked live") && n.Contains("simulator")), "it says that \"real\" wasn't looked at: " + string.Join("/", r.Tests[0].Notes));
        Assert.True(TestReports.Text(r).Contains("with simulators") && XDocument.Parse(TestReports.JUnit(r)).Descendants("property").Any(p => (string?)p.Attribute("name") == "environment" && (string?)p.Attribute("value") == "sim"), "the reports say where");
        Assert.True(EvidenceReport.Of(r, own.Slot, "me").Reason.Contains("nothing about the room's equipment"), "also the one a person signs");
    }

    [Test]
    public static void Fixed_ports_and_direct_connections_go_to_the_simulator()
    {
        var taken = new TcpListener(IPAddress.Loopback, 0); taken.Start(); // another simulator, or the room's own
        try
        {
            var port = ((IPEndPoint)taken.LocalEndpoint).Port;
            using var own = new Lab(isolated: true);
            var suite = TestSuite.Parse(Suite($$""" "sim":{"simulators":[{"name":"Lamp","kind":"tcp","port":{{port}}}],"redirects":[{"from":"10.0.0.5:23","to":"sim:lamp"}],"faults":[{"simulator":"Lamp","kind":"delay","delayMs":5}]}"""));
            for (var i = 0; i < 2; i++) SuiteEnvironments.SetUp(own.P, 1, suite.Environments!.Sim!);
            var lamp = own.Slot.Io.Simulators.All.Single();
            Assert.True(lamp.Error == null && lamp.ListenPort != port && lamp.Faults.Active.Count == 1, "on a port of its own: " + lamp.Error);
            foreach (var (host, p) in new[] { ("10.0.0.5", 23), ("127.0.0.1", port), ("localhost", port) }) Assert.Equal(lamp.ListenPort, own.Slot.Io.Redirects.Resolve(host, p).Port, host);
            Assert.Equal(1, own.Slot.Io.Redirects.Resolve("10.0.0.6", 23).Port, "an address without a simulator goes nowhere");
            Assert.True(suite.Environments!.Sim!.Simulators!.Single().Port == port, "the suite itself isn't changed");
        }
        finally { taken.Stop(); }
    }

    [Test]
    public static void A_throwaway_processor_uses_the_suites_simulators()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        using var bench = new ThrowawayBench(p.Slot(1), VersionBisectTests.Quick(data));
        var suite = TestSuite.Parse(Suite(Sim + "," + Live));
        var t = bench.LoadAsync([("ports.smw", Encoding.UTF8.GetBytes(ExpectPortRxTests.Program))], suite: suite).GetAwaiter().GetResult();
        try
        {
            var r = t.RunSuiteAsync(suite, TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            Assert.True(r.Passed && r.Environment == "sim", TestReports.Text(r));
        }
        finally { t.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        Assert.True(p.Slot(1).Io.Simulators.All.Count == 0, "the slot has none");
    }

    // ------------------------------------------------------------------ the validator

    [Test]
    public static void The_validator_says_where_a_file_cant_run_and_why()
    {
        static EnvironmentCheck Of(SuiteValidation v, string name) => v.Environments!.Single(e => e.Name == name);
        static string Why(EnvironmentCheck e) => string.Join(" ", e.Why.Select(w => $"{w.Where} {w.Step}: {w.Message}"));

        var both = TestSuiteValidator.ValidateFile(TestSuite.Load(Example), null);
        Assert.True(both.Valid && both.Environments!.All(e => e.CanRun), "the example runs in both: " + JsonSerializer.Serialize(both));
        Assert.True(TestSuiteValidator.ValidateFile(TestSuite.Parse("{" + Tests + "}"), null).Environments == null, "nothing new for an ordinary suite");

        var v = TestSuiteValidator.ValidateFile(TestSuite.Parse(Suite(Sim + "," + Live, """
            "setup":[{"restart":true}],"tests":[{"name":"t","steps":[{"injectFault":"Lamp","kind":"offline"},{"clearFaults":"all"},{"replay":"baseline"},{"restoreState":"idle"}]},
            {"name":"ok","steps":[{"snapshotState":"x"},{"restoreState":"x"},{"injectFault":"sim:projector","kind":"offline"}]}]
            """)), null);
        Assert.True(v.Valid && !Of(v, "sim").CanRun && !Of(v, "live").CanRun, "nothing wrong with the file itself: " + JsonSerializer.Serialize(v));
        Assert.True(Of(v, "sim").Why.Count == 3 && Why(Of(v, "sim")) is var sim && sim.Contains("no simulator \"Lamp\"") && sim.Contains("\"baseline\"") && sim.Contains("\"idle\""), "sim: " + Why(Of(v, "sim")));
        Assert.True(Why(Of(v, "live")) is var live && live.Contains("setup 1: \"restart\" isn't allowed") && live.Contains("test \"t\" 1: \"injectFault\""), "live: " + live);

        var one = TestSuiteValidator.ValidateFile(TestSuite.Parse(Suite(Sim)), null);
        Assert.True(Of(one, "sim").CanRun && !Of(one, "live").CanRun && Why(Of(one, "live")).Contains("no \"live\""), "only one of them");
        var wrong = TestSuiteValidator.ValidateFile(TestSuite.Parse(Suite(Sim + "," + Live, """ "tests":[{"name":"t","steps":[{"prress":"x"}]}]""")), null);
        Assert.True(!wrong.Valid && wrong.Problems.Count == 1 && wrong.Environments!.All(e => !e.CanRun && e.Why.Count == 0), "a mistake anywhere is said once");
    }

    // ------------------------------------------------------------------ the command line

    [Test]
    public static void The_command_line_takes_sim_unless_told()
    {
        var ok = Cli(Example);
        Assert.True(ok.Code == 0 && ok.Text.Contains("1 simulator: Projector") && ok.Text.Contains("10 times as fast") && ok.Text.Contains("with simulators") && !ok.Text.Contains("Note:"), "the example passes:\n" + ok.Text);
        var live = Cli(Example, "--env", "live");
        Assert.True(live.Code == 3 && !live.Text.Contains("simulator") && live.Text.Contains("isn't idle"), "live has its own rules, and no simulator:\n" + live.Text);

        var dir = Paths.TempData();
        try
        {
            string File_(string name, string text) { var f = Path.Combine(dir, name); File.WriteAllText(f, text); return f; }
            var program = File_("ports.smw", ExpectPortRxTests.Program);
            var onlyLive = File_("live.openvp-test.json", Suite(Live));
            Assert.True(Cli(onlyLive, "--program", program) is { Code: 2 } no && no.Text.Contains("only for a real room") && !no.Text.Contains("Loading"), "never live by itself");
            var onlySim = File_("sim.openvp-test.json", Suite(Sim));
            Assert.True(Cli(onlySim, "--program", program) is { Code: 0 } yes && yes.Text.Contains("Note: this suite can't run live"), "only sim passes, with a note");
            Assert.True(Cli(onlySim, "--program", program, "--env", "live").Code == 2, "it has no live");
            var plain = File_("plain.openvp-test.json", "{" + Tests + "}");
            Assert.True(Cli(plain, "--program", program, "--env", "sim").Code == 2 && Cli(Example, "--env", "room").Code == 2, "nothing to choose from; no such place");

            // A kept data folder gets back what was in it: OpenVP may use it for a room.
            var data = Path.Combine(dir, "data");
            using (var p = new Processor(data, 1)) p.Slot(1).Io.Simulators.Add(new SimDef { Name = "Mine", Kind = "tcp" });
            Assert.Equal(0, Cli(onlySim, "--program", program, "--data", data).Code, "in a kept folder");
            using (var p = new Processor(data, 1)) Assert.True(p.Slot(1).Io.Simulators.All.Single().Def.Name == "Mine" && p.Slot(1).Io.Redirects.List.Count == 0, "the suite's simulators are gone from it");

            // A rig stands in for the suite's own simulators, also cut off from the devices; never live.
            var rig = File_("rig.json", """{"openvpRig":1,"name":"Dead","simulators":[]}""");
            Assert.True(Cli(onlySim, "--program", program, "--rig", rig) is { Code: 1 } dead && !dead.Text.Contains("1 simulator"), "the rig's simulators count");
            Assert.True(Cli(Example, "--env", "live", "--rig", rig) is { Code: 2 } mixed && mixed.Text.Contains("Leave out --rig"), "a rig isn't for live");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ------------------------------------------------------------------ MCP

    [Test]
    public static void Mcp_runs_live_only_and_checks_for_both()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } });
        var client = McpClient.CreateAsync(transport).GetAwaiter().GetResult();
        try
        {
            (bool Error, string Text) Call(string tool, string suite)
            {
                var r = client.CallToolAsync(tool, new Dictionary<string, object?> { ["slot"] = 1, ["suite"] = suite }).GetAwaiter().GetResult();
                return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
            }
            const string steps = """ "tests":[{"name":"t","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true}]}]""";
            var refused = Call("run_test_suite", Suite(Sim, steps));
            Assert.True(refused.Error && refused.Text.Contains("never used in a room"), "sim is refused: " + refused.Text);
            var ran = Call("run_test_suite", Suite(Sim + "," + Live, steps));
            Assert.True(!ran.Error && JsonDocument.Parse(ran.Text).RootElement.GetProperty("result") is var r && r.GetProperty("live").GetBoolean() && r.GetProperty("environment").GetString() == "live" && r.GetProperty("passed").GetBoolean(), "live: " + ran.Text);
            Assert.True(s.Get("/api/slots/1/simulators").Text is var sims && !sims.Contains("\"Projector\""), "no simulator was added: " + sims);

            var valid = JsonDocument.Parse(Call("validate_test_suite", Suite(Sim + "," + Live, """ "setup":[{"restart":true}],""" + steps)).Text).RootElement;
            var env = valid.GetProperty("environments");
            Assert.True(valid.GetProperty("valid").GetBoolean() && env[0].GetProperty("canRun").GetBoolean() && !env[1].GetProperty("canRun").GetBoolean() && env[1].GetProperty("why")[0].GetString()!.Contains("restart"), "says where and why: " + valid);
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
