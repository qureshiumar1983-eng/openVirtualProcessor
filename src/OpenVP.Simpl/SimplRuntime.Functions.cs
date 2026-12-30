using OpenVP.Core;

namespace OpenVP.Simpl;

public sealed partial class SimplRuntime : ISplusFunctionSource
{
    public IReadOnlyList<SplusFunction> GetSplusFunctions() => _borrowedModules.SelectMany(m => m.Functions).ToList();
}
