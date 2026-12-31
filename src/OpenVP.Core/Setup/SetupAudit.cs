using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.Setup;

/// <summary>Something a room, or OpenVP as a whole, should have.</summary>
/// <param name="Severity"><c>high</c>, <c>medium</c> or <c>low</c>.</param>
/// <param name="Title">What is wrong when it is missing.</param>
/// <param name="Why">Why it matters, for somebody who doesn't know OpenVP.</param>
/// <param name="Whole">It is about OpenVP as a whole, not one room.</param>
/// <param name="Page">Where it is set up; <c>{slot}</c> stands for the slot.</param>
public sealed record SetupTopic(string Id, string Severity, string Title, string Why, string Page, bool Whole = false)
{
    public const string High = "high", Medium = "medium", Low = "low";
    /// <summary>Only the hub can tell: it knows what the other sites run.</summary>
    public const string OldVersion = "openvp-version";

    /// <summary>All of them, the worst first.</summary>
    public static readonly IReadOnlyList<SetupTopic> All =
    [
        new(SetupChecks.DiskSpaceId, High, "The disk is nearly full", "When it is full, OpenVP can't save settings, logs or backups any more, and programs that write files fail.", "backup.html", true),
        new(SetupChecks.BackupsId, High, "No good daily backup", "If this computer breaks, every program and setting is gone and has to be made again by hand.", "backup.html#backups", true),
        new(SetupChecks.AlertRoutesId, High, "Nobody hears about problems", "The room can be broken for days before anybody notices, usually at the start of a meeting.", "alerts.html"),
        new(SetupChecks.CertificateId, High, "The certificate runs out", "After that day browsers refuse or warn about OpenVP's pages and panels over https.", "security.html#https", true),
        new(SetupChecks.NightlyCheckId, Medium, "No check runs by itself", "A check at night finds what broke before the first meeting does.", "health.html"),
        new(SetupChecks.RecentGreenId, Medium, "The last checks didn't pass", "Until a check has passed lately, nobody knows whether the room works.", "health.html"),
        new(SetupChecks.CrashPolicyId, Medium, "A crashed program stays stopped", "The room is dead until somebody starts the program by hand.", "/#slot:{slot}"),
        new(SetupChecks.KnownGoodId, Medium, "No known-good version to go back to", "When a new version of the program breaks the room, there is no version of which everybody knows that it works.", "versions.html?slot={slot}"),
        new(SetupChecks.DeviceWatchesId, Medium, "No device is watched", "Nobody notices when a display or a DSP stops answering until somebody needs it.", "devices.html?slot={slot}#watch"),
        new(SetupChecks.OwnersId, Medium, "Something acts by itself for nobody", "It was set up before OpenVP kept for whom it runs, so it goes on even when that person has left or lost their permissions.", "schedules.html"),
        new(OldVersion, Medium, "An older OpenVP than other sites", "It lacks fixes that your other sites have.", "", true),
        new(SetupChecks.RoomModelId, Low, "No confirmed room model", "Without it OpenVP can't say in plain words what the room does, count hours and faults, or suggest checks.", "room.html?slot={slot}"),
        new(SetupChecks.FlightRecorderId, Low, "The flight recorder is off", "When something goes wrong, there is no record of the minutes before it.", "flight.html?slot={slot}")
    ];

    public static SetupTopic? Of(string id) => All.FirstOrDefault(t => t.Id == id);
}

/// <summary>Something that is missing now, or of which OpenVP can't tell.</summary>
/// <param name="State"><c>missing</c> or <c>unknown</c>.</param>
/// <param name="Text">How it is, in a sentence or two. Names of checks in it come from people at the site.</param>
/// <param name="Page">Where to set it up.</param>
/// <param name="Fix">What can be done with one click, because it acts on nothing in the room: <c>flight-recorder-on</c>, <c>crash-restart</c>, <c>backup-on</c>, <c>backup-now</c>, <c>nightly-check</c>; or null.</param>
public sealed record SetupGap(string Id, string Severity, string Title, string Why, string State, string Text, IReadOnlyList<string> Missing, string Page, string? Fix);

/// <param name="Fine">What is set up, by the names in <see cref="SetupChecks"/>.</param>
public sealed record SetupRoom(int Slot, string Name, string? Program, IReadOnlyList<SetupGap> Gaps, IReadOnlyList<string> Fine);

/// <param name="Version">The OpenVP that runs. It doesn't look on the internet for a newer one; the hub compares it with the other sites.</param>
public sealed record SetupReport(DateTimeOffset Time, string Version, IReadOnlyList<SetupGap> Whole, IReadOnlyList<SetupRoom> Rooms);

/// <summary>Where the audit looks. What isn't given is left out, except alerts and backups, which then count as missing.</summary>
public sealed record SetupSources(RoomCheckService Checks)
{
    public string Version { get; init; } = "";
    public RoomModels? Rooms { get; init; }
    public KnownGoodService? KnownGood { get; init; }
    public FlightRecorder? Flight { get; init; }
    public Func<IEnumerable<ScheduleDef>>? Schedules { get; init; }
    public Func<BackupSettings>? Backups { get; init; }
    public Func<AlertConfig>? AlertConfig { get; init; }
    public Func<IEnumerable<AlertView>>? AlertHistory { get; init; }
    public Func<HttpsSettings>? Https { get; init; }
    public Func<long?>? FreeDiskMb { get; init; }
    public Func<int, string>? Name { get; init; }
    /// <summary>What acts by itself with nobody named for it, in a slot, or in none (null).</summary>
    public Func<int?, IReadOnlyList<string>>? Unowned { get; init; }
}

