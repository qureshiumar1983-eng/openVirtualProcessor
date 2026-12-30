namespace OpenVP.Core.Presses;

/// <summary>How OpenVP knows that one step led to the next.</summary>
public static class PressLinks
{
    /// <summary>The program's runtime recorded the cause itself.</summary>
    public const string Recorded = "recorded";
    /// <summary>The program's wiring says so, or the very same text went on.</summary>
    public const string Matched = "matched";
    /// <summary>It came shortly after, and that is all that is known.</summary>
    public const string Likely = "likely";
}

/// <summary>What a step of a <see cref="PressTrace"/> is.</summary>
public static class PressSteps
{
    public const string Press = "press", Release = "release", Logic = "logic", Sent = "sent", Reply = "reply", Panel = "panel", Link = "link", Log = "log", Error = "error", State = "state";
}

/// <summary>A column of the diagram: a panel, the program, a device's port, or another program.</summary>
/// <param name="Kind"><c>panel</c>, <c>program</c>, <c>device</c> or <c>link</c>.</param>
public sealed record PressLane(string Id, string Name, string Kind);

/// <summary>One thing that happened because of the press, or probably because of it.</summary>
/// <param name="T">Milliseconds after the press.</param>
/// <param name="From">The lane it started in; the same as <paramref name="To"/> for something inside the program.</param>
/// <param name="Text">What happened in plain words, without the text that was carried.</param>
/// <param name="Data">The text that was sent, received, shown or logged. It can hold a password.</param>
/// <param name="Signal">The signal that changed and its value, for the details.</param>
/// <param name="Parent">The step that caused it; null for the press itself.</param>
/// <param name="How">One of <see cref="PressLinks"/>: how its link to the parent is known.</param>
/// <param name="Certain">False when this link, or any before it, is only likely.</param>
/// <param name="Why">How the link is known, in a sentence.</param>
public sealed record PressStep(int Index, double T, string Kind, string From, string To, string Text, string? Data, string? Signal, string? Symbol, int? Parent, string How, bool Certain, string Why);

/// <summary>One arrow of the diagram: a step, or several changes in a row inside the program.</summary>
public sealed record PressRow(double T, string Kind, string From, string To, string Text, string? Data, bool Certain, string Why, IReadOnlyList<int> Steps);

/// <summary>A press that can be followed.</summary>
/// <param name="Id">The same press always has the same ID: a recorded one's own, or the capture's ID, a dot and the press's place in it.</param>
public sealed record PressInfo(string Id, int Slot, DateTimeOffset Time, string Text, string Panel, bool Reacted, string Summary);

/// <summary>One press of a panel followed through everything it did.</summary>
public sealed record PressTrace(PressInfo Press, string? CaptureId, double FollowedMs, IReadOnlyList<string> Notes, IReadOnlyList<PressLane> Lanes,
    IReadOnlyList<PressRow> Rows, IReadOnlyList<PressStep> Steps);
