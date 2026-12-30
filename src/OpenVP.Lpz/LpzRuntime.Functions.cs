using OpenVP.Core;

namespace OpenVP.Lpz;

public sealed partial class LpzRuntime : ISplusFunctionSource
{
    public IReadOnlyList<SplusFunction> GetSplusFunctions() => _modules.SelectMany(m => m.Functions).ToList();
}
