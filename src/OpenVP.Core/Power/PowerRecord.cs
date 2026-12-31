using System.Text.Json;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Power;

/// <summary>
/// The runs on disk, twice: <c>power/runs.json</c> and a second copy of the last good one, because it says which devices are without power. With a run that owes a device its power
/// it keeps how that device is switched on, so that this doesn't depend on the slot's files. A password is never in it, only in the secret store.
/// </summary>
internal sealed class PowerRecord(string dataDirectory)
{
    private sealed class Shape { public List<PowerRun?>? Runs { get; set; } public Dictionary<string, PowerDevice?>? How { get; set; } }

    /// <param name="Second">The first file couldn't be read, so this is the second copy.</param>
    /// <param name="Lost">Neither can be read.</param>
    public sealed record Loaded(List<PowerRun> Runs, Dictionary<string, PowerDevice> How, bool Second = false, bool Lost = false);

    public string File { get; } = Path.Combine(dataDirectory, "power", "runs.json");
    public string Copy { get; } = Path.Combine(dataDirectory, "power", "runs.copy.json");

    public Loaded Load()
    {
        if (!System.IO.File.Exists(File) && !System.IO.File.Exists(Copy)) return new([], []);
        if (Read(File) is { } first) return first;
        PutAside(File, copy: true);
        return Read(Copy) is { } second ? second with { Second = true } : new([], [], Lost: true);
    }

    private static Loaded? Read(string file)
    {
        try
        {
            if (JsonSerializer.Deserialize<Shape>(System.IO.File.ReadAllText(file), IntegrationFiles.Json) is not { Runs: { } runs } f) return null;
            // One that says nothing about its device: something is lost.
            if (runs.Any(r => r is not { Id: not null, DeviceId: not null, Device: not null, Phase: not null, By: not null })) return null;
            var how = new Dictionary<string, PowerDevice>();
            foreach (var (id, d) in f.How ?? []) if (d != null) try { how[id] = d.Checked(); } catch (ArgumentException) { /* then the slot's own file has to say it */ }
            return new(runs.OfType<PowerRun>().ToList(), how);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Throws when the first file can't be written.</summary>
    public void Save(IReadOnlyList<PowerRun> runs, IReadOnlyDictionary<string, PowerDevice> how)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Shape { Runs = [.. runs], How = how.Count == 0 ? null : how.ToDictionary(h => h.Key, h => (PowerDevice?)h.Value) }, IntegrationFiles.Json);
        Write(File, bytes);
        try { Write(Copy, bytes); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the first one counts */ }
    }

    // On the disk itself before it counts: the next thing that happens is that some power goes.
    private static void Write(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { s.Write(bytes); s.Flush(flushToDisk: true); }
        if (!OperatingSystem.IsWindows()) System.IO.File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        System.IO.File.Move(tmp, file, true);
    }

    /// <summary>Starts a new record after a person has looked. The unreadable files stay next to it.</summary>
    public void StartOver() { PutAside(File, copy: false); PutAside(Copy, copy: false); Save([], new Dictionary<string, PowerDevice>()); }

    private static void PutAside(string file, bool copy)
    {
        try
        {
            if (!System.IO.File.Exists(file)) return;
            if (copy) System.IO.File.Copy(file, file + ".bad", true); else System.IO.File.Move(file, $"{file}.{DateTime.UtcNow:yyyyMMddHHmmss}.bad", true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
