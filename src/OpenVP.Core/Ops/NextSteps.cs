using OpenVP.Core.Alerts;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Core.Ops;

/// <summary>A playbook to go through, with what is known already.</summary>
/// <param name="Facts">Start the session with exactly these, so its checks look at the right device.</param>
public sealed record NextStepGuide(string Id, string Title, PlaybookSituation Facts);

/// <summary>What to do about a room that isn't green. All text is for anyone: no signal names.</summary>
/// <param name="Text">What to do, as sentences.</param>
/// <param name="Because">What OpenVP sees now that says so; empty when it only goes by the last check.</param>
/// <param name="Also">Other things that are wrong in the room now.</param>
/// <param name="First">What "Check now" looks at first: what failed last time.</param>
public sealed record NextStep(string Text, IReadOnlyList<string> Because, IReadOnlyList<string> Also, NextStepGuide? Guide, IReadOnlyList<string> First);

/// <summary>
/// The next step for each red or amber room (docs/next-step.md), from what the last check found, what the troubleshooter sees now (devices that don't answer
/// or report a fault, with the action from their error table) and the playbooks that fit. Fixed rules, nothing is guessed, and looking changes nothing.
/// </summary>
public sealed class NextSteps(Processor processor, RoomCheckService checks, RoomModels rooms, PlaybookEngine playbooks, Troubleshooter troubleshooter)
{
    private const int MaxAlso = 3;
    private readonly RoomPlaybookNames _names = new(rooms);

    /// <summary>What to do about this room, or null when it is green.</summary>
    public NextStep? For(RoomStatusRow row)
    {
        if (row.Status == RoomHealth.Green) return null;
        var n = row.Slot;
        var slot = processor.Slot(n);
        var model = rooms.Get(n);
        var on = checks.Health(n).Checks.Where(c => c.Enabled).ToList();

        // What the last real test of each check found, also when that result is too old to count.
        var failed = on.Where(c => c.Kind == RoomCheckRun.Suite).SelectMany(c => checks.Store.Get(n, c.CheckId) is { } check ? RoomRecheck.FailedBefore(c, check) : []).ToList();
        var first = failed.Select(t => RoomStatusWords.Failed(t, model)).Distinct().Take(MaxAlso).ToList();
        // The test that says most about itself: one the room model knows, else the first.
        var test = failed.FirstOrDefault(t => RoomStatusWords.About(t, model) != null) ?? failed.FirstOrDefault();
        var about = test == null ? null : RoomStatusWords.About(test, model);
        var symptom = about is { } a ? Symptom(a.Device, a.Meaning, a.Wanted) : null;
        var facts = new PlaybookSituation
        {
            Slot = n, DeviceId = about?.Device?.Id, Symptoms = symptom == null ? [] : [symptom], FailedTest = test?.Name, AlertKind = test == null ? null : AlertKinds.CheckFailed
        };

        if (slot.Runtime == null) return new("Someone who looks after OpenVP has to load this room's program.", [], [], null, []);
        if (slot.State != SlotState.Running)
            return new("The room's program has to run again before anything else in the room can work.", [], [],
                Guide(new PlaybookSituation { Slot = n, Symptoms = [PlaybookSymptoms.ProgramStopped], AlertKind = slot.State == SlotState.Error ? AlertKinds.SlotFault : null }), first);

        // A minor fault explains a failed test only when the same device reports it; elsewhere it is worth knowing, no more.
        var seen = Causes(n, facts.DeviceId, symptom);
        var causes = seen.Where(c => c.Certainty != Certainty.Possible || (facts.DeviceId != null && c.Id.StartsWith(facts.DeviceId + "/", StringComparison.Ordinal))).ToList();
        var leftOn = on.Any(c => c.Status == RoomHealth.Red && c.Latest?.Reason.StartsWith(RoomCheckService.NotBackToNormal, StringComparison.Ordinal) == true);
        var also = causes.Skip(1).Select(c => c.Text).Concat(seen.Except(causes).Select(c => $"{c.Text} {c.Advice}")).ToList();
        if (causes.Count > 0)
        {
            var c = causes[0];
            var device = c.Id.Split('/')[0];
            var known = model?.DeviceList.Any(d => d.Id == device && d.Origin.Confirmed) == true;
            var fault = c.Id.Contains("/fault/", StringComparison.Ordinal);
            var silent = c.Id.EndsWith("/offline", StringComparison.Ordinal);
            // What the check found belongs to this only when it is about the same device.
            var same = known && device == facts.DeviceId;
            var with = (same ? facts : new PlaybookSituation { Slot = n, DeviceId = known ? device : null }) with
            {
                Symptoms = silent ? [symptom == PlaybookSymptoms.PanelOffline ? symptom : PlaybookSymptoms.DeviceNotAnswering] : same ? facts.Symptoms : [],
                AlertKind = fault ? AlertKinds.DeviceFault : same ? facts.AlertKind : null
            };
            if (leftOn) also.Insert(0, "The room may still be on after the last check.");
            var guide = Guide(with);
            if (guide == null && test != null) guide = Guide(facts);
            return new(c.Advice, [c.Text, .. c.Evidence], also.Take(MaxAlso).ToList(), guide, first);
        }

        var playbook = test == null ? null : Guide(facts);
        var text = leftOn ? "Look whether the room is still on, and turn it off if nobody is using it. Then check it again."
            : on.Count == 0 ? "Someone who looks after OpenVP has to set up a check for this room. Until then nobody knows if it works."
            : row.Status == RoomHealth.Amber && test == null ? "Check the room now, or as soon as nobody is using it."
            : row.Status == RoomHealth.Amber ? "Check the room again first: what was found before may be over. If it's still wrong, " + (playbook != null ? "go through the steps." : Ask)
            : playbook != null ? $"Go through the steps for “{playbook.Title}”, then check the room again."
            : "Look at this in the room, then check it again. If it's still wrong, " + Ask;
        return new(text, [], also.Take(MaxAlso).ToList(), playbook, first);
    }

