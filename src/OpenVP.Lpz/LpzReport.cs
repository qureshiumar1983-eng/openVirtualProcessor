using System.Text;

namespace OpenVP.Lpz;

/// <summary>Human-readable summary of a compiled program and how much of it OpenVP can run.</summary>
public static class LpzReport
{
    public static string Build(LpzPackage pkg, SigTable? sig = null)
    {
        var sb = new StringBuilder();
        var logic = pkg.Logic;
        sb.AppendLine($"Program:   {pkg.ProgramName}");
        sb.AppendLine($"ID tag:    {pkg.ProgramIdTag}");
        sb.AppendLine($"Target:    {pkg.Target}   compiled {pkg.Boot.GetValueOrDefault("CompileDateTime")} with {pkg.Boot.GetValueOrDefault("SourceEnvironmentVersion")}");
        sb.AppendLine($"Logic:     {logic.Symbols.Count} compiled symbols (boot.bt says {pkg.Boot.GetValueOrDefault("NumberSymbols")}), " +
                      $"signals up to #{logic.MaxSignal} (boot.bt says {pkg.Boot.GetValueOrDefault("NumberSignals")})");
        sb.AppendLine($"IP table:  {string.Join(", ", pkg.IpTable.Select(e => e.IpId.ToString("X2")))}");
        sb.AppendLine($"SIMPL+ / SIMPL# assemblies: {pkg.SplusModules.Count}");
        sb.AppendLine($"Source archive inside: {(pkg.SourceArchive != null ? "yes" : "no")}");
        if (sig != null) sb.AppendLine($"Signal names (.sig): {sig.Entries.Count}");

        var byType = logic.Symbols.GroupBy(s => s.Type).OrderByDescending(g => g.Count()).ToList();
        var runnable = logic.Symbols.Count(s => PrimitiveCatalog.Known.TryGetValue(s.Type, out var k) && k.Implemented);
        sb.AppendLine();
        sb.AppendLine($"Runnable today: {runnable} of {logic.Symbols.Count} symbols ({100.0 * runnable / Math.Max(1, logic.Symbols.Count):0.#}%)");
        sb.AppendLine();
        var names = sig ?? pkg.Signals;
        var named = SourceSymbols.Identify(pkg, names, t => t >= 0 && t != 31 && !(PrimitiveCatalog.Known.TryGetValue(t, out var k) && k.Implemented));
        var byNamedType = named.Where(u => !u.Inside).ToLookup(u => u.Type);
        sb.AppendLine("Type   Count  Status          Working name");
        foreach (var g in byType)
        {
            PrimitiveCatalog.Known.TryGetValue(g.Key, out var info);
            var name = info?.Name ?? (byNamedType[g.Key].FirstOrDefault() is { } u ? $"{u.Name} (SmC {u.Code}, from the program's source)" : null);
            var status = info == null ? name == null ? "unidentified" : "not supported" : info.Implemented ? "runs" : "identified";
            sb.AppendLine($"{g.Key,5}  {g.Count(),5}  {status,-14}  {name}");
        }

        var notRunning = byType.Where(g => g.Key >= 0 && g.Key != 31 && g.Key != -48 && !(PrimitiveCatalog.Known.TryGetValue(g.Key, out var k) && k.Implemented)).ToList();
        if (named.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Not supported yet, as the program's source names them (pin numbers are the symbol's own):");
            foreach (var u in named.OrderBy(u => u.Type).ThenBy(u => u.Path, StringComparer.Ordinal))
            {
                sb.AppendLine($"  type {u.Type} at {u.Path}: {(u.Inside ? "inside " : "")}{u.Name} (SmC {u.Code})");
                foreach (var p in u.Inputs) sb.AppendLine($"      in  {p.Pin,3}  {p.Kind,-7}  {p.Signal}");
                foreach (var p in u.Outputs) sb.AppendLine($"      out {p.Pin,3}  {p.Kind,-7}  {p.Signal}");
            }
        }
        else if (notRunning.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(pkg.SourceText == null
                ? "To name the unsupported types, put the program's .smw (and .sig) next to the .lpz, or compile with the source archive included."
                : names == null
                    ? "To name the unsupported types, put the program's .sig next to the .lpz: symbols are paired by signal name."
                    : "The program's source doesn't show which symbols the unsupported types are (none of them drives a named signal).");
        }
        return sb.ToString();
    }
}
