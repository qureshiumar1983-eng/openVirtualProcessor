using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Testing;

/// <summary>
/// Turns a suite as written into the plain steps and tests that run: fills in <c>${name}</c>, unrolls <c>repeat</c> and <c>forEach</c> blocks and makes one
/// test of every row of a data table. It happens while the file is read, before anything looks at the steps, so permissions, the validator and a live suite's
/// limits all see what would really be sent. Only a captured value isn't known by then; <see cref="Captures"/> keeps those to values a step sends or
/// compares, never what it presses. The result is bounded: a small file can't become an endless run.
/// </summary>
internal sealed class SuiteExpander(bool enabled)
{
    public const int MaxSteps = 10_000, MaxTests = 1_000, MaxText = 8 * 1024 * 1024, MaxDepth = 5, MaxRepeat = 1_000, MaxVars = 200, MaxName = 120;

    private static readonly string[] BlockKeys = { "repeat", "forEach", "as", "steps", "name", "comment" };
    private static readonly Regex NamePattern = new(@"^[A-Za-z_][A-Za-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private int _steps, _text;

    /// <summary>What <c>${name}</c> can mean at one place in the suite.</summary>
    public sealed class Scope
    {
        public Dictionary<string, JsonElement> Vars { get; }
        /// <summary>Names a step before this place captures a value into while the test runs.</summary>
        public HashSet<string> Captured { get; }
        public Scope() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal)) { }
        private Scope(Dictionary<string, JsonElement> vars, HashSet<string> captured) { Vars = vars; Captured = captured; }
        /// <summary>The same with room for more names; what is captured further on is known in both when <paramref name="shareCaptured"/>.</summary>
        public Scope Inner(bool shareCaptured = false) => new(new(Vars, StringComparer.Ordinal), shareCaptured ? Captured : new(Captured, StringComparer.Ordinal));
    }

    public bool Enabled => enabled;

    /// <summary>Whether a suite uses anything of this. One that doesn't is left exactly as it is, a <c>${</c> in it included.</summary>
    public static bool Needed(JsonElement root)
    {
        static bool InSteps(JsonElement e, string key) => e.TryGetProperty(key, out var steps) && steps.ValueKind == JsonValueKind.Array
            && steps.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.Object && s.EnumerateObject().Any(p => p.Name is "repeat" or "forEach" or CaptureStep.KindName));
        if (root.TryGetProperty("vars", out _) || InSteps(root, "setup") || InSteps(root, "teardown")) return true;
        return root.TryGetProperty("tests", out var ts) && ts.ValueKind == JsonValueKind.Array
            && ts.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.Object && (t.TryGetProperty("vars", out _) || t.TryGetProperty("rows", out _) || InSteps(t, "steps") || InSteps(t, "teardown")));
    }

    public static bool IsName(string? s) => s != null && NamePattern.IsMatch(s);

    private static string CheckName(string name, string where) => IsName(name) ? name
        : throw new TestSuiteFormatException($"\"{Cut(name, 60)}\" in {where} can't be a name: use letters, digits, _ and -, starting with a letter, at most 40.");

    // ------------------------------------------------------------------ variables, rows and items

    /// <summary>Adds the variables of a "vars" block (or a row, or an item, with a prefix) to the scope. They can use the ones before them.</summary>
    public void AddVars(JsonElement e, string where, Scope scope, string prefix = "")
    {
        if (e.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException($"{Capital(where)} must be an object of names and values: {{ \"source\": \"HDMI 1\", \"input\": 1 }}.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in e.EnumerateObject())
        {
            var name = prefix + CheckName(p.Name, where);
            if (!seen.Add(name)) throw new TestSuiteFormatException($"{Capital(where)} has \"{p.Name}\" twice.");
            if (scope.Captured.Contains(name)) throw new TestSuiteFormatException($"\"{name}\" in {where} is already the name of a captured value.");
            if (scope.Vars.Count >= MaxVars && !scope.Vars.ContainsKey(name)) throw new TestSuiteFormatException($"{Capital(where)}: at most {MaxVars} variables can be in use at once.");
            scope.Vars[name] = Value(p.Value, $"\"{p.Name}\" in {where}", scope);
        }
    }

    private JsonElement Value(JsonElement v, string where, Scope scope) => v.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => v.Clone(),
        JsonValueKind.String => Known(v.GetString()!, where, scope),
        _ => throw new TestSuiteFormatException($"{Capital(where)} must be text, a number or true/false.")
    };

    /// <summary>The rows of a data table: each its own scope, and what to call it.</summary>
    public List<(Scope Scope, string Label)> Rows(JsonElement e, string where, Scope scope)
    {
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() == 0) throw new TestSuiteFormatException($"The \"rows\" of {where} must be an array of objects: [ {{ \"source\": \"HDMI 1\", \"input\": 1 }} ].");
        if (e.GetArrayLength() > MaxTests) throw TooMany($"{MaxTests} tests");
        var list = new List<(Scope, string)>();
        List<string>? columns = null;
        foreach (var row in e.EnumerateArray())
        {
            var at = $"row {list.Count + 1} of {where}";
            var s = scope.Inner();
            AddVars(row, at, s);
            var names = row.EnumerateObject().Select(p => p.Name).ToList();
            if (names.Count == 0) throw new TestSuiteFormatException($"{Capital(at)} is empty.");
            columns ??= names;
            if (names.Count != columns.Count || names.Except(columns).Any())
                throw new TestSuiteFormatException($"{Capital(at)} has the columns {string.Join(", ", names)}, but the first row has {string.Join(", ", columns)}. Give every row the same ones.");
            list.Add((s, string.Join(", ", names.Select(n => $"{n}={Cut(Clean(Text(s.Vars[n])), 40)}"))));
        }
        return list;
    }

    /// <summary>The name of a row's test: with its own <c>${column}</c> filled in, else followed by the row's values.</summary>
    public string RowName(string name, string label, string where, Scope scope)
    {
        var full = Clean(Text(Known(name, $"the name of {where}", scope)));
        return Cut(full == name ? $"{name} [{label}]" : full, MaxName);
    }

    // ------------------------------------------------------------------ steps

    public IReadOnlyList<TestStep> Steps(JsonElement e, string where, Scope scope)
    {
        var res = new List<TestStep>();
        AddSteps(e, where, scope, "", 0, 0, res);
        return res;
    }

    private void AddSteps(JsonElement e, string where, Scope scope, string path, int fileStep, int depth, List<TestStep> into)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new TestSuiteFormatException($"The steps of {where} must be an array.");
        var i = 0;
        foreach (var s in e.EnumerateArray())
        {
            i++;
            if (s.ValueKind != JsonValueKind.Object || !s.EnumerateObject().Any())
                throw new TestSuiteFormatException($"Step {i} of {where} must be an object such as {{ \"press\": \"Power On\" }}.");
            if (!enabled) { into.Add(new TestStep(s.Clone()) { FileStep = i }); continue; }
            var top = depth == 0 ? i : fileStep;
            var here = path + $"step {i}";
            var at = $"step {i} of {where}";
            if (s.EnumerateObject().Any(p => p.Name is "repeat" or "forEach")) { AddBlock(s, at, scope, here, top, depth, into); continue; }
            Count();
            into.Add(Fill(s, at, scope, top, path.Length > 0 || into.Count + 1 != i ? here : null));
        }
    }

    private void AddBlock(JsonElement s, string at, Scope scope, string here, int fileStep, int depth, List<TestStep> into)
    {
        if (depth >= MaxDepth) throw new TestSuiteFormatException($"{Capital(at)}: blocks can be at most {MaxDepth} deep.");
        foreach (var p in s.EnumerateObject())
            if (!BlockKeys.Contains(p.Name)) throw new TestSuiteFormatException($"Unknown property \"{p.Name}\" in the block at {at}. Allowed: {string.Join(", ", BlockKeys)}.");
        var each = s.TryGetProperty("forEach", out var items);
        if (each && s.TryGetProperty("repeat", out _)) throw new TestSuiteFormatException($"{Capital(at)} has both \"repeat\" and \"forEach\"; put one block in the other.");
        if (!s.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0)
            throw new TestSuiteFormatException($"{Capital(at)}: a \"{(each ? "forEach" : "repeat")}\" block needs \"steps\", an array with at least one step.");
        string? name = null;
        if (s.TryGetProperty("as", out var a)) name = CheckName(a.ValueKind == JsonValueKind.String ? a.GetString()! : throw new TestSuiteFormatException($"\"as\" in {at} must be text."), at);
        else if (each) throw new TestSuiteFormatException($"{Capital(at)}: \"forEach\" needs \"as\", the name its steps use for the item: \"as\": \"source\" is used as ${{source}}.");
        if (name != null && (scope.Captured.Contains(name) || scope.Vars.Keys.Any(k => k == name || k.StartsWith(name + ".", StringComparison.Ordinal))))
            throw new TestSuiteFormatException($"\"{name}\" in {at} is already used outside the block. Give the block's \"as\" another name.");

        if (!each)
        {
            var count = s.GetProperty("repeat");
            if (count.ValueKind == JsonValueKind.String) count = Known(count.GetString()!, $"\"repeat\" in {at}", scope);
            if (!(count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n)) && !(count.ValueKind == JsonValueKind.String && int.TryParse(count.GetString(), out n)) || n is < 1 or > MaxRepeat)
                throw new TestSuiteFormatException($"\"repeat\" in {at} must be a whole number from 1 to {MaxRepeat}.");
            for (var r = 1; r <= n; r++)
            {
                var inner = scope.Inner(shareCaptured: true);
                if (name != null) inner.Vars[name] = JsonSerializer.SerializeToElement(r);
                Count();
                AddSteps(steps, at, inner, $"{here}, repeat {r}, ", fileStep, depth + 1, into);
            }
            return;
        }
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > MaxRepeat) throw new TestSuiteFormatException($"\"forEach\" in {at} must be an array of 1 to {MaxRepeat} values (or objects of values).");
        var i = 0;
        foreach (var item in items.EnumerateArray())
        {
            i++;
            var inner = scope.Inner(shareCaptured: true);
            string label;
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (!item.EnumerateObject().Any()) throw new TestSuiteFormatException($"Item {i} of \"forEach\" in {at} is empty.");
                AddVars(item, $"item {i} of \"forEach\" in {at}", inner, name + ".");
                label = Text(inner.Vars[name + "." + item.EnumerateObject().First().Name]);
            }
            else label = Text(inner.Vars[name!] = Value(item, $"item {i} of \"forEach\" in {at}", scope));
            Count();
            AddSteps(steps, at, inner, $"{here}, {name} = {Cut(Clean(label), 40)}, ", fileStep, depth + 1, into);
        }
    }

    private void Count() { if (++_steps > MaxSteps) throw TooMany($"{MaxSteps:N0} steps"); }

    private void Spend(int chars) { if ((_text += chars) > MaxText) throw TooMany("8 MB of text"); }

    public static TestSuiteFormatException TooMany(string what) =>
        new($"With its blocks, rows and variables filled in, the suite is more than {what}. Repeat less, or split it.");

    // ------------------------------------------------------------------ one step

    private TestStep Fill(JsonElement step, string at, Scope scope, int fileStep, string? place)
    {
        Dictionary<string, IReadOnlyList<Captures.Part>>? captured = null;
        var json = step;
        if (step.GetRawText().Contains("${", StringComparison.Ordinal))
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                foreach (var p in step.EnumerateObject())
                {
                    w.WritePropertyName(p.Name);
                    if (p.Name == "comment") { p.Value.WriteTo(w); continue; }
                    if (p.Value.ValueKind == JsonValueKind.String && Parts(p.Value.GetString()!, $"\"{p.Name}\" in {at}", scope, true) is var parts && parts.Any(x => x.Name != null))
                    {
                        Captures.CheckAllowed(step, p.Name, parts, at);
                        (captured ??= new(StringComparer.Ordinal))[p.Name] = parts;
                        Captures.Placeholder(p.Name).WriteTo(w); // for the checks; the step can't run before Resolve put the value in
                    }
                    else Write(w, p.Value, $"\"{p.Name}\" in {at}", scope);
                }
                w.WriteEndObject();
            }
            using var doc = JsonDocument.Parse(buffer.WrittenMemory);
            json = doc.RootElement.Clone();
        }
        else json = step.Clone();
        if (json.TryGetProperty(CaptureStep.KindName, out _) && json.TryGetProperty("as", out var a) && a.ValueKind == JsonValueKind.String)
        {
            var name = CheckName(a.GetString()!, at);
            if (scope.Vars.ContainsKey(name)) throw new TestSuiteFormatException($"{Capital(at)} captures into \"{name}\", which is already a variable. Give one of them another name.");
            scope.Captured.Add(name);
        }
        return new TestStep(json) { Captured = captured, FileStep = fileStep, Place = place };
    }

    private void Write(Utf8JsonWriter w, JsonElement v, string where, Scope scope)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String: Known(v.GetString()!, where, scope).WriteTo(w); break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var x in v.EnumerateArray()) Write(w, x, where, scope);
                w.WriteEndArray();
                break;
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in v.EnumerateObject()) { w.WritePropertyName(p.Name); Write(w, p.Value, where, scope); }
                w.WriteEndObject();
                break;
            default: v.WriteTo(w); break;
        }
    }

    /// <summary>The text with its variables filled in; a text that is one variable and nothing else keeps the variable's type.</summary>
    private JsonElement Known(string text, string where, Scope scope) => Captures.Join(Parts(text, where, scope, false));

    /// <summary>Splits a text at its <c>${name}</c>s. Values go in as they are: what is in them isn't looked at again.</summary>
    private List<Captures.Part> Parts(string text, string where, Scope scope, bool mayCapture)
    {
        var parts = new List<Captures.Part>();
        var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { parts.Add(new(JsonSerializer.SerializeToElement(plain.ToString()), null)); plain.Clear(); } }
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '$' || i + 1 >= text.Length) { plain.Append(text[i]); continue; }
            if (text[i + 1] == '$' && i + 2 < text.Length && text[i + 2] == '{') { plain.Append("${"); i += 2; continue; }
            if (text[i + 1] != '{') { plain.Append('$'); continue; }
            var end = text.IndexOf('}', i);
            if (end < 0) throw new TestSuiteFormatException($"{Capital(where)} has a \"${{\" without a \"}}\". Write $${{ for the characters themselves.");
            var name = text[(i + 2)..end].Trim();
            i = end;
            if (scope.Vars.TryGetValue(name, out var v)) { Flush(); Spend(v.GetRawText().Length); parts.Add(new(v, null)); }
            else if (!scope.Captured.Contains(name))
            {
                var known = scope.Vars.Keys.Concat(scope.Captured).Order(StringComparer.Ordinal).Take(20).ToList();
                throw new TestSuiteFormatException($"{Capital(where)} uses ${{{Cut(name, 60)}}}, which nothing before it sets.{(known.Count > 0 ? $" There is: {string.Join(", ", known)}." : "")} Write $${{ for the characters themselves.");
            }
            else if (!mayCapture) throw new TestSuiteFormatException($"{Capital(where)} uses the captured value ${{{name}}}, which is only known while the test runs. {Captures.Where}");
            else { Flush(); parts.Add(new(null, name)); }
        }
        Flush();
        if (parts.Count == 0) parts.Add(new(JsonSerializer.SerializeToElement(""), null));
        Spend(text.Length);
        return parts;
    }

    internal static string Text(JsonElement v) => TestStepArgs.ValueText(v) ?? "";
    private static string Clean(string s) => string.Concat(s.Select(c => char.IsControl(c) ? ' ' : c));
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1)] + "…";
    private static string Capital(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
}

