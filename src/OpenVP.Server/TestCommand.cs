using OpenVP.Core;
using OpenVP.Core.Reports;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Server;

/// <summary>
/// <c>openvp test suite.openvp-test.json [--program Room.cpz] [--slot 1] [--junit results.xml]</c>: runs a saved test suite headless, for CI.
/// The program runs in an in-process processor with a temporary data folder and no web server, ports or panels listening.
/// Exit code 0 when every test passed, 1 when any failed, 2 when the suite couldn't run (a missing file, a bad suite, a program that won't load),
/// 3 when a live suite was aborted because the room was in use: nothing failed, but nothing was tested to the end either.
/// </summary>
public static class TestCommand
{
    public const string Usage = """
        Usage: openvp test <suite.openvp-test.json> [options]
               openvp test --rig <file> [options]      only see whether the rig can be set up

          --program <file>   The program to test (.cpz, .dll, .lpz, .smw). Default: "program" in the suite, relative to the suite file.
          --env <name>       Which of the suite's "environments" to run it in: sim (default) or live (docs/suite-environments.md).
                             sim: the program reaches the suite's simulators and nothing else. live: it reaches the real devices.
          --rig <file>       Set up this test rig first: its program, simulators, redirects, clock, saved state and faults (docs/test-rigs.md).
                             Files it names are looked for next to it. --program wins over the rig's program, which wins over the suite's.
          --slot <n>         The slot to load it into. Default: "slot" in the suite, else 1.
          --filter <text>    Only tests whose name contains this.
          --tag <tag>        Only tests with this tag. Repeat it, or use commas, for any of several.
          --exclude-tag <t>  Leave out tests with this tag.
          --junit <file>     Also write the results as JUnit XML.
          --report <file>    Also write a report for people: one HTML file with every step, to print and sign.
          --timeout <s>      Give up after this many seconds (default 600).
          --data <dir>       Keep the processor's data folder here (default: a temporary folder, deleted afterwards).
          --verbose          Print the program's log as it runs.

        Exit code: 0 all tests passed, 1 a test failed, 2 the suite couldn't run,
        3 couldn't test: a "live" suite found the room in use.

        This command starts its own processor, which can't know when a panel was last touched. A suite whose "live" block has
        requireIdleMinutes therefore always ends with 3 here; run it against the running OpenVP (a room check, or run_test_suite).
        """;

