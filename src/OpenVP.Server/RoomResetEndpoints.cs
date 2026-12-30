using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Starting a room fresh (<see cref="RoomResetService"/>, docs/room-reset.md) as the REST API, problem.html and the MCP tool show it.</summary>
public sealed class RoomResetApi(Processor processor, RoomResetService service, RoomCheckService checks)
{
    public RoomResetService Service { get; } = service;

    /// <summary>Whether this caller can reset the room now, what to warn about, the settings, and the reset going on or the last one.</summary>
    public object View(int slot, Principal? who)
    {
        var s = Service.Settings(slot);
        var no = Service.WhyNotAllowed(slot, who);
        return new
        {
            slot, allowed = no == null, whyNot = no ?? Service.WhyNotNow(slot), warnings = Service.Warnings(slot), canTurnOff = Service.CanTurnOff(slot), run = Service.Get(slot),
            settings = new { allowUsers = s.AllowUsers, checkId = s.CheckId },
            quietChecks = checks.Store.List(slot).Where(c => c.Depth == RoomCheck.Quiet).Select(c => new { id = c.Id, name = c.Name }), program = processor.Slot(slot).Runtime?.ProgramName
        };
    }

    /// <summary>Saves the settings. The check runs later for whoever resets the room, so the caller has to be allowed what it does. Throws <see cref="ArgumentException"/>.</summary>
    public RoomResetSettings Save(int slot, RoomResetSettings s)
    {
        if (checks.Store.Get(slot, s.CheckId?.Trim()) is { } c && RoomCheckApi.Missing(RoomCheckApi.Needs(c)) is { } perm) throw new UnauthorizedAccessException($"That room check needs the {perm} permission, which you don't have.");
        return Service.Save(slot, s);
    }

    public static string Started(int slot, RoomResetRun run) => $"Started a reset of the room in slot {slot} ({run.Id})";
}

internal static class RoomResetEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, RoomResetApi api, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static bool? Flag(JsonElement? body, string key)
        {
            if (body is not { ValueKind: JsonValueKind.Object } b || !b.TryGetProperty(key, out var v)) return null;
            return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException($"{key} must be true or false.");
        }

        slotApi.MapGet("/room-reset", (int n) => api.View(n, Principal.Current));

        slotApi.MapPost("/room-reset", (int n, HttpContext ctx, JsonElement? body) =>
        {
            try
            {
                var who = Principal.Current ?? Principal.Anonymous("");
                var run = api.Service.Start(n, who, who.Display, Flag(body, "evenIfInUse") == true);
                note(ctx, "room.reset", RoomResetApi.Started(n, run), n);
                return Results.Json(run, statusCode: StatusCodes.Status202Accepted);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (RoomResetException e)
            {
                return Results.Json(new { error = e.Message, reason = JsonNamingPolicy.CamelCase.ConvertName(e.Reason.ToString()), warnings = e.Warnings },
                    statusCode: e.Reason switch { RoomResetRefusal.Forbidden => 403, RoomResetRefusal.Locked => 423, _ => 409 });
            }
        });

        slotApi.MapPost("/room-reset/stop", (int n, HttpContext ctx) =>
        {
            var who = Principal.Current;
            if (api.Service.WhyNotAllowed(n, who) is { } no) return Error(403, no);
            if (!api.Service.Stop(n, who!.Display)) return Error(409, "This room isn't being reset.");
            note(ctx, "room.reset", $"Stopped the reset of the room in slot {n}", n);
            return Results.Ok(api.Service.Get(n));
        });

        slotApi.MapPut("/room-reset/settings", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                var old = api.Service.Settings(n);
                if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
                var check = old.CheckId;
                if (body.TryGetProperty("checkId", out var c)) check = c.ValueKind switch { JsonValueKind.String => c.GetString(), JsonValueKind.Null => null, _ => throw new ArgumentException("checkId must be text or null.") };
                var s = api.Save(n, new RoomResetSettings(Flag(body, "allowUsers") ?? old.AllowUsers, check));
                note(ctx, "room.reset.settings", $"The room in slot {n} can be reset by {(s.AllowUsers ? "everyone who may see it" : "technicians only")}{(s.CheckId != null ? ", with a quiet check" : "")}", n);
                return Results.Ok(s);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        });
    }
}