/// <summary>
/// Values a running test captured (<see cref="CaptureStep"/>). They come from the program, so they are data: they can be sent as a value or compared with one,
/// and nothing else. A step that uses one is checked once with a harmless value in its place, and again, with the real one, just before it runs.
/// </summary>
internal static class Captures
{
    /// <summary>A piece of a text: a literal, or the name of a captured value.</summary>
    public sealed record Part(JsonElement? Literal, string? Name);

    public const string Where = "A captured value can be used in \"value\" of set, setPanel and expect, in what expectPanel looks for, and in \"text\" of expectPortTx and expectPortRx.";

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["set"] = ["value"], ["setPanel"] = ["value"], ["expect"] = ["value"], ["expectPanel"] = ["on", "level", "text", "textContains"],
        ["expectPortTx"] = ["text"], ["expectPortRx"] = ["text"]
    };

    public static void CheckAllowed(JsonElement step, string property, IReadOnlyList<Part> parts, string at)
    {
        var kinds = step.EnumerateObject().Select(p => p.Name).Where(Allowed.ContainsKey).ToList();
        var name = parts.First(p => p.Name != null).Name;
        if (kinds.Count != 1 || !Allowed[kinds[0]].Contains(property))
            throw new TestSuiteFormatException($"\"{property}\" in {at} uses the captured value ${{{name}}}. {Where}");
        if (step.TryGetProperty("regex", out var r) && r.ValueKind != JsonValueKind.False)
            throw new TestSuiteFormatException($"\"{property}\" in {at} uses the captured value ${{{name}}} in a regular expression. Leave out \"regex\".");
    }

    /// <summary>What stands in for the value while the step is only checked: valid for every kind of signal, and under any limit.</summary>
    public static JsonElement Placeholder(string property) => property == "on" ? SigTrue : Zero;
    private static readonly JsonElement SigTrue = JsonSerializer.SerializeToElement(true), Zero = JsonSerializer.SerializeToElement("0");

    public static JsonElement Join(IReadOnlyList<Part> parts) =>
        parts.Count == 1 ? parts[0].Literal!.Value : JsonSerializer.SerializeToElement(string.Concat(parts.Select(p => SuiteExpander.Text(p.Literal!.Value))));

    public static string Show(IReadOnlyList<Part> parts) => string.Concat(parts.Select(p => p.Name != null ? $"${{{p.Name}}}" : SuiteExpander.Text(p.Literal!.Value)));

    /// <summary>The step's JSON with the captured values in it.</summary>
    public static JsonElement Fill(JsonElement step, IReadOnlyDictionary<string, IReadOnlyList<Part>> captured, Func<string, JsonElement> value)
    {
        // A port's text is read with escapes (\r); a backslash in what the program said is only a backslash.
        var port = step.TryGetProperty("expectPortTx", out _) || step.TryGetProperty("expectPortRx", out _);
        JsonElement Of(string name)
        {
            var v = value(name);
            return port && v.ValueKind == JsonValueKind.String ? JsonSerializer.SerializeToElement(v.GetString()!.Replace("\\", "\\\\")) : v;
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var p in step.EnumerateObject())
            {
                w.WritePropertyName(p.Name);
                if (captured.TryGetValue(p.Name, out var parts)) Join(parts.Select(x => x.Name is { } n ? new Part(Of(n), null) : x).ToList()).WriteTo(w);
                else p.Value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }
}

