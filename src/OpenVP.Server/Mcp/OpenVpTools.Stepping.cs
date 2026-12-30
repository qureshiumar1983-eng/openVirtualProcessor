using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The debugger window's controls over MCP: watches, breakpoints, pause, step and values at an earlier point. They drive the same
/// <see cref="SignalStepper"/> and <see cref="SlotMonitor"/> as the window. Stopping a slot stops a room, so an assistant only ever gets a hold that
/// ends by itself (see <see cref="SignalStepper.HoldFor"/>), and a person's Run or Next in the window always wins.
/// </summary>
public sealed partial class OpenVpTools
{
    private const int MaxStepsPerCall = 50, MaxDebugWaitMs = 30_000, MaxExpressionLength = 1000;

    /// <summary>May this caller stop the slot now? The same rules as <see cref="McpBridge.Require"/>, without recording a refusal.</summary>
    private bool MayHold(Principal p, ProgramSlot s) => p.Has(Perm.Debug) && p.CanSlot(s.Number) && bridge.Authz.Locks.Blocking(s.Number, p) == null && bridge.AllowsTesting(s);

    [McpServerTool(Name = "debug_control", Title = "Pause, step and resume a program")]
    [Description("Freezes a slot's program at a signal change and steps through it, like the debugger window. Actions: status (is it stopped, where, by whom); pause (stop at the next signal change; a program where nothing changes keeps running until something does); step (let the paused change through and stop at the next one, 'steps' times); back (look at the values as they were 'steps' pauses earlier; the program stays where it is); resume (let it run and remove your breakpoints). " +
        "While it is stopped the real room is stopped: panels, timers and device control all wait. So it always resumes by itself when you make no debug_control, set_breakpoints or read_history_at call for autoResumeSeconds. Resume as soon as you have what you need. The new value of the paused signal is already set; the logic it drives runs when you step.")]
    public async Task<object> DebugControl(
        [Description("Slot number, 1-based.")] int slot,
        [Description("status, pause, step, back or resume (default status).")] string action = "status",
        [Description("For step and back: how many (default 1, at most 50 for step).")] int steps = 1,
        [Description("Seconds without a call from you until the program runs again by itself, 5 to 600 (default 60; what you set stays for this hold).")] int? autoResumeSeconds = null,
        [Description("How long to wait for the program to stop, in ms, for status, pause and each step (default 1000, at most 30000).")] int waitMs = 1000,
        [Description("For back: only signals whose name contains every word of this. Without it, the signals that have changed since.")] string? search = null)
    {
        var a = (action ?? "status").Trim().ToLowerInvariant();
        CheckResumeSeconds(autoResumeSeconds);
        var wait = Math.Clamp(waitMs, 0, MaxDebugWaitMs);
        if (a == "back")
        {
            bridge.Require(Perm.View, slot);
            return HistoryAt(slot, null, null, null, Math.Clamp(steps, 1, SignalStepper.KeptSteps), search, 100);
        }
        if (a == "status")
        {
            var me = bridge.Require(Perm.View, slot);
            var st = P.Slot(slot).Stepper;
            if (st.Enabled) await WaitForPause(st, 0, wait);
            if (MayHold(me, P.Slot(slot))) st.RenewHold(me.LockId, autoResumeSeconds);
            return StepReport(slot, me);
        }
        if (a is not ("pause" or "step" or "resume")) throw new McpException("action must be status, pause, step, back or resume.");

        var p = bridge.Require(Perm.Debug, slot, locks: true);
        var s = P.Slot(slot);
        var stepper = s.Stepper;
        if (a == "resume")
        {
            if (stepper.ReleaseHold(p.LockId)) bridge.Note?.Invoke("debug", $"Let the program in slot {slot} run again (MCP)", slot);
            else if (stepper.Enabled) throw new McpException(stepper.Hold is { } h ? $"{h.By} holds slot {slot}, not you." : "Someone is stepping this slot in the debugger window. Only they can let it run: ask them to press Run there.");
            return StepReport(slot, p);
        }
        if (a == "pause")
        {
            var since = LastStep(stepper);
            if (stepper.Paused is { } already && stepper.Hold?.Key == p.LockId) since = already.Step - 1;
            TakeHold(s, p, autoResumeSeconds, everyChange: true, null, null);
            await WaitForPause(stepper, since, wait);
            stepper.RenewHold(p.LockId);
            return StepReport(slot, p);
        }

        if (stepper.Hold?.Key != p.LockId) throw new McpException(NoHold(slot, stepper, p));
        if (stepper.Paused == null) throw new McpException("The program isn't stopped at a change now, so there is nothing to let through. Use pause, or make something happen and call status with waitMs.");
        stepper.RenewHold(p.LockId, autoResumeSeconds);
        var from = stepper.Paused?.Step ?? LastStep(stepper);
        for (var i = 0; i < Math.Clamp(steps, 1, MaxStepsPerCall); i++)
        {
            var at = stepper.Paused?.Step ?? 0;
            if (at == 0 || !stepper.NextHeld(p.LockId) || !await WaitForPause(stepper, at, wait)) break;
            stepper.RenewHold(p.LockId);
        }
        stepper.RenewHold(p.LockId);
        return StepReport(slot, p, from);
    }

