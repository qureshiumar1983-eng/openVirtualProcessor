using System.Globalization;
using System.Text.Json;

namespace OpenVP.Core.Testing;

/// <summary>A step a live run won't send: it would press something on the neverPress list, pass a limit, or isn't safe on a real room.</summary>
public sealed class TestStepRefusedException(string message) : Exception(message);

/// <summary>The highest value a live run may send to an analog control.</summary>
public sealed record LiveLimit(string Control, ushort Max);

/// <summary>
/// A suite's "live" block: it is meant to run against a real room, so the runner waits for nobody (it needs the room idle), stops when a
/// person touches a panel, keeps to the limits and refuses steps that aren't safe there. See docs/test-suites.md.
/// </summary>
public sealed class LiveSettings
{
    public const int MaxRetries = 5;
    public const double MaxIdleMinutes = 7 * 24 * 60;
    /// <summary>In <see cref="Allow"/>: the suite may replace the slot's panel projects ("panels").</summary>
    public const string AllowPanels = "panels";

    /// <summary>The run only starts when no panel was touched for this many minutes. 0: no check.</summary>
    public double RequireIdleMinutes { get; init; }
    /// <summary>Stop the run at once when a person touches a panel.</summary>
    public bool AbortOnTouch { get; init; } = true;
    public IReadOnlyList<LiveLimit> Limits { get; init; } = Array.Empty<LiveLimit>();
    /// <summary>Controls the run never sends anything to: names, names with * and ?, or /regular expressions/.</summary>
    public IReadOnlyList<string> NeverPress { get; init; } = Array.Empty<string>();
    /// <summary>How often a failed test is tried again (after its teardown).</summary>
    public int Retries { get; init; } = 1;
    /// <summary>Step kinds allowed although they aren't safe on a real room, and "panels".</summary>
    public IReadOnlySet<string> Allow { get; init; } = new HashSet<string>();

    private static readonly string[] Keys = { "requireIdleMinutes", "abortOnTouch", "limits", "neverPress", "retries", "allow" };

    // Kinds that only look, only press or set (which the limits and neverPress cover), or only undo.
    private static readonly HashSet<string> SafeKinds = new(StringComparer.Ordinal)
    {
        "press", "set", "pressPanel", "setPanel", "wait", "replay", "expect", "expectLog", "expectNoExceptions", "expectPortTx", "expectPortRx",
        "expectPanel", "expectPanelPage", "capture", "snapshotState", "restoreState", "clearFaults", "expectTrue", "expectSteady", ScreenshotStep.KindName, HealthStep.KindName
    };

    private static readonly Dictionary<string, string> Why = new(StringComparer.Ordinal)
    {
        ["restart"] = "it restarts the room's program", ["injectFault"] = "it breaks a device or link on purpose",
        ["setClock"] = "it changes the program's clock", ["advanceClock"] = "it jumps the program's clock and fires its timers",
        ["panelLink"] = "it makes the program think a panel came or went",
        ["sendPortRx"] = "it feeds the program replies the device never sent"
    };

    /// <summary>Why this step may not run on a real room, or null when it may. A kind the runner doesn't know is refused too, until it is allowed by name.</summary>
    public string? RefuseKind(string kind, JsonElement step)
    {
        if (Allow.Contains(kind)) return null;
        string why;
        if (kind == "restoreState" && step.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String && m.GetString()!.Trim().Equals("reload", StringComparison.OrdinalIgnoreCase))
            why = "mode reload restarts the room's program";
        else if (SafeKinds.Contains(kind)) return null;
        else why = Why.GetValueOrDefault(kind) ?? "OpenVP doesn't know whether it is safe on a real room";
        return $"\"{kind}\" isn't allowed in a live suite: {why}. To allow it anyway, add \"{kind}\" to \"allow\" in the \"live\" block.";
    }

    internal static LiveSettings Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException("\"live\" is an object, e.g. { \"requireIdleMinutes\": 30, \"limits\": { \"Volume\": \"40%\" }, \"neverPress\": [\"*Evacuate*\"] }. Use {} for the defaults.");
        foreach (var p in e.EnumerateObject())
            if (!Keys.Contains(p.Name)) throw new TestSuiteFormatException($"Unknown property \"{p.Name}\" in \"live\". Allowed: {string.Join(", ", Keys)}.");
        if (e.EnumerateObject().GroupBy(p => p.Name).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new TestSuiteFormatException($"\"live\" has \"{twice.Key}\" twice.");
        double idle = 0;
        if (e.TryGetProperty("requireIdleMinutes", out var i) && (i.ValueKind != JsonValueKind.Number || !i.TryGetDouble(out idle) || !(idle >= 0 && idle <= MaxIdleMinutes)))
            throw new TestSuiteFormatException($"\"requireIdleMinutes\" in \"live\" is a number of minutes from 0 to {MaxIdleMinutes:0}.");
        var abort = true;
        if (e.TryGetProperty("abortOnTouch", out var a))
            abort = a.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new TestSuiteFormatException("\"abortOnTouch\" in \"live\" must be true or false.") };
        var retries = 1;
        if (e.TryGetProperty("retries", out var r) && (r.ValueKind != JsonValueKind.Number || !r.TryGetInt32(out retries) || retries is < 0 or > MaxRetries))
            throw new TestSuiteFormatException($"\"retries\" in \"live\" is a whole number from 0 to {MaxRetries}.");
        var limits = new List<LiveLimit>();
        if (e.TryGetProperty("limits", out var l))
        {
            if (l.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException("\"limits\" in \"live\" is an object of control names and their highest value: { \"Volume\": \"40%\" }.");
            foreach (var p in l.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(p.Name)) throw new TestSuiteFormatException("A limit in \"live\" has no control name.");
                try { limits.Add(new LiveLimit(p.Name.Trim(), Convert.ToUInt16(PanelControls.ParseValue(SigKind.Analog, TestStepArgs.ValueText(p.Value)), CultureInfo.InvariantCulture))); }
                catch (FormatException) { throw new TestSuiteFormatException($"The limit for \"{p.Name}\" in \"live\" must be 0 to 65535 or a percentage like \"40%\"."); }
            }
        }
        var never = Texts(e, "neverPress", "control names");
        foreach (var n in never) NamePattern.Parse(n, "neverPress"); // a bad pattern is a mistake in the file, not something to find out at night
        foreach (var n in limits) NamePattern.Parse(n.Control, "limits");
        return new LiveSettings
        {
            RequireIdleMinutes = idle, AbortOnTouch = abort, Retries = retries, Limits = limits, NeverPress = never,
            Allow = new HashSet<string>(Texts(e, "allow", "step kinds"), StringComparer.Ordinal)
        };
    }

    private static List<string> Texts(JsonElement e, string key, string what)
    {
        var res = new List<string>();
        if (!e.TryGetProperty(key, out var v)) return res;
        if (v.ValueKind != JsonValueKind.Array) throw new TestSuiteFormatException($"\"{key}\" in \"live\" is an array of {what}.");
        foreach (var x in v.EnumerateArray())
            res.Add(x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString()) ? x.GetString()!.Trim() : throw new TestSuiteFormatException($"\"{key}\" in \"live\" is an array of {what}, each as text."));
        return res;
    }
}
