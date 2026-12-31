using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Commissioning;
using OpenVP.Core.Reports;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>The commissioning gate (docs/commissioning.md) for the Room health page and REST. MCP only reads it (get_room_health).</summary>
internal static class CommissioningEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    /// <summary>Why this caller can't confirm, waive or sign, or null: that is a person's word, so it takes the same proof of a person as the room model does.</summary>
    private static string? WhyNotPerson(HttpContext ctx) => RoomEndpoints.WhyNotConfirm(ctx, Principal.Current) == null ? null
        : "Only a person can confirm, waive or sign off, not an access key, a token or an assistant. Sign in with your own user name, or open this page on the OpenVP computer.";

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, CommissioningService gate, Action<HttpContext, string, string, int?> note)
    {
        // Every change answers with the whole list, so the page never shows half of it.
        IResult Do(int n, Action change)
        {
            try { change(); return Results.Ok(gate.View(n)); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (CommissioningException e) { return Error(409, e.Message); }
            catch (IOException e) { return Error(500, e.Message); }
        }
        static JsonElement Object(JsonElement b) => b.ValueKind == JsonValueKind.Object ? b : throw new ArgumentException("Send a JSON object.");
        static string? Text(JsonElement b, string key) => !b.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null ? null
            : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"\"{key}\" must be text.");
        string TitleOf(int n, string item) => gate.View(n).Items.FirstOrDefault(i => i.Id == item)?.Title ?? item;

        app.MapGet("/api/health/commissioning", () => Results.Ok(new
        {
            rooms = processor.Slots.Where(s => (Principal.Current?.CanSlot(s.Number) ?? true) && (s.Runtime != null || gate.Has(s.Number))).Select(s => gate.View(s.Number)).ToList()
        }));

        slotApi.MapGet("/commissioning", (int n) => gate.View(n));

        slotApi.MapGet("/commissioning/report", (int n, string? signOff, HttpContext ctx) =>
        {
            if (gate.Report(n, signOff) is not { } html) return Error(404, "There's no such sign-off.");
            // A file to save, never a page of this site; the sandbox is for a browser that shows it anyway.
            ctx.Response.Headers.ContentSecurityPolicy = HtmlReport.Csp + "; sandbox";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8", $"openvp-commissioning-slot{n:00}{(string.IsNullOrEmpty(signOff) ? "-so-far" : "-" + signOff)}.html");
        });

        slotApi.MapPost("/commissioning/start", (int n, HttpContext ctx) => Do(n, () =>
        {
            gate.Start(n, Principal.Current?.Display ?? Actors.Unknown);
            note(ctx, "commission.start", $"Started commissioning the room in slot {n}", n);
        }));

        slotApi.MapPost("/commissioning/stop", (int n, HttpContext ctx) => Do(n, () =>
        {
            if (!gate.Stop(n)) throw new CommissioningException("This room isn't being commissioned.");
            note(ctx, "commission.stop", $"Stopped commissioning the room in slot {n} without a sign-off", n);
        }));

        slotApi.MapPut("/commissioning/settings", (int n, HttpContext ctx, JsonElement body) => Do(n, () =>
        {
            int? nights = !Object(body).TryGetProperty("nights", out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new ArgumentException("\"nights\" must be a whole number.");
            List<string>? manual = !body.TryGetProperty("manual", out var m) || m.ValueKind == JsonValueKind.Null ? null
                : m.ValueKind == JsonValueKind.Array && m.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String) ? m.EnumerateArray().Select(x => x.GetString()!).ToList() : throw new ArgumentException("\"manual\" must be a list of texts.");
            gate.Configure(n, nights, manual);
            note(ctx, "commission.settings", $"Changed the commissioning list of slot {n}", n);
        }));

        slotApi.MapPut("/commissioning/items/{item}", (int n, string item, HttpContext ctx, JsonElement body) => WhyNotPerson(ctx) is { } no ? Error(403, no) : Do(n, () =>
        {
            var i = gate.Decide(n, item, Text(Object(body), "decision") ?? "", Text(body, "name") ?? "", Text(body, "note"), Principal.Current!.Display);
            note(ctx, "commission.decide", $"{(i.Decision!.Kind == CommissioningState.Waived ? "Waived" : "Confirmed")} “{i.Title}” for the room in slot {n} as {i.Decision.Name}: {i.Decision.Note}", n);
        }));

        slotApi.MapDelete("/commissioning/items/{item}", (int n, string item, HttpContext ctx) => WhyNotPerson(ctx) is { } no ? Error(403, no) : Do(n, () =>
        {
            var title = TitleOf(n, item);
            if (!gate.Undo(n, item)) throw new KeyNotFoundException("Nobody has confirmed or waived that.");
            note(ctx, "commission.decide", $"Took back what was said about “{title}” for the room in slot {n}", n);
        }));

        slotApi.MapPost("/commissioning/sign", (int n, HttpContext ctx, JsonElement body) => WhyNotPerson(ctx) is { } no ? Error(403, no) : Do(n, () =>
        {
            var s = gate.SignOff(n, Text(Object(body), "name") ?? "", Text(body, "note"), Principal.Current!.Display);
            var waived = s.Items.Count(i => i.State == CommissioningState.Waived);
            note(ctx, "commission.sign", $"{s.Name} signed off the room in slot {n}{(waived > 0 ? $", with {waived} waived" : "")}", n);
        }));
    }
}
