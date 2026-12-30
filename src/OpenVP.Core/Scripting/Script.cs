using System.Text;
using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Scripting;

/// <summary>One thing wrong with a script: where ("step 3, do step 1") and what.</summary>
public sealed record ScriptProblem(string Where, string Message)
{
    public override string ToString() => $"{Where}: {Message}";
}

/// <summary>A script that can't be read. <see cref="Problems"/> lists every problem that was found.</summary>
public sealed class ScriptFormatException(IReadOnlyList<ScriptProblem> problems)
    : Exception(string.Join("\n", problems.Take(20)) + (problems.Count > 20 ? $"\n… and {problems.Count - 20} more" : ""))
{
    public IReadOnlyList<ScriptProblem> Problems { get; } = problems;
}

// What a script is made of, once read. Every node knows where it is in the file.
internal abstract record ScriptNode(string Where);
internal sealed record StepNode(string Where, TestStepKind Kind, JsonElement Json, bool Filled) : ScriptNode(Where);
internal sealed record LetNode(string Where, string Name, ScriptOperand? Value, string? Calc, ScriptTemplate? Signal) : ScriptNode(Where);
internal sealed record IfNode(string Where, ScriptCondition If, IReadOnlyList<ScriptNode> Then, IReadOnlyList<ScriptNode> Else) : ScriptNode(Where);
internal sealed record WhileNode(string Where, ScriptCondition While, IReadOnlyList<ScriptNode> Do) : ScriptNode(Where);
internal sealed record CountNode(string Where, string Name, ScriptOperand From, ScriptOperand To, ScriptOperand By, IReadOnlyList<ScriptNode> Do) : ScriptNode(Where);
internal sealed record EachNode(string Where, string Name, IReadOnlyList<ScriptOperand> In, IReadOnlyList<ScriptNode> Do) : ScriptNode(Where);
internal sealed record WaitForNode(string Where, ScriptCondition For, int TimeoutMs, IReadOnlyList<ScriptNode>? Else) : ScriptNode(Where);
internal sealed record CallNode(string Where, string Function, IReadOnlyList<(string Name, ScriptOperand Value)> With) : ScriptNode(Where);
/// <summary>log, stop and fail: they differ only in what happens after the text is written.</summary>
internal sealed record SayNode(string Where, string Kind, ScriptTemplate Text) : ScriptNode(Where);

/// <summary>A value written in a script: a constant, or a text with variables in it.</summary>
internal sealed record ScriptOperand(ScriptValue Constant, ScriptTemplate? Template)
{
    public ScriptValue Get(Func<string, ScriptValue> value) => Template?.Fill(value) ?? Constant;
}

/// <summary>A condition. Its <c>${names}</c> are looked up like signals, never pasted into the text, so what a variable holds can't change what is asked.</summary>
internal sealed record ScriptCondition(SignalExpression Expression, IReadOnlyDictionary<string, ScriptTemplate> Names);

/// <summary>
/// A small program for one slot, written as JSON: the steps of test suites plus variables, branches, loops and functions (docs/scripts.md). Reading it checks all of
/// it; running it (<see cref="ScriptRunner"/>) can do nothing but what those steps do. It has no way to files, the network or code. Immutable.
/// </summary>
public sealed class Script
{
    public const int MaxBytes = 64 * 1024, MaxWritten = 500, MaxNesting = 10, MaxFunctions = 30, MaxVars = 100, MaxListItems = 500;
    public const int DefaultSteps = 2000, MostSteps = 10_000, DefaultSeconds = 300, MostSeconds = 3600, TeardownSteps = 500;

    public string Name { get; private init; } = "";
    public string? Description { get; private init; }
    /// <summary>The variables a run can be given other values for, with the values they have otherwise.</summary>
    public IReadOnlyDictionary<string, ScriptValue> Vars { get; private init; } = new Dictionary<string, ScriptValue>();
    /// <summary>The same "live" block as a test suite's: only start in an idle room, stop when someone touches a panel, limits, neverPress.</summary>
    public LiveSettings? Live { get; private init; }
    public int TimeoutSeconds { get; private init; } = DefaultSeconds;
    public int MaxSteps { get; private init; } = DefaultSteps;
    /// <summary>The text it was read from.</summary>
    public string Source { get; private init; } = "";
    /// <summary>Everything someone must be allowed to do to save or run it: setting signals, and what any of its steps asks for, whether it would be reached or not.</summary>
    public IReadOnlyList<Perm> Needs { get; private init; } = [Perm.Signal];
    /// <summary>True when it can change something in the room, not only look.</summary>
    public bool Acts { get; private init; }

