using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;

namespace OpenVP.Server;

/// <summary>Room checks made from a template and the room model (docs/room-check-templates.md). Both only read: saving goes through the ordinary room check endpoints.</summary>
internal static class RoomCheckTemplateEndpoints
{
    /// <summary>For REST and MCP. Throws <see cref="KeyNotFoundException"/> for an unknown type and <see cref="ArgumentException"/> when there is nothing to make it from.</summary>
    public static object Make(Processor processor, RoomModels rooms, int slot, string type, int? maxVolume)
    {
        var t = RoomCheckTemplates.Find(type) ?? throw new KeyNotFoundException($"There's no such type of room. Use {string.Join(", ", RoomCheckTemplates.All.Select(x => x.Id))}.");
        var model = rooms.Get(slot);
        if (model == null && rooms.LoadError(slot) is { } error) throw new ArgumentException(error);
        var d = RoomCheckTemplates.For(processor.Slot(slot), model, t, maxVolume);
        return new { slot, template = d.Template, name = d.Name, depth = d.Depth, timeoutSeconds = d.TimeoutSeconds, tests = d.Tests, gaps = d.Gaps, notes = d.Notes, suite = d.Suite };
    }

    public static void Map(RouteGroupBuilder slotApi, Processor processor, RoomModels rooms)
    {
        slotApi.MapGet("/checks/templates", (int n) => new
        {
            templates = RoomCheckTemplates.All.Select(t => new { id = t.Id, name = t.Name, description = t.Description, idleMinutes = t.IdleMinutes, maxVolume = t.MaxVolume }),
            suggested = RoomCheckTemplates.Suggested(rooms.Get(n)?.Type)?.Id
        });
        slotApi.MapGet("/checks/templates/{type}", (int n, string type, int? maxVolume) =>
        {
            try { return Results.Ok(Make(processor, rooms, n, type, maxVolume)); }
            catch (KeyNotFoundException e) { return Results.Json(new { error = e.Message }, statusCode: 404); }
            catch (ArgumentException e) { return Results.Json(new { error = e.Message }, statusCode: 409); }
        });
    }
}
