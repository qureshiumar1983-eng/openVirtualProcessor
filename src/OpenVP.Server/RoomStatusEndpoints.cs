using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Server.Mcp;

namespace OpenVP.Server;

/// <summary>
/// The morning room status (docs/room-status.md): the read-only status for status.html, and the message's settings, preview and test for the Alerts page.
/// The words come from <see cref="RoomStatusService"/>.
/// </summary>
internal static class RoomStatusEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    /// <summary>The status without the rooms the caller may not see. Shared with the MCP tool. What to do next is only there for a caller who may run checks.</summary>
    public static object Status(RoomStatusService service, Principal? caller, int? only = null, RoomCheckApi? checks = null, NextSteps? next = null, McpBridge? more = null)
    {
        var may = checks != null && next != null && caller?.Has(Perm.Signal) != false;
        object? Next(RoomStatusRow x)
        {
            if (!may || next!.For(x) is not { } s) return null;
            var no = checks!.WhyNotCheck(x.Slot, caller);
            return new
            {
                text = s.Text, because = s.Because, also = s.Also, canCheck = no == null, whyNot = checks.Store.List(x.Slot).Any(c => c.Enabled) ? no : null, // else the text says it already
                unattended = no == null && checks.Store.List(x.Slot).Any(c => c.Enabled && checks.Unattended(x.Slot, c) != null), first = s.First.Select(RoomStatusService.Sentence),
                guide = s.Guide is { } g ? new { id = g.Id, title = g.Title, facts = new { symptoms = g.Facts.Symptoms, deviceId = g.Facts.DeviceId, alertKind = g.Facts.AlertKind, failedTest = g.Facts.FailedTest } } : null
            };
        }
        object? Recheck(int slot) => may && checks!.Recheck.State(slot) is { } r ? new { stage = r.Stage, text = r.Text, status = r.Status, time = r.Time } : null;
        var r = service.Build(n => (only == null || n == only) && (caller?.CanSlot(n) ?? true));
        return new
        {
            time = r.Time, headline = r.Headline, green = r.Green, amber = r.Amber, red = r.Red,
            rooms = r.Rooms.Select(x => new { slot = x.Slot, name = x.Name, status = x.Status, workaround = x.Workaround, issues = x.Issues.Select(KnownIssueEndpoints.Shown), text = x.Text.Select(RoomStatusService.Sentence), lastChecked = x.LastChecked, checking = x.Checking || checks?.Busy(x.Slot) == true, next = Next(x), recheck = Recheck(x.Slot),
                backupPanels = more?.BackupPanels is { } b ? BackupPanelEndpoints.Brief(b, x.Slot, caller) : null, liveHelp = more?.LiveHelp is { } h ? LiveHelpEndpoints.Brief(h, x.Slot, caller) : null })
        };
    }

    private static object Settings(RoomStatusService service, Processor processor)
    {
        var s = service.Settings;
        return new
        {
            available = service.CanSend, enabled = s.Enabled, time = s.Time, channels = s.Channels, whenAllWell = s.WhenAllWell,
            rooms = processor.Slots.Select(x => new { slot = x.Number, name = s.Names.GetValueOrDefault(x.Number), ownName = service.OwnName(x.Number), program = x.Runtime?.ProgramName })
        };
    }

    public static void Map(WebApplication app, Processor processor, RoomStatusService service, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note, RoomCheckApi? checks = null, Func<NextSteps?>? next = null, Func<OpenVP.Core.RoomHelp.ClientRooms?>? client = null, McpBridge? more = null)
    {
        // The message is about every room, so an account that may only use some slots can't read or change it.
        IResult? Refuse() => processor.Slots.All(s => Principal.Current?.CanSlot(s.Number) ?? true) ? null : Error(403, "The room status message is about every room, and your account may only use some slots.");

        app.MapGet("/api/status/rooms", () => Principal.Current is { RoomsOnly: true } me
            ? client?.Invoke() is { } c ? Results.Ok(c.List(me.CanSlot)) : Error(503, "OpenVP is still starting. Try again in a moment.")
            : Results.Ok(Status(service, Principal.Current, null, checks, next?.Invoke(), more)));

        app.MapGet("/api/status/settings", () => Refuse() ?? Results.Ok(Settings(service, processor)));

        app.MapPut("/api/status/settings", (HttpContext ctx, JsonElement body) =>
        {
            if (Refuse() is { } no) return no;
            if (body.ValueKind != JsonValueKind.Object) return Error(400, "Send a JSON object.");
            try
            {
                var old = service.Settings;
                T Field<T>(string key, T was) => body.TryGetProperty(key, out var v) ? v.Deserialize<T>(AlertJson.Options) ?? was : was;
                var names = new Dictionary<int, string>(old.Names); // only the rooms that are sent change; an empty name goes back to the room's own
                foreach (var (slot, name) in Field("names", new Dictionary<int, string?>())) names[slot] = name ?? "";
                service.Save(old with { Enabled = Field("enabled", old.Enabled), Time = Field("time", old.Time), Channels = Field("channels", old.Channels), WhenAllWell = Field("whenAllWell", old.WhenAllWell), Names = names });
                note(ctx, "settings", "Changed the morning room status", null);
                return Results.Ok(Settings(service, processor));
            }
            catch (JsonException) { return Error(400, "One of the settings has the wrong type."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(service.CanSend ? 500 : 409, e.Message); }
        });

        // What the message would say now.
        app.MapGet("/api/status/preview", (string? format) =>
        {
            if (Refuse() is { } no) return no;
            var r = service.Build();
            return format == "html" ? Results.Content(service.Html(r), "text/html; charset=utf-8") : Results.Ok(new { title = RoomStatusService.Title(r), text = service.Text(r) });
        });

        app.MapPost("/api/status/send", async (HttpContext ctx, JsonElement body) =>
        {
            if (Refuse() is { } no) return no;
            if (!service.CanSend) return Error(409, "Alerts are switched off on this server.");
            try
            {
                var channels = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("channels", out var c) ? c.Deserialize<string[]>() : null;
                return Results.Json(await service.SendAsync(channels, test: true, who: who(ctx)), AlertJson.Options);
            }
            catch (JsonException) { return Error(400, "\"channels\" is a list of channel ids."); }
            catch (InvalidOperationException e) { return Error(400, e.Message); }
        });
    }
}
