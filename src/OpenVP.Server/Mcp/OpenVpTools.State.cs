using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Runtime-state snapshots: put a running slot back to a known point between tests (see <see cref="SlotStateStore"/>).</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "snapshot_state", Title = "Snapshot the running state", Destructive = true)]
    [Description("Saves the slot's running state under a name, so restore_state can put it back before each test: every device input join (what panels and EISCs last sent), every named signal value, the NVRAM and User files (plus nvram.json, where SIMPL Windows keeps permanent values), and each device simulator's state. Kept in memory until OpenVP restarts; save=true also writes it to data/programNN/state/<name>.json. This is not the console's program-file Snapshot (that is for roll back).")]
    public object SnapshotState(
        [Description("Slot number, 1-based.")] int slot,
        [Description("A name for the snapshot, e.g. 'idle' or 'projector-on': letters, digits, '_', '-', '.'. An existing snapshot of that name is replaced.")] string name,
        [Description("Also save it to disk so it survives a restart of OpenVP (default false).")] bool save = false)
    {
        bridge.Require(Perm.Snapshot, slot);
        var s = P.Slot(slot);
        if (s.Runtime == null) throw new McpException($"Slot {slot} has no program. Load one with load_program.");
        SlotStateSnapshot snap;
        try { snap = bridge.States.Take(s, (name ?? "").Trim(), save); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new McpException(e.Message); }
        bridge.Note?.Invoke("snapshot", $"Saved runtime state '{snap.Name}' of slot {slot} (MCP)", slot);
        return new
        {
            name = snap.Name, slot, program = snap.Program, time = snap.Time, saved = save,
            inputs = snap.Inputs.Count, signals = snap.Signals.Count, files = snap.Files.Count, fileBytes = snap.FileBytes,
            simulators = snap.Simulators.Count, skippedFiles = snap.SkippedFiles
        };
    }

    [McpServerTool(Name = "list_state_snapshots", Title = "List state snapshots", ReadOnly = true, Idempotent = true)]
    [Description("The slot's runtime-state snapshots (from snapshot_state), newest first: name, time, program, counts, and whether it is saved to disk.")]
    public object ListStateSnapshots([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        return bridge.States.List(slot);
    }

    [McpServerTool(Name = "delete_state_snapshot", Title = "Delete a state snapshot", Destructive = true, Idempotent = true)]
    [Description("Forgets a runtime-state snapshot, in memory and on disk.")]
    public object DeleteStateSnapshot([Description("Slot number, 1-based.")] int slot, [Description("The snapshot's name.")] string name)
    {
        bridge.Require(Perm.Snapshot, slot);
        bool had;
        try { had = bridge.States.Delete(slot, (name ?? "").Trim()); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
        if (!had) throw new McpException($"Slot {slot} has no state snapshot \"{name}\". See list_state_snapshots.");
        bridge.Note?.Invoke("snapshot.delete", $"Deleted runtime state '{name}' of slot {slot} (MCP)", slot);
        return new { deleted = name, slot };
    }

    [McpServerTool(Name = "restore_state", Title = "Restore a state snapshot", Destructive = true)]
    [Description("Puts a slot back to a state saved with snapshot_state, and says exactly what was and wasn't put back. mode 'live' (default) keeps the program running: it writes the NVRAM and User files back, sets simulator state, drives each device input back to its saved value as a panel would, then forces the named signals that still differ. A forced signal doesn't change a logic symbol's own memory (a toggle, interlock or counter), nor SIMPL+ or SIMPL# variables, so a later press can act on the old memory. mode 'reload' restarts the program from its file with the saved files (including nvram.json) in place, then sets simulators and re-drives inputs: everything the program builds from files and inputs comes back, and memory-only state starts fresh. Check 'differences' in the result: the signals that still don't match the snapshot.")]
    public async Task<object> RestoreState(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The snapshot's name from list_state_snapshots.")] string name,
        [Description("'live' (default) or 'reload'.")] string mode = "live",
        [Description("Put the NVRAM and User files back (default true). Files added since are removed.")] bool files = true,
        [Description("Put device simulator state back (default true).")] bool simulators = true,
        [Description("Force named signals that still differ after the inputs are restored. Default: true for live, false for reload.")] bool? signals = null,
        [Description("How long to let the program settle after inputs and forces, in ms (default 300).")] int settleMs = 300)
    {
        var m = (mode ?? "live").Trim().ToLowerInvariant();
        if (m is not ("live" or "reload")) throw new McpException("mode must be live or reload.");
        var p = bridge.Require(Perm.Signal, slot, locks: true);
        if (m == "reload") bridge.Require(Perm.Operate, slot, locks: true);
        var snap = bridge.States.Get(slot, (name ?? "").Trim()) ?? throw new McpException($"Slot {slot} has no state snapshot \"{name}\". See list_state_snapshots.");
        if (files && snap.Files.Count > 0 && !p.Has(Perm.Files)) throw new McpException("Restoring files needs the Files permission. Pass files=false to leave them.");
        if (simulators && snap.Simulators.Count > 0 && !p.Has(Perm.Simulator)) throw new McpException("Restoring simulator state needs the Simulator permission. Pass simulators=false to leave it.");
        var s = P.Slot(slot);
        if (s.Runtime == null) throw new McpException($"Slot {slot} has no program. Load one with load_program.");
        var settle = Math.Clamp(settleMs, 0, 10_000);
        var r = new StateRestoreReport { Mode = m };
        if (!string.Equals(snap.Program, s.Runtime.ProgramName, StringComparison.Ordinal))
        {
            r.ProgramMatches = false;
            r.ProgramNote = $"The snapshot was taken of '{snap.Program}', the slot now runs '{s.Runtime.ProgramName}'. Joins and signals are matched by name and number.";
        }
        try
        {
            if (m == "reload")
            {
                void Between() { if (files) SlotStateStore.RestoreFiles(s, snap, includeRuntimeStore: true, r); }
                if (bridge.RestartWith is { } restart) await restart(slot, Between);
                else SlotStateStore.Reload(P, slot, Between);
                if (s.State != SlotState.Running) throw new McpException($"The program didn't start again: {s.State}{(s.LastError is { } e ? " (" + e + ")" : "")}.");
                SlotStateStore.Settle(s, settle);
            }
            else
            {
                if (s.State != SlotState.Running) throw new McpException($"The program in slot {slot} is {s.State}. Start it with control_slot, or use mode reload.");
                if (files) SlotStateStore.RestoreFiles(s, snap, includeRuntimeStore: false, r);
            }
            r.FilesSkipped = !files;
            if (simulators) SlotStateStore.RestoreSimulators(s, snap, r); else r.SimulatorsSkipped = true;
            SlotStateStore.RestoreInputs(s, snap, r);
            SlotStateStore.Settle(s, settle);
            if (signals ?? m == "live")
            {
                SlotStateStore.RestoreSignals(s, snap, r);
                SlotStateStore.Settle(s, settle);
            }
            SlotStateStore.Compare(s, snap, r);
        }
        catch (McpException) { throw; }
        catch (Exception e) when (e is InvalidOperationException or IOException or NotSupportedException or TimeoutException) { throw new McpException($"Couldn't restore '{snap.Name}': {e.Message}"); }

        var kind = s.Runtime?.Kind ?? snap.Kind;
        if (m == "live")
        {
            if (snap.Files.Any(f => f.Path == "nvram.json")) r.NotRestored.Add("nvram.json (SIMPL Windows permanent values): the running program holds it in memory, so it is only restored with mode reload.");
            r.NotRestored.Add(kind == "SIMPL#"
                ? "The program's own fields and objects: OpenVP can't set them. Inputs were driven back; use mode reload for a fresh start with the saved files."
                : "Memory inside logic symbols (toggles, interlocks, counters, latches) and SIMPL+ variables: signals were forced to their saved values, but a symbol acts on its own memory next time. Use mode reload for a consistent fresh start.");
            if (files) r.NotRestored.Add("Files are put back on disk; a running program sees them the next time it reads them.");
        }
        else r.NotRestored.Add("The program started afresh: anything it keeps only in memory starts from its start-up values, not the snapshot's.");
        bridge.Note?.Invoke("snapshot.restore", $"Restored runtime state '{snap.Name}' in slot {slot} ({m}) (MCP)", slot);
        return new
        {
            name = snap.Name, slot, mode = m, matched = r.DifferencesTotal == 0, programMatches = r.ProgramMatches, programNote = r.ProgramNote,
            inputsRestored = r.InputsRestored, inputsForMissingDevices = r.InputsMissingDevice,
            signalsForced = r.SignalsForced, signalsRefused = r.SignalsRefused,
            files = r.FilesSkipped ? null : new { written = r.FilesWritten, removed = r.FilesRemoved, failed = r.FilesFailed },
            simulators = r.SimulatorsSkipped ? null : new { restored = r.SimulatorsRestored, missing = r.SimulatorsMissing },
            differences = r.Differences, differencesTotal = r.DifferencesTotal, notRestored = r.NotRestored,
            state = s.State.ToString()
        };
    }
}
