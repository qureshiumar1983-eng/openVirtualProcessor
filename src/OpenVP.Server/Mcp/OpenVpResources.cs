using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Read-only MCP resources: the same views as the read tools (list_slots, get_slot, read_log, read_signals, list_controls,
/// get_exceptions), as JSON a client can attach to a conversation. Each one runs the tool itself, so it checks the same
/// View permission and slot access, and shows the same thing.
/// </summary>
[McpServerResourceType]
public sealed class OpenVpResources(McpBridge bridge, IHttpContextAccessor http)
{
    private const string Json = "application/json";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private OpenVpTools Tools => new(bridge, http);
    private static string Out(object value) => JsonSerializer.Serialize(value, Options);

    [McpServerResource(UriTemplate = "openvp://slots", Name = "slots", Title = "Slots", MimeType = Json)]
    [Description("Every slot you may see: state, program, whether MCP tools may change it (aiTesting), and its devices. Same as list_slots.")]
    public string Slots() => Out(Tools.ListSlots());

    [McpServerResource(UriTemplate = "openvp://slot/{slot}", Name = "slot", Title = "Slot", MimeType = Json)]
    [Description("One slot as the web console shows it. Same as get_slot.")]
    public string Slot([Description("Slot number, 1-based.")] int slot) => Out(Tools.GetSlot(slot));

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/log", Name = "slot_log", Title = "Slot log", MimeType = Json)]
    [Description("The slot's latest 200 log lines, newest last. Same as read_log.")]
    public string Log([Description("Slot number, 1-based.")] int slot) => Out(Tools.ReadLog(slot, 200));

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/signals", Name = "slot_signals", Title = "Slot signals", MimeType = Json)]
    [Description("The program's signals and their current values (up to 2000). Same as read_signals.")]
    public string Signals([Description("Slot number, 1-based.")] int slot) => Out(Tools.ReadSignals(slot, max: 2000));

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/controls", Name = "slot_controls", Title = "Slot panel controls", MimeType = Json)]
    [Description("Every button, slider and text field on the slot's generated test panel (up to 1000). Same as list_controls.")]
    public string Controls([Description("Slot number, 1-based.")] int slot) => Out(Tools.ListControls(slot, max: 1000));

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/exceptions", Name = "slot_exceptions", Title = "Slot exceptions", MimeType = Json)]
    [Description("Exceptions the slot's program threw and nothing caught, newest first. Same as get_exceptions.")]
    public string Exceptions([Description("Slot number, 1-based.")] int slot) => Out(Tools.GetExceptions(slot));
}
