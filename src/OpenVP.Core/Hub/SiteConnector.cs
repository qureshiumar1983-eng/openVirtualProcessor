using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;

namespace OpenVP.Core.Hub;

/// <summary>This site's membership of a hub, in <c>data/hub-link.json</c>. The key is in the secret store (<see cref="SiteConnector.KeyName"/>).</summary>
public sealed record SiteLinkSettings
{
    public string Url { get; init; } = "";
    public string SiteId { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>The most any person may do here through the hub: read-only, operator, technician or programmer.</summary>
    public string Scope { get; init; } = "read-only";
    /// <summary>The slots the hub may see; null means all.</summary>
    public IReadOnlyList<int>? Slots { get; init; }
}

/// <summary>A call that arrived from the hub, already reduced to what this site allows.</summary>
public sealed record SiteCall(string User, Scope Scope, IReadOnlyList<int>? Slots, string Tool, JsonElement Arguments);

/// <summary><see cref="State"/>: none (not enrolled), off, connecting, connected, reconnecting or refused.</summary>
public sealed record SiteLinkStatus(string State, string Message, DateTimeOffset? ConnectedSince, DateTimeOffset? NextTry, long Calls, SiteLinkSettings? Settings);

/// <summary>
/// The site's end of the hub: enrolls with a one-time code, then keeps one outbound WebSocket open, reports the slots, and runs the calls that
/// come in through <c>run</c>, which returns the MCP tool result. The access and the slots in every call are this site's own settings
/// combined with what the hub says the person has; the hub can only lower them.
/// </summary>
public sealed class SiteConnector : IDisposable
{
    public const string KeyName = "hub.key";
    public static TimeSpan FirstWait = TimeSpan.FromSeconds(1), LongestWait = TimeSpan.FromSeconds(60), RefusedWait = TimeSpan.FromMinutes(5);

    private readonly string _file, _instance, _version;
    private readonly SecretStore _secrets;
    private readonly Func<SiteCall, CancellationToken, Task<JsonElement>> _run;
    private readonly Func<IReadOnlyList<HubProgram>> _programs;
    private readonly Action<string, string>? _note;
    private readonly Func<IReadOnlyList<int>?, FleetReport>? _health;
    private readonly HttpClient _http;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _enrolling = new(1, 1);
    private SiteLinkSettings? _settings;
    private CancellationTokenSource? _loop;
    private bool _started, _disposed;
    private string _state = "none", _message = "";
    private DateTimeOffset? _since, _next;
    private long _calls;

    /// <summary>What this site shares about fixes (docs/fix-memory.md) for these slots, or null to send nothing. Set it before <see cref="Start"/>.</summary>
    public Func<IReadOnlyList<int>?, FixMemory.FixShare?>? Fixes { get; set; }
    /// <summary>What the hub says the other sites know about fixes.</summary>
    public Action<JsonElement>? OtherFixes { get; set; }

    /// <param name="run">Runs one call here and returns the tool result as JSON. A failure's message goes back to the assistant.</param>
    /// <param name="programs">The slots now, for list_sites. This class leaves out the ones that aren't shared.</param>
    /// <param name="note">Activity feed: (action, text).</param>
    /// <param name="health">The health summary of these slots (null means all) for the hub's fleet board, or null to send none.</param>
    public SiteConnector(string dataDirectory, SecretStore secrets, string instanceId, string version, Func<SiteCall, CancellationToken, Task<JsonElement>> run, Func<IReadOnlyList<HubProgram>> programs, Action<string, string>? note = null, Func<IReadOnlyList<int>?, FleetReport>? health = null)
    {
        _file = Path.Combine(dataDirectory, "hub-link.json");
        _secrets = secrets; _instance = instanceId; _version = version; _run = run; _programs = programs; _note = note; _health = health;
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        var s = IntegrationFiles.Load<SiteLinkSettings>(_file);
        _settings = s.SiteId.Length > 0 ? s : null;
        if (_settings != null) _secrets.GetFor(KeyName, SecretStore.PlaceOf(_settings.Url)); // ties a key from before to the hub it is for
    }

