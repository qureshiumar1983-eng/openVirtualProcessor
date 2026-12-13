using System.Net;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using ParameterAttributes = Mono.Cecil.ParameterAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace OpenVP.SimplSharpHost;

/// <summary>
/// Makes a program's plain .NET file and network calls behave as they do on a processor. Programs often skip Crestron's
/// wrappers and use <c>System.IO.File</c>, <c>StreamReader</c>, <c>XDocument.Load</c>, <c>TcpClient</c>, <c>UdpClient</c>,
/// <c>Socket</c> or <c>HttpClient</c> directly, with processor paths such as <c>/user/room.json</c> and device addresses.
/// Left alone, those paths reach the host's own disk (on Windows <c>/user</c> is <c>C:\user</c>) and the connections bypass
/// OpenVP's network redirects and simulators.
/// <para>
/// When a program assembly is loaded, each call to such a method is pointed at a small wrapper added to the assembly. The wrapper
/// passes the path, address or URL arguments through <c>OpenVP.SimplSharp.Interop.SystemCalls</c> and then makes the original call.
/// Which arguments are mapped is decided from the real method's parameter names and types (read by reflection on the running
/// .NET), so it covers every overload, not a fixed list. Only processor paths change, and only addresses that have a redirect.
/// </para>
/// </summary>
public static class SystemCallRewriter
{
    /// <summary>Set <c>OPENVP_REWRITE_SYSTEM_CALLS=0</c> to load programs exactly as compiled.</summary>
    public static bool Enabled => Environment.GetEnvironmentVariable("OPENVP_REWRITE_SYSTEM_CALLS") is not ("0" or "false");

    private static readonly HashSet<string> PathNames = new(StringComparer.Ordinal)
    {
        "path", "fileName", "filename", "sourceFileName", "destFileName", "destinationFileName", "destinationBackupFileName",
        "sourceDirName", "destDirName", "sourceArchiveFileName", "destinationArchiveFileName", "sourceDirectoryName",
        "destinationDirectoryName", "archiveFileName", "inputUri", "outputFileName", "uri", "url", "searchPath",
    };

    private static readonly HashSet<string> UrlNames = new(StringComparer.Ordinal) { "requestUri", "requestUriString", "address", "uri", "url" };
    private static readonly HashSet<string> HostNames = new(StringComparer.Ordinal) { "host", "hostname", "hostName" };

    /// <summary>The network classes whose calls are mapped, with the protocol their redirects use ("socket": ask the socket).</summary>
    private static readonly Dictionary<string, string> NetTypes = new(StringComparer.Ordinal)
    {
        ["System.Net.Sockets.TcpClient"] = "tcp", ["System.Net.Sockets.UdpClient"] = "udp", ["System.Net.Sockets.Socket"] = "socket",
        ["System.Net.Http.HttpClient"] = "tcp", ["System.Net.Http.HttpRequestMessage"] = "tcp",
        ["System.Net.WebRequest"] = "tcp", ["System.Net.HttpWebRequest"] = "tcp", ["System.Net.WebClient"] = "tcp",
        ["System.Net.WebSockets.ClientWebSocket"] = "tcp",
    };

    private enum Kind { Path, Url, Uri, HostPort, AddressPort, IPEndPoint, EndPoint }

    private sealed record Mapping(Kind Kind, int Param, int Port = -1);

    private sealed record Plan(MethodBase Target, List<Mapping> Mappings, string Protocol);

    /// <summary>
    /// Rewrites the assembly if it makes any such call. Returns false (and leaves the outputs null) when there is nothing to change
    /// or the assembly can't be rewritten (a mixed-mode or ReadyToRun image, say): load the original then.
    /// </summary>
    public static bool TryRewrite(byte[] dll, byte[]? portablePdb, out byte[]? newDll, out byte[]? newPdb, out int calls)
    {
        newDll = null; newPdb = null; calls = 0;
        if (!Enabled) return false;
        try
        {
            var rp = new ReaderParameters { InMemory = true, ReadingMode = ReadingMode.Immediate };
            if (portablePdb != null)
            {
                rp.ReadSymbols = true;
                rp.SymbolStream = new MemoryStream(portablePdb);
                rp.SymbolReaderProvider = new PortablePdbReaderProvider();
            }
            using var module = ModuleDefinition.ReadModule(new MemoryStream(dll), rp);
            if (!module.IsMain || (module.Attributes & ModuleAttributes.ILOnly) == 0) return false;

            calls = Rewrite(module);
            if (calls == 0) return false;

            var output = new MemoryStream();
            var wp = new WriterParameters();
            MemoryStream? pdbOut = null;
            if (portablePdb != null)
            {
                pdbOut = new MemoryStream();
                wp.WriteSymbols = true;
                wp.SymbolStream = pdbOut;
                wp.SymbolWriterProvider = new PortablePdbWriterProvider();
            }
            module.Write(output, wp);
            newDll = output.ToArray();
            newPdb = pdbOut?.ToArray();
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            newDll = null; newPdb = null; calls = 0;
            return false;
        }
    }

