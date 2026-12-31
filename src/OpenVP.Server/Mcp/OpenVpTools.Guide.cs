using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Guides;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>A room's how-to guide (docs/room-guide.md). There is no way here to put it on the QR page: that takes a person.</summary>
public sealed partial class OpenVpTools
{
    [McpServerTool(Name = "room_guide", Title = "Room how-to guide", Destructive = true)]
    [Description("The short guide that tells people in a slot's room how to use it. action get: the parts (on, present, source, volume, call, off, more) with their texts, notes on what OpenVP couldn't find out, and why it may be outdated. make: writes it from the CONFIRMED room model with pictures of the real touch panel, or writes it again after a change; what people edited stays. edit: change texts, for guests, in plain words without signal names, and only what you know is true about this room. After make or edit the guide is off the room's QR page until a person looks at it and turns it on in the console (Tools, Room model): tell them.")]
    public async Task<object> RoomGuide(
        [Description("Slot number, 1-based.")] int slot,
        [Description("get (default), make or edit.")] string action = "get",
        [Description("For edit: a JSON array of the parts to change, such as [{\"id\":\"call\",\"text\":\"1. ...\\n2. ...\"}]. Optional in each: title, text (null brings back OpenVP's own), photo (a photo's id, \"\" for none) and hidden.")] string? parts = null,
        [Description("For edit: the revision that get gave you.")] long? revision = null,
        CancellationToken cancel = default)
    {
        var api = bridge.Guides ?? throw new McpException("Guides aren't available.");
        var what = (action ?? "").Trim().ToLowerInvariant();
        var p = what == "get" ? bridge.Require(Perm.View, slot) : bridge.Require(Perm.LoadProgram, slot, locks: true);
        try
        {
            switch (what)
            {
                case "get": break;
                case "make":
                    var again = api.Guides.Get(slot) != null;
                    await api.Guides.Make(slot, p.Display + " (MCP)", false, Pictures(forGuests: true), cancel);
                    bridge.Note?.Invoke("guide.make", GuideApi.MadeNote(slot, again) + " (MCP)", slot);
                    break;
                case "edit":
                    if (parts == null || revision == null) throw new McpException("Give the parts to change and the revision.");
                    api.Guides.Edit(slot, revision.Value, api.Edits(slot, JsonSerializer.Deserialize<JsonElement>(parts)), p.Display + " (MCP)", false);
                    bridge.Note?.Invoke("guide.edit", $"Changed the guide of slot {slot} (MCP)", slot);
                    break;
                default: throw new McpException("action is get, make or edit.");
            }
        }
        catch (JsonException e) { throw new McpException($"The parts aren't valid JSON: {e.Message}"); }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or GuideConflictException or IOException or UnauthorizedAccessException) { throw new McpException(e.Message); }
        return api.Dto(slot);
    }
}
