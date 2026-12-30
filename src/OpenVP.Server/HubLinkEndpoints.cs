using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Hub;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// Runs a call that came in from the hub by calling this OpenVP's own <c>/mcp</c>, so the permission checks, slot locks, test slots, activity feed and
/// audit log are the ones every other MCP client gets. Each call has a one-time ticket: a random bearer token that stands for the person with
/// the access this site allows, known only inside this process and gone when the call ends.
/// </summary>
public sealed class HubCalls
{
    private readonly ConcurrentDictionary<string, Principal> _tickets = new();
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false,
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }   // only ever this server's own address; its certificate names the public one
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>This server's own address, once it listens.</summary>
    public Func<Uri?> Self { get; set; } = () => null;

    public Principal? Find(string ticket) => _tickets.GetValueOrDefault(ticket);

    /// <summary>The address to reach this server from inside: plain http first, "any address" as 127.0.0.1, and never the tunnel's port.</summary>
    public static Uri? PickSelf(IEnumerable<string> urls, int tunnelPort) => urls
        .Select(u => Uri.TryCreate(u.Replace("://*", "://127.0.0.1").Replace("://+", "://127.0.0.1").Replace("://0.0.0.0", "://127.0.0.1").Replace("://[::]", "://127.0.0.1"), UriKind.Absolute, out var x) ? x : null)
        .Where(u => u != null && u.Port != tunnelPort).OrderBy(u => u!.Scheme == "http" ? 0 : 1).FirstOrDefault();

    public async Task<JsonElement> RunAsync(SiteCall call, CancellationToken ct)
    {
        var self = Self() ?? throw new InvalidOperationException("This OpenVP is still starting. Try again in a moment.");
        var ticket = HubLink.NewSecret("ovticket_");
        _tickets[ticket] = new Principal
        {
            Kind = PrincipalKind.Token, Name = "OpenVP Hub: " + call.User, TokenId = "hub", Ip = "hub", ViaHub = true,
            Scope = call.Scope, Perms = new HashSet<Perm>(Permissions.ForScope(call.Scope)), Slots = call.Slots
        };
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(self, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp, EnableStandaloneGetStream = false,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + ticket }
            }, _http);
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
            var args = call.Arguments.ValueKind == JsonValueKind.Object ? call.Arguments.EnumerateObject().ToDictionary(p => p.Name, p => p.Value) : new Dictionary<string, JsonElement>();
            var result = await client.CallToolAsync(new CallToolRequestParams { Name = call.Tool, Arguments = args }, ct);
            return JsonSerializer.SerializeToElement(result, McpJsonUtilities.DefaultOptions);
        }
        finally { _tickets.TryRemove(ticket, out _); }
    }
}

/// <summary>The Hub page's API (<c>/hub.html</c>): join, change what the hub may do, switch off, leave. Admin only.</summary>
public static class HubLinkEndpoints
{
    public static void Map(WebApplication app, SiteConnector link, Processor processor, Action<HttpContext, string, string> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static string? Str(JsonElement b, string k) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static (bool Given, List<int>? List) Slots(JsonElement b)
        {
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("slots", out var v)) return (false, null);
            if (v.ValueKind == JsonValueKind.Null) return (true, null);
            if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out _))) throw new ArgumentException("slots is a list of slot numbers, or null for all.");
            return (true, v.EnumerateArray().Select(x => x.GetInt32()).ToList());
        }

        app.MapGet("/api/hub-link", () => link.Status());

        app.MapPost("/api/hub-link/enroll", async (HttpContext ctx, JsonElement body) =>
        {
            try { await link.EnrollAsync(Str(body, "url") ?? "", Str(body, "code") ?? "", Str(body, "scope") ?? "read-only", Slots(body).List, processor.Slots.Count, ctx.RequestAborted); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            var s = link.Status();
            note(ctx, "hub.join", $"Joined the hub at {s.Settings?.Url} as “{s.Settings?.Name}”, access {s.Settings?.Scope}");
            return Results.Ok(s);
        });

        app.MapPut("/api/hub-link", (HttpContext ctx, JsonElement body) =>
        {
            try
            {
                bool? on = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? body.GetProperty("enabled").GetBoolean() : null;
                var (given, slots) = Slots(body);
                link.Update(on, Str(body, "scope"), given, slots, processor.Slots.Count);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            var s = link.Status();
            note(ctx, "hub.settings", $"Hub link: {(s.Settings!.Enabled ? "on" : "off")}, access {s.Settings.Scope}, {(s.Settings.Slots == null ? "all slots" : "slots " + string.Join(", ", s.Settings.Slots))}");
            return Results.Ok(s);
        });

        app.MapDelete("/api/hub-link", (HttpContext ctx) =>
        {
            link.Leave();
            note(ctx, "hub.leave", "Left the hub");
            return Results.Ok(link.Status());
        });
    }
}
