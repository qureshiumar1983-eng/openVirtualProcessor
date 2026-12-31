using System.Text.Json;

namespace OpenVP.Core.Testing;

/// <summary>A suite file (<c>*.openvp-test.json</c>) that couldn't be read: not JSON, or not shaped like a suite. The message says where.</summary>
public sealed class TestSuiteFormatException(string message) : Exception(message);

/// <summary>
/// A saved test suite: a name, optionally the program and slot it is for, steps run before every test, and the tests. Each step is one
/// JSON object whose kind is the one property named after a registered step kind (<c>{"press": "Power On"}</c>,
/// <c>{"expect": "power_fb", "value": true}</c>); see <see cref="TestStepRegistry"/> and docs/test-suites.md.
/// </summary>
public sealed class TestSuite
{
    public const string FileSuffix = ".openvp-test.json";
    public const int MaxBytes = 4 * 1024 * 1024;

    public string Name { get; init; } = "";
    public string? Description { get; init; }
    /// <summary>The program to load, relative to the suite file (CLI, and run_test_suite with loadProgram).</summary>
    public string? Program { get; init; }
    public int? Slot { get; init; }
    /// <summary>Panel projects loaded into the slot before any test runs, so panel steps (pressPanel, expectPanel) have a project to work on.</summary>
    public IReadOnlyList<TestSuitePanel> Panels { get; init; } = Array.Empty<TestSuitePanel>();
    public IReadOnlyList<TestStep> Setup { get; init; } = Array.Empty<TestStep>();
    public IReadOnlyList<TestCase> Tests { get; init; } = Array.Empty<TestCase>();
    /// <summary>Steps run once after all tests, whatever happened to them (see <see cref="TestCase.Teardown"/> for the ones after each test).</summary>
    public IReadOnlyList<TestStep> Teardown { get; init; } = Array.Empty<TestStep>();
    /// <summary>How long each teardown may take. Its own time: a run that was cancelled or ran out of time still gets it.</summary>
    public int TeardownTimeoutSeconds { get; init; } = 30;
    /// <summary>Set for a suite that runs against a real room (its "live" block); null for one that doesn't.</summary>
    public LiveSettings? Live { get; init; }
    /// <summary>The "environments" block, or null for a suite without one.</summary>
    public SuiteEnvironments? Environments { get; init; }
    /// <summary>
    /// Which of its <see cref="Environments"/> the suite is in now: "live", "sim", or null without the block. A file that is read is in "live" when it has that, so whoever
    /// doesn't ask keeps to the rules of a room; <see cref="In"/> changes it. "sim" runs only in an isolated processor.
    /// </summary>
    public string? Environment { get; init; }
    /// <summary>The suite uses variables, blocks, captures or rows: <see cref="Tests"/> and the steps are what became of them (<see cref="SuiteExpander"/>).</summary>
    public bool Expanded { get; init; }
    /// <summary>The folder of the suite file, for relative paths in it; null for a suite given as text.</summary>
    public string? BaseDirectory { get; init; }

    private static readonly JsonDocumentOptions DocOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly HashSet<string> SuiteKeys = new(StringComparer.Ordinal) { "$schema", "name", "description", "program", "slot", "tags", "vars", "panels", "setup", "tests", "teardown", "teardownTimeoutSeconds", "live", "environments" };
    private static readonly HashSet<string> TestKeys = new(StringComparer.Ordinal) { "name", "description", "tags", "vars", "rows", "steps", "skip", "teardown" };

