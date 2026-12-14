using System.Globalization;
using System.Text;

namespace OpenVP.Core;

/// <summary>
/// A fault put on a device simulator to test how a program copes with a device that misbehaves. Faults are runtime state: they are
/// not saved with the simulator, and they go away when cleared, when their duration runs out, or when the simulator's state is reset.
/// </summary>
/// <param name="Kind">One of <see cref="SimFaultSet.Kinds"/>.</param>
/// <param name="DelayMs">For <c>delay</c>: extra milliseconds before every reply.</param>
/// <param name="JitterMs">For <c>delay</c>: up to this many more milliseconds, chosen at random for each reply.</param>
/// <param name="Percent">For <c>drop</c> and <c>garbage</c>: how many replies in a hundred it hits.</param>
/// <param name="Seed">For <c>drop</c>, <c>garbage</c> and <c>delay</c> jitter: a seed, so the same replies are hit each run. Null for random.</param>
/// <param name="Mode">For <c>garbage</c>: <c>replace</c> (send <see cref="Text"/> instead), <c>corrupt</c> (change some characters) or <c>truncate</c> (cut the reply in half).</param>
/// <param name="Text">For <c>garbage</c> in <c>replace</c> mode: what to send instead (escapes like <c>\r</c> and <c>\xNN</c> work).</param>
public sealed record SimFault(string Kind, int DelayMs = 0, int JitterMs = 0, int Percent = 100, int? Seed = null, string Mode = "", string Text = "")
{
    public DateTimeOffset Since { get; init; } = DateTimeOffset.Now;
    /// <summary>When it clears itself, or null if it stays until cleared.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>A short description for logs and the activity feed: "delay 500 ms ± 100 ms".</summary>
    public string Describe() => Kind switch
    {
        SimFaultSet.Delay => $"delay {DelayMs} ms" + (JitterMs > 0 ? $" + up to {JitterMs} ms" : ""),
        SimFaultSet.Drop => $"drop {Percent}% of replies" + (Seed is { } s ? $" (seed {s})" : ""),
        SimFaultSet.Garbage => $"garbage ({Mode}" + (Mode == "replace" ? $" with {SimText.Escape(SimText.Unescape(Text))}" : "") + (Percent < 100 ? $", {Percent}% of replies" : "") + ")",
        SimFaultSet.Offline => "offline",
        SimFaultSet.RefuseConnections => "refuse connections",
        _ => Kind
    };
}

/// <summary>What happens to one outgoing message under the active faults.</summary>
public readonly record struct SimFaultPlan(bool Drop, string Text, int DelayMs, string? Why);

/// <summary>
/// The active faults of one simulator, at most one of each kind, with the timers that clear them. <see cref="Plan"/> decides what
/// happens to each message the simulator would send; <see cref="SimHost"/> applies it and does the socket side (offline, refusing
/// connections, disconnecting clients). It touches no sockets, so it is tested on its own.
/// </summary>
public sealed class SimFaultSet : IDisposable
{
    public const string Offline = "offline", Delay = "delay", Drop = "drop", Garbage = "garbage", Disconnect = "disconnect", RefuseConnections = "refuse_connections";
    /// <summary>Every kind. <c>disconnect</c> is an action (it closes the clients once), not a fault that stays.</summary>
    public static readonly IReadOnlyList<string> Kinds = [Offline, Delay, Drop, Garbage, Disconnect, RefuseConnections];
    public const int MaxDurationMs = 24 * 3600 * 1000;

    private readonly object _gate = new();
    private readonly Dictionary<string, (SimFault Fault, Timer? Timer)> _active = new(StringComparer.Ordinal);
    private Random _random = new();
    private bool _disposed;

    /// <summary>Raised (outside the lock) whenever a fault is added or removed.</summary>
    public event Action? Changed;

