using System.Globalization;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Assets;
using OpenVP.Core.Care;
using OpenVP.Core.Commissioning;
using OpenVP.Core.Guides;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Problems;
using OpenVP.Core.Ratings;
using OpenVP.Core.Reports;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Paperwork;

/// <summary>Somebody to call about a room.</summary>
public sealed record RoomContact(string Role, string Name, string? Phone = null, string? Email = null, string? Note = null);

/// <summary>Where the documents take their facts from. Null: this server doesn't keep that.</summary>
public sealed record PaperworkSources(Processor Processor, RoomCheckService Checks, RoomWearService Wear, AssetService Assets, CareService Care, CommissioningService Commissioning, GuideService Guides, PhotoLibrary Photos,
    ProblemReportService Problems, RoomRatingService Ratings, Func<int, string> Name)
{
    public UptimeStore? Uptime { get; init; }
    public AlertEngine? Alerts { get; init; }
    public AlertConfigStore? Config { get; init; }
}

/// <summary>
/// Paperwork (docs/paperwork.md): the handover pack of a room and the monthly service report, written only from what other parts of OpenVP recorded, with what
/// is missing said as such. It also keeps each room's contacts (<c>program01/paperwork/contacts.json</c>) and how incidents were fixed
/// (<c>history/paperwork/slot01.json</c>), and sends the report once a month. It never touches a room.
/// </summary>
public sealed class PaperworkService : IDisposable
{
    public const int MaxContacts = 20, MaxFixes = 1000, MaxMonthsBack = 13;
    /// <summary>How far before and after the month incidents are followed.</summary>
    private static readonly TimeSpan Around = TimeSpan.FromDays(31);
    private const int MailBytes = 8 * 1024 * 1024;

    private sealed class ContactFile { public List<RoomContact> Contacts { get; set; } = new(); }
    private sealed class FixFile { public Dictionary<string, FixNote> Fixes { get; set; } = new(); }

    private readonly PaperworkSources _from;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly ReportScheduler? _scheduler;

    /// <summary>A report went out by itself, or couldn't: a sentence for the activity feed.</summary>
    public event Action<string>? Sent;

    public PaperworkService(PaperworkSources from, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _from = from; _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (from.Config is not { } config || from.Alerts == null) return;
        _scheduler = new ReportScheduler(() => config.Current with { Report = new ReportSchedule { Enabled = config.Current.Monthly.Enabled, Frequency = "monthly", Day = config.Current.Monthly.Day, Time = config.Current.Monthly.Time } },
            _ => SendScheduledAsync(), Path.Combine(from.Processor.DataDirectory, "alerts", "monthly-state.json"), _clock, _zone, autoStart);
    }

    public bool CanSend => _from.Config != null && _from.Alerts != null;
    public MonthlyReportSettings Settings => _from.Config?.Current.Monthly ?? new();
    public Task<bool> Tick() => _scheduler!.Tick();
    public DateOnly ThisMonth { get { var d = TimeZoneInfo.ConvertTime(_clock(), _zone); return new(d.Year, d.Month, 1); } }

    /// <summary>Throws <see cref="ArgumentException"/> with a plain message, or <see cref="InvalidOperationException"/>.</summary>
    public MonthlyReportSettings Save(MonthlyReportSettings s) => _from.Config is not { } c ? throw new InvalidOperationException("Alerts are switched off on this server, so nothing can be sent.") : c.Save(c.Current with { Monthly = s }).Monthly;

    /// <summary>Whether there is a room in the slot: a program, a check, or devices on record.</summary>
    public bool Has(int slot) => _from.Processor.Slot(slot).Runtime != null || _from.Checks.Store.List(slot).Count > 0 || _from.Assets.Has(slot) || _from.Commissioning.Has(slot);