    /// <summary>Reads a suite file. Relative paths in it (program, replay files) are taken from its folder.</summary>
    public static TestSuite Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException($"There's no test suite at {path}.", path);
        if (info.Length > MaxBytes) throw new TestSuiteFormatException($"{info.Name} is too large to be a test suite.");
        return Parse(File.ReadAllText(path), info.DirectoryName, info.Name);
    }

    /// <summary>Reads a suite from JSON text. Comments and trailing commas are allowed. Step kinds are checked later, by the validator or runner.</summary>
    public static TestSuite Parse(string json, string? baseDirectory = null, string? source = null)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json ?? "", DocOptions); }
        catch (JsonException e) { throw new TestSuiteFormatException($"{source ?? "The suite"} isn't valid JSON: {e.Message}"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException("A test suite is a JSON object with \"name\" and \"tests\".");
            foreach (var p in root.EnumerateObject())
                if (!SuiteKeys.Contains(p.Name)) throw new TestSuiteFormatException($"Unknown property \"{p.Name}\" in the suite. Allowed: {string.Join(", ", SuiteKeys.Where(k => k != "$schema"))}.");
            var name = Str(root, "name", "suite") ?? (source != null ? StripSuffix(source) : "Test suite");
            int? slot = null;
            if (root.TryGetProperty("slot", out var sl))
            {
                if (sl.ValueKind != JsonValueKind.Number || !sl.TryGetInt32(out var n) || n < 1) throw new TestSuiteFormatException("\"slot\" is a slot number, 1 or more.");
                slot = n;
            }
            var panels = root.TryGetProperty("panels", out var pa) ? ParsePanels(pa) : Array.Empty<TestSuitePanel>();
            var x = new SuiteExpander(SuiteExpander.Needed(root));
            var scope = new SuiteExpander.Scope();
            if (root.TryGetProperty("vars", out var vars)) x.AddVars(vars, "the suite's \"vars\"", scope);
            var suiteTags = Tags(root, "the suite");
            var setup = root.TryGetProperty("setup", out var su) ? x.Steps(su, "setup", scope) : Array.Empty<TestStep>();
            var teardown = root.TryGetProperty("teardown", out var td) ? x.Steps(td, "teardown", scope.Inner()) : Array.Empty<TestStep>();
            var budget = 30;
            if (root.TryGetProperty("teardownTimeoutSeconds", out var tt) && (tt.ValueKind != JsonValueKind.Number || !tt.TryGetInt32(out budget) || budget is < 1 or > 600))
                throw new TestSuiteFormatException("\"teardownTimeoutSeconds\" is a whole number of seconds from 1 to 600.");
            var live = root.TryGetProperty("live", out var lv) ? LiveSettings.Parse(lv) : null;
            var environments = root.TryGetProperty("environments", out var ev) ? SuiteEnvironments.Parse(ev) : null;
            if (environments != null && live != null) throw new TestSuiteFormatException("The suite has both \"live\" and \"environments\". Move \"live\" into \"environments\".");
            if (!root.TryGetProperty("tests", out var ts) || ts.ValueKind != JsonValueKind.Array) throw new TestSuiteFormatException("The suite needs \"tests\": an array of { \"name\", \"steps\" }.");
            var tests = new List<TestCase>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var i = 0;
            foreach (var t in ts.EnumerateArray())
            {
                i++;
                if (t.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException($"Test {i} isn't an object with \"name\" and \"steps\".");
                foreach (var p in t.EnumerateObject())
                    if (!TestKeys.Contains(p.Name)) throw new TestSuiteFormatException($"Unknown property \"{p.Name}\" in test {i}. Allowed: {string.Join(", ", TestKeys)}.");
                var tn = Str(t, "name", $"test {i}") ?? $"Test {i}";
                var rows = t.TryGetProperty("rows", out var rw);
                void Unique(string n) { if (!names.Add(n)) throw new TestSuiteFormatException($"Two tests are called \"{n}\". Give each test its own name{(rows ? " (use ${column} in the name of a test with rows)" : "")}."); }
                if (!rows) Unique(tn);
                if (!t.TryGetProperty("steps", out var st)) throw new TestSuiteFormatException($"Test \"{tn}\" has no \"steps\".");
                var skip = t.TryGetProperty("skip", out var sk) && (sk.ValueKind == JsonValueKind.True || sk.ValueKind == JsonValueKind.String);
                var where = $"test \"{tn}\"";
                var tags = suiteTags.Concat(Tags(t, where)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var ts1 = scope.Inner();
                if (t.TryGetProperty("vars", out var tv)) x.AddVars(tv, $"the \"vars\" of {where}", ts1);
                TestCase Case(string called, SuiteExpander.Scope sc) => new()
                {
                    Name = called, Description = Str(t, "description", tn), Steps = x.Steps(st, where, sc), Skip = skip, Tags = tags,
                    Teardown = t.TryGetProperty("teardown", out var tdn) ? x.Steps(tdn, $"the teardown of {where}", sc) : Array.Empty<TestStep>()
                };
                if (!rows) tests.Add(Case(tn, ts1));
                else foreach (var (sc, label) in x.Rows(rw, where, ts1))
                {
                    var called = x.RowName(tn, label, where, sc);
                    Unique(called);
                    tests.Add(Case(called, sc));
                    if (tests.Count > SuiteExpander.MaxTests) throw SuiteExpander.TooMany($"{SuiteExpander.MaxTests:N0} tests");
                }
            }
            return new TestSuite
            {
                Name = name, Description = Str(root, "description", "suite"), Program = Str(root, "program", "suite"), Slot = slot, Panels = panels,
                Setup = setup, Tests = tests, BaseDirectory = baseDirectory, Teardown = teardown, TeardownTimeoutSeconds = budget, Expanded = x.Enabled,
                Live = live ?? environments?.Live, Environments = environments,
                Environment = environments == null ? null : environments.Live != null ? SuiteEnvironments.LiveName : SuiteEnvironments.SimName
            };
        }
    }

    private static string StripSuffix(string file) =>
        file.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase) ? file[..^FileSuffix.Length] : Path.GetFileNameWithoutExtension(file);

    private static string? Str(JsonElement e, string key, string where)
    {
        if (!e.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String) throw new TestSuiteFormatException($"\"{key}\" in {where} must be text.");
        return v.GetString();
    }

    private static IReadOnlyList<TestSuitePanel> ParsePanels(JsonElement e)
    {
        const string Shape = "\"panels\" is an array of { \"ipId\": \"03\", \"path\": \"Room.vtz\" }";
        if (e.ValueKind != JsonValueKind.Array) throw new TestSuiteFormatException(Shape + ".");
        var list = new List<TestSuitePanel>();
        var i = 0;
        foreach (var p in e.EnumerateArray())
        {
            i++;
            if (p.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException($"Panel {i}: {Shape}.");
            foreach (var k in p.EnumerateObject())
                if (k.Name is not ("ipId" or "path")) throw new TestSuiteFormatException($"Unknown property \"{k.Name}\" in panel {i}. Allowed: ipId, path.");
            var ip = Str(p, "ipId", $"panel {i}");
            var path = Str(p, "path", $"panel {i}");
            if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(path)) throw new TestSuiteFormatException($"Panel {i} needs \"ipId\" (two hex digits) and \"path\" (a .vtz, .c3p, .openvp-sg.json or .ch5z file, relative to the suite).");
            uint id;
            try { id = PanelUi.ParseIpId(ip); }
            catch (PanelUiException ex) { throw new TestSuiteFormatException($"\"ipId\" in panel {i}: {ex.Message}"); }
            if (list.Any(x => x.IpId == id)) throw new TestSuiteFormatException($"Two panels are for IP ID {id:X2}.");
            list.Add(new TestSuitePanel(id, path));
        }
        return list;
    }

    private static IReadOnlyList<string> Tags(JsonElement e, string where)
    {
        if (!e.TryGetProperty("tags", out var v)) return Array.Empty<string>();
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() > TestSelection.MaxTags) throw new TestSuiteFormatException($"The \"tags\" of {where} must be an array of at most {TestSelection.MaxTags} words: [\"smoke\", \"night\"].");
        return v.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String && TestSelection.IsTag(t.GetString()) ? t.GetString()!
            : throw new TestSuiteFormatException($"A tag of {where} can't be {t.GetRawText()}: use letters, digits, _, - and ., at most 40.")).ToList();
    }

    /// <summary>The suite with only the tests this takes (all when null): what is checked, asked permission for and run is then the same thing.</summary>
    public TestSuite Only(TestSelection? selection) => selection == null || Tests.All(selection.Takes) ? this : Copy(Tests.Where(selection.Takes).ToList(), Live, Environment);

    /// <summary>The suite for an isolated processor of its own: in "sim" when it has that, else without its "live" block, because nobody is in that room.</summary>
    public TestSuite WithoutLive() => Environments?.Sim != null ? In(SuiteEnvironments.SimName) : Live == null ? this : Copy(Tests, null, null);

    /// <summary>
    /// The suite in one of its environments, "sim" or "live". "live" also takes a suite whose "live" block stands by itself.
    /// </summary>
    /// <exception cref="TestSuiteFormatException">The suite has no settings for it.</exception>
    public TestSuite In(string environment)
    {
        if (environment is not (SuiteEnvironments.SimName or SuiteEnvironments.LiveName)) throw new ArgumentException("An environment is sim or live.");
        if (Environments == null && Live != null && environment == SuiteEnvironments.LiveName) return this;
        if (Environments == null) throw new TestSuiteFormatException($"The suite \"{Name}\" has no \"environments\", so it can't be run in \"{environment}\".");
        if (environment == SuiteEnvironments.SimName ? Environments.Sim == null : Environments.Live == null)
            throw new TestSuiteFormatException($"The suite \"{Name}\" has no \"{environment}\" in its \"environments\", so it can't be run there.");
        return environment == Environment ? this : Copy(Tests, environment == SuiteEnvironments.LiveName ? Environments.Live : null, environment);
    }

    /// <summary>The steps alone, in no place, to check what is wrong with them anywhere.</summary>
    internal TestSuite Nowhere() => Copy(Tests, null, null);

    private TestSuite Copy(IReadOnlyList<TestCase> tests, LiveSettings? live, string? environment) => new()
    {
        Name = Name, Description = Description, Program = Program, Slot = Slot, Panels = Panels, Setup = Setup, Tests = tests, Teardown = Teardown,
        TeardownTimeoutSeconds = TeardownTimeoutSeconds, BaseDirectory = BaseDirectory, Expanded = Expanded, Live = live, Environments = Environments, Environment = environment
    };

    /// <summary>The tests whose name contains <paramref name="filter"/> (case-insensitive), or all of them.</summary>
    public IEnumerable<TestCase> Matching(string? filter) =>
        string.IsNullOrWhiteSpace(filter) ? Tests : Tests.Where(t => t.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Every step a run with this filter can execute, teardowns included: what a host checks permissions for before it runs the suite.</summary>
    public IEnumerable<TestStep> StepsToRun(string? filter) =>
        Setup.Concat(Matching(filter).SelectMany(t => t.Steps.Concat(t.Teardown))).Concat(Teardown);
}

