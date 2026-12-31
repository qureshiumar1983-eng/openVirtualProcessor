using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Scripting;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Scripts for the REST API and the MCP tools (docs/scripts.md): who may save and run one, and the shapes both sides answer with. The engine is <see cref="ScriptRunner"/>.</summary>
public sealed class ScriptsApi(Processor processor, ScriptRunner runner, ScriptStore store, SlotRecordings recordings, SlotLocks locks, Authors? authors = null)
{
    public ScriptRunner Runner => runner;
    public ScriptStore Store => store;

    private static bool Allows(Perm p) => Principal.Current?.Has(p) == true;

    /// <summary>
    /// What the caller may not do that this script, or the saved one it would replace, does; null when nothing. Someone who couldn't run a script can't change it for the
    /// people who can.
    /// </summary>
    public static Perm? Missing(Script? script, SavedScript? old = null)
    {
        var needs = (script?.Needs ?? []).AsEnumerable();
        if (old != null) try { needs = needs.Concat(Script.Parse(old.Latest.Source).Needs); } catch (ScriptFormatException) { /* can't be run by anyone */ }
        return needs.Where(p => !Allows(p)).Select(p => (Perm?)p).FirstOrDefault();
    }

    /// <summary>Starts a script for the caller of this request. The exceptions are <see cref="ScriptRunner.Start"/>'s.</summary>
    /// <param name="stillAllowed">Another reason to stop before a step, asked each time.</param>
    public ScriptRun Start(int slot, Script script, SavedScript? saved, ScriptVersion? version, JsonElement? vars, string who, string trigger, Func<string?>? stillAllowed = null)
    {
        var p = Principal.Current ?? throw new ScriptNotAllowedException(Perm.Signal);
        var author = Author.Of(p);
        // The rights they have now, not those they had when it began: it can run for a long time.
        string? Gone() => authors?.WhyNot(author, slot, script.Needs);
        return runner.Start(script, slot, new ScriptRunOptions
        {
            Allows = x => p.Has(x) && authors?.WhyNot(author, slot, [x]) == null, Who = who, Trigger = trigger, ScriptId = saved?.Id, Version = version?.Version, Vars = Vars(vars),
            MayAct = () => locks.Blocking(slot, p) is { } l ? SlotLocks.Message(l) : Gone() ?? stillAllowed?.Invoke()
        });
    }

    private static Dictionary<string, ScriptValue>? Vars(JsonElement? e)
    {
        if (e is not { } v || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (v.ValueKind != JsonValueKind.Object) throw new ArgumentException("\"vars\" is an object of names and values.");
        var res = new Dictionary<string, ScriptValue>(StringComparer.Ordinal);
        foreach (var x in v.EnumerateObject()) res[x.Name] = ScriptValue.Of(x.Value);
        return res;
    }

    // ------------------------------------------------------------------ shapes

    /// <summary>What a script's text is, without saving it: its problems, or what it needs and what doesn't fit the loaded program.</summary>
    public object Check(int slot, string? source)
    {
        Script s;
        try { s = Script.Parse(source); }
        catch (ScriptFormatException e) { return new { valid = false, problems = e.Problems.Take(50) }; }
        return new { valid = true, problems = Array.Empty<ScriptProblem>(), name = s.Name, warnings = Warnings(slot, s), about = About(s) };
    }

    public IReadOnlyList<string> Warnings(int slot, Script s) =>
        s.Compare(processor.Slot(slot), recordings).Take(20).Select(p => p.ToString())
            .Concat(s.Acts && s.Live == null ? ["It changes things in the room and has no \"live\" block, so it doesn't look whether the room is in use and has no limits."] : []).ToList();

    private static object About(Script s) => new
    {
        description = s.Description, needs = s.Needs.Select(p => p.ToString()), missing = s.Needs.Where(p => !Allows(p)).Select(p => p.ToString()), acts = s.Acts, live = s.Live != null,
        timeoutSeconds = s.TimeoutSeconds, maxSteps = s.MaxSteps, vars = s.Vars.ToDictionary(v => v.Key, v => v.Value.Raw)
    };

    public object Saved(SavedScript s, bool source = false, int? version = null)
    {
        var v = s.At(version) ?? s.Latest;
        object? about = null;
        string? problem = null;
        try { about = About(Script.Parse(v.Source)); } catch (ScriptFormatException e) { problem = e.Message; }
        return new
        {
            id = s.Id, name = s.Name, version = v.Version, latest = s.Latest.Version, saved = v.Saved, by = v.By, created = s.Created, problem, about, source = source ? v.Source : null,
            versions = source ? s.Versions.Select(x => new { version = x.Version, saved = x.Saved, by = x.By }) : null
        };
    }

    public static object Brief(ScriptRun r) => new
    {
        id = r.Id, name = r.Name, scriptId = r.ScriptId, version = r.Version, status = r.Status, message = r.Message, where = r.Where, cleanUpProblem = r.CleanUpProblem, started = r.Started, ended = r.Ended,
        who = r.Who, trigger = r.Trigger, steps = r.StepsRun
    };

    /// <summary>A run with its lines after number <paramref name="after"/>; ask again with <c>next</c>.</summary>
    public static object Run(ScriptRun r, int after = 0)
    {
        var brief = Brief(r); // first: a run that is over by now has all its lines
        var lines = r.Lines(after);
        return new { run = brief, slot = r.Slot, vars = r.Vars, lines, next = lines.Count > 0 ? lines[^1].N : after };
    }
}

/// <summary>The script endpoints. Every route has a line in <see cref="PolicyTable"/>; what a script's steps need on top of that is checked here.</summary>
internal static class ScriptEndpoints
{
    private static IResult Error(int status, string message, object? problems = null) => Results.Json(new { error = message, problems }, statusCode: status);

