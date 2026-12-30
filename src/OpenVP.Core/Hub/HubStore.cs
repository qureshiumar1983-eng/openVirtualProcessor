using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;

namespace OpenVP.Core.Hub;

/// <summary>A site the hub knows. Its key and code are kept as hashes only.</summary>
public sealed record HubSite
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTimeOffset Created { get; init; }
    public string? KeyHash { get; init; }
    public string? Instance { get; init; }
    public string? CodeHash { get; init; }
    public DateTimeOffset? CodeExpires { get; init; }
    public string? Version { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
}

/// <summary>Someone who may use the hub: their access, and the sites they may use (null means all, also ones added later).</summary>
public sealed record HubPerson
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Scope { get; init; } = "read-only";
    public IReadOnlyList<string>? Sites { get; init; }
    public string TokenHash { get; init; } = "";
    public DateTimeOffset Created { get; init; }

    public Scope Level => HubLink.TryScope(Scope, out var s) ? s : Security.Scope.ReadOnly;
    public bool CanUse(string siteId) => Sites == null || Sites.Contains(siteId);
}

/// <summary>The hub's sites and people, in <c>hub.json</c>. A file that can't be read stops the hub instead of starting empty, because the next save would lose every site.</summary>
public sealed class HubStore
{
    public const int MaxSites = 500, MaxPeople = 200;
    public static readonly TimeSpan CodeLife = TimeSpan.FromHours(24);
    private const string CodeLetters = "ABCDEFGHJKMNPQRSTVWXYZ23456789";   // no 0/O, 1/I/L, U/V confusion

    private sealed class FileDto { public List<HubSite> Sites { get; set; } = new(); public List<HubPerson> People { get; set; } = new(); }
    private readonly string _file;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly FileDto _d;

    public HubStore(string directory, Func<DateTimeOffset>? clock = null)
    {
        _file = Path.Combine(directory, "hub.json");
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _d = ReadStrict<FileDto>(_file);
    }

