using System.Globalization;
using System.Text;

namespace OpenVP.Core;

/// <summary>
/// A panel written out as plain text, with the feedback it shows now: pages, buttons with their label and on/off state, slider levels and
/// text. For an AI assistant (and the screenshot tool when no browser is available): it says what a person would see, in words.
/// </summary>
public static class PanelText
{
    /// <summary>The generated panel (one control per signal), grouped as on the page.</summary>
    public static string FromAutoPanel(AutoPanelModel m, string? group = null, int maxControls = 400)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Generated panel for slot {m.Slot} ({m.Program}): {m.ControlCount} controls").AppendLine(m.Truncated ? " (the page shows only the first ones)." : ".");
        var n = 0;
        foreach (var g in m.Groups)
        {
            var title = g.Subtitle is { Length: > 0 } s ? $"{g.Title} ({s})" : g.Title;
            if (group != null && !SignalExplain.Matches(title, group) && !SignalExplain.Matches(g.Id, group)) continue;
            sb.AppendLine().Append("## ").AppendLine(title);
            foreach (var c in g.Controls)
            {
                if (n++ >= maxControls) { sb.AppendLine($"… {m.ControlCount - maxControls} more not shown."); return sb.ToString(); }
                sb.Append("  ").AppendLine(c.Kind switch
                {
                    "digital" => $"[{(Truthy(c.Value) ? "ON " : "off")}] {c.Label}  (button: press {c.DriveName}, feedback {c.FeedbackName})",
                    "analog" => $"{c.Label}: {Level(c.Value)}  (slider: {c.DriveName}, feedback {c.FeedbackName})",
                    _ => $"{c.Label}: {Quote(c.Value)}  (text: {c.DriveName}, feedback {c.FeedbackName})"
                });
            }
        }
        return sb.ToString();
    }

    /// <summary>A smart-graphics project as it is drawn, with the values the device (IP ID) shows now. <paramref name="page"/> picks one page (0-based).</summary>
    public static string FromSmartGraphics(SgProject p, Func<JoinKey, object?> feedback, int? page = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Panel project \"{p.Name}\" ({p.Format}), {p.Pages.Count} page{(p.Pages.Count == 1 ? "" : "s")}: {string.Join(", ", p.Pages.Select((x, i) => $"{i + 1}. {x.Name}"))}");
        for (var i = 0; i < p.Pages.Count; i++)
        {
            if (page != null && page != i) continue;
            var pg = p.Pages[i];
            sb.AppendLine().AppendLine($"## Page {i + 1}: {pg.Name} ({pg.Kind}, {pg.Width}×{pg.Height})");
            foreach (var o in pg.Objects.OrderBy(o => o.Y / 10).ThenBy(o => o.X))
            {
                var j = o.Joins; var so = j.SmartObject;
                object? D(uint join) => join == 0 ? null : feedback(new JoinKey(SigKind.Digital, join, so));
                object? A(uint join) => join == 0 ? null : feedback(new JoinKey(SigKind.Analog, join, so));
                object? S(uint join) => join == 0 ? null : feedback(new JoinKey(SigKind.Serial, join, so));
                var at = $"@{o.X},{o.Y} {o.W}×{o.H}";
                var pre = so != 0 ? $"smart object {so} " : "";
                string line = o.Type switch
                {
                    "button" => $"[{(j.Feedback != 0 && Truthy(D(j.Feedback)) ? "ON " : "off")}] {Label(j.SerialIn != 0 && S(j.SerialIn) is string { Length: > 0 } t ? t : o.Text, o.Name)}  ({pre}button{(j.Press != 0 ? $", press d{j.Press}" : "")}{(j.Feedback != 0 ? $", feedback d{j.Feedback}" : "")}) {at}",
                    "text" => $"{(j.SerialOut != 0 ? "Text entry" : "Text")} {Quote(j.SerialIn != 0 ? S(j.SerialIn) : o.Text)}{(o.Name.Length > 0 ? $" ({o.Name})" : "")}  ({pre}{(j.SerialIn != 0 ? $"s{j.SerialIn}" : "fixed")}{(j.SerialOut != 0 ? $", sends s{j.SerialOut}" : "")}) {at}",
                    "slider" => $"Slider {Label(o.Text, o.Name)}: {(j.AnalogIn != 0 ? Level(A(j.AnalogIn)) : "no feedback")}  ({pre}{(j.AnalogOut != 0 ? $"sets a{j.AnalogOut}" : "")}{(j.AnalogIn != 0 ? $", feedback a{j.AnalogIn}" : "")}) {at}",
                    "gauge" => $"Gauge {Label(o.Text, o.Name)}: {(j.AnalogIn != 0 ? Level(A(j.AnalogIn)) : "no join")}  ({pre}a{j.AnalogIn}) {at}",
                    "list" => $"List {Label(o.Text, o.Name)}: {ListItems(o, so, feedback)}  ({pre}list) {at}",
                    "image" => $"Image {Label(o.Image, o.Name)} {at}",
                    "box" => $"Box {Label(o.Text, o.Name)} {at}",
                    _ => $"(not drawn: {o.Detail ?? o.Type} {Label(o.Text, o.Name)}) {at}"
                };
                sb.Append("  ").AppendLine(line);
            }
        }
        return sb.ToString();
    }

    private static string ListItems(SgObject o, uint so, Func<JoinKey, object?> feedback)
    {
        var items = o.Items is { Count: > 0 } it ? it : new[] { "Item 1" };
        var j = o.Joins;
        return string.Join(" | ", items.Take(40).Select((label, i) =>
        {
            var fj = so != 0 ? (uint)(i + 1) : j.Feedback != 0 ? j.Feedback + (uint)i : (j.Press != 0 ? j.Press + (uint)i : (uint)(i + 1));
            var text = so != 0 && feedback(new JoinKey(SigKind.Serial, (uint)(i + 1), so)) is string { Length: > 0 } t ? t : label;
            return $"[{(Truthy(feedback(new JoinKey(SigKind.Digital, fj, so))) ? "ON " : "off")}] {text}";
        }));
    }

    private static string Label(string? text, string? name) => !string.IsNullOrWhiteSpace(text) ? $"\"{text}\"" : !string.IsNullOrWhiteSpace(name) ? name! : "(no label)";

    private static string Quote(object? v) => "\"" + (v?.ToString() ?? "") + "\"";

    private static string Level(object? v)
    {
        var n = v == null ? 0 : Convert.ToDouble(v, CultureInfo.InvariantCulture);
        var pct = (int)Math.Round(Math.Clamp(n / 65535 * 100, 0, 100));
        var filled = pct / 10;
        return $"{new string('#', filled)}{new string('-', 10 - filled)} {pct}% ({n.ToString(CultureInfo.InvariantCulture)})";
    }

    private static bool Truthy(object? v) => v switch { bool b => b, null => false, string s => s.Length > 0, _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0 };
}
