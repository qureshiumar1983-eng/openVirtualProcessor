using OpenVP.Core.Inspection;

namespace OpenVP.Simpl;

public sealed partial class SimplRuntime : IProgramObjects
{
    /// <summary>The SIMPL+ modules run from the compiled program, and the classes with static fields of the SIMPL# libraries they use.</summary>
    public IReadOnlyList<ProgramRoot> GetRoots() =>
        _borrowedModules.Select(m => m.Root).DistinctBy(r => r.Name).Concat(ProgramTypes.Statics(_modules?.Assemblies ?? [])).ToList();

    public ShownValue? Describe(object value) => _borrowedModules.FirstOrDefault()?.Describe(value);
}
