using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Pressing and setting the real panel's controls over MCP, by the label the designer gave them (<see cref="PanelUi"/>): the press goes in
/// through the panel device at that IP ID as a touch would, and the result says what the program did (the same report as press_button,
/// from <see cref="Exercise"/>) and what changed on the panel a person would see: feedback, levels, text, visibility, the page showing.
/// </summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "press_panel_button", Title = "Press a button on the real panel")]
    [Description("Presses a button on the panel project loaded for a slot (a .vtz, .c3p or .openvp-sg.json), found by the label the designer gave it, as a finger would: down, hold, release, then wait for the program. Reports the button's state before and after, 'panelChanges' (what a person would see change on the panel: feedback on/off, levels, text, pages and subpages shown or hidden), every signal that changed, log lines and exceptions. If the button's page isn't showing or the button is hidden, it is still pressed but 'warning' says a person couldn't press it right now (pass strict=true to refuse instead). Find labels and ids with list_panel_controls; check the page with get_panel_page.")]
    public async Task<object> PressPanelButton(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The button: its label as drawn (e.g. \"Projector On\") or its id from list_panel_controls (e.g. p1.2).")] string control,
        [Description("The panel's IP ID (two hex digits, e.g. 03). Leave out when the slot has one panel project.")] string? ipId = null,
        [Description("Page name or number, to pick between buttons with the same label on different pages.")] string? page = null,
        [Description("For a list: the item to press, 1-based.")] int? item = null,
        [Description("How long to hold it down, in ms (default 100, at most 10000).")] int holdMs = 100,
        [Description("How long to wait after release for the program to react, in ms (default 300).")] int settleMs = 300,
        [Description("Refuse to press a button a person couldn't press now (its page isn't showing or it is hidden) instead of warning (default false).")] bool strict = false)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var (s, proj, c, dev) = PanelTarget(slot, control, ipId, page);
        if (item is null && c.Type == "list") throw new McpException($"{c.Id} \"{c.Label}\" is a list: pass item, the number of the entry to press (1-based).");
        if (item is null && c.Joins.Press == 0)
            throw new McpException($"{c.Id} {c.Type} \"{c.Label}\" has no press join, so pressing it does nothing on a real panel{(c.Joins.AnalogOut != 0 || c.Joins.SerialOut != 0 ? "; set its value with set_panel_control instead" : c.Joins.Feedback != 0 ? "; it only shows feedback" : "")}.");
        var warning = Reachable(proj, c, dev, strict);
        var join = item is int n ? (c.Type == "list" ? PanelUi.ListItemJoins(c.Object, Math.Max(n, 1)).Press : 0) : c.Joins.Press;
        var key = PanelUi.Key(c, SigKind.Digital, join);
        var ctl = PanelCtl(s, proj, c, key, FeedbackKey(c, item));
        var hold = Math.Clamp(holdMs, 0, 10_000);
        var (r, before, after, changes) = await ExercisePanel(s, proj, dev, c, ctl, async () =>
        {
            PanelUi.Push(dev, c, true, item);
            await Task.Delay(hold);
            PanelUi.Push(dev, c, false, item);
        }, settleMs);
        bridge.Note?.Invoke("force", $"Pressed panel button \"{Name(c)}\"{(item is int i ? $" item {i}" : "")} ({c.Id}) on IP ID {proj.IpId:X2} in slot {slot} (MCP)", slot);
        return Report(slot, proj, c, item, $"pressed {key} for {hold} ms", warning, r, before, after, changes);
    }

    [McpServerTool(Name = "set_panel_control", Title = "Set a slider or text entry on the real panel")]
    [Description("Sets a slider (level 0-65535, or a percentage like 50%) or a text entry (its text) on the panel project loaded for a slot, found by the label the designer gave it, as a person sliding or typing would. Reports the same as press_panel_button: the control's state before and after, 'panelChanges', every signal that changed, log lines and exceptions, and a warning if a person couldn't reach it now. Find labels with list_panel_controls.")]
    public async Task<object> SetPanelControl(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The slider or text entry: its label as drawn (e.g. \"Volume\") or its id from list_panel_controls.")] string control,
        [Description("The value: a level 0-65535 or a percentage like 50% for a slider, the text for a text entry.")] string value,
        [Description("The panel's IP ID (two hex digits, e.g. 03). Leave out when the slot has one panel project.")] string? ipId = null,
        [Description("Page name or number, to pick between controls with the same label on different pages.")] string? page = null,
        [Description("How long to wait for the program to react, in ms (default 300).")] int settleMs = 300,
        [Description("Refuse to set a control a person couldn't reach now (its page isn't showing or it is hidden) instead of warning (default false).")] bool strict = false)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var (s, proj, c, dev) = PanelTarget(slot, control, ipId, page);
        var j = c.Joins;
        if (j.AnalogOut == 0 && j.SerialOut == 0)
            throw new McpException($"{c.Id} {c.Type} \"{c.Label}\" sends no value (no analog or serial join out).{(j.Press != 0 ? " Press it with press_panel_button instead." : "")}");
        if (j.AnalogOut != 0)
        {
            try { PanelControls.ParseValue(SigKind.Analog, value); }
            catch (FormatException e) { throw new McpException(e.Message); }
        }
        var warning = Reachable(proj, c, dev, strict);
        var key = j.AnalogOut != 0 ? PanelUi.Key(c, SigKind.Analog, j.AnalogOut) : PanelUi.Key(c, SigKind.Serial, j.SerialOut);
        var fb = j.AnalogOut != 0 ? (j.AnalogIn != 0 ? PanelUi.Key(c, SigKind.Analog, j.AnalogIn) : (JoinKey?)null) : (j.SerialIn != 0 ? PanelUi.Key(c, SigKind.Serial, j.SerialIn) : null);
        var ctl = PanelCtl(s, proj, c, key, fb);
        object sent = "";
        var (r, before, after, changes) = await ExercisePanel(s, proj, dev, c, ctl, () => { sent = PanelUi.SetValue(dev, c, value).Value; return Task.CompletedTask; }, settleMs);
        bridge.Note?.Invoke("force", $"Set panel control \"{Name(c)}\" ({c.Id}) to {sent} on IP ID {proj.IpId:X2} in slot {slot} (MCP)", slot);
        return Report(slot, proj, c, null, $"sent {sent} on {key}", warning, r, before, after, changes);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The running slot, the smart-graphics project, the control and the program's device at that IP ID, or a clear error.</summary>
    private (ProgramSlot Slot, PanelUiProject Project, PanelUiControl Control, JoinDevice Device) PanelTarget(int slot, string control, string? ipId, string? page)
    {
        PanelUiProject proj;
        PanelUiControl c;
        try
        {
            proj = PanelUi.FindSmartGraphics(P, slot, ipId);
            c = PanelUi.Resolve(proj.Project!, control, page);
        }
        catch (PanelUiException e) { throw new McpException(e.Message); }
        var s = Running(slot);
        var dev = s.FindPanelDevice(proj.IpId)
            ?? throw new McpException($"The program in slot {slot} has no device at IP ID {proj.IpId:X2}, so nothing would hear the press. Its devices: {(s.Devices.Count == 0 ? "none" : string.Join(", ", s.Devices.OrderBy(d => d.IpId).Select(d => $"{d.IpId:X2} {d.Type}")))}. Load the panel for one of those IP IDs (load_panel), or check the program's IP table.");
        return (s, proj, c, dev);
    }

    /// <summary>Null when a person could touch the control now; else why not (thrown when <paramref name="strict"/>).</summary>
    private static string? Reachable(PanelUiProject proj, PanelUiControl c, JoinDevice dev, bool strict)
    {
        var why = new List<string>();
        var pg = proj.Project!.Pages[c.PageIndex];
        if (pg.Join != 0 && !On(dev, pg.Join)) why.Add($"its {(pg.Kind == "page" ? "page" : pg.Kind)} \"{pg.Name}\" isn't showing (d{pg.Join} is low)");
        if (c.Joins.Visibility != 0 && PanelUi.State(dev, c).Visible == false) why.Add($"it is hidden (visibility join d{c.Joins.Visibility} is low)");
        if (c.Joins.Enable != 0 && PanelUi.State(dev, c).Enabled == false) why.Add($"it is disabled (enable join d{c.Joins.Enable} is low)");
        if (why.Count == 0) return null;
        var text = $"A person couldn't {(c.Joins.Press != 0 || c.Type == "list" ? "press" : "reach")} \"{Name(c)}\" right now: {string.Join("; ", why)}.";
        if (strict) throw new McpException(text + " Refused because strict is true; get there first (e.g. press the button that shows that page) or leave strict off.");
        return text + " It was sent anyway, as a test.";
    }

    private static bool On(JoinDevice dev, uint join) => dev.GetFeedback(new JoinKey(SigKind.Digital, join)) is bool b && b;

    private static string Name(PanelUiControl c) => c.Label.Length > 0 ? c.Label : c.Id;

    private static JoinKey? FeedbackKey(PanelUiControl c, int? item)
    {
        if (item is int n && c.Type == "list") return PanelUi.Key(c, SigKind.Digital, PanelUi.ListItemJoins(c.Object, Math.Max(n, 1)).Feedback);
        return c.Joins.Feedback != 0 ? PanelUi.Key(c, SigKind.Digital, c.Joins.Feedback) : null;
    }

    /// <summary>The control as <see cref="Exercise"/> wants it: the program's signal names for the join it sends on and the one its feedback comes back on.</summary>
    private static Ctl PanelCtl(ProgramSlot s, PanelUiProject proj, PanelUiControl c, JoinKey drive, JoinKey? feedback)
    {
        string Prefix(JoinKey k) => $"IPID{proj.IpId:X2}.{(k.SmartObject != 0 ? "so" + k.SmartObject + "." : "")}{JoinKey.KindLetter(k.Kind)}{k.Join}";
        var model = PanelEndpoints.AutoPanelFor(s);
        var auto = model == null ? new Dictionary<string, AutoControl>() : Controls(model).Select(x => x.Control).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        string Out(JoinKey k) => auto.TryGetValue(Prefix(k), out var a) ? a.DriveName : $"IPID{proj.IpId:X2}.out.{k}";
        string In(JoinKey k) => auto.TryGetValue(Prefix(k), out var a) ? a.FeedbackName : $"IPID{proj.IpId:X2}.in.{k}";
        return new Ctl(c.Id, Name(c), AutoPanel.KindName(drive.Kind), drive.Kind, Out(drive), feedback is { } f ? In(f) : In(drive), $"IPID{proj.IpId:X2}");
    }

    /// <summary>What a person sees on the panel: every control's state and whether each page with a join is showing.</summary>
    private sealed record PanelView(Dictionary<string, PanelUiState> Controls, Dictionary<int, bool> Pages);

    private static PanelView View(PanelUiProject proj, JoinDevice dev)
    {
        var sg = proj.Project!;
        var controls = PanelUi.Controls(sg).ToDictionary(c => c.Id, c => PanelUi.State(dev, c));
        var pages = new Dictionary<int, bool>();
        for (var i = 0; i < sg.Pages.Count; i++) if (sg.Pages[i].Join != 0) pages[i] = On(dev, sg.Pages[i].Join);
        return new PanelView(controls, pages);
    }

    /// <summary>Plain lines for what changed between two views, pages first.</summary>
    private static List<string> Diff(PanelUiProject proj, PanelView a, PanelView b)
    {
        var sg = proj.Project!;
        var res = new List<string>();
        foreach (var (i, now) in b.Pages)
            if (a.Pages.GetValueOrDefault(i) != now) res.Add($"{(sg.Pages[i].Kind == "page" ? "page" : sg.Pages[i].Kind)} {sg.Pages[i].Name} now {(now ? "shown" : "hidden")}");
        static string OnOff(bool? v) => v == true ? "on" : "off";
        static string Q(string? t) => "\"" + (t ?? "") + "\"";
        foreach (var c in PanelUi.Controls(sg))
        {
            var x = a.Controls[c.Id];
            var y = b.Controls[c.Id];
            var n = Name(c);
            if (x.On != y.On) res.Add($"{n} feedback {OnOff(x.On)} -> {OnOff(y.On)}");
            if (x.Level != y.Level) res.Add($"{n} level {x.Level} -> {y.Level} ({Math.Round((y.Level ?? 0) * 100.0 / 65535)}%)");
            if (x.Text != y.Text) res.Add($"{n} text {Q(x.Text)} -> {Q(y.Text)}");
            if (x.Visible != y.Visible) res.Add($"{n} now {(y.Visible == true ? "shown" : "hidden")}");
            if (x.Enabled != y.Enabled) res.Add($"{n} now {(y.Enabled == true ? "enabled" : "disabled")}");
            if (x.Items != null && y.Items != null)
                foreach (var (p, q) in x.Items.Zip(y.Items))
                {
                    if (p.On != q.On) res.Add($"{n} item {q.Number} \"{q.Text}\" {OnOff(p.On)} -> {OnOff(q.On)}");
                    if (p.Text != q.Text) res.Add($"{n} item {q.Number} text {Q(p.Text)} -> {Q(q.Text)}");
                }
        }
        return res;
    }

    private async Task<(ButtonResult Result, PanelUiState Before, PanelUiState After, List<string> Changes)> ExercisePanel(
        ProgramSlot s, PanelUiProject proj, JoinDevice dev, PanelUiControl c, Ctl ctl, Func<Task> act, int settleMs)
    {
        var viewBefore = View(proj, dev);
        ButtonResult r;
        try { r = await Exercise(s, ctl, act, settleMs); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
        var viewAfter = View(proj, dev);
        return (r, viewBefore.Controls[c.Id], viewAfter.Controls[c.Id], Diff(proj, viewBefore, viewAfter));
    }

    private static object Report(int slot, PanelUiProject proj, PanelUiControl c, int? item, string did, string? warning, ButtonResult r,
        PanelUiState before, PanelUiState after, List<string> changes) => new
    {
        slot, ipId = $"{proj.IpId:X2}", panel = proj.Name, control = c.Id, label = c.Label, type = c.Type, page = c.PageName, item,
        did, warning,
        before, after,
        panelChanges = changes,
        noVisibleReaction = changes.Count == 0 && r.Changes.All(x => x.Signal == r.Drives) ? "Nothing changed on the panel and the program drove no signal: the program may not handle this join." : null,
        drives = r.Drives, feedbackSignal = r.FeedbackSignal, feedbackBefore = r.FeedbackBefore, feedbackAfter = r.FeedbackAfter,
        changes = r.Changes, timeline = r.Timeline, timelineTruncated = r.TimelineTruncated, log = r.Log, exceptions = r.Exceptions, state = r.State,
    };
}
