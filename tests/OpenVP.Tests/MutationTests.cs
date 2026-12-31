using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;
using OpenVP.Lpz;
using OpenVP.Server;
using OpenVP.Simpl;
using static OpenVP.Tests.LpzTests;

namespace OpenVP.Tests;

/// <summary>Scoring a test suite with small changes in a SIMPL Windows program: making the changes, whole runs, and REST, MCP and the command line.</summary>
public static class MutationTests
{
    private static readonly SimplMutator Mutator = new();

    /// <summary>Loads files into a slot of a processor of their own and gives the program to <paramref name="use"/>.</summary>
    private static T With<T>(IReadOnlyList<(string Name, byte[] Data)> files, Func<ProgramSlot, T> use)
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        ServerThrowaway.Options(data).AddLoaders(p);
        var dir = Directory.CreateDirectory(Path.Combine(data, "now")).FullName;
        foreach (var (n, d) in files) File.WriteAllBytes(Path.Combine(dir, n), d);
        p.LoadProgram(1, Path.Combine(dir, files[0].Name));
        Assert.Equal(SlotState.Running, p.Slot(1).State, "running: " + p.Slot(1).LastError);
        return use(p.Slot(1));
    }

    private static IReadOnlyList<Mutation> Find(IReadOnlyList<(string, byte[])> files) => With(files, s => Mutator.Find(s.Runtime!));

    private static bool High(ProgramSlot s, string signal) => s.Runtime!.GetSignals().First(x => x.Name == signal).Value is true;

    // ------------------------------------------------------------------ making the changes

    [Test]
    public static void Every_change_of_a_source_program_changes_only_that()
    {
        var text = VersionBisectTests.Smw(1, false).Replace("[\nObjTp=Sg\nH=1\n", "[\nObjTp=Sm\nH=45\nSmC=0\nNm=Delay\nmI=1\nI1=20\nmO=1\nO1=28\nmP=1\nP1=1.5s\n]\n[\nObjTp=Sg\nH=28\nNm=late\n]\n[\nObjTp=Sg\nH=1\n")
            .Replace("\r\n", "\n").Replace("\n", "\r\n");
        var files = VersionBisectTests.Files(text);
        var all = Find(files);
        Assert.True(all.Any(m => m.Kind == Mutation.Gate && m.Symbol == "AND" && m.Place == "S43" && m.Signals.Contains("both_pressed")), "the gate: " + string.Join("\n", all));
        Assert.True(all.Single(m => m.Kind == Mutation.Delay).Change == "time 1 is 3s instead of 1.5s", "the delay: " + all.Single(m => m.Kind == Mutation.Delay).Change);
        Assert.True(all.Any(m => m.Kind == Mutation.Wire && m.Signals.Single() == "toggle_fb" && m.Symbol.StartsWith("XPanel", StringComparison.Ordinal)), "a lamp's wire to the panel");
        Assert.True(!all.Any(m => m.Kind == Mutation.Wire && m.Signals.Single() == "volume_level"), "an analog without a declared type isn't taken off");
        Assert.Equal(all.Count, all.Distinct().Count(), "each once");

        var lines = text.Split('\n');
        foreach (var m in all)
        {
            var after = Encoding.Latin1.GetString(Mutator.Apply(files, m)[0].Data);
            var other = after.Split('\n');
            Assert.True(other.Length == lines.Length, $"no lines added: {m}");
            var changed = Enumerable.Range(0, lines.Length).Where(i => lines[i] != other[i]).ToList();
            Assert.True(changed.Count == 1 && other.All(l => l.Length == 0 || l.EndsWith('\r') || l == other[^1]), $"one line, same line ends: {m}: {string.Join(" / ", changed.Select(i => other[i]))}");
        }
        Assert.Equal(text, Encoding.Latin1.GetString(files[0].Item2), "the files given are left alone");

        // They really do it.
        bool Both(IReadOnlyList<(string, byte[])> f) => With(f, s => { s.ForceSignal("both_a", true); Thread.Sleep(100); return High(s, "both_pressed"); });
        Assert.True(!Both(files) && Both(Mutator.Apply(files, all.First(m => m.Kind == Mutation.Gate))), "one input is enough for an OR");
        Assert.True(Both(Mutator.Apply(files, all.First(m => m.Kind == Mutation.Invert && m.Symbol == "AND"))), "a NAND is high");
        Assert.True(Both(Mutator.Apply(files, all.First(m => m.Kind == Mutation.Wire && m.Place == "S43" && m.Signals.Single() == "both_b"))), "an input without a wire doesn't hold an AND back");
    }

    /// <summary>The program SIMPL Windows itself wrote, with a symbol of nearly every kind.</summary>
    [Test]
    public static void Changes_in_a_file_from_simpl_windows()
    {
        List<(string, byte[])> files = [("Logic.smw", File.ReadAllBytes(Path.Combine(Paths.RepoRoot, "tests", "OpenVP.Tests", "logic-test", "OpenVP_Logic_Test.smw")))];
        var lines = Encoding.Latin1.GetString(files[0].Item2).Split('\n');
        var all = Find(files);
        foreach (var k in new[] { Mutation.Gate, Mutation.Invert, Mutation.Wire, Mutation.Delay, Mutation.Preset }) Assert.True(all.Count(m => m.Kind == k) > 2, $"{k}: {all.Count(m => m.Kind == k)}");
        foreach (var m in all)
        {
            var other = Encoding.Latin1.GetString(Mutator.Apply(files, m)[0].Data).Split('\n');
            var changed = lines.Zip(other).Where(x => x.First != x.Second).ToList();
            Assert.True(other.Length == lines.Length && changed.Count == (m.Kind is Mutation.Gate or Mutation.Invert ? 2 : 1), $"its name and code, or one line: {m}: {string.Join(" / ", changed)}");
        }
        foreach (var m in MutationTesting.Pick(all, 10, 1)) With(Mutator.Apply(files, m), s => s.Runtime!.GetSignals().Count);
    }

    [Test]
    public static void Numbers_and_texts()
    {
        foreach (var (raw, delay, want) in new[] { ("1.5s", true, "3s"), ("500ms", true, "1000ms"), ("50", true, "100"), ("0", true, null), ("50%", false, "25%"), ("5d", false, "6d"), ("1Fh", false, "Fh"), ("65535", false, "32767"), ("0.5s", false, "0.25s"), ("x", false, null) })
            Assert.Equal(want, SimplMutator.OtherNumber(raw, delay), raw);
        foreach (var (raw, want) in new[] { ("\"PWR1\"", "\"XWR1\""), ("\"\\x02\\r9\"", "\"\\x02\\r8\""), ("\"\\r\\n\"", null), ("\"X\"", "\"Y\""), ("\"\"", null) })
            Assert.Equal(want, SimplMutator.OtherText(raw), raw);
    }

    private static List<(string, byte[])> Synth() => [("synth.lpz", File.ReadAllBytes(LpzRuntimeTests.BuildProgram()))];

    private static BinProgram Logic(IReadOnlyList<(string Name, byte[] Data)> files, string lpz)
    {
        var f = Path.Combine(Paths.TempData(), "x.lpz");
        File.WriteAllBytes(f, files.Single(x => x.Name == lpz).Data);
        return LpzPackage.Open(f).Logic;
    }

    [Test]
    public static void Every_change_of_a_compiled_program_changes_only_that_record()
    {
        var files = Synth();
        var all = Find(files);
        Assert.True(all.Any(m => m.Kind == Mutation.Delay && m.Change == "time 1 is 0.1s instead of 0.05s"), "the delay, in seconds: " + string.Join("\n", all));
        Assert.True(!all.Any(m => m.Symbol.StartsWith("SIMPL+", StringComparison.Ordinal)), "a module that can't run isn't changed");
        static string Show(BinSymbol s) => $"{s.Type} {s.Path} {string.Join(",", s.Inputs)} > {string.Join(",", s.Outputs)} : {string.Join(",", s.Params)}";
        var before = Logic(files, "synth.lpz").Symbols.Select(Show).ToList();
        foreach (var m in all)
        {
            var after = Logic(Mutator.Apply(files, m), "synth.lpz").Symbols.Select(Show).ToList();
            Assert.True(before.Count == after.Count && before.Zip(after).Count(x => x.First != x.Second) == 1, $"one record: {m}");
        }

        bool Both(IReadOnlyList<(string, byte[])> f) => With(f, s => { s.ForceSignal("#19", true); Thread.Sleep(100); return High(s, "#21"); });
        Assert.True(!Both(files) && Both(Mutator.Apply(files, all.Single(m => m.Kind == Mutation.Gate))), "an OR");
        var nand = Mutator.Apply(files, all.First(m => m.Kind == Mutation.Invert));
        Assert.True(nand.Any(f => f.Name == "synth.primitives.json") && Both(nand), "a gate without a known compiled type is named beside the program");
    }

    [Test]
    public static void A_source_program_with_its_compiled_one_is_changed_where_it_runs()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Put(string name, byte[] content) { using var s = zip.CreateEntry(name).Open(); s.Write(content); }
            Put("boot.bt", Encoding.ASCII.GetBytes("[LG_BOOT_DATA]\r\nBinFileName=borrow.bin\r\nSMWFileName=borrow.smw\r\nRackType=CP4\r\n"));
            Put("borrow.bin", SimplBorrowTests.Bin());
        }
        List<(string, byte[])> files = [("borrow.smw", Encoding.Latin1.GetBytes(SimplBorrowTests.Smw)), ("borrow.lpz", ms.ToArray()), ("borrow.sig", SimplBorrowTests.Sig()), ("borrow.openvp.json", """{ "ipids": { "5": "03" } }"""u8.ToArray())];
        var all = Find(files);
        Assert.Equal(3, all.Count(m => m.Kind == Mutation.Invert), "the three NOTs inside the macro: " + string.Join("\n", all));
        Assert.True(!all.Any(m => m.Symbol.Contains("Other")), "a macro that doesn't run isn't changed");
        bool Fb(IReadOnlyList<(string, byte[])> f) => With(f, s => { Thread.Sleep(100); return High(s, "fb"); });
        Assert.True(Fb(files), "fb = NOT press");
        foreach (var m in all.Where(m => m.Kind == Mutation.Invert)) Assert.True(!Fb(Mutator.Apply(files, m)), $"the change is in what runs: {m}");
    }

    [Test]
    public static void The_same_seed_picks_the_same_changes_from_every_kind()
    {
        var all = Enumerable.Range(0, 500).Select(i => new Mutation(i < 480 ? Mutation.Wire : i < 495 ? Mutation.Gate : Mutation.Delay, "S" + i, "", "", [])).ToList();
        var a = MutationTesting.Pick(all, 30, 7);
        Assert.True(a.SequenceEqual(MutationTesting.Pick(all, 30, 7)) && !a.SequenceEqual(MutationTesting.Pick(all, 30, 8)), "by the seed");
        Assert.True(a.Count == 30 && a.Distinct().Count() == 30 && a.Count(m => m.Kind == Mutation.Delay) == 5 && a.Count(m => m.Kind == Mutation.Gate) >= 12, "rare kinds aren't drowned by wires");
        Assert.Equal(500, MutationTesting.Pick(all, 900, 1).Count, "all there are");
    }

    // ------------------------------------------------------------------ whole runs

    private const string Toggle = """{"name":"Toggle","tests":[{"name":"Toggle works","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true,"timeoutMs":300}]}]}""";

    [Test]
    public static void What_nobody_noticed_is_listed_and_the_slot_isnt_touched()
    {
        var data = Paths.TempData();
        using var p = new Processor(data, 1);
        using var t = new MutationTesting(p, VersionBisectTests.Quick(data), Mutator);
        var program = new SideProgram("Room", null, VersionBisectTests.Files(VersionBisectTests.Smw(1, false)));
        MutationRun Run(MutationRequest r) { t.Start(r); t.Jobs.WaitAsync(1, TimeSpan.FromSeconds(150)).GetAwaiter().GetResult(); return t.Jobs.Get(1)!; }

        Assert.Throws<ArgumentException>(() => t.Start(new MutationRequest(1, "x", program, TestSuite.Parse(Toggle)) { Max = 0 }));
        Assert.True(Assert.Throws<ArgumentException>(() => t.Start(new MutationRequest(1, "x", new SideProgram("s", null, [("Room.dll", [])]), TestSuite.Parse(Toggle)))).Message.Contains("SIMPL#"), "a SIMPL# program is refused");

        var before = VersionBisectTests.Leftovers(data);
        var run = Run(new MutationRequest(1, "Toggle", program, TestSuite.Parse(Toggle)) { Max = 300, Who = "me" });
        Assert.True(run.State == MutationRun.Done && run.Changes.Count == run.Possible && run.Changes.All(c => c.Result != null), "all were tried: " + run.Text());
        MutationOutcome Of(string kind, string signal, string place) => run.Changes.Single(c => c.Change.Kind == kind && c.Change.Place == place && c.Change.Signals.Contains(signal));
        Assert.True(Of(Mutation.Wire, "toggle_press", "S40") is { Result: MutationOutcome.Noticed, By: "Toggle works" }, "the toggle's wire is noticed");
        Assert.True(Of(Mutation.Wire, "toggle_fb", "S21") is { Result: MutationOutcome.Unnoticed, Reached: true }, "the lamp on the panel isn't looked at");
        Assert.True(Of(Mutation.Gate, "both_pressed", "S43") is { Result: MutationOutcome.Unnoticed, Reached: false }, "nothing gets to the gate");
        Assert.True(run.Score is > 0 and < 50 && run.Doubts.Count == 0 && run.Text().Contains("NOBODY NOTICED") && run.Text().Contains("both_pressed"), "the report: " + run.Text());
        Assert.True(p.Slot(1).Runtime == null && VersionBisectTests.Leftovers(data) <= before, "nothing in the slot or the temp folder");

        var red = Run(new MutationRequest(1, "Red", program, TestSuite.Parse(Toggle.Replace("true", "false"))));
        Assert.True(red is { State: MutationRun.None, Score: null } && red.Headline.Contains("doesn't pass on the unchanged program"), "a suite that fails can't be scored: " + red.Headline);

        t.Start(new MutationRequest(1, "Toggle", program, TestSuite.Parse(Toggle)));
        Assert.Eventually(() => t.Jobs.Get(1)!.Noticed + t.Jobs.Get(1)!.Unnoticed > 0, "it goes on", 30000);
        Assert.True(t.Jobs.Stop(1, "me"), "stopped");
        t.Jobs.WaitAsync(1, TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Assert.True(t.Jobs.Get(1) is { State: MutationRun.Stopped, Changes.Count: > 1 } s && s.Headline.StartsWith("Stopped by me. So far", StringComparison.Ordinal), "with what it has: " + t.Jobs.Get(1)!.Headline);
    }

    [Test]
    public static void From_the_command_line()
    {
        var dir = Paths.TempData();
        foreach (var (n, d) in VersionBisectTests.Files(VersionBisectTests.Smw(1, false))) File.WriteAllBytes(Path.Combine(dir, n), d);
        var suite = Path.Combine(dir, "t.openvp-test.json");
        File.WriteAllText(suite, Toggle.Replace("\"name\":\"Toggle\",\"tests\"", "\"name\":\"Toggle\",\"program\":\"SampleProgram.smw\",\"tests\""));
        (int Code, string Text) Go(params string[] args) { var o = new StringWriter(); var c = MutateCommand.Run(args, o); return (c, o.ToString()); }
        var report = Path.Combine(dir, "out", "missed.json");
        var r = Go(suite, "--max", "3", "--min-score", "100", "--report", report);
        Assert.True(r.Code == 1 && r.Text.Contains("NOBODY NOTICED"), "below the score: " + r.Text);
        Assert.Equal(3, JsonDocument.Parse(File.ReadAllText(report)).RootElement.GetProperty("changes").GetArrayLength(), "the report");
        Assert.Equal(2, Go(suite, "--max", "0").Code, "a number out of range");
        Assert.Equal(2, Go().Code, "no suite");
        var sharp = Go(suite, "--program", Paths.SampleDll);
        Assert.True(sharp.Code == 2 && sharp.Text.Contains("SIMPL#"), "a SIMPL# program: " + sharp.Text);
    }

    // ------------------------------------------------------------------ REST and MCP

    private const string Url = "/api/slots/1/mutation-test";

    [Test]
    public static void Over_rest_and_mcp_with_the_permissions()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1); s.LoadSample(2);
        var generation = s.P.Slot(1).Generation;
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var op = Token("operator"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(Url).Status, "signed out");
        Assert.Equal(403, limited.Get(Url).Status, "another slot can't be seen");
        Assert.Equal(200, viewer.Get(Url).Status, "a viewer may look");
        foreach (var c in new[] { viewer, op, limited }) { Assert.Equal(403, c.Post(Url).Status, "but not start"); Assert.Equal(403, c.Delete(Url).Status, "or stop"); }

        Assert.Equal(400, s.Post(Url).Status, "no suite");
        Assert.Equal(400, s.Post(Url, new { suite = Toggle, max = 9999 }).Status, "too many");
        Assert.Equal(404, s.Post(Url, new { suite = Toggle, version = "../x" }).Status, "an id is never a path");
        Assert.Equal(400, s.Post("/api/slots/3/mutation-test", new { suite = Toggle }).Status, "an empty slot");
        Assert.Equal(409, s.Delete(Url).Status, "nothing to stop");

        var check = s.Post("/api/slots/1/checks", new { name = "Toggle check", depth = "full", suite = Toggle });
        Assert.True(check.Status is 200 or 201, "a check: " + check.Text);
        var id = SideBySideTests.Str(s.Get("/api/slots/1/checks").Json.GetProperty("checks").EnumerateArray().Single(), "id");
        Assert.Equal(202, s.Post(Url, new { checkId = id, max = 4, seed = 3 }).Status, "started");
        Assert.Equal(409, s.Post(Url, new { checkId = id }).Status, "one at a time");
        Assert.Equal(409, s.Post("/api/slots/1/versions/side-by-side", new { a = "loaded", b = "loaded", suite = Toggle }).Status, "and no side-by-side run beside it");
        var run = SideBySideTests.Done(s, Url);
        Assert.True(SideBySideTests.Str(run, "state") == "done" && run.GetProperty("changes").GetArrayLength() == 4 && run.GetProperty("score").ValueKind == JsonValueKind.Number, "the check: " + run);
        Assert.True(s.Get(Url + "?format=text").Text.StartsWith("Mutation test of “Toggle check”", StringComparison.Ordinal), "as text");
        Assert.True(s.P.Slot(1).Generation == generation, "the slot wasn't touched");
        Assert.Equal(2, s.Get("/api/activity").Json.EnumerateArray().Count(e => SideBySideTests.Str(e, "action") == "test.mutation"), "started and ended, in the feed");

        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        var mcp = SideBySideTests.Mcp(s, "mutate_suite", new() { ["slot"] = 1, ["action"] = "start", ["suite"] = Toggle, ["max"] = 2, ["waitSeconds"] = 100 });
        Assert.True(!mcp.Error && mcp.Text.Contains("\"score\""), "over MCP: " + mcp.Text);
        var refused = SideBySideTests.Mcp(s, "mutate_suite", new() { ["slot"] = 2, ["action"] = "start", ["suite"] = Toggle });
        Assert.True(refused.Error && refused.Text.Contains("AI testing"), "a slot that isn't for testing: " + refused.Text);
    }
}
