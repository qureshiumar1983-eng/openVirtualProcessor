using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Reported problems (<see cref="ProblemReportService"/>) as the REST API, problem.html and the MCP tools show them.</summary>
public sealed class ProblemApi(Processor processor, ProblemReportService service, FlightRecorder flight, RoomModels rooms)
{
    /// <summary>What the page offers to choose from. A report may use any of <see cref="PlaybookSymptoms"/>; these two aren't things a person in the room sees.</summary>
    private static readonly string[] NotOffered = [PlaybookSymptoms.DeviceNotAnswering, PlaybookSymptoms.ProgramStopped];

    public ProblemReportService Service { get; } = service;

    public static object Choices => PlaybookSymptoms.All.Where(s => !NotOffered.Contains(s.Id)).Select(s => new { id = s.Id, label = s.Label });

    /// <summary>The rooms a caller can report about: slots with a program, a name or a room model.</summary>
    public IEnumerable<object> Rooms(Func<int, bool> visible) =>
        processor.Slots.Where(s => visible(s.Number) && (s.Runtime != null || s.State != SlotState.Empty || !string.IsNullOrEmpty(s.Name) || rooms.Get(s.Number) != null))
            .Select(s => new { slot = s.Number, name = Service.RoomName(s.Number), canCapture = Service.CanCapture(s.Number) });

    /// <summary>Reports of these slots, open ones first, then newest first; and how many there are.</summary>
    public (int Open, int Total, List<object> Reports) List(IEnumerable<int> slots, string? status, int max)
    {
        if (status is not (null or "" or "all" or ProblemReport.Open or ProblemReport.Closed)) throw new ArgumentException("The status is open, closed or all.");
        var all = slots.SelectMany(n => Service.Store.List(n)).ToList();
        var wanted = all.Where(r => status is not (ProblemReport.Open or ProblemReport.Closed) || r.Status == status).OrderByDescending(r => r.IsOpen).ThenByDescending(r => r.Time).Take(Math.Clamp(max, 1, 500)).ToList();
        var saved = wanted.Where(r => r.CaptureId != null).Select(r => r.Slot).Distinct().ToDictionary(n => n, Captures);
        return (all.Count(r => r.IsOpen), all.Count, wanted.Select(r => Dto(r, r.CaptureId == null ? null : saved[r.Slot])).ToList());
    }

    public object Dto(ProblemReport r) => Dto(r, r.CaptureId == null ? null : Captures(r.Slot));

    private (HashSet<string> Saved, string? Pending) Captures(int slot) => (flight.List(slot).Select(c => c.Id).ToHashSet(StringComparer.Ordinal), flight.Status(slot).PendingId);

    private static object Dto(ProblemReport r, (HashSet<string> Saved, string? Pending)? captures) => new
    {
        id = r.Id, slot = r.Slot, room = r.Room, time = r.Time, what = r.What, summary = r.Summary, text = r.Text, by = r.By, source = r.Source, program = r.Program, state = r.State, faults = r.Faults,
        capture = captures is { } c ? new { id = r.CaptureId, status = c.Saved.Contains(r.CaptureId!) ? "saved" : c.Pending == r.CaptureId ? "collecting" : "gone", readyAt = r.CaptureReadyAt } : null,
        captureProblem = r.CaptureProblem, status = r.Status, closedAt = r.ClosedAt, closedBy = r.ClosedBy, notes = r.Notes
    };

    /// <summary>Adds a note, closes or reopens: null when there's no such report. Throws <see cref="ArgumentException"/> and <see cref="InvalidOperationException"/> with a message for people.</summary>
    public ProblemReport? Change(int slot, string? id, string action, string? note, string by) => action switch
    {
        "note" => Service.AddNote(slot, id, note, by),
        "close" => Service.Close(slot, id, by, note),
        "reopen" => Service.Reopen(slot, id, by, note),
        _ => throw new ArgumentException("The action is note, close or reopen.")
    };

