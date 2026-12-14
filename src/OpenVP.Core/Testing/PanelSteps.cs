using System.Diagnostics;
using System.Globalization;
using OpenVP.Core.Security;

namespace OpenVP.Core.Testing;

/// <summary>
/// Step kinds that drive the real panel project loaded for the slot (a .vtz, .c3p or .openvp-sg.json, see <see cref="PanelUi"/>), so a
/// suite reads like a walkthrough of the panel: <c>pressPanel</c> a button by its designed label, <c>setPanel</c> a slider or text entry,
/// <c>expectPanel</c> what a control shows, <c>expectPanelPage</c> which page or subpage shows. They use the same code as the MCP panel
/// tools, so a control name means the same thing in both. Steps are checked against the project at validation when it is already loaded
/// for the slot, else when they run.
/// </summary>
public static class PanelSteps
{
    private static readonly string[] Shows = { "on", "level", "text", "textContains", "visible" };

    public static IReadOnlyList<TestStepKind> All { get; } = new[]
    {
        new TestStepKind
        {
            Name = "pressPanel", Options = new[] { "page", "ipId", "item", "holdMs", "settleMs" }, Permission = Perm.Signal,
            Description = "Press and release a control of the loaded panel project by its label or id, like a touch: { \"pressPanel\": \"Projector On\" }. " +
                "page (number or name) narrows the search, ipId (hex) picks the panel when the slot has several, item presses a list item (1-based).",
            Validate = c =>
            {
                var item = c.Args.Has("item") ? c.Args.Int("item", 1, 1, 10_000) : (int?)null;
                c.Args.Int("holdMs", 100, 0, 60_000); c.Args.Int("settleMs", 50, 0, 60_000);
                if (CheckControl(c) is { } ctl)
                {
                    if (item != null && ctl.Type != "list") c.Problem($"{Describe(ctl)} is a {ctl.Type}, not a list; leave \"item\" out.");
                    else if (item == null && ctl.Joins.Press == 0) c.Problem($"{Describe(ctl)} has no press join, so pressing it does nothing on a real panel.{(ctl.Joins.AnalogOut != 0 || ctl.Joins.SerialOut != 0 ? " Use setPanel." : "")}");
                }
            },
            Run = async c =>
            {
                c.RequireRunning();
                var (_, device, ctl) = Target(c);
                var item = c.Args.Has("item") ? c.Args.Int("item", 1, 1, 10_000) : (int?)null;
                Ui(() => PanelUi.Push(device!, ctl, true, item));
                try { await Task.Delay(c.Args.Int("holdMs", 100, 0, 60_000), c.Cancel); }
                finally { PanelUi.Push(device!, ctl, false, item); }
                await Task.Delay(c.Args.Int("settleMs", 50, 0, 60_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "setPanel", Options = new[] { "value", "page", "ipId", "settleMs" }, Permission = Perm.Signal,
            Description = "Send a value from a slider (0-65535 or \"50%\") or text entry (text) of the loaded panel project, as a person does: { \"setPanel\": \"Volume\", \"value\": \"50%\" }.",
            Validate = c =>
            {
                if (!c.Args.Has("value")) c.Problem("\"setPanel\" needs a \"value\".");
                c.Args.Int("settleMs", 50, 0, 60_000);
                if (CheckControl(c) is { } ctl)
                {
                    if (ctl.Joins.AnalogOut != 0 && c.Args.Has("value") && !TryLevel(c.Args.String("value"), out _))
                        c.Problem($"\"value\" for the slider {Describe(ctl)} is 0-65535 or a percentage like \"50%\".");
                    else if (ctl.Joins.AnalogOut == 0 && ctl.Joins.SerialOut == 0)
                        c.Problem($"{Describe(ctl)} sends no value (no analog or serial join out).{(ctl.Joins.Press != 0 ? " Use pressPanel." : "")}");
                }
            },
            Run = async c =>
            {
                c.RequireRunning();
                var (_, device, ctl) = Target(c);
                var value = c.Args.String("value") ?? throw new TestSuiteFormatException("\"setPanel\" needs a \"value\".");
                try { PanelUi.SetValue(device!, ctl, value); }
                catch (FormatException e) { c.Fail($"\"{value}\" isn't a value for {Describe(ctl)}: {e.Message}"); }
                catch (PanelUiException e) { c.Fail(e.Message); }
                await Task.Delay(c.Args.Int("settleMs", 50, 0, 60_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "expectPanel", Options = new[] { "page", "ipId", "on", "level", "text", "textContains", "visible", "timeoutMs" },
            Description = "Wait until a control of the loaded panel project shows what is given, or fail saying what it shows instead: " +
                "{ \"expectPanel\": \"Projector On\", \"on\": true }. Give any of on (feedback), level (0-65535 or \"50%\"), text, textContains, visible.",
            Validate = c =>
            {
                c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var want = Wanted(c.Args, c.Problem);
                if (want.None) c.Problem("\"expectPanel\" needs at least one of " + string.Join(", ", Shows) + ".");
                if (CheckControl(c) is { } ctl) foreach (var p in want.Unreadable(ctl)) c.Problem(p);
            },
            Run = async c =>
            {
                var (project, device, ctl) = Target(c, needDevice: false);
                var want = Wanted(c.Args, m => throw new TestSuiteFormatException(m));
                if (want.None) throw new TestSuiteFormatException("\"expectPanel\" needs at least one of " + string.Join(", ", Shows) + ".");
                if (want.Unreadable(ctl).FirstOrDefault() is { } bad) c.Fail(bad);
                var timeout = c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var sw = Stopwatch.StartNew();
                PanelUiState state;
                List<string> wrong;
                while (true)
                {
                    state = PanelUi.State(device, ctl);
                    wrong = want.Mismatches(state);
                    if (wrong.Count == 0) return;
                    if (sw.ElapsedMilliseconds >= timeout) break;
                    await Task.Delay(20, c.Cancel);
                }
                c.Fail($"{Describe(ctl)} shows {string.Join(", ", wrong)} (waited {timeout} ms).{(device == null ? $" The program has no panel device at IP ID {project.IpId:X2}, so nothing drives its feedback." : "")}",
                    want.Expected(), want.Actual(state));
            }
        },
        new TestStepKind
        {
            Name = "expectPanelPage", Options = new[] { "ipId", "timeoutMs" },
            Description = "Wait until a page (its page join high) or subpage (its visibility join high) of the loaded panel project shows: { \"expectPanelPage\": \"Sources\" }. Page is a name or number.",
            Validate = c =>
            {
                c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var name = c.Args.MainText("a page name or number");
                if (CheckProject(c) is not { } sg) return;
                try { if (sg.Pages[PanelUi.ResolvePage(sg, name)] is { Join: 0 } pg) c.Problem(NoJoin(pg)); }
                catch (PanelUiException e) { c.Problem(e.Message); }
            },
            Run = async c =>
            {
                var name = c.Args.MainText("a page name or number");
                var project = Project(c);
                var sg = project.Project!;
                var page = sg.Pages[Ui(() => PanelUi.ResolvePage(sg, name))];
                if (page.Join == 0) c.Fail(NoJoin(page));
                var device = Device(c, project);
                var timeout = c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    if (PageShows(device, page)) return;
                    if (sw.ElapsedMilliseconds >= timeout) break;
                    await Task.Delay(20, c.Cancel);
                }
                var showing = sg.Pages.Where(p => p.Join != 0 && PageShows(device, p)).Select(p => p.Kind == "page" ? p.Name : $"{p.Name} ({p.Kind})").ToList();
                c.Fail($"The {(page.Kind == "page" ? "page" : page.Kind)} \"{page.Name}\" isn't showing: d{page.Join} is low (waited {timeout} ms). Showing instead: {(showing.Count == 0 ? "no page with a join" : string.Join(", ", showing))}.",
                    page.Name, showing.Count == 0 ? "(none)" : string.Join(", ", showing));
            }
        },
    };

    // ------------------------------------------------------------------ pages (small on purpose: a fuller PanelPages can replace this)

    /// <summary>Whether a page (page join) or subpage (visibility join) shows now, read from the panel device's digital feedback.</summary>
    private static bool PageShows(JoinDevice device, SgPage page) =>
        page.Join != 0 && Truthy(device.GetFeedback(new JoinKey(SigKind.Digital, page.Join)));

    private static string NoJoin(SgPage p) =>
        $"The {(p.Kind == "page" ? "page" : p.Kind)} \"{p.Name}\" has no {(p.Kind == "page" ? "page" : "visibility")} join in the project, so OpenVP can't tell when it shows.";

    // ------------------------------------------------------------------ finding the project, device and control

    private static PanelUiProject Project(TestStepContext c)
    {
        try { return PanelUi.FindSmartGraphics(c.Processor, c.Slot.Number, c.Args.String("ipId")); }
        catch (PanelUiException e) { throw new TestStepFailedException(e.Message + (e.Message.Contains("no panel project") ? " A suite can load one with \"panels\": [{ \"ipId\": \"03\", \"path\": \"Room.vtz\" }]." : "")); }
    }

    private static JoinDevice Device(TestStepContext c, PanelUiProject p) => c.Slot.FindPanelDevice(p.IpId)
        ?? throw new TestStepFailedException($"The program in slot {c.Slot.Number} has no panel device at IP ID {p.IpId:X2}, so nothing hears this panel. Check the IP ID the program registers its panel at (list_devices), or pass ipId.");

    private static (PanelUiProject Project, JoinDevice? Device, PanelUiControl Control) Target(TestStepContext c, bool needDevice = true)
    {
        var project = Project(c);
        var ctl = Ui(() => Resolve(project.Project!, c.Args.MainText("a control label or id"), c.Args.String("page")));
        var device = needDevice ? Device(c, project) : c.Slot.FindPanelDevice(project.IpId);
        return (project, device, ctl);
    }

    /// <summary><see cref="PanelUi.Resolve"/>, adding the labels that look like the one asked for when nothing matches.</summary>
    internal static PanelUiControl Resolve(SgProject project, string control, string? page)
    {
        try { return PanelUi.Resolve(project, control, page); }
        catch (PanelUiException e) when (e.Message.StartsWith("No control", StringComparison.Ordinal))
        {
            var q = control.Trim();
            var all = PanelUi.Controls(project).Where(x => x.Label.Length > 0).ToList();
            var near = all.Select(x => (x, d: Distance(q, x.Label)))
                .Where(t => t.x.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || q.Contains(t.x.Label, StringComparison.OrdinalIgnoreCase) || t.d <= Math.Max(2, q.Length / 3))
                .OrderBy(t => t.d).Take(5).Select(t => $"{t.x.Id} \"{t.x.Label}\" on {t.x.PageName}").ToList();
            var touch = all.Where(PanelUi.Touchable).Take(12).Select(x => $"\"{x.Label}\"").ToList();
            throw new PanelUiException($"No control \"{q}\"{(page != null ? $" on page {page}" : "")} in the panel project \"{project.Name}\"."
                + (near.Count > 0 ? " Did you mean: " + string.Join(", ", near) + "?" : touch.Count > 0 ? " Touchable controls: " + string.Join(", ", touch) + "." : ""));
        }
    }

    private static T Ui<T>(Func<T> f)
    {
        try { return f(); }
        catch (PanelUiException e) { throw new TestStepFailedException(e.Message); }
    }

    private static void Ui(Action f) => Ui(() => { f(); return 0; });

    private static string Describe(PanelUiControl c) => $"{c.Id} {c.Type} \"{c.Label}\"";

    // ------------------------------------------------------------------ validation against a project loaded at validation time

    /// <summary>The slot's smart-graphics project, or null when none is loaded yet (checked again when the step runs).</summary>
    private static SgProject? CheckProject(TestStepCheck c)
    {
        var ip = c.Args.String("ipId");
        if (ip != null)
        {
            try { PanelUi.ParseIpId(ip); }
            catch (PanelUiException e) { c.Problem($"\"ipId\" in {c.Args.Kind}: {e.Message}"); return null; }
        }
        if (c.Slot == null) return null;
        try { return PanelUi.FindSmartGraphics(c.Slot.Processor, c.Slot.Number, ip).Project; }
        catch (PanelUiException) { return null; }
    }

    private static PanelUiControl? CheckControl(TestStepCheck c)
    {
        var name = c.Args.MainText("a control label or id");
        if (CheckProject(c) is not { } sg) return null;
        try { return Resolve(sg, name, c.Args.String("page")); }
        catch (PanelUiException e) { c.Problem(e.Message); return null; }
    }

    // ------------------------------------------------------------------ what expectPanel wants

    private sealed class Want
    {
        public bool? On, Visible;
        public ushort? Level;
        public string? Text, TextContains;
        public bool None => On == null && Visible == null && Level == null && Text == null && TextContains == null;

        /// <summary>Fields asked for that the control has no join to show.</summary>
        public IEnumerable<string> Unreadable(PanelUiControl c)
        {
            if (On != null && c.Joins.Feedback == 0) yield return $"{Describe(c)} has no feedback join, so it can't show on or off.";
            if (Level != null && c.Joins.AnalogIn == 0) yield return $"{Describe(c)} has no analog join in, so it shows no level.";
            if ((Text != null || TextContains != null) && c.Joins.SerialIn == 0) yield return $"{Describe(c)} has no serial join in, so its text never changes.";
        }

        public List<string> Mismatches(PanelUiState s)
        {
            var res = new List<string>();
            if (On != null && s.On != On) res.Add($"on={B(s.On)} (expected {B(On)})");
            if (Level != null && s.Level != Level) res.Add($"level={L(s.Level)} (expected {L(Level)})");
            if (Text != null && s.Text != Text) res.Add($"text=\"{s.Text}\" (expected \"{Text}\")");
            if (TextContains != null && !(s.Text ?? "").Contains(TextContains, StringComparison.Ordinal)) res.Add($"text=\"{s.Text}\" (expected it to contain \"{TextContains}\")");
            if (Visible != null && (s.Visible ?? true) != Visible) res.Add($"visible={B(s.Visible ?? true)} (expected {B(Visible)})");
            return res;
        }

        public string Expected() => string.Join(", ", Fields(On, Level, Text != null ? $"\"{Text}\"" : null, TextContains, Visible));
        public string Actual(PanelUiState s) => string.Join(", ", Fields(On != null ? s.On : null, Level != null ? s.Level : null,
            Text != null || TextContains != null ? $"\"{s.Text}\"" : null, null, Visible != null ? s.Visible ?? true : null));

        private static IEnumerable<string> Fields(bool? on, ushort? level, string? text, string? contains, bool? visible)
        {
            if (on != null) yield return $"on={B(on)}";
            if (level != null) yield return $"level={L(level)}";
            if (text != null) yield return $"text={text}";
            if (contains != null) yield return $"textContains=\"{contains}\"";
            if (visible != null) yield return $"visible={B(visible)}";
        }

        private static string B(bool? b) => b == null ? "(none)" : b.Value ? "true" : "false";
        private static string L(ushort? l) => l == null ? "(none)" : $"{l} ({Math.Round(l.Value * 100.0 / 65535)}%)";
    }

    private static Want Wanted(TestStepArgs a, Action<string> problem)
    {
        var w = new Want();
        if (a.Has("on")) w.On = a.Bool("on", false);
        if (a.Has("visible")) w.Visible = a.Bool("visible", false);
        if (a.Has("text")) w.Text = a.String("text");
        if (a.Has("textContains")) w.TextContains = a.String("textContains");
        if (a.Has("level"))
        {
            if (TryLevel(TestStepArgs.ValueText(a.Json.GetProperty("level")), out var l)) w.Level = l;
            else problem($"\"level\" in {a.Kind} is 0-65535 or a percentage like \"50%\".");
        }
        return w;
    }

    private static bool TryLevel(string? text, out ushort level)
    {
        level = 0;
        if (text == null) return false;
        try { level = Convert.ToUInt16(PanelControls.ParseValue(SigKind.Analog, text), CultureInfo.InvariantCulture); return true; }
        catch (Exception e) when (e is FormatException or OverflowException or InvalidCastException) { return false; }
    }

    private static bool Truthy(object? v) => v switch { bool b => b, null => false, string s => s.Length > 0, _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0 };

    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var tmp = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = tmp;
            }
        }
        return d[b.Length];
    }
}
