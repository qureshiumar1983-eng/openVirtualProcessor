using System.Globalization;

namespace OpenVP.Core;

/// <summary>
/// One page or subpage of a panel project and what its join says now. <see cref="Number"/> is 1-based (as <c>p{page}.{n}</c> ids use).
/// <see cref="High"/> is null when the page has no join; <see cref="Showing"/> is whether a person sees it now.
/// </summary>
public sealed record PanelPageState(int Number, string Name, string Kind, uint Join, bool? High, bool Showing)
{
    public int Index => Number - 1;
    public bool IsSubpage => Kind == "subpage";
}

/// <summary>What the panel shows now: the page, the subpages over it, every page's state, and notes on anything uncertain.</summary>
public sealed record PanelPageView(PanelPageState? CurrentPage, IReadOnlyList<PanelPageState> VisibleSubpages, IReadOnlyList<PanelPageState> Pages, IReadOnlyList<string> Notes)
{
    /// <summary>Whether page or subpage <paramref name="index"/> (0-based) is on screen.</summary>
    public bool IsShowing(int index) => index >= 0 && index < Pages.Count && Pages[index].Showing;

    /// <summary>"Home", or "Home with subpages Lighting" — for messages.</summary>
    public string Describe() => CurrentPage == null ? "no page" :
        $"page \"{CurrentPage.Name}\"" + (VisibleSubpages.Count > 0 ? " with subpage" + (VisibleSubpages.Count > 1 ? "s " : " ") + string.Join(", ", VisibleSubpages.Select(s => $"\"{s.Name}\"")) : "");
}

