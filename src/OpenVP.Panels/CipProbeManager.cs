using System.Collections.Concurrent;
using System.Globalization;
using OpenVP.Core;

namespace OpenVP.Panels;

/// <summary>
/// EXPERIMENTAL (Labs: <c>cip-device-probe</c>). Owns the live <see cref="CipDeviceClient"/> sessions ("probes") that the web page,
/// the REST API and the MCP tools start: each connects out to a real Crestron processor as a device at an IP ID and records how the
/// processor drives it. A probe that ends (the processor closes, the network drops) stays listed with its records until it is
/// removed, so what it saw can still be read and exported. Everything stops when the Labs switch goes off.
/// </summary>
public sealed class CipProbeManager : IAsyncDisposable, IDisposable
{
    /// <summary>The most probes kept at once, running or ended. Starting one more removes the oldest ended probe, or is refused if all are running.</summary>
    public const int MaxProbes = 8;
    /// <summary>The most records each probe keeps; older ones are dropped.</summary>
    public const int MaxRecordsPerProbe = 50_000;
    /// <summary>The most log lines each probe keeps.</summary>
    public const int MaxLogLines = 300;

    private readonly Func<bool> _enabled;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<string, Probe> _probes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private int _next;

    /// <param name="enabled">Whether the Labs switch is on; every start is refused while it says false.</param>
    /// <param name="log">Optional: also gets each probe's log lines (the server log).</param>
    public CipProbeManager(Func<bool> enabled, Action<string>? log = null)
    {
        _enabled = enabled;
        _log = log;
    }

    public bool Enabled => _enabled();

    private sealed class Probe(string id, string host, int port, uint ipId, bool longSignOn, string startedBy)
    {
        public string Id { get; } = id;
        public string Host { get; } = host;
        public int Port { get; } = port;
        public uint IpId { get; } = ipId;
        public bool LongSignOn { get; } = longSignOn;
        public string StartedBy { get; } = startedBy;
        public DateTimeOffset Started { get; } = DateTimeOffset.Now;
        public CipDeviceClient? Client { get; set; }
        public string? StartError { get; set; }
        public ConcurrentQueue<string> Log { get; } = new();
    }

    /// <summary>
    /// Connect to <paramref name="host"/> and sign on as a device at <paramref name="ipId"/>. Waits up to <paramref name="wait"/> for the
    /// processor's answer to the sign-on and returns the probe either way (<see cref="CipProbeInfo.State"/> says how far it got). Throws
    /// <see cref="InvalidOperationException"/> when the Labs switch is off or the probe limit is reached, and
    /// <see cref="ArgumentException"/> for a bad host, port or IP ID.
    /// </summary>
    public async Task<CipProbeInfo> StartAsync(string host, int port, uint ipId, bool longSignOn, string startedBy, TimeSpan wait)
    {
        if (!_enabled()) throw new InvalidOperationException("The CIP device probe is switched off in Labs.");
        host = (host ?? "").Trim();
        if (host.Length == 0 || host.Length > 253 || host.Any(char.IsWhiteSpace)) throw new ArgumentException("Give the processor's address (a host name or IP address).");
        if (port is < 1 or > 65535) throw new ArgumentException("The port must be 1-65535 (plain CIP is 41794).");
        if (ipId is < 0x03 or > 0xFE) throw new ArgumentException("The IP ID must be 03-FE (hex).");

        Probe probe;
        lock (_gate)
        {
            if (_probes.Count >= MaxProbes)
            {
                var oldestEnded = _probes.Values.Where(p => p.Client is not { Running: true }).OrderBy(p => p.Started).FirstOrDefault();
                if (oldestEnded == null) throw new InvalidOperationException($"{MaxProbes} probes are already running. Stop one first.");
                Forget(oldestEnded);
            }
            var id = (++_next).ToString(CultureInfo.InvariantCulture);
            probe = new Probe(id, host, port, ipId, longSignOn, startedBy);
            _probes[id] = probe;
        }

        var client = new CipDeviceClient(host, port, ipId, longSignOn, line => AddLog(probe, line)) { MaxRecords = MaxRecordsPerProbe };
        probe.Client = client;
        AddLog(probe, $"probe {probe.Id} started by {startedBy}: {host}:{port}, IP ID {ipId:X2}, {(longSignOn ? "long 0x01" : "short 0x0A")} sign-on");
        var answer = client.StartAsync();
        try { await answer.WaitAsync(wait); }
        catch (TimeoutException) { AddLog(probe, $"no answer to the sign-on within {wait.TotalSeconds:0} s; still listening"); }
        catch (Exception e) { probe.StartError = $"{e.GetType().Name}: {e.Message}"; }
        return Info(probe);
    }

    /// <summary>Stop a probe and remove it with its records. False if there is no such probe.</summary>
    public bool Remove(string id)
    {
        if (!_probes.TryGetValue(id, out var p)) return false;
        lock (_gate) Forget(p);
        return true;
    }

