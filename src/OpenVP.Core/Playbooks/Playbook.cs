using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Playbooks;

/// <summary>A playbook that couldn't be read or has problems. <see cref="Problems"/> lists every one that was found.</summary>
public sealed class PlaybookFormatException(string message, IReadOnlyList<PlaybookProblem>? problems = null) : Exception(message)
{
    public IReadOnlyList<PlaybookProblem> Problems { get; } = problems ?? [new PlaybookProblem(null, message)];
}

/// <summary>Who a step is for, in order: a technician can also do what a user can, a programmer everything.</summary>
public enum PlaybookAudience { User, Technician, Programmer }

/// <summary>Who an action may be run for. <see cref="Automatic"/> (nobody present) is never implied by the others.</summary>
[Flags]
public enum PlaybookApproval { None = 0, User = 1, Technician = 2, Automatic = 4 }

/// <summary>How much an action can disturb the room: low (a button press people make anyway), medium (interrupts what is on), high (ends a meeting or needs someone to put it right).</summary>
public enum PlaybookRisk { Low, Medium, High }

public enum PlaybookResult { Fixed, NotFixed, Escalate }

/// <summary>The names people pick a symptom by. A playbook may also use its own (lower-case words joined with -).</summary>
public static class PlaybookSymptoms
{
    public const string NoPicture = "no-picture", NoSound = "no-sound", CantBeHeard = "cant-be-heard", CantShare = "cant-share", NoControl = "no-control",
        PanelOffline = "panel-offline", DeviceNotAnswering = "device-not-answering", WontTurnOn = "wont-turn-on", ProgramStopped = "program-stopped";

    public static readonly (string Id, string Label)[] All =
    [
        (NoPicture, "There's no picture"),
        (NoSound, "There's no sound"),
        (CantBeHeard, "The other side can't hear us"),
        (CantShare, "My laptop won't share"),
        (NoControl, "The buttons do nothing"),
        (PanelOffline, "The touch panel is blank or offline"),
        (DeviceNotAnswering, "A device isn't answering"),
        (WontTurnOn, "The room won't turn on"),
        (ProgramStopped, "The room's program has stopped"),
    ];

    /// <summary>The ones to offer someone in the room: the other two aren't things a person there sees.</summary>
    public static readonly (string Id, string Label)[] ForPeople = [.. All.Where(s => s.Id is not (DeviceNotAnswering or ProgramStopped))];
}

/// <summary>
/// What a playbook is for. Device kinds, maker, model and room types say <b>where</b> it fits: everything that is given has to fit. Symptoms, alert kinds and
/// failed tests say <b>why</b> someone would open it: one of them is enough. Maker, model and test names may use * and ?.
/// </summary>
public sealed record PlaybookScope
{
    public IReadOnlyList<string> Symptoms { get; init; } = [];
    public IReadOnlyList<string> AlertKinds { get; init; } = [];
    public IReadOnlyList<string> FailedTests { get; init; } = [];
    public IReadOnlyList<string> DeviceKinds { get; init; } = [];
    public IReadOnlyList<string> RoomTypes { get; init; } = [];
    public string? Maker { get; init; }
    public string? Model { get; init; }

    internal bool SaysWhy => Symptoms.Count + AlertKinds.Count + FailedTests.Count > 0;
    internal bool SaysWhere => DeviceKinds.Count + RoomTypes.Count > 0 || Maker != null || Model != null;
}

/// <summary>One answer to a question and the step it leads to.</summary>
public sealed record PlaybookAnswer(string Id, string Text, string Next);

/// <summary>What an act step does: <c>press</c> a button, <c>set</c> a control to a value, <c>show</c> the test picture (select its source, see <see cref="TestPictures"/>), <c>restart</c> the room's program, <c>reconnect</c> a watched device, or <c>power-cycle</c> a device (docs/power-cycle.md).</summary>
public sealed record PlaybookAction
{
    public const string Press = "press", Set = "set", Show = "show", Restart = "restart", PowerCycle = "power-cycle", Reconnect = "reconnect";
    public const int DefaultHoldMs = 200, MaxHoldMs = 10_000;
    public static readonly string[] Kinds = [Press, Set, Show, Restart, PowerCycle, Reconnect];

