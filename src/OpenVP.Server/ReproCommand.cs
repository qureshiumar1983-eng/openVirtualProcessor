using OpenVP.Core;
using OpenVP.Core.Repro;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary><c>openvp repro failure.openvp-repro.json</c>: plays a failed room check again on any computer (docs/reproduce.md). It loads the program in the file, so only for files you trust.</summary>
public static class ReproCommand
{
    public const string Usage = """
        Usage: openvp repro <file.openvp-repro.json> [options]

          --program <file>    The program, when it isn't in the file (.cpz, .dll, .lpz, .smw).
          --tries <n>         How often to try at most, 1 to 5 (default 2). It stops when it fails the same way.
          --save-test <dir>   Also write it as a test to keep: a suite, a rig with the simulators, and the program.

        The program runs away from any device: it only reaches simulators made from the recorded answers. It does run on this computer, so play only files you trust.

        Exit code: 0 it failed the same way, 1 it passed or failed differently, 2 it couldn't be tried.
        """;

    public static int Run(string[] args, TextWriter? output = null) => RunAsync(args, output ?? Console.Out).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args, TextWriter o)
    {
        string? path = null, program = null, save = null;
        var tries = 2;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                switch (a)
                {
                    case "--program": program = Path.GetFullPath(Next()); break;
                    case "--save-test": save = Path.GetFullPath(Next()); break;
                    case "--tries": tries = int.TryParse(Next(), out var n) && n is >= 1 and <= ReproRunner.MaxTries ? n : throw new ArgumentException("--tries is 1 to 5."); break;
                    case "-h" or "--help": o.WriteLine(Usage); return 0;
                    default: if (a.StartsWith('-') || path != null) throw new ArgumentException($"Unknown argument \"{a}\"."); path = a; break;
                }
            }
            if (path == null) throw new ArgumentException("Say which file to play.");
        }
        catch (ArgumentException e) { o.WriteLine(e.Message); o.WriteLine(Usage); return 2; }

        var maps = Directory.CreateTempSubdirectory("openvp-repro").FullName;
        try
        {
            if (new FileInfo(path).Length > ReproFile.MaxBytes) throw new ReproException("The file is too big.");
            var file = ReproFile.Parse(File.ReadAllBytes(path));
            var files = program == null ? null : ProgramSource.Companions(program).Select(f => (Path.GetFileName(f.Name), File.ReadAllBytes(f.Source))).ToList();
            o.WriteLine($"“{file.Name}”, slot {file.Slot}, {file.Started:yyyy-MM-dd HH:mm:ss}: {file.Reason}");
            foreach (var n in file.Notes) o.WriteLine($"  note: {n}");
            var r = await ReproRunner.RunAsync(file, ServerThrowaway.Options(maps), files, tries, o.WriteLine);
            o.WriteLine();
            o.WriteLine($"{r.Verdict.ToUpperInvariant()}  {r.Headline}");
            if (r.Verdict == ReproResult.Same && r.FreshStart) o.WriteLine("  From a program that had just started.");
            foreach (var n in r.Notes) o.WriteLine($"  note: {n}");
            if (save != null)
            {
                Directory.CreateDirectory(save);
                foreach (var (name, data) in ReproRunner.TestFiles(file, files, r.Verdict == ReproResult.Same && r.FreshStart)) File.WriteAllBytes(Path.Combine(save, Path.GetFileName(name)), data);
                o.WriteLine($"Test written to {save}. {ReproFile.Warning}");
            }
            return r.Verdict switch { ReproResult.Same => 0, ReproResult.Unknown => 2, _ => 1 };
        }
        catch (Exception e) when (e is ReproException or ThrowawayException or IOException or UnauthorizedAccessException) { o.WriteLine(e.Message); return 2; }
        finally { try { Directory.Delete(maps, true); } catch (Exception) { /* the temp folder is cleaned up eventually */ } }
    }
}
