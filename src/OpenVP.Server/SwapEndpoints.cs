using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Swaps;
using OpenVP.Panels;

namespace OpenVP.Server;

/// <summary>The swap assistant (<see cref="DeviceSwaps"/>, docs/device-swap.md) as the REST API, devices.html and the MCP tool use it.</summary>
public sealed class SwapApi(DeviceSwaps swaps, NetworkDiscovery discovery)
{
    public DeviceSwaps Swaps { get; } = swaps;

    /// <summary>Who could be the new device, from the last network search. This starts none.</summary>
    public object Candidates(int slot, string kind, string target)
    {
        var r = discovery.Snapshot();
        var list = Swaps.Candidates(slot, kind, target, r.Devices.Select(d => new FoundDevice(d.Ip, d.Hostname, d.Model ?? d.Description, d.Mac, d.OpenPorts)).ToList());
        return new { candidates = list, searched = r.Started, searching = r.Running };
    }

    public object View(int slot) { var (list, error) = Swaps.List(slot); return new { slot, devices = Swaps.Devices(slot), swaps = list, loadError = error }; }
}

internal static class SwapEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, SwapApi api, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<object?> body)
        {
            try { return body() is { } o ? Results.Ok(o) : Error(404, "There's no such swap."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (SwapException e)
            {
                return Results.Json(new { error = e.Message, reason = JsonNamingPolicy.CamelCase.ConvertName(e.Reason.ToString()) }, statusCode: e.Reason switch { SwapRefusal.Locked => 423, SwapRefusal.Failed => 500, _ => 409 });
            }
        }
        static SwapRequest Read(JsonElement b)
        {
            if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the swap as a JSON object.");
            string? Str(string key) => !b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{key} must be text.");
            return new(Str("kind") ?? "", Str("target") ?? "", Str("to"), Str("name"), Str("maker"), Str("model"), b.TryGetProperty("watch", out var w) && w.ValueKind == JsonValueKind.True);
        }
        static (Principal Who, string? Person) Caller(HttpContext ctx)
        {
            var p = Principal.Current ?? Principal.Anonymous("");
            return (p, RoomEndpoints.WhyNotConfirm(ctx, p) == null ? p.Display : null);
        }

        slotApi.MapGet("/swaps", (int n) => api.View(n));
        slotApi.MapGet("/swaps/candidates", (int n, string? kind, string? target) => Try(() => api.Candidates(n, kind ?? "", target ?? "")));
        slotApi.MapPost("/swaps/plan", (int n, JsonElement body) => Try(() => api.Swaps.Plan(n, Read(body))));

        slotApi.MapPost("/swaps", (int n, JsonElement body, HttpContext ctx) => Try(() =>
        {
            var (p, person) = Caller(ctx);
            var v = api.Swaps.Apply(n, Read(body), p, p.Display, p.Has(Perm.LoadProgram), person);
            note(ctx, "device.swap", $"Swapped a device of slot {n}: “{v.Swap.Name}” ({Where(v.Swap)}) is now at {v.Swap.To}", n);
            return v;
        }));

        slotApi.MapPost("/swaps/{id}/undo", (int n, string id, HttpContext ctx) => Try(() =>
        {
            var (p, person) = Caller(ctx);
            if (api.Swaps.Undo(n, id, p, p.Display, person) is not { } v) return null;
            note(ctx, "device.swap.undo", $"Undid a device swap of slot {n}: “{v.Swap.Name}” is at {Where(v.Swap)} again", n);
            return v;
        }));
    }

    private static string Where(DeviceSwap s) => s.Kind == DeviceSwaps.IpId ? "IP ID " + s.Target : s.Target;
}
