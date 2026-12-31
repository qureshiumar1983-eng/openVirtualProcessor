using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Stability;

/// <summary>What a soak test may find and still pass. Growth is what is left after warming up (see <see cref="SoakVerdict"/>).</summary>
public sealed record SoakLimits
{
    public double MemoryGrowthMb { get; init; } = 30;
    public int HandleGrowth { get; init; } = 25;
    public int ThreadGrowth { get; init; } = 5;
    public int TimerGrowth { get; init; } = 25;
    /// <summary>Events waiting for the slot's thread at once.</summary>
    public int Backlog { get; init; } = MetricsSampler.QueueBacklog;
    /// <summary>One event's real time on the slot's thread.</summary>
    public int SlowestEventMs { get; init; } = 1000;
    /// <summary>How long a panel may have to wait for the program, on the program's clock.</summary>
    public int SlowestAnswerMs { get; init; } = 1000;
    /// <summary>Exceptions, signals that flicker and broken rules.</summary>
    public int Faults { get; init; }

    internal void Validate()
    {
        void In(string name, double v, double max) { if (!(v >= 0 && v <= max)) throw new ArgumentException($"limits.{name} is a number from 0 to {max.ToString(CultureInfo.InvariantCulture)}."); }
        In("memoryGrowthMb", MemoryGrowthMb, 1_000_000); In("handleGrowth", HandleGrowth, 1_000_000); In("threadGrowth", ThreadGrowth, 100_000); In("timerGrowth", TimerGrowth, 1_000_000);
        In("backlog", Backlog, 10_000_000); In("slowestEventMs", SlowestEventMs, 600_000); In("slowestAnswerMs", SlowestAnswerMs, 600_000); In("faults", Faults, SlotDrive.MaxFaults);
    }
}

/// <summary>How a room is used during a soak test: a file people can keep, share and change.</summary>
public sealed record SoakScenario
{
    public const int MaxDays = 60, MaxPanels = 100, MaxMinutesLimit = 600, MaxLength = 64 * 1024;

    public string Name { get; init; } = "";
    /// <summary>How many days of the program's time.</summary>
    public double Days { get; init; } = 3;
    /// <summary>How many people press at once, each on a panel of their own.</summary>
    public int Panels { get; init; } = 3;
    /// <summary>What each of them does in an hour of the working day, and outside it.</summary>
    public double ActionsPerHour { get; init; } = 60;
    public double QuietActionsPerHour { get; init; } = 1;
    public IReadOnlyList<DayOfWeek> WorkDays { get; init; } = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
    public TimeOnly WorkFrom { get; init; } = new(8, 0);
    public TimeOnly WorkTo { get; init; } = new(18, 0);
    /// <summary>How often in a day a panel, or a simulator, drops off for <see cref="DropMinutes"/>.</summary>
    public double PanelDropsPerDay { get; init; }
    public double DeviceDropsPerDay { get; init; }
    public double DropMinutes { get; init; } = 5;
    /// <summary>The same seed on the same program does the same. Null: a new one.</summary>
    public int? Seed { get; init; }
    /// <summary>The date and time the program sees at the start. Null: midnight of the coming Monday.</summary>
    public DateTime? StartAt { get; init; }
    /// <summary>As in random testing: only these controls, never those, and what must hold.</summary>
    public IReadOnlyList<string>? Controls { get; init; }
    public IReadOnlyList<string>? Exclude { get; init; }
    public IReadOnlyList<string>? Rules { get; init; }
    public SoakLimits Limits { get; init; } = new();
    /// <summary>After this much real time the test ends with what it has.</summary>
    public int MaxMinutes { get; init; } = 30;

    public static readonly JsonSerializerOptions Json = new(IntegrationFiles.Json)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a scenario file. Nothing in it: the usual one.</summary>
    /// <exception cref="ArgumentException">It can't be read; the message says where.</exception>
    public static SoakScenario Parse(string? text) => Read<SoakScenario>(text, "scenario");

    internal static T Read<T>(string? text, string what) where T : new()
    {
        if (string.IsNullOrWhiteSpace(text)) return new();
        if (text.Length > MaxLength) throw new ArgumentException($"The {what} is too long.");
        try { return JsonSerializer.Deserialize<T>(text, Json) ?? new(); }
        catch (JsonException e) { throw new ArgumentException($"The {what} can't be read{(e.Path is { Length: > 2 } p ? $" at {p[2..]}" : "")}{(e.LineNumber is { } l ? $" (line {l + 1})" : "")}. {(e.Message.Contains("could not be mapped") ? "There's no such setting." : "Is it valid JSON, and the value of the right kind?")}"); }
    }

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public SoakScenario Validated()
    {
        static void In(string name, double v, double min, double max) { if (!(v >= min && v <= max)) throw new ArgumentException(FormattableString.Invariant($"{name} is a number from {min} to {max}.")); }
        if ((Name ?? "").Length > 100) throw new ArgumentException("The name is longer than 100 characters.");
        In("days", Days, 0.01, MaxDays); In("panels", Panels, 1, MaxPanels); In("actionsPerHour", ActionsPerHour, 0, 3600); In("quietActionsPerHour", QuietActionsPerHour, 0, 3600);
        In("panelDropsPerDay", PanelDropsPerDay, 0, 200); In("deviceDropsPerDay", DeviceDropsPerDay, 0, 200); In("dropMinutes", DropMinutes, 0.1, 1440); In("maxMinutes", MaxMinutes, 1, MaxMinutesLimit);
        if (WorkFrom >= WorkTo) throw new ArgumentException("workFrom has to be before workTo.");
        if (Controls?.Count > 500 || Exclude?.Count > 500) throw new ArgumentException("At most 500 names in controls and exclude.");
        if (StartAt is { Year: < 2000 or > 2099 }) throw new ArgumentException("startAt is a date from 2000 to 2099.");
        var limits = Limits ?? new();
        limits.Validate();
        FuzzRule.ParseAll(Rules);
        var today = DateTime.Today;
        return this with
        {
            Name = Name ?? "", WorkDays = (WorkDays ?? []).Distinct().ToList(), Limits = limits, Seed = Seed ?? System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue),
            StartAt = StartAt ?? today.AddDays(((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7)
        };
    }

    /// <summary>How many actions an hour one person does at this moment, and until when that is so.</summary>
    public (double PerHour, DateTime Until) RateAt(DateTime t)
    {
        var day = t.Date;
        if (!WorkDays.Contains(t.DayOfWeek)) return (QuietActionsPerHour, day.AddDays(1));
        var (from, to) = (day + WorkFrom.ToTimeSpan(), day + WorkTo.ToTimeSpan());
        return t < from ? (QuietActionsPerHour, from) : t < to ? (ActionsPerHour, to) : (QuietActionsPerHour, day.AddDays(1));
    }

    /// <summary>When the next action after <paramref name="t"/> comes: at random, on average as often as the hour asks for. Null: not before the end.</summary>
    public DateTime? Next(DateTime t, DateTime end, Random random)
    {
        while (t < end)
        {
            var (rate, until) = RateAt(t);
            if (rate > 0)
            {
                var at = t.AddMilliseconds(1 + random.NextDouble() * 2 * 3_600_000 / rate);
                if (at < until) return at < end ? at : null;
            }
            t = until;
        }
        return null;
    }
}
