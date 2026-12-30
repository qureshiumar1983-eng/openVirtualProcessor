using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenVP.Core;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// A slot's room model (<see cref="RoomModels"/>, docs/room-model.md): read it, what the room is doing now, suggestions, the check against the
/// loaded program, and what an action would come down to. Nothing here carries an action out. The MCP tools (Mcp/OpenVpTools.Room.cs) use the
/// same DTOs; confirming is only here, and only for a person (<see cref="WhyNotConfirm"/>).
/// </summary>
internal static class RoomEndpoints
{
    /// <summary>Kinds and other enums as camelCase words, as in the model's own file.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static JsonNode? Node(object? o) => o is RoomModel m ? JsonNode.Parse(m.ToJson()) : JsonSerializer.SerializeToNode(o, Json);

    /// <summary>
    /// Why this caller can't confirm items, or null when they can. Confirming says "a person looked at this and it is right", and actions rely on it, so it
    /// takes a signed-in user or someone at this computer. An API token, the access key (programs and assistants hold it, and it names nobody), a hub call,
    /// and any request that carries a key or token in a header are refused, whatever their permissions.
    /// </summary>
    public static string? WhyNotConfirm(HttpContext ctx, Principal? p)
    {
        const string how = "Sign in with your own user name, or open this page on the OpenVP computer.";
        if (p == null || p.ViaHub || p.Kind == PrincipalKind.Token) return "Only a person can confirm what signals mean, not an API token or an assistant. " + how;
        if (ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || ctx.Request.Headers.ContainsKey(ApiAuth.HeaderName))
            return "Only a person can confirm what signals mean, not a request with a key or token. " + how;
        return p.Kind switch
        {
            PrincipalKind.User => null,
            PrincipalKind.Local when ApiAuth.IsDirectLocal(ctx) => null,
            PrincipalKind.Key => "The access key doesn't say who you are, and programs use it too, so it can't confirm. " + how,
            _ => "OpenVP can't tell who you are, so you can't confirm from here. " + how
        };
    }

    /// <summary>The model with what goes with it: why its file can't be read, what is waiting for a person, and what can be asked for.</summary>
    public static JsonObject Overview(RoomModels rooms, int n)
    {
        var slot = rooms.Processor.Slot(n);
        var m = rooms.Get(n);
        return new JsonObject
        {
            ["slot"] = n, ["program"] = slot.Runtime?.ProgramName, ["state"] = slot.State.ToString(),
            ["model"] = m == null ? null : Node(m), ["revision"] = m?.Revision ?? 0, ["loadError"] = rooms.LoadError(n),
            ["unconfirmed"] = m == null ? 0 : m.AllRoles().Count(r => !r.Role.Origin.Confirmed) + m.DeviceList.Count(d => !d.Origin.Confirmed),
            ["actions"] = Node(m == null ? [] : RoomActions.Available(m))
        };
    }

    /// <summary>A model from JSON, refused when it would be too big to read back.</summary>
    public static RoomModel Parse(string text)
    {
        if (text.Length > RoomModels.MaxFileBytes / 2) throw new ArgumentException("That room model is too big.");
        var m = RoomModel.FromJson(text);
        if (Encoding.UTF8.GetByteCount(m.ToJson()) > RoomModels.MaxFileBytes / 2) throw new ArgumentException("That room model is too big.");
        return m;
    }

    /// <summary>Save what someone sent. A model that is already there is only replaced by a caller who says which revision they changed.</summary>
    public static RoomModel Save(RoomModels rooms, int n, RoomModel model, long? revision)
    {
        if (revision == null && rooms.Get(n) != null) throw new ArgumentException("This slot already has a room model. Say which revision you changed, so nobody else's change is lost.");
        return rooms.Save(n, model, revision ?? 0);
    }

    public static string Items(int count) => count == 1 ? "1 item" : $"{count} items";

