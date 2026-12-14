using OpenVP.Core;

namespace OpenVP.Simpl;

public sealed partial class SimplRuntime : ISymbolComments
{
    private IReadOnlyDictionary<string, string>? _comments;

    /// <summary>The comment lines written on each symbol in SIMPL Windows (the <c>Cmn1</c>, <c>Cmn2</c>, ... fields), by graph symbol id.</summary>
    public IReadOnlyDictionary<string, string> GetSymbolComments() => _comments ??= BuildComments();

    private Dictionary<string, string> BuildComments()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sym in _file.Symbols.Values)
        {
            var lines = sym.Raw.Fields
                .Where(kv => kv.Key.StartsWith("Cmn", StringComparison.Ordinal) && kv.Value.Trim().Length > 0)
                .OrderBy(kv => int.TryParse(kv.Key.AsSpan(3), out var i) ? i : 0)
                .Select(kv => kv.Value.Trim())
                .ToList();
            if (lines.Count > 0) d[SymbolId(sym)] = string.Join(" ", lines);
        }
        return d;
    }
}
