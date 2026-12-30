using System.Text.Json.Serialization;

namespace OpenVP.Core.Ops;

/// <summary>Why a version counts as known-good: a room check went green with exactly this version loaded, or a person said so.</summary>
/// <param name="How"><see cref="ByCheck"/> or <see cref="ByHand"/>.</param>
/// <param name="CheckKind">For a check: <see cref="RoomCheckRun.Suite"/> or <see cref="RoomCheckRun.Replay"/>, with its id, name and the run's id.</param>
/// <param name="Why">The check's result in a sentence, or the person's note.</param>
public sealed record KnownGoodMark(string VersionId, DateTimeOffset Time, string How, string Who, string? Why = null,
    string? CheckKind = null, string? CheckId = null, string? CheckName = null, string? RunId = null)
{
    public const string ByCheck = "check", ByHand = "hand";
}

/// <summary>One time a slot went back to its known-good version, with what is needed to undo it. Written before anything is replaced.</summary>
public sealed record KnownGoodFallback
{
    public const string Started = "started", Done = "done", Failed = "failed";

    public string Id { get; init; } = "";
    public DateTimeOffset Time { get; init; }
    public int Crashes { get; init; }
    /// <summary>The last crash.</summary>
    public string Reason { get; init; } = "";
    /// <summary>The version that crashed. It is kept until another program is loaded.</summary>
    public string FromVersion { get; init; } = "";
    public string FromName { get; init; } = "";
    /// <summary>The snapshot of the slot from just before (program, NVRAM and User files), or null.</summary>
    public string? Snapshot { get; init; }
    public string ToVersion { get; init; } = "";
    public string ToHash { get; init; } = "";
    public string ToName { get; init; } = "";
    /// <summary>When the known-good version was first loaded into the slot.</summary>
    public DateTimeOffset ToDate { get; init; }
    /// <summary><c>started</c> (OpenVP stopped before it was finished), <c>done</c> or <c>failed</c>.</summary>
    public string Result { get; init; } = Started;
    public string? Error { get; init; }
    /// <summary>When the known-good version crashed as well; the slot then stays stopped.</summary>
    public DateTimeOffset? CrashedToo { get; init; }
    public DateTimeOffset? AckTime { get; init; }
    public string? AckBy { get; init; }
    /// <summary>When another program was loaded into the slot.</summary>
    public DateTimeOffset? Replaced { get; init; }

    /// <summary>Nobody has acknowledged it or loaded another program yet: the alert is up, and another crash leaves the slot stopped.</summary>
    [JsonIgnore] public bool Open => AckTime == null && Replaced == null;
}

/// <summary>A slot's <c>data/versions/slotNN/knowngood.json</c>.</summary>
public sealed record KnownGoodState
{
    public KnownGoodMark? Mark { get; init; }
    /// <summary>The last fall back.</summary>
    public KnownGoodFallback? Fallback { get; init; }

    /// <summary>The versions the clean-up must leave alone.</summary>
    [JsonIgnore]
    public IEnumerable<string> Protected
    {
        get
        {
            if (Mark != null) yield return Mark.VersionId;
            if (Fallback is { Replaced: null } f) { yield return f.FromVersion; yield return f.ToVersion; }
        }
    }
}

/// <summary>What the console shows for a slot.</summary>
/// <param name="Enabled">The slot's crash policy is limited and may fall back.</param>
/// <param name="Version">The marked version, or null if there is none or it is gone.</param>
/// <param name="LoadedVersion">The version that is loaded, or null if that can't be proven; <paramref name="LoadedUnknown"/> then says why.</param>
/// <param name="Ready">It would fall back if the restarts were used up now. <paramref name="Text"/> says to what, or why not.</param>
public sealed record KnownGoodStatus(int Slot, bool Enabled, KnownGoodMark? Mark, ProgramVersion? Version, string? LoadedVersion, string? LoadedUnknown, bool Ready, string Text, KnownGoodFallback? Fallback);

/// <summary>
/// A request to load the known-good version, given to <see cref="KnownGoodService.Loader"/>. The loader holds the slot (<see cref="Processor.WithSlotLocked{T}"/>), saves a
/// snapshot, calls <see cref="Begin"/>, and only if that returns true replaces the program with <see cref="Files"/> and starts it.
/// </summary>
public sealed class KnownGoodLoad
{
    private readonly Func<KnownGoodLoad, string?, bool> _begin;
    internal bool Begun, RightFiles, Ran, Changed;

    internal KnownGoodLoad(int slot, ProgramVersion version, ProgramVersion crashed, IReadOnlyList<(string Name, byte[] Data)> files, Func<KnownGoodLoad, string?, bool> begin)
    {
        Slot = slot; Version = version; Crashed = crashed; Files = files; _begin = begin;
    }

    public int Slot { get; }
    public ProgramVersion Version { get; }
    /// <summary>The version that crashed.</summary>
    public ProgramVersion Crashed { get; }
    /// <summary>The program's files, the program first.</summary>
    public IReadOnlyList<(string Name, byte[] Data)> Files { get; }
    /// <summary>Why <see cref="Begin"/> returned false.</summary>
    public string? Refused { get; internal set; }

    /// <summary>Checks once more that the slot may be changed and writes down what was running. False: leave the slot alone.</summary>
    /// <param name="snapshotId">The snapshot just taken, or null if there was nothing to save.</param>
    public bool Begin(string? snapshotId) => _begin(this, snapshotId);
}
