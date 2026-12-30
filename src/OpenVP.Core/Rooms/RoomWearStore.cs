using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Rooms;

/// <summary>The last known value of something, and when it was last known.</summary>
internal sealed class WearSeen { public string? Value { get; set; } public DateTimeOffset At { get; set; } }

/// <summary>A counter's setting: what a person set it to, what had been counted then, and the service life.</summary>
internal sealed class WearSetting
{
    public double? Set { get; set; }
    public double At { get; set; }
    public DateTimeOffset? SetAt { get; set; }
    public string? SetBy { get; set; }
    public double? Limit { get; set; }
    public bool Told { get; set; }
    public double Value(double counted) => Set is { } s ? s + Math.Max(0, counted - At) : counted;
    public bool Due(double counted) => Limit is { } l && Value(counted) >= l;
}

internal sealed class WearDevice
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    public WearTally Total { get; set; } = new();
    /// <summary>power, position, error, offline, silent.</summary>
    public Dictionary<string, WearSeen> Last { get; set; } = new();
    public bool HadPower { get; set; }
    public bool HadPosition { get; set; }
    public WearSetting Hours { get; set; } = new();
    public WearSetting Movements { get; set; } = new();
}

/// <summary>Everything kept for a slot except the past days.</summary>
internal sealed class WearFile
{
    public DateTimeOffset? Since { get; set; }
    /// <summary>The room model's revision the last values were read with: with another one, they may mean something else.</summary>
    public long Revision { get; set; }
    public DateOnly Today { get; set; }
    public double Watched { get; set; }
    public Dictionary<string, WearTally> TodayDevices { get; set; } = new();
    public Dictionary<string, WearDevice> Devices { get; set; } = new();
    public List<WearFault> Faults { get; set; } = new();

    public WearDay Day() => new(Today, Watched, TodayDevices.Where(p => !p.Value.Empty).ToDictionary(p => p.Key, p => p.Value.Copy()));
}

/// <summary>
/// The counts on disk, in <c>history/wear</c> in the data folder: <c>slot01.json</c> (totals, settings, today, faults), replaced as a whole, and
/// <c>slot01-days.jsonl</c>, a line per finished day, kept for <see cref="KeepDays"/> days.
/// </summary>
internal sealed class RoomWearStore(string dataDirectory)
{
    public const int KeepDays = 400, MaxFaults = 500, MaxDevices = 200, MaxSources = 64;
    private const long MaxBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    private readonly string _dir = Path.Combine(dataDirectory, "history", "wear");

    private string StateOf(int slot) => Path.Combine(_dir, $"slot{slot:00}.json");
    private string DaysOf(int slot) => Path.Combine(_dir, $"slot{slot:00}-days.jsonl");

    /// <summary>The slot's file, or an empty one. One that can't be read is kept as <c>.bad</c>, and the problem says so.</summary>
    public (WearFile File, string? Problem) Load(int slot)
    {
        var path = StateOf(slot);
        try
        {
            if (!File.Exists(path)) return (new(), null);
            if (new FileInfo(path).Length > MaxBytes) throw new JsonException("it is too big");
            return (Clean(JsonSerializer.Deserialize<WearFile>(File.ReadAllText(path), Json) ?? throw new JsonException("it is empty")), null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return (new(), $"The saved history and wear couldn't be read, so its totals start again: {e.Message} The old file is kept as {Path.GetFileName(path)}.bad.");
        }
    }

    private static WearFile Clean(WearFile f)
    {
        f.Watched = double.IsFinite(f.Watched) ? Math.Clamp(f.Watched, 0, 90_000) : 0;
        f.TodayDevices = (f.TodayDevices ?? new()).Where(p => p.Value != null).Take(MaxDevices).ToDictionary(p => p.Key, p => p.Value.Clean());
        f.Devices = (f.Devices ?? new()).Where(p => p.Value != null).Take(MaxDevices).ToDictionary(p => p.Key, p => p.Value);
        foreach (var (id, d) in f.Devices)
        {
            d.Name = Short(d.Name) ?? id; d.Kind = Short(d.Kind) ?? RoomKinds.Other;
            d.Total = (d.Total ?? new()).Clean();
            d.Last = (d.Last ?? new()).Where(p => p.Value != null).Take(10).ToDictionary(p => p.Key, p => p.Value);
            d.Hours ??= new(); d.Movements ??= new();
            foreach (var s in new[] { d.Hours, d.Movements }) { if (s.Limit <= 0) s.Limit = null; if (s.Set < 0) s.Set = null; s.SetBy = Short(s.SetBy); }
        }
        f.Faults = (f.Faults ?? new()).Where(x => x is { Device: not null, Kind: WearFault.Error or WearFault.Offline or WearFault.Silent }).TakeLast(MaxFaults).ToList();
        return f;
    }

    private static string? Short(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Length > 100 ? s[..100] : s;

    /// <summary>Returns why it couldn't be saved, or null.</summary>
    public string? Save(int slot, WearFile f)
    {
        try { Directory.CreateDirectory(_dir); Replace(StateOf(slot), JsonSerializer.Serialize(f, Json)); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    private static void Replace(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    public string? AppendDay(int slot, WearDay day)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            var path = DaysOf(slot);
            var oldest = day.Date.AddDays(-KeepDays);
            var kept = Days(slot);
            // A line cut short by a crash has no line break; what follows must not be lost with it.
            var broken = File.Exists(path) && EndsMidLine(path);
            if (kept.Count > 0 && kept[0].Date < oldest.AddDays(-30) || File.Exists(path) && new FileInfo(path).Length > MaxBytes / 2)
                Replace(path, string.Concat(kept.Where(d => d.Date >= oldest).Select(Line)));
            else if (broken) File.AppendAllText(path, "\n");
            File.AppendAllText(path, Line(day), new UTF8Encoding(false));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    private static string Line(WearDay d) => JsonSerializer.Serialize(d, Json) + "\n";

    private static bool EndsMidLine(string path)
    {
        using var f = File.OpenRead(path);
        if (f.Length == 0) return false;
        f.Seek(-1, SeekOrigin.End);
        return f.ReadByte() != '\n';
    }

    /// <summary>The finished days, oldest first. A day that was written twice (OpenVP was cut off in between) counts once, the fuller one.</summary>
    public IReadOnlyList<WearDay> Days(int slot)
    {
        var res = new SortedDictionary<DateOnly, WearDay>();
        try
        {
            if (!File.Exists(DaysOf(slot))) return [];
            foreach (var line in File.ReadLines(DaysOf(slot), Encoding.UTF8))
                try
                {
                    if (JsonSerializer.Deserialize<WearDay>(line, Json) is not { } d || d.Date == default) continue;
                    d = new WearDay(d.Date, double.IsFinite(d.WatchedSeconds) ? Math.Clamp(d.WatchedSeconds, 0, 90_000) : 0,
                        (d.Devices ?? new Dictionary<string, WearTally>()).Where(p => p.Value != null).Take(MaxDevices).ToDictionary(p => p.Key, p => p.Value.Clean()));
                    if (!res.TryGetValue(d.Date, out var had) || d.WatchedSeconds > had.WatchedSeconds) res[d.Date] = d;
                }
                catch (Exception e) when (e is JsonException or NotSupportedException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return res.Values.ToList();
    }
}
