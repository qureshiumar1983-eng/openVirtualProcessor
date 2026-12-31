using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>The fix memory (docs/fix-memory.md) for the pages, REST and the MCP tool. Nothing here touches a room.</summary>
public sealed class FixApi(Processor processor, FixMemoryService service, ProblemApi problems)
{
    public const string None = "There's no such entry.";
    public FixMemoryService Service { get; } = service;

    public static bool Visible(int n) => Principal.Current?.CanSlot(n) ?? true;
    /// <summary>Which rooms count for the order of playbooks: those the caller may see, and for a stranger with a room's QR code only that room.</summary>
    public static Func<int, bool> Counted(int slot) => Principal.Current is { Kind: PrincipalKind.Anonymous } ? n => n == slot : Visible;

    public static object Shape(FixCase c) => new
    {
        id = c.Id, incident = c.Incident, time = c.Time, slot = c.Slot, symptom = c.Symptom, alertKind = c.AlertKind, deviceId = c.DeviceId, deviceKind = c.DeviceKind, maker = c.Maker, model = c.Model, cause = c.Cause, causeText = c.Cause == null ? null : FixWords.CauseText(c.Cause),
        fix = c.Fix, fixText = c.Fix == null ? null : FixWords.Fixes.First(f => f.Id == c.Fix).Label, words = c.Words, worked = c.Worked, source = c.Source, sourceId = c.SourceId, playbook = c.PlaybookId == null ? null : new { id = c.PlaybookId, title = c.PlaybookTitle }, by = c.By
    };

    private static object? Shape(FixCounts? c) => c == null ? null : new
    {
        scope = c.Scope, about = c.About, seen = c.Seen, @fixed = c.Fixed, notFixed = c.NotFixed, unknown = c.Unknown, fixes = c.Fixes.Select(f => new { fix = f.Fix, playbook = f.Title, @fixed = f.Fixed, failed = f.Failed }), sites = c.Sites, last = c.Last, text = c.Text
    };

    /// <summary>What happened before: here, and at the other sites that share. Null for what nobody has seen.</summary>
    public object Before(PlaybookSituation where) => new { here = Shape(Service.Look(where, Visible)), elsewhere = Shape(Service.Elsewhere(where)), wordsElsewhere = Service.WordsElsewhere(where) };

    public object Find(PlaybookSituation where, int max)
    {
        var all = where.Symptoms.Count == 0 && where.DeviceKind == null && where.Model == null && where.Maker == null && where.DeviceId == null;
        var list = Service.List(n => Visible(n) && (where.Slot == 0 || n == where.Slot), FixMemoryService.MaxCases)
            .Where(c => (where.Symptoms.Count == 0 || where.Symptoms.Contains(c.Symptom ?? "")) && (where.Model == null || FixMath.Same(where.Model, c.Model)) && (where.DeviceKind == null || FixMath.Same(where.DeviceKind, c.DeviceKind)) && (where.DeviceId == null || where.DeviceId == c.DeviceId)).ToList();
        return new { before = all ? null : Before(where), total = list.Count, entries = list.Take(Math.Clamp(max, 1, 500)).Select(Shape).ToList(), problem = Service.Problem };
    }

    public static object Choices => new
    {
        fixes = FixWords.Fixes.Select(f => new { id = f.Id, label = f.Label }), causes = FixWords.Causes.Select(c => new { id = c.Id, label = c.Label }), symptoms = PlaybookSymptoms.All.Select(s => new { id = s.Id, label = s.Label })
    };

    /// <summary>Remembers a fix, and closes the report it is about when asked to.</summary>
    public FixCase Add(FixNote n, bool close, string by)
    {
        if (close && string.IsNullOrWhiteSpace(n.Report)) throw new ArgumentException("Only a report can be closed with it. Say which one.");
        var c = Service.Add(n, by);
        if (close) problems.Service.Close(n.Slot, n.Report!.Trim(), by, c.Words ?? (c.Fix == null ? null : FixWords.Fixes.First(f => f.Id == c.Fix).Label + "."));
        return c;
    }

