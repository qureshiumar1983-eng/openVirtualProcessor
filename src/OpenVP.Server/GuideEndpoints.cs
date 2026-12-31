using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Guides;
using OpenVP.Core.Photos;
using OpenVP.Core.Reports;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>A room's how-to guide (docs/room-guide.md) for the Room model page, REST and MCP (Mcp/OpenVpTools.Guide.cs).</summary>
public sealed class GuideApi(GuideService guides, PhotoLibrary photos, Func<int, string> nameOf)
{
    public GuideService Guides { get; } = guides;

    public object Dto(int n)
    {
        var s = Guides.State(n);
        return new
        {
            slot = n, room = nameOf(n), problem = s.Problem, outdated = s.Outdated,
            guide = s.Guide is not { } g ? null : new
            {
                g.Revision, g.MadeAt, g.MadeBy, g.ProgramName, g.Shown, g.EditedAt, g.EditedBy, g.PictureProblem,
                parts = g.Parts.Select(p => new
                {
                    p.Id, title = p.ShownTitle, ownTitle = p.Title, text = p.ShownText, ownText = p.Text, auto = p.Auto, p.AutoChanged, p.Note, p.Hidden, visible = p.Visible,
                    photo = p.ShownPhoto, photoChoice = p.Photo, picture = photos.Find(n, p.ShownPhoto) is { } x ? new { x.Id, x.Caption, x.Width, x.Height, x.Version } : null
                })
            }
        };
    }

    /// <summary>The changes in <c>{"parts": [{"id": "on", "text": "…"}]}</c>. A property that isn't there stays as it is; null brings back OpenVP's own.</summary>
    public List<GuideEdit> Edits(int n, JsonElement parts)
    {
        var g = Guides.Get(n) ?? throw new KeyNotFoundException("This room has no guide yet.");
        if (parts.ValueKind != JsonValueKind.Array || parts.GetArrayLength() is 0 or > 20) throw new ArgumentException("Send the parts you changed, such as {\"parts\": [{\"id\": \"on\", \"text\": \"…\"}]}.");
        return parts.EnumerateArray().Select(x =>
        {
            if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) throw new ArgumentException("Every part needs its id.");
            var was = g.Parts.FirstOrDefault(p => p.Id == id.GetString()) ?? throw new ArgumentException($"The guide has no such part. It has: {string.Join(", ", g.Parts.Select(p => p.Id))}.");
            string? Text(string key, string? now) => !x.TryGetProperty(key, out var v) ? now : v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"\"{key}\" must be text.");
            var hidden = !x.TryGetProperty("hidden", out var h) ? was.Hidden : h.ValueKind is JsonValueKind.True or JsonValueKind.False ? h.GetBoolean() : throw new ArgumentException("\"hidden\" is true or false.");
            return new GuideEdit(was.Id, Text("title", was.Title), Text("text", was.Text), Text("photo", was.Photo), hidden);
        }).ToList();
    }

    public static string MadeNote(int n, bool again) => $"{(again ? "Made the guide of slot" : "Made a guide for the room in slot")} {n}{(again ? " again" : "")}";
}

internal static class GuideEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, Processor processor, GuideApi api, string? browser, Action<HttpContext, string, string, int?> note)
    {
        var guides = api.Guides;
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static bool Person() => Principal.Current is { Kind: not PrincipalKind.Token, ViaHub: false };

        async Task<IResult> Do(int n, Func<Task> work)
        {
            try { await work(); return Results.Ok(api.Dto(n)); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (GuideConflictException e) { return Error(409, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"The guide couldn't be saved: {e.Message}"); }
        }

        slotApi.MapGet("/guide", (int n) => Results.Ok(api.Dto(n)));

        // Pictures are taken with the caller's own access.
        slotApi.MapPost("/guide", (int n, HttpContext ctx) => Do(n, async () =>
        {
            var again = guides.Get(n) != null;
            var (url, headers) = SuitePictures.Access(ctx);
            await guides.Make(n, Principal.Current?.Display ?? "", Person(), (r, _) => SuitePictures.Take(processor, browser, url, headers, r, uploadedPages: true, forGuests: true), ctx.RequestAborted);
            note(ctx, "guide.make", GuideApi.MadeNote(n, again), n);
        }));

        slotApi.MapPut("/guide", (int n, HttpContext ctx, JsonElement body) => Do(n, () =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("revision", out var r) || r.ValueKind != JsonValueKind.Number || !r.TryGetInt64(out var revision)) throw new ArgumentException("Send the revision of the guide you changed.");
            guides.Edit(n, revision, api.Edits(n, body.TryGetProperty("parts", out var p) ? p : default), Principal.Current?.Display ?? "", Person());
            note(ctx, "guide.edit", $"Changed the guide of slot {n}", n);
            return Task.CompletedTask;
        }));

        slotApi.MapPut("/guide/shown", async (int n, HttpContext ctx, JsonElement body) =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("shown", out var v) || v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Error(400, "Send {\"shown\": true} or false.");
            var shown = v.GetBoolean();
            // It is for strangers, so somebody has to have looked at it.
            if (shown && !Person()) return Error(403, "Only a person can turn this on, not an API token. Look at the guide in the console and do it there.");
            return await Do(n, () =>
            {
                var was = guides.Get(n)?.Shown;
                guides.Show(n, shown);
                if (was != shown) note(ctx, "guide.show", $"The guide of slot {n} is {(shown ? "now" : "no longer")} on the room's help page", n);
                return Task.CompletedTask;
            });
        });

        slotApi.MapDelete("/guide", (int n, HttpContext ctx) => Do(n, () =>
        {
            if (!guides.Delete(n)) throw new KeyNotFoundException("This room has no guide yet.");
            note(ctx, "guide.delete", $"Deleted the guide of slot {n}", n);
            return Task.CompletedTask;
        }));

        slotApi.MapGet("/guide/print", (int n, HttpContext ctx) =>
        {
            if (guides.Print(n) is not { } html) return Error(404, "This room has no guide yet.");
            var h = ctx.Response.Headers;
            h.ContentSecurityPolicy = HtmlReport.Csp + "; frame-ancestors 'none'; sandbox";
            h.XContentTypeOptions = "nosniff";
            h.CacheControl = "no-store";
            return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8);
        });
    }
}