/// <summary>The step that captures a signal's value into a variable. It only looks.</summary>
public static class CaptureStep
{
    public const string KindName = "capture";
    private const int MaxText = 4096;

    public static TestStepKind Kind { get; } = new()
    {
        Name = KindName, OnlyLooks = true, Options = new[] { "as" },
        Description = "Remember what a signal is now, for the rest of the test and its teardown: { \"capture\": \"Volume\", \"as\": \"before\" }, then { \"set\": \"Volume\", \"value\": \"${before}\" }. "
            + "A captured value can only be a value a step sends or compares, never a control's name.",
        Validate = c =>
        {
            c.CheckControl(c.Args.MainText("a signal name"));
            if (!SuiteExpander.IsName(c.Args.String("as"))) c.Problem("\"capture\" needs \"as\", the name to keep the value under: letters, digits, _ and -.");
        },
        Run = c =>
        {
            var ctl = c.Resolve(c.Args.MainText("a signal name"));
            var name = c.Args.String("as");
            if (!SuiteExpander.IsName(name)) throw new TestSuiteFormatException("\"capture\" needs \"as\", the name to keep the value under.");
            var v = PanelControls.ValueOf(c.Slot, ctl.Feedback);
            if (v == null) c.Fail($"There's no signal {ctl.Feedback} to capture.");
            if (v is string { Length: > MaxText }) c.Fail($"{ctl.Feedback} is longer than {MaxText} characters, too long to capture.");
            c.Variables[name!] = JsonSerializer.SerializeToElement(v, v!.GetType());
            var shown = BuiltInSteps.Show(v);
            c.Notes.Add($"captured {name} = {(shown.Length > 80 ? shown[..79] + "…" : shown)}");
            return Task.CompletedTask;
        }
    };
}
