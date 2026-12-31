using System.Text.Json;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Integrations;
using OpenVP.Core.Stability;

namespace OpenVP.Server;

/// <summary><c>openvp soak Room.cpz</c> and <c>openvp grade Room.cpz</c>: a soak test and a stability grade from the command line, for CI.
/// The soak test has the process to itself, so its memory figures are the program's.</summary>
public static class StabilityCommand
{
    public const string SoakUsage = """
        Usage: openvp soak <program> [options]

          --scenario <file>    How the room is used, and the limits (JSON, see docs/soak-and-grade.md).
          --days <n>           Days of the program's time (default 3), instead of the scenario's.
          --panels <n>         People pressing at once, instead of the scenario's.
          --seed <n>           Repeat a run.
          --simulators <file>  The devices: a slot's devices/simulators.json.
          --redirects <file>   Which addresses go to them: a slot's devices/redirects.json.
          --timeout <min>      End after this many minutes and judge what there is (default 30).
          --report <file>      Write the result with its samples here, as JSON.
          --verbose            Print the program's log as it runs.

        Exit code: 0 within the limits, 1 over one, 2 it couldn't run, 3 stopped or too short to judge.
        """;

    public static int Soak(string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        string? scenario = null;
        double? days = null;
        int? panels = null, seed = null, timeout = null;
        var a = new Arguments();
        SoakScenario s;
        try
        {
            if (!a.Read(args, (name, value) =>
            {
                switch (name)
                {
                    case "--scenario": scenario = value(); return true;
                    case "--days": days = double.TryParse(value(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : throw new ArgumentException("--days is a number."); return true;
                    case "--panels": panels = Number(name, value()); return true;
                    case "--seed": seed = Number(name, value()); return true;
                    case "--timeout": timeout = Number(name, value()); return true;
                    default: return false;
                }
            })) { o.WriteLine(SoakUsage); return 0; }
            s = SoakScenario.Parse(scenario == null ? null : File.ReadAllText(scenario));
            s = (s with { Days = days ?? s.Days, Panels = panels ?? s.Panels, Seed = seed ?? s.Seed, MaxMinutes = timeout ?? s.MaxMinutes }).Validated();
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { o.WriteLine(e.Message); o.WriteLine(SoakUsage); return 2; }

        return Go(a, new SoakRun { Scenario = s }, $"Soak test: {SoakVerdict.N(s.Days)} days with {s.Panels} panels, seed {s.Seed}...", (slot, run, safety, cancel) => SoakRunner.Run(slot, run, safety, cancel), run =>
        {
            foreach (var c in run.Checks) o.WriteLine($"  {(c.Ok switch { true => "ok  ", false => "OVER", _ => "?   " })} {c.Name}: {(c.Value is { } v ? SoakVerdict.N(v) : "-")} of at most {SoakVerdict.N(c.Limit)}{(c.Unit.Length > 0 ? " " + c.Unit : "")}. {c.Text}");
            foreach (var f in run.Faults) o.WriteLine($"  fault after {f.AtMs / 3_600_000.0:0.0} h, {f.Count} times: {f.Message}{(f.After == null ? "" : $" After: {f.After}")}");
            o.WriteLine($"  Repeat: --seed {s.Seed}, and startAt {s.StartAt:yyyy-MM-dd'T'HH:mm:ss} in the scenario");
        }, o);
    }

    public const string GradeUsage = """
        Usage: openvp grade <program> [options]

          --simulators <file>  The devices to fail: a slot's devices/simulators.json.
          --redirects <file>   Which addresses go to them: a slot's devices/redirects.json.
          --least <letter>     The lowest grade that is good enough (default B).
          --options <file>     Times and controls (JSON, see docs/soak-and-grade.md).
          --timeout <min>      Give up after this many minutes (default 30).
          --report <file>      Write the grade with its evidence here, as JSON.
          --verbose            Print the program's log as it runs.

        Exit code: 0 good enough, 1 not, 2 it couldn't run, 3 stopped before there was a grade.
        """;

    public static int Grade(string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        string? file = null;
        var least = "B";
        int? timeout = null;
        var a = new Arguments();
        GradeOptions options;
        try
        {
            if (!a.Read(args, (name, value) =>
            {
                switch (name)
                {
                    case "--options": file = value(); return true;
                    case "--least": least = value().ToUpperInvariant() is ("A" or "B" or "C" or "D" or "F") and var l ? l : throw new ArgumentException("--least is A, B, C, D or F."); return true;
                    case "--timeout": timeout = Number(name, value()); return true;
                    default: return false;
                }
            })) { o.WriteLine(GradeUsage); return 0; }
            options = GradeOptions.Parse(file == null ? null : File.ReadAllText(file));
            options = (options with { MaxMinutes = timeout ?? options.MaxMinutes }).Validated();
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { o.WriteLine(e.Message); o.WriteLine(GradeUsage); return 2; }

        var run = new GradeRun { Options = options };
        var code = Go(a, run, "Stability grade...", (slot, r, safety, cancel) => GradeRunner.Run(slot, r, safety, cancel, StabilityApi.Unsupported(new ReadinessChecker(slot.Processor.DataDirectory))), r =>
        {
            foreach (var x in r.Rules)
            {
                o.WriteLine($"  {(x.Ok switch { true => "held    ", false => "NOT HELD", _ => "-       " })} {x.Rule}{(x.Ok == false ? $" ({x.Costs} at best)" : "")}");
                foreach (var why in x.Reasons) o.WriteLine($"             {why}");
            }
            foreach (var c in r.Cases) o.WriteLine($"  {c.Name}: {c.Actions} actions, longest wait {c.SlowestAnswerMs} ms, {c.Faults.Sum(f => f.Count)} faults{(c.Device == null ? "" : c.RecoveredAfterSeconds is { } s ? $", working again after {SoakVerdict.N(s)} s" : ", not working again")}");
        }, o);
        return run.Grade == null || code == 2 ? code : string.CompareOrdinal(run.Grade, least) <= 0 ? 0 : 1;
    }

    private static int Number(string name, string v) => int.TryParse(v, out var x) ? x : throw new ArgumentException($"{name} is a whole number.");

    /// <summary>What the commands have in common.</summary>
    private sealed class Arguments
    {
        public string Program = "";
        public string? Simulators, Redirects, Report;
        public bool Verbose;

        /// <summary>False: help was asked for.</summary>
        public bool Read(string[] args, Func<string, Func<string>, bool> more)
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                switch (a)
                {
                    case "--simulators": Simulators = Next(); break;
                    case "--redirects": Redirects = Next(); break;
                    case "--report": Report = Next(); break;
                    case "--verbose": Verbose = true; break;
                    case "-h" or "--help": return false;
                    default:
                        if (more(a, Next)) break;
                        if (a.StartsWith('-') || Program.Length > 0) throw new ArgumentException($"Unknown argument \"{a}\".");
                        Program = a; break;
                }
            }
            if (Program.Length == 0) throw new ArgumentException("Say which program to test.");
            foreach (var f in new[] { Program, Simulators, Redirects }) if (f != null && !File.Exists(f)) throw new ArgumentException($"There's no file {f}.");
            return true;
        }
    }

    private static int Go<T>(Arguments a, T run, string title, Action<OpenVP.Core.ProgramSlot, T, SlotSafetyOptions, CancellationToken> work, Action<T> print, TextWriter o) where T : SlotTestRun
    {
        using var bench = CommandLineSlot.Open(a.Program, a.Simulators, a.Redirects, a.Verbose, o);
        if (bench == null) return 2;
        o.WriteLine($"{Path.GetFileName(a.Program)}. {title}");
        (run.Id, run.Slot, run.Who, run.ProgramSha256) = ("cli", 1, "command line", OpenVP.Core.Reports.ProgramHash.Of(Path.GetFullPath(a.Program)));
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler heard = (_, e) => { e.Cancel = true; stop.Cancel(); }; // Ctrl+C still ends it in order
        Console.CancelKeyPress += heard;
        try { work(bench.Slot, run, new SlotSafetyOptions { FencedFromTheStart = true }, stop.Token); }
        finally { Console.CancelKeyPress -= heard; }
        o.WriteLine();
        o.WriteLine($"{run.Status.ToUpperInvariant()}  {run.Message}");
        print(run);
        foreach (var n in run.Notes) o.WriteLine($"  note: {n}");
        if (a.Report != null)
        {
            try { File.WriteAllText(a.Report, JsonSerializer.Serialize(StabilityApi.Full(run), IntegrationFiles.Json)); o.WriteLine($"Written to {Path.GetFullPath(a.Report)}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { o.WriteLine($"Couldn't write {a.Report}: {e.Message}"); return 2; }
        }
        return run.Status switch { FuzzStatus.Passed => 0, FuzzStatus.Failed => 1, FuzzStatus.Stopped => 3, _ => 2 };
    }
}
