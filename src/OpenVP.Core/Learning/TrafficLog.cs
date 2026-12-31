using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Learning;

/// <summary>One piece of device traffic to learn from, as the program sees it: sent (Tx) or received (Rx).</summary>
/// <param name="T">Milliseconds from any fixed moment. Without times in the source, only the order counts (<see cref="TrafficLog.HasTimes"/>).</param>
/// <param name="Connection">Which connection it went over, when a device was connected to more than once.</param>
public sealed record TrafficLine(double T, TrafficDir Dir, string Text, string Connection = "", string Origin = "");

/// <summary>The traffic of one COM port or address.</summary>
/// <param name="Kind"><c>com</c>, <c>tcp</c> or <c>udp</c>.</param>
/// <param name="Target">The COM port's key, or the address (<c>host:port</c>) the program connects to; empty for a pasted log.</param>
public sealed record TrafficLog(string Kind, string Target, IReadOnlyList<TrafficLine> Lines, bool HasTimes, IReadOnlyList<string> Notes)
{
    public const int MaxLines = 20_000, MaxPaste = 4 * 1024 * 1024;

    public string Name => Target.Length > 0 ? Target : "a pasted log";
    public int Sent => Lines.Count(l => l.Dir == TrafficDir.Tx);
    public int Received => Lines.Count - Sent;

    // ------------------------------------------------------------------ what a slot holds now

    /// <summary>What the slot's COM ports and outgoing connections carried lately, one log per port or address. Text typed by a person or a test isn't the device's and is left out.</summary>
    public static IReadOnlyList<TrafficLog> Live(SlotIo io)
    {
        var logs = io.Ports.All.Select(p => Make("com", p.Key, p.Traffic.Since(0, int.MaxValue).Select(e => (e, ""))));
        var sockets = io.Sockets.All.Where(s => s.Role == "client" && s.Remote.Length > 0).GroupBy(s => (s.Protocol, s.Remote))
            .Select(g => Make(g.Key.Protocol == "udp" ? "udp" : "tcp", g.Key.Remote, g.SelectMany(s => s.Traffic.Since(0, int.MaxValue).Select(e => (e, s.Id.ToString(CultureInfo.InvariantCulture)))).OrderBy(x => x.Item1.Mark)));
        return logs.Concat(sockets).Where(l => l.Lines.Count > 0).ToList();

        static TrafficLog Make(string kind, string target, IEnumerable<(TrafficEntry E, string Connection)> entries) =>
            Of(kind, target, entries.Select(x => new TrafficLine(x.E.Time.ToUnixTimeMilliseconds(), x.E.Dir, x.E.Text, x.Connection, x.E.Origin)));
    }

    private static TrafficLog Of(string kind, string target, IEnumerable<TrafficLine> lines, IEnumerable<string>? notes = null)
    {
        var all = lines.Where(l => l.Text.Length > 0).ToList();
        var said = notes?.ToList() ?? [];
        var typed = all.RemoveAll(l => l.Dir == TrafficDir.Rx && l.Origin is TrafficOrigin.Terminal or TrafficOrigin.TestSuite or TrafficOrigin.Mcp);
        if (typed > 0) said.Add($"{typed} received {(typed == 1 ? "text was" : "texts were")} typed or sent by a test, not by the device, and left out.");
        if (all.Any(l => l.Origin == TrafficOrigin.Simulator)) said.Add("Some of the replies came from a simulator, not from a real device.");
        if (all.Count > MaxLines) { said.Add($"Only the newest {MaxLines} of {all.Count} pieces were used."); all = all.TakeLast(MaxLines).ToList(); }
        return new TrafficLog(kind, target, all, true, said);
    }

    // ------------------------------------------------------------------ a flight recorder capture

    // As the flight recorder names a socket: "socket:3 TCPClient 10.0.0.5:23".
    private static readonly Regex SocketName = new(@"^socket:(\d+) (.*?) ?(\S+:\d+)$", RegexOptions.CultureInvariant);

