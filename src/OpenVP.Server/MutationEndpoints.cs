using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>Scoring a test suite (<see cref="MutationTesting"/>, docs/mutation-testing.md), as REST, health.html and the MCP tool start it.</summary>
public sealed class MutationApi(MutationTesting service, ThrowawayInputs inputs)
{
    public MutationTesting Service => service;

    /// <summary>Throws what <see cref="ThrowawayInputs.Try"/> understands.</summary>
    public MutationRun Start(int slot, string? version, string? checkId, string? suite, int? max, int? minutes, int? seed, string who)
    {
        if (new[] { checkId, suite }.Count(x => !string.IsNullOrWhiteSpace(x)) != 1) throw new ArgumentException("Give one of checkId and suite.");
        var s = inputs.Suite(slot, checkId, suite);
        return service.Start(new MutationRequest(slot, s.Name, inputs.Program(slot, version), s.Suite)
        {
            Max = max ?? MutationRequest.DefaultMax, Minutes = minutes ?? MutationRequest.DefaultMinutes, Seed = seed ?? 1, Who = who
        });
    }

    public static string Started(MutationRun r) => $"Started a mutation test of “{r.Name}” on copies of the program of slot {r.Slot}";
}

internal static class MutationEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, MutationApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        // ?format=text for the report as text.
        slotApi.MapGet("/mutation-test", (int n, string? format) =>
            format == "text" ? Results.Text(api.Service.Jobs.Get(n)?.Text() ?? "No mutation test since OpenVP started.", "text/plain") : Results.Ok(new { run = api.Service.Jobs.Get(n) }));

        // {"checkId" | "suite": {...}, "version"?: "<id>"|"loaded", "max"?: 30, "minutes"?: 15, "seed"?: 1}
        slotApi.MapPost("/mutation-test", (int n, HttpContext ctx, JsonElement body) => ThrowawayInputs.Try(() =>
        {
            var b = new BodyReader(body);
            var run = api.Start(n, b.Text("version"), b.Text("checkId"), b.Json("suite"), b.Whole("max"), b.Whole("minutes"), b.Whole("seed"), Principal.Current?.Display ?? who(ctx));
            note(ctx, "test.mutation", MutationApi.Started(run), n);
            return Results.Json(new { run }, statusCode: StatusCodes.Status202Accepted);
        }));

        slotApi.MapDelete("/mutation-test", (int n, HttpContext ctx) => ThrowawayInputs.Try(() =>
        {
            if (!api.Service.Jobs.Stop(n, Principal.Current?.Display ?? who(ctx))) throw new InvalidOperationException("No mutation test is running in this slot.");
            note(ctx, "test.mutation", $"Stopped the mutation test in slot {n}", n);
            return Results.Ok(new { run = api.Service.Jobs.Get(n) });
        }));
    }
}
