namespace OpenVP.Core;

/// <summary>A smart-object (contract) join of a panel and its value now.</summary>
/// <param name="Signal">The join's debugger name: <c>IPIDA4.in.so3.d1</c> (feedback to the panel) or <c>IPIDA4.out.so3.d1</c> (a press from it).</param>
/// <param name="Contract">The name the CH5 page uses, with the contract's name first (<c>Sunlife_Waterloo.PresentInputs.aSource[0].Name</c>), or null when no contract names it.</param>
public sealed record ContractJoin(string Signal, string? Contract, uint IpId, bool Event, JoinKey Key, object Value);

/// <summary>
/// Lists the smart-object joins of a slot's panels, named by the panel's CH5 contract where its project has one.
/// Every join a contract declares is listed (with its default value until the program or panel sets it), as are
/// smart-object joins the program set that no contract names, so a program's smart objects are visible even
/// without a CH5 project.
/// </summary>
public static class ContractSignals
{
    public static IReadOnlyList<ContractJoin> List(ProgramSlot slot, Ch5Panels? ch5)
    {
        var list = new List<ContractJoin>();
        foreach (var d in slot.Devices.OrderBy(d => d.IpId))
        {
            var contract = ch5?.Contract(slot.Number, d.IpId);
            var fb = d.FeedbackSnapshot();
            var inp = d.InputSnapshot();
            var seen = new HashSet<(bool, JoinKey)>();
            string? Named(string? n) => n == null ? null : contract!.Name.Length > 0 ? contract.Name + "." + n : n;
            void Add(bool isEvent, JoinKey k, string? name)
            {
                if (!seen.Add((isEvent, k))) return;
                var v = isEvent ? inp.GetValueOrDefault(k) : fb.GetValueOrDefault(k);
                list.Add(new ContractJoin($"IPID{d.IpId:X2}.{(isEvent ? "out" : "in")}.{k}", Named(name), d.IpId, isEvent, k, v ?? SigValue.Default(k.Kind)));
            }
            if (contract != null)
                foreach (var s in contract.Signals.Where(s => s.Key.SmartObject != 0).OrderBy(s => s.Key.SmartObject).ThenBy(s => s.Event).ThenBy(s => s.Key.Kind).ThenBy(s => s.Key.Join))
                    Add(s.Event, s.Key, s.Name);
            foreach (var k in fb.Keys.Where(k => k.SmartObject != 0).OrderBy(k => k.SmartObject).ThenBy(k => k.Kind).ThenBy(k => k.Join))
                Add(false, k, contract?.NameOf(k, false));
            foreach (var k in inp.Keys.Where(k => k.SmartObject != 0).OrderBy(k => k.SmartObject).ThenBy(k => k.Kind).ThenBy(k => k.Join))
                Add(true, k, contract?.NameOf(k, true));
        }
        return list;
    }

    /// <summary>The CH5 project's contract joins as text, for a panel description: one line per signal with its value.</summary>
    public static string Describe(ProgramSlot slot, Ch5Panels ch5, uint ipId)
    {
        var contract = ch5.Contract(slot.Number, ipId);
        var joins = List(slot, ch5).Where(j => j.IpId == ipId).ToList();
        if (contract == null && joins.Count == 0) return "";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(contract != null
            ? $"Contract \"{contract.Name}\" ({contract.Signals.Count} signals){(slot.FindDevice(ipId) == null ? $"; the program has no device at IP ID {ipId:X2}, so nothing reaches it" : "")}:"
            : "Smart-object joins (the project has no contract.cse2j to name them):");
        foreach (var g in new[] { (false, "States (program -> panel)"), (true, "Events (panel -> program)") })
        {
            var part = joins.Where(j => j.Event == g.Item1).ToList();
            if (part.Count == 0) continue;
            sb.AppendLine("  " + g.Item2 + ":");
            foreach (var j in part)
                sb.AppendLine($"    {j.Contract ?? "(unnamed)"} = {Show(j.Value)}   [{j.Signal}]");
        }
        return sb.ToString().TrimEnd();
    }

    private static string Show(object v) => v switch
    {
        bool b => b ? "on" : "off",
        string s => System.Text.Json.JsonSerializer.Serialize(s),
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? ""
    };
}