    public IReadOnlyList<SimFault> Active { get { lock (_gate) return _active.Values.Select(v => v.Fault).OrderBy(f => f.Since).ToList(); } }
    public bool Any { get { lock (_gate) return _active.Count > 0; } }
    public bool IsOffline => Has(Offline);
    public bool IsRefusing => Has(RefuseConnections);
    public bool Has(string kind) { lock (_gate) return _active.ContainsKey(kind); }

    /// <summary>The kind in its usual spelling (<c>refuse</c> and <c>Refuse-Connections</c> are <c>refuse_connections</c>). Throws ArgumentException for an unknown one.</summary>
    public static string NormalizeKind(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant().Replace('-', '_');
        if (k is "refuse" or "refuse_connection") k = RefuseConnections;
        if (k is "corrupt") k = Garbage;
        if (!Kinds.Contains(k)) throw new ArgumentException($"The fault kind must be one of {string.Join(", ", Kinds)}.");
        return k;
    }

    /// <summary>Normalizes a fault's kind and values and checks them. Throws ArgumentException with the problem.</summary>
    public static SimFault Validate(SimFault f)
    {
        var kind = NormalizeKind(f.Kind);
        if (f.DelayMs is < 0 or > 60_000) throw new ArgumentException("delayMs must be 0-60000.");
        if (f.JitterMs is < 0 or > 60_000) throw new ArgumentException("jitterMs must be 0-60000.");
        if (f.Percent is < 0 or > 100) throw new ArgumentException("percent must be 0-100.");
        if ((f.Text ?? "").Length > 2000) throw new ArgumentException("The replacement text can be at most 2000 characters.");
        if (kind == Delay && f.DelayMs == 0 && f.JitterMs == 0) throw new ArgumentException("A delay fault needs delayMs (and optionally jitterMs).");
        var mode = (f.Mode ?? "").Trim().ToLowerInvariant();
        if (kind == Garbage)
        {
            if (mode.Length == 0) mode = string.IsNullOrEmpty(f.Text) ? "corrupt" : "replace";
            if (mode is not ("replace" or "corrupt" or "truncate")) throw new ArgumentException("A garbage fault's mode is replace, corrupt or truncate.");
            if (mode == "replace" && string.IsNullOrEmpty(f.Text)) throw new ArgumentException("A garbage fault in replace mode needs text to send instead.");
        }
        else mode = "";
        return f with { Kind = kind, Mode = mode, Text = kind == Garbage ? f.Text ?? "" : "" };
    }

    /// <summary>Adds a fault (replacing one of the same kind). With a duration it clears itself after that many milliseconds.
    /// <c>disconnect</c> is not kept: the caller closes the clients.</summary>
    public SimFault Inject(SimFault fault, int? durationMs = null)
    {
        var f = Validate(fault);
        if (durationMs is < 1 or > MaxDurationMs) throw new ArgumentException($"durationMs must be 1-{MaxDurationMs}.");
        f = f with { Since = DateTimeOffset.Now, Until = durationMs is { } d ? DateTimeOffset.Now.AddMilliseconds(d) : null };
        if (f.Kind == Disconnect) return f;
        Timer? old;
        lock (_gate)
        {
            if (_disposed) return f;
            old = _active.TryGetValue(f.Kind, out var prev) ? prev.Timer : null;
            if (f.Seed is { } seed) _random = new Random(seed);
            Timer? timer = null;
            if (durationMs is { } ms)
            {
                var mine = f;
                timer = new Timer(_ => Expire(mine), null, ms, Timeout.Infinite);
            }
            _active[f.Kind] = (f, timer);
        }
        old?.Dispose();
        Changed?.Invoke();
        return f;
    }

    private void Expire(SimFault f)
    {
        Timer? t = null;
        lock (_gate)
        {
            if (!_active.TryGetValue(f.Kind, out var cur) || !ReferenceEquals(cur.Fault, f)) return; // replaced since
            t = cur.Timer;
            _active.Remove(f.Kind);
        }
        t?.Dispose();
        Changed?.Invoke();
    }

