using OpenVP.Core.Rooms;

namespace OpenVP.Core.FixMemory;

/// <summary>The fixes and causes to choose from. A fixed list, so that the same fix counts as the same in every room and at every site.</summary>
public static class FixWords
{
    public const string PowerCycle = "power-cycle", RestartProgram = "restart-program", Reconnect = "reconnect", Cable = "cable", Control = "room-control", Steps = "playbook-steps", ByItself = "by-itself", Other = "other";

    /// <summary><c>By</c> goes after "fixed by".</summary>
    public static readonly (string Id, string Label, string By)[] Fixes =
    [
        (PowerCycle, "Switched the device off and on again", "a power cycle"),
        (RestartProgram, "Restarted the room's program", "a restart of the room's program"),
        (Reconnect, "Made the connection to the device again", "a new connection to the device"),
        (Cable, "Pushed in, moved or changed a cable", "a cable"),
        (Control, "Used a button or control of the room", "a button or control of the room"),
        ("setting", "Changed a setting", "a changed setting"),
        ("battery", "Changed or charged batteries", "new batteries"),
        ("cleaned", "Cleaned it", "cleaning"),
        ("replaced", "Replaced the device or a part of it", "a replacement"),
        ("network", "Fixed the network", "a repair of the network"),
        ("program-change", "Changed the room's program", "a change to the room's program"),
        (Steps, "Followed the steps of a playbook", "the steps of a playbook"),
        (ByItself, "Nothing: it works again by itself", "itself"),
        (Other, "Something else", "something else")
    ];

    public static readonly (string Id, string Label)[] Causes =
    [
        ("power", "No power, or a power problem"), ("cable", "A cable or connector"), ("network", "The network"), ("setting", "A wrong setting or input"), ("device-stuck", "The device was stuck"),
        ("device-broken", "The device is broken"), ("worn-part", "A worn or empty part, such as a lamp or battery"), ("program", "The room's program"), ("use", "It was used in another way than it is meant"), ("unknown", "Nobody knows"), ("other", "Something else")
    ];

    public static bool IsFix(string? id) => Fixes.Any(f => f.Id == id);
    public static bool IsCause(string? id) => Causes.Any(c => c.Id == id);
    public static string By(string id) => Fixes.FirstOrDefault(f => f.Id == id).By ?? "something else";
    public static string CauseText(string id) => Causes.FirstOrDefault(c => c.Id == id).Label ?? id;
}

/// <summary>One try to fix one incident. An incident that took two tries has two, with the same <see cref="Incident"/>.</summary>
public sealed record FixCase
{
    public const string FromPlaybook = "playbook", FromReport = "report", FromTicket = "ticket", FromDesk = "desk", FromVisit = "visit", FromNote = "note";

    public string Id { get; init; } = "";
    /// <summary>What went wrong once is counted once, however many reports, playbook runs and tries belong to it.</summary>
    public string Incident { get; init; } = "";
    public DateTimeOffset Time { get; init; }
    public int Slot { get; init; }
    public string? Symptom { get; init; }
    public string? AlertKind { get; init; }
    public string? DeviceId { get; init; }
    public string? DeviceKind { get; init; }
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public string? Cause { get; init; }
    public string? Fix { get; init; }
    /// <summary>Whether it worked; null when nobody said.</summary>
    public bool? Worked { get; init; }
    /// <summary>A person's own words about the cause and the fix. Never leaves this OpenVP unless a person allowed it.</summary>
    public string? Words { get; init; }
    public string Source { get; init; } = FromNote;
    /// <summary>The report, ticket or session it comes from.</summary>
    public string? SourceId { get; init; }
    public string? PlaybookId { get; init; }
    public string? PlaybookTitle { get; init; }
    public string By { get; init; } = "";

    /// <summary>Nobody wrote down what was done or whether it worked.</summary>
    internal bool Blank => Fix == null && Cause == null && Words == null && Worked == null;
}

/// <summary>What to remember; the symptom of a report and the device's kind, maker and model are filled in where they are known.</summary>
/// <param name="Worked">Left out: yes when a fix is given.</param>
public sealed record FixNote(int Slot, string? Symptom = null, string? DeviceId = null, string? DeviceKind = null, string? Maker = null, string? Model = null, string? Cause = null, string? Fix = null, string? Words = null, bool? Worked = null,
    string? Report = null, string? Ticket = null)
{
    public string? AlertKind { get; init; }
    public string Source { get; init; } = FixCase.FromNote;
    /// <summary>For a caller that follows an incident of its own (a device fault, a red room), with the time it began.</summary>
    public string? SourceId { get; init; }
    public DateTimeOffset? Since { get; init; }
}

