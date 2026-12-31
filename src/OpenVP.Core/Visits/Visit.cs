using OpenVP.Core.Desk;
using OpenVP.Core.Playbooks;

namespace OpenVP.Core.Visits;

/// <summary>One thing to do on a visit.</summary>
public sealed record VisitStep
{
    /// <summary>Besides the kinds of <see cref="DeskItem"/>: a care task, the room check at the end, and something the technician added.</summary>
    public const string Care = "care", Check = "check", Own = "own";
    public const string Open = "open", Done = "done", Skipped = "skipped";

    public string Id { get; init; } = "";
    public int Slot { get; init; }
    public string Kind { get; init; } = Own;
    public string Title { get; init; } = "";
    public IReadOnlyList<string> Details { get; init; } = [];
    /// <summary>The id on the service desk, or of the care task.</summary>
    public string? Item { get; init; }
    public string? Ref { get; init; }
    public DateTimeOffset? Since { get; init; }
    public PlaybookSituation? Facts { get; init; }
    public string? PlaybookId { get; init; }
    public string? PlaybookTitle { get; init; }
    public string State { get; init; } = Open;
    public DateTimeOffset? At { get; init; }
    public string? By { get; init; }
    /// <summary>What was done, or why it was skipped, in words.</summary>
    public string? Said { get; init; }
    /// <summary>What OpenVP saw when the visit ended. Null: it couldn't tell.</summary>
    public bool? Confirmed { get; init; }
    public string? Proof { get; init; }
    /// <summary>The playbook session that works on it, and how it ended.</summary>
    public string? Session { get; init; }
    public string? SessionResult { get; init; }
    public string? SessionSummary { get; init; }
}

public sealed record VisitPhoto(string Id, string? Step);

/// <summary>A technician's visit to one or more rooms of this OpenVP.</summary>
public sealed record Visit
{
    public string Id { get; init; } = "";
    public IReadOnlyList<int> Slots { get; init; } = [];
    /// <summary>The rooms' names when it began.</summary>
    public IReadOnlyDictionary<int, string> Rooms { get; init; } = new Dictionary<int, string>();
    public string Place { get; init; } = "";
    /// <summary>As typed, not checked.</summary>
    public string Technician { get; init; } = "";
    public string Client { get; init; } = "";
    public string Notes { get; init; } = "";
    public string StartedBy { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset? Finished { get; init; }
    public IReadOnlyList<VisitStep> Steps { get; init; } = [];
    public IReadOnlyList<VisitPhoto> Photos { get; init; } = [];
    /// <summary>The last changes a page sent, by the id it gave them: one that is sent again after a lost connection is done once.</summary>
    public IReadOnlyList<string> Ops { get; init; } = [];
}

/// <summary>What to change; null leaves it as it is.</summary>
public sealed record VisitChange(string? Technician = null, string? Client = null, string? Place = null, string? Notes = null);
