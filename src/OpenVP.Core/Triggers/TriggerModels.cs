using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;

namespace OpenVP.Core.Triggers;

/// <summary>What a trigger waits for.</summary>
public sealed record TriggerEvent
{
    public const string Expression = "expression", Exception = "exception", Crash = "crash", DeviceSilent = "deviceSilent", DeviceFault = "deviceFault", Alert = "alert";
    public static readonly IReadOnlyList<string> Types = [Expression, Exception, Crash, DeviceSilent, DeviceFault, Alert];

    public string Type { get; init; } = "";
    /// <summary>expression: a <see cref="SignalExpression"/> that becomes true.</summary>
    [JsonPropertyName("expression")] public string? Condition { get; init; }
    /// <summary>exception, crash and alert: only when what happened contains this text, in any case.</summary>
    public string? Contains { get; init; }
    /// <summary>deviceSilent and deviceFault: only this device, by its whole name.</summary>
    public string? Device { get; init; }
    /// <summary>deviceFault: only this error code.</summary>
    public string? Code { get; init; }
    /// <summary>alert: only these <see cref="AlertKinds"/>; empty is all but <see cref="AlertKinds.FromPeople"/>.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Whether it comes from the alert engine.</summary>
    [JsonIgnore] public bool FromAlerts => Type is DeviceSilent or DeviceFault or Alert;

    internal bool Matches(AlertCandidate c)
    {
        bool Fact(string key, string? wanted) => wanted == null || c.Facts?.Any(f => f.Key == key && f.Value.Equals(wanted, StringComparison.OrdinalIgnoreCase)) == true;
        return Type switch
        {
            DeviceSilent => c.Kind == AlertKinds.DeviceSilent && Fact("Device", Device),
            DeviceFault => c.Kind == AlertKinds.DeviceFault && Fact("Device", Device) && Fact("Code", Code),
            Alert => (Kinds is { Count: > 0 } k ? k.Contains(c.Kind) : !AlertKinds.FromPeople.Contains(c.Kind)) && Has(c.Title + "\n" + c.Message),
            _ => false
        };
    }

    internal bool Has(string text) => Contains == null || text.Contains(Contains, StringComparison.OrdinalIgnoreCase);

    /// <summary>In words, after "When".</summary>
    public string Words()
    {
        var with = Contains == null ? "" : $" with “{Contains}” in it";
        return Type switch
        {
            Expression => $"{Condition} becomes true",
            Exception => $"the program throws an exception{with}",
            Crash => $"the program crashes{(Contains == null ? "" : $" and the reason has “{Contains}” in it")}",
            DeviceSilent => $"{Device ?? "a watched device"} stops answering",
            DeviceFault => $"{Device ?? "a device"} reports {(Code == null ? "a fault" : "fault " + Code)}",
            _ => Kinds is { Count: > 0 } k ? $"there is an alert{with} ({string.Join(", ", k.Select(x => AlertKinds.All.FirstOrDefault(a => a.Id == x).Label ?? x))})" : $"there is any alert about this slot{with}"
        };
    }
}

/// <summary>What a trigger does.</summary>
public sealed record TriggerAction
{
    public const string Script = "script", Flight = "flight", Snapshot = "snapshot", Note = "note";
    public static readonly IReadOnlyList<string> Types = [Script, Flight, Snapshot, Note];

    public string Type { get; init; } = "";
    /// <summary>script: the id of a script saved in the same slot.</summary>
    public string? ScriptId { get; init; }
    /// <summary>script: the version whoever saved the trigger was allowed to run. Set by OpenVP; a newer one isn't run until the trigger is saved again.</summary>
    public int? ScriptVersion { get; init; }
    /// <summary>note: what to write in the log.</summary>
    public string? Text { get; init; }
}

