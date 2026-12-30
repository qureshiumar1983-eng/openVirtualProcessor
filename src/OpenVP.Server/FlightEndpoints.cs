using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// REST endpoints for the flight recorder (<see cref="FlightRecorder"/>), for flight.html. A capture holds serial traffic as it was sent, so it can
/// hold passwords: a viewer may see whether the recorder is on and the list of captures, but reading, downloading or deleting one needs
/// <see cref="Perm.Debug"/> (see <see cref="PolicyTable"/>). The MCP tools (Mcp/OpenVpTools.Flight.cs) follow the same rules.
/// </summary>
internal static class FlightEndpoints
{
    /// <summary>The most events one text answer shows.</summary>
    public const int MaxTextEvents = 20_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static IResult Ok(object o) => Results.Json(o, Json);
    private static IResult Bad(string m) => Results.BadRequest(new { error = m });
    private static IResult Conflict(string m) => Results.Conflict(new { error = m });
    private static IResult None() => Results.NotFound(new { error = NoCapture });
    public const string NoCapture = "There's no such capture. It may have been deleted, or it may still be collecting its last seconds.";

    public static object Overview(FlightRecorder flight, int slot) => new { slot, status = flight.Status(slot), captures = flight.List(slot) };

    /// <summary>The settings with what the caller sent laid over them; a property that was left out keeps its value. Throws ArgumentException.</summary>
    public static FlightSettings Merge(FlightSettings current, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object with the settings to change.");
        var all = JsonSerializer.SerializeToNode(current, Json)!.AsObject();
        foreach (var p in body.EnumerateObject())
        {
            var name = all.Select(kv => kv.Key).FirstOrDefault(k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"There's no flight recorder setting called {p.Name}.");
            all[name] = JsonNode.Parse(p.Value.GetRawText());
        }
        try { return all.Deserialize<FlightSettings>(Json)!; }
        catch (JsonException e) { throw new ArgumentException($"The value of {e.Path?.TrimStart('$', '.')} isn't valid."); }
    }

    /// <summary>"touch,log" as a list, or null for every kind. Throws ArgumentException for one that doesn't exist.</summary>
    public static IReadOnlyCollection<string>? Kinds(string? kinds)
    {
        var list = (kinds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(k => k.ToLowerInvariant()).Distinct().ToList();
        if (list.FirstOrDefault(k => !FlightKinds.All.Contains(k)) is { } bad) throw new ArgumentException($"There's no kind '{bad}'. The kinds are {string.Join(", ", FlightKinds.All)}.");
        return list.Count == 0 ? null : list;
    }

    public static void CheckWindow(double? from, double? to)
    {
        if (from is { } f && !double.IsFinite(f) || to is { } t && !double.IsFinite(t)) throw new ArgumentException("The time window must be in seconds from the trigger.");
        if (from > to) throw new ArgumentException("The time window ends before it starts.");
    }

    /// <summary>What changed, for the activity feed: "switched on, windowSeconds 300 -> 600".</summary>
    public static string Describe(FlightSettings was, FlightSettings now)
    {
        var a = JsonSerializer.SerializeToNode(was, Json)!.AsObject();
        var changes = new List<string>();
        foreach (var (k, v) in JsonSerializer.SerializeToNode(now, Json)!.AsObject())
            if (a[k]!.ToJsonString() is var old && old != v!.ToJsonString()) changes.Add(k == "enabled" ? (now.Enabled ? "switched on" : "switched off") : $"{k} {old} → {v.ToJsonString()}");
        return changes.Count == 0 ? "nothing changed" : string.Join(", ", changes);
    }

    /// <summary>
    /// The kept version a slot's program is, or null when it was loaded from somewhere else or isn't kept. Called on a background thread. It compares the files
    /// themselves: when a program fails as it loads, the newest version in the list is still the one before it.
    /// </summary>
    public static string? KeptVersion(Processor processor, ProgramVersions versions, int slot)
    {
        var folder = DataLayout.Uploads(processor.DataDirectory, slot);
        if (processor.Slot(slot).ProgramPath is not { } path || Path.GetDirectoryName(Path.GetFullPath(path)) != Path.GetFullPath(folder)) return null;
        if (ProgramVersions.HashOfFolder(folder) is not { } hash) return null;
        for (var i = 0; ; i++)
        {
            if (versions.List(slot).FirstOrDefault(v => v.Hash == hash) is { } v) return v.Id;
            if (i == 5) return null;
            Thread.Sleep(200); // a program is only added to the list after it was loaded
        }
    }

    public static void Map(RouteGroupBuilder slotApi, FlightRecorder flight, Action<HttpContext, string, string, int?> note, Func<HttpContext, string> who)
    {
        slotApi.MapGet("/flight", (int n) => Ok(Overview(flight, n)));

        slotApi.MapPut("/flight/settings", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                FlightSettings? was = null;
                var now = flight.Configure(n, s => Merge(was = s, body));
                if (was != now) note(ctx, "flight", $"Flight recorder of slot {n}: {Describe(was!, now)}", n);
                return Ok(Overview(flight, n));
            }
            catch (ArgumentException e) { return Bad(e.Message); }
            catch (InvalidOperationException e) { return Conflict(e.Message); }
        });

        slotApi.MapPost("/flight/trigger", (int n, HttpContext ctx, JsonElement body) =>
        {
            var reason = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            try
            {
                var t = flight.Trigger(n, reason, Principal.Current?.Display ?? who(ctx));
                if (!t.Accepted) return Results.Json(new { error = t.Message }, statusCode: StatusCodes.Status429TooManyRequests);
                note(ctx, "flight", $"Asked for a flight recorder capture in slot {n}", n);
                return Ok(t);
            }
            catch (ArgumentException e) { return Bad(e.Message); }
            catch (InvalidOperationException e) { return Conflict(e.Message); }
        });

        slotApi.MapGet("/flight/{id}", (int n, string id, HttpContext ctx) => { Private(ctx); return flight.Get(n, id) is { } c ? Ok(c) : None(); });

        // from and to are seconds from the trigger; negative is before it.
        slotApi.MapGet("/flight/{id}/text", (int n, string id, HttpContext ctx, int? max, string? kinds, double? from, double? to) =>
        {
            Private(ctx);
            try
            {
                CheckWindow(from, to);
                return flight.Text(n, id, Math.Clamp(max ?? FlightText.DefaultMaxEvents, 1, MaxTextEvents), Kinds(kinds), from, to) is { } text ? Results.Text(text, "text/plain; charset=utf-8") : None();
            }
            catch (ArgumentException e) { return Bad(e.Message); }
        });

        slotApi.MapGet("/flight/{id}/download", (int n, string id, HttpContext ctx) =>
        {
            Private(ctx);
            if (flight.Store.ReadFile(n, id) is not { } bytes) return None();
            note(ctx, "flight", $"Downloaded a flight recorder capture of slot {n}", n);
            return Results.File(bytes, "application/json", $"openvp-flight-slot{n:00}-{id}.json");
        });

        slotApi.MapDelete("/flight/{id}", (int n, string id, HttpContext ctx) =>
        {
            if (!flight.Delete(n, id)) return None();
            note(ctx, "flight", $"Deleted a flight recorder capture of slot {n} for good", n);
            return Results.Ok(new { deleted = id });
        });
    }

    // A capture can hold passwords, so no browser or proxy should keep a copy.
    private static void Private(HttpContext ctx) => ctx.Response.Headers.CacheControl = "no-store";
}
