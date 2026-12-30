using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVP.Core.Alerts;

namespace OpenVP.Core.ErrorCodes;

/// <summary>Who can do what a fault asks for: anyone in the room, or a technician.</summary>
public enum FaultAudience { User, Technician }

/// <summary>A reply to look for. A literal must be the whole reply; <c>\r \n \t \0 \\ \xNN</c> work in it. A regular expression may match anywhere in it.</summary>
public sealed record ErrorReply
{
    public string Match { get; init; } = "";
    public bool Regex { get; init; }
    public bool IgnoreCase { get; init; }
}

/// <summary>
/// One line of a decoder table: a reply, and what it means in plain words. In <see cref="Code"/>, <see cref="Title"/>, <see cref="Meaning"/>
/// and <see cref="Action"/>, <c>{1}</c> is what the first group of the regular expression caught.
/// </summary>
public sealed record ErrorRule
{
    /// <summary>The device's own code, "ERR 04". The same code is the same fault.</summary>
    public string Code { get; init; } = "";
    public string Match { get; init; } = "";
    public bool Regex { get; init; }
    public bool IgnoreCase { get; init; }
    /// <summary>Use this rule only when no other rule fits: for "any other error number".</summary>
    public bool Fallback { get; init; }
    /// <summary>The fault in a few words: "Filter clogged".</summary>
    public string Title { get; init; } = "";
    public string Meaning { get; init; } = "";
    /// <summary>What to do about it: "Clean the filter."</summary>
    public string Action { get; init; } = "";
    public FaultAudience Audience { get; init; } = FaultAudience.Technician;
    public AlertSeverity Severity { get; init; } = AlertSeverity.Warning;
    /// <summary>False: list the fault, but raise no alert.</summary>
    public bool Alert { get; init; } = true;
    /// <summary>
    /// The replies that mean the fault is gone. When such a regular expression catches something, only faults that caught the same text are
    /// cleared. With none here and none in <see cref="ErrorTable.ClearedBy"/>, the reply is a one-off: it is noted, but never stays active.
    /// </summary>
    public IReadOnlyList<ErrorReply> ClearedBy { get; init; } = [];
}

/// <summary>A decoder table: how one kind of device spells its errors. Read-only once made; change it by saving a new one.</summary>
public sealed record ErrorTable
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>What it is for: "projector", "display".</summary>
    public string DeviceKind { get; init; } = "";
    public string Maker { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>Where the codes come from, "User manual rev. C, page 61".</summary>
    public string Notes { get; init; } = "";
    /// <summary>What ends a reply, with escapes. Empty: every piece that arrives is a whole reply.</summary>
    public IReadOnlyList<string> Terminators { get; init; } = ["\\r", "\\n"];
    public IReadOnlyList<ErrorRule> Rules { get; init; } = [];
    /// <summary>Replies that mean "no fault at all". They clear every fault of the device and are never a fault themselves.</summary>
    public IReadOnlyList<ErrorReply> ClearedBy { get; init; } = [];
}

/// <summary>What is wrong with a table (it can't be saved) and what looks odd (it can).</summary>
public sealed record ErrorTableCheck(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool Ok => Errors.Count == 0;
}

/// <summary>Reading, writing and checking decoder tables.</summary>
public static class ErrorTableFormat
{
    public const int MaxRules = 500, MaxClearedBy = 20, MaxTerminators = 5, MaxFileChars = 2_000_000;
    internal static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex IdRe = new(@"\A[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.Compiled);
    private static readonly Regex CaptureRef = new(@"\{(\d{1,3})\}", RegexOptions.Compiled);

    public static readonly JsonSerializerOptions Json = MakeJson();

    private static JsonSerializerOptions MakeJson()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return o;
    }

    public static bool IsId(string? id) => id != null && IdRe.IsMatch(id);

    public static string ToJson(ErrorTable table) => JsonSerializer.Serialize(table, Json);

