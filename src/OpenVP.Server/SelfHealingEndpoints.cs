using System.Text.Json;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Power;
using OpenVP.Core.Security;
using OpenVP.Core.SelfHealing;

namespace OpenVP.Server;

/// <summary>REST for self-healing (<see cref="SelfHealService"/>, docs/self-healing.md) and the By itself tab of playbooks.html.</summary>
internal static class SelfHealingEndpoints
{
    private sealed record Input(SelfHealMode? Mode, int? MaxPerHour, int? MaxPerDay, int? MaxPerIncident, int? IdleMinutes, List<SelfHealChoice>? Playbooks);

    public static void Map(RouteGroupBuilder slotApi, SelfHealService? service, Action<HttpContext, string, string, int?> note)
    {
        static IResult Ok(object o) => Results.Json(o, PlaybooksHost.Json);
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        IResult Try(Func<SelfHealService, IResult> work, bool person = true)
        {
            if (service == null) return Error(409, "Alerts are switched off in OpenVP's settings, and self-healing starts from alerts.");
            if (person && !PersonOnly.Is(Principal.Current)) return Error(403, PersonOnly.Message);
            try { return work(service); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (PlaybookConflictException e) { return Error(409, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"It couldn't be saved, so nothing was changed: {e.Message}"); }
        }
        static Principal Me() => Principal.Current ?? Principal.Anonymous("");

        slotApi.MapGet("/self-healing", (int n) => Try(s => Ok(s.View(n)), person: false));
        slotApi.MapPut("/self-healing", (int n, HttpContext ctx, JsonElement body) => Try(s =>
        {
            Input i;
            try { i = body.Deserialize<Input>(PlaybooksHost.Json) ?? throw new ArgumentException("Send the settings as a JSON object."); }
            catch (JsonException) { throw new ArgumentException("The settings have a field of the wrong type. mode is off, dry-run or on."); }
            // Nobody allows OpenVP to do by itself what they may not do.
            if (i.Mode != SelfHealMode.Off && !(Me().Has(Perm.Operate) && Me().Has(Perm.Signal))) return Error(403, "It presses buttons and restarts programs, so it needs the permission for that.");
            if (i.Playbooks?.Any(p => string.IsNullOrEmpty(p?.Id)) == true) throw new ArgumentException("A playbook needs its id and version.");
            var d = new SelfHealSettings();
            var v = s.Save(n, new SelfHealSettings { Mode = i.Mode ?? SelfHealMode.Off, MaxPerHour = i.MaxPerHour ?? d.MaxPerHour, MaxPerDay = i.MaxPerDay ?? d.MaxPerDay, MaxPerIncident = i.MaxPerIncident ?? d.MaxPerIncident, IdleMinutes = i.IdleMinutes ?? d.IdleMinutes }, i.Playbooks ?? [], Me().Display, Author.Of(Principal.Current));
            note(ctx, "selfheal.settings", v.Settings.Mode switch
            {
                SelfHealMode.Off => $"Switched self-healing off in slot {n}",
                SelfHealMode.DryRun => $"Self-healing in slot {n} is a dry run: it only says what it would do ({string.Join(", ", v.Settings.Playbooks.Select(p => p.Id))})",
                _ => $"Switched self-healing on in slot {n}: {string.Join(", ", v.Settings.Playbooks.Select(p => p.Id))}, at most {v.Settings.MaxPerHour} an hour and {v.Settings.MaxPerDay} a day"
            }, n);
            return Ok(v);
        }));
        slotApi.MapPost("/self-healing/pause", (int n, HttpContext ctx) => Try(s =>
        {
            s.Pause(n, Me().Display);
            note(ctx, "selfheal.stop", $"Stopped self-healing in slot {n}", n);
            return Ok(s.View(n));
        }, person: false));
        slotApi.MapPost("/self-healing/resume", (int n, HttpContext ctx) => Try(s =>
        {
            if (s.Resume(n, Me().Display)) note(ctx, "selfheal.resume", $"Started self-healing in slot {n} again", n);
            return Ok(s.View(n));
        }));
    }
}