    /// <summary>"2026-11", or null for the last full month. Throws <see cref="ArgumentException"/>.</summary>
    public DateOnly Month(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ThisMonth.AddMonths(-1);
        if (!DateOnly.TryParseExact(text.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) throw new ArgumentException("Write the month like 2026-11.");
        return m > ThisMonth ? throw new ArgumentException("That month hasn't begun yet.") : m < ThisMonth.AddMonths(-MaxMonthsBack) ? throw new ArgumentException($"A report can go back at most {MaxMonthsBack} months.") : m;
    }

    private string Day(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private DateTimeOffset StartOf(DateOnly d) => ServiceMath.At(d, TimeSpan.Zero, _zone);

    // ------------------------------------------------------------------ the service report

    /// <summary>The numbers of some rooms in a month.</summary>
    public IReadOnlyList<ServiceRoom> Numbers(DateOnly month, IEnumerable<int> slots) => Between(StartOf(month), StartOf(month.AddMonths(1)), slots.ToList());

    private List<ServiceRoom> Between(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<int> slots)
    {
        var now = _clock();
        var (early, late) = (from - Around, to + Around < now ? to + Around : now);
        var s = Settings;
        QuietHours.TryTime(s.ReadyAt, out var readyAt);

        // Read once for every room: the files are per day, not per room.
        Dictionary<int, List<(DateTimeOffset From, DateTimeOffset To, bool Up)>>? running = null;
        DateTimeOffset? since = null;
        if (_from.Uptime is { } uptime)
        {
            running = new();
            since = UptimeCalculator.Walk(uptime.Read(early, late), early, late, (k, a, b, st) =>
            {
                if (k.Kind != 's' || !slots.Contains(k.Slot)) return;
                if (!running.TryGetValue(k.Slot, out var l)) running[k.Slot] = l = new();
                if (l.Count > 0 && l[^1].To == a && l[^1].Up == (st == UState.Up)) l[^1] = l[^1] with { To = b }; else l.Add((a, b, st == UState.Up));
            });
        }
        var history = _from.Alerts?.History(AlertEngine.MaxHistory);
        DateTimeOffset? alertsSince = history?.Count >= AlertEngine.MaxHistory ? history.Min(a => a.FirstTime) : null;
        var screens = (_from.Config?.Current.Channels ?? []).Where(c => c.Type == "desktop").Select(c => c.Id).Append("desktop").ToHashSet();

        return slots.Select(n =>
        {
            var checks = _from.Checks.Store.List(n).Where(c => c.Enabled).Select(c => c.Id).ToHashSet();
            var runs = new List<RoomCheckRun>();
            for (DateTimeOffset? before = late.AddTicks(1); before != null;)
            {
                var page = _from.Checks.History.Query(n, RoomCheckHistory.MaxQuery, before: before);
                runs.AddRange(page.Where(r => r.Finished >= early && r.Kind == RoomCheckRun.Suite));
                before = page.Count == RoomCheckHistory.MaxQuery && page[^1].Finished > early ? page[^1].Finished : null;
            }
            runs.Reverse();
            var devices = _from.Wear.Get(n, 1).Devices.ToDictionary(d => d.Id, d => (d.Name, d.InModel));
            var faults = _from.Wear.Faults(n, DateTimeOffset.MinValue, now);
            var watched = _from.Wear.Days(n, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, _zone).DateTime), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, _zone).DateTime).AddDays(-1)).Sum(d => d.WatchedSeconds);

            var gaps = new List<string>();
            if (running == null) gaps.Add("Alerts are switched off on this server, so there is no record of when the program ran, nor of who was told.");
            else if (since == null || since > from) gaps.Add(since == null || since >= to ? "There is no record of when the program ran in this month." : $"The record of when the program ran begins on {Day(since.Value)}.");
            var cutoff = now - TimeSpan.FromDays(_from.Checks.Store.Settings.KeepDays);
            if (cutoff > from) gaps.Add($"Results of room checks are kept for {_from.Checks.Store.Settings.KeepDays} days, so those from before {Day(cutoff)} aren't in this report.");
            if (!runs.Any(r => r.Finished >= from && r.Finished < to)) gaps.Add(checks.Count == 0 ? "No room check is set up, so nobody knows on which days the room was ready." : "No room check ran in this month, or none is kept any more, so nobody knows on which days the room was ready.");
            if (watched <= 0) gaps.Add("Nobody watched the devices for faults in this month: that needs feedback that a person confirmed in the room model, and a running program.");
            if (alertsSince > from) gaps.Add($"The record of alerts begins on {Day(alertsSince.Value)}, so for incidents before that it isn't known when somebody was told.");
            if (faults.Count >= RoomWearStore.MaxFaults && faults.Min(f => f.Start) is var oldest && oldest > from) gaps.Add($"Only the last {RoomWearStore.MaxFaults} faults are kept, so those before {Day(oldest)} are missing.");
            return ServiceMath.Room(new(n, _from.Name(n), from, to, now, _zone, readyAt, s.Weekdays, running == null ? null : running.GetValueOrDefault(n) ?? [], runs, checks,
                faults.Where(f => (f.End ?? now) >= early && f.Start <= late).ToList(), id => devices.TryGetValue(id, out var d) ? d : (id, false), history, alertsSince, id => !screens.Contains(id),
                _from.Problems.Store.List(n).Where(r => r.Time >= early && r.Time <= late).ToList(), Fixes(n), gaps));
        }).ToList();
    }

    private ServiceHtml.Extras More(int slot, DateOnly month)
    {
        var (from, to, last) = (StartOf(month), StartOf(month.AddMonths(1)), month.AddMonths(1).AddDays(-1));
        var days = _from.Wear.Days(slot, month, last);
        var names = _from.Wear.Get(slot, 1).Devices.ToDictionary(d => d.Id, d => d.Name);
        var devices = days.SelectMany(d => d.Devices).Where(d => d.Value.KnownSeconds > 0).GroupBy(d => d.Key).Select(g => (names.GetValueOrDefault(g.Key) ?? g.Key, g.Sum(d => d.Value.OnSeconds) / 3600, g.Sum(d => d.Value.KnownSeconds) / 3600)).ToList();
        var changes = _from.Assets.History(slot, AssetService.MaxChanges).Where(c => c.On is { } on ? on >= month && on <= last : c.Time >= from && c.Time < to).Reverse()
            .Select(c => ((c.On is { } on ? on.ToString("yyyy-MM-dd") : Day(c.Time)) + (c.Source == AssetChange.FromDevice || c.On != null ? "" : " (written down)"), c.Name,
                c.Field is AssetChange.Added or AssetChange.Removed ? $"Record {c.Field}" : $"{AssetFields.Text(c.Field)}: {c.From ?? "empty"} → {c.To ?? "empty"}{(c.Source == AssetChange.FromDevice ? " (the device said so)" : "")}")).ToList();
        (int, int)? ratings = null;
        if (_from.Ratings.Has(slot))
        {
            var rated = _from.Ratings.Get(slot, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock(), _zone).DateTime).DayNumber - month.DayNumber + 1).Days.Where(d => d.Date >= month && d.Date <= last).ToList();
            ratings = (rated.Sum(d => d.Up), rated.Sum(d => d.Down));
        }
        return new(days.Sum(d => d.WatchedSeconds) / 3600, devices, _from.Care.History(slot, CareService.MaxDone).Where(d => d.Time >= from && d.Time < to).Reverse().Select(d => (d.Time, d.Title, d.Name)).ToList(),
            _from.Care.List(slot).Where(v => v.State == "overdue").Select(v => v.Task.Title).ToList(), changes,
            _from.Assets.Get(slot).Assets.Where(a => a.WarrantyDays is <= AssetService.WarnDays).Select(a => $"{a.Name}: {(a.WarrantyDays < 0 ? "ended" : "ends")} {a[AssetFields.WarrantyEnds]}").ToList(), ratings);
    }

    /// <summary>The month's service report as one HTML file.</summary>
    public string ServiceReport(DateOnly month, IReadOnlyList<int> slots, int maxBytes = HtmlReport.DefaultMaxBytes) => Service(month, slots, maxBytes).Html;

    private (string Html, IReadOnlyList<ServiceRoom> Rooms) Service(DateOnly month, IReadOnlyList<int> slots, int maxBytes)
    {
        var s = Settings;
        var rooms = Numbers(month, slots);
        return (ServiceHtml.Build(month, s.Site, s.ReadyAt, s.Weekdays, _clock(), month == ThisMonth, rooms.Select(r => (r, More(r.Slot, month))).ToList(), _zone, maxBytes), rooms);
    }

    // ------------------------------------------------------------------ the handover pack

    /// <summary>What a room's pack still lacks, in words. Empty: nothing.</summary>
    public IReadOnlyList<string> Missing(int slot)
    {
        var res = new List<string>();
        if (_from.Processor.Slot(slot).Runtime == null) res.Add("No program is loaded.");
        if (Contacts(slot).Count == 0) res.Add("Nobody to call is written down.");
        var assets = _from.Assets.Get(slot);
        if (assets.Assets.Count == 0) res.Add("No device is on record.");
        if (assets.Suggested > 0) res.Add($"{(assets.Suggested == 1 ? "1 device" : $"{assets.Suggested} devices")} in the room model {(assets.Suggested == 1 ? "isn't" : "aren't")} confirmed, and so not listed.");
        if (assets.Assets.Where(a => a[AssetFields.Serial] == null).Select(a => a.Name).ToList() is { Count: > 0 } none) res.Add($"No serial number is known for {Names(none)}.");
        if (_from.Guides.State(slot) is var guide && guide.Guide?.Parts.Any(p => p.Visible) != true) res.Add("There is no how-to guide.");
        else if (guide.Outdated.Count > 0) res.Add("The how-to guide is out of date.");
        var checks = _from.Checks.Health(slot).Checks.Where(c => c.Enabled && c.Kind == RoomCheckRun.Suite).ToList();
        if (checks.Count == 0) res.Add("No room check is set up.");
        foreach (var c in checks.Where(c => c.Status != RoomHealth.Green)) res.Add($"The check “{c.Name}” isn't green.");
        res.Add(_from.Commissioning.LastSignOff(slot) switch { null => "The room was never signed off.", { Current: false } => "The sign-off is for another version of the program.", _ => "" });
        if (!_from.Care.Has(slot)) res.Add("No care task is set up.");
        return res.Where(r => r.Length > 0).ToList();
    }

    private static string Names(List<string> n) => string.Join(", ", n.Take(8)) + (n.Count > 8 ? $" and {n.Count - 8} more" : "");

    /// <summary>The room's handover pack as one HTML file.</summary>
    public string Handover(int slot, int maxBytes = HtmlReport.DefaultMaxBytes)
    {
        var now = _clock();
        var room = _from.Name(slot);
        var s = _from.Processor.Slot(slot);
        string When(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        static string C(string? v) => string.IsNullOrWhiteSpace(v) ? ServiceHtml.NotKnown : v;
        static string T(string? v) => SecretWords.Clean(v, []);

        var h = new HtmlReport($"Handover: {room}", string.Join(" · ", new[] { Settings.Site, room == $"Slot {slot}" ? "" : $"slot {slot}", When(now) }.Where(x => x.Length > 0)), maxBytes);
        var missing = Missing(slot);
        if (missing.Count == 0) h.Verdict(ReportTone.Good, "Complete", "Every part of this pack has something in it.");
        else h.Verdict(ReportTone.Unsure, "Not complete", string.Join("\n", missing));
        h.Facts(("Written", HtmlReport.When(now, _zone)), ("Program", s.Runtime?.ProgramName), ("Program file", s.ProgramPath is { } p ? Path.GetFileName(p) : null), ("Written by", $"OpenVP {EvidenceReport.Version}, from what it has on record"));

        h.Heading("Who to call");
        var contacts = Contacts(slot);
        if (contacts.Count == 0) h.Note("Nobody is written down.");
        else h.Table(["For", "Name", "Phone", "Email", "Note"], contacts.Select(c => (IReadOnlyList<ReportCell>)[c.Role, c.Name, c.Phone, c.Email, c.Note]));

        h.Heading("What is installed");
        var assets = _from.Assets.Get(slot).Assets;
        if (assets.Count == 0) h.Note("No device is on record.");
        else
        {
            h.Table(["Device", "Maker and model", "Serial number", "Firmware", "Address", "Installed", "Warranty until"], assets.Select(a => (IReadOnlyList<ReportCell>)
            [
                new(a.Name, a[AssetFields.Kind] is { } k ? RoomKinds.Text(k) : null), C($"{a[AssetFields.Maker]} {a[AssetFields.Model]}".Trim()), C(a[AssetFields.Serial]), C(a[AssetFields.Firmware]),
                new(C(a[AssetFields.Address] ?? a[AssetFields.Mac]), a[AssetFields.Address] != null && a[AssetFields.Mac] is { } mac ? mac : a.Connection), C(a[AssetFields.Installed]), C(a[AssetFields.WarrantyEnds])
            ]));
            foreach (var a in assets.Where(a => a[AssetFields.Notes] != null)) h.Text($"{a.Name}: {a[AssetFields.Notes]}");
        }

        h.PageBreak().Heading("How to use the room");
        if (_from.Guides.State(slot) is not { Guide: { } g } state || !g.Parts.Any(x => x.Visible)) h.Note("There is no guide yet.");
        else
        {
            if (state.Outdated.Count > 0) h.Note(GuideService.OutdatedNote);
            var seen = new HashSet<string>();
            foreach (var part in g.Parts.Where(x => x.Visible))
            {
                h.Heading(part.ShownTitle, 3);
                foreach (var line in part.ShownText.Split('\n')) h.Text(line);
                if (part.ShownPhoto is { } id && seen.Add(id) && _from.Photos.Read(slot, id) is { } x) h.Picture(x.Data, x.Photo.Caption.Length > 0 ? x.Photo.Caption : part.ShownTitle);
            }
        }

        h.PageBreak().Heading("Room checks and their results");
        var checks = _from.Checks.Health(slot).Checks.Where(c => c.Kind == RoomCheckRun.Suite).ToList();
        if (checks.Count == 0) h.Note("No room check is set up, so nothing tests this room by itself.");
        else h.Table(["Check", "Now", "Why", "Last tested"], checks.Select(c => (IReadOnlyList<ReportCell>)
        [
            new(T(c.Name), c.Depth == null ? null : c.Depth == "full" ? "full: presses things" : c.Depth == "quiet" ? "quiet: only looks" : c.Depth),
            !c.Enabled ? new("Off", Badge: ReportTone.Plain) : c.Status == RoomHealth.Green ? new("Passed", Badge: ReportTone.Good) : c.Status == RoomHealth.Red ? new("Failed", Badge: ReportTone.Bad) : new("Not known", Badge: ReportTone.Unsure),
            T(c.Reason), c.LastTested is { } l ? new(When(l.Finished), $"{l.Passed} passed, {l.Failed} failed, {l.Skipped} skipped") : new("never")
        ]));

        h.Heading("Commissioning");
        if (_from.Commissioning.LastSignOff(slot) is not { } signed) h.Note("The room was never signed off in OpenVP.");
        else
        {
            var o = signed.SignOff;
            if (!signed.Current) h.Note("The room runs another version of its program now, so this sign-off is out of date.", ReportTone.Bad);
            h.Text($"Signed off {When(o.Time)} by {o.Name} (account: {o.By}), for the program {T(o.Program.Name)}.").Text(T(o.Note));
            h.Facts(("Program file", T(o.Program.File)), ("Program file SHA-256", o.Program.Sha256), ("Sign-off number", o.Id));
            CommissioningReport.Items(h, o.Items, _zone, 3);
        }

        h.Heading("Care");
        var care = _from.Care.List(slot);
        if (care.Count == 0) h.Note("No care task is set up.");
        else h.Table(["Task", "How", "How often", "Next due", "Last done"], care.Select(v => (IReadOnlyList<ReportCell>)
            [v.Task.Title, v.Task.Instructions, v.Task.Every == 1 ? $"every {v.Task.Unit}" : $"every {v.Task.Every} {v.Task.Unit}s", v.State == "off" ? "off" : v.Due.ToString("yyyy-MM-dd"), v.Last is { } d ? new(Day(d.Time), d.Name) : new("never")]));

        h.Heading("About this pack").Text("Everything in it comes from what OpenVP has on record at the time it was written. “Not known” means that nobody wrote it down and OpenVP can't see it. There are no passwords in it: hand those over another way.");
        return h.SignOff($"{room} was handed over as it is described here.", "Handed over by", "Received by").Build();
    }

    // ------------------------------------------------------------------ sending

    /// <summary>The name of a document's file.</summary>
    public static string FileName(string document, int? slot, DateOnly? month) => $"openvp-{document}{(slot is { } n ? $"-slot{n:00}" : "")}{(month is { } m ? $"-{m:yyyy-MM}" : "")}.html";

    /// <summary>Sends the service report of a month about every room or one, or a room's handover pack. Throws <see cref="InvalidOperationException"/> when it can't go out.</summary>
    /// <param name="channels">Channel ids; null for the ones in the settings.</param>
    public async Task<AlertView> SendAsync(string document, int? slot, DateOnly month, IEnumerable<string>? channels = null)
    {
        if (_from.Alerts is not { } alerts) throw new InvalidOperationException("Alerts are switched off on this server, so nothing can be sent.");
        string title, text, html, file;
        if (document == "handover")
        {
            var n = slot ?? throw new ArgumentException("Say which slot the handover pack is for.");
            var missing = Missing(n);
            (title, text, html, file) = ($"Handover pack: {_from.Name(n)}", missing.Count == 0 ? "It is complete." : "Still missing:\n" + string.Join("\n", missing.Select(m => "- " + m)), Handover(n, MailBytes), FileName(document, n, null));
        }
        else
        {
            var slots = slot is { } one ? [one] : _from.Processor.Slots.Select(s => s.Number).Where(Has).ToList();
            var (page, rooms) = Service(month, slots, MailBytes);
            (title, text, html, file) = ($"Service report, {ServiceHtml.MonthName(month)}{(slot is { } o ? $": {_from.Name(o)}" : Settings.Site.Length > 0 ? $": {Settings.Site}" : "")}", ServiceHtml.Summary(rooms, Settings.ReadyAt), page, FileName("service", slot, month));
        }
        // The alert history and the desktop notifications reach accounts that may only see some slots, so those get no room.
        return await alerts.SendReportAsync(slot == null ? title : document == "handover" ? "Handover pack" : $"Service report, {ServiceHtml.MonthName(month)}", "Room health, Paperwork has it.", html, [], channels ?? Settings.Channels,
            change: (ch, n) => ch.Type == "desktop" ? n with { Html = null } : n with { Title = title, Text = text, HtmlFile = file, ConsoleUrl = string.IsNullOrEmpty(n.ConsoleUrl) ? null : n.ConsoleUrl.TrimEnd('/') + "/health.html#paperwork" });
    }

    private async Task SendScheduledAsync()
    {
        var month = ThisMonth.AddMonths(-1);
        try
        {
            var v = await SendAsync("service", null, month);
            var bad = v.Deliveries.Count(d => d.Status == "failed");
            Sent?.Invoke($"Sent the service report of {ServiceHtml.MonthName(month)} ({v.Deliveries.Count - bad} of {v.Deliveries.Count} {(v.Deliveries.Count == 1 ? "channel" : "channels")} ok)");
        }
        catch (Exception e) { Sent?.Invoke($"The service report of {ServiceHtml.MonthName(month)} couldn't be sent: {e.Message}"); }
    }

    // ------------------------------------------------------------------ contacts, and how it was fixed

    private string ContactsOf(int slot) => Path.Combine(DataLayout.SlotFolder(_from.Processor.DataDirectory, slot), "paperwork", "contacts.json");
    private string FixesOf(int slot) => Path.Combine(_from.Processor.DataDirectory, "history", "paperwork", $"slot{slot:00}.json");

    public IReadOnlyList<RoomContact> Contacts(int slot)
    {
        lock (_gate)
            return (IntegrationFiles.Load<ContactFile>(ContactsOf(slot)).Contacts ?? []).Select(c => { try { return c == null ? null : Valid(c); } catch (ArgumentException) { return null; } }).OfType<RoomContact>().Take(MaxContacts).ToList();
    }

    /// <summary>Replaces a room's contacts. Throws <see cref="ArgumentException"/>, or <see cref="InvalidOperationException"/> when they can't be saved.</summary>
    public IReadOnlyList<RoomContact> SaveContacts(int slot, IReadOnlyList<RoomContact> contacts)
    {
        if (contacts.Count > MaxContacts) throw new ArgumentException($"A room can have at most {MaxContacts} contacts.");
        var list = contacts.Select(Valid).ToList();
        lock (_gate) Write(ContactsOf(slot), new ContactFile { Contacts = list });
        return list;
    }

    private static string? Line(string? s, int max, string what)
    {
        var v = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return v.Length == 0 ? null : v.Length <= max ? v : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }

    private static RoomContact Valid(RoomContact c) =>
        new(Line(c.Role, 80, "purpose") ?? "", Line(c.Name, 80, "name") ?? throw new ArgumentException("Give every contact a name."), Line(c.Phone, 40, "phone number"), Line(c.Email, 120, "email address"), Line(c.Note, 200, "note"));

    private IReadOnlyDictionary<string, FixNote> Fixes(int slot)
    {
        lock (_gate)
            return (IntegrationFiles.Load<FixFile>(FixesOf(slot)).Fixes ?? new()).Where(f => f.Value is { Name: not null, By: not null, How: FixNote.Remote or FixNote.OnSite or FixNote.Self }).ToDictionary(f => f.Key, f => f.Value);
    }

    /// <summary>The room's incidents that began or went on in the last <paramref name="days"/> days, newest first.</summary>
    public IReadOnlyList<ServiceIncident> Incidents(int slot, int days = 62) { var now = _clock(); return Between(now.AddDays(-days), now.AddSeconds(1), [slot])[0].Incidents.Reverse().ToList(); }

    /// <summary>Writes down how an incident was fixed; no <paramref name="how"/> takes it back. Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>, or <see cref="InvalidOperationException"/>.</summary>
    public ServiceIncident SetFix(int slot, string id, string? how, string? name, string? note, string by)
    {
        if (how is not (null or FixNote.Remote or FixNote.OnSite or FixNote.Self)) throw new ArgumentException("It was fixed remote, onsite or self (it came back by itself).");
        var fix = how == null ? null : new FixNote(how, Line(name, 80, "name") ?? throw new ArgumentException("Write down who says so."), Line(note, 500, "note"), by, _clock());
        var incident = Incidents(slot, 92).FirstOrDefault(i => i.Id == id) ?? throw new KeyNotFoundException("There's no such incident on record.");
        lock (_gate)
        {
            var all = new Dictionary<string, FixNote>(Fixes(slot));
            all.Remove(id);
            if (fix != null) all[id] = fix;
            Write(FixesOf(slot), new FixFile { Fixes = all.OrderByDescending(f => f.Value.Time).Take(MaxFixes).ToDictionary(f => f.Key, f => f.Value) });
        }
        return incident with { Fix = fix };
    }

    private static void Write<T>(string path, T file)
    {
        try { IntegrationFiles.Save(path, file, ownerOnly: true); } // people's names and numbers
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"It couldn't be saved: {e.Message}", e); }
    }

    public void Dispose() => _scheduler?.Dispose();
}