    public string Do { get; init; } = Press;
    /// <summary>A control id, label or signal name, or a named signal (<c>@display.power-on</c>). For reconnect and power-cycle the device: its name, or <c>@device</c> for the one the fault is about. Null for show and restart.</summary>
    public string? Control { get; init; }
    public string? Value { get; init; }
    public int HoldMs { get; init; } = DefaultHoldMs;

    /// <summary>The action that carries out one step of a room model's plan.</summary>
    public static PlaybookAction For(Rooms.RoomStep step) => step.Do == Rooms.RoomValue.Pulse ? new() { Do = Press, Control = step.Signal }
        : new() { Do = Set, Control = step.Signal, Value = step.Value is bool b ? (b ? "1" : "0") : Convert.ToString(step.Value, System.Globalization.CultureInfo.InvariantCulture) };
}

/// <summary>Base of the step kinds. <see cref="Text"/> is what is shown to the person.</summary>
public abstract record PlaybookStep
{
    public string Id { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>The kind as written in the file: say, ask, check, act or end.</summary>
    public abstract string Kind { get; }
    /// <summary>Every step this one can lead to, with the property that says so.</summary>
    internal abstract IEnumerable<(string Property, string Target)> Targets();
}

/// <summary>An instruction for a person.</summary>
public sealed record SayStep : PlaybookStep
{
    public override string Kind => "say";
    public PlaybookAudience Audience { get; init; }
    /// <summary>The id of a photo to show with it (never a path; who shows the step looks the id up).</summary>
    public string? Photo { get; init; }
    /// <summary>The step is about the test picture page: whoever shows the step gives its address with it.</summary>
    public bool TestPicture { get; init; }
    public string Next { get; init; } = "";
    /// <summary>Where to go when the caller isn't in the audience. Null ends the session as escalated.</summary>
    public string? IfNotAudience { get; init; }
    internal override IEnumerable<(string, string)> Targets()
    {
        yield return ("next", Next);
        if (IfNotAudience != null) yield return ("ifNotAudience", IfNotAudience);
    }
}

/// <summary>A question whose answers lead to different steps.</summary>
public sealed record AskStep : PlaybookStep
{
    public override string Kind => "ask";
    public PlaybookAudience Audience { get; init; }
    public string? Photo { get; init; }
    public bool TestPicture { get; init; }
    public IReadOnlyList<PlaybookAnswer> Answers { get; init; } = [];
    public string? IfNotAudience { get; init; }
    /// <summary>Move on to <see cref="OnTimeout"/> when nobody has answered for this long.</summary>
    public int? TimeoutSeconds { get; init; }
    public string? OnTimeout { get; init; }
    internal override IEnumerable<(string, string)> Targets()
    {
        foreach (var a in Answers) yield return ($"answer \"{a.Id}\"", a.Next);
        if (IfNotAudience != null) yield return ("ifNotAudience", IfNotAudience);
        if (OnTimeout != null) yield return ("onTimeout", OnTimeout);
    }
}

/// <summary>Something OpenVP checks by itself: a condition over signals that has to become true in time.</summary>
public sealed record CheckStep : PlaybookStep
{
    public override string Kind => "check";
    public required SignalExpression Condition { get; init; }
    public int WithinSeconds { get; init; }
    public string OnPass { get; init; } = "";
    public string OnFail { get; init; } = "";
    /// <summary>Where to go when it can't be checked: this room has no such signal. Null goes to <see cref="OnFail"/>.</summary>
    public string? OnUnavailable { get; init; }
    internal override IEnumerable<(string, string)> Targets()
    {
        yield return ("onPass", OnPass);
        yield return ("onFail", OnFail);
        if (OnUnavailable != null) yield return ("onUnavailable", OnUnavailable);
    }
}

/// <summary>Something OpenVP does to the room.</summary>
public sealed record ActStep : PlaybookStep
{
    public override string Kind => "act";
    public PlaybookAction Action { get; init; } = new();
    public PlaybookRisk Risk { get; init; }
    public PlaybookApproval ApprovedFor { get; init; }
    public string OnPass { get; init; } = "";
    public string OnFail { get; init; } = "";
    /// <summary>Where to go when it wasn't tried: the room has no such control, the caller isn't approved, the slot is locked, or the person said no. Null goes to <see cref="OnFail"/>.</summary>
    public string? OnUnavailable { get; init; }
    internal override IEnumerable<(string, string)> Targets()
    {
        yield return ("onPass", OnPass);
        yield return ("onFail", OnFail);
        if (OnUnavailable != null) yield return ("onUnavailable", OnUnavailable);
    }
}

/// <summary>Where a playbook finishes, and how.</summary>
public sealed record EndStep : PlaybookStep
{
    public override string Kind => "end";
    public PlaybookResult Result { get; init; }
    internal override IEnumerable<(string, string)> Targets() => [];
}

/// <summary>
/// How to fix one known fault: what it is for, and the steps, for the person in the room, the technician on site and the programmer. Read from and written
/// to JSON (see docs/playbooks.md); a <see cref="Playbook"/> that came out of <see cref="Parse"/> has passed <see cref="PlaybookValidator"/>. Immutable.
/// </summary>
public sealed record Playbook
{
    public const int MaxBytes = 256 * 1024, MaxSteps = 100, MaxAnswers = 12, MaxTitle = 120, MaxText = 1000, MaxListItems = 50, MaxPattern = 100, MaxWithinSeconds = 600;

    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Version { get; init; } = 1;
    public string? Description { get; init; }
    /// <summary>False keeps the playbook in the store but never offers or starts it.</summary>
    public bool Enabled { get; init; } = true;
    public PlaybookScope AppliesTo { get; init; } = new();
    /// <summary>A condition over the slot's signals that has to be true for the playbook to be offered.</summary>
    public SignalExpression? When { get; init; }
    public IReadOnlyList<PlaybookStep> Steps { get; init; } = [];

