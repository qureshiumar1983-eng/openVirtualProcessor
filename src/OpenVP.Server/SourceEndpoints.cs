using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Inspection;
using OpenVP.Lpz;

namespace OpenVP.Server;

/// <summary>
/// Looking into a running program (docs/source-view.md): the values its objects hold, and which line set a signal. Both need Debug, reading
/// too: a program's variables can hold more than its signals show. Neither stops the program, and there are no line breakpoints.
/// </summary>
internal static class SourceEndpoints
{
    public const string NoProgram = "No program is running in that slot.";
    public const string NothingInside = "There is nothing to look into in this program: it has no SIMPL# code and no compiled SIMPL+ modules running.";
    public const string Gone = "That isn't there (any more). Read again from the top: the program may have changed it.";

    private static readonly ConditionalWeakTable<IProgramRuntime, Dictionary<string, string?>> Sources = new();

    /// <summary>Null when there is nothing at that path.</summary>
    /// <exception cref="InvalidOperationException">There is no program to look into.</exception>
    public static ObjectNode? Read(ProgramSlot slot, string? path, int depth, int from, int items)
    {
        if (slot.Runtime is not { } rt || slot.State is SlotState.Empty or SlotState.Loaded or SlotState.Stopped) throw new InvalidOperationException(NoProgram);
        if (rt is not IProgramObjects program) throw new InvalidOperationException(NothingInside);
        var node = ObjectReader.Read(program, path, depth, from, items);
        if (string.IsNullOrEmpty(path) && node?.Children is not { Count: > 0 }) throw new InvalidOperationException(NothingInside);
        return node;
    }

    public static object? Dto(ObjectNode? n) => n == null ? null : new
    {
        name = n.Name, path = n.Path, kind = n.Kind, type = n.Type, value = n.Value, count = n.Count, note = n.Note,
        from = n.Children == null ? (int?)null : n.From, more = n.Children == null ? (bool?)null : n.More, children = n.Children?.Select(Dto).ToList()
    };

    /// <summary>The SIMPL+ source file of a module, when the program came with it.</summary>
    private static string? SourceOf(ProgramSlot slot, string? dll)
    {
        if (string.IsNullOrEmpty(dll) || slot.Runtime is not { } rt) return null;
        var known = Sources.GetOrCreateValue(rt);
        lock (known)
        {
            if (!known.TryGetValue(dll, out var name))
                known[dll] = name = SplusSources.Modules([new SplusModule(dll, 0)], SplusSources.List(slot.ProgramPath)).FirstOrDefault()?.Source;
            return name;
        }
    }

    public static object Dto(ProgramSlot slot, SetByStatus s) => new
    {
        signal = s.Signal, on = s.On, until = s.Until, sets = s.Sets, skipped = s.Skipped,
        hits = s.Hits.Select(h =>
        {
            var source = SourceOf(slot, h.ModuleFile);
            return new
            {
                time = h.Time, value = h.Value, by = h.By, what = h.What, symbol = h.Symbol,
                method = h.Spot?.Method, file = h.Spot?.File ?? source ?? h.ModuleFile, line = h.Spot is { Line: > 0 } at ? at.Line : (int?)null, exact = h.Spot is { Line: > 0 } ? h.Spot.Exact : (bool?)null,
                splusSource = source,
                callers = h.Callers.Select(c => new { method = c.Method, file = c.File, line = c.Line > 0 ? c.Line : (int?)null, exact = c.Line > 0 ? c.Exact : (bool?)null }).ToList()
            };
        }).ToList()
    };

    public static object All(SetByTracker tracker, ProgramSlot slot)
    {
        var c = tracker.Cost(slot.Number);
        return new
        {
            slot = slot.Number, signals = tracker.List(slot.Number).Select(s => Dto(slot, s)).ToList(),
            cost = new { looked = c.Looked, averageUs = c.AverageMicroseconds, longestUs = c.LongestMicroseconds, totalMs = c.TotalMilliseconds }
        };
    }

    public static void Map(RouteGroupBuilder slotApi, Processor processor, SetByTracker tracker, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/objects", (int n, string? path, int? depth, int? from, int? items) => Try(() =>
            Read(processor.Slot(n), path, depth ?? 1, from ?? 0, items ?? 100) is { } node ? Results.Ok(Dto(node)) : Results.NotFound(new { error = Gone })));

        slotApi.MapGet("/set-by", (int n) => All(tracker, processor.Slot(n)));
        slotApi.MapPost("/set-by", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("signal", out var sig) || sig.ValueKind != JsonValueKind.String)
                throw new ArgumentException("Send {\"signal\": \"IPID03.in.d5\", \"minutes\": 10}.");
            var minutes = SetByTracker.DefaultMinutes;
            if (body.TryGetProperty("minutes", out var m) && !(m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out minutes))) throw new ArgumentException("minutes must be a whole number.");
            var s = tracker.Watch(n, sig.GetString()!, minutes);
            note(ctx, "debug", $"Started looking for the line that sets {s.Signal} in slot {n}, for {minutes} min", n);
            return Results.Ok(Dto(processor.Slot(n), s));
        }));
        // One signal, or all without ?signal=.
        slotApi.MapDelete("/set-by", (int n, string? signal, HttpContext ctx) =>
        {
            var gone = tracker.Forget(n, string.IsNullOrWhiteSpace(signal) ? null : signal);
            if (gone > 0) note(ctx, "debug", $"Stopped looking for the line that sets {(string.IsNullOrWhiteSpace(signal) ? $"{gone} signal{(gone == 1 ? "" : "s")}" : signal)} in slot {n}", n);
            return Results.Ok(new { removed = gone });
        });
    }

    private static IResult Try(Func<IResult> run)
    {
        try { return run(); }
        catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
    }
}
