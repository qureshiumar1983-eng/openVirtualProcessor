using System.Security.Cryptography;
using System.Text;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.RoomAccess;

public sealed record LiveHelpPanel(uint IpId, string Name, string Path);

/// <summary>A room that asks for help, or that somebody is helping now.</summary>
/// <param name="Active">Somebody was let in; else it waits for the code.</param>
/// <param name="Until">When the request, or the access, ends by itself.</param>
/// <param name="By">Who was let in.</param>
/// <param name="Mine">The caller is the one who was let in. Only they get <paramref name="Panels"/>.</param>
public sealed record LiveHelpView(string Id, int Slot, bool Active, DateTimeOffset AskedAt, DateTimeOffset Until, int Minutes, string? By, bool Mine, IReadOnlyList<LiveHelpPanel> Panels);

/// <summary>
/// Live help with consent (docs/live-help.md). Somebody at the page behind the room's QR code asks for it and gets a code to read out; a signed-in person who may see the room
/// types the code and may then see and control that room's touch panels, through temporary share links that only work for them. It ends when the time is up, at once from the
/// room or by the helper, and with the room's code, program or permission. Everything is in memory only: a restart ends it. With nothing open nothing runs.
/// </summary>
public sealed class LiveHelp : IDisposable
{
    public const int DefaultMinutes = 30, MaxTries = 5, MaxPanels = 20;
    /// <summary>What the room can choose from.</summary>
    public static readonly IReadOnlyList<int> Choices = [15, 30, 60];
    /// <summary>How long a request waits for somebody to type its code.</summary>
    public static readonly TimeSpan WaitFor = TimeSpan.FromMinutes(10);

    private sealed class Session
    {
        public required string Id, Code, Source, Program;
        public required int Slot, Minutes;
        public required DateTimeOffset AskedAt, Until;
        public int Tries;
        public Principal? Helper;
        public List<(ShareLink Link, uint IpId, string Name)> Panels = [];
    }

    private readonly Processor _processor;
    private readonly ShareStore _shares;
    private readonly RoomModels _rooms;
    private readonly RoomHelpLinks _links;
    private readonly SlotLocks _locks;
    private readonly Func<Principal, int, bool> _stillMay;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Timer? _timer;
    private readonly Dictionary<int, Session> _open = new();
    private bool _disposed;

    /// <param name="stillMay">Whether this person may still see the slot: their account wasn't switched off or limited to other slots since.</param>
    /// <param name="timer">Look every second while something is open; off in tests, which call <see cref="Tick"/>.</param>
    public LiveHelp(Processor processor, ShareStore shares, RoomModels rooms, RoomHelpLinks links, SlotLocks locks, Func<Principal, int, bool> stillMay, Func<DateTimeOffset>? clock = null, bool timer = true)
    {
        _processor = processor; _shares = shares; _rooms = rooms; _links = links; _locks = locks; _stillMay = stillMay;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        if (timer) _timer = new Timer(_ => Tick());
        links.Ended += _ => Tick();
    }

    /// <summary>It ended by itself: the slot and a sentence. Raised outside the lock.</summary>
    public event Action<int, string>? Ended;

