using System.Text.Json;
using OpenVP.Core;

namespace OpenVP.Server;

/// <summary>REST endpoints for <see cref="Logpoints"/>, for the debugger's Logpoints panel. Reading needs View, like the log they write to; changing needs Debug.</summary>
internal static class LogpointEndpoints
{
    public const string None = "There's no such logpoint. It may have been removed.";

    public static object Dto(LogpointStatus s) => new
    {
        id = s.Point.Id, on = s.Point.On, target = s.Point.Target, text = s.Point.Text, name = s.Point.Name, level = s.Point.Level,
        maxPerMinute = s.Point.MaxPerMinute, minutes = s.Point.Minutes, enabled = s.Point.Enabled, until = s.Point.Until,
        problem = s.Problem, hits = s.Hits, written = s.Written, skipped = s.Skipped, lastHit = s.LastHit, lastLine = s.LastLine
    };

    public static object All(Logpoints points, int slot) => new { slot, logpoints = points.List(slot).Select(Dto).ToList() };

    public static string Describe(LogpointDef d) => $"{d.On} {d.Target}{(d.Name is { } n ? $" ({n})" : "")}";

    public static void Map(RouteGroupBuilder slotApi, Logpoints points, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/logpoints", (int n) => All(points, n));

        // What a logpoint can be put on: on=signal, symbol or function.
        slotApi.MapGet("/logpoints/targets", (int n, string? on, string? search, int? max) => Try(() =>
            Results.Ok(new { targets = points.Find(n, on ?? LogpointKinds.Signal, search, max ?? 50).Select(t => new { target = t.Target, label = t.Label }) })));

        slotApi.MapPost("/logpoints", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var s = points.Add(n, Merge(new LogpointDef(), body));
            note(ctx, "debug", $"Added a logpoint in slot {n}: {Describe(s.Point)}, for {s.Point.Minutes} min", n);
            return Results.Ok(Dto(s));
        }));

        // Only what is sent changes. Sending minutes, or enabled: true, starts the time again.
        slotApi.MapPut("/logpoints/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            Merge(new LogpointDef(), body);
            var again = body.TryGetProperty("minutes", out _) || body.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
            if (points.Change(n, id, d => Merge(d, body), again) is not { } s) return Results.NotFound(new { error = None });
            note(ctx, "debug", $"Changed a logpoint in slot {n}: {Describe(s.Point)}, {(s.Point.Enabled ? "on" : "off")}", n);
            return Results.Ok(Dto(s));
        }));

        slotApi.MapDelete("/logpoints/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (points.Remove(n, id) is not [var gone]) return Results.NotFound(new { error = None });
            note(ctx, "debug", $"Removed a logpoint from slot {n}: {Describe(gone)}", n);
            return Results.Ok(new { removed = 1 });
        }));

        slotApi.MapDelete("/logpoints", (int n, HttpContext ctx) => Try(() =>
        {
            var gone = points.Remove(n, null).Count;
            if (gone > 0) note(ctx, "debug", $"Removed all {gone} logpoints from slot {n}", n);
            return Results.Ok(new { removed = gone });
        }));
    }

    private static IResult Try(Func<IResult> run)
    {
        try { return run(); }
        catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
    }

    private static LogpointDef Merge(LogpointDef d, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object such as {\"on\": \"signal\", \"target\": \"Room_On\", \"text\": \"Room is {Room_On}\", \"minutes\": 60}.");
        string Str(string name, string now) => !body.TryGetProperty(name, out var v) ? now : v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!, JsonValueKind.Null => "", _ => throw new ArgumentException($"{name} must be text.")
        };
        int Int(string name, int now) => !body.TryGetProperty(name, out var v) ? now
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new ArgumentException($"{name} must be a whole number.");
        bool Bool(string name, bool now) => !body.TryGetProperty(name, out var v) ? now
            : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException($"{name} must be true or false.");
        return d with
        {
            On = Str("on", d.On), Target = Str("target", d.Target), Text = Str("text", d.Text), Name = Str("name", d.Name ?? ""), Level = Str("level", d.Level),
            MaxPerMinute = Int("maxPerMinute", d.MaxPerMinute), Minutes = Int("minutes", d.Minutes), Enabled = Bool("enabled", d.Enabled)
        };
    }
}