    internal IReadOnlyList<ScriptNode> Steps { get; private init; } = [];
    internal IReadOnlyList<ScriptNode> Teardown { get; private init; } = [];
    internal IReadOnlyDictionary<string, IReadOnlyList<ScriptNode>> Functions { get; private init; } = new Dictionary<string, IReadOnlyList<ScriptNode>>();
    internal TestStepRegistry Registry { get; private init; } = TestStepRegistry.Default;
    private IReadOnlyList<StepNode> _plain = [];

    /// <summary>The words of the language. Everything else is a test step.</summary>
    public static readonly IReadOnlyList<string> Words = ["let", "if", "while", "for", "waitFor", "call", "log", "stop", "fail"];

    /// <summary>Reads and checks a script. Throws <see cref="ScriptFormatException"/> with every problem found.</summary>
    public static Script Parse(string? json, TestStepRegistry? registry = null) => new Reader(registry ?? TestStepRegistry.Default).Read(json ?? "");

    /// <summary>What doesn't fit the program loaded in a slot: names it doesn't have, values a live block wouldn't let through. Steps with variables are only checked when they run.</summary>
    public IReadOnlyList<ScriptProblem> Compare(ProgramSlot slot, SlotRecordings? recordings = null) => slot.Runtime == null ? [] : Check(_plain, Live, Registry, slot, recordings);

    private static List<ScriptProblem> Check(IReadOnlyList<StepNode> steps, LiveSettings? live, TestStepRegistry registry, ProgramSlot? slot, SlotRecordings? recordings)
    {
        // The suites' own validator, given the steps as one test.
        var list = steps.Select(s => new TestStep(s.Json)).ToList();
        if (list.Count == 0) list.Add(new TestStep(JsonSerializer.SerializeToElement(new { wait = 0 })));
        var suite = new TestSuite { Name = "script", Live = live, Tests = [new TestCase { Name = "script", Steps = list }] };
        return TestSuiteValidator.Validate(suite, slot, new TestRunOptions { Registry = registry, AllowFiles = false, Recordings = recordings }).Problems
            .Select(p => new ScriptProblem(p.Step is { } i && i <= steps.Count ? steps[i - 1].Where : p.Where, ScriptRun.Words(p.Message))).ToList();
    }

    // ------------------------------------------------------------------ reading

    private sealed class Reader(TestStepRegistry registry)
    {
        private static readonly string[] Keys = ["$schema", "name", "description", "vars", "live", "timeoutSeconds", "maxSteps", "functions", "steps", "teardown"];
        private readonly List<ScriptProblem> _problems = new();
        private readonly HashSet<string> _set = new(StringComparer.Ordinal);
        private readonly List<(string Where, string Name)> _used = new();
        private readonly List<(string Where, string Name)> _calls = new();
        private readonly List<StepNode> _steps = new();
        private int _written;

        private void Bad(string where, string message) => _problems.Add(new ScriptProblem(where, message));

