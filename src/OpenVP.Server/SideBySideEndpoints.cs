using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>Running two versions side by side (<see cref="SideBySide"/>, docs/side-by-side.md), as REST, versions.html and the MCP tool start it.</summary>
public sealed class SideBySideApi(SideBySide service, ThrowawayInputs inputs)
{
    public SideBySide Service => service;

    /// <summary>Throws what <see cref="ThrowawayInputs.Try"/> understands.</summary>
    public SideBySideRun Start(int slot, string? a, string? b, string? checkId, string? recordingId, string? suite, int? toleranceMs, int? analogTolerance, string[] ignore, int? timeoutSeconds, bool fast, string who)
    {
        if (new[] { checkId, recordingId, suite }.Count(x => !string.IsNullOrWhiteSpace(x)) != 1) throw new ArgumentException("Give one of checkId, recordingId and suite.");
        if (ThrowawayInputs.Blank(a) == null || ThrowawayInputs.Blank(b) == null) throw new ArgumentException("Give a and b: two version ids, or \"loaded\" for the program that is loaded.");
        string name; CompareInputs what; int? timeout = null;
        if (ThrowawayInputs.Blank(recordingId) is { } id) { var r = inputs.Recording(slot, id); (name, what) = (r.Name, new CompareInputs { Recording = r, Fast = fast }); }
        else { var s = inputs.Suite(slot, checkId, suite); (name, what, timeout) = (s.Name, new CompareInputs { Suite = s.Suite }, s.TimeoutSeconds); }
        return service.Start(new SideBySideRequest(slot, name, inputs.Program(slot, a), inputs.Program(slot, b), what)
        {
            Options = new CompareOptions { ToleranceMs = toleranceMs ?? CompareOptions.DefaultToleranceMs, AnalogTolerance = analogTolerance ?? 0, Ignore = ignore },
            TimeoutSeconds = timeoutSeconds ?? timeout ?? SideBySideRequest.DefaultTimeoutSeconds, Who = who
        });
    }

    public static string Started(SideBySideRun r) => $"Started running {r.A.Label} and {r.B.Label} of slot {r.Slot} side by side with “{r.Name}”";
}

internal static class SideBySideEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, SideBySideApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/versions/side-by-side", (int n) => new { run = api.Service.Jobs.Get(n) });

        // {"a": "<version id>"|"loaded", "b": …, "checkId" | "recordingId" | "suite": {...}, "toleranceMs"?: 500, "analogTolerance"?: 0, "ignore"?: ["clock_*"], "timeoutSeconds"?: 300, "fast"?: false}
        slotApi.MapPost("/versions/side-by-side", (int n, HttpContext ctx, JsonElement body) => ThrowawayInputs.Try(() =>
        {
            var b = new BodyReader(body);
            var run = api.Start(n, b.Text("a"), b.Text("b"), b.Text("checkId"), b.Text("recordingId"), b.Json("suite"), b.Whole("toleranceMs"), b.Whole("analogTolerance"), b.Texts("ignore"),
                b.Whole("timeoutSeconds"), b.Flag("fast"), Principal.Current?.Display ?? who(ctx));
            note(ctx, "version.sidebyside", SideBySideApi.Started(run), n);
            return Results.Json(new { run }, statusCode: StatusCodes.Status202Accepted);
        }));

        slotApi.MapDelete("/versions/side-by-side", (int n, HttpContext ctx) => ThrowawayInputs.Try(() =>
        {
            if (!api.Service.Jobs.Stop(n, Principal.Current?.Display ?? who(ctx))) throw new InvalidOperationException("No comparison is running in this slot.");
            note(ctx, "version.sidebyside", $"Stopped the side-by-side run of slot {n}", n);
            return Results.Ok(new { run = api.Service.Jobs.Get(n) });
        }));
    }
}
