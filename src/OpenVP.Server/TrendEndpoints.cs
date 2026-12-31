using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Core.Trends;

namespace OpenVP.Server;

/// <summary>Early warnings (docs/early-warnings.md) for the Room health page, REST and MCP. The work is done by <see cref="TrendService"/>; nothing here touches a room.</summary>
internal static class TrendEndpoints
{
    /// <param name="days">With the middle value of each of the last days.</param>
    public static object Room(TrendService trends, int slot, string name, bool days = true) => new
    {
        slot, room = name, problem = trends.Problem(slot),
        items = trends.Get(slot).Select(v => days ? v : v with { Days = [] })
    };

    /// <summary>The rooms this caller may see, and OpenVP as a whole.</summary>
    public static object All(Processor processor, TrendService trends, Func<int, string> nameOf, Principal? who, bool days = true) => new
    {
        openvp = Room(trends, TrendService.Whole, "OpenVP", days),
        rooms = processor.Slots.Where(s => (who?.CanSlot(s.Number) ?? true) && s.Runtime != null).Select(s => Room(trends, s.Number, nameOf(s.Number), days)).ToList()
    };

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, TrendService trends, Func<int, string> nameOf, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

        // {"key": "reply:1a2b3c4d"}: this is how it is now.
        IResult Accept(int n, HttpContext ctx, JsonElement body)
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String) return Error(400, "Say which one: {\"key\": \"...\"}.");
            try
            {
                if (trends.Accept(n, k.GetString()) is not { } name) return Error(404, "Nothing is measured under that key.");
                note(ctx, "trend.accept", $"Said that this is usual now, so it is learned again: {name}{(n == TrendService.Whole ? "" : $" (slot {n})")}", n == TrendService.Whole ? null : n);
                return Results.Ok(Room(trends, n, n == TrendService.Whole ? "OpenVP" : nameOf(n)));
            }
            catch (IOException e) { return Error(500, e.Message); }
        }

        app.MapGet("/api/health/trends", () => Results.Ok(All(processor, trends, nameOf, Principal.Current)));
        app.MapPost("/api/health/trends/accept", (HttpContext ctx, JsonElement body) => Accept(TrendService.Whole, ctx, body));
        slotApi.MapGet("/trends", (int n) => Results.Ok(Room(trends, n, nameOf(n))));
        slotApi.MapPost("/trends/accept", (int n, HttpContext ctx, JsonElement body) => Accept(n, ctx, body));
    }
}