        public Script Read(string json)
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new ScriptFormatException([new("script", $"It is too large ({MaxBytes / 1024} KB at most).")]);
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
            catch (JsonException e) { throw new ScriptFormatException([new("script", $"It isn't valid JSON: {e.Message}")]); }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new ScriptFormatException([new("script", "A script is a JSON object with \"name\" and \"steps\".")]);
                Known(root, "script", Keys);
                var name = (Text(root, "name", "script") ?? "").Trim();
                if (name.Length is 0 or > 80 || name.Any(char.IsControl)) Bad("script", "Give it a \"name\" of 1 to 80 characters.");
                var about = Text(root, "description", "script");
                if (about?.Length > 1000) Bad("script", "The description can have at most 1000 characters.");
                var vars = new Dictionary<string, ScriptValue>(StringComparer.Ordinal);
                if (Get(root, "vars", JsonValueKind.Object, "script", "an object of names and values") is { } vs)
                    foreach (var p in vs.EnumerateObject())
                    {
                        if (!Sets("vars", p.Name)) continue;
                        try { vars[p.Name] = ScriptValue.Of(p.Value); }
                        catch (ArgumentException e) { Bad("vars", $"\"{p.Name}\": {e.Message}"); }
                    }
                LiveSettings? live = null;
                if (root.TryGetProperty("live", out var lv))
                    try
                    {
                        live = LiveSettings.Parse(lv);
                        if (lv.TryGetProperty("retries", out _)) Bad("live", "A script isn't tried again, so \"retries\" does nothing here. Leave it out.");
                    }
                    catch (TestSuiteFormatException e) { Bad("live", e.Message); }
                var seconds = Whole(root, "timeoutSeconds", "script", DefaultSeconds, 1, MostSeconds);
                var most = Whole(root, "maxSteps", "script", DefaultSteps, 1, MostSteps);
                var functions = new Dictionary<string, IReadOnlyList<ScriptNode>>(StringComparer.Ordinal);
                if (Get(root, "functions", JsonValueKind.Object, "script", "an object of names and lists of steps") is { } fs)
                    foreach (var p in fs.EnumerateObject())
                    {
                        if (functions.Count >= MaxFunctions) { Bad("functions", $"A script can have at most {MaxFunctions} functions."); break; }
                        if (!ScriptTemplate.IsName(p.Name)) { Bad("functions", $"\"{Cut(p.Name)}\" can't be a function's name: use letters, digits and _."); continue; }
                        if (!functions.TryAdd(p.Name, Block(p.Value, $"function {p.Name}, ", 0))) Bad("functions", $"There are two functions called \"{p.Name}\".");
                    }
                IReadOnlyList<ScriptNode> steps = [];
                if (!root.TryGetProperty("steps", out var st)) Bad("script", "It has no \"steps\".");
                else if ((steps = Block(st, "", 0)).Count == 0 && _problems.Count == 0) Bad("script", "It has no steps.");
                var teardown = root.TryGetProperty("teardown", out var td) ? Block(td, "teardown ", 0) : [];