    internal static T ReadStrict<T>(string file) where T : new()
    {
        if (!File.Exists(file)) return new T();
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file), IntegrationFiles.Json) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new InvalidDataException($"{file} is damaged ({e.Message}). Restore it from a backup; the hub won't start over an unreadable file.", e); }
    }

    private void Save() => IntegrationFiles.Save(_file, _d, ownerOnly: true);

    private static string CheckName(string? name, string what)
    {
        var n = (name ?? "").Trim();
        if (n.Length is 0 or > 60 || n.Any(char.IsControl)) throw new ArgumentException($"Give the {what} a name (up to 60 characters).");
        return n;
    }

    // ------------------------------------------------------------------ sites

    public IReadOnlyList<HubSite> Sites() { lock (_gate) return _d.Sites.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
    public HubSite? Site(string id) { lock (_gate) return _d.Sites.FirstOrDefault(s => s.Id == id); }

    /// <summary>The site with this id, or this exact name in any case. Nothing fuzzy: a near miss must not press a button in another building.</summary>
    public HubSite? FindSite(string? idOrName)
    {
        var q = (idOrName ?? "").Trim();
        lock (_gate) return _d.Sites.FirstOrDefault(s => s.Id.Equals(q, StringComparison.OrdinalIgnoreCase)) ?? _d.Sites.FirstOrDefault(s => s.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
    }

    private static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? "site" : s;
    }

    /// <summary>No name may equal another site's name or id, so <see cref="FindSite"/> has one answer.</summary>
    private void CheckFree(string name, string? except)
    {
        if (_d.Sites.Any(s => s.Id != except && (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || s.Id.Equals(name, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException($"There's already a site called “{name}”.");
    }

    public (HubSite Site, string Code) AddSite(string? name)
    {
        var n = CheckName(name, "site");
        lock (_gate)
        {
            if (_d.Sites.Count >= MaxSites) throw new ArgumentException($"A hub holds at most {MaxSites} sites.");
            CheckFree(n, null);
            var slug = Slug(n); var id = slug;
            for (var i = 2; _d.Sites.Any(s => s.Id == id || s.Name.Equals(id, StringComparison.OrdinalIgnoreCase)); i++) id = slug + "-" + i;
            _d.Sites.Add(new HubSite { Id = id, Name = n, Created = _now() });
            return NewCode(id)!.Value;
        }
    }

    /// <summary>A new one-time code for a site. Its present key keeps working until the code is used.</summary>
    public (HubSite Site, string Code)? NewCode(string id)
    {
        lock (_gate)
        {
            var i = _d.Sites.FindIndex(s => s.Id == id);
            if (i < 0) return null;
            var c = RandomNumberGenerator.GetString(CodeLetters, 10);
            _d.Sites[i] = _d.Sites[i] with { CodeHash = HubLink.Hash(c), CodeExpires = _now() + CodeLife };
            Save();
            return (_d.Sites[i], c[..5] + "-" + c[5..]);
        }
    }

    /// <summary>Uses a code: returns the site and its new key, or null when no site has that code now.</summary>
    public (HubSite Site, string Key)? Enroll(string? code, string? instance, string? version)
    {
        var h = HubLink.Hash(new string((code ?? "").ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray()));
        if (instance is not { Length: >= 16 and <= 64 }) return null;
        lock (_gate)
        {
            var i = _d.Sites.FindIndex(s => HubLink.SameHash(s.CodeHash, h) && s.CodeExpires > _now());
            if (i < 0) return null;
            var key = HubLink.NewSecret("ovs_");
            _d.Sites[i] = _d.Sites[i] with { KeyHash = HubLink.Hash(key), Instance = instance, CodeHash = null, CodeExpires = null, Version = Short(version) };
            Save();
            return (_d.Sites[i], key);
        }
    }

    private static string? Short(string? s) => s is { Length: > 40 } ? s[..40] : s;

    public HubSite? SiteForKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var h = HubLink.Hash(key);
        lock (_gate) return _d.Sites.FirstOrDefault(s => HubLink.SameHash(s.KeyHash, h));
    }

    public void Seen(string id, string? version)
    {
        lock (_gate)
        {
            var i = _d.Sites.FindIndex(s => s.Id == id);
            if (i < 0) return;
            _d.Sites[i] = _d.Sites[i] with { LastSeen = _now(), Version = Short(version) ?? _d.Sites[i].Version };
            Save();
        }
    }

    public HubSite? RenameSite(string id, string? name)
    {
        var n = CheckName(name, "site");
        lock (_gate)
        {
            var i = _d.Sites.FindIndex(s => s.Id == id);
            if (i < 0) return null;
            CheckFree(n, id);
            _d.Sites[i] = _d.Sites[i] with { Name = n };
            Save();
            return _d.Sites[i];
        }
    }

    /// <summary>Forgets a site, and takes it off people's lists so a later site with the same id isn't theirs by accident.</summary>
    public HubSite? RemoveSite(string id)
    {
        lock (_gate)
        {
            var s = _d.Sites.FirstOrDefault(x => x.Id == id);
            if (s == null) return null;
            _d.Sites.Remove(s);
            for (var i = 0; i < _d.People.Count; i++) if (_d.People[i].Sites is { } l) _d.People[i] = _d.People[i] with { Sites = l.Where(x => x != id).ToList() };
            Save();
            return s;
        }
    }

    // ------------------------------------------------------------------ people

    public IReadOnlyList<HubPerson> People() { lock (_gate) return _d.People.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
    public HubPerson? Person(string id) { lock (_gate) return _d.People.FirstOrDefault(p => p.Id == id); }

    public HubPerson? PersonForToken(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var h = HubLink.Hash(token);
        lock (_gate) return _d.People.FirstOrDefault(p => HubLink.SameHash(p.TokenHash, h));
    }

    private HubPerson CheckPerson(HubPerson p)
    {
        var n = CheckName(p.Name, "person");
        if (!HubLink.TryScope(p.Scope, out var sc)) throw new ArgumentException("Access is read-only, operator or programmer.");
        if (_d.People.Any(x => x.Id != p.Id && x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"There's already a person called “{n}”.");
        if (p.Sites?.FirstOrDefault(s => _d.Sites.All(x => x.Id != s)) is { } bad) throw new ArgumentException($"There's no site “{bad}”.");
        return p with { Name = n, Scope = Permissions.ScopeName(sc), Sites = p.Sites?.Distinct().ToList() };
    }

    public (HubPerson Person, string Token) AddPerson(string? name, string? scope, IReadOnlyList<string>? sites)
    {
        lock (_gate)
        {
            if (_d.People.Count >= MaxPeople) throw new ArgumentException($"A hub holds at most {MaxPeople} people.");
            var token = HubLink.NewSecret("ovh_");
            var p = CheckPerson(new HubPerson { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Name = name ?? "", Scope = scope ?? "read-only", Sites = sites, TokenHash = HubLink.Hash(token), Created = _now() });
            _d.People.Add(p); Save();
            return (p, token);
        }
    }

    public HubPerson? UpdatePerson(string id, string? name, string? scope, bool setSites, IReadOnlyList<string>? sites)
    {
        lock (_gate)
        {
            var i = _d.People.FindIndex(p => p.Id == id);
            if (i < 0) return null;
            var o = _d.People[i];
            _d.People[i] = CheckPerson(o with { Name = name ?? o.Name, Scope = scope ?? o.Scope, Sites = setSites ? sites : o.Sites });
            Save();
            return _d.People[i];
        }
    }

    public (HubPerson Person, string Token)? NewToken(string id)
    {
        lock (_gate)
        {
            var i = _d.People.FindIndex(p => p.Id == id);
            if (i < 0) return null;
            var token = HubLink.NewSecret("ovh_");
            _d.People[i] = _d.People[i] with { TokenHash = HubLink.Hash(token) };
            Save();
            return (_d.People[i], token);
        }
    }

    public HubPerson? RemovePerson(string id)
    {
        lock (_gate)
        {
            var p = _d.People.FirstOrDefault(x => x.Id == id);
            if (p != null) { _d.People.Remove(p); Save(); }
            return p;
        }
    }
}