    /// <summary>Reads one table. Throws <see cref="ArgumentException"/> with a plain message; it isn't checked yet (see <see cref="Check"/>).</summary>
    public static ErrorTable Parse(string json)
    {
        if (json.Length > MaxFileChars) throw new ArgumentException("The table is too big.");
        try { return Clean(JsonSerializer.Deserialize<ErrorTable>(json, Json) ?? throw new ArgumentException("The table is empty.")); }
        catch (JsonException e)
        {
            throw new ArgumentException($"The table can't be read{(string.IsNullOrEmpty(e.Path) || e.Path == "$" ? "" : $" at {e.Path}")}{(e.LineNumber is { } l ? $", line {l + 1}" : "")}. "
                + "Severity is info, warning or critical, audience is user or technician, and the rest must be the kind of value the format asks for.", e);
        }
    }

    /// <summary>Trims the texts and fills in what a file left out or set to null.</summary>
    internal static ErrorTable Clean(ErrorTable t) => t with
    {
        Id = T(t.Id).ToLowerInvariant(), Name = T(t.Name), DeviceKind = T(t.DeviceKind), Maker = T(t.Maker), Model = T(t.Model), Notes = T(t.Notes),
        Terminators = (t.Terminators ?? []).Select(x => x ?? "").ToArray(),
        ClearedBy = Clean(t.ClearedBy),
        Rules = (t.Rules ?? []).Select(r => r ?? new ErrorRule()).Select(r => r with
        {
            Code = T(r.Code), Match = r.Match ?? "", Title = T(r.Title), Meaning = T(r.Meaning), Action = T(r.Action), ClearedBy = Clean(r.ClearedBy)
        }).ToArray()
    };

    private static ErrorReply[] Clean(IReadOnlyList<ErrorReply>? list) => (list ?? []).Select(c => c ?? new ErrorReply()).Select(c => c with { Match = c.Match ?? "" }).ToArray();
    private static string T(string? s) => (s ?? "").Trim();