    public static void Map(RouteGroupBuilder slotApi, RoomModels rooms, Action<HttpContext, string, string, int?> note)
    {
        static IResult Bad(string message) => Results.BadRequest(new { error = message });
        static IResult Try(Func<IResult> body)
        {
            try { return body(); }
            catch (ArgumentException e) { return Bad(e.Message); }
            catch (RoomModelConflictException e) { return Results.Conflict(new { error = e.Message }); }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        }
        static IResult Ok(object? o) => Results.Json(Node(o));
        static string? Text(JsonElement b, string key) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v.ToString() : null;
        static (List<string> Refs, long Revision) Refs(JsonElement b)
        {
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("refs", out var r) || r.ValueKind != JsonValueKind.Array || r.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)
                || !b.TryGetProperty("revision", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var rev))
                throw new ArgumentException("Send {\"refs\": [\"room/power-feedback\"], \"revision\": 3}, with the revision you looked at.");
            return (r.EnumerateArray().Select(x => x.GetString()!).ToList(), rev);
        }

        slotApi.MapGet("/room-model", (int n, HttpContext ctx) =>
        {
            var o = Overview(rooms, n);
            o["whyNotConfirm"] = WhyNotConfirm(ctx, Principal.Current);
            o["kinds"] = Node(RoomKinds.All.Select(k => new { id = k, name = RoomKinds.Text(k) }));
            o["roomMeanings"] = Node(RoomMeaning.ForRoom);
            o["deviceMeanings"] = Node(RoomMeaning.ForDevice);
            return Results.Json(o);
        });
        slotApi.MapGet("/room-model/state", (int n, string? unconfirmed) => Ok(rooms.State(n, unconfirmed is "1" or "true")));
        slotApi.MapGet("/room-model/check", (int n) => rooms.Check(n) is { } c ? Ok(c) : Results.NotFound(new { error = "This slot has no room model yet." }));
        slotApi.MapGet("/room-model/proposal", (int n) => Ok(rooms.Propose(n)));   // saves nothing
        slotApi.MapPost("/room-model/plan", (int n, JsonElement body) =>            // carries nothing out
            Text(body, "action") is { Length: > 0 } action ? Ok(rooms.Plan(n, new RoomActionRequest(action, Text(body, "target"), Text(body, "value")))) : Bad("Say which action, such as {\"action\": \"on\", \"target\": \"display\"}."));

        slotApi.MapPut("/room-model", (int n, long? revision, JsonElement body, HttpContext ctx) => Try(() =>
        {
            var m = Save(rooms, n, Parse(body.GetRawText()), revision);
            note(ctx, "room.edit", $"Changed the room model of slot {n}", n);
            return Ok(m);
        }));
        slotApi.MapPost("/room-model/proposal", (int n, HttpContext ctx) => Try(() =>
        {
            if (rooms.Processor.Slot(n).Runtime == null) return Bad("No program is loaded in this slot, so there is nothing to suggest from.");
            var before = rooms.Get(n)?.AllRoles().Count() ?? 0;
            var m = rooms.AddProposal(n);
            note(ctx, "room.propose", $"Added {Items(m.AllRoles().Count() - before)} suggested from the program to the room model of slot {n}, unconfirmed", n);
            return Ok(m);
        }));
        slotApi.MapPost("/room-model/confirm", (int n, JsonElement body, HttpContext ctx) => Try(() =>
        {
            var p = Principal.Current;
            if (WhyNotConfirm(ctx, p) is { } no) return Results.Json(new { error = no }, statusCode: StatusCodes.Status403Forbidden);
            var (refs, revision) = Refs(body);
            var m = rooms.Confirm(n, refs, p!.Display, revision);
            note(ctx, "room.confirm", $"Confirmed in the room model of slot {n}: {Shown(refs)}", n);
            return Ok(m);
        }));
        slotApi.MapPost("/room-model/unconfirm", (int n, JsonElement body, HttpContext ctx) => Try(() =>
        {
            var (refs, revision) = Refs(body);
            var m = rooms.Unconfirm(n, refs, revision);
            note(ctx, "room.unconfirm", $"No longer confirmed in the room model of slot {n}: {Shown(refs)}", n);
            return Ok(m);
        }));
        slotApi.MapDelete("/room-model", (int n, HttpContext ctx) => Try(() =>
        {
            if (!rooms.Delete(n)) return Results.NotFound(new { error = "This slot has no room model." });
            note(ctx, "room.delete", $"Deleted the room model of slot {n}", n);
            return Results.Ok(new { deleted = true });
        }));
    }

    private static string Shown(List<string> refs) => string.Join(", ", refs.Take(5)) + (refs.Count > 5 ? $" and {refs.Count - 5} more" : "");
}