    /// <summary>Stop every probe and remove them (the Labs switch went off, or the server is stopping).</summary>
    public void RemoveAll(string reason)
    {
        lock (_gate)
            foreach (var p in _probes.Values.ToList())
            {
                AddLog(p, reason);
                Forget(p);
            }
    }

    private void Forget(Probe p)
    {
        _probes.TryRemove(p.Id, out _);
        var c = p.Client;
        if (c != null) _ = Task.Run(async () => { try { await c.DisposeAsync(); } catch { } });
    }

    public IReadOnlyList<CipProbeInfo> List() => _probes.Values.OrderBy(p => int.Parse(p.Id, CultureInfo.InvariantCulture)).Select(Info).ToList();

    public CipProbeInfo? Get(string id) => _probes.TryGetValue(id, out var p) ? Info(p) : null;

    /// <summary>The probe's records after <paramref name="since"/> (a record's Seq; 0 for all), at most <paramref name="max"/>, with its command joins and log.</summary>
    public CipProbeRecords? Records(string id, long since, int max)
    {
        if (!_probes.TryGetValue(id, out var p)) return null;
        var c = p.Client;
        var recs = c?.RecordsSince(since, Math.Clamp(max, 1, 5000)) ?? [];
        var commands = c?.CommandJoinsSeen.OrderBy(kv => kv.Key.Component, StringComparer.Ordinal).ThenBy(kv => kv.Key.Kind).ThenBy(kv => kv.Key.SmartObject).ThenBy(kv => kv.Key.Join)
            .Select(kv => new CipProbeJoin(kv.Key.ToString(), kv.Key.Kind.ToString(), kv.Key.Join, kv.Key.SmartObject, kv.Key.Component, Show(kv.Value))).ToList() ?? [];
        return new CipProbeRecords(Info(p), recs.Select(View).ToList(), recs.Count > 0 ? recs[^1].Seq : since, c?.LastSeq ?? 0, commands, p.Log.ToArray());
    }

    /// <summary>Send one feedback join from the probe (device → processor). Throws when there is no such probe, or it isn't connected.</summary>
    public async Task SendJoin(string id, JoinKey key, object value)
    {
        if (!_probes.TryGetValue(id, out var p) || p.Client is not { } c) throw new KeyNotFoundException($"There is no probe {id}.");
        if (!c.Running) throw new InvalidOperationException($"Probe {id} is no longer connected ({c.EndReason ?? "ended"}).");
        if (!c.Registered) AddLog(p, $"sending {key} although the processor has not accepted the sign-on");
        await c.SendJoin(key, value);
    }

