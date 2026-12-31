using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Simpl;

namespace OpenVP.Server;

/// <summary><c>openvp mutate suite.openvp-test.json [--program Room.smw]</c>: scores a test suite (docs/mutation-testing.md) without a running OpenVP, for CI.</summary>
public static class MutateCommand
{
    public const string Usage = """
        Usage: openvp mutate <suite.openvp-test.json> [options]

        Makes one small change at a time in copies of a SIMPL Windows program, runs the suite on each, and lists the changes no test noticed.

          --program <file>   The program (.smw, .lpz). Default: "program" in the suite, relative to the suite file.
          --slot <n>         The slot number the program sees. Default: "slot" in the suite, else 1.
          --max <n>          Try at most this many changes (default 30, at most 300).
          --minutes <n>      Stop after this long (default 15, at most 120).
          --seed <n>         The same seed picks the same changes (default 1).
          --min-score <n>    Exit with 1 when fewer than this percent were noticed.
          --report <file>    Also write the report, as JSON when the name ends in .json, else as text.

        Exit code: 0 done, 1 below --min-score, 2 the suite couldn't be scored.
        """;

    public static int Run(string[] args, TextWriter? output = null) => RunAsync(args, output ?? Console.Out).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args, TextWriter o)
    {
        string? suitePath = null, program = null, report = null;
        int? slot = null;
        int max = MutationRequest.DefaultMax, minutes = MutationRequest.DefaultMinutes, seed = 1, min = 0;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                int Number(int from, int to) => int.TryParse(Next(), out var n) && n >= from && n <= to ? n : throw new ArgumentException($"{a} is a number from {from} to {to}.");
                switch (a)
                {
                    case "--program": program = Next(); break;
                    case "--report": report = Next(); break;
                    case "--slot": slot = Number(1, 99); break;
                    case "--max": max = Number(1, MutationRequest.HighestMax); break;
                    case "--minutes": minutes = Number(1, MutationRequest.HighestMinutes); break;
                    case "--seed": seed = Number(int.MinValue, int.MaxValue); break;
                    case "--min-score": min = Number(0, 100); break;
                    case "-h" or "--help": o.WriteLine(Usage); return 0;
                    default: if (a.StartsWith('-') || suitePath != null) throw new ArgumentException($"Unknown argument \"{a}\"."); suitePath = a; break;
                }
            }
        }
        catch (ArgumentException e) { o.WriteLine(e.Message); o.WriteLine(Usage); return 2; }
        if (suitePath == null) { o.WriteLine(Usage); return 2; }

        var data = Directory.CreateTempSubdirectory("openvp-mutate").FullName;
        try
        {
            var suite = TestSuite.Load(Path.GetFullPath(suitePath));
            program ??= suite.Program == null ? null : Path.Combine(suite.BaseDirectory ?? ".", suite.Program);
            if (program == null) { o.WriteLine("Say which program to change: --program <file>, or \"program\" in the suite."); return 2; }
            program = Path.GetFullPath(program);
            if (!File.Exists(program)) { o.WriteLine($"There's no program at {program}."); return 2; }
            var files = ProgramSource.Companions(program).Select(f => (f.Name, File.ReadAllBytes(f.Source))).ToList();
            var number = slot ?? suite.Slot ?? 1;
            using var processor = new Processor(data, number);
            using var testing = new MutationTesting(processor, ServerThrowaway.Options(data), new SimplMutator());
            testing.Start(new MutationRequest(number, suite.Name, new SideProgram(Path.GetFileName(program), null, files), suite) { Max = max, Minutes = minutes, Seed = seed, AllowFiles = true });
            var said = "";
            MutationRun run;
            while (true)
            {
                await testing.Jobs.WaitAsync(number, TimeSpan.FromMilliseconds(300));
                run = testing.Jobs.Get(number)!;
                if (run.Finished != null) break;
                if (run.Headline != said) o.WriteLine(said = run.Headline);
            }
            o.WriteLine();
            o.Write(run.Text());
            if (report != null)
            {
                var full = Path.GetFullPath(report);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? JsonSerializer.Serialize(run, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }) : run.Text());
                o.WriteLine($"Report written to {full}");
            }
            return run.State != MutationRun.Done || run.Score == null ? 2 : run.Score < min ? 1 : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TestSuiteFormatException or ArgumentException) { o.WriteLine(e.Message); return 2; }
        finally { try { Directory.Delete(data, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a file still held open */ } }
    }
}
