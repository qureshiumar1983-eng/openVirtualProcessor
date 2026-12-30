using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;

namespace OpenVP.Hub;

/// <summary>
/// A small OAuth 2.1 server for the hub's own MCP endpoint, because Claude on the web and on the phone signs in that way: dynamic client registration,
/// authorization code with PKCE S256, and refresh tokens that change on every use. The person signs in with their hub token. Tokens are kept as hashes in <c>oauth.json</c>.
/// </summary>
public sealed class HubOAuth
{
    public sealed record Client(string Id, string Name, IReadOnlyList<string> Redirects, DateTimeOffset Created);
    public sealed record Access(string Hash, DateTimeOffset Expires);
    /// <summary>One sign-in: its live access tokens, the refresh token that works now, and the used ones (seeing one of those again means it was stolen).</summary>
    public sealed record Grant(string Id, string PersonId, string ClientId, List<Access> Tokens, string RefreshHash, DateTimeOffset RefreshExpires, List<string> UsedRefresh);
    public sealed record Tokens(string AccessToken, string RefreshToken, int ExpiresIn);
    private sealed record Code(string ClientId, string Redirect, string Challenge, string PersonId, DateTimeOffset Expires);
    private sealed class FileDto { public List<Client> Clients { get; set; } = new(); public List<Grant> Grants { get; set; } = new(); }

    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(2), AccessLife = TimeSpan.FromHours(1), RefreshLife = TimeSpan.FromDays(30);
    private const int MaxClients = 1000, MaxGrants = 2000;

    private readonly string _file;
    private readonly HubStore _store;
    private readonly HashSet<string> _hosts;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly FileDto _d;
    private readonly Dictionary<string, Code> _codes = new();

    public HubOAuth(string directory, HubStore store, IEnumerable<string>? moreHosts = null, Func<DateTimeOffset>? clock = null)
    {
        _file = Path.Combine(directory, "oauth.json");
        _store = store; _now = clock ?? (() => DateTimeOffset.UtcNow);
        _hosts = new(["claude.ai", "claude.com", .. moreHosts ?? []], StringComparer.OrdinalIgnoreCase);
        // Unlike the sites, sign-ins can be made again, so a damaged file only signs people out.
        _d = IntegrationFiles.Load<FileDto>(_file);
    }

    private void Save() => IntegrationFiles.Save(_file, _d, ownerOnly: true);

