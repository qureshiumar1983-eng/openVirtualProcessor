using OpenVP.Core;
using OpenVP.Core.Inspection;

namespace OpenVP.SimplSharpHost;

public sealed partial class SimplSharpRuntime : IProgramObjects
{
    private Func<object, ShownValue?>? _describe;

    /// <summary>The ControlSystem object (there from its constructor's end, so also while InitializeSystem hangs) and the program's classes with static fields.</summary>
    public IReadOnlyList<ProgramRoot> GetRoots()
    {
        var alc = _alc;
        if (alc == null) return [];
        var list = new List<ProgramRoot>();
        if (_controlSystem is { } cs) list.Add(new ProgramRoot("ControlSystem", "the program's ControlSystem object", cs));
        System.Reflection.Assembly[] loaded;
        try { loaded = alc.Assemblies.ToArray(); } catch (InvalidOperationException) { return list; } // unloading
        list.AddRange(ProgramTypes.Statics(loaded));
        return list;
    }

    public ShownValue? Describe(object value) =>
        (_describe ??= _bridge?.Assembly.GetType("OpenVP.SimplSharp.Shown")?.GetMethod("Describe")?.CreateDelegate<Func<object, ShownValue?>>())?.Invoke(value);
}