    public object Sharing() => new { on = Service.Sharing.On, words = Service.Sharing.Words, name = Service.Sharing.Name, otherSites = Service.OtherSites, preview = Service.Sharing.On ? Service.Outgoing(null, []) : null, slots = processor.Slots.Count };

    /// <summary>For the activity feed, without the person's words.</summary>
    public static string Note(FixCase c) => $"Wrote down what {(c.Worked == false ? "didn't fix" : "fixed")} a problem in slot {c.Slot}{(c.Fix == null ? "" : $": {FixWords.By(c.Fix)}")} ({c.Id})";
}

internal static class FixEndpoints
{
    /// <summary>Text from a JSON body; null when it isn't there.</summary>
    internal static string? Text(JsonElement b, string key)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
        if (!b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"\"{key}\" must be text.");
    }

    internal static bool? Switch(JsonElement b, string key)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
        if (!b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException($"\"{key}\" must be true or false.");
    }

    internal static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    internal static IResult Try(Func<IResult> work)
    {
        try { return work(); }
        catch (KeyNotFoundException e) { return Error(404, e.Message); }
        catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
        catch (ArgumentException e) { return Error(400, e.Message); }
        catch (InvalidOperationException e) { return Error(500, e.Message); }
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, FixApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        app.MapGet("/api/fixes", (string? symptom, string? kind, string? maker, string? model, string? device, int? slot, int? max) => Try(() =>
        {
            static string? B(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            if (slot is { } n && !FixApi.Visible(n)) return Error(403, "You can't use this slot.");
            return Results.Ok(api.Find(new PlaybookSituation { Slot = slot ?? 0, Symptoms = B(symptom) is { } s ? [s] : [], DeviceKind = B(kind), Maker = B(maker), Model = B(model), DeviceId = slot == null ? null : B(device) }, max ?? 100));
        }));
        app.MapGet("/api/fixes/choices", () => FixApi.Choices);
        app.MapGet("/api/fixes/sharing", () => api.Sharing());
        app.MapPut("/api/fixes/sharing", (HttpContext ctx, JsonElement body) => Try(() =>
        {
            var was = api.Service.Sharing;
            var s = api.Service.Share(new(Switch(body, "on") ?? was.On, Switch(body, "words") ?? was.Words, Switch(body, "name") ?? was.Name));
            note(ctx, "fix.sharing", !s.On ? "What fixed what isn't shared with other sites" : $"What fixed what is shared with other sites through the hub: counts{(s.Words ? ", what people wrote" : "")}{(s.Name ? ", this site's name" : "")}", null);
            return Results.Ok(api.Sharing());
        }));
        // {"symptom": "no-picture", "deviceId": "projector", "cause": "device-stuck", "fix": "power-cycle", "words": "...", "worked": true, "report": "...", "close": true}
        slotApi.MapPost("/fixes", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var c = api.Add(new FixNote(n, Text(body, "symptom"), Text(body, "deviceId"), Text(body, "deviceKind"), Text(body, "maker"), Text(body, "model"), Text(body, "cause"), Text(body, "fix"), Text(body, "words"), Switch(body, "worked"), Text(body, "report"), Text(body, "ticket")),
                Switch(body, "close") == true, Principal.Current?.Display ?? who(ctx));
            note(ctx, "fix.save", FixApi.Note(c), n);
            return Results.Ok(FixApi.Shape(c));
        }));
        slotApi.MapDelete("/fixes/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (api.Service.Delete(n, id) is not { } c) return Error(404, FixApi.None);
            note(ctx, "fix.delete", $"Took back what was written down about a fix in slot {n} ({c.Id})", n);
            return Results.Ok(new { deleted = c.Id });
        }));
    }
}
