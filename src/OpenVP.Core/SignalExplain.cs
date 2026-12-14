using System.Globalization;

namespace OpenVP.Core;

/// <summary>Optional: a runtime that knows the comments written on its symbols (SIMPL Windows), keyed by graph symbol id.</summary>
public interface ISymbolComments
{
    IReadOnlyDictionary<string, string> GetSymbolComments();
}

/// <summary>One input pin of a symbol, as <see cref="SignalExplain"/> reports it.</summary>
/// <param name="Reason">True when this input is (part of) the reason the symbol's output has its value now.</param>
public sealed record ExplainInput(int Pin, string Signal, string? Value, bool Reason, DateTimeOffset? LastChanged, ExplainNode? Explain);

/// <summary>A symbol that drives a signal, with its inputs now and a sentence saying why its output is what it is.</summary>
public sealed record ExplainDriver(string Symbol, string Name, string Path, bool Device, int Pin, string Verdict, IReadOnlyList<ExplainInput> Inputs, string? Comment);

/// <summary>A signal, its value now and the symbols that drive it. <c>Stop</c> says why the walk didn't go further back, if it didn't.</summary>
public sealed record ExplainNode(string Signal, string Kind, string? Value, IReadOnlyList<ExplainDriver> Drivers, string? Stop);

/// <summary>Where a signal is used: the symbols that drive it and the ones that read it.</summary>
public sealed record SignalUse(string Symbol, string Name, string Path, bool Device, int Pin, string? Comment);

/// <summary>
/// "Why does this signal have this value now?", answered from the program's wiring and the current values: the symbol that drives the
/// signal, its inputs with their values, and which of them are the reason (an AND is low because its input 2 is low), walked back to a
/// depth limit. It complements <see cref="WhyChain"/>, which answers from the history of changes (the trace).
/// </summary>
public static class SignalExplain
{
    /// <summary>Walk back from <paramref name="signal"/> through the wiring.</summary>
    /// <param name="value">The current value of a signal (bool, number or text), or null when it isn't known.</param>
    /// <param name="lastChanged">When a signal last changed, from the trace, or null.</param>
    /// <param name="comments">Symbol comments by symbol id (SIMPL Windows), or null.</param>
    public static ExplainNode Explain(ProgramGraph graph, string signal, Func<string, object?> value, int depth = 4, int maxNodes = 60,
        Func<string, DateTimeOffset?>? lastChanged = null, IReadOnlyDictionary<string, string>? comments = null)
    {
        lastChanged ??= _ => null;
        var drivers = new Dictionary<string, List<(GraphSymbol Sym, int Pin)>>(StringComparer.Ordinal);
        foreach (var s in graph.Symbols)
            for (var i = 0; i < s.Outputs.Count; i++)
                if (s.Outputs[i] is { Length: > 0 } o && o is not ("0" or "1"))
                {
                    if (!drivers.TryGetValue(o, out var l)) drivers[o] = l = new();
                    l.Add((s, i + 1));
                }
        var kinds = graph.Signals.GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Kind, StringComparer.Ordinal);
        var budget = Math.Clamp(maxNodes, 1, 2000);
        var onPath = new HashSet<string>(StringComparer.Ordinal);
        var expanded = new HashSet<string>(StringComparer.Ordinal);

        object? Val(string sig) => sig switch { "1" => true, "0" => false, _ => value(sig) };