/// <summary>A panel project a suite loads for an IP ID before its tests: <c>{ "ipId": "03", "path": "Room.vtz" }</c>, the path relative to the suite file.</summary>
public sealed record TestSuitePanel(uint IpId, string Path);

public sealed class TestCase
{
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public IReadOnlyList<TestStep> Steps { get; init; } = Array.Empty<TestStep>();
    /// <summary>Steps run after the test, whether it passed, failed or was stopped. All of them run, even when one fails.</summary>
    public IReadOnlyList<TestStep> Teardown { get; init; } = Array.Empty<TestStep>();
    public bool Skip { get; init; }
    /// <summary>The test's tags and the suite's.</summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public bool HasTag(string tag) => Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
}

/// <summary>One step as written: a JSON object. Its kind is found against a <see cref="TestStepRegistry"/>.</summary>
public sealed class TestStep(JsonElement json)
{
    /// <summary>Properties any step may have, whatever its kind.</summary>
    public static readonly IReadOnlySet<string> CommonOptions = new HashSet<string>(StringComparer.Ordinal) { "name", "comment" };

    public JsonElement Json { get; } = json;

    /// <summary>The step as written, on one line (for reports).</summary>
    public string Text => Shown is var s && s.GetRawText().Length > 300 ? s.GetRawText()[..300] + "…" : JsonSerializer.Serialize(s);

