using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Server;

/// <summary>Throwaway processors (<see cref="ThrowawayBench"/>) with the program loaders this server has.</summary>
public static class ServerThrowaway
{
    /// <param name="dataDirectory">The real data folder, for the symbol and primitive maps the loaders read.</param>
    public static ThrowawayOptions Options(string dataDirectory) => new()
    {
        DataDirectory = dataDirectory,
        AddLoaders = p =>
        {
            p.AddLoader(new SimplSharpLoader());
            p.AddLoader(new SimplLoader(Path.Combine(dataDirectory, "symbols.json")));
            p.AddLoader(new LpzLoader(Path.Combine(dataDirectory, "primitives.json")));
        }
    };
}

/// <summary>Finding the version a test first fails in (<see cref="VersionBisect"/>, docs/version-bisect.md), as REST, versions.html and the MCP tool start it.</summary>
public sealed class BisectApi(VersionBisect service, RoomCheckStore checks, RecordingStore recordings)
{
    public VersionBisect Service => service;

    /// <summary>Starts a search with one of: a saved room check, a recording, a suite's JSON. Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>,
    /// <see cref="UnauthorizedAccessException"/> or <see cref="InvalidOperationException"/>, each with a message for the caller.</summary>
    public BisectRun Start(int slot, string? checkId, string? recordingId, string? suite, string? from, string? to, int? tries, int? timeoutSeconds, bool fast, string who)
    {
        if (new[] { checkId, recordingId, suite }.Count(x => !string.IsNullOrWhiteSpace(x)) != 1) throw new ArgumentException("Give one of checkId, recordingId and suite.");
        var r = new BisectRequest(slot, "")
        {
            From = Blank(from), To = Blank(to), Tries = tries ?? BisectRequest.DefaultTries, TimeoutSeconds = timeoutSeconds ?? BisectRequest.DefaultTimeoutSeconds, Fast = fast, Who = who
        };
        if (Blank(recordingId) is { } rid)
        {
            var rec = recordings.Load(slot, rid) ?? throw new KeyNotFoundException("There's no such recording.");
            r = r with { Name = rec.Name, Recording = rec };
        }
        else
        {
            var check = Blank(checkId) is { } cid ? checks.Get(slot, cid) ?? throw new KeyNotFoundException("There's no such room check.") : null;
            var s = check != null ? RoomCheckStore.SuiteOf(check) : RoomCheckStore.ParseSuite(suite);
            if (RoomCheckApi.Missing(RoomCheckStore.RequiredPermissions(s)) is { } perm) throw new UnauthorizedAccessException($"That test suite needs the {perm} permission, which you don't have.");
            r = r with { Name = check?.Name ?? s.Name, Suite = s, TimeoutSeconds = timeoutSeconds ?? check?.TimeoutSeconds ?? BisectRequest.DefaultTimeoutSeconds };
        }
        return service.Start(r);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static string Started(BisectRun r) => $"Started looking for the version of slot {r.Slot} in which “{r.Name}” first fails";
}

internal static class BisectEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, BisectApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

        slotApi.MapGet("/versions/bisect", (int n) => new { run = api.Service.Get(n) });

        // {"checkId" | "recordingId" | "suite": {...}, "from"?, "to"?, "tries"?: 3, "timeoutSeconds"?: 300, "fast"?: false}
        slotApi.MapPost("/versions/bisect", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
                JsonElement? Get(string k, params JsonValueKind[] kinds) => !body.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.Null ? null
                    : kinds.Contains(v.ValueKind) ? v : throw new ArgumentException($"{k} has the wrong type.");
                string? Text(string k) => Get(k, JsonValueKind.String)?.GetString();
                int? Whole(string k) => Get(k, JsonValueKind.Number) is not { } v ? null : v.TryGetInt32(out var i) ? i : throw new ArgumentException($"{k} must be a whole number.");
                var suite = Get("suite", JsonValueKind.String, JsonValueKind.Object) is { } s ? s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText() : null;
                var run = api.Start(n, Text("checkId"), Text("recordingId"), suite, Text("from"), Text("to"), Whole("tries"), Whole("timeoutSeconds"), Get("fast", JsonValueKind.True, JsonValueKind.False)?.GetBoolean() == true,
                    Principal.Current?.Display ?? who(ctx));
                note(ctx, "version.bisect", BisectApi.Started(run), n);
                return Results.Json(new { run }, statusCode: StatusCodes.Status202Accepted);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
        });

        slotApi.MapDelete("/versions/bisect", (int n, HttpContext ctx) =>
        {
            if (!api.Service.Stop(n, Principal.Current?.Display ?? who(ctx))) return Error(409, "No search is running in this slot.");
            note(ctx, "version.bisect", $"Stopped the search through the versions of slot {n}", n);
            return Results.Ok(new { run = api.Service.Get(n) });
        });
    }
}
