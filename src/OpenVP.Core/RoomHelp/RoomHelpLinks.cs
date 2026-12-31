using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;

namespace OpenVP.Core.RoomHelp;

/// <summary>The QR code of one room: whoever has the token may open that room's help page, and nothing else.</summary>
public sealed record RoomHelpLink
{
    public int Slot { get; init; }
    /// <summary>For people and logs. The token is the secret.</summary>
    public string Id { get; init; } = "";
    public string Token { get; init; } = "";
    /// <summary>Also served through the internet tunnel. Off until a person turns it on for this room.</summary>
    public bool Internet { get; init; }
    /// <summary>The page may carry out playbook steps that are approved for users. Off until a person turns it on for this room.</summary>
    public bool Actions { get; init; }
    /// <summary>Somebody at the page may let support in for a while (docs/live-help.md). Off until a person turns it on for this room.</summary>
    public bool LiveHelp { get; init; }
    /// <summary>The address in front of the path in the QR code, or null while nobody chose one.</summary>
    public string? Address { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
}

/// <summary>
/// The help pages' links, one per slot at most. They are kept in the <see cref="SecretStore"/>, so they are in an export only inside its encrypted part and never in Git.
/// A new code or turning the page off makes the old token worthless at once. Safe to use from several threads.
/// </summary>
public sealed class RoomHelpLinks
{
    public const string SecretName = "roomhelp";
    public const int TokenLength = 32;

    private sealed record Links(Dictionary<int, RoomHelpLink> BySlot, Dictionary<string, RoomHelpLink> ByHash);

    private readonly SecretStore _secrets;
    private readonly int _slots;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _used = new(); // by link id; in memory only, so that opening the page writes nothing
    private volatile Links _links = new([], []);

    public RoomHelpLinks(SecretStore secrets, int slots, Func<DateTimeOffset>? clock = null)
    {
        _secrets = secrets; _slots = slots; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Reload();
    }

    /// <summary>A link stopped working (its id): a new code was made, or the page was turned off.</summary>
    public event Action<string>? Ended;

    /// <summary>Reads the links again, after an import. Anything that isn't as this class writes it is left out.</summary>
    public void Reload()
    {
        List<string> gone;
        lock (_gate)
        {
            var old = _links.BySlot.Values.ToList();
            List<RoomHelpLink?>? read = null;
            try { read = _secrets.Get(SecretName) is { } json ? JsonSerializer.Deserialize<List<RoomHelpLink?>>(json, IntegrationFiles.Json) : null; }
            catch (JsonException) { }
            var all = new Dictionary<int, RoomHelpLink>();
            foreach (var l in read ?? [])
                if (l is { Id.Length: > 0, Token: not null } && l.Slot >= 1 && l.Slot <= _slots && LooksLikeToken(l.Token)) all[l.Slot] = l with { CreatedBy = l.CreatedBy ?? "", Address = Valid(l.Address) ? l.Address : null };
            _links = Index(all);
            gone = old.Where(o => _links.BySlot.Values.All(l => l.Id != o.Id)).Select(o => o.Id).ToList();
        }
        foreach (var id in gone) Ended?.Invoke(id);
    }

    public RoomHelpLink? Get(int slot) => _links.BySlot.GetValueOrDefault(slot);

    /// <summary>The link of this token, or null. Looked up by the token's hash, so the time it takes says nothing about how much of a guess was right.</summary>
    public RoomHelpLink? Find(string? token) => token != null && LooksLikeToken(token) ? _links.ByHash.GetValueOrDefault(HashOf(token)) : null;

    public DateTimeOffset? LastUsed(RoomHelpLink link) => _used.TryGetValue(link.Id, out var t) ? t : null;
    public void Touch(RoomHelpLink link) => _used[link.Id] = _clock();

    /// <summary>Makes the slot's link, or a new code for it: the old one stops working, its switches and address stay. Throws <see cref="InvalidOperationException"/> if it can't be saved.</summary>
    public RoomHelpLink Create(int slot, string by)
    {
        if (slot < 1 || slot > _slots) throw new ArgumentException($"Slot must be 1 to {_slots}.");
        RoomHelpLink? old;
        RoomHelpLink made;
        lock (_gate)
        {
            old = Get(slot);
            made = (old ?? new RoomHelpLink { Slot = slot }) with { Id = SecurityFiles.NewId(), Token = ShareStore.NewToken(), CreatedAt = _clock(), CreatedBy = by };
            Save(slot, made);
        }
        if (old != null) End(old);
        return made;
    }

    /// <summary>Changes the switches or the address; null leaves one as it is, an empty address clears it. Null when the slot has no link.</summary>
    public RoomHelpLink? Change(int slot, bool? internet = null, bool? actions = null, string? address = null, bool? liveHelp = null)
    {
        address = address?.Trim().TrimEnd('/');
        if (address is { Length: > 0 } && !Valid(address)) throw new ArgumentException("The address starts with http:// or https://, then a name or number and maybe a port, such as http://192.168.1.20:8080.");
        lock (_gate)
        {
            if (Get(slot) is not { } was) return null;
            var now = was with { Internet = internet ?? was.Internet, Actions = actions ?? was.Actions, LiveHelp = liveHelp ?? was.LiveHelp, Address = address == null ? was.Address : address.Length == 0 ? null : address };
            if (now != was) Save(slot, now);
            return now;
        }
    }

    public bool Remove(int slot)
    {
        RoomHelpLink? old;
        lock (_gate)
        {
            if ((old = Get(slot)) == null) return false;
            Save(slot, null);
        }
        End(old);
        return true;
    }

    private void End(RoomHelpLink l) { _used.TryRemove(l.Id, out _); Ended?.Invoke(l.Id); }

    /// <summary>Written first and used after, so that a code that couldn't be saved isn't printed, and one that couldn't be taken back isn't reported as gone.</summary>
    private void Save(int slot, RoomHelpLink? link)
    {
        var next = new Dictionary<int, RoomHelpLink>(_links.BySlot);
        if (link == null) next.Remove(slot); else next[slot] = link;
        try { _secrets.Set(SecretName, next.Count == 0 ? null : JsonSerializer.Serialize(next.Values.OrderBy(l => l.Slot), IntegrationFiles.Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"This couldn't be saved: {e.Message}", e); }
        _links = Index(next);
    }

    private static Links Index(Dictionary<int, RoomHelpLink> all) => new(all, all.Values.DistinctBy(l => l.Token).ToDictionary(l => HashOf(l.Token), StringComparer.Ordinal));
    private static string HashOf(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    private static bool LooksLikeToken(string s) => s.Length == TokenLength && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool Valid(string? address) => address is { Length: <= 200 } && Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
        && u.Host.Length > 0 && u.UserInfo.Length == 0 && u.PathAndQuery == "/" && u.Fragment.Length == 0;
}
