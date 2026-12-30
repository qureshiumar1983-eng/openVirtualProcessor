using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Device error replies in plain words: decoder tables, which ports they are used for, and the faults devices reported (see <see cref="ErrorCodeEndpoints"/>).</summary>
public sealed partial class OpenVpTools
{
    private ErrorTableStore ErrorTables => bridge.ErrorTables ?? throw new McpException("Error decoding isn't available.");
    private DeviceFaultEngine DeviceFaults => bridge.DeviceFaults ?? throw new McpException("Error decoding isn't available.");

    /// <summary>With severities and audiences as words, as in a table.</summary>
    private static JsonElement ErrorJson(object o) => JsonSerializer.SerializeToElement(o, ErrorTableFormat.Json);

    private static T ErrorCall<T>(Func<T> run)
    {
        try { return run(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "list_device_faults", Title = "List device faults", ReadOnly = true, Idempotent = true)]
    [Description("Devices whose error replies are decoded, and their active faults in plain words with what to do (action) and who can do it (audience: user is anyone in the room). status is faults, noKnownError, nothingReceived, noTable or off. noKnownError only means the device reported no known error since OpenVP started: not proof that it is healthy. simulated or fromSimulator true means a device simulator said it, not the real device. problem says why nothing is decoded. Choose what is decoded with decode_port_errors.")]
    public object ListDeviceFaults([Description("Slot number, 1-based; leave out for every slot you may use.")] int? slot = null)
    {
        var p = bridge.Require(Perm.View, slot);
        return ErrorJson(new { devices = DeviceFaults.Devices(slot).Where(d => p.CanSlot(d.Slot)).Select(ErrorCodeEndpoints.DeviceDto) });
    }

    [McpServerTool(Name = "device_fault_history", Title = "Device fault history", ReadOnly = true, Idempotent = true)]
    [Description("The faults one decoded device reported since OpenVP started, newest first: active, cleared (when, and by what) and once (a reply that nothing ever clears), with how often and the device's own reply. At most the last 200 are kept.")]
    public object DeviceFaultHistory(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The device's id or name from list_device_faults.")] string deviceId,
        [Description("At most this many (default 20).")] int limit = 20)
    {
        bridge.Require(Perm.View, slot);
        var l = DecodedDevice(slot, deviceId);
        return ErrorJson(new { slot, id = l.Id, name = l.Name, faults = DeviceFaults.History(slot, l.Id, limit) });
    }

    [McpServerTool(Name = "list_error_tables", Title = "List error tables", ReadOnly = true, Idempotent = true)]
    [Description("The decoder tables that turn a device's error replies into plain words: id, name, what device they are for, where the codes come from (notes) and how many rules. builtIn ones come with OpenVP (PJLink class 1 and the generic simulators) and can't be changed.")]
    public object ListErrorTables()
    {
        bridge.Require(Perm.View);
        return ErrorJson(new { tables = ErrorTables.All.Select(ErrorCodeEndpoints.TableRow) });
    }

    [McpServerTool(Name = "get_error_table", Title = "Get an error table", ReadOnly = true, Idempotent = true)]
    [Description("A whole decoder table as JSON: its terminators, its rules (code, match, title, meaning, action, audience, severity, clearedBy) and its all-clear replies. The same format save_error_table takes, so a built-in table is a good example.")]
    public object GetErrorTable([Description("The table's id from list_error_tables, e.g. pjlink-class1.")] string id)
    {
        bridge.Require(Perm.View);
        return ErrorJson(ErrorTables.Get((id ?? "").Trim().ToLowerInvariant()) ?? throw new McpException($"There's no error table \"{id}\". See list_error_tables."));
    }

    [McpServerTool(Name = "try_error_table", Title = "Try an error table", ReadOnly = true, Idempotent = true)]
    [Description("Decodes pasted device replies without touching anything live. Gives, for each reply, the faults it reports and those it clears, and what would be active at the end. Use a saved table (tableId) or one you are writing (tableJson).")]
    public object TryErrorTable(
        [Description("What the device sent; escapes \\r, \\n and \\xNN work, and a line break ends a reply too. E.g. %1ERST=000010\\r.")] string text,
        [Description("The id of a saved table.")] string? tableId = null,
        [Description("Instead of tableId: a whole table as JSON (see get_error_table).")] string? tableJson = null)
    {
        bridge.Require(Perm.View);
        return ErrorCall(() => ErrorJson(ErrorCodeEndpoints.Try(ErrorTables, tableId, string.IsNullOrWhiteSpace(tableJson) ? null : ErrorTableFormat.Parse(tableJson), text, null)));
    }

    [McpServerTool(Name = "save_error_table", Title = "Save an error table", Destructive = true)]
    [Description("Saves a decoder table for every slot to use, or replaces the one with the same id (which starts the devices that use it afresh). Take the codes only from the device's manual or from what the user gives you; never guess a manufacturer's codes. Put the source in notes. Needs an Admin. Example: {\"name\":\"Example projector\",\"notes\":\"User manual rev. C, page 61\",\"terminators\":[\"\\\\r\"],\"rules\":[{\"code\":\"ERR 04\",\"match\":\"ERR 04\",\"title\":\"Filter clogged\",\"action\":\"Clean the filter.\",\"audience\":\"user\",\"severity\":\"warning\",\"clearedBy\":[{\"match\":\"ERR 00\"}]}]}. Returns the id and warnings about anything odd.")]
    public object SaveErrorTable([Description("The whole table as JSON. Leave the id out for a new table.")] string tableJson)
    {
        var p = bridge.Require(Perm.Admin);
        if (!p.AllSlots) throw new McpException("Your account is limited to some slots, so it can't change a table that every slot shares.");
        return ErrorCall(() =>
        {
            var t = ErrorTableFormat.Parse(tableJson ?? "");
            var replaces = t.Id.Length > 0 && ErrorTables.Get(t.Id) != null;
            // Replacing a table changes the slots that use it, so each of them must allow it.
            foreach (var n in DeviceFaults.UsedBy(t.Id).Select(u => u.Slot).Distinct().ToList()) bridge.Require(Perm.Admin, n, changes: true);
            t = ErrorTables.Save(t);
            bridge.Note?.Invoke(replaces ? "errortable.edit" : "errortable.add", $"{(replaces ? "Changed" : "Added")} the error table “{t.Name}” (MCP)", null);
            return ErrorJson(new { id = t.Id, name = t.Name, rules = t.Rules.Count, replaced = replaces, warnings = ErrorTableFormat.Check(t).Warnings });
        });
    }

    [McpServerTool(Name = "decode_port_errors", Title = "Decode a port's error replies", Destructive = false)]
    [Description("Chooses the error table for a device on one of the slot's COM ports, or at an address the program connects to. From then on its error replies show in list_device_faults and raise alerts. OpenVP only listens: if the program never asks the device for its errors, there is nothing to decode. Saved with the slot. Pass id to change an existing one; what you leave out stays.")]
    public object DecodePortErrors(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The COM port (COM-01, IP-ID-11/Slot-08/COM-01), or the address as the program spells it (192.168.1.50:4352, or only the host for any port). See list_ports.")] string target,
        [Description("The table's id from list_error_tables.")] string tableId,
        [Description("com, tcp or udp (default com).")] string kind = "com",
        [Description("What people call the device, e.g. Boardroom projector.")] string? name = null,
        [Description("The id or name of a decoded device, to change it instead of adding one.")] string? id = null)
    {
        bridge.Require(Perm.Simulator, slot);
        var old = id == null ? null : DecodedDevice(slot, id);
        return ErrorCall(() =>
        {
            if (ErrorTables.Get((tableId ?? "").Trim().ToLowerInvariant()) == null) throw new McpException($"There's no error table \"{tableId}\". See list_error_tables.");
            var links = P.Slot(slot).Io.ErrorTables;
            var l = (old ?? new ErrorTableLink()) with { Kind = kind, Target = target, TableId = tableId!, Name = name ?? old?.Name ?? "" };
            l = old == null ? links.Add(l) : links.Update(old.Id, l) ?? throw new McpException("That device is gone.");
            bridge.Note?.Invoke(old == null ? "errorcodes.add" : "errorcodes.edit", $"Slot {slot}: error replies of “{l.Name}” ({l.Target}) are decoded now (MCP)", slot);
            return ErrorJson(new { device = ErrorCodeEndpoints.DeviceDto(DeviceFaults.Find(slot, l.Id)!) });
        });
    }

    [McpServerTool(Name = "stop_decoding_port", Title = "Stop decoding a port's error replies", Destructive = true)]
    [Description("Stops decoding a device's error replies and forgets its faults and their history. The table stays, and nothing is sent to the device.")]
    public object StopDecodingPort([Description("Slot number, 1-based.")] int slot, [Description("The device's id or name from list_device_faults.")] string deviceId)
    {
        bridge.Require(Perm.Simulator, slot);
        var l = DecodedDevice(slot, deviceId);
        if (!ErrorCall(() => P.Slot(slot).Io.ErrorTables.Remove(l.Id))) throw new McpException("That device is already gone.");
        bridge.Note?.Invoke("errorcodes.remove", $"Slot {slot}: error replies of “{l.Name}” are no longer decoded (MCP)", slot);
        return new { removed = l.Id, name = l.Name };
    }

    private ErrorTableLink DecodedDevice(int slot, string? idOrName)
    {
        var q = (idOrName ?? "").Trim();
        var links = P.Slot(slot).Io.ErrorTables;
        if (links.Find(q) is { } byId) return byId;
        var named = links.All.Where(l => l.Name.Equals(q, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count == 1 ? named[0] : throw new McpException(named.Count > 1 ? $"Several devices are called \"{q}\". Use the id: {string.Join(", ", named.Select(l => $"{l.Id} ({l.Target})"))}."
            : $"Slot {slot} decodes no device \"{q}\"." + (links.All.Count == 0 ? " None is decoded yet: use decode_port_errors." : " It has: " + string.Join(", ", links.All.Select(l => $"{l.Name} ({l.Id})")) + "."));
    }
}
