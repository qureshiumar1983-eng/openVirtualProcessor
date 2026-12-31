using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Staged deploys to other OpenVP servers (docs/safe-deploy.md). Same rules as <see cref="DeployEndpoints"/>; deciding about a room that couldn't be tested takes a person in the console.</summary>
public sealed partial class OpenVpTools
{
    private (OpsServices Ops, Principal By) Deploys()
    {
        var p = bridge.Require(Perm.Admin); // it uses the targets' saved keys, like a push
        if (!p.AllSlots) throw new McpException("Your account is limited to some slots, and a deploy reaches other machines, so it can't use deploys.");
        return (bridge.Ops ?? throw new McpException("Deploys aren't available."), p);
    }

    [McpServerTool(Name = "get_deploys", Title = "Staged deploys", ReadOnly = true, Idempotent = true)]
    [Description("The push targets (other OpenVP servers, by id and name) and the staged deploys to them, newest first: state, message and every room with what happened there. With id only that one. State waiting = for the quiet time, an empty room or a lock; paused = a person has to go on; a room that \"needs you\" waits for a decision that only the user can make, in the console (Push page). Needs LoadProgram for every slot.")]
    public object GetDeploys([Description("A deploy's id, for only that one.")] string? id = null)
    {
        var (ops, _) = Deploys();
        if (string.IsNullOrWhiteSpace(id)) return DeployEndpoints.ListDto(ops);
        return DeployEndpoints.Dto(ops.Deploys.Get(id.Trim()) ?? throw new McpException("There's no such deploy. See get_deploys."));
    }

    [McpServerTool(Name = "deploy_program", Title = "Plan, start or steer a staged deploy", Destructive = true)]
    [Description("Deploys a program from a slot here to rooms on other OpenVP servers, one room after the other: snapshot, load, wait until it runs, run its room checks; red or no start = that room goes back and the rest is left alone; not testable = it pauses for a person. " +
        "action plan only looks at every room and lists problems and warnings: always do that first and show the user. start REPLACES THE PROGRAM IN REAL ROOMS: only when the user agreed to exactly these rooms and times. pause, resume and cancel need id; the room being worked on is finished first. resume can't decide about a room that needs a person. Needs LoadProgram for every slot, and the targets' own rules hold.")]
    public async Task<object> DeployProgram(
        [Description("plan, start, pause, resume or cancel.")] string action,
        [Description("For pause, resume and cancel: the deploy's id.")] string? id = null,
        [Description("For plan and start: the slot here whose program is deployed.")] int? slot = null,
        [Description("The version id of that slot's program, or loaded (default) for the one in it now.")] string? versionId = null,
        [Description("The rooms in order, the first one first, as targetId:slot, e.g. [\"1a2b3c4d:1\", \"5e6f7a8b:1\"]. Target ids are in get_deploys.")] string[]? rooms = null,
        [Description("Start of the quiet time, HH:MM in this server's time zone. A room is only begun in it. Leave out both for any time.")] string? quietFrom = null,
        [Description("End of the quiet time, HH:MM.")] string? quietTo = null,
        [Description("A room is only begun when nobody used it for this many minutes (default 15, 0 = don't look).")] int idleMinutes = 15,
        [Description("Pause after the first room passed, so someone can look at it before the rest.")] bool pauseAfterFirst = false,
        CancellationToken cancel = default)
    {
        var (ops, p) = Deploys();
        var who = p.ActivityUser ?? p.Name;
        who += " (MCP)";
        try
        {
            switch (Act(action, "plan", "start", "pause", "resume", "cancel"))
            {
                case "plan":
                case "start":
                    if (slot is not { } from) throw new McpException("Say which slot's program to deploy (slot).");
                    bridge.Require(Perm.LoadProgram, from, changes: false); // it is only read here
                    var list = (rooms ?? []).Select(r => r.Split(':') is [var t, var n] && int.TryParse(n, out var k) ? (t.Trim(), k) : throw new McpException($"Give each room as targetId:slot, not \"{r}\".")).ToList();
                    var req = new DeployRequest(DeployEndpoints.Program(ops, from, versionId), list, string.IsNullOrWhiteSpace(quietFrom) ? null : quietFrom.Trim(), string.IsNullOrWhiteSpace(quietTo) ? null : quietTo.Trim(), idleMinutes, pauseAfterFirst,
                        ByAssistant: true, TestSlotsOnly: bridge.RequireTestSlot || p.ViaHub);
                    if (action!.Trim().Equals("plan", StringComparison.OrdinalIgnoreCase)) return DeployEndpoints.Dto(await ops.Deploys.PlanAsync(req, cancel));
                    var (d, plan) = await ops.Deploys.StartAsync(req, who, cancel, Author.Of(p));
                    return d != null ? DeployEndpoints.Dto(d) : throw new McpException("Nothing was started. " + string.Join(" ", plan.Rooms.SelectMany(r => r.Problems.Select(x => $"{r.Target}, slot {r.Slot}: {x}"))));
                case "pause": return DeployEndpoints.Dto(ops.Deploys.Pause(id ?? "", who));
                case "cancel": return DeployEndpoints.Dto(ops.Deploys.Cancel(id ?? "", who));
                case "resume":
                    var cur = ops.Deploys.Get(id) ?? throw new McpException("There's no such deploy. See get_deploys.");
                    if (cur.Rooms.Any(r => r.State == DeployRoomState.Ask)) throw new McpException("A room needs a decision from a person: keep the new program there, test it again, or go back. Ask the user to decide on the Push page of the console.");
                    // Under the test-slot rule an assistant doesn't set a deploy going again that a person started for other slots.
                    if (!cur.ByAssistant && (bridge.RequireTestSlot || p.ViaHub)) throw new McpException("A person started this deploy. Ask the user to resume it on the Push page of the console.");
                    return DeployEndpoints.Dto(ops.Deploys.Resume(cur.Id, null, who, Author.Of(p)));
                default: throw new UnreachableException();
            }
        }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException) { throw new McpException(e.Message); }
    }
}
