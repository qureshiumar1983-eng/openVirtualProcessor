using OpenVP.Lpz;

namespace OpenVP.Simpl;

public sealed partial class SimplRuntime
{
    /// <summary>
    /// What runs, for mutation testing (docs/mutation-testing.md): a symbol of the .smw, or, when it runs from the compiled program beside it, the compiled record
    /// with its pins as this runtime's handles. Changing the .smw does nothing to the latter.
    /// </summary>
    internal IEnumerable<(SmwSymbol Symbol, LogicSymbol? Logic, BinSymbol? Record)> RunningSymbols()
    {
        foreach (var n in _nodes)
            switch (n)
            {
                case PrimNode p: yield return (p.Symbol, p.Logic, null); break;
                case CompiledNode c: yield return (c.Symbol, LogicSymbolCatalog.ByLpzType(c.Bin.Type) ?? _primitiveOverrides.GetValueOrDefault(c.Bin.Type), c.Bin); break;
                case CompiledSplusNode s: yield return (s.Symbol, null, s.Bin); break;
                default: if (ReferenceEquals(_file.Symbols.GetValueOrDefault(n.Symbol.Handle), n.Symbol)) yield return (n.Symbol, null, null); break;
            }
    }

    internal SmwFile Source => _file;
    internal LpzPackage? Compiled => _compiled;
    internal bool IsConstantSignal(int handle) => handle <= 0 || handle < _constant.Length && _constant[handle];
    /// <summary>The name <see cref="Core.TraceEvent.Signal"/> has for it.</summary>
    internal string TraceNameOf(int handle) => _file.SignalName(handle);
    internal string NameOfSignal(int handle) => _borrowedNames.TryGetValue(handle, out var n) ? n.StartsWith("::", StringComparison.Ordinal) ? n[2..] : n : _file.SignalName(handle);
}
