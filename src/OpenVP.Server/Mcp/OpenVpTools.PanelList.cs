using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The real panel project loaded for a slot (a .vtz, .c3p or .openvp-sg.json), as MCP sees it: its pages, every control the designer
/// drew with its label, position and joins, and what each shows now. Read through <see cref="PanelUi"/>, so a control id or label means
/// the same thing here as in press_panel_button, set_panel_control and the test-suite steps.
/// </summary>
public sealed partial class OpenVpTools
{
    private const int MaxPanelControls = 300;

    [McpServerTool(Name = "list_panel_controls", Title = "List the real panel's controls", ReadOnly = true, Idempotent = true)]
    [Description("Lists the controls of the real touch-panel project loaded for a slot (a .vtz, .c3p or .openvp-sg.json uploaded with load_panel or in the web console), as the designer drew them: the pages (with each page's join and whether it shows now), and for each control its id (p<page>.<n>), type, label (the text a person reads), position, joins (e.g. \"press d10\", \"feedback d10\", \"sets a10\", \"visible d30\"; a smart object's as so2.d1) and what it shows now (on, level, text, visible, enabled, list items). pressable controls take press_panel_button, settable ones set_panel_control; pass the id or label. Pictures and boxes with no joins and no text are left out. Use get_panel_control for one control's detail and the program signals behind its joins. A CH5 project (.ch5z) is a web app whose controls can't be listed: use list_controls with its IP ID's joins instead.")]
    public object ListPanelControls(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID (two hex digits, e.g. 03). Leave out when the slot has only one panel project.")] string? ipId = null,
        [Description("Only controls on this page: its number (1-based) or name.")] string? page = null,
        [Description("Only controls whose label, object name, type or id contains this text (case-insensitive).")] string? search = null,
        [Description("Only controls a person can press, slide or type into (default false).")] bool touchableOnly = false,
        [Description("At most this many controls (default 300).")] int max = MaxPanelControls)
    {
        bridge.Require(Perm.View, slot);
        var (proj, sg, dev) = PanelProject(slot, ipId);
        var all = PanelUi.Controls(sg);
        int? pageIndex = null;
        if (!string.IsNullOrWhiteSpace(page)) pageIndex = PanelCall(() => PanelUi.ResolvePage(sg, page));
        var q = search?.Trim();
        var scoped = all.Where(c => pageIndex == null || c.PageIndex == pageIndex).ToList();
        var decorative = scoped.Count(c => !c.Joins.HasAny() && string.IsNullOrWhiteSpace(c.Object.Text));
        var list = scoped
            .Where(c => c.Joins.HasAny() || !string.IsNullOrWhiteSpace(c.Object.Text))
            .Where(c => !touchableOnly || PanelUi.Touchable(c))
            .Where(c => string.IsNullOrEmpty(q) || new[] { c.Label, c.Object.Name, c.Type, c.Id }.Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var cap = Math.Clamp(max, 1, 4000);
        return new
        {
            slot,
            project = ProjectView(proj, sg),
            device = DeviceView(slot, proj.IpId, dev),
            pages = sg.Pages.Select((pg, i) => PageView(sg, i, dev)).ToList(),
            total = list.Count,
            omitted = list.Count > cap ? list.Count - cap : 0,
            decorativeLeftOut = decorative,
            note = list.Count > cap ? $"{list.Count - cap} more controls aren't shown: pass page or search to narrow, or a larger max." : null,
            controls = list.Take(cap).Select(c => ControlView(c, dev)).ToList(),
        };
    }

    [McpServerTool(Name = "get_panel_control", Title = "Get one control of the real panel", ReadOnly = true, Idempotent = true)]
    [Description("One control of the real panel project loaded for a slot, by id (p1.3) or label from list_panel_controls: its page (and whether that page shows now), type, label, object name, position, list items, what it shows now, and for each join what it does, the program signal behind it (as read_signals and press_button name it) and its current value. Use it to see what pressing or setting a control will drive in the program before calling press_panel_button or set_panel_control.")]
    public object GetPanelControl(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The control: an id from list_panel_controls (e.g. p1.2) or its label (e.g. \"Projector On\").")] string control,
        [Description("The panel's IP ID (two hex digits). Leave out when the slot has only one panel project.")] string? ipId = null,
        [Description("The page to look on (number or name), when a label appears on more than one page.")] string? page = null)
    {
        bridge.Require(Perm.View, slot);
        var (proj, sg, dev) = PanelProject(slot, ipId);
        var c = PanelCall(() => PanelUi.Resolve(sg, control, page));
        var s = P.Slot(slot);
        var namer = new JoinSignalNamer(s, proj.IpId, dev);
        var view = ControlView(c, dev);
        view["page"] = PageView(sg, c.PageIndex, dev);
        view["name"] = c.Object.Name;
        if (!string.IsNullOrWhiteSpace(c.Object.Text)) view["text"] = c.Object.Text;
        if (!string.IsNullOrWhiteSpace(c.Object.Detail)) view["detail"] = c.Object.Detail;
        if (!string.IsNullOrWhiteSpace(c.Object.Image)) view["image"] = c.Object.Image;
        if (c.Object.Items is { Count: > 0 } items) view["itemLabels"] = items.Take(200).ToList();
        view["joinDetail"] = JoinRoles(c).Select(r =>
        {
            var key = PanelUi.Key(c, r.Kind, r.Join);
            var (signal, wired) = namer.Name(r.ToProgram, key);
            object? value = dev == null ? null : r.ToProgram ? dev.InputSnapshot().GetValueOrDefault(key) ?? SigValue.Default(key.Kind) : dev.GetFeedback(key);
            var d = new Dictionary<string, object?>
            {
                ["role"] = r.Role, ["join"] = key.ToString(),
                ["direction"] = r.ToProgram ? "panel to program" : "program to panel",
                ["does"] = r.Does,
                ["signal"] = signal,
                ["value"] = value,
            };
            if (wired == false) d["wired"] = false;
            return d;
        }).ToList();
        view["signals"] = namer.Note;
        view["device"] = DeviceView(slot, proj.IpId, dev);
        view["project"] = ProjectView(proj, sg);
        return view;
    }