    private static int Rewrite(ModuleDefinition module)
    {
        var plans = new Dictionary<string, Plan?>(StringComparer.Ordinal);
        var wrappers = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
        TypeDefinition? holder = null;
        var count = 0;

        foreach (var type in module.GetTypes().ToList())
            foreach (var method in type.Methods)
            {
                if (!method.HasBody) continue;
                var instructions = method.Body.Instructions;
                for (var i = 0; i < instructions.Count; i++)
                {
                    var ins = instructions[i];
                    if (ins.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj)) continue;
                    if (ins.Operand is not MethodReference mr || mr is GenericInstanceMethod || mr.DeclaringType is GenericInstanceType or ArrayType) continue;
                    if (i > 0 && instructions[i - 1].OpCode.OpCodeType == OpCodeType.Prefix) continue; // constrained., tail. and the like
                    if (mr.DeclaringType.Scope is not AssemblyNameReference) continue; // the program's own code

                    var key = mr.FullName;
                    if (!plans.TryGetValue(key, out var plan)) plans[key] = plan = PlanFor(mr);
                    if (plan == null) continue;

                    var wkey = ins.OpCode.Code + " " + key;
                    if (!wrappers.TryGetValue(wkey, out var wrapper))
                    {
                        holder ??= AddHolder(module);
                        wrappers[wkey] = wrapper = MakeWrapper(module, holder, mr, ins.OpCode, plan, wrappers.Count);
                    }
                    ins.OpCode = OpCodes.Call;
                    ins.Operand = wrapper;
                    count++;
                }
            }
        return count;
    }

    private static string Name(TypeReference t) => t.DeclaringType != null ? Name(t.DeclaringType) + "+" + t.Name : (t.Namespace.Length > 0 ? t.Namespace + "." + t.Name : t.Name);

    /// <summary>Which arguments of this call to map, or null to leave it alone.</summary>
    private static Plan? PlanFor(MethodReference mr)
    {
        var owner = Name(mr.DeclaringType);
        var isNet = NetTypes.TryGetValue(owner, out var protocol);
        var isFile = !isNet && owner != "System.IO.Path" &&
                     (owner.StartsWith("System.IO.", StringComparison.Ordinal) || owner.StartsWith("System.Xml.", StringComparison.Ordinal));
        if (!isNet && !isFile) return null;

        var target = Resolve(mr);
        if (target == null) return null;
        var ps = target.GetParameters();
        var maps = new List<Mapping>();
        for (var i = 0; i < ps.Length; i++)
        {
            var p = ps[i];
            var t = p.ParameterType;
            var name = p.Name ?? "";
            if (t.IsByRef) continue; // Receive(ref IPEndPoint remoteEP) and the like report where data came from
            if (isFile)
            {
                if (t == typeof(string) && PathNames.Contains(name)) maps.Add(new Mapping(Kind.Path, i));
                continue;
            }
            if (name.StartsWith("local", StringComparison.OrdinalIgnoreCase)) continue; // binding a local port, not a destination
            var nextIsPort = i + 1 < ps.Length && ps[i + 1].ParameterType == typeof(int) && ps[i + 1].Name == "port";
            if (t == typeof(string) && HostNames.Contains(name) && nextIsPort) { maps.Add(new Mapping(Kind.HostPort, i, i + 1)); i++; }
            else if (t == typeof(IPAddress) && nextIsPort) { maps.Add(new Mapping(Kind.AddressPort, i, i + 1)); i++; }
            else if (t == typeof(IPEndPoint)) maps.Add(new Mapping(Kind.IPEndPoint, i));
            else if (t == typeof(EndPoint)) maps.Add(new Mapping(Kind.EndPoint, i));
            else if (t == typeof(Uri) && (UrlNames.Contains(name) || (target.Name == "set_BaseAddress" && name == "value"))) maps.Add(new Mapping(Kind.Uri, i));
            else if (t == typeof(string) && UrlNames.Contains(name)) maps.Add(new Mapping(Kind.Url, i));
        }
        return maps.Count == 0 ? null : new Plan(target, maps, protocol ?? "tcp");
    }

    /// <summary>The method the runtime will bind this reference to, found by reflection on the running .NET.</summary>
    private static MethodBase? Resolve(MethodReference mr)
    {
        var scope = ((AssemblyNameReference)mr.DeclaringType.Scope).Name;
        Type? type;
        try { type = Type.GetType(Name(mr.DeclaringType) + ", " + scope, throwOnError: false); }
        catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException) { return null; }
        if (type == null) return null;

        var want = mr.Parameters.Select(p => SigNames.Of(p.ParameterType)).ToArray();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        IEnumerable<MethodBase> candidates = mr.Name == ".ctor"
            ? type.GetConstructors(flags)
            : Hierarchy(type).SelectMany(t => t.GetMethods(flags)).Where(m => m.Name == mr.Name && !m.IsGenericMethodDefinition);
        foreach (var m in candidates)
        {
            if (m is MethodInfo && m.IsStatic == mr.HasThis) continue;
            var ps = m.GetParameters();
            if (ps.Length == want.Length && ps.Select(p => SigNames.Of(p.ParameterType)).SequenceEqual(want)) return m;
        }
        return null;
    }

    private static IEnumerable<Type> Hierarchy(Type t)
    {
        for (var x = t; x != null; x = x.BaseType) yield return x;
    }

    private static TypeDefinition AddHolder(ModuleDefinition module)
    {
        var holder = new TypeDefinition("<OpenVP>", "SystemCalls", TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
            module.TypeSystem.Object);
        module.Types.Add(holder);
        return holder;
    }

    private static readonly Type Calls = typeof(OpenVP.SimplSharp.Interop.SystemCalls);

    private static MethodDefinition MakeWrapper(ModuleDefinition module, TypeDefinition holder, MethodReference mr, OpCode original, Plan plan, int n)
    {
        var ctor = original.Code == Code.Newobj;
        var instance = mr.HasThis && !ctor;
        var w = new MethodDefinition($"{(ctor ? "New" : mr.Name)}_{n}", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
            ctor ? mr.DeclaringType : mr.ReturnType);
        if (instance) w.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, mr.DeclaringType));
        var first = instance ? 1 : 0;
        for (var i = 0; i < mr.Parameters.Count; i++)
            w.Parameters.Add(new ParameterDefinition(mr.Parameters[i].Name is { Length: > 0 } pn ? pn : "a" + i, ParameterAttributes.None, mr.Parameters[i].ParameterType));

        var il = w.Body.GetILProcessor();
        ParameterDefinition P(int i) => w.Parameters[first + i];
        void Owner() { if (instance) il.Emit(OpCodes.Ldarg, w.Parameters[0]); else il.Emit(OpCodes.Ldnull); }
        MethodReference Helper(string name) => module.ImportReference(Calls.GetMethod(name)!);

        foreach (var m in plan.Mappings)
        {
            switch (m.Kind)
            {
                case Kind.Path: case Kind.Url: case Kind.Uri:
                    il.Emit(OpCodes.Ldarg, P(m.Param));
                    il.Emit(OpCodes.Call, Helper(m.Kind switch { Kind.Path => "MapPath", Kind.Url => "MapUrl", _ => "MapUri" }));
                    il.Emit(OpCodes.Starg, P(m.Param));
                    break;
                case Kind.HostPort: case Kind.AddressPort:
                    il.Emit(OpCodes.Ldarga, P(m.Param));
                    il.Emit(OpCodes.Ldarga, P(m.Port));
                    Owner();
                    il.Emit(OpCodes.Ldstr, plan.Protocol);
                    il.Emit(OpCodes.Call, Helper(m.Kind == Kind.HostPort ? "MapHostPort" : "MapAddressPort"));
                    break;
                case Kind.IPEndPoint: case Kind.EndPoint:
                    il.Emit(OpCodes.Ldarg, P(m.Param));
                    Owner();
                    il.Emit(OpCodes.Ldstr, plan.Protocol);
                    il.Emit(OpCodes.Call, Helper(m.Kind == Kind.IPEndPoint ? "MapIPEndPoint" : "MapEndPoint"));
                    il.Emit(OpCodes.Starg, P(m.Param));
                    break;
            }
        }
        foreach (var p in w.Parameters) il.Emit(OpCodes.Ldarg, p);
        il.Emit(original, mr);
        il.Emit(OpCodes.Ret);
        holder.Methods.Add(w);
        return w;
    }
}
