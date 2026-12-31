using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>When rooms are taken, over MCP (docs/meetings.md). It only reads: calendars and who is told are set by an Admin in the console.</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "room_meetings", Title = "When rooms are taken, and which are free", ReadOnly = true, Idempotent = true)]
    [Description("When each room with a calendar is taken in the next 7 days (times only: OpenVP keeps no titles or people), and headsUp for a room that has a problem before a meeting: what is broken, what to do meanwhile, and which other rooms are free. "
        + "With start and end, free lists the rooms that are free then by their calendar, OK at their last check and without a known issue. A room that isn't in it may still be free: its calendar may be missing, old or partly unreadable (unread, problem), or nobody checked the room. This books nothing.")]
    public object RoomMeetings(
        [Description("Slot number, 1-based; leave out for every room with a calendar.")] int? slot = null,
        [Description("Start of a span to find free rooms for, like 2026-03-31T14:00:00-05:00.")] string? start = null,
        [Description("Its end.")] string? end = null)
    {
        var meetings = bridge.Meetings ?? throw new McpException("Meetings aren't available.");
        var p = bridge.Require(Perm.View, slot);
        try
        {
            var at = MeetingEndpoints.Span(start, end);
            return MeetingEndpoints.List(meetings, P, n => bridge.RoomStatus?.NameOf(n) ?? $"Slot {n}", p.CanSlot, slot, at?.Start, at?.End);
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
    }
}
