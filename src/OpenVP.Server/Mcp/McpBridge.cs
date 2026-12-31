using ModelContextProtocol;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// What the MCP tools (<see cref="OpenVpTools"/>) need from the server. The processor, sign-in and recordings are the same objects the
/// REST API uses; loading, starting and stopping are delegates the server fills in with the code behind its own endpoints, so a program
/// loaded through MCP gets the same snapshot, version, crash history and activity entry as one loaded from the console.
/// </summary>
public sealed class McpBridge(Processor processor, Authz authz)
{
    public Processor Processor { get; } = processor;
    public Authz Authz { get; } = authz;
    public SlotRecordings? Recordings { get; set; }
    /// <summary>The flight recorder (OpenVpTools.Flight.cs).</summary>
    public FlightRecorder? Flight { get; set; }
    /// <summary>Presses followed through the program (OpenVpTools.Presses.cs).</summary>
    public PressApi? Presses { get; set; }
    /// <summary>Log lines attached to running programs (OpenVpTools.Logpoints.cs).</summary>
    public Logpoints? Logpoints { get; set; }
    /// <summary>Which line of a program set a signal (OpenVpTools.Source.cs).</summary>
    public OpenVP.Core.Inspection.SetByTracker? SetBy { get; set; }
    /// <summary>Reported problems (OpenVpTools.Problems.cs).</summary>
    public ProblemApi? Problems { get; set; }
    /// <summary>The log on disk (query_log, summarize_log); null when it is switched off.</summary>
    public OpenVP.Core.Logs.LogStore? Logs { get; set; }
    /// <summary>What the slots' signals mean in their rooms (OpenVpTools.Room.cs). The tools never confirm: that takes a person in the console.</summary>
    public OpenVP.Core.Rooms.RoomModels? Rooms { get; set; }
    /// <summary>The CIP device probes (Labs: cip-device-probe); the probe tools refuse while it is null or the switch is off.</summary>
    public OpenVP.Panels.CipProbeManager? CipProbes { get; set; }
    /// <summary>Saved room checks and their results (OpenVpTools.RoomChecks.cs).</summary>
    public RoomCheckApi? RoomChecks { get; set; }
    /// <summary>The rooms in plain words (get_room_health with plain).</summary>
    public OpenVP.Core.Ops.RoomStatusService? RoomStatus { get; set; }
    /// <summary>Phones that stand in for an offline touch panel (get_room_health with plain, only to look).</summary>
    public OpenVP.Core.RoomAccess.BackupPanels? BackupPanels { get; set; }
    /// <summary>Rooms that ask for live help or have it (get_room_health with plain, only to look).</summary>
    public OpenVP.Core.RoomAccess.LiveHelp? LiveHelp { get; set; }
    /// <summary>Hours, power cycles, movements and faults of the rooms' devices (get_room_health with historyDays).</summary>
    public OpenVP.Core.Rooms.RoomWearService? Wear { get; set; }
    /// <summary>Thumbs up and down (get_room_health with historyDays).</summary>
    public OpenVP.Core.Ratings.RoomRatingService? Ratings { get; set; }
    /// <summary>Care tasks (OpenVpTools.Care.cs).</summary>
    public OpenVP.Core.Care.CareService? Care { get; set; }
    /// <summary>Early warnings (get_room_health with trends).</summary>
    public OpenVP.Core.Trends.TrendService? Trends { get; set; }
    /// <summary>What the rooms lack (get_room_health with setup).</summary>
    public OpenVP.Core.Setup.SetupAudit? Setup { get; set; }
    /// <summary>What people know is broken in a room (OpenVpTools.KnownIssues.cs).</summary>
    public OpenVP.Core.KnownIssues.KnownIssueService? KnownIssues { get; set; }
    /// <summary>When rooms are taken, and which are free (OpenVpTools.Meetings.cs).</summary>
    public OpenVP.Core.Meetings.MeetingService? Meetings { get; set; }
    /// <summary>The asset records (room_assets).</summary>
    public OpenVP.Core.Assets.AssetService? Assets { get; set; }
    /// <summary>The handover pack and the service report (room_paperwork).</summary>
    public OpenVP.Core.Paperwork.PaperworkService? Paperwork { get; set; }
    /// <summary>Tickets of rooms that keep failing (OpenVpTools.Tickets.cs).</summary>
    public TicketApi? Tickets { get; set; }
    /// <summary>The service desk (OpenVpTools.Desk.cs).</summary>
    public DeskApi? Desk { get; set; }
    /// <summary>What fixed what before (OpenVpTools.Fixes.cs).</summary>
    public FixApi? Fixes { get; set; }
    /// <summary>The commissioning gate (get_room_health with commissioning).</summary>
    public OpenVP.Core.Commissioning.CommissioningService? Commissioning { get; set; }
    /// <summary>Starting a room fresh (OpenVpTools.RoomReset.cs).</summary>
    public RoomResetApi? RoomReset { get; set; }
    /// <summary>Running a room without a broken device (OpenVpTools.RunWithout.cs).</summary>
    public RunWithoutApi? RunWithout { get; set; }
    /// <summary>What to use instead of a broken device (docs/route-around.md).</summary>
    public OpenVP.Core.Workarounds.RouteAroundService? Routes { get; set; }
    /// <summary>The temporary workaround a slot is running with, or null: a test suite that passes then says so.</summary>
    public Func<int, string?>? WorkingAround { get; set; }
    /// <summary>The rooms for a client's IT team (ClientTools.cs).</summary>
    public OpenVP.Core.RoomHelp.ClientRooms? ClientRooms { get; set; }
    /// <summary>Pointing a slot at a device that was replaced or moved (OpenVpTools.Swaps.cs). The tool only plans.</summary>
    public SwapApi? Swaps { get; set; }
    /// <summary>Whether a silent device or the network is to blame (OpenVpTools.NetCheck.cs).</summary>
    public OpenVP.Core.Reach.NetCheckService? NetCheck { get; set; }
    /// <summary>Devices whose power can be switched, to read (OpenVpTools.SelfHealing.cs).</summary>
    public PowerApi? Power { get; set; }
    /// <summary>What OpenVP fixes by itself, to read: only a person in the console switches it on. Null when alerts are off.</summary>
    public OpenVP.Core.SelfHealing.SelfHealService? SelfHealing { get; set; }
    /// <summary>What to do about each room that isn't OK (get_room_health with plain, and the pages).</summary>
    public OpenVP.Core.Ops.NextSteps? NextSteps { get; set; }
    /// <summary>Which version broke a test (OpenVpTools.Bisect.cs).</summary>
    public BisectApi? Bisect { get; set; }
    /// <summary>Two versions with the same inputs (OpenVpTools.SideBySide.cs).</summary>
    public SideBySideApi? SideBySide { get; set; }
    /// <summary>What a test suite misses (OpenVpTools.Mutation.cs).</summary>
    public MutationApi? Mutation { get; set; }
    /// <summary>Simulators proposed from recorded traffic (OpenVpTools.Learn.cs).</summary>
    public SimLearning? Learning { get; set; }
    /// <summary>Failed room checks played again (OpenVpTools.Repro.cs).</summary>
    public ReproApi? Repro { get; set; }