/// <summary>"When this happens, do that", for one slot. Immutable; a change is a new one.</summary>
public sealed record TriggerDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Enabled { get; init; }
    public TriggerEvent When { get; init; } = new();
    public IReadOnlyList<TriggerAction> Then { get; init; } = [];
    /// <summary>Wait this long after the event. An expression has to stay true meanwhile; other events in this time join the first.</summary>
    public int DebounceSeconds { get; init; }
    /// <summary>Do nothing for this long after a run ended.</summary>
    public int CooldownSeconds { get; init; } = 60;
    public int MaxPerHour { get; init; } = 6;
    public DateTimeOffset? Expires { get; init; }
    /// <summary>Who saved it last, and what of that person's permissions (<see cref="Security.Perm"/>, by name) the actions need. A run may do no more.</summary>
    public string By { get; init; } = "";
    /// <summary>The same, to look up whether they still may; null when it was saved before that was kept.</summary>
    public Security.Author? Author { get; init; }
    public DateTimeOffset Saved { get; init; }
    public IReadOnlyList<string> Allowed { get; init; } = [];
    /// <summary>Why OpenVP switched it off by itself.</summary>
    public string? OffReason { get; init; }
}

/// <summary>A trigger as it is sent in. What is null stays as it is.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TriggerInput
{
    public string? Name { get; init; }
    public bool? Enabled { get; init; }
    public When? When { get; init; }
    public IReadOnlyList<Do?>? Then { get; init; }
    public int? DebounceSeconds { get; init; }
    public int? CooldownSeconds { get; init; }
    public int? MaxPerHour { get; init; }
    /// <summary>A date and time; empty text takes it away.</summary>
    public string? Expires { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Throws <see cref="ArgumentException"/>, written for people.</summary>
    public static TriggerInput Read(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the trigger as a JSON object.");
        try { return e.Deserialize<TriggerInput>(Json)!; }
        catch (JsonException x) { throw new ArgumentException($"The trigger can't be read{(x.Path is { Length: > 2 } p ? $" at {p[2..]}" : "")}: an unknown property, or a value of the wrong kind."); }
    }

    /// <summary>True when all it does is switch the trigger off.</summary>
    [JsonIgnore] public bool OnlyOff => Enabled == false && this == new TriggerInput { Enabled = false };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record When(string? Type = null, string? Expression = null, string? Contains = null, string? Device = null, string? Code = null, IReadOnlyList<string?>? Kinds = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Do(string? Type = null, string? ScriptId = null, int? ScriptVersion = null, string? Text = null);

public static class TriggerOutcome { public const string Done = "done", Failed = "failed", Skipped = "skipped"; }

/// <summary>One firing, or the times in a row that nothing was done for the same reason (<see cref="Count"/>).</summary>
public sealed record TriggerFiring(DateTimeOffset Time, string TriggerId, string Name, string Event, string Outcome, IReadOnlyList<string> Results, int Count = 1, DateTimeOffset? Last = null);

/// <summary>
/// The triggers of every slot (<c>program01/triggers/triggers.json</c>) and their histories (<c>triggers/slot01.json</c> in the data folder, which no export takes along).
/// Not thread-safe for one slot: <see cref="TriggerService"/> sees to that.
/// </summary>
internal sealed class TriggerStore(string data)
{
    private sealed class DefFile { public List<TriggerDef?>? Triggers { get; set; } = new(); }
    private sealed class HistoryFile
    {
        public List<TriggerFiring?>? Firings { get; set; } = new();
        public Dictionary<string, List<DateTimeOffset>?>? Runs { get; set; }
        public Dictionary<string, DateTimeOffset>? Last { get; set; }
        public Dictionary<string, int>? Failures { get; set; }
        public List<string?>? Open { get; set; }
    }
    private const long MaxFile = 4 * 1024 * 1024;

    private string Defs(int slot) => Path.Combine(DataLayout.SlotFolder(data, slot), "triggers", "triggers.json");
    private string Past(int slot) => Path.Combine(data, "triggers", $"slot{slot:00}.json");

    /// <summary>What can be read. A damaged file is put aside and its problem returned, so that saving doesn't lose what was in it.</summary>
    public (List<TriggerDef> Triggers, string? Problem) Load(int slot)
    {
        var path = Defs(slot);
        try
        {
            if (!File.Exists(path)) return ([], null);
            if (new FileInfo(path).Length > MaxFile) throw new JsonException("too large");
            var all = JsonSerializer.Deserialize<DefFile>(File.ReadAllText(path), IntegrationFiles.Json)?.Triggers ?? [];
            var good = all.OfType<TriggerDef>().Where(TriggerRules.Sound).DistinctBy(t => t.Id).Take(TriggerRules.MaxPerSlot).ToList();
            return (good, good.Count == all.Count ? null : $"{all.Count - good.Count} saved trigger(s) of this slot can't be used and were left out.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return ([], "The file with this slot's triggers is damaged, so none is on. A copy is kept next to it as triggers.json.bad.");
        }
    }

    public void Save(int slot, IEnumerable<TriggerDef> triggers) => IntegrationFiles.Save(Defs(slot), new DefFile { Triggers = triggers.ToList<TriggerDef?>() });

    /// <summary>What happened, and what the limits count.</summary>
    /// <param name="Runs">When each trigger began a run lately, by its id.</param>
    /// <param name="Last">When its last run ended, or began when that isn't known.</param>
    /// <param name="Failures">How often each failed in a row; null when it wasn't kept.</param>
    /// <param name="Open">Those whose run was going on.</param>
    public sealed record Record(IReadOnlyList<TriggerFiring> Firings, IReadOnlyDictionary<string, List<DateTimeOffset>> Runs, IReadOnlyDictionary<string, DateTimeOffset> Last, IReadOnlyDictionary<string, int>? Failures, IReadOnlyList<string> Open);

    public Record LoadHistory(int slot)
    {
        var f = IntegrationFiles.Load<HistoryFile>(Past(slot));
        var firings = (f.Firings ?? []).Where(x => x is { TriggerId: not null, Name: not null, Event: not null, Outcome: not null, Results: not null }).Select(x => x!).Take(TriggerRules.MaxHistory).ToList();
        // Before the runs were kept by themselves the entries said when they were.
        var runs = f.Runs?.Where(r => r.Value != null).ToDictionary(r => r.Key, r => r.Value!.Take(TriggerRules.MostPerHour).ToList())
            ?? firings.Where(x => x.Outcome != TriggerOutcome.Skipped).GroupBy(x => x.TriggerId).ToDictionary(g => g.Key, g => g.Select(x => x.Time).ToList());
        return new(firings, runs, f.Last ?? runs.Where(r => r.Value.Count > 0).ToDictionary(r => r.Key, r => r.Value.Max()), f.Failures, f.Open?.OfType<string>().ToList() ?? []);
    }

    public void SaveHistory(int slot, Record r) =>
        IntegrationFiles.Save(Past(slot), new HistoryFile { Firings = r.Firings.ToList<TriggerFiring?>(), Runs = r.Runs.ToDictionary(x => x.Key, x => (List<DateTimeOffset>?)x.Value), Last = r.Last.ToDictionary(x => x.Key, x => x.Value), Failures = r.Failures?.ToDictionary(x => x.Key, x => x.Value), Open = [.. r.Open] });
}

/// <summary>What a trigger may look like.</summary>
public static class TriggerRules
{
    public const int MaxPerSlot = 20, MaxHistory = 100, MaxFailures = 3;
    public const int MaxDebounce = 3600, MinCooldown = 5, MaxCooldown = 86_400, MostPerHour = 60;

    /// <summary>Lays what was sent over a trigger and checks the result. Throws <see cref="ArgumentException"/>, written for people. Scripts are looked up by the service.</summary>
    public static TriggerDef Apply(TriggerDef old, TriggerInput input, DateTimeOffset now)
    {
        var d = old with
        {
            Name = (input.Name ?? old.Name).Trim(), Enabled = input.Enabled ?? old.Enabled, When = input.When is { } w ? Event(w) : old.When, Then = input.Then is { } t ? Actions(t) : old.Then,
            DebounceSeconds = input.DebounceSeconds ?? old.DebounceSeconds, CooldownSeconds = input.CooldownSeconds ?? old.CooldownSeconds, MaxPerHour = input.MaxPerHour ?? old.MaxPerHour,
            Expires = input.Expires == null ? old.Expires : string.IsNullOrWhiteSpace(input.Expires) ? null
                : DateTimeOffset.TryParse(input.Expires, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var x) ? x : throw new ArgumentException("\"expires\" is a date and time such as 2027-01-31T18:00.")
        };
        if (Problem(d) is { } no) throw new ArgumentException(no);
        if (d.Enabled && d.Expires <= now) throw new ArgumentException("The end date has passed. Change it or take it away, then switch the trigger on.");
        return d;
    }

    internal static bool Sound(TriggerDef d) => Scripting.ScriptStore.IsValidId(d.Id) && d.When != null && d.Then != null && d.Allowed != null && d.By != null && d.Name != null && d.Then.All(a => a != null) && Problem(d) == null;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static TriggerEvent Event(When w)
    {
        var e = new TriggerEvent { Type = w.Type ?? "", Condition = Clean(w.Expression), Contains = Clean(w.Contains), Device = Clean(w.Device), Code = Clean(w.Code), Kinds = w.Kinds?.Select(k => k ?? "").Distinct().ToList() is { Count: > 0 } k ? k : null };
        void Only(object? value, string name, params string[] types) { if (value != null && !types.Contains(e.Type)) throw new ArgumentException($"\"{name}\" goes with {string.Join(" or ", types)} only."); }
        if (!TriggerEvent.Types.Contains(e.Type)) throw new ArgumentException($"\"when\" needs a type: {string.Join(", ", TriggerEvent.Types)}.");
        Only(e.Condition, "expression", TriggerEvent.Expression);
        Only(e.Contains, "contains", TriggerEvent.Exception, TriggerEvent.Crash, TriggerEvent.Alert);
        Only(e.Device, "device", TriggerEvent.DeviceSilent, TriggerEvent.DeviceFault);
        Only(e.Code, "code", TriggerEvent.DeviceFault);
        Only(e.Kinds, "kinds", TriggerEvent.Alert);
        return e;
    }

    private static List<TriggerAction> Actions(IReadOnlyList<Do?> list) => list.Select(a => a == null ? throw new ArgumentException("An action is empty.")
        : new TriggerAction { Type = a.Type ?? "", ScriptId = a.Type == TriggerAction.Script ? Clean(a.ScriptId) : null, Text = a.Type == TriggerAction.Note ? Clean(a.Text) : null }).ToList();

    private static string? Problem(TriggerDef d)
    {
        if (d.Name.Length is 0 or > 80 || d.Name.Any(char.IsControl)) return "Give the trigger a name of 1 to 80 characters.";
        if (!TriggerEvent.Types.Contains(d.When.Type)) return "Say when it should fire.";
        if (d.When.Type == TriggerEvent.Expression && !SignalExpression.TryParse(d.When.Condition, out _, out var why)) return $"The expression: {why}";
        if (new[] { d.When.Contains, d.When.Device, d.When.Code }.Any(s => s?.Length > 200)) return "A text to look for can have at most 200 characters.";
        if (d.When.Kinds?.FirstOrDefault(k => k == AlertKinds.Test || !AlertKinds.IsKnown(k)) is { } kind) return $"“{(kind.Length > 40 ? kind[..40] : kind)}” isn't a kind of alert. There are: {string.Join(", ", AlertKinds.All.Select(a => a.Id))}.";
        if (d.Then.Count == 0) return "Say what it should do.";
        if (d.Then.FirstOrDefault(a => !TriggerAction.Types.Contains(a.Type)) != null) return $"An action needs a type: {string.Join(", ", TriggerAction.Types)}.";
        if (d.Then.Select(a => a.Type).Distinct().Count() != d.Then.Count) return "Each kind of action can be there once.";
        if (d.Then.Any(a => a.Type == TriggerAction.Script && !Scripting.ScriptStore.IsValidId(a.ScriptId))) return "Choose a script that is saved in this slot.";
        if (d.Then.Any(a => a.Type == TriggerAction.Note && (a.Text is not { Length: > 0 and <= 300 } t || t.Any(char.IsControl)))) return "The note needs a text of 1 to 300 characters, on one line.";
        if (d.DebounceSeconds is < 0 or > MaxDebounce) return $"The wait before it acts is 0 to {MaxDebounce} seconds.";
        if (d.CooldownSeconds is < MinCooldown or > MaxCooldown) return $"The pause after a run is {MinCooldown} to {MaxCooldown} seconds.";
        if (d.MaxPerHour is < 1 or > MostPerHour) return $"It can run 1 to {MostPerHour} times an hour.";
        return null;
    }
}