    /// <summary>The device traffic of a flight recorder capture, one log per port or address.</summary>
    public static IReadOnlyList<TrafficLog> FromCapture(FlightCapture c) => FromEvents(c.Events);

    /// <summary>The device traffic among these flight recorder events.</summary>
    public static IReadOnlyList<TrafficLog> FromEvents(IEnumerable<FlightEvent> events)
    {
        var found = events.Where(e => e.Kind is FlightKinds.Tx or FlightKinds.Rx && e is { Name.Length: > 0, Value.Length: > 0 }).Select(e =>
        {
            var m = SocketName.Match(e.Name!);
            var (kind, target, connection) = !m.Success ? (e.Name!.StartsWith("socket:", StringComparison.Ordinal) ? "" : "com", e.Name!, "")
                : m.Groups[2].Value.Contains("Server", StringComparison.OrdinalIgnoreCase) && !m.Groups[2].Value.Contains("UDP", StringComparison.OrdinalIgnoreCase) ? ("", "", "") // clients that connected to the program
                : (m.Groups[2].Value.Contains("UDP", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp", m.Groups[3].Value, m.Groups[1].Value);
            return (Kind: kind, Target: target, Line: new TrafficLine(e.T, e.Kind == FlightKinds.Tx ? TrafficDir.Tx : TrafficDir.Rx, e.Value!, connection, e.Source ?? ""), Cut: e.Length != null);
        }).Where(x => x.Kind.Length > 0);
        return found.GroupBy(x => (x.Kind, x.Target)).Select(g => Of(g.Key.Kind, g.Key.Target, g.Select(x => x.Line),
            g.Count(x => x.Cut) is > 0 and var cut ? [$"{cut} long {(cut == 1 ? "text was" : "texts were")} cut when recorded, so what was learned from {(cut == 1 ? "it" : "them")} may lack the end."] : null)).ToList();
    }

    // ------------------------------------------------------------------ pasted text

    private static readonly Regex FlightLine = new(@"^\s*(?<s>[+-]?\d+\.\d+)\s+\d\d:\d\d:\d\d\.\d+\s+(?<d>tx|rx)\s+.+? (?:sent|received) ""(?<x>.*)""(?: \(cut; \d+ characters\))?(?:\s{3}\[.*\])?\s*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex Marked = new(@"^(?<pre>[^""']{0,80}?)(?<!\w)(?<d>TX|RX|SENT|SEND|SENDING|RECEIVED|RECEIVE|RECV|RCVD|-->|->|=>|>>|<--|<-|<=|<<|>|<)(?!\w)\s*[:|]?\s?(?<x>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex Clock = new(@"(?:(\d{4}-\d\d-\d\d)[T ])?(\d{1,2}):(\d\d):(\d\d)(?:[.,](\d{1,7}))?", RegexOptions.CultureInvariant);
    private static readonly Regex Seconds = new(@"^\s*\[?([+-]?\d+\.\d+)\s*s?\]?\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex HexBytes = new(@"^\s*(?:(?:0x|\\x)?[0-9A-F]{2}[\s,]+)*(?:0x|\\x)?[0-9A-F]{2}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex Named = new(@"[<\[](CR|LF|STX|ETX|ACK|NAK|ESC|NUL|TAB)[>\]]", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a pasted log: a line per message with TX or RX (or an arrow, "sent", "received") before the text, and a time before that if there is one. What the COM terminal
    /// saves and the text of a flight recorder capture can be pasted too. Escapes, &lt;CR&gt; and hex bytes are understood. Throws <see cref="ArgumentException"/> when no line can be read.
    /// </summary>
    public static TrafficLog Parse(string? text, string kind = "com", string target = "")
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("The log is empty.");
        if (text.Length > MaxPaste) throw new ArgumentException($"The log is too long: at most {MaxPaste / (1024 * 1024)} MB.");
        var rows = new List<(double? T, TrafficDir Dir, string Text)>();
        int unread = 0;
        double day = 0, last = double.MinValue;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            Match m;
            try
            {
                if ((m = FlightLine.Match(line)).Success)
                {
                    rows.Add((double.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture) * 1000, m.Groups["d"].Value == "tx" ? TrafficDir.Tx : TrafficDir.Rx, m.Groups["x"].Value));
                    continue;
                }
                m = Marked.Match(line);
            }
            catch (RegexMatchTimeoutException) { unread++; continue; }
            if (!m.Success || m.Groups["x"].Value.Trim().Length == 0) { unread++; continue; }
            var mark = m.Groups["d"].Value.ToUpperInvariant();
            double? t = null;
            var pre = m.Groups["pre"].Value;
            if (Clock.Match(pre) is { Success: true } c)
            {
                var ms = (int.Parse(c.Groups[2].Value) * 3600 + int.Parse(c.Groups[3].Value) * 60 + int.Parse(c.Groups[4].Value)) * 1000.0
                    + (c.Groups[5].Success ? double.Parse("0." + c.Groups[5].Value, CultureInfo.InvariantCulture) * 1000 : 0);
                if (c.Groups[1].Success && DateTime.TryParseExact(c.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) ms += d.Ticks / (double)TimeSpan.TicksPerMillisecond;
                else if (ms + day < last - 43_200_000) day += 86_400_000; // past midnight
                last = ms + day;
                t = last;
            }
            else if (Seconds.Match(pre) is { Success: true } sec) t = double.Parse(sec.Groups[1].Value, CultureInfo.InvariantCulture) * 1000;
            rows.Add((t, mark is "TX" or "SENT" or "SEND" or "SENDING" or "-->" or "->" or "=>" or ">>" or ">" ? TrafficDir.Tx : TrafficDir.Rx, Unquote(m.Groups["x"].Value)));
        }
        if (rows.Count == 0) throw new ArgumentException("No line of the log could be read. Write one message per line with TX (sent by the program) or RX (received) before it, such as: 10:15:02.120 TX PWR?\\r");
        if (rows.All(r => r.Dir == TrafficDir.Tx) || rows.All(r => r.Dir == TrafficDir.Rx)) throw new ArgumentException($"The log only has {(rows[0].Dir == TrafficDir.Tx ? "what was sent" : "what was received")}. Both directions are needed.");

        var notes = new List<string>();
        if (unread > 0) notes.Add($"{unread} {(unread == 1 ? "line" : "lines")} without TX or RX (or an arrow) {(unread == 1 ? "was" : "were")} left out.");
        var hex = rows.All(r => { try { return HexBytes.IsMatch(r.Text); } catch (RegexMatchTimeoutException) { return false; } });
        var timed = rows.All(r => r.T != null);
        if (!timed) notes.Add("The log has no times, so reply times, polling and messages the device sends by itself can't be told.");
        if (rows.Count > MaxLines) { notes.Add($"Only the last {MaxLines} of {rows.Count} messages were used."); rows = rows.TakeLast(MaxLines).ToList(); }
        return new TrafficLog(kind, target, rows.Select((r, i) => new TrafficLine(timed ? r.T!.Value : i, r.Dir, hex ? Bytes(r.Text) : SimText.Unescape(Named.Replace(r.Text, Control)))).Where(l => l.Text.Length > 0).ToList(), timed, notes);
    }

    private static string Unquote(string s)
    {
        var t = s.Trim();
        return t.Length >= 2 && t[0] == t[^1] && t[0] is '"' or '\'' ? t[1..^1].Replace("\\" + t[0], t[0].ToString()) : s.TrimEnd();
    }

    private static string Bytes(string s) => string.Concat(Regex.Matches(s, "(?:0x|\\\\x)?([0-9A-Fa-f]{2})").Select(m => (char)Convert.ToInt32(m.Groups[1].Value, 16)));

    private static string Control(Match m) => m.Groups[1].Value switch
    {
        "CR" => "\\r", "LF" => "\\n", "TAB" => "\\t", "STX" => "\\x02", "ETX" => "\\x03", "ACK" => "\\x06", "NAK" => "\\x15", "ESC" => "\\x1B", _ => "\\0"
    };
}