    /// <summary>The slots' known-good program versions (OpenVpTools.KnownGood.cs).</summary>
    public OpenVP.Core.Ops.KnownGoodService? KnownGood { get; set; }

    /// <summary>The decoder tables for device error replies, and the faults read with them.</summary>
    public OpenVP.Core.ErrorCodes.ErrorTableStore? ErrorTables { get; set; }
    public OpenVP.Core.ErrorCodes.DeviceFaultEngine? DeviceFaults { get; set; }
    /// <summary>Fix playbooks and their sessions (OpenVpTools.Playbooks.cs).</summary>
    public PlaybooksHost? Playbooks { get; set; }
    /// <summary>Which playbooks people with a room's QR code can see: only a person changes those.</summary>
    public QrPageWords? QrPage { get; set; }
    /// <summary>Photos for playbook steps (list_playbooks).</summary>
    public OpenVP.Core.Photos.PhotoLibrary? Photos { get; set; }
    /// <summary>The rooms' how-to guides (OpenVpTools.Guide.cs).</summary>
    public GuideApi? Guides { get; set; }
    /// <summary>Saved scripts and their runs (OpenVpTools.Scripts.cs).</summary>
    public ScriptsApi? Scripts { get; set; }
    /// <summary>Test rigs: a slot's whole test setup in one file (OpenVpTools.Rigs.cs).</summary>
    public RigApi? Rigs { get; set; }
    /// <summary>Random testing (OpenVpTools.Fuzz.cs).</summary>
    public OpenVP.Core.Fuzzing.FuzzService? Fuzz { get; set; }
    /// <summary>Soak tests and the stability grade (OpenVpTools.Stability.cs).</summary>
    public StabilityApi? Stability { get; set; }
    /// <summary>What is wrong in a room, by symptom (OpenVpTools.Troubleshoot.cs), and the feed its fixes are noted in.</summary>
    public OpenVP.Core.Troubleshooting.Troubleshooter? Troubleshooter { get; set; }
    public ActivityLog? Activity { get; set; }

