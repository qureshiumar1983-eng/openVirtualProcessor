using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>Fix playbooks (docs/playbooks.md): find the one for a fault, read, check and save them, and walk someone through one. Same rules as <see cref="PlaybookEndpoints"/>.</summary>
public sealed partial class OpenVpTools
{
    private PlaybooksHost Books => bridge.Playbooks ?? throw new McpException("Playbooks aren't available.");

    private static JsonElement BookJson(object o) => JsonSerializer.SerializeToElement(o, PlaybooksHost.Json);

    private static T BookTry<T>(Func<T> work)
    {
        try { return work(); }
        catch (PlaybookSessionException e) { throw new McpException(e.Message); }
    }

    private static PlaybookSituation Fault(int slot, string? symptom, string? deviceId, string? deviceKind, string? maker, string? model, string? roomType, string? alertKind, string? failedTest) => new()
    {
        Slot = slot, Symptoms = string.IsNullOrWhiteSpace(symptom) ? [] : [symptom.Trim()], DeviceId = deviceId, DeviceKind = deviceKind, Maker = maker, Model = model, RoomType = roomType, AlertKind = alertKind, FailedTest = failedTest
    };

    [McpServerTool(Name = "list_playbooks", Title = "List fix playbooks", ReadOnly = true, Idempotent = true)]
    [Description("Lists the fix playbooks (step-by-step ways to fix a known fault): id, title, what each is for, version, whether it is built in, changed here or made here, and whether it is turned on. Also the known symptoms, the @names a playbook can use instead of signal names, and playbook files that couldn't be read. photos lists the photos a step can show by id, with their captions, and which ids steps ask for that nobody has taken yet (missing); a person adds photos on the Playbooks page. For a fault you have now, use find_playbooks.")]
    public object ListPlaybooks([Description("Also list this slot's own photos, which its room shows before a shared one with the same id.")] int? slot = null)
    {
        bridge.Require(Perm.View, slot);
        var o = System.Text.Json.Nodes.JsonNode.Parse(BookJson(Books.ListDto()).GetRawText())!.AsObject();
        if (bridge.Photos is { } photos)
        {
            object Of(int? n) => new { photos = photos.For(n).List().Select(p => new { p.Id, p.Caption }), missing = photos.Uses(n, Principal.Current!.CanSlot).Select(u => u.Key).Where(id => photos.For(n).Get(id) == null && photos.Shared.Get(id) == null).Order(StringComparer.Ordinal) };
            o["photos"] = JsonSerializer.SerializeToNode(Of(null), PlaybooksHost.Json);
            if (slot != null) o["slotPhotos"] = JsonSerializer.SerializeToNode(Of(slot), PlaybooksHost.Json);
        }
        return o;
    }

    [McpServerTool(Name = "find_playbooks", Title = "Find playbooks for a fault", ReadOnly = true, Idempotent = true)]
    [Description("Ranks the fix playbooks that fit a fault in a slot's room and says why each matched and what couldn't be told. Give what you know: at least a symptom, an alert kind or a failed test. Use it after an alert, a failed test or a complaint, before changing anything; then get_playbook to read one or start_playbook to work through it.")]
    public object FindPlaybooks(
        [Description("Slot number, 1-based.")] int slot,
        [Description("no-picture, no-sound, cant-be-heard, cant-share, no-control, panel-offline, device-not-answering, wont-turn-on, program-stopped, or one a playbook here uses.")] string? symptom = null,
        [Description("The device it is about: its id in the room model, or the IP ID of a panel or device (\"03\").")] string? deviceId = null,
        [Description("Kind of device, e.g. display, projector, touch-panel.")] string? deviceKind = null,
        [Description("The device's maker.")] string? maker = null,
        [Description("The device's model.")] string? model = null,
        [Description("The type of room, e.g. boardroom.")] string? roomType = null,
        [Description("The kind of alert that was raised, e.g. device.offline.")] string? alertKind = null,
        [Description("The name of the test that failed.")] string? failedTest = null)
    {
        bridge.Require(Perm.View, slot);
        return BookJson(new { slot, matches = BookTry(() => Books.Match(Fault(slot, symptom, deviceId, deviceKind, maker, model, roomType, alertKind, failedTest))) });
    }

