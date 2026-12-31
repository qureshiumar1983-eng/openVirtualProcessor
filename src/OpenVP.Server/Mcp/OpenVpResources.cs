using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Read-only MCP resources: the same views as the read tools (list_slots, get_slot, read_log, read_signals, list_controls,
/// get_exceptions), as JSON a client can attach to a conversation. Each one runs the tool itself, so it checks the same
/// View permission and slot access, and shows the same thing. The panel resources describe the real panel projects loaded for a slot
/// (<see cref="PanelUi"/>): which ones there are, and one project's pages and controls as text with what they show now.
/// </summary>
[McpServerResourceType]
public sealed class OpenVpResources(McpBridge bridge, IHttpContextAccessor http)
{
    private const string Json = "application/json";
    private const string Text = "text/plain";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private OpenVpTools Tools => new(bridge, http);
    private static string Out(object value) => JsonSerializer.Serialize(value, Options);

    [McpServerResource(UriTemplate = "openvp://guide", Name = "guide", Title = "Guide to the tools", MimeType = Text)]
    [Description("How to use OpenVP's tools, group by group: testing, panels, devices, debugging, room health, repairs and upkeep.")]
    public string Guide() { bridge.Require(Perm.View); return McpGuide.Text; }

    [McpServerResource(UriTemplate = "openvp://slots", Name = "slots", Title = "Slots", MimeType = Json)]
    [Description("Every slot you may see: state, program, whether MCP tools may change it (aiTesting), and its devices. Same as list_slots.")]
    public string Slots() => Out(Tools.ListSlots());

    [McpServerResource(UriTemplate = McpNotifications.Alerts, Name = "alerts", Title = "Alerts", MimeType = Json)]
    [Description("The alerts that are active now and the latest earlier ones. Same as list_alerts. A client that can subscribe is told when there is a new one.")]
    public string Alerts() => Out(Tools.ListAlerts());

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
    [Description("Exceptions the slot's program threw and nothing caught, newest first. Same as get_exceptions. A client that can subscribe is told when there is a new one.")]
    public string Exceptions([Description("Slot number, 1-based.")] int slot) => Out(Tools.GetExceptions(slot));

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/panels", Name = "slot_panels", Title = "Slot panel projects", MimeType = Json)]
    [Description("The real panel projects (.vtz, .c3p, .openvp-sg.json, .ch5z) loaded for the slot, by IP ID: kind, name, pages, how many controls, and whether the program has a panel device there.")]
    public string Panels([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var s = bridge.Processor.Slot(slot);
        var list = PanelUi.ForSlot(bridge.Processor, slot).Select(p =>
        {
            var controls = p.Project is { } sg ? PanelUi.Controls(sg) : null;
            return new
            {
                ipId = p.IpId.ToString("X2"),
                kind = p.Kind,
                name = p.Name,
                deviceInProgram = s.FindPanelDevice(p.IpId) != null,
                pages = p.Project?.Pages.Select((pg, i) => new { number = i + 1, name = pg.Name, kind = pg.Kind, join = pg.Join == 0 ? null : (pg.Kind == "subpage" ? "visibility d" : "page flip d") + pg.Join }),
                controls = controls?.Count,
                touchable = controls?.Count(PanelUi.Touchable),
                resource = p.IsSmartGraphics ? $"openvp://slot/{slot}/panel/{p.IpId:X2}" : null,
                note = p.IsSmartGraphics ? null : "A CH5 project is a web app whose controls OpenVP can't list; use list_controls / press_button with its joins."
            };
        }).ToList();
        return Out(new
        {
            slot,
            panels = list,
            message = list.Count == 0
                ? $"Slot {slot} has no panel project loaded. Load a .vtz, .c3p, .openvp-sg.json or .ch5z for an IP ID first (load_panel, or Panels in the web console); until then list_controls shows a generated panel built from the program's signals."
                : "Read openvp://slot/" + slot + "/panel/{ipId} for a project's controls, or call list_panel_controls / press_panel_button."
        });
    }

    [McpServerResource(UriTemplate = "openvp://slot/{slot}/panel/{ipId}", Name = "slot_panel", Title = "Slot panel project controls", MimeType = Text)]
    [Description("One loaded panel project (smart graphics) as text: every page and control as the designer drew it, with the label and what it shows now (on/off, level, text) from the program's feedback.")]
    public string Panel([Description("Slot number, 1-based.")] int slot, [Description("The panel's IP ID, two hex digits (e.g. 03).")] string ipId)
    {
        bridge.Require(Perm.View, slot);
        PanelUiProject p;
        try { p = PanelUi.FindSmartGraphics(bridge.Processor, slot, ipId); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
        var dev = bridge.Processor.Slot(slot).FindPanelDevice(p.IpId);
        var text = $"Slot {slot}, IP ID {p.IpId:X2}. " + PanelText.FromSmartGraphics(p.Project!, k => dev?.GetFeedback(k));
        if (dev == null) text += $"\n(The program doesn't have a device at IP ID {p.IpId:X2}, so no feedback is shown and presses would go nowhere.)";
        return text + "\nControl ids (p{page}.{n}) and joins: list_panel_controls. Press or set: press_panel_button / set_panel_control.";
    }
}