    // The rest of the console (OpenVpTools.Console.cs).
    /// <summary>Alerts, uptime and metrics history; null when OpenVP:Alerts is off.</summary>
    public OpenVP.Core.Alerts.AlertsHost? Alerts { get; set; }
    /// <summary>Program versions, schedules, backups, the text file editor, push targets and staged deploys.</summary>
    public OpsServices? Ops { get; set; }
    /// <summary>A folder of a slot's NVRAM or User files (GET /api/slots/{n}/files): (slot, root, path).</summary>
    public Func<int, string?, string?, IResult>? ListFiles { get; set; }
    /// <summary>A slot's support bundle as a zip: (slot, with the program's files).</summary>
    public Func<ProgramSlot, bool, byte[]>? SupportBundle { get; set; }
    /// <summary>What slots do by themselves when something happens (OpenVpTools.Triggers.cs).</summary>
    public OpenVP.Core.Triggers.TriggerService? Triggers { get; set; }

    /// <summary>Load a program from a file on this computer: (slot, path, start, who) → null when it loaded, else why not.</summary>
    public Func<int, string, bool, string, Task<string?>>? LoadFromPath { get; set; }
    public Func<int, Task>? Start { get; set; }
    public Action<int>? Stop { get; set; }
    public Func<int, Task>? Restart { get; set; }
    /// <summary>The slot as the REST API shows it (GET /api/slots/{n}).</summary>
    public Func<ProgramSlot, object>? SlotDto { get; set; }
    /// <summary>Who is calling, for the activity feed ("this computer", an address).</summary>
    public Func<HttpContext?, string> Who { get; set; } = _ => Actors.ThisComputer;
    /// <summary>Adds an entry to the activity feed (and so the audit log): (action, text, slot).</summary>
    public Action<string, string, int?>? Note { get; set; }

    // Upload, URL load and the compatibility check (OpenVpTools.Upload.cs).
    /// <summary>Load a program from files sent in the call, exactly as the console's upload does: (slot, files with the program first, start, who) → null when it loaded, else why not. Adds no activity entry; the tool does.</summary>
    public Func<int, IReadOnlyList<(string Name, byte[] Data)>, bool, string, Task<string?>>? LoadFiles { get; set; }
    /// <summary>The verdict the console shows before loading (POST /api/check) for these files, program first. Loads nothing.</summary>
    public Func<IReadOnlyList<(string Name, byte[] Data)>, Task<object>>? CheckFiles { get; set; }
    /// <summary>The slot's compatibility report as text (GET /api/slots/{n}/compat).</summary>
    public Func<ProgramSlot, string>? CompatText { get; set; }
    /// <summary>Most bytes one upload or download may hold, all files together (<c>OpenVP:McpUploadMaxMB</c>, default 64).</summary>
    public long MaxUploadBytes { get; set; } = 64L * 1024 * 1024;
    /// <summary><c>OpenVP:McpUrlLoad</c>: <c>public</c> (default), <c>any</c> or <c>off</c>. See OpenVpTools.Upload.cs.</summary>
    public string UrlLoad { get; set; } = "public";
    /// <summary>Named runtime-state snapshots (snapshot_state, restore_state), in memory with optional files under data/programNN/state.</summary>
    public SlotStateStore States => _states ??= SlotStateStore.For(Processor);
    private SlotStateStore? _states;
    /// <summary>Restart a slot with a step while nothing runs: (slot, between) unloads, runs between, loads and starts, with the server's own restart bookkeeping.</summary>
    public Func<int, Action, Task>? RestartWith { get; set; }