    /// <summary>The number of the step in the file; a step from a block has the block's. 0 for a step that isn't from a file.</summary>
    public int FileStep { get; init; }
    /// <summary>Where the step is in the file when its number in the run doesn't say: "step 3, source = HDMI 2, step 1".</summary>
    public string? Place { get; init; }

    /// <summary>Properties that need a captured value. <see cref="Json"/> has a harmless one in its place, to check the step with; it runs only after <see cref="Resolve"/>.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<Captures.Part>>? Captured { get; init; }

    private JsonElement Shown => Captured == null ? Json : Captures.Fill(Json, Captured.ToDictionary(c => c.Key, c => (IReadOnlyList<Captures.Part>)[new(JsonSerializer.SerializeToElement(Captures.Show(c.Value)), null)]), _ => default);

    /// <summary>The step as it runs, with the values captured so far.</summary>
    internal TestStep Resolve(IReadOnlyDictionary<string, JsonElement> values) => Captured == null ? this
        : new TestStep(Captures.Fill(Json, Captured, n => values.TryGetValue(n, out var v) ? v : throw new TestSuiteFormatException($"Nothing was captured as \"{n}\": the test stopped before that step."))) { FileStep = FileStep, Place = Place };

    /// <summary>The kind of the step: the one property that is a registered kind. Throws <see cref="TestSuiteFormatException"/> when there is none or more than one.</summary>
    public TestStepKind KindIn(TestStepRegistry registry)
    {
        var kinds = Json.EnumerateObject().Select(p => registry.Find(p.Name)).OfType<TestStepKind>().ToList();
        if (kinds.Count == 1) return kinds[0];
        if (kinds.Count > 1) throw new TestSuiteFormatException($"The step {Text} names {kinds.Count} step kinds ({string.Join(", ", kinds.Select(k => k.Name))}); give each its own step.");
        var keys = Json.EnumerateObject().Select(p => p.Name).Where(k => !CommonOptions.Contains(k)).ToList();
        var near = keys.Select(k => registry.Kinds.FirstOrDefault(r => r.Name.Equals(k, StringComparison.OrdinalIgnoreCase))).OfType<TestStepKind>().FirstOrDefault();
        throw new TestSuiteFormatException($"Unknown step {Text}.{(near != null ? $" Did you mean \"{near.Name}\"? Step kinds are case-sensitive." : "")} Step kinds: {string.Join(", ", registry.Kinds.Select(k => k.Name))}.");
    }

    public override string ToString() => Text;
}
