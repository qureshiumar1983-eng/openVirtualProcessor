using System.Collections.Concurrent;

namespace OpenVP.Core;

/// <summary>
/// Links EISC (Ethernet intersystem communication) endpoints inside the processor.
///
/// Two programs that each declare an EISC with the same IP ID pointing at a local address
/// (127.0.0.2, localhost or 127.0.0.1) are joined: whatever one side sets on its inputs appears
/// on the other side's outputs. This is how a SIMPL Windows slot and a SIMPL# slot share joins,
/// the same pattern people use on real multi-slot processors.
/// </summary>
public sealed class IntersystemBus
{
    private readonly ConcurrentDictionary<uint, List<JoinDevice>> _links = new();
    private readonly object _gate = new();
    // The connection each endpoint holds for each of its peers, so the IP table can say who an EISC is linked to.
    private readonly Dictionary<(JoinDevice endpoint, JoinDevice peer), DeviceConnection> _peerLinks = new();

    // EISCs whose links are held down by an injected fault (slot, IP ID), with when it started, when it ends and the timer that ends it.
    private readonly Dictionary<(int Slot, uint IpId), (EiscFault Fault, Timer? Timer)> _down = new();

    /// <summary>Raised (outside the lock) when an EISC's links are taken down (true) or brought back up (false) by a fault.
    /// The remote EISC manager follows it for links to other machines.</summary>
    public event Action<int, uint, bool>? LinkDownChanged;

    /// <summary>Optional: describes a slot for the IP table ("slot 2 · MyProgram"). Set by the processor.</summary>
    public Func<int, string>? DescribeSlot { get; set; }

    private void Link(JoinDevice endpoint, JoinDevice peer)
    {
        var c = new DeviceConnection("EISC", "127.0.0.2")
        {
            Peer = DescribeSlot?.Invoke(peer.Slot) ?? $"slot {peer.Slot}",
            ClientKind = "EISC link to another slot",
            ProbeStatus = "internal link"
        };
        c.SetDetail("Peer slot", peer.Slot.ToString());
        c.SetDetail("Peer IP ID", peer.IpId.ToString("X2"));
        c.SetDetail("Peer type", peer.Type);
        _peerLinks[(endpoint, peer)] = c;
        endpoint.AttachConnection(c);
    }

    private void Unlink(JoinDevice endpoint, JoinDevice peer)
    {
        if (_peerLinks.Remove((endpoint, peer), out var c)) endpoint.DetachConnection(c);
    }

    public static bool IsLocalAddress(string address) =>
        address is "127.0.0.1" or "127.0.0.2" or "localhost" or "::1" or "";

    /// <summary>Attach an EISC endpoint. Returns how many peers it is now linked to.</summary>
    public int Attach(JoinDevice endpoint)
    {
        lock (_gate)
        {
            var list = _links.GetOrAdd(endpoint.IpId, _ => new List<JoinDevice>());
            if (list.Contains(endpoint)) return list.Count - 1;
            // A slot never links to itself. Another device of the same slot and IP ID is what a replaced program left behind (its
            // runtime was swapped without a clean stop), so drop it and its links before the new one joins.
            foreach (var stale in list.Where(e => e.Slot == endpoint.Slot).ToList()) DetachCore(list, stale);
            list.Add(endpoint);
            endpoint.FeedbackChanged += Forward;

            // Each endpoint counts its peers as connections, so it reports online once linked.
            foreach (var peer in list.Where(p => p != endpoint && p.Slot != endpoint.Slot && !IsDownCore(p) && !IsDownCore(endpoint)))
            {
                Link(peer, endpoint);
                Link(endpoint, peer);
                // Bring the newcomer up to date with what the peer already set.
                foreach (var (k, v) in peer.FeedbackSnapshot()) endpoint.ReceiveInput(k, v, InputSource.Eisc);
                foreach (var (k, v) in endpoint.FeedbackSnapshot()) peer.ReceiveInput(k, v, InputSource.Eisc);
            }
            return list.Count - 1;
        }
    }

    public void Detach(JoinDevice endpoint)
    {
        lock (_gate)
        {
            if (!_links.TryGetValue(endpoint.IpId, out var list)) return;
            DetachCore(list, endpoint);
        }
    }

    private void DetachCore(List<JoinDevice> list, JoinDevice endpoint)
    {
        if (!list.Remove(endpoint)) return;
        endpoint.FeedbackChanged -= Forward;
        foreach (var peer in list)
        {
            Unlink(peer, endpoint);
            Unlink(endpoint, peer);
        }
    }

    /// <summary>How many other endpoints this one is linked to (0 when it isn't attached). For tests and the IP table.</summary>
    public int PeerCount(JoinDevice endpoint)
    {
        lock (_gate) return _links.TryGetValue(endpoint.IpId, out var list) && list.Contains(endpoint) && !IsDownCore(endpoint) ? list.Count(p => p != endpoint && !IsDownCore(p)) : 0;
    }

