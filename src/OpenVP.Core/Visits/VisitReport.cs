using OpenVP.Core.Desk;
using OpenVP.Core.Photos;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Visits;

/// <summary>A visit as one HTML file. What OpenVP saw itself and what the technician says are always told apart.</summary>
public static class VisitReport
{
    public static (ReportTone Tone, string Word, string Why) Verdict(Visit v)
    {
        var checks = v.Steps.Where(s => s.Kind == VisitStep.Check).ToList();
        var wrong = v.Steps.Where(s => s.Confirmed == false).ToList();
        if (wrong.Count > 0) return (ReportTone.Bad, "Something is still wrong", $"{wrong.Count} of {v.Steps.Count} {(wrong.Count == 1 ? "is" : "are")} still wrong as OpenVP sees it: {string.Join("; ", wrong.Take(3).Select(s => $"{Room(v, s.Slot)}, {s.Title}"))}{(wrong.Count > 3 ? "; …" : ".")}");
        var open = v.Steps.Count(s => s.State != VisitStep.Done);
        if (open > 0) return (ReportTone.Unsure, "Not everything was done", $"{open} of {v.Steps.Count} {(open == 1 ? "step was" : "steps were")} skipped or left open.");
        if (checks.Any(c => c.Confirmed != true)) return (ReportTone.Unsure, "Not every room was tested", "At least one room has no passed check at the end of the visit, so nobody knows for certain that it works.");
        return (ReportTone.Good, "Done, and the rooms passed their checks", $"Every step was done, and {(checks.Count == 1 ? "the room" : $"all {checks.Count} rooms")} passed the room check afterwards. A check only proves what it tests.");
    }

    private static string Room(Visit v, int slot) => v.Rooms.GetValueOrDefault(slot) ?? $"Slot {slot}";

    public static string Kind(string kind) => kind switch
    {
        DeskItem.Report => "Reported", DeskItem.Ticket => "Ticket", DeskItem.RedRoom => "Failed check", DeskItem.Fault => "Device fault", DeskItem.Silent => "Not answering", VisitStep.Care => "Care task", VisitStep.Check => "Room check", _ => "Added on site"
    };

    public static string Html(Visit v, PhotoStore photos, TimeZoneInfo zone)
    {
        var r = new HtmlReport("Site visit", string.Join(" · ", new[] { v.Place, HtmlReport.When(v.Started, zone) }.Where(x => x.Length > 0)));
        var (tone, word, why) = Verdict(v);
        if (v.Finished == null) r.Note("This visit isn't finished. The report shows how it stands now.");
        r.Verdict(tone, word, why);
        r.Facts(("Technician (as typed)", v.Technician), ("Client (as typed)", v.Client), ("Rooms", string.Join(", ", v.Slots.Select(n => Room(v, n)))), ("Started", HtmlReport.When(v.Started, zone)), ("Finished", v.Finished is { } f ? HtmlReport.When(f, zone) : null), ("Account", v.StartedBy), ("OpenVP", EvidenceReport.Version));
        foreach (var n in v.Slots)
        {
            r.Heading(Room(v, n));
            r.Table(["What", "Result", "What was done", "What OpenVP saw"], v.Steps.Where(s => s.Slot == n).Select(s => (IReadOnlyList<ReportCell>)
            [
                new(s.Title, Kind(s.Kind) + (s.Details.Count == 0 ? "" : "\n" + string.Join("\n", s.Details.Take(4)))),
                s.State switch { VisitStep.Done => new("done", null, ReportTone.Good), VisitStep.Skipped => new("skipped", null, ReportTone.Unsure), _ => new("open", null, ReportTone.Unsure) },
                new(s.Said ?? "", string.Join("\n", new[] { s.At is { } at ? $"{HtmlReport.When(at, zone)}, {s.By}" : null, s.SessionResult == null ? null : $"Playbook “{s.PlaybookTitle}”: {s.SessionResult}" }.OfType<string>())),
                new(s.Confirmed switch { true => "confirmed", false => "still wrong", _ => "can't tell" }, s.Proof, s.Confirmed switch { true => ReportTone.Good, false => ReportTone.Bad, _ => ReportTone.Plain })
            ]));
        }
        if (v.Notes.Length > 0) r.Heading("Notes").Text(v.Notes);
        foreach (var s in v.Steps.Where(s => s.SessionSummary != null)) { r.Heading($"{Room(v, s.Slot)}: {s.Title}", 3); r.Lines("What was gone through", s.SessionSummary!.Split('\n')); }
        // The words and signatures first: they always fit.
        r.SignOff("The names above were typed and not checked. Sign here on paper if you need it.", "Technician", "Client");
        if (v.Photos.Count > 0) r.PageBreak().Heading("Photos");
        foreach (var p in v.Photos)
            if (photos.Read(p.Id) is { } x) r.Picture(x.Data, string.Join(": ", new[] { v.Steps.FirstOrDefault(s => s.Id == p.Step) is { } s ? $"{Room(v, s.Slot)}, {s.Title}" : "", x.Photo.Caption }.Where(t => t.Length > 0)) is { Length: > 0 } c ? c : "Photo");
            else r.Note("A photo of this visit isn't there any more.");
        return r.Build();
    }
}
