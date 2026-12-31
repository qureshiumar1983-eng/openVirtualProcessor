using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenVP.Core;
using OpenVP.Core.Hub;
using OpenVP.Core.Security;

namespace OpenVP.Hub;

/// <summary>The hub's parts, for the MCP endpoint and for tests.</summary>
public sealed record HubServices(HubStore Store, HubSessions Sessions, HubRouter Router, HubOAuth OAuth, AuditLog Audit, string AdminKey, FleetStore Fleet, SharedFixStore? Fixes = null);

/// <summary>Who is calling <c>/mcp</c>, set for the length of the request.</summary>
public static class HubCaller
{
    private static readonly AsyncLocal<(HubPerson Person, string Ip)?> Value = new();
    public static (HubPerson Person, string Ip)? Current { get => Value.Value; internal set => Value.Value = value; }
}

/// <summary>Builds the hub's web server: the sites' link, sign-in, and the admin page and its API. The MCP endpoint itself is added by the caller, behind the sign-in here.</summary>
public static class HubServer
{
    /// <param name="siteTools">OpenVP's MCP tools as MCP JSON.</param>
    /// <param name="services">Registers what <paramref name="map"/> needs.</param>
    /// <param name="map">Maps <c>/mcp</c>. Requests only reach it with <see cref="HubCaller.Current"/> set.</param>
    public static WebApplication Create(string[] args, IEnumerable<System.Text.Json.Nodes.JsonObject> siteTools, Action<IServiceCollection>? services = null, Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = HubLink.MaxFrameBytes);
        if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]) || !args.Any(a => a.TrimStart('-').StartsWith("urls", StringComparison.OrdinalIgnoreCase)) && Environment.GetEnvironmentVariable("ASPNETCORE_URLS") == null)
            builder.WebHost.UseUrls("http://127.0.0.1:8090");   // appsettings.json next to this program is OpenVP's own, not the hub's
        var cfg = builder.Configuration.GetSection("Hub");
        var dir = Path.GetFullPath(cfg["DataDirectory"] ?? "hub-data");
        Directory.CreateDirectory(dir);
        var publicUrl = string.IsNullOrWhiteSpace(cfg["PublicUrl"]) ? null : HubLink.CheckUrl(cfg["PublicUrl"]);
        var trustProxy = cfg.GetValue("TrustProxy", false);

        var adminKey = AdminKey(cfg["AdminKey"], dir);
        var audit = new AuditLog(dir);
        var store = new HubStore(dir);
        var fleet = new FleetStore(dir, store);
        var fixes = new SharedFixStore(dir, store);   // docs/fix-memory.md
        var sessions = new HubSessions(store, (a, t) => audit.Add(a, t), fleet, fixes);
        var oauth = new HubOAuth(dir, store, (cfg["OAuthRedirectHosts"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var router = new HubRouter(store, sessions, audit, siteTools, TimeSpan.FromSeconds(Math.Clamp(cfg.GetValue("CallTimeoutSeconds", 300), 5, 3600)), fleet);
        var throttle = new AuthThrottle(perAddress: 10, global: 100);

        builder.Services.AddSingleton(new HubServices(store, sessions, router, oauth, audit, adminKey, fleet, fixes));
        services?.Invoke(builder.Services);
        var app = builder.Build();

        string Ip(HttpContext c)
        {
            if (trustProxy && c.Request.Headers["X-Forwarded-For"].ToString().Split(',', StringSplitOptions.TrimEntries).LastOrDefault() is { } f && IPAddress.TryParse(f, out var fip)) return fip.ToString();
            var ip = c.Connection.RemoteIpAddress;
            return (ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip)?.ToString() ?? "?";
        }
        string Base(HttpContext c) => publicUrl ?? $"{c.Request.Scheme}://{c.Request.Host}";
        static string? Bearer(HttpContext c) => c.Request.Headers.Authorization.ToString() is var a && a.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? a[7..].Trim() : null;
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static bool TooMany(AuthThrottle t, string ip, out IResult answer) { var l = t.LockedFor(ip); answer = Error(429, $"Too many wrong tries. Wait {(int)(l?.TotalMinutes ?? 0) + 1} minutes."); return l != null; }

        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff"; h["X-Frame-Options"] = "DENY"; h["Referrer-Policy"] = "no-referrer"; h.CacheControl = "no-store";

            if (ctx.Request.Path.StartsWithSegments("/mcp"))
            {
                // A page on some other site must not drive the hub from a browser.
                var origin = ctx.Request.Headers.Origin.ToString();
                if (origin.Length > 0 && (!Uri.TryCreate(origin, UriKind.Absolute, out var o) || o.Authority != new Uri(Base(ctx)).Authority)) { ctx.Response.StatusCode = 403; return; }
                var token = Bearer(ctx); var ip = Ip(ctx);
                var who = store.PersonForToken(token) ?? oauth.PersonFor(token);
                if (who == null)
                {
                    // Wrong tokens aren't counted here: they are 256 random bits, and an expired OAuth token is an everyday thing.
                    h.WWWAuthenticate = $"Bearer resource_metadata=\"{Base(ctx)}/.well-known/oauth-protected-resource/mcp\"" + (token != null ? ", error=\"invalid_token\"" : "");
                    await Error(401, "Sign in with your OpenVP Hub token.").ExecuteAsync(ctx);
                    return;
                }
                HubCaller.Current = (who, ip);
            }
            await next(ctx);
        });
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

        app.MapGet("/healthz", () => Results.Text("ok"));

        // ------------------------------------------------------------------ sites

        app.MapPost("/site/enroll", (HttpContext ctx, EnrollBody b) =>
        {
            var ip = Ip(ctx);
            if (TooMany(throttle, "enroll " + ip, out var no)) return no;
            if (store.Enroll(b.Code, b.Instance, b.Version) is not { } done)
            {
                throttle.Failed("enroll " + ip);
                audit.Add("site.enroll.failed", "A wrong or expired code was used", null, ip);
                return Error(403, "That code is wrong, was already used, or has expired. Make a new one on the hub.");
            }
            throttle.Succeeded("enroll " + ip);
            sessions.Drop(done.Site.Id, "The site was enrolled again.");
            audit.Add("site.enroll", $"{done.Site.Name} was enrolled", null, ip);
            return Results.Json(new { siteId = done.Site.Id, name = done.Site.Name, key = done.Key });
        });

        app.MapGet("/site/link", async (HttpContext ctx) =>
        {
            if (store.SiteForKey(Bearer(ctx)) is not { } site) { await Error(401, "Unknown site key.").ExecuteAsync(ctx); return; }
            if (!ctx.WebSockets.IsWebSocketRequest) { await Error(400, "This address is for a site's WebSocket.").ExecuteAsync(ctx); return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var end = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, app.Lifetime.ApplicationStopping);
            await sessions.RunAsync(site, ws, end.Token);
        });

        app.Lifetime.ApplicationStopping.Register(router.Runs.Dispose);

        MapOAuth(app, store, oauth, audit, throttle, Base, Ip);
        MapAdmin(app, store, sessions, router, fleet, fixes, oauth, audit, throttle, adminKey, Bearer, Ip);
        map?.Invoke(app);
        return app;
    }

    private sealed record EnrollBody(string? Code, string? Instance, string? Version);

    private static string AdminKey(string? configured, string dir)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
        var file = Path.Combine(dir, "admin-key.txt");
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } k) return k;
        k = HubLink.NewSecret("ova_");
        File.WriteAllText(file, k + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Console.WriteLine($"Hub admin key (saved in {file}): {k}");
        return k;
    }

    // ------------------------------------------------------------------ sign-in for MCP clients (OAuth 2.1)

    private static void MapOAuth(WebApplication app, HubStore store, HubOAuth oauth, AuditLog audit, AuthThrottle throttle, Func<HttpContext, string> baseUrl, Func<HttpContext, string> ip)
    {
        IResult Resource(HttpContext c) => Results.Json(new { resource = baseUrl(c) + "/mcp", authorization_servers = new[] { baseUrl(c) }, bearer_methods_supported = new[] { "header" }, resource_name = "OpenVP Hub" });
        app.MapGet("/.well-known/oauth-protected-resource", Resource);
        app.MapGet("/.well-known/oauth-protected-resource/mcp", Resource);
        app.MapGet("/.well-known/oauth-authorization-server", (HttpContext c) => Results.Json(new
        {
            issuer = baseUrl(c), authorization_endpoint = baseUrl(c) + "/oauth/authorize", token_endpoint = baseUrl(c) + "/oauth/token", registration_endpoint = baseUrl(c) + "/oauth/register",
            response_types_supported = new[] { "code" }, grant_types_supported = new[] { "authorization_code", "refresh_token" },
            token_endpoint_auth_methods_supported = new[] { "none" }, code_challenge_methods_supported = new[] { "S256" }
        }));

        static IResult Bad(string error, string why) => Results.Json(new { error, error_description = why }, statusCode: 400);

        app.MapPost("/oauth/register", (JsonElement b) =>
        {
            var uris = b.ValueKind == JsonValueKind.Object && b.TryGetProperty("redirect_uris", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "").ToList() : [];
            try
            {
                var c = oauth.Register(Str(b, "client_name"), uris);
                return Results.Json(new { client_id = c.Id, client_id_issued_at = c.Created.ToUnixTimeSeconds(), client_name = c.Name, redirect_uris = c.Redirects, grant_types = new[] { "authorization_code", "refresh_token" }, response_types = new[] { "code" }, token_endpoint_auth_method = "none" }, statusCode: 201);
            }
            catch (ArgumentException e) { return Bad("invalid_redirect_uri", e.Message); }
        });

        // Checks the request the same way for the page and for its form, which sends the same values back.
        (HubOAuth.Client? Client, string? Problem) Check(HttpContext c, Func<string, string?> v)
        {
            var client = oauth.Check(v("client_id"), v("redirect_uri"));
            if (client == null) return (null, "This sign-in request is from a program the hub doesn't know, or would send you to an address it didn't register. Remove the connector and add it again.");
            if (v("response_type") != "code" || v("code_challenge_method") != "S256" || !HubOAuth.ChallengeOk(v("code_challenge"))) return (client, "This program asked to sign in in a way the hub doesn't support (it needs a code with PKCE S256).");
            if (v("resource") is { Length: > 0 } res && res.TrimEnd('/') is var t && t != baseUrl(c) + "/mcp" && t != baseUrl(c)) return (client, $"This sign-in is for {res}, not for this hub ({baseUrl(c)}/mcp). Check Hub:PublicUrl.");
            return (client, null);
        }

        app.MapGet("/oauth/authorize", (HttpContext c) =>
        {
            string? V(string k) => c.Request.Query[k].FirstOrDefault();
            var (client, problem) = Check(c, V);
            return problem != null ? Page("Can't sign in", $"<p>{HtmlEncoder.Default.Encode(problem)}</p>", 400) : SignIn(client!, V, null);
        });

        app.MapPost("/oauth/authorize", async (HttpContext c) =>
        {
            if (!c.Request.HasFormContentType) return Page("Can't sign in", "<p>Open this page from your MCP client.</p>", 400);
            var f = await c.Request.ReadFormAsync();
            string? V(string k) => f[k].FirstOrDefault();
            var (client, problem) = Check(c, V);
            if (problem != null) return Page("Can't sign in", $"<p>{HtmlEncoder.Default.Encode(problem)}</p>", 400);
            var addr = "signin " + ip(c);
            if (throttle.LockedFor(addr) is { } left) return SignIn(client!, V, $"Too many wrong tries. Wait {(int)left.TotalMinutes + 1} minutes.", 429);
            if (store.PersonForToken(V("token")?.Trim()) is not { } who)
            {
                throttle.Failed(addr);
                audit.Add("login.failed", "A wrong hub token was entered on the sign-in page", null, ip(c));
                return SignIn(client!, V, "That isn't a hub token that works. Ask the hub's admin for a new one.", 403);
            }
            throttle.Succeeded(addr);
            audit.Add("login", $"Signed in with “{client!.Name}”", who.Name, ip(c));
            var to = V("redirect_uri")!;
            var q = $"code={Uri.EscapeDataString(oauth.NewCode(client, to, V("code_challenge")!, who))}" + (V("state") is { } s ? "&state=" + Uri.EscapeDataString(s) : "");
            return Results.Redirect(to + (to.Contains('?') ? "&" : "?") + q);
        }).DisableAntiforgery();   // the form is worthless to an attacker's page without the person's token, which is typed every time

        app.MapPost("/oauth/token", async (HttpContext c) =>
        {
            if (!c.Request.HasFormContentType) return Bad("invalid_request", "Send a form.");
            var f = await c.Request.ReadFormAsync();
            string? V(string k) => f[k].FirstOrDefault();
            HubOAuth.Tokens? t;
            switch (V("grant_type"))
            {
                case "authorization_code": t = oauth.Redeem(V("code"), V("client_id"), V("redirect_uri"), V("code_verifier")); break;
                case "refresh_token": t = oauth.Refresh(V("refresh_token"), V("client_id")); break;
                default: return Bad("unsupported_grant_type", "Use authorization_code or refresh_token.");
            }
            return t == null ? Bad("invalid_grant", "The code or refresh token is wrong, used or expired. Sign in again.")
                : Results.Json(new { access_token = t.AccessToken, token_type = "Bearer", expires_in = t.ExpiresIn, refresh_token = t.RefreshToken });
        }).DisableAntiforgery();
    }

    private static IResult SignIn(HubOAuth.Client client, Func<string, string?> v, string? problem, int status = 200)
    {
        var e = HtmlEncoder.Default;
        var host = new Uri(v("redirect_uri")!) is { IsLoopback: true } ? "a program on this computer" : new Uri(v("redirect_uri")!).Host;
        var hidden = string.Concat(new[] { "client_id", "redirect_uri", "response_type", "code_challenge", "code_challenge_method", "state", "resource" }.Where(k => v(k) != null).Select(k => $"<input type=\"hidden\" name=\"{k}\" value=\"{e.Encode(v(k)!)}\">"));
        return Page("Sign in to OpenVP Hub", $"""
            <p><b>{e.Encode(client.Name)}</b> wants to use your OpenVP sites as you. You'll be sent back to <b>{e.Encode(host)}</b>.</p>
            {(problem != null ? $"<p class=\"err\" role=\"alert\">{e.Encode(problem)}</p>" : "")}
            <form method="post" action="authorize" autocomplete="off">{hidden}
              <label>Your hub token<input name="token" type="password" required autofocus placeholder="ovh_…"></label>
              <button>Allow</button>
            </form>
            <p class="dim">The hub's admin gives you the token. If you didn't start this, close the page.</p>
            """, status);
    }

    private static IResult Page(string title, string body, int status = 200) => Results.Content($$"""
        <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{{title}}</title>
        <style>:root{color-scheme:light dark}body{font:15px/1.5 system-ui,sans-serif;max-width:26rem;margin:12vh auto;padding:0 1rem}h1{font-size:1.25rem}label{display:block}
        input{display:block;width:100%;box-sizing:border-box;font:inherit;padding:.5rem;margin:.3rem 0 .8rem}button{font:inherit;padding:.5rem 1.2rem}.err{color:#d33}.dim{opacity:.7;font-size:.9em}</style></head>
        <body><h1>{{title}}</h1>{{body}}</body></html>
        """, "text/html; charset=utf-8", statusCode: status);

    // ------------------------------------------------------------------ admin page and API

    private static string? Str(JsonElement b, string k) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A list of strings: (given at all, the list or null for "all").</summary>
    private static (bool Given, List<string>? List) Strings(JsonElement b, string k)
    {
        if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(k, out var v)) return (false, null);
        if (v.ValueKind == JsonValueKind.Null) return (true, null);
        if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)) throw new ArgumentException($"{k} is a list of ids, or null for all.");
        return (true, v.EnumerateArray().Select(x => x.GetString()!).ToList());
    }

    private static void MapAdmin(WebApplication app, HubStore store, HubSessions sessions, HubRouter router, FleetStore fleet, SharedFixStore fixes, HubOAuth oauth, AuditLog audit, AuthThrottle throttle, string adminKey, Func<HttpContext, string?> bearer, Func<HttpContext, string> ip)
    {
        using (var r = new StreamReader(typeof(HubServer).Assembly.GetManifestResourceStream("hub.html")!))
        {
            var html = r.ReadToEnd();
            app.MapGet("/", (HttpContext c) =>
            {
                c.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
                return Results.Content(html, "text/html; charset=utf-8");
            });
        }

        var keyHash = HubLink.Hash(adminKey);
        // The key is only taken from the Authorization header, never a cookie, so another site's page can't use a signed-in browser.
        var api = app.MapGroup("/admin/api").AddEndpointFilter(async (c, next) =>
        {
            var addr = "admin " + ip(c.HttpContext);
            if (throttle.LockedFor(addr) is { } left) return Results.Json(new { error = $"Too many wrong tries. Wait {(int)left.TotalMinutes + 1} minutes." }, statusCode: 429);
            var given = bearer(c.HttpContext);
            if (given == null) return Results.Json(new { error = "Enter the admin key." }, statusCode: 401);
            if (!HubLink.SameHash(keyHash, HubLink.Hash(given)))
            {
                throttle.Failed(addr);
                audit.Add("login.failed", "A wrong admin key was used", null, ip(c.HttpContext));
                return Results.Json(new { error = "That isn't the admin key." }, statusCode: 401);
            }
            throttle.Succeeded(addr);
            try { return await next(c); }
            catch (ArgumentException e) { return Results.Json(new { error = e.Message }, statusCode: 400); }
        });
        static IResult Gone(string what) => Results.Json(new { error = $"There's no such {what}." }, statusCode: 404);
        void Log(HttpContext c, string action, string text) => audit.Add(action, text, "admin", ip(c));

        object SiteDto(HubSite s)
        {
            var on = sessions.Online(s.Id);
            return new { id = s.Id, name = s.Name, online = on != null, since = on?.Since, lastSeen = s.LastSeen, version = s.Version, scope = on?.Scope, slots = on?.Slots, programs = on?.Programs, enrolled = s.KeyHash != null, codeExpires = s.CodeHash != null ? s.CodeExpires : null };
        }
        static object PersonDto(HubPerson p) => new { id = p.Id, name = p.Name, scope = p.Scope, sites = p.Sites, created = p.Created };

        api.MapGet("/sites", () => store.Sites().Select(SiteDto));
        api.MapPost("/sites", (HttpContext c, JsonElement b) => { var (s, code) = store.AddSite(Str(b, "name")); Log(c, "site.add", $"Added the site {s.Name}"); return Results.Json(new { site = SiteDto(s), code }); });
        api.MapPost("/sites/{id}/code", (HttpContext c, string id) => { if (store.NewCode(id) is not { } r) return Gone("site"); Log(c, "site.code", $"Made a new code for {r.Site.Name}"); return Results.Json(new { site = SiteDto(r.Site), code = r.Code }); });
        api.MapPut("/sites/{id}", (HttpContext c, string id, JsonElement b) => { if (store.RenameSite(id, Str(b, "name")) is not { } s) return Gone("site"); Log(c, "site.rename", $"Renamed {id} to {s.Name}"); return Results.Json(SiteDto(s)); });
        api.MapDelete("/sites/{id}", (HttpContext c, string id) => { if (store.RemoveSite(id) is not { } s) return Gone("site"); sessions.Drop(id, "The site was removed from the hub."); fleet.Forget(id); fixes.Forget(id); Log(c, "site.remove", $"Removed the site {s.Name}"); return Results.NoContent(); });

        api.MapGet("/people", () => store.People().Select(PersonDto));
        api.MapPost("/people", (HttpContext c, JsonElement b) => { var (p, token) = store.AddPerson(Str(b, "name"), Str(b, "scope"), Strings(b, "sites").List); Log(c, "person.add", $"Added {p.Name} ({p.Scope})"); return Results.Json(new { person = PersonDto(p), token }); });
        api.MapPut("/people/{id}", (HttpContext c, string id, JsonElement b) =>
        {
            var (given, list) = Strings(b, "sites");
            if (store.UpdatePerson(id, Str(b, "name"), Str(b, "scope"), given, list) is not { } p) return Gone("person");
            Log(c, "person.edit", $"Changed {p.Name}: {p.Scope}, {(p.Sites == null ? "all sites" : p.Sites.Count + " sites")}");
            return Results.Json(PersonDto(p));
        });
        api.MapPost("/people/{id}/token", (HttpContext c, string id) => { if (store.NewToken(id) is not { } r) return Gone("person"); oauth.SignOut(id); Log(c, "person.token", $"Made a new token for {r.Person.Name}"); return Results.Json(new { person = PersonDto(r.Person), token = r.Token }); });
        api.MapDelete("/people/{id}", (HttpContext c, string id) => { if (store.RemovePerson(id) is not { } p) return Gone("person"); oauth.SignOut(id); Log(c, "person.remove", $"Removed {p.Name}"); return Results.NoContent(); });

        api.MapGet("/fleet", (string? search, string? status, string? only, int? limit) => Results.Json(router.Fleet(null, new FleetQuery(search, status, only, limit ?? 200)), HubLink.Json));
        // The service desk of all sites (docs/service-desk.md). A site lets the hub write there only with programmer access and on slots marked for testing over MCP.
        api.MapGet("/desk", async (int? limit, CancellationToken ct) => Results.Json(await router.Desk.ListAsync(FleetRuns.Admin, true, limit ?? 200, ct), HubLink.Json));
        async Task<IResult> AtSite(HttpContext c, string site, HubPerson who, string tool, object args, int slot, string? log)
        {
            if (store.Site(site) is not { } s) return Gone("site");
            var (json, error) = await router.Desk.CallAsync(s, who, tool, args, c.RequestAborted);
            if (log != null) audit.Add("hub.call", $"{log} at {s.Name}", who.Name, ip(c), slot, error == null ? "ok" : "refused or failed at the site");
            return json is { } j ? Results.Json(j) : Results.Json(new { error = error ?? "No answer." }, statusCode: 502);
        }
        api.MapPost("/desk/{site}/{slot:int}/{id}/{action}", (HttpContext c, string site, int slot, string id, string action, JsonElement b) => action is not ("assign" or "note" or "close") ? Task.FromResult(Gone("action"))
            : AtSite(c, site, FleetRuns.Admin with { Scope = "programmer" }, FleetDesk.Tool, new { action, slot, id, to = Str(b, "to"), text = Str(b, "text"), cause = Str(b, "cause"), fix = Str(b, "fix"), worked = b.ValueKind == JsonValueKind.Object && b.TryGetProperty("worked", out var w) && w.ValueKind == JsonValueKind.False ? false : (bool?)null }, slot, $"{FleetDesk.Tool} {action}"));
        // Talking somebody through a playbook there: only ever the steps for the person in the room.
        api.MapPost("/talk/{site}/{slot:int}", (HttpContext c, string site, int slot, JsonElement b) => AtSite(c, site, FleetRuns.Admin, "start_playbook", new Dictionary<string, object?> { ["slot"] = slot, ["id"] = Str(b, "playbook"), ["as"] = "user", ["symptom"] = Str(b, "symptom"), ["deviceId"] = Str(b, "deviceId"), ["alertKind"] = Str(b, "alertKind"), ["failedTest"] = Str(b, "failedTest") }.Where(x => x.Value != null).ToDictionary(), slot, "start_playbook"));
        api.MapGet("/talk/{site}/{slot:int}/{session}", (HttpContext c, string site, int slot, string session) => AtSite(c, site, FleetRuns.Admin, "get_playbook_session", new { slot, sessionId = session, waitSeconds = 5 }, slot, null));
        api.MapPost("/talk/{site}/{slot:int}/{session}", (HttpContext c, string site, int slot, string session, JsonElement b) =>
            AtSite(c, site, FleetRuns.Admin, "playbook_step", new { slot, sessionId = session, seq = b.ValueKind == JsonValueKind.Object && b.TryGetProperty("seq", out var q) && q.ValueKind == JsonValueKind.Number && q.TryGetInt32(out var n) ? n : -1, action = Str(b, "action"), answer = Str(b, "answer") }, slot, "playbook_step"));
        // One call at many sites (docs/fleet-runs.md), as "Hub admin". The sites decide what that may do there.
        api.MapGet("/fleet/runs", () => Results.Json(router.Runs.List(null), HubLink.Json));
        api.MapPost("/fleet/runs", (HttpContext c, JsonElement b) =>
        {
            int? Whole(string k) => b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new ArgumentException($"{k} must be a whole number.");
            if (Strings(b, "sites").List is { Count: 0 }) throw new ArgumentException("Choose at least one site.");
            return Results.Json(router.Runs.Start(FleetRuns.Admin, ip(c), new FleetRunRequest(Str(b, "what"), Strings(b, "sites").List, Str(b, "check"), Str(b, "suite"), Whole("atOnce"), Whole("timeoutSeconds"))), HubLink.Json, statusCode: 202);
        });
        api.MapGet("/fleet/runs/{id}", (string id, int? limit) => router.Runs.Get(null, id, limit ?? 200) is { } r ? Results.Json(r, HubLink.Json) : Gone("run"));
        api.MapPost("/fleet/runs/{id}/cancel", (HttpContext c, string id) => router.Runs.Cancel(null, id, FleetRuns.Admin.Name, ip(c)) is { } r ? Results.Json(r, HubLink.Json) : Gone("run"));
        api.MapGet("/audit", (int? n) => audit.Query(new AuditFilter { Limit = Math.Clamp(n ?? 200, 1, 1000) }));
    }
}
