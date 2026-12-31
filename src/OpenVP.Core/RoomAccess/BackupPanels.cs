using System.Text.Json;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.RoomAccess;

/// <summary>That a phone may stand in for one touch panel while it is offline. Only a person sets it.</summary>
public sealed record BackupPanelRule
{
    public int Slot { get; init; }
    /// <summary>The program's IP ID of the panel.</summary>
    public uint IpId { get; init; }
    /// <summary>How long a phone may stand in before it has to ask again.</summary>
    public int Minutes { get; init; } = BackupPanels.DefaultMinutes;
    /// <summary>Also for a phone that came through the internet tunnel.</summary>
    public bool Internet { get; init; }
    public string By { get; init; } = "";
    public DateTimeOffset At { get; init; }
}

/// <summary>One panel of a room, for whoever allows a phone in its place.</summary>
/// <param name="WhyNot">Why it can't be offered at all, or null.</param>
/// <param name="Offered">The panel is offline now and a phone may take its place.</param>
/// <param name="Until">A phone stands in for it until then; null when none does.</param>
public sealed record BackupPanelView(uint IpId, string Name, bool Connected, BackupPanelRule? Rule, string? WhyNot, bool Offered, DateTimeOffset? Until, int Phones);

/// <summary>
/// A phone as the touch panel that is offline (docs/backup-panel.md). A panel an integrator allowed, whose own CH5 project is loaded, is offered while it is offline: opening it
/// makes a temporary share link for that one panel, which ends when the panel is back, when the time is up, when somebody ends it or when the program goes. What is allowed is kept in
/// <c>data/security/backup-panels.json</c>, which is in no export and not in Git; links are never written down. With nothing allowed nothing runs.
/// </summary>
public sealed class BackupPanels : IDisposable
{
    public const int DefaultMinutes = 60, MinMinutes = 5, MaxMinutes = 240, MaxRules = 200;
    /// <summary>So long a panel has to be gone before a phone is offered: one that drops out for a moment changes nothing.</summary>
    public TimeSpan GoneFor { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>So long it has to be back before the phone's link ends.</summary>
    public static readonly TimeSpan BackFor = TimeSpan.FromSeconds(5);

    private sealed record Session(ShareLink Link, uint IpId, string Name, string Program)
    {
        public DateTimeOffset? BackSince;
        /// <summary>Every QR code it was opened with: whoever comes second gets the same link, so taking back any of them ends it.</summary>
        public readonly HashSet<string> Sources = new(StringComparer.Ordinal);
    }

    private readonly Processor _processor;
    private readonly ShareStore _shares;
    private readonly RoomModels _rooms;
    private readonly Func<int, uint, bool> _hasProject;
    private readonly string _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Timer? _timer;
    private readonly Dictionary<(int Slot, uint IpId), DateTimeOffset> _gone = new();
    private readonly Dictionary<(int Slot, uint IpId), Session> _open = new();
    private Dictionary<(int Slot, uint IpId), BackupPanelRule> _rules = new();
    private bool _disposed;

    /// <param name="hasProject">Whether the slot has a panel project that a share link can show, by the IP ID panels connect to.</param>
    /// <param name="timer">Look every second while something is allowed; off in tests, which call <see cref="Tick"/>.</param>
    public BackupPanels(Processor processor, ShareStore shares, RoomModels rooms, Func<int, uint, bool> hasProject, Func<DateTimeOffset>? clock = null, bool timer = true)
    {
        _processor = processor; _shares = shares; _rooms = rooms; _hasProject = hasProject;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _file = Path.Combine(processor.DataDirectory, "security", "backup-panels.json");
        Load();
        if (timer) _timer = new Timer(_ => Tick());
        lock (_gate) Wake();
    }

    /// <summary>A phone's link ended by itself: the slot and a sentence. Raised outside the lock.</summary>
    public event Action<int, string>? Ended;

    /// <summary>The saved permissions couldn't be read; nothing is allowed until somebody allows it again.</summary>
    public string? LoadError { get; private set; }

    private void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var read = JsonSerializer.Deserialize<List<BackupPanelRule?>>(File.ReadAllText(_file), SecurityFiles.Json) ?? [];
            foreach (var r in read)
                if (r is { IpId: >= 1 and <= 0xFE, Minutes: >= MinMinutes and <= MaxMinutes } && _processor.IsValidSlot(r.Slot) && _rules.Count < MaxRules) _rules[(r.Slot, r.IpId)] = r with { By = r.By ?? "" };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _rules = new();
            LoadError = "Which panels a phone may stand in for couldn't be read, so none is allowed. Allow them again on the page Report a problem, QR code for the room.";
            try { if (e is JsonException) File.Move(_file, _file + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Allows a phone for a panel, or takes it back with null. What was open for the panel ends, so a change is never only half in force.</summary>
    public void Allow(int slot, uint ipId, BackupPanelRule? rule)
    {
        if (!_processor.IsValidSlot(slot) || _processor.Slot(slot).FindDevice(ipId) == null && rule != null) throw new RoomAccessException("The program has no such panel.", 404);
        if (rule is { Minutes: < MinMinutes or > MaxMinutes }) throw new RoomAccessException($"Choose {MinMinutes} to {MaxMinutes} minutes.", 400);
        if (rule != null && DeviceKinds.Classify(_processor.Slot(slot).FindDevice(ipId)!.Type) != DeviceClass.Panel) throw new RoomAccessException("That isn't a touch panel.", 400);
        string? ended;
        lock (_gate)
        {
            var next = new Dictionary<(int, uint), BackupPanelRule>(_rules);
            if (rule == null) next.Remove((slot, ipId));
            else if (next.Count >= MaxRules && !next.ContainsKey((slot, ipId))) throw new RoomAccessException($"At most {MaxRules} panels can be allowed.");
            else next[(slot, ipId)] = rule with { Slot = slot, IpId = ipId, At = _clock() };
            // Written first, so that something that was taken back isn't allowed again after a restart.
            try { SecurityFiles.Save(_file, next.Values.OrderBy(r => r.Slot).ThenBy(r => r.IpId).ToList()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new RoomAccessException("This couldn't be saved: " + e.Message, 500); }
            _rules = next;
            LoadError = null;
            if (rule == null) _gone.Remove((slot, ipId));
            ended = Close((slot, ipId), "what is allowed for this panel was changed");
            Wake();
        }
        if (ended != null) Ended?.Invoke(slot, ended);
    }

    /// <summary>The room's panels, with what is allowed and what is going on. Also one that is allowed but that the program doesn't have now.</summary>
    public IReadOnlyList<BackupPanelView> List(int slot)
    {
        var s = _processor.Slot(slot);
        var ids = RoomPanels.Of(s).Select(d => d.IpId).ToList();
        lock (_gate) return ids.Union(_rules.Keys.Where(k => k.Slot == slot).Select(k => k.IpId)).Order().Select(id => View(s, id)).ToList();
    }

    /// <summary>The panels a phone may take the place of now, or already does.</summary>
    /// <param name="fromInternet">The phone came through the internet tunnel.</param>
    public IReadOnlyList<BackupPanelView> Offers(int slot, bool fromInternet = false)
    {
        lock (_gate)
        {
            if (_rules.Count == 0) return [];
            var s = _processor.Slot(slot);
            return _rules.Values.Where(r => r.Slot == slot && (r.Internet || !fromInternet)).OrderBy(r => r.IpId).Select(r => View(s, r.IpId)).Where(v => v.Offered || v.Until != null).ToList();
        }
    }

    private BackupPanelView View(ProgramSlot s, uint ipId)
    {
        var key = (s.Number, ipId);
        var d = s.FindDevice(ipId);
        var why = d == null ? "The program doesn't have this panel now." : _hasProject(s.Number, s.PublicIpId(ipId)) ? null : "No CH5 project is loaded for this panel, so a phone has nothing to show.";
        var open = _open.GetValueOrDefault(key);
        if (open != null && !_shares.IsActive(open.Link.Id)) open = null;
        var offered = why == null && _rules.ContainsKey(key) && s.State == SlotState.Running && !RoomPanels.Connected(d!) && _gone.TryGetValue(key, out var since) && _clock() - since >= GoneFor;
        return new(ipId, RoomPanels.NameOf(s, _rooms, ipId), d != null && RoomPanels.Connected(d), _rules.GetValueOrDefault(key), why, offered, open?.Link.ExpiresAt, open == null ? 0 : _shares.Connections(open.Link.Id));
    }

    /// <summary>The link for the panel: a new one, or the one that is open already.</summary>
    /// <param name="source">What it was opened with (a QR code's id), so that taking that back ends it; null for somebody who signed in.</param>
    public (ShareLink Link, string Name, bool Made) Open(int slot, uint ipId, bool fromInternet = false, string? source = null)
    {
        lock (_gate)
        {
            if (_disposed || !_processor.IsValidSlot(slot) || !_rules.TryGetValue((slot, ipId), out var rule) || (fromInternet && !rule.Internet)) throw new RoomAccessException("A phone isn't allowed for this panel.", 403);
            var s = _processor.Slot(slot);
            var v = View(s, ipId);
            if (_open.TryGetValue((slot, ipId), out var o) && v.Until != null)
            {
                if (source != null) o.Sources.Add(source);
                return (o.Link, o.Name, false);
            }
            if (!v.Offered) throw new RoomAccessException(v.WhyNot ?? (v.Connected ? "The touch panel is connected again. Use the panel itself." : "This isn't possible right now. Try again in a minute."));
            var link = _shares.CreateTemporary(slot, s.PublicIpId(ipId), v.Name + " on a phone", ShareLink.BackupPanel, TimeSpan.FromMinutes(rule.Minutes), rule.Internet);
            var made = _open[(slot, ipId)] = new Session(link, ipId, v.Name, s.Runtime?.ProgramName ?? "");
            if (source != null) made.Sources.Add(source);
            return (link, v.Name, true);
        }
    }

    /// <summary>Ends what is open for the panel. False when nothing was.</summary>
    public bool End(int slot, uint ipId)
    {
        lock (_gate) return Close((slot, ipId), "") != null;
    }

    /// <summary>Ends everything that was opened with this QR code, also when somebody else opened it first.</summary>
    public void EndFrom(string source) => EndWhere((_, o) => o.Sources.Contains(source) ? "the room's QR code was taken back" : null);

    /// <summary>Looks at the panels: who has been gone for how long, and whether an open link has to end.</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = _clock();
            foreach (var key in _rules.Keys)
            {
                var s = _processor.Slot(key.Slot);
                if (s.State == SlotState.Running && s.FindDevice(key.IpId) is { } d && !RoomPanels.Connected(d)) { if (!_gone.TryGetValue(key, out var since) || since > now) _gone[key] = now; }
                else _gone.Remove(key);
            }
        }
        EndWhere(Over);
    }

    private string? Over((int Slot, uint IpId) key, Session o)
    {
        var now = _clock();
        var s = _processor.Slot(key.Slot);
        if (!_shares.IsActive(o.Link.Id)) return o.Link.ExpiresAt <= now ? "the time was up" : "its link was revoked";
        if (s.Runtime is not { } program || program.ProgramName != o.Program || s.FindDevice(key.IpId) is not { } d || s.PublicIpId(key.IpId) != o.Link.IpId) return "the room's program was changed";
        if (!_hasProject(key.Slot, o.Link.IpId)) return "the panel's project was removed";
        if (!RoomPanels.Connected(d)) { o.BackSince = null; return null; }
        if (o.BackSince is not { } back || back > now) { o.BackSince = now; return null; }
        return now - back >= BackFor ? "the touch panel is back" : null;
    }

    private void EndWhere(Func<(int Slot, uint IpId), Session, string?> why)
    {
        var said = new List<(int, string)>();
        lock (_gate)
            foreach (var (key, o) in _open.ToList())
                if (why(key, o) is { } reason && Close(key, reason) is { } text) said.Add((key.Slot, text));
        foreach (var (slot, text) in said) Ended?.Invoke(slot, text);
    }

    // With the lock held.
    private string? Close((int Slot, uint IpId) key, string reason)
    {
        if (!_open.Remove(key, out var o)) return null;
        _shares.Revoke(o.Link.Id);
        return $"The phone no longer stands in for “{o.Name}” in slot {key.Slot}: {reason}";
    }

    private void Wake() => _timer?.Change(_rules.Count > 0 ? TimeSpan.FromSeconds(1) : Timeout.InfiniteTimeSpan, TimeSpan.FromSeconds(1));

    public void Dispose()
    {
        lock (_gate) if (_disposed) return;
        _timer?.Dispose();
        EndWhere((_, _) => "OpenVP was stopped");
        lock (_gate) _disposed = true;
    }
}
