using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.RoomAccess;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Live help with consent (docs/live-help.md), the side of support: rooms that ask, typing the code, ending it. Asking is only possible on the page behind the room's QR
/// code (<see cref="OpenVP.Core.RoomHelp.RoomHelpSupport"/>); there is no other way to give the consent, here or over MCP.</summary>
internal static class LiveHelpEndpoints
{
    /// <summary>For the Room status page and get_room_health: that a room asks, or who is in. Never the code or a link.</summary>
    public static object? Brief(LiveHelp help, int slot, Principal? caller) => help.Get(slot, caller) is { } v ? new { state = v.Active ? "active" : "waiting", until = v.Until, by = v.By } : null;

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, LiveHelp help, Func<int, string> nameOf, Action<HttpContext, string, string, int?> note)
    {
        object Dto(LiveHelpView v, Principal p) => new
        {
            id = v.Id, slot = v.Slot, room = nameOf(v.Slot), state = v.Active ? "active" : "waiting", askedAt = v.AskedAt, until = v.Until, minutes = v.Minutes, by = v.By, mine = v.Mine, canEnd = v.Mine || p.Has(Perm.Share),
            panels = v.Panels.Select(x => new { ipId = $"{x.IpId:X2}", name = x.Name, path = x.Path })
        };
        static IResult Try(HttpContext ctx, Func<Principal, IResult> work)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            try { return Principal.Current is { } p ? work(p) : Results.StatusCode(StatusCodes.Status401Unauthorized); }
            catch (RoomAccessException e) { return Results.Json(new { error = e.Message }, statusCode: e.Status); }
        }

        app.MapGet("/api/live-help", (HttpContext ctx) => Try(ctx, p => Results.Ok(new { rooms = help.List(p).Select(v => Dto(v, p)) })));

        // {"code": "123456"}
        slotApi.MapPost("/live-help", (int n, HttpContext ctx, JsonElement body) => Try(ctx, p =>
        {
            var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : throw new RoomAccessException("Type the code that the room shows.", 400);
            LiveHelpView v;
            try { v = help.Claim(n, code, p); }
            catch (RoomAccessException e) when (e.Status == 400) { note(ctx, "share.help.refused", $"{p.Display} typed a wrong code for live help in slot {n}", n); throw; }
            note(ctx, "share.help.start", $"The room of slot {n} let {p.Display} in: they can see and control its {(v.Panels.Count == 1 ? "touch panel" : $"{v.Panels.Count} touch panels")} for {v.Minutes} minutes", n);
            return Results.Ok(Dto(v, p));
        }));

        slotApi.MapDelete("/live-help", (int n, HttpContext ctx) => Try(ctx, p =>
        {
            var was = help.EndBy(n, p);
            note(ctx, "share.help.end", was.Active ? $"{p.Display} ended the live help by {was.By} in slot {n}" : $"{p.Display} ended the request for live help in slot {n}", n);
            return Results.Ok(new { ended = was.Id });
        }));
    }
}
