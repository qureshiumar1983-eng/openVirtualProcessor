using System.Globalization;

namespace OpenVP.Core;

/// <summary>A panel project loaded for a slot and IP ID: a smart-graphics project (pages and objects known) or a CH5 project (a web app).</summary>
public sealed record PanelUiProject(int Slot, uint IpId, string Kind, string Name, SgProject? Project, Ch5Info? Ch5)
{
    public bool IsSmartGraphics => Project != null;
}

/// <summary>
/// One object of a loaded panel project, as the designer drew it. <see cref="Id"/> is <c>p{page}.{n}</c> (both 1-based, in the order of the
/// project file) and stays the same while the project does.
/// </summary>
public sealed record PanelUiControl(string Id, int PageIndex, string PageName, string PageKind, int Index, SgObject Object)
{
    public string Type => Object.Type;
    public string Label => PanelUi.LabelOf(Object);
    public SgJoins Joins => Object.Joins;
}

/// <summary>What a control shows now, read from the device's feedback. Null = the control has no such join.</summary>
public sealed record PanelUiState(bool? On, ushort? Level, string? Text, bool? Visible, bool? Enabled, IReadOnlyList<PanelUiListItem>? Items);

public sealed record PanelUiListItem(int Number, string Text, bool On);

/// <summary>A panel, page or control that can't be found (or is ambiguous); the message says what to use instead.</summary>
public sealed class PanelUiException(string message) : Exception(message);

/// <summary>
/// The real touch-panel UI loaded for a slot (<see cref="SmartGraphicsStore"/>, <see cref="Ch5Panels"/>): its controls by page and label,
/// what each shows now, and pressing or setting one the way a connected panel does (<see cref="JoinDevice.ReceiveInput(JoinKey, object)"/>),
/// so the program's handlers run as for a real touch. Shared by the MCP tools, the test-suite steps and the wiring check, so a control
/// name means the same thing everywhere.
/// </summary>
public static class PanelUi
{
    /// <summary>Every panel project loaded for the slot, smart graphics first then CH5, by IP ID.</summary>
    public static IReadOnlyList<PanelUiProject> ForSlot(Processor processor, int slot)
    {
        var sg = new SmartGraphicsStore(processor.DataDirectory);
        var ch5 = new Ch5Panels(processor.DataDirectory);
        var res = new List<PanelUiProject>();
        foreach (var i in sg.List().Where(i => i.Slot == slot))
            if (sg.Get(slot, i.IpId) is { } p) res.Add(new PanelUiProject(slot, i.IpId, "smart-graphics", p.Name, p, null));
        foreach (var c in ch5.List().Where(i => i.Slot == slot))
            if (res.All(r => r.IpId != c.IpId)) res.Add(new PanelUiProject(slot, c.IpId, "ch5", c.Name, null, c));
        return res.OrderBy(r => r.IpId).ToList();
    }

    /// <summary>
    /// The project for <paramref name="ipId"/> (two hex digits), or the only one loaded when it is null. Throws <see cref="PanelUiException"/>
    /// naming the ones there are.
    /// </summary>
    public static PanelUiProject Find(Processor processor, int slot, string? ipId)
    {
        var all = ForSlot(processor, slot);
        if (string.IsNullOrWhiteSpace(ipId))
        {
            if (all.Count == 1) return all[0];
            if (all.Count == 0) throw new PanelUiException($"Slot {slot} has no panel project loaded. Load a .vtz, .c3p, .openvp-sg.json or .ch5z for an IP ID first (load_panel, or Panels in the web console).");
            throw new PanelUiException($"Slot {slot} has {all.Count} panel projects; say which IP ID: {Describe(all)}.");
        }
        var ip = ParseIpId(ipId);
        return all.FirstOrDefault(p => p.IpId == ip)
            ?? throw new PanelUiException($"Slot {slot} has no panel project for IP ID {ip:X2}.{(all.Count > 0 ? " Loaded: " + Describe(all) + "." : " None is loaded.")}");
    }

    /// <summary>Like <see cref="Find"/>, but the project must be smart graphics (a CH5 project's controls can't be read).</summary>
    public static PanelUiProject FindSmartGraphics(Processor processor, int slot, string? ipId)
    {
        var p = Find(processor, slot, ipId);
        if (!p.IsSmartGraphics)
            throw new PanelUiException($"IP ID {p.IpId:X2} has a CH5 project (\"{p.Name}\"), a web app whose buttons OpenVP can't list. Use list_controls / press_button with its joins, or load the panel as a .vtz, .c3p or .openvp-sg.json.");
        return p;
    }

