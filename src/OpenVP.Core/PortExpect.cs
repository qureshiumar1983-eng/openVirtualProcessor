using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OpenVP.Core;

/// <summary>
/// The names <see cref="TrafficEntry.Origin"/> uses, and what they mean: text the program sent, text a real device sent (over a socket or
/// a serial device server), or text something in OpenVP made up (a simulator, the COM terminal, a test).
/// </summary>
public static class TrafficOrigin
{
    public const string Program = "program", Remote = "remote", Device = "device", SerialServer = "serial device server",
        Simulator = "simulator", Terminal = "terminal", TestSuite = "test suite", Mcp = "MCP";

    /// <summary>True only for text that came in over a connection to something outside OpenVP. An origin this doesn't know isn't real.</summary>
    public static bool IsReal(string origin) => origin is Remote or Device or SerialServer;

    /// <summary>Where received text came from, to end "from ...": "a simulator", "the COM terminal".</summary>
    public static string Describe(string origin) => origin switch
    {
        Remote => "the real connection",
        Device => "the real device",
        SerialServer => "the real device's serial device server",
        Simulator => "a simulator",
        Terminal => "the COM terminal",
        TestSuite => "sendPortRx",
        Mcp => "send_port_rx",
        _ => origin
    };
}

/// <summary>What to wait for on a COM port or socket: text the program should send (<see cref="TrafficDir.Tx"/>) or receive (<see cref="TrafficDir.Rx"/>).</summary>
public sealed record PortExpectation
{
    public required TrafficDir Dir { get; init; }
    /// <summary>A literal (escapes <c>\r \n \xNN</c> work), or a regular expression when <see cref="Regex"/> is set.</summary>
    public required string Text { get; init; }
    public bool Regex { get; init; }
    public bool IgnoreCase { get; init; }
    /// <summary>Only traffic after this mark counts (see <see cref="TrafficMarks"/>).</summary>
    public long? SinceMark { get; init; }
    /// <summary>Only traffic at or after this time counts.</summary>
    public DateTimeOffset? Since { get; init; }
    public int TimeoutMs { get; init; } = PortExpect.DefaultTimeoutMs;
    /// <summary>Rx: only text from a real device connection counts, not a simulator, the COM terminal or a test (see <see cref="TrafficOrigin.IsReal"/>).</summary>
    public bool RealOnly { get; init; }
    /// <summary>Rx: the reply must be complete within this many ms of the command it answers.</summary>
    public int? MaxReplyMs { get; init; }
    /// <summary>Rx: the mark of the command the reply answers. Null: the last thing the program sent on the port before the reply.</summary>
    public long? ReplyToMark { get; init; }
}

/// <summary>How a <see cref="PortExpectation"/> turned out.</summary>
public sealed record PortExpectResult
{
    public required bool Passed { get; init; }
    public required TrafficSource Source { get; init; }
    /// <summary>What matched. Also set when the text did arrive but too late (<see cref="PortExpectation.MaxReplyMs"/>).</summary>
    public required TrafficMatch Match { get; init; }
    /// <summary>The port or socket is open now.</summary>
    public bool Open { get; init; }
    public long WaitedMs { get; init; }
    /// <summary>Failed: what went wrong, in one sentence. Null when it passed.</summary>
    public string? Problem { get; init; }
    /// <summary>Failed: what was sent or received instead (the last 10 pieces, escaped, a made-up reply marked with where it came from).</summary>
    public IReadOnlyList<string> Instead { get; init; } = Array.Empty<string>();
    /// <summary>Rx: where the matched text came from (<see cref="TrafficOrigin"/>), more than one if it was put together from several.</summary>
    public IReadOnlyList<string> Origins { get; init; } = Array.Empty<string>();
    /// <summary>Rx: all of the matched text came from a real device connection. Null when nothing matched.</summary>
    public bool? Real { get; init; }
    /// <summary>Rx: ms from the command to the last piece of the reply. Null when nothing matched or the program had sent nothing before it.</summary>
    public long? ReplyMs { get; init; }
    /// <summary>Rx: the command <see cref="ReplyMs"/> is measured from.</summary>
    public TrafficEntry? ReplyTo { get; init; }

    /// <summary>"a simulator", "the COM terminal and sendPortRx".</summary>
    public string From => string.Join(" and ", Origins.Select(TrafficOrigin.Describe));

    /// <summary>What happened on the port instead, as one line: the pieces, that there was nothing, or that the port isn't open.</summary>
    public string Actual(TrafficDir dir) =>
        Instead.Count == 0 ? (!Open ? "(the port isn't open)" : dir == TrafficDir.Tx ? "(nothing sent on this port)" : "(nothing received on this port)")
        : string.Join(" | ", Instead) + (dir == TrafficDir.Rx && !Open ? " (the port isn't open now)" : "");

    /// <summary>Rx: one line for a result's notes: what the port received, how fast and from where.</summary>
    public string? Note => !Match.Matched || Origins.Count == 0 ? null
        : $"{Source.Label} received {PortExpect.Short(Match.Text!)}{(ReplyMs is { } ms ? $" {ms} ms after {PortExpect.Short(ReplyTo!.Text)}" : "")}, from {From}{(Real == true ? "" : ", not a real device")}.";
}

