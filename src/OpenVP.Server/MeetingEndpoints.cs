using System.Globalization;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Meetings;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Heads-up before a meeting (docs/meetings.md) for the Room health page and REST; the MCP tool reads the same. Never the calendar's address, and of a meeting only its times.</summary>
internal static class MeetingEndpoints
{
    public const string OnlyAPerson = "Only a person who is an Admin can turn on writing to organizers, not an API token or an assistant. Do it on the Room health page.";
    private static readonly TimeSpan Shown = TimeSpan.FromDays(7);

    /// <summary>The rooms the caller may see that have a calendar, or one room; and which are free in a span of time if one is given.</summary>
    public static object List(MeetingService s, Processor processor, Func<int, string> nameOf, Func<int, bool> visible, int? only = null, DateTimeOffset? start = null, DateTimeOffset? end = null)
    {
        var now = DateTimeOffset.UtcNow;
        object Room(int n)
        {
            var c = s.State(n);
            return new
            {
                slot = n, room = nameOf(n), calendar = c.Source, on = s.Room(n).Enabled, readAt = c.ReadAt, until = c.Until, unread = c.Unread, problem = c.Error != null,
                meetings = c.Meetings.Where(m => m.End > now && m.Start < now + Shown).Take(100).Select(m => new { start = m.Start, end = m.End, allDay = m.AllDay }).ToList(),
                headsUp = s.Now(n) is { } h ? Shape(h, visible) : null
            };
        }
        return new
        {
            minutesBefore = s.Settings.MinutesBefore,
            rooms = processor.Slots.Select(x => x.Number).Where(n => visible(n) && (only is { } o ? n == o : s.State(n).Source != null)).Select(Room).ToList(),
            free = start is { } a && end is { } b ? s.Free(a, b).Where(f => visible(f.Slot)).Select(f => new { slot = f.Slot, room = f.Room }).ToList() : null
        };
    }

    private static object Shape(HeadsUp h, Func<int, bool> visible) => new
    {
        broken = h.Broken, meanwhile = h.Meanwhile, next = h.Next,
        meetings = h.Meetings.Select(m => new { start = m.Start, end = m.End, free = m.Free.Where(f => visible(f.Slot)).Select(f => new { slot = f.Slot, room = f.Room }).ToList() }).ToList()
    };

