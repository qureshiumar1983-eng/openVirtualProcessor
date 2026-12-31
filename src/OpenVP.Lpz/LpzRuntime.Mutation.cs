using OpenVP.Core;

namespace OpenVP.Lpz;

public sealed partial class LpzRuntime
{
    /// <summary>The records that run (a type OpenVP doesn't know has none), with the logic symbol each is, for mutation testing (docs/mutation-testing.md).</summary>
    public IEnumerable<(BinSymbol Record, LogicSymbol? Logic)> RunningRecords => _nodes.Select(n => (n.Symbol, n is LogicNode ? LogicOf(n.Symbol.Type) : null));

    private LogicSymbol? LogicOf(int type) => LogicSymbolCatalog.ByLpzType(type) ?? _primitiveOverrides?.GetValueOrDefault(type);

    public string SignalName(int signal) => PinName(signal);
    public SigKind SignalKind(int signal) => KindOf(signal);
}
