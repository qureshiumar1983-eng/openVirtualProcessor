using OpenVP.Core.Playbooks;

namespace OpenVP.Core.Troubleshooting;

/// <summary>What someone says is wrong.</summary>
/// <param name="Symptom">One of <see cref="PlaybookSymptoms.All"/>.</param>
/// <param name="Device">The device it is about: its id or name in the room model, or an IP ID. Null when nobody said.</param>
/// <param name="Want">What should be shown or heard: one of the choices of an earlier <see cref="DiagnosisQuestion"/>.</param>
public sealed record TroubleRequest(int Slot, string Symptom, string? Device = null, string? Want = null);

/// <summary>How sure a rule is. <c>Certain</c>: it stops everything in the room. <c>Likely</c>: it explains the symptom. <c>Possible</c>: it is wrong, but may have nothing to do with it.</summary>
public enum Certainty { Certain, Likely, Possible }

/// <summary>Something that is wrong now and can explain the symptom. All text is for the person in the room: no signal names or addresses.</summary>
/// <param name="Id">Which thing it is, the same every time: <c>display-1/off</c>.</param>
/// <param name="Text">"The display is on HDMI 2, but you want HDMI 1."</param>
/// <param name="Evidence">What says so.</param>
/// <param name="Advice">What a person can do about it.</param>
public sealed record LikelyCause(string Id, Certainty Certainty, string Text, IReadOnlyList<string> Evidence, string Advice);

/// <summary>What OpenVP can do about the first cause, after a person agrees.</summary>
/// <param name="Id">Stands for exactly this signal change in the room as it is now. Send it back to agree; it stops working when the room or its model changes.</param>
/// <param name="Risk">low, or medium when it interrupts something or lets others hear the room.</param>
/// <param name="WhyNot">Why this caller can't have it done (no permission, or the slot is locked), or null.</param>
public sealed record OfferedFix(string Id, string Question, string Text, string Risk, string? WhyNot)
{
    /// <summary>For using another device or source instead of the broken one (docs/route-around.md): each thing that is switched. Else null.</summary>
    public IReadOnlyList<string>? Steps { get; init; }
    /// <summary>What to know before agreeing, or null.</summary>
    public string? Note { get; init; }
}

public sealed record DiagnosisChoice(string Id, string Text);

/// <summary>Something only the person knows. Ask again with the chosen id as <paramref name="Id"/> (<c>device</c> or <c>want</c>).</summary>
public sealed record DiagnosisQuestion(string Id, string Text, IReadOnlyList<DiagnosisChoice> Choices);

/// <param name="Known">False when nothing was found that explains it. That isn't "all is well": see <paramref name="Unknown"/>.</param>
/// <param name="Causes">Most likely first.</param>
/// <param name="Fix">For the first cause only, or null.</param>
/// <param name="Checked">What was looked at and is fine.</param>
/// <param name="Unknown">What couldn't be told.</param>
/// <param name="Playbooks">Step-by-step help, the best first.</param>
public sealed record Diagnosis(int Slot, string Symptom, string SymptomText, DateTimeOffset Time, bool Known, string Text, IReadOnlyList<LikelyCause> Causes, OfferedFix? Fix,
    DiagnosisQuestion? Question, IReadOnlyList<string> Checked, IReadOnlyList<string> Unknown, IReadOnlyList<string> Notes, IReadOnlyList<PlaybookMatch> Playbooks);

/// <summary><c>Worked</c>: the room says it changed. <c>NotSeen</c>: it was done, but the room doesn't say so (yet). <c>Failed</c>: it couldn't be done.</summary>
public enum FixOutcome { Worked, NotSeen, Failed }

/// <param name="After">The room looked at again.</param>
public sealed record FixResult(FixOutcome Outcome, string Text, Diagnosis After);