/// <summary>
/// Page navigation state of a loaded smart-graphics project, read from the program's feedback the way a panel follows it: a page shows
/// while its page-flip join (<see cref="SgPage.Join"/>) is high, a subpage while its visibility join is high, and an object while its own
/// visibility join is high (<see cref="SgJoins.Visibility"/>) and can be pressed while its enable join is (<see cref="SgJoins.Enable"/>).
/// A real panel also flips pages by itself (a button's page-flip action); those actions are not in the model, so only the program's
/// joins move pages here. Used by the MCP tools (get_panel_page, wait_for_panel_page) and anyone who needs "what's on screen".
/// </summary>
public static class PanelPages
{
    /// <summary>
    /// The page showing now: the page whose join is high; the first page when no page has a join (or none is high yet, as a panel keeps its
    /// first page until told otherwise); the first high one when several are high (with a note). <paramref name="device"/> null (the program
    /// has no device at that IP ID) reads every join as low.
    /// </summary>
    public static PanelPageView Current(SgProject project, JoinDevice? device)
    {
        var notes = new List<string>();
        var pages = project.Pages;
        bool? High(SgPage p) => p.Join == 0 ? null : Digital(device, new JoinKey(SigKind.Digital, p.Join));

        var full = Enumerable.Range(0, pages.Count).Where(i => pages[i].Kind != "subpage").ToList();
        int? current = null;
        if (full.Count > 0)
        {
            var withJoin = full.Where(i => pages[i].Join != 0).ToList();
            var high = withJoin.Where(i => High(pages[i]) == true).ToList();
            if (withJoin.Count == 0)
            {
                current = full[0];
                if (full.Count > 1) notes.Add($"No page has a page-flip join in the project, so OpenVP can't tell when the program changes page; \"{pages[full[0]].Name}\" (the first page) is assumed.");
            }
            else if (high.Count == 1) current = high[0];
            else if (high.Count == 0)
            {
                current = full[0];
                notes.Add(device == null
                    ? $"The program has no device at this panel's IP ID, so no page join is high; \"{pages[full[0]].Name}\" (the first page) is assumed."
                    : $"No page's join is high yet ({string.Join(", ", withJoin.Select(i => $"{pages[i].Name} d{pages[i].Join}"))}), so the panel stays on its first page, \"{pages[full[0]].Name}\".");
            }
            else
            {
                current = high[0];
                notes.Add($"{high.Count} pages have their join high at once ({string.Join(", ", high.Select(i => $"{pages[i].Name} d{pages[i].Join}"))}); a panel shows the one flipped to last, which OpenVP can't tell, so \"{pages[high[0]].Name}\" is assumed. The program should drive only one page join high.");
            }
        }
        else if (pages.Count > 0) notes.Add("The project has only subpages, no page.");

        var noJoinSubs = pages.Where(p => p.Kind == "subpage" && p.Join == 0).Select(p => p.Name).ToList();
        if (noJoinSubs.Count > 0)
            notes.Add($"Subpage{(noJoinSubs.Count > 1 ? "s" : "")} {string.Join(", ", noJoinSubs.Select(n => $"\"{n}\""))} {(noJoinSubs.Count > 1 ? "have" : "has")} no visibility join in the project, so OpenVP treats {(noJoinSubs.Count > 1 ? "them" : "it")} as hidden.");

        var states = pages.Select((p, i) =>
        {
            var h = High(p);
            var showing = p.Kind == "subpage" ? h == true : i == current;
            return new PanelPageState(i + 1, p.Name, p.Kind, p.Join, h, showing);
        }).ToList();
        return new PanelPageView(current is int c ? states[c] : null, states.Where(s => s.IsSubpage && s.Showing).ToList(), states, notes);
    }

    /// <summary>
    /// Whether a person can see and press <paramref name="control"/> now: its page shows (or its subpage is visible), its visibility join
    /// is high if it has one, and its enable join is high if it has one. The reason says which of these failed, or where it is.
    /// </summary>
    public static (bool Ok, string Reason) CanTouch(SgProject project, JoinDevice? device, PanelUiControl control) => CanTouch(Current(project, device), device, control);

    /// <summary><see cref="CanTouch(SgProject, JoinDevice?, PanelUiControl)"/> against a view already read.</summary>
    public static (bool Ok, string Reason) CanTouch(PanelPageView view, JoinDevice? device, PanelUiControl control)
    {
        if (!view.IsShowing(control.PageIndex))
        {
            var pg = control.PageIndex < view.Pages.Count ? view.Pages[control.PageIndex] : null;
            if (pg is { IsSubpage: true })
                return (false, pg.Join == 0
                    ? $"it is on subpage \"{pg.Name}\", which has no visibility join, so OpenVP can't tell when it shows"
                    : $"it is on subpage \"{pg.Name}\", which is hidden (its visibility join d{pg.Join} is low)");
            return (false, $"it is on page \"{control.PageName}\", but the panel shows {view.Describe()}");
        }
        var st = PanelUi.State(device, control);
        if (st.Visible == false) return (false, $"it is hidden (its visibility join d{control.Joins.Visibility}{So(control)} is low)");
        if (st.Enabled == false) return (false, $"it is disabled (its enable join d{control.Joins.Enable}{So(control)} is low)");
        var where = control.PageKind == "subpage" ? $"subpage \"{control.PageName}\", which is visible" : $"page \"{control.PageName}\", which is showing";
        return (true, $"it is on {where}");
    }

    /// <summary>The controls a person sees now (on the page showing and the visible subpages, not hidden by their visibility join), in file order.</summary>
    public static IReadOnlyList<PanelUiControl> OnScreen(SgProject project, JoinDevice? device) => OnScreen(project, Current(project, device), device);

    public static IReadOnlyList<PanelUiControl> OnScreen(SgProject project, PanelPageView view, JoinDevice? device) =>
        PanelUi.Controls(project).Where(c => view.IsShowing(c.PageIndex) && PanelUi.State(device, c).Visible != false).ToList();

    /// <summary>
    /// Whether <paramref name="page"/> (number or name, as <see cref="PanelUi.ResolvePage"/> takes it) is showing now: the current page, or
    /// a visible subpage. Throws <see cref="PanelUiException"/> for an unknown page.
    /// </summary>
    public static (bool Showing, PanelPageState Page, PanelPageView View) IsShowing(SgProject project, JoinDevice? device, string page)
    {
        var i = PanelUi.ResolvePage(project, page);
        var view = Current(project, device);
        return (view.IsShowing(i), view.Pages[i], view);
    }

    private static string So(PanelUiControl c) => c.Joins.SmartObject != 0 ? $" of smart object {c.Joins.SmartObject}" : "";

    private static bool Digital(JoinDevice? device, JoinKey key) => device?.GetFeedback(key) switch
    {
        bool b => b,
        null => false,
        string s => s.Length > 0,
        var v => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0,
    };
}