    [McpServerTool(Name = "get_playbook", Title = "Read a playbook", ReadOnly = true, Idempotent = true)]
    [Description("One playbook in full, as the JSON that save_playbook takes, with its version and whether it is built in. Read a built-in one as an example before writing your own.")]
    public object GetPlaybook([Description("The playbook's id from list_playbooks.")] string id)
    {
        bridge.Require(Perm.View);
        return BookJson(PlaybooksHost.PlaybookDto(Books.Store.Get(id) ?? throw new McpException($"There's no playbook \"{id}\". See list_playbooks.")));
    }

    [McpServerTool(Name = "check_playbook", Title = "Check a playbook", ReadOnly = true, Idempotent = true)]
    [Description("Checks a playbook without saving it and lists every problem: unknown properties, steps that lead nowhere, can't be reached or never end, actions without a risk or without who they are approved for.")]
    public object CheckPlaybook([Description("The playbook as JSON text.")] string playbook)
    {
        bridge.Require(Perm.View);
        return BookJson(PlaybooksHost.CheckDto(playbook));
    }

    [McpServerTool(Name = "save_playbook", Title = "Save a playbook", Destructive = true)]
    [Description("Saves a playbook for the whole processor (needs the LoadProgram permission for every slot). A new id adds one; an existing id replaces it, also a built-in one. People in rooms will follow it and its actions press real controls: show the user the steps and get their yes first, keep what a user is asked to do safe for anyone (no ladders, no opening equipment, no mains wiring), and approve actions for technicians only when in doubt. Run check_playbook first.")]
    public object SavePlaybook(
        [Description("The playbook as JSON text, see get_playbook for the format.")] string playbook,
        [Description("The version you started from (from get_playbook), or 0 for a new one; refused if someone changed it meanwhile.")] int? expectedVersion = null)
    {
        var p = bridge.Require(Perm.LoadProgram);
        if (!p.AllSlots) throw new McpException("Your account is limited to some slots, and a playbook is for all of them, so it can't save one.");
        // A playbook can press controls in any slot, so the test-slot rule counts for each slot that has a program.
        if (P.Slots.FirstOrDefault(s => (s.Runtime != null || s.ProgramPath != null) && !bridge.AllowsTesting(s)) is { } closed) throw new McpException("A playbook works in every slot. " + McpBridge.NotATestSlot(closed.Number));
        try
        {
            if (bridge.QrPage?.WhyNotPlaybook(playbook, p) is { } no) throw new McpException(no);
            var before = Books.Store.Get(Playbook.Parse(playbook).Id)?.Playbook.Version;
            var saved = Books.Store.Save(playbook, expectedVersion);
            if (saved.Playbook.Version != before) bridge.Note?.Invoke("playbook.save", $"Saved the playbook “{saved.Playbook.Title}” (version {saved.Playbook.Version}) (MCP)", null);
            return BookJson(new { id = saved.Playbook.Id, title = saved.Playbook.Title, version = saved.Playbook.Version, source = saved.Source, changed = saved.Playbook.Version != before });
        }
        catch (Exception e) when (e is PlaybookFormatException or PlaybookConflictException or InvalidOperationException or IOException or UnauthorizedAccessException) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "start_playbook", Title = "Start working through a playbook", Destructive = false)]
    [Description("Opens a guided session of a playbook for a slot's room and returns its first step. Nothing is pressed by starting. The answer has sessionId (id), seq, phase and step: phase read = an instruction for the person; answer = a question with its answers; agree = OpenVP offers to do something in the room; check or act = OpenVP is busy, call get_playbook_session; over = finished, with result and summary. When step.testPicture is true, give the person the address of this OpenVP's /testpicture.html?slot=N to open on the computer that is connected to the display. Which steps you get (user, technician, programmer) comes from your permissions. Go on with playbook_step.")]
    public object StartPlaybook(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The playbook's id from find_playbooks.")] string id,
        [Description("Set to user when the person following it is just someone in the room: they then get only the steps for users. You can't ask for more than your permissions give.")] string? @as = null,
        [Description("The symptom, as in find_playbooks.")] string? symptom = null,
        [Description("The device it is about: its id in the room model, or its IP ID (\"03\"). Needed for checks on whether that device is connected.")] string? deviceId = null,
        [Description("The kind of alert it is about.")] string? alertKind = null,
        [Description("The test that failed.")] string? failedTest = null)
    {
        var p = bridge.Require(Perm.View, slot);
        return BookJson(BookTry(() => Books.Start(id, Fault(slot, symptom, deviceId, null, null, null, null, alertKind, failedTest), PlaybooksHost.Actor(p, @as, mcp: true))));
    }

    [McpServerTool(Name = "playbook_step", Title = "Take a playbook step", Destructive = true)]
    [Description("Takes the step a playbook session is at and returns the next one. Put every instruction and question to the person in the room and wait for what they say: never invent an answer or say something was done that wasn't. action: continue (the instruction was followed; in phase agree: go ahead, which presses a REAL control, switches the source or restarts the program, so ask first and tell them the risk), answer (with the id of the answer they gave), decline (they don't want the action), stop (end the session). seq must be the one you were given; if it is out of date nothing happens and you should look with get_playbook_session.")]
    public object PlaybookStep(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The session's id from start_playbook.")] string sessionId,
        [Description("The seq of the step you are answering.")] int seq,
        [Description("continue, answer, decline or stop.")] string action,
        [Description("For answer: the id of the chosen answer.")] string? answer = null)
    {
        var p = bridge.Require(Perm.View, slot);
        var by = PlaybooksHost.Actor(p, mcp: true);
        return BookJson(BookTry(() =>
        {
            var v = Books.Session(slot, sessionId);
            switch (Act(action, "continue", "answer", "decline", "stop"))
            {
                case "continue":
                    if (seq != v.Seq) throw new McpException("This step was already done. Look at the step it is at now with get_playbook_session.");
                    // Going ahead with an action is a press or a restart like any other tool's: permission, lock and test slot. If the step changes meanwhile, the engine refuses the seq.
                    if (v.Phase == PlaybookPhase.Agree) bridge.Require(v.Step?.Do is PlaybookAction.Restart or PlaybookAction.PowerCycle or PlaybookAction.Reconnect ? Perm.Operate : Perm.Signal, slot, locks: true);
                    return Books.Engine.Continue(v.Id, seq, by);
                case "answer": return Books.Engine.Answer(v.Id, seq, answer ?? "", by);
                case "decline": return Books.Engine.Decline(v.Id, seq, by);
                case "stop": return Books.Engine.Stop(v.Id, by);
                default: throw new UnreachableException();
            }
        }));
    }

    [McpServerTool(Name = "get_playbook_session", Title = "Look at a playbook session", ReadOnly = true, Idempotent = true)]
    [Description("Where a playbook session is: its step, seq, phase and history, and when it is over the result and a summary of what was tried. With waitSeconds it waits while OpenVP is checking or acting (phase check or act) and returns as soon as that is done. Leave out sessionId to list the slot's sessions.")]
    public async Task<object> GetPlaybookSession(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The session's id from start_playbook.")] string? sessionId = null,
        [Description("Wait up to this many seconds while OpenVP is busy (0 to 60, default 0).")] int waitSeconds = 0,
        CancellationToken cancel = default)
    {
        bridge.Require(Perm.View, slot);
        if (string.IsNullOrWhiteSpace(sessionId))
            return BookJson(new { slot, sessions = Books.Engine.List(slot).Select(s => new { s.Id, s.PlaybookId, s.Title, s.StartedBy, s.Started, s.Ended, s.Phase, s.Result }) });
        var end = Environment.TickCount64 + Math.Clamp(waitSeconds, 0, 60) * 1000L;
        var v = BookTry(() => Books.Session(slot, sessionId));
        while (v.Phase is PlaybookPhase.Check or PlaybookPhase.Act && Environment.TickCount64 < end)
        {
            await Task.Delay(200, cancel);
            v = BookTry(() => Books.Session(slot, sessionId));
        }
        return BookJson(v);
    }
}
