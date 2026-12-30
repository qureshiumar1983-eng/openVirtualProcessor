using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Scripting;

/// <summary>
/// A script variable's value: true or false, a number, or text. <see cref="FromRoom"/> marks text that came from the program or a device. Such text is data:
/// it can be sent as a value, compared and logged, but never chooses what a step does or which control it uses.
/// </summary>
public readonly record struct ScriptValue
{
    public const int MaxText = 4096;

    private readonly object? _raw;
    private ScriptValue(object raw, bool fromRoom) { _raw = raw; FromRoom = fromRoom; }

    /// <summary>A <see cref="bool"/>, a <see cref="double"/> or a <see cref="string"/>.</summary>
    public object Raw => _raw ?? "";
    public bool FromRoom { get; }

    /// <param name="fromRoom">The value comes from the program, a device or an event, not from the script or the person who runs it. Only matters for text.</param>
    public static ScriptValue Of(object? v, bool fromRoom = false) => v switch
    {
        bool b => new ScriptValue(b, false),
        string s => new ScriptValue(s.Length <= MaxText ? s : throw new ArgumentException($"A text in a script can have at most {MaxText} characters."), fromRoom),
        null => new ScriptValue("", false),
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => new ScriptValue(Convert.ToDouble(v, CultureInfo.InvariantCulture), false),
        _ => throw new ArgumentException("A script variable is true or false, a number or text.")
    };

    public static ScriptValue Of(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => Of(true), JsonValueKind.False => Of(false), JsonValueKind.Number => Of(v.GetDouble()), JsonValueKind.String => Of(v.GetString()),
        _ => throw new ArgumentException("A script variable is true or false, a number or text.")
    };

    public string Text => Raw switch { bool b => b ? "true" : "false", double d => d.ToString(CultureInfo.InvariantCulture), var s => (string)s };

    internal double Number(string name) => Raw switch
    {
        bool b => b ? 1 : 0, double d => d,
        var s => SignalExpression.TryNumber(((string)s).Trim(), out var n) ? n : throw new FormatException($"${{{name}}} isn't a number.")
    };

    internal void WriteTo(Utf8JsonWriter w)
    {
        if (Raw is bool b) w.WriteBooleanValue(b);
        else if (Raw is double d) w.WriteNumberValue(d);
        else w.WriteStringValue((string)Raw);
    }

    public override string ToString() => Text;
}

/// <summary>Text with <c>${name}</c> in it, the same spelling as in test suites; <c>$${</c> stands for the characters themselves.</summary>
internal sealed partial class ScriptTemplate
{
    private readonly List<(string Text, bool Var)> _parts = new();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
    public static bool IsName(string? s) => s != null && NamePattern().IsMatch(s);

    public IEnumerable<string> Names => _parts.Where(p => p.Var).Select(p => p.Text);
    public bool Plain => !_parts.Any(p => p.Var);
    /// <summary>The variable, when the text is one variable and nothing else.</summary>
    public string? Single => _parts is [{ Var: true } p] ? p.Text : null;

    /// <summary>Throws <see cref="FormatException"/>.</summary>
    public static ScriptTemplate Parse(string text)
    {
        var t = new ScriptTemplate();
        var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { t._parts.Add((plain.ToString(), false)); plain.Clear(); } }
        for (var i = 0; i < text.Length; i++)
        {
            var rest = text.AsSpan(i);
            if (rest.StartsWith("$${")) { plain.Append("${"); i += 2; continue; }
            if (!rest.StartsWith("${")) { plain.Append(text[i]); continue; }
            var end = text.IndexOf('}', i);
            if (end < 0) throw new FormatException("There is a \"${\" without a \"}\". Write $${ for the characters themselves.");
            var name = text[(i + 2)..end].Trim();
            if (!IsName(name)) throw new FormatException($"\"{(name.Length > 40 ? name[..40] + "…" : name)}\" isn't a variable's name: use letters, digits and _, starting with a letter. Write $${{ for the characters themselves.");
            Flush();
            t._parts.Add((name, true));
            i = end;
        }
        Flush();
        return t;
    }

    /// <summary>Fills it in. One variable and nothing else keeps its type. What is in a variable isn't looked at again.</summary>
    public ScriptValue Fill(Func<string, ScriptValue> value)
    {
        if (Single is { } one) return value(one);
        var sb = new StringBuilder();
        var fromRoom = false;
        foreach (var (text, isVar) in _parts)
        {
            if (!isVar) { sb.Append(text); continue; }
            var v = value(text);
            fromRoom |= v.FromRoom;
            sb.Append(v.Text);
            if (sb.Length > ScriptValue.MaxText) break;
        }
        return ScriptValue.Of(sb.ToString(), fromRoom);
    }
}

