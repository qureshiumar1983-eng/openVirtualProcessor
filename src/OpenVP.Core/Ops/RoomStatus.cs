using System.Text;
using OpenVP.Core.Alerts;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Ops;

/// <summary>One room in the status.</summary>
/// <param name="Status">Green, amber (nobody knows) or red, as in <see cref="RoomHealth"/>.</param>
/// <param name="Text">What is wrong, or why nobody knows, as short sentences without a full stop, the most important first. Empty when green.</param>
/// <param name="Checking">A check is going on now.</param>
public sealed record RoomStatusRow(int Slot, string Name, string Status, IReadOnlyList<string> Text, DateTimeOffset? LastChecked, bool Checking)
{
    /// <summary>The room is running with a temporary workaround (and is never green then).</summary>
    public bool Workaround { get; init; }
    /// <summary>What people know is broken, with what to do meanwhile (docs/known-issues.md). It doesn't change <see cref="Status"/>.</summary>
    public IReadOnlyList<KnownIssues.KnownIssueShown> Issues { get; init; } = [];
}

/// <summary>How every room is, for people who don't know the programs. Problems come first.</summary>
public sealed record RoomStatusReport(DateTimeOffset Time, string Headline, int Green, int Amber, int Red, IReadOnlyList<RoomStatusRow> Rooms)
{
    public bool AllWell => Rooms.Count > 0 && Green == Rooms.Count;
}

/// <summary>
/// The morning room status (docs/room-status.md): every room green, amber or red in plain words, from the room checks, the state of the programs and the
/// names in the room models, and one message a day with it through the alert channels. It only reads: it never starts a check.
/// </summary>
public sealed class RoomStatusService : IDisposable
{
    private const int MaxLines = 4;

    private readonly Processor _processor;
    private readonly RoomCheckService _checks;
    private readonly RoomModels? _rooms;
    private readonly AlertConfigStore? _config;
    private readonly AlertEngine? _alerts;
    private readonly ActivityLog? _activity;
    private readonly Func<int, string, string, DateTimeOffset?>? _missed;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly ReportScheduler? _scheduler;

    /// <param name="missed">When a schedule last had to pass over this check (slot, kind, id) because OpenVP was off, or null.</param>
    public RoomStatusService(Processor processor, RoomCheckService checks, RoomModels? rooms = null, AlertConfigStore? config = null, AlertEngine? alerts = null, ActivityLog? activity = null,
        Func<int, string, string, DateTimeOffset?>? missed = null, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null, bool autoStart = true)
    {
        _processor = processor; _checks = checks; _rooms = rooms; _config = config; _alerts = alerts; _activity = activity; _missed = missed;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _zone = zone ?? TimeZoneInfo.Local;
        if (config == null || alerts == null) return;
        // The health report's scheduler, with this message's own time.
        _scheduler = new ReportScheduler(() => config.Current with { Report = new ReportSchedule { Enabled = config.Current.Morning.Enabled, Time = config.Current.Morning.Time } },
            _ => SendScheduledAsync(), Path.Combine(processor.DataDirectory, "alerts", "status-state.json"), _clock, _zone, autoStart);
    }

    /// <summary>The temporary workaround a room is running with, or null.</summary>
    public Func<int, string?>? WorkingAround { get; set; }
    /// <summary>The known issues that show in a room now.</summary>
    public Func<int, IReadOnlyList<KnownIssues.KnownIssueShown>>? Known { get; set; }

    /// <summary>False when alerts are switched off on this server: there is a page but no message, and no settings.</summary>
    public bool CanSend => _config != null && _alerts != null;
    public MorningStatusSettings Settings => _config?.Current.Morning ?? new();
    /// <summary>Looks once whether the message is due (the timer does this twice a minute). True when it was.</summary>
    public Task<bool> Tick() => _scheduler!.Tick();

    /// <summary>Checks and saves the settings. Throws <see cref="ArgumentException"/> with a plain message.</summary>
    public MorningStatusSettings Save(MorningStatusSettings s)
    {
        if (_config == null) throw new InvalidOperationException("Alerts are switched off on this server.");
        foreach (var n in s.Names.Keys) if (!_processor.IsValidSlot(n)) throw new ArgumentException($"There's no slot {n}.");
        return _config.Save(_config.Current with { Morning = s }).Morning;
    }

