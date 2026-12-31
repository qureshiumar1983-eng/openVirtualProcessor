using OpenVP.Core.Reports;

namespace OpenVP.Core.Commissioning;

/// <summary>The commissioning of a room as one HTML file to print and sign (<see cref="HtmlReport"/>): a sign-off, or how far it is now.</summary>
public static class CommissioningReport
{
    /// <summary>What was signed off.</summary>
    /// <param name="stale">The room runs another version now.</param>
    public static string Of(int slot, CommissioningSignOff s, bool stale, TimeZoneInfo zone)
    {
        var waived = s.Items.Count(i => i.State == CommissioningState.Waived);
        var h = new HtmlReport($"Commissioning: {T(s.Room)}", $"Slot {slot} · signed off {HtmlReport.When(s.Time, zone)}")
            .Verdict(waived > 0 ? ReportTone.Unsure : ReportTone.Good, waived > 0 ? $"Signed off, with {(waived == 1 ? "1 item" : $"{waived} items")} waived" : "Signed off", $"By {T(s.Name)}. Every item on the list was proven, confirmed by a person{(waived > 0 ? ", or waived with a reason" : "")}.");
        if (stale) h.Note("The room runs another version of its program now, so this sign-off is out of date.", ReportTone.Bad);
        h.Facts(("Room", $"{T(s.Room)} (slot {slot})"), ("Program", T(s.Program.Name)), ("Program file", T(s.Program.File)), ("Program version", s.Program.Version), ("Program file SHA-256", s.Program.Sha256),
            ("Signed off by", $"{T(s.Name)} (account: {T(s.By)})"), ("Note", T(s.Note)), ("OpenVP version now", EvidenceReport.Version), ("Sign-off number", s.Id));
        Items(h, s.Items, zone);
        return h.SignOff($"I have read this list for {T(s.Room)}, and accept the room as it is described here, with what was waived.", "Commissioned by", "Accepted by").Build();
    }

    /// <summary>How far it is: a list of what is still to be done. There is nothing to sign on it.</summary>
    public static string Of(CommissioningView v, DateTimeOffset now, TimeZoneInfo zone)
    {
        var h = new HtmlReport($"Commissioning so far: {T(v.Room)}", $"Slot {v.Slot} · {HtmlReport.When(now, zone)}")
            .Verdict(v.Open > 0 ? ReportTone.Bad : ReportTone.Unsure, v.Open > 0 ? "Not ready" : "Not signed off", T(v.Text));
        h.Facts(("Room", $"{T(v.Room)} (slot {v.Slot})"), ("Program", T(v.Program?.Name)), ("Program file", T(v.Program?.File)), ("Program version", v.Program?.Version), ("Program file SHA-256", v.Program?.Sha256));
        Items(h, v.Items, zone);
        return h.Build();
    }

    private static string T(string? s) => SecretWords.Clean(s, []);

    private static ReportCell Badge(string state) => state switch
    {
        CommissioningState.Proven => new("Proven", Badge: ReportTone.Good),
        CommissioningState.Confirmed => new("Confirmed", Badge: ReportTone.Good),
        CommissioningState.NotNeeded => new("Not needed", Badge: ReportTone.Plain),
        CommissioningState.Waived => new("Waived", Badge: ReportTone.Unsure),
        CommissioningState.Person => new("A person must look", Badge: ReportTone.Bad),
        _ => new("Open", Badge: ReportTone.Bad)
    };

    /// <summary>The checklist with who confirmed and waived what, and the evidence.</summary>
    internal static void Items(HtmlReport h, IReadOnlyList<CommissioningItem> items, TimeZoneInfo zone, int level = 2)
    {
        h.Heading("The list", level).Table(["Item", "Result", "How it was"], items.Select(i => (IReadOnlyList<ReportCell>)[T(i.Title), Badge(i.State), i is { Manual: true, Done: true, Decision: { } d } ? $"{T(d.Name)}: {T(d.Note)}" : T(i.Text)]));
        var said = items.Where(i => i.Decision is { Lapsed: null } && i.State is CommissioningState.Confirmed or CommissioningState.Waived).ToList();
        if (said.Count > 0)
            h.Heading("Confirmed and waived by a person", level).Table(["Item", "What", "By", "When", "Note or reason"], said.Select(i => (IReadOnlyList<ReportCell>)
                [T(i.Title), Badge(i.State), new(T(i.Decision!.Name), $"account: {T(i.Decision.By)}"), HtmlReport.When(i.Decision.Time, zone), T(i.Decision.Note)]));
        foreach (var i in items.Where(i => !i.Manual && i.Missing.Count + i.Evidence.Count > 0))
        {
            var b = Badge(i.State);
            h.Heading(T(i.Title), 3, b.Text, b.Badge ?? ReportTone.Plain);
            h.Lines("Seen", i.Evidence.Select(T));
            h.Lines(i.Done ? "Not done, and accepted" : "Missing", i.Missing.Select(T).Concat(i.MissingCount > i.Missing.Count ? [$"and {i.MissingCount - i.Missing.Count} more"] : []));
        }
    }
}