        ExplainNode Node(string sig, int left)
        {
            budget--;
            var kind = kinds.GetValueOrDefault(sig) ?? KindName(Val(sig));
            var shown = Show(Val(sig));
            if (!drivers.TryGetValue(sig, out var ds) || ds.Count == 0)
                return new ExplainNode(sig, kind, shown, Array.Empty<ExplainDriver>(), "Nothing in the program drives it: it is an input, a constant or set from outside the logic.");
            if (!expanded.Add(sig)) return new ExplainNode(sig, kind, shown, Array.Empty<ExplainDriver>(), "Explained above.");
            onPath.Add(sig);
            var list = new List<ExplainDriver>();
            foreach (var (sym, pin) in ds.Take(4))
            {
                var comment = comments != null && comments.TryGetValue(sym.Id, out var c) ? c : null;
                if (sym.Device)
                {
                    var join = kind == "Digital" ? $", join d{pin}" : "";
                    list.Add(new ExplainDriver(sym.Id, sym.Name, sym.Path, true, pin, $"{sig} comes from the device {sym.Name} (output pin {pin}{join}): a panel press, a device or another program set it, not the logic.",
                        Array.Empty<ExplainInput>(), comment));
                    continue;
                }
                var pins = sym.Inputs.Select((s, i) => (Pin: i + 1, Sig: s)).Where(x => x.Sig.Length > 0).ToList();
                var (reasons, verdict) = Judge(sym, sig, Val(sig), pins.Select(p => (p.Pin, p.Sig, Val(p.Sig))).ToList(), lastChanged);
                var inputs = new List<ExplainInput>();
                // Go back through the inputs that are the reason; if none could be singled out, through all of them.
                var follow = reasons.Count > 0 ? reasons : pins.Select(p => p.Pin).ToHashSet();
                foreach (var p in pins)
                {
                    ExplainNode? sub = null;
                    if (left > 1 && budget > 0 && follow.Contains(p.Pin) && p.Sig is not ("0" or "1") && !onPath.Contains(p.Sig))
                        sub = Node(p.Sig, left - 1);
                    inputs.Add(new ExplainInput(p.Pin, p.Sig, Show(Val(p.Sig)), reasons.Contains(p.Pin), p.Sig is "0" or "1" ? null : lastChanged(p.Sig), sub));
                }
                list.Add(new ExplainDriver(sym.Id, sym.Name, sym.Path, false, pin, verdict, inputs, comment));
            }
            onPath.Remove(sig);
            string? stop = ds.Count > 4 ? $"{ds.Count} symbols drive it; the first 4 are shown." : null;
            if (left <= 1) stop = "Depth limit reached: call again on an input to go further back.";
            else if (budget <= 0) stop = "Size limit reached: call again on an input to go further back.";
            return new ExplainNode(sig, kind, shown, list, stop);
        }