    public PlaybookStep? Step(string? id) => Steps.FirstOrDefault(s => s.Id == id);

    private static readonly Regex IdRe = new(@"^[a-z0-9](?:[a-z0-9-]{0,62}[a-z0-9])?\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Reserved = new(["con", "prn", "aux", "nul", .. Enumerable.Range(0, 10).SelectMany(i => new[] { "com" + i, "lpt" + i })], StringComparer.Ordinal);

    /// <summary>Playbook, step, answer and photo ids: 1 to 64 lower-case letters, digits and dashes. Safe as a file name everywhere.</summary>
    public static bool IsValidId(string? id) => id != null && IdRe.IsMatch(id) && !Reserved.Contains(id);

    // ------------------------------------------------------------------ reading

    private static readonly JsonDocumentOptions DocOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 16 };

    /// <summary>Reads and checks a playbook. Throws <see cref="PlaybookFormatException"/> with every problem found.</summary>
    public static Playbook Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json ?? "") > MaxBytes) throw new PlaybookFormatException($"The playbook is too large ({MaxBytes / 1024} KB at most).");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json ?? "", DocOptions); }
        catch (JsonException e) { throw new PlaybookFormatException($"The playbook isn't valid JSON: {e.Message}"); }
        using (doc)
        {
            var r = new Reader();
            var pb = r.Playbook(doc.RootElement);
            // Checking where steps lead makes no sense while a step couldn't be read.
            var problems = r.Problems.Count > 0 ? r.Problems : PlaybookValidator.Validate(pb);
            if (problems.Count > 0)
                throw new PlaybookFormatException("The playbook has problems:\n" + string.Join("\n", problems.Take(20)) + (problems.Count > 20 ? $"\n… and {problems.Count - 20} more" : ""), problems);
            return pb;
        }
    }

    private sealed class Reader
    {
        public List<PlaybookProblem> Problems { get; } = new();
        private string? _step;

        private void Bad(string message) => Problems.Add(new PlaybookProblem(_step, message));

        private static readonly Dictionary<string, string[]> StepKeys = new(StringComparer.Ordinal)
        {
            ["say"] = ["audience", "photo", "testPicture", "next", "ifNotAudience"],
            ["ask"] = ["audience", "photo", "testPicture", "answers", "ifNotAudience", "timeoutSeconds", "onTimeout"],
            ["check"] = ["condition", "withinSeconds", "onPass", "onFail", "onUnavailable"],
            ["act"] = ["do", "control", "value", "holdMs", "risk", "approvedFor", "onPass", "onFail", "onUnavailable"],
            ["end"] = ["result"],
        };

        private void Keys(JsonElement e, string where, params string[] allowed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject())
            {
                if (!allowed.Contains(p.Name)) Bad($"Unknown property \"{p.Name}\" in {where}. Allowed: {string.Join(", ", allowed.Where(a => a != "$schema"))}.");
                else if (!seen.Add(p.Name)) Bad($"\"{p.Name}\" is there twice in {where}.");
            }
        }

        private static bool Get(JsonElement e, string key, out JsonElement v) => e.TryGetProperty(key, out v) && v.ValueKind != JsonValueKind.Null;

        private string? Str(JsonElement e, string key)
        {
            if (!Get(e, key, out var v)) return null;
            if (v.ValueKind == JsonValueKind.String) return v.GetString()!.Trim();
            Bad($"\"{key}\" must be text.");
            return null;
        }

        private string Need(JsonElement e, string key)
        {
            var s = Str(e, key);
            if (string.IsNullOrEmpty(s) && !(Get(e, key, out var v) && v.ValueKind != JsonValueKind.String)) Bad($"\"{key}\" is missing.");
            return s ?? "";
        }

        private int? Int(JsonElement e, string key, int min, int max)
        {
            if (!Get(e, key, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= min && n <= max) return n;
            Bad($"\"{key}\" must be a whole number from {min} to {max}.");
            return null;
        }

        private bool Flag(JsonElement e, string key, bool fallback)
        {
            if (!Get(e, key, out var v)) return fallback;
            if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
            Bad($"\"{key}\" must be true or false.");
            return fallback;
        }

        private IReadOnlyList<string> List(JsonElement e, string key)
        {
            if (!Get(e, key, out var v)) return [];
            if (v.ValueKind == JsonValueKind.String) return [v.GetString()!.Trim()];
            if (v.ValueKind == JsonValueKind.Array && v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String)) return v.EnumerateArray().Select(x => x.GetString()!.Trim()).ToList();
            Bad($"\"{key}\" must be a list of texts.");
            return [];
        }

        private SignalExpression? Expr(JsonElement e, string key)
        {
            var t = Str(e, key);
            if (t == null) return null;
            if (SignalExpression.TryParse(t, out var x, out var error)) return x;
            Bad($"\"{key}\" can't be read: {error}");
            return null;
        }

        private T Pick<T>(JsonElement e, string key, T fallback, bool required, params (string Name, T Value)[] options)
        {
            var s = Str(e, key);
            if (s == null) { if (required && !Get(e, key, out _)) Bad($"\"{key}\" is missing. Choose {Names()}."); return fallback; }
            foreach (var o in options) if (o.Name == s) return o.Value;
            Bad($"\"{key}\" can't be \"{s}\". Choose {Names()}.");
            return fallback;
            string Names() => string.Join(", ", options.Select(o => o.Name));
        }

        public Playbook Playbook(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) { Bad("A playbook is a JSON object with \"id\", \"title\", \"appliesTo\" and \"steps\"."); return new Playbook(); }
            Keys(e, "the playbook", "$schema", "id", "title", "version", "description", "enabled", "appliesTo", "when", "steps");
            var enabled = Flag(e, "enabled", true);
            var scope = new PlaybookScope();
            if (Get(e, "appliesTo", out var a))
            {
                if (a.ValueKind != JsonValueKind.Object) Bad("\"appliesTo\" must be an object.");
                else
                {
                    Keys(a, "\"appliesTo\"", "symptoms", "alertKinds", "failedTests", "deviceKinds", "roomTypes", "maker", "model");
                    scope = new PlaybookScope
                    {
                        Symptoms = List(a, "symptoms"), AlertKinds = List(a, "alertKinds"), FailedTests = List(a, "failedTests"), DeviceKinds = List(a, "deviceKinds"),
                        RoomTypes = List(a, "roomTypes"), Maker = Str(a, "maker"), Model = Str(a, "model")
                    };
                }
            }
            var steps = new List<PlaybookStep>();
            if (!Get(e, "steps", out var st) || st.ValueKind != JsonValueKind.Array) Bad("The playbook needs \"steps\": a list of steps.");
            else if (st.GetArrayLength() > MaxSteps) Bad($"A playbook can have at most {MaxSteps} steps.");
            else
            {
                var all = st.EnumerateArray().ToList();
                for (var i = 0; i < all.Count; i++)
                {
                    _step = $"step {i + 1}";
                    if (all[i].ValueKind != JsonValueKind.Object) { Bad("A step is an object with \"id\", \"kind\" and \"text\"."); continue; }
                    // Leaving out "next" means the following step in the list.
                    var following = i + 1 < all.Count && all[i + 1].ValueKind == JsonValueKind.Object && all[i + 1].TryGetProperty("id", out var ni) && ni.ValueKind == JsonValueKind.String ? ni.GetString()!.Trim() : null;
                    if (Step(all[i], following) is { } s) steps.Add(s);
                }
                _step = null;
            }
            return new Playbook
            {
                Id = Need(e, "id"), Title = Need(e, "title"), Version = Int(e, "version", 1, int.MaxValue - 1) ?? 1, Description = Str(e, "description"), Enabled = enabled,
                AppliesTo = scope, When = Expr(e, "when"), Steps = steps
            };
        }

        private PlaybookStep? Step(JsonElement e, string? following)
        {
            var id = Need(e, "id");
            if (id.Length > 0) _step = id;
            var kind = Need(e, "kind");
            if (kind.Length == 0) return null;
            if (!StepKeys.TryGetValue(kind, out var keys)) { Bad($"\"kind\" can't be \"{kind}\". Choose {string.Join(", ", StepKeys.Keys)}."); return null; }
            Keys(e, $"a \"{kind}\" step", ["id", "kind", "text", .. keys]);
            var text = Need(e, "text");
            string Go(string key)
            {
                var t = Str(e, key) ?? following;
                if (t == null) Bad($"The last step needs \"{key}\", or put an \"end\" step after it.");
                return t ?? "";
            }
            PlaybookAudience Audience() => Pick(e, "audience", PlaybookAudience.User, false,
                ("user", PlaybookAudience.User), ("technician", PlaybookAudience.Technician), ("programmer", PlaybookAudience.Programmer));
            void NeedBranch()
            {
                if (!Get(e, "onPass", out _) && !Get(e, "onFail", out _)) Bad("Say where it goes with \"onPass\" or \"onFail\" (or both): otherwise success and failure lead to the same step.");
            }
            switch (kind)
            {
                case "say":
                    return new SayStep { Id = id, Text = text, Audience = Audience(), Photo = Str(e, "photo"), TestPicture = Flag(e, "testPicture", false), Next = Go("next"), IfNotAudience = Str(e, "ifNotAudience") };
                case "ask":
                {
                    var answers = new List<PlaybookAnswer>();
                    if (!Get(e, "answers", out var list) || list.ValueKind != JsonValueKind.Array) Bad("A question needs \"answers\": a list of { \"id\", \"text\", \"next\" }.");
                    else
                        foreach (var a in list.EnumerateArray())
                        {
                            if (a.ValueKind != JsonValueKind.Object) { Bad("An answer is an object with \"id\", \"text\" and \"next\"."); continue; }
                            Keys(a, "an answer", "id", "text", "next");
                            var next = Str(a, "next") ?? following;
                            if (next == null) Bad("An answer of the last step needs \"next\".");
                            answers.Add(new PlaybookAnswer(Need(a, "id"), Need(a, "text"), next ?? ""));
                        }
                    return new AskStep
                    {
                        Id = id, Text = text, Audience = Audience(), Photo = Str(e, "photo"), TestPicture = Flag(e, "testPicture", false), Answers = answers, IfNotAudience = Str(e, "ifNotAudience"),
                        TimeoutSeconds = Int(e, "timeoutSeconds", 5, 3600), OnTimeout = Str(e, "onTimeout")
                    };
                }
                case "check":
                {
                    NeedBranch();
                    if (!Get(e, "condition", out _)) Bad("\"condition\" is missing.");
                    var c = Expr(e, "condition");
                    if (!Get(e, "withinSeconds", out _)) Bad("\"withinSeconds\" is missing: how long to wait for it to become true (0 looks once).");
                    var within = Int(e, "withinSeconds", 0, MaxWithinSeconds) ?? 0;
                    string pass = Go("onPass"), fail = Go("onFail");
                    var un = Str(e, "onUnavailable");
                    return c == null ? null : new CheckStep { Id = id, Text = text, Condition = c, WithinSeconds = within, OnPass = pass, OnFail = fail, OnUnavailable = un };
                }
                case "act":
                    NeedBranch();
                    return new ActStep
                    {
                        Id = id, Text = text,
                        Action = new PlaybookAction
                        {
                            Do = Pick(e, "do", PlaybookAction.Press, true, PlaybookAction.Kinds.Select(k => (k, k)).ToArray()), Control = Str(e, "control"), Value = Value(e),
                            HoldMs = Int(e, "holdMs", 1, PlaybookAction.MaxHoldMs) ?? PlaybookAction.DefaultHoldMs
                        },
                        Risk = Pick(e, "risk", PlaybookRisk.High, true, ("low", PlaybookRisk.Low), ("medium", PlaybookRisk.Medium), ("high", PlaybookRisk.High)),
                        ApprovedFor = Approval(e), OnPass = Go("onPass"), OnFail = Go("onFail"), OnUnavailable = Str(e, "onUnavailable")
                    };
                default:
                    return new EndStep
                    {
                        Id = id, Text = text,
                        Result = Pick(e, "result", PlaybookResult.Escalate, true, ("fixed", PlaybookResult.Fixed), ("not-fixed", PlaybookResult.NotFixed), ("escalate", PlaybookResult.Escalate))
                    };
            }
        }

        /// <summary>true, 5, "50%": as the text a control's value is parsed from. Not trimmed: spaces may matter to a text control.</summary>
        private string? Value(JsonElement e)
        {
            if (!Get(e, "value", out var v)) return null;
            if (Testing.TestStepArgs.ValueText(v) is { } t) return t;
            Bad("\"value\" must be true or false, a number or text.");
            return null;
        }

        private PlaybookApproval Approval(JsonElement e)
        {
            const string Choices = "Choose one or more of user, technician, automatic.";
            if (!Get(e, "approvedFor", out _)) { Bad("\"approvedFor\" is missing: who OpenVP may do this for. " + Choices); return PlaybookApproval.None; }
            var r = PlaybookApproval.None;
            var list = List(e, "approvedFor");
            foreach (var s in list)
                switch (s)
                {
                    case "user": r |= PlaybookApproval.User; break;
                    case "technician": r |= PlaybookApproval.Technician; break;
                    case "automatic": r |= PlaybookApproval.Automatic; break;
                    default: Bad($"\"approvedFor\" can't have \"{s}\". {Choices}"); break;
                }
            if (list.Count == 0) Bad("\"approvedFor\" is empty. " + Choices);
            return r;
        }
    }

    // ------------------------------------------------------------------ writing

    /// <summary>The playbook as JSON that <see cref="Parse"/> reads back to the same playbook. Every branch is written out.</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("id", Id);
            w.WriteString("title", Title);
            w.WriteNumber("version", Version);
            Opt(w, "description", Description);
            if (!Enabled) w.WriteBoolean("enabled", false);
            w.WriteStartObject("appliesTo");
            Many(w, "symptoms", AppliesTo.Symptoms);
            Many(w, "alertKinds", AppliesTo.AlertKinds);
            Many(w, "failedTests", AppliesTo.FailedTests);
            Many(w, "deviceKinds", AppliesTo.DeviceKinds);
            Many(w, "roomTypes", AppliesTo.RoomTypes);
            Opt(w, "maker", AppliesTo.Maker);
            Opt(w, "model", AppliesTo.Model);
            w.WriteEndObject();
            Opt(w, "when", When?.Text);
            w.WriteStartArray("steps");
            foreach (var s in Steps) Write(w, s);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void Opt(Utf8JsonWriter w, string key, string? v) { if (v != null) w.WriteString(key, v); }

    private static void Many(Utf8JsonWriter w, string key, IReadOnlyList<string> v)
    {
        if (v.Count == 0) return;
        w.WriteStartArray(key);
        foreach (var s in v) w.WriteStringValue(s);
        w.WriteEndArray();
    }

    private static void Write(Utf8JsonWriter w, PlaybookStep step)
    {
        w.WriteStartObject();
        w.WriteString("id", step.Id);
        w.WriteString("kind", step.Kind);
        w.WriteString("text", step.Text);
        switch (step)
        {
            case SayStep s:
                w.WriteString("audience", Name(s.Audience));
                Opt(w, "photo", s.Photo);
                if (s.TestPicture) w.WriteBoolean("testPicture", true);
                w.WriteString("next", s.Next);
                Opt(w, "ifNotAudience", s.IfNotAudience);
                break;
            case AskStep s:
                w.WriteString("audience", Name(s.Audience));
                Opt(w, "photo", s.Photo);
                if (s.TestPicture) w.WriteBoolean("testPicture", true);
                w.WriteStartArray("answers");
                foreach (var a in s.Answers)
                {
                    w.WriteStartObject();
                    w.WriteString("id", a.Id); w.WriteString("text", a.Text); w.WriteString("next", a.Next);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                Opt(w, "ifNotAudience", s.IfNotAudience);
                if (s.TimeoutSeconds is { } t) w.WriteNumber("timeoutSeconds", t);
                Opt(w, "onTimeout", s.OnTimeout);
                break;
            case CheckStep s:
                w.WriteString("condition", s.Condition.Text);
                w.WriteNumber("withinSeconds", s.WithinSeconds);
                Branches(w, s.OnPass, s.OnFail, s.OnUnavailable);
                break;
            case ActStep s:
                w.WriteString("do", s.Action.Do);
                Opt(w, "control", s.Action.Control);
                Opt(w, "value", s.Action.Value);
                if (s.Action.Do == PlaybookAction.Press && s.Action.HoldMs != PlaybookAction.DefaultHoldMs) w.WriteNumber("holdMs", s.Action.HoldMs);
                w.WriteString("risk", Name(s.Risk));
                Many(w, "approvedFor", Names(s.ApprovedFor));
                Branches(w, s.OnPass, s.OnFail, s.OnUnavailable);
                break;
            case EndStep s:
                w.WriteString("result", Name(s.Result));
                break;
        }
        w.WriteEndObject();
    }

    private static void Branches(Utf8JsonWriter w, string pass, string fail, string? unavailable)
    {
        w.WriteString("onPass", pass);
        w.WriteString("onFail", fail);
        Opt(w, "onUnavailable", unavailable);
    }

    public static string Name(PlaybookAudience a) => a.ToString().ToLowerInvariant();
    public static string Name(PlaybookRisk r) => r.ToString().ToLowerInvariant();
    public static string Name(PlaybookResult r) => r == PlaybookResult.NotFixed ? "not-fixed" : r.ToString().ToLowerInvariant();
    public static IReadOnlyList<string> Names(PlaybookApproval a) =>
        new[] { PlaybookApproval.User, PlaybookApproval.Technician, PlaybookApproval.Automatic }.Where(x => a.HasFlag(x)).Select(x => x.ToString().ToLowerInvariant()).ToList();
}
