using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Testing;
using OpenVP.Lpz;

namespace OpenVP.Simpl;

/// <summary>
/// Makes one small change at a time in a SIMPL Windows program, for mutation testing (docs/mutation-testing.md): AND for OR, an inverted result, a wire taken off, another
/// delay or preset. A .smw is changed in its text and a .lpz in its logic file; of a .smw with its compiled program beside it, each symbol is changed in the one it runs from.
/// Changes that can make no difference (an AND with one input made an OR) are left out where that is plain.
/// </summary>
public sealed class SimplMutator : IProgramMutator
{
    /// <summary>What to do to the files.</summary>
    /// <param name="Compiled">The .lpz, where <paramref name="At"/> is the record's offset; else the .smw, where it is the symbol's handle.</param>
    /// <param name="Gate">The symbol it becomes.</param>
    /// <param name="Pin">The input pin whose wire goes (1-based); <paramref name="High"/>: it then reads as 1.</param>
    /// <param name="Param">The parameter that changes (0-based), and its new value.</param>
    private sealed record Edit(bool Compiled, string? LogicFile, int At, string? Gate = null, bool? OldHigh = null, bool? NewHigh = null, int Pin = 0, bool High = false, int Param = -1, string? Value = null);

    /// <summary>A symbol or record, the same way for both formats.</summary>
    private sealed record Part(string Name, string Place, LogicSymbol? Logic, Edit At, IReadOnlyList<int> In, IReadOnlyList<int> Out, IReadOnlyList<string> Params, bool Ticks,
        Func<int, bool> Constant, Func<int, string> Signal, Func<int, string> Trace, Func<int, bool> CanUnwire)
    {
        public bool Wired(IReadOnlyList<int> pins, int pin) => pin >= 1 && pin <= pins.Count && !Constant(pins[pin - 1]);
    }

    public string? Refuses(string file) => Path.GetExtension(file).ToLowerInvariant() is ".smw" or ".lpz" ? null
        : "Only SIMPL Windows programs (.smw, .lpz) can be changed for this. A SIMPL# program has no symbols and wires to change.";

    public IReadOnlyList<Mutation> Find(IProgramRuntime running) => (running switch
    {
        SimplRuntime s => Parts(s), LpzRuntime l => Parts(l),
        _ => throw new ThrowawayException("Only SIMPL Windows programs can be changed for this.")
    }).SelectMany(Changes).ToList();

    // ------------------------------------------------------------------ the parts of a program

    private static IEnumerable<Part> Parts(SimplRuntime s)
    {
        var numbers = s.Compiled?.Logic.Symbols.ToDictionary(r => r.Offset);
        foreach (var (sym, logic, rec) in s.RunningSymbols())
        {
            // Without a declared type (SgTp) an analog or serial signal has its kind from the pins on it: taking one off could change that too.
            bool Sure(int h) => s.KindOf(h) == SigKind.Digital || s.Compiled?.Signals != null || s.Source.Signals.GetValueOrDefault(h)?.Type is 2 or 4;
            if (rec == null)
                yield return new Part(sym.Name.Trim(), SimplRuntime.SymbolId(sym), logic, new Edit(false, null, sym.Handle), sym.Inputs, sym.Outputs, sym.Parameters, false,
                    s.IsConstantSignal, s.NameOfSignal, s.TraceNameOf, Sure);
            else if (numbers != null && numbers.TryGetValue(rec.Offset, out var original))
                yield return new Part(sym.Name.Trim(), rec.Path, logic, new Edit(true, s.Compiled!.LogicFile, rec.Offset), rec.Inputs, rec.Outputs, Texts(original), true,
                    s.IsConstantSignal, s.NameOfSignal, s.TraceNameOf, Sure);
        }
    }

    private static IEnumerable<Part> Parts(LpzRuntime l)
    {
        foreach (var (rec, logic) in l.RunningRecords)
        {
            var name = logic?.Name ?? (rec.IpId is { } ip ? $"IP ID {ip:X2}" : rec.Type == -48 && rec.Params.Count > 1 ? $"SIMPL+ {Path.GetFileNameWithoutExtension(rec.Params[1].Text)}"
                : PrimitiveCatalog.Known.GetValueOrDefault(rec.Type)?.Name ?? $"type {rec.Type}");
            yield return new Part(name, rec.Path, logic, new Edit(true, l.Package.LogicFile, rec.Offset), rec.Inputs, rec.Outputs, Texts(rec), true,
                x => x <= 1, l.SignalName, l.SignalName, x => l.Package.Signals != null || l.SignalKind(x) == SigKind.Digital);
        }
    }

    // As a .smw writes them, so both formats are read and changed the same way.
    private static List<string> Texts(BinSymbol r) => r.Params.Select(p => p.Text != null ? $"\"{p.Text}\"" : (p.Number ?? 0).ToString(CultureInfo.InvariantCulture)).ToList();