    /// <summary>Removes one kind of fault, or all of them when <paramref name="kind"/> is null. Returns how many were removed.</summary>
    public int Clear(string? kind = null)
    {
        var only = kind == null ? null : NormalizeKind(kind);
        List<Timer?> timers;
        lock (_gate)
        {
            var keys = _active.Keys.Where(k => only == null || k == only).ToList();
            timers = keys.Select(k => _active[k].Timer).ToList();
            foreach (var k in keys) _active.Remove(k);
        }
        foreach (var t in timers) t?.Dispose();
        if (timers.Count > 0) Changed?.Invoke();
        return timers.Count;
    }

    /// <summary>What happens to a message the simulator is about to send: dropped, changed, and/or held back.</summary>
    public SimFaultPlan Plan(string text)
    {
        lock (_gate)
        {
            if (_active.Count == 0) return new SimFaultPlan(false, text, 0, null);
            if (_active.ContainsKey(Offline)) return new SimFaultPlan(true, text, 0, "offline");
            if (_active.TryGetValue(Drop, out var drop) && Hit(drop.Fault.Percent)) return new SimFaultPlan(true, text, 0, "dropped");
            string? why = null;
            if (_active.TryGetValue(Garbage, out var g) && Hit(g.Fault.Percent))
            {
                text = g.Fault.Mode switch
                {
                    "replace" => SimText.Unescape(g.Fault.Text),
                    "truncate" => text[..(text.Length / 2)],
                    _ => Corrupt(text)
                };
                why = "garbage";
            }
            var delay = 0;
            if (_active.TryGetValue(Delay, out var d))
            {
                delay = d.Fault.DelayMs + (d.Fault.JitterMs > 0 ? _random.Next(0, d.Fault.JitterMs + 1) : 0);
                why = why == null ? $"delayed {delay} ms" : $"{why}, delayed {delay} ms";
            }
            return new SimFaultPlan(false, text, delay, why);
        }
    }

    private bool Hit(int percent) => percent >= 100 || (percent > 0 && _random.Next(100) < percent);

    /// <summary>Changes about one character in four (at least one) to a random byte.</summary>
    private string Corrupt(string text)
    {
        if (text.Length == 0) return text;
        var sb = new StringBuilder(text);
        var changed = false;
        for (var i = 0; i < sb.Length; i++)
            if (_random.Next(4) == 0) { sb[i] = Different(sb[i]); changed = true; }
        if (!changed) { var i = _random.Next(sb.Length); sb[i] = Different(sb[i]); }
        return sb.ToString();
    }

    private char Different(char c)
    {
        char n;
        do n = (char)_random.Next(0, 256); while (n == c);
        return n;
    }

    /// <summary>The faults as plain objects for JSON (REST and MCP).</summary>
    public IReadOnlyList<object> Describe() => Active.Select(Dto).ToList();

    public static object Dto(SimFault f) => new
    {
        kind = f.Kind,
        description = f.Describe(),
        delayMs = f.Kind == Delay ? f.DelayMs : (int?)null,
        jitterMs = f.Kind == Delay && f.JitterMs > 0 ? f.JitterMs : (int?)null,
        percent = f.Kind is Drop or Garbage ? f.Percent : (int?)null,
        seed = f.Seed,
        mode = f.Kind == Garbage ? f.Mode : null,
        text = f.Kind == Garbage && f.Mode == "replace" ? f.Text : null,
        since = f.Since.ToString("O", CultureInfo.InvariantCulture),
        until = f.Until?.ToString("O", CultureInfo.InvariantCulture),
    };

    public void Dispose()
    {
        List<Timer?> timers;
        lock (_gate) { _disposed = true; timers = _active.Values.Select(v => v.Timer).ToList(); _active.Clear(); }
        foreach (var t in timers) t?.Dispose();
    }
}
