using System.Text.RegularExpressions;

namespace OpenVP.Core.Learning;

/// <summary>
/// Takes passwords out of device traffic: what was sent after a password prompt, what stands behind a word such as "password" or in a login command, and those same
/// values wherever else they turn up. A password that nothing announces can't be recognised.
/// </summary>
public sealed class TrafficSecrets
{
    /// <summary>Stands for a password. Never in real traffic, whose characters are bytes.</summary>
    public const char Mark = '\uE000';

    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);
    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Prompt = new(@"(?:pass(?:word|wd|code|phrase)?|pwd|\bpin(?: ?code)?|secret)[^\r\n]{0,20}[:>?=]?\s*$", Plain, Limit);
    private static readonly Regex[] Inline =
    [
        new(@"[""']?\b(?:password|passwd|passcode|passphrase|pwd|secret|token|api[_\-]?key|credentials?)\b[""']?[ \t]*[:=][ \t]*[""']?(?<v>[^\s""',;&<>\x00-\x1F]+)", Plain, Limit),
        new(@"\bpass\b[ \t]*[:=][ \t]*[""']?(?<v>[^\s""',;&<>\x00-\x1F]{3,})", Plain, Limit),
        new(@"\bpin(?:code)?\b[ \t]*[:=][ \t]*[""']?(?<v>\d{4,8})\b", Plain, Limit),
        new(@"^\s*(?:password|passwd|pass|pwd|pin|token|apikey)[ \t]+(?<v>[^\s?]{3,})\s*$", Plain, Limit),
        new(@"^\s*(?:login|logon|auth|authenticate)[ \t]+\S+[ \t]+(?<v>[^\s]+)\s*$", Plain, Limit),
        new(@"\bauthorization:[ \t]*(?:\w+[ \t]+)?(?<v>[^\r\n]+)", Plain, Limit),
        new(@"\b(?:set-)?cookie:[ \t]*(?<v>[^\r\n]+)", Plain, Limit),
        new(@"://[^\s/:@]+:(?<v>[^\s/@]+)@", Plain, Limit)
    ];

    private readonly HashSet<string> _values = new(StringComparer.Ordinal);

    /// <param name="known">Values already known to be secret.</param>
    public TrafficSecrets(IEnumerable<string>? known = null) { foreach (var k in known ?? []) Add(k); }

    /// <summary>The values found so far that are long enough to look for elsewhere.</summary>
    public IReadOnlyCollection<string> Values => _values;

    private void Add(string v)
    {
        v = v.Trim('\r', '\n', '\0');
        if (v.Length >= 3 && v.IndexOf(Mark) < 0 && !v.Equals("true", StringComparison.OrdinalIgnoreCase) && !v.Equals("false", StringComparison.OrdinalIgnoreCase)) _values.Add(v);
    }

    /// <summary>The messages, in order, with every password in them replaced by <see cref="Mark"/>.</summary>
    public IReadOnlyList<TrafficLine> Clean(IReadOnlyList<TrafficLine> lines)
    {
        var list = lines.ToArray();
        var prompted = new Dictionary<string, bool>(StringComparer.Ordinal);
        for (var i = 0; i < list.Length; i++)
        {
            var l = list[i];
            if (l.Dir == TrafficDir.Rx) prompted[l.Connection] = Is(Prompt, l.Text);
            else if (prompted.Remove(l.Connection, out var asked) && asked && l.Text.Trim('\r', '\n', '\0') is { Length: > 0 } typed && typed.All(c => c is >= ' ' and not (char)0x7F))
            {
                Add(typed);
                list[i] = l = l with { Text = l.Text.Replace(typed, Mark.ToString()) };
            }
            list[i] = l with { Text = InText(l.Text) };
        }
        for (var i = 0; i < list.Length; i++) list[i] = list[i] with { Text = Known(list[i].Text) };
        return list;
    }

    private static bool Is(Regex r, string s) { try { return r.IsMatch(s); } catch (RegexMatchTimeoutException) { return false; } }

    // Behind a word that announces it.
    private string InText(string text)
    {
        foreach (var r in Inline)
        {
            try
            {
                text = r.Replace(text, m =>
                {
                    var v = m.Groups["v"];
                    if (v.Value.IndexOf(Mark) >= 0) return m.Value;
                    Add(v.Value);
                    return m.Value[..(v.Index - m.Index)] + Mark + m.Value[(v.Index - m.Index + v.Length)..];
                });
            }
            catch (RegexMatchTimeoutException) { }
        }
        return text;
    }

    private string Known(string text)
    {
        foreach (var v in _values.OrderByDescending(v => v.Length)) if (text.Contains(v, StringComparison.Ordinal)) text = text.Replace(v, Mark.ToString(), StringComparison.Ordinal);
        return text;
    }

    /// <summary>One text on its own, with "(hidden)" in the place of every password that can be recognised.</summary>
    public string Hide(string? text) => string.IsNullOrEmpty(text) ? "" : Show(Known(InText(text)));

    public static string Show(string text) => text.Replace(Mark.ToString(), Reports.SecretWords.Hidden);
}
