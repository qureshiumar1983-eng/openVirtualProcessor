using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Security;

namespace OpenVP.Core.Commissioning;

/// <summary>A file per slot in <c>data/history/commissioning</c>, so an export with history has it and Git doesn't.</summary>
internal sealed class CommissioningStore(string dataDirectory)
{
    private const long MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly string _dir = Path.Combine(dataDirectory, "history", "commissioning");

    private readonly HumanMarks _marks = HumanMarks.Open(dataDirectory);

    private string FileOf(int slot) => Path.Combine(_dir, $"slot{slot:00}.json");

    /// <summary>The slot's file, or an empty one. One that can't be read is kept as <c>.bad</c>, and the problem says so.</summary>
    public (CommissioningFile File, string? Problem) Load(int slot)
    {
        var path = FileOf(slot);
        try
        {
            if (!File.Exists(path)) return (new(), null);
            if (new FileInfo(path).Length > MaxBytes) throw new JsonException("It is too big.");
            var text = _marks.Check(MarkedFile.Commissioning, slot, File.ReadAllText(path), out var dropped);
            return (Clean(JsonSerializer.Deserialize<CommissioningFile>(text, Json) ?? throw new JsonException("It is empty.")),
                dropped == 0 ? null : "The commissioning of this room came with an import, so its sign-offs and what was confirmed or seen there don't count here. Look at it again: start commissioning the room.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return (new(), $"The saved commissioning couldn't be read, so it starts again. The old file is kept as {Path.GetFileName(path)}.bad.");
        }
    }

    /// <summary>A file may come from anywhere: nothing missing, nothing endless.</summary>
    private static CommissioningFile Clean(CommissioningFile f)
    {
        static bool Prog(CommissionedProgram? p) => p is { Name: not null, Sha256.Length: > 0 };
        f.Nights = Math.Clamp(f.Nights, 1, CommissioningService.MaxNights);
        f.Manual = f.Manual?.Where(m => m is { Id.Length: > 0, Title.Length: > 0 }).DistinctBy(m => m.Id).Take(CommissioningService.MaxManual).ToList();
        f.Proofs = (f.Proofs ?? new()).Where(p => p != null && Prog(p.Program)).TakeLast(CommissioningService.MaxPrograms).ToList();
        foreach (var p in f.Proofs)
        {
            p.Pressed = (p.Pressed ?? new()).Take(CommissioningService.MaxPressed).ToDictionary(x => x.Key, x => x.Value);
            p.Devices = (p.Devices ?? new()).Where(d => d.Value is { Name: not null, Target: not null }).Take(DeviceWatches.MaxPerSlot * 2).ToDictionary(d => d.Key, d => d.Value);
            if (p.Drill is { } d) { d.By ??= ""; d.Text ??= ""; d.Notes = (d.Notes ?? new()).Where(n => n != null).Take(20).ToList(); }
        }
        f.Decisions = (f.Decisions ?? new()).Where(d => d.Value is { Kind: CommissioningState.Confirmed or CommissioningState.Waived, Name: not null, Note: not null, By: not null, Covers: not null } v && Prog(v.Program))
            .ToDictionary(d => d.Key, d => d.Value);
        f.SignOffs = (f.SignOffs ?? new()).Where(s => s is { Id.Length: > 0, Name: not null, By: not null, Room: not null, Items: not null } && Prog(s.Program)
            && s.Items.All(i => i is { Id: not null, Title: not null, State: not null, Text: not null, Missing: not null, Evidence: not null })).TakeLast(CommissioningService.MaxSignOffs).ToList();
        return f;
    }

    /// <summary>Returns why it couldn't be saved, or null.</summary>
    public string? Save(int slot, CommissioningFile f)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            var tmp = FileOf(slot) + ".tmp";
            File.WriteAllText(tmp, _marks.Sign(MarkedFile.Commissioning, slot, JsonSerializer.Serialize(f, Json)), new UTF8Encoding(false));
            // It has people's names in it.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, FileOf(slot), true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }
}
