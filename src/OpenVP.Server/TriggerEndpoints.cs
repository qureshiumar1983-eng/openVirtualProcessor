using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Triggers;

namespace OpenVP.Server;

/// <summary>REST endpoints for a slot's triggers (docs/triggers.md). Permissions are in <see cref="PolicyTable"/>; what the actions need on top is checked by <see cref="TriggerService"/>.</summary>
public static class TriggerEndpoints
{
    /// <summary>A trigger as the console and the MCP tools show it.</summary>
    public static object Dto(TriggerView v) => new
    {
        id = v.Trigger.Id, name = v.Trigger.Name, enabled = v.Trigger.Enabled, state = v.State, problem = v.Problem, offReason = v.Trigger.OffReason, when = v.Trigger.When, whenText = v.Trigger.When.Words(),
        then = v.Trigger.Then, actsOnRoom = v.Acts, debounceSeconds = v.Trigger.DebounceSeconds, cooldownSeconds = v.Trigger.CooldownSeconds, maxPerHour = v.Trigger.MaxPerHour, expires = v.Trigger.Expires,
        needs = v.Trigger.Allowed, by = v.Trigger.By, saved = v.Trigger.Saved, lastRun = v.LastRun, runsThisHour = v.RunsThisHour, failuresInARow = v.FailuresInARow
    };

    /// <summary>A slot's triggers and what happened, for both sides.</summary>
    public static object All(TriggerService s, int slot) => new { slot, triggers = s.List(slot).Select(Dto).ToList(), history = s.History(slot), problem = s.LoadProblem(slot), max = TriggerRules.MaxPerSlot };

    /// <summary>For the activity feed.</summary>
    public static string Said(TriggerView v, bool added, int slot) => $"{(added ? "Added" : "Changed")} the trigger “{v.Trigger.Name}” of slot {slot} ({(v.Trigger.Enabled ? "on" : "off")})";

    internal static void Map(RouteGroupBuilder slotApi, TriggerService triggers, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        IResult Save(int n, string? id, JsonElement body, HttpContext ctx)
        {
            try
            {
                var p = Principal.Current;
                if (triggers.Save(n, id, TriggerInput.Read(body), x => p?.Has(x) == true, p?.ActivityUser ?? who(ctx), PersonOnly.Is(p), Author.Of(p)) is not { } v) return Error(404, "There's no such trigger.");
                note(ctx, "trigger.save", Said(v, id == null, n), n);
                return Results.Ok(Dto(v));
            }
            catch (TriggerNotAllowedException e) { return Error(403, $"Your account isn't allowed to save this trigger: what it does needs the {e.Perm} permission."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, "It couldn't be written to disk: " + e.Message); }
        }

        slotApi.MapGet("/triggers", (int n) => All(triggers, n));
        slotApi.MapPost("/triggers", (int n, JsonElement body, HttpContext ctx) => Save(n, null, body, ctx));
        slotApi.MapPut("/triggers/{id}", (int n, string id, JsonElement body, HttpContext ctx) => Save(n, id, body, ctx));
        slotApi.MapDelete("/triggers/{id}", (int n, string id, HttpContext ctx) =>
        {
            try
            {
                var old = triggers.Get(n, id);
                if (old == null || !triggers.Delete(n, id)) return Error(404, "There's no such trigger.");
                note(ctx, "trigger.delete", $"Deleted the trigger “{old.Trigger.Name}” of slot {n}", n);
                return Results.Ok(new { deleted = id });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, "It couldn't be written to disk: " + e.Message); }
        });
    }
}
