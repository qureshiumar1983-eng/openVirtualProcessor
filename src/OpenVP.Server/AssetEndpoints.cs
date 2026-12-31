using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Assets;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Asset records (docs/asset-records.md) for the Room health page and REST; the MCP tool uses the same shapes. Nothing here touches the room.</summary>
internal static class AssetEndpoints
{
    public static object Shape(AssetView a) => new
    {
        id = a.Id, inModel = a.InModel, name = a.Name, fields = a.Fields.ToDictionary(f => f.Key, f => new { value = f.Value.Value, from = f.Value.From, seen = f.Value.Seen, at = f.Value.At }),
        connection = a.Connection, warrantyDays = a.WarrantyDays, flags = a.Flags.Select(f => new { kind = f.Kind, title = f.Title, text = f.Text })
    };

    public static object Shape(AssetChange c) => new
    {
        asset = c.Asset, name = c.Name, field = c.Field, label = c.Field is AssetChange.Added or AssetChange.Removed ? c.Field : AssetFields.Text(c.Field), from = c.From, to = c.To, time = c.Time, by = c.By, source = c.Source, before = c.Before, on = c.On
    };

    public static object Room(AssetService assets, int n, string name, int history = 100)
    {
        var r = assets.Get(n);
        return new { slot = n, room = name, today = assets.Today, assets = r.Assets.Select(Shape), suggested = r.Suggested, history = assets.History(n, history).Select(Shape), problem = r.Problem };
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, AssetService assets, Func<int, string> nameOf, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }
        static string By() => Principal.Current?.Display ?? "someone";
        IEnumerable<int> Mine() => processor.Slots.Select(s => s.Number).Where(n => (Principal.Current?.CanSlot(n) ?? true) && assets.Has(n));
        IResult Csv(IEnumerable<int> slots, string file) =>
            Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(AssetCsv.Write(slots.Select(n => (nameOf(n), assets.Get(n)))))).ToArray(), "text/csv; charset=utf-8", file);

        // {"serial": "A1", "warrantyEnds": "2028-01-31", "on": "2026-03-04"}; null takes a value away
        IResult Save(int n, string? id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object) return Error(400, "Send a JSON object, such as {\"serial\": \"A1\"}.");
            var values = new Dictionary<string, string?>();
            DateOnly? on = null;
            foreach (var p in body.EnumerateObject())
            {
                if (p.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return Error(400, $"\"{(p.Name.Length > 40 ? p.Name[..40] : p.Name)}\" must be text.");
                if (p.Name == "on") on = CareEndpoints.Date(p.Value.GetString());
                else values[p.Name] = p.Value.GetString();
            }
            var a = assets.Save(n, id, values, By(), AssetChange.FromConsole, on);
            note(ctx, "asset.save", $"{(id == null ? "Added" : "Changed")} the record of {a.Name} in slot {n}", n);
            return Results.Ok(Shape(a));
        });

        app.MapGet("/api/health/assets", () => Results.Ok(new
        {
            rooms = processor.Slots.Where(s => (Principal.Current?.CanSlot(s.Number) ?? true) && (s.Runtime != null || assets.Has(s.Number))).Select(s => Room(assets, s.Number, nameOf(s.Number))).ToList()
        }));
        app.MapGet("/api/health/assets/export", () => Csv(Mine().ToList(), "openvp-assets.csv"));
        slotApi.MapGet("/assets", (int n) => Results.Ok(Room(assets, n, nameOf(n), AssetService.MaxChanges)));
        slotApi.MapGet("/assets/export", (int n) => Csv([n], $"openvp-slot{n:00}-assets.csv"));
        slotApi.MapPost("/assets", (int n, HttpContext ctx, JsonElement body) => Save(n, null, ctx, body));
        slotApi.MapPut("/assets/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Save(n, id, ctx, body));
        slotApi.MapDelete("/assets/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            if (assets.Delete(n, id, By(), AssetChange.FromConsole) is not { } name) return Error(404, "Nothing is written down about such a device.");
            note(ctx, "asset.delete", $"Deleted the record of {name} in slot {n}", n);
            return Results.Ok(new { deleted = id });
        }));
        // {"csv": "name,serial\nProjector,A1", "apply": false}: without apply it only says what would change.
        slotApi.MapPost("/assets/import", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("csv", out var csv) || csv.ValueKind != JsonValueKind.String) return Error(400, "Send {\"csv\": \"...\", \"apply\": true}.");
            var r = assets.Import(n, csv.GetString()!, By(), body.TryGetProperty("apply", out var a) && a.ValueKind == JsonValueKind.True);
            var changed = r.Rows.Count(x => x.Action != "same");
            if (r.Applied && changed > 0) note(ctx, "asset.import", $"Took over {changed} asset {(changed == 1 ? "record" : "records")} from a CSV file in slot {n}", n);
            return Results.Ok(new
            {
                applied = r.Applied, errors = r.Errors, ignored = r.Ignored, otherSlots = r.OtherSlots,
                rows = r.Rows.Select(x => new { line = x.Line, name = x.Name, action = x.Action, changes = x.Changes.Select(c => new { field = c.Field, label = AssetFields.Text(c.Field), from = c.From, to = c.To }) })
            });
        }));
    }
}