    // ------------------------------------------------------------------ what can be changed in one

    private static readonly Dictionary<string, string> Other = new() { ["AND"] = "OR", ["OR"] = "AND", ["NAND"] = "NOR", ["NOR"] = "NAND" };
    private static readonly Dictionary<string, string> Opposite = new()
    {
        ["AND"] = "NAND", ["NAND"] = "AND", ["OR"] = "NOR", ["NOR"] = "OR", ["XOR"] = "XNOR", ["XNOR"] = "XOR",
        ["Transition Gate"] = "Transition Gate (falling)", ["Transition Gate (falling)"] = "Transition Gate"
    };
    private static readonly HashSet<string> Ignored = ["Serial Force", "Digital Force", "Analog Force", "Ethernet Offline Manager", "Poll Manager", "Set System Clock", "Touchpanel Sleep/Wake Manager"];

    private static IEnumerable<Mutation> Changes(Part p)
    {
        // Logic that drives nothing can't be told from logic that is broken.
        if (p.Logic != null && (Ignored.Contains(p.Logic.Name) || !p.Out.Any(h => !p.Constant(h)))) yield break;
        var ins = p.In.Where(h => !p.Constant(h)).Distinct().ToList();
        var all = ins.Concat(p.Out.Where(h => !p.Constant(h))).Distinct().ToList();
        Mutation Make(string kind, string change, Edit edit, IReadOnlyList<int>? signals = null, IReadOnlyList<int>? watch = null) =>
            new(kind, p.Name, p.Place, change, (signals ?? all).Take(8).Select(p.Signal).ToList()) { Edit = edit, Watch = (watch ?? signals ?? all).Select(p.Trace).ToList() };

        var name = p.Logic?.Name ?? "";
        var gate = Other.TryGetValue(name, out var other);
        if (gate && ins.Count >= 2)
            yield return Make(Mutation.Gate, $"works as {other} instead of {name}", p.At with { Gate = other, OldHigh = name is "AND" or "NAND", NewHigh = other is "AND" or "NAND" }, watch: ins);
        if (Opposite.TryGetValue(name, out var opposite) && ins.Count > 0)
            yield return Make(Mutation.Invert, name.StartsWith("Transition", StringComparison.Ordinal) ? "acts on the other edge" : $"its result is inverted ({opposite} instead of {name})", p.At with { Gate = opposite }, watch: ins);
        if (name is "NOT" or "Multiple NOT" && p.Wired(p.In, 1) && ins.Count == 1 && p.Wired(p.Out, 1) && p.Out.Count(h => !p.Constant(h)) == 1)
            yield return Make(Mutation.Invert, "no longer inverts", p.At with { Gate = "Button Presser" }, watch: ins);

        // Pins that the symbol reads: some are listed but have no effect.
        var order = p.At.Compiled ? null : p.Logic?.SmwPinOrder?.Invoke(p.In.Count, p.Out.Count);
        for (var pin = 1; pin <= p.In.Count; pin++)
        {
            var h = p.In[pin - 1];
            if (p.Constant(h) || !p.CanUnwire(h) || order != null && !order.Contains(pin) || pin == 2 && (name is "One Shot" or "Retriggerable One Shot")) continue;
            if ((gate || name is "XOR" or "XNOR") && p.In.Count(x => x == h) > 1) continue;
            yield return Make(Mutation.Wire, $"the wire from {p.Signal(h)} to input {pin} is taken off", p.At with { Pin = pin, High = p.Logic?.UnwiredHigh(pin) == true }, [h]);
        }

        for (var i = 0; i < p.Params.Count; i++)
        {
            var raw = p.Params[i].Trim();
            var kind = Use(p, name, i);
            if (kind == null || raw.Length == 0) continue;
            if (raw[0] == '"')
            {
                if (kind == Mutation.Preset && OtherText(raw) is { } text) yield return Make(kind, $"one character of text {i + 1} is another", p.At with { Param = i, Value = text });
            }
            else if (OtherNumber(raw, kind == Mutation.Delay) is { } number)
            {
                string Say(string v) => p.Ticks && kind == Mutation.Delay ? (long.Parse(v, CultureInfo.InvariantCulture) / 100.0).ToString("0.##", CultureInfo.InvariantCulture) + "s" : v;
                yield return Make(kind, $"{(kind == Mutation.Delay ? "time" : "value")} {i + 1} is {Say(number)} instead of {Say(raw)}", p.At with { Param = i, Value = number });
            }
        }
    }