    /// <summary>Parse an IP ID as written in the console: hex, with or without 0x ("11", "0x11").</summary>
    public static bool TryIpId(string? s, out uint ipId)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ipId) && ipId is >= 0x03 and <= 0xFE;
    }

    /// <summary>
    /// A join from its parts as typed: <paramref name="kind"/> digital/analog/serial (or d/a/s), <paramref name="join"/> 1-65535, and an optional
    /// <paramref name="smartObject"/> (blank or 0 for the device's own joins), and an optional <paramref name="component"/> path ("c04", "c12.c01",
    /// "x3E8") for a join of one of the device's components. <paramref name="join"/> may also be the short form "d3", "a2", "so5.s1" or "c06.a21",
    /// with <paramref name="kind"/> left blank.
    /// </summary>
    public static bool TryJoin(string? kind, string? join, string? smartObject, out JoinKey key, out string? error, string? component = null)
    {
        key = default;
        error = null;
        kind = (kind ?? "").Trim();
        join = (join ?? "").Trim();
        smartObject = (smartObject ?? "").Trim();
        component = string.IsNullOrWhiteSpace(component) ? null : component.Trim();
        if (kind.Length == 0)
        {
            var m = System.Text.RegularExpressions.Regex.Match(join, @"^((?:[cx][0-9a-f]+\.)+)?(?:so(\d+)\.)?([das])(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) { error = "Give the join's kind (digital, analog or serial) and number, or the short form d3, a2, s1, so5.d1 or c06.a21."; return false; }
            kind = m.Groups[3].Value;
            join = m.Groups[4].Value;
            if (m.Groups[2].Success) smartObject = m.Groups[2].Value;
            if (m.Groups[1].Success) component = m.Groups[1].Value.TrimEnd('.');
        }
        SigKind k;
        try { k = JoinKey.ParseKind(kind); }
        catch (ArgumentException) { error = "The join's kind is digital, analog or serial."; return false; }
        if (!uint.TryParse(join, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 65535) { error = "The join number must be 1-65535."; return false; }
        uint so = 0;
        if (smartObject.Length > 0 && (!uint.TryParse(smartObject, NumberStyles.None, CultureInfo.InvariantCulture, out so) || so > 65535)) { error = "The smart object ID must be 0-65535."; return false; }
        List<(uint id, bool four)>? path = null;
        if (component != null && (path = Cip.ParseComponent(component)) == null)
        { error = "A component path is one or more of cNN (hex, 00-FF) or xNNNN (hex), joined by dots: c04, c12.c01, x3E8."; return false; }
        // "c4" and "C04" name the same component as "c04": write each segment the way the decoder does.
        key = new JoinKey(k, n, so) { Component = path is null ? null : string.Join(".", path.Select(s => s.four ? $"x{s.id:X}" : $"c{s.id:X2}")) };
        return true;
    }

    /// <summary>
    /// A join value from text, in the join's own type: digital takes true/false, 1/0, high/low, on/off; analog 0-65535; serial any text.
    /// </summary>
    public static bool TryValue(SigKind kind, string? text, out object value, out string? error)
    {
        value = SigValue.Default(kind);
        error = null;
        var t = (text ?? "").Trim();
        switch (kind)
        {
            case SigKind.Digital:
                switch (t.ToLowerInvariant())
                {
                    case "true" or "1" or "high" or "on": value = SigValue.True; return true;
                    case "false" or "0" or "low" or "off": value = SigValue.False; return true;
                    default: error = "A digital value is true or false (1/0, high/low, on/off)."; return false;
                }
            case SigKind.Analog:
                if (ushort.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)) { value = a; return true; }
                error = "An analog value is a whole number 0-65535.";
                return false;
            default:
                value = text ?? "";
                return true;
        }
    }

    private void AddLog(Probe p, string line)
    {
        p.Log.Enqueue($"{DateTimeOffset.Now:HH:mm:ss.fff} {line}");
        while (p.Log.Count > MaxLogLines && p.Log.TryDequeue(out _)) { }
        _log?.Invoke($"[CIP probe {p.Id}] {line}");
    }

    private static CipProbeInfo Info(Probe p)
    {
        var c = p.Client;
        return new CipProbeInfo(p.Id, p.Host, p.Port, $"{p.IpId:X2}", p.LongSignOn ? "long" : "short", State(p, c), c?.ConnectResult.ToString() ?? "Unknown",
            p.StartError ?? (c is { Running: false } ? c.EndReason : null), p.Started, p.StartedBy, c?.LastSeq ?? 0, c?.CommandJoinCount ?? 0);
    }

    private static string State(Probe p, CipDeviceClient? c)
    {
        if (p.StartError != null) return "failed";
        if (c == null) return "starting";
        if (c.ConnectResult == Cip.ConnectResult.Refused) return "refused";
        if (c.Running) return c.Registered ? "registered" : "connecting";
        // Ended. A connection that failed before the processor ever accepted it (refused, unreachable, reset) is "failed";
        // one that was accepted, closed by the processor, or stopped is "ended".
        return c.Registered || c.EndReason is null or "stopped" or "the processor closed the connection" ? "ended" : "failed";
    }

    private static CipProbeRecord View(CipDeviceRecord r) => new(r.Seq, r.Time, r.FromProcessor ? "from-processor" : "to-processor", $"{r.FrameType:X2}",
        r.Key?.ToString(), r.Key?.Kind.ToString(), r.Key?.Join, r.Key?.SmartObject, r.Key?.Component, r.Value is null ? null : Show(r.Value), r.Key == null ? r.Hex : null);

    private static string Show(object v) => v switch { bool b => b ? "true" : "false", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString() ?? "" };

    public async ValueTask DisposeAsync()
    {
        List<Probe> all;
        lock (_gate) { all = _probes.Values.ToList(); _probes.Clear(); }
        foreach (var p in all) if (p.Client is { } c) { try { await c.DisposeAsync(); } catch { } }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>One probe as the page, the REST API and the MCP tools show it. <paramref name="State"/>: connecting, registered, refused, ended or failed.</summary>
public sealed record CipProbeInfo(string Id, string Host, int Port, string IpId, string SignOn, string State, string ConnectResult, string? Ended,
    DateTimeOffset Started, string StartedBy, long Records, int CommandJoins);

/// <summary>One recorded frame. <paramref name="Direction"/> is from-processor (a command the processor sent) or to-processor (feedback the
/// probe sent). A decoded join has <paramref name="Join"/> ("d3", "s1", "so5.a2", a component's "c04.s1") and <paramref name="Value"/>; an unrecognised frame has <paramref name="Hex"/>.</summary>
public sealed record CipProbeRecord(long Seq, DateTimeOffset Time, string Direction, string FrameType, string? Join, string? Kind, uint? Number,
    uint? SmartObject, string? Component, string? Value, string? Hex);

/// <summary>A join the processor has driven, with its latest value.</summary>
public sealed record CipProbeJoin(string Join, string Kind, uint Number, uint SmartObject, string? Component, string Value);

/// <summary>A page of a probe's records. Ask again with <paramref name="Next"/> as <c>since</c> for the ones after.</summary>
public sealed record CipProbeRecords(CipProbeInfo Probe, IReadOnlyList<CipProbeRecord> Records, long Next, long Last,
    IReadOnlyList<CipProbeJoin> CommandJoins, IReadOnlyList<string> Log);