    /// <summary>Checks a table and lists everything that is wrong, not only the first thing. The id may be empty (the store makes one from the name).</summary>
    public static ErrorTableCheck Check(ErrorTable table)
    {
        var t = Clean(table);
        var errors = new List<string>(); var warnings = new List<string>();
        void Long(string where, string what, string s, int max) { if (s.Length > max) errors.Add($"{where}{what} can have at most {max} characters."); }

        if (t.Id.Length > 0 && !IsId(t.Id)) errors.Add("The id may only have small letters, digits and -, at most 40.");
        if (t.Name.Length == 0) errors.Add("The table needs a name.");
        Long("", "The name", t.Name, 80); Long("", "The device kind", t.DeviceKind, 40); Long("", "The maker", t.Maker, 80); Long("", "The model", t.Model, 200); Long("", "The notes", t.Notes, 2000);
        if (t.Terminators.Count > MaxTerminators) errors.Add($"At most {MaxTerminators} terminators.");
        foreach (var x in t.Terminators) CheckTerminator(x, errors);
        if (t.Rules.Count == 0) errors.Add("The table has no rules.");
        if (t.Rules.Count > MaxRules) { errors.Add($"At most {MaxRules} rules per table."); return new(errors, warnings); }

        var ends = t.Terminators.Select(SimText.Unescape).Where(x => x.Length > 0).ToArray();
        CheckReplies("The table's all-clear", t.ClearedBy, ends, errors, warnings);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var literals = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < t.Rules.Count; i++)
        {
            var r = t.Rules[i];
            var at = r.Code.Length == 0 ? $"Rule {i + 1}: " : $"Rule {i + 1} ({r.Code}): ";
            if (r.Code.Length == 0) errors.Add(at + "the code is empty.");
            else if (!codes.Add(r.Code)) errors.Add(at + "another rule has the same code. Use one rule with a regular expression that fits both replies.");
            if (r.Title.Length == 0) errors.Add(at + "the title is empty.");
            if (r.Action.Length == 0) warnings.Add(at + "it doesn't say what to do.");
            Long(at, "the code", r.Code, 60); Long(at, "the title", r.Title, 120); Long(at, "the meaning", r.Meaning, 500); Long(at, "the action", r.Action, 500);
            if (!Enum.IsDefined(r.Severity) || !Enum.IsDefined(r.Audience)) errors.Add(at + "the severity or audience isn't one there is.");
            var rx = CheckReply(at, new ErrorReply { Match = r.Match, Regex = r.Regex, IgnoreCase = r.IgnoreCase }, ends, errors, warnings);
            if (!r.Regex && r.Match.Length > 0 && !literals.Add(r.Match)) warnings.Add(at + "another rule looks for the same reply, so both faults appear.");
            var groups = rx == null ? 0 : rx.GetGroupNumbers().Max();
            if (!r.Regex || rx != null)
                foreach (Match m in CaptureRef.Matches($"{r.Code} {r.Title} {r.Meaning} {r.Action}"))
                    if (int.Parse(m.Groups[1].Value) is var n && (n == 0 || n > groups))
                        errors.Add(at + $"it uses {m.Value}, but {(groups == 0 ? "the reply it looks for catches nothing" : $"the regular expression catches only {groups}")}.");
            CheckReplies(at + "cleared by", r.ClearedBy, ends, errors, warnings);
        }
        return new(errors.Distinct().ToList(), warnings.Distinct().ToList());
    }

    internal static void CheckTerminator(string x, List<string> errors)
    {
        var u = SimText.Unescape(x);
        if (u.Length is 0 or > 8) errors.Add("A terminator must have 1 to 8 characters. For a device that has none, leave the list empty.");
    }

    private static void CheckReplies(string where, IReadOnlyList<ErrorReply> list, string[] ends, List<string> errors, List<string> warnings)
    {
        if (list.Count > MaxClearedBy) { errors.Add($"{where}: at most {MaxClearedBy} replies."); return; }
        foreach (var c in list) CheckReply(where.EndsWith(' ') ? where : where + ": ", c, ends, errors, warnings);
    }

    private static Regex? CheckReply(string at, ErrorReply r, string[] ends, List<string> errors, List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(r.Match)) { errors.Add(at + "the reply to look for is empty."); return null; }
        if (r.Match.Length > 500) { errors.Add(at + "the reply to look for can have at most 500 characters."); return null; }
        if (!r.Regex)
        {
            var lit = ErrorLines.Trim(SimText.Unescape(r.Match));
            if (lit.Length == 0) errors.Add(at + "the reply to look for is only blanks and line ends, which are cut off before matching.");
            else if (ends.Any(e => lit.Contains(e, StringComparison.Ordinal))) warnings.Add(at + "the reply to look for contains a terminator, so it never fits: replies are cut there first.");
            return null;
        }
        try
        {
            var rx = Compile(r);
            if (rx.IsMatch("")) warnings.Add(at + "the regular expression also fits nothing at all, so it may fit every reply.");
            return rx;
        }
        catch (ArgumentException e) { errors.Add(at + $"the regular expression isn't valid ({e.Message})."); return null; }
        catch (RegexMatchTimeoutException) { errors.Add(at + "the regular expression takes too long."); return null; }
    }

    internal static Regex Compile(ErrorReply r) => new(r.Match, RegexOptions.CultureInvariant | (r.IgnoreCase ? RegexOptions.IgnoreCase : 0), MatchTimeout);

    /// <summary>Fills <c>{1}</c> in with what was caught.</summary>
    internal static string Fill(string text, IReadOnlyList<string?> captures) => captures.Count == 0 || !text.Contains('{') ? text
        : CaptureRef.Replace(text, m => int.Parse(m.Groups[1].Value) is var n && n >= 1 && n <= captures.Count ? captures[n - 1] ?? "" : m.Value);
}
