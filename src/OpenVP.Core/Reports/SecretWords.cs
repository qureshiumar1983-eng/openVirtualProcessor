using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Community;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Reports;

/// <summary>
/// Keeps passwords out of a report. <see cref="Redactor"/> finds what looks like one (and addresses, keys and user names); this adds what only the names tell:
/// the value of a control called "Login Password" is taken out wherever it turns up. Nothing can recognise a password under another name.
/// </summary>
public static class SecretWords
{
    public const string Hidden = "(hidden)";

    private static readonly Regex Name = new(@"pass[_\- ]?(?:word|code|phrase|wd)|pwd|secret|token|credential|api[_\- ]?key|(?<![a-z])pin(?![a-z])|(?-i:(?<=[a-z])P(?:in|IN)(?![a-z]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The name says that what it holds is a password, a PIN or a key.</summary>
    public static bool IsName(string? name) => !string.IsNullOrEmpty(name) && Name.IsMatch(name);

    /// <summary>Remembers a value to take out. Values that say nothing (true, 0, a letter or two) aren't: taking those out would only spoil the text.</summary>
    public static void Add(ISet<string> values, string? value)
    {
        if (value?.Trim() is { Length: >= 3 } v && !v.Equals("true", StringComparison.OrdinalIgnoreCase) && !v.Equals("false", StringComparison.OrdinalIgnoreCase)) values.Add(v);
    }

    /// <summary>Remembers the values a step gives to, or expects of, a control whose name says it is secret.</summary>
    public static void AddFrom(ISet<string> values, string kind, JsonElement step)
    {
        if (!step.TryGetProperty(kind, out var main) || !IsName(TestStepArgs.ValueText(main))) return;
        foreach (var key in new[] { "value", "text", "textContains" })
            if (step.TryGetProperty(key, out var v)) Add(values, TestStepArgs.ValueText(v));
    }

    /// <summary>The text without these values and without what <see cref="Redactor"/> takes out, at most <paramref name="max"/> characters.</summary>
    public static string Clean(string? text, IEnumerable<string> values, int max = 1000)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var cut = text.Length > max * 4;
        if (cut) text = text[..(max * 4)];
        foreach (var v in values.OrderByDescending(v => v.Length)) text = text.Replace(v, Hidden, StringComparison.OrdinalIgnoreCase);
        text = Redactor.Clean(text);
        return text.Length > max ? text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] + "…" : cut ? text + "…" : text;
    }
}
