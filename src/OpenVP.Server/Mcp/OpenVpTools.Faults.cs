using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Fault injection: make a device simulator or an EISC link misbehave (go offline, answer late, drop or garble replies, hang up,
/// refuse connections, lose the link), to test that a program retries, times out, shows "offline" and doesn't throw. The faults
/// live in <see cref="SimFaultSet"/> (per simulator) and <see cref="IntersystemBus"/> (EISC links); they are runtime state only.
/// </summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "inject_fault", Title = "Inject a fault", Destructive = true)]
    [Description("Makes a device simulator or an EISC link misbehave, to test how the program copes with failure (retries, timeouts, offline feedback, no exceptions). " +
        "Target a simulator by id or name (see the slot's simulators in the web console's Devices page, or list_faults), or an EISC by its IP ID as 'eisc:XX'. " +
        "Simulator kinds: 'offline' (no replies, input ignored; a TCP simulator also drops new connections, existing ones go silent), " +
        "'delay' (delayMs extra on every reply, plus up to jitterMs at random), 'drop' (drop percent% of replies; give a seed to drop the same ones each run), " +
        "'garbage' (mode 'replace' sends text instead, 'corrupt' changes random characters, 'truncate' cuts replies in half; percent% of replies), " +
        "'disconnect' (closes the TCP/UDP clients connected now, once: a SIMPL# TCPClient sees BROKEN_REMOTELY), " +
        "'refuse_connections' (a TCP simulator stops listening, so connecting fails; it listens again on the same port when cleared). " +
        "EISC kind: 'down' (the EISC's links to other slots and any remote EISC link on it go offline and stop carrying joins; when brought back up both sides resync). " +
        "A fault of the same kind replaces the previous one; several kinds can be active at once. With durationMs the fault clears itself after that time. " +
        "Faults are not saved; clear_faults removes them and resetting a simulator's state clears its faults. Returns the target's active faults.")]
    public object InjectFault(
        [Description("Slot number, 1-based.")] int slot,
        [Description("A simulator id or name, or 'eisc:XX' for the EISC with IP ID XX (hex) in this slot.")] string target,
        [Description("offline, delay, drop, garbage, disconnect or refuse_connections for a simulator; down for an EISC.")] string kind,
        [Description("For delay: extra milliseconds on every reply (0-60000).")] int delayMs = 0,
        [Description("For delay: up to this many more milliseconds at random on each reply (0-60000).")] int jitterMs = 0,
        [Description("For drop and garbage: how many replies in a hundred are hit (default 100).")] int percent = 100,
        [Description("For drop, garbage and delay jitter: a random seed, so the same replies are hit on every run.")] int? seed = null,
        [Description("For garbage: replace, corrupt or truncate (default replace when text is given, else corrupt).")] string? mode = null,
        [Description("For garbage in replace mode: what to send instead; escapes like \\r and \\x02 work.")] string? text = null,
        [Description("Clear the fault by itself after this many milliseconds (leave out to keep it until clear_faults).")] int? durationMs = null)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var s = P.Slot(slot);
        var k = (kind ?? "").Trim().ToLowerInvariant();
        try
        {
            if (TryEisc(target, out var ipId))
            {
                if (k is not ("down" or "offline" or "disconnect"))
                    throw new McpException("An EISC fault's kind is 'down' (use clear_faults to bring it back up).");
                var f = P.Bus.TakeDown(slot, ipId, durationMs);
                bridge.Note?.Invoke("fault", $"Took EISC {ipId:X2} of slot {slot} down{For(durationMs)} (MCP)", slot);
                return EiscDto(s, f);
            }
            var h = Sim(s, target);
            if (SimFaultSet.NormalizeKind(k) == SimFaultSet.Disconnect)
            {
                var n = h.DisconnectClients();
                bridge.Note?.Invoke("fault", $"Disconnected {n} client{(n == 1 ? "" : "s")} of the simulator “{h.Def.Name}” in slot {slot} (MCP)", slot);
                return new { slot, target = h.Def.Id, type = "simulator", name = h.Def.Name, disconnected = n, faults = h.Faults.Describe() };
            }
            var injected = h.Faults.Inject(new SimFault(k, delayMs, jitterMs, percent, seed, mode ?? "", text ?? ""), durationMs);
            bridge.Note?.Invoke("fault", $"Injected {injected.Describe()} on the simulator “{h.Def.Name}” in slot {slot}{For(durationMs)} (MCP)", slot);
            return new
            {
                slot, target = h.Def.Id, type = "simulator", name = h.Def.Name, kind = h.Def.Kind, injected = SimFaultSet.Dto(injected), faults = h.Faults.Describe(),
                note = h.Def.Kind == "com" && injected.Kind == SimFaultSet.RefuseConnections ? "A COM simulator has no connections to refuse; this fault does nothing on it. Use offline." : null
            };
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "clear_faults", Title = "Clear faults", Idempotent = true, Destructive = true)]
    [Description("Removes injected faults: one kind on one target, every fault on one target, or (with no target) every fault in the slot, simulators and EISC links. " +
        "A TCP simulator that was refusing connections listens again; an EISC that was down links again and both sides resync. Returns how many were cleared.")]
    public object ClearFaults(
        [Description("Slot number, 1-based.")] int slot,
        [Description("A simulator id or name, or 'eisc:XX'. Leave out for everything in the slot.")] string? target = null,
        [Description("Only this kind (offline, delay, drop, garbage, refuse_connections). Leave out for every kind.")] string? kind = null)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var s = P.Slot(slot);
        try
        {
            int cleared;
            string what;
            if (string.IsNullOrWhiteSpace(target))
            {
                var down = kind?.Trim().Equals("down", StringComparison.OrdinalIgnoreCase) == true;
                cleared = down ? 0 : s.Io.Simulators.All.Sum(h => h.Faults.Clear(kind));
                if (kind == null || down) cleared += P.Bus.BringUpAll(slot);
                what = $"slot {slot}";
            }
            else if (TryEisc(target, out var ipId))
            {
                cleared = P.Bus.BringUp(slot, ipId) ? 1 : 0;
                what = $"EISC {ipId:X2} of slot {slot}";
            }
            else
            {
                var h = Sim(s, target);
                cleared = h.Faults.Clear(kind);
                what = $"the simulator “{h.Def.Name}” in slot {slot}";
            }
            if (cleared > 0) bridge.Note?.Invoke("fault", $"Cleared {cleared} fault{(cleared == 1 ? "" : "s")} on {what} (MCP)", slot);
            return new { slot, cleared, remaining = Faults(s) };
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "list_faults", Title = "List faults", ReadOnly = true, Idempotent = true)]
    [Description("Lists the injected faults that are active, per slot: each simulator with faults (id, name, kind of simulator, and each fault with its values, since and until) and each EISC held down. " +
        "Also lists every simulator of the slot with its id, so you can pick a target for inject_fault. Without a slot: every slot you may see.")]
    public object ListFaults([Description("Slot number, 1-based; leave out for every slot.")] int? slot = null)
    {
        var p = bridge.Require(Perm.View, slot);
        var slots = slot is { } n ? [P.Slot(n)] : P.Slots.Where(x => p.CanSlot(x.Number)).ToList();
        return slots.Select(s => new
        {
            slot = s.Number,
            faults = Faults(s),
            simulators = s.Io.Simulators.All.Select(h => new { id = h.Def.Id, name = h.Def.Name, kind = h.Def.Kind, attachedTo = h.Def.Kind == "com" ? h.Def.Com : $"127.0.0.1:{h.ListenPort}", faults = h.Faults.Active.Count }),
        }).Where(x => slot != null || x.faults.Count > 0 || x.simulators.Any()).ToList();
    }

    // ------------------------------------------------------------------ helpers

    private List<object> Faults(ProgramSlot s) =>
        s.Io.Simulators.All.Where(h => h.Faults.Any)
            .Select(h => (object)new { target = h.Def.Id, type = "simulator", name = h.Def.Name, kind = h.Def.Kind, faults = h.Faults.Describe() })
            .Concat(P.Bus.Faults.Where(f => f.Slot == s.Number).Select(f => EiscDto(s, f)))
            .ToList();

    private static object EiscDto(ProgramSlot s, EiscFault f)
    {
        var dev = s.FindDevice(f.IpId);
        return new
        {
            target = $"eisc:{f.IpId:X2}", type = "eisc", name = dev == null ? $"EISC {f.IpId:X2} (not registered yet)" : $"EISC {f.IpId:X2}",
            faults = new[] { new { kind = "down", description = "links held down", since = f.Since.ToString("O", CultureInfo.InvariantCulture), until = f.Until?.ToString("O", CultureInfo.InvariantCulture) } },
            online = dev?.Online
        };
    }

    private static SimHost Sim(ProgramSlot s, string? target)
    {
        var t = (target ?? "").Trim();
        if (t.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) t = t[4..];
        if (t.Length == 0) throw new McpException("Give a target: a simulator id or name, or 'eisc:XX'.");
        if (s.Io.Simulators.Find(t) is { } h) return h;
        var all = s.Io.Simulators.All;
        throw new McpException(all.Count == 0
            ? $"Slot {s.Number} has no simulators. Add one in the web console (Tools → Devices) first."
            : $"Slot {s.Number} has no simulator \"{t}\". Its simulators: {string.Join(", ", all.Select(x => $"{x.Def.Id} ({x.Def.Name})"))}.");
    }

    /// <summary>'eisc:1A', 'eisc 1A', 'EISC-1A' or 'eisc:0x1A'.</summary>
    private static bool TryEisc(string? target, out uint ipId)
    {
        ipId = 0;
        var t = (target ?? "").Trim();
        if (!t.StartsWith("eisc", StringComparison.OrdinalIgnoreCase)) return false;
        var strict = t.StartsWith("eisc:", StringComparison.OrdinalIgnoreCase);
        t = t[4..].TrimStart(':', ' ', '-', '/');
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        if (uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ipId) && ipId is > 0 and <= 0xFE) return true;
        if (strict) throw new McpException("An EISC target is 'eisc:XX' with its IP ID in hex, 01 to FE.");
        return false; // a simulator whose name starts with "eisc"
    }

    private static string For(int? durationMs) => durationMs is { } d ? $" for {d} ms" : "";
}