    private void Forward(JoinDevice source, JoinKey key, object value)
    {
        List<JoinDevice> peers;
        lock (_gate)
        {
            if (!_links.TryGetValue(source.IpId, out var list) || IsDownCore(source)) return;
            peers = list.Where(p => p != source && p.Slot != source.Slot && !IsDownCore(p)).ToList();
            foreach (var p in peers)
            {
                // source's connection to p carries the join out; p's connection to source brings it in.
                if (_peerLinks.TryGetValue((source, p), out var outLink)) { Interlocked.Increment(ref outLink.JoinsOut); outLink.RecordOut(0); }
                if (_peerLinks.TryGetValue((p, source), out var inLink)) { Interlocked.Increment(ref inLink.JoinsIn); inLink.RecordIn(0); }
            }
        }
        foreach (var p in peers) p.ReceiveInput(key, value, InputSource.Eisc);
    }

    // ------------------------------------------------------------------ faults: take an EISC's links down and back up

    private bool IsDownCore(JoinDevice d) => _down.ContainsKey((d.Slot, d.IpId));

    /// <summary>The EISC in this slot with this IP ID has its links held down by a fault.</summary>
    public bool IsDown(int slot, uint ipId) { lock (_gate) return _down.ContainsKey((slot, ipId)); }

    /// <summary>The EISCs whose links are held down now.</summary>
    public IReadOnlyList<EiscFault> Faults { get { lock (_gate) return _down.Values.Select(v => v.Fault).OrderBy(f => f.Slot).ThenBy(f => f.IpId).ToList(); } }

    /// <summary>
    /// Takes the links of the EISC with this IP ID in this slot down, as if the network between it and its peers failed: its links to
    /// other slots end (both ends go offline unless something else is connected) and joins stop flowing both ways; a remote EISC link
    /// on it is closed too and stays closed. It holds even if the program is reloaded. With a duration it comes back by itself.
    /// Returns the fault.
    /// </summary>
    public EiscFault TakeDown(int slot, uint ipId, int? durationMs = null)
    {
        if (durationMs is < 1 or > SimFaultSet.MaxDurationMs) throw new ArgumentException($"durationMs must be 1-{SimFaultSet.MaxDurationMs}.");
        var f = new EiscFault(slot, ipId, DateTimeOffset.Now, durationMs is { } d ? DateTimeOffset.Now.AddMilliseconds(d) : null);
        Timer? old;
        bool wasDown;
        lock (_gate)
        {
            wasDown = _down.TryGetValue((slot, ipId), out var prev);
            old = prev.Timer;
            Timer? timer = durationMs is { } ms ? new Timer(_ => Expire(f), null, ms, Timeout.Infinite) : null;
            _down[(slot, ipId)] = (f, timer);
            if (!wasDown && _links.TryGetValue(ipId, out var list) && list.FirstOrDefault(e => e.Slot == slot) is { } ep)
                foreach (var peer in list.Where(p => p != ep && p.Slot != slot))
                {
                    Unlink(peer, ep);
                    Unlink(ep, peer);
                }
        }
        old?.Dispose();
        if (!wasDown) LinkDownChanged?.Invoke(slot, ipId, true);
        return f;
    }

    private void Expire(EiscFault f)
    {
        lock (_gate) if (!_down.TryGetValue((f.Slot, f.IpId), out var cur) || !ReferenceEquals(cur.Fault, f)) return; // replaced or cleared since
        BringUp(f.Slot, f.IpId);
    }

    /// <summary>Ends a <see cref="TakeDown"/>: the EISC links to its peers again and both sides are brought up to date, as when a
    /// program starts. Returns false if it wasn't down.</summary>
    public bool BringUp(int slot, uint ipId)
    {
        Timer? t;
        lock (_gate)
        {
            if (!_down.Remove((slot, ipId), out var cur)) return false;
            t = cur.Timer;
            if (_links.TryGetValue(ipId, out var list) && list.FirstOrDefault(e => e.Slot == slot) is { } ep)
                foreach (var peer in list.Where(p => p != ep && p.Slot != slot && !IsDownCore(p)))
                {
                    Link(peer, ep);
                    Link(ep, peer);
                    foreach (var (k, v) in peer.FeedbackSnapshot()) ep.ReceiveInput(k, v, InputSource.Eisc);
                    foreach (var (k, v) in ep.FeedbackSnapshot()) peer.ReceiveInput(k, v, InputSource.Eisc);
                }
        }
        t?.Dispose();
        LinkDownChanged?.Invoke(slot, ipId, false);
        return true;
    }

    /// <summary>Brings every held-down EISC of a slot (or of every slot) back up. Returns how many.</summary>
    public int BringUpAll(int? slot = null)
    {
        List<(int, uint)> keys;
        lock (_gate) keys = _down.Keys.Where(k => slot == null || k.Slot == slot).ToList();
        return keys.Count(k => BringUp(k.Item1, k.Item2));
    }
}

/// <summary>An EISC whose links are held down by an injected fault.</summary>
public sealed record EiscFault(int Slot, uint IpId, DateTimeOffset Since, DateTimeOffset? Until);
