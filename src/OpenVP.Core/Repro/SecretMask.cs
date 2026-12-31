using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenVP.Core.Repro;

/// <summary>
/// Puts something else in the place of each password, the same everywhere and of the same length, so that what a program compares still agrees: the code a test types and
/// the one in the NVRAM. In device traffic a password is marked instead (<see cref="Learning.TrafficSecrets"/>), and the simulators take any.
/// </summary>
public sealed class SecretMask
{
    private readonly List<(string Value, string Mask)> _all;

    public SecretMask(IEnumerable<string> secrets)
    {
        var list = secrets.Where(s => s.Length >= 3).Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length).ThenBy(s => s, StringComparer.Ordinal).Take(200).ToList();
        _all = list.Select((s, i) => (s, new string(s.Select((c, at) => at < s.Length - 1 ? char.IsAsciiDigit(c) ? at == 0 ? '1' : '0' : 'x' : char.IsAsciiDigit(c) ? (char)('0' + i % 10) : (char)('a' + i % 26)).ToArray()))).ToList();
    }

    public int Count => _all.Count;

    public string Text(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        foreach (var (v, m) in _all) s = s.Replace(v, m, StringComparison.Ordinal);
        return s;
    }

    /// <summary>The same in the values of a JSON text; text that isn't JSON comes back as it is.</summary>
    public string Json(string text)
    {
        if (_all.Count == 0) return text;
        JsonNode? root;
        try { root = JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException) { return text; }
        var changed = false;
        JsonNode? Clean(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var (k, v) in o.ToList()) if (Clean(v) is { } x && x != v) o[k] = x;
                    return o;
                case JsonArray a:
                    for (var i = 0; i < a.Count; i++) if (Clean(a[i]) is { } x && x != a[i]) a[i] = x;
                    return a;
                case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                    var s = v.GetValue<string>();
                    if (Text(s) is var t && t != s) { changed = true; return JsonValue.Create(t); }
                    return v;
                // A code typed as a number.
                case JsonValue v when v.GetValueKind() == JsonValueKind.Number && _all.FirstOrDefault(x => x.Value == v.ToJsonString()) is { Mask: { } m } && long.TryParse(m, out var number): changed = true; return JsonValue.Create(number);
                default: return n;
            }
        }
        root = Clean(root);
        return changed ? root!.ToJsonString(ReproFile.Json) : text;
    }

    /// <summary>The same in a file, whatever it holds. Null when nothing had to change.</summary>
    public byte[]? File(string name, byte[] data)
    {
        byte[]? changed = null;
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && Encoding.UTF8.GetString(data) is var text && Json(text) is var clean && clean != text) data = changed = Encoding.UTF8.GetBytes(clean);
        foreach (var (v, m) in _all)
            foreach (var e in new[] { Encoding.Latin1, Encoding.UTF8, Encoding.Unicode })
            {
                var (from, to) = (e.GetBytes(v), e.GetBytes(m));
                if (to.Length != from.Length) to = [.. to, .. Enumerable.Repeat((byte)'x', from.Length - to.Length)]; // letters beyond ASCII take two bytes in UTF-8
                for (int at = 0, i; (i = (changed ?? data).AsSpan(at).IndexOf(from)) >= 0; at += i + from.Length) to.CopyTo(changed ??= (byte[])data.Clone(), at + i);
            }
        return changed;
    }
}