    /// <summary>What a parameter (0-based) is, if changing it makes a difference: a delay, a preset, or null.</summary>
    private static string? Use(Part p, string name, int i)
    {
        bool In(int pin) => p.Wired(p.In, pin);
        bool Out(int pin) => p.Wired(p.Out, pin);
        return name switch
        {
            "Oscillator" => i < 2 ? Mutation.Delay : null,
            "One Shot" or "Retriggerable One Shot" or "Pulse Stretcher" or "Multiple One Shots" or "Debounce" or "Analog Ramp" or "Analog Delay" or "Serial Delay" or "Analog Debounce" or "Serial/Analog One-Shot" => i == 0 ? Mutation.Delay : null,
            "Delay" or "Long Delay" => i == 0 || In(i + 1) ? Mutation.Delay : null,
            "Stepper" => i == 0 || i % 2 == 1 && Out((i - 1) / 2 + 2) ? Mutation.Delay : null,
            "Analog Ramp (Bounds Limited)" => i switch { 0 => Mutation.Delay, 1 or 2 => Mutation.Preset, _ => null },
            "Analog Initialize" => p.In.Count > 1 && p.Out.Count == 1 ? In(i + 1) ? Mutation.Preset : null : Out(i + 1) ? Mutation.Preset : null,
            "Analog Equate" or "Serial Equate" => Out(i + 1) ? Mutation.Preset : null,
            "Preset" => i > 0 && Out(i) ? Mutation.Preset : null,
            "Analog Step" => Mutation.Preset,
            "Serial Send" => i < p.In.Count && p.In[i] > 0 ? Mutation.Preset : null,
            "Multiple Serial Send" => Out(i + 1) ? Mutation.Preset : null,
            "Multiple Discrete Serial Send" => Out(i + 1) && i < p.In.Count && p.In[i] > 0 ? Mutation.Preset : null,
            "Serial I/O" => In(i + 2) || Out(i + 2) ? Mutation.Preset : null,
            _ => null
        };
    }

    /// <summary>A delay twice as long, or another value: half, or one more when it is small. The unit stays. Null when there is nothing to change.</summary>
    public static string? OtherNumber(string raw, bool delay)
    {
        if (!SmwFile.TryParseNumber(raw, out var v) || delay && v <= 0) return null;
        var unit = raw.EndsWith("ms", StringComparison.OrdinalIgnoreCase) ? 2 : char.IsAsciiDigit(raw[^1]) ? 0 : 1;
        var (number, suffix) = (raw[..^unit], raw[^unit..]);
        if (suffix is "h" or "H") return (delay ? v * 2 : Next(v)).ToString("X", CultureInfo.InvariantCulture) + suffix;
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
        var n = delay ? d * 2 : d == Math.Floor(d) ? Next((long)d) : d / 2;
        return n is > int.MaxValue or < int.MinValue ? null : n.ToString("0.####", CultureInfo.InvariantCulture) + suffix;
        static long Next(long x) => Math.Abs(x) >= 10 ? x / 2 : x + 1;
    }

