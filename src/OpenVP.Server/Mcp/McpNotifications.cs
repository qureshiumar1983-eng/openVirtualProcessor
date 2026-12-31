using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Tells an MCP client about new alerts and exceptions without being asked: <c>subscriptions/listen</c> (MCP 2026-07-28), a request the client
/// keeps open, for the resources <c>openvp://alerts</c> and <c>openvp://slot/{n}/exceptions</c>. A notification only says which resource has
/// something new; reading it checks the caller again. /mcp keeps no sessions, so older clients, which would need one, can't get these: they use wait_for_event.
/// </summary>
public static partial class McpNotifications
{
    public const string Alerts = "openvp://alerts";
    public const int MaxStreams = 20, MaxResources = 50;
    /// <summary>A stream ends after this long, so that an account that was removed or changed doesn't go on hearing. The client asks again.</summary>
    public static readonly TimeSpan MaxLife = TimeSpan.FromMinutes(15);
    /// <summary>At most one notification per resource in this time.</summary>
    private static readonly TimeSpan Pace = TimeSpan.FromSeconds(1);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<McpBridge, SemaphoreSlim> Streams = new();

    [GeneratedRegex("^openvp://slot/([1-9][0-9]{0,2})/exceptions$")] private static partial Regex ExceptionsUri();

    /// <summary>
    /// Says in the answer to <c>server/discover</c> that resources can be subscribed to. Only there: the clients that ask it are those that can
    /// listen, and one that says <c>initialize</c> would be promised something it can't get.
    /// </summary>
    public static McpMessageHandler Advertise(McpMessageHandler next) => (context, cancel) =>
    {
        if (context.JsonRpcMessage is JsonRpcResponse { Result: JsonObject r } && r.ContainsKey("supportedVersions") && r["capabilities"]?["resources"] is JsonObject resources)
            resources["subscribe"] = true;
        return next(context, cancel);
    };

    public static async ValueTask<EmptyResult> ListenAsync(RequestContext<SubscriptionsListenRequestParams> request, CancellationToken cancel)
    {
        var bridge = request.Services!.GetRequiredService<McpBridge>();
        var who = bridge.Require(Perm.View);
        var streams = Streams.GetValue(bridge, _ => new SemaphoreSlim(MaxStreams));
        if (!streams.Wait(0, CancellationToken.None)) throw new McpException("Too many clients are listening already.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, request.Services!.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        var undo = new List<Action>();
        try
        {
            stop.CancelAfter(MaxLife);
            var news = new ConcurrentDictionary<string, bool>();
            using var wake = new SemaphoreSlim(0);
            void Tell(string uri) { if (news.TryAdd(uri, true)) try { wake.Release(); } catch (ObjectDisposedException) { } }

            // Only what this caller may read; the acknowledgement says which that is.
            var granted = new List<string>();
            foreach (var uri in (request.Params?.Notifications?.ResourceSubscriptions ?? []).Distinct().Take(MaxResources))
            {
                if (uri == Alerts && bridge.Alerts?.Engine is { } engine)
                {
                    void OnAlert(AlertCandidate a) { if (a.Slot is not { } n || who.CanSlot(n)) Tell(Alerts); }
                    engine.Raised += OnAlert;
                    undo.Add(() => engine.Raised -= OnAlert);
                }
                else if (ExceptionsUri().Match(uri) is { Success: true } m && int.Parse(m.Groups[1].Value) is var slot && bridge.Processor.IsValidSlot(slot) && who.CanSlot(slot))
                {
                    var log = bridge.Processor.Slot(slot).Exceptions;
                    void OnException(ProgramException _) => Tell(uri);
                    log.Added += OnException;
                    undo.Add(() => log.Added -= OnException);
                }
                else continue;
                granted.Add(uri);
            }

            var id = JsonSerializer.SerializeToNode(request.JsonRpcRequest.Id, McpJsonUtilities.DefaultOptions);
            Task Send<T>(string method, T content)
            {
                var p = JsonSerializer.SerializeToNode(content, McpJsonUtilities.DefaultOptions)!.AsObject();
                p["_meta"] = new JsonObject { [MetaKeys.SubscriptionId] = id?.DeepClone() };
                return request.Server.SendMessageAsync(new JsonRpcNotification { Method = method, Params = p }, stop.Token);
            }
            await Send(NotificationMethods.SubscriptionsAcknowledgedNotification, new SubscriptionsAcknowledgedNotificationParams
            {
                Notifications = new SubscriptionsListenNotifications { ResourceSubscriptions = granted.Count > 0 ? granted : null }
            });
            while (granted.Count > 0)
            {
                await wake.WaitAsync(stop.Token);
                foreach (var uri in news.Keys)
                    if (news.TryRemove(uri, out _)) await Send(NotificationMethods.ResourceUpdatedNotification, new ResourceUpdatedNotificationParams { Uri = uri });
                await Task.Delay(Pace, stop.Token);
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }   // its time is up, or OpenVP is stopping: end it properly
        finally
        {
            foreach (var u in undo) u();
            streams.Release();
        }
        return new EmptyResult();
    }
}
