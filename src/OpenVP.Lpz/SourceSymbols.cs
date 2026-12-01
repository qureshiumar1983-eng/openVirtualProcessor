namespace OpenVP.Lpz;

/// <summary>One wired pin of a source symbol: its 1-based pin number, the signal on it and that signal's kind.</summary>
public sealed record SourcePin(int Pin, string Signal, string Kind);

/// <summary>
/// A compiled record OpenVP can't run, with the symbol the program's source (.smw) shows behind it.
/// <see cref="Inside"/> is true when the record sits in a user module: then the name is the module's, not the symbol's.
/// </summary>
public sealed record SourceSymbolUse(int Type, string Path, int Code, string Name, bool Inside,
    IReadOnlyList<SourcePin> Inputs, IReadOnlyList<SourcePin> Outputs);

/// <summary>
/// Names the symbols behind compiled record types, from the program's own source. A compiled record and a source
/// symbol that drive the same named signal are the same symbol, so this needs the .smw (archived inside the
/// .lpz, or next to it) and the signal names (.sig). It reads only what it needs from the .smw.
/// </summary>
public static class SourceSymbols
{
    private sealed class Sym
    {
        public int Handle, Code;
        public string Name = "";
        public bool Disabled;
        public readonly List<(int Pin, int Signal)> In = new(), Out = new();
    }

    /// <summary>The records whose type <paramref name="wanted"/> accepts, each with its source symbol where one can be paired.</summary>
    public static IReadOnlyList<SourceSymbolUse> Identify(LpzPackage pkg, SigTable? sig, Func<int, bool> wanted)
    {
        var found = new List<SourceSymbolUse>();
        if (pkg.SourceText == null || sig == null) return found;
        var records = pkg.Logic.Symbols.Where(s => !s.IsDevice && wanted(s.Type)).ToList();
        if (records.Count == 0) return found;

        var (symbols, names, kinds) = Parse(pkg.SourceText);
        // Who drives each named signal in the source.
        var driver = new Dictionary<string, Sym>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in symbols.OrderBy(s => s.Handle))
            foreach (var (_, h) in s.Out)
                if (names.TryGetValue(h, out var n) && Named(n)) driver.TryAdd(n, s);

        foreach (var rec in records)
        {
            Sym? src = null;
            foreach (var o in rec.Outputs)
                if (o > 1 && sig.NameOf(o) is { } name && driver.TryGetValue(name, out src)) break;
            if (src == null) continue;
            List<SourcePin> Pins(List<(int Pin, int Signal)> pins) => pins
                .Where(p => names.TryGetValue(p.Signal, out var n) && Named(n))
                .Select(p => new SourcePin(p.Pin, names[p.Signal], kinds.GetValueOrDefault(p.Signal) switch { 2 => "analog", 4 => "serial", _ => "digital" }))
                .OrderBy(p => p.Pin).ToList();
            found.Add(new SourceSymbolUse(rec.Type, rec.Path, src.Code, src.Name, rec.Path.Contains(':'), Pins(src.In), Pins(src.Out)));
        }
        return found;
    }

    /// <summary>
    /// What to say about a type in the unsupported list: the symbol's name, SmC code and which pins the program wires.
    /// No signal names, since this text ends up in shared files and issue reports. Null when nothing was paired.
    /// </summary>
    public static string? Describe(IEnumerable<SourceSymbolUse> uses)
    {
        var groups = uses.GroupBy(u => (u.Code, u.Name, u.Inside)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Name, StringComparer.Ordinal).ToList();
        if (groups.Count == 0) return null;
        var parts = new List<string>();
        foreach (var g in groups.Take(3))
        {
            if (g.Key.Inside) { parts.Add($"unidentified; inside {g.Key.Name}"); continue; }
            var text = $"{g.Key.Name} (SmC {g.Key.Code}), named from the program's source";
            var pins = new[] { PinList("in", g.SelectMany(u => u.Inputs)), PinList("out", g.SelectMany(u => u.Outputs)) }.Where(p => p != null).ToList();
            if (pins.Count > 0) text += "; pins wired: " + string.Join("; ", pins);
            parts.Add(text);
        }
        if (groups.Count > 3) parts.Add($"and {groups.Count - 3} more");
        return string.Join(" / ", parts);
    }

    private static string? PinList(string label, IEnumerable<SourcePin> pins)
    {
        var distinct = pins.GroupBy(p => p.Pin).Select(g => g.First()).OrderBy(p => p.Pin).ToList();
        if (distinct.Count == 0) return null;
        const int max = 16;
        return $"{label} " + string.Join(", ", distinct.Take(max).Select(p => $"{p.Pin} {p.Kind}")) + (distinct.Count > max ? $" and {distinct.Count - max} more" : "");
    }

    /// <summary>A signal with a name of its own: not unwired, not a constant, not one of SIMPL Windows' reserved placeholders.</summary>
    private static bool Named(string n) => n.Length > 0 && n != "0" && n != "1" && !n.StartsWith("//__", StringComparison.Ordinal);

    private static (List<Sym> Symbols, Dictionary<int, string> Names, Dictionary<int, int> Kinds) Parse(string text)
    {
        var symbols = new List<Sym>();
        var names = new Dictionary<int, string>();
        var kinds = new Dictionary<int, int>();
        Dictionary<string, string>? block = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line == "[") { block = new Dictionary<string, string>(StringComparer.Ordinal); continue; }
            if (block == null) continue;
            if (line != "]")
            {
                var eq = line.IndexOf('=');
                if (eq > 0) block[line[..eq]] = line[(eq + 1)..];
                continue;
            }
            int Num(string key) => block.TryGetValue(key, out var v) && int.TryParse(v, out var n) ? n : 0;
            switch (block.GetValueOrDefault("ObjTp"))
            {
                case "Sg":
                    names[Num("H")] = block.GetValueOrDefault("Nm") ?? "";
                    kinds[Num("H")] = Num("SgTp");
                    break;
                case "Sm":
                    var s = new Sym { Handle = Num("H"), Code = Num("SmC"), Name = (block.GetValueOrDefault("Nm") ?? "").Trim(), Disabled = block.GetValueOrDefault("OpF") == "0" };
                    foreach (var (k, v) in block)
                    {
                        if (k.Length < 2 || (k[0] != 'I' && k[0] != 'O') || !int.TryParse(k.AsSpan(1), out var pin) || !int.TryParse(v, out var h) || h <= 0) continue;
                        (k[0] == 'I' ? s.In : s.Out).Add((pin, h));
                    }
                    if (!s.Disabled) symbols.Add(s);
                    break;
            }
            block = null;
        }
        return (symbols, names, kinds);
    }
}
