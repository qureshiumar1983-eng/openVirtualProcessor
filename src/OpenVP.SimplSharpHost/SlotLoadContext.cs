using System.Reflection;
using OpenVP.Core;
using System.Runtime.Loader;

namespace OpenVP.SimplSharpHost;

/// <summary>
/// One load context per SIMPL# slot. The program, its own dependencies, the API shim and the facades
/// all load here, so each slot gets its own statics and can be unloaded on stop. OpenVP.Core is shared
/// with the host so devices and the IP table are visible to the panel servers.
/// </summary>
internal sealed class SlotLoadContext : AssemblyLoadContext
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

        var programPath = Path.Combine(_programDir, simple + ".dll");
        // From memory, so the program's files stay unlocked and can be replaced by a reload (Windows).
        if (File.Exists(programPath)) return LoadWithSymbols(programPath);

        if (LooksLikeCrestron(simple)) Unresolved.Add(simple);
        return null; // framework assemblies come from the default context
    }

    /// <summary>Program assemblies whose plain .NET file and network calls were pointed at OpenVP, with how many calls.</summary>
    public List<(string Assembly, int Calls)> Rewritten { get; } = new();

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
        if (SystemCallRewriter.TryRewrite(dll, pdb, out var newDll, out var newPdb, out var calls))
        {
            dll = newDll!;
            pdb = newPdb ?? pdb;
            lock (Rewritten) Rewritten.Add((Path.GetFileName(dllPath), calls));
            OnRewritten?.Invoke(Path.GetFileName(dllPath), calls);
        }
        return pdb != null ? LoadFromStream(new MemoryStream(dll), new MemoryStream(pdb)) : LoadFromStream(new MemoryStream(dll));
    }

    private bool IsShimAssembly(string simple) =>
        simple == "OpenVP.SimplSharp" || LooksLikeCrestron(simple);

    internal static bool LooksLikeCrestron(string simple) =>
        simple.StartsWith("SimplSharp", StringComparison.OrdinalIgnoreCase) ||
        simple.StartsWith("Crestron", StringComparison.OrdinalIgnoreCase);
}
