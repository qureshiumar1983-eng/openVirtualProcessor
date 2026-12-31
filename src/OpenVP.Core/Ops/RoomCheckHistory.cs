using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Ops;

/// <summary>How a room is, as far as its checks can tell.</summary>
public static class RoomHealth
{
    /// <summary>Everything passed.</summary>
    public const string Green = "green";
    /// <summary>Nobody knows: the check couldn't be done, or its last result is too old.</summary>
    public const string Amber = "amber";
    /// <summary>A test failed or errored.</summary>
    public const string Red = "red";
}

/// <summary>One test of a run. <see cref="Message"/> says why it didn't pass.</summary>
/// <param name="What">When a check of a signal or a device's reply failed: the signal, or the port's key. The room status finds it in the room model.</param>
/// <param name="Expected">The value that signal should have had: <c>true</c>, <c>false</c>, a number or a text.</param>
public sealed record RoomCheckTest(string Name, string Status, long DurationMs, string? Message = null, string? What = null, string? Expected = null)
{
    /// <summary>It passed, but only on a retry.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Flaky { get; init; }
}

/// <summary>One run of a room check or a replay, or one try that couldn't be done.</summary>
public sealed record RoomCheckRun
{
    public const string Suite = "suite", Replay = "replay";

    public string Id { get; init; } = "";
    public int Slot { get; init; }
    /// <summary><c>suite</c> (a saved room check) or <c>replay</c> (a recording).</summary>
    public string Kind { get; init; } = Suite;
    /// <summary>The room check's id, or the recording's.</summary>
    public string CheckId { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Depth { get; init; }
    /// <summary><see cref="RoomHealth"/>: green, amber or red.</summary>
    public string Status { get; init; } = RoomHealth.Amber;
    /// <summary>One sentence for a person.</summary>
    public string Reason { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Finished { get; init; }
    public string? Program { get; init; }
    public string? ProgramFile { get; init; }
    /// <summary>The SHA-256 of the program's file when it ran. Null when there was no program, or for a run from before this was kept.</summary>
    public string? ProgramSha256 { get; init; }
    /// <summary><c>schedule</c>, <c>manual</c> or <c>mcp</c>.</summary>
    public string Trigger { get; init; } = "";
    public string Who { get; init; } = "";
    public int Passed { get; init; }
    public int Failed { get; init; }
    public int Skipped { get; init; }
    public IReadOnlyList<RoomCheckTest> Tests { get; init; } = [];

    /// <summary>Amber because the room was in use or something else was in the way that passes. Only known right after the run.</summary>
    [JsonIgnore] public bool Blocked { get; init; }

    /// <summary>True when the room was tested (green or red), false when it couldn't be.</summary>
    [JsonIgnore] public bool Tested => Status != RoomHealth.Amber;
}

/// <summary>
/// One day of a slot: red when anything failed that day, else green when anything passed, else amber (every try was in vain). <see cref="Name"/> and
/// <see cref="Reason"/> are the last run's with that status.
/// </summary>
public sealed record RoomCheckDay(DateOnly Date, string Status, int Green, int Amber, int Red, string Name, string Reason);

/// <summary>
/// Results on disk: <c>history/roomchecks/slot01.jsonl</c> in the data folder, a line per run. Each slot keeps at most <see cref="MaxRuns"/> runs and about
/// <see cref="MaxBytes"/>, none older than the time asked for. A line that can't be read is skipped.
/// </summary>
public sealed class RoomCheckHistory
{
    public const int MaxRuns = 5000, MaxBytes = 4 * 1024 * 1024, MaxQuery = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private sealed class SlotState
    {
        public readonly Dictionary<(string Kind, string Id), (RoomCheckRun Latest, RoomCheckRun? Tested)> Last = new();
        public DateTimeOffset NextPrune = DateTimeOffset.MinValue;
    }

    private readonly string _dir;
    private readonly Func<int> _keepDays;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<int, SlotState> _slots = new();

    public RoomCheckHistory(string dataDirectory, Func<int> keepDays, Func<DateTimeOffset>? clock = null)
    {
        _dir = Path.Combine(dataDirectory, "history", "roomchecks");
        _keepDays = keepDays;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    private string FileOf(int slot) => Path.Combine(_dir, $"slot{slot:00}.jsonl");
    private DateTimeOffset Cutoff => _clock() - TimeSpan.FromDays(_keepDays());

    /// <summary>Adds a run. Returns why it couldn't be written, or null; it counts as the latest either way.</summary>
    public string? Append(RoomCheckRun run)
    {
        lock (_gate)
        {
            var st = State(run.Slot);
            Remember(st, run);
            try
            {
                Directory.CreateDirectory(_dir);
                var file = FileOf(run.Slot);
                if (_clock() >= st.NextPrune || (File.Exists(file) && new FileInfo(file).Length > MaxBytes)) Prune(run.Slot, st);
                File.AppendAllText(file, JsonSerializer.Serialize(run, Json) + "\n", new UTF8Encoding(false));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        }
    }

    /// <summary>The slot's runs, newest first.</summary>
    /// <param name="checkId">Only this room check or recording.</param>
    /// <param name="before">Only runs that finished before this (for the next page).</param>
    public IReadOnlyList<RoomCheckRun> Query(int slot, int limit = 100, string? checkId = null, string? status = null, DateTimeOffset? before = null)
    {
        lock (_gate)
            return Read(slot).Where(r => (checkId == null || r.CheckId == checkId) && (status == null || r.Status == status) && (before == null || r.Finished < before))
                .Reverse().Take(Math.Clamp(limit, 1, MaxQuery)).ToList();
    }

    /// <summary>One run by its id, or null when it isn't kept (any more).</summary>
    public RoomCheckRun? Get(int slot, string id) { lock (_gate) return Read(slot).LastOrDefault(r => r.Id == id); }

    /// <summary>The slot's last <paramref name="days"/> days, oldest first, without the days on which nothing ran. A day belongs to the time zone given.</summary>
    public IReadOnlyList<RoomCheckDay> Days(int slot, int days, TimeZoneInfo zone)
    {
        DateOnly DayOf(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime);
        var first = DayOf(_clock()).AddDays(1 - Math.Clamp(days, 1, 366));
        List<RoomCheckRun> runs;
        lock (_gate) runs = Read(slot);
        return runs.GroupBy(r => DayOf(r.Finished)).Where(g => g.Key >= first).OrderBy(g => g.Key).Select(g =>
        {
            int green = g.Count(r => r.Status == RoomHealth.Green), red = g.Count(r => r.Status == RoomHealth.Red);
            var status = red > 0 ? RoomHealth.Red : green > 0 ? RoomHealth.Green : RoomHealth.Amber;
            var last = g.Last(r => r.Status == status);
            return new RoomCheckDay(g.Key, status, green, g.Count() - green - red, red, last.Name, last.Reason);
        }).ToList();
    }

    /// <summary>For each check and recording that ever ran in the slot: the latest run, and the latest that tested the room (green or red).</summary>
    public IReadOnlyList<(RoomCheckRun Latest, RoomCheckRun? Tested)> Latest(int slot) { lock (_gate) return State(slot).Last.Values.ToList(); }

    public (RoomCheckRun Latest, RoomCheckRun? Tested)? Latest(int slot, string kind, string id) { lock (_gate) return State(slot).Last.TryGetValue((kind, id), out var l) ? l : null; }

    /// <summary>Reads everything from disk again (after an import).</summary>
    public void Reload() { lock (_gate) _slots.Clear(); }

    private SlotState State(int slot)
    {
        if (_slots.TryGetValue(slot, out var st)) return st;
        _slots[slot] = st = new SlotState();
        foreach (var r in Read(slot)) Remember(st, r);
        return st;
    }

    private static void Remember(SlotState st, RoomCheckRun r)
    {
        var key = (r.Kind, r.CheckId);
        st.Last[key] = (r, r.Tested ? r : st.Last.TryGetValue(key, out var was) ? was.Tested : null);
        // Recordings come and go; forget the ones that ran longest ago.
        if (st.Last.Count > 200) st.Last.Remove(st.Last.MinBy(p => p.Value.Latest.Finished).Key);
    }

    private List<RoomCheckRun> Read(int slot)
    {
        var list = new List<RoomCheckRun>();
        var cutoff = Cutoff;
        try
        {
            if (!File.Exists(FileOf(slot))) return list;
            foreach (var line in File.ReadLines(FileOf(slot), Encoding.UTF8))
                try
                {
                    if (JsonSerializer.Deserialize<RoomCheckRun>(line, Json) is { CheckId.Length: > 0, Status: RoomHealth.Green or RoomHealth.Amber or RoomHealth.Red } r && r.Finished >= cutoff)
                        list.Add(r with { Slot = slot, Tests = r.Tests ?? [] });
                }
                catch (JsonException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Rewrites the file without what is too old, too much or unreadable (a line cut short by a crash). At most once a day, unless the file is full.</summary>
    private void Prune(int slot, SlotState st)
    {
        var file = FileOf(slot);
        st.NextPrune = _clock().AddDays(1);
        if (!File.Exists(file)) return;
        var full = new FileInfo(file).Length > MaxBytes;
        var lines = Read(slot).TakeLast(MaxRuns).Select(r => JsonSerializer.Serialize(r, Json)).ToList();
        if (full)
        {
            // Leave room, so a full file isn't rewritten on every run.
            var bytes = 0L;
            var keep = 0;
            for (var i = lines.Count - 1; i >= 0 && (bytes += Encoding.UTF8.GetByteCount(lines[i]) + 1) <= MaxBytes / 2; i--) keep++;
            lines = lines.TakeLast(keep).ToList();
        }
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, string.Concat(lines.Select(l => l + "\n")), new UTF8Encoding(false));
        File.Move(tmp, file, true);
    }
}
