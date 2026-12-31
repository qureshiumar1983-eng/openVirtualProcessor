using System.Collections.Concurrent;
using System.Security.Cryptography;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;
using OpenVP.Core.Setup;

namespace OpenVP.Core.Hub;

/// <summary>
/// The site's end of the fleet board: sums up every slot's room checks, program and devices for the hub. It only reads what OpenVP already knows; it tests nothing and
/// sends nothing to a room. Called on the hub link's own task, never on a slot's thread.
/// </summary>
public sealed class FleetReporter(Processor processor, RoomCheckService checks, RoomModels? rooms = null, AlertEngine? alerts = null, Func<DateTimeOffset>? clock = null, SetupAudit? setup = null)
{
    private static readonly TimeSpan Back = TimeSpan.FromDays(30);
    private readonly ConcurrentDictionary<int, (string Path, int Generation, string? Id)> _ids = new();

    /// <summary>The temporary workaround a slot is running with, or null: the board says so, whatever else is wrong with the room.</summary>
    public Func<int, string?>? WorkingAround { get; init; }

    /// <param name="slots">The slots the hub may see; null means all.</param>
    public FleetReport Build(IReadOnlyList<int>? slots)
    {
        var now = (clock ?? (() => DateTimeOffset.UtcNow))();
        var failures = (alerts?.History(AlertEngine.MaxHistory) ?? []).Where(a => a.Kind == AlertKinds.DeviceSilent && now - a.FirstTime <= Back).GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.Count());
        var list = new List<FleetRoom>();
        foreach (var h in checks.HealthAll())
        {
            if (slots != null && !slots.Contains(h.Slot)) continue;
            var slot = processor.Slot(h.Slot);
            var model = rooms?.Get(h.Slot);
            list.Add(new FleetRoom(h.Slot, First(model?.Name, slot.Name), slot.Runtime?.ProgramName, ProgramId(slot), slot.State.ToString(), h.Status, Around(slot, Reason(slot, h)), h.LastTested, Devices(slot, model, failures), slot.Runtime == null ? null : setup?.Lacks(h.Slot)));
        }
        return new FleetReport(FleetReport.Version, list, setup?.Lacks(null)).Clean();
    }

    private static string? First(params string?[] names) => names.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

    // ------------------------------------------------------------------ why

    /// <summary>The checks' reason for people who don't know the program: how many tests failed and the first one's name, not its step, signal or value.</summary>
    private static string Reason(ProgramSlot slot, SlotHealth h)
    {
        var on = h.Checks.Where(c => c.Enabled).ToList();
        if (on.Count == 0) return "No room check is set up.";
        if ((on.FirstOrDefault(c => c.Status == RoomHealth.Red) ?? on.FirstOrDefault(c => c.Status == RoomHealth.Amber)) is not { } worst) return on.Count == 1 ? "The room check passed." : $"All {on.Count} room checks passed.";
        var name = Plain(slot, worst.Name) ? $"“{worst.Name}”" : "A room check";
        if (worst.Status == RoomHealth.Amber) return $"{name}: {(Plain(slot, worst.Reason) ? worst.Reason : "it couldn't be done, or its result no longer counts.")}";
        if (worst.Kind == RoomCheckRun.Replay) return $"{name}: the program didn't answer the way it did when it was recorded.";
        var tests = worst.Latest?.Tests ?? [];
        var bad = tests.Where(t => t.Status is Testing.TestStatus.Fail or Testing.TestStatus.Error).ToList();
        if (bad.Count == 0) return $"{name} failed: it didn't finish cleanly, so the room may not be back to normal.";
        var first = Plain(slot, bad[0].Name) ? $"{(bad.Count > 1 ? ", first" : "")} “{bad[0].Name}”" : "";
        return $"{name}: {(tests.Count == 1 ? "its test" : $"{bad.Count} of {tests.Count} tests")} failed{(first.Length == 0 ? "" : bad.Count > 1 ? first : ":" + first)}.";
    }

    /// <summary>The reason, with the workaround in front of it when it isn't about that already.</summary>
    private string Around(ProgramSlot slot, string reason)
    {
        if (WorkingAround?.Invoke(slot.Number) is not { } w || reason.Contains(RoomCheckService.WithWorkaround, StringComparison.Ordinal)) return reason;
        return $"{RoomCheckService.WithWorkaround}{(Plain(slot, w) ? ": " + w : "")}. {reason}";
    }

    /// <summary>False when the text names one of the program's signals.</summary>
    private static bool Plain(ProgramSlot slot, string text)
    {
        var words = text.Split(" “”\"'(),;:=".ToCharArray(), StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimEnd('.')).Where(w => w.Length > 1 && w.Any(c => c is '_' or '.' or '$' or '#' or '[' || char.IsDigit(c)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (words.Count == 0) return true;
        if (words.Any(w => w.Contains('_'))) return false;   // a signal of a program that was loaded before, perhaps
        return slot.Runtime?.GetSignals().Any(s => words.Contains(s.Name)) != true;
    }

    // ------------------------------------------------------------------ program

    /// <summary>Which program file is loaded, whatever it is called. The file is read once per load.</summary>
    private string? ProgramId(ProgramSlot slot)
    {
        if (slot.Runtime == null || slot.ProgramPath is not { } path) return null;
        var generation = slot.Generation;
        if (_ids.TryGetValue(slot.Number, out var had) && had.Path == path && had.Generation == generation) return had.Id;
        string? id = null;
        try { using var f = File.OpenRead(path); id = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant()[..12]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _ids[slot.Number] = (path, generation, id);
        return id;
    }

    // ------------------------------------------------------------------ devices

    /// <summary>The watched devices, named by the room model where it has the same port or address, then the model's other confirmed devices.</summary>
    private List<FleetDevice>? Devices(ProgramSlot slot, RoomModel? model, Dictionary<string, int> failures)
    {
        var list = new List<FleetDevice>();
        var known = (model?.DeviceList ?? []).Where(d => d.Origin.Confirmed).ToList();
        foreach (var w in slot.Io.DeviceWatches.All.Where(w => w.Watch.Enabled))
        {
            var d = known.FirstOrDefault(k => SameDevice(slot, w.Watch, k.Connection));
            if (d != null) known.Remove(d);
            // A simulator that answers says nothing about the real device.
            var state = w.AnsweredBy != null ? FleetDevice.Unknown : w.State switch { DeviceWatchState.Healthy => FleetDevice.Answering, DeviceWatchState.NotAnswering => FleetDevice.NotAnswering, _ => FleetDevice.Unknown };
            var name = d?.Name ?? (w.Watch.Name == w.Watch.Target ? w.Watch.Kind == "com" ? "A device on a COM port" : "A device on the network" : w.Watch.Name);
            list.Add(new FleetDevice(name, state, d?.Kind, d?.Maker, d?.Model, state == FleetDevice.NotAnswering ? w.Since : null, failures.GetValueOrDefault(DeviceWatchAlerts.KeyFor(slot.Number, w.Watch.Id))));
        }
        if (known.Count > 0)
        {
            var now = rooms!.State(slot.Number).Devices.ToDictionary(d => d.Id, d => d.Items.FirstOrDefault(i => i.Meaning == RoomMeaning.Online && i.Known)?.Value);
            foreach (var d in known)
                list.Add(new FleetDevice(d.Name, now.GetValueOrDefault(d.Id) switch
                {
                    "online" => FleetDevice.Answering,
                    "offline" when d.Kind != RoomKinds.TouchPanel => FleetDevice.NotAnswering,   // a panel nobody has open is offline, and that isn't a fault
                    _ => FleetDevice.Unknown
                }, d.Kind, d.Maker, d.Model));
        }
        return list.Count == 0 ? null : list.OrderBy(d => d.State == FleetDevice.NotAnswering ? 0 : 1).ToList();
    }

    internal static bool SameDevice(ProgramSlot slot, DeviceWatchDef w, RoomConnection? c)
    {
        if (c == null) return false;
        if (w.Kind == "com") return c.ComPort is { Length: > 0 } p && (p.Equals(w.Target, StringComparison.OrdinalIgnoreCase) || slot.Io.Ports.Find(p) is { } port && ReferenceEquals(port, slot.Io.Ports.Find(w.Target)));
        static string Bare(string s) => s.Trim().Replace("[", "").Replace("]", "");
        return c.Socket is { Length: > 0 } s && Bare(s).Equals(Bare(w.Target), StringComparison.OrdinalIgnoreCase);
    }
}
