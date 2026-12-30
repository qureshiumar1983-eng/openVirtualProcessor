using System.Text;
using System.Text.RegularExpressions;
using OpenVP.Core.Alerts;

namespace OpenVP.Core.ErrorCodes;

/// <summary>
/// Cuts what arrives into replies. A reply may come in several pieces and a piece may hold several replies; a terminator of more than one
/// character may be split too. Never holds more than <see cref="MaxLine"/> characters: a longer reply is skipped and counted. Not thread-safe.
/// </summary>
public sealed class ErrorLines
{
    public const int MaxLine = 4096;
    private static readonly char[] Blanks = [' ', '\t', '\r', '\n', '\0'];
    private readonly string[] _ends;
    private readonly int _longest;
    private readonly StringBuilder _buffer = new();
    private bool _skipping;

    /// <param name="terminators">With escapes (<c>\r</c>). None: every piece is a whole reply.</param>
    public ErrorLines(IEnumerable<string> terminators)
    {
        _ends = terminators.Select(SimText.Unescape).Where(t => t.Length > 0).Distinct().OrderByDescending(t => t.Length).ToArray();
        _longest = _ends.Length == 0 ? 0 : _ends[0].Length;
    }

    /// <summary>Characters that wait for their terminator.</summary>
    public int Waiting => _buffer.Length;
    /// <summary>Replies skipped because they were longer than <see cref="MaxLine"/>.</summary>
    public long TooLong { get; private set; }

    /// <summary>Blanks, line ends and NULs at both ends don't count when matching.</summary>
    internal static string Trim(string s) => s.Trim(Blanks);

    /// <summary>Forget the piece that waits (the connection is a new one).</summary>
    public void Reset() { _buffer.Clear(); _skipping = false; }

    /// <summary>Some text was lost here: what follows, up to the next terminator, is half a reply and is skipped.</summary>
    public void Gap() { _buffer.Clear(); _skipping = _ends.Length > 0; }

    /// <summary>Takes in a piece and adds the replies that are complete now to <paramref name="replies"/> (trimmed; empty ones left out).</summary>
    public void Feed(string text, List<string> replies)
    {
        if (_ends.Length == 0)
        {
            if (text.Length > MaxLine) TooLong++; else Emit(text, replies);
            return;
        }
        // A bounded bite at a time, so the buffer stays small whatever arrives.
        for (var at = 0; at < text.Length; at += MaxLine)
        {
            var from = Math.Max(0, _buffer.Length - _longest + 1);
            _buffer.Append(text, at, Math.Min(MaxLine, text.Length - at));
            var s = _buffer.ToString();
            var start = 0;
            for (var i = from; i < s.Length;)
            {
                var end = EndAt(s, i);
                if (end == 0) { i++; continue; }
                if (_skipping) _skipping = false;
                else if (i - start > MaxLine) TooLong++;
                else Emit(s[start..i], replies);
                i = start = i + end;
            }
            _buffer.Remove(0, start);
            // Keep just enough of a skipped reply to see a terminator that is split.
            if (_buffer.Length > MaxLine && !_skipping) { _skipping = true; TooLong++; }
            if (_skipping && _buffer.Length >= _longest) _buffer.Remove(0, _buffer.Length - _longest + 1);
        }
    }

    private int EndAt(string s, int i)
    {
        foreach (var e in _ends) if (string.CompareOrdinal(s, i, e, 0, e.Length) == 0) return e.Length;
        return 0;
    }

    private static void Emit(string s, List<string> replies) { s = Trim(s); if (s.Length > 0) replies.Add(s); }
}