    /// <summary>The person in the room asks. The code is given once, to them.</summary>
    /// <param name="source">The id of the room's QR code they came with.</param>
    public (LiveHelpView View, string Code) Ask(int slot, string source, int minutes)
    {
        if (!Choices.Contains(minutes)) throw new RoomAccessException("Choose how long from the list.", 400);
        Tick();
        lock (_gate)
        {
            if (_disposed || !Allowed(slot, source)) throw new RoomAccessException("Letting support in isn't turned on for this room.", 403);
            if (_open.TryGetValue(slot, out var had)) throw new RoomAccessException(had.Helper != null ? "Support is already in this room's panels." : "Somebody in this room already asked. Cancel that first to get a new code.");
            var s = _processor.Slot(slot);
            if (s.Runtime is not { } program || RoomPanels.Of(s).Count == 0) throw new RoomAccessException("OpenVP doesn't know of a touch panel in this room, so there is nothing that support could see.");
            var now = _clock();
            var o = _open[slot] = new Session
            {
                Id = SecurityFiles.NewId(), Code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture), Source = source, Program = program.ProgramName,
                Slot = slot, Minutes = minutes, AskedAt = now, Until = now + WaitFor
            };
            _timer?.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            return (View(o, null), o.Code);
        }
    }

    /// <summary>Somebody who signed in types the code that the room read out to them.</summary>
    public LiveHelpView Claim(int slot, string? code, Principal helper)
    {
        // The consent is for a person. A token or an assistant has nobody to answer for what it presses.
        if (helper is { Kind: PrincipalKind.Token or PrincipalKind.Anonymous } or { ViaHub: true }) throw new RoomAccessException("Only a person can be let in, signed in on this OpenVP itself.", 403);
        if (!helper.CanSlot(slot)) throw new RoomAccessException($"Your account isn't allowed to use slot {slot}.", 403);
        if (_locks.Blocking(slot, helper) is { } l) throw new RoomAccessException(SlotLocks.Message(l), 423);
        Tick();
        string? ended = null;
        try
        {
            lock (_gate)
            {
                if (!_open.TryGetValue(slot, out var o)) throw new RoomAccessException("Nobody in this room is asking for help now.", 404);
                if (o.Helper != null) throw new RoomAccessException("Somebody is already helping this room.");
                var typed = new string((code ?? "").Take(40).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(typed), Encoding.UTF8.GetBytes(o.Code)))
                {
                    if (++o.Tries < MaxTries) throw new RoomAccessException($"That isn't the code the room shows. {MaxTries - o.Tries} {(MaxTries - o.Tries == 1 ? "try" : "tries")} left.", 400);
                    ended = Close(slot, "the wrong code was typed too often");
                    throw new RoomAccessException("That was the wrong code too often. The room has to ask again.", 400);
                }
                var s = _processor.Slot(slot);
                var span = TimeSpan.FromMinutes(o.Minutes);
                foreach (var d in RoomPanels.Of(s).Take(MaxPanels))
                {
                    var name = RoomPanels.NameOf(s, _rooms, d.IpId);
                    o.Panels.Add((_shares.CreateTemporary(slot, s.PublicIpId(d.IpId), $"Live help by {helper.Display}: {name}", ShareLink.LiveHelp, span, internet: false, owner: helper.LockId), d.IpId, name));
                }
                o.Helper = helper;
                o.Until = _clock() + span;
                return View(o, helper);
            }
        }
        finally { if (ended != null) Ended?.Invoke(slot, ended); }
    }

    /// <summary>What is open in the rooms the caller may see. Null is the room itself, which owns nothing.</summary>
    public IReadOnlyList<LiveHelpView> List(Principal? caller)
    {
        lock (_gate) return _open.Values.Where(o => o.Until > _clock() && caller?.CanSlot(o.Slot) != false).OrderBy(o => o.AskedAt).Select(o => View(o, caller)).ToList();
    }

    public LiveHelpView? Get(int slot, Principal? caller = null) { lock (_gate) return _open.TryGetValue(slot, out var o) && o.Until > _clock() ? View(o, caller) : null; }

    /// <summary>Somebody in the room ends it, or takes the request back. Null when nothing was open.</summary>
    public LiveHelpView? EndFromRoom(int slot)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(slot, out var o)) return null;
            var was = View(o, null);
            Close(slot, "");
            return was;
        }
    }

    /// <summary>The helper is done, or somebody who may revoke share links ends it.</summary>
    public LiveHelpView EndBy(int slot, Principal caller)
    {
        lock (_gate)
        {
            if (!caller.CanSlot(slot) || !_open.TryGetValue(slot, out var o)) throw new RoomAccessException("There is no live help in this room now.", 404);
            if (o.Helper?.LockId != caller.LockId && !caller.Has(Perm.Share)) throw new RoomAccessException("Only the room, whoever was let in, or somebody who may revoke share links can end this.", 403);
            var was = View(o, caller);
            Close(slot, "");
            return was;
        }
    }

    /// <summary>Ends what is over.</summary>
    public void Tick()
    {
        var said = new List<(int, string)>();
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var o in _open.Values.ToList())
                if (Over(o) is { } why) said.Add((o.Slot, Close(o.Slot, why)!));
        }
        foreach (var (slot, text) in said) Ended?.Invoke(slot, text);
    }

    private bool Allowed(int slot, string source) => _links.Get(slot) is { LiveHelp: true } l && l.Id == source;

    private string? Over(Session o)
    {
        if (o.Until <= _clock()) return o.Helper != null ? "the time was up" : "nobody typed the code in time";
        if (!Allowed(o.Slot, o.Source)) return "it was turned off for the room, or the room got a new QR code";
        var s = _processor.Slot(o.Slot);
        if (s.Runtime?.ProgramName != o.Program || o.Panels.Any(p => s.PublicIpId(p.IpId) != p.Link.IpId)) return "the room's program was changed";
        if (o.Helper == null) return null;
        if (!_stillMay(o.Helper, o.Slot)) return $"the account of {o.Helper.Display} may no longer see this room";
        return o.Panels.Any(p => _shares.IsActive(p.Link.Id)) ? null : "its links were revoked";
    }

    // With the lock held.
    private string? Close(int slot, string reason)
    {
        if (!_open.Remove(slot, out var o)) return null;
        foreach (var p in o.Panels) _shares.Revoke(p.Link.Id);
        if (_open.Count == 0 && !_disposed) _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return o.Helper != null ? $"Live help by {o.Helper.Display} in slot {slot} ended: {reason}" : $"The request for live help in slot {slot} ended: {reason}";
    }

    private static LiveHelpView View(Session o, Principal? caller)
    {
        var mine = o.Helper != null && caller != null && o.Helper.LockId == caller.LockId;
        return new(o.Id, o.Slot, o.Helper != null, o.AskedAt, o.Until, o.Minutes, o.Helper?.Display, mine, mine ? o.Panels.Select(p => new LiveHelpPanel(p.IpId, p.Name, "/s/" + p.Link.Token)).ToList() : []);
    }

    public void Dispose()
    {
        var said = new List<(int, string)>();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var slot in _open.Keys.ToList()) said.Add((slot, Close(slot, "OpenVP was stopped")!));
        }
        _timer?.Dispose();
        foreach (var (slot, text) in said) Ended?.Invoke(slot, text);
    }
}