    /// <summary>The text with its first letter or digit changed, not one of an escape such as \x0D. Null when it has none.</summary>
    public static string? OtherText(string raw)
    {
        for (var i = raw.StartsWith('"') ? 1 : 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '\\') { i += i + 1 < raw.Length && (raw[i + 1] is 'x' or 'X') ? 3 : 1; continue; }
            if (char.IsAsciiLetterOrDigit(c)) return raw[..i] + (char.IsAsciiDigit(c) ? c == '9' ? '8' : (char)(c + 1) : c is 'X' or 'x' ? 'Y' : 'X') + raw[(i + 1)..];
        }
        return null;
    }

    // ------------------------------------------------------------------ making the change

    public IReadOnlyList<(string Name, byte[] Data)> Apply(IReadOnlyList<(string Name, byte[] Data)> files, Mutation change)
    {
        var e = change.Edit as Edit ?? throw new ArgumentException("Not a change of this program.");
        var list = files.ToList();
        void Replace(int at, byte[] data) => list[at] = (list[at].Name, data);
        if (!e.Compiled)
        {
            Replace(0, Encoding.Latin1.GetBytes(EditSource(Encoding.Latin1.GetString(list[0].Data), e))); // every byte stays what it was
            return list;
        }
        var lpz = list[0].Name.EndsWith(".lpz", StringComparison.OrdinalIgnoreCase) ? 0 : list.FindIndex(f => f.Name.EndsWith(".lpz", StringComparison.OrdinalIgnoreCase));
        int? type = null;
        if (e.Gate != null)
        {
            type = LogicSymbolCatalog.ByName(e.Gate)!.LpzTypes.Cast<int?>().FirstOrDefault();
            if (type == null)
            {
                // No compiled type is known for it: name one of our own in primitives.json, as a person would for a type OpenVP doesn't know.
                type = 9_000_001;
                var map = Path.ChangeExtension(list[lpz].Name, ".primitives.json");
                var at = list.FindIndex(f => f.Name.Equals(map, StringComparison.OrdinalIgnoreCase));
                Dictionary<string, string> names = new();
                if (at >= 0) try { names = JsonSerializer.Deserialize<Dictionary<string, string>>(list[at].Data) ?? names; } catch (JsonException) { }
                names[type.Value.ToString(CultureInfo.InvariantCulture)] = e.Gate;
                var json = JsonSerializer.SerializeToUtf8Bytes(names);
                if (at >= 0) Replace(at, json); else list.Add((map, json));
            }
        }
        using var ms = new MemoryStream();
        ms.Write(list[lpz].Data);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var s = zip.GetEntry(e.LogicFile!)!.Open();
            using var logic = new MemoryStream();
            s.CopyTo(logic);
            var data = logic.ToArray();
            EditRecord(data, e, type);
            s.SetLength(0);
            s.Write(data);
        }
        Replace(lpz, ms.ToArray());
        return list;
    }

    private static string EditSource(string text, Edit e)
    {
        var lines = text.Split('\n').ToList();
        // The symbol's block: the same rules as SmwFile.Parse.
        int start = -1, end = -1;
        for (int i = 0, from = -1, bracketed = 0; i <= lines.Count && start < 0; i++)
        {
            var line = i < lines.Count ? lines[i].Trim() : "]";
            if (line == "[") { from = i + 1; bracketed = 1; continue; }
            var next = line.StartsWith("ObjTp=", StringComparison.Ordinal) && from >= 0 && lines.Skip(from).Take(i - from).Any(l => l.Trim().StartsWith("ObjTp=", StringComparison.Ordinal));
            if (line == "]" || line.Length == 0 && bracketed == 0 || next)
            {
                if (from >= 0 && Get(from, i, "ObjTp") == "Sm" && Get(from, i, "H") == e.At.ToString(CultureInfo.InvariantCulture)) (start, end) = (from, i);
                (from, bracketed) = (next ? i : -1, 0);
                continue;
            }
            if (from < 0 && line.IndexOf('=') > 0) from = i;
        }
        if (start < 0) throw new ThrowawayException("The symbol isn't in the program file.");
        if (e.Gate != null) { Set("Nm", e.Gate); Set("SmC", "0"); } // the name says what it is; a code could be mapped to something else
        else if (e.Pin > 0) Set($"I{e.Pin}", "0");
        else Set($"P{e.Param + 1}", e.Value!);
        return string.Join('\n', lines);

        string? Get(int a, int b, string key)
        {
            for (var i = a; i < b; i++) if (lines[i].Trim() is var l && l.StartsWith(key + "=", StringComparison.Ordinal)) return l[(key.Length + 1)..];
            return null;
        }
        void Set(string key, string value)
        {
            var i = lines.FindLastIndex(end - 1, end - start, l => l.TrimStart().StartsWith(key + "=", StringComparison.Ordinal)); // the last one counts
            var cr = lines[start].EndsWith('\r') ? "\r" : "";
            if (i >= 0) lines[i] = $"{key}={value}{cr}";
            else { lines.Insert(end, $"{key}={value}{cr}"); end++; }
        }
    }

    private static void EditRecord(byte[] data, Edit e, int? type)
    {
        int At(int offset) => BitConverter.ToInt32(data, e.At + offset);
        int size = At(0), ins = At(8), outs = At(12);
        if (e.Gate != null)
        {
            BitConverter.TryWriteBytes(data.AsSpan(e.At + 4), type!.Value);
            // The compiler ties what isn't wired to the constant that doesn't matter to the symbol, and that is the other one now.
            if (e.OldHigh != e.NewHigh)
                for (var i = ins; i < size; i += 4)
                    if (At(i) == (e.OldHigh == true ? 1 : 0)) BitConverter.TryWriteBytes(data.AsSpan(e.At + i), e.NewHigh == true ? 1 : 0);
            return;
        }
        if (e.Pin > 0) { BitConverter.TryWriteBytes(data.AsSpan(e.At + ins + (e.Pin - 1) * 4), e.High ? 1 : 0); return; }
        for (int p = e.At + 16, n = 0; p + 4 <= e.At + outs;)
        {
            int len = BitConverter.ToUInt16(data, p), tag = BitConverter.ToUInt16(data, p + 2);
            if (len < 2) break;
            if ((tag == 2 && len == 6 || tag == 3) && n++ == e.Param)
            {
                if (tag == 2) BitConverter.TryWriteBytes(data.AsSpan(p + 4), int.Parse(e.Value!, CultureInfo.InvariantCulture));
                else Encoding.Unicode.GetBytes(e.Value![1..^1]).CopyTo(data, p + 4); // as long as before
                return;
            }
            p += 2 + len;
        }
        throw new ThrowawayException("The parameter isn't in the program file.");
    }
}
