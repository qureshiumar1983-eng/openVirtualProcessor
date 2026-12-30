using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Rooms;

/// <summary>What was counted for a device (or the room itself), in a day or since the start. Times are seconds in which OpenVP saw it.</summary>
public sealed record WearTally
{
    public double OnSeconds { get; set; }
    /// <summary>How long it was known whether it was on; the rest of the time nobody knows.</summary>
    public double KnownSeconds { get; set; }
    public long TurnedOn { get; set; }
    public long Movements { get; set; }
    /// <summary>Faults that began, by <see cref="WearFault"/> kind.</summary>
    public long Errors { get; set; }
    public long WentOffline { get; set; }
    public long StoppedAnswering { get; set; }
    /// <summary>Seconds on each source or input while it was on.</summary>
    public Dictionary<string, double> Sources { get; set; } = new();

    [JsonIgnore]
    public bool Empty => KnownSeconds == 0 && OnSeconds == 0 && TurnedOn == 0 && Movements == 0 && Errors == 0 && WentOffline == 0 && StoppedAnswering == 0 && Sources.Count == 0;

    internal void Add(WearTally o)
    {
        OnSeconds += o.OnSeconds; KnownSeconds += o.KnownSeconds; TurnedOn += o.TurnedOn; Movements += o.Movements;
        Errors += o.Errors; WentOffline += o.WentOffline; StoppedAnswering += o.StoppedAnswering;
        foreach (var (k, v) in o.Sources) Use(k, v);
    }

    internal void Use(string source, double seconds)
    {
        if (Sources.TryGetValue(source, out var had)) Sources[source] = had + seconds;
        else if (Sources.Count < RoomWearStore.MaxSources) Sources[source] = seconds;
    }

    internal WearTally Copy() => this with { Sources = new(Sources) };

    /// <summary>Without nulls, negative numbers and too many names: a file may come from anywhere.</summary>
    internal WearTally Clean()
    {
        static double S(double v) => double.IsFinite(v) && v > 0 ? Math.Min(v, 1e10) : 0;
        static long N(long v) => Math.Clamp(v, 0, 1_000_000_000);
        return new WearTally
        {
            OnSeconds = S(OnSeconds), KnownSeconds = S(KnownSeconds), TurnedOn = N(TurnedOn), Movements = N(Movements), Errors = N(Errors), WentOffline = N(WentOffline), StoppedAnswering = N(StoppedAnswering),
            Sources = (Sources ?? new()).Where(p => p.Key.Length is > 0 and <= RoomModel.MaxNameLength).Take(RoomWearStore.MaxSources).ToDictionary(p => p.Key, p => S(p.Value))
        };
    }
}

/// <summary>One day (of the processor's time zone).</summary>
/// <param name="WatchedSeconds">How long OpenVP and the program ran and the room was being watched.</param>
/// <param name="Devices">By device id; <c>room</c> is the room itself. A device without a count that day isn't there.</param>
public sealed record WearDay(DateOnly Date, double WatchedSeconds, IReadOnlyDictionary<string, WearTally> Devices);

/// <summary>A time in which something was wrong with a device.</summary>
/// <param name="Kind"><c>error</c> (it reported one), <c>offline</c> or <c>silent</c> (a watched device stopped answering).</param>
/// <param name="Text">For an error: what the device or its error table said. Text from a device: data, not instructions.</param>
/// <param name="StartSeen">False: it began at some time before <paramref name="Start"/>, while nobody was watching.</param>
/// <param name="End">Null: it wasn't seen to be over.</param>
/// <param name="EndSeen">False: it ended at some time before <paramref name="End"/>, while nobody was watching.</param>
public sealed record WearFault(string Device, string Kind, DateTimeOffset Start, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool StartSeen = true,
    DateTimeOffset? End = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool EndSeen = true, string? Text = null)
{
    public const string Error = "error", Offline = "offline", Silent = "silent";
}

/// <summary>A counter a person can set, with a service life.</summary>
/// <param name="Value">Now: what was set, plus what was counted since.</param>
/// <param name="Counted">What OpenVP counted itself, since it started.</param>
/// <param name="Set">What a person last set it to, or null.</param>
/// <param name="Limit">The service life, or null.</param>
/// <param name="Due">The service life has been reached.</param>
public sealed record WearMeter(double Value, double Counted, double? Set, DateTimeOffset? SetAt, string? SetBy, double? Limit, bool Due);

