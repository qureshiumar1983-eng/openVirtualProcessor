using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

namespace OpenVP.SimplSharpHost;

/// <summary>What a program uses from the Crestron API and from .NET, and which parts won't bind on OpenVP.</summary>
/// <param name="MissingTypes">Crestron types the shim doesn't have.</param>
/// <param name="MissingMembers">Crestron members the shim doesn't have with the exact signature the program was compiled against.</param>
/// <param name="MissingDotNet">.NET Framework types and members the program's own code (or a library that uses Crestron's API) calls that
/// .NET 8 doesn't have with that signature: the call fails with TypeLoadException or MissingMethodException when it runs.</param>
/// <param name="MissingAssemblies">Assemblies the program references that are neither in its folder, nor Crestron's (served by OpenVP), nor part of .NET 8.</param>
/// <param name="Notes">The same checks for general-purpose libraries the program ships (Newtonsoft.Json and the like). Those are usually built
/// to cope when an API isn't there, so what they reference is listed but isn't counted as a problem.</param>
public sealed record CompatReport(
    string Assembly,
    string? ControlSystemType,
    IReadOnlyList<string> CrestronAssemblies,
    IReadOnlyList<string> UsedTypes,
    IReadOnlyList<string> MissingTypes,
    IReadOnlyList<string> MissingMembers,
    IReadOnlyList<string> MissingDotNet,
    IReadOnlyList<string> MissingAssemblies,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Scanned)
{
    public bool FullySupported => MissingTypes.Count == 0 && MissingMembers.Count == 0 && MissingDotNet.Count == 0 && MissingAssemblies.Count == 0;

    /// <summary>The type a missing member belongs to (<c>Crestron.SimplSharpPro.ComPort</c> for <c>Crestron.SimplSharpPro.ComPort.SetComPortSpec(...)</c>).</summary>
    public static string OwnerOf(string member)
    {
        var m = CompatScanner.MemberPattern().Match(member);
        return m.Success ? m.Groups["owner"].Value : member[..Math.Max(0, member.LastIndexOf('.'))];
    }

    public override string ToString()
    {
        var lines = new List<string>
        {
            $"Assembly: {Path.GetFileName(Assembly)}",
            $"Entry class: {ControlSystemType ?? "(none found)"}",
            $"Assemblies checked: {string.Join(", ", Scanned)}",
            $"Crestron assemblies referenced: {string.Join(", ", CrestronAssemblies)}",
            $"Crestron types used: {UsedTypes.Count}"
        };
        if (FullySupported) lines.Add("Everything it uses is implemented.");
        foreach (var t in MissingTypes) lines.Add($"  MISSING TYPE     {t}");
        foreach (var m in MissingMembers) lines.Add($"  MISSING MEMBER   {m}");
        foreach (var m in MissingDotNet) lines.Add($"  MISSING .NET API {m}");
        foreach (var a in MissingAssemblies) lines.Add($"  MISSING ASSEMBLY {a}");
        foreach (var n in Notes) lines.Add($"  note             {n}");
        return string.Join('\n', lines);
    }
}

/// <summary>
/// Reads a compiled program's metadata (without running it) and checks every type and member it references against what it
/// will really meet: Crestron's API against OpenVP's shim, everything else against the .NET runtime OpenVP runs on. A member
/// counts only if the runtime would bind it: same name, parameter types, return type, static or instance and generic arity,
/// as a member reference is resolved. Every .dll in the program's folder is checked, not only the one with the entry class.
/// Runs before load so a missing API shows up as a clear list rather than a MissingMethodException at 2 a.m.
/// </summary>
public static partial class CompatScanner
{
    /// <summary><c>Owner.Member(T1, T2) : R</c>, <c>Owner.Field : T</c>, or the older <c>Owner.Member(2 arguments)</c>.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<owner>.+?)\.(?<member>\.ctor|[^.(: ]+)(?:\((?<sig>[^()]*)\))?(?: : (?<ret>.+))?$")]
    internal static partial System.Text.RegularExpressions.Regex MemberPattern();

