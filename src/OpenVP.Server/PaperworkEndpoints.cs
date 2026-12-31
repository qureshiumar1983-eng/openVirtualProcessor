using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Paperwork;
using OpenVP.Core.Reports;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>The handover pack and the service report (docs/paperwork.md) for the Room health page and REST; the MCP tool uses the same shapes.</summary>
internal static class PaperworkEndpoints
{
    private static object Times(ServiceTimes t) => new { known = t.Known, medianMinutes = Minutes(t.Median), longestMinutes = Minutes(t.Longest) };
    private static double? Minutes(TimeSpan? t) => t is { } x ? Math.Round(x.TotalMinutes, 1) : null;

    public static object Shape(ServiceIncident i) => new
    {
        id = i.Id, began = i.Began, start = i.Start, startSeen = i.StartSeen, lastGood = i.LastGood, end = i.End, ended = i.End == null ? "open" : i.Ended switch { EndKnown.Seen => "seen", EndKnown.ByThen => "byThen", _ => "notKnown" },
        what = i.What, told = i.Told, toldHow = i.ToldHow, detectMinutes = Minutes(i.Detect), fixMinutes = Minutes(i.Fixed), workingMinutes = Minutes(i.Working),
        fix = i.Fix is { } f ? new { how = f.How, name = f.Name, note = f.Note, by = f.By, time = f.Time } : null
    };

    public static object Shape(ServiceRoom r) => new
    {
        slot = r.Slot, room = r.Room, readyPercent = r.ReadyPercent, readyDays = r.Ready, knownDays = r.Known, days = r.Days.Count,
        notReady = r.Days.Where(d => d.State != ReadyDay.Ready).Select(d => new { date = d.Date, known = d.State != ReadyDay.Unknown, why = d.Why }),
        incidentsBegan = r.Began.Count(), detect = Times(r.Detect), fix = Times(r.Fixed), firstSignToWorking = Times(r.Working),
        remote = r.Began.Count(i => i.Fix?.How == FixNote.Remote), onsite = r.Began.Count(i => i.Fix?.How == FixNote.OnSite), self = r.Began.Count(i => i.Fix?.How == FixNote.Self), nobodySaid = r.Began.Count(i => i.Fix == null),
        shortInterruptions = r.ShortStops, runningPercent = r.RunningPercent, runningHours = Math.Round(r.RunningHours, 1), stoppedHours = Math.Round(r.StoppedHours, 1), unrecordedHours = Math.Round(r.UnrecordedHours, 1),
        checks = new { passed = r.Green, failed = r.Red, couldNotTell = r.Amber }, gaps = r.Gaps, incidents = r.Incidents.Select(Shape)
    };

    /// <summary>The numbers with what they mean.</summary>
    public static object Service(PaperworkService p, DateOnly month, IEnumerable<int> slots) => new
    {
        month = month.ToString("yyyy-MM"), readyAt = p.Settings.ReadyAt, weekdaysOnly = p.Settings.Weekdays, monthIsOver = month < p.ThisMonth, rooms = p.Numbers(month, slots).Select(Shape),
        definitions = ServiceHtml.Definitions(p.Settings.ReadyAt, p.Settings.Weekdays).Select(d => new { number = d.Name, meaning = d.Text })
    };

    public static object Room(PaperworkService p, int n, string name) => new { slot = n, room = name, contacts = p.Contacts(n), missing = p.Missing(n), handover = $"/api/slots/{n}/paperwork/handover", service = $"/api/slots/{n}/paperwork/service" };

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, PaperworkService paper, Func<int, string> nameOf, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (JsonException) { return Error(400, "One of the values has the wrong type."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(paper.CanSend ? 500 : 409, e.Message); }
        }
        // A file to save, never a page of this site; the sandbox is for a browser that shows it anyway.
        static IResult Html(HttpContext ctx, string html, string file)
        {
            ctx.Response.Headers.ContentSecurityPolicy = HtmlReport.Csp + "; sandbox";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8", file);
        }
        List<int> Mine() => processor.Slots.Select(s => s.Number).Where(n => (Principal.Current?.CanSlot(n) ?? true) && paper.Has(n)).ToList();
        IResult Report(HttpContext ctx, IReadOnlyList<int> slots, int? one, string? month, string? format) => Try(() =>
        {
            if (format is not (null or "html" or "json")) return Error(400, "format is html or json.");
            var m = paper.Month(month);
            return format == "json" ? Results.Ok(Service(paper, m, slots)) : Html(ctx, paper.ServiceReport(m, slots), PaperworkService.FileName("service", one, m));
        });
        static T Field<T>(JsonElement body, string key, T was) => body.ValueKind != JsonValueKind.Object ? throw new ArgumentException("Send a JSON object.") : body.TryGetProperty(key, out var v) ? v.Deserialize<T>(AlertJson.Options) ?? was : was;
        static string? Text(JsonElement body, string key) => Field<string?>(body, key, null);
        object Config() => new { canSend = paper.CanSend, settings = paper.Settings, lastMonth = paper.ThisMonth.AddMonths(-1).ToString("yyyy-MM") };

