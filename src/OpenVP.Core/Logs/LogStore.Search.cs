using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Logs;

public sealed partial class LogStore
{
    private const int MaxGroups = 5000, MaxPattern = 300;

    /// <summary>What the log held at one moment: the files up to the length that was written, and the lines still on their way.</summary>
    private sealed record Snapshot(List<LogFile> Files, List<StoredLogEntry> Waiting, long Last)
    {
        /// <summary>Lines from this number on are in <see cref="Waiting"/>, even if the writer has put them in a file since.</summary>
        public long FirstWaiting => Waiting.Count > 0 ? Waiting[0].Seq : Last + 1;
    }

    private sealed class Progress { public int Unreadable; }

    private Snapshot Take()
    {
        lock (_gate)
        {
            var waiting = new List<StoredLogEntry>(_writing.Count + _queue.Count);
            waiting.AddRange(_writing); waiting.AddRange(_queue);
            return new(_files.ToList(), waiting, _nextSeq - 1);
        }
    }

    /// <summary>
    /// One page of the lines that match. Files are read line by line, never whole. Throws <see cref="ArgumentException"/> with a plain message
    /// for a bad pattern, level, limit or cursor, and for a regular expression that takes too long.
    /// </summary>
    public LogPage Search(LogQuery query, CancellationToken cancel = default)
    {
        if (query.Limit is < 1 or > LogQuery.MaxLimit) throw new ArgumentException($"The limit must be 1 to {LogQuery.MaxLimit} lines.");
        var match = Matcher(query);
        var after = ReadCursor(query);
        var snap = Take();
        var progress = new Progress();
        var clock = Stopwatch.StartNew();
        var found = new List<StoredLogEntry>(Math.Min(query.Limit, 128));
        long chars = 0;
        long? at = after;
        bool more = false, partial = false;
        foreach (var e in Lines(snap, query, after, progress))
        {
            cancel.ThrowIfCancellationRequested();
            if (match(e))
            {
                chars += e.Message.Length + (e.Detail?.Length ?? 0);
                // One more than fits tells whether there is another page.
                if (found.Count >= query.Limit || (found.Count > 0 && chars > query.MaxChars)) { more = true; break; }
                found.Add(e);
            }
            at = e.Seq;
            if (clock.Elapsed >= query.TimeBudget) { more = partial = true; break; }
        }
        // Oldest first there is always a place to carry on from: the lines written after this search.
        if (query.OldestFirst && !more) at = Math.Max(snap.Last, after ?? 0);
        return new(found, more || query.OldestFirst ? WriteCursor(query.OldestFirst, at ?? 0) : null, more, partial, progress.Unreadable);
    }

