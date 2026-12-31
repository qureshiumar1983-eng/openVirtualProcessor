namespace OpenVP.Core.Isolation;

/// <summary>Whether a path is really inside a folder, with <c>..</c> and every link on the way followed.</summary>
public static class Containment
{
    /// <summary>The path with its links followed. Throws <see cref="UnauthorizedAccessException"/> when that isn't inside <paramref name="root"/>.</summary>
    public static string Require(string root, string path)
    {
        var no = new UnauthorizedAccessException($"'{path}' is outside the folder of this throwaway processor.");
        string real, top;
        try { real = Follow(Path.GetFullPath(path)); top = Follow(Path.GetFullPath(root)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { throw no; }
        var rule = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return real.Equals(top, rule) || real.StartsWith(top + Path.DirectorySeparatorChar, rule) ? real : throw no;
    }

    /// <summary>Whether the path, with its links followed, is a port or another device of this computer, or an open file of a running program.</summary>
    public static bool IsDevice(string path)
    {
        try { path = Path.GetFullPath(path); return IsDeviceName(path) || IsDeviceName(Follow(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
    }

    private static bool IsDeviceName(string real)
    {
        if (OperatingSystem.IsWindows()) return real.StartsWith(@"\\.\", StringComparison.Ordinal) || real.StartsWith(@"\\?\", StringComparison.Ordinal);
        return real.StartsWith("/dev/", StringComparison.Ordinal) && real is not ("/dev/null" or "/dev/zero" or "/dev/random" or "/dev/urandom") || real.StartsWith("/proc/", StringComparison.Ordinal) && real.Contains("/fd", StringComparison.Ordinal);
    }

    private static string Follow(string full)
    {
        var links = 0;
        var at = Path.GetPathRoot(full)!;
        var rest = new Stack<string>(Parts(full[at.Length..]).Reverse());
        while (rest.TryPop(out var part))
        {
            if (part == ".") continue;
            if (part == "..") { at = Path.GetDirectoryName(at) ?? at; continue; }
            var next = Path.Combine(at, part);
            if (new FileInfo(next).LinkTarget is not { } target) { at = next; continue; }
            if (++links > 40) throw new IOException("Too many links.");
            if (Path.IsPathRooted(target)) { at = Path.GetPathRoot(target)!; target = target[at.Length..]; }
            foreach (var p in Parts(target).Reverse()) rest.Push(p);
        }
        return Path.TrimEndingDirectorySeparator(at);
    }

    private static string[] Parts(string p) => p.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
}
