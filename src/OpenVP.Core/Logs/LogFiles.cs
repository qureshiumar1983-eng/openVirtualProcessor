using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Logs;

/// <summary>One file of the log: <c>log-YYYYMMDD-N.jsonl</c>, where N is the number of its first line.</summary>
internal sealed record LogFile(string Path, DateOnly Day, long First, long Length)
{
    private static readonly Regex Name = new(@"^log-(\d{8})-(\d{1,18})\.jsonl$", RegexOptions.CultureInvariant);
    /// <summary>A line this much older than its file's day still goes in it, so lines that arrive out of order around midnight don't each start a file.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromHours(1);

    public static string NameFor(DateOnly day, long first) => string.Create(CultureInfo.InvariantCulture, $"log-{day:yyyyMMdd}-{first:D12}.jsonl");

    public static LogFile? Find(FileInfo f) =>
        Name.Match(f.Name) is { Success: true } m && DateOnly.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? new LogFile(f.FullName, day, long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), f.Length) : null;

    private DateTime Midnight => Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    private DateTime Earliest => Day == DateOnly.MinValue ? DateTime.MinValue : Midnight - Slack;
    private DateTime End => Day == DateOnly.MaxValue ? DateTime.MaxValue : Midnight.AddDays(1);

    /// <summary>Whether a line of this time belongs in the file. Every line in it does, so a search by time can skip whole files.</summary>
    public bool Takes(DateTimeOffset time) => time.UtcDateTime >= Earliest && time.UtcDateTime < End;
    public bool Overlaps(DateTimeOffset? from, DateTimeOffset? to) => (from == null || End > from.Value.UtcDateTime) && (to == null || Earliest <= to.Value.UtcDateTime);
}

/// <summary>Reads and writes the lines of a log file, one JSON object per line, without ever holding a whole file in memory.</summary>
internal static class LogLines
{
    public const int MaxMessage = 8 * 1024, MaxDetail = 16 * 1024;
    /// <summary>Longer than any line <see cref="Write"/> makes; anything longer is damage and is skipped.</summary>
    private const int MaxLine = 256 * 1024;
    private const int Block = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping   // a file of its own, never part of a web page
    };

    private sealed class Line
    {
        public long Seq { get; set; }
        public DateTimeOffset Time { get; set; }
        public int Slot { get; set; }
        public string? Level { get; set; }
        public string? Message { get; set; }
        public string? Detail { get; set; }
        public bool Program { get; set; }
    }

    public static void Write(Stream to, StoredLogEntry e)
    {
        JsonSerializer.Serialize(to, new Line { Seq = e.Seq, Time = e.Time, Slot = e.Slot, Level = e.Level, Message = e.Message, Detail = e.Detail, Program = e.FromProgram }, Json);
        to.WriteByte((byte)'\n');
    }

    /// <summary>The entry on a line of <paramref name="file"/>, or null when the line is damaged.</summary>
    public static StoredLogEntry? Read(ReadOnlySpan<byte> line, LogFile file)
    {
        line = line.TrimEnd((byte)'\r');
        if (line.Length < 2 || line[0] != '{' || line[^1] != '}') return null;
        try
        {
            var l = JsonSerializer.Deserialize<Line>(line, Json);
            // A number the file can't hold (a line takes at least a byte) is damage too, and would upset paging.
            if (l?.Message == null || l.Seq < file.First || l.Seq - file.First >= Math.Max(1, file.Length)) return null;
            return new StoredLogEntry(l.Seq, l.Time, l.Slot, l.Level ?? "Info", l.Message, l.Detail, l.Program);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Cuts text that is too long to store, and says so.</summary>
    public static string? Cut(string? text, int max)
    {
        if (text == null || text.Length <= max) return text;
        var keep = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return string.Concat(text.AsSpan(0, keep), $"… ({text.Length - keep} more characters)");
    }

    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);

    /// <summary>The lines in the first <paramref name="end"/> bytes, first to last. Null stands for a line too long to be one. The memory is only good until the next line is asked for.</summary>
    public static IEnumerable<ReadOnlyMemory<byte>?> Forward(Stream s, long end)
    {
        var buf = new byte[MaxLine + Block];
        int have = 0; var skipping = false;
        s.Position = 0;
        while (end > 0)
        {
            var n = s.Read(buf, have, (int)Math.Min(Block, end));
            if (n == 0) break;
            end -= n;
            var total = have + n;
            int start = 0, search = have;
            for (int nl; (nl = Array.IndexOf(buf, (byte)'\n', search, total - search)) >= 0; start = search = nl + 1)
            {
                if (skipping) { skipping = false; yield return null; }
                else if (nl > start) yield return buf.AsMemory(start, nl - start);
            }
            have = total - start;
            if (skipping || have > MaxLine) { skipping = true; have = 0; }
            else Buffer.BlockCopy(buf, start, buf, 0, have);
        }
        if (skipping) yield return null;
        else if (have > 0) yield return buf.AsMemory(0, have);
    }

    /// <summary>Same as <see cref="Forward"/>, last to first.</summary>
    public static IEnumerable<ReadOnlyMemory<byte>?> Backward(Stream s, long end)
    {
        var buf = new byte[MaxLine + Block];
        int have = 0; var skipping = false;
        for (var pos = Math.Min(end, s.Length); pos > 0;)
        {
            var n = (int)Math.Min(Block, pos);
            Buffer.BlockCopy(buf, 0, buf, n, have);   // the start of this line is in the block before it
            pos -= n;
            s.Position = pos;
            s.ReadExactly(buf, 0, n);
            int stop = n + have, search = n;
            for (int nl; search > 0 && (nl = Array.LastIndexOf(buf, (byte)'\n', search - 1, search)) >= 0; stop = search = nl)
            {
                if (skipping) { skipping = false; yield return null; }
                else if (stop > nl + 1) yield return buf.AsMemory(nl + 1, stop - nl - 1);
            }
            have = stop;
            if (skipping || have > MaxLine) { skipping = true; have = 0; }
        }
        if (skipping) yield return null;
        else if (have > 0) yield return buf.AsMemory(0, have);
    }
}
