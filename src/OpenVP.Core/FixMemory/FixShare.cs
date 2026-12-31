using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Alerts;
using OpenVP.Core.Community;
using OpenVP.Core.Hub;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Reports;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.FixMemory;

/// <summary>What a person at this site allowed. Everything is off until they switch it on.</summary>
/// <param name="On">Send the counts to the hub, and get the other sites' counts.</param>
/// <param name="Words">Also what people wrote about a fix, without addresses, keys and the names of rooms.</param>
/// <param name="Name">The other sites see which site the words are from.</param>
public sealed record FixSharing(bool On = false, bool Words = false, bool Name = false);

/// <summary>Somebody's words about a fix, for other sites.</summary>
/// <param name="Site">Which site, when that site allows its name.</param>
public sealed record SharedWords(string Text, string? Symptom = null, string? Kind = null, string? Maker = null, string? Model = null, string? Fix = null, string? Cause = null, bool? Worked = null, string? Site = null);

/// <summary>
/// What crosses the hub link about fixes (docs/fix-memory.md): counts, and only when a person allowed it, words. Never a slot, a room, a person, a time, a report or an address.
/// The same shape goes both ways: from a site its own, from the hub the sum of the others.
/// </summary>
/// <param name="On">False from a site that has stopped sharing: the hub then forgets what it had.</param>
/// <param name="Name">From a site: whether the others may see its name with the words.</param>
/// <param name="Sites">From the hub: how many other sites share.</param>
public sealed record FixShare(int V, bool On, bool Name = false, IReadOnlyList<FixRow>? Rows = null, IReadOnlyList<SharedWords>? Words = null, int Sites = 0)
{
    public const int Version = 1, MaxRows = 500, MaxWords = 100, MaxText = 300, MaxCount = 9999, MaxSites = 1000;
    /// <summary>The most incidents one site counts for at the others: of one model with one trouble, and of one trouble altogether. So no site's numbers pass for everybody's.</summary>
    public const int MaxFromSite = 50, MaxFromSiteInAll = 200;
    private static readonly Regex Port = new(@"\bCOM[- ]?\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What this site sends.</summary>
    /// <param name="incidents">One row per incident.</param>
    /// <param name="names">The site's and its rooms' names: a model or a text that has one in it isn't sent.</param>
    public static FixShare Make(FixSharing s, IEnumerable<FixRow> incidents, IEnumerable<FixCase> cases, IEnumerable<string?> names)
    {
        if (!s.On) return new(Version, false);
        var secret = names.Where(n => n is { Length: >= 3 }).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? Safe(string? t) => t != null && !secret.Any(n => t.Contains(n, StringComparison.OrdinalIgnoreCase)) && Redactor.Clean(t) == t && !Port.IsMatch(t) ? t : null;
        var rows = incidents.Select(r => r with { Maker = Safe(r.Maker), Model = Safe(r.Model), Last = null, Sites = 0, Fixes = r.Fixes.Select(f => f with { Title = null }).ToList() }).ToList();
        var words = !s.Words ? null : cases.Where(c => c.Words != null).OrderByDescending(c => c.Time).Take(MaxWords)
            .Select(c => (Case: c, Text: Port.Replace(SecretWords.Clean(c.Words!, secret, MaxText), "(hidden)"))).Where(w => w.Text.Length > 0)
            .Select(w => new SharedWords(w.Text, w.Case.Symptom, w.Case.DeviceKind, Safe(w.Case.Maker), Safe(w.Case.Model), w.Case.Fix, w.Case.Cause, w.Case.Worked)).ToList();
        return new FixShare(Version, true, s.Name, rows, words).Clean();
    }

    /// <summary>Reads what the other end sent; null when it can't be read or is from another version. It is that end's word: everything is cut to size, and ids this version doesn't know are dropped.</summary>
    public static FixShare? Read(JsonElement body)
    {
        try { return body.ValueKind == JsonValueKind.Object && body.Deserialize<FixShare>(HubLink.Json) is { V: Version } s ? s.Clean() : null; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { return null; }
    }

    internal FixShare Clean()
    {
        static int N(int n) => Math.Clamp(n, 0, MaxCount);
        static string? Id(string? s, IEnumerable<string> known) => s != null && known.Contains(s) ? s : null;
        static string? Symptom(string? s) => Id(s, PlaybookSymptoms.All.Select(x => x.Id));
        static string? Kind(string? s) => RoomKinds.All.FirstOrDefault(k => FixMath.Same(k, s));
        static string? T(string? s) => FleetReport.Text(s, FleetReport.MaxName);
        var rows = (Rows ?? []).Where(r => r != null).Take(MaxRows * 10).Select(r =>
        {
            var fixes = (r.Fixes ?? []).Where(f => f != null && (f.Fix == null || FixWords.IsFix(f.Fix))).Take(40).Select(f => new FixTally(f.Fix, N(f.Fixed), f.Fix == null ? 0 : N(f.Failed))).ToList();
            // The numbers have to add up whatever was sent: the fixes say how many were fixed.
            var done = N(fixes.Sum(f => f.Fixed)); var (not, unknown) = (N(r.NotFixed), N(r.Unknown));
            return new FixRow { Symptom = Symptom(r.Symptom), Alert = Id(r.Alert, AlertKinds.All.Select(x => x.Id)), Kind = Kind(r.Kind), Maker = T(r.Maker), Model = T(r.Model), Fixed = done, NotFixed = not, Unknown = unknown, Seen = done + not + unknown, Fixes = fixes, Sites = Math.Clamp(r.Sites, 0, MaxSites) };
        }).Where(r => r.Seen > 0 && (r.Symptom ?? r.Alert ?? r.Kind ?? r.Model) != null);
        return new(Version, On, Name, On ? Merge(rows).Take(MaxRows).ToList() : null, (On ? Words ?? [] : []).Where(w => w != null).Take(MaxWords)
            .Select(w => new SharedWords(FleetReport.Text(w.Text, MaxText) ?? "", Symptom(w.Symptom), Kind(w.Kind), T(w.Maker), T(w.Model), FixWords.IsFix(w.Fix) ? w.Fix : null, FixWords.IsCause(w.Cause) ? w.Cause : null, w.Worked, T(w.Site))).Where(w => w.Text.Length > 0).ToList() is { Count: > 0 } said ? said : null, Math.Clamp(Sites, 0, MaxSites));
    }

    /// <summary>One site's rows as they count for the others.</summary>
    public static IEnumerable<FixRow> Weigh(IEnumerable<FixRow> rows) => rows.GroupBy(r => (r.Symptom, r.Alert)).SelectMany(g =>
    {
        var left = MaxFromSiteInAll;
        return g.OrderByDescending(r => r.Seen).Select(r => { var c = FixMath.Cap(r, Math.Min(MaxFromSite, left)); left -= c.Seen; return c; }).Where(r => r.Seen > 0).ToList();
    });

    /// <summary>Rows about the same thing as one, the most seen first.</summary>
    public static IEnumerable<FixRow> Merge(IEnumerable<FixRow> rows) => rows.GroupBy(r => (r.Symptom, r.Alert, r.Kind, r.Maker?.ToLowerInvariant(), r.Model?.ToLowerInvariant())).Select(FixMath.Sum)
        .OrderByDescending(r => r.Seen).ThenBy(r => r.Model, StringComparer.Ordinal).ThenBy(r => r.Symptom, StringComparer.Ordinal);
}