        app.MapGet("/api/health/paperwork", () => Results.Ok(new { month = paper.ThisMonth.ToString("yyyy-MM"), monthsBack = PaperworkService.MaxMonthsBack, rooms = Mine().Select(n => Room(paper, n, nameOf(n))).ToList() }));
        app.MapGet("/api/health/paperwork/service", (HttpContext ctx, string? month, string? format) => Report(ctx, Mine(), null, month, format));
        slotApi.MapGet("/paperwork", (int n) => Results.Ok(new { paperwork = Room(paper, n, nameOf(n)), incidents = paper.Incidents(n).Select(Shape) }));
        slotApi.MapGet("/paperwork/handover", (int n, HttpContext ctx) => Html(ctx, paper.Handover(n), PaperworkService.FileName("handover", n, null)));
        slotApi.MapGet("/paperwork/service", (int n, HttpContext ctx, string? month, string? format) => Report(ctx, [n], n, month, format));

        // {"contacts": [{"role": "Room support", "name": "Kim", "phone": "...", "email": "...", "note": "..."}]}: the whole list
        slotApi.MapPut("/paperwork/contacts", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("contacts", out var list) || list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.Object)) return Error(400, "Send {\"contacts\": [{\"role\": \"…\", \"name\": \"…\"}]}.");
            var saved = paper.SaveContacts(n, list.Deserialize<List<RoomContact>>(AlertJson.Options)!);
            note(ctx, "paperwork.contacts", $"Changed whom to call about the room in slot {n}", n);
            return Results.Ok(new { contacts = saved });
        }));
        // {"how": "remote", "name": "Kim", "note": "..."}; "how": null takes it back
        slotApi.MapPut("/paperwork/incidents/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var i = paper.SetFix(n, id, Text(body, "how"), Text(body, "name"), Text(body, "note"), Principal.Current?.Display ?? "someone");
            note(ctx, "paperwork.fixed", i.Fix == null ? $"Took back how an incident in slot {n} was fixed" : $"An incident in slot {n} was fixed {FixNote.Text(i.Fix.How)}, says {i.Fix.Name}", n);
            return Results.Ok(Shape(i));
        }));

        app.MapGet("/api/paperwork/settings", () => Results.Ok(Config()));
        app.MapPut("/api/paperwork/settings", (HttpContext ctx, JsonElement body) => Try(() =>
        {
            var was = paper.Settings;
            paper.Save(new MonthlyReportSettings
            {
                Enabled = Field(body, "enabled", was.Enabled), Day = Field(body, "day", was.Day), Time = Field(body, "time", was.Time), Channels = Field(body, "channels", was.Channels), ReadyAt = Field(body, "readyAt", was.ReadyAt),
                Weekdays = Field(body, "weekdays", was.Weekdays), Site = Field(body, "site", was.Site)
            });
            note(ctx, "settings", "Changed the monthly service report", null);
            return Results.Ok(Config());
        }));
        // {"document": "service" or "handover", "slot": 1, "month": "2026-11", "channels": ["mail"]}
        app.MapPost("/api/paperwork/send", async (HttpContext ctx, JsonElement body) =>
        {
            try
            {
                var document = Text(body, "document") ?? "service";
                if (document is not ("service" or "handover")) return Error(400, "The document is service or handover.");
                var slot = Field<int?>(body, "slot", null);
                if (slot is { } n && !processor.IsValidSlot(n)) return Error(400, $"There's no slot {n}.");
                var v = await paper.SendAsync(document, slot, paper.Month(Text(body, "month")), Field<string[]?>(body, "channels", null));
                note(ctx, "report", $"Sent the {(document == "service" ? "service report" : "handover pack")}{(slot is { } s ? $" of slot {s}" : "")} ({v.Deliveries.Count(d => d.Status == "sent")} of {v.Deliveries.Count} {(v.Deliveries.Count == 1 ? "channel" : "channels")} ok)", slot);
                return Results.Json(v, AlertJson.Options);
            }
            catch (JsonException) { return Error(400, "One of the values has the wrong type."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(paper.CanSend ? 400 : 409, e.Message); }
        });
    }
}