    // ------------------------------------------------------------------ the status

    /// <summary>The room's name: the one given for the status, else the room model's, else the slot's, else "Slot 3".</summary>
    public string NameOf(int slot) => Settings.Names.GetValueOrDefault(slot) ?? OwnName(slot);

    /// <summary>The name without the one given for the status.</summary>
    public string OwnName(int slot) =>
        _rooms?.Get(slot)?.Name is { Length: > 0 } n ? n : _processor.Slot(slot).Name is { } s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : $"Slot {slot}";

    /// <param name="visible">Which slots to tell about; null for all.</param>
    public RoomStatusReport Build(Func<int, bool>? visible = null)
    {
        var now = _clock();
        var rows = _checks.HealthAll().Where(h => visible?.Invoke(h.Slot) != false).Select(h => Row(h, now))
            .OrderBy(r => r.Status == RoomHealth.Red ? 0 : r.Status == RoomHealth.Amber ? 1 : 2).ThenBy(r => r.Slot).ToList();
        int Count(string s) => rows.Count(r => r.Status == s);
        int green = Count(RoomHealth.Green), amber = Count(RoomHealth.Amber), red = Count(RoomHealth.Red);
        return new RoomStatusReport(now, Headline(rows.Count, green, amber, red, rows.Count(r => r.Workaround && r.Status == RoomHealth.Amber)), green, amber, red, rows);
    }

    private static string Headline(int all, int green, int amber, int red, int around)
    {
        if (all == 0) return "There are no rooms to report on";
        if (green == all) return all == 1 ? "The room is OK" : $"All {all} rooms are OK";
        if (around == all) return all == 1 ? "The room is running with a workaround" : $"All {all} rooms are running with a workaround";
        if (amber == all && around == 0) return all == 1 ? "The room wasn't checked, so nobody knows if it works" : "No room was checked, so nobody knows if they work";
        var parts = new List<string>();
        if (red > 0) parts.Add($"{red} {(red == 1 ? "room has" : "rooms have")} a problem");
        if (around > 0) parts.Add($"{around} {(red > 0 ? "" : around == 1 ? "room " : "rooms ")}{(around == 1 ? "is" : "are")} running with a workaround");
        amber -= around;
        if (amber > 0) parts.Add($"{amber} {(red > 0 ? "" : amber == 1 ? "room " : "rooms ")}{(amber == 1 ? "wasn't" : "weren't")} checked");
        if (green > 0) parts.Add($"{green} {(green == 1 ? "is" : "are")} OK");
        return string.Join(", ", parts);
    }

    private RoomStatusRow Row(SlotHealth h, DateTimeOffset now)
    {
        var slot = _processor.Slot(h.Slot);
        var red = new List<string>();
        var amber = new List<string>();
        var around = WorkingAround?.Invoke(h.Slot);
        if (around != null) amber.Add(RoomStateReader.Lower(around));
        // A check that passed at night says nothing about a program that has stopped since.
        if (slot.State == SlotState.Error) red.Add("the room's program has stopped because of an error");
        else if (slot.Runtime != null && slot.State != SlotState.Running) red.Add("the room's program isn't running");
        else
        {
            var model = _rooms?.Get(h.Slot);
            var on = h.Checks.Where(c => c.Enabled).ToList();
            foreach (var c in on.Where(c => c.Status == RoomHealth.Red)) red.AddRange(Problems(c.Latest!, model));
            foreach (var c in on.Where(c => c.Status != RoomHealth.Red && !(around != null && c.Reason.StartsWith(RoomCheckService.WithWorkaround, StringComparison.Ordinal)))) if (Unknown(h.Slot, c, now) is { } why) amber.Add(why);
            if (on.Count == 0) amber.Add(slot.Runtime == null ? "no program is loaded for this room" : "no check is set up for this room, so nobody knows if it works");
        }
        var lines = red.Concat(amber).Distinct().ToList();
        if (lines.Count > MaxLines) lines = [.. lines.Take(MaxLines - 1), $"and {lines.Count - MaxLines + 1} more"];
        return new RoomStatusRow(h.Slot, NameOf(h.Slot), red.Count > 0 ? RoomHealth.Red : amber.Count > 0 ? RoomHealth.Amber : RoomHealth.Green, lines, h.LastTested, h.Running != null) { Workaround = around != null, Issues = Known?.Invoke(h.Slot) ?? [] };
    }

