using System.Text.Json;
using OpenVP.Core.Security;

namespace OpenVP.Core.Hub;

/// <summary>An item of a site's service desk, as the hub shows it. Every text is the site's word: cut to size and shown as text.</summary>
public sealed record FleetDeskItem(string Site, string SiteName, int Slot, string Id, string Kind, string Room, string Title, IReadOnlyList<string> Details, DateTimeOffset? Since, int Rank, string? Assignee, string? Before, string? KnownIssue, bool Fixed,
    IReadOnlyList<string> Notes, IReadOnlyList<string> Evidence, string? PlaybookId, string? PlaybookTitle, string? Symptom, string? DeviceId, string? AlertKind, string? FailedTest);

/// <summary>A site whose queue isn't in the answer.</summary>
public sealed record FleetDeskGap(string Site, string SiteName, string Why);

/// <param name="Total">Items at the sites that answered; <paramref name="Items"/> has the first of them.</param>
public sealed record FleetDeskView(DateTimeOffset Time, int Sites, int Asked, int Total, IReadOnlyList<FleetDeskItem> Items, IReadOnlyList<FleetDeskGap> Missing);

/// <summary>
/// The service desks of all sites as one queue (docs/service-desk.md). The hub keeps nothing: it asks each site that is online for its own queue, with the access that site allows,
/// and says which ones didn't answer.
/// </summary>
public sealed class FleetDesk(HubStore store, HubSessions sessions)
{
    public const string Tool = "service_desk";
    public const int MaxItems = 500, PerSite = 200, AtOnce = 10;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The hub's admin, with just enough to assign, note and close at this site. An older site has no technician level, and takes this only as a programmer; its own limit counts either way.</summary>
    public HubPerson Writer(string siteId) => FleetRuns.Admin with { Scope = sessions.Online(siteId) is { KnowsTechnician: false } ? "programmer" : "technician" };

    public async Task<FleetDeskView> ListAsync(HubPerson who, bool all, int limit, CancellationToken ct)
    {
        var sites = store.Sites().Where(s => all || who.CanUse(s.Id)).ToList();
        var (items, missing, left) = (new List<FleetDeskItem>(), new List<FleetDeskGap>(), 0);
        using var turn = new SemaphoreSlim(AtOnce);
        await Task.WhenAll(sites.Select(async s =>
        {
            await turn.WaitAsync(ct);
            try
            {
                var why = sessions.Online(s.Id) == null ? s.KeyHash == null ? "Nobody has connected this site yet." : "The site is offline." : null;
                List<FleetDeskItem>? got = null;
                if (why == null)
                {
                    var (json, error) = await CallAsync(s, who, Tool, new { action = "list", max = PerSite }, ct);
                    got = json == null ? null : Read(s, json.Value);
                    // The least urgent ones a very full site left out still count in the total.
                    if (got != null && Obj(json!.Value, "total") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var all1) && all1 > got.Count) Interlocked.Add(ref left, Math.Min(all1, 10_000) - got.Count);
                    why = got != null ? null : error ?? "The site's answer can't be read.";
                }
                lock (items) if (got != null) items.AddRange(got); else missing.Add(new(s.Id, s.Name, FleetReport.Text(why, FleetReport.MaxReason) ?? "No answer."));
            }
            finally { turn.Release(); }
        }));
        var order = items.OrderBy(i => i.Fixed).ThenBy(i => i.Rank).ThenBy(i => i.Since ?? DateTimeOffset.MinValue).ThenBy(i => i.Site, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
        return new(DateTimeOffset.UtcNow, sites.Count, sites.Count - missing.Count, order.Count + left, order.Take(Math.Clamp(limit, 1, MaxItems)).ToList(), missing.OrderBy(m => m.SiteName, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>One tool call at a site: its answer as JSON, or why there is none.</summary>
    public async Task<(JsonElement? Json, string? Error)> CallAsync(HubSite site, HubPerson who, string tool, object args, CancellationToken ct)
    {
        var r = await sessions.CallAsync(site, who, tool, JsonSerializer.SerializeToElement(args, HubLink.Json), Timeout, ct);
        if (r.Body is not { ValueKind: JsonValueKind.Object } body) return (null, r.Error ?? "The site sent no answer.");
        var text = body.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array ? string.Concat(c.EnumerateArray().Select(x => Str(x, "text"))) : "";
        if (body.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True) return (null, text.Contains("Unknown tool", StringComparison.OrdinalIgnoreCase) ? "The OpenVP at this site is too old for this." : text.Length > 0 ? text : "The site refused.");
        try { return (JsonDocument.Parse(text).RootElement.Clone(), null); }
        catch (JsonException) { return (null, "The site's answer can't be read."); }
    }

    private static string? Str(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static JsonElement Obj(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : default;

    private static List<FleetDeskItem>? Read(HubSite s, JsonElement json)
    {
        if (Obj(json, "items") is not { ValueKind: JsonValueKind.Array } list) return null;
        static string? T(string? x, int max = FleetReport.MaxReason) => FleetReport.Text(x, max);
        static List<string> Lines(JsonElement a, Func<JsonElement, string?> of) => a.ValueKind != JsonValueKind.Array ? [] : a.EnumerateArray().Take(20).Select(x => T(of(x), 1000)).OfType<string>().ToList();
        var res = new List<FleetDeskItem>();
        foreach (var i in list.EnumerateArray().Take(MaxItems))
        {
            if (Str(i, "id") is not { } id || !Reports.ReportStore.IsId(id) || Obj(i, "slot") is not { ValueKind: JsonValueKind.Number } n || !n.TryGetInt32(out var slot)) continue;
            var (book, facts) = (Obj(i, "playbook"), Obj(Obj(i, "playbook"), "facts"));
            var symptoms = Obj(facts, "symptoms");
            res.Add(new(s.Id, s.Name, slot, id, T(Str(i, "kind"), 20) ?? "", T(Str(i, "room"), FleetReport.MaxName) ?? $"Slot {slot}", T(Str(i, "title"), 1000) ?? "", Lines(Obj(i, "details"), x => x.ValueKind == JsonValueKind.String ? x.GetString() : null),
                DateTimeOffset.TryParse(Str(i, "since"), out var since) ? since : null, Obj(i, "rank") is { ValueKind: JsonValueKind.Number } r && r.TryGetInt32(out var rank) ? Math.Clamp(rank, 0, 3) : 1, T(Str(i, "assignee"), 60), T(Str(i, "before"), 1000), T(Str(i, "knownIssue")),
                Obj(i, "fixed").ValueKind == JsonValueKind.Object, Lines(Obj(i, "notes"), x => $"{Str(x, "by")}: {Str(x, "text")}"), Lines(Obj(i, "evidence"), x => Str(x, "text")), T(Str(book, "id"), 64), T(Str(book, "title"), 200),
                symptoms.ValueKind == JsonValueKind.Array && symptoms.GetArrayLength() > 0 && symptoms[0].ValueKind == JsonValueKind.String ? T(symptoms[0].GetString(), 64) : null, T(Str(facts, "deviceId"), 200), T(Str(facts, "alertKind"), 64), T(Str(facts, "failedTest"), 200)));
        }
        return res;
    }
}
