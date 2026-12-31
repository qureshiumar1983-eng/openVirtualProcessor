using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;

namespace OpenVP.Core.Problems;

/// <summary>
/// The reported problems on disk: <c>problems/slot01/&lt;id&gt;.json</c> in the data folder, a file each. A slot keeps at most <see cref="MaxPerSlot"/>; the oldest closed
/// ones go first. A file that can't be read is left alone and not listed. IDs from outside are only looked up, never made into a path. Safe to use from several threads.
/// </summary>
public sealed class ProblemReportStore(string dataDirectory)
{
    public const int MaxPerSlot = 200, MaxNotes = 100;
    private const int MaxFileBytes = 1024 * 1024;
    private static readonly Regex FileId = new(@"^[0-9a-f]{12}\z", RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly Dictionary<int, Dictionary<string, ProblemReport>> _slots = new();

    private string Folder(int slot) => Path.Combine(dataDirectory, "problems", $"slot{slot:00}");
    private string FileOf(ProblemReport r) => Path.Combine(Folder(r.Slot), r.Id + ".json");

    /// <summary>A slot's reports, newest first.</summary>
    /// <param name="status"><see cref="ProblemReport.Open"/>, <see cref="ProblemReport.Closed"/>, or null for all.</param>
    public IReadOnlyList<ProblemReport> List(int slot, string? status = null)
    {
        lock (_gate) return Of(slot).Values.Where(r => status == null || r.Status == status).OrderByDescending(r => r.Time).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
    }

    public ProblemReport? Get(int slot, string? id) { lock (_gate) return id != null && Of(slot).TryGetValue(id, out var r) ? r : null; }

    /// <summary>Saves a new report under an ID of its own. Throws IOException or UnauthorizedAccessException if it can't be written.</summary>
    public ProblemReport Add(ProblemReport report)
    {
        lock (_gate)
        {
            var all = Of(report.Slot);
            var r = report with { Id = FileId.IsMatch(report.Id) ? report.Id : SecurityFiles.NewId() };
            Write(r);
            all[r.Id] = r;
            foreach (var old in all.Values.Where(x => x.Id != r.Id).OrderBy(x => x.IsOpen).ThenBy(x => x.Time).Take(all.Count - MaxPerSlot).ToList())
            {
                try { File.Delete(FileOf(old)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                all.Remove(old.Id);
            }
            return r;
        }
    }

    /// <summary>Changes a report. Null when there is none with that ID; its ID and slot stay. Throws what <paramref name="change"/> throws, and like <see cref="Add"/>.</summary>
    public ProblemReport? Update(int slot, string? id, Func<ProblemReport, ProblemReport> change)
    {
        lock (_gate)
        {
            if (Get(slot, id) is not { } was) return null;
            var now = change(was) with { Id = was.Id, Slot = was.Slot };
            if (now == was) return was;
            Write(now);
            return Of(slot)[was.Id] = now;
        }
    }

    private void Write(ProblemReport r) => IntegrationFiles.Save(FileOf(r), r, ownerOnly: true);

    private Dictionary<string, ProblemReport> Of(int slot)
    {
        if (_slots.TryGetValue(slot, out var known)) return known;
        var all = new Dictionary<string, ProblemReport>(StringComparer.Ordinal);
        if (Directory.Exists(Folder(slot)))
            foreach (var f in Directory.EnumerateFiles(Folder(slot), "*.json"))
                if (Read(f, slot) is { } r) all[r.Id] = r;
        return _slots[slot] = all;
    }

    private static ProblemReport? Read(string path, int slot)
    {
        var id = Path.GetFileNameWithoutExtension(path);
        try
        {
            if (!FileId.IsMatch(id) || new FileInfo(path).Length > MaxFileBytes || JsonSerializer.Deserialize<ProblemReport>(File.ReadAllText(path), IntegrationFiles.Json) is not { } r) return null;
            // An edited file may say null where something belongs.
            return r with
            {
                Id = id, Slot = slot, Room = r.Room ?? $"Slot {slot}", By = r.By ?? "", Source = r.Source ?? "", State = r.State ?? "", Status = r.Status == ProblemReport.Closed ? ProblemReport.Closed : ProblemReport.Open,
                Faults = r.Faults?.Where(x => x?.Text != null).ToList() ?? [], Notes = r.Notes?.Where(x => x?.Text != null).ToList() ?? []
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}
