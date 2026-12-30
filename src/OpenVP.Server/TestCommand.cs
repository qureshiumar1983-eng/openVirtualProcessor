using OpenVP.Core;
using OpenVP.Core.Reports;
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

          --program <file>   The program to test (.cpz, .dll, .lpz, .smw). Default: "program" in the suite, relative to the suite file.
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
        string? suitePath = null, program = null, junit = null, report = null, filter = null, data = null;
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
        if (suitePath == null) { o.WriteLine(Usage); return 2; }

        TestSuite suite;
        try { suite = TestSuite.Load(Path.GetFullPath(suitePath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TestSuiteFormatException) { o.WriteLine(e.Message); return 2; }

        var check = TestSuiteValidator.Validate(suite, null);
        if (!check.Valid)
        {
            o.WriteLine($"The suite \"{suite.Name}\" has problems:");
            foreach (var p in check.Problems) o.WriteLine($"  {p.Where}{(p.Step is { } n ? $", step {n}" : "")}: {p.Message}");
            return 2;
        }

        var selection = new TestSelection(filter, TestSelection.ParseTags(tags), TestSelection.ParseTags(exclude));
        if (selection.Problem(suite) is { } none) { o.WriteLine(none); return 2; }

        program = program != null ? Path.GetFullPath(program) : suite.Program != null ? Path.GetFullPath(Path.Combine(suite.BaseDirectory ?? ".", suite.Program)) : null;
        if (program == null) { o.WriteLine("Say which program to test: --program <file>, or \"program\" in the suite."); return 2; }
        if (!File.Exists(program)) { o.WriteLine($"There's no program at {program}."); return 2; }
        var slotNumber = slotArg ?? suite.Slot ?? 1;

        var temp = data == null;
        var dataDir = data ?? Directory.CreateTempSubdirectory("openvp-test-run").FullName;
        var processor = new Processor(dataDir, slotNumber);
        var recordings = new SlotRecordings(processor, new RecordingStore(processor.DataDirectory));
        try
        {
            processor.AddLoader(new SimplSharpLoader());
            processor.AddLoader(new SimplLoader(Path.Combine(processor.DataDirectory, "symbols.json")));
            processor.AddLoader(new LpzLoader(Path.Combine(processor.DataDirectory, "primitives.json")));
            if (verbose) processor.LogWritten += e => o.WriteLine($"  {e.Time:HH:mm:ss.fff} [slot {e.Slot:00}] {e.Level,-7} {e.Message}");

            // Copy the program and its companions (.sig, sidecars, .pdb) the way the server does, so the original folder is never written to.
            var dir = Path.Combine(processor.DataDirectory, "uploads", $"slot{slotNumber:00}");
            Directory.CreateDirectory(dir);
            foreach (var f in ProgramSource.Companions(program)) File.Copy(f.Source, Path.Combine(dir, Path.GetFileName(f.Name)), true);
            o.WriteLine($"Loading {Path.GetFileName(program)} into slot {slotNumber}...");
            try { processor.LoadProgram(slotNumber, Path.Combine(dir, Path.GetFileName(program)), true); }
            catch (Exception e) { o.WriteLine($"Couldn't load {Path.GetFileName(program)}: {Readiness.Explain(e)}"); return 2; }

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
            recordings.Dispose();
            processor.Dispose();
            if (temp) { try { Directory.Delete(dataDir, true); } catch (Exception) { /* a file still held open; the temp folder is cleaned up eventually */ } }
        }
    }
}
