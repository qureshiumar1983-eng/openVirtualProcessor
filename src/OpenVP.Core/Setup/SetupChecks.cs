using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.Setup;

/// <summary><see cref="Unknown"/>: OpenVP can't tell, which is not the same as fine.</summary>
public enum SetupState { Ok, Missing, Unknown }

/// <summary>Whether one thing is set up for a room.</summary>
/// <param name="Id">One of the names in <see cref="SetupChecks"/>.</param>
/// <param name="Text">How it is, in a sentence or two for a person. Names no channels, folders or other slots, so any account that sees the slot may read it.</param>
/// <param name="Missing">What is missing, one by one; empty when it is OK.</param>
public sealed record SetupResult(string Id, SetupState State, string Text, IReadOnlyList<string> Missing)
{
    public bool Ok => State == SetupState.Ok;
}

/// <summary>
/// "Is this set up?" for a room, one question at a time. Every check only looks at what it is given and changes nothing. The commissioning gate uses them, and
/// anything else that lists what a room lacks can too.
/// </summary>
public static class SetupChecks
{
    public const string NightlyCheckId = "nightly-check", RecentGreenId = "recent-green", BackupsId = "backups", AlertRoutesId = "alert-routes", DeviceWatchesId = "device-watches", KnownGoodId = "known-good";
    public const string RoomModelId = "room-model", CrashPolicyId = "crash-policy", FlightRecorderId = "flight-recorder", DiskSpaceId = "disk-space", CertificateId = "certificate", OwnersId = "owners";

    /// <summary>A last backup older than this isn't "backups are on": they run every day.</summary>
    public static readonly TimeSpan BackupMaxAge = TimeSpan.FromHours(48);

    /// <summary>What somebody has to hear about, whatever else the rules send: the kind, how bad it is when it is raised, and what it is in words.</summary>
    public static readonly IReadOnlyList<(string Kind, AlertSeverity Severity, string Words)> MustReachSomebody =
    [
        (AlertKinds.SlotFault, AlertSeverity.Critical, "the program stops with an error"), (AlertKinds.CrashGiveUp, AlertSeverity.Critical, "the program keeps crashing and stays stopped"),
        (AlertKinds.DeviceSilent, AlertSeverity.Warning, "a watched device stops answering"), (AlertKinds.CheckFailed, AlertSeverity.Warning, "a room check fails")
    ];

    private static SetupResult Good(string id, string text) => new(id, SetupState.Ok, text, []);
    private static SetupResult Bad(string id, string text, params string[] missing) => new(id, SetupState.Missing, text, missing.Length == 0 ? [text] : missing);

    /// <summary>A schedule that is on and repeats runs a room check of this slot that is on.</summary>
    public static SetupResult NightlyCheck(int slot, IEnumerable<Ops.RoomCheck> checks, IEnumerable<ScheduleDef> schedules)
    {
        var on = checks.Where(c => c.Enabled).ToDictionary(c => c.Id, c => c.Name);
        if (on.Count == 0) return Bad(NightlyCheckId, "No room check is set up and turned on.");
        var runs = schedules.Where(s => s.Enabled && s.Mode != "once" && s.Action is { Type: ScheduleAction.RunSuite, CheckId: { } id } && s.Action.Slot == slot && on.ContainsKey(id)).Select(s => on[s.Action.CheckId!]).Distinct().ToList();
        return runs.Count == 0 ? Bad(NightlyCheckId, "No schedule runs a room check of this room.") : Good(NightlyCheckId, $"A schedule runs {string.Join(", ", runs.Select(r => $"“{r}”"))}.");
    }

    /// <summary>The slot's room checks are green now.</summary>
    public static SetupResult RecentGreen(SlotHealth health) => health.Status switch
    {
        RoomHealth.Green => Good(RecentGreenId, health.Reason),
        _ => new(RecentGreenId, health.Status == RoomHealth.Red || !health.Checks.Any(c => c.Enabled) ? SetupState.Missing : SetupState.Unknown, health.Reason,
            health.Checks.Where(c => c.Enabled && c.Status != RoomHealth.Green).Select(c => $"“{c.Name}”: {c.Reason}").DefaultIfEmpty(health.Reason).ToList())
    };

