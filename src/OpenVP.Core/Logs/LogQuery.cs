using System.Globalization;

namespace OpenVP.Core.Logs;

/// <summary>One stored log line. <see cref="Seq"/> goes up by one per line and carries on after a restart; it never repeats.</summary>
public sealed record StoredLogEntry(long Seq, DateTimeOffset Time, int Slot, string Level, string Message, string? Detail = null, bool FromProgram = false);

/// <summary>Which log lines to find.</summary>
public sealed record LogQuery
{
    public const int MaxLimit = 1000;

    /// <summary>Text the message or its detail contains, ignoring case; or a regular expression when <see cref="IsRegex"/> is set.</summary>
    public string? Text { get; init; }
    public bool IsRegex { get; init; }
    public bool MatchCase { get; init; }
    /// <summary>This level or worse: Info, Notice, Warning or Error.</summary>
    public string? MinLevel { get; init; }
    /// <summary>Only these slots. Null is every slot; an empty list matches nothing. Slot 0 is OpenVP itself.</summary>
    public IReadOnlyCollection<int>? Slots { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    /// <summary>Only lines the program wrote itself, not what OpenVP says about it.</summary>
    public bool FromProgramOnly { get; init; }
    /// <summary>Oldest first instead of newest first.</summary>
    public bool OldestFirst { get; init; }
    /// <summary>At most this many lines, 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = 100;
    /// <summary>At most about this much text in one page, in characters; there is always at least one line.</summary>
    public int MaxChars { get; init; } = 500_000;
    /// <summary><see cref="LogPage.NextCursor"/> of the page before.</summary>
    public string? Cursor { get; init; }
    /// <summary>Stop after this long and give what was found so far (see <see cref="LogPage.Partial"/>).</summary>
    public TimeSpan TimeBudget { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A time to search from or to: an ISO 8601 time, or how long ago (<c>30s</c>, <c>15m</c>, <c>2h</c>, <c>3d</c>). Null for empty text;
    /// an <see cref="ArgumentException"/> for anything else.
    /// </summary>
    public static DateTimeOffset? ParseTime(string? text, DateTimeOffset now)
    {
        var ago = (text ?? "").Trim().TrimStart('-').Trim();
        try
        {
            if (ago.EndsWith('d') && double.TryParse(ago[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var days) && days >= 0) return now - TimeSpan.FromDays(days);
            return PortTraffic.ParseSince(text, now);
        }
        catch (Exception e) when (e is OverflowException or ArgumentException)
        { throw new ArgumentException($"\"{text}\" isn't a time: give an ISO time like 2026-01-02T10:00:00Z, or how long ago, like 15m, 2h or 3d."); }
    }
}

/// <summary>One page of log lines.</summary>
/// <param name="NextCursor">Give this as <see cref="LogQuery.Cursor"/> for the next page. Oldest first it is there even at the end, to ask later for what was written since.</param>
/// <param name="More">There are more lines that match, or (when <paramref name="Partial"/>) there may be.</param>
/// <param name="Partial">The search stopped at its time limit. <paramref name="NextCursor"/> carries on where it stopped.</param>
/// <param name="Unreadable">Damaged lines that were skipped.</param>
public sealed record LogPage(IReadOnlyList<StoredLogEntry> Entries, string? NextCursor, bool More, bool Partial, int Unreadable);

/// <summary>Log lines that say the same thing apart from their numbers.</summary>
/// <param name="Pattern">The message with every number, address and hex id written as #.</param>
/// <param name="Example">The newest message as it was written.</param>
public sealed record LogGroup(int Slot, string Level, string Pattern, long Count, DateTimeOffset First, DateTimeOffset Last, string Example, bool FromProgram);

/// <summary>What the log is full of, the most frequent first.</summary>
/// <param name="Lines">How many lines matched.</param>
/// <param name="Groups">The most frequent groups.</param>
/// <param name="OtherLines">Lines in none of <paramref name="Groups"/>.</param>
/// <param name="Oldest">The oldest matching line that was counted.</param>
/// <param name="Partial">Counting stopped at its time limit, so only the newest lines, back to <paramref name="Oldest"/>, are in it.</param>
public sealed record LogSummary(long Lines, IReadOnlyList<LogGroup> Groups, long OtherLines, DateTimeOffset? Oldest, DateTimeOffset? Newest, bool Partial, int Unreadable);
