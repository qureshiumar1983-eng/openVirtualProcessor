using System.Globalization;

namespace OpenVP.Core.Stability;

/// <summary>The program's state at one moment of a soak test. The slowest and the queue are the worst since the sample before.</summary>
/// <param name="Hours">Of the program's time since the start.</param>
/// <param name="MemoryMb">Managed memory still in use after a full garbage collection (the whole OpenVP process).</param>
/// <param name="Handles">Open files, sockets and the like (the whole process); null where the system doesn't say.</param>
/// <param name="Threads">Threads of the process without the shared pool's, which come and go.</param>
/// <param name="ProgramThreads">Threads the program itself started and that still run.</param>
/// <param name="Timers">Timers the program made and didn't dispose.</param>
public sealed record SoakSample(double Hours, int Actions, double MemoryMb, int? Handles, int Threads, int ProgramThreads, int Timers, int Queue, int SlowestEventMs, int SlowestAnswerMs);

/// <summary>One line of the verdict.</summary>
/// <param name="Ok">Null: it couldn't be judged; <paramref name="Text"/> says why.</param>
public sealed record SoakCheck(string Id, string Name, double? Value, double Limit, string Unit, bool? Ok, string Text);

public static class SoakVerdict
{
    /// <summary>The first quarter is warming up: caches fill and code is compiled.</summary>
    public const double WarmUpShare = 0.25;
    /// <summary>With fewer samples after that, growth can't be told from chance.</summary>
    public const int FewestSamples = 6;

    /// <summary>Judges the samples. Growth is the middle value of the last third minus that of the first third, after warming up: one odd sample changes nothing.</summary>
    public static IReadOnlyList<SoakCheck> Judge(IReadOnlyList<SoakSample> samples, SoakLimits limits, IReadOnlyList<SlotFault> faults, (string Name, int Ms, int Times)? slowestEvent = null, (int Ms, string? After)? slowestAnswer = null)
    {
        var after = samples.Skip((int)Math.Ceiling(samples.Count * WarmUpShare)).ToList();
        SoakCheck Growth(string id, string name, Func<SoakSample, double?> of, double limit, string unit)
        {
            var v = after.Where(s => of(s) != null).Select(s => (s.Hours, Value: of(s)!.Value)).ToList();
            if (v.Count < FewestSamples)
                return new(id, name, null, limit, unit, null, samples.Count > 0 && samples.All(s => of(s) == null) ? "This system doesn't say." : "Too few samples to tell. Let it run longer.");
            var third = v.Count / 3;
            var (first, middle, last) = (Middle(v.Take(third)), Middle(v.Skip(third).Take(v.Count - 2 * third)), Middle(v.TakeLast(third)));
            var grew = Math.Round(last.Value - first.Value, 1);
            var ok = grew <= limit;
            var text = $"From {N(first.Value)} to {N(last.Value)}{U(unit)} after warming up.";
            if (!ok)
            {
                var days = (last.Hours - first.Hours) / 24;
                text += last.Value > middle.Value && middle.Value > first.Value
                    ? $" It kept growing{(days > 0 ? $", by about {N(grew / days)}{U(unit)} a day" : "")}." : " It went up once and then stayed level.";
            }
            return new(id, name, grew, limit, unit, ok, text);
        }
        SoakCheck Most(string id, string name, double value, double limit, string unit, string text) => new(id, name, value, limit, unit, value <= limit, text);
        var count = faults.Sum(f => f.Count);
        var fatal = faults.FirstOrDefault(f => f.Kind is "stopped" or "backlog");
        return
        [
            Growth("memory", "Memory growth", s => s.MemoryMb, limits.MemoryGrowthMb, "MB"),
            Growth("handles", "Handle growth", s => s.Handles, limits.HandleGrowth, ""),
            Growth("threads", "Thread growth", s => Math.Max(s.Threads, s.ProgramThreads), limits.ThreadGrowth, ""),
            Growth("timers", "Timer growth", s => s.Timers, limits.TimerGrowth, ""),
            Most("backlog", "Events waiting at once", samples.Select(s => s.Queue).DefaultIfEmpty().Max(), limits.Backlog, "", "The most that was seen."),
            Most("slowest-event", "Slowest event", slowestEvent?.Ms ?? 0, limits.SlowestEventMs, "ms", slowestEvent is { } e ? $"{e.Name}{(e.Times > 1 ? $" ({e.Times} times over {SlotDispatcher.SlowMs} ms)" : "")}" : $"None took {SlotDispatcher.SlowMs} ms."),
            Most("slowest-answer", "Longest wait at a panel", slowestAnswer?.Ms ?? 0, limits.SlowestAnswerMs, "ms", slowestAnswer is { Ms: > 0, After: { } a } ? $"After: {a}" : "The program always took the next press at once."),
            new("faults", "Faults", count, limits.Faults, "", count <= limits.Faults && fatal == null, fatal?.Message ?? (faults.Count == 0 ? "No exceptions, no flickering signals, no broken rules." : faults[0].Message))
        ];
    }

    private static (double Hours, double Value) Middle(IEnumerable<(double Hours, double Value)> v)
    {
        var l = v.ToList();
        double Mid(IEnumerable<double> x) { var s = x.Order().ToList(); return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }
        return (Mid(l.Select(x => x.Hours)), Mid(l.Select(x => x.Value)));
    }

    public static string N(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    private static string U(string unit) => unit.Length > 0 ? " " + unit : "";
}
