using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core;

namespace OpenVP.Server;

/// <summary>REST endpoints for a slot's watched devices (<see cref="DeviceWatches"/>). Permissions are in <see cref="PolicyTable"/>.</summary>
public static class DeviceWatchEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A state as people read it.</summary>
    public static string StateText(DeviceWatchState s) => s switch
    {
        DeviceWatchState.Healthy => "Answering",
        DeviceWatchState.NotAnswering => "Not answering",
        DeviceWatchState.Stopped => "Program not running",
        DeviceWatchState.Off => "Watch is off",
        _ => "No data",
    };

    /// <summary>A watch as the console and the MCP tools show it.</summary>
    public static object Dto(DeviceWatchView v) => new
    {
        watch = v.Watch, state = v.State.ToString(), stateText = StateText(v.State), reason = v.Reason, detail = v.Detail, since = v.Since,
        lastSent = v.LastSent, lastReply = v.LastReply, missedInARow = v.MissedInARow, connection = v.Connection,
        sends = v.Sends, answered = v.Answered, missed = v.Missed, late = v.Late, replyTimes = v.ReplyTimes, answeredBy = v.AnsweredBy,
    };

    /// <summary>
    /// The watch described by <paramref name="body"/>, laid over <paramref name="start"/> (or the defaults), so fields left out stay as they are.
    /// Throws an <see cref="ArgumentException"/> written for people.
    /// </summary>
    internal static DeviceWatchDef Read(JsonElement body, DeviceWatchDef? start)
    {
        if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the watched device as a JSON object.");
        var o = JsonSerializer.SerializeToNode(start ?? new DeviceWatchDef(), Json)!.AsObject();
        var known = o.Select(p => p.Key).ToList();
        foreach (var p in body.EnumerateObject())
        {
            if (known.Find(k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) is not { } key) continue;
            o[key] = JsonNode.Parse(p.Value.GetRawText());
            try { o.Deserialize<DeviceWatchDef>(Json); }
            catch (JsonException)
            {
                throw new ArgumentException(key == "severity" ? "Severity must be info, warning or critical." : $"The value given for {key} isn't valid.");
            }
        }
        return o.Deserialize<DeviceWatchDef>(Json)!;
    }

    /// <summary>Added to the <c>/api/slots/{n}</c> group.</summary>
    public static void MapSlot(RouteGroupBuilder slotApi, Processor processor, Action<HttpContext, string, string, int?> note)
    {
        DeviceWatches Of(int n) => processor.Slot(n).Io.DeviceWatches;
        static IResult Missing() => Results.NotFound(new { error = "There's no such watched device." });
        static IResult Try(Func<IResult> act)
        {
            try { return act(); }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        }

        slotApi.MapGet("/watched-devices", (int n) => new { watches = Of(n).All.Select(Dto), loadError = Of(n).LoadError, max = DeviceWatches.MaxPerSlot });

        slotApi.MapGet("/watched-devices/suggestions", (int n) => Of(n).Suggest());

        slotApi.MapGet("/watched-devices/{id}/reply-times", (int n, string id, long? afterSeq) =>
            Of(n).Find(id) is { } v ? Results.Ok(Of(n).ReplyTimes(v.Watch.Id, afterSeq ?? 0)) : Missing());

        slotApi.MapPost("/watched-devices", (int n, JsonElement body, HttpContext ctx) => Try(() =>
        {
            var v = Of(n).Add(Read(body, null));
            note(ctx, "devicewatch.add", $"Started watching “{v.Watch.Name}” ({v.Watch.Target}) in slot {n}", n);
            return Results.Ok(Dto(v));
        }));

        slotApi.MapPut("/watched-devices/{id}", (int n, string id, JsonElement body, HttpContext ctx) => Try(() =>
        {
            if (Of(n).Find(id) is not { } old || Of(n).Update(old.Watch.Id, Read(body, old.Watch)) is not { } v) return Missing();
            note(ctx, "devicewatch.edit", $"Changed the watched device “{v.Watch.Name}” of slot {n}{(v.Watch.Enabled ? "" : " (off)")}", n);
            return Results.Ok(Dto(v));
        }));

        slotApi.MapDelete("/watched-devices/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (Of(n).Find(id) is not { } old || !Of(n).Remove(old.Watch.Id)) return Missing();
            note(ctx, "devicewatch.remove", $"Stopped watching “{old.Watch.Name}” in slot {n}", n);
            return Results.Ok(new { deleted = old.Watch.Id });
        }));
    }
}
