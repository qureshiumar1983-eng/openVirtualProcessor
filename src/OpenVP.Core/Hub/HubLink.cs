using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Security;

namespace OpenVP.Core.Hub;

/// <summary>A program slot as a site reports it to the hub, for <c>list_sites</c>.</summary>
public sealed record HubProgram(int Slot, string? Name, string? Program, string State);

/// <summary>One text frame on the link between a site and the hub (see docs/hub.md, The link). <see cref="T"/> says which fields count.</summary>
public sealed record HubFrame
{
    public string T { get; init; } = "";
    public int? V { get; init; }
    public long? Id { get; init; }
    public string? Instance { get; init; }
    public string? Version { get; init; }
    public string? Name { get; init; }
    public string? Scope { get; init; }
    /// <summary>From a site: the access levels it knows. An older one doesn't say, and knows only read-only, operator and programmer.</summary>
    public IReadOnlyList<string>? Levels { get; init; }
    public IReadOnlyList<int>? Slots { get; init; }
    public IReadOnlyList<HubProgram>? Programs { get; init; }
    public string? User { get; init; }
    public string? Tool { get; init; }
    public JsonElement? Body { get; init; }
    public string? Error { get; init; }
}

/// <summary>What both ends of the link agree on: the version, the limits, the access levels and how a frame is read and written.</summary>
public static class HubLink
{
    public const int Version = 1;
    public const int MaxFrameBytes = 32 * 1024 * 1024;
    public const int MaxCallsAtOnce = 8;
    public static TimeSpan StatusEvery = TimeSpan.FromSeconds(20);
    /// <summary>A site sends its health when it changed, looked at with every status, and at least this often.</summary>
    public static TimeSpan HealthEvery = TimeSpan.FromMinutes(5);
    public static TimeSpan DeadAfter = TimeSpan.FromSeconds(70);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The access levels a site or a person can have through the hub. Never admin, and never eisc-link.</summary>
    public static bool TryScope(string? s, out Scope scope) => Permissions.TryParseScope(s, out scope) && Levels.Contains(scope);
    /// <summary>Those levels, lowest first.</summary>
    public static readonly IReadOnlyList<Scope> Levels = [Scope.ReadOnly, Scope.Operator, Scope.Technician, Scope.Programmer];
    public const string LevelNames = "read-only, operator, technician or programmer";

    /// <summary>The lower of two access levels. One that isn't a level here counts as read-only.</summary>
    public static Scope Lower(Scope a, Scope b) => Levels[Math.Min(Rank(a), Rank(b))];
    private static int Rank(Scope s) => Math.Max(0, Levels.ToList().IndexOf(s));

    public static string NewSecret(string prefix) => prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    public static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();
    public static bool SameHash(string? a, string? b) => a is { Length: > 0 } && b != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    /// <summary>The hub's address without a trailing slash. It must be https, except on this computer: the key and everything the hub reads cross it.</summary>
    public static string CheckUrl(string? url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http") || u.UserInfo.Length > 0)
            throw new ArgumentException("Enter the hub's address, like https://hub.example.com.");
        if (u.Scheme == "http" && !u.IsLoopback) throw new ArgumentException("The hub's address must start with https:// (plain http would send the site's key unencrypted).");
        return u.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }
}

/// <summary>Reads and writes <see cref="HubFrame"/>s on a WebSocket. Writes from several calls take turns, because a WebSocket allows one at a time.</summary>
public sealed class HubChannel(WebSocket ws)
{
    private readonly SemaphoreSlim _write = new(1, 1);

    public async Task SendAsync(HubFrame f, CancellationToken ct)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(f, HubLink.Json);
        if (data.Length > HubLink.MaxFrameBytes) throw new InvalidDataException($"The message is {data.Length / 1048576} MB; the hub link carries at most {HubLink.MaxFrameBytes / 1048576} MB.");
        await _write.WaitAsync(ct);
        // A send cancelled half-way aborts the socket, so only the link's own end (ct) may cancel it, never one call's.
        try { await ws.SendAsync(data, WebSocketMessageType.Text, true, ct); }
        finally { _write.Release(); }
    }

    /// <summary>The next frame, or null when the other end closed. Throws <see cref="TimeoutException"/> when nothing came for <see cref="HubLink.DeadAfter"/>.</summary>
    public async Task<HubFrame?> ReceiveAsync(CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        try
        {
            while (true)
            {
                quiet.CancelAfter(HubLink.DeadAfter);
                var r = await ws.ReceiveAsync(buffer, quiet.Token);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                if (r.MessageType != WebSocketMessageType.Text) throw new InvalidDataException("Unexpected binary message.");
                ms.Write(buffer, 0, r.Count);
                if (ms.Length > HubLink.MaxFrameBytes) throw new InvalidDataException("The message is too large.");
                if (r.EndOfMessage) break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Nothing was heard for " + (int)HubLink.DeadAfter.TotalSeconds + " s."); }
        try { return JsonSerializer.Deserialize<HubFrame>(ms.GetBuffer().AsSpan(0, (int)ms.Length), HubLink.Json) ?? throw new InvalidDataException("Empty message."); }
        catch (JsonException e) { throw new InvalidDataException("Unreadable message: " + e.Message); }
    }

    public async Task CloseAsync(string reason)
    {
        try
        {
            using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            // Waits for the other end to say goodbye too: dropping the connection straight away can lose the reason.
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, reason.Length > 100 ? reason[..100] : reason, t.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        ws.Abort();
    }
}