    private static bool Loopback(Uri u) => u.Scheme == "http" && (u.Host == "localhost" || IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>Where a sign-in may be sent back to: Claude, the hosts the hub's owner added, and a program on the person's own computer.</summary>
    public bool RedirectAllowed(string? s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && u.UserInfo.Length == 0 && u.Fragment.Length == 0 && (u.Scheme == "https" && u.IsDefaultPort && _hosts.Contains(u.Host) || Loopback(u));

    public Client Register(string? name, IReadOnlyList<string> redirects)
    {
        if (redirects.Count is 0 or > 10 || redirects.Any(r => r.Length > 500 || !RedirectAllowed(r)))
            throw new ArgumentException("redirect_uris must be on claude.ai, claude.com or this computer (or a host the hub's owner added in Hub:OAuthRedirectHosts).");
        var n = new string((name ?? "").Where(c => !char.IsControl(c)).Take(60).ToArray()).Trim();
        var c = new Client(HubLink.NewSecret("client_"), n.Length == 0 ? "An MCP client" : n, redirects.ToList(), _now());
        lock (_gate)
        {
            // Anyone can register, so the list is kept short: the oldest without a sign-in goes first.
            if (_d.Clients.Count >= MaxClients) _d.Clients.Remove(_d.Clients.FirstOrDefault(x => _d.Grants.All(g => g.ClientId != x.Id)) ?? _d.Clients[0]);
            _d.Clients.Add(c); Save();
        }
        return c;
    }

    /// <summary>The client, if this redirect is one it registered. For a program on the person's computer the port may differ (RFC 8252).</summary>
    public Client? Check(string? clientId, string? redirect)
    {
        Client? c;
        lock (_gate) c = _d.Clients.FirstOrDefault(x => x.Id == clientId);
        if (c == null || redirect == null || !RedirectAllowed(redirect)) return null;
        var u = new Uri(redirect);
        return c.Redirects.Any(r => r == redirect || Loopback(u) && Uri.TryCreate(r, UriKind.Absolute, out var k) && Loopback(k) && k.Host == u.Host && k.PathAndQuery == u.PathAndQuery) ? c : null;
    }

    public static bool ChallengeOk(string? challenge) => challenge is { Length: 43 } && challenge.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public string NewCode(Client c, string redirect, string challenge, HubPerson p)
    {
        var code = HubLink.NewSecret("");
        lock (_gate)
        {
            foreach (var k in _codes.Where(x => x.Value.Expires < _now()).Select(x => x.Key).ToList()) _codes.Remove(k);
            _codes[HubLink.Hash(code)] = new Code(c.Id, redirect, challenge, p.Id, _now() + CodeLife);
        }
        return code;
    }

    /// <summary>Swaps a code for tokens, or null (the caller answers invalid_grant). A code is gone after one try, right or wrong.</summary>
    public Tokens? Redeem(string? code, string? clientId, string? redirect, string? verifier)
    {
        lock (_gate)
        {
            if (code == null || !_codes.Remove(HubLink.Hash(code), out var c) || c.Expires < _now() || c.ClientId != clientId || c.Redirect != redirect || verifier is not { Length: >= 43 and <= 128 }) return null;
            var got = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            if (!HubLink.SameHash(got, c.Challenge) || _store.Person(c.PersonId) == null) return null;
            _d.Grants.RemoveAll(g => g.RefreshExpires < _now());
            if (_d.Grants.Count >= MaxGrants) _d.Grants.RemoveAt(0);
            return Issue(new Grant(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), c.PersonId, c.ClientId, new(), "", default, new()));
        }
    }

    public Tokens? Refresh(string? token, string? clientId)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var h = HubLink.Hash(token);
        lock (_gate)
        {
            if (_d.Grants.FirstOrDefault(g => g.UsedRefresh.Contains(h)) is { } stolen) { _d.Grants.Remove(stolen); Save(); return null; }
            var g = _d.Grants.FirstOrDefault(x => HubLink.SameHash(x.RefreshHash, h));
            if (g == null || g.ClientId != clientId || g.RefreshExpires < _now() || _store.Person(g.PersonId) == null) return null;
            _d.Grants.Remove(g);
            return Issue(g with { UsedRefresh = [.. g.UsedRefresh.TakeLast(50), h] });
        }
    }

    private Tokens Issue(Grant g)
    {
        var access = HubLink.NewSecret("ovo_"); var refresh = HubLink.NewSecret("ovr_");
        // The previous access token stays good until it runs out: calls already on their way with it aren't refused.
        _d.Grants.Add(g with { Tokens = [.. g.Tokens.Where(t => t.Expires > _now()).TakeLast(5), new Access(HubLink.Hash(access), _now() + AccessLife)], RefreshHash = HubLink.Hash(refresh), RefreshExpires = _now() + RefreshLife });
        Save();
        return new Tokens(access, refresh, (int)AccessLife.TotalSeconds);
    }

    public HubPerson? PersonFor(string? access)
    {
        if (string.IsNullOrEmpty(access)) return null;
        var h = HubLink.Hash(access);
        lock (_gate) return _d.Grants.FirstOrDefault(g => g.Tokens.Any(t => t.Expires > _now() && HubLink.SameHash(t.Hash, h))) is { } g ? _store.Person(g.PersonId) : null;
    }

    /// <summary>Ends every sign-in of a person (they were removed, or got a new token).</summary>
    public void SignOut(string personId)
    {
        lock (_gate)
        {
            foreach (var k in _codes.Where(x => x.Value.PersonId == personId).Select(x => x.Key).ToList()) _codes.Remove(k);
            if (_d.Grants.RemoveAll(g => g.PersonId == personId) > 0) Save();
        }
    }
}
