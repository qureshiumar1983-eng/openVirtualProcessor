using System.Reflection;

namespace OpenVP.Core;

/// <summary>
/// Implemented by a SIMPL# slot's load context, so the API shim (which lives inside it) can load assemblies a program loads
/// itself at run time (<c>Assembly.Load(bytes)</c>, <c>Assembly.LoadFrom(path)</c>: plugins, drivers downloaded from a server)
/// into the slot, where Crestron's assembly names resolve, with the same treatment as the program's own assemblies.
/// </summary>
public interface IProgramAssemblyLoader
{
    /// <summary>Loads an assembly the program supplies. Each call gets a fresh copy, as on .NET Framework.</summary>
    Assembly LoadProgramAssembly(byte[] dll, byte[]? pdb, string what);

    /// <summary>The folder the program was loaded from (the slot's <c>app</c> folder).</summary>
    string ProgramDirectory { get; }
}
