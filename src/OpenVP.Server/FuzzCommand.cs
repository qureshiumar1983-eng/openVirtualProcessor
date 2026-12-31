using OpenVP.Core;
using OpenVP.Core.Fuzzing;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Server;

/// <summary>
/// <c>openvp fuzz Room.cpz [--rule "never A &amp;&amp; B"] [--seed 7]</c>: random testing from the command line, for CI. The program runs in a processor of its own
/// with nothing listening, and can reach nothing but this computer from its first moment.
/// </summary>
public static class FuzzCommand
{
    public const string Usage = """
        Usage: openvp fuzz <program> [options]

          --rule <text>        What must hold; repeat it for more: "never A && B", "always Vol <= 80%",
                               "when Power_On then Power_fb=1 within 5s", "Busy=0 within 30s".
          --rules <file>       Rules from a text file, one a line; lines starting with # are left out.
          --seed <n>           Repeat a run: the same seed gives the same input on the same program.
          --start-at <time>    The date and time the program sees at the start, e.g. 2026-05-01T09:00:00.
          --actions <n>        How many things to do (default 200).
          --control <name>     Only this control (* and ? work). Repeat it for more.
          --exclude <name>     Never this control. Repeat it for more.
          --kind <kind>        Only this kind: press, level, text, reply, badReply, fault, link, wait. Repeat it for more.
          --simulators <file>  The devices: a slot's devices/simulators.json.
          --redirects <file>   Which addresses go to them: a slot's devices/redirects.json.
          --suite <file>       Write what broke as a test suite here.
          --timeout <s>        Give up after this many seconds (default 300).
          --no-shrink          Don't look for a shorter way to the failure.
          --verbose            Print the program's log as it runs.

        Exit code: 0 nothing broke, 1 something broke, 2 it couldn't run, 3 stopped before the end.
        """;