    private static List<string> Problems(RoomCheckRun run, RoomModel? model)
    {
        var said = new List<string>();
        if (run.Reason.StartsWith(RoomCheckService.NotBackToNormal, StringComparison.Ordinal)) said.Add("the room may have been left on after the check, because putting it back failed");
        if (run.Kind == RoomCheckRun.Replay) said.Add("it didn't behave as it did when it was recorded");
        else said.AddRange(run.Tests.Where(t => t.Status is Testing.TestStatus.Fail or Testing.TestStatus.Error).Select(t => RoomStatusWords.Failed(t, model)));
        if (said.Count == 0) said.Add("the check ran out of time before it was finished");
        return said;
    }

    /// <summary>Why this check says nothing about the room now, or null when it passed and that still counts.</summary>
    private string? Unknown(int slot, RoomCheckHealth c, DateTimeOffset now)
    {
        // The check's own result may count for more than a day; the reader wants to know about last night.
        if (_missed?.Invoke(slot, c.Kind, c.CheckId) is { } skipped && now - skipped < TimeSpan.FromHours(24) && !(c.Latest?.Finished > skipped))
            return "the planned check didn't run, because OpenVP was off at the time";
        if (c.Status == RoomHealth.Green) return null;
        if (c.Reason == RoomCheckService.AfterWorkaround) return "it was last checked while a workaround was on, so it has to be checked again";
        if (c.Latest is not { } last) return "it has never been checked";
        var before = c.LastTested is { Status: RoomHealth.Red } ? ", and the last check that was done found a problem" : "";
        if (!last.Tested) return $"it couldn't be checked: {RoomStatusWords.CouldNot(last.Reason, slot)}{before}";
        if (c.Kind == RoomCheckRun.Suite && _checks.Store.Get(slot, c.CheckId)?.SuiteChanged > last.Started) return $"the check was changed and hasn't run since{before}";
        return $"it hasn't been checked since {TimeZoneInfo.ConvertTime(last.Finished, _zone):yyyy-MM-dd HH:mm}{before}";
    }

    // ------------------------------------------------------------------ the message

    public static string Title(RoomStatusReport r) => $"Room status: {r.Headline}";

    /// <summary>A room as one line: "Boardroom 6: the display didn't turn on".</summary>
    public static string Line(RoomStatusRow r) => $"{r.Name}: {(r.Text.Count == 0 ? "OK" : string.Join("; ", r.Text))}";

    /// <summary>The message for chat and push channels: problems, then what wasn't checked, then the names of the rooms that are OK.</summary>
    public string Text(RoomStatusReport r)
    {
        var sb = new StringBuilder();
        void Group(string title, string status, bool workaround = false)
        {
            var rows = r.Rooms.Where(x => x.Status == status && (status != RoomHealth.Amber || x.Workaround == workaround)).ToList();
            if (rows.Count == 0) return;
            sb.AppendLine(title);
            foreach (var x in rows) sb.AppendLine($"- {Line(x)}");
        }
        Group("Problems", RoomHealth.Red);
        Group("Running with a workaround", RoomHealth.Amber, true);
        Group("Not checked", RoomHealth.Amber);
        if (r.Green > 0) sb.AppendLine($"OK: {string.Join(", ", r.Rooms.Where(x => x.Status == RoomHealth.Green).Select(x => x.Name))}");
        if (r.Rooms.Count == 0) sb.AppendLine("No program is loaded and no room check is set up.");
        sb.Append($"As of {Local(r.Time)}.");
        return sb.ToString();
    }

