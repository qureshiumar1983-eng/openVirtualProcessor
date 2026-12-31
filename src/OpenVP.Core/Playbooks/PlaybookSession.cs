using OpenVP.Core.Security;

namespace OpenVP.Core.Playbooks;

/// <summary>Who is working through a playbook. The first three are the audiences; <see cref="Automatic"/> is OpenVP itself, with nobody to read, answer or agree.</summary>
public enum PlaybookCaller { User, Technician, Programmer, Automatic }

/// <summary>Someone (or OpenVP itself) taking a step.</summary>
/// <param name="Name">What the history shows: "Sam", "the person in the room", "auto".</param>
/// <param name="Who">The signed-in caller, whose permissions and slots are then checked too. Null for the person in the room and for automatic: a slot lock always stops those.</param>
public sealed record PlaybookActor(PlaybookCaller Caller, string Name, Principal? Who = null)
{
    /// <summary>Only reads along and answers: an action is passed over as if this room couldn't do it, whoever it is approved for.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>For automatic: goes through the checks for real, but only says what it would do.</summary>
    public bool DryRun { get; init; }
    /// <summary>An assistant takes the step for someone. It never switches a device's power: a person confirms that in the console.</summary>
    public bool Assistant { get; init; }

    public static PlaybookActor InTheRoom { get; } = new(PlaybookCaller.User, "the person in the room");
    public static PlaybookActor Automatic { get; } = new(PlaybookCaller.Automatic, Actors.Auto);

    /// <summary>The audience a signed-in caller belongs to: a programmer if they may debug, a technician if they may restart programs, else a user.</summary>
    public static PlaybookActor For(Principal who) =>
        new(who.Has(Perm.Debug) ? PlaybookCaller.Programmer : who.Has(Perm.Operate) ? PlaybookCaller.Technician : PlaybookCaller.User, who.Display, who);

    internal bool IsAudience(PlaybookAudience a) => Caller != PlaybookCaller.Automatic && (int)Caller >= (int)a;

    internal bool IsApproved(PlaybookApproval a) => Caller switch
    {
        PlaybookCaller.Automatic => a.HasFlag(PlaybookApproval.Automatic),
        PlaybookCaller.User => a.HasFlag(PlaybookApproval.User),
        _ => (a & (PlaybookApproval.User | PlaybookApproval.Technician)) != 0
    };
}

/// <summary>Why a call on a session was refused, for the status code.</summary>
public enum PlaybookRefusal { NotFound, Stale, Forbidden, Busy, Invalid }

public sealed class PlaybookSessionException(PlaybookRefusal reason, string message) : Exception(message)
{
    public PlaybookRefusal Reason { get; } = reason;
}

/// <summary>What a session waits for: <c>Read</c> (an instruction: continue), <c>Answer</c>, <c>Agree</c> (an action: continue or decline), <c>Check</c> and <c>Act</c> (OpenVP is busy), or nothing any more.</summary>
public enum PlaybookPhase { Read, Answer, Agree, Check, Act, Over }

/// <summary>One line of a session's history.</summary>
/// <param name="Outcome"><c>done</c>, <c>answered</c>, <c>passed</c>, <c>failed</c>, <c>unavailable</c> (this room has no such thing), <c>refused</c> (not approved, no permission, or the slot is locked), <c>declined</c>, <c>skipped</c> (for someone else), <c>timed-out</c> or <c>dry-run</c> (it would have been done).</param>
public sealed record PlaybookHistoryEntry(DateTimeOffset Time, string StepId, string Kind, string Text, string Outcome, string? Detail, string By);

/// <summary>The step a session is at, as a screen needs it.</summary>
/// <param name="Risk">For an action: low, medium or high.</param>
/// <param name="SecondsLeft">For a check, or a question with a time limit.</param>
/// <param name="Do">For an action: press, set, show, restart, reconnect or power-cycle.</param>
/// <param name="TestPicture">The step is about the test picture page: give its address, <c>/testpicture.html?slot=N</c>.</param>
public sealed record PlaybookStepView(string Id, string Kind, string Text, string? Photo, IReadOnlyList<PlaybookAnswerView> Answers, string? Risk, int? SecondsLeft, string? Do = null, bool TestPicture = false);

public sealed record PlaybookAnswerView(string Id, string Text);

/// <summary>A session at one moment.</summary>
/// <param name="Seq">Goes up with every step. Send it back with an answer, so a double click or an old page can't answer the next question.</param>
/// <param name="Message">When it is over: what the last step says, or why it stopped.</param>
/// <param name="Summary">When it is over: what was tried, ready to send to whoever takes over.</param>
public sealed record PlaybookSessionView(string Id, string PlaybookId, string Title, int PlaybookVersion, PlaybookSituation Situation, PlaybookCaller Caller, string StartedBy,
    DateTimeOffset Started, DateTimeOffset? Ended, PlaybookPhase Phase, int Seq, PlaybookStepView? Step, PlaybookResult? Result, string? Message, string? Summary, IReadOnlyList<PlaybookHistoryEntry> History)
{
    /// <summary>Nothing was done; it only said what it would do.</summary>
    public bool DryRun { get; init; }
    /// <summary>It is over because it came to one of the playbook's own ends, not because it was stopped, left alone or needed somebody else.</summary>
    public bool ReachedEnd { get; init; }
    /// <summary>The last action that was done: press, set, show, restart, reconnect or power-cycle.</summary>
    public string? LastDone { get; init; }
}

/// <summary>Watches over actions nobody is present for (self-healing). Asked with the session locked: it must not call the engine.</summary>
public interface IAutomaticGuard
{
    /// <summary>What stops this action now, in a sentence, or null.</summary>
    string? WhyNot(PlaybookSituation where, ActStep act);
    /// <summary>The action is about to be done: counts it. Says why not when it can't be done after all.</summary>
    string? Begin(PlaybookSituation where, ActStep act);
}

public sealed record PlaybookEngineOptions
{
    public int MaxActivePerSlot { get; init; } = 5;
    public int MaxActive { get; init; } = 50;
    /// <summary>Finished sessions kept to look at; the oldest go first.</summary>
    public int MaxFinished { get; init; } = 100;
    /// <summary>A session nobody touches for this long ends as not fixed.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>However busy it is, a session ends after this long.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromHours(4);
    /// <summary>When a slot has no room for another session, one left alone for this long makes way.</summary>
    public TimeSpan MakeWayAfter { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>How long an action may take before it counts as failed.</summary>
    public TimeSpan ActTimeout { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>Steps taken in one session, loops included. After that it escalates.</summary>
    public int MaxStepsTaken { get; init; } = 100;
    /// <summary>How often one session may do the same action.</summary>
    public int MaxRunsPerAct { get; init; } = 3;
    /// <summary>How often checks that are waiting look again.</summary>
    public TimeSpan TickEvery { get; init; } = TimeSpan.FromMilliseconds(500);
}
