using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Quiet checks that really only look, the one made for a room, and quiet and full apart in the health.</summary>
public static class QuietCheckTests
{
    private const string Press = """{"tests":[{"name":"t","steps":[{"press":"toggle_press","holdMs":1,"settleMs":1}]}]}""";
    private const string Look = """{"tests":[{"name":"off","steps":[{"expect":"toggle_press","value":false}]}]}""";

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly Processor P;
        public readonly RoomCheckService S;
        public IReadOnlyList<string>? Faults;
        public Rig()
        {
            P = new Processor(Dir, 1);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            var smw = Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw");
            var prog = Path.Combine(Dir, "prog");
            Directory.CreateDirectory(prog);
            foreach (var f in ProgramSource.Companions(smw)) File.Copy(f.Source, Path.Combine(prog, f.Name));
            P.LoadProgram(1, Path.Combine(prog, "SampleProgram.smw"));
            S = new RoomCheckService(P) { DeviceFaults = _ => Faults };
        }
        public ProgramSlot Slot => P.Slot(1);
        public JoinDevice Panel => Slot.FindDevice(3)!;
        public RoomCheck Add(string name, string suite, string depth = "") => S.Store.Add(1, new RoomCheck { Name = name, Suite = suite, Depth = depth }).Check;
        public RoomCheckRun Run(RoomCheck c) => S.RunAsync(new RoomCheckRequest(1, c.Id)).GetAwaiter().GetResult();
        public void Dispose() { S.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static string Statuses(RoomCheckRun r) => string.Join(",", r.Tests.Select(t => t.Status));

    [Test]
    public static void Quiet_is_refused_for_every_step_that_does_something()
    {
        var store = new RoomCheckStore(Paths.TempData());
        string? Refused(string suite)
        {
            try { store.Delete(1, store.Add(1, new RoomCheck { Name = "q", Suite = suite, Depth = "quiet" }).Check.Id); return null; }
            catch (ArgumentException e) { return e.Message; }
        }
        string Steps(string step) => $$"""{"tests":[{"name":"t","steps":[{"wait":1},{{step}}]}]}""";
        foreach (var act in new[] { """{"press":"a"}""", """{"set":"a","value":1}""", """{"restart":true}""", """{"replay":"r"}""", """{"sendPortRx":"COM-01","text":"x"}""", """{"clearFaults":"all"}""",
            """{"setClock":"reset"}""", """{"advanceClock":5}""", """{"snapshotState":"s"}""", """{"restoreState":"s"}""", """{"pressPanel":"a"}""", """{"setPanel":"a","value":1}""", """{"screenshot":"c"}""", """{"injectFault":"p","kind":"offline"}""" })
            Assert.True(Refused(Steps(act))?.Contains("may only look") == true, act + ": " + Refused(Steps(act)));
        foreach (var look in new[] { """{"expect":"a","value":1}""", """{"capture":"a","as":"b"}""", """{"expectLog":"x"}""", """{"expectNoExceptions":true}""", """{"expectPortRx":"COM-01","text":"x"}""", """{"expectPortTx":"COM-01","text":"x"}""",
            """{"expectPanel":"a","on":true}""", """{"expectPanelPage":"a"}""", """{"expectHealthy":"faults"}""" })
            Assert.True(Refused(Steps(look)) == null, look + ": " + Refused(Steps(look)));
        Assert.True(Refused("""{"tests":[{"name":"t","steps":[{"wait":1}]}],"teardown":[{"press":"a"}]}""") != null && Refused("""{"setup":[{"press":"a"}],"tests":[{"name":"t","steps":[{"wait":1}]}]}""") != null, "setup and teardown count");
        Assert.True(Refused("""{"tests":[{"name":"t","steps":[{"repeat":2,"steps":[{"press":"a"}]}]}]}""") != null, "and steps in a block");

        TestStepRegistry.Default.Register(new TestStepKind { Name = "quietTestPlugin", Run = _ => Task.CompletedTask });
        try { Assert.True(Refused(Steps("""{"quietTestPlugin":true}""")) != null, "a kind that doesn't say it only looks"); }
        finally { TestStepRegistry.Default.Remove("quietTestPlugin"); }

        var c = store.Add(1, new RoomCheck { Name = "by steps", Suite = Look }).Check;
        Assert.Equal("quiet", c.Depth, "without a depth: by its steps");
        Assert.True(Assert.Throws<ArgumentException>(() => store.Update(1, c.Id, x => x with { Suite = Press })).Message.Contains("may only look"), "a quiet check can't become one that presses");
        Assert.Equal("full", store.Update(1, c.Id, x => x with { Suite = Press, Depth = "full" })!.Check.Depth, "unless it is called full");
    }

    [Test]
    public static void An_old_check_called_quiet_that_presses_is_a_full_one()
    {
        using var r = new Rig();
        var c = r.Add("Old", Press, "full");
        var file = Path.Combine(DataLayout.SlotFolder(r.Dir, 1), "checks", c.Id + ".json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"full\"", "\"quiet\""));
        Assert.True(File.ReadAllText(file).Contains("\"quiet\""), "the file says quiet");
        Assert.Equal("full", new RoomCheckStore(r.Dir).Get(1, c.Id)!.Depth, "OpenVP doesn't");
        Assert.Equal("full", r.Run(c).Depth, "nor does its result");
    }

