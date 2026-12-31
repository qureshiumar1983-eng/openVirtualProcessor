using System.Text.Json;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Security;
using OpenVP.Core.Stability;

namespace OpenVP.Server;

/// <summary>The long automatic tests (docs/soak-and-grade.md) for the REST API and MCP: the shapes both answer with, and reading the options.</summary>
public sealed class StabilityApi(SlotTestService<SoakRun> soak, SlotTestService<GradeRun> grade)
{
    public SlotTestService<SoakRun> Soak => soak;
    public SlotTestService<GradeRun> Grade => grade;

    /// <summary>What starting one takes: it presses, restarts the program, and makes simulators fail. As a random test.</summary>
    public static IReadOnlyList<Perm> Needs => FuzzApi.Needs;

    public static object Brief(SlotTestRun r) => new
    {
        id = r.Id, slot = r.Slot, program = r.Program, status = r.Status, message = r.Message, started = r.Started, ended = r.Ended, who = r.Who,
        name = (r as SoakRun)?.Scenario.Name, grade = (r as GradeRun)?.Grade
    };

    public static object Full(SlotTestRun run) => run switch
    {
        SoakRun r => new
        {
            run = Brief(r), programSha256 = r.ProgramSha256, scenario = JsonSerializer.SerializeToElement(r.Scenario, SoakScenario.Json), fingerprint = r.Fingerprint, controls = r.ControlCount,
            actionsDone = r.ActionsDone, hoursDone = Math.Round(r.HoursDone, 2), checks = r.Checks, faults = r.Faults, slowEvents = r.SlowEvents, samples = r.Samples, longestPauseMs = r.LongestPauseMs, notes = r.Notes
        },
        GradeRun r => new { run = Brief(r), programSha256 = r.ProgramSha256, options = r.Options, rules = r.Rules, cases = r.Cases, notes = r.Notes },
        _ => Brief(run)
    };

    public static object Status<T>(SlotTestService<T> s, int slot) where T : SlotTestRun
    {
        var check = s.Check(slot);
        var running = s.Running(slot);
        var problems = running != null ? [] : s.BusyElsewhere(slot) ? [.. check.Problems, "One is running in another slot. Only one runs at a time."] : check.Problems;
        return new { slot, ready = problems.Count == 0 && running == null, problems, notes = check.Notes, running = running?.Id, runs = s.List(slot).Select(Brief) };
    }

    /// <summary>Starts a soak test from a scenario as text.</summary>
    /// <exception cref="ArgumentException">The scenario is wrong.</exception>
    public SoakRun StartSoak(int slot, string? scenario, string who) => soak.Start(slot, new SoakRun { Scenario = SoakScenario.Parse(scenario).Validated() }, who);

    /// <summary>Starts grading a program, with options as JSON text or none.</summary>
    /// <exception cref="ArgumentException">An option is wrong.</exception>
    public GradeRun StartGrade(int slot, string? options, string who) => grade.Start(slot, new GradeRun { Options = GradeOptions.Parse(options).Validated() }, who);

    /// <summary>The program check people see before they load a program, as sentences: what in it OpenVP can't run.</summary>
    public static Func<string, IReadOnlyList<string>> Unsupported(ReadinessChecker checker) => path =>
    {
        var v = checker.Check(path).Verdict;
        return [.. v.Reason is { Length: > 0 } r ? [r] : Array.Empty<string>(), .. v.Problems.Select(p => $"{p.Kind} {p.Name} isn't supported. {p.Detail}".Trim())];
    };

    public static string Started(SlotTestRun r) => r switch
    {
        SoakRun s => $"Started a soak test in slot {r.Slot} ({SoakVerdict.N(s.Scenario.Days)} days, {s.Scenario.Panels} panels, seed {s.Scenario.Seed})", _ => $"Started grading the program in slot {r.Slot}"
    };
}

internal static class StabilityEndpoints
{
    private static IResult Error(int status, string message, object? problems = null) => Results.Json(new { error = message, problems }, statusCode: status);

    public static void Map(RouteGroupBuilder slotApi, StabilityApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        MapOne(slotApi, "soak", "soak test", api.Soak, api.StartSoak, who, note);
        MapOne(slotApi, "grade", "stability grading", api.Grade, api.StartGrade, who, note);
    }

    private static void MapOne<T>(RouteGroupBuilder slotApi, string path, string title, SlotTestService<T> tests, Func<int, string?, string, T> start, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note) where T : SlotTestRun
    {
        slotApi.MapGet("/" + path, (int n) => StabilityApi.Status(tests, n));
        slotApi.MapGet($"/{path}/{{id}}", (int n, string id) => tests.Get(n, id) is { } r ? Results.Ok(StabilityApi.Full(r)) : Error(404, $"There's no such {title}."));
        slotApi.MapPost("/" + path, async (int n, HttpContext ctx) =>
        {
            if (StabilityApi.Needs.Where(p => Principal.Current?.Has(p) != true).Select(p => (Perm?)p).FirstOrDefault() is { } missing)
                return Error(403, $"Your account isn't allowed to run a {title} (it needs the {missing} permission).");
            if (ctx.Request.ContentLength > SoakScenario.MaxLength * 4) return Error(400, "That is too long.");
            var buffer = new char[SoakScenario.MaxLength + 1];
            using var reader = new StreamReader(ctx.Request.Body);
            var body = new string(buffer, 0, await reader.ReadBlockAsync(buffer, ctx.RequestAborted));
            try
            {
                var r = start(n, body, Principal.Current?.ActivityUser ?? who(ctx));
                note(ctx, path, StabilityApi.Started(r), n);
                return Results.Json(StabilityApi.Full(r), statusCode: 202);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (SlotNotSafeException e) { return Error(409, "This slot can't be tested automatically. " + e.Message, e.Problems); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
        });
        slotApi.MapPost($"/{path}/stop", (int n, HttpContext ctx) =>
        {
            if (!tests.Stop(n)) return Error(409, $"No {title} is running in slot {n}.");
            note(ctx, path, $"Stopped the {title} in slot {n}", n);
            return Results.Ok(new { stopping = true });
        });
    }
}
