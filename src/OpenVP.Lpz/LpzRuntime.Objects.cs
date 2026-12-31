using OpenVP.Core.Inspection;

namespace OpenVP.Lpz;

public sealed partial class LpzRuntime : IProgramObjects
{
    /// <summary>The program's SIMPL+ modules, and the classes with static fields of the SIMPL# libraries they use.</summary>
    public IReadOnlyList<ProgramRoot> GetRoots() =>
        _modules.Select(m => m.Host.Root).DistinctBy(r => r.Name).Concat(ProgramTypes.Statics(_modulesFactory?.Assemblies ?? [])).ToList();

    public ShownValue? Describe(object value) => _modules.FirstOrDefault()?.Host.Describe(value);
}
