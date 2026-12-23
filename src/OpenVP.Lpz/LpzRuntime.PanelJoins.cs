using OpenVP.Core;

namespace OpenVP.Lpz;

// Which joins the compiled program wires on a device, for the panel wiring check (PanelWiring).
public sealed partial class LpzRuntime : IPanelJoinSource
{
    ProgramJoinUse? IPanelJoinSource.PanelJoins(uint ipId)
    {
        var devices = _devices.Where(d => d.IpId == ipId).ToList();
        if (devices.Count == 0) return null;
        var joins = new List<ProgramJoin>();
        void Add(BinSymbol sym, uint so)
        {
            var split = new JoinSplit(sym);
            for (var pin = 1; pin <= sym.Inputs.Length; pin++)
            {
                var k = split.InJoin(pin, so);
                if (HasFeedback(sym.Inputs[pin - 1], k.Kind)) joins.Add(new ProgramJoin(k.Kind, k.Join, so, false, "wiring", NameOf(sym.Inputs[pin - 1])));
            }
            for (var pin = 1; pin <= sym.Outputs.Length; pin++)
            {
                var k = split.OutJoin(pin);
                if (sym.Outputs[pin - 1] > 1) joins.Add(new ProgramJoin(k.Kind, k.Join, so, true, "wiring", NameOf(sym.Outputs[pin - 1])));
            }
        }
        var objects = new HashSet<uint>();
        foreach (var d in devices)
        {
            Add(d.Symbol, 0);
            foreach (var so in d.SmartObjects.Values) { objects.Add(so.Id); Add(so.Symbol, so.Id); }
        }
        var notes = new List<string>
        {
            "Compiled SIMPL Windows program: read from its compiled wiring. Every join with a signal on the device (and its smart objects) counts, whether or not logic beyond it uses the signal.",
        };
        if (devices.Any(d => d.Extenders.Count > 0))
            notes.Add("Joins on the device's extenders (reserved joins, toolbars) aren't listed from the wiring; feedback they have set is counted.");
        return new ProgramJoinUse(joins, objects, "high", notes);
    }
}
