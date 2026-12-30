using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Watched devices over MCP: the same <see cref="DeviceWatches"/> as the Watched devices tab and <see cref="DeviceWatchEndpoints"/>.</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "list_watched_devices", Title = "List watched devices", ReadOnly = true, Idempotent = true)]
    [Description("Lists the devices watched in a slot and whether each answers the program: Healthy, NoData (nobody talked to it lately: not a fault, and not healthy), NotAnswering (with reason no-reply or closed), Stopped (the program isn't running) or Off; with the last send, last reply, reply times and connection. answeredBy says when a simulator or redirect answers instead of the real device. suggestions are ports and addresses the program uses that aren't watched yet (watch_device adds one). OpenVP only listens to the program's own traffic; it never polls the device, so to test one, make the program talk to it.")]
    public object ListWatchedDevices([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var w = P.Slot(slot).Io.DeviceWatches;
        return new { slot, watches = w.All.Select(DeviceWatchEndpoints.Dto).ToList(), suggestions = w.Suggest(), loadError = w.LoadError, max = DeviceWatches.MaxPerSlot };
    }

    [McpServerTool(Name = "watch_device", Title = "Watch a device, or change a watch", Destructive = false)]
    [Description("Watches a device the program talks to, and raises the alert device.silent when it stops answering. Adds a watch, or with id changes that one (settings you leave out stay as they are). Saved with the slot. OpenVP never sends anything to the device. Don't watch a device that never replies to anything: it would always be called not answering (see hasAnswered in list_watched_devices' suggestions).")]
    public object WatchDevice(
        [Description("Slot number, 1-based.")] int slot,
        [Description("What the program talks to: a COM port (COM-01 or IP-ID-11/Slot-08/COM-01) or host:port as the program spells it (192.168.1.50:23). Needed for a new watch.")] string? target = null,
        [Description("What people call the device, e.g. Boardroom display. Alerts use it. Default: the target.")] string? name = null,
        [Description("com, tcp or udp. Default: tcp for host:port, else com.")] string? kind = null,
        [Description("How long the device has to answer a send, in ms (default 3000).")] int? replyWithinMs = null,
        [Description("How many sends in a row without an answer mean it isn't answering (default 3).")] int? misses = null,
        [Description("tcp: this long without a connection means it isn't answering, in seconds (default 60, 0 = leave the connection out of it).")] int? closedForSeconds = null,
        [Description("tcp: also count the time after the program itself hung up (default false).")] bool? closedByProgramCounts = null,
        [Description("How many minutes an answer counts as recent before the state goes back to NoData (default 60).")] int? noDataAfterMinutes = null,
        [Description("How bad the alert is: info, warning or critical (default warning).")] string? severity = null,
        [Description("false keeps the watch but turns it off.")] bool? enabled = null,
        [Description("To change a watch: its id or name (see list_watched_devices).")] string? id = null)
    {
        bridge.Require(Perm.Simulator, slot, locks: true);
        var w = P.Slot(slot).Io.DeviceWatches;
        var old = string.IsNullOrWhiteSpace(id) ? null : WatchedDevice(w, slot, id);
        if (old == null && string.IsNullOrWhiteSpace(target)) throw new McpException("Give target: the COM port or host:port to watch. list_watched_devices suggests some.");
        var def = old?.Watch ?? new DeviceWatchDef();
        if (target != null) def.Target = target;
        if (name != null) def.Name = name;
        if (kind != null) def.Kind = kind;
        else if (target != null) def.Kind = NetworkRedirects.ParseEndpoint(target).Port == null ? "com" : def.Kind == "udp" ? "udp" : "tcp";
        if (replyWithinMs is { } r) def.ReplyWithinMs = r;
        if (misses is { } m) def.Misses = m;
        if (closedForSeconds is { } c) def.ClosedForSeconds = c;
        if (closedByProgramCounts is { } cp) def.ClosedByProgramCounts = cp;
        if (noDataAfterMinutes is { } nd) def.NoDataAfterMinutes = nd;
        if (enabled is { } on) def.Enabled = on;
        if (severity != null)
            def.Severity = severity.Trim().ToLowerInvariant() switch
            {
                "info" => AlertSeverity.Info, "warning" => AlertSeverity.Warning, "critical" => AlertSeverity.Critical,
                _ => throw new McpException("severity must be info, warning or critical."),
            };
        try
        {
            var v = (old == null ? w.Add(def) : w.Update(old.Watch.Id, def)) ?? throw new McpException("That watch is gone.");
            bridge.Note?.Invoke(old == null ? "devicewatch.add" : "devicewatch.edit", old == null
                ? $"Started watching “{v.Watch.Name}” ({v.Watch.Target}) in slot {slot} (MCP)"
                : $"Changed the watched device “{v.Watch.Name}” of slot {slot}{(v.Watch.Enabled ? "" : " (off)")} (MCP)", slot);
            return new { slot, added = old == null, device = DeviceWatchEndpoints.Dto(v) };
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "unwatch_device", Title = "Stop watching a device", Destructive = true)]
    [Description("Removes a device watch and its settings; an alert it raised is cleared. To keep the watch but silence it, use watch_device with id and enabled=false.")]
    public object UnwatchDevice([Description("Slot number, 1-based.")] int slot, [Description("The watch's id or name (see list_watched_devices).")] string id)
    {
        bridge.Require(Perm.Simulator, slot, locks: true);
        var w = P.Slot(slot).Io.DeviceWatches;
        var v = WatchedDevice(w, slot, id);
        try { if (!w.Remove(v.Watch.Id)) throw new McpException("That watch is already gone."); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
        bridge.Note?.Invoke("devicewatch.remove", $"Stopped watching “{v.Watch.Name}” in slot {slot} (MCP)", slot);
        return new { slot, deleted = v.Watch.Id, name = v.Watch.Name };
    }

    private static DeviceWatchView WatchedDevice(DeviceWatches w, int slot, string? idOrName)
    {
        var q = (idOrName ?? "").Trim();
        var all = w.All;
        if (all.FirstOrDefault(v => v.Watch.Id == q) is { } byId) return byId;
        var named = all.Where(v => v.Watch.Name.Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return named[0];
        string List(IEnumerable<DeviceWatchView> l) => string.Join(", ", l.Select(v => $"{v.Watch.Name} ({v.Watch.Id}, {v.Watch.Target})"));
        if (named.Count > 1) throw new McpException($"More than one watched device is called \"{q}\". Give the id: {List(named)}.");
        throw new McpException($"Slot {slot} has no watched device \"{q}\"." + (all.Count == 0 ? " It has none." : $" It has: {List(all)}."));
    }
}
