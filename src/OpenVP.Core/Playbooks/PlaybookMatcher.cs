using System.IO.Enumeration;
using OpenVP.Core.Alerts;

namespace OpenVP.Core.Playbooks;

/// <summary>A playbook that fits a situation.</summary>
/// <param name="Reasons">Why it is offered, best first, in plain words.</param>
/// <param name="Notes">What couldn't be told: a device kind nobody gave, a condition this room can't answer.</param>
public sealed record PlaybookMatch(string Id, string Title, int Version, PlaybookSource Source, int Score, IReadOnlyList<string> Reasons, IReadOnlyList<string> Notes);

/// <summary>
/// Ranks playbooks for a situation. A playbook is left out when something it says it is for clearly doesn't fit (another device kind or model, or a condition
/// that is false now); what isn't known only lowers it. The points only order the list: a symptom counts most, then a failed test, an alert, and how exactly it names the device.
/// </summary>
public static class PlaybookMatcher
{
    public const int SymptomPoints = 40, TestPoints = 35, AlertPoints = 30, ModelPoints = 25, ConditionPoints = 25, DeviceKindPoints = 20, MakerPoints = 15, RoomTypePoints = 10;

    /// <summary>The most that earlier fixes can add: less than any one thing that says a playbook fits, so what worked elsewhere never goes before what fits better here.</summary>
    public const int MaxMemoryPoints = 9;

    /// <param name="past">How playbooks did for such a trouble before. It never brings in a playbook that doesn't fit, and never lifts one over a safer one that fits as well.</param>
    public static IReadOnlyList<PlaybookMatch> Match(IEnumerable<StoredPlaybook> playbooks, PlaybookSituation where, IPlaybookRoom? room = null, int max = 20, IReadOnlyDictionary<string, FixMemory.PlaybookPast>? past = null) =>
        Remember(playbooks.Select(p => (Book: p, Match: Match(p, where, room))).Where(x => x.Match != null).Select(x => (x.Book, x.Match!)).ToList(), past)
            .OrderByDescending(m => m.Score).ThenBy(m => m.Source == PlaybookSource.BuiltIn).ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(Math.Clamp(max, 1, 100)).ToList();

    /// <summary>Two points for each time a playbook fixed it more often than not, <see cref="MaxMemoryPoints"/> at most, and the numbers as a reason.</summary>
    private static List<PlaybookMatch> Remember(List<(StoredPlaybook Book, PlaybookMatch Match)> found, IReadOnlyDictionary<string, FixMemory.PlaybookPast>? past)
    {
        if (past is not { Count: > 0 }) return found.Select(f => f.Match).ToList();
        var done = new List<(PlaybookRisk? Risk, int Fits, PlaybookMatch Match)>();
        foreach (var (book, m) in found.OrderBy(f => Risk(f.Book.Playbook) is { } r ? (int)r : -1))
        {
            var risk = Risk(book.Playbook);
            var now = m;
            if (past.GetValueOrDefault(m.Id) is { } p)
            {
                var points = Math.Clamp(2 * (p.Fixed - p.NotFixed), 0, MaxMemoryPoints);
                // One that can interrupt a room stays behind every safer one that fits at least as well, whatever its record.
                foreach (var d in done.Where(d => (d.Risk ?? (PlaybookRisk)(-1)) < (risk ?? (PlaybookRisk)(-1)) && d.Fits >= m.Score)) points = Math.Clamp(d.Match.Score - m.Score - 1, 0, points);
                now = p.Fixed > 0 ? m with { Score = m.Score + points, Reasons = [.. m.Reasons, p.Text] } : m with { Notes = [.. m.Notes, p.Text] };
            }
            done.Add((risk, m.Score, now));
        }
        return done.Select(d => d.Match).ToList();

        static PlaybookRisk? Risk(Playbook pb) => pb.Steps.OfType<ActStep>().Select(a => (PlaybookRisk?)a.Risk).Max();
    }

