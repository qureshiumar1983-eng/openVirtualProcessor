using System.Collections.Concurrent;
using System.Net;

namespace OpenVP.Core.Fuzzing;

/// <summary>
/// While it is up, a slot's program can only reach the slot's own device simulators and what it listens on itself: every other address, also on this
/// computer (another slot's program, OpenVP's own pages), is refused before a connection is made. <see cref="NetworkRedirects.Resolve"/> asks it, and so does each place that opens a connection without asking for a redirect.
/// Code that opens sockets outside .NET (a native library) isn't seen. Costs one field read while it is down. Thread-safe.
/// </summary>
public sealed class NetworkFence
{
    private const int MaxRemembered = 50;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, byte> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private volatile int _up;

    public bool IsUp => _up > 0;

    /// <summary>Whether this address (protocol, host, port) belongs to the slot.</summary>
    internal Func<string, string, int, bool> Mine { get; set; } = (_, _, _) => false;

    /// <summary>Addresses the program tried to reach since the fence went up (at most 50 are remembered).</summary>
    public IReadOnlyList<string> Blocked => _blocked.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Puts the fence up until the handle is disposed.</summary>
    public IDisposable Raise()
    {
        lock (_gate) { if (_up == 0) _blocked.Clear(); _up++; }
        return new Handle(this);
    }

    /// <summary>Why the program may not connect or send to this address now, or null when it may.</summary>
    public string? Refuse(string? host, int port, string protocol = "tcp")
    {
        if (_up == 0 || Mine(protocol, (host ?? "").Trim(), port)) return null;
        var to = $"{host}:{port}";
        if (!IsNowhere(host, port) && _blocked.Count < MaxRemembered) _blocked.TryAdd(to, 0);
        return $"OpenVP is testing this slot and keeps it away from real devices: {to} isn't a simulator.";
    }

    /// <summary>Where a connection that was refused is sent: nothing listens there.</summary>
    internal static bool IsNowhere(string? host, int port) => port == 1 && IsThisComputer(host);

    public static bool IsThisComputer(string? host)
    {
        var h = (host ?? "").Trim().Trim('[', ']');
        return h.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip));
    }

    private sealed class Handle(NetworkFence f) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) lock (f._gate) f._up--; }
    }
}