    /// <summary>
    /// The caller may do this, or an <see cref="McpException"/> that the client shows as the tool's error. Same rules as the REST
    /// endpoint with the same job (see PolicyTable): the permission, a slot the account may use, and a slot lock if the endpoint honours one.
    /// Then, when <see cref="RequireTestSlot"/> is on, the test-slot rule: anything that changes a slot (any permission but View and Rooms, or
    /// <paramref name="locks"/>) needs the slot marked "Allow AI testing (MCP)". <paramref name="changes"/> overrides that guess for a tool
    /// that needs a permission other than View but changes nothing (false), or reads with View but still changes something (true).
    /// </summary>
    public Principal Require(Perm perm, int? slot = null, bool locks = false, bool? changes = null)
    {
        var p = Principal.Current ?? throw new McpException("OpenVP couldn't tell who is calling. Send the access key or an API token as 'Authorization: Bearer ...'.");
        if (!p.Has(perm))
        {
            Authz.Denied($"deny:{p.LockId}:mcp:{perm}", "permission.denied", $"{p.Display} tried an MCP tool that needs {perm}", p.ActivityUser ?? p.Name, p.Ip, slot);
            throw new McpException($"Your account isn't allowed to do that (it needs the {perm} permission).");
        }
        // As the Admin endpoints without a slot (+all in PolicyTable).
        if (perm == Perm.Admin && slot == null && !p.AllSlots) throw new McpException("Your account is limited to some slots, so it can't do that.");
        if (slot is { } n)
        {
            if (!Processor.IsValidSlot(n)) throw new McpException($"Slot must be 1–{Processor.Slots.Count}.");
            if (!p.CanSlot(n))
            {
                Authz.Denied($"deny:{p.LockId}:{n}:mcp", "permission.denied", $"{p.Display} tried an MCP tool on a slot it isn't allowed to use", p.ActivityUser ?? p.Name, p.Ip, n);
                throw new McpException($"Your account isn't allowed to use slot {n}.");
            }
            if (locks && Authz.Locks.Blocking(n, p) is { } l)
            {
                Authz.Denied($"lock:{p.LockId}:mcp:{n}", "lock.denied", $"{p.Display} tried an MCP tool but slot {n} is locked by {l.By}", p.ActivityUser ?? p.Name, p.Ip, n);
                throw new McpException(SlotLocks.Message(l));
            }
            if ((changes ?? (locks || perm is not (Perm.View or Perm.Rooms))) && !AllowsTesting(Processor.Slot(n)))
            {
                Authz.Denied($"mcptest:{p.LockId}:{n}", "permission.denied", $"{p.Display} tried an MCP tool on slot {n}, which isn't marked for AI testing", p.ActivityUser ?? p.Name, p.Ip, n);
                throw new McpException(NotATestSlot(n));
            }
        }
        return p;
    }

    // ------------------------------------------------------------------ test slots (OpenVP:McpRequireTestSlot)

    /// <summary>OpenVP:McpRequireTestSlot: MCP tools may only change slots the user marked "Allow AI testing (MCP)".</summary>
    public bool RequireTestSlot { get; set; }

    /// <summary>Whether MCP tools may change this slot now: always when <see cref="RequireTestSlot"/> is off and the call isn't from the hub, else only when it is marked for testing.</summary>
    public bool AllowsTesting(ProgramSlot s) => !(RequireTestSlot || Principal.Current?.ViaHub == true) || s.Settings.McpTesting;

    /// <summary>The refusal an assistant gets on a slot that isn't marked for testing: what to ask the user, and that it can't do it itself.</summary>
    public static string NotATestSlot(int n) =>
        $"Slot {n} isn't marked for AI testing, so OpenVP won't let an MCP client change it (presses are real: relays, serial ports and IR react). " +
        $"Ask the user to tick \"Allow AI testing (MCP)\" in slot {n}'s settings in the OpenVP web console if this slot is safe to test on, or use a slot that is marked " +
        "(list_slots shows which). You can't change this setting yourself. Reading the slot (signals, log, controls) still works.";
}
