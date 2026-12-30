using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVP.Core.Reports;

/// <summary>
/// The evidence of the last runs on disk, <c>data/reports/slot01/&lt;id&gt;.json</c>: a line with the <see cref="ReportInfo"/>, then a line with all of it. Each slot keeps
/// its newest <see cref="MaxPerSlot"/> and at most about <see cref="MaxBytesPerSlot"/>. A file that can't be read counts as gone.
/// </summary>
public sealed class ReportStore(string dataDirectory)
{
    public const int MaxPerSlot = 50, MaxFileBytes = 32 * 1024 * 1024;
    public const long MaxBytesPerSlot = 100L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly string _root = Path.Combine(dataDirectory, "reports");
    private readonly object _gate = new();

    private string DirOf(int slot) => Path.Combine(_root, $"slot{slot:00}");

    /// <summary>Ids are 12 hex digits; anything else never gets near a path.</summary>
    public static bool IsId(string? id) => id is { Length: 12 } && id.All(char.IsAsciiHexDigitLower);

    /// <summary>Keeps a report and drops the oldest ones over the limit. Returns why it couldn't be kept, or null.</summary>
    public string? Save(EvidenceReport r)
    {
        if (!IsId(r.Id)) throw new ArgumentException("A report needs an id of 12 hex digits.");
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r.ToInfo(), Json) + "\n" + JsonSerializer.Serialize(r, Json) + "\n");
            if (bytes.Length > MaxFileBytes) return "it is too large.";
            lock (_gate)
            {
                var dir = DirOf(r.Slot);
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, r.Id + ".json");
                var tmp = file + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                // It has log lines and what devices sent; other accounts on the computer have no business in it.
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmp, file, true);
                Prune(dir, file);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }

    /// <summary>The slot's reports, newest first.</summary>
    public IReadOnlyList<ReportInfo> List(int slot)
    {
        var list = new List<ReportInfo>();
        lock (_gate)
            foreach (var f in Files(DirOf(slot)))
                if (Read<ReportInfo>(f.FullName, 0) is { } i && IsId(i.Id) && f.Name == i.Id + ".json") list.Add(i with { Slot = slot });
        return list.OrderByDescending(i => i.Finished).ToList();
    }

    public EvidenceReport? Get(int slot, string id)
    {
        if (!IsId(id)) return null;
        lock (_gate) return Read<EvidenceReport>(Path.Combine(DirOf(slot), id + ".json"), 1) is { } r && r.Id == id ? r with { Slot = slot } : null;
    }

    private static T? Read<T>(string file, int line) where T : class
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > MaxFileBytes) return null;
            return File.ReadLines(file, Encoding.UTF8).Skip(line).FirstOrDefault() is { Length: > 0 } text ? JsonSerializer.Deserialize<T>(text, Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static FileInfo[] Files(string dir)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*.json") : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void Prune(string dir, string keep)
    {
        var (count, bytes) = (0, 0L);
        foreach (var f in Files(dir).OrderByDescending(f => f.FullName == keep).ThenByDescending(f => f.LastWriteTimeUtc))
            if (++count > MaxPerSlot || (bytes += f.Length) > MaxBytesPerSlot)
                try { f.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
        foreach (var t in Directory.GetFiles(dir, "*.tmp")) // left by a crash; ours has been moved
            try { File.Delete(t); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
