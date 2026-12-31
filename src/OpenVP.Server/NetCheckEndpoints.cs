using System.Text.Json;
using OpenVP.Core.Reach;

namespace OpenVP.Server;

/// <summary>"AV or IT?" (<see cref="NetCheckService"/>, docs/network-check.md) over REST, and what the MCP tool shares with it.</summary>
public static class NetCheckEndpoints
{
    /// <summary>The verdict as a word for programs and one for people.</summary>
    public static (string Id, string Text) Word(NetVerdict v) => v switch
    {
        NetVerdict.LikelyNetwork => ("likely-network", "Probably the network"), NetVerdict.LikelyDevice => ("likely-device", "Probably the device"), NetVerdict.Fine => ("fine", "Nothing wrong with the network"), _ => ("unclear", "Can't tell")
    };

    public static object Dto(NetCheckResult r) => new
    {
        slot = r.Slot, kind = r.Kind, target = r.Target, name = r.Name, goesTo = r.Goes, time = r.Time, verdict = Word(r.Verdict).Id, verdictText = Word(r.Verdict).Text, text = r.Text, advice = r.Advice, evidence = r.Evidence, textForIt = r.ForIt
    };

    /// <summary>Finds the device, checks it and says so in the activity feed.</summary>
    public static async Task<object> Check(NetCheckService service, int slot, string? kind, string? target, string? device, Action<string, string, int?> note, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(target) && string.IsNullOrWhiteSpace(device)) throw new ArgumentException("Say which device: kind and target as the program uses them, or device.");
        var t = service.Find(slot, kind, target, device) ?? throw new KeyNotFoundException(string.IsNullOrWhiteSpace(device)
            ? "OpenVP only checks addresses that this slot's program, its watched devices or its confirmed room model use." : "OpenVP doesn't know a network address of this device, so there is nothing to check.");
        var r = await service.CheckAsync(slot, t, cancel);
        note("net.check", $"Checked whether “{t.Name}” in slot {slot} can be reached: {Word(r.Verdict).Text.ToLowerInvariant()}", slot);
        return Dto(r);
    }

    public static void Map(RouteGroupBuilder slotApi, NetCheckService service, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static string? Str(JsonElement b, string key) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        slotApi.MapGet("/network-check", (int n) => new { slot = n, targets = service.Targets(n).Select(t => new { kind = t.Kind, target = t.Target, name = t.Name, device = t.Key }), results = service.Last(n).Select(Dto) });
        slotApi.MapPost("/network-check", async (int n, JsonElement body, HttpContext ctx) =>
        {
            try { return Results.Ok(await Check(service, n, Str(body, "kind"), Str(body, "target"), Str(body, "device"), (a, t, s) => note(ctx, a, t, s), ctx.RequestAborted)); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (NetCheckException e) { return Error(e.TooMany ? 429 : 409, e.Message); }
        });
    }
}
