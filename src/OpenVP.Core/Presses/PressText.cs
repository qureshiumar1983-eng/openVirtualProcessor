using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Presses;

/// <summary>A followed press as plain text and as a Mermaid sequence diagram.</summary>
public static partial class PressText
{
    [GeneratedRegex(@"\bend\b", RegexOptions.IgnoreCase)] private static partial Regex End();

    /// <param name="data">Also the text that was sent, received, shown and logged. It can hold passwords.</param>
    /// <param name="signals">Also every signal that changed, under its arrow.</param>
    public static string Render(PressTrace t, bool data = true, bool signals = false, int maxCharacters = 40_000)
    {
        var sb = new StringBuilder();
        sb.Append($"Press {t.Press.Id}, slot {t.Press.Slot}\n{t.Press.Text} on {t.Press.Panel}, {t.Press.Time.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)}\n{t.Press.Summary}\n");
        foreach (var n in t.Notes) sb.Append($"Note: {n}\n");
        sb.Append($"\nFollowed for {PressFollower.Ms(t.FollowedMs)}. \"likely\" means it, or something before it, is only tied to the press by when it happened.\n\n");
        var names = t.Lanes.ToDictionary(l => l.Id, l => l.Name);
        foreach (var r in t.Rows)
        {
            var line = new StringBuilder();
            line.Append($"{"+" + PressFollower.Ms(r.T),9}  {(r.Certain ? "      " : "likely")}  {(r.From == r.To ? names[r.From] : $"{names[r.From]} -> {names[r.To]}")}: {r.Text}");
            if (data && !string.IsNullOrEmpty(r.Data)) line.Append($" \"{Shown(r.Data)}\"");
            if (!r.Certain) line.Append($" ({r.Why})");
            line.Append('\n');
            if (signals)
                foreach (var s in r.Steps.Select(i => t.Steps[i]).Where(s => s.Signal != null))
                    line.Append($"{"",19}{Shown(s.Signal!)}{(data && !string.IsNullOrEmpty(s.Data) && s.Kind == PressSteps.Logic ? $" \"{Shown(s.Data)}\"" : "")}{(s.Symbol is null ? "" : $", by {Shown(s.Symbol)}")}{(s.Parent is { } p && t.Steps[p].Signal is { } c && s.How != PressLinks.Matched ? $", because of {Shown(c.Split(" = ")[0])}" : "")}{(s.Certain ? "" : ", likely")}\n");
            if (sb.Length + line.Length > maxCharacters) { sb.Append("(cut here: the text was too long)\n"); break; }
            sb.Append(line);
        }
        return sb.ToString();
    }

    /// <summary>The diagram in Mermaid's text form: a full line for what is certain, a dashed one marked "likely" for what isn't.</summary>
    public static string Mermaid(PressTrace t, bool data = false)
    {
        var sb = new StringBuilder("sequenceDiagram\n");
        var ids = t.Lanes.Select((l, i) => (l.Id, Short: "L" + i)).ToDictionary(x => x.Id, x => x.Short);
        foreach (var l in t.Lanes) sb.Append($"    participant {ids[l.Id]} as {Safe(l.Name)}\n");
        foreach (var r in t.Rows)
            sb.Append($"    {ids[r.From]}{(r.Certain ? "->>" : "-->>")}{ids[r.To]}: {Safe($"+{PressFollower.Ms(r.T)} {r.Text}{(data && !string.IsNullOrEmpty(r.Data) ? $" \"{Shown(r.Data)}\"" : "")}{(r.Certain ? "" : " (likely)")}")}\n");
        return sb.ToString();
    }

    // Mermaid reads #NN; as a character. Everything that could end a line, start a comment or a block, or become HTML goes in that way.
    private static string Safe(string s)
    {
        var sb = new StringBuilder(s.Length + 16);
        foreach (var c in End().Replace(Shown(s), m => m.Value[0] + "\u0001" + m.Value[1..]))
            if (c == '\u0001') sb.Append("#8203;");
            else if (c is '#' or ';' or '<' or '>' or '&' or '%' or '{' or '}' or '\\' or '`') sb.Append('#').Append((int)c).Append(';');
            else sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Control characters as escapes, so text from a device can't start a line of its own.</summary>
    internal static string Shown(string s)
    {
        if (!s.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return s;
        return string.Concat(s.Select(c => char.IsControl(c) ? SimText.Escape(c.ToString()) : c is '\u2028' or '\u2029' ? " " : c.ToString()));
    }
}
