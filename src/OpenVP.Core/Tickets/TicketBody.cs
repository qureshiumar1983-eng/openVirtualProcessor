using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Tickets;

/// <summary>
/// What is sent about a ticket: the standard JSON, or a template with <c>{{names}}</c>. A template is filled in as JSON, never as text, so nothing in a room's
/// name or a note can change its shape.
/// </summary>
public static class TicketBody
{
    public const string AiLabel = "Likely cause, written by an AI assistant and not checked by a person";
    public const int MaxTemplate = 16 * 1024;

    private static readonly Regex Name = new(@"\{\{\s*([A-Za-z]+)\s*\}\}", RegexOptions.CultureInvariant);
    // Starts with a letter or digit, so it is never "..", and holds nothing that means something in an address before it is escaped.
    private static readonly Regex ExternalId = new(@"^[A-Za-z0-9][A-Za-z0-9_.:#-]{0,99}\z", RegexOptions.CultureInvariant);

    /// <summary>Every name a template may use.</summary>
    public static readonly string[] Names =
    [
        "event", "ticket", "externalId", "status", "title", "text", "room", "slot", "program", "reason", "failures", "firstFailed", "lastFailed", "check",
        "report", "run", "capture", "playbook", "playbookId", "nextStep", "likelyCause", "resolution", "host", "time"
    ];

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1)] + "…";

    /// <summary>The address of a run's report: whole when the console's address is known, else only its path.</summary>
    public static string ReportOf(Ticket t, TicketRun run, string? console) => $"{console}/api/slots/{t.Slot}/reports/{run.Id}";

    /// <summary>The ticket in words, for a description or a note.</summary>
    public static string Text(string evt, Ticket t, string? console, TimeZoneInfo zone)
    {
        string At(DateTimeOffset x) => TimeZoneInfo.ConvertTime(x, zone).ToString("yyyy-MM-dd HH:mm");
        var sb = new StringBuilder();
        if (evt == TicketRequest.ResolveEvent) return sb.Append($"{t.Room} (slot {t.Slot}): {t.Resolution}").ToString();
        sb.Append($"Room: {t.Room} (slot {t.Slot})\nWhat is wrong: {t.Reason}\nFailed {(t.Failures == 1 ? "once" : $"{t.Failures} times")}, first {At(t.FirstFailed)}, last {At(t.LastFailed)}");
        if (t.NextStep != null) sb.Append($"\nWhat to do: {t.NextStep}");
        if (t.PlaybookTitle != null) sb.Append($"\nGuided fix: {t.PlaybookTitle} (Monitor, Fix a problem)");
        if (t.Runs.Count > 0) sb.Append($"\nEvidence: {ReportOf(t, t.Runs[^1], console)}");
        if (t.Capture != null) sb.Append($"\nFlight recorder capture: {t.Capture}");
        if (t.Problems.Count > 0) sb.Append($"\nReported by people in the room: {string.Join(", ", t.Problems)}");
        if (t.Cause != null) sb.Append($"\n{AiLabel}: {t.Cause.Text}");
        return sb.ToString();
    }

    public static JsonObject Standard(string evt, Ticket t, string? console, string host, DateTimeOffset now, TimeZoneInfo zone)
    {
        var o = new JsonObject
        {
            ["event"] = "ticket." + evt, ["time"] = now.ToString("O"), ["ticket"] = t.Id, ["externalId"] = t.ExternalId, ["status"] = t.Status, ["title"] = t.Title, ["text"] = Text(evt, t, console, zone),
            ["room"] = t.Room, ["slot"] = t.Slot, ["program"] = t.Program, ["reason"] = t.Reason, ["failures"] = t.Failures, ["firstFailed"] = t.FirstFailed.ToString("O"), ["lastFailed"] = t.LastFailed.ToString("O"),
            ["checks"] = new JsonArray(t.Checks.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["kind"] = c.Kind }).ToArray()),
            ["evidence"] = new JsonObject
            {
                ["runs"] = new JsonArray(t.Runs.Select(r => (JsonNode)new JsonObject { ["id"] = r.Id, ["check"] = r.Check, ["time"] = r.Time.ToString("O"), ["report"] = ReportOf(t, r, console) }).ToArray()),
                ["flightCapture"] = t.Capture, ["problemReports"] = new JsonArray(t.Problems.Select(p => (JsonNode)p).ToArray())
            },
            ["nextStep"] = t.NextStep, ["playbook"] = t.PlaybookId == null ? null : new JsonObject { ["id"] = t.PlaybookId, ["title"] = t.PlaybookTitle },
            ["likelyCause"] = t.Cause == null ? null : new JsonObject { ["text"] = t.Cause.Text, ["aiWritten"] = true, ["label"] = AiLabel, ["by"] = t.Cause.By, ["time"] = t.Cause.Time.ToString("O") },
            ["resolution"] = t.Resolution, ["host"] = host
        };
        return o;
    }

    /// <summary>The body for this event: the template's, or the standard one.</summary>
    public static byte[] Build(TicketRequest? request, string evt, Ticket t, string? console, string host, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (request?.Body is not { } template) return JsonSerializer.SerializeToUtf8Bytes(Standard(evt, t, console, host, now, zone));
        JsonNode? Value(string name) => name switch
        {
            "event" => "ticket." + evt, "ticket" => t.Id, "externalId" => t.ExternalId, "status" => t.Status, "title" => t.Title, "text" => Text(evt, t, console, zone), "room" => t.Room, "slot" => t.Slot, "program" => t.Program,
            "reason" => t.Reason, "failures" => t.Failures, "firstFailed" => t.FirstFailed.ToString("O"), "lastFailed" => t.LastFailed.ToString("O"), "check" => t.Checks.Count > 0 ? t.Checks[^1].Name : null,
            "report" => t.Runs.Count > 0 ? ReportOf(t, t.Runs[^1], console) : null, "run" => t.Runs.Count > 0 ? t.Runs[^1].Id : null, "capture" => t.Capture, "playbook" => t.PlaybookTitle, "playbookId" => t.PlaybookId,
            "nextStep" => t.NextStep, "likelyCause" => t.Cause == null ? null : $"{AiLabel}: {t.Cause.Text}", "resolution" => t.Resolution, "host" => host, "time" => now.ToString("O"), _ => null
        };
        JsonNode? Fill(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => new JsonObject(e.EnumerateObject().GroupBy(p => p.Name).Select(g => KeyValuePair.Create(g.Key, Fill(g.Last().Value)))),
            JsonValueKind.Array => new JsonArray(e.EnumerateArray().Select(Fill).ToArray()),
            JsonValueKind.String => e.GetString() is var s && Name.Match(s!) is { Success: true } m && m.Length == s!.Length ? Value(m.Groups[1].Value) : Name.Replace(s!, x => Value(x.Groups[1].Value)?.ToString() ?? ""),
            _ => JsonNode.Parse(e.GetRawText())
        };
        return Encoding.UTF8.GetBytes(Fill(template)?.ToJsonString() ?? "null");
    }

    /// <summary>The address with the event's path. Throws <see cref="InvalidOperationException"/> when it needs a ticket number and there is none.</summary>
    public static string Address(string address, TicketRequest? request, Ticket t)
    {
        if (request is not { Path.Length: > 0 }) return address;
        if (t.ExternalId == null && Name.Matches(request.Path).Any(m => m.Groups[1].Value == "externalId"))
            throw new InvalidOperationException("The ticket system didn't say which number it gave the ticket, so it can't be sent changes. Check where the answer has the number.");
        var u = new Uri(address);
        var path = Name.Replace(request.Path, m => Uri.EscapeDataString(m.Groups[1].Value == "externalId" ? t.ExternalId! : t.Id));
        return $"{u.GetLeftPart(UriPartial.Authority)}{u.AbsolutePath.TrimEnd('/')}{path}{u.Query}";
    }

    /// <summary>The new ticket's number in the ticket system's answer, or null. The answer is only looked at for this.</summary>
    public static string? IdIn(string? answer, string field)
    {
        if (string.IsNullOrWhiteSpace(answer)) return null;
        try
        {
            using var d = JsonDocument.Parse(answer);
            var e = d.RootElement;
            foreach (var part in field.Split('.')) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out e)) return null;
            var id = e.ValueKind switch { JsonValueKind.String => e.GetString(), JsonValueKind.Number => e.GetRawText(), _ => null };
            return id != null && ExternalId.IsMatch(id) ? id : null;
        }
        catch (JsonException) { return null; }
    }

    // ------------------------------------------------------------------ checking what an admin saves

    /// <summary>Throws <see cref="ArgumentException"/> with a plain message when a request can't work.</summary>
    public static TicketRequest Valid(string evt, TicketRequest r)
    {
        var method = (r.Method ?? "").Trim().ToUpperInvariant();
        if (method is not ("POST" or "PUT" or "PATCH")) throw new ArgumentException($"{evt}: the method is POST, PUT or PATCH.");
        var path = (r.Path ?? "").Trim();
        if (path.Length > 300 || (path.Length > 0 && !Regex.IsMatch(Name.Replace(path, "x"), @"^(/[A-Za-z0-9_.~:@!$&'()*+,;=%-]*)+\z", RegexOptions.CultureInvariant)) || path.Split('/').Any(p => p is "." or ".."))
            throw new ArgumentException($"{evt}: the path must start with a / and be the last part of an address, without ? or #.");
        foreach (Match m in Name.Matches(path))
            if (m.Groups[1].Value is not ("externalId" or "ticket")) throw new ArgumentException($"{evt}: a path can only use {{{{externalId}}}} and {{{{ticket}}}}.");
            else if (evt == TicketRequest.OpenEvent && m.Groups[1].Value == "externalId") throw new ArgumentException("open: there is no {{externalId}} before the ticket is opened.");
        var body = r.Body is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } b ? b : (JsonElement?)null;
        if (body is { } t)
        {
            if (t.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new ArgumentException($"{evt}: the body must be a JSON object or list.");
            if (t.GetRawText().Length > MaxTemplate) throw new ArgumentException($"{evt}: the body can be at most {MaxTemplate / 1024} KB.");
            Look(evt, t);
        }
        return new TicketRequest { Method = method, Path = path, Body = body?.Clone() };
    }

    private static void Look(string evt, JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Look(evt, p.Value);
        else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Look(evt, x);
        else if (e.ValueKind == JsonValueKind.String)
            foreach (Match m in Name.Matches(e.GetString()!))
                if (!Names.Contains(m.Groups[1].Value)) throw new ArgumentException($"{evt}: there is no {{{{{m.Groups[1].Value}}}}}. Use {string.Join(", ", Names)}.");
    }
}