    /// <summary>For the activity feed. Without the note itself, which is a person's own words.</summary>
    public static (string Action, string Text) Activity(ProblemReport r, string action) => ("problem." + action, action switch
    {
        "note" => $"Added a note to a reported problem in slot {r.Slot} ({r.Id})",
        "close" => $"Closed a reported problem in slot {r.Slot} ({r.Id})",
        _ => $"Opened a reported problem in slot {r.Slot} again ({r.Id})"
    });
}

internal static class ProblemEndpoints
{
    public const string NoReport = "There's no such report.";

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, ProblemApi api, Action<HttpContext, string, string, int?> note, Func<HttpContext, string> who)
    {
        static IResult Try(Func<IResult> run)
        {
            try { return run(); }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        }
        static IResult None() => Results.NotFound(new { error = NoReport });
        static string? Text(JsonElement? body, string key)
        {
            if (body is not { ValueKind: JsonValueKind.Object } b || !b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            return v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{key} must be text.");
        }
        string By(HttpContext ctx) => Principal.Current?.Display ?? who(ctx);

        app.MapGet("/api/problems", (string? status, int? max) => Try(() =>
        {
            var me = Principal.Current;
            bool Visible(int n) => me?.CanSlot(n) ?? true;
            var (open, total, reports) = api.List(app.Services.GetRequiredService<Processor>().Slots.Select(s => s.Number).Where(Visible), status, max ?? 100);
            return Results.Ok(new { open, total, reports, rooms = api.Rooms(Visible), choices = ProblemApi.Choices });
        }));

        slotApi.MapGet("/problems", (int n, string? status, int? max) => Try(() =>
        {
            var (open, total, reports) = api.List([n], status, max ?? 100);
            return Results.Ok(new { slot = n, room = api.Service.RoomName(n), canCapture = api.Service.CanCapture(n), button = api.Service.Button(n), open, total, reports, choices = ProblemApi.Choices });
        }));

        // {"what": "no-picture", "text": "..."}, both optional.
        slotApi.MapPost("/problems", (int n, HttpContext ctx, JsonElement? body) => Try(() =>
        {
            var r = api.Service.Report(new ProblemRequest(n, Text(body, "what"), Text(body, "text"), By(ctx)));
            if (r.Report == null) return Results.Json(new { error = r.Message, retryAt = r.RetryAt }, statusCode: StatusCodes.Status429TooManyRequests);
            note(ctx, "problem.report", $"Reported a problem in slot {n} ({r.Report.Id})", n);
            return Results.Ok(new { message = r.Message, report = api.Dto(r.Report) });
        }));

        slotApi.MapGet("/problems/{id}", (int n, string id) => api.Service.Store.Get(n, id) is { } r ? Results.Ok(api.Dto(r)) : None());

        foreach (var action in new[] { "note", "close", "reopen" })
            slotApi.MapPost("/problems/{id}/" + action, (int n, string id, HttpContext ctx, JsonElement? body) => Try(() =>
            {
                if (api.Change(n, id, action, Text(body, "note"), By(ctx)) is not { } r) return None();
                var (what, text) = ProblemApi.Activity(r, action);
                note(ctx, what, text, n);
                return Results.Ok(api.Dto(r));
            }));

        slotApi.MapPut("/problem-button", (int n, HttpContext ctx, JsonElement? body) => Try(() =>
        {
            if (body is not { ValueKind: JsonValueKind.Object } b || !b.TryGetProperty("join", out var j) || j.ValueKind != JsonValueKind.Number || !j.TryGetUInt32(out var join))
                throw new ArgumentException("Send {\"ipId\": \"03\", \"join\": 500}.");
            var set = api.Service.SetButton(n, new ProblemButton(Text(body, "ipId") ?? "", join))!;
            note(ctx, "problem.button", $"Join {set.Join} of the panel at IP ID {set.IpId} reports a problem in slot {n}", n);
            return Results.Ok(new { button = set });
        }));
        slotApi.MapDelete("/problem-button", (int n, HttpContext ctx) => Try(() =>
        {
            if (api.Service.Button(n) == null) return Results.NotFound(new { error = "No panel button reports a problem in this slot." });
            api.Service.SetButton(n, null);
            note(ctx, "problem.button", $"No panel button reports a problem in slot {n} any more", n);
            return Results.Ok(new { button = (object?)null });
        }));
    }
}