    // ------------------------------------------------------------------ helpers

    private (PanelUiProject Project, SgProject Sg, JoinDevice? Device) PanelProject(int slot, string? ipId)
    {
        var proj = PanelCall(() => PanelUi.FindSmartGraphics(P, slot, ipId));
        return (proj, proj.Project!, P.Slot(slot).FindPanelDevice(proj.IpId));
    }

    private static T PanelCall<T>(Func<T> f)
    {
        try { return f(); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
    }

    private static object ProjectView(PanelUiProject p, SgProject sg) => new { ipId = $"{p.IpId:X2}", name = sg.Name, format = sg.Format };

    private object DeviceView(int slot, uint ip, JoinDevice? dev) => dev == null
        ? new { present = false, type = (string?)null, online = false, note = (string?)$"The program in slot {slot} has no device at IP ID {ip:X2}, so presses go nowhere and every control shows its default." }
        : new { present = true, type = (string?)dev.Type, online = dev.Online, note = (string?)null };

    private static Dictionary<string, object?> PageView(SgProject sg, int i, JoinDevice? dev)
    {
        var pg = sg.Pages[i];
        var d = new Dictionary<string, object?> { ["index"] = i + 1, ["name"] = pg.Name, ["kind"] = pg.Kind };
        if (pg.Join != 0)
        {
            d["join"] = $"d{pg.Join}";
            // A page (or subpage) shows while the program holds its join high; a page with no known join can't be told.
            d["showing"] = dev != null && IsHigh(dev.GetFeedback(new JoinKey(SigKind.Digital, pg.Join)));
        }
        d["controls"] = pg.Objects.Count;
        return d;
    }

    private static bool IsHigh(object? v) => v switch { bool b => b, null => false, string s => s.Length > 0, _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0 };

    private static Dictionary<string, object?> ControlView(PanelUiControl c, JoinDevice? dev)
    {
        var j = c.Joins;
        var pressable = j.Press != 0 || c.Type == "list";
        var settable = j.AnalogOut != 0 || j.SerialOut != 0;
        var d = new Dictionary<string, object?>
        {
            ["id"] = c.Id, ["page"] = c.PageIndex + 1, ["pageName"] = c.PageName, ["type"] = c.Type, ["label"] = c.Label,
        };
        if (!string.Equals(c.Object.Name, c.Label, StringComparison.Ordinal) && c.Object.Name.Length > 0) d["name"] = c.Object.Name;
        d["position"] = new { x = c.Object.X, y = c.Object.Y, w = c.Object.W, h = c.Object.H };
        d["joins"] = JoinRoles(c).Select(r => $"{r.Role} {PanelUi.Key(c, r.Kind, r.Join)}").ToList();
        if (j.SmartObject != 0) d["smartObject"] = j.SmartObject;
        if (pressable) d["pressable"] = true;
        if (settable) d["settable"] = true;
        var st = PanelUi.State(dev, c);
        var state = new Dictionary<string, object?>();
        if (st.On is { } on) state["on"] = on;
        if (st.Level is { } lv) { state["level"] = lv; state["percent"] = Math.Round(lv * 100.0 / 65535, 1); }
        if (j.SerialIn != 0) state["text"] = st.Text ?? "";
        if (st.Visible is { } vis) state["visible"] = vis;
        if (st.Enabled is { } en) state["enabled"] = en;
        if (st.Items is { } items) state["items"] = items.Select(i => new { number = i.Number, text = i.Text, on = i.On }).ToList();
        if (state.Count > 0) d["state"] = state;
        return d;
    }

    private sealed record JoinRole(string Role, SigKind Kind, uint Join, bool ToProgram, string Does);

    /// <summary>The control's non-zero joins, in the order a person thinks of them: what it sends, then what it shows.</summary>
    private static List<JoinRole> JoinRoles(PanelUiControl c)
    {
        var j = c.Joins;
        var res = new List<JoinRole>();
        void Add(uint join, string role, SigKind kind, bool toProgram, string does) { if (join != 0) res.Add(new JoinRole(role, kind, join, toProgram, does)); }
        Add(j.Press, "press", SigKind.Digital, true, c.Type == "list" ? "high while item 1 is pressed (item n uses the joins after it)" : "high while the control is pressed");
        Add(j.AnalogOut, "sets", SigKind.Analog, true, "the level a person slides it to");
        Add(j.SerialOut, "sends", SigKind.Serial, true, "the text a person enters");
        Add(j.Feedback, "feedback", SigKind.Digital, false, "lights the control while high");
        Add(j.AnalogIn, "level", SigKind.Analog, false, "the level the control shows");
        Add(j.SerialIn, "text", SigKind.Serial, false, "the text the control shows");
        Add(j.Visibility, "visible", SigKind.Digital, false, "shows the control while high");
        Add(j.Enable, "enable", SigKind.Digital, false, "enables the control while high");
        return res;
    }

    /// <summary>
    /// The program's name for a panel join, per runtime. A SIMPL# program sees the device's joins as <c>IPID03.out.d10</c> (a press into
    /// the program) and <c>IPID03.in.d10</c> (feedback to the panel). A SIMPL Windows program (source or compiled) wires named signals to
    /// the device symbol's pins; digital pins come first, so digital join n is pin n, which is mapped here. Analog, serial and smart-object
    /// joins of a SIMPL Windows device sit after a block of pins whose size the wiring graph doesn't carry, so they are not named.
    /// </summary>
    private sealed class JoinSignalNamer
    {
        private readonly uint _ip;
        private readonly GraphSymbol? _symbol;
        private readonly bool _graph, _none = true;
        private readonly Dictionary<string, string> _kinds = new(StringComparer.Ordinal);
        public string Note { get; }

        public JoinSignalNamer(ProgramSlot s, uint publicIp, JoinDevice? dev)
        {
            _ip = dev?.IpId ?? publicIp;
            var rt = s.Runtime;
            if (rt == null) { Note = "The slot has no program, so no join has a program signal."; return; }
            if (dev == null) { Note = $"The program has no device at IP ID {publicIp:X2}, so no join reaches it."; return; }
            _none = false;
            if (rt is IProgramGraphSource g)
            {
                _graph = true;
                ProgramGraph? graph = null;
                try { graph = g.GetGraph(); } catch (Exception) { /* no wiring to read */ }
                var desc = dev.Description ?? "";
                var handle = desc.StartsWith("SIMPL symbol #", StringComparison.Ordinal) ? "S" + desc["SIMPL symbol #".Length..] : null;
                _symbol = graph?.Symbols.FirstOrDefault(x => x.Device && (x.Id == handle || (desc.Length > 0 && x.Path == desc)));
                foreach (var sig in graph?.Signals ?? []) _kinds.TryAdd(sig.Name, sig.Kind);
                Note = _symbol == null
                    ? $"{rt.Kind} program: the device symbol for IP ID {publicIp:X2} wasn't found in the wiring, so joins aren't named. read_signals shows the program's signals."
                    : $"{rt.Kind} program: digital joins are named by the signal wired to device symbol \"{_symbol.Name}\" ({_symbol.Path}); a null signal with wired false means the program wires nothing there. Analog, serial and smart-object joins aren't named for SIMPL Windows programs (the symbol's pin groups aren't known here).";
            }
            else Note = $"{rt.Kind} program: signals are the device's joins as read_signals and press_button name them (IPID{_ip:X2}.out.* is what the panel sends, IPID{_ip:X2}.in.* the feedback). A join shows in read_signals once it has been used.";
        }

        /// <summary>The signal name, and for a mapped SIMPL Windows device whether the pin is wired (null = can't tell).</summary>
        public (string? Signal, bool? Wired) Name(bool toProgram, JoinKey key)
        {
            if (_none) return (null, null);
            if (!_graph) return ($"IPID{_ip:X2}.{(toProgram ? "out" : "in")}.{key}", null);
            if (_symbol == null || key.Kind != SigKind.Digital || key.SmartObject != 0) return (null, null);
            var pins = toProgram ? _symbol.Outputs : _symbol.Inputs;
            var i = (int)key.Join - 1;
            if (i < 0 || i >= pins.Count) return (null, false);
            var pin = pins[i];
            if (pin.Length == 0 || pin is "0" or "1") return (null, false);
            // Past the symbol's digital pins the same position is an analog or serial pin: not this join.
            if (_kinds.TryGetValue(pin, out var k) && !k.Equals(nameof(SigKind.Digital), StringComparison.OrdinalIgnoreCase)) return (null, null);
            return (pin, true);
        }
    }
}

internal static class SgJoinsExtensions
{
    public static bool HasAny(this SgJoins j) => j.Press != 0 || j.Feedback != 0 || j.AnalogIn != 0 || j.AnalogOut != 0 || j.SerialIn != 0 || j.SerialOut != 0
        || j.Visibility != 0 || j.Enable != 0 || j.SmartObject != 0;
}