/// <summary>A fault a device reported, or the one time it said so (<see cref="Lasting"/> is false).</summary>
/// <param name="Reply">The device's reply, with control characters spelled out, cut at 200 characters.</param>
/// <param name="State"><c>active</c>, <c>cleared</c>, or <c>once</c> for a reply that nothing clears.</param>
/// <param name="ClearedBy">Why it is over: the reply that cleared it, or who cleared it.</param>
/// <param name="FromSimulator">A device simulator said it, not the real device.</param>
public sealed record DeviceFault(string Code, string Title, string Meaning, string Action, FaultAudience Audience, AlertSeverity Severity, string Reply,
    DateTimeOffset FirstTime, DateTimeOffset LastTime, long Count, string State, DateTimeOffset? ClearedTime, string? ClearedBy, bool FromSimulator)
{
    public bool Lasting => State != "once";
    /// <summary>The fault and what to do: "Filter clogged. Clean the filter."</summary>
    public string Summary => $"{Dot(Title)} {Dot(Action)}".Trim();
    internal static string Dot(string s) => s.Length == 0 || ".!?".Contains(s[^1]) ? s : s + ".";
}

/// <summary>A table made ready for matching. Safe to share; <see cref="Decode"/> has no state except the count of rules that take too long.</summary>
internal sealed class CompiledErrorTable
{
    private const int MaxTimeouts = 3;

    private sealed class Matcher(ErrorReply r)
    {
        private readonly Regex? _rx = r.Regex ? ErrorTableFormat.Compile(r) : null;
        private readonly string _literal = r.Regex ? "" : ErrorLines.Trim(SimText.Unescape(r.Match));
        private int _timeouts;
        public bool GivenUp => Volatile.Read(ref _timeouts) >= MaxTimeouts;

        /// <summary>What it caught, or null if it doesn't fit.</summary>
        public string?[]? Match(string line)
        {
            if (_rx == null) return string.Equals(line, _literal, r.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? [] : null;
            if (GivenUp) return null;
            try
            {
                var m = _rx.Match(line);
                if (!m.Success) return null;
                var caught = new string?[_rx.GetGroupNumbers().Max()];
                for (var i = 0; i < caught.Length; i++) if (m.Groups[i + 1] is { Success: true } g) caught[i] = Shown(g.Value, 60);
                return caught;
            }
            catch (RegexMatchTimeoutException) { Interlocked.Increment(ref _timeouts); return null; }
        }
    }

    public sealed record Hit(int Rule, string Code, string?[] Captures);

    /// <param name="Hits">The faults the reply reports.</param>
    /// <param name="AllClear">The reply says there is no fault.</param>
    /// <param name="Clears">For a rule: what the replies that clear it caught.</param>
    public sealed record Decoded(string Line, IReadOnlyList<Hit> Hits, bool AllClear, IReadOnlyList<(int Rule, string?[] Captures)> Clears);

    private readonly (Matcher Match, Matcher[] ClearedBy)[] _rules;
    private readonly Matcher[] _allClear;

    public CompiledErrorTable(ErrorTable table)
    {
        Table = table;
        _rules = table.Rules.Select(r => (new Matcher(new ErrorReply { Match = r.Match, Regex = r.Regex, IgnoreCase = r.IgnoreCase }), r.ClearedBy.Select(c => new Matcher(c)).ToArray())).ToArray();
        _allClear = table.ClearedBy.Select(c => new Matcher(c)).ToArray();
    }

    public ErrorTable Table { get; }

    public bool Lasting(int rule) => _allClear.Length > 0 || _rules[rule].ClearedBy.Length > 0;

    /// <summary>The codes of rules left out because their regular expressions keep taking too long.</summary>
    public IReadOnlyList<string> TooSlow =>
        [.. _rules.Select((r, i) => (r, i)).Where(x => x.r.Match.GivenUp || x.r.ClearedBy.Any(c => c.GivenUp)).Select(x => Table.Rules[x.i].Code), .. _allClear.Any(c => c.GivenUp) ? new[] { "the all-clear" } : []];