/// <summary>The arithmetic of <c>let … calc</c>: numbers, <c>${names}</c>, + - * / %, brackets, and round, min and max. Read by hand; nothing is compiled.</summary>
internal static class ScriptCalc
{
    public const int MaxLength = 300;

    /// <summary>Throws <see cref="FormatException"/> with a plain message.</summary>
    public static double Evaluate(string text, Func<string, double> variable)
    {
        if (text.Length > MaxLength) throw new FormatException($"The sum is longer than {MaxLength} characters.");
        var p = new Reader(text, variable);
        var v = p.Sum(0);
        p.End();
        return double.IsFinite(v) ? v : throw new FormatException("The sum has no answer (a division by zero, or too large).");
    }

    private sealed class Reader(string s, Func<string, double> variable)
    {
        private int _i;

        private char Next { get { while (_i < s.Length && char.IsWhiteSpace(s[_i])) _i++; return _i < s.Length ? s[_i] : '\0'; } }
        private bool Take(char c) { if (Next != c) return false; _i++; return true; }
        private void Need(char c) { if (!Take(c)) throw new FormatException($"Expected {c} at character {_i + 1} of the sum."); }
        public void End() { if (Next != '\0') throw new FormatException($"Didn't expect '{s[_i]}' at character {_i + 1} of the sum."); }

        public double Sum(int depth)
        {
            if (depth > 20) throw new FormatException("The sum is nested too deeply.");
            var v = Product(depth);
            while (true) { if (Take('+')) v += Product(depth); else if (Take('-')) v -= Product(depth); else return v; }
        }

        private double Product(int depth)
        {
            var v = Value(depth);
            while (true) { if (Take('*')) v *= Value(depth); else if (Take('/')) v /= Value(depth); else if (Take('%')) v %= Value(depth); else return v; }
        }

        private double Value(int depth)
        {
            var minus = false;
            while (Take('-')) minus = !minus;
            var v = Atom(depth);
            return minus ? -v : v;
        }

        private double Atom(int depth)
        {
            if (Take('(')) { var v = Sum(depth + 1); Need(')'); return v; }
            var c = Next;
            var start = _i;
            if (c == '$')
            {
                var end = s.IndexOf('}', _i);
                if (end < 0 || !s.AsSpan(_i).StartsWith("${")) throw new FormatException("Write a variable as ${name}.");
                var name = s[(_i + 2)..end].Trim();
                if (!ScriptTemplate.IsName(name)) throw new FormatException("Write a variable as ${name}.");
                _i = end + 1;
                return variable(name);
            }
            if (char.IsAsciiDigit(c) || c == '.')
            {
                while (_i < s.Length && (char.IsAsciiDigit(s[_i]) || s[_i] == '.')) _i++;
                return double.TryParse(s.AsSpan(start, _i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException($"\"{s[start.._i]}\" isn't a number.");
            }
            while (_i < s.Length && char.IsAsciiLetter(s[_i])) _i++;
            var f = s[start.._i];
            if (f is not ("round" or "min" or "max")) throw new FormatException(f.Length == 0 ? (c == '\0' ? "The sum ends too early." : $"Didn't expect '{c}' at character {_i + 1} of the sum.") : $"\"{f}\" isn't known in a sum. Write a variable as ${{name}}; round, min and max are the only functions.");
            Need('(');
            var a = Sum(depth + 1);
            if (f == "round") a = Math.Round(a, MidpointRounding.AwayFromZero);
            else { Need(','); var b = Sum(depth + 1); a = f == "min" ? Math.Min(a, b) : Math.Max(a, b); }
            Need(')');
            return a;
        }
    }
}