        return Node(signal, Math.Clamp(depth, 1, 20));
    }

    /// <summary>
    /// Which inputs explain a symbol's output, for the gates whose truth table is common knowledge (AND, OR, NAND, NOR, NOT, buffer);
    /// for anything else, the input that changed last if the trace says so.
    /// </summary>
    private static (HashSet<int> Reasons, string Verdict) Judge(GraphSymbol sym, string output, object? outValue, List<(int Pin, string Sig, object? Value)> ins,
        Func<string, DateTimeOffset?> lastChanged)
    {
        var name = sym.Name.Trim().ToUpperInvariant();
        var label = $"{sym.Name} {sym.Path}";
        var outHigh = Truthy(outValue);
        var digitalIns = ins.Where(i => i.Value is bool).ToList();
        string Pins(IEnumerable<(int Pin, string Sig, object? Value)> xs) => string.Join(", ", xs.Select(x => $"input {x.Pin} ({x.Sig}) is {Show(x.Value)}"));
        HashSet<int> Set(IEnumerable<(int Pin, string Sig, object? Value)> xs) => xs.Select(x => x.Pin).ToHashSet();

        if (outValue is bool && digitalIns.Count > 0 && digitalIns.Count == ins.Count)
        {
            var low = digitalIns.Where(i => !Truthy(i.Value)).ToList();
            var high = digitalIns.Where(i => Truthy(i.Value)).ToList();
            switch (name)
            {
                case "AND":
                    if (!outHigh && low.Count > 0) return (Set(low), $"{output} is 0 because {label} needs every input high and {Pins(low)}.");
                    if (outHigh && low.Count == 0) return (Set(high), $"{output} is 1 because every input of {label} is high.");
                    break;
                case "OR":
                    if (outHigh && high.Count > 0) return (Set(high), $"{output} is 1 because {label} is high when any input is, and {Pins(high)}.");
                    if (!outHigh && high.Count == 0) return (Set(low), $"{output} is 0 because every input of {label} is low.");
                    break;
                case "NAND":
                    if (outHigh && low.Count > 0) return (Set(low), $"{output} is 1 because {label} is low only when every input is high, and {Pins(low)}.");
                    if (!outHigh && low.Count == 0) return (Set(high), $"{output} is 0 because every input of {label} is high.");
                    break;
                case "NOR":
                    if (!outHigh && high.Count > 0) return (Set(high), $"{output} is 0 because {label} is low when any input is high, and {Pins(high)}.");
                    if (outHigh && high.Count == 0) return (Set(low), $"{output} is 1 because every input of {label} is low.");
                    break;
                case "NOT" or "INVERTER":
                    if (ins.Count == 1 && Truthy(ins[0].Value) != outHigh) return (Set(ins), $"{output} is {Show(outValue)} because {label} inverts {Pins(ins)}.");
                    break;
                case "BUFFER":
                    break;
                default:
                    goto Generic;
            }
            if (name is "AND" or "OR" or "NAND" or "NOR" or "NOT" or "INVERTER")
                return (new HashSet<int>(), $"{output} is {Show(outValue)}, which doesn't match what {label} would give for its inputs now ({Pins(ins)}). It may not have been solved yet, act after a delay, or be driven by another symbol too.");
        }

        Generic:
        var latest = ins.Where(i => i.Sig is not ("0" or "1")).Select(i => (i, t: lastChanged(i.Sig))).Where(x => x.t != null).OrderByDescending(x => x.t).FirstOrDefault();
        if (latest.t != null)
            return (new HashSet<int> { latest.i.Pin }, $"{output} is {Show(outValue)}, set by {label}; its input {latest.i.Pin} ({latest.i.Sig}) changed last, at {latest.t.Value.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}, to {Show(latest.i.Value)}.");
        return (new HashSet<int>(), ins.Count == 0
            ? $"{output} is {Show(outValue)}, set by {label}, which has no wired inputs (it acts on its own: start-up, a timer or its parameters)."
            : $"{output} is {Show(outValue)}, set by {label}. OpenVP doesn't know this symbol's rules well enough to single out an input, so all of them are listed; the trace (trace_signals) shows which changed last.");
    }

    /// <summary>The symbols that drive and read each signal.</summary>
    public static (Dictionary<string, List<SignalUse>> Drivers, Dictionary<string, List<SignalUse>> Readers) Uses(ProgramGraph graph, IReadOnlyDictionary<string, string>? comments = null)
    {
        var drivers = new Dictionary<string, List<SignalUse>>(StringComparer.Ordinal);
        var readers = new Dictionary<string, List<SignalUse>>(StringComparer.Ordinal);
        foreach (var s in graph.Symbols)
        {
            var c = comments != null && comments.TryGetValue(s.Id, out var cc) ? cc : null;
            void Add(Dictionary<string, List<SignalUse>> d, IReadOnlyList<string> pins)
            {
                for (var i = 0; i < pins.Count; i++)
                {
                    var p = pins[i];
                    if (p.Length == 0 || p is "0" or "1") continue;
                    if (!d.TryGetValue(p, out var l)) d[p] = l = new();
                    l.Add(new SignalUse(s.Id, s.Name, s.Path, s.Device, i + 1, c));
                }
            }
            Add(drivers, s.Outputs);
            Add(readers, s.Inputs);
        }
        return (drivers, readers);
    }

    /// <summary>Every word of <paramref name="query"/> is in <paramref name="text"/> (case-insensitive; <c>*</c> matches anything).</summary>
    public static bool Matches(string text, string query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return true;
        foreach (var w in words)
        {
            if (!w.Contains('*')) { if (!text.Contains(w, StringComparison.OrdinalIgnoreCase)) return false; continue; }
            var pos = 0;
            foreach (var part in w.Split('*', StringSplitOptions.RemoveEmptyEntries))
            {
                var i = text.IndexOf(part, pos, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return false;
                pos = i + part.Length;
            }
        }
        return true;
    }

    private static bool Truthy(object? v) => v switch
    {
        bool b => b,
        string s => s.Length > 0,
        null => false,
        _ => Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0
    };

    private static string KindName(object? v) => v switch { bool => "Digital", string => "Serial", null => "Unknown", _ => "Analog" };

    /// <summary>1/0, a number, or quoted text; null for unknown.</summary>
    public static string? Show(object? v) => v switch
    {
        null => null,
        bool b => b ? "1" : "0",
        string s => "\"" + (s.Length > 200 ? s[..200] + "…" : s) + "\"",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)
    };
}
