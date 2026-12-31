using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace OpenVP.Core.Hub;

/// <summary>How a relayed call ended: a tool result, or why there is none.</summary>
public sealed record HubReply(JsonElement? Body, string? Error);

/// <summary>What a connected site last said about itself.</summary>
public sealed record HubSiteReport(string Scope, IReadOnlyList<int>? Slots, IReadOnlyList<HubProgram> Programs, string? Version, DateTimeOffset Since, bool KnowsTechnician = false);

/// <summary>The hub's end of every site's link: one session per site, and the calls waiting for an answer.</summary>
public sealed class HubSessions(HubStore store, Action<string, string>? log = null, FleetStore? fleet = null, SharedFixStore? fixes = null)
{
    private sealed class Session(HubChannel channel, CancellationTokenSource end)
    {
        public readonly HubChannel Channel = channel;
        public readonly CancellationTokenSource End = end;
        public readonly ConcurrentDictionary<long, TaskCompletionSource<HubReply>> Waiting = new();
        public volatile HubSiteReport? Report;
        public string Reason = "";
        public void Stop(string reason) { Reason = reason; try { End.Cancel(); } catch (ObjectDisposedException) { } }
    }

    private readonly ConcurrentDictionary<string, Session> _live = new();
    private long _id;

    public HubSiteReport? Online(string siteId) => _live.TryGetValue(siteId, out var s) ? s.Report : null;

    /// <summary>Ends a site's link (it was removed, or enrolled again).</summary>
    public void Drop(string siteId, string reason) { if (_live.TryGetValue(siteId, out var s)) s.Stop(reason); }

    /// <summary>Runs a site's link until it ends.</summary>
    public async Task RunAsync(HubSite site, WebSocket ws, CancellationToken ct)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ch = new HubChannel(ws);
        var me = new Session(ch, end);
        var why = "The site closed the connection.";
        try
        {
            var hello = await ch.ReceiveAsync(end.Token);
            if (hello == null) return;
            if (hello.T != "hello" || hello.V != HubLink.Version) { why = me.Reason = $"This hub speaks link version {HubLink.Version}; update the older side."; return; }
            if (hello.Instance != site.Instance) { why = me.Reason = "This key belongs to another OpenVP installation. Enroll this one with its own code."; return; }
            Session? old = null;
            _live.AddOrUpdate(site.Id, me, (_, o) => { old = o; return me; });
            old?.Stop("Replaced by a newer connection from the same site.");
            // The site may have been removed or enrolled again between the key check and now; Drop only reaches sessions that are listed.
            if (store.Site(site.Id)?.KeyHash != site.KeyHash) { why = me.Reason = "The site was removed or enrolled again."; return; }
            var since = DateTimeOffset.Now;
            me.Report = Read(hello, since);
            store.Seen(site.Id, hello.Version);
            log?.Invoke("site.on", $"{site.Name} connected (OpenVP {hello.Version})");
            await ch.SendAsync(new HubFrame { T = "welcome", V = HubLink.Version, Name = store.Site(site.Id)?.Name ?? site.Name }, end.Token);
            long told = 0;
            // What other sites learned (docs/fix-memory.md), to a site that shares, when it changed.
            async Task TellFixes() { if (fixes?.For(site.Id, ref told) is { } s) await ch.SendAsync(new HubFrame { T = "fixes", Body = JsonSerializer.SerializeToElement(s, HubLink.Json) }, end.Token); }
            while (await ch.ReceiveAsync(end.Token) is { } f)
                switch (f.T)
                {
                    case "status": me.Report = Read(f, since); await ch.SendAsync(new HubFrame { T = "ok" }, end.Token); await TellFixes(); break;
                    case "health" when f.Body is { } health: fleet?.Accept(site, health); break;
                    case "fixes" when f.Body is { } shared: fixes?.Accept(site, shared); await TellFixes(); break;
                    case "result" when f.Id is { } id:
                        if (me.Waiting.TryRemove(id, out var w)) w.TrySetResult(new HubReply(f.Body, f.Error ?? (f.Body == null ? "The site sent an empty answer." : null)));
                        break;
                }
        }
        catch (OperationCanceledException) { why = me.Reason.Length > 0 ? me.Reason : "The hub is stopping."; }
        catch (Exception e) when (e is WebSocketException or TimeoutException or InvalidDataException) { why = e.Message; }
        finally
        {
            if (_live.TryRemove(new KeyValuePair<string, Session>(site.Id, me)) && me.Report != null)
            {
                store.Seen(site.Id, null);
                fleet?.Flush(site.Id);
                log?.Invoke("site.off", $"{site.Name} disconnected: {why}");
            }
            me.Report = null;
            foreach (var id in me.Waiting.Keys) if (me.Waiting.TryRemove(id, out var w)) w.TrySetResult(Lost(site));
            await ch.CloseAsync(why);
        }
    }

    private static HubSiteReport Read(HubFrame f, DateTimeOffset since) => new(f.Scope ?? "read-only", f.Slots, (f.Programs ?? []).Take(100).ToList(), f.Version, since, f.Levels?.Contains("technician") == true);

    private static HubReply Lost(HubSite s) => new(null, $"The connection to {s.Name} was lost while the call was running. The site MAY ALREADY HAVE DONE IT: check the state there before you repeat it.");

    /// <summary>Runs one tool at one site. Never retries.</summary>
    public async Task<HubReply> CallAsync(HubSite site, HubPerson who, string tool, JsonElement arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (!_live.TryGetValue(site.Id, out var s) || s.Report == null)
            return new HubReply(null, $"{site.Name} is offline" + (site.LastSeen is { } seen ? $" (last seen {seen:yyyy-MM-dd HH:mm} UTC)." : ": it has never connected.") + " Nothing was sent.");
        if (s.Waiting.Count >= HubLink.MaxCallsAtOnce) return new HubReply(null, $"{site.Name} is busy with other calls. Nothing was sent; try again in a moment.");
        // An older site refuses a level it doesn't know, so it is asked with the next lower one: less access there, never more.
        var scope = who.Level == Security.Scope.Technician && s.Report?.KnowsTechnician != true ? "operator" : who.Scope;
        var id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<HubReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Waiting[id] = tcs;
        try
        {
            try { await s.Channel.SendAsync(new HubFrame { T = "call", Id = id, User = who.Name, Scope = scope, Tool = tool, Body = arguments }, s.End.Token); }
            catch (InvalidDataException e) { return new HubReply(null, e.Message + " Nothing was sent."); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return Lost(site); }
            // The session may have ended (and answered everyone waiting) just before this call was added.
            if (!_live.TryGetValue(site.Id, out var now) || now != s) return tcs.Task.IsCompleted ? tcs.Task.Result : Lost(site);
            try { return await tcs.Task.WaitAsync(timeout, ct); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
                try { await s.Channel.SendAsync(new HubFrame { T = "cancel", Id = id }, s.End.Token); } catch { }
                ct.ThrowIfCancellationRequested();
                return new HubReply(null, $"{site.Name} didn't finish within {timeout.TotalSeconds:0} s, so the call was cancelled. It may have been done partly: check the state there before you repeat it.");
            }
        }
        finally { s.Waiting.TryRemove(id, out _); }
    }
}
