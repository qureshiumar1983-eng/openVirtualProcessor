using Mono.Cecil;
using Mono.Cecil.Cil;
using OpenVP.Core;

namespace OpenVP.SimplSharpHost;

// Which joins the program uses on a device, for the panel wiring check (PanelWiring).
public sealed partial class SimplSharpRuntime : IPanelJoinSource
{
    private PanelJoinScan.Result? _joinScan;

    ProgramJoinUse? IPanelJoinSource.PanelJoins(uint ipId)
    {
        if (_slot.FindDevice(ipId) == null) return null;
        var scan = _joinScan ??= PanelJoinScan.Scan(_programDll);
        var notes = new List<string>
        {
            "SIMPL# program: joins found by scanning its code for join numbers compared with Sig.Number in SigChange handlers, or used as an index into a panel's or smart object's BooleanInput/BooleanOutput (UShort, String) collections, plus every feedback join the program has set so far.",
            "Code doesn't tie a join number to one device, so a number the program uses for another device (an EISC, another panel) counts here too, and a number only compared with Sig.Number matches any join kind.",
            "Joins the program works out at run time (loops, offsets, dictionaries, static readonly fields, config files) aren't seen: a dead control may be one it reaches that way. Press it (press_panel_button) and watch its feedback to be sure.",
        };
        if (scan.Error != null) notes.Add($"The program's code couldn't be scanned ({scan.Error}); only feedback it has set so far is used.");
        return new ProgramJoinUse(scan.Joins, scan.SmartObjects, scan.Error == null ? "medium" : "low", notes);
    }
}

/// <summary>
/// Finds the join numbers a SIMPL# program names in its code (Mono.Cecil over its IL): constants compared with <c>Sig.Number</c>, constants
/// used to index a device's or smart object's sig collections, and constants used to pick a smart object. Clean-room: reads only the user's
/// program and OpenVP's own API names.
/// </summary>
internal static class PanelJoinScan
{
    public sealed record Result(IReadOnlyList<ProgramJoin> Joins, IReadOnlyCollection<uint> SmartObjects, string? Error);

    public static Result Scan(string dll)
    {
        var joins = new HashSet<(SigKind? Kind, uint Join, uint? So, bool From)>();
        var objects = new HashSet<uint>();
        try
        {
            using var module = ModuleDefinition.ReadModule(dll, new ReaderParameters { ReadingMode = ReadingMode.Deferred, InMemory = true });
            foreach (var type in module.GetTypes())
                foreach (var m in type.Methods.Where(m => m.HasBody))
                    ScanMethod(m, joins, objects);
        }
        catch (Exception e)
        {
            return new Result(Array.Empty<ProgramJoin>(), Array.Empty<uint>(), e.Message);
        }
        return new Result(joins.Select(j => new ProgramJoin(j.Kind, j.Join, j.So, j.From, "code")).ToList(), objects.ToList(), null);
    }

