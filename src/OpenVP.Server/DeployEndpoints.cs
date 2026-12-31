using System.Text.Json;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Staged deploys for the REST API and the MCP tools (docs/safe-deploy.md). The engine is <see cref="DeployService"/>.</summary>
internal static class DeployEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    public static object Dto(Deploy d) => new
    {
        id = d.Id, program = d.Program, version = d.Version, who = d.Who, byAssistant = d.ByAssistant, created = d.Created, finished = d.Finished, state = d.State, over = DeployState.Over(d.State), message = d.Message,
        quietFrom = d.QuietFrom, quietTo = d.QuietTo, idleMinutes = d.IdleMinutes, pauseAfterFirst = d.PauseAfterFirst, pausing = d.PauseRequested, cancelling = d.CancelRequested && !DeployState.Over(d.State),
        rooms = d.Rooms.Select(r => new
        {
            targetId = r.TargetId, target = r.TargetName, slot = r.Slot, name = r.RoomName, state = r.State, message = r.Message, changed = r.Changed, before = r.PreviousProgram, canGoBack = r.CanGoBack
        })
    };

    public static object Dto(DeployPlan p) => new
    {
        program = p.Program, version = p.Version, ready = p.Ready,
        rooms = p.Rooms.Select(r => new { targetId = r.TargetId, target = r.Target, slot = r.Slot, name = r.RoomName, program = r.Program, state = r.State, sameVersion = r.SameVersion, checks = r.Checks, problems = r.Problems, warnings = r.Warnings })
    };

    /// <summary>Targets by name only: their addresses and keys are for Admins.</summary>
    public static object ListDto(OpsServices s) => new
    {
        timeZone = s.Deploys.Zone.Id, now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, s.Deploys.Zone).ToString("HH:mm"),
        targets = s.Targets.List().Select(t => new { id = t.Id, name = t.Name }), deploys = s.Deploys.List().Select(Dto)
    };

    /// <summary>The program of a slot here: one of its kept versions, or (null, "loaded") the one that is loaded. Throws <see cref="ArgumentException"/>.</summary>
    public static List<(string Name, byte[] Data)> Program(OpsServices s, int slot, string? version)
    {
        if (!s.Processor.IsValidSlot(slot)) throw new ArgumentException($"Choose the slot to deploy from (1–{s.Processor.Slots.Count}).");
        if (version is not (null or "loaded")) return s.Versions.ReadFiles(slot, version) ?? throw new ArgumentException("There's no such version, or its files are gone.");
        var o = s.Processor.Slot(slot);
        var main = Path.GetFileName(o.Settings.Program?.File ?? o.ProgramPath);
        var dir = DataLayout.Uploads(s.Processor.DataDirectory, slot);
        if (string.IsNullOrEmpty(main) || !File.Exists(Path.Combine(dir, main))) throw new ArgumentException("That slot has no program to deploy.");
        return [(main, File.ReadAllBytes(Path.Combine(dir, main))), .. Directory.EnumerateFiles(dir).Where(f => Path.GetFileName(f) != main).OrderBy(f => f, StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f)))];
    }

    private sealed record RoomBody(string? TargetId, int Slot);
    private sealed record Body(int Slot, string? Version, RoomBody[]? Rooms, string? QuietFrom, string? QuietTo, int? IdleMinutes, bool? PauseAfterFirst);

    private static DeployRequest Read(OpsServices s, JsonElement json)
    {
        Body b;
        try { b = json.Deserialize<Body>(JsonSerializerOptions.Web) ?? throw new ArgumentException("Send the deploy as a JSON object."); }
        catch (JsonException e) { throw new ArgumentException($"The deploy isn't right at {e.Path}: expected {{\"slot\":1,\"version\":\"loaded\",\"rooms\":[{{\"targetId\":\"…\",\"slot\":1}}],\"quietFrom\":\"22:00\",\"quietTo\":\"05:00\",\"idleMinutes\":15,\"pauseAfterFirst\":false}}."); }
        var rooms = (b.Rooms ?? []).Select(r => (r?.TargetId ?? "", r?.Slot ?? 0)).ToList();
        return new DeployRequest(Program(s, b.Slot, b.Version), rooms, Empty(b.QuietFrom), Empty(b.QuietTo), b.IdleMinutes ?? 15, b.PauseAfterFirst ?? false);
    }

    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<IResult> Try(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (KeyNotFoundException e) { return Error(404, e.Message); }
        catch (ArgumentException e) { return Error(400, e.Message); }
        catch (InvalidOperationException e) { return Error(409, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, e.Message); }
    }

    public static void Map(WebApplication app, OpsServices s)
    {
        string Person(HttpContext ctx) => Principal.Current?.ActivityUser ?? s.Who(ctx);
        app.MapGet("/api/deploys", () => ListDto(s));
        app.MapGet("/api/deploys/{id}", (string id) => s.Deploys.Get(id) is { } d ? Results.Ok(Dto(d)) : Error(404, "There's no such deploy."));
        // Looks at every room and says what would be in the way. Changes nothing.
        app.MapPost("/api/deploys/plan", (HttpContext ctx, JsonElement body) => Try(async () => Results.Ok(Dto(await s.Deploys.PlanAsync(Read(s, body), ctx.RequestAborted)))));
        app.MapPost("/api/deploys", (HttpContext ctx, JsonElement body) => Try(async () =>
        {
            var (d, plan) = await s.Deploys.StartAsync(Read(s, body), Person(ctx), ctx.RequestAborted, OpenVP.Core.Security.Author.Of(OpenVP.Core.Security.Principal.Current));
            return d != null ? Results.Ok(Dto(d)) : Results.Json(new { error = "Nothing was started: one of the rooms has a problem.", plan = Dto(plan) }, statusCode: 409);
        }));
        app.MapPost("/api/deploys/{id}/pause", (string id, HttpContext ctx) => Try(() => Task.FromResult(Results.Ok(Dto(s.Deploys.Pause(id, Person(ctx)))))));
        app.MapPost("/api/deploys/{id}/resume", (string id, HttpContext ctx, JsonElement? body) => Try(() =>
            Task.FromResult(Results.Ok(Dto(s.Deploys.Resume(id, body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty("decision", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null, Person(ctx), OpenVP.Core.Security.Author.Of(OpenVP.Core.Security.Principal.Current)))))));
        app.MapPost("/api/deploys/{id}/cancel", (string id, HttpContext ctx) => Try(() => Task.FromResult(Results.Ok(Dto(s.Deploys.Cancel(id, Person(ctx)))))));
    }
}
