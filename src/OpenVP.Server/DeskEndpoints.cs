using System.Text.Json;
using OpenVP.Core.Desk;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Security;
using static OpenVP.Server.FixEndpoints;

namespace OpenVP.Server;

/// <summary>The service desk (docs/service-desk.md) for the page, REST and the MCP tool. Talking somebody through a playbook is an ordinary playbook session as "user".</summary>
public sealed class DeskApi(DeskService service)
{
    public DeskService Service { get; } = service;

    public object List(Func<int, bool> visible, int max = int.MaxValue)
    {
        var all = Service.Queue(visible);
        return new { time = DateTimeOffset.UtcNow, open = all.Count(i => i.Fixed == null), unassigned = all.Count(i => i.Fixed == null && i.Assignee == null), waiting = all.Count(i => i.Fixed != null), total = all.Count, items = all.Take(max).Select(Shape).ToList(), problem = Service.Problem };
    }

    public static object Shape(DeskItem i) => new
    {
        id = i.Id, kind = i.Kind, slot = i.Slot, room = i.Room, title = i.Title, details = i.Details, since = i.Since, rank = i.Rank, @ref = i.Ref, evidence = i.Evidence.Select(e => new { text = e.Text, url = e.Url }), before = i.Before, knownIssue = i.KnownIssue,
        assignee = i.Assignee, notes = i.Notes.Select(n => new { time = n.Time, by = n.By, text = n.Text }), @fixed = i.Fixed == null ? null : new { at = i.Fixed.At, by = i.Fixed.By },
        playbook = i.Playbook is not { } p ? null : new { id = p.Id, title = p.Title, facts = new { symptoms = p.Facts.Symptoms, deviceId = p.Facts.DeviceId, alertKind = p.Facts.AlertKind, failedTest = p.Facts.FailedTest } }
    };

    /// <summary>assign, note or close, for REST and MCP: the answer, and a line for the activity feed without anybody's words. Null when it isn't in the queue.</summary>
    public (object Answer, string Log)? Do(int slot, string id, string action, string by, string? to = null, string? text = null, string? cause = null, string? fix = null, bool? worked = null)
    {
        switch (action)
        {
            case "assign": return Service.Assign(slot, id, to) is { } a ? (Shape(a), $"{(a.Assignee == null ? "Took back who looks after" : $"{a.Assignee} looks after")} something on the service desk in slot {slot} ({id})") : null;
            case "note": return Service.Note(slot, id, text, by) is { } n ? (Shape(n), $"Added a note on the service desk in slot {slot} ({id})") : null;
            case "close":
                if (Service.Close(slot, id, cause, fix, text, worked, by) is not { } c) return null;
                var how = string.IsNullOrWhiteSpace(fix) ? "" : $", with {FixWords.By(fix.Trim())}";
                return (new
                {
                    closed = c.Closed, item = Shape(c.Item), message = worked == false ? "Noted. It stays in the queue." : c.Closed ? "The report is closed." : "Noted. It leaves the queue when the room or the device shows that it is fixed, and comes back if it isn't."
                }, worked == false ? $"Something on the service desk in slot {slot} was tried without success{how} ({id})" : $"Something on the service desk in slot {slot} was called fixed{how} ({id})");
            default: throw new ArgumentException("The action is assign, note or close.");
        }
    }
}

internal static class DeskEndpoints
{
    public static void Map(WebApplication app, RouteGroupBuilder slotApi, DeskApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        app.MapGet("/api/desk", () => api.List(FixApi.Visible));
        slotApi.MapGet("/desk/{id}", (int n, string id) => api.Service.Get(n, id) is { } i ? Results.Ok(DeskApi.Shape(i)) : Error(404, DeskService.NotThere));
        // {"to": "Kim"} · {"text": "..."} · {"cause": "cable", "fix": "cable", "text": "...", "worked": true}
        foreach (var action in new[] { "assign", "note", "close" })
            slotApi.MapPost("/desk/{id}/" + action, (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
            {
                if (api.Do(n, id, action, Principal.Current?.Display ?? who(ctx), Text(body, "to"), Text(body, "text"), Text(body, "cause"), Text(body, "fix"), Switch(body, "worked")) is not { } r) return Error(404, DeskService.NotThere);
                note(ctx, "desk." + action, r.Log, n);
                return Results.Ok(r.Answer);
            }));
    }
}
