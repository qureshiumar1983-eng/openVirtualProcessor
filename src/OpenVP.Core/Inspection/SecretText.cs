using System.Text.RegularExpressions;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Inspection;

/// <summary>
/// Keeps passwords and keys out of what is shown of a running program: by the name of what holds them, and inside texts such as a JSON
/// document or a web address. A password under a name that doesn't say so can't be recognised.
/// </summary>
public static partial class SecretText
{
    public const string Hidden = SecretWords.Hidden;

    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase) { "key", "keys", "pass", "pw", "psk", "auth", "authorization", "cookie", "cookies", "bearer" };
    // A keypad and a key press are not keys to anything.
    private static readonly HashSet<string> NotAfterKey = new(StringComparer.OrdinalIgnoreCase) { "pad", "pads", "board", "press", "pressed", "presses", "released", "up", "down" };

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+")]
    private static partial Regex Word();

    /// <summary>The name says that it holds a password, a PIN, a token or a key.</summary>
    public static bool IsName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Length > 200) name = name[..200];
        if (SecretWords.IsName(name) || name.Contains("passwd", StringComparison.OrdinalIgnoreCase) || name.Contains("apikey", StringComparison.OrdinalIgnoreCase)) return true;
        var words = Word().Matches(name);
        for (var i = 0; i < words.Count; i++)
            if (Words.Contains(words[i].Value) && !(words[i].Value.StartsWith("key", StringComparison.OrdinalIgnoreCase) && i + 1 < words.Count && NotAfterKey.Contains(words[i + 1].Value)))
                return true;
        return false;
    }

    private const string Names = @"[\w\-]*(?:password|passwd|passphrase|passcode|pwd|secret|token|credential|api[_\-]?key|private[_\-]?key|psk|\bpin)\w{0,20}";

    // "password": "x"   Password=x;   pwd: x
    [GeneratedRegex(@"(?<n>" + Names + @"[""']?\s{0,5}[:=]\s{0,5})(?:""[^""]*""?|'[^']*'?|[^\s;,&}<]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Pair();

    // <password>x</password>
    [GeneratedRegex(@"(?<n><" + Names + @"[^<>]{0,200}>)[^<]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Element();

    [GeneratedRegex(@"(?<n>\b(?:Basic|Bearer|Digest)\s{1,5})[A-Za-z0-9+/=_.\-]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Header();

    // rtsp://user:pass@host
    [GeneratedRegex(@"(?<n>://[^\s/:@]{0,100}:)[^\s/@]+(?=@)", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Address();

    /// <summary>The text, at most <paramref name="max"/> characters of it, without the values that names inside it call secret.</summary>
    public static string Show(string text, int max)
    {
        // Looked at past the cut, so a secret isn't half shown because its end was left out.
        var s = text.Length > max + 2000 ? text[..(max + 2000)] : text;
        try
        {
            s = Pair().Replace(s, "${n}" + Hidden);
            s = Element().Replace(s, "${n}" + Hidden);
            s = Header().Replace(s, "${n}" + Hidden);
            s = Address().Replace(s, "${n}" + Hidden);
        }
        catch (RegexMatchTimeoutException) { return "(text not shown: it took too long to look for passwords in it)"; }
        return s.Length > max ? s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)] + "…" : s;
    }
}
