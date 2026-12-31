using System.Text.Json.Serialization;

namespace OpenVP.Core.SelfHealing;

/// <summary>Whether OpenVP fixes a room by itself: not at all, only saying what it would do, or for real.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SelfHealMode>))]
public enum SelfHealMode { Off, DryRun, On }

/// <summary>A playbook that a person allowed to run by itself in one slot, as it was when they looked at it.</summary>
/// <param name="Fingerprint">Of the playbook's steps, and of how devices are switched when it does that. When either changes, a person has to look again.</param>
/// <param name="InUseSteps">Steps that may also be done while somebody may be using the room. Never a restart or a power cycle.</param>
public sealed record SelfHealPlaybook(string Id, string Fingerprint, IReadOnlyList<string> InUseSteps, string By, DateTimeOffset At);

/// <summary>What a slot may do by itself. Kept outside the slot's folder, so that no snapshot, import or copied slot ever switches it on.</summary>
public sealed record SelfHealSettings
{
    public const int HardPerHour = 4, HardPerDay = 12, HardPerIncident = 5, LeastIdle = 5, MostIdle = 720;

    public SelfHealMode Mode { get; init; } = SelfHealMode.Off;
    /// <summary>Things done in the slot in any hour, any 24 hours, and for one alert. Reaching one stops it until a person has looked.</summary>
    public int MaxPerHour { get; init; } = 2;
    public int MaxPerDay { get; init; } = 6;
    public int MaxPerIncident { get; init; } = 3;
    /// <summary>No panel may have been touched for this long.</summary>
    public int IdleMinutes { get; init; } = 30;
    public IReadOnlyList<SelfHealPlaybook> Playbooks { get; init; } = [];
    public string? By { get; init; }
    public DateTimeOffset? At { get; init; }
    /// <summary>Whose rights it uses; null when it was saved before that was kept.</summary>
    public Security.Author? Author { get; init; }
    /// <summary>Why OpenVP switched it off, until a person saves it again.</summary>
    public string? OffReason { get; init; }

    internal SelfHealSettings Checked()
    {
        static int In(int v, int min, int max, string what) => v >= min && v <= max ? v : throw new ArgumentException($"{what} must be {min} to {max}.");
        In(MaxPerHour, 1, HardPerHour, "The limit per hour"); In(MaxPerDay, 1, HardPerDay, "The limit per day"); In(MaxPerIncident, 1, HardPerIncident, "The limit per alert"); In(IdleMinutes, LeastIdle, MostIdle, "The quiet time in minutes");
        return Enum.IsDefined(Mode) ? this : throw new ArgumentException("The mode is off, dryRun or on.");
    }
}

/// <summary>A playbook someone wants to allow, at the version they have looked at.</summary>
public sealed record SelfHealChoice(string Id, int Version, IReadOnlyList<string>? InUseSteps = null);

/// <summary>Why it stopped in a slot. It stays so until a person starts it again.</summary>
public sealed record SelfHealStop(DateTimeOffset At, string Why, string? By = null);

/// <summary>What came of one alert.</summary>
/// <param name="Outcome"><c>fixed</c>, <c>stopped</c> (it failed or reached a limit), <c>dry-run</c> or <c>left</c> (it wasn't tried).</param>
/// <param name="Text">What happened, in sentences.</param>
/// <param name="Steps">What was done, or would have been.</param>
public sealed record SelfHealRecord(string Id, DateTimeOffset Time, DateTimeOffset Ended, string Alert, string? Playbook, string Outcome, string Text, IReadOnlyList<string> Steps);

/// <summary>An alert that is being worked on or waits.</summary>
public sealed record SelfHealNow(string Alert, string? Playbook, bool Running, bool DryRun, DateTimeOffset Since, string? Waiting, string? SessionId);

/// <summary>A playbook that could run by itself in the slot, for the page.</summary>
/// <param name="Changed">It was allowed, but it (or how a device is switched) has changed since, so it isn't used until someone allows it again.</param>
public sealed record SelfHealCandidate(string Id, string Title, int Version, IReadOnlyList<string> AlertKinds, bool Allowed, bool Changed, string? By, IReadOnlyList<SelfHealStep> Steps);
/// <param name="MayInUse">Whether it can be allowed while the room is in use at all.</param>
public sealed record SelfHealStep(string Id, string Text, string Do, string? Control, string Risk, bool MayInUse, bool InUse);

public sealed record SelfHealView(int Slot, SelfHealSettings Settings, SelfHealStop? Stopped, string? Problem, int LastHour, int LastDay, IReadOnlyList<SelfHealNow> Now, IReadOnlyList<SelfHealRecord> History, IReadOnlyList<SelfHealCandidate> Playbooks)
{
    /// <summary>Why it won't restart the program or a device by itself in this room, whatever is allowed; or null.</summary>
    public string? CantTell { get; init; }
}
