using OpenVP.Core.RoomHelp;

namespace OpenVP.Server;

/// <summary>One room for a client's IT team (docs/client-access.md). The list is GET /api/status/rooms, which answers such an account with <see cref="ClientRooms.List"/>.</summary>
internal static class ClientEndpoints
{
    public const string Nothing = "There's nothing to tell about this room: it has no program and no check.";

    public static void Map(RouteGroupBuilder slotApi, ClientRooms rooms) =>
        slotApi.MapGet("/about", (int n, string? problem, string? device, string? want) =>
        {
            try { return rooms.About(n, problem, device, want) is { } r ? Results.Ok(r) : Results.NotFound(new { error = Nothing }); }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        });
}
