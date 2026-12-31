using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The room model over MCP (<see cref="RoomModels"/>, <see cref="RoomEndpoints"/>): what the room is doing in plain words, what its signals mean, suggestions, the
/// check, and what an action would come down to. There is deliberately no tool that confirms (that takes a person in the console) and none that carries a plan out.
/// </summary>
public sealed partial class OpenVpTools
{
    private const string AskToConfirm = "Only a person can confirm items, in the web console: Tools, Room model. Ask them to; you can't do it yourself.";

    private RoomModels Rooms => bridge.Rooms ?? throw new McpException("The room model isn't available.");

    [McpServerTool(Name = "get_room_state", Title = "Get the room's state", ReadOnly = true, Idempotent = true)]
    [Description("What the slot's room is doing now, in plain words (text) and as data: power, source, volume, mute, and each device's power, input, errors and whether it is online. Uses the slot's room model, and only the part a person confirmed. When something can't be told it says unknown with the reason: pass that on, don't fill it in. problem says why nothing can be read; unconfirmed counts what was left out because nobody confirmed it.")]
    public object GetRoomState(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Also read suggestions nobody confirmed (default false). Each is marked confirmed=false and may be wrong: say so.")] bool includeUnconfirmed = false)
    {
        bridge.Require(Perm.View, slot);
        return RoomEndpoints.Node(Rooms.State(slot, includeUnconfirmed))!;
    }

    [McpServerTool(Name = "get_room_model", Title = "Get the room model", ReadOnly = true, Idempotent = true)]
    [Description("The slot's room model: what the program's signals mean in the room. It has the room's name, type and roles (power, source, volume, mute, error, occupied) and its devices with theirs (power, input, volume, mute, online, position, error), each feedback (read) or command (done), with the signal or named values, and origin: confirmed by whom, or the confidence and evidence of a suggestion. Also returns revision (needed to save a change), unconfirmed (how many items wait for a person), actions (what plan_room_action can do now) and loadError. model is null when the slot has none: propose_room_model suggests one.")]
    public object GetRoomModel([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var o = RoomEndpoints.Overview(Rooms, slot);
        if ((int)o["unconfirmed"]! > 0) o["note"] = AskToConfirm;
        return o;
    }

    [McpServerTool(Name = "propose_room_model", Title = "Suggest a room model", ReadOnly = true, Idempotent = true)]
    [Description("Suggests a room model from the loaded program: signal names, panel labels, devices, simulators, sockets and comments. Each item has a confidence (0 to 1) and its evidence in words. It misses unusual names rather than inventing roles, so check it against find_signals and explain_signal. Saves nothing: save_room_model does, as unconfirmed suggestions for a person to review.")]
    public object ProposeRoomModel([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        if (P.Slot(slot).Runtime == null) throw new McpException($"Slot {slot} has no program. Load one with load_program.");
        return new { model = RoomEndpoints.Node(Rooms.Propose(slot)), saved = false, note = "Suggestions, not facts. Nothing was saved." };
    }

    [McpServerTool(Name = "save_room_model", Title = "Save room model suggestions", Destructive = true, Idempotent = false)]
    [Description("Saves the slot's room model. Whatever you save that is new or changed is unconfirmed, even if you mark it confirmed: a person reviews and confirms each item in the web console, and until then it is never used for an action. Leave model out to add what propose_room_model suggests to the saved model (what is there stays). Or pass the whole model as JSON, as get_room_model returns it with your changes, and the revision you read; items you leave out are removed. Give each item you add origin.evidence, a few plain sentences saying why, for the person who reviews it. Then ask them to review it.")]
    public object SaveRoomModel(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The whole room model as a JSON object. Leave out to add OpenVP's own suggestions. Example: {\"name\":\"Boardroom\",\"roles\":[{\"meaning\":\"volume\",\"direction\":\"feedback\",\"control\":\"Vol_Fb\",\"origin\":{\"evidence\":[\"The DSP's level reply sets it.\"]}}],\"devices\":[{\"name\":\"Display\",\"kind\":\"display\",\"roles\":[{\"meaning\":\"power\",\"direction\":\"command\",\"values\":[{\"name\":\"on\",\"control\":\"Disp_On\"},{\"name\":\"off\",\"control\":\"Disp_Off\"}]}]}]}")] string? model = null,
        [Description("With model: the revision get_room_model gave you. Refused when someone changed the model since. Not needed when the slot has none.")] long? revision = null)
    {
        bridge.Require(Perm.LoadProgram, slot, locks: true);
        var rooms = Rooms;
        try
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                if (P.Slot(slot).Runtime == null) throw new McpException($"Slot {slot} has no program, so there is nothing to suggest from.");
                rooms.AddProposal(slot);
            }
            else RoomEndpoints.Save(rooms, slot, RoomEndpoints.Parse(model), revision);
        }
        catch (Exception e) when (e is ArgumentException or RoomModelConflictException or InvalidOperationException) { throw new McpException(e.Message); }
        var o = RoomEndpoints.Overview(rooms, slot);
        bridge.Note?.Invoke("room.edit", $"Saved the room model of slot {slot}: {RoomEndpoints.Items((int)o["unconfirmed"]!)} to confirm (MCP)", slot);
        o["note"] = AskToConfirm;
        return o;
    }

    [McpServerTool(Name = "check_room_model", Title = "Check the room model", ReadOnly = true, Idempotent = true)]
    [Description("Compares the slot's room model with the loaded program: signals that are gone or changed type (drift: they did fit when the model was made), of the wrong type, that nothing in the program sets or reads, and missing devices and COM ports, with similar names as suggestions. Use it after loading a changed program. It compares names, types and wiring: it can't tell that a signal with the same name now does something else.")]
    public object CheckRoomModel([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        return RoomEndpoints.Node(Rooms.Check(slot) ?? throw new McpException($"Slot {slot} has no room model yet. propose_room_model suggests one."))!;
    }

    [McpServerTool(Name = "plan_room_action", Title = "Plan a room action", ReadOnly = true, Idempotent = true)]
    [Description("Says exactly what a request such as \"turn on the display\" or \"volume 40%\" comes down to: the signals to pulse or set, in order, and what the feedback says now. It does NOT do it, and nothing changes in the room. ok=false says why it can't be done, or asks which device is meant: ask the user. ok=true with no steps means it is already so. Only items a person confirmed are used. If the user wants it done, show them the plan first; press_button and set_value change a slot, under their own rules.")]
    public object PlanRoomAction(
        [Description("Slot number, 1-based.")] int slot,
        [Description("on, off, toggle, select, mute, unmute, toggle mute, volume, up, down or stop.")] string action,
        [Description("A device's name, id or kind, or \"room\". Leave out for the room, or the only device that can.")] string? target = null,
        [Description("For select: the source or input, e.g. HDMI 2. For volume: a percentage, up or down.")] string? value = null)
    {
        bridge.Require(Perm.View, slot);
        return RoomEndpoints.Node(Rooms.Plan(slot, new RoomActionRequest(action, target, value)))!;
    }
}
