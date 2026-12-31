using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.KnownIssues;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Known issues (docs/known-issues.md) for the pages and REST; the MCP tool uses the same shapes. Nothing here touches the room.</summary>
internal static class KnownIssueEndpoints
{
    public const string OnlyAPerson = "Only a person can put words on the page behind the QR code, not an API token or an assistant. Do it on the Room health page.";

    /// <summary>For the people who look after the rooms.</summary>
    public static object Shape(KnownIssueService s, KnownIssue i) => new
    {
        id = i.Id, slot = i.Slot, state = s.StateOf(i), title = i.Title, workaround = i.Workaround, symptom = i.Symptom, expected = i.Expected, start = i.Start, end = i.End, autoClose = i.AutoClose, helpPage = i.HelpPage,
        opened = i.Opened, by = i.By, alertKind = i.AlertKind, closedAt = i.ClosedAt, closedBy = i.ClosedBy, closedNote = i.ClosedNote,
        reports = s.Reports(i).Select(r => new { id = r.Id, time = r.Time, summary = r.Summary, open = r.IsOpen }).ToList()
    };

    /// <summary>For everyone who looks at the room.</summary>
    public static object Shown(KnownIssueShown i) => new { id = i.Id, title = i.Title, workaround = i.Workaround, expected = i.Expected, symptom = i.Symptom, since = i.Since };

    public static object Room(KnownIssueService s, int n, string name) => new { slot = n, room = name, now = s.Now(n).Select(Shown).ToList(), issues = s.List(n).Select(i => Shape(s, i)).ToList() };

    /// <summary>Saves for REST and MCP. What is on the QR page is only changed by a person.</summary>
    /// <exception cref="UnauthorizedAccessException">A program or an assistant asked for something that strangers would read.</exception>
    public static KnownIssue Save(KnownIssueService s, int slot, string? id, KnownIssueChange c, string by, string? report, string? alert, bool person)
    {
        if (!person && (c.HelpPage == true || s.Get(slot, id)?.HelpPage == true)) throw new UnauthorizedAccessException(OnlyAPerson);
        return s.Save(slot, id, id == null ? c with { HelpPage = c.HelpPage ?? person } : c, by, report, alert);
    }

    public static KnownIssue? Reopen(KnownIssueService s, int slot, string? id, bool person) =>
        s.Get(slot, id)?.HelpPage == true && !person ? throw new UnauthorizedAccessException(OnlyAPerson) : s.Reopen(slot, id);

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, KnownIssueService issues, Func<int, string> nameOf, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }
        static JsonElement? Of(JsonElement b, string key, params JsonValueKind[] kinds)
        {
            if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
            if (!b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            return kinds.Contains(v.ValueKind) ? v : throw new ArgumentException($"\"{key}\" has the wrong type.");
        }
        static string? Text(JsonElement b, string key) => Of(b, key, JsonValueKind.String)?.GetString();
        static bool? Switch(JsonElement b, string key) => Of(b, key, JsonValueKind.True, JsonValueKind.False)?.GetBoolean();
        string By(HttpContext ctx) => Principal.Current?.Display ?? who(ctx);

        IResult Put(int n, string? id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var c = new KnownIssueChange(Text(body, "title"), Text(body, "workaround"), Text(body, "symptom"), Text(body, "expected"), Text(body, "start"), Text(body, "end"), Switch(body, "autoClose"), Switch(body, "helpPage"));
            var i = Save(issues, n, id, c, By(ctx), id == null ? Text(body, "report") : null, id == null ? Text(body, "alert") : null, CareEndpoints.MayShow(Principal.Current));
            note(ctx, "issue.save", $"{(id == null ? "Added" : "Changed")} the known issue “{i.Title}” in slot {n}{(i.HelpPage ? ", also on the room's QR page" : "")}", n);
            return Results.Ok(Shape(issues, i));
        });

        app.MapGet("/api/known-issues", () => Results.Ok(new
        {
            rooms = processor.Slots.Select(s => s.Number).Where(n => (Principal.Current?.CanSlot(n) ?? true) && issues.List(n).Count > 0).Select(n => Room(issues, n, nameOf(n))).ToList(),
            symptoms = PlaybookSymptoms.All.Select(s => new { id = s.Id, label = s.Label }), problem = issues.Problem
        }));
        slotApi.MapGet("/known-issues", (int n) => Results.Ok(Room(issues, n, nameOf(n))));
        slotApi.MapPost("/known-issues", (int n, HttpContext ctx, JsonElement body) => Put(n, null, ctx, body));
        slotApi.MapPut("/known-issues/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Put(n, id, ctx, body));
        // {"note": "New lamp", "closeReports": true}
        slotApi.MapPost("/known-issues/{id}/close", (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (issues.Close(n, id, By(ctx), Text(body, "note"), Switch(body, "closeReports") == true) is not { } i) return Error(404, KnownIssueService.NotThere);
            note(ctx, "issue.close", $"Closed the known issue “{i.Title}” in slot {n}", n);
            return Results.Ok(Shape(issues, i));
        }));
        slotApi.MapPost("/known-issues/{id}/reopen", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (Reopen(issues, n, id, CareEndpoints.MayShow(Principal.Current)) is not { } i) return Error(404, KnownIssueService.NotThere);
            note(ctx, "issue.reopen", $"Opened the known issue “{i.Title}” in slot {n} again", n);
            return Results.Ok(Shape(issues, i));
        }));
        IResult Attach(int n, string id, string report, HttpContext ctx, bool on) => Try(() =>
        {
            if (issues.Attach(n, id, report, on) is not { } r) return Error(404, "There's no such known issue or report.");
            note(ctx, "issue.report", $"{(on ? "Added a reported problem to" : "Took a reported problem out of")} a known issue in slot {n} ({r.Id})", n);
            return Results.Ok(Shape(issues, issues.Get(n, id)!));
        });
        slotApi.MapPut("/known-issues/{id}/reports/{report}", (int n, string id, string report, HttpContext ctx) => Attach(n, id, report, ctx, true));
        slotApi.MapDelete("/known-issues/{id}/reports/{report}", (int n, string id, string report, HttpContext ctx) => Attach(n, id, report, ctx, false));
    }
}
