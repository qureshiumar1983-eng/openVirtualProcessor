using System.Globalization;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.RoomAccess;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>A phone as the touch panel that is offline (docs/backup-panel.md): what is allowed for a room's panels, and opening one while signed in. People with the room's QR code
/// go through its help page (<see cref="OpenVP.Core.RoomHelp.RoomHelpBackup"/>).</summary>
internal static class BackupPanelEndpoints
{
    /// <summary>What the Room status page and get_room_health show: panels a phone may take the place of now. Without the link; that takes opening it.</summary>
    public static object? Brief(BackupPanels panels, int slot, Principal? caller) =>
        caller?.Has(Perm.Signal) == false || panels.Offers(slot) is not { Count: > 0 } offers ? null : offers.Select(o => new { ipId = $"{o.IpId:X2}", name = o.Name, connected = o.Connected, until = o.Until, phones = o.Phones });

    private static object Dto(BackupPanels panels, int n) => new
    {
        slot = n, problem = panels.LoadError, minMinutes = BackupPanels.MinMinutes, maxMinutes = BackupPanels.MaxMinutes,
        panels = panels.List(n).Select(v => new
        {
            ipId = $"{v.IpId:X2}", name = v.Name, connected = v.Connected, allowed = v.Rule != null, minutes = v.Rule?.Minutes ?? BackupPanels.DefaultMinutes, internet = v.Rule?.Internet ?? false,
            by = v.Rule?.By, at = v.Rule?.At, whyNot = v.WhyNot, offered = v.Offered, until = v.Until, phones = v.Phones
        })
    };

    public static void Map(RouteGroupBuilder slotApi, BackupPanels panels, Action<HttpContext, string, string, int?> note)
    {
        static IResult Try(HttpContext ctx, string ipid, Func<uint, IResult> work)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (!uint.TryParse(ipid, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ip) || ip is 0 or > 0xFE) return Results.BadRequest(new { error = "IP ID must be 01-FE (hex)." });
            try { return work(ip); }
            catch (RoomAccessException e) { return Results.Json(new { error = e.Message }, statusCode: e.Status); }
        }

        slotApi.MapGet("/backup-panels", (int n) => Dto(panels, n));

        // {"allowed": true, "minutes": 60, "internet": false}; what is left out stays, or is the default for a panel that wasn't allowed.
        slotApi.MapPut("/backup-panels/{ipid}", (int n, string ipid, HttpContext ctx, JsonElement body) => Try(ctx, ipid, ip =>
        {
            if (body.ValueKind != JsonValueKind.Object) throw new RoomAccessException("Send a JSON object.", 400);
            bool? Switch(string key) => !body.TryGetProperty(key, out var v) ? null : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new RoomAccessException($"{key} is true or false.", 400);
            int? minutes = !body.TryGetProperty("minutes", out var m) ? null : m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out var i) ? i : throw new RoomAccessException("minutes is a whole number.", 400);
            var was = panels.List(n).FirstOrDefault(v => v.IpId == ip) ?? throw new RoomAccessException("The program has no such panel.", 404);
            var allowed = Switch("allowed") ?? was.Rule != null;
            if (!allowed)
            {
                if (was.Rule == null) return Results.Ok(Dto(panels, n));
                panels.Allow(n, ip, null);
                note(ctx, "share.backup.allow", $"A phone may no longer stand in for “{was.Name}” (IP ID {ip:X2}) in slot {n}", n);
                return Results.Ok(Dto(panels, n));
            }
            var rule = (was.Rule ?? new BackupPanelRule()) with { By = Principal.Current?.Display ?? "" };
            rule = rule with { Minutes = minutes ?? rule.Minutes, Internet = Switch("internet") ?? rule.Internet };
            // These hand the panel to people without an account, so a program or an assistant can't decide it.
            if ((was.Rule == null || (rule.Internet && !was.Rule.Internet) || rule.Minutes > was.Rule.Minutes) && !CareEndpoints.MayShow(Principal.Current))
                throw new RoomAccessException("Only a person can allow this, not an API token or an assistant. Do it on the page Report a problem, QR code for the room.", 403);
            panels.Allow(n, ip, rule);
            note(ctx, "share.backup.allow", $"A phone may stand in for “{was.Name}” (IP ID {ip:X2}) in slot {n} while it is offline, {rule.Minutes} minutes at a time{(rule.Internet ? ", also from the internet" : "")}", n);
            return Results.Ok(Dto(panels, n));
        }));

        slotApi.MapPost("/backup-panels/{ipid}/open", (int n, string ipid, HttpContext ctx) => Try(ctx, ipid, ip =>
        {
            if (!CareEndpoints.MayShow(Principal.Current)) throw new RoomAccessException("Only a person can use the panel this way, not an API token or an assistant.", 403);
            var (link, name, made) = panels.Open(n, ip);
            if (made) note(ctx, "share.backup.open", $"Opened “{name}” of slot {n} in a browser while the panel is offline", n);
            return Results.Ok(new { path = "/s/" + link.Token, until = link.ExpiresAt });
        }));

        slotApi.MapDelete("/backup-panels/{ipid}/open", (int n, string ipid, HttpContext ctx) => Try(ctx, ipid, ip =>
        {
            if (!panels.End(n, ip)) throw new RoomAccessException("No phone stands in for this panel.", 404);
            note(ctx, "share.backup.end", $"Ended the phone that stood in for the panel at IP ID {ip:X2} in slot {n}", n);
            return Results.Ok(Dto(panels, n));
        }));
    }
}
