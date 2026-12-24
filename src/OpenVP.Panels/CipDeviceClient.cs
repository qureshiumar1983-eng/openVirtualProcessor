using System.Collections.Concurrent;
using System.Net.Sockets;
using OpenVP.Core;

namespace OpenVP.Panels;

/// <summary>
/// EXPERIMENTAL. The reverse of <see cref="CipServer"/>: instead of OpenVP being the processor that panels connect to,
/// this connects OUT to a real Crestron processor (CP4, RMC4, …) over CIP and signs on as a DEVICE at a chosen IP ID —
/// the "slave"/gateway role. A processor that has a device (for example a <c>DmNvx</c>) declared at that IP ID will then
/// drive it: it sends the device its output joins (commands — "set stream URL", "start", "select input"), and expects
/// feedback joins back. This client records everything the processor sends and lets you send feedback joins in reply, so
/// you can map a real device's join layout by watching your own processor drive it — no real device required, and without
/// decompiling anything.
///
/// <para>
/// It reuses the <see cref="Cip"/> codec unchanged, because the join data grammar is the same in both directions. What is
/// new, and provisional until tried against hardware, is the sign-on: a processor's device-registration handshake (how a
/// device announces it is, say, an NVX, and any capabilities exchange that follows) is not exercised by the panel path and
/// is not fully known. So this client logs and records EVERY frame and every sub-packet it does not understand — those
/// unknowns are exactly the handshake still to be worked out. Turn them into facts against a real processor, then teach the
/// client to answer them.
/// </para>
///
/// <para>
/// This terminates plain CIP only. A processor in secured mode (TLS on the secure CIP port, authentication) is not handled;
/// run the processor unsecured for mapping. See <see cref="Cip.DecodeConnectResponse"/> for how an accept is read.
/// </para>
/// </summary>
public sealed class CipDeviceClient : IAsyncDisposable, IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly uint _ipId;
    private readonly bool _longSignOn;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentQueue<CipDeviceRecord> _records = new();
    private readonly TaskCompletionSource<Cip.ConnectResult> _registered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ICipTransport? _transport;
    private Task? _loop;
    private Task? _heartbeat;
    private int _signOnSent;
    private volatile int _disposed;

    /// <summary>The most frames kept in <see cref="Records"/>; older ones are dropped so a long run cannot grow without limit.</summary>
    public int MaxRecords { get; init; } = 200_000;

    /// <summary>How often to send the processor a heartbeat once registered. Off if <see cref="TimeSpan.Zero"/>.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <param name="host">The processor's address.</param>
    /// <param name="port">The CIP port, normally 41794 (plain CIP).</param>
    /// <param name="ipId">The IP ID to sign on as — the one a device (for example a <c>DmNvx</c>) is declared at in the program.</param>
    /// <param name="longSignOn">Which <see cref="Cip.ConnectRequestPacket"/> form to send (see its summary); the real NVX form is not yet confirmed.</param>
    /// <param name="log">Optional: called with a line for each handshake step, connect result, and unknown frame or sub-packet.</param>
    public CipDeviceClient(string host, int port, uint ipId, bool longSignOn = true, Action<string>? log = null)
    {
        _host = host;
        _port = port;
        _ipId = ipId;
        _longSignOn = longSignOn;
        _log = log;
    }

    /// <summary>The IP ID this client signs on as.</summary>
    public uint IpId => _ipId;

    /// <summary>True once the processor has accepted the sign-on.</summary>
    public bool Registered { get; private set; }

    /// <summary>The processor's answer to the sign-on, once it has replied.</summary>
    public Cip.ConnectResult ConnectResult { get; private set; } = Cip.ConnectResult.Unknown;

    /// <summary>Raised for every record: each frame from the processor (decoded joins and unrecognised frames alike) and each
    /// feedback join this client sends. Raised on the thread that made the record; keep handlers short.</summary>
    public event Action<CipDeviceRecord>? Recorded;

    /// <summary>True from <see cref="StartAsync"/> until the connection ends or the client is disposed.</summary>
    public bool Running => _loop is { IsCompleted: false };

    /// <summary>Why the connection ended (the processor closed it, a network error, or it was stopped); null while it runs.</summary>
    public string? EndReason { get; private set; }

    /// <summary>Everything seen so far, oldest first: joins the processor sent, feedback this client sent, and raw unknown frames.</summary>
    public IReadOnlyList<CipDeviceRecord> Records => _records.ToArray();

    /// <summary>The joins the processor has driven at least once (its command surface), with the latest value of each. Kept as the
    /// frames arrive, so a join stays listed after its record has been dropped from <see cref="Records"/>.</summary>
    public IReadOnlyDictionary<JoinKey, object> CommandJoinsSeen => new Dictionary<JoinKey, object>(_commands);

    /// <summary>How many distinct joins the processor has driven.</summary>
    public int CommandJoinCount => _commands.Count;

    private readonly ConcurrentDictionary<JoinKey, object> _commands = new();

    /// <summary>Connect and run until disposed or the connection drops. Resolves to the connect result, or throws if the connection fails.</summary>
    public Task<Cip.ConnectResult> StartAsync()
    {
        if (_loop != null) throw new InvalidOperationException("Already started.");
        _loop = Task.Run(() => RunAsync(_cts.Token));
        return _registered.Task;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(_host, _port, ct);
            tcp.NoDelay = true;
            _transport = new TcpCipTransport(tcp);
            Log($"connected to {_host}:{_port}; waiting for WhoAreYou to sign on as IP ID {_ipId:X2}");

            while (!ct.IsCancellationRequested)
            {
                if (await _transport.ReadPacketAsync(ct) is not var (type, payload)) { EndReason = "the processor closed the connection"; Log(EndReason); break; }
                Handle(type, payload);
            }
        }
        catch (OperationCanceledException) { EndReason ??= "stopped"; }
        catch (Exception e) when (ct.IsCancellationRequested && e is SocketException or IOException or ObjectDisposedException)
        {
            EndReason ??= "stopped"; // closing the socket to stop fails the read in flight: that is the stop, not an error
        }
        catch (Exception e)
        {
            // A refused or dropped connection, or a packet this client could not handle: say so rather than end silently.
            EndReason = $"{e.GetType().Name}: {e.Message}";
            Log($"connection ended: {EndReason}");
            _registered.TrySetException(e);
        }
        finally
        {
            EndReason ??= "stopped";
            _registered.TrySetResult(ConnectResult);
            try { _transport?.Close(); } catch { }
            tcp.Dispose();
        }
    }

    private void Handle(byte type, byte[] payload)
    {
        switch (type)
        {
            case Cip.WhoAreYou:
                _ = SendSignOnAsync();
                return;

            case Cip.ConnectResponse:
                ConnectResult = Cip.DecodeConnectResponse(type, payload);
                Registered = ConnectResult == Cip.ConnectResult.Accepted;
                Log($"connect response: {ConnectResult} ({Hex(payload)})");
                _registered.TrySetResult(ConnectResult);
                if (Registered && HeartbeatInterval > TimeSpan.Zero) _heartbeat ??= Task.Run(() => HeartbeatLoop(_cts.Token));
                return;

            case Cip.HeartbeatRequest:
                _ = SendRawAsync(Cip.Heartbeat());
                return;

            case Cip.HeartbeatResponse:
                return;

            case Cip.Disconnect:
                Log("processor sent disconnect");
                _transport?.Close();
                return;
        }

        if (type is Cip.Data or Cip.SerialData)
        {
            var unknown = new List<(byte sub, byte[] raw)>();
            var joins = Cip.Decode(type, payload, unknown, components: true);
            foreach (var (key, value) in joins) Record(true, type, key, value, Hex(payload));
            foreach (var (sub, raw) in unknown)
            {
                Log($"unknown sub-packet {sub:X2} in frame {type:X2}: {Hex(raw)}");
                Record(true, type, null, null, Hex(raw));
            }
            if (joins.Count == 0 && unknown.Count == 0)
                Record(true, type, null, null, Hex(payload));
            return;
        }

        // A frame type the panel path never saw. This is the interesting part for the device handshake: record and log it.
        Log($"unknown frame type {type:X2}: {Hex(payload)}");
        Record(true, type, null, null, Hex(payload));
    }

    private async Task SendSignOnAsync()
    {
        if (Interlocked.Exchange(ref _signOnSent, 1) != 0) return; // once
        Log($"sending sign-on for IP ID {_ipId:X2} ({(_longSignOn ? "long 0x01" : "short 0x0A")} form)");
        await SendRawAsync(Cip.ConnectRequestPacket(_ipId, _longSignOn));
    }

    private async Task HeartbeatLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, ct);
                await SendRawAsync(Cip.HeartbeatRequestPacket());
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Send a digital feedback join to the processor (device → processor).</summary>
    public Task SendDigital(uint join, bool value) => SendJoin(new JoinKey(SigKind.Digital, join), SigValue.Box(value));

    /// <summary>Send an analog feedback join to the processor.</summary>
    public Task SendAnalog(uint join, ushort value) => SendJoin(new JoinKey(SigKind.Analog, join), value);

    /// <summary>Send a serial feedback join to the processor.</summary>
    public Task SendSerial(uint join, string text) => SendJoin(new JoinKey(SigKind.Serial, join), text);

    /// <summary>Send one feedback join to the processor, encoded by <see cref="Cip.Encode"/> (smart objects included).</summary>
    public async Task SendJoin(JoinKey key, object value)
    {
        await SendRawAsync(Cip.Encode(key, value));
        Record(false, key.Kind == SigKind.Serial ? Cip.SerialData : Cip.Data, key, value, "");
    }

    private async Task SendRawAsync(byte[] packet)
    {
        var t = _transport;
        if (t == null) return;
        await _writeLock.WaitAsync(_cts.Token);
        try { await t.WriteAsync(packet, _cts.Token); }
        catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or OperationCanceledException) { }
        finally { _writeLock.Release(); }
    }

    // Sequence numbers are handed out and records queued under one lock, so the queue is always in Seq order and a poller
    // asking for "everything after N" can never skip a record that a second thread numbered first but queued later.
    private readonly object _recordGate = new();
    private long _seq;

    private void Record(bool fromProcessor, byte type, JoinKey? key, object? value, string hex)
    {
        CipDeviceRecord r;
        lock (_recordGate)
        {
            r = new CipDeviceRecord(++_seq, DateTimeOffset.Now, fromProcessor, type, key, value, hex);
            _records.Enqueue(r);
            if (fromProcessor && key is { } k && value is { } v) _commands[k] = v;
            while (_records.Count > MaxRecords && _records.TryDequeue(out _)) { }
        }
        Recorded?.Invoke(r);
    }

    /// <summary>The records after <paramref name="since"/> (a <see cref="CipDeviceRecord.Seq"/>), oldest first, at most <paramref name="max"/>.</summary>
    public IReadOnlyList<CipDeviceRecord> RecordsSince(long since, int max = int.MaxValue)
    {
        var list = new List<CipDeviceRecord>();
        foreach (var r in _records)
        {
            if (r.Seq <= since) continue;
            list.Add(r);
            if (list.Count >= max) break;
        }
        return list;
    }

    /// <summary>The sequence number of the newest record (0 before the first).</summary>
    public long LastSeq { get { lock (_recordGate) return _seq; } }

    private void Log(string message) => _log?.Invoke($"[CIP device IP ID {_ipId:X2}] {message}");

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _transport?.Close(); } catch { }
        if (_loop != null) { try { await _loop.WaitAsync(TimeSpan.FromSeconds(5)); } catch { } }
        if (_heartbeat != null) { try { await _heartbeat.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        _cts.Dispose();
        _writeLock.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>
/// One frame seen by a <see cref="CipDeviceClient"/>. <paramref name="Seq"/> counts up from 1 per client, in order, so a poller can
/// ask for everything after the last one it saw (<see cref="CipDeviceClient.RecordsSince"/>). <paramref name="FromProcessor"/> true is a frame the processor sent
/// the device (a command, or an unrecognised frame); false is feedback this client sent back. For a decoded join
/// <paramref name="Key"/> and <paramref name="Value"/> are set; for a raw/unknown frame they are null and
/// <paramref name="Hex"/> holds the bytes.
/// </summary>
public readonly record struct CipDeviceRecord(
    long Seq, DateTimeOffset Time, bool FromProcessor, byte FrameType, JoinKey? Key, object? Value, string Hex)
{
    public override string ToString()
    {
        var dir = FromProcessor ? "<-" : "->";
        var what = Key is { } k ? $"{k} = {Value}" : $"frame {FrameType:X2} {Hex}";
        return $"{Time:HH:mm:ss.fff} {dir} {what}";
    }
}
