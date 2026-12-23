using System.Text.Json;

namespace OpenVP.Core;

/// <summary>One signal of a Contract Editor contract: its name as the CH5 page uses it, and the smart-object join it travels on.</summary>
/// <param name="Name">The name CrComLib uses, e.g. <c>PresentInputs.aSource[0].Name</c>.</param>
/// <param name="Event">True for an event (the panel sends it to the program), false for a state (feedback the panel shows).</param>
/// <param name="Key">Kind, join and smart-object ID (the component's Control Join Id).</param>
public sealed record ContractSignal(string Name, bool Event, JoinKey Key);

/// <summary>
/// A Contract Editor export (<c>contract.cse2j</c>), as ch5-cli puts it in a project at <c>config/contract.cse2j</c>.
/// Its signals are grouped by direction and type, keyed by smart-object ID (the component's Control Join Id, the same
/// number SIMPL Windows compiles into the panel's smart-object records) and join:
/// <code>
/// { "signals": {
///     "states": { "boolean": { "3": { "1": "PresentInputs.aSource[0].Selected", "2": "PresentInputs.aSource[0].Visible" } },
///                 "string":  { "3": { "1": "PresentInputs.aSource[0].Name" } } },
///     "events": { "boolean": { "3": { "1": "PresentInputs.aSource[0].Select" } } } } }
/// </code>
/// The reader also takes the name-first form (<c>"PresentInputs.aSource[0].Select": { "3": 1 }</c>, or with
/// <c>smartObjectId</c>/<c>join</c> fields) and works with or without the <c>signals</c> wrapper.
/// </summary>
public sealed class Ch5Contract
{
    public string Name { get; }
    public IReadOnlyList<ContractSignal> Signals { get; }
    private readonly Dictionary<(bool, JoinKey), string> _byKey = new();

    private Ch5Contract(string name, List<ContractSignal> signals)
    {
        Name = name;
        Signals = signals;
        foreach (var s in signals) _byKey.TryAdd((s.Event, s.Key), s.Name);
    }

    /// <summary>The contract name of a state (<paramref name="isEvent"/> false) or event on this join, or null.</summary>
    public string? NameOf(JoinKey key, bool isEvent) => _byKey.GetValueOrDefault((isEvent, key));

    public static Ch5Contract Parse(string json, string? fallbackName = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var name = Str(root, "contractName", "contract_name", "ContractName", "name", "Name") ?? fallbackName ?? "";
        var signals = new List<ContractSignal>();
        var body = Prop(root, "signals", "Signals") ?? root;
        foreach (var (dir, isEvent) in new[] { ("states", false), ("events", true) })
        {
            if (Prop(body, dir, char.ToUpperInvariant(dir[0]) + dir[1..]) is not { ValueKind: JsonValueKind.Object } section) continue;
            foreach (var t in section.EnumerateObject())
            {
                if (KindOf(t.Name) is not { } kind || t.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var e in t.Value.EnumerateObject()) Read(e, kind, isEvent, signals);
            }
        }
        return new Ch5Contract(name, signals.DistinctBy(s => (s.Name, s.Event, s.Key)).ToList());
    }

    private static void Read(JsonProperty e, SigKind kind, bool isEvent, List<ContractSignal> into)
    {
        void Add(string? n, uint so, uint join) { if (!string.IsNullOrWhiteSpace(n) && join > 0) into.Add(new(n.Trim(), isEvent, new JoinKey(kind, join, so))); }
        var v = e.Value;
        if (Num(e.Name) is { } so)
        {
            // "<so>": { "<join>": "Name" }  (or a list of names), or "<so>": { "Name": <join> }
            if (v.ValueKind != JsonValueKind.Object) return;
            foreach (var j in v.EnumerateObject())
            {
                if (Num(j.Name) is { } join)
                {
                    if (j.Value.ValueKind == JsonValueKind.String) Add(j.Value.GetString(), so, join);
                    else if (j.Value.ValueKind == JsonValueKind.Array)
                        foreach (var n in j.Value.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) Add(n.GetString(), so, join);
                }
                else if (NumOf(j.Value) is { } join2) Add(j.Name, so, join2);
            }
            return;
        }
        // "Name": { "<so>": <join> } | { "smartObjectId": 3, "join": 1 } | [3, 1] | <join>
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
                var join = NumOf(Prop(v, "join", "Join", "joinId", "signal"));
                if (join != null) { Add(e.Name, NumOf(Prop(v, "smartObjectId", "smartObject", "so", "SmartObjectId", "id", "objectId")) ?? 0, join.Value); return; }
                foreach (var p in v.EnumerateObject())
                    if (Num(p.Name) is { } s2 && NumOf(p.Value) is { } j2) Add(e.Name, s2, j2);
                break;
            case JsonValueKind.Array when v.GetArrayLength() == 2 && NumOf(v[0]) is { } a && NumOf(v[1]) is { } b:
                Add(e.Name, a, b);
                break;
            case JsonValueKind.Number or JsonValueKind.String when NumOf(v) is { } j3:
                Add(e.Name, 0, j3);
                break;
        }
    }

    private static SigKind? KindOf(string t) => t.ToLowerInvariant() switch
    {
        "boolean" or "bool" or "digital" or "b" or "d" => SigKind.Digital,
        "numeric" or "number" or "analog" or "integer" or "n" or "a" => SigKind.Analog,
        "string" or "serial" or "s" => SigKind.Serial,
        _ => null
    };

    private static uint? Num(string s) => uint.TryParse(s, System.Globalization.NumberStyles.None, null, out var n) ? n : null;

    private static uint? NumOf(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.Number } n when n.TryGetUInt32(out var u) => u,
        { ValueKind: JsonValueKind.String } s => Num(s.GetString() ?? ""),
        _ => null
    };

    private static JsonElement? Prop(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names) if (e.TryGetProperty(n, out var v)) return v;
        return null;
    }

    private static string? Str(JsonElement e, params string[] names) =>
        Prop(e, names) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    /// <summary>The contract file of an extracted CH5 project: <c>config/contract.cse2j</c>, else the shallowest <c>*.cse2j</c>.</summary>
    public static string? FindFile(string projectDir)
    {
        if (!Directory.Exists(projectDir)) return null;
        var std = Path.Combine(projectDir, "config", "contract.cse2j");
        if (File.Exists(std)) return std;
        return Directory.EnumerateFiles(projectDir, "*.cse2j", SearchOption.AllDirectories)
            .OrderBy(f => Path.GetRelativePath(projectDir, f).Count(c => c == Path.DirectorySeparatorChar)).ThenBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
