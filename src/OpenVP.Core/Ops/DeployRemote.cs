using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenVP.Core.Ops;

/// <summary>A target didn't do what was asked. <see cref="Status"/> is its HTTP answer, or 0 when no answer came, and then nobody knows whether it did it.</summary>
public sealed class DeployRemoteException(string message, int status = 0) : Exception(message)
{
    public int Status => status;
    public bool NoAnswer => status == 0;
}

/// <summary>A slot on a target, as far as a deploy needs it.</summary>
public sealed record RemoteSlot(string State, string? Program, string? Name = null, string? Error = null, string? LockedBy = null, bool McpTesting = false, bool RequiresTestSlot = false)
{
    public bool Running => State == nameof(SlotState.Running);
}

public sealed record RemoteCheck(string Id, string Name, int TimeoutSeconds, IReadOnlyList<string> Needs, string? LatestId, string? Status, string? Reason, string? Warning = null);

/// <summary>The room checks of a slot that are switched on, and how long nobody has touched a panel there.</summary>
public sealed record RemoteChecks(bool Busy, double IdleMinutes, IReadOnlyList<RemoteCheck> Enabled);

/// <summary>What a deploy asks of a target. Every call may throw <see cref="DeployRemoteException"/>.</summary>
public interface IDeployRemote
{
    /// <summary>What the target's saved key may do there, or null when the target doesn't say.</summary>
    Task<IReadOnlySet<string>?> PermsAsync(PushTarget t, CancellationToken ct);
    Task<RemoteSlot> SlotAsync(PushTarget t, int slot, CancellationToken ct);
    /// <summary>The id of the program version whose files are in the slot now; null when it has none.</summary>
    Task<string?> VersionAsync(PushTarget t, int slot, CancellationToken ct);
    Task<RemoteChecks> ChecksAsync(PushTarget t, int slot, CancellationToken ct);
    Task<string> SnapshotAsync(PushTarget t, int slot, CancellationToken ct);
    Task LoadAsync(PushTarget t, int slot, IReadOnlyList<(string Name, byte[] Data)> files, CancellationToken ct);
    Task RunChecksAsync(PushTarget t, int slot, CancellationToken ct);
    Task RestoreAsync(PushTarget t, int slot, string snapshot, bool start, CancellationToken ct);
    Task LoadVersionAsync(PushTarget t, int slot, string version, bool start, CancellationToken ct);
    Task UnloadAsync(PushTarget t, int slot, CancellationToken ct);
}

/// <summary>The real thing, over the target's REST API with the target's saved key: a deploy can do there what that key may do, and no more.</summary>
public sealed class DeployRemote(PushClient push) : IDeployRemote
{
    private const int MaxAnswer = 16 * 1024 * 1024;

    private async Task<JsonElement> Send(PushTarget t, HttpMethod method, string path, HttpContent? body, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var c = push.Client(t, timeout);
            c.MaxResponseContentBufferSize = MaxAnswer;
            using var req = new HttpRequestMessage(method, path) { Content = body };
            using var r = await c.SendAsync(req, ct);
            if (!r.IsSuccessStatusCode) throw new DeployRemoteException(await PushClient.ErrorText(r), (int)r.StatusCode);
            var text = await r.Content.ReadAsStringAsync(ct);
            if (text.Length == 0) return default;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (JsonException) { throw new DeployRemoteException("That address answered, but not like OpenVP."); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or TimeoutException or IOException) { throw new DeployRemoteException(PushClient.Explain(e)); }
    }

    private Task<JsonElement> Get(PushTarget t, string path, CancellationToken ct) => Send(t, HttpMethod.Get, path, null, TimeSpan.FromSeconds(20), ct);
    private Task<JsonElement> Post(PushTarget t, string path, object? body, CancellationToken ct) => Send(t, HttpMethod.Post, path, JsonContent.Create(body ?? new { }), TimeSpan.FromMinutes(5), ct);