    /// <summary>How well one playbook fits, or null when it doesn't.</summary>
    public static PlaybookMatch? Match(StoredPlaybook stored, PlaybookSituation where, IPlaybookRoom? room = null)
    {
        var pb = stored.Playbook;
        if (!pb.Enabled) return null;
        var a = pb.AppliesTo;
        var reasons = new List<(int Points, string Text)>();
        var notes = new List<string>();

        // Why: any one of them is enough.
        var symptom = a.Symptoms.FirstOrDefault(s => where.Symptoms.Contains(s, StringComparer.OrdinalIgnoreCase));
        if (symptom != null) reasons.Add((SymptomPoints, $"It is for \"{PlaybookSymptoms.All.FirstOrDefault(x => x.Id == symptom).Label ?? symptom}\""));
        if (where.FailedTest is { Length: > 0 } test && a.FailedTests.FirstOrDefault(p => Fits(p, test)) is { } pattern) reasons.Add((TestPoints, $"The test \"{test}\" failed (it is for tests like {pattern})"));
        if (where.AlertKind is { Length: > 0 } alert && a.AlertKinds.Contains(alert)) reasons.Add((AlertPoints, $"There is an alert: {AlertKinds.All.FirstOrDefault(x => x.Id == alert).Label ?? alert}"));
        if (a.SaysWhy && reasons.Count == 0 && (where.Symptoms.Count > 0 || !string.IsNullOrEmpty(where.FailedTest) || !string.IsNullOrEmpty(where.AlertKind))) return null;

        // Where: everything both sides say has to fit.
        if (!Place(a.DeviceKinds, where.DeviceKind, false, DeviceKindPoints, "the kind of device", v => $"It is for this kind of device: {v}")
            || !Place(a.Maker == null ? [] : [a.Maker], where.Maker, true, MakerPoints, "the maker", v => $"It is for devices made by {v}")
            || !Place(a.Model == null ? [] : [a.Model], where.Model, true, ModelPoints, "the model", v => $"It is for this model: {v}")
            || !Place(a.RoomTypes, where.RoomType, false, RoomTypePoints, "the type of room", v => $"It is for this type of room: {v}")) return null;

        if (pb.When is { } when)
        {
            var truth = room == null ? null : Test(when, room.Read(where, when.Signals));
            if (truth == false) return null;
            if (truth == true) reasons.Add((ConditionPoints, $"This is true in the room now: {when.Text}"));
            else notes.Add($"Couldn't tell whether this is true in the room: {when.Text}");
        }
        if (reasons.Count == 0) return null;
        return new(pb.Id, pb.Title, pb.Version, stored.Source, reasons.Sum(r => r.Points), reasons.OrderByDescending(r => r.Points).Select(r => r.Text).ToList(), notes);

        bool Place(IReadOnlyList<string> wanted, string? given, bool patterns, int points, string what, Func<string, string> reason)
        {
            if (wanted.Count == 0) return true;
            if (string.IsNullOrWhiteSpace(given)) { notes.Add($"It is for {string.Join(" or ", wanted.Take(5))}, and {what} isn't known"); return true; }
            if (!wanted.Any(w => patterns ? Fits(w, given) : w.Equals(given, StringComparison.OrdinalIgnoreCase))) return false;
            reasons.Add((points, reason(given)));
            return true;
        }
    }

    /// <summary>* and ? in the pattern, ignoring case; without them the whole text has to be the same.</summary>
    internal static bool Fits(string pattern, string text) => FileSystemName.MatchesSimpleExpression(pattern.Replace("\\", "\\\\"), text, true);

    /// <summary>True, false, or null when a signal the expression reads isn't there: "not X" must not come true because X is missing.</summary>
    internal static bool? Test(SignalExpression e, PlaybookReading r) =>
        e.Signals.All(r.Values.ContainsKey) ? e.Evaluate(n => r.Values.GetValueOrDefault(n)) : null;
}