    /// <summary>A span of time from two texts; null when both are missing. Throws <see cref="ArgumentException"/>.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End)? Span(string? start, string? end)
    {
        if (string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end)) return null;
        static DateTimeOffset At(string? s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t : throw new ArgumentException("Give a start and an end like 2026-03-31T14:00:00-05:00.");
        var (a, b) = (At(start), At(end));
        return b > a && b - a <= TimeSpan.FromDays(7) ? (a, b) : throw new ArgumentException("The end has to be after the start, within a week.");
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, MeetingService meetings, Func<int, string> nameOf, OpenVP.Core.Alerts.AlertsHost? alerts, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }
        static JsonElement? Of(JsonElement b, string key, params JsonValueKind[] kinds)
        {
            if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
            if (!b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            return kinds.Contains(v.ValueKind) ? v : throw new ArgumentException($"\"{key}\" has the wrong type.");
        }
        object Room(int n)
        {
            var (c, r) = (meetings.State(n), meetings.Room(n));
            return new { slot = n, room = nameOf(n), calendar = c.Source, host = meetings.Host(n), enabled = r.Enabled, channels = r.Channels, error = c.Error, readAt = c.ReadAt, until = c.Until, unread = c.Unread };
        }
        object Settings()
        {
            var s = meetings.Settings;
            return new
            {
                available = alerts != null, minutesBefore = s.MinutesBefore, organizers = s.Organizers, mail = s.Mail, rooms = processor.Slots.Select(x => Room(x.Number)).ToList(),
                channels = alerts?.Config.Current.Channels.Select(c => new { id = c.Id, name = c.Name, type = c.Type, enabled = c.Enabled }).ToList()
            };
        }

        app.MapGet("/api/meetings", (string? start, string? end) => Try(() =>
        {
            var at = Span(start, end);
            return Results.Ok(List(meetings, processor, nameOf, n => Principal.Current?.CanSlot(n) ?? true, null, at?.Start, at?.End));
        }));
        app.MapGet("/api/meetings/settings", () => Results.Ok(Settings()));
        app.MapPut("/api/meetings/settings", (HttpContext ctx, JsonElement body) => Try(() =>
        {
            int? minutes = Of(body, "minutesBefore", JsonValueKind.Number) is not { } m ? null : m.TryGetInt32(out var i) ? i : throw new ArgumentException("\"minutesBefore\" must be a whole number.");
            var organizers = Of(body, "organizers", JsonValueKind.True, JsonValueKind.False)?.GetBoolean();
            if (organizers == true && !meetings.Settings.Organizers && !CareEndpoints.MayShow(Principal.Current)) return Error(403, OnlyAPerson);
            var s = meetings.Save(minutes, organizers, Of(body, "mail", JsonValueKind.String)?.GetString());
            note(ctx, "meeting.settings", $"Changed the heads-up before a meeting (writing to organizers is {(s.Organizers ? "on" : "off")})", null);
            return Results.Ok(Settings());
        }));

        // {"enabled": true, "channels": ["..."], "address": "https://..."}
        slotApi.MapPut("/calendar", async (int n, HttpContext ctx, JsonElement body) =>
        {
            string? address = null;
            var done = Try(() =>
            {
                address = Of(body, "address", JsonValueKind.String)?.GetString();
                var channels = Of(body, "channels", JsonValueKind.Array)?.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString()! : throw new ArgumentException("\"channels\" is a list of channel ids.")).ToArray();
                meetings.SaveRoom(n, Of(body, "enabled", JsonValueKind.True, JsonValueKind.False)?.GetBoolean(), channels, address);
                note(ctx, "meeting.settings", $"Changed the calendar settings of slot {n}{(address == null ? "" : address.Trim().Length == 0 ? " and took its calendar away" : " and its calendar's address")}", n);
                return Results.Ok();
            });
            if (done is not Microsoft.AspNetCore.Http.HttpResults.Ok) return done;
            if (!string.IsNullOrWhiteSpace(address)) try { await meetings.RefreshAsync(n); } catch (OperationCanceledException) { }
            return Results.Ok(Room(n));
        });
        // The .ics file itself as the body. It isn't kept, only the times in it.
        slotApi.MapPost("/calendar/file", async (int n, HttpContext ctx) =>
        {
            if (ctx.Request.ContentLength > CalendarReader.MaxBytes) return Error(413, "This calendar is bigger than 5 MB. Publish a shorter span of time.");
            using var all = new MemoryStream();
            var part = new byte[64 * 1024];
            for (int k; (k = await ctx.Request.Body.ReadAsync(part, ctx.RequestAborted)) > 0;) { all.Write(part, 0, k); if (all.Length > CalendarReader.MaxBytes) return Error(413, "This calendar is bigger than 5 MB. Publish a shorter span of time."); }
            return Try(() =>
            {
                meetings.Import(n, all.ToArray());
                note(ctx, "meeting.settings", $"Uploaded a calendar for slot {n}", n);
                return Results.Ok(Room(n));
            });
        });
        slotApi.MapPost("/calendar/refresh", async (int n) => { try { await meetings.RefreshAsync(n); } catch (OperationCanceledException) { } return Results.Ok(Room(n)); });
        slotApi.MapDelete("/calendar", (int n, HttpContext ctx) => Try(() =>
        {
            if (!meetings.Remove(n)) return Error(404, "This room has no calendar.");
            note(ctx, "meeting.settings", $"Took away the calendar of slot {n}", n);
            return Results.Ok(Room(n));
        }));
    }
}
