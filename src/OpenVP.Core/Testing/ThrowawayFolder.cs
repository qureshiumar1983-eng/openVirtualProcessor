namespace OpenVP.Core.Testing;

/// <summary>
/// The folders of throwaway processors, all in <c>throwaway</c> of the data folder: they hold copies of a slot's files, which can have passwords in them. Each has a
/// <c>.lock</c> file beside it that is held open while the folder is used and that the operating system lets go of when OpenVP ends, however it ends. So
/// <see cref="Sweep"/> at start-up can tell what a crash left from what another OpenVP on the same folder is using.
/// </summary>
public sealed class ThrowawayFolder : IDisposable
{
    private readonly FileStream? _lock;
    public string FullName { get; }

    private ThrowawayFolder(string folder, FileStream? held) { FullName = folder; _lock = held; }

    public static string RootOf(string dataDirectory) => Path.Combine(dataDirectory, "throwaway");

    /// <summary>A new, empty folder that only this account can read. Without a data folder (or one that can't be written to) it is a temporary one.</summary>
    public static ThrowawayFolder Create(string? dataDirectory)
    {
        if (dataDirectory != null)
            try
            {
                var root = RootOf(dataDirectory);
                Private(root);
                for (var i = 0; i < 5; i++)
                {
                    var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
                    try
                    {
                        // The lock first: a folder without one is left over.
                        var held = new FileStream(folder + ".lock", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                        Private(folder);
                        return new(folder, held);
                    }
                    catch (IOException) { } // a sweep looked at the lock just now
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        return new(Directory.CreateTempSubdirectory("openvp-throwaway").FullName, null);
    }

    private static void Private(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Deletes what an OpenVP that ended without cleaning up left behind. Leaves alone what is in use, by this or another OpenVP. Returns how many folders went.</summary>
    public static int Sweep(string dataDirectory)
    {
        var root = RootOf(dataDirectory);
        var gone = 0;
        try
        {
            if (!Directory.Exists(root) || new DirectoryInfo(root).LinkTarget != null) return 0;
            foreach (var folder in Directory.GetDirectories(root).Where(d => Guid.TryParseExact(Path.GetFileName(d), "N", out _)))
            {
                try
                {
                    using var held = new FileStream(folder + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    Directory.Delete(folder, true);
                    gone++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // in use
                Remove(folder + ".lock");
            }
            foreach (var l in Directory.GetFiles(root, "*.lock").Where(l => !Directory.Exists(l[..^5])))
            {
                // A lock without a folder: left over, unless it is a second old and its folder is just being made.
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(l) < TimeSpan.FromMinutes(1)) continue;
                try { using (new FileStream(l, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                Remove(l);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return gone;
    }

    private static void Remove(string file) { try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    /// <summary>Deletes the folder. What is still held open goes at the next start.</summary>
    public void Dispose()
    {
        var deleted = true;
        try { Directory.Delete(FullName, true); } catch (DirectoryNotFoundException) { } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { deleted = false; }
        _lock?.Dispose();
        if (_lock != null && deleted) Remove(FullName + ".lock");
    }
}