/// <summary>How often one fix worked and how often it was tried without success, in incidents.</summary>
/// <param name="Title">For the steps of a playbook: which one.</param>
public sealed record FixTally(string? Fix, int Fixed, int Failed, string? Title = null);

/// <summary>Incidents that are alike, counted. <see cref="Seen"/> is always <see cref="Fixed"/> + <see cref="NotFixed"/> + <see cref="Unknown"/>.</summary>
public record FixRow
{
    public string? Symptom { get; init; }
    public string? Alert { get; init; }
    public string? Kind { get; init; }
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public int Seen { get; init; }
    public int Fixed { get; init; }
    public int NotFixed { get; init; }
    public int Unknown { get; init; }
    public IReadOnlyList<FixTally> Fixes { get; init; } = [];
    /// <summary>How many sites these are from; 0 for this one.</summary>
    public int Sites { get; init; }
    public DateTimeOffset? Last { get; init; }
}

/// <summary>What is known about a trouble, as numbers and one sentence.</summary>
/// <param name="Scope"><c>model</c>, <c>kind</c> or <c>symptom</c>: how alike the counted incidents are.</param>
/// <param name="About">What the scope is about: "VX-4100", "projector"; empty for a symptom.</param>
public sealed record FixCounts(string Scope, string About, int Seen, int Fixed, int NotFixed, int Unknown, IReadOnlyList<FixTally> Fixes, int Sites, DateTimeOffset? Last, string Text)
{
    public const string ByModel = "model", ByKind = "kind", BySymptom = "symptom";
}

/// <summary>How often a playbook was gone through to its end for such a trouble.</summary>
public sealed record PlaybookPast(int Fixed, int NotFixed, string Text);

/// <summary>Counting. Plain sums over incidents: nothing is estimated or weighed.</summary>
public static class FixMath
{
    /// <summary>One incident from its tries, oldest first. The last fix that worked is the one that counts.</summary>
    public static FixRow Incident(IReadOnlyList<FixCase> tries)
    {
        string? Last(Func<FixCase, string?> of) => tries.Select(of).LastOrDefault(x => x != null);
        var end = tries.LastOrDefault(t => t.Worked == true && t.Fix != null) ?? tries.LastOrDefault(t => t.Worked == true);
        var failed = tries.Where(t => t.Worked == false && t.Fix != null).Select(t => (t.Fix, Title: TitleOf(t))).Distinct().Where(f => end == null || f != (end.Fix, TitleOf(end))).ToList();
        var open = end == null && tries.All(t => t.Worked == null);
        return new FixRow
        {
            Symptom = Last(t => t.Symptom), Alert = Last(t => t.AlertKind), Kind = Last(t => t.DeviceKind), Maker = Last(t => t.Maker), Model = Last(t => t.Model), Seen = 1, Fixed = end != null ? 1 : 0, NotFixed = end == null && !open ? 1 : 0, Unknown = open ? 1 : 0,
            Fixes = [.. end == null ? [] : new[] { new FixTally(end.Fix, 1, 0, TitleOf(end)) }, .. failed.Select(f => new FixTally(f.Fix, 0, 1, f.Title))], Last = tries.Max(t => t.Time)
        };
        static string? TitleOf(FixCase t) => t.Fix == FixWords.Steps ? t.PlaybookTitle : null;
    }

    public static FixRow Sum(IEnumerable<FixRow> rows)
    {
        var all = rows.ToList();
        return all[0] with
        {
            Seen = all.Sum(r => r.Seen), Fixed = all.Sum(r => r.Fixed), NotFixed = all.Sum(r => r.NotFixed), Unknown = all.Sum(r => r.Unknown), Last = all.Max(r => r.Last), Sites = all.Sum(r => r.Sites),
            Fixes = all.SelectMany(r => r.Fixes).GroupBy(f => (f.Fix, f.Title)).Select(g => new FixTally(g.Key.Fix, g.Sum(f => f.Fixed), g.Sum(f => f.Failed), g.Key.Title)).OrderByDescending(f => f.Fixed).ThenBy(f => f.Failed).ThenBy(f => f.Fix, StringComparer.Ordinal).ToList()
        };
    }

