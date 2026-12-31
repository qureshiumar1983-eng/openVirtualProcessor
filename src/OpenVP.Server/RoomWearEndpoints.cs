using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Ratings;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>History and wear of the rooms (docs/history-and-wear.md) for the Room health page, REST and MCP. The counting is <see cref="RoomWearService"/>.</summary>
internal static class RoomWearEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
    private static double H(double seconds) => Math.Round(seconds / 3600, 2);

    private static object Tally(WearTally t) => new
    {
        onHours = H(t.OnSeconds), knownHours = H(t.KnownSeconds), turnedOn = t.TurnedOn, movements = t.Movements, errors = t.Errors, wentOffline = t.WentOffline, stoppedAnswering = t.StoppedAnswering,
        sources = t.Sources.OrderByDescending(s => s.Value).Select(s => new { name = s.Key, hours = H(s.Value) })
    };

    private static object? Meter(WearMeter? m) => m == null ? null : new
    {
        value = Math.Round(m.Value, 1), counted = Math.Round(m.Counted, 1), set = m.Set, setAt = m.SetAt, setBy = m.SetBy, limit = m.Limit, due = m.Due
    };

    public static object Device(DeviceWear d) => new
    {
        id = d.Id, name = d.Name, kind = d.Kind, inModel = d.InModel, counting = d.Counting, notCounting = d.NotCounting, since = d.Since,
        hours = Meter(d.Hours), movements = Meter(d.Movements), period = Tally(d.Period), total = Tally(d.Total)
    };

    private static object? Ratings(RoomRatingSummary? r, bool daily)
    {
        static string? Label(string? what) => PlaybookSymptoms.All.FirstOrDefault(s => s.Id == what).Label;
        return r == null ? null : new
        {
            up = r.Up, down = r.Down, percent = r.Percent, before = r.Before, trend = r.Trend, text = r.Text, what = r.What.Select(w => new { text = Label(w.Key), count = w.Value }), problem = r.Problem,
            downs = r.Downs.Take(20).Select(d => new { time = d.Time, what = Label(d.What), text = d.Text, report = d.ReportId }),
            days = daily ? r.Days.Select(d => new { date = d.Date, up = d.Up, down = d.Down }) : null
        };
    }

    /// <param name="daily">With a row per day (a day with 0 watched hours is a gap).</param>
    /// <param name="ratings">The thumbs up and down of the same days, or null.</param>
    public static object Shape(RoomWear w, bool daily = true, RoomRatingSummary? ratings = null) => new
    {
        slot = w.Slot, name = w.Name, since = w.Since, from = w.From, to = w.To, watchedHours = Math.Round(w.WatchedHours, 1), gapHours = Math.Round(w.GapHours, 1),
        uptime = w.Uptime is { } u ? new { percent = u.Percent, downHours = Math.Round(u.DownHours, 1), stops = u.Stops, since = u.Since } : null,
        devices = w.Devices.Select(Device), problem = w.Problem, ratings = Ratings(ratings, daily),
        faults = w.Faults.Take(100).Select(f => new { device = f.Device, name = w.Devices.FirstOrDefault(d => d.Id == f.Device)?.Name ?? f.Device, kind = f.Kind, start = f.Start, startSeen = f.StartSeen, end = f.End, endSeen = f.EndSeen, text = f.Text }),
        days = daily ? w.Days.Select(d => new { date = d.Date, watchedHours = H(d.WatchedSeconds), devices = d.Devices.ToDictionary(p => p.Key, p => Tally(p.Value)) }) : null
    };

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, RoomWearService wear, Action<HttpContext, string, string, int?> note, RoomRatingService? ratings = null)
    {
        static IResult? Bad(int? days) => days is < 1 or > 400 ? Error(400, "days must be 1 to 400.") : null;

        app.MapGet("/api/health/wear", (int? days) => Bad(days) ?? Results.Ok(new
        {
            days = days ?? 90,
            rooms = processor.Slots.Select(s => s.Number).Where(n => (Principal.Current?.CanSlot(n) ?? true) && (wear.Has(n) || ratings?.Has(n) == true)).Select(n => Shape(wear.Get(n, days ?? 90), ratings: ratings?.Get(n, days ?? 90)))
        }));

        slotApi.MapGet("/wear", (int n, int? days) => Bad(days) ?? Results.Ok(Shape(wear.Get(n, days ?? 90), ratings: ratings?.Get(n, days ?? 90))));

        slotApi.MapGet("/wear/export", (int n, int? days, string? what) =>
        {
            if (Bad(days) is { } no) return no;
            if (what is not (null or "days" or "devices")) return Error(400, "what is days or devices.");
            var w = wear.Get(n, days ?? 90);
            var text = what == "devices" ? RoomWearCsv.Devices(w) : RoomWearCsv.Days(w);
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(), "text/csv; charset=utf-8", $"openvp-slot{n:00}-{(what == "devices" ? "devices" : "wear")}.csv");
        });

        slotApi.MapPut("/wear/{device}", (int n, string device, JsonElement body, HttpContext ctx) =>
        {
            try
            {
                if (body.ValueKind != JsonValueKind.Object) return Error(400, "Send a JSON object, such as {\"hours\": 0, \"hoursLimit\": 3000}.");
                double? Number(string key) => !body.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ? null
                    : v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : throw new ArgumentException($"\"{key}\" must be a number.");
                var c = new WearChange(Number("hours"), Number("hoursLimit"), Number("movements"), Number("movementsLimit"));
                var r = wear.Set(n, device, c, Principal.Current?.Display ?? "someone");
                var what = new[] { (c.Hours, "hours to"), (c.HoursLimit, "hours limit to"), (c.Movements, "movements to"), (c.MovementsLimit, "movements limit to") }.Where(x => x.Item1 != null)
                    .Select(x => x.Item2.Contains("limit") && x.Item1 == 0 ? x.Item2.Replace(" to", " off") : FormattableString.Invariant($"{x.Item2} {x.Item1}"));
                note(ctx, "wear.set", $"Set for {r.Name} in slot {n}: {string.Join(", ", what)}", n);
                return Results.Ok(Device(r));
            }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        });
    }
}
