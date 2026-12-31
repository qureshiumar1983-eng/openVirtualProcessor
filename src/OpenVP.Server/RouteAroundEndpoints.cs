using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;
using OpenVP.Core.Workarounds;

namespace OpenVP.Server;

/// <summary>
/// Another source, microphone or display instead of a broken one (<see cref="RouteAroundService"/>, docs/route-around.md): what an integrator confirmed, and switching back.
/// The offer itself is the troubleshooter's fix (<see cref="TroubleshootEndpoints"/>). Confirming is for a person, as in the room model.
/// </summary>
internal static class RouteAroundEndpoints
{
    /// <summary>Switches back what a person agreed to and puts what became of it in the activity feed.</summary>
    public static async Task<object> Back(RouteAroundService routes, ActivityLog? activity, int slot, string id, string plan, Principal who, bool mcp)
    {
        var actor = PlaybooksHost.Actor(who, mcp: mcp);
        var shown = routes.Back(slot, actor).FirstOrDefault(b => b.Id == id);
        var (outcome, text) = await routes.BackAsync(slot, id, plan, actor);
        activity?.Add("alternative.back", $"Switched back in slot {slot}: {string.Join(" ", shown?.Steps ?? [])} {text}{(mcp ? " (MCP)" : "")}", slot, Actors.FromAddress(who.Ip, who.Kind == PrincipalKind.Local));
        return new { outcome, text, switchBack = routes.Back(slot, actor) };
    }

    public static void Map(RouteGroupBuilder slotApi, RouteAroundService routes, RoomModels rooms, ActivityLog activity, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> body)
        {
            try { return body(); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }
        static Principal Who() => Principal.Current ?? Principal.Anonymous("");
        static RouteAlternative Parse(JsonElement b, string id)
        {
            if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the alternative as a JSON object.");
            // Who confirmed it is the caller, whatever the body says.
            try { return b.Deserialize<RouteAlternative>(JsonSerializerOptions.Web)! with { Id = id }; }
            catch (JsonException) { throw new ArgumentException("A field of the alternative has the wrong type."); }
        }

        slotApi.MapGet("/alternatives", (int n, HttpContext ctx) =>
        {
            var (list, error) = routes.Alternatives(n);
            var model = rooms.Get(n);
            return Results.Json(new
            {
                slot = n, alternatives = list.Select(a => new { alternative = a, problem = routes.Problem(n, a) }), suggestions = routes.Suggestions(n), switchBack = routes.Back(n, PlaybooksHost.Actor(Who())),
                loadError = error, whyNotConfirm = RoomEndpoints.WhyNotConfirm(ctx, Principal.Current),
                devices = (model?.DeviceList ?? []).Where(d => d.Origin.Confirmed).Select(d => new { id = d.Id, name = d.Name, kind = d.Kind }), sources = model == null ? [] : RouteAlternative.Sources(model),
                choices = model == null ? [] : Choices(model).Distinct()
            }, PlaybooksHost.Json);
        });

        slotApi.MapPost("/alternatives", (int n, HttpContext ctx, JsonElement body) => Try(() => Save(n, "", ctx, body)));
        slotApi.MapPut("/alternatives/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Try(() => Save(n, id, ctx, body)));
        IResult Save(int n, string id, HttpContext ctx, JsonElement body)
        {
            var p = Principal.Current;
            if (RoomEndpoints.WhyNotConfirm(ctx, p) is { } no) return Error(403, no);
            if (routes.Save(n, Parse(body, id), p!.Display) is not { } a) return Error(404, "There's no such alternative.");
            note(ctx, "alternative.confirm", $"Confirmed what slot {n} can use instead of “{rooms.Get(n)?.DeviceList.FirstOrDefault(d => d.Id == a.Device)?.Name ?? a.Device}”: {a.Name}", n);
            return Results.Json(a, PlaybooksHost.Json);
        }

        slotApi.MapDelete("/alternatives/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            var a = routes.Alternatives(n).List.FirstOrDefault(a => a.Id == id);
            if (!routes.Delete(n, id)) return Error(404, "There's no such alternative.");
            note(ctx, "alternative.confirm", $"Deleted what slot {n} can use instead of a broken device: {a?.Name}", n);
            return Results.Ok(new { deleted = id });
        }));

        slotApi.MapPost("/alternatives/switch-back/{id}", async (int n, string id, JsonElement body) =>
        {
            var plan = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("plan", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            try { var r = await Back(routes, activity, n, id, plan, Who(), false); return PlaybookEndpoints.Try(() => r); }
            catch (PlaybookSessionException e) { return PlaybookEndpoints.Try(() => throw e); }
        });
    }

    /// <summary>What a step can be, for the dialog: everything the confirmed part of the room model can do that can also be put back.</summary>
    private static IEnumerable<object> Choices(RoomModel model)
    {
        foreach (var a in RoomActions.Available(model))
        {
            var target = a.Ref.Split('/')[0];
            object One(string action, string text, string? value = null) => new { action, target, value, text };
            var who = target == RoomModel.RoomOwner ? "" : a.Target + ": ";
            switch (a.Action)
            {
                case "select": foreach (var v in a.Values) yield return One("select", target == RoomModel.RoomOwner ? $"Select {v}" : $"{who}input {v}", v); break;
                case "volume": if (a.Values.Contains("0-100%")) foreach (var v in new[] { "25%", "40%", "50%", "60%", "75%" }) yield return One("volume", $"{who}volume {v}", v); break;
                case "toggle mute": yield return One("mute", $"{who}mute"); yield return One("unmute", $"{who}unmute"); break;
                case "toggle": yield return One("on", $"{(who.Length > 0 ? who : "Room: ")}on"); yield return One("off", $"{(who.Length > 0 ? who : "Room: ")}off"); break;
                default: if (RouteStep.Actions.Contains(a.Action)) yield return One(a.Action, $"{(who.Length > 0 ? who : "Room: ")}{a.Action}"); break;
            }
        }
    }
}