    /// <param name="active">The rules that have an active fault: only their clearing replies are looked for.</param>
    /// <param name="until">Throws <see cref="TimeoutException"/> once <see cref="Environment.TickCount64"/> is past this.</param>
    public Decoded Decode(string line, IReadOnlySet<int> active, long until = long.MaxValue)
    {
        void InTime() { if (Environment.TickCount64 > until) throw new TimeoutException(); }
        if (_allClear.Any(c => c.Match(line) != null)) return new(line, [], true, []);
        var hits = new List<Hit>();
        foreach (var fallback in new[] { false, true })
        {
            for (var i = 0; i < _rules.Length; i++)
            {
                InTime();
                if (Table.Rules[i].Fallback == fallback && _rules[i].Match.Match(line) is { } c) hits.Add(new(i, ErrorTableFormat.Fill(Table.Rules[i].Code, c), c));
            }
            if (hits.Count > 0) break;
        }
        var clears = new List<(int, string?[])>();
        foreach (var i in active)
            foreach (var m in _rules[i].ClearedBy)
            {
                InTime();
                if (m.Match(line) is { } c) clears.Add((i, c));
            }
        return new(line, hits, false, clears);
    }

    internal static string Shown(string s, int max) => SimText.Escape(s) is var e && e.Length > max ? e[..max] + "…" : e;
}

/// <summary>The faults of one device: the active ones, and the last <see cref="MaxHistory"/> there were. Not thread-safe.</summary>
internal sealed class FaultBoard(CompiledErrorTable table)
{
    public const int MaxActive = 100, MaxHistory = 200;

    internal sealed class Entry
    {
        public required int Rule; public required string?[] Captures; public required string Code, Title, Meaning, Action, Reply; public required AlertSeverity Severity; public required FaultAudience Audience;
        public required DateTimeOffset First; public DateTimeOffset Last; public long Count = 1; public string State = "active"; public DateTimeOffset? Cleared; public string? ClearedBy; public bool Simulator, Alert;
        public DateTimeOffset? Alerted;
        public DeviceFault View() => new(Code, Title, Meaning, Action, Audience, Severity, Reply, First, Last, Count, State, Cleared, ClearedBy, Simulator);
    }

    private readonly Dictionary<string, Entry> _active = new(StringComparer.OrdinalIgnoreCase), _once = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _history = new(); // oldest first; holds the active ones too

    public IReadOnlyCollection<Entry> Active => _active.Values;
    public IEnumerable<Entry> Newest => _history.Reverse();
    /// <summary>Faults left out because <see cref="MaxActive"/> were active already.</summary>
    public long NotKept { get; private set; }

    public HashSet<int> ActiveRules() => _active.Values.Select(e => e.Rule).ToHashSet();

    /// <summary>Takes in a decoded reply. Gives the faults it cleared, and the one-offs it reported.</summary>
    public (List<Entry> Cleared, List<Entry> Once) Apply(CompiledErrorTable.Decoded d, DateTimeOffset now, bool simulator)
    {
        var cleared = new List<Entry>(); var once = new List<Entry>();
        var reply = CompiledErrorTable.Shown(d.Line, 200);
        var hit = d.Hits.Select(h => h.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _active.Values.ToList())
            if (d.AllClear || (!hit.Contains(e.Code) && d.Clears.Any(c => c.Rule == e.Rule && SameCaught(c.Captures, e.Captures))))
            { End(e, now, $"The device said {reply}"); cleared.Add(e); }
        foreach (var h in d.Hits)
        {
            var lasting = table.Lasting(h.Rule);
            var known = lasting ? _active : _once;
            if (known.TryGetValue(h.Code, out var e)) { e.Count++; e.Last = now; e.Reply = reply; e.Simulator = simulator; }
            else
            {
                if (lasting && _active.Count >= MaxActive) { NotKept++; continue; }
                var r = table.Table.Rules[h.Rule];
                e = new Entry
                {
                    Rule = h.Rule, Captures = h.Captures, Code = h.Code, Title = ErrorTableFormat.Fill(r.Title, h.Captures), Meaning = ErrorTableFormat.Fill(r.Meaning, h.Captures),
                    Action = ErrorTableFormat.Fill(r.Action, h.Captures), Severity = r.Severity, Audience = r.Audience, Reply = reply, First = now, Last = now,
                    State = lasting ? "active" : "once", Simulator = simulator, Alert = r.Alert
                };
                known[h.Code] = e;
                _history.AddLast(e);
                Trim();
            }
            if (!lasting) once.Add(e);
        }
        return (cleared, once);
    }

    public void End(Entry e, DateTimeOffset now, string why) { e.State = "cleared"; e.Cleared = now; e.ClearedBy = why; _active.Remove(e.Code); }