    [Test]
    public static void The_quiet_check_made_for_a_room_presses_nothing_and_finds_what_is_wrong()
    {
        using var r = new Rig();
        r.Panel.AttachConnection();
        var made = QuietCheck.For(r.Slot);
        Assert.True(made.Panels.SequenceEqual(["03"]) && !made.LeftOut.Contains("03") && made.Watched == 0, "the panel that is online: " + JsonSerializer.Serialize(made));
        var c = r.Add("Night", made.Suite.Replace("30000", "50").Replace("10000", "50"), "quiet");
        var inputs = r.Panel.InputsReceived;

        var g = r.Run(c);
        Assert.True(g.Status == RoomHealth.Green && Statuses(g) == "PASS,PASS,SKIPPED,SKIPPED", g.Reason + " " + Statuses(g));
        Assert.True(g.Tests[2].Message!.Contains("No device is watched") && g.Tests[3].Message!.Contains("read for faults"), "and says what nobody can tell: " + g.Tests[2].Message);

        r.Faults = [];
        r.Slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Display", Kind = "tcp", Target = "10.9.8.7:23" });
        g = r.Run(c);
        Assert.True(g.Status == RoomHealth.Green && Statuses(g) == "PASS,PASS,SKIPPED,PASS" && g.Tests[2].Message!.Contains("whether Display is answering"), "a device nobody talked to isn't a pass: " + g.Tests[2].Message);

        r.Faults = ["Projector: Filter clogged. Clean the filter."];
        g = r.Run(c);
        Assert.True(g.Status == RoomHealth.Red && g.Reason.Contains("“No device reports a fault”: Projector: Filter clogged."), "a fault: " + g.Reason);
        r.Faults = [];
        r.Panel.DetachConnection();
        g = r.Run(c);
        Assert.True(g.Status == RoomHealth.Red && g.Reason.Contains("The panel at IP ID 03 is offline."), "a panel: " + g.Reason);

        r.Slot.Stop();
        g = r.Run(c);
        Assert.True(g.Status == RoomHealth.Red && g.Reason == "The program isn't running." && Statuses(g) == "FAIL,SKIPPED,SKIPPED,SKIPPED", "the program: " + g.Reason);
        Assert.True(r.Run(r.Add("Other", Look)).Status == RoomHealth.Amber, "a check that doesn't look at the program can't be done");
        Assert.True(Assert.Throws<ArgumentException>(() => QuietCheck.For(r.Slot)).Message.Contains("Start the program"), "nor can one be made");
        Assert.True(r.Panel.InputsReceived == inputs && r.Slot.Touches.Last == null, "nothing was pressed");
    }

    [Test]
    public static void Quiet_and_full_are_told_apart_in_the_health()
    {
        using var r = new Rig();
        Assert.True(r.S.Health(1) is { Quiet: null, Full: null, Status: RoomHealth.Amber }, "neither");
        var q = r.Add("Look", Look); var f = r.Add("Press", Press);
        r.Run(q);
        var h = r.S.Health(1);
        Assert.True(h is { Status: RoomHealth.Amber, Quiet.Status: RoomHealth.Green, Full.Status: RoomHealth.Amber } && h.Full!.Reason.Contains("never run"), h.ToString());
        r.S.Store.Update(1, f.Id, x => x with { Enabled = false });
        Assert.True(r.S.Health(1) is { Status: RoomHealth.Green, Full: null }, "one that is off doesn't count");
    }

    // ------------------------------------------------------------------ through the server