    /// <summary>Checks the program's entry assembly and every other managed .dll beside it.</summary>
    public static CompatReport Scan(string assemblyPath, Assembly shim)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(assemblyPath))!;
        var local = Directory.GetFiles(dir, "*.dll").Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var acc = new Accumulator(shim, local);
        acc.ScanFile(assemblyPath, main: true);
        foreach (var f in Directory.GetFiles(dir, "*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (Path.GetFullPath(f) == Path.GetFullPath(assemblyPath) || SlotLoadContext.LooksLikeCrestron(name) || name == "OpenVP.SimplSharp") continue;
            acc.ScanFile(f, main: false);
        }
        return new CompatReport(assemblyPath, acc.Entry, acc.CrestronNames.ToList(), acc.Used.ToList(), acc.MissingTypes.ToList(), acc.MissingMembers.ToList(),
            acc.MissingDotNet.ToList(), acc.MissingAssemblies.ToList(), acc.Notes.ToList(), acc.Scanned);
    }

    private sealed class Accumulator(Assembly shim, HashSet<string> local)
    {
        public string? Entry;
        public readonly SortedSet<string> CrestronNames = new(), Used = new(), MissingTypes = new(), MissingMembers = new(),
            MissingDotNet = new(), MissingAssemblies = new(), Notes = new();
        public readonly List<string> Scanned = new();
        private readonly Dictionary<string, Type?> _runtimeTypes = new();
        private readonly Dictionary<string, Assembly?> _served = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A Crestron-named type as the slot will see it: from the assembly of that name OpenVP serves (a facade that forwards to the
        /// shim, or a stand-in such as SimplSharpNewtonsoft that implements it), else from the shim.
        /// </summary>
        private Type? CrestronType(string name, string assembly)
        {
            if (!_served.TryGetValue(assembly, out var asm))
            {
                asm = null;
                var dir = Path.GetDirectoryName(shim.Location);
                var path = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, assembly + ".dll");
                if (path != null && File.Exists(path))
                {
                    try
                    {
                        var ctx = AssemblyLoadContext.GetLoadContext(shim) ?? AssemblyLoadContext.Default;
                        asm = ctx.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assembly, StringComparison.OrdinalIgnoreCase))
                              ?? ctx.LoadFromAssemblyPath(path);
                    }
                    catch (Exception e) when (e is IOException or BadImageFormatException) { asm = null; }
                }
                _served[assembly] = asm;
            }
            try { return asm?.GetType(name) ?? shim.GetType(name); }
            catch (Exception e) when (e is IOException or TypeLoadException) { return shim.GetType(name); }
        }
        private readonly Dictionary<string, bool> _assemblies = new(StringComparer.OrdinalIgnoreCase);

        private enum Scope { Crestron, Local, DotNet, Unknown }

        public void ScanFile(string path, bool main)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) throw new BadImageFormatException($"{Path.GetFileName(path)} isn't a .NET assembly.");
                var md = pe.GetMetadataReader();
                if (!md.IsAssembly) return;
                Scanned.Add(Path.GetFileName(path));
                ScanMetadata(md, Path.GetFileName(path), main);
            }
            catch (BadImageFormatException) when (!main) { } // a native .dll beside the program, say
        }

        private void ScanMetadata(MetadataReader md, string file, bool main)
        {
            var scopes = new Dictionary<AssemblyReferenceHandle, (Scope Kind, string Name)>();
            foreach (var h in md.AssemblyReferences)
            {
                var name = md.GetString(md.GetAssemblyReference(h).Name);
                var kind = SlotLoadContext.LooksLikeCrestron(name) ? Scope.Crestron
                    : local.Contains(name) ? Scope.Local
                    : RuntimeHas(name) ? Scope.DotNet : Scope.Unknown;
                scopes[h] = (kind, name);
                if (kind == Scope.Crestron) CrestronNames.Add(name);
            }
            // A library that uses Crestron's API is part of the program; one that doesn't (a JSON library, say) is general-purpose.
            var strict = main || scopes.Values.Any(s => s.Kind == Scope.Crestron);
            foreach (var s in scopes.Values.Where(s => s.Kind == Scope.Unknown))
                (strict ? MissingAssemblies : Notes).Add(strict ? $"{s.Name} (referenced by {file})" : $"{file} references {s.Name}, which isn't in the program's folder or in .NET 8");

            var names = new Dictionary<TypeReferenceHandle, (string Name, AssemblyReferenceHandle Scope)>();
            (string Name, AssemblyReferenceHandle Scope) Ref(TypeReferenceHandle h)
            {
                if (names.TryGetValue(h, out var cached)) return cached;
                var tr = md.GetTypeReference(h);
                var n = md.GetString(tr.Name);
                (string, AssemblyReferenceHandle) result = tr.ResolutionScope.Kind switch
                {
                    HandleKind.AssemblyReference => ((md.GetString(tr.Namespace) is { Length: > 0 } ns ? ns + "." : "") + n, (AssemblyReferenceHandle)tr.ResolutionScope),
                    HandleKind.TypeReference => Ref((TypeReferenceHandle)tr.ResolutionScope) is var p ? (p.Name + "+" + n, p.Scope) : default,
                    _ => ((md.GetString(tr.Namespace) is { Length: > 0 } ns2 ? ns2 + "." : "") + n, default),
                };
                names[h] = result;
                return result;
            }
            Scope KindOf(AssemblyReferenceHandle h) => !h.IsNil && scopes.TryGetValue(h, out var s) ? s.Kind : Scope.Local;
            var provider = new SigNames.Provider(h => Ref(h).Name);

            var missingTypesHere = new HashSet<string>();
            foreach (var h in md.TypeReferences)
            {
                var (name, scope) = Ref(h);
                switch (KindOf(scope))
                {
                    case Scope.Crestron:
                        Used.Add(name);
                        if (CrestronType(name, scopes[scope].Name) == null) { MissingTypes.Add(name); missingTypesHere.Add(name); }
                        break;
                    case Scope.DotNet:
                        if (RuntimeType(name, scopes[scope].Name) == null)
                        {
                            missingTypesHere.Add(name);
                            (strict ? MissingDotNet : Notes).Add(strict ? $"{name} ({scopes[scope].Name})" : $"{file} references {name} ({scopes[scope].Name}), which .NET 8 doesn't have");
                        }
                        break;
                }
            }

            foreach (var h in md.MemberReferences)
            {
                var mr = md.GetMemberReference(h);
                TypeReferenceHandle owner;
                if (mr.Parent.Kind == HandleKind.TypeReference) owner = (TypeReferenceHandle)mr.Parent;
                else if (mr.Parent.Kind == HandleKind.TypeSpecification && GenericOwner(md, (TypeSpecificationHandle)mr.Parent) is { IsNil: false } g) owner = g;
                else continue; // members of arrays, of the program's own types, vararg call sites
                var (ownerName, scope) = Ref(owner);
                var kind = KindOf(scope);
                if (kind is not (Scope.Crestron or Scope.DotNet) || missingTypesHere.Contains(ownerName)) continue;
                var type = kind == Scope.Crestron ? CrestronType(ownerName, scopes[scope].Name) : RuntimeType(ownerName, scopes[scope].Name);
                if (type == null) continue;

                var member = md.GetString(mr.Name);
                string text;
                bool ok;
                try
                {
                    var sigReader = md.GetBlobReader(mr.Signature);
                    var header = sigReader.ReadSignatureHeader();
                    if (header.Kind == SignatureKind.Field)
                    {
                        var ft = mr.DecodeFieldSignature(provider, null);
                        ok = CompatScanner.HasField(type, member, ft);
                        text = $"{ownerName}.{member} : {ft}";
                    }
                    else if (header.Kind == SignatureKind.Method)
                    {
                        var sig = mr.DecodeMethodSignature(provider, null);
                        if (header.CallingConvention == SignatureCallingConvention.VarArgs) continue;
                        ok = CompatScanner.HasMethod(type, member, sig.ParameterTypes, sig.ReturnType, header.IsInstance, sig.GenericParameterCount);
                        text = $"{ownerName}.{member}({string.Join(", ", sig.ParameterTypes)}) : {sig.ReturnType}";
                    }
                    else continue;
                }
                catch (BadImageFormatException) { continue; }
                if (ok) continue;
                if (kind == Scope.Crestron) MissingMembers.Add(text);
                else if (strict) MissingDotNet.Add(text);
                else Notes.Add($"{file} calls {text}, which .NET 8 doesn't have");
            }

            if (main)
                foreach (var h in md.TypeDefinitions)
                {
                    var td = md.GetTypeDefinition(h);
                    if (td.BaseType.Kind == HandleKind.TypeReference && Ref((TypeReferenceHandle)td.BaseType).Name == "Crestron.SimplSharpPro.CrestronControlSystem")
                        Entry = (md.GetString(td.Namespace) is { Length: > 0 } ns ? ns + "." : "") + md.GetString(td.Name);
                }
        }

        /// <summary>The generic type a <c>List&lt;int&gt;</c>-style type specification instantiates, or nil for anything else.</summary>
        private static TypeReferenceHandle GenericOwner(MetadataReader md, TypeSpecificationHandle h)
        {
            var r = md.GetBlobReader(md.GetTypeSpecification(h).Signature);
            if (r.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance) return default;
            r.ReadCompressedInteger(); // CLASS or VALUETYPE
            var t = r.ReadTypeHandle();
            return t.Kind == HandleKind.TypeReference ? (TypeReferenceHandle)t : default;
        }

        private bool RuntimeHas(string assembly)
        {
            if (_assemblies.TryGetValue(assembly, out var known)) return known;
            bool has;
            try { has = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(assembly)) != null; }
            catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException) { has = false; }
            return _assemblies[assembly] = has;
        }

        private Type? RuntimeType(string name, string assembly)
        {
            var key = name + ", " + assembly;
            if (_runtimeTypes.TryGetValue(key, out var t)) return t;
            try { t = Type.GetType(key, throwOnError: false); }
            catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException or TypeLoadException) { t = null; }
            return _runtimeTypes[key] = t;
        }
    }

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// True if the runtime would bind a reference to this method on <paramref name="type"/>: a method of that name with exactly these
    /// parameter types (and, when given, return type, static or instance, and generic arity) on the type or a base type (for an
    /// interface: the interface or one it extends). A constructor must be on the type itself.
    /// </summary>
    public static bool HasMethod(Type type, string member, IReadOnlyList<string> parameters, string? returns = null, bool? instance = null, int? genericArity = null)
    {
        IEnumerable<Type> owners = member == ".ctor" ? [type] : type.IsInterface ? [type, .. type.GetInterfaces()] : Hierarchy(type);
        foreach (var t in owners)
        {
            var def = t.IsGenericType && !t.IsGenericTypeDefinition ? t.GetGenericTypeDefinition() : t;
            IEnumerable<MethodBase> methods = member == ".ctor" ? def.GetConstructors(Declared) : def.GetMethods(Declared).Where(m => m.Name == member);
            foreach (var m in methods)
            {
                if (instance is { } inst && m is MethodInfo && m.IsStatic == inst) continue;
                if (genericArity is { } ga && (m.IsGenericMethodDefinition ? m.GetGenericArguments().Length : 0) != ga) continue;
                var ps = m.GetParameters();
                if (ps.Length != parameters.Count) continue;
                var same = true;
                for (var i = 0; i < ps.Length && same; i++) same = SigNames.Of(ps[i].ParameterType) == parameters[i];
                if (!same) continue;
                if (returns != null && SigNames.Of(m is MethodInfo mi ? mi.ReturnType : typeof(void)) != returns) continue;
                return true;
            }
        }
        return false;
    }

    /// <summary>True if <paramref name="type"/> or a base type has a field of that name and type (a property of the same name doesn't do).</summary>
    public static bool HasField(Type type, string name, string fieldType)
    {
        foreach (var t in Hierarchy(type))
        {
            var def = t.IsGenericType && !t.IsGenericTypeDefinition ? t.GetGenericTypeDefinition() : t;
            if (def.GetField(name, Declared) is { } f && SigNames.Of(f.FieldType) == fieldType) return true;
        }
        return false;
    }

    private static IEnumerable<Type> Hierarchy(Type t)
    {
        for (var x = t; x != null; x = x.BaseType) yield return x;
    }

    /// <summary>
    /// The looser check older log entries were written with: a member of that name; for a method or constructor, one taking
    /// <paramref name="args"/> arguments when that is known.
    /// </summary>
    public static bool IsMemberSupported(Type type, string member, int? args)
    {
        if (member == ".ctor")
            return args == null ? type.GetConstructors(All).Length > 0 : type.GetConstructors(All).Any(c => c.GetParameters().Length == args);
        if (args == null) return HasMember(type, member, All);
        var named = false;
        for (var t = type; t != null; t = t.BaseType)
            foreach (var m in t.GetMember(member, All))
            {
                named = true;
                if (m is MethodBase mb && mb.GetParameters().Length == args) return true;
            }
        if (!named) // an interface's methods aren't on its base types
            foreach (var i in type.GetInterfaces())
                if (i.GetMember(member, All).OfType<MethodBase>().Any(mb => mb.GetParameters().Length == args)) return true;
        return false;
    }

    /// <summary>Whether a member written as <see cref="CompatReport"/> lists it (<c>Owner.Member(T1, T2) : R</c>, <c>Owner.Field : T</c>,
    /// or the older <c>Owner.Member(2 arguments)</c>) exists on <paramref name="type"/> now.</summary>
    public static bool IsMemberSupported(Type type, string text)
    {
        var m = MemberPattern().Match(text);
        if (!m.Success) return false;
        var member = m.Groups["member"].Value;
        var ret = m.Groups["ret"].Success ? m.Groups["ret"].Value : null;
        if (!m.Groups["sig"].Success)
            return ret != null ? HasField(type, member, ret) : IsMemberSupported(type, member, null);
        var sig = m.Groups["sig"].Value;
        var count = System.Text.RegularExpressions.Regex.Match(sig, @"^(\d+) arguments?$");
        if (count.Success) return IsMemberSupported(type, member, int.Parse(count.Groups[1].Value));
        return HasMethod(type, member, SplitTypes(sig), ret);
    }

    /// <summary>Splits <c>int, System.Action`1&lt;string,int&gt;</c> at the top-level commas.</summary>
    private static List<string> SplitTypes(string sig)
    {
        var list = new List<string>();
        if (sig.Trim().Length == 0) return list;
        int depth = 0, start = 0;
        for (var i = 0; i < sig.Length; i++)
        {
            var c = sig[i];
            if (c is '<' or '[') depth++;
            else if (c is '>' or ']') depth--;
            else if (c == ',' && depth == 0) { list.Add(sig[start..i].Trim()); start = i + 1; }
        }
        list.Add(sig[start..].Trim());
        return list;
    }

    private static bool HasMember(Type type, string name, BindingFlags flags)
    {
        for (var t = type; t != null; t = t.BaseType)
            if (t.GetMember(name, flags).Length > 0) return true;
        return false;
    }

    /// <summary>True if the file is a managed assembly that defines a CrestronControlSystem subclass.</summary>
    public static bool DefinesControlSystem(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return false;
            var md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions)
            {
                var bt = md.GetTypeDefinition(h).BaseType;
                if (bt.Kind != HandleKind.TypeReference) continue;
                var tr = md.GetTypeReference((TypeReferenceHandle)bt);
                if (md.GetString(tr.Name) == "CrestronControlSystem") return true;
            }
        }
        catch (BadImageFormatException) { }
        return false;
    }
}