    public static uint ParseIpId(string ipId)
    {
        var t = ipId.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase);
        if (!uint.TryParse(t, NumberStyles.HexNumber, null, out var v) || v is 0 or > 0xFE) throw new PanelUiException("An IP ID is two hex digits, 01 to FE.");
        return v;
    }

    private static string Describe(IEnumerable<PanelUiProject> ps) => string.Join(", ", ps.Select(p => $"{p.IpId:X2} ({(p.IsSmartGraphics ? "smart graphics" : "CH5")} \"{p.Name}\")"));

    /// <summary>Every object of the project, page by page, in file order.</summary>
    public static IReadOnlyList<PanelUiControl> Controls(SgProject project)
    {
        var res = new List<PanelUiControl>();
        for (var p = 0; p < project.Pages.Count; p++)
        {
            var pg = project.Pages[p];
            for (var i = 0; i < pg.Objects.Count; i++) res.Add(new PanelUiControl($"p{p + 1}.{i + 1}", p, pg.Name, pg.Kind, i, pg.Objects[i]));
        }
        return res;
    }

    /// <summary>The text a person reads on the object: its text, else its name, else empty.</summary>
    public static string LabelOf(SgObject o) => !string.IsNullOrWhiteSpace(o.Text) ? o.Text!.Trim() : !string.IsNullOrWhiteSpace(o.Name) ? o.Name.Trim() : "";

    /// <summary>A page by number (1-based) or name (exact, then ignoring case). Throws listing the pages.</summary>
    public static int ResolvePage(SgProject project, string page)
    {
        var q = page.Trim();
        if (int.TryParse(q, out var n) && n >= 1 && n <= project.Pages.Count) return n - 1;
        var i = project.Pages.ToList().FindIndex(p => p.Name == q);
        if (i < 0) i = project.Pages.ToList().FindIndex(p => p.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (i < 0) throw new PanelUiException($"The project has no page \"{page}\". Pages: {string.Join(", ", project.Pages.Select((p, k) => $"{k + 1}. {p.Name}{(p.Kind != "page" ? $" ({p.Kind})" : "")}"))}.");
        return i;
    }

    /// <summary>
    /// A control by id (<c>p2.5</c>), then by label (exact, then ignoring case), then by object name, then by a label or name that contains
    /// the text; <paramref name="page"/> (number or name) narrows the search. Throws when nothing or more than one control fits.
    /// </summary>
    public static PanelUiControl Resolve(SgProject project, string control, string? page = null)
    {
        var q = (control ?? "").Trim();
        if (q.Length == 0) throw new PanelUiException("Say which control: an id (like p1.3) or its label from list_panel_controls.");
        var all = Controls(project);
        var byId = all.FirstOrDefault(c => c.Id.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (byId != null) return byId;
        IEnumerable<PanelUiControl> scope = all;
        if (!string.IsNullOrWhiteSpace(page)) { var pi = ResolvePage(project, page); scope = all.Where(c => c.PageIndex == pi); }
        var list = scope.ToList();
        foreach (var test in new Func<PanelUiControl, bool>[]
        {
            c => c.Label == q,
            c => c.Label.Equals(q, StringComparison.OrdinalIgnoreCase),
            c => c.Object.Name.Equals(q, StringComparison.OrdinalIgnoreCase),
            c => c.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Object.Name.Contains(q, StringComparison.OrdinalIgnoreCase),
        })
        {
            var hits = list.Where(test).ToList();
            // Prefer things a person can touch when a label is shared with plain text (a heading "Volume" over a slider "Volume").
            if (hits.Count > 1 && hits.Count(Touchable) == 1) return hits.First(Touchable);
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1)
                throw new PanelUiException($"{hits.Count} controls match \"{q}\"{(page != null ? $" on page {page}" : "")}: {string.Join(", ", hits.Take(10).Select(h => $"{h.Id} {h.Type} \"{h.Label}\" on {h.PageName}"))}. Use the id, or pass page.");
        }
        throw new PanelUiException($"No control \"{q}\"{(page != null ? $" on page {page}" : "")}. See list_panel_controls.");
    }

    /// <summary>True for an object a person can press, slide or type into.</summary>
    public static bool Touchable(PanelUiControl c) => c.Joins is var j && (j.Press != 0 || j.AnalogOut != 0 || j.SerialOut != 0 || c.Type == "list");

    /// <summary>The device key of a join on this control (its smart object applied).</summary>
    public static JoinKey Key(PanelUiControl c, SigKind kind, uint join) => new(kind, join, c.Joins.SmartObject);

    /// <summary>The press (and feedback) join of list item <paramref name="item"/> (1-based), as the browser panel uses it.</summary>
    public static (uint Press, uint Feedback) ListItemJoins(SgObject o, int item)
    {
        var j = o.Joins;
        var i = (uint)(item - 1);
        if (j.SmartObject != 0) return ((uint)item, (uint)item);
        var press = j.Press != 0 ? j.Press + i : (uint)item;
        var fb = j.Feedback != 0 ? j.Feedback + i : press;
        return (press, fb);
    }

    /// <summary>What the control shows now. <paramref name="device"/> null (the program has no device at that IP ID) reads every join as its default.</summary>
    public static PanelUiState State(JoinDevice? device, PanelUiControl c)
    {
        var j = c.Joins;
        object? Fb(SigKind k, uint join) => join == 0 ? null : device?.GetFeedback(Key(c, k, join)) ?? SigValue.Default(k);
        bool? D(uint join) => join == 0 ? null : Truthy(Fb(SigKind.Digital, join));
        IReadOnlyList<PanelUiListItem>? items = null;
        if (c.Type == "list")
        {
            var labels = c.Object.Items is { Count: > 0 } it ? it : new[] { "Item 1" };
            items = labels.Take(200).Select((label, k) =>
            {
                var (_, fb) = ListItemJoins(c.Object, k + 1);
                var text = j.SmartObject != 0 && Fb(SigKind.Serial, (uint)(k + 1)) is string { Length: > 0 } t ? t : label;
                return new PanelUiListItem(k + 1, text, Truthy(Fb(SigKind.Digital, fb)));
            }).ToList();
        }
        var level = j.AnalogIn != 0 ? (ushort?)Convert.ToUInt16(Fb(SigKind.Analog, j.AnalogIn), CultureInfo.InvariantCulture) : null;
        var text = j.SerialIn != 0 ? Fb(SigKind.Serial, j.SerialIn) as string : null;
        return new PanelUiState(D(j.Feedback), level, text, j.Visibility == 0 ? null : D(j.Visibility), j.Enable == 0 ? null : D(j.Enable), items);
    }

    /// <summary>
    /// Presses (true) or releases (false) the control's press join, or list item <paramref name="item"/>'s, as a panel does. Throws when the
    /// control has nothing to press.
    /// </summary>
    public static JoinKey Push(JoinDevice device, PanelUiControl c, bool down, int? item = null)
    {
        uint join;
        if (item is int n)
        {
            if (c.Type != "list") throw new PanelUiException($"{c.Id} \"{c.Label}\" is a {c.Type}, not a list; leave item out.");
            if (n < 1) throw new PanelUiException("List items are numbered from 1.");
            join = ListItemJoins(c.Object, n).Press;
        }
        else join = c.Joins.Press;
        if (join == 0) throw new PanelUiException($"{c.Id} {c.Type} \"{c.Label}\" has no press join, so pressing it does nothing on a real panel.{(c.Joins.AnalogOut != 0 || c.Joins.SerialOut != 0 ? " Set its value instead." : "")}");
        var key = Key(c, SigKind.Digital, join);
        device.ReceiveInput(key, SigValue.Box(down));
        return key;
    }

    /// <summary>
    /// Sends a value from the control as a panel does: a slider's level (0-65535, or a percentage like 50%) on its analog join, text entry's
    /// text on its serial join. Returns the join it was sent on.
    /// </summary>
    public static (JoinKey Key, object Value) SetValue(JoinDevice device, PanelUiControl c, string value)
    {
        var j = c.Joins;
        if (j.AnalogOut != 0)
        {
            var v = (ushort)PanelControls.ParseValue(SigKind.Analog, value);
            var key = Key(c, SigKind.Analog, j.AnalogOut);
            device.ReceiveInput(key, v);
            return (key, v);
        }
        if (j.SerialOut != 0)
        {
            var key = Key(c, SigKind.Serial, j.SerialOut);
            device.ReceiveInput(key, value ?? "");
            return (key, value ?? "");
        }
        throw new PanelUiException($"{c.Id} {c.Type} \"{c.Label}\" sends no value (no analog or serial join out).{(j.Press != 0 ? " Press it instead." : "")}");
    }

    private static bool Truthy(object? v) => v switch { bool b => b, null => false, string s => s.Length > 0, _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0 };
}
