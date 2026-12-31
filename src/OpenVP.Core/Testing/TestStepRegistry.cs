using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using OpenVP.Core.Security;

namespace OpenVP.Core.Testing;

/// <summary>
/// One kind of test step: its name (the JSON property that marks a step as this kind), what it does, the other properties it takes, the
/// permission it needs beyond pressing (checked by the MCP tool before a suite runs), how to check it without running and how to run it.
/// A step fails by calling <see cref="TestStepContext.Fail"/> (or throwing <see cref="TestStepFailedException"/>); any other exception
/// makes the test an ERROR.
/// </summary>
public sealed class TestStepKind
{
    public required string Name { get; init; }
    /// <summary>One line for docs and error messages, e.g. "press a button: { \"press\": \"Power On\", \"holdMs\": 100 }".</summary>
    public string Description { get; init; } = "";
    /// <summary>The other properties a step of this kind may have (besides its own name, "name" and "comment"). Others are reported by the validator.</summary>
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    /// <summary>A permission the caller needs for this step, beyond <see cref="Perm.Signal"/> (e.g. Operate for restart). Null for none.</summary>
    public Perm? Permission { get; init; }
    /// <summary>
    /// The step sends nothing and changes nothing, in the room or in OpenVP, so a quiet room check may have it (docs/room-checks.md). Leave it false when in doubt.
    /// A screenshot isn't one: it opens a panel, which the program sees come online.
    /// </summary>
    public bool OnlyLooks { get; init; }
    /// <summary>Checks the step without running it. The slot may be null (no program to check names against).</summary>
    public Action<TestStepCheck>? Validate { get; init; }
    public required Func<TestStepContext, Task> Run { get; init; }
}

/// <summary>
/// Step kind name → handler. <see cref="Default"/> holds the built-in kinds; register more at start-up with
/// <c>TestStepRegistry.Default.Register(new TestStepKind { ... })</c> so suites, the validator, the runner and the CLI all know them.
/// </summary>
public sealed class TestStepRegistry
{
    private readonly ConcurrentDictionary<string, TestStepKind> _kinds = new(StringComparer.Ordinal);

    /// <summary>The registry the runner, the MCP tools and the CLI use unless given another. Starts with the built-in kinds.</summary>
    public static TestStepRegistry Default { get; } = WithBuiltIns();

    /// <summary>A registry with the built-in step kinds: press, set, wait, expect, expectLog, expectNoExceptions, restart, replay, capture, the device, fault, clock and state kinds in <see cref="DeviceSteps"/>, and the real-panel kinds in <see cref="PanelSteps"/>.</summary>
    public static TestStepRegistry WithBuiltIns()
    {
        var r = new TestStepRegistry();
        foreach (var k in BuiltInSteps.All) r.Register(k);
        foreach (var k in DeviceSteps.All) r.Register(k);
        foreach (var k in PanelSteps.All) r.Register(k);
        foreach (var k in FuzzSteps.All) r.Register(k);
        r.Register(CaptureStep.Kind);
        r.Register(ScreenshotStep.Kind);
        r.Register(HealthStep.Kind);
        return r;
    }

    /// <summary>Adds or replaces a step kind. Names are case-sensitive, camelCase by convention (expectPortTx).</summary>
    public void Register(TestStepKind kind)
    {
        if (string.IsNullOrWhiteSpace(kind.Name) || TestStep.CommonOptions.Contains(kind.Name) || kind.Name is "repeat" or "forEach") throw new ArgumentException($"\"{kind.Name}\" can't be a step kind.");
        _kinds[kind.Name] = kind;
    }

    public bool Remove(string name) => _kinds.TryRemove(name, out _);
    public TestStepKind? Find(string name) => _kinds.GetValueOrDefault(name);
    public IReadOnlyList<TestStepKind> Kinds => _kinds.Values.OrderBy(k => k.Name, StringComparer.Ordinal).ToList();
}

/// <summary>A step failed: the program didn't do what the step expected. The test is FAIL with this message, expected and actual.</summary>
public sealed class TestStepFailedException(string message, object? expected = null, object? actual = null) : Exception(message)
{
    public object? Expected { get; } = expected;
    public object? Actual { get; } = actual;
}

/// <summary>A step's properties, with typed getters that throw <see cref="TestSuiteFormatException"/> with a plain message when a value is the wrong type.</summary>
public sealed class TestStepArgs(string kind, JsonElement json)
{
    public string Kind { get; } = kind;
    public JsonElement Json { get; } = json;
    /// <summary>The value of the step's own property: { "press": "Power On" } → "Power On".</summary>
    public JsonElement Main => Json.GetProperty(Kind);