    public static int Run(string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        string? program = null, simulators = null, redirects = null, suite = null;
        List<string> rules = [], controls = [], exclude = [], kinds = [];
        int? seed = null;
        DateTime? startAt = null;
        int actions = 200, timeout = 300;
        bool shrink = true, verbose = false;
        FuzzOptions options;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                int Number() => int.TryParse(Next(), out var x) ? x : throw new ArgumentException($"{a} is a whole number.");
                switch (a)
                {
                    case "--rule": rules.Add(Next()); break;
                    case "--rules": rules.AddRange(File.ReadAllLines(Next()).Where(l => !l.TrimStart().StartsWith('#'))); break;
                    case "--seed": seed = Number(); break;
                    case "--start-at": startAt = DateTime.TryParse(Next(), System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : throw new ArgumentException("--start-at is a date and time like 2026-05-01T09:00:00."); break;
                    case "--actions": actions = Number(); break;
                    case "--control": controls.Add(Next()); break;
                    case "--exclude": exclude.Add(Next()); break;
                    case "--kind": kinds.Add(Next()); break;
                    case "--simulators": simulators = Next(); break;
                    case "--redirects": redirects = Next(); break;
                    case "--suite": suite = Next(); break;
                    case "--timeout": timeout = Number(); break;
                    case "--no-shrink": shrink = false; break;
                    case "--verbose": verbose = true; break;
                    case "-h" or "--help": o.WriteLine(Usage); return 0;
                    default:
                        if (a.StartsWith('-') || program != null) throw new ArgumentException($"Unknown argument \"{a}\".");
                        program = a; break;
                }
            }
            if (program == null) throw new ArgumentException("Say which program to test.");
            foreach (var f in new[] { program, simulators, redirects }) if (f != null && !File.Exists(f)) throw new ArgumentException($"There's no file {f}.");
            options = new FuzzOptions { Seed = seed, StartAt = startAt, Actions = actions, Rules = rules, Controls = controls, Exclude = exclude, Kinds = kinds, MaxSeconds = timeout, Shrink = shrink }.Validated();
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { o.WriteLine(e.Message); o.WriteLine(Usage); return 2; }

        var data = Directory.CreateTempSubdirectory("openvp-fuzz").FullName;
        try
        {
            var devices = Directory.CreateDirectory(Path.Combine(data, "program01", "devices")).FullName;
            if (simulators != null) File.Copy(simulators, Path.Combine(devices, "simulators.json"));
            if (redirects != null) File.Copy(redirects, Path.Combine(devices, "redirects.json"));
            using var processor = new Processor(data, 1);
            var slot = processor.Slot(1);
            using var fence = slot.Io.Redirects.Fence.Raise();
            processor.AddLoader(new SimplSharpLoader());
            processor.AddLoader(new SimplLoader(Path.Combine(data, "symbols.json")));
            processor.AddLoader(new LpzLoader(Path.Combine(data, "primitives.json")));
            if (verbose) processor.LogWritten += e => o.WriteLine($"  {e.Time:HH:mm:ss.fff} {e.Level,-7} {e.Message}");
            slot.UpdateSettings(s => s with { McpTesting = true }); // this processor is there for nothing else
            slot.Io.Start();
            var broken = slot.Io.Simulators.All.Where(s => s.Error != null).Select(s => $"{s.Def.Name}: {s.Error}").ToList();
            if (broken.Count > 0) { foreach (var b in broken) o.WriteLine(b); return 2; }
            if (simulators != null && slot.Io.Simulators.All.Count == 0) { o.WriteLine($"There are no simulators in {simulators}."); return 2; }

            // A copy, so the original folder is never written to.
            var dir = Directory.CreateDirectory(Path.Combine(data, "uploads", "slot01")).FullName;
            var full = Path.GetFullPath(program);
            foreach (var f in ProgramSource.Companions(full)) File.Copy(f.Source, Path.Combine(dir, Path.GetFileName(f.Name)), true);
            try { processor.LoadProgram(1, Path.Combine(dir, Path.GetFileName(full))); }
            catch (Exception e) { o.WriteLine($"Couldn't load {Path.GetFileName(full)}: {Readiness.Explain(e)}"); return 2; }

            o.WriteLine($"Testing {Path.GetFileName(full)} with {options.Actions} random actions, seed {options.Seed}...");
            var run = new FuzzRun { Id = "cli", Slot = 1, Who = "command line", Options = options };
            FuzzRunner.Run(slot, run, new SlotSafetyOptions { FencedFromTheStart = true }, CancellationToken.None);

            o.WriteLine();
            o.WriteLine($"{run.Status.ToUpperInvariant()}  {run.Message}");
            o.WriteLine($"  {run.ActionsDone} actions on {run.ControlCount} controls, {run.ProgramMs / 1000} s of the program's time in {(run.Ended - run.Started)?.TotalSeconds:0.#} s. Repeat: --seed {options.Seed} --start-at {run.StartAt:yyyy-MM-dd'T'HH:mm:ss}");
            if (run.Steps is { } steps)
            {
                o.WriteLine(run.Repeatable == true ? $"  How to get there ({steps.Count} of {run.FailedAt} actions):" : "  What was done before (it didn't break again):");
                foreach (var s in steps.Take(50)) o.WriteLine($"    {s.Describe}");
                if (steps.Count > 50) o.WriteLine($"    … and {steps.Count - 50} more");
            }
            foreach (var n in run.Notes) o.WriteLine($"  note: {n}");
            if (suite != null && run.Suite != null)
            {
                try { File.WriteAllText(suite, run.Suite); o.WriteLine($"Test suite written to {Path.GetFullPath(suite)}"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { o.WriteLine($"Couldn't write {suite}: {e.Message}"); return 2; }
            }
            return run.Status switch { FuzzStatus.Passed => 0, FuzzStatus.Failed => 1, FuzzStatus.Stopped => 3, _ => 2 };
        }
        finally { try { Directory.Delete(data, true); } catch (Exception) { /* a file still held open; the temp folder is cleaned up eventually */ } }
    }
}
