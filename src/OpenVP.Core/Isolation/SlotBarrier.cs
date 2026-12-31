using System.Net;
using System.Net.Sockets;

namespace OpenVP.Core.Isolation;

/// <summary>
/// What is known of a slot's loaded program for keeping it away from real devices: which of its assemblies can't be kept in, what it listens on, and which addresses its plain
/// .NET calls went to. Written as the program is loaded and connects; read by <see cref="Fuzzing.SlotSafety"/> and <see cref="Fuzzing.NetworkFence"/>. Thread-safe.
/// </summary>
public sealed class SlotBarrier
{
    private const int Max = 50;
    private readonly object _gate = new();
    private readonly List<string> _loose = new();
    private readonly List<string> _reached = new();
    private readonly List<WeakReference<object>> _listeners = new();

    /// <summary>Each assembly that can't be kept in, as a phrase: <c>Room.dll uses System.Diagnostics.Process.Start</c>.</summary>
    public IReadOnlyList<string> Loose { get { lock (_gate) return _loose.ToList(); } }

    /// <summary>The addresses plain .NET calls connected or sent to, other than a simulator, since the program was loaded.</summary>
    public IReadOnlyList<string> Reached { get { lock (_gate) return _reached.ToList(); } }

    public void AddLoose(string what) => Add(_loose, what);
    public void AddReached(string address) => Add(_reached, address);
    private void Add(List<string> to, string what) { lock (_gate) if (to.Count < Max && !to.Contains(what)) to.Add(what); }

    /// <summary>A <see cref="Socket"/>, <see cref="TcpListener"/> or <see cref="UdpClient"/> of the program that receives.</summary>
    public void Listens(object listener)
    {
        lock (_gate)
        {
            _listeners.RemoveAll(w => !w.TryGetTarget(out var x) || ReferenceEquals(x, listener));
            if (_listeners.Count < 200) _listeners.Add(new(listener));
        }
    }

    /// <summary>The program itself receives on this port now.</summary>
    internal bool ListensOn(string protocol, int port)
    {
        lock (_gate) return _listeners.Any(w => w.TryGetTarget(out var l) && Port(l, protocol) == port);
    }

    private static int? Port(object listener, string protocol)
    {
        try
        {
            var s = listener switch { TcpListener t => t.Server, UdpClient u => u.Client, _ => listener as Socket };
            if (s is not { IsBound: true } || (s.ProtocolType == ProtocolType.Udp ? "udp" : "tcp") != protocol || protocol == "tcp" && s.Connected) return null;
            return (s.LocalEndPoint as IPEndPoint)?.Port;
        }
        catch (Exception e) when (e is ObjectDisposedException or SocketException) { return null; } // closed
    }

    internal void ProgramUnloaded() { lock (_gate) { _loose.Clear(); _reached.Clear(); _listeners.Clear(); } }
}