    /// <summary>Daily backups are on, and the last one worked and is recent.</summary>
    public static SetupResult Backups(BackupSettings s, DateTimeOffset now) =>
        !s.Enabled ? Bad(BackupsId, "The daily backup is turned off.")
        : s.LastRun is not { } last ? Bad(BackupsId, "The daily backup is on, but none has been made yet.")
        : s.LastOk != true ? Bad(BackupsId, "The daily backup is on, but the last one failed.")
        : (now - last).Duration() > BackupMaxAge ? Bad(BackupsId, "The daily backup is on, but the last one is more than two days old.")
        : Good(BackupsId, "The daily backup is on, and the last one worked.");

    /// <summary>
    /// For each of <see cref="MustReachSomebody"/> a rule sends this slot's alerts somewhere other than the desktop of the OpenVP computer, and the last message that
    /// went that way (an alert, a report or a test) arrived.
    /// </summary>
    /// <param name="history">The alert history, where the deliveries are.</param>
    public static SetupResult AlertRoutes(AlertConfig config, int slot, IEnumerable<AlertView> history)
    {
        var last = history.SelectMany(a => a.Deliveries).Where(d => d.Status is "sent" or "failed").GroupBy(d => d.ChannelId).ToDictionary(g => g.Key, g => g.MaxBy(d => d.Time)!.Status == "sent");
        List<string> nowhere = [], unproven = [], failing = [];
        foreach (var (kind, severity, words) in MustReachSomebody)
        {
            var ways = config.Rules.Where(r => r.Enabled && severity >= r.MinSeverity && (r.Kinds.Length == 0 || r.Kinds.Contains(kind)) && (r.Slots.Length == 0 || r.Slots.Contains(slot)))
                .SelectMany(r => r.Channels).Distinct().Where(id => config.Channel(id) is { Enabled: true, Type: not "desktop" }).ToList();
            if (ways.Count == 0) nowhere.Add(words);
            else if (!ways.Any(w => last.GetValueOrDefault(w))) (ways.Any(last.ContainsKey) ? failing : unproven).Add(words);
        }
        if (nowhere.Count + unproven.Count + failing.Count == 0) return Good(AlertRoutesId, "Alerts of this room go to somebody, and the last message arrived.");
        var text = nowhere.Count > 0 ? $"Nobody is told when {string.Join(", or when ", nowhere)}. A notification on the OpenVP computer's own screen doesn't count."
            : failing.Count > 0 ? "Alerts are sent, but the last message didn't arrive." : "Alerts would be sent, but no message has gone out that way yet. Send a test.";
        return new(AlertRoutesId, SetupState.Missing, text, nowhere.Select(w => $"Nobody is told when {w}.").Concat(failing.Select(w => $"The last message that way didn't arrive: when {w}."))
            .Concat(unproven.Select(w => $"Not tried yet: when {w}.")).ToList());
    }

    /// <summary>At least one device is watched.</summary>
    public static SetupResult Watches(DeviceWatches watches)
    {
        var on = watches.All.Count(w => w.Watch.Enabled);
        if (on == 0) return Bad(DeviceWatchesId, "No device is watched, so nobody notices when one stops answering.");
        return Good(DeviceWatchesId, on == 1 ? "1 device is watched." : $"{on} devices are watched.");
    }

    /// <summary>The version that is loaded is the known-good one.</summary>
    public static SetupResult KnownGood(KnownGoodStatus s) =>
        s.Mark == null || s.Version == null ? Bad(KnownGoodId, "No version of the program is marked known-good.")
        : s.LoadedVersion == null ? new(KnownGoodId, SetupState.Unknown, $"A version is marked known-good, but OpenVP can't tell whether it is the one that is loaded: {s.LoadedUnknown}.", ["Whether the loaded version is the known-good one"])
        : s.LoadedVersion != s.Mark.VersionId ? Bad(KnownGoodId, "Another version than the one that is loaded is marked known-good.")
        : Good(KnownGoodId, s.Mark.How == KnownGoodMark.ByCheck ? $"The loaded version is the known-good one: “{s.Mark.CheckName}” passed with it." : $"The loaded version is the known-good one, marked by {s.Mark.Who}.");