    private const string Ask = "ask someone who looks after the room.";

    /// <summary>
    /// What is wrong now whether or not the room is in use: devices that don't answer, or report a fault or error. A room or display that is off says nothing
    /// here, because after a check the room is turned off. The device the failed test was about comes first.
    /// </summary>
    private List<LikelyCause> Causes(int slot, string? device, string? symptom)
    {
        var found = new List<LikelyCause>();
        void Look(string s, string? d) => found.AddRange(troubleshooter.Diagnose(new TroubleRequest(slot, s, d), PlaybookActor.InTheRoom).Causes
            .Where(c => c.Id.Contains("/fault/", StringComparison.Ordinal) || (c.Certainty != Certainty.Possible && (c.Id.EndsWith("/offline", StringComparison.Ordinal) || c.Id.EndsWith("/error", StringComparison.Ordinal)))));
        if (symptom == PlaybookSymptoms.PanelOffline) Look(symptom, device);
        else if (device != null) Look(PlaybookSymptoms.DeviceNotAnswering, device);
        Look(PlaybookSymptoms.DeviceNotAnswering, null);
        return found.DistinctBy(c => c.Id).ToList();
    }

    private NextStepGuide? Guide(PlaybookSituation where)
    {
        where = _names.Complete(where);
        return playbooks.Match(where, 1).FirstOrDefault() is { } m ? new(m.Id, m.Title, where) : null;
    }

    /// <summary>What someone in the room would call it when this isn't as it should be, or null when no such complaint fits.</summary>
    private static string? Symptom(RoomDevice? d, string? meaning, string? wanted)
    {
        var kind = d?.Kind;
        return meaning switch
        {
            null or RoomMeaning.Online => kind == RoomKinds.TouchPanel ? PlaybookSymptoms.PanelOffline : PlaybookSymptoms.DeviceNotAnswering,
            RoomMeaning.Power when wanted == "off" => null, // it stayed on: no complaint anyone has a playbook for
            RoomMeaning.Power when d == null => PlaybookSymptoms.WontTurnOn,
            RoomMeaning.Power when kind is RoomKinds.Display or RoomKinds.Projector or RoomKinds.Switcher => PlaybookSymptoms.NoPicture,
            RoomMeaning.Power when kind == RoomKinds.Dsp => PlaybookSymptoms.NoSound,
            RoomMeaning.Input or RoomMeaning.Source => PlaybookSymptoms.NoPicture,
            RoomMeaning.Mute when wanted == "on" => null,
            RoomMeaning.Mute or RoomMeaning.Volume => kind == RoomKinds.Microphone ? PlaybookSymptoms.CantBeHeard : PlaybookSymptoms.NoSound,
            _ => null
        };
    }
}