    // The other side may be another version: a field that is missing or of another kind counts as not there.
    private static JsonElement? Prop(JsonElement? e, string k) => e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    private static string? Str(JsonElement? e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    private static bool Flag(JsonElement? e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.True };
    private static double Num(JsonElement? e, string k, double other) => Prop(e, k) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : other;
    private static IEnumerable<JsonElement> Items(JsonElement? e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
    private static IReadOnlyList<string> Texts(JsonElement? e, string k) => Items(e, k).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();

    public async Task<IReadOnlySet<string>?> PermsAsync(PushTarget t, CancellationToken ct)
    {
        var j = await Get(t, "/api/info", ct);
        if (Str(j, "name") != "OpenVP") throw new DeployRemoteException("That address answered, but it isn't OpenVP.");
        return Prop(j, "me") is { } me && Prop(me, "perms") != null ? Texts(me, "perms").ToHashSet() : null;
    }

    public async Task<RemoteSlot> SlotAsync(PushTarget t, int slot, CancellationToken ct)
    {
        var j = await Get(t, $"/api/slots/{slot}", ct);
        if (Str(j, "state") is not { } state) throw new DeployRemoteException("That address answered, but not like OpenVP.");
        var by = Prop(j, "locked") is { } l ? Str(l, "by") ?? "someone" : null;
        return new RemoteSlot(state, Str(j, "program") ?? Str(j, "file"), Str(j, "name"), Str(j, "error"), by, Flag(j, "mcpTesting"), Flag(j, "mcpRequireTestSlot"));
    }

    public async Task<string?> VersionAsync(PushTarget t, int slot, CancellationToken ct) => Str(await Get(t, $"/api/slots/{slot}/versions", ct), "current");

    public async Task<RemoteChecks> ChecksAsync(PushTarget t, int slot, CancellationToken ct)
    {
        var j = await Get(t, $"/api/slots/{slot}/checks", ct);
        var health = Prop(j, "health");
        var latest = Items(health, "checks").Where(c => Str(c, "kind") == RoomCheckRun.Suite && Str(c, "checkId") != null).GroupBy(c => Str(c, "checkId")!).ToDictionary(g => g.Key, g => Prop(g.First(), "latest"));
        return new RemoteChecks(Flag(health, "busy"), Num(health, "idleMinutes", 0), Items(j, "checks").Where(c => Flag(c, "enabled") && Str(c, "id") != null).Select(c =>
        {
            var last = latest.GetValueOrDefault(Str(c, "id")!);
            return new RemoteCheck(Str(c, "id")!, Str(c, "name") ?? "room check", (int)Math.Clamp(Num(c, "timeoutSeconds", 300), 1, 3600), Texts(c, "needs"), Str(last, "id"), Str(last, "status"), Str(last, "reason"), Str(c, "problem") ?? Str(c, "warning"));
        }).ToList());
    }

    public async Task<string> SnapshotAsync(PushTarget t, int slot, CancellationToken ct)
    {
        var j = await Post(t, $"/api/slots/{slot}/snapshots", null, ct);
        if (Num(j, "skipped", 0) > 0) throw new DeployRemoteException("Its snapshot isn't complete: some files couldn't be copied.", 500);
        return Str(j, "id") is { } id && SlotSnapshots.IsValidId(id) ? id : throw new DeployRemoteException("It didn't say which snapshot it saved.", 500);
    }

    public async Task LoadAsync(PushTarget t, int slot, IReadOnlyList<(string Name, byte[] Data)> files, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (name, data) in files)
        {
            var part = new ByteArrayContent(data);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "file", name);
        }
        form.Add(new StringContent("true"), "start");
        form.Add(new StringContent("push"), "how");
        await Send(t, HttpMethod.Post, $"/api/slots/{slot}/program", form, TimeSpan.FromMinutes(10), ct);
    }

    public Task RunChecksAsync(PushTarget t, int slot, CancellationToken ct) => Post(t, $"/api/slots/{slot}/checks/run", null, ct);
    public Task RestoreAsync(PushTarget t, int slot, string snapshot, bool start, CancellationToken ct) => Post(t, $"/api/slots/{slot}/snapshots/{Uri.EscapeDataString(snapshot)}/restore", new { start }, ct);
    public Task LoadVersionAsync(PushTarget t, int slot, string version, bool start, CancellationToken ct) => Post(t, $"/api/slots/{slot}/versions/{Uri.EscapeDataString(version)}/load", new { start }, ct);
    public Task UnloadAsync(PushTarget t, int slot, CancellationToken ct) => Post(t, $"/api/slots/{slot}/unload", null, ct);
}
