using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Page navigation of the real loaded panel project over MCP: which page shows, which subpages are over it, and what a person sees on it
/// now, read from the program's feedback by <see cref="PanelPages"/>; and waiting for a page to show after a press.
/// </summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "get_panel_page", Title = "Get the panel's current page", ReadOnly = true, Idempotent = true)]
    [Description("Shows the slot's real loaded panel project (smart graphics: .vtz, .c3p, .openvp-sg.json) the way a person standing at the panel sees it now: the page showing (the page whose page-flip join the program drives high), the subpages visible over it (visibility join high), every page and subpage with its join and state, and the controls on screen (id, label, type, and what each shows: on, level, text; enabled false when its enable join is low). Controls hidden by their visibility join are left out and counted. Pass a control's id or label to press_panel_button or set_panel_control; after pressing one that changes page, call wait_for_panel_page. A CH5 project (.ch5z) can't be read this way.")]
    public object GetPanelPage(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID, two hex digits (e.g. 03). Leave out when the slot has only one panel project (list_panels shows them).")] string? ipId = null)
    {
        bridge.Require(Perm.View, slot);
        var (proj, device) = PagesProject(slot, ipId);
        var sg = proj.Project!;
        var view = PanelPages.Current(sg, device);
        var showing = PanelUi.Controls(sg).Where(c => view.IsShowing(c.PageIndex)).ToList();
        var visible = new List<object>();
        var hidden = new List<string>();
        foreach (var c in showing)
        {
            var st = PanelUi.State(device, c);
            if (st.Visible == false) { hidden.Add(c.Id); continue; }
            visible.Add(new
            {
                id = c.Id, label = c.Label, type = c.Type, page = c.PageName, touchable = PanelUi.Touchable(c),
                on = st.On, level = st.Level, text = st.Text, enabled = st.Enabled,
                items = st.Items?.Select(i => new { number = i.Number, text = i.Text, on = i.On })
            });
        }
        var notes = view.Notes.ToList();
        if (device == null) notes.Insert(0, NoDeviceNote(slot, proj.IpId));
        if (hidden.Count > 0) notes.Add($"{hidden.Count} control{(hidden.Count > 1 ? "s are" : " is")} hidden by a visibility join that is low: {string.Join(", ", hidden.Take(30))}.");
        return new
        {
            slot, ipId = $"{proj.IpId:X2}", panel = proj.Name, programDevice = device != null,
            currentPage = view.CurrentPage is { } cp ? PageDto(cp) : null,
            visibleSubpages = view.VisibleSubpages.Select(PageDto),
            pages = view.Pages.Select(PageDto),
            controls = visible,
            hiddenControls = hidden.Count,
            notes,
        };
    }

    [McpServerTool(Name = "wait_for_panel_page", Title = "Wait for a panel page to show", ReadOnly = true)]
    [Description("Waits until a page of the slot's real loaded panel project shows (its page-flip join goes high) or a subpage becomes visible (its visibility join goes high), and returns how long that took and what the panel shows then. Use it after press_panel_button on a button that should change page, instead of guessing a delay. Fails after timeoutMs, saying which page shows instead. Returns at once when the page already shows.")]
    public async Task<object> WaitForPanelPage(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The page or subpage: its name (as get_panel_page lists it) or its number (1-based).")] string page,
        [Description("The panel's IP ID, two hex digits (e.g. 03). Leave out when the slot has only one panel project.")] string? ipId = null,
        [Description("How long to wait, in ms (default 3000, at most 60000).")] int timeoutMs = 3000)
    {
        bridge.Require(Perm.View, slot);
        var (proj, device) = PagesProject(slot, ipId);
        var sg = proj.Project!;
        int index;
        try { index = PanelUi.ResolvePage(sg, page ?? ""); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
        var target = sg.Pages[index];
        if (target.Join == 0 && (target.Kind == "subpage" || sg.Pages.Any(p => p.Kind != "subpage" && p.Join != 0)))
            throw new McpException($"{(target.Kind == "subpage" ? "Subpage" : "Page")} \"{target.Name}\" has no {(target.Kind == "subpage" ? "visibility" : "page-flip")} join in the project, so OpenVP can't tell when it shows.");
        var timeout = Math.Clamp(timeoutMs, 0, 60_000);
        var sw = Stopwatch.StartNew();
        while (true)
        {
            // The device can appear once the program starts, so look it up again each time.
            device ??= P.Slot(slot).FindPanelDevice(proj.IpId);
            var view = PanelPages.Current(sg, device);
            if (view.IsShowing(index))
                return new
                {
                    slot, ipId = $"{proj.IpId:X2}", page = target.Name, kind = target.Kind, showing = true, waitedMs = sw.ElapsedMilliseconds,
                    currentPage = view.CurrentPage?.Name, visibleSubpages = view.VisibleSubpages.Select(s => s.Name),
                };
            if (sw.ElapsedMilliseconds >= timeout)
                throw new McpException($"{(target.Kind == "subpage" ? "Subpage" : "Page")} \"{target.Name}\" (join d{target.Join}) didn't show within {timeout} ms; the panel shows {view.Describe()}." +
                    (device == null ? " " + NoDeviceNote(slot, proj.IpId) : " Check the press reached the program (get_panel_page, explain_signal on the join) or wait longer."));
            await Task.Delay(25);
        }
    }

    private (PanelUiProject Project, JoinDevice? Device) PagesProject(int slot, string? ipId)
    {
        PanelUiProject proj;
        try { proj = PanelUi.FindSmartGraphics(P, slot, ipId); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
        return (proj, P.Slot(slot).FindPanelDevice(proj.IpId));
    }

    private static string NoDeviceNote(int slot, uint ipId) =>
        $"The program in slot {slot} has no device at IP ID {ipId:X2} (or isn't running), so every join reads as low. Check the program creates a panel at that IP ID and is running (get_slot).";

    private static object PageDto(PanelPageState p) => new
    {
        number = p.Number, name = p.Name, kind = p.Kind, join = p.Join == 0 ? null : $"d{p.Join}",
        state = p.High switch { true => "high", false => "low", null => (string?)null }, showing = p.Showing
    };
}