/// <summary>
/// The setup audit (docs/setup-audit.md): what each room with a program lacks, worst first, from the same <see cref="SetupChecks"/> as the commissioning gate. No score. It only
/// looks, when somebody asks. Not for a slot's thread: it reads files.
/// </summary>
public sealed class SetupAudit(Processor processor, SetupSources from, Func<DateTimeOffset>? clock = null)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _gate = new();
    private (DateTimeOffset At, SetupReport Report)? _last;

    /// <param name="slots">Which slots to look at; null means all. Those without a program are left out.</param>
    public SetupReport Get(Func<int, bool>? slots = null)
    {
        var now = _clock();
        var config = from.AlertConfig?.Invoke();
        var history = from.AlertHistory?.Invoke().ToList() ?? [];
        var schedules = from.Schedules?.Invoke().ToList() ?? [];
        var whole = new List<SetupResult?>
        {
            from.FreeDiskMb?.Invoke() is { } free ? SetupChecks.DiskSpace(free, config?.Settings.DiskLowMb ?? 0) : null,
            from.Backups == null ? new(SetupChecks.BackupsId, SetupState.Missing, "Backups aren't available.", ["Backups"]) : SetupChecks.Backups(from.Backups(), now),
            from.Https is { } https ? SetupChecks.Certificate(https(), now) : null,
            from.Unowned?.Invoke(null) is { } loose ? SetupChecks.Owners(loose) : null
        };
        var rooms = processor.Slots.Where(s => s.Runtime != null && slots?.Invoke(s.Number) != false).Select(s => RoomOf(s, config, history, schedules)).ToList();
        return new(now, from.Version, Gaps(whole.OfType<SetupResult>(), null), rooms);
    }

    private SetupRoom RoomOf(ProgramSlot slot, AlertConfig? config, List<AlertView> history, List<ScheduleDef> schedules)
    {
        var n = slot.Number;
        var checks = from.Checks.Store.List(n);
        var found = new List<SetupResult>
        {
            config == null ? new(SetupChecks.AlertRoutesId, SetupState.Missing, "Alerts are switched off on this OpenVP.", ["Alerts"]) : SetupChecks.AlertRoutes(config, n, history),
            SetupChecks.NightlyCheck(n, checks, schedules), SetupChecks.CrashPolicy(slot.Settings.Crash), SetupChecks.Watches(slot.Io.DeviceWatches)
        };
        // With no check at all, that is what is missing; that none has passed goes without saying.
        if (checks.Any(c => c.Enabled)) found.Add(SetupChecks.RecentGreen(from.Checks.Health(n)));
        if (from.KnownGood != null) found.Add(SetupChecks.KnownGood(from.KnownGood.Status(n)));
        if (from.Rooms != null) found.Add(SetupChecks.RoomModel(from.Rooms.Get(n)));
        if (from.Flight != null) found.Add(SetupChecks.FlightRecorder(from.Flight.Settings(n)));
        if (from.Unowned != null) found.Add(SetupChecks.Owners(from.Unowned(n)));
        return new(n, from.Name?.Invoke(n) is { Length: > 0 } name ? name : $"Slot {n}", slot.Runtime?.ProgramName, Gaps(found, n), found.Where(f => f.Ok).Select(f => f.Id).ToList());
    }

    private List<SetupGap> Gaps(IEnumerable<SetupResult> found, int? slot)
    {
        var by = found.Where(f => !f.Ok).ToDictionary(f => f.Id);
        return SetupTopic.All.Where(t => by.ContainsKey(t.Id)).Select(t =>
        {
            var f = by[t.Id];
            return new SetupGap(t.Id, t.Severity, t.Title, t.Why, f.State == SetupState.Unknown ? "unknown" : "missing", f.Text, f.Missing, t.Page.Replace("{slot}", slot?.ToString() ?? ""), FixOf(f));
        }).ToList();
    }

    private string? FixOf(SetupResult f) => f.Id switch
    {
        SetupChecks.FlightRecorderId => "flight-recorder-on",
        SetupChecks.CrashPolicyId => "crash-restart",
        SetupChecks.NightlyCheckId => "nightly-check",
        SetupChecks.BackupsId when from.Backups != null => from.Backups().Enabled ? "backup-now" : "backup-on",
        _ => null
    };

    /// <summary>For the hub: the names of what is missing in a slot, or for OpenVP as a whole (null). At most a minute old, because the hub link asks often.</summary>
    public IReadOnlyList<string> Lacks(int? slot)
    {
        SetupReport r;
        lock (_gate)
        {
            var now = _clock();
            if (_last is not { } had || now < had.At || now - had.At >= Fresh) _last = had = (now, Get());
            r = had.Report;
        }
        var gaps = slot is { } n ? r.Rooms.FirstOrDefault(x => x.Slot == n)?.Gaps : r.Whole;
        return gaps?.Where(g => g.State == "missing").Select(g => g.Id).ToList() ?? [];
    }
}
