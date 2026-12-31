using System.Reflection;
using OpenVP.Core;
using System.Runtime.Loader;

namespace OpenVP.SimplSharpHost;

/// <summary>
/// One load context per SIMPL# slot. The program, its own dependencies, the API shim and the facades
/// all load here, so each slot gets its own statics and can be unloaded on stop. OpenVP.Core is shared
/// with the host so devices and the IP table are visible to the panel servers.
/// </summary>
internal sealed class SlotLoadContext : AssemblyLoadContext, IProgramAssemblyLoader
{
    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase) { "OpenVP.Core" };

    private readonly string _programDir;
    private readonly string _shimDir;

    public SlotLoadContext(int slot, string programDir, string shimDir)
        : base($"openvp-slot{slot:00}", isCollectible: true)
    {
        _programDir = programDir;
        _shimDir = shimDir;
    }

    /// <summary>Crestron assembly names a program asked for that no facade covered.</summary>
    public List<string> Unresolved { get; } = new();

    protected override Assembly? Load(AssemblyName name)
    {
        var simple = name.Name ?? string.Empty;
        if (Shared.Contains(simple)) return null; // use the host's copy

        // The shim and facades win over anything the program shipped (a .cpz may include Crestron's DLLs).
        var shimPath = Path.Combine(_shimDir, simple + ".dll");
        if (IsShimAssembly(simple) && File.Exists(shimPath)) return LoadFromAssemblyPath(shimPath);

        // A .NET Framework program often ships packages that .NET 8 has built in (System.Memory, System.Text.Json, System.Buffers…).
        // Their Framework builds define their own copies of types such as Span<T>, so loading them beside the runtime's splits one
        // type into two; and an older copy can't stand in for the version the shim was built against. The runtime's copy wins
        // whenever it is at least the version asked for.
        if (RuntimeCovers(name)) return null;

        var programPath = Path.Combine(_programDir, simple + ".dll");
        // From memory, so the program's files stay unlocked and can be replaced by a reload (Windows).
        if (File.Exists(programPath)) return LoadWithSymbols(programPath);

        if (LooksLikeCrestron(simple)) Unresolved.Add(simple);
        SystemCallRewriter.NoteHostLibrary(Slot, simple);
        return null; // framework assemblies come from the default context
    }

    /// <summary>Program assemblies whose plain .NET file and network calls were pointed at OpenVP, with how many calls.</summary>
    public List<(string Assembly, int Calls)> Rewritten { get; } = new();

    /// <summary>The slot the program runs in, for <see cref="Processor.Isolated"/>.</summary>
    internal ProgramSlot? Slot { get; init; }

    /// <summary>Told about each assembly as it is rewritten (dependencies load later, when first used).</summary>
    public Action<string, int>? OnRewritten { get; set; }

    /// <summary>
    /// Load an assembly from memory together with its portable .pdb (if there is one), so stack traces name files and lines.
    /// Its plain .NET file and network calls are rewritten on the way in (<see cref="SystemCallRewriter"/>).
    /// </summary>
    internal Assembly LoadWithSymbols(string dllPath)
    {
        var dll = File.ReadAllBytes(dllPath);
        byte[]? pdb = null;
        var pdbPath = ProgramSymbols.Find(dllPath);
        if (pdbPath != null)
        {
            var bytes = File.ReadAllBytes(pdbPath);
            if (ProgramSymbols.IsPortable(bytes)) pdb = bytes;
        }
        if (SystemCallRewriter.TryRewrite(Slot, Path.GetFileName(dllPath), dll, pdb, out var newDll, out var newPdb, out var calls))
        {
            dll = newDll!;
            pdb = newPdb ?? pdb;
            lock (Rewritten) Rewritten.Add((Path.GetFileName(dllPath), calls));
            OnRewritten?.Invoke(Path.GetFileName(dllPath), calls);
        }
        return pdb != null ? LoadFromStream(new MemoryStream(dll), new MemoryStream(pdb)) : LoadFromStream(new MemoryStream(dll));
    }

    public string ProgramDirectory => _programDir;

    /// <summary>
    /// An assembly the program loads itself (<c>Assembly.Load(bytes)</c> and friends, through the shim's SystemCalls). It goes into a
    /// small context of its own that takes everything else from this slot, so loading the same plugin twice works as on .NET Framework,
    /// and Crestron's names and the program's own libraries resolve. Its plain .NET calls are rewritten as the program's are.
    /// </summary>
    public Assembly LoadProgramAssembly(byte[] dll, byte[]? pdb, string what)
    {
        if (pdb != null && !ProgramSymbols.IsPortable(pdb)) pdb = null;
        what = NameOf(dll) is { } named ? $"{named}.dll ({what})" : what;
        if (SystemCallRewriter.TryRewrite(Slot, what, dll, pdb, out var newDll, out var newPdb, out var calls))
        {
            dll = newDll!;
            pdb = newPdb ?? pdb;
            lock (Rewritten) Rewritten.Add((what, calls));
            OnRewritten?.Invoke(what, calls);
        }
        return LoadChild(this, dll, pdb);
    }

    /// <summary>Loads an assembly a program supplies into a context of its own that takes everything else from <paramref name="slot"/>.</summary>
    internal static Assembly LoadChild(AssemblyLoadContext slot, byte[] dll, byte[]? pdb)
    {
        var child = new ChildContext(slot);
        return pdb != null ? child.LoadFromStream(new MemoryStream(dll), new MemoryStream(pdb)) : child.LoadFromStream(new MemoryStream(dll));
    }

    internal static string? NameOf(byte[] dll)
    {
        try
        {
            using var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(dll));
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            return md.GetString(md.GetAssemblyDefinition().Name);
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { return null; }
    }

    private sealed class ChildContext(AssemblyLoadContext slot) : AssemblyLoadContext($"{slot.Name}-loaded", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            try { return slot.LoadFromAssemblyName(name); }
            catch (FileNotFoundException) { return null; }
        }
    }

    private static readonly string RuntimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Version?> RuntimeVersions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the shared framework has this assembly at the version asked for or later.</summary>
    internal static bool RuntimeCovers(AssemblyName name)
    {
        var simple = name.Name;
        if (string.IsNullOrEmpty(simple) || RuntimeDir.Length == 0) return false;
        var have = RuntimeVersions.GetOrAdd(simple, s =>
        {
            var path = Path.Combine(RuntimeDir, s + ".dll");
            try { return File.Exists(path) ? AssemblyName.GetAssemblyName(path).Version : null; }
            catch (BadImageFormatException) { return null; } // a native library
        });
        return have != null && (name.Version == null || have >= name.Version);
    }

    private bool IsShimAssembly(string simple) =>
        simple == "OpenVP.SimplSharp" || LooksLikeCrestron(simple);

    internal static bool LooksLikeCrestron(string simple) =>
        simple.StartsWith("SimplSharp", StringComparison.OrdinalIgnoreCase) ||
        simple.StartsWith("Crestron", StringComparison.OrdinalIgnoreCase);
}
