using System.Globalization;

namespace OpenVP.Core.Ops;

/// <summary>The part of the day in which a scheduled check may press things: 22:00 to 06:00. It may cross midnight. Wall-clock times in the processor's time zone.</summary>
public sealed record QuietWindow(TimeOnly From, TimeOnly To)
{
    /// <summary>In a check: no window, whatever the general setting is.</summary>
    public const string Any = "any";

    /// <summary>Reads "22:00-06:00". Throws <see cref="ArgumentException"/>.</summary>
    public static QuietWindow Parse(string text)
    {
        var p = text.Split('-', '–');
        if (p.Length != 2 || !Time(p[0], out var from) || !Time(p[1], out var to)) throw new ArgumentException("Enter the quiet window as two times, for example 22:00-06:00.");
        return from != to ? new QuietWindow(from, to) : throw new ArgumentException("The quiet window can't begin and end at the same time.");
    }

    private static bool Time(string s, out TimeOnly t) => TimeOnly.TryParseExact(s.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out t);

    /// <summary>A setting as it is kept: null for none, <see cref="Any"/>, or the two times.</summary>
    internal static string? Tidy(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().Equals(Any, StringComparison.OrdinalIgnoreCase) ? Any : Parse(text).ToSetting();

    /// <summary>The window a setting stands for. Null for none, and for one that can't be read (a file edited by hand).</summary>
    internal static QuietWindow? Of(string? setting)
    {
        try { return Tidy(setting) is { } s && s != Any ? Parse(s) : null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>The window that is open at this moment, or else the next one.</summary>
    public (DateTimeOffset Start, DateTimeOffset End) At(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var d = -1; ; d++)
        {
            var start = CronExpression.InstantOf(today.AddDays(d) + From.ToTimeSpan(), zone);
            var end = CronExpression.InstantOf(today.AddDays(To < From ? d + 1 : d) + To.ToTimeSpan(), zone);
            if (end > now && end > start) return (start, end);
        }
    }

    public string ToSetting() => $"{From.ToString("HH:mm", CultureInfo.InvariantCulture)}-{To.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    public override string ToString() => ToSetting().Replace("-", " to ");
}