    /// <summary>
    /// Groups the lines that match by slot, level and message with the numbers taken out, the most frequent first: what the log is full of.
    /// Reads from the newest back, so when time runs out it is about the most recent lines. <see cref="LogQuery.Limit"/> is the number of groups;
    /// order and cursor don't apply.
    /// </summary>
    public LogSummary Summarize(LogQuery query, CancellationToken cancel = default)
    {
        if (query.Limit is < 1 or > LogQuery.MaxLimit) throw new ArgumentException($"The limit must be 1 to {LogQuery.MaxLimit} groups.");
        var match = Matcher(query);
        var progress = new Progress();
        var clock = Stopwatch.StartNew();
        var groups = new Dictionary<(int Slot, string Level, bool Program, string Pattern), LogGroup>();
        long lines = 0;
        DateTimeOffset? oldest = null, newest = null;
        bool partial = false, full = false;
        foreach (var e in Lines(Take(), query with { OldestFirst = false }, null, progress))
        {
            cancel.ThrowIfCancellationRequested();
            if (match(e))
            {
                lines++;
                if (oldest == null || e.Time < oldest) oldest = e.Time;
                if (newest == null || e.Time > newest) newest = e.Time;
                var key = (e.Slot, e.Level, e.FromProgram, Normalize(e.Message));
                if (groups.TryGetValue(key, out var g))
                    groups[key] = g with { Count = g.Count + 1, First = e.Time < g.First ? e.Time : g.First, Last = e.Time > g.Last ? e.Time : g.Last };
                else
                {
                    if (groups.Count >= MaxGroups && !full)
                    {
                        // Make room by forgetting what was seen once; what is noisy comes back. When that frees little, keep what there is.
                        foreach (var once in groups.Where(x => x.Value.Count == 1).Select(x => x.Key).ToList()) groups.Remove(once);
                        full = groups.Count > MaxGroups * 9 / 10;
                    }
                    if (groups.Count < MaxGroups)
                        groups[key] = new LogGroup(e.Slot, e.Level, key.Item4, 1, e.Time, e.Time, LogLines.Cut(e.Message, MaxPattern)!, e.FromProgram);
                }
            }
            if (clock.Elapsed >= query.TimeBudget) { partial = true; break; }
        }
        var top = groups.Values.OrderByDescending(g => g.Count).ThenByDescending(g => g.Last).Take(query.Limit).ToList();
        return new(lines, top, lines - top.Sum(g => g.Count), oldest, newest, partial, progress.Unreadable);
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Every readable line past <paramref name="after"/> in the order asked for. Files that can't hold a line in the time asked for aren't opened.</summary>
    private static IEnumerable<StoredLogEntry> Lines(Snapshot snap, LogQuery q, long? after, Progress progress)
    {
        var last = q.OldestFirst ? after ?? 0 : after ?? long.MaxValue;
        bool Next(StoredLogEntry e) => q.OldestFirst ? e.Seq > last : e.Seq < last;

        if (!q.OldestFirst)
            for (var i = snap.Waiting.Count - 1; i >= 0; i--)
                if (Next(snap.Waiting[i])) { last = snap.Waiting[i].Seq; yield return snap.Waiting[i]; }

        for (var n = 0; n < snap.Files.Count; n++)
        {
            var i = q.OldestFirst ? n : snap.Files.Count - 1 - n;
            var file = snap.Files[i];
            var end = Math.Min(snap.FirstWaiting, i + 1 < snap.Files.Count ? snap.Files[i + 1].First : long.MaxValue);
            if (file.Length == 0 || !file.Overlaps(q.From, q.To) || (q.OldestFirst ? end - 1 <= last : file.First >= last)) continue;
            FileStream s;
            try { s = LogLines.Open(file.Path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // trimmed away meanwhile
            using (s)
            using (var lines = (q.OldestFirst ? LogLines.Forward(s, file.Length) : LogLines.Backward(s, file.Length)).GetEnumerator())
                while (true)
                {
                    try { if (!lines.MoveNext()) break; }
                    catch (IOException) { progress.Unreadable++; break; }   // a bad spot on the disk: the other files may be fine
                    if (lines.Current is not { } bytes || LogLines.Read(bytes.Span, file) is not { } e) { progress.Unreadable++; continue; }
                    if (e.Seq >= end || !Next(e)) continue;
                    last = e.Seq;
                    yield return e;
                }
        }

        if (q.OldestFirst)
            foreach (var e in snap.Waiting)
                if (Next(e)) { last = e.Seq; yield return e; }
    }

    private static Func<StoredLogEntry, bool> Matcher(LogQuery q)
    {
        var min = (q.MinLevel ?? "").Trim().ToLowerInvariant();
        if (min is not ("" or "info" or "notice" or "warning" or "warn" or "error")) throw new ArgumentException($"The level is Info, Notice, Warning or Error, not \"{q.MinLevel}\".");
        if (q.From > q.To) throw new ArgumentException("The start of the time range is after its end.");
        var rank = Rank(min);
        var slots = q.Slots?.ToHashSet();
        Func<string, bool>? has = null;
        if (!string.IsNullOrEmpty(q.Text))
        {
            if (q.IsRegex) has = PortTraffic.Compile(q.Text, !q.MatchCase).IsMatch;
            else has = s => s.Contains(q.Text, q.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        return e =>
        {
            if (Rank(e.Level) < rank || (slots != null && !slots.Contains(e.Slot)) || (q.FromProgramOnly && !e.FromProgram)) return false;
            if (e.Time < q.From || e.Time > q.To) return false;
            if (has == null) return true;
            try { return has(e.Message) || (e.Detail != null && has(e.Detail)); }
            catch (RegexMatchTimeoutException) { throw new ArgumentException("The regular expression took too long to match. Make it simpler."); }
        };
    }

    // A cursor is the number of the last line that was looked at, and which way the search went.
    private static string WriteCursor(bool oldestFirst, long seq) => (oldestFirst ? "after-" : "before-") + seq.ToString(CultureInfo.InvariantCulture);

    private static long? ReadCursor(LogQuery q)
    {
        if (string.IsNullOrWhiteSpace(q.Cursor)) return null;
        var c = q.Cursor.Trim();
        var dash = c.IndexOf('-');
        if (dash < 0 || c[..dash] is not ("after" or "before") || !long.TryParse(c[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
            throw new ArgumentException("That isn't a cursor from an earlier search.");
        if ((c[..dash] == "after") != q.OldestFirst) throw new ArgumentException("The cursor is from a search in the other order. Keep the order the same from page to page.");
        return seq;
    }

    // Ids that look like one thing (GUID, MAC address, 0x number, long hex), then numbers, with a sign only where it can't be a dash.
    private static readonly Regex Numbers = new(
        @"\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b|\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b|\b0x[0-9a-f]+\b|\b(?=[a-f]*[0-9])[0-9a-f]{6,}\b|(?:(?<=^|[\s=:(,\[])[-+])?[0-9]+(?:[.,][0-9]+)*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    /// <summary>The message with its numbers, addresses and hex ids written as #, so "Retry 3 of 5" and "Retry 4 of 5" are the same.</summary>
    public static string Normalize(string message)
    {
        if (message.Length > MaxPattern) message = message[..MaxPattern];
        try { return Numbers.Replace(message, "#"); }
        catch (RegexMatchTimeoutException) { return message; }
    }
}