    /// <summary>The same row with at most <paramref name="max"/> incidents, shared out as before.</summary>
    public static FixRow Cap(FixRow r, int max)
    {
        if (r.Seen <= max) return r;
        int Of(int n) => (int)((long)n * max / r.Seen);
        var fixes = r.Fixes.Select(f => f with { Fixed = Of(f.Fixed), Failed = Math.Min(Of(f.Failed), max) }).Where(f => f.Fixed + f.Failed > 0).ToList();
        var (done, not, unknown) = (fixes.Sum(f => f.Fixed), Of(r.NotFixed), Of(r.Unknown));
        return r with { Fixes = fixes, Fixed = done, NotFixed = not, Unknown = unknown, Seen = done + not + unknown };
    }

    private static string? Flat(string? s) => s == null ? null : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray()) is { Length: > 0 } x ? x : null;
    /// <summary>The same model, whatever dashes, spaces and capitals somebody typed.</summary>
    public static bool Same(string? a, string? b) => Flat(a) is { } x && x == Flat(b);

    /// <summary>The same trouble as asked about: a symptom that was named, else the alert. With neither, everything is.</summary>
    public static bool Trouble(FixRow r, IReadOnlyList<string> symptoms, string? alert) =>
        symptoms.Count == 0 && alert == null || (r.Symptom != null && symptoms.Contains(r.Symptom, StringComparer.OrdinalIgnoreCase)) || (alert != null && r.Alert == alert && (symptoms.Count == 0 || r.Symptom == null));

    /// <summary>The rows that are most alike: on the same model, else on the same kind of device, else with the same symptom.</summary>
    public static (string Scope, string About, List<FixRow> Rows)? Nearest(IEnumerable<FixRow> rows, IReadOnlyList<string> symptoms, string? alert, string? kind, string? maker, string? model)
    {
        var like = rows.Where(r => Trouble(r, symptoms, alert)).ToList();
        if (!string.IsNullOrWhiteSpace(model) && like.Where(r => Same(r.Model, model) && (r.Maker == null || string.IsNullOrWhiteSpace(maker) || Same(r.Maker, maker))).ToList() is { Count: > 0 } m) return (FixCounts.ByModel, model.Trim(), m);
        if (!string.IsNullOrWhiteSpace(kind) && like.Where(r => Same(r.Kind, kind)).ToList() is { Count: > 0 } k) return (FixCounts.ByKind, KindText(kind), k);
        return symptoms.Count == 0 && alert == null || like.Count == 0 ? null : (FixCounts.BySymptom, "", like);
    }

    private static string KindText(string kind) => RoomKinds.All.FirstOrDefault(k => Same(k, kind)) is { } known ? RoomKinds.Text(known) : kind.Trim();

    public static FixCounts Count((string Scope, string About, List<FixRow> Rows) near)
    {
        var s = Sum(near.Rows);
        return new(near.Scope, near.About, s.Seen, s.Fixed, s.NotFixed, s.Unknown, s.Fixes, s.Sites, s.Last, Say(near.Scope, near.About, s));
    }

    public static string Times(int n) => n == 1 ? "once" : $"{n} times";

    private static string Say(string scope, string about, FixRow s)
    {
        static string By(FixTally f) => f.Title != null ? $"the steps of “{f.Title}”" : FixWords.By(f.Fix!);
        var where = scope switch { FixCounts.ByModel => $" on this model ({about})", FixCounts.ByKind => $" on this kind of device ({about})", _ => " with this symptom, whatever the device" };
        var parts = s.Fixes.Where(f => f.Fixed > 0).Select(f => f.Fix == null ? $"{f.Fixed} fixed, but nobody wrote down how" : f.Fix == FixWords.ByItself ? $"{f.Fixed} went away by itself" : $"{f.Fixed} fixed by {By(f)}").ToList();
        if (s.NotFixed > 0) parts.Add($"{s.NotFixed} not fixed");
        if (s.Unknown > 0) parts.Add($"{s.Unknown} closed without a word about the fix");
        var failed = s.Fixes.Where(f => f.Failed > 0 && f.Fix != null).OrderByDescending(f => f.Failed).Take(3).Select(f => $"{By(f)} {Times(f.Failed)}").ToList();
        return $"Seen {Times(s.Seen)}{where}: {string.Join(", ", parts)}.{(failed.Count == 0 ? "" : $" Tried without success: {string.Join(", ", failed)}.")}";
    }
}