    private static void ScanMethod(MethodDefinition m, HashSet<(SigKind?, uint, uint?, bool)> joins, HashSet<uint> objects)
    {
        // A handler's Sig is a smart object's when the method takes SmartObjectEventArgs, the device's own when it takes SigEventArgs.
        uint? context = m.Parameters.Any(p => p.ParameterType.Name == "SmartObjectEventArgs") ? ProgramJoin.AnyObject
            : m.Parameters.Any(p => p.ParameterType.Name == "SigEventArgs") ? 0 : null;
        var code = m.Body.Instructions.Where(i => i.OpCode.Code != Code.Nop).ToList();
        var numberLocals = new HashSet<int>();
        void Read(long n, SigKind? kind = null, uint? so = null)
        {
            if (n is > 0 and <= 65535) joins.Add((kind, (uint)n, so ?? context, true));
        }
        Instruction? At(int i) => i >= 0 && i < code.Count ? code[i] : null;
        bool IsNumber(Instruction? i) => i != null && (IsCall(i, "get_Number", out var mr) && mr!.DeclaringType.Name.EndsWith("Sig", StringComparison.Ordinal)
            || LocalOf(i, load: true) is { } l && numberLocals.Contains(l));

        for (var i = 0; i < code.Count; i++)
        {
            var ins = code[i];
            if (IsCall(ins, "get_Number", out var num) && num!.DeclaringType.Name.EndsWith("Sig", StringComparison.Ordinal) && LocalOf(At(i + 1), load: false) is { } stored)
                numberLocals.Add(stored);
            if (IsNumber(ins))
            {
                var n1 = At(i + 1);
                if (Const(n1) is { } c)
                {
                    if (IsCompare(At(i + 2))) Read(c);
                    else if (At(i + 2)?.OpCode.Code == Code.Sub && At(i + 3) is { OpCode.Code: Code.Switch, Operand: Instruction[] targets })
                        for (var k = 0; k < targets.Length; k++) Read(c + k);
                }
                else if (n1 is { OpCode.Code: Code.Switch, Operand: Instruction[] t0 })
                    for (var k = 1; k < t0.Length; k++) Read(k);
            }
            else if (Const(ins) is { } c2 && IsNumber(At(i + 1)) && IsCompare(At(i + 2))) Read(c2);

            if (IsCall(ins, "get_Item", out var item))
            {
                var p = i - 1;
                while (At(p) is { } cv && cv.OpCode.Code is Code.Conv_U4 or Code.Conv_I4 or Code.Conv_U or Code.Conv_I) p--;
                if (Const(At(p)) is not { } index || index <= 0) continue;
                var getter = At(p - 1);
                IsCall(getter, null, out var g);
                var gName = g?.Name ?? "";
                var typeText = item!.DeclaringType.FullName;
                if (gName == "get_SmartObjects" || (typeText.Contains("SmartObject", StringComparison.Ordinal) && !typeText.Contains("Sig", StringComparison.Ordinal)))
                {
                    if (index <= 65535) objects.Add((uint)index);
                    continue;
                }
                var name = gName.StartsWith("get_", StringComparison.Ordinal) ? gName[4..] : typeText;
                SigKind? kind = name.Contains("UShort", StringComparison.Ordinal) ? SigKind.Analog
                    : name.Contains("String", StringComparison.Ordinal) ? SigKind.Serial
                    : name.Contains("Bool", StringComparison.Ordinal) ? SigKind.Digital : null;
                bool? from = name.Contains("Output", StringComparison.Ordinal) ? true : name.Contains("Input", StringComparison.Ordinal) ? false : null;
                if (kind == null || from == null || !(typeText.Contains("Sig", StringComparison.Ordinal) || typeText.Contains("Collection", StringComparison.Ordinal))) continue;
                uint? so = g == null ? null : g.DeclaringType.Name == "SmartObject" ? ProgramJoin.AnyObject : 0;
                if (index <= 65535) joins.Add((kind, (uint)index, so, from.Value));
            }
        }
    }

    private static bool IsCall(Instruction? i, string? name, out MethodReference? mr)
    {
        mr = null;
        if (i == null || i.OpCode.Code is not (Code.Call or Code.Callvirt) || i.Operand is not MethodReference r) return false;
        if (name != null && r.Name != name) return false;
        mr = r;
        return true;
    }

    private static int? Const(Instruction? i) => i?.OpCode.Code switch
    {
        Code.Ldc_I4_M1 => -1,
        Code.Ldc_I4_0 => 0, Code.Ldc_I4_1 => 1, Code.Ldc_I4_2 => 2, Code.Ldc_I4_3 => 3, Code.Ldc_I4_4 => 4,
        Code.Ldc_I4_5 => 5, Code.Ldc_I4_6 => 6, Code.Ldc_I4_7 => 7, Code.Ldc_I4_8 => 8,
        Code.Ldc_I4_S => (sbyte)i.Operand,
        Code.Ldc_I4 => (int)i.Operand,
        _ => null
    };

    private static bool IsCompare(Instruction? i) => i != null && (i.OpCode.Code is Code.Ceq or Code.Cgt or Code.Cgt_Un or Code.Clt or Code.Clt_Un
        || (i.OpCode.FlowControl == FlowControl.Cond_Branch && i.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S or Code.Brfalse or Code.Brfalse_S or Code.Switch)));

    private static int? LocalOf(Instruction? i, bool load) => i?.OpCode.Code switch
    {
        Code.Ldloc_0 when load => 0, Code.Ldloc_1 when load => 1, Code.Ldloc_2 when load => 2, Code.Ldloc_3 when load => 3,
        Code.Ldloc_S or Code.Ldloc when load => (i.Operand as VariableDefinition)?.Index,
        Code.Stloc_0 when !load => 0, Code.Stloc_1 when !load => 1, Code.Stloc_2 when !load => 2, Code.Stloc_3 when !load => 3,
        Code.Stloc_S or Code.Stloc when !load => (i.Operand as VariableDefinition)?.Index,
        _ => null
    };
}
