using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Core.RoomHelp;

/// <summary>
/// The rooms for a client's IT team (docs/client-access.md), as the Room status page and the client's MCP tools show them: names, health, state in words, faults, reports and what
/// to do. It only reads. No signal names, addresses, program names or names of the people who look after the rooms; the names people gave rooms, devices and tests are shown as they are.
/// </summary>
public sealed class ClientRooms(RoomStatusService status, RoomModels rooms, ProblemReportService problems, NextSteps next, Troubleshooter shooter, Func<string, Playbook?> playbook)
{
    private const int MaxLines = 40, MaxReports = 20, MaxTry = 8;
    private const string CouldNot = "it couldn't be checked: ", FoundBefore = ", and the last check that was done found a problem";

    /// <summary>Every room the caller may see, problems first.</summary>
    public object List(Func<int, bool> visible)
    {
        var r = status.Build(visible);
        return new { client = true, time = r.Time, headline = r.Headline, green = r.Green, amber = r.Amber, red = r.Red, rooms = r.Rooms.Select(Row).ToList() };
    }

    private static object Row(RoomStatusRow x) => new { slot = x.Slot, name = x.Name, status = x.Status, workaround = x.Workaround, issues = x.Issues.Select(RoomHelpStatus.Issue).ToList(), text = Lines(x), lastChecked = x.LastChecked, checking = x.Checking };

    // Why a check couldn't be done may name who had locked the room or was working on it.
    private static List<string> Lines(RoomStatusRow x) => x.Text.Select(t => RoomHelpService.Plain(RoomStatusService.Sentence(
        t.StartsWith(CouldNot, StringComparison.Ordinal) ? "the last check couldn't be done" + (t.EndsWith(FoundBefore, StringComparison.Ordinal) ? FoundBefore : "") : t))).ToList();

    /// <summary>One room, or null when there is nothing in the slot to tell about. The caller has checked that it may be seen.</summary>
    /// <param name="problem">What somebody says is wrong (<see cref="PlaybookSymptoms.ForPeople"/>); null goes by what OpenVP knows.</param>
    /// <param name="device">The answer to a question about which device is meant.</param>
    /// <param name="want">The answer to a question about what should be shown or heard.</param>
    /// <exception cref="ArgumentException">A problem or an answer that doesn't exist.</exception>
    public object? About(int slot, string? problem = null, string? device = null, string? want = null)
    {
        if (status.Build(n => n == slot).Rooms.FirstOrDefault() is not { } row) return null;
        return new
        {
            time = DateTimeOffset.Now, room = Row(row), now = Now(slot),
            faults = problems.Faults(slot).Select(f => new { device = f.Device == null ? null : RoomHelpService.Plain(f.Device), text = RoomHelpService.Plain(f.Text), action = f.Action == null ? null : RoomHelpService.Advice(f.Action), since = f.Since }).ToList(),
            // Without who reported or closed it, and without the notes: those are between the people who look after the room.
            reports = problems.Store.List(slot).OrderByDescending(r => r.IsOpen).ThenByDescending(r => r.Time).Take(MaxReports).Select(r => new
            {
                time = r.Time, what = r.What == null ? "Something was reported" : r.Summary, said = r.Text == null ? null : RoomHelpService.Plain(r.Text), open = r.IsOpen, closedAt = r.ClosedAt
            }).ToList(),
            guidance = string.IsNullOrWhiteSpace(problem) ? Next(row) : Look(slot, problem.Trim(), device, want),
            problems = PlaybookSymptoms.ForPeople.Select(s => new { id = s.Id, text = s.Label }).ToList()
        };
    }

    private List<string> Now(int slot)
    {
        var s = rooms.State(slot);
        var items = s.Problem != null ? [] : s.Room.Concat(s.Devices.SelectMany(d => d.Items)).Where(i => i.Confirmed).Take(MaxLines).Select(Say).ToList();
        return items.Count > 0 ? items : ["What the room is doing can't be told now."];
    }

    // The reason something is unknown names signals.
    private static string Say(RoomStateItem i)
    {
        const string unknown = " is unknown";
        return RoomHelpService.Plain(!i.Known && i.Text.IndexOf(unknown + ":", StringComparison.Ordinal) is >= 0 and var at ? i.Text[..(at + unknown.Length)] + "." : i.Text);
    }

    private object? Next(RoomStatusRow row)
    {
        if (next.For(row) is not { } s) return null;
        return new
        {
            // Whoever reads this can't start a check.
            text = s.Text.StartsWith("Check the room now", StringComparison.Ordinal) ? "Ask someone who looks after the room to check it." : RoomHelpService.Advice(s.Text),
            because = s.Because.Take(1).Select(RoomHelpService.Plain).ToList(), also = s.Also.Select(RoomHelpService.Advice).ToList(), tryInTheRoom = Try(s.Guide?.Id)
        };
    }

    private object Look(int slot, string problem, string? device, string? want)
    {
        if (PlaybookSymptoms.ForPeople.All(s => s.Id != problem)) throw new ArgumentException($"Say what is wrong: {string.Join(", ", PlaybookSymptoms.ForPeople.Select(s => s.Id))}.");
        Diagnosis d;
        try { d = shooter.Diagnose(new TroubleRequest(slot, problem, device, want), PlaybookActor.InTheRoom); }
        catch (PlaybookSessionException) { throw new ArgumentException("That device or answer isn't known in this room. Ask again without it."); }
        return new
        {
            text = RoomHelpService.Plain(d.Text),
            causes = d.Causes.Take(3).Select(c => new { text = RoomHelpService.Plain(c.Text), advice = RoomHelpService.Advice(c.Advice), maybe = c.Certainty == Certainty.Possible }).ToList(),
            question = d.Question is not { } q ? null : new { id = q.Id, text = RoomHelpService.Plain(q.Text), choices = q.Choices.Select(c => new { id = c.Id, text = c.Text }).ToList() },
            tryInTheRoom = Try(d.Playbooks.FirstOrDefault()?.Id)
        };
    }

    /// <summary>What a playbook tells someone in the room to do. Only the words for users: no actions of OpenVP, and nothing for technicians.</summary>
    private List<string> Try(string? id) =>
        id == null || playbook(id) is not { Enabled: true } p ? [] : p.Steps.OfType<SayStep>().Where(s => s.Audience == PlaybookAudience.User).Take(MaxTry).Select(s => s.Text).ToList();
}