    public SiteLinkStatus Status() { lock (_gate) return new(_state, _message, _since, _next, Interlocked.Read(ref _calls), _settings); }

    /// <summary>Connects if this site is enrolled (call once, when the server is up).</summary>
    public void Start() { lock (_gate) { _started = true; Restart(); } }

    private void Restart()
    {
        _loop?.Cancel(); _loop = null; _since = null; _next = null;
        if (_disposed) return;
        if (_settings == null) { _state = "none"; _message = ""; return; }
        if (!_settings.Enabled) { _state = "off"; _message = "Switched off here."; return; }
        _state = "connecting"; _message = "Connecting…";
        if (!_started) return;
        var cts = _loop = new CancellationTokenSource();
        var s = _settings;
        _ = Task.Run(() => LoopAsync(s, cts));
    }

    private static SiteLinkSettings Check(SiteLinkSettings s, int slotCount)
    {
        if (!HubLink.TryScope(s.Scope, out var sc)) throw new ArgumentException($"Access is {HubLink.LevelNames}.");
        var slots = s.Slots?.Distinct().Order().ToArray();
        if (slots != null && (slots.Length == 0 || slots.Any(n => n < 1 || n > slotCount))) throw new ArgumentException($"Slots are numbers from 1 to {slotCount}; leave them out to share all.");
        return s with { Scope = Permissions.ScopeName(sc), Slots = slots };
    }