    public bool Has(string name) => Json.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    /// <summary>The main value as text (a string, or a number or true/false written out).</summary>
    public string MainText(string what) => Text(Main, Kind, what);

    public string? String(string name)
    {
        if (!Json.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return Text(v, name, "text");
    }

    public int Int(string name, int fallback, int min = 0, int max = int.MaxValue)
    {
        if (!Json.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        return IntOf(v, name, min, max);
    }

    public int MainInt(int min = 0, int max = int.MaxValue) => IntOf(Main, Kind, min, max);

    public bool Bool(string name, bool fallback)
    {
        if (!Json.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new TestSuiteFormatException($"\"{name}\" in {Kind} must be true or false.")
        };
    }

    /// <summary>A JSON value as the text a signal parser takes: true → "true", 5 → "5", "x" → "x".</summary>
    public static string? ValueText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => v.GetRawText(),
        _ => null
    };

    private string Text(JsonElement v, string name, string what) => ValueText(v)
        ?? throw new TestSuiteFormatException($"\"{name}\" in {Kind} must be {what}, not {v.ValueKind.ToString().ToLowerInvariant()}.");

    private int IntOf(JsonElement v, string name, int min, int max)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= min && n <= max) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= min && n <= max) return n;
        throw new TestSuiteFormatException($"\"{name}\" in {Kind} must be a whole number from {min} to {max}.");
    }
}

/// <summary>What a step kind's Validate sees: its arguments, the slot if a program is loaded, and somewhere to report problems.</summary>
public sealed class TestStepCheck(TestStepArgs args, ProgramSlot? slot, TestRunOptions options, List<string> problems)
{
    public TestStepArgs Args { get; } = args;
    /// <summary>The slot whose program names are checked against, or null when validating without a program.</summary>
    public ProgramSlot? Slot { get; } = slot;
    public TestRunOptions Options { get; } = options;
    public void Problem(string message) => problems.Add(message);

    /// <summary>Reports a problem if the slot's program has no such control or signal (does nothing without a program).</summary>
    public ResolvedControl? CheckControl(string? name)
    {
        if (Slot?.Runtime == null || name == null) return null;
        try { return PanelControls.Resolve(Slot, name); }
        catch (ControlNotFoundException e) { Problem(e.Message); return null; }
    }
}

/// <summary>What a running step sees: the slot, its arguments, when the test started, the run's options, and helpers to resolve controls and fail.</summary>
public sealed class TestStepContext(ProgramSlot slot, TestStepArgs args, DateTimeOffset testStarted, TestRunOptions options, CancellationToken cancel)
{
    public ProgramSlot Slot { get; } = slot;
    public Processor Processor => Slot.Processor;
    public TestStepArgs Args { get; } = args;
    public DateTimeOffset TestStarted { get; } = testStarted;
    public TestRunOptions Options { get; } = options;
    public CancellationToken Cancel { get; } = cancel;
    /// <summary>Lines a step adds to its test's result (shown under the test in reports).</summary>
    public List<string> Notes { get; } = new();
    /// <summary>Pictures a step took, for the report.</summary>
    public List<TestPicture> Pictures { get; } = new();
    /// <summary>What a step that passed was looking for and what it found, for the report (a failed step says it with <see cref="Fail"/>).</summary>
    public (object? Expected, object? Actual, long? ReplyMs)? Found { get; private set; }
    public void Saw(object? expected, object? actual, long? replyMs = null) => Found = (expected, actual, replyMs);
    /// <summary>The suite runs in its "sim" environment: simulators answer, so nothing can be asked of a real device.</summary>
    public bool Simulated { get; init; }
    /// <summary>What the test captured so far, by name; the steps after this one can use it as ${name}.</summary>
    public IDictionary<string, JsonElement> Variables { get; init; } = new ConcurrentDictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>The control or signal, or the step fails with the near matches.</summary>
    public ResolvedControl Resolve(string name)
    {
        try { return PanelControls.Resolve(Slot, name); }
        catch (ControlNotFoundException e) { throw new TestStepFailedException(e.Message); }
    }

    /// <summary>Throws when the slot's program isn't running (a press into a stopped program would test nothing).</summary>
    public void RequireRunning()
    {
        if (Slot.Runtime == null) throw new TestStepFailedException($"Slot {Slot.Number} has no program.");
        if (Slot.State != SlotState.Running) throw new TestStepFailedException($"The program in slot {Slot.Number} is {Slot.State}{(Slot.LastError is { } e ? " (" + e + ")" : "")}.");
    }

    public void Fail(string message, object? expected = null, object? actual = null) => throw new TestStepFailedException(message, expected, actual);

    /// <summary>A file named in the step: relative to the suite's folder. Only allowed when the run allows files.</summary>
    public string FilePath(string path) => Options.ResolveFile(path);
}