    // MaxActive is less than MaxHistory, so there is always one that is over.
    private void Trim()
    {
        for (var n = _history.First; n != null && _history.Count > MaxHistory;)
        {
            var next = n.Next;
            if (n.Value.State != "active")
            {
                _history.Remove(n);
                if (_once.TryGetValue(n.Value.Code, out var o) && o == n.Value) _once.Remove(n.Value.Code);
            }
            n = next;
        }
    }

    private static bool SameCaught(string?[] clear, string?[] fault)
    {
        for (var i = 0; i < Math.Min(clear.Length, fault.Length); i++)
            if (clear[i] != null && fault[i] != null && !string.Equals(clear[i], fault[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

/// <summary>What one pasted reply decodes to.</summary>
/// <param name="Cleared">The codes of earlier faults in the same text that this reply clears.</param>
public sealed record TriedReply(string Reply, IReadOnlyList<DeviceFault> Faults, IReadOnlyList<string> Cleared, bool AllClear);

/// <param name="Active">The faults that would be active after all of it.</param>
/// <param name="Unended">The text doesn't end with a terminator. On a live port the last reply would wait for one.</param>
/// <param name="Cut">There was too much text; the rest was left out.</param>
/// <param name="TimedOut">The regular expressions took too long altogether; the rest of the text was left out.</param>
public sealed record ErrorTryResult(IReadOnlyList<TriedReply> Replies, IReadOnlyList<DeviceFault> Active, bool Unended, bool Cut, bool TimedOut = false);

public static class ErrorDecoder
{
    public const int MaxTryChars = 64 * 1024, MaxTryReplies = 500;
    /// <summary>A pasted table can hold hundreds of slow regular expressions, so a try as a whole ends after this.</summary>
    public const int MaxTryMs = 5000;

    /// <summary>
    /// Decodes pasted text with a table, which needn't be saved, and touches nothing live. <c>\r</c> and <c>\xNN</c> work in it, and a line break
    /// in the text ends a reply whatever the table's terminators are. Throws <see cref="ArgumentException"/> if the table has errors.
    /// </summary>
    public static ErrorTryResult Try(ErrorTable table, string text, IReadOnlyList<string>? terminators = null, Func<DateTimeOffset>? clock = null)
    {
        table = ErrorTableFormat.Clean(table);
        var check = ErrorTableFormat.Check(table);
        if (!check.Ok) throw new ArgumentException(string.Join(" ", check.Errors.Take(5)));
        var now = (clock ?? (() => DateTimeOffset.Now))();
        var compiled = new CompiledErrorTable(table);
        var board = new FaultBoard(compiled);
        var cut = text.Length > MaxTryChars;
        if (cut) text = text[..MaxTryChars];
        text = SimText.Unescape(text);
        var ends = terminators ?? table.Terminators;
        var lines = new ErrorLines([.. ends, "\r", "\n"]);
        var replies = new List<string>();
        lines.Feed(text, replies);
        var unended = ends.Count > 0 && lines.Waiting > 0;
        if (lines.Waiting > 0) lines.Feed("\n", replies);
        if (replies.Count > MaxTryReplies) { cut = true; replies.RemoveRange(MaxTryReplies, replies.Count - MaxTryReplies); }

        var tried = new List<TriedReply>();
        var until = Environment.TickCount64 + MaxTryMs;
        var timedOut = false;
        foreach (var line in replies)
        {
            CompiledErrorTable.Decoded d;
            try { d = compiled.Decode(line, board.ActiveRules(), until); }
            catch (TimeoutException) { timedOut = true; break; }
            var (cleared, once) = board.Apply(d, now, false);
            var codes = d.Hits.Select(h => h.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            tried.Add(new(CompiledErrorTable.Shown(line, 200), [.. once.Select(e => e.View()), .. board.Active.Where(e => codes.Contains(e.Code)).Select(e => e.View())], cleared.Select(e => e.Code).ToList(), d.AllClear));
        }
        return new(tried, board.Active.Select(e => e.View()).ToList(), unended, cut, timedOut);
    }
}
