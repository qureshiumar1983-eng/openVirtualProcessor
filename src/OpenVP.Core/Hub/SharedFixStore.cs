using System.Text.Json;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Hub;

/// <summary>
/// The hub's end of the shared fix memory (docs/fix-memory.md): the latest counts of every site that shares, one file per site in <c>fixes/</c>. A site gets the sum of the
/// others only while it shares itself. A site that stops sharing is forgotten at once.
/// </summary>
public sealed class SharedFixStore
{
    private sealed class FileDto { public string SiteId { get; set; } = ""; public FixShare? Share { get; set; } }

    private readonly HubStore _store;
    private readonly string _dir;
    private readonly object _gate = new();
    private readonly Dictionary<string, (FixShare Share, string Key)> _sites = new(StringComparer.Ordinal);
    private long _version = 1;

    public SharedFixStore(string directory, HubStore store)
    {
        _store = store; _dir = Path.Combine(directory, "fixes");
        if (!Directory.Exists(_dir)) return;
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json").Take(HubStore.MaxSites * 2).ToList())
            if (IntegrationFiles.Load<FileDto>(f) is { Share: { On: true } s } d && f == FileOf(d.SiteId) && store.Site(d.SiteId) != null) _sites[d.SiteId] = (s.Clean(), "");
    }

    // The name is a hash, so an id never becomes a path.
    private string FileOf(string siteId) => Path.Combine(_dir, HubLink.Hash(siteId ?? "")[..32] + ".json");

    /// <summary>Takes what a site sent over its own link. What can't be read changes nothing.</summary>
    public void Accept(HubSite site, JsonElement body)
    {
        if (FixShare.Read(body) is not { } s) return;
        if (!s.On) { Forget(site.Id); return; }
        s = s with { Sites = 0, Rows = s.Rows?.Select(r => r with { Sites = 0 }).ToList(), Words = s.Words?.Select(w => w with { Site = null }).ToList() };
        var key = JsonSerializer.Serialize(s, HubLink.Json);
        lock (_gate)
        {
            if (_store.Site(site.Id)?.KeyHash != site.KeyHash || (_sites.TryGetValue(site.Id, out var had) && had.Key == key)) return;
            _sites[site.Id] = (s, key);
            _version++;
            try { IntegrationFiles.Save(FileOf(site.Id), new FileDto { SiteId = site.Id, Share = s }, ownerOnly: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // it works from memory, and the site sends it again when it connects
        }
    }

    /// <summary>The site was removed, or shares no more.</summary>
    public void Forget(string siteId)
    {
        lock (_gate)
        {
            if (_sites.Remove(siteId)) _version++;
            try { File.Delete(FileOf(siteId)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public bool Shares(string siteId) { lock (_gate) return _sites.ContainsKey(siteId); }

    /// <summary>What the other sites know, when this site shares and something changed since <paramref name="told"/>; else null.</summary>
    public FixShare? For(string siteId, ref long told)
    {
        lock (_gate)
        {
            if (told == _version || !_sites.ContainsKey(siteId)) return null;
            told = _version;
            var others = _sites.Where(s => s.Key != siteId).ToList();
            return new FixShare(FixShare.Version, true, Sites: others.Count,
                Rows: FixShare.Merge(others.SelectMany(o => FixShare.Weigh(o.Value.Share.Rows ?? []).Select(r => r with { Sites = 1 }))).Take(FixShare.MaxRows).ToList(),
                Words: others.SelectMany(o => (o.Value.Share.Words ?? []).Take(20).Select(w => w with { Site = o.Value.Share.Name ? _store.Site(o.Key)?.Name : null })).Take(FixShare.MaxWords).ToList());
        }
    }
}