                foreach (var (where, n) in _used.Distinct()) if (!_set.Contains(n)) Bad(where, $"Nothing sets the variable ${{{n}}}. Give it a value in \"vars\", or with \"let\".");
                foreach (var (where, n) in _calls) if (!functions.ContainsKey(n)) Bad(where, $"There's no function \"{Cut(n)}\" in \"functions\".");
                if (_set.Count > MaxVars) Bad("script", $"A script can have at most {MaxVars} variables.");
                var plain = _steps.Where(s => !s.Filled).ToList();
                if (_problems.Count == 0) _problems.AddRange(Check(plain, live, registry, null, null));
                if (_problems.Count > 0) throw new ScriptFormatException(_problems);
                return new Script
                {
                    Name = name, Description = about, Vars = vars, Live = live, TimeoutSeconds = seconds, MaxSteps = most, Source = json, Functions = functions, Steps = steps, Teardown = teardown,
                    Registry = registry, _plain = plain, Needs = _steps.Select(s => s.Kind.Permission).OfType<Perm>().Prepend(Perm.Signal).Distinct().ToList(),
                    Acts = _steps.Any(s => s.Kind.Name is not ("wait" or "snapshotState") && !s.Kind.Name.StartsWith("expect", StringComparison.Ordinal))
                };
            }
        }

        private static string Cut(string s) => s.Length <= 60 ? s : s[..60] + "…";

        private void Known(JsonElement e, string where, IReadOnlyCollection<string> allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject())
                if (!allowed.Contains(p.Name)) Bad(where, $"Unknown property \"{Cut(p.Name)}\". Allowed: {string.Join(", ", allowed.Where(a => a != "$schema"))}.");
                else if (!seen.Add(p.Name)) Bad(where, $"\"{p.Name}\" is there twice.");
        }

        private JsonElement? Get(JsonElement e, string key, JsonValueKind kind, string where, string what)
        {
            if (!e.TryGetProperty(key, out var v)) return null;
            if (v.ValueKind == kind) return v;
            Bad(where, $"\"{key}\" must be {what}.");
            return null;
        }

        private string? Text(JsonElement e, string key, string where) => Get(e, key, JsonValueKind.String, where, "text")?.GetString();

        private int Whole(JsonElement e, string key, string where, int fallback, int min, int max)
        {
            if (!e.TryGetProperty(key, out var v)) return fallback;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= min && n <= max) return n;
            Bad(where, $"\"{key}\" must be a whole number from {min} to {max}.");
            return fallback;
        }

        private bool Sets(string where, string name)
        {
            if (!ScriptTemplate.IsName(name)) { Bad(where, $"\"{Cut(name)}\" can't be a variable's name: use letters, digits and _, starting with a letter."); return false; }
            _set.Add(name);
            return true;
        }

        private ScriptTemplate? Template(string text, string where)
        {
            try
            {
                var t = ScriptTemplate.Parse(text);
                foreach (var n in t.Names) _used.Add((where, n));
                return t;
            }
            catch (FormatException e) { Bad(where, e.Message); return null; }
        }

        private ScriptOperand Operand(JsonElement v, string where, string key)
        {
            try
            {
                if (v.ValueKind == JsonValueKind.String) return new ScriptOperand(default, Template(ScriptValue.Of(v).Text, where));
                return new ScriptOperand(ScriptValue.Of(v), null);
            }
            catch (ArgumentException) { Bad(where, $"\"{key}\" must be true or false, a number, or text of at most {ScriptValue.MaxText} characters."); return new ScriptOperand(default, null); }
        }

        private ScriptCondition? Condition(JsonElement e, string key, string where)
        {
            if (Text(e, key, where) is not { } text) return null;
            if (QuotesVariable(text)) { Bad(where, $"In \"{key}\", write a variable without quotes: Source = ${{name}}. In quotes it is just text."); return null; }
            if (!SignalExpression.TryParse(text, out var x, out var error)) { Bad(where, $"\"{key}\" can't be read: {error}"); return null; }
            if (x!.ForMs > 0 && key != "waitFor") Bad(where, $"\"for\" with a time only works in \"waitFor\": \"{key}\" looks once.");
            var names = new Dictionary<string, ScriptTemplate>(StringComparer.Ordinal);
            foreach (var s in x.Signals) if (Template(s, where) is { } t) names[s] = t;
            return new ScriptCondition(x, names);
        }

        private static bool QuotesVariable(string s)
        {
            char quote = '\0';
            for (var i = 0; i < s.Length; i++)
            {
                if (quote == '\0')
                {
                    if (s[i] is '"' or '\'') quote = s[i];
                    else if (s[i] == '[' && s.IndexOf(']', i) is var end and > 0) i = end;
                }
                else if (s[i] == '\\') i++;
                else if (s[i] == quote) quote = '\0';
                else if (s[i] == '$' && i + 1 < s.Length && s[i + 1] == '{') return true;
            }
            return false;
        }

        private IReadOnlyList<ScriptNode> Block(JsonElement e, string prefix, int depth)
        {
            var list = new List<ScriptNode>();
            var at = prefix.TrimEnd(' ', ',') is { Length: > 0 } p ? p : "script";
            if (e.ValueKind != JsonValueKind.Array) { Bad(at, "The steps must be a list: [ { … }, { … } ]."); return list; }
            if (depth > MaxNesting) { Bad(at, $"Steps can be nested at most {MaxNesting} deep. Put some in a function."); return list; }
            var i = 0;
            foreach (var s in e.EnumerateArray())
            {
                if (++_written > MaxWritten) { if (_written == MaxWritten + 1) Bad(at, $"A script can have at most {MaxWritten} steps."); return list; }
                if (Node(s, $"{prefix}step {++i}", depth) is { } n) list.Add(n);
            }
            return list;
        }

        private ScriptNode? Node(JsonElement e, string where, int depth)
        {
            if (e.ValueKind != JsonValueKind.Object) { Bad(where, "A step is an object such as { \"press\": \"Power On\" }."); return null; }
            var words = e.EnumerateObject().Select(p => p.Name).Where(Words.Contains).Distinct().ToList();
            if (words.Count == 0) return Step(e, where);
            if (words.Count > 1) { Bad(where, $"This is {string.Join(" and ", words.Select(w => $"\"{w}\""))} at once. Give each its own step."); return null; }
            var word = words[0];
            void Only(params string[] more) => Known(e, where, [word, "comment", .. more]);
            IReadOnlyList<ScriptNode> Inner(string key)
            {
                if (e.TryGetProperty(key, out var v)) return Block(v, $"{where}, {key} ", depth + 1);
                Bad(where, $"\"{word}\" needs \"{key}\": a list of steps.");
                return [];
            }
            switch (word)
            {
                case "let":
                {
                    Only("value", "calc", "signal");
                    var name = Text(e, "let", where);
                    if (name == null || !Sets(where, name)) return null;
                    if (new[] { "value", "calc", "signal" }.Count(k => e.TryGetProperty(k, out _)) != 1) { Bad(where, "\"let\" needs one of \"value\", \"calc\" (a sum) or \"signal\" (what it is now)."); return null; }
                    if (e.TryGetProperty("value", out var v)) return new LetNode(where, name, Operand(v, where, "value"), null, null);
                    if (e.TryGetProperty("signal", out _)) return Text(e, "signal", where) is { } sig && Template(sig, where) is { } t ? new LetNode(where, name, null, null, t) : null;
                    if (Text(e, "calc", where) is not { } calc) return null;
                    try { ScriptCalc.Evaluate(calc, n => { _used.Add((where, n)); return 1.5; }); }
                    catch (FormatException x) when (!x.Message.StartsWith("The sum has no answer", StringComparison.Ordinal)) { Bad(where, x.Message); }
                    catch (FormatException) { /* only with the made-up values used here */ }
                    return new LetNode(where, name, null, calc, null);
                }
                case "if":
                {
                    Only("then", "else");
                    var c = Condition(e, "if", where);
                    var then = Inner("then");
                    var other = e.TryGetProperty("else", out _) ? Inner("else") : [];
                    return c == null ? null : new IfNode(where, c, then, other);
                }
                case "while":
                {
                    Only("do");
                    var c = Condition(e, "while", where);
                    var body = Inner("do");
                    return c == null ? null : new WhileNode(where, c, body);
                }
                case "for":
                {
                    Only("in", "from", "to", "by", "do");
                    var name = Text(e, "for", where);
                    var ok = name != null && Sets(where, name);
                    var body = Inner("do");
                    if (e.TryGetProperty("in", out var items))
                    {
                        if (e.TryGetProperty("from", out _) || e.TryGetProperty("to", out _) || e.TryGetProperty("by", out _)) Bad(where, "\"for\" goes over a list (\"in\") or counts (\"from\" and \"to\"), not both.");
                        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > MaxListItems) { Bad(where, $"\"in\" must be a list of at most {MaxListItems} values."); return null; }
                        var list = items.EnumerateArray().Select(x => Operand(x, where, "in")).ToList();
                        return ok ? new EachNode(where, name!, list, body) : null;
                    }
                    if (!e.TryGetProperty("from", out var from) || !e.TryGetProperty("to", out var to)) { Bad(where, "\"for\" needs \"in\" (a list), or \"from\" and \"to\"."); return null; }
                    var by = e.TryGetProperty("by", out var b) ? Operand(b, where, "by") : new ScriptOperand(ScriptValue.Of(1), null);
                    return ok ? new CountNode(where, name!, Operand(from, where, "from"), Operand(to, where, "to"), by, body) : null;
                }
                case "waitFor":
                {
                    Only("timeoutMs", "else");
                    var c = Condition(e, "waitFor", where);
                    var ms = Whole(e, "timeoutMs", where, 10_000, 0, MostSeconds * 1000);
                    var other = e.TryGetProperty("else", out _) ? Inner("else") : null;
                    return c == null ? null : new WaitForNode(where, c, ms, other);
                }
                case "call":
                {
                    Only("with");
                    if (Text(e, "call", where) is not { } f) return null;
                    _calls.Add((where, f));
                    var with = new List<(string, ScriptOperand)>();
                    if (Get(e, "with", JsonValueKind.Object, where, "an object of names and values") is { } w)
                        foreach (var p in w.EnumerateObject()) if (Sets(where, p.Name)) with.Add((p.Name, Operand(p.Value, where, p.Name)));
                    return new CallNode(where, f, with);
                }
                default:
                    Only();
                    return Text(e, word, where) is { } text && Template(text, where) is { } said ? new SayNode(where, word, said) : null;
            }
        }

        private ScriptNode? Step(JsonElement e, string where)
        {
            TestStepKind kind;
            try { kind = new TestStep(e).KindIn(registry); }
            catch (TestSuiteFormatException x) { Bad(where, x.Message + " A script also has: " + string.Join(", ", Words) + "."); return null; }
            if (kind.Name == "capture") { Bad(where, "In a script, remember a signal with { \"let\": \"name\", \"signal\": \"Volume\" }."); return null; }
            Known(e, where, [kind.Name, .. TestStep.CommonOptions, .. kind.Options]);
            var before = _used.Count;
            Uses(e, where);
            var node = new StepNode(where, kind, e.Clone(), _used.Count > before || e.GetRawText().Contains("${", StringComparison.Ordinal));
            _steps.Add(node);
            return node;
        }

        private void Uses(JsonElement v, string where)
        {
            if (v.ValueKind == JsonValueKind.String) Template(v.GetString()!, where);
            else if (v.ValueKind == JsonValueKind.Array) foreach (var x in v.EnumerateArray()) Uses(x, where);
            else if (v.ValueKind == JsonValueKind.Object) foreach (var p in v.EnumerateObject()) if (p.Name != "comment") Uses(p.Value, where);
        }
    }
}
