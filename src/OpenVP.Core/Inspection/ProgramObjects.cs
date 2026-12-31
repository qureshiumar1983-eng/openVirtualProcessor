using System.Reflection;

namespace OpenVP.Core.Inspection;

/// <summary>Where looking into a program starts: its control system, a SIMPL+ module, or the static fields of one class.</summary>
/// <param name="Name">Unique in the program, without a slash.</param>
/// <param name="What">In a few words what it is.</param>
/// <param name="Statics">Set instead of <paramref name="Value"/> for a class whose static fields are shown.</param>
public sealed record ProgramRoot(string Name, string What, object? Value, Type? Statics = null);

/// <summary>How one of OpenVP's own objects (a panel, a timer, a SIMPL+ signal) is shown, instead of its insides.</summary>
public sealed record ShownValue(string? Text, IReadOnlyList<(string Name, object? Value)>? Children = null);

/// <summary>Optional: a runtime whose program's objects can be looked at while it runs (see <see cref="ObjectReader"/>).</summary>
public interface IProgramObjects
{
    IReadOnlyList<ProgramRoot> GetRoots();

    /// <summary>What to show for an object of OpenVP's own classes, or null. May run on any thread, takes no lock and calls nothing a program can override.</summary>
    ShownValue? Describe(object value);
}

/// <summary>A SIMPL+ module sets one of its outputs.</summary>
/// <param name="Module">The module instance's place in the program.</param>
/// <param name="File">The module's compiled file.</param>
/// <param name="Line">The line of its SIMPL+ source it is at, when the module keeps track of it, else 0.</param>
public readonly record struct ModuleOutput(string Module, string File, int Line, string Signal, object Value);

/// <summary>Which classes are the program's own, and the ones among them with static fields.</summary>
public static class ProgramTypes
{
    public const int MaxStatics = 300;

    private static string NameOf(Type t) => t.Assembly.GetName().Name ?? "";

    /// <summary>.NET's own.</summary>
    public static bool IsFramework(Type t) =>
        NameOf(t) is var n && (n is "System" or "mscorlib" or "netstandard" or "WindowsBase" || n.StartsWith("System.", StringComparison.Ordinal) || n.StartsWith("Microsoft.", StringComparison.Ordinal));

    /// <summary>OpenVP's own: the engine, and its SIMPL# and SIMPL+ classes.</summary>
    public static bool IsOurs(Type t) => NameOf(t) is "openvp" or "OpenVP.Core" or "OpenVP.SimplSharp" or "OpenVP.Splus" or "OpenVP.SimplSharpHost" or "OpenVP.Lpz" or "OpenVP.Simpl" or "OpenVP.Panels" or "OpenVP.Server";

    public static bool IsProgram(Type t) => !IsFramework(t) && !IsOurs(t);

    /// <summary>The program's classes that keep something in static fields.</summary>
    public static IEnumerable<ProgramRoot> Statics(IEnumerable<Assembly> assemblies)
    {
        var n = 0;
        foreach (var a in assemblies)
        {
            Type?[] types;
            try { types = a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }
            catch (Exception) { continue; }
            foreach (var t in types.OfType<Type>().OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                if (t.ContainsGenericParameters || t.IsEnum || t.FullName is not { } name || name.Contains('<') || !IsProgram(t)) continue;
                bool any;
                try { any = ObjectReader.StaticFields(t).Any(); } catch (Exception) { continue; }
                if (!any) continue;
                yield return new ProgramRoot("static " + name.Replace('/', '_'), "static fields", null, t);
                if (++n == MaxStatics) yield break;
            }
        }
    }
}