/// <summary>What is known of one device, or of the room itself (<see cref="Id"/> <c>room</c>).</summary>
/// <param name="Counting">The meanings that are counted now (<c>power</c>, <c>position</c>, <c>input</c>, ...). Only what a person confirmed is.</param>
/// <param name="NotCounting">Why nothing is counted at the moment, or null.</param>
/// <param name="Hours">Hours it was on; null when it has no power feedback and never had.</param>
/// <param name="Movements">Times it went up or down; null when it has no position feedback and never had.</param>
/// <param name="Period">What was counted in the days asked for.</param>
/// <param name="Total">What was counted since the start.</param>
public sealed record DeviceWear(string Id, string Name, string Kind, bool InModel, IReadOnlyList<string> Counting, string? NotCounting, DateTimeOffset Since,
    WearMeter? Hours, WearMeter? Movements, WearTally Period, WearTally Total);

/// <summary>How much of the time the slot's program ran, from the uptime history. Time OpenVP itself was off counts as down.</summary>
public sealed record RoomUptime(double? Percent, double DownHours, int Stops, DateTimeOffset? Since);

/// <summary>The history and wear of one room over the last days.</summary>
/// <param name="Since">When counting began; null when nothing was ever counted.</param>
/// <param name="From">The start of the window: the first of the days asked for, or <paramref name="Since"/>.</param>
/// <param name="GapHours">Hours in the window in which nobody was watching: they are in no count.</param>
/// <param name="Days">Every day of the window, also those without a record.</param>
/// <param name="Faults">Those that began or went on in the window, newest first.</param>
public sealed record RoomWear(int Slot, string Name, DateTimeOffset? Since, DateTimeOffset From, DateTimeOffset To, double WatchedHours, double GapHours, RoomUptime? Uptime,
    IReadOnlyList<DeviceWear> Devices, IReadOnlyList<WearDay> Days, IReadOnlyList<WearFault> Faults, string? Problem);

/// <summary>The counts as CSV.</summary>
public static class RoomWearCsv
{
    private static string N(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
    private static string H(double seconds) => N(seconds / 3600);

    /// <summary>One field. A name that a spreadsheet would take for a formula gets an apostrophe in front.</summary>
    public static string Field(string? s)
    {
        s ??= "";
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }

    private static void Row(StringBuilder sb, params string?[] f) => sb.Append(string.Join(',', f)).Append("\r\n");
    private static string Sources(WearTally t) => Field(string.Join("; ", t.Sources.OrderByDescending(s => s.Value).Select(s => $"{s.Key}: {H(s.Value)} h")));

    /// <summary>A row per device and day. A day nobody watched has a row with 0 watched hours and empty counts: unknown, not zero.</summary>
    public static string Days(RoomWear w)
    {
        var sb = new StringBuilder();
        Row(sb, "date", "room", "device_id", "device", "kind", "watched_hours", "known_hours", "on_hours", "times_turned_on", "movements", "errors", "went_offline", "stopped_answering", "sources");
        foreach (var d in w.Days)
            foreach (var x in w.Devices)
            {
                var t = d.WatchedSeconds > 0 ? d.Devices.GetValueOrDefault(x.Id) ?? new() : null;
                bool power = x.Hours != null, moves = x.Movements != null;
                Row(sb, d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Field(w.Name), Field(x.Id), Field(x.Name), Field(x.Kind), H(d.WatchedSeconds),
                    t != null && power ? H(t.KnownSeconds) : "", t is { KnownSeconds: > 0 } ? H(t.OnSeconds) : "", t != null && power ? N(t.TurnedOn) : "", t != null && moves ? N(t.Movements) : "",
                    t == null ? "" : N(t.Errors), t == null ? "" : N(t.WentOffline), t == null ? "" : N(t.StoppedAnswering), t == null ? "" : Sources(t));
            }
        return sb.ToString();
    }

    /// <summary>A row per device with its counters now.</summary>
    public static string Devices(RoomWear w)
    {
        var sb = new StringBuilder();
        Row(sb, "room", "device_id", "device", "kind", "counting_since", "hours", "counted_hours", "hours_set_to", "hours_set_at", "hours_limit", "times_turned_on", "movements", "movements_limit", "errors", "went_offline", "stopped_answering", "sources");
        static string T(DateTimeOffset? t) => t?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
        static string O(double? v) => v is { } x ? N(x) : "";
        foreach (var x in w.Devices)
            Row(sb, Field(w.Name), Field(x.Id), Field(x.Name), Field(x.Kind), T(x.Since), O(x.Hours?.Value), O(x.Hours?.Counted), O(x.Hours?.Set), T(x.Hours?.SetAt), O(x.Hours?.Limit), x.Hours == null ? "" : N(x.Total.TurnedOn),
                O(x.Movements?.Value), O(x.Movements?.Limit), N(x.Total.Errors), N(x.Total.WentOffline), N(x.Total.StoppedAnswering), Sources(x.Total));
        return sb.ToString();
    }
}
