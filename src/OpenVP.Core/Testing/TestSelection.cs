using System.Text.RegularExpressions;

namespace OpenVP.Core.Testing;

/// <summary>Which tests of a suite to take: by part of the name, by tag (any of these), and without a tag (none of these).</summary>
public sealed record TestSelection(string? Name = null, IReadOnlyList<string>? Tags = null, IReadOnlyList<string>? ExcludeTags = null)
{
    public const int MaxTags = 20;
    /// <summary>Exactly these tests, by their whole names; null for any.</summary>
    public IReadOnlyList<string>? Names { get; init; }
    private static readonly Regex Pattern = new(@"^[\p{L}\p{N}_][\p{L}\p{N}_.-]{0,39}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool IsTag(string? s) => s != null && Pattern.IsMatch(s);

    /// <summary>Tags as a person types them, "smoke, night", as a list. Throws <see cref="ArgumentException"/> for something that can't be a tag.</summary>
    public static IReadOnlyList<string> ParseTags(string? text)
    {
        var list = (text ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.FirstOrDefault(t => !IsTag(t)) is { } bad) throw new ArgumentException($"\"{(bad.Length > 60 ? bad[..60] + "…" : bad)}\" can't be a tag: use letters, digits, _, - and ., at most 40.");
        return list.Count <= MaxTags ? list : throw new ArgumentException($"At most {MaxTags} tags.");
    }

    public bool ByTag => Tags is { Count: > 0 } || ExcludeTags is { Count: > 0 };

    public bool Takes(TestCase t) => (string.IsNullOrWhiteSpace(Name) || t.Name.Contains(Name.Trim(), StringComparison.OrdinalIgnoreCase))
        && (Tags is not { Count: > 0 } || Tags.Any(t.HasTag)) && ExcludeTags?.Any(t.HasTag) != true && Names?.Contains(t.Name) != false;

    /// <summary>
    /// Why this can't be used on the suite, or null: it leaves no test, or (<paramref name="strict"/>, and always for a live suite) it leaves out a tag no test
    /// has. A misspelt one would run in a real room exactly what someone wanted to keep out.
    /// </summary>
    public string? Problem(TestSuite suite, bool strict = false)
    {
        if (suite.Tests.Count == 0) return "The suite has no tests.";
        string All() => suite.Tests.SelectMany(t => t.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(30).ToList() is { Count: > 0 } l ? $"Its tags: {string.Join(", ", l)}." : "It has no tags.";
        if ((strict || suite.Live != null) && ExcludeTags?.FirstOrDefault(x => !suite.Tests.Any(t => t.HasTag(x))) is { } unknown)
            return $"No test in the suite has the tag \"{unknown}\", so leaving it out would leave out nothing. {All()}";
        if (suite.Tests.Any(Takes)) return null;
        return !ByTag ? $"No test name contains \"{Name}\"." : $"No test in the suite matches the tags{(string.IsNullOrWhiteSpace(Name) ? "" : " and the name")}. {All()}";
    }
}
