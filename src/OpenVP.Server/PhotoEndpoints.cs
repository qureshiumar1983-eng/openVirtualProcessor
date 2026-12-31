using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Photos;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// Photos for playbook steps and room guides (docs/photos.md): <c>/api/photos</c> for every room, <c>/api/slots/{n}/photos</c> for one. What strangers with a QR code may see
/// goes through <see cref="RoomHelpEndpoints"/> instead.
/// </summary>
internal static class PhotoEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    /// <summary>The picture itself: always as the type OpenVP found in it, and never as a page.</summary>
    public static IResult Image(HttpContext ctx, byte[] data, string type)
    {
        var h = ctx.Response.Headers;
        h.XContentTypeOptions = "nosniff";
        h.ContentSecurityPolicy = "default-src 'none'; sandbox";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h.CacheControl = "no-store";
        return Results.Bytes(data, type);
    }

    /// <summary>The picture that was sent, or null when it is too large.</summary>
    internal static async Task<byte[]?> Body(HttpContext ctx)
    {
        if (ctx.Request.ContentLength > PhotoCleaner.MaxBytes) return null;
        using var body = new MemoryStream();
        var buffer = new byte[64 * 1024];
        for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0;)
        {
            body.Write(buffer, 0, n);
            if (body.Length > PhotoCleaner.MaxBytes) return null;
        }
        return body.ToArray();
    }

    public static object Dto(PhotoLibrary photos, int? slot)
    {
        var uses = photos.Uses(slot, n => Principal.Current?.CanSlot(n) ?? true);
        var store = photos.For(slot);
        return new
        {
            slot, photos = store.List().Select(p => new { p.Id, p.Caption, p.Type, p.Width, p.Height, p.Bytes, p.Version, p.At, p.By, usedBy = uses[p.Id].ToList() }).ToList(),
            // What a step or a guide asks for and nobody has taken yet.
            missing = uses.Where(u => store.Get(u.Key) == null && photos.Shared.Get(u.Key) == null).Select(u => new { id = u.Key, usedBy = u.ToList() }).OrderBy(u => u.id, StringComparer.Ordinal).ToList(),
            problems = store.Problems, maxPhotos = PhotoStore.MaxPhotos, maxBytes = PhotoCleaner.MaxBytes, maxTotalBytes = PhotoStore.MaxTotalBytes
        };
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, PhotoLibrary photos, Func<QrPageWords?> qrPage, Action<HttpContext, string, string, int?> note)
    {
        static string Where(int? slot) => slot is { } n ? $"of slot {n}" : "for every room";

        static IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (PhotoExistsException e) { return Error(409, e.Message); }
            catch (PhotoException e) { return Error(400, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"This couldn't be saved: {e.Message}"); }
        }

        // What strangers see behind a QR code is only changed by a person.
        IResult? Refused(int? slot, string id) => qrPage()?.WhyNotPhoto(slot, id, Principal.Current) is { } no ? Error(403, no) : null;

        async Task<IResult> Save(HttpContext ctx, int? slot, string id, string? isNew)
        {
            if (Refused(slot, id) is { } refused) return refused;
            if (await Body(ctx) is not { } data) return Error(413, $"The picture is too large ({PhotoCleaner.MaxBytes / 1024 / 1024} MB at most).");
            return Try(() =>
            {
                var had = photos.For(slot).Get(id) != null;
                var p = photos.For(slot).Save(id, data, Principal.Current?.Display ?? "", mustBeNew: isNew is "1" or "true");
                note(ctx, "photo.save", $"{(had ? "Replaced" : "Added")} the photo “{id}” {Where(slot)}", slot);
                return Results.Ok(p);
            });
        }

        IResult Caption(HttpContext ctx, int? slot, string id, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("caption", out var c) || c.ValueKind != JsonValueKind.String) return Error(400, "Send {\"caption\": \"…\"}.");
            if (Refused(slot, id) is { } refused) return refused;
            if (photos.For(slot).SetCaption(id, c.GetString()!) is not { } p) return None();
            note(ctx, "photo.save", $"Changed the caption of the photo “{id}” {Where(slot)}", slot);
            return Results.Ok(p);
        });

        IResult Delete(HttpContext ctx, int? slot, string id, string? used) => Try(() =>
        {
            if (photos.For(slot).Get(id) == null) return None();
            if (Refused(slot, id) is { } refused) return refused; // the photo for every room would take its place
            var by = photos.Uses(slot, n => Principal.Current?.CanSlot(n) ?? true)[id].ToList();
            if (by.Count > 0 && used is not ("1" or "true")) return Results.Json(new { error = "This photo is still used. " + string.Join("; ", by.Take(5)) + ".", usedBy = by }, statusCode: 409);
            if (!photos.For(slot).Delete(id)) return None();
            note(ctx, "photo.delete", $"Deleted the photo “{id}” {Where(slot)}", slot);
            return Results.Ok(new { deleted = id });
        });

        static IResult None() => Error(404, "There's no such photo.");
        IResult Show(HttpContext ctx, (Photo Photo, byte[] Data)? p) => p is { } x ? Image(ctx, x.Data, x.Photo.Type) : None();

        app.MapGet("/api/photos", () => Results.Ok(Dto(photos, null)));
        app.MapGet("/api/photos/{id}/image", (HttpContext ctx, string id) => Show(ctx, photos.Shared.Read(id)));
        app.MapPut("/api/photos/{id}", (HttpContext ctx, string id, string? isNew) => Save(ctx, null, id, isNew));
        app.MapPut("/api/photos/{id}/caption", (HttpContext ctx, string id, JsonElement body) => Caption(ctx, null, id, body));
        app.MapDelete("/api/photos/{id}", (HttpContext ctx, string id, string? used) => Delete(ctx, null, id, used));

        slotApi.MapGet("/photos", (int n) => Results.Ok(Dto(photos, n)));
        // What this room shows for the id: its own photo, else the one for every room.
        slotApi.MapGet("/photos/{id}", (int n, string id) => photos.Find(n, id) is { } p ? Results.Ok(p) : None());
        slotApi.MapGet("/photos/{id}/image", (HttpContext ctx, int n, string id) => Show(ctx, photos.Read(n, id)));
        slotApi.MapPut("/photos/{id}", (HttpContext ctx, int n, string id, string? isNew) => Save(ctx, n, id, isNew));
        slotApi.MapPut("/photos/{id}/caption", (HttpContext ctx, int n, string id, JsonElement body) => Caption(ctx, n, id, body));
        slotApi.MapDelete("/photos/{id}", (HttpContext ctx, int n, string id, string? used) => Delete(ctx, n, id, used));
    }
}
