using System.Security.Cryptography;
using System.Text;

namespace OpenVP.Core.Commissioning;

/// <summary>Which program something was proven with.</summary>
/// <param name="Sha256">Of the program's file.</param>
/// <param name="Version">The version OpenVP keeps (all of the program's files), or null when it can't be proven which one is loaded.</param>
public sealed record CommissionedProgram(string Name, string? File, string Sha256, string? Version = null)
{
    /// <summary>The same file, and not known to be two versions (a program can come with other files that changed).</summary>
    public bool Same(CommissionedProgram? o) => o != null && o.Sha256 == Sha256 && (o.Version == null || Version == null || o.Version == Version);
}

/// <summary>The names of the automatic items.</summary>
public static class CommissioningItems
{
    public const string Check = "check", Buttons = "buttons", Wiring = "wiring", Devices = "devices", Restart = "restart", Nights = "nights", Backups = "backups", Alerts = "alerts", KnownGood = "known-good";
}

/// <summary>How an item is.</summary>
public static class CommissioningState
{
    /// <summary>OpenVP saw it itself.</summary>
    public const string Proven = "proven";
    /// <summary>There is nothing to prove, such as the buttons of a room without a panel.</summary>
    public const string NotNeeded = "notNeeded";
    /// <summary>A person said so, with a name and a note.</summary>
    public const string Confirmed = "confirmed";
    /// <summary>It isn't done, and a person said why that is acceptable.</summary>
    public const string Waived = "waived";
    /// <summary>Not done yet.</summary>
    public const string Open = "open";
    /// <summary>OpenVP can't tell; a person has to look.</summary>
    public const string Person = "person";

    public static bool Done(string state) => state is not (Open or Person);
}

/// <summary>What a person decided about an item: it was looked at, or it needn't be done.</summary>
/// <param name="Kind"><see cref="CommissioningState.Confirmed"/> or <see cref="CommissioningState.Waived"/>.</param>
/// <param name="Name">The name the person gave.</param>
/// <param name="By">Who was signed in.</param>
/// <param name="Covers">Fingerprints of what was missing then. Anything else that turns up later isn't covered.</param>
public sealed record CommissioningDecision(string Item, string Kind, string Name, string Note, string By, DateTimeOffset Time, CommissionedProgram Program, IReadOnlyList<string> Covers)
{
    public static string Print(string missing) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(missing)))[..12].ToLowerInvariant();
}

/// <summary>A decision as it is shown.</summary>
/// <param name="Lapsed">Why it doesn't count any more, or null.</param>
public sealed record CommissioningDecisionView(string Kind, string Name, string Note, string By, DateTimeOffset Time, string? Lapsed);

/// <summary>One line of the checklist.</summary>
/// <param name="Manual">A person added it; only a person can say it is done.</param>
/// <param name="Text">How it is now, in a sentence.</param>
/// <param name="Missing">What is missing (at most <see cref="CommissioningService.MaxListed"/>; <paramref name="MissingCount"/> counts all).</param>
/// <param name="Evidence">What proves it, one by one.</param>
/// <param name="Page">The console page where it can be done, or null.</param>
public sealed record CommissioningItem(string Id, string Title, bool Manual, string State, string Text, IReadOnlyList<string> Missing, int MissingCount, IReadOnlyList<string> Evidence, string? Page,
    CommissioningDecisionView? Decision = null)
{
    public bool Done => CommissioningState.Done(State);
}

/// <summary>A manual item of a room.</summary>
public sealed record CommissioningManualItem(string Id, string Title);

/// <summary>A room that was signed off, with the checklist as it was then.</summary>
public sealed record CommissioningSignOff(string Id, DateTimeOffset Time, string Name, string? Note, string By, string Room, CommissionedProgram Program, IReadOnlyList<CommissioningItem> Items);

/// <summary>A sign-off in a list.</summary>
/// <param name="Current">It was for the program that is loaded now.</param>
public sealed record CommissioningSignOffInfo(string Id, DateTimeOffset Time, string Name, string? Note, string By, string Program, string? Version, int Waived, bool Current);

/// <summary>The commissioning of one room now.</summary>
/// <param name="Status">One of the names below.</param>
/// <param name="Text">The same in a sentence.</param>
/// <param name="Recording">Presses, device drops and restart drills are being noted.</param>
/// <param name="Problem">Why the saved state couldn't be read or written, or null.</param>
public sealed record CommissioningView(int Slot, string Room, string Status, string Text, bool Recording, DateTimeOffset? Started, string? StartedBy, CommissionedProgram? Program, int Nights,
    int Open, int Waived, IReadOnlyList<CommissioningItem> Items, IReadOnlyList<CommissioningManualItem> Manual, IReadOnlyList<CommissioningSignOffInfo> SignOffs, string? Problem)
{
    public const string NotStarted = "notStarted", InProgress = "open", Ready = "ready", Signed = "signed", Stale = "stale", NoProgram = "noProgram";
}

// ---------------------------------------------------------------------- the file

internal sealed class DeviceProof
{
    public string Name { get; set; } = "";
    /// <summary>What was watched: a watch that now looks at something else has proven nothing.</summary>
    public string Target { get; set; } = "";
    public DateTimeOffset Dropped { get; set; }
    public DateTimeOffset Back { get; set; }
}

internal sealed class DrillProof
{
    public DateTimeOffset Time { get; set; }
    public string By { get; set; } = "";
    public bool Ok { get; set; }
    public string Text { get; set; } = "";
    public List<string> Notes { get; set; } = new();
}

/// <summary>What was seen with one version of the program.</summary>
internal sealed class ProgramProof
{
    public CommissionedProgram Program { get; set; } = null!;
    public DateTimeOffset Since { get; set; }
    /// <summary>The panel's IP ID and join ("03:d10"), and when it was first pressed.</summary>
    public Dictionary<string, DateTimeOffset> Pressed { get; set; } = new();
    /// <summary>By the watch's id.</summary>
    public Dictionary<string, DeviceProof> Devices { get; set; } = new();
    public DrillProof? Drill { get; set; }
}

internal sealed class CommissioningFile
{
    public bool Recording { get; set; }
    public DateTimeOffset? Started { get; set; }
    public string? StartedBy { get; set; }
    public int Nights { get; set; } = CommissioningService.DefaultNights;
    /// <summary>Null: the ones every room starts with.</summary>
    public List<CommissioningManualItem>? Manual { get; set; }
    /// <summary>The last versions of the program, the current one last.</summary>
    public List<ProgramProof> Proofs { get; set; } = new();
    public Dictionary<string, CommissioningDecision> Decisions { get; set; } = new();
    public List<CommissioningSignOff> SignOffs { get; set; } = new();
}