    private string Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).ToString("yyyy-MM-dd HH:mm");

    /// <summary>The message as an email: one self-contained page with inline styles.</summary>
    public string Html(RoomStatusReport r)
    {
        static string E(string s) => AlertFormats.Esc(s);
        var sb = new StringBuilder("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Room status</title></head>");
        sb.Append("<body style=\"margin:0;padding:16px;background:#f3f5f8;font-family:Segoe UI,Arial,sans-serif;color:#1b2330\"><div style=\"max-width:640px;margin:0 auto;background:#fff;border:1px solid #d2d9e2;border-radius:8px;padding:18px\">");
        sb.Append($"<div style=\"font-size:22px;font-weight:600\">{E(r.Headline)}</div><div style=\"font-size:13px;color:#586374;margin:2px 0 12px\">Room status, {Local(r.Time)}</div>");
        sb.Append("<table style=\"border-collapse:collapse;width:100%\">");
        foreach (var x in r.Rooms)
        {
            var (word, color, bg) = x.Status switch { RoomHealth.Red => ("Problem", "#a31d1d", "#fde2e2"), RoomHealth.Amber => (x.Workaround ? "Workaround" : "Not checked", "#6e4a00", "#fdf0c9"), _ => ("OK", "#14633f", "#d9f2e6") };
            sb.Append($"<tr><td style=\"padding:10px 10px 10px 0;border-top:1px solid #e6eaf0;vertical-align:top;white-space:nowrap\"><span style=\"background:{bg};color:{color};font-size:13px;font-weight:600;padding:3px 8px;border-radius:10px\">{word}</span></td>");
            sb.Append($"<td style=\"padding:10px 0;border-top:1px solid #e6eaf0;font-size:15px\"><b>{E(x.Name)}</b>");
            foreach (var t in x.Text) sb.Append($"<div>{E(Sentence(t))}</div>");
            sb.Append($"<div style=\"font-size:12px;color:#586374\">{(x.LastChecked is { } at ? "Last checked " + Local(at) : "Never checked")}</div></td></tr>");
        }
        return sb.Append("</table></div></body></html>").ToString();
    }

    /// <summary>With a capital and a full stop.</summary>
    public static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + ".";

    /// <summary>Sends the status now. Throws <see cref="InvalidOperationException"/> when there is no channel to send it through.</summary>
    /// <param name="channels">Channel ids; null for the ones in the settings.</param>
    public async Task<AlertView> SendAsync(IEnumerable<string>? channels = null, bool test = false, string? who = null)
    {
        if (_alerts == null) throw new InvalidOperationException("Alerts are switched off on this server.");
        var r = Build();
        var (text, html) = (Text(r), Html(r));
        // The alert history and the desktop notifications reach accounts that may only see some slots, so those get the counts without the rooms.
        var view = await _alerts.SendReportAsync((test ? "Test: " : "") + Title(r), "The Room status page has the rooms.", html, [], channels ?? Settings.Channels,
            change: (ch, n) => ch.Type == "desktop" ? n with { Html = null } : n with { Text = text, ConsoleUrl = string.IsNullOrEmpty(n.ConsoleUrl) ? null : n.ConsoleUrl.TrimEnd('/') + "/status.html" });
        var bad = view.Deliveries.Count(d => d.Status == "failed");
        _activity?.Add("report", $"Sent the {(test ? "room status as a test" : "morning room status")}: {r.Headline} ({view.Deliveries.Count - bad} of {view.Deliveries.Count} {(view.Deliveries.Count == 1 ? "channel" : "channels")} ok)", null, who ?? Actors.Auto);
        return view;
    }

    private async Task SendScheduledAsync()
    {
        if (!Settings.WhenAllWell && Build().AllWell)
        {
            _activity?.Add("report", "Every room is OK, so no morning room status was sent", null, Actors.Auto);
            return;
        }
        try { await SendAsync(); }
        catch (Exception e) { _activity?.Add("report", $"The morning room status couldn't be sent: {e.Message}", null, Actors.Auto); }
    }

    public void Dispose() => _scheduler?.Dispose();
}