    public static int Run(string[] args, TextWriter? output = null) => RunAsync(args, output ?? Console.Out).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, TextWriter o)
    {
        string? suitePath = null, program = null, junit = null, report = null, filter = null, data = null, rigPath = null, env = null;
        string tags = "", exclude = "";
        int? slotArg = null;
        var timeout = 600;
        var verbose = false;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
            try
            {
                switch (a)
                {
                    case "--program": program = Next(); break;
                    case "--rig": rigPath = Next(); break;
                    case "--env": env = Next() is SuiteEnvironments.SimName or SuiteEnvironments.LiveName ? args[i] : throw new ArgumentException("--env is sim or live."); break;
                    case "--slot": slotArg = int.TryParse(Next(), out var s) && s is >= 1 and <= 99 ? s : throw new ArgumentException("--slot is a number from 1 to 99."); break;
                    case "--junit": junit = Next(); break;
                    case "--report": report = Next(); break;
                    case "--filter": filter = Next(); break;
                    case "--tag": tags += "," + Next(); TestSelection.ParseTags(tags); break;
                    case "--exclude-tag": exclude += "," + Next(); TestSelection.ParseTags(exclude); break;
                    case "--data": data = Next(); break;
                    case "--timeout": timeout = int.TryParse(Next(), out var t) && t > 0 ? t : throw new ArgumentException("--timeout is a number of seconds."); break;
                    case "--verbose": verbose = true; break;
                    case "-h" or "--help": o.WriteLine(Usage); return 0;
                    default:
                        if (a.StartsWith('-') || suitePath != null) throw new ArgumentException($"Unknown argument \"{a}\".");
                        suitePath = a; break;
                }
            }
            catch (ArgumentException e) { o.WriteLine(e.Message); o.WriteLine(Usage); return 2; }
        }
        if (suitePath == null && (rigPath == null || env != null)) { o.WriteLine(Usage); return 2; }

        TestRig? rig = null;
        if (rigPath != null)
            try { rig = TestRig.Parse(File.ReadAllText(rigPath = Path.GetFullPath(rigPath))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or RigException) { o.WriteLine(e.Message); return 2; }

        TestSuite? suite = null;
        if (suitePath != null)
        try
        {
            suite = TestSuite.Load(Path.GetFullPath(suitePath));
            // Never "live" by itself: that reaches the real devices.
            if (suite is { Environments.Sim: null } && env == null) throw new TestSuiteFormatException($"The suite \"{suite.Name}\" is only for a real room: its \"environments\" have no \"sim\". Add one, or say --env live to reach the real devices from here.");
            if (env != null || suite.Environments != null) suite = suite.In(env ?? SuiteEnvironments.SimName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TestSuiteFormatException) { o.WriteLine(e.Message); return 2; }

        var check = suite == null ? null : TestSuiteValidator.Validate(suite, null);
        if (suite != null && check is { Valid: false })
        {
            o.WriteLine($"The suite \"{suite.Name}\" has problems:");
            foreach (var p in check.Problems) o.WriteLine($"  {p.Where}{(p.Step is { } n ? $", step {n}" : "")}: {p.Message}");
            return 2;
        }

        var sim = suite?.Environment == SuiteEnvironments.SimName;
        if (rig != null && suite?.Environment == SuiteEnvironments.LiveName) { o.WriteLine("A rig brings simulators, and \"live\" is for the real devices. Leave out --rig or --env live."); return 2; }
        if (suite != null)
            foreach (var e in TestSuiteValidator.ValidateFile(suite, null).Environments?.Where(e => e.Why.Count > 0) ?? [])
            {
                if (e.Name == SuiteEnvironments.SimName && sim && (rig != null || data != null)) continue; // those bring what the file lacks
                o.WriteLine($"Note: {(e.Name == suite.Environment ? "not all of this suite can pass" : "this suite can't run")} {(e.Name == SuiteEnvironments.SimName ? "with simulators" : "live")}:");
                foreach (var p in e.Why.Take(5)) o.WriteLine($"  {(p.Step is { } n ? $"{p.Where}, step {n}: " : "")}{p.Message}");
                if (e.Why.Count > 5) o.WriteLine($"  and {e.Why.Count - 5} more");
            }

        var selection = new TestSelection(filter, TestSelection.ParseTags(tags), TestSelection.ParseTags(exclude));
        if (suite != null && selection.Problem(suite) is { } none) { o.WriteLine(none); return 2; }

        program = program != null ? Path.GetFullPath(program) : rig is { Program: { Version: not null } or { File: not null } } ? null : suite?.Program != null ? Path.GetFullPath(Path.Combine(suite.BaseDirectory ?? ".", suite.Program)) : null;
        if (program == null && rig?.Program is { Version: null, File: null } or null) { o.WriteLine("Say which program to test: --program <file>, or \"program\" in the suite."); return 2; }
        if (program != null && !File.Exists(program)) { o.WriteLine($"There's no program at {program}."); return 2; }
        var slotNumber = slotArg ?? suite?.Slot ?? 1;

        var temp = data == null;
        var dataDir = data ?? Directory.CreateTempSubdirectory("openvp-test-run").FullName;
        var processor = new Processor(dataDir, slotNumber) { Isolated = sim }; // with simulators, nothing may reach a real device
        Action? takeDown = null; // a folder that is kept gets back what was in it
        var recordings = new SlotRecordings(processor, new RecordingStore(processor.DataDirectory));
        try
        {
            processor.AddLoader(new SimplSharpLoader());
            processor.AddLoader(new SimplLoader(Path.Combine(processor.DataDirectory, "symbols.json")));
            processor.AddLoader(new LpzLoader(Path.Combine(processor.DataDirectory, "primitives.json")));
            if (verbose) processor.LogWritten += e => o.WriteLine($"  {e.Time:HH:mm:ss.fff} [slot {e.Slot:00}] {e.Level,-7} {e.Message}");

            if (rig != null)
            {
                if (program != null) rig = rig with { Program = new RigProgram { File = program, Start = rig.Program?.Start ?? true } };
                if (sim) rig = SuiteEnvironments.WithOwnPorts(rig); // and it takes the place of the suite's own simulators
                var builder = new RigBuilder(processor);
                try
                {
                    o.WriteLine($"Setting up the rig \"{rig.Name}\" in slot {slotNumber}...");
                    var up = builder.Build(slotNumber, rig, new RigBuildOptions { Files = new DiskRigFiles(Path.GetDirectoryName(rigPath)), Who = Environment.UserName, Replace = true });
                    foreach (var c in up.Changes) o.WriteLine($"  {c}");
                    foreach (var w in up.Warnings) o.WriteLine($"  note: {w}");
                    if (!temp) takeDown = () => builder.TakeDown(slotNumber);
                }
                catch (RigException e) { foreach (var p in e.Problems) o.WriteLine(p); if (processor.IsolationRefusal is { } kept) o.WriteLine(kept); return 2; }
                if (suite == null) { o.WriteLine("The rig can be set up."); return 0; }
            }
            else
            {
            if (sim)
                try
                {
                    if (!temp) takeDown = () => new RigBuilder(processor).TakeDown(slotNumber);
                    foreach (var c in SuiteEnvironments.SetUp(processor, slotNumber, suite!.Environments!.Sim!).Changes) o.WriteLine($"  {c}");
                }
                catch (RigException e) { o.WriteLine($"The simulators couldn't be set up: {e.Message}"); return 2; }
            // Copy the program and its companions (.sig, sidecars, .pdb) the way the server does, so the original folder is never written to.
            var dir = Path.Combine(processor.DataDirectory, "uploads", $"slot{slotNumber:00}");
            Directory.CreateDirectory(dir);
            foreach (var f in ProgramSource.Companions(program)) File.Copy(f.Source, Path.Combine(dir, Path.GetFileName(f.Name)), true);
            o.WriteLine($"Loading {Path.GetFileName(program)} into slot {slotNumber}...");
            try { processor.LoadProgram(slotNumber, Path.Combine(dir, Path.GetFileName(program)), true); }
            catch (Exception e) { o.WriteLine($"Couldn't load {Path.GetFileName(program)}: {processor.IsolationRefusal ?? Readiness.Explain(e)}"); return 2; }
            }

            var result = await TestSuiteRunner.RunAsync(suite, processor.Slot(slotNumber), new TestRunOptions
            {
                Filter = filter, Tags = selection.Tags, ExcludeTags = selection.ExcludeTags, Recordings = recordings, BaseDirectory = suite.BaseDirectory, Timeout = TimeSpan.FromSeconds(timeout),
                CollectEvidence = report != null,
                TeardownPermissionsChecked = true, // whoever runs this command owns the processor it starts
                TestFinished = r =>
                {
                    o.WriteLine($"  {r.Status,-7} {r.Name}  ({r.DurationMs} ms){(r.Flaky ? "  flaky" : "")}");
                    // The report below repeats what didn't pass cleanly, with its notes; a clean pass is only printed here.
                    if (r.Status == TestStatus.Pass && !r.Flaky) foreach (var n in r.Notes) o.WriteLine($"          note: {n}");
                }
            });
            if (processor.IsolationRefusal is { } left) result.Error ??= "A part of the program wasn't run, so the result says little: " + left;
            o.WriteLine();
            o.Write(TestReports.Text(result, passing: false));
            if (result.Outcome == "ABORTED" && suite.Live is { RequireIdleMinutes: > 0 })
                o.WriteLine("This command starts its own processor, so it can't know that the room has been idle (requireIdleMinutes). Run the suite against the running OpenVP instead.");
            if (junit != null)
            {
                try
                {
                    var full = Path.GetFullPath(junit);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, TestReports.JUnit(result));
                    o.WriteLine($"JUnit results written to {full}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { o.WriteLine($"Couldn't write {junit}: {e.Message}"); return 2; }
            }
            if (report != null)
            {
                try
                {
                    var full = Path.GetFullPath(report);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllText(full, EvidenceReport.Of(result, processor.Slot(slotNumber), Environment.UserName, "command line").ToHtml(TimeZoneInfo.Local));
                    o.WriteLine($"Report written to {full}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { o.WriteLine($"Couldn't write {report}: {e.Message}"); return 2; }
            }
            return result.Outcome switch { "PASSED" => 0, "ERROR" => 2, "ABORTED" => 3, _ => 1 };
        }
        finally
        {
            try { takeDown?.Invoke(); } catch (RigException e) { o.WriteLine(e.Message); }
            recordings.Dispose();
            processor.Dispose();
            if (temp) { try { Directory.Delete(dataDir, true); } catch (Exception) { /* a file still held open; the temp folder is cleaned up eventually */ } }
        }
    }
}