    /// <summary>Joins a hub with a one-time code. Replaces an earlier membership only once the new hub has said yes.</summary>
    public async Task EnrollAsync(string url, string code, string scope, IReadOnlyList<int>? slots, int slotCount, CancellationToken ct = default)
    {
        var s = Check(new SiteLinkSettings { Url = HubLink.CheckUrl(url), Scope = scope, Slots = slots }, slotCount);
        await _enrolling.WaitAsync(ct);
        try
        {
            EnrollReply? reply;
            try
            {
                using var r = await _http.PostAsJsonAsync(s.Url + "/site/enroll", new { code = code.Trim(), instance = _instance, version = _version }, HubLink.Json, ct);
                var text = await r.Content.ReadAsStringAsync(ct);
                try { reply = JsonSerializer.Deserialize<EnrollReply>(text, HubLink.Json); } catch (JsonException) { reply = null; }
                if (!r.IsSuccessStatusCode) throw new ArgumentException(reply?.Error ?? $"The hub answered {(int)r.StatusCode}. Check the address.");
            }
            catch (HttpRequestException e) { throw new ArgumentException("Couldn't reach the hub: " + e.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new ArgumentException("The hub didn't answer in time."); }
            if (reply is not { SiteId.Length: > 0, Key.Length: > 0 }) throw new ArgumentException("That address answered, but not like an OpenVP hub.");
            lock (_gate)
            {
                _secrets.SetFor(KeyName, reply.Key, SecretStore.PlaceOf(s.Url));
                Save(s with { SiteId = reply.SiteId, Name = reply.Name ?? reply.SiteId });
                Restart();
            }
        }
        finally { _enrolling.Release(); }
    }

    private sealed record EnrollReply(string? SiteId, string? Name, string? Key, string? Error);

    /// <summary>Changes what the hub may do here, or switches the link off. Takes effect at once: the link restarts, which ends calls that are running.</summary>
    public void Update(bool? enabled, string? scope, bool setSlots, IReadOnlyList<int>? slots, int slotCount)
    {
        lock (_gate)
        {
            if (_settings == null) throw new ArgumentException("This OpenVP isn't connected to a hub.");
            var s = _settings with { Enabled = enabled ?? _settings.Enabled, Scope = scope ?? _settings.Scope, Slots = setSlots ? slots : _settings.Slots };
            Save(Check(s, slotCount));
            Restart();
        }
    }

    /// <summary>Leaves the hub and forgets the key.</summary>
    public void Leave()
    {
        lock (_gate)
        {
            _settings = null;
            _secrets.Set(KeyName, null);
            try { File.Delete(_file); } catch (IOException) { }
            Restart();
        }
    }

    private void Save(SiteLinkSettings s) { IntegrationFiles.Save(_file, s); _settings = s; }

    public void Dispose() { lock (_gate) { _disposed = true; _loop?.Cancel(); } }

    // ------------------------------------------------------------------ the link

    private void Set(CancellationTokenSource me, string state, string message, DateTimeOffset? next = null)
    {
        lock (_gate)
        {
            if (_loop != me) return;   // an older loop on its way out
            _state = state; _message = message; _next = next; _since = state == "connected" ? DateTimeOffset.Now : null;
        }
    }

    private async Task LoopAsync(SiteLinkSettings s, CancellationTokenSource me)
    {
        var ct = me.Token;
        var wait = FirstWait;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTimeOffset.Now;
            var linked = false; var refused = false; string why;
            try { why = await ConnectAsync(s, me, () => linked = true, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (RefusedException e) { why = e.Message; refused = true; }
            catch (Exception e) { why = e is WebSocketException or HttpRequestException ? "Couldn't connect: " + (e.InnerException?.Message ?? e.Message) : e.Message; }
            if (ct.IsCancellationRequested) return;
            if (linked)
            {
                _note?.Invoke("hub.off", $"The link to the hub ended: {why}");
                if (DateTimeOffset.Now - started > TimeSpan.FromSeconds(30)) wait = FirstWait;
            }
            var pause = refused ? RefusedWait : wait + wait * Random.Shared.NextDouble();
            Set(me, refused ? "refused" : "reconnecting", why, DateTimeOffset.Now + pause);
            try { await Task.Delay(pause, ct); } catch (OperationCanceledException) { return; }
            wait = wait * 2 < LongestWait ? wait * 2 : LongestWait;
        }
    }

    private sealed class RefusedException(string message) : Exception(message);

    private HubFrame Report(string t, SiteLinkSettings s) => new()
    {
        T = t, V = HubLink.Version, Instance = _instance, Version = _version, Scope = s.Scope, Levels = HubLink.Levels.Select(Permissions.ScopeName).ToList(), Slots = s.Slots,
        Programs = _programs().Where(p => s.Slots == null || s.Slots.Contains(p.Slot)).ToList()
    };

    private JsonElement? Health(SiteLinkSettings s)
    {
        if (_health == null) return null;
        try
        {
            var r = _health(s.Slots);
            return JsonSerializer.SerializeToElement(r with { Rooms = r.Rooms?.Where(x => s.Slots == null || s.Slots.Contains(x.Slot)).ToList() }, HubLink.Json);
        }
        catch (Exception) { return null; }   // the link matters more; the hub says the health is out of date
    }

    private JsonElement? Shared(SiteLinkSettings s)
    {
        try { return Fixes?.Invoke(s.Slots) is { } x ? JsonSerializer.SerializeToElement(x, HubLink.Json) : null; }
        catch (Exception) { return null; }
    }

    private async Task<string> ConnectAsync(SiteLinkSettings s, CancellationTokenSource me, Action linked, CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", "Bearer " + (_secrets.GetFor(KeyName, SecretStore.PlaceOf(s.Url)) ?? throw new RefusedException("This site's key is missing or can't be read. Enroll again with a new code from the hub.")));
        ws.Options.CollectHttpResponseDetails = true;
        using (var t = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            t.CancelAfter(TimeSpan.FromSeconds(15));
            try { await ws.ConnectAsync(new Uri("ws" + s.Url[4..] + "/site/link"), t.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return "The hub didn't answer."; }
            catch (WebSocketException) when (ws.HttpStatusCode == HttpStatusCode.Unauthorized) { throw new RefusedException("The hub doesn't accept this site's key. The site may have been removed or enrolled again; enter a new code from the hub."); }
        }
        var ch = new HubChannel(ws);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = new ConcurrentDictionary<long, CancellationTokenSource>();
        try
        {
            await ch.SendAsync(Report("hello", s), link.Token);
            var status = Task.Run(async () =>
            {
                try
                {
                    var (sent, at, told) = ("", DateTimeOffset.MinValue, "");
                    while (true)
                    {
                        if (Health(s) is { } h && (h.ToString() is var text && text != sent || DateTimeOffset.UtcNow - at >= HubLink.HealthEvery))
                        {
                            await ch.SendAsync(new HubFrame { T = "health", Body = h }, link.Token);   // a hub that doesn't know it ignores it
                            (sent, at) = (text, DateTimeOffset.UtcNow);
                        }
                        if (Shared(s) is { } x && x.ToString() is var fixes && fixes != told)
                        {
                            await ch.SendAsync(new HubFrame { T = "fixes", Body = x }, link.Token);
                            told = fixes;
                        }
                        await Task.Delay(HubLink.StatusEvery, link.Token); await ch.SendAsync(Report("status", s), link.Token);
                    }
                }
                catch { /* the receive loop sees the dead link */ }
            });
            while (await ch.ReceiveAsync(link.Token) is { } f)
            {
                switch (f.T)
                {
                    case "welcome":
                        linked();
                        Set(me, "connected", $"Connected as “{f.Name}”.");
                        _note?.Invoke("hub.on", $"Connected to the hub at {s.Url} as “{f.Name}”");
                        break;
                    case "fixes" when f.Body is { } others: try { OtherFixes?.Invoke(others); } catch (Exception) { /* the link matters more */ } break;
                    case "call" when f.Id is { } id:
                        if (running.Count >= HubLink.MaxCallsAtOnce) { await ch.SendAsync(new HubFrame { T = "result", Id = id, Error = "This site is busy with other calls. Try again in a moment." }, link.Token); break; }
                        var one = CancellationTokenSource.CreateLinkedTokenSource(link.Token);
                        if (!running.TryAdd(id, one)) { one.Dispose(); break; }
                        Interlocked.Increment(ref _calls);
                        _ = Task.Run(async () =>
                        {
                            HubFrame reply;
                            try { reply = await RunAsync(s, f, one.Token); }
                            finally { running.TryRemove(id, out _); one.Dispose(); }
                            try { await ch.SendAsync(reply, link.Token); }
                            catch (InvalidDataException e) { try { await ch.SendAsync(new HubFrame { T = "result", Id = id, Error = "The call ran, but its answer couldn't be sent. " + e.Message }, link.Token); } catch { } }
                            catch { /* the link ended; the hub tells the caller */ }
                        });
                        break;
                    case "cancel" when f.Id is { } cid:
                        if (running.TryGetValue(cid, out var c)) try { c.Cancel(); } catch (ObjectDisposedException) { }
                        break;
                }
            }
            return ws.CloseStatusDescription is { Length: > 0 } d ? d : "The hub closed the connection.";
        }
        finally
        {
            link.Cancel();   // ends the status sender and every call still running
            await ch.CloseAsync("Site is leaving.");
        }
    }

    private async Task<HubFrame> RunAsync(SiteLinkSettings s, HubFrame f, CancellationToken ct)
    {
        HubFrame Fail(string why) => new() { T = "result", Id = f.Id, Error = why };
        // An access level this version doesn't know is refused, not guessed.
        if (!HubLink.TryScope(f.Scope, out var asked) || !HubLink.TryScope(s.Scope, out var mine)) return Fail("The hub asked with an access level this site doesn't know.");
        if (string.IsNullOrEmpty(f.Tool) || string.IsNullOrEmpty(f.User)) return Fail("The hub sent an incomplete call.");
        var user = new string(f.User.Where(c => !char.IsControl(c)).Take(60).ToArray());
        try { return new HubFrame { T = "result", Id = f.Id, Body = await _run(new SiteCall(user, HubLink.Lower(asked, mine), s.Slots, f.Tool, f.Body ?? JsonSerializer.SerializeToElement(new { })), ct) }; }
        catch (OperationCanceledException) { return Fail("The call was cancelled. It may have been done partly."); }
        catch (Exception e) { return Fail(e.Message); }
    }
}
