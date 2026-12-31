using System.Text.Json.Serialization;

namespace OpenVP.Core.Ops;

/// <summary>Where a whole deploy is.</summary>
public static class DeployState
{
    /// <summary>Waiting for the quiet time, for an empty room or for a slot lock to end.</summary>
    public const string Waiting = "waiting";
    public const string Running = "running";
    /// <summary>Waiting for a person.</summary>
    public const string Paused = "paused";
    public const string Done = "done";
    /// <summary>A room failed, so the rest was left alone.</summary>
    public const string Stopped = "stopped";
    public const string Cancelled = "cancelled";
    public static bool Over(string s) => s is Done or Stopped or Cancelled;
}

/// <summary>Where one room is.</summary>
public static class DeployRoomState
{
    public const string Queued = "queued", Loading = "loading", Starting = "starting", Checking = "checking", GoingBack = "going back";
    /// <summary>The new program is in and its room checks passed.</summary>
    public const string Ok = "ok";
    /// <summary>A person kept the new program without a passed check.</summary>
    public const string Kept = "kept";
    /// <summary>It couldn't be told how the room is; a person decides.</summary>
    public const string Ask = "needs you";
    public const string WentBack = "went back";
    public const string Failed = "failed";
    public static bool Busy(string s) => s is Loading or Starting or Checking or GoingBack;
}

/// <summary>A slot on a target that gets the program. Everything needed to go on after a restart is in here.</summary>
public sealed class DeployRoom
{
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    /// <summary>The target's address when the deploy started: if it changes, the deploy stops and asks.</summary>
    public string Url { get; set; } = "";
    public int Slot { get; set; }
    public string? RoomName { get; set; }
    public string State { get; set; } = DeployRoomState.Queued;
    public string Message { get; set; } = "";
    public DateTimeOffset? Changed { get; set; }

    /// <summary>What was in the slot before, noted before the first load.</summary>
    public string? PreviousProgram { get; set; }
    public string? PreviousVersion { get; set; }
    public string? Snapshot { get; set; }
    public bool HadProgram { get; set; }
    public bool WasRunning { get; set; }
    /// <summary>The slot already ran exactly this version, so nothing was loaded and there is nothing to go back to.</summary>
    public bool AlreadyThere { get; set; }

    public int Loads { get; set; }
    /// <summary>Saved before the load is sent. After a restart the target is asked what it has instead of being sent the program again.</summary>
    public bool LoadSent { get; set; }
    public string? LoadError { get; set; }
    /// <summary>Each check's last result before ours, so an old result is never taken for a new one.</summary>
    public Dictionary<string, string>? Baseline { get; set; }
    public string? BackReason { get; set; }
    public bool BackSent { get; set; }
    public int BackTries { get; set; }
    /// <summary>A person chose to go back, whatever is in the slot now.</summary>
    public bool BackByPerson { get; set; }
    [JsonIgnore] public bool CanGoBack => Loads > 0 && !AlreadyThere;
}

public sealed class Deploy
{
    public string Id { get; set; } = "";
    /// <summary>The program's file name.</summary>
    public string Program { get; set; } = "";
    /// <summary>The version id a target shows once these files are in a slot (<see cref="ProgramVersions"/>).</summary>
    public string Version { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public string Who { get; set; } = "";
    /// <summary>Whose rights it uses: who started it, then who last let it go on. Null when it was started before that was kept.</summary>
    public Security.Author? Author { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? Finished { get; set; }
    public string State { get; set; } = DeployState.Waiting;
    public string Message { get; set; } = "";
    /// <summary>"22:00" and "05:00", in the time zone of the server that pushes; both null for any time.</summary>
    public string? QuietFrom { get; set; }
    public string? QuietTo { get; set; }
    public int IdleMinutes { get; set; }
    public bool PauseAfterFirst { get; set; }
    /// <summary>Started over MCP.</summary>
    public bool ByAssistant { get; set; }
    /// <summary>Over MCP only test slots may be changed: that holds for the slots on the targets too.</summary>
    public bool TestSlotsOnly { get; set; }
    public bool PauseRequested { get; set; }
    public bool CancelRequested { get; set; }
    public DateTimeOffset WaitingSince { get; set; }
    public List<DeployRoom> Rooms { get; set; } = new();

    /// <summary>Completed to end a wait early (pause, cancel).</summary>
    [JsonIgnore] internal TaskCompletionSource Wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record DeployRequest(IReadOnlyList<(string Name, byte[] Data)> Files, IReadOnlyList<(string TargetId, int Slot)> Rooms, string? QuietFrom = null, string? QuietTo = null, int IdleMinutes = 15, bool PauseAfterFirst = false, bool ByAssistant = false, bool TestSlotsOnly = false);

/// <summary>What a look at one room before a deploy found. A problem prevents the start; a warning is for the person to read.</summary>
public sealed record DeployRoomPlan(string TargetId, string Target, int Slot, string? RoomName, string? Program, string? State, bool SameVersion, IReadOnlyList<string> Checks, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings);

public sealed record DeployPlan(string Program, string Version, IReadOnlyList<DeployRoomPlan> Rooms)
{
    public bool Ready => Rooms.All(r => r.Problems.Count == 0);
}

/// <summary>How patient a deploy is.</summary>
public sealed record DeployTimes
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Between two looks while waiting for the quiet time or an empty room.</summary>
    public TimeSpan WaitPoll { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>How long a target may be silent before a person is asked.</summary>
    public TimeSpan Silent { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>After a load or going back whose answer was lost: time for the target to finish it before it is asked.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>A program counts as running when it has been running this long.</summary>
    public TimeSpan Hold { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan StartLimit { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>A deploy that got nowhere for this long asks a person before it goes on.</summary>
    public TimeSpan Forgotten { get; init; } = TimeSpan.FromDays(7);
}
