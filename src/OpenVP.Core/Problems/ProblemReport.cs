using System.Text.Json.Serialization;
using OpenVP.Core.Playbooks;

namespace OpenVP.Core.Problems;

/// <summary>Something OpenVP already knew was wrong when a problem was reported, in plain words.</summary>
/// <param name="Device">Which device, or null for the room's program.</param>
/// <param name="Action">What to do about it, if an error table says so.</param>
public sealed record ProblemFault(string? Device, string Text, string? Action = null, DateTimeOffset? Since = null);

/// <summary>A note somebody added later, or why it was closed or opened again.</summary>
public sealed record ProblemNote(DateTimeOffset Time, string By, string Text);

/// <summary>One reported problem, with what OpenVP knew at that moment. See docs/problem-reports.md.</summary>
public sealed record ProblemReport
{
    public const string Open = "open", Closed = "closed";
    /// <summary>Where a report came from. Other parts of OpenVP that make reports use a word of their own.</summary>
    public const string FromPage = "page", FromPanel = "panel", FromHelpPage = "help-page", FromRating = "rating";

    public string Id { get; init; } = "";
    public int Slot { get; init; }
    /// <summary>The room's name when it was reported.</summary>
    public string Room { get; init; } = "";
    public DateTimeOffset Time { get; init; }
    /// <summary>What went wrong, chosen from the list (<see cref="PlaybookSymptoms"/>), or null when nobody said.</summary>
    public string? What { get; init; }
    /// <summary>What went wrong in the person's own words, or null.</summary>
    public string? Text { get; init; }
    public string By { get; init; } = "";
    public string Source { get; init; } = FromPage;
    public string? Program { get; init; }
    /// <summary>What the room was doing, one sentence per line.</summary>
    public string State { get; init; } = "";
    public IReadOnlyList<ProblemFault> Faults { get; init; } = [];
    /// <summary>The flight recorder capture with the minutes before it. It can be read once <see cref="CaptureReadyAt"/> has passed.</summary>
    public string? CaptureId { get; init; }
    public DateTimeOffset? CaptureReadyAt { get; init; }
    /// <summary>Why there is no capture, or null when there is one.</summary>
    public string? CaptureProblem { get; init; }
    public string Status { get; init; } = Open;
    public DateTimeOffset? ClosedAt { get; init; }
    public string? ClosedBy { get; init; }
    public IReadOnlyList<ProblemNote> Notes { get; init; } = [];
    /// <summary>The known issue it belongs to (<see cref="KnownIssues.KnownIssueService"/>), or null.</summary>
    public string? Issue { get; init; }

    [JsonIgnore] public bool IsOpen => Status != Closed;
    /// <summary>What went wrong in a sentence: the choice, else the person's own words, else that nobody said.</summary>
    [JsonIgnore] public string Summary => PlaybookSymptoms.All.FirstOrDefault(s => s.Id == What).Label ?? Text ?? "Nobody said what was wrong";
}

/// <summary>What somebody reports. Everything but the slot may be left out.</summary>
public sealed record ProblemRequest(int Slot, string? What = null, string? Text = null, string? By = null, string Source = ProblemReport.FromPage);

/// <param name="Report">The saved report, or null when it was refused.</param>
/// <param name="Message">What to tell the person.</param>
/// <param name="RetryAt">When refused: from when another report is accepted.</param>
public sealed record ProblemResult(ProblemReport? Report, string Message, DateTimeOffset? RetryAt = null);

/// <summary>A button of a panel that reports a problem, saved with the slot's devices: a digital join on one IP ID.</summary>
public sealed record ProblemButton(string IpId, uint Join);