    [McpServerTool(Name = "set_breakpoints", Title = "Set breakpoints")]
    [Description("Stops the program in a slot when chosen signals change or a condition comes true, then returns at once: make it happen (press_button, set_value), call debug_control status to see where it stopped, and debug_control step or resume. Each call replaces your earlier breakpoints; debug_control resume removes them. " +
        "Breakpoints live only as long as your hold: when you make no debug_control, set_breakpoints or read_history_at call for autoResumeSeconds, they are removed and the program runs, so a later press by a person can't freeze the room. The breakpoints a person set in the debugger window are put aside meanwhile and come back.")]
    public object SetBreakpoints(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Stop at any change of these signals (exact names, see find_signals; at most 200).")] string[]? signals = null,
        [Description("Stop at a change that makes one of these true, e.g. \"Vol > 500\", \"Room_On=1 && Proj_Power=0\", \"Err contains \\\"ERR\\\"\" (at most 50).")] string[]? conditions = null,
        [Description("Seconds without a call from you until the program runs freely again, 5 to 600 (default 60).")] int? autoResumeSeconds = null)
    {
        var p = bridge.Require(Perm.Debug, slot, locks: true);
        CheckResumeSeconds(autoResumeSeconds);
        var names = (signals ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var conds = (conditions ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        if (names.Count + conds.Count == 0) throw new McpException("Give at least one signal or condition. To stop at any change use debug_control pause; to remove your breakpoints use debug_control resume.");
        if (conds.Any(c => c.Length > MaxExpressionLength)) throw new McpException($"A condition is at most {MaxExpressionLength} characters.");
        var s = P.Slot(slot);
        TakeHold(s, p, autoResumeSeconds, everyChange: false, names, conds);
        var known = s.Runtime!.GetSignals().Select(x => x.Name).ToList();
        var inCase = known.ToHashSet(StringComparer.OrdinalIgnoreCase); var exact = known.ToHashSet(StringComparer.Ordinal);
        var unknown = names.Where(n => !inCase.Contains(n)).Concat(conds.SelectMany(c => SignalExpression.TryParse(c, out var e, out _) ? e!.UnknownSignals(exact.Contains) : [])).Distinct().ToList();
        return StepReport(slot, p, unknown: unknown);
    }

    [McpServerTool(Name = "debug_watches", Title = "List, add or remove watches")]
    [Description("Watches report when an expression comes true, also when nobody is looking: a warning in the slot's log and an entry in 'hits' here. They never stop the program (use set_breakpoints for that) and are saved with the slot, next to the ones people made in the debugger window. Actions: list (default), add, remove. Remove the ones you added when you are done.")]
    public object DebugWatches(
        [Description("Slot number, 1-based.")] int slot,
        [Description("list, add or remove (default list).")] string action = "list",
        [Description("For add: e.g. \"Room_On=1 && Proj_Power=0 for 2s\", \"Vol > 50000\", \"Src_Name contains \\\"HDMI\\\"\". A signal name with spaces goes in [brackets].")] string? expression = null,
        [Description("For add: a name to show in the log.")] string? name = null,
        [Description("For remove: the watch's id from the list.")] string? id = null)
    {
        var a = (action ?? "list").Trim().ToLowerInvariant();
        if (a is not ("list" or "add" or "remove")) throw new McpException("action must be list, add or remove.");
        if (a == "list") bridge.Require(Perm.View, slot); else bridge.Require(Perm.Debug, slot, locks: true);
        var m = P.Slot(slot).Monitor;
        string? added = null;
        if (a != "list")
        {
            var defs = m.WatchStatus().Select(w => new WatchDef(w.Id, w.Expression, w.PauseStep, w.Enabled, w.Name)).ToList();
            string note;
            if (a == "add")
            {
                var x = (expression ?? "").Trim();
                if (x.Length is 0 or > MaxExpressionLength) throw new McpException($"Give an expression of at most {MaxExpressionLength} characters.");
                if (name is { Length: > 100 }) throw new McpException("The name is at most 100 characters.");
                defs.Add(new WatchDef(added = Guid.NewGuid().ToString("N")[..8], x, Name: string.IsNullOrWhiteSpace(name) ? null : name.Trim()));
                note = $"Added a watch in slot {slot}: {x} (MCP)";
            }
            else
            {
                var gone = defs.FirstOrDefault(d => d.Id == id?.Trim()) ?? throw new McpException($"There's no watch with the id \"{id}\" in slot {slot}. The list shows them.");
                defs.Remove(gone);
                note = $"Removed a watch from slot {slot}: {gone.Expression} (MCP)";
            }
            try { m.SetWatches(defs); }
            catch (ArgumentException e) { throw new McpException(e.Message); }
            bridge.Note?.Invoke("debug", note, slot);
        }
        return new
        {
            slot, added,
            watches = m.WatchStatus().Select(w => new { id = w.Id, name = w.Name, expression = w.Expression, state = w.State, since = w.Since, hits = w.Hits, lastHit = w.LastHit, stopsTheProgram = w.PauseStep, unknownSignals = w.Unknown, error = w.Error }).ToList(),
            hits = m.Watches.RecentHits(30).Select(h => new { id = h.WatchId, time = h.Time, message = h.Message }).ToList()
        };
    }

    [McpServerTool(Name = "read_history_at", Title = "Signal values at an earlier point", ReadOnly = true, Idempotent = true)]
    [Description("What the signals were just after an earlier change: the values then and now. Give one of: step (a pause's number from debug_control), seq (a change's number from trace_signals) or time. It works for as far back as OpenVP has recorded this slot: recording starts with the first call of trace_signals, explain_signal, set_breakpoints, debug_control or this tool, keeps the last 20,000 changes and stops after 15 minutes without a call. For minutes before a crash read a flight recorder capture instead.")]
    public object ReadHistoryAt(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The number of a pause.")] long? step = null,
        [Description("The number of a change (seq in trace_signals).")] long? seq = null,
        [Description("A moment, ISO 8601, e.g. 2026-03-04T14:05:06.250+01:00.")] string? time = null,
        [Description("Only signals whose name contains every word of this (case-insensitive, * matches anything). Without it, only the signals that have another value now.")] string? search = null,
        [Description("At most this many signals (default 200, at most 5000).")] int max = 200)
    {
        bridge.Require(Perm.View, slot);
        if (new[] { step != null, seq != null, !string.IsNullOrWhiteSpace(time) }.Count(x => x) != 1) throw new McpException("Give one of step, seq or time.");
        DateTimeOffset? t = null;
        if (!string.IsNullOrWhiteSpace(time))
            t = DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var v) ? v : throw new McpException("time must be an ISO 8601 time, e.g. 2026-03-04T14:05:06.250+01:00.");
        return HistoryAt(slot, step, seq, t, null, search, Math.Clamp(max, 1, 5000));
    }

    // ------------------------------------------------------------------ helpers

    private static void CheckResumeSeconds(int? seconds)
    {
        if (seconds is < SignalStepper.MinHoldSeconds or > SignalStepper.MaxHoldSeconds) throw new McpException($"autoResumeSeconds is {SignalStepper.MinHoldSeconds} to {SignalStepper.MaxHoldSeconds}.");
    }

    private static long LastStep(SignalStepper st) => st.RecentSteps is { Count: > 0 } l ? l[^1].Pause.Step : 0;

    private void TakeHold(ProgramSlot s, Principal p, int? seconds, bool everyChange, IReadOnlyList<string>? names, IReadOnlyList<string>? conds)
    {
        Running(s.Number);
        if (bridge.RoomChecks?.Service.Running(s.Number) != null) throw new McpException($"A room check is running in slot {s.Number}. Wait until it is done.");
        StateOf(s).Journal.Touch(); // before anything stops, so the first pause can be looked back at
        var had = s.Stepper.Hold?.Key == p.LockId ? s.Stepper.Hold : null;
        StepHold h;
        try { h = s.Stepper.HoldFor(p.LockId, p.Display + " (MCP)", seconds ?? had?.Seconds ?? SignalStepper.DefaultHoldSeconds, everyChange, names, conds); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new McpException(e.Message); }
        if (had == null || !everyChange)
            bridge.Note?.Invoke("debug", $"{(everyChange ? "Paused the program" : "Set breakpoints")} in slot {s.Number} (MCP); it runs again by itself after {h.Seconds} s without a call", s.Number);
    }

    private static string NoHold(int slot, SignalStepper st, Principal p) =>
        st.LastHoldEnd is { } e && e.Hold.Key == p.LockId ? e.Text + " Use pause or set_breakpoints to stop it again."
        : st.Enabled ? "Someone else is stepping this slot, so you can't." : $"Slot {slot} isn't held by you. Use pause or set_breakpoints first.";

    /// <summary>Waits until the program is stopped at a pause later than <paramref name="after"/>. False when the time ran out or stepping ended.</summary>
    private static async Task<bool> WaitForPause(SignalStepper st, long after, int waitMs)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (st.Paused is { } p && p.Step > after) return true;
            if (!st.Enabled || sw.ElapsedMilliseconds >= waitMs) return false;
            await Task.Delay(10);
        }
    }

    private static object PauseDto(StepPause x) => new
    {
        step = x.Step, time = x.Time, signal = x.Signal, kind = AutoPanel.KindName(x.Kind), value = TraceRow.Normalize(x.Kind.ToString(), x.Value),
        source = x.Source, via = x.Symbol, cause = x.Cause, stoppedBy = x.Reason
    };

    private object StepReport(int slot, Principal p, long? passedFrom = null, IReadOnlyList<string>? unknown = null)
    {
        var st = P.Slot(slot).Stepper;
        var x = st.Snapshot();
        var mine = x.Hold?.Key == p.LockId;
        var state = x.Paused != null ? "paused" : x.Enabled ? "armed" : "running";
        var ended = x.Hold == null && st.LastHoldEnd is { } e && e.Hold.Key == p.LockId ? e : null;
        return new
        {
            slot, state,
            message = state switch
            {
                "paused" => $"Stopped at step {x.Paused!.Step}. The room stays frozen until you step or resume.",
                "armed" => x.OnlyBreakSignals ? "Running. It stops at the next breakpoint." : "Running. It stops at the next signal change.",
                _ => "Running freely."
            },
            paused = x.Paused is { } pause ? PauseDto(pause) : null,
            letThrough = passedFrom is { } f ? st.RecentSteps.Where(r => r.Pause.Step >= f && r.Pause.Step != x.Paused?.Step).Select(r => PauseDto(r.Pause)).ToList() : null,
            heldBy = !x.Enabled ? null : mine ? "you" : x.Hold?.By ?? "a person in the debugger window",
            resumesByItselfAt = x.Hold?.Until, autoResumeSeconds = x.Hold?.Seconds,
            breakSignals = x.BreakSignals, conditions = x.Conditions,
            unknownSignals = unknown is { Count: > 0 } ? unknown : null,
            lastHoldEnded = ended == null ? null : new { at = ended.At, why = ended.Why, text = ended.Text }
        };
    }

    /// <summary>The values at a point: a pause, a change, a time, or so many pauses back. Read-only, but it counts as a sign of life from the holder.</summary>
    private object HistoryAt(int slot, long? step, long? seq, DateTimeOffset? time, int? back, string? search, int max)
    {
        var s = P.Slot(slot);
        if (s.Runtime == null) throw new McpException($"Slot {slot} has no program.");
        var j = StateOf(s).Journal;
        var started = j.Touch();
        if (Principal.Current is { } p && MayHold(p, s)) s.Stepper.RenewHold(p.LockId);
        var pauses = s.Stepper.RecentSteps;
        if (back is { } b)
        {
            // Back counts from the pause the program is at, or from now when it runs.
            var from = s.Stepper.Paused is { } cur && pauses.Count > 0 && pauses[^1].Pause.Step == cur.Step ? pauses.Count - 1 : pauses.Count;
            if (from - b < 0) throw new McpException(from == 0 ? "There is no earlier pause to go back to." : $"There are only {from} earlier pauses.");
            step = pauses[from - b].Pause.Step;
        }
        var entries = j.Read();
        long point;
        if (step is { } n)
        {
            var hit = pauses.FirstOrDefault(x => x.Pause.Step == n);
            if (hit.Pause == null) throw new McpException($"There is no pause number {n} (the last {SignalStepper.KeptSteps} are kept).");
            point = entries.FirstOrDefault(x => ReferenceEquals(x.Event, hit.Event))?.Seq ?? throw new McpException($"OpenVP wasn't recording at step {n}, or it was too long ago.");
        }
        else if (time is { } t)
        {
            if (j.Since is { } since && t < since) throw new McpException(started ? "Recording started with this call, so there is no history yet." : $"Recording started at {since:O}; there is nothing earlier.");
            point = entries.LastOrDefault(x => x.Event.Time <= t)?.Seq ?? j.EarliestPoint;
        }
        else point = seq!.Value;

        var values = j.ValuesAt(point) ?? throw new McpException(started ? "Recording started with this call, so there is no history yet."
            : $"Change {point} isn't kept: OpenVP has this program from {j.EarliestPoint} to {j.Mark - 1}.");
        var list = values.Where(v => string.IsNullOrWhiteSpace(search) ? v.Differs : SignalExplain.Matches(v.Signal, search)).ToList();
        var change = entries.FirstOrDefault(x => x.Seq == point);
        return new
        {
            slot, seq = point, step = pauses.FirstOrDefault(x => change != null && ReferenceEquals(x.Event, change.Event)).Pause?.Step,
            change = change == null ? null : new { time = change.Event.Time, signal = change.Event.Signal, value = TraceRow.Normalize(change.Event.Kind.ToString(), change.Event.Value), source = change.Event.Source, via = change.Event.Symbol, cause = change.Event.Cause },
            changesSince = Math.Max(0, j.Mark - 1 - point), differentNow = values.Count(v => v.Differs), matched = list.Count, truncated = list.Count > max,
            signals = list.Take(max).Select(v => new
            {
                name = v.Signal, kind = AutoPanel.KindName(v.Kind), then = v.Known ? TraceRow.Normalize(v.Kind.ToString(), v.Then!) : null,
                now = TraceRow.Normalize(v.Kind.ToString(), v.Now), unknown = v.Known ? (bool?)null : true
            }).ToList()
        };
    }
}
