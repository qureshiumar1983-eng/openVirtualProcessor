using System.Text.Json;
using OpenVP.Core;

namespace OpenVP.Server;

/// <summary>
/// Test coverage for a slot's program (<see cref="SlotCoverage"/>, <see cref="CoverageReport"/>): start and stop a session, and read which
/// panel controls, signals and logic symbols the testing so far never exercised. The MCP tools (start_coverage, get_coverage, stop_coverage)
/// use <see cref="Report"/> too. Every route has a line in <see cref="PolicyTable"/>.
/// </summary>
internal static class CoverageEndpoints
{
    /// <summary>The coverage report for a slot as it is now: the session's counters against the program's signals, generated panel and wiring.</summary>
    public static CoverageReport Report(ProgramSlot slot, CoverageQuery query)
    {
        var snap = SlotCoverage.Existing(slot)?.Snapshot()
            ?? new CoverageSnapshot(false, null, null, false, 0, new Dictionary<string, SignalStat>(), new Dictionary<string, SymbolStat>());
        var rt = slot.Runtime;
        ProgramGraph? graph = null;
        try { graph = (rt as IProgramGraphSource)?.GetGraph(); } catch (Exception) { /* no wiring: signal and control coverage only */ }
        // The real panel UI (smart-graphics projects loaded for the slot): full lists for all, controls and panel; ratios for summary.
        var section = (query.Section ?? "all").Trim().ToLowerInvariant();
        IReadOnlyList<PanelUiCoverage>? panelUi = null;
        if (section is "" or "all" or "controls" or "panel" or "summary")
        {
            try { panelUi = PanelUiCoverage.For(slot, snap, query, lists: section != "summary"); }
            catch (Exception) { /* a panel project that can't be read leaves panel UI coverage out */ }
        }
        return CoverageReport.Build(slot.Number, rt?.ProgramName, rt?.Kind, snap, rt?.GetSignals() ?? Array.Empty<SignalInfo>(),
            PanelEndpoints.AutoPanelFor(slot), graph, query, panelUi: panelUi);
    }

    public static void Map(RouteGroupBuilder slotApi, Processor processor, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/coverage", (int n, string? section, string? search, int? max, bool? includeCovered) =>
            Results.Ok(Report(processor.Slot(n), new CoverageQuery(section ?? "all", search, max ?? 200, includeCovered ?? false))));

        // Body (optional): {"reset": true} clears what earlier testing recorded.
        slotApi.MapPost("/coverage/start", async (int n, HttpContext ctx) =>
        {
            var s = processor.Slot(n);
            if (s.Runtime == null) return Results.BadRequest(new { error = "No program in that slot." });
            var reset = false;
            if (ctx.Request.ContentLength is > 0)
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                    reset = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("reset", out var r) && r.ValueKind == JsonValueKind.True;
                }
                catch (JsonException) { return Results.BadRequest(new { error = "Send {\"reset\": true} or nothing." }); }
            }
            SlotCoverage.For(s).Start(reset);
            note(ctx, "coverage", $"Started coverage{(reset ? " (reset)" : "")} in slot {n}", n);
            return Results.Ok(Report(s, new CoverageQuery("summary")));
        });

        slotApi.MapPost("/coverage/stop", (int n, HttpContext ctx) =>
        {
            var s = processor.Slot(n);
            SlotCoverage.Existing(s)?.Stop();
            note(ctx, "coverage", $"Stopped coverage in slot {n}", n);
            return Results.Ok(Report(s, new CoverageQuery("summary")));
        });
    }
}
