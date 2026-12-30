using System.Text.Json;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Hub;

/// <summary>What the hub last heard about a site's health.</summary>
/// <param name="Newer">The site's latest report was in a format this hub doesn't know, so <paramref name="Report"/> is an older one, or null.</param>
public sealed record FleetHeard(FleetReport? Report, DateTimeOffset Received, bool Newer = false);

/// <summary>
/// The latest health report of every site, in memory and in <c>fleet/</c> in the hub's data, one file per site, so the board still lists a site's rooms when it is offline or the hub
/// restarted. A damaged or missing file only means that site's rooms are unknown until it reports again.
/// </summary>
public sealed class FleetStore
{
    private sealed class FileDto { public string SiteId { get; set; } = ""; public DateTimeOffset Received { get; set; } public FleetReport? Report { get; set; } }
    private sealed class Entry { public FleetHeard Heard = new(null, default); public string? Saved; public DateTimeOffset SavedAt; }

    public static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);
    private readonly HubStore _store;
    private readonly string _dir;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _sites = new(StringComparer.Ordinal);

    public FleetStore(string directory, HubStore store, Func<DateTimeOffset>? clock = null)
    {
        _store = store; _dir = Path.Combine(directory, "fleet"); _now = clock ?? (() => DateTimeOffset.UtcNow);
        if (!Directory.Exists(_dir)) return;
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json").Take(HubStore.MaxSites * 2).ToList())
        {
            var d = IntegrationFiles.Load<FileDto>(f);
            if (d.Report == null || f != FileOf(d.SiteId) || store.Site(d.SiteId) is not { } s || d.Received < s.Created) continue;
            var r = d.Report.Clean();
            _sites[d.SiteId] = new Entry { Heard = new(r, d.Received), Saved = Key(r) };
        }
    }

    // The name is a hash, so an id never becomes a path.
    private string FileOf(string siteId) => Path.Combine(_dir, HubLink.Hash(siteId)[..32] + ".json");
    private static string Key(FleetReport r) => JsonSerializer.Serialize(r, HubLink.Json);

    public FleetHeard? Get(string siteId) { lock (_gate) return _sites.GetValueOrDefault(siteId)?.Heard; }

    /// <summary>Takes a report that came in over this site's link. One that can't be read is dropped; the site's older one then goes out of date by itself.</summary>
    public void Accept(HubSite site, JsonElement body)
    {
        FleetReport? r = null;
        try { r = FleetReport.Read(body); }
        catch (InvalidDataException) { return; }
        catch (NotSupportedException) { }
        lock (_gate)
        {
            if (_store.Site(site.Id)?.KeyHash != site.KeyHash) return;   // removed or enrolled again while this was on its way
            if (!_sites.TryGetValue(site.Id, out var e)) _sites[site.Id] = e = new Entry();
            e.Heard = new(r ?? e.Heard.Report, _now(), r == null);
            if (_now() - e.SavedAt >= SaveEvery) Save(site.Id, e);
        }
    }

    /// <summary>Saves what is newer than the site's file (its link ended).</summary>
    public void Flush(string siteId) { lock (_gate) if (_sites.TryGetValue(siteId, out var e)) Save(siteId, e); }

    private void Save(string siteId, Entry e)
    {
        if (e.Heard.Report is not { } r || Key(r) is var key && key == e.Saved) return;
        e.SavedAt = _now();
        try { IntegrationFiles.Save(FileOf(siteId), new FileDto { SiteId = siteId, Received = e.Heard.Received, Report = r }, ownerOnly: true); e.Saved = key; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }   // tried again with the next report; the board works from memory
    }

    /// <summary>Forgets a site that was removed.</summary>
    public void Forget(string siteId)
    {
        lock (_gate)
        {
            _sites.Remove(siteId);
            try { File.Delete(FileOf(siteId)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