    private static string? Text(JsonElement b, string key) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null
        ? v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"\"{key}\" must be text.") : null;

    private static async Task<IResult> Guarded(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (ScriptFormatException e) { return Error(400, "The script has problems: " + e.Message, e.Problems.Take(50)); }
        catch (ScriptNotAllowedException e) { return Error(403, $"Your account isn't allowed to run this script: its steps need the {e.Perm} permission."); }
        catch (ScriptConflictException e) { return Error(409, e.Message); }
        catch (ArgumentException e) { return Error(400, e.Message); }
        catch (InvalidOperationException e) { return Error(409, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, "It couldn't be written to disk: " + e.Message); }
    }

    private static Task<IResult> Guarded(Func<IResult> work) => Guarded(() => Task.FromResult(work()));

    public static void Map(RouteGroupBuilder slotApi, ScriptsApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        var (store, runner) = (api.Store, api.Runner);
        string Person(HttpContext ctx) => Principal.Current?.ActivityUser ?? who(ctx);
        static IResult? Refuse(Script? s, SavedScript? old, string what) => ScriptsApi.Missing(s, old) is { } p ? Error(403, $"Your account isn't allowed to {what} this script: its steps need the {p} permission.") : null;

        slotApi.MapGet("/scripts", (int n) => new
        {
            scripts = store.List(n).Select(s => api.Saved(s)), running = runner.Running(n)?.Id, runs = runner.Recent(n).Select(ScriptsApi.Brief), max = ScriptStore.MaxPerSlot
        });
        slotApi.MapGet("/scripts/{id}", (int n, string id, int? version) =>
            store.Get(n, id) is not { } s ? Error(404, "There's no such script.") : s.At(version) == null ? Error(404, "That version isn't kept any more.") : Results.Ok(api.Saved(s, true, version)));

        slotApi.MapPost("/scripts/check", (int n, JsonElement body) => Guarded(() => Results.Ok(api.Check(n, Text(body, "source")))));

        slotApi.MapPost("/scripts", (int n, HttpContext ctx, JsonElement body) => Guarded(() => Save(n, null, ctx, body)));
        slotApi.MapPut("/scripts/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Guarded(() => Save(n, id, ctx, body)));
        IResult Save(int n, string? id, HttpContext ctx, JsonElement body)
        {
            var script = Script.Parse(Text(body, "source"));
            var old = id == null ? null : store.Get(n, id);
            if (id != null && old == null) return Error(404, "There's no such script.");
            if (Refuse(script, old, "save") is { } no) return no;
            // The version whose permissions were just looked at is the one that is replaced.
            var expected = body.TryGetProperty("expectedVersion", out var v) && v.TryGetInt32(out var e) ? e : old?.Latest.Version;
            if (old != null && expected != old.Latest.Version) throw new ScriptConflictException(old.Latest.Version);
            if (store.Save(n, id, script, Person(ctx), expected) is not { } saved) return Error(404, "There's no such script.");
            if (saved.Latest != old?.Latest) note(ctx, "script.save", $"{(old == null ? "Added" : "Changed")} the script “{saved.Name}” of slot {n} (version {saved.Latest.Version})", n);
            return Results.Ok(new { script = api.Saved(saved, true), warnings = api.Warnings(n, script) });
        }

        slotApi.MapDelete("/scripts/{id}", (int n, string id, HttpContext ctx) => Guarded(() =>
        {
            if (store.Get(n, id) is not { } s) return Error(404, "There's no such script.");
            if (Refuse(null, s, "delete") is { } no) return no;
            if (!store.Delete(n, id)) return Error(404, "There's no such script.");
            note(ctx, "script.delete", $"Deleted the script “{s.Name}” of slot {n}", n);
            return Results.Ok(new { deleted = id });
        }));

        // A saved script, or one that isn't saved ("source"). It can take minutes, so the answer comes at once and the page asks again.
        slotApi.MapPost("/scripts/{id}/run", (int n, string id, HttpContext ctx, JsonElement body) => Guarded(() =>
            store.Get(n, id) is not { } s ? Task.FromResult(Error(404, "There's no such script.")) : Run(n, Script.Parse(s.Latest.Source), s, ctx, body)));
        slotApi.MapPost("/scripts/run", (int n, HttpContext ctx, JsonElement body) => Guarded(() => Run(n, Script.Parse(Text(body, "source")), null, ctx, body)));
        async Task<IResult> Run(int n, Script script, SavedScript? saved, HttpContext ctx, JsonElement body)
        {
            var run = api.Start(n, script, saved, saved?.Latest, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("vars", out var v) ? v : null, Person(ctx), "manual");
            note(ctx, "script.run", $"Started the script “{run.Name}” in slot {n}", n);
            await Task.WhenAny(run.Completion, Task.Delay(300));
            return Results.Json(ScriptsApi.Run(run), statusCode: run.Status == ScriptStatus.Running ? 202 : 200);
        }

        slotApi.MapGet("/scripts/runs/{run}", (int n, string run, int? after) => runner.Get(n, run) is { } r ? Results.Ok(ScriptsApi.Run(r, after ?? 0)) : Error(404, "That run isn't kept any more."));
        slotApi.MapPost("/scripts/stop", (int n, HttpContext ctx) =>
            runner.Cancel(n, $"Stopped by {Person(ctx)}.") ? Results.Ok(new { stopping = true }) : Error(409, $"No script is running in slot {n}."));
    }
}