    [Test]
    public static void Rest_and_mcp_make_offer_and_guard_quiet_checks()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        JsonElement Room() => s.Get("/api/slots/1/checks").Json.GetProperty("health");
        var offer = Room().GetProperty("offers");
        Assert.True(offer.GetArrayLength() == 1 && offer[0].GetProperty("depth").GetString() == "quiet" && offer[0].GetProperty("checkId").ValueKind == JsonValueKind.Null, "a quiet check every night: " + offer);
        var q = s.Get("/api/slots/1/checks/quiet-suite");
        Assert.True(q.Status == 200 && q.Json.GetProperty("suite").GetString()!.Contains("expectHealthy"), q.Text);
        Assert.Equal(0, s.Get("/api/slots/1/checks").Json.GetProperty("checks").GetArrayLength(), "asking saves nothing");

        var no = s.Post("/api/slots/1/checks", new { name = "x", depth = "quiet", suite = Press });
        Assert.True(no.Status == 400 && no.Text.Contains("may only look"), "refused: " + no.Text);
        Assert.Equal(400, s.Post("/api/slots/1/checks", new { name = "x", depth = "full" }).Status, "a full one needs a suite");
        var saved = s.Post("/api/slots/1/checks", new { name = "Night", depth = "quiet" });
        Assert.True(saved.Status == 200 && saved.Json.GetProperty("warnings").GetArrayLength() == 0 && !saved.Json.GetProperty("check").GetProperty("presses").GetBoolean(), "made: " + saved.Text);
        var id = saved.Json.GetProperty("check").GetProperty("id").GetString()!;
        var full = s.Post("/api/slots/1/checks", new { name = "Week", suite = Press }).Json.GetProperty("check");
        Assert.Equal("full", full.GetProperty("depth").GetString(), "by its steps");
        offer = Room().GetProperty("offers");
        Assert.True(offer.GetArrayLength() == 2 && offer[0].GetProperty("checkId").GetString() == id && offer[1].GetProperty("staleAfterHours").GetInt32() == 192 && offer[1].GetProperty("warning").GetString()!.Contains("live"), "now both, the full one weekly: " + offer);

        // What the page does with an offer.
        foreach (var o in offer.EnumerateArray())
        {
            var sc = o.GetProperty("schedule");
            Assert.Equal(200, s.Post("/api/schedules", new { name = o.GetProperty("name").GetString(), enabled = true, mode = sc.GetProperty("mode").GetString(), time = sc.GetProperty("time").GetString(), days = sc.GetProperty("days"),
                action = new { type = "runSuite", slot = 1, checkId = o.GetProperty("checkId").GetString() } }).Status, "scheduled");
        }
        Assert.Equal(0, Room().GetProperty("offers").GetArrayLength(), "nothing left to offer");

        s.Post($"/api/slots/1/checks/{id}/run");
        Assert.Eventually(() => !Room().GetProperty("busy").GetBoolean(), "done", 20000);
        Assert.True(!s.Get("/api/activity").Text.Contains("is the known-good version"), "with a full check in the room, one that only looks doesn't mark the program known-good");
        Assert.True(Room().GetProperty("quiet").GetProperty("status").GetString() == "green" && Room().GetProperty("full").GetProperty("status").GetString() == "amber", "apart: " + Room());

        using var ro = new SecClient(s, s.Post("/api/tokens", new { name = "ro", scope = "read-only" }).Json.GetProperty("token").GetString()!);
        Assert.True(ro.Get("/api/slots/1/checks/quiet-suite").Status == 200 && ro.Post("/api/slots/1/checks", new { name = "n", depth = "quiet" }).Status == 403, "a viewer may look, not save");
        var one = s.Post("/api/tokens", new { name = "one", scope = "programmer", slots = new[] { 2 } }).Json.GetProperty("token").GetString()!;
        using (var o = new SecClient(s, one)) Assert.Equal(403, o.Get("/api/slots/1/checks/quiet-suite").Status, "another slot's room stays hidden");

        using var mcp = new Mcp(s, s.Key);
        var made = mcp.Call("save_room_check", new() { ["slot"] = 2, ["depth"] = "quiet" });
        Assert.True(!made.Error && made.Text.Contains("Quiet check"), "over MCP: " + made.Text);
        var refused = mcp.Call("save_room_check", new() { ["slot"] = 2, ["name"] = "p", ["depth"] = "quiet", ["suite"] = Press });
        Assert.True(refused.Error && refused.Text.Contains("may only look"), refused.Text);
    }

    internal sealed class Mcp(OpsTestServer s, string bearer) : IDisposable
    {
        private readonly McpClient _c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
        })).GetAwaiter().GetResult();
        public (bool Error, string Text) Call(string tool, Dictionary<string, object?> args)
        {
            var r = _c.CallToolAsync(tool, args).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        public void Dispose() { try { _c.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }
}
