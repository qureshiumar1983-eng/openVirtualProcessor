namespace OpenVP.Core.Rigs;

/// <summary>Where the files that a rig names come from. Both throw <see cref="RigException"/> with the reason when a file can't be had.</summary>
public interface IRigFiles
{
    /// <summary>The program's files, the program itself first, then what belongs with it (.sig, sidecars, .pdb).</summary>
    IReadOnlyList<(string Name, byte[] Data)> Program(string file);
    (string Name, byte[] Data) Panel(string file);
}

/// <summary>For a caller that may not read files on this computer and sent none.</summary>
public sealed class NoRigFiles : IRigFiles
{
    public static readonly NoRigFiles Instance = new();
    private static RigException No(string file) => new($"The rig needs the file {RigNames.Of(file)}. Send it with the rig, or load it first and leave \"file\" out.");
    public IReadOnlyList<(string Name, byte[] Data)> Program(string file) => throw No(file);
    public (string Name, byte[] Data) Panel(string file) => throw No(file);
}

/// <summary>Files on this computer, relative to the folder of the rig file. With no folder only full paths work.</summary>
public sealed class DiskRigFiles(string? folder) : IRigFiles
{
    private string Find(string file)
    {
        file = file.Trim();
        if (!Path.IsPathFullyQualified(file))
        {
            if (folder == null) throw new RigException($"{file} is relative, but the rig wasn't read from a file. Give the full path.");
            file = Path.GetFullPath(Path.Combine(folder, file));
        }
        return File.Exists(file) ? file : throw new RigException($"There's no file at {file}.");
    }

    private static byte[] Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new RigException($"Couldn't read {path}: {e.Message}"); }
    }

    public IReadOnlyList<(string Name, byte[] Data)> Program(string file) => ProgramSource.Companions(Find(file)).Select(f => (Path.GetFileName(f.Name), Read(f.Source))).ToList();
    public (string Name, byte[] Data) Panel(string file) { var p = Find(file); return (Path.GetFileName(p), Read(p)); }
}

/// <summary>Files that came with the rig, found by name; the folders in a rig's paths don't matter. Everything that isn't a panel project goes with the program.</summary>
public sealed class SentRigFiles(IReadOnlyList<(string Name, byte[] Data)> sent) : IRigFiles
{
    private static readonly string[] PanelTypes = [".vtz", ".c3p", ".ch5z", ".xml"];

    private (string Name, byte[] Data) Find(string file)
    {
        var name = RigNames.Of(file);
        var at = sent.FirstOrDefault(f => string.Equals(RigNames.Of(f.Name), name, StringComparison.OrdinalIgnoreCase));
        return at.Data != null ? (RigNames.Of(at.Name), at.Data) : throw new RigException($"The rig needs the file {name}, which wasn't sent with it.");
    }

    public (string Name, byte[] Data) Panel(string file) => Find(file);

    public IReadOnlyList<(string Name, byte[] Data)> Program(string file)
    {
        var main = Find(file);
        var rest = sent.Select(f => (Name: RigNames.Of(f.Name), f.Data))
            .Where(f => !f.Name.Equals(main.Name, StringComparison.OrdinalIgnoreCase) && !PanelTypes.Contains(Path.GetExtension(f.Name).ToLowerInvariant()) && !f.Name.EndsWith(".openvp-sg.json", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // The loader looks for the signal names under the program's own name; copies get renamed.
        var sigs = rest.Where(f => f.Name.EndsWith(".sig", StringComparison.OrdinalIgnoreCase)).ToList();
        if (main.Name.EndsWith(".lpz", StringComparison.OrdinalIgnoreCase) && sigs.Count == 1)
            rest = rest.Select(f => f == sigs[0] ? (Path.ChangeExtension(main.Name, ".sig"), f.Data) : f).ToList();
        return [main, .. rest];
    }
}

internal static class RigNames
{
    /// <summary>The file name at the end of a path from any system.</summary>
    public static string Of(string file) => Path.GetFileName((file ?? "").Trim().Replace('\\', '/'));
}
