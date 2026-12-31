using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// The page behind a room's QR code (docs/room-help.md). <c>/r/{token}...</c> is what a stranger with the code gets: the token is the only credential, the slot comes from
/// it and never from the request, and who else the browser is signed in as doesn't count. <c>/api/slots/{n}/help-page</c> makes, changes and takes back the code.
/// </summary>
internal static class RoomHelpEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonDocumentOptions Shallow = new() { MaxDepth = 8 };

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, RoomHelpService help, TunnelGate gate, Action<HttpContext, string, string, int?> note)
    {
        // "/r/{token}" and what is under it, for a token whose room was opened to the internet.
        gate.RoomHelp = path => path.StartsWithSegments("/r", out var rest) && rest.Value is { Length: > 1 } r && help.Links.Find(r[1..].Split('/', 2)[0]) is { Internet: true };

        RoomHelpVisit Enter(HttpContext ctx, string token)
        {
            ShareEndpoints.Harden(ctx);
            var client = ShareEndpoints.ClientKey(ctx);
            // Whatever cookie or key the browser also sends: here everybody is a stranger.
            Principal.Current = Principal.Anonymous(client);
            var visit = help.Enter(token, client, ctx.Items.ContainsKey(TunnelGate.ItemKey));
            return visit.FromInternet && !visit.Link.Internet ? throw new RoomHelpRefused(404, RoomHelpService.Gone) : visit;
        }

        static IResult Refused(HttpContext ctx, RoomHelpRefused e)
        {
            if (e.Retry is { } wait) ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString();
            return Results.Json(new { error = e.Message }, Json, statusCode: e.Status);
        }

        string File(string name)
        {
            var f = app.Environment.WebRootFileProvider.GetFileInfo(name);
            if (!f.Exists) return "";
            using var r = new StreamReader(f.CreateReadStream());
            return r.ReadToEnd();
        }

        // The page itself is the same for every room; it asks for its room with its own address.
        app.MapGet("/r/{token}", (HttpContext ctx, string token) =>
        {
            var (status, name) = (200, "share/room-help.html");
            try { Enter(ctx, token); }
            catch (RoomHelpRefused e) when (e.Status != 429) { (status, name) = (e.Status, "share/room-help-gone.html"); }
            catch (RoomHelpRefused e) { return Refused(ctx, e); }
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            ctx.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            return Results.Content(File(name).Replace("{{nonce}}", nonce), "text/html; charset=utf-8", statusCode: status);
        });

        app.MapGet("/r/{token}/now", (HttpContext ctx, string token) =>
        {
            try { return Results.Json(help.Page(Enter(ctx, token)), Json); }
            catch (RoomHelpRefused e) { return Refused(ctx, e); }
        });

        // Only a picture that the page shows to this visitor now; the room comes from the token.
        app.MapGet("/r/{token}/photo/{id}", (HttpContext ctx, string token, string id) =>
        {
            try { var p = help.Picture(Enter(ctx, token), id); return PhotoEndpoints.Image(ctx, p.Data, p.Photo.Type); }
            catch (RoomHelpRefused e) { return Refused(ctx, e); }
        });

        app.MapPost("/r/{token}/{section}/{action}", async (HttpContext ctx, string token, string section, string action) =>
        {
            try
            {
                var visit = Enter(ctx, token);
                // Only the page itself: another site can't send this content type without asking first, and is refused by its origin anyway.
                if (ApiAuth.IsCrossOrigin(ctx) || !ctx.Request.HasJsonContentType()) throw new RoomHelpRefused(403, "Open the page with the code in the room.");
                var buffer = new byte[RoomHelpService.MaxBody + 1];
                var n = ctx.Request.ContentLength > RoomHelpService.MaxBody ? buffer.Length : await ctx.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ctx.RequestAborted);
                if (n > RoomHelpService.MaxBody) throw new RoomHelpRefused(413, "That is too long.");
                using var body = Parse(buffer.AsMemory(0, n));
                return Results.Json(help.Do(visit, section, action, body.RootElement), Json);
            }
            catch (RoomHelpRefused e) { return Refused(ctx, e); }
        });

        static JsonDocument Parse(ReadOnlyMemory<byte> json)
        {
            try { return JsonDocument.Parse(json, Shallow); }
            catch (JsonException) { throw RoomHelpRefused.Bad(); }
        }

        // ------------------------------------------------------------------ for whoever looks after the room

        object Dto(int n) => new
        {
            slot = n, room = help.NameOf(n) ?? $"Slot {n}",
            link = help.Links.Get(n) is { } l ? new { path = "/r/" + l.Token, internet = l.Internet, actions = l.Actions, liveHelp = l.LiveHelp, address = l.Address, createdAt = l.CreatedAt, createdBy = l.CreatedBy, lastUsed = help.Links.LastUsed(l) } : null
        };
        static IResult Try(HttpContext ctx, Func<IResult> work)
        {
            ctx.Response.Headers.CacheControl = "no-store";
            try { return work(); }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        }
        static IResult None() => Results.NotFound(new { error = "This room has no help page." });

        slotApi.MapGet("/help-page", (int n, HttpContext ctx) => Try(ctx, () => Results.Ok(Dto(n))));
        // The first code, or a new one in place of the old.
        slotApi.MapPost("/help-page", (int n, HttpContext ctx) => Try(ctx, () =>
        {
            var had = help.Links.Get(n) != null;
            help.Links.Create(n, Principal.Current?.Display ?? "");
            note(ctx, "roomhelp", had ? $"Made a new QR code for the help page of slot {n}; the old one stopped working" : $"Made a QR code for the help page of slot {n}", n);
            return Results.Ok(Dto(n));
        }));
        slotApi.MapPut("/help-page", (int n, HttpContext ctx, JsonElement body) => Try(ctx, () =>
        {
            if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
            bool? Switch(string key) => !body.TryGetProperty(key, out var v) ? null : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException($"{key} is true or false.");
            var address = !body.TryGetProperty("address", out var a) ? null : a.ValueKind == JsonValueKind.String ? a.GetString() : throw new ArgumentException("The address must be text.");
            var (internet, actions, liveHelp) = (Switch("internet"), Switch("actions"), Switch("liveHelp"));
            if (help.Links.Get(n) is not { } was) return None();
            // These open the room to strangers, so a program or an assistant can't decide it.
            if (((internet == true && !was.Internet) || (actions == true && !was.Actions) || (liveHelp == true && !was.LiveHelp)) && Principal.Current is { Kind: PrincipalKind.Token } or { ViaHub: true })
                return Results.Json(new { error = "Only a person can turn this on, not an API token. Open the page and do it there." }, statusCode: StatusCodes.Status403Forbidden);
            if (help.Links.Change(n, internet, actions, address, liveHelp) is not { } now) return None();
            if (now.Internet != was.Internet) note(ctx, "roomhelp", $"The help page of slot {n} {(now.Internet ? "also works" : "no longer works")} from the internet", n);
            if (now.Actions != was.Actions) note(ctx, "roomhelp", $"The help page of slot {n} {(now.Actions ? "may carry out steps approved for users" : "no longer changes anything in the room")}", n);
            if (now.LiveHelp != was.LiveHelp) note(ctx, "roomhelp", $"People at the help page of slot {n} {(now.LiveHelp ? "may let support in for a while" : "can no longer let support in")}", n);
            return Results.Ok(Dto(n));
        }));
        slotApi.MapDelete("/help-page", (int n, HttpContext ctx) => Try(ctx, () =>
        {
            if (!help.Links.Remove(n)) return None();
            note(ctx, "roomhelp", $"Turned off the help page of slot {n}; its QR code stopped working", n);
            return Results.Ok(Dto(n));
        }));
    }
}
