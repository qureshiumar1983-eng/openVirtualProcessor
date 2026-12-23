using OpenVP.Core;

namespace OpenVP.Simpl;

// Which joins the program wires on a device, for the panel wiring check (PanelWiring).
public sealed partial class SimplRuntime : IPanelJoinSource
{
    ProgramJoinUse? IPanelJoinSource.PanelJoins(uint ipId)
    {
        var devices = _devices.Where(d => d.Registered && d.IpId == ipId).ToList();
        if (devices.Count == 0) return null;
        // What the program's logic reads and drives, from the file's wiring (every enabled symbol, devices included: a panel output wired
        // straight back to its input is an echo).
        var consumed = new HashSet<int>();
        var produced = new HashSet<int>();
        foreach (var s in _file.Symbols.Values.Where(s => !s.Disabled))
        {
            foreach (var h in s.Inputs) if (h > 0) consumed.Add(h);
            foreach (var h in s.Outputs) if (h > 0) produced.Add(h);
        }
        bool Constant(int h) => _file.SignalName(h) is "0" or "1";
        var joins = new List<ProgramJoin>();
        void Add(List<int> pins, int[] groups, bool fromDevice, uint so)
        {
            for (var pin = 1; pin <= pins.Count; pin++)
            {
                var h = pins[pin - 1];
                if (h <= 0 || (fromDevice && Constant(h))) continue;
                var (kind, join) = JoinOf(groups, pin);
                var live = fromDevice ? consumed.Contains(h) : produced.Contains(h) || Constant(h);
                joins.Add(new ProgramJoin(kind, join, so, fromDevice, "wiring", _file.SignalName(h), live));
            }
        }
        var objects = new HashSet<uint>();
        foreach (var d in devices)
        {
            Add(d.Symbol.Inputs, d.Symbol.InputGroups, false, 0);
            Add(d.Symbol.Outputs, d.Symbol.OutputGroups, true, 0);
            foreach (var so in d.SmartObjects.Values)
            {
                objects.Add(so.Id);
                Add(so.Symbol.Inputs, GroupsOf(so.Symbol, so.Symbol.Inputs, true), false, so.Id);
                Add(so.Symbol.Outputs, GroupsOf(so.Symbol, so.Symbol.Outputs, false), true, so.Id);
            }
        }
        var notes = new List<string>
        {
            "SIMPL Windows program: read from its wiring. Every join with a signal on the device symbol (and its smart objects) counts; a signal no logic reads or drives is flagged as going nowhere.",
        };
        if (devices.Any(d => d.Extenders.Count > 0))
            notes.Add("Joins on the device's extenders (reserved joins, toolbars) aren't listed from the wiring; feedback they have set is counted.");
        return new ProgramJoinUse(joins, objects, "high", notes);
    }

    /// <summary>A panel child's digital/analog/serial pin counts: its own, else from the kinds of its wired signals (as the node does).</summary>
    private int[] GroupsOf(SmwSymbol sym, List<int> pins, bool inputs)
    {
        if (sym.HasGroups) return inputs ? sym.InputGroups : sym.OutputGroups;
        var g = new int[3];
        foreach (var h in pins)
        {
            var k = h > 0 ? KindOf(h) : SigKind.Digital;
            var at = Math.Max((int)k, g[2] > 0 ? 2 : g[1] > 0 ? 1 : 0);
            g[at]++;
        }
        return g;
    }
}