    // ------------------------------------------------------------------ not on the commissioning list

    /// <summary>A certificate with fewer days left than this needs somebody; Let's Encrypt ones renew themselves 30 days ahead, so one that is this late didn't.</summary>
    public const int CertificateDays = 21;

    /// <summary>There is a room model, and a person has confirmed something in it.</summary>
    public static SetupResult RoomModel(RoomModel? model)
    {
        if (model == null || model.Empty) return Bad(RoomModelId, "The room has no room model.");
        var all = model.AllRoles().Select(r => r.Role.Origin.Confirmed).Concat(model.DeviceList.Select(d => d.Origin.Confirmed)).ToList();
        var open = all.Count(c => !c);
        return open == all.Count ? Bad(RoomModelId, "There is a room model, but nobody has confirmed anything in it.")
            : open > 0 ? Bad(RoomModelId, $"{open} of the {all.Count} things in the room model haven't been confirmed.") : Good(RoomModelId, "The room model is confirmed.");
    }

    /// <summary>A program that crashes is started again.</summary>
    public static SetupResult CrashPolicy(CrashPolicy p) => p.Mode == Core.CrashPolicy.Stop ? Bad(CrashPolicyId, "When the program crashes, it stays stopped.")
        : Good(CrashPolicyId, p.Mode == Core.CrashPolicy.Limited ? $"When the program crashes, it is started again, up to {p.MaxRestarts} times in {p.WindowMinutes} minutes." : "When the program crashes, it is started again.");

    /// <summary>Everything that acts by itself runs for somebody. What was set up before OpenVP kept that goes on, whoever has left since.</summary>
    /// <param name="unowned">What runs for nobody, in a few words each.</param>
    public static SetupResult Owners(IReadOnlyList<string> unowned) => unowned.Count == 0 ? Good(OwnersId, "Everything that acts by itself runs for somebody whose permissions are looked at each time.")
        : new(OwnersId, SetupState.Missing, $"Nobody is named for {string.Join(", ", unowned.Take(5))}{(unowned.Count > 5 ? $" and {unowned.Count - 5} more" : "")}. Look at each and save it again (a deploy: pause and resume it): then it runs for you, and stops when you may not do that any more.", unowned);

    /// <summary>The flight recorder is on.</summary>
    public static SetupResult FlightRecorder(FlightSettings s) => s.Enabled ? Good(FlightRecorderId, "The flight recorder is on.") : Bad(FlightRecorderId, "The flight recorder is off.");

    /// <summary>There is room on the drive with the data folder: more than the alert's limit, or than 1 GB when that alert is off.</summary>
    public static SetupResult DiskSpace(long freeMb, int alertMb)
    {
        var limit = alertMb > 0 ? alertMb : 1000;
        return freeMb < limit ? Bad(DiskSpaceId, $"Only {freeMb.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)} MB are free on the drive with OpenVP's data.") : Good(DiskSpaceId, "There is enough free space.");
    }

    /// <summary>The https certificate is good for some weeks. Null when https is off: then there is nothing to run out.</summary>
    public static SetupResult? Certificate(HttpsSettings s, DateTimeOffset now)
    {
        if (!s.Enabled) return null;
        if (s.NotAfter is not { } end) return Bad(CertificateId, "HTTPS is on, but there is no certificate.");
        var day = end.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return end <= now ? Bad(CertificateId, $"The certificate ran out on {day}.")
            : (end - now).TotalDays < CertificateDays ? Bad(CertificateId, $"The certificate runs out on {day}.{(s.Source == "acme" ? " It should have been renewed by itself by now." : "")}") : Good(CertificateId, $"The certificate is good until {day}.");
    }
}
