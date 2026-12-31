using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Random testing (docs/random-testing.md) for the REST API and MCP: the shapes both answer with, and reading the options. The work is in <see cref="FuzzService"/>.</summary>
public static class FuzzApi
{
    /// <summary>What starting one takes: it presses, restarts the program, and stands in for devices.</summary>
    public static readonly IReadOnlyList<Perm> Needs = [Perm.Operate, Perm.Signal, Perm.Simulator];

    public static object Brief(FuzzRun r) => new
    {
        id = r.Id, slot = r.Slot, program = r.Program, status = r.Status, message = r.Message, seed = r.Options.Seed, started = r.Started, ended = r.Ended, who = r.Who,
        actions = r.Options.Actions, actionsDone = r.ActionsDone, programSeconds = r.ProgramMs / 1000, steps = r.Steps?.Count
    };

    public static object Full(FuzzRun r) => new
    {
        run = Brief(r),
        startAt = r.StartAt, fingerprint = r.Fingerprint, controls = r.ControlCount, options = r.Options,
        failure = r.Violation is not { } v ? null : new
        {
            kind = v.Kind, message = v.Message, afterAction = r.FailedAt, repeatable = r.Repeatable, replays = r.Replays,
            steps = r.Steps?.Take(200).Select(s => s.Describe), moreSteps = r.Steps?.Count > 200 ? r.Steps.Count - 200 : (int?)null, suite = r.Suite != null, suiteFails = r.SuiteFails
        },
        notes = r.Notes
    };

    public static object Status(FuzzService s, int slot)
    {
        var check = s.Check(slot);
        var running = s.Running(slot);
        return new { slot, ready = check.Safe && running == null, problems = running != null ? [] : check.Problems, notes = check.Notes, running = running?.Id, runs = s.List(slot).Select(Brief) };
    }

    public static string Sentence(FuzzRun r) => $"Random test in slot {r.Slot} {r.Status} (seed {r.Options.Seed}): {r.Message}";
}

internal static class FuzzEndpoints
{
    private static IResult Error(int status, string message, object? problems = null) => Results.Json(new { error = message, problems }, statusCode: status);

    public static void Map(RouteGroupBuilder slotApi, FuzzService fuzz, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/fuzz", (int n) => FuzzApi.Status(fuzz, n));
        slotApi.MapGet("/fuzz/{id}", (int n, string id) => fuzz.Get(n, id) is { } r ? Results.Ok(FuzzApi.Full(r)) : Error(404, "There's no such random test."));
        slotApi.MapGet("/fuzz/{id}/suite", (int n, string id) => fuzz.Get(n, id)?.Suite is { } s
            ? Results.File(Encoding.UTF8.GetBytes(s), "application/json", $"random-test-{id}.openvp-test.json") : Error(404, "There's no test suite for that random test."));

        slotApi.MapPost("/fuzz", (int n, HttpContext ctx, JsonElement body) =>
        {
            if (FuzzApi.Needs.Where(p => Principal.Current?.Has(p) != true).Select(p => (Perm?)p).FirstOrDefault() is { } missing)
                return Error(403, $"Your account isn't allowed to run a random test (it needs the {missing} permission).");
            try
            {
                if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
                var options = body.Deserialize<FuzzOptions>(Json) ?? new();
                var r = fuzz.Start(n, options, Principal.Current?.ActivityUser ?? who(ctx));
                note(ctx, "fuzz", $"Started a random test in slot {n} (seed {r.Options.Seed}, {r.Options.Actions} actions)", n);
                return Results.Json(FuzzApi.Full(r), statusCode: 202);
            }
            catch (JsonException e) { return Error(400, $"The options can't be read{(e.Path is { Length: > 2 } p ? $": {p[2..]}" : "")}."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (SlotNotSafeException e) { return Error(409, "This slot can't be tested automatically. " + e.Message, e.Problems); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
        });
        slotApi.MapPost("/fuzz/stop", (int n, HttpContext ctx) =>
        {
            if (!fuzz.Stop(n)) return Error(409, $"No random test is running in slot {n}.");
            note(ctx, "fuzz", $"Stopped the random test in slot {n}", n);
            return Results.Ok(new { stopping = true });
        });
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
