using System.Globalization;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Trends;

/// <summary>What is looked at, and how much worse it has to get. All of them are better when they are low.</summary>
/// <param name="Ratio">At least this many times the usual value.</param>
/// <param name="Rise">And at least this much above it, in the kind's own unit: a jump from 2 to 8 ms is no news.</param>
/// <param name="Daily">Counted per day (from the history of the room) instead of per hour.</param>
public sealed record TrendKind(string Id, string Label, string Unit, double Ratio, double Rise, bool Daily = false)
{
    public static readonly TrendKind
        Reply = new("reply", "Time to answer", "ms", 2.5, 100),
        Unanswered = new("unanswered", "Left unanswered", "%", 2, 15),
        Backlog = new("backlog", "Events waiting in the program", "", 3, 20),
        Errors = new("errors", "Errors in the log, per hour", "", 3, 20),
        Memory = new("memory", "Memory of OpenVP", "MB", 1.5, 200),
        Drops = new("drops", "Dropped out, per day", "", 3, 5, true),
        Faults = new("faults", "Errors it reported, per day", "", 3, 5, true);

    public static readonly IReadOnlyList<TrendKind> All = [Reply, Unanswered, Backlog, Errors, Memory, Drops, Faults];
    /// <summary>The kind of a key such as <c>reply:1a2b3c4d</c>, or null.</summary>
    public static TrendKind? Of(string key) => All.FirstOrDefault(k => k.Id == key.Split(':', 2)[0]);

    internal string Say(double v) => (v >= 100 || v == Math.Floor(v) ? Math.Round(v) : Math.Round(v, 1)).ToString("#,0.#", CultureInfo.InvariantCulture) + (Unit.Length == 0 ? "" : Unit == "%" ? "%" : " " + Unit);
}

/// <summary>What is usual, from the days before.</summary>
/// <param name="Usual">The median.</param>
/// <param name="Limit">Above this it is out of the ordinary.</param>
/// <param name="Days">How many days there were to learn from.</param>
public sealed record TrendBaseline(double Usual, double Limit, int Days);

/// <summary>Robust statistics: a median and the median distance from it, so a few bad hours don't move what counts as usual.</summary>
public static class TrendMath
{
    /// <summary>Nothing is judged with fewer days than this to compare with.</summary>
    public const int MinDays = 7;
    /// <summary>How many (robust) standard deviations above the usual value still count as noise.</summary>
    public const double Sigmas = 6;

    public static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? double.NaN : v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }

    /// <summary>What is usual, or null when there are too few days to say.</summary>
    /// <param name="before">Values of earlier days, each with its day.</param>
    public static TrendBaseline? Baseline(TrendKind kind, IReadOnlyCollection<(DateOnly Day, double Value)> before)
    {
        var days = before.Select(b => b.Day).Distinct().Count();
        if (days < MinDays) return null;
        var usual = Median(before.Select(b => b.Value));
        var spread = 1.4826 * Median(before.Select(b => Math.Abs(b.Value - usual)));   // equals the standard deviation when the values are spread normally
        return new(usual, Math.Max(usual + Sigmas * spread, Math.Max(usual * kind.Ratio, usual + kind.Rise)), days);
    }

    /// <summary>
    /// Whether the values of seven days in a row climb steadily: nearly every later day is above every earlier one, and the week adds at least a quarter and <paramref name="rise"/>.
    /// A slow leak moves what is usual along with it, so comparing with the days before never finds it.
    /// </summary>
    public static bool Climbs(IReadOnlyList<double> days, double rise)
    {
        if (days.Count < MinDays) return false;
        int up = 0, down = 0;
        for (var i = 0; i < days.Count; i++) for (var j = i + 1; j < days.Count; j++) if (days[j] > days[i]) up++; else if (days[j] < days[i]) down++;
        return (up - down) >= 0.8 * days.Count * (days.Count - 1) / 2 && days[^1] - days[0] >= Math.Max(rise, days[0] / 4);
    }
}

/// <summary>The summary of one day for one measurement: a value for each hour that had enough to go by.</summary>
/// <param name="Tag">What it belongs to: the program's file or the watch's target. Values of another one say nothing about this one.</param>
internal sealed class TrendDay
{
    public DateOnly Date { get; set; }
    public string Key { get; set; } = "";
    public string Tag { get; set; } = "";
    /// <summary>By hour of the day (0 to 23).</summary>
    public SortedDictionary<int, double> Hours { get; set; } = new();
    /// <summary>Hours that were out of the ordinary: they are left out of what is usual.</summary>
    public HashSet<int> Odd { get; set; } = new();
    [JsonIgnore] public double Median => TrendMath.Median(Hours.Values);
}

/// <summary>What is known of one measurement beside its days.</summary>
internal sealed class TrendState
{
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The last hour that had a value, in the processor's time zone.</summary>
    public DateTime Last { get; set; }
    public double Value { get; set; }
    /// <summary>Judged hours in a row that were out of the ordinary, or weren't.</summary>
    public int Odd { get; set; }
    public int Calm { get; set; }
    /// <summary>Only what came after this counts as usual: a person said that things are different now.</summary>
    public DateTime? From { get; set; }
    public TrendWarning? Warning { get; set; }
}

/// <summary>A warning that is on.</summary>
/// <param name="Text">What got worse, in a sentence. The names in it come from people at the site.</param>
public sealed record TrendWarning(DateTimeOffset Since, double Usual, double Value, string Text);

internal sealed class TrendFile
{
    public List<TrendDay> Days { get; set; } = new();
    public Dictionary<string, TrendState> States { get; set; } = new();
}

public sealed record TrendPoint(DateOnly Date, double Value);

/// <summary>One measurement as it is shown.</summary>
/// <param name="State"><c>warning</c>, <c>usual</c> or <c>learning</c> (too few days to say).</param>
/// <param name="Value">The last hour that had a value, or the last day for what is counted per day.</param>
/// <param name="Usual">What is usual at that time of day, or null while learning.</param>
/// <param name="LearnedDays">Of the <see cref="TrendMath.MinDays"/> that are needed.</param>
/// <param name="Days">The middle value of each of the last days; days without one aren't there.</param>
public sealed record TrendView(string Key, string Kind, string Label, string Name, string Unit, string State, string Text, double? Value, DateTimeOffset? At, double? Usual, double? Limit, int LearnedDays,
    DateTimeOffset? Since, IReadOnlyList<TrendPoint> Days);