/// <summary>
/// Waits for text on a program's COM port or socket. The suite steps expectPortTx and expectPortRx use it, and the MCP tools of the
/// same kind can: the caller finds the port (<see cref="PortTraffic.Find"/>) and says from which mark or time traffic counts.
/// </summary>
public static class PortExpect
{
    public const int DefaultTimeoutMs = 2000, MaxTimeoutMs = 60_000;
    private const int PollMs = 20, MaxEntries = 2000, ShowInstead = 10;

    /// <summary>
    /// Waits until the text is there or the time runs out. Never throws for a mismatch: see <see cref="PortExpectResult.Passed"/>. Throws
    /// <see cref="ArgumentException"/> for empty text, a bad regular expression or one that takes too long.
    /// </summary>
    public static async Task<PortExpectResult> WaitAsync(SlotIo io, TrafficSource source, PortExpectation e, CancellationToken cancel = default)
    {
        if (string.IsNullOrEmpty(e.Text)) throw new ArgumentException("Say what text to expect.");
        if (e.Regex) PortTraffic.Compile(e.Text, e.IgnoreCase);
        var rx = e.Dir == TrafficDir.Rx;
        var timeout = Math.Clamp(e.TimeoutMs, 0, MaxTimeoutMs);
        var sw = Stopwatch.StartNew();
        var src = source;
        TrafficBuffer? searched = null;
        long seq = 0;
        var m = TrafficMatch.None;
        while (true)
        {
            if (src.Socket != null) io.Sockets.Watch();        // keep socket text in full while we look
            src = PortTraffic.Find(io, src.Key) ?? src;        // a restarted program opens its ports again
            var last = src.Traffic.LastSeq;
            if (!ReferenceEquals(searched, src.Traffic) || last != seq)
            {
                (searched, seq) = (src.Traffic, last);
                m = Look(Window(src, e).Where(x => !rx || !e.RealOnly || TrafficOrigin.IsReal(x.Origin)).ToList(), e);
            }
            if (m.Matched || sw.ElapsedMilliseconds >= timeout) break;
            await Task.Delay(PollMs, cancel);
        }
        var open = src.Port?.Open ?? src.Socket?.Closed == null;
        var result = new PortExpectResult { Passed = m.Matched, Source = src, Match = m, Open = open, WaitedMs = sw.ElapsedMilliseconds };
        var what = (e.Regex ? "anything matching " : "") + e.Text;
        if (!m.Matched)
        {
            var problem = $"{src.Label} didn't {(rx ? "receive" : "send")} {what} (waited {timeout} ms).";
            var seen = Window(src, e);
            if (rx && e.RealOnly && Look(seen, e) is { Matched: true } fake)
                problem = $"{src.Label} received {Short(fake.Text!)}, but from {string.Join(" and ", Origins(fake).Select(TrafficOrigin.Describe))}, and only a real device's reply counts here (waited {timeout} ms).";
            return result with
            {
                Problem = problem,
                Instead = seen.Where(x => x.Dir == e.Dir).TakeLast(ShowInstead)
                    .Select(x => SimText.Escape(x.Text) + (rx && !TrafficOrigin.IsReal(x.Origin) ? $" (from {TrafficOrigin.Describe(x.Origin)})" : "")).ToList()
            };
        }
        if (!rx) return result;

        var origins = Origins(m);
        var command = Command(src.Traffic, m.Entries[0].Mark, e);
        long? ms = command == null ? null : Math.Max(0, (long)Math.Round((m.Entries[^1].Time - command.Time).TotalMilliseconds));
        result = result with { Origins = origins, Real = origins.All(TrafficOrigin.IsReal), ReplyTo = command, ReplyMs = ms };
        if (e.MaxReplyMs is not { } max || ms <= max) return result;
        return result with
        {
            Passed = false,
            Instead = new[] { SimText.Escape(m.Text!) },
            Problem = ms == null
                ? $"{src.Label} received {Short(m.Text!)}, but there is no command from the program before it to measure the reply time from."
                : $"{src.Label} received {Short(m.Text!)} {ms} ms after {Short(command!.Text)}, more than the {max} ms allowed."
        };
    }

    private static List<TrafficEntry> Window(TrafficSource src, PortExpectation e) => PortTraffic.Select(src.Traffic, e.SinceMark, e.Since, e.Dir, MaxEntries);

    private static TrafficMatch Look(IReadOnlyList<TrafficEntry> entries, PortExpectation e)
    {
        try { return PortTraffic.Search(entries, e.Dir, e.Text, e.Regex, e.IgnoreCase); }
        catch (RegexMatchTimeoutException) { throw new ArgumentException("The regular expression took too long to match. Make it simpler."); }
    }

    private static List<string> Origins(TrafficMatch m) => m.Entries.Select(x => x.Origin).Distinct().ToList();

    /// <summary>The command a reply answers: the one the caller named, or the last thing sent before the reply. Null if it isn't there (any more).</summary>
    private static TrafficEntry? Command(TrafficBuffer buffer, long reply, PortExpectation e)
    {
        if (e.ReplyToMark is { } mark && mark < reply) return PortTraffic.Select(buffer, mark - 1, dir: TrafficDir.Tx, max: int.MaxValue).FirstOrDefault(x => x.Mark == mark);
        return PortTraffic.Select(buffer, since: e.Since, dir: TrafficDir.Tx, max: int.MaxValue).LastOrDefault(x => x.Mark < reply);
    }

    /// <summary>Traffic text for a message: escaped, and cut when it is long.</summary>
    internal static string Short(string text)
    {
        var s = SimText.Escape(text);
        return s.Length > 80 ? s[..77] + "..." : s;
    }
}
