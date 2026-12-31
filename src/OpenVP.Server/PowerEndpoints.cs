using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Power;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Restarting a stuck device by its power (<see cref="PowerCycleService"/>, docs/power-cycle.md) as the REST API, devices.html and MCP show it.</summary>
public sealed class PowerApi(Processor processor, PowerCycleService service)
{
    public PowerCycleService Service { get; } = service;

    /// <param name="full">With how each device is switched, for whoever may change that. Never the password.</param>
    public object View(int slot, bool full)
    {
        var (devices, error) = Service.Devices(slot);
        var runs = Service.Runs(slot);
        return new
        {
            slot, loadError = error ?? Service.LoadError, devices = devices.Select(d => Dto(slot, d, full, runs)), runs = runs.Take(20),
            owed = Service.Owing(slot).Select(r => new { id = r.DeviceId, device = r.Device, since = r.Started, trying = r.Running, listed = devices.Any(d => d.Id == r.DeviceId) }), lost = Service.LoadError != null, cantTell = Service.CantTell?.Invoke(slot, null),
            watched = full ? processor.Slot(slot).Io.DeviceWatches.All.Select(w => w.Watch.Name) : null
        };
    }

    public object Dto(int slot, PowerDevice d, bool full, IReadOnlyList<PowerRun>? runs = null)
    {
        runs ??= Service.Runs(slot);
        var mine = runs.Where(r => r.DeviceId == d.Id).ToList();
        return new
        {
            id = d.Id, device = d.Device, offSeconds = d.OffSeconds, checkSeconds = d.CheckSeconds, maxPerDay = d.MaxPerDay, doNotCycle = d.DoNotCycle, caution = d.Caution, onByItself = d.On == null,
            approvedBy = d.ApprovedBy, imported = d.Imported == true, approvedAt = d.ApprovedAt, warnings = Service.Warnings(slot, d), whyNot = Service.WhyNot(slot, d, Principal.Current, automatic: false, evenIfInUse: true)?.Message,
            running = mine.FirstOrDefault(r => r.Running), last = mine.FirstOrDefault(r => !r.Running), powerOwed = mine.Any(r => r.Owed && !r.Running), lastDay = mine.Count(r => DateTimeOffset.UtcNow - r.Started < TimeSpan.FromDays(1)),
            setup = full ? new { off = d.Off, on = d.On, watch = d.Watch, username = d.Username, anyCertificate = d.AnyCertificate, hasPassword = Service.HasPassword(slot, d) } : null
        };
    }
}

internal static class PowerEndpoints
{
    private static IResult Error(int status, string message, string? reason = null) => Results.Json(new { error = message, reason }, statusCode: status);

