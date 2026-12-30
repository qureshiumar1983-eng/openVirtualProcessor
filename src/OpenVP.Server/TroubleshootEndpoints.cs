using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Server;

/// <summary>
/// The symptom troubleshooter (docs/troubleshooter.md) over REST, and what the MCP tools share with it. Looking needs View; the one offered fix needs Signal
/// and a slot that isn't locked, here and once more just before it is done.
/// </summary>
public static class TroubleshootEndpoints
{
    /// <summary>Does the fix a person agreed to and puts what became of it in the activity feed.</summary>
    public static async Task<FixResult> Fix(Troubleshooter shooter, ActivityLog activity, TroubleRequest q, string fix, Principal who, bool mcp, CancellationToken cancel)
    {
        var offered = shooter.Diagnose(q, PlaybooksHost.Actor(who, mcp: mcp)).Fix;
        void Add(string how) => activity.Add("troubleshoot.fix", $"Fix a problem in slot {q.Slot}: {offered?.Text} {how}{(mcp ? " (MCP)" : "")}", q.Slot,
            Actors.FromAddress(who.Ip, who.Kind == PrincipalKind.Local), null, "The problem: " + q.Symptom);
        try
        {
            var r = await shooter.FixAsync(q, fix, PlaybooksHost.Actor(who, mcp: mcp), cancel);
            Add(r.Outcome switch { FixOutcome.Worked => "It worked.", FixOutcome.NotSeen => "It was done, but the room didn't show the change.", _ => "It couldn't be done." });
            return r;
        }
        catch (OperationCanceledException) { Add("It was done; nobody waited to see whether it worked."); throw; }
    }

    public static void Map(RouteGroupBuilder slotApi, Troubleshooter shooter, ActivityLog activity)
    {
        static string? Str(JsonElement b, string key) =>
            b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static TroubleRequest Request(int n, JsonElement b) => new(n, Str(b, "symptom") ?? "", Str(b, "device"), Str(b, "want"));
        static Principal Who() => Principal.Current ?? Principal.Anonymous("");

        // Changes nothing; it is a POST because of what it is asked.
        slotApi.MapPost("/troubleshoot", (int n, JsonElement body) => PlaybookEndpoints.Try(() => shooter.Diagnose(Request(n, body), PlaybooksHost.Actor(Who()))));
        slotApi.MapPost("/troubleshoot/fix", async (int n, JsonElement body, HttpContext ctx) =>
        {
            var who = Who();
            try { var r = await Fix(shooter, activity, Request(n, body), Str(body, "fix") ?? "", who, false, ctx.RequestAborted); return PlaybookEndpoints.Try(() => r); }
            catch (PlaybookSessionException e) { return PlaybookEndpoints.Try(() => throw e); }
        });
    }
}
