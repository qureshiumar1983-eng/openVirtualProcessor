using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>The panel wiring check over MCP: the loaded panel project against the slot's program (<see cref="PanelWiring"/>).</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "check_panel_wiring", Title = "Check panel wiring", ReadOnly = true, Idempotent = true)]
    [Description("Compares the real panel project loaded for a slot (smart graphics: .vtz, .c3p, .openvp-sg.json) with the program, join by join, without pressing anything. Reports deadControls (a button, slider or text entry whose press/value join the program never reads), missingFeedback (feedback, levels, text, visibility, enable or page joins the panel shows but the program never drives), unusedProgramJoins (joins the program reads or drives on that device that no panel object uses: a missing button or a wrong join number), smartObjects (object IDs only one side knows) and ok (controls that are fully wired). Each finding has the control id and label (pass to press_panel_button / get_panel_control), page, join, what's wrong, a suggestion and, for near misses, a hint such as 'off by one?'. confidence says how complete the program side is: high for SIMPL Windows and compiled programs (read from the wiring), medium for SIMPL# (found in the program's code), low when only feedback the program has set so far is known; notes say what is and isn't covered. Load the panel first (load_panel); confirm a suspect finding by pressing the control.")]
    public object CheckPanelWiring(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID, two hex digits (03). Leave out when the slot has only one panel project.")] string? ipId = null)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        try
        {
            var proj = PanelUi.FindSmartGraphics(P, slot, ipId);
            return PanelWiring.Check(s, proj.IpId, proj.Project!);
        }
        catch (PanelUiException e) { throw new McpException(e.Message); }
    }
}