    private static async Task<IResult> Try(Func<Task<IResult>> body)
    {
        try { return await body(); }
        catch (ArgumentException e) { return Error(400, e.Message); }
        catch (PowerException e)
        {
            return Error(e.Reason switch { PowerRefusal.NotFound => 404, PowerRefusal.Locked => 423, PowerRefusal.NotAllowed => 403, _ => 409 }, e.Message, JsonNamingPolicy.CamelCase.ConvertName(e.Reason.ToString()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"It couldn't be saved: {e.Message}"); }
    }

    private static bool Flag(JsonElement? b, string key) => b is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    private static (PowerDevice Device, string? Password) Parse(JsonElement b, string id)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the device as a JSON object.");
        string? password = null;
        if (b.TryGetProperty("password", out var p) && p.ValueKind != JsonValueKind.Null) password = p.ValueKind == JsonValueKind.String ? p.GetString() : throw new ArgumentException("password must be text.");
        try { return ((b.Deserialize<PowerDevice>(JsonSerializerOptions.Web) ?? throw new ArgumentException("Send the device as a JSON object.")) with { Id = id }, password); }
        catch (JsonException) { throw new ArgumentException("The device has a field of the wrong type."); }
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, PowerApi api, Action<HttpContext, string, string, int?> note)
    {
        static Principal Me() => Principal.Current ?? Principal.Anonymous("");
        var svc = api.Service;
        // What a person has to look at and agree to: never a token, and never through the hub.
        static Task<IResult>? NotAPerson() => PersonOnly.Is(Principal.Current) ? null : Task.FromResult(Error(403, PersonOnly.Message));

        app.MapGet("/api/power-cycle/allowed", () => new { allowed = svc.Network.Allowed });
        app.MapPut("/api/power-cycle/allowed", (HttpContext ctx, JsonElement body) => NotAPerson() ?? Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("allowed", out var l) || l.ValueKind != JsonValueKind.Array || l.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)) throw new ArgumentException("Send { \"allowed\": [ addresses ] }.");
            var saved = svc.Network.SetAllowed(l.EnumerateArray().Select(x => x.GetString()));
            note(ctx, "power.allowed", $"Outlet addresses OpenVP may use: {(saved.Count == 0 ? "none" : string.Join(", ", saved))}", null);
            return Task.FromResult(Results.Ok(new { allowed = saved }));
        }));

        slotApi.MapGet("/power-cycle", (int n) => api.View(n, Me().Has(Perm.Simulator)));
        slotApi.MapPost("/power-cycle", (int n, HttpContext ctx, JsonElement body) => NotAPerson() ?? Try(() =>
        {
            var (d, password) = Parse(body, "");
            var saved = svc.Save(n, d, password, Me().Display)!;
            note(ctx, "power.approve", $"Set up how the power of “{saved.Device}” is switched in slot {n}", n);
            return Task.FromResult(Results.Ok(api.Dto(n, saved, true)));
        }));
        slotApi.MapPut("/power-cycle/{id}", (int n, string id, HttpContext ctx, JsonElement body) => NotAPerson() ?? Try(() =>
        {
            var (d, password) = Parse(body, id);
            if (svc.Save(n, d, password, Me().Display) is not { } saved) return Task.FromResult(Error(404, "There's no such device."));
            note(ctx, "power.approve", $"Changed how the power of “{saved.Device}” is switched in slot {n}", n);
            return Task.FromResult(Results.Ok(api.Dto(n, saved, true)));
        }));
        slotApi.MapDelete("/power-cycle/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            var was = svc.Find(n, id);
            if (!svc.Delete(n, id)) return Task.FromResult(Error(404, "There's no such device."));
            note(ctx, "power.approve", $"OpenVP can't switch the power of “{was?.Device}” in slot {n} any more", n);
            return Task.FromResult(Results.Ok(new { deleted = id }));
        }));
        slotApi.MapPost("/power-cycle/{id}/start", (int n, string id, JsonElement? body) => NotAPerson() ?? Try(async () =>
        {
            if (!Flag(body, "confirm")) throw new ArgumentException("Send \"confirm\": true once a person has read the warnings and agreed.");
            return Results.Ok(await svc.StartAsync(n, id, Me(), Me().Display, Flag(body, "evenIfInUse")));
        }));
        slotApi.MapPost("/power-cycle/{id}/on", (int n, string id) => NotAPerson() ?? Try(async () =>
            await svc.SwitchOnAsync(n, id, Me(), Me().Display) is { } problem ? Error(502, problem) : Results.Ok(new { on = id })));
        // Somebody looked, or switched it on by hand: OpenVP stops trying.
        slotApi.MapPost("/power-cycle/{id}/has-power", (int n, string id, JsonElement? body) => NotAPerson() ?? Try(() =>
        {
            if (!Flag(body, "confirm")) throw new ArgumentException("Send \"confirm\": true once a person has seen that it has power.");
            return Task.FromResult(svc.HasPower(n, id, Me().Display) ? Results.Ok(new { hasPower = id }) : Error(404, "OpenVP doesn't owe that device its power."));
        }));
        app.MapPost("/api/power-cycle/looked", (HttpContext ctx, JsonElement? body) => NotAPerson() ?? Try(() =>
        {
            if (!Flag(body, "confirm")) throw new ArgumentException("Send \"confirm\": true once a person has looked whether every device has power.");
            if (!svc.StartOver(Me().Display)) return Task.FromResult(Error(409, "The record of what was switched can be read, so there is nothing to confirm."));
            note(ctx, "power.on", "Looked whether every device has power, after the record of what was switched got lost. OpenVP may restart devices again", null);
            return Task.FromResult(Results.Ok(new { looked = true }));
        }));
    }
}
