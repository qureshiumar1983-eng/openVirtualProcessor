using System.Globalization;
using System.Text.Json;
using OpenVP.Core.Ratings;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>"Rate this room" for the Room status page (docs/room-ratings.md). What came of it is in the room's history (<see cref="RoomWearEndpoints"/>).</summary>
internal static class RatingEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, RoomRatingService ratings)
    {
        // {"up": true}, or {"up": false, "what": "no-picture", "text": "..."}. Not in the activity feed by name: a rating is anonymous.
        slotApi.MapPost("/ratings", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("up", out var up) || up.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("Send {\"up\": true} or {\"up\": false}.");
                string? Text(string key) => !body.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{key} must be text.");
                var p = Principal.Current;
                var r = ratings.Rate(new(n, up.GetBoolean(), Text("what"), Text("text")), "account " + (p?.UserId ?? p?.TokenId ?? p?.Kind + p?.Ip));
                if (r.Saved) return Results.Ok(new { message = r.Message, report = r.ReportId });
                if (r.Retry is { } wait) ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Results.Json(new { error = r.Message }, statusCode: StatusCodes.Status429TooManyRequests);
            }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        });
    }
}
