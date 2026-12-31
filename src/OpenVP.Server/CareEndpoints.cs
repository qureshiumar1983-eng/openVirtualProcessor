using System.Globalization;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Care;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Care tasks (docs/care-tasks.md) for the Room health page and REST; the MCP tool uses the same shapes. Nothing here touches the room.</summary>
internal static class CareEndpoints
{
    public const string OnlyAPerson = "Only a person can put a task on the page behind the QR code or change one that is there, not an API token, the access key or an assistant. " + PersonOnly.How;

    public static object Shape(CareView v) => new
    {
        id = v.Task.Id, title = v.Task.Title, instructions = v.Task.Instructions, every = v.Task.Every, unit = v.Task.Unit, start = v.Task.Start, photo = v.Task.Photo, helpPage = v.Task.HelpPage, enabled = v.Task.Enabled,
        template = v.Task.Template, due = v.Due, state = v.State, days = v.Days, last = v.Last == null ? null : Shape(v.Last)
    };

    public static object Shape(CareDone d) => new { id = d.Id, task = d.TaskId, title = d.Title, time = d.Time, name = d.Name, note = d.Note, source = d.Source };

    /// <summary>A room with its tasks, what could be added, and the last times something was done.</summary>
    public static object Room(CareService care, int n, string name, int history = 100) => new
    {
        slot = n, room = name, today = care.Today, tasks = care.List(n).Select(Shape), suggestions = care.Suggestions(n), history = care.History(n, history).Select(Shape), problem = care.Problem(n)
    };

    /// <summary>Saves for REST and MCP. What is on the QR page is only changed by a person.</summary>
    /// <exception cref="UnauthorizedAccessException">A program or an assistant asked for something that strangers would read.</exception>
    public static CareView Save(CareService care, int slot, string? id, CareChange c, bool person) =>
        !person && (c.HelpPage == true || (id != null && care.List(slot).Any(v => v.Task.Id == id && v.Task.HelpPage))) ? throw new UnauthorizedAccessException(OnlyAPerson) : care.Save(slot, id, c);

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, CareService care, RoomModels rooms, Func<int, string> nameOf, Action<HttpContext, string, string, int?> note)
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

        IResult Put(int n, string? id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            int? every = Of(body, "every", JsonValueKind.Number) is not { } e ? null : e.TryGetInt32(out var i) ? i : throw new ArgumentException("\"every\" must be a whole number.");
            var c = new CareChange(Text(body, "title"), Text(body, "instructions"), every, Text(body, "unit"), Date(Text(body, "start")), Text(body, "photo"), Switch(body, "helpPage"), Switch(body, "enabled"), id == null ? Text(body, "template") : null);
            var v = Save(care, n, id, c, PersonOnly.Is(Principal.Current));
            note(ctx, "care.save", $"{(id == null ? "Added" : "Changed")} the care task “{v.Task.Title}” in slot {n}{(v.Task.HelpPage ? ", also on the room's QR page" : "")}", n);
            return Results.Ok(Shape(v));
        });

        app.MapGet("/api/health/care", () => Results.Ok(new
        {
            rooms = processor.Slots.Where(s => (Principal.Current?.CanSlot(s.Number) ?? true) && (s.Runtime != null || care.Has(s.Number) || rooms.Get(s.Number) != null)).Select(s => Room(care, s.Number, nameOf(s.Number))).ToList()
        }));
        slotApi.MapGet("/care", (int n) => Results.Ok(Room(care, n, nameOf(n), CareService.MaxDone)));
        slotApi.MapPost("/care", (int n, HttpContext ctx, JsonElement body) => Put(n, null, ctx, body));
        slotApi.MapPut("/care/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Put(n, id, ctx, body));
        slotApi.MapDelete("/care/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (care.Delete(n, id) is not { } t) return Error(404, "There's no such care task.");
            note(ctx, "care.delete", $"Deleted the care task “{t.Title}” in slot {n}", n);
            return Results.Ok(new { deleted = t.Id });
        }));
        // {"name": "Kim", "note": "..."}
        slotApi.MapPost("/care/{id}/done", (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var v = care.Done(n, id, Text(body, "name"), Text(body, "note"), CareService.FromConsole);
            note(ctx, "care.done", $"Ticked off “{v.Task.Title}” in slot {n} for {v.Last!.Name}", n);
            return Results.Ok(Shape(v));
        }));
        slotApi.MapDelete("/care/done/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (care.Undo(n, id) is not { } d) return Error(404, "There's no such entry.");
            note(ctx, "care.undo", $"Took back that “{d.Title}” was done in slot {n} by {d.Name}", n);
            return Results.Ok(new { deleted = d.Id });
        }));
    }

    public static DateOnly? Date(string? s) => string.IsNullOrWhiteSpace(s) ? null
        : DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new ArgumentException("Write the day like 2026-03-31.");
}
