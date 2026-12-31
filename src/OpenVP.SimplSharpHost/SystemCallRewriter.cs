using System.Net;
using System.Reflection;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Net.Sockets;
using System.Reflection.PortableExecutable;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OpenVP.Core.Isolation;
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
/// <para>
/// The same pass finds what can't be kept away from real devices (<see cref="ProgramBarrier"/>): a call that is neither mapped, replaced nor known to be harmless. In a room that
/// is only noted (<see cref="SlotBarrier.Loose"/>). In a throwaway processor, or while an automatic test runs in the slot, such an assembly isn't loaded.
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
        ["System.Net.WebSockets.ClientWebSocket"] = "tcp", ["System.Net.Http.Json.HttpClientJsonExtensions"] = "tcp", ["System.Net.Sockets.SocketTaskExtensions"] = "socket",
        ["System.Net.FtpWebRequest"] = "tcp", ["System.Net.FileWebRequest"] = "tcp", ["System.Net.Dns"] = "", ["System.Net.NetworkInformation.Ping"] = "", ["System.Net.Sockets.SendPacketsElement"] = "",
    };

    /// <summary>
    /// Calls replaced outright by a SystemCalls method with the same stack shape (an instance member's object becomes the first
    /// argument): assemblies the program loads itself go into its slot, and "where am I" answers name the program's folder.
    /// </summary>
    private static readonly Dictionary<string, string> Replacements = new(StringComparer.Ordinal)
    {
        ["System.IO.Directory::GetCurrentDirectory()"] = "GetCurrentDirectory",
        ["System.Environment::get_CurrentDirectory()"] = "GetCurrentDirectory",
        ["System.Reflection.Assembly::Load(byte[])"] = "LoadAssembly",
        ["System.Reflection.Assembly::Load(byte[],byte[])"] = "LoadAssembly",
        ["System.Reflection.Assembly::LoadFrom(string)"] = "LoadAssemblyFrom",
        ["System.Reflection.Assembly::UnsafeLoadFrom(string)"] = "LoadAssemblyFrom",
        ["System.Reflection.Assembly::LoadFile(string)"] = "LoadAssemblyFile",
        ["System.Reflection.Assembly::get_Location()"] = "AssemblyLocation",
        ["System.AppDomain::get_BaseDirectory()"] = "DomainBaseDirectory",
        ["System.AppContext::get_BaseDirectory()"] = "AppContextBaseDirectory",
        ["System.AppContext::SetSwitch(string,bool)"] = "SetSwitch",
        ["System.AppDomain::Load(byte[])"] = "LoadDomainAssembly",
        ["System.AppDomain::Load(byte[],byte[])"] = "LoadDomainAssembly",
        ["System.IO.Directory::SetCurrentDirectory(string)"] = "SetCurrentDirectory",
        ["System.Environment::set_CurrentDirectory(string)"] = "SetEnvironmentDirectory",
        ["System.IO.Path::GetTempPath()"] = "GetTempPath",
        ["System.IO.Path::GetTempFileName()"] = "GetTempFileName",
        ["System.IO.Directory::CreateTempSubdirectory(string)"] = "CreateTempSubdirectory",
        // Listening: in a throwaway processor on this computer only, on a free port.
        ["System.Net.Sockets.TcpListener::.ctor(int)"] = "NewListener",
        ["System.Net.Sockets.TcpListener::.ctor(System.Net.IPAddress,int)"] = "NewListener",
        ["System.Net.Sockets.TcpListener::.ctor(System.Net.IPEndPoint)"] = "NewListener",
        ["System.Net.Sockets.TcpListener::Create(int)"] = "CreateListener",
        ["System.Net.Sockets.UdpClient::.ctor(int)"] = "NewUdp",
        ["System.Net.Sockets.UdpClient::.ctor(int,System.Net.Sockets.AddressFamily)"] = "NewUdp",
        ["System.Net.Sockets.UdpClient::.ctor(System.Net.IPEndPoint)"] = "NewUdp",
        ["System.Net.Sockets.Socket::Bind(System.Net.EndPoint)"] = "BindSocket",
        // HTTP: clients that ask at every connection while the program is kept in.
        ["System.Net.Http.HttpClient::.ctor()"] = "NewHttpClient",
        ["System.Net.Http.HttpClientHandler::.ctor()"] = "NewClientHandler",
        ["System.Net.Http.SocketsHttpHandler::.ctor()"] = "NewSocketsHandler",
        ["System.Net.WebClient::.ctor()"] = "NewWebClient",
        ["System.Net.Http.HttpClientHandler::set_AllowAutoRedirect(bool)"] = "SetAutoRedirect",
        ["System.Net.Http.SocketsHttpHandler::set_AllowAutoRedirect(bool)"] = "SetAutoRedirect",
        ["System.Net.Http.SocketsHttpHandler::set_ConnectCallback(System.Func`3<System.Net.Http.SocketsHttpConnectionContext,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask`1<System.IO.Stream>>)"] = "SetConnectCallback",
        ["System.Net.HttpWebRequest::set_AllowAutoRedirect(bool)"] = "SetAutoRedirect",
        ["System.Net.HttpWebRequest::set_Proxy(System.Net.IWebProxy)"] = "SetProxy",
        ["System.Net.WebRequest::set_Proxy(System.Net.IWebProxy)"] = "SetProxy",
        ["System.Net.Http.HttpClient::set_DefaultProxy(System.Net.IWebProxy)"] = "SetDefaultProxy",
        ["System.Net.WebRequest::set_DefaultWebProxy(System.Net.IWebProxy)"] = "SetDefaultWebProxy",
        ["System.Net.Http.HttpRequestMessage::set_Version(System.Version)"] = "SetVersion",
        ["System.Net.Http.HttpClient::set_DefaultRequestVersion(System.Version)"] = "SetDefaultVersion",
        ["System.Security.Cryptography.X509Certificates.X509Chain::Build(System.Security.Cryptography.X509Certificates.X509Certificate2)"] = "BuildChain",
        ["System.Security.Cryptography.X509Certificates.X509Certificate2::Verify()"] = "VerifyCertificate",
        // Reflection
        ["System.Activator::CreateInstance()"] = "CreateInstance",
        ["System.Reflection.Assembly::CreateInstance(string)"] = "CreateInstance",
        ["System.Reflection.Assembly::CreateInstance(string,bool)"] = "CreateInstance",
        ["System.Reflection.MethodInfo::CreateDelegate()"] = "CreateDelegate",
        ["System.Reflection.MethodInfo::CreateDelegate(object)"] = "CreateDelegate",
        ["System.Linq.Expressions.Expression`1::Compile()"] = "CompileExpression",
        ["System.Linq.Expressions.Expression`1::Compile(bool)"] = "CompileExpression",
    };

    private enum Kind { Path, Url, Uri, HostPort, AddressPort, IPEndPoint, EndPoint, Addresses, Args, Name, NameAddress, PingName, PingAddress, GuardPath, GuardLink, Check }

    /// <param name="Param">Which argument; -1 is the object the method is called on.</param>
    /// <param name="Helper">For <see cref="Kind.Check"/>: the SystemCalls method that looks at it.</param>
    private sealed record Mapping(Kind Kind, int Param, int Port = -1, string? Helper = null);

    /// <param name="UnmapParam">For a directory listing of a processor path: which argument was the folder, so the results are given back in its terms.</param>
    /// <param name="After">The SystemCalls method that looks at the result afterwards (for a constructor a derived class calls: at the object).</param>
    /// <param name="Passes">The SystemCalls method the result is passed through.</param>
    private sealed record Plan(MethodBase Target, List<Mapping> Mappings, string Protocol, int UnmapParam = -1, string? After = null, string? Passes = null);

    /// <summary>What to do with a call: replace or wrap it, leave it alone, or (<paramref name="Loose"/>) say that it can't be kept in.</summary>
    private sealed record Verdict(MethodInfo? Replacement, Plan? Plan, string? Loose);
    private static readonly Verdict Nothing = new(null, null, null);

    private static readonly HashSet<string> Listings = new(StringComparer.Ordinal)
    {
        "GetFiles", "GetDirectories", "GetFileSystemEntries", "EnumerateFiles", "EnumerateDirectories", "EnumerateFileSystemEntries",
    };

    /// <summary>
    /// Rewrites the assembly if it makes any such call. Returns false (and leaves the outputs null) when there is nothing to change
    /// or the assembly can't be rewritten (a mixed-mode or ReadyToRun image, say): load the original then.
    /// </summary>
    public static bool TryRewrite(byte[] dll, byte[]? portablePdb, out byte[]? newDll, out byte[]? newPdb, out int calls) =>
        TryRewrite(dll, portablePdb, out newDll, out newPdb, out calls, out _);

    /// <summary>
    /// The same for a slot. What can't be kept in is noted there (<see cref="SlotBarrier.Loose"/>), and in a throwaway processor or while a test keeps the slot away from
    /// real devices such an assembly throws: its calls would reach the real room.
    /// </summary>
    public static bool TryRewrite(Core.ProgramSlot? slot, string name, byte[] dll, byte[]? portablePdb, out byte[]? newDll, out byte[]? newPdb, out int calls)
    {
        var done = TryRewrite(dll, portablePdb, out newDll, out newPdb, out calls, out var loose);
        if (loose.Count > 0) NotKept(slot, $"{name} uses {string.Join(", ", loose.Take(3))}{(loose.Count > 3 ? $" and {loose.Count - 3} more" : "")}");
        return done;
    }

    private static readonly string RuntimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "";
    private static bool InRuntime(string assembly) => File.Exists(Path.Combine(RuntimeDir, assembly + ".dll"));
    private static readonly Lazy<HashSet<string>> HostLibraries = new(() => new((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "").Split(Path.PathSeparator).Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// For a library the program doesn't bring and .NET doesn't have, so that the copy OpenVP uses itself is taken, which nobody rewrites. Names that start with System are left out:
    /// calls into those are looked at one by one.
    /// </summary>
    public static void NoteHostLibrary(Core.ProgramSlot? slot, string simpleName)
    {
        if (slot == null || simpleName.StartsWith("System.", StringComparison.Ordinal) || simpleName.StartsWith("OpenVP.", StringComparison.Ordinal) || InRuntime(simpleName)) return;
        if (HostLibraries.Value.Contains(simpleName)) NotKept(slot, $"The program uses OpenVP's own copy of {simpleName}.dll");
    }

    private static void NotKept(Core.ProgramSlot? slot, string what)
    {
        if (slot == null) return;
        slot.Io.Barrier.AddLoose(what);
        if (!slot.Processor.Isolated && !slot.Io.Redirects.Fence.IsUp) return;
        slot.Processor.IsolationRefusal = $"{what}, which can't be kept away from real devices, so it isn't run {(slot.Processor.Isolated ? "in a throwaway processor" : "during an automatic test")}.";
        throw new NotSupportedException(slot.Processor.IsolationRefusal);
    }

    /// <summary>Whether nothing in the assembly has to be looked at: it names no .NET type that <see cref="ProgramBarrier"/> cares about and no native library. Quick; most libraries end here.</summary>
    private static bool IsQuiet(byte[] dll)
    {
        using var pe = new PEReader(new MemoryStream(dll));
        if (pe.PEHeaders.CorHeader is not { } cor || (cor.Flags & CorFlags.ILOnly) == 0) return false;
        var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        if (System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetTableRowCount(md, System.Reflection.Metadata.Ecma335.TableIndex.ImplMap) > 0) return false;
        foreach (var h in md.TypeReferences)
        {
            var t = md.GetTypeReference(h);
            if (t.ResolutionScope.Kind == System.Reflection.Metadata.HandleKind.TypeReference) continue; // nested: its outer type is in the table too
            if (ProgramBarrier.Concerns(md.GetString(t.Namespace) + "." + md.GetString(t.Name))) return false;
        }
        return true;
    }

    private static bool TryRewrite(byte[] dll, byte[]? portablePdb, out byte[]? newDll, out byte[]? newPdb, out int calls, out IReadOnlyCollection<string> loose)
    {
        newDll = null; newPdb = null; calls = 0;
        loose = ["code that OpenVP can't read"];
        if (!Enabled) { loose = ["plain .NET calls, which OPENVP_REWRITE_SYSTEM_CALLS=0 leaves alone"]; return false; }
        try
        {
            if (IsQuiet(dll)) { loose = []; return false; }
            var rp = new ReaderParameters { InMemory = true, ReadingMode = ReadingMode.Immediate };
            if (portablePdb != null)
            {
                rp.ReadSymbols = true;
                rp.SymbolStream = new MemoryStream(portablePdb);
                rp.SymbolReaderProvider = new PortablePdbReaderProvider();
            }
            using var module = ModuleDefinition.ReadModule(new MemoryStream(dll), rp);
            if (!module.IsMain || (module.Attributes & ModuleAttributes.ILOnly) == 0) return false;

            var found = new SortedSet<string>(StringComparer.Ordinal);
            calls = Rewrite(module, found);
            loose = found;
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
            loose = ["code that OpenVP can't read"];
            return false;
        }
    }

    private static int Rewrite(ModuleDefinition module, SortedSet<string> loose)
    {
        var verdicts = new Dictionary<string, Verdict>(StringComparer.Ordinal);
        var wrappers = new Dictionary<string, MethodDefinition>(StringComparer.Ordinal);
        TypeDefinition? holder = null;
        var count = 0;

        foreach (var type in module.GetTypes().ToList())
        {
            if (type is { IsImport: true, IsInterface: false }) loose.Add($"the COM class {type.FullName}");
            foreach (var method in type.Methods)
            {
                if (method.IsPInvokeImpl) loose.Add($"native code ({method.PInvokeInfo?.Module?.Name ?? "?"}: {method.Name})");
                if (!method.HasBody) continue;
                var instructions = method.Body.Instructions;
                for (var i = 0; i < instructions.Count; i++)
                {
                    var ins = instructions[i];
                    if (ins.OpCode.Code == Code.Calli) { loose.Add("a call through a function pointer"); continue; }
                    var pointer = ins.OpCode.Code is Code.Ldftn or Code.Ldvirtftn; // a delegate of the method
                    if (!pointer && ins.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj or Code.Jmp)) continue;
                    if (ins.Operand is not MethodReference called || Outside(called) is not { } mr) continue;
                    var owner = Name(mr.DeclaringType);
                    if (!ProgramBarrier.Concerns(owner)) continue;

                    // A constructor that a derived class calls on itself isn't the same as making one.
                    var chained = ins.OpCode.Code == Code.Call && mr.Name == ".ctor";
                    var key = (chained ? "base " : "") + mr.FullName;
                    if (!verdicts.TryGetValue(key, out var v)) verdicts[key] = v = Judge(mr, owner, chained);
                    if (v.Loose != null) { loose.Add(v.Loose); continue; }
                    if (chained && owner == "System.Net.WebClient" && !type.Methods.Any(m => m.Name == "GetWebRequest" && m.IsVirtual)) { loose.Add($"a class based on {owner}"); continue; }
                    if (v.Replacement == null && v.Plan == null) continue;

                    if (ins.OpCode.Code == Code.Jmp) { loose.Add($"{owner}.{mr.Name}"); continue; }
                    if (i > 0 && instructions[i - 1] is { OpCode.OpCodeType: OpCodeType.Prefix } prefix)
                    {
                        if (prefix.OpCode.Code != Code.Tail) { loose.Add($"{owner}.{mr.Name}"); continue; } // constrained.: through a type parameter
                        prefix.OpCode = OpCodes.Nop;
                    }
                    if (ins.OpCode.Code == Code.Ldvirtftn)
                    {
                        // dup; ldvirtftn: the copy of the object is only there to find the method.
                        if (i == 0 || instructions[i - 1].OpCode.Code != Code.Dup) { loose.Add($"{owner}.{mr.Name}"); continue; }
                        instructions[i - 1].OpCode = OpCodes.Nop;
                    }

                    MethodReference target;
                    if (v.Replacement != null)
                    {
                        target = module.ImportReference(v.Replacement);
                        if (v.Replacement.IsGenericMethodDefinition) target = Instance(target, mr is GenericInstanceMethod gm ? gm.GenericArguments : ((GenericInstanceType)mr.DeclaringType).GenericArguments);
                    }
                    else
                    {
                        var opcode = pointer ? mr.HasThis ? OpCodes.Callvirt : OpCodes.Call : ins.OpCode;
                        var plain = mr.GetElementMethod();
                        var wkey = opcode.Code + " " + plain.FullName;
                        if (!wrappers.TryGetValue(wkey, out var wrapper))
                        {
                            holder ??= AddHolder(module);
                            wrappers[wkey] = wrapper = MakeWrapper(module, holder, plain, opcode, v.Plan!, wrappers.Count);
                        }
                        target = mr is GenericInstanceMethod g ? Instance(wrapper, g.GenericArguments) : wrapper;
                    }
                    ins.OpCode = pointer ? OpCodes.Ldftn : OpCodes.Call;
                    ins.Operand = target;
                    count++;
                }
            }
        }
        return count;
    }

    private static GenericInstanceMethod Instance(MethodReference m, IEnumerable<TypeReference> args)
    {
        var g = new GenericInstanceMethod(m);
        foreach (var a in args) g.GenericArguments.Add(a);
        return g;
    }

    /// <summary>The call as one on the .NET (or other library's) class it ends up in, or null for the program's own. A call can name a class of the program that only inherits the method.</summary>
    private static MethodReference? Outside(MethodReference mr)
    {
        if (mr.DeclaringType is ArrayType || mr is MethodDefinition) return null;
        if (mr.DeclaringType.GetElementType().Scope is AssemblyNameReference) return mr;
        var t = mr.DeclaringType.GetElementType() as TypeDefinition;
        for (var n = 0; t != null && n < 100; n++)
        {
            if (t.Methods.Any(m => m.Name == mr.Name && m.Parameters.Count == mr.Parameters.Count && m.Parameters.Select(p => SigNames.Of(p.ParameterType)).SequenceEqual(mr.Parameters.Select(p => SigNames.Of(p.ParameterType))))) return null;
            if (t.BaseType is not { } b) return null;
            if (b.GetElementType() is TypeDefinition own) { t = own; continue; }
            if (b.GetElementType().Scope is not AssemblyNameReference || b is GenericInstanceType || mr is GenericInstanceMethod) return null;
            var up = new MethodReference(mr.Name, mr.ReturnType, b) { HasThis = mr.HasThis, ExplicitThis = mr.ExplicitThis, CallingConvention = mr.CallingConvention };
            foreach (var p in mr.Parameters) up.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, p.ParameterType));
            return up;
        }
        return null;
    }

    private static string KeyOf(MethodReference mr) => Name(mr.DeclaringType) + "::" + mr.Name + "(" + string.Join(",", mr.Parameters.Select(p => SigNames.Of(p.ParameterType))) + ")";

    // .NET's own methods are the same for every program.
    private static readonly ConcurrentDictionary<string, Verdict> Known = new(StringComparer.Ordinal);

    private static Verdict Judge(MethodReference mr, string owner, bool chained)
    {
        var element = mr.GetElementMethod();
        var key = $"{(chained ? "base " : "")}{KeyOf(element)}`{element.GenericParameters.Count} {(mr.HasThis ? "" : "static ")}{(mr.DeclaringType.GetElementType().Scope as AssemblyNameReference)?.Name}";
        if (Makes(mr) is { } made) return new(null, null, made); // depends on what the program makes with it
        if (Known.TryGetValue(key, out var v)) return v;
        v = JudgeNew(element, owner, chained);
        return Known.Count < 20_000 ? Known.GetOrAdd(key, v) : v;
    }

    /// <summary>.NET makes one of these by itself for <c>new Lazy&lt;HttpClient&gt;()</c> and the like, so it isn't one that asks before it connects.</summary>
    private static string? Makes(MethodReference mr)
    {
        var owner = Name(mr.DeclaringType);
        var args = owner switch
        {
            "System.Lazy`1" when mr.Name == ".ctor" && !mr.Parameters.Any(p => SigNames.Of(p.ParameterType).StartsWith("System.Func", StringComparison.Ordinal) || SigNames.Of(p.ParameterType) == "!0") => ((GenericInstanceType)mr.DeclaringType).GenericArguments,
            "System.Runtime.CompilerServices.ConditionalWeakTable`2" when mr.Name == "GetOrCreateValue" => ((GenericInstanceType)mr.DeclaringType).GenericArguments,
            "System.Threading.LazyInitializer" when mr is GenericInstanceMethod g && !mr.Parameters.Any(p => SigNames.Of(p.ParameterType).StartsWith("System.Func", StringComparison.Ordinal)) => g.GenericArguments,
            _ => null
        };
        return args?.Any(a => a.IsGenericParameter || ProgramBarrier.IsMapped(Name(a.GetElementType()))) == true ? $"{owner} to make {args[^1].Name}" : null;
    }

    private static Verdict JudgeNew(MethodReference mr, string owner, bool chained)
    {
        if (Replacements.TryGetValue(KeyOf(mr), out var name) && !(owner == "System.Activator" && mr.GenericParameters.Count == 0) && !(owner == "System.Reflection.MethodInfo" && mr.GenericParameters.Count == 0))
        {
            if (!chained)
            {
                var ps = mr.Parameters.Select(p => SigNames.Of(p.ParameterType)).ToList();
                if (mr.HasThis && mr.Name != ".ctor") ps.Insert(0, SigNames.Of(mr.DeclaringType));
                if (owner is "System.Linq.Expressions.Expression`1") ps[0] = "System.Linq.Expressions.Expression`1<!!0>";
                var arity = owner is "System.Linq.Expressions.Expression`1" ? 1 : mr.GenericParameters.Count;
                var to = Calls.GetMethods().FirstOrDefault(m => m.Name == name && m.GetGenericArguments().Length == arity && m.GetParameters().Select(x => SigNames.Of(x.ParameterType)).SequenceEqual(ps));
                return to != null ? new(to, null, null) : new(null, null, $"{owner}.{mr.Name}");
            }
            else if (owner == "System.Net.Http.HttpClientHandler") return new(null, new Plan(typeof(HttpClientHandler).GetConstructor(Type.EmptyTypes)!, [], "", After: "GuardHandler"), null);
            else if (owner == "System.Net.Http.HttpClient") return new(null, new Plan(typeof(HttpClient).GetConstructor(Type.EmptyTypes)!, [], "", After: DefaultHandler), null);
            else if (owner != "System.Net.WebClient") return new(null, null, $"a class based on {owner}");
        }
        // By name it is found through the program's own load context, which looks at what it loads.
        if (owner == "System.Reflection.Assembly" && mr.Name == "Load" && mr.Parameters.Count == 1 && mr.Parameters[0].ParameterType.FullName is "System.String" or "System.Reflection.AssemblyName") return Nothing;
        if (owner == "System.Activator" && mr.Name == "CreateInstance" && mr.Parameters.Count > 0 && mr.Parameters[0].ParameterType.FullName == "System.String") return new(null, null, "System.Activator.CreateInstance with an assembly's name");
        // A number for a file that is open already: it could be another program's connection.
        if (owner == "System.IO.FileStream" && mr.Name == ".ctor" && mr.Parameters[0].ParameterType.FullName == "System.IntPtr") return new(null, null, "new System.IO.FileStream with a handle");
        var plan = PlanFor(mr, out var loose);
        if (loose != null) return new(null, null, loose);
        if (plan != null) return new(null, plan, null);
        loose = ProgramBarrier.WhyNot(owner, mr.Name, () => TypeOf(mr) is { } t && (owner.StartsWith("System.", StringComparison.Ordinal) || InRuntime(t.Assembly.GetName().Name!)));
        return loose == null ? Nothing : new(null, null, loose);
    }

    private const string DefaultHandler = "DefaultHandler";

    private static string Name(TypeReference t) => t is GenericInstanceType g ? Name(g.ElementType) : t.DeclaringType != null ? Name(t.DeclaringType) + "+" + t.Name : (t.Namespace.Length > 0 ? t.Namespace + "." + t.Name : t.Name);

    // Owners outside System.IO and System.Xml that open a file by its name. In a room those names go to the host as ever.
    private static readonly HashSet<string> FileOwners = new(StringComparer.Ordinal)
    {
        "System.Data.DataSet", "System.Data.DataTable", "System.Resources.ResourceReader", "System.Resources.ResourceWriter", "System.Diagnostics.TextWriterTraceListener", "System.Diagnostics.XmlWriterTraceListener",
        "System.Diagnostics.DelimitedListTraceListener", "System.Diagnostics.FileVersionInfo", "System.Security.Cryptography.X509Certificates.X509Certificate", "System.Security.Cryptography.X509Certificates.X509Certificate2",
        "System.Security.Cryptography.X509Certificates.X509Certificate2Collection", "System.Security.Cryptography.X509Certificates.X509CertificateLoader", "System.Formats.Tar.TarFile", "System.Formats.Tar.TarEntry", "System.Reflection.AssemblyName",
    };

    /// <summary>A text argument that names a file or an address, by its name.</summary>
    private static bool NamesFile(string p) => PathNames.Contains(p) || p.EndsWith("File", StringComparison.OrdinalIgnoreCase) || p.EndsWith("FileName", StringComparison.OrdinalIgnoreCase) || p.EndsWith("FilePath", StringComparison.OrdinalIgnoreCase)
        || p.EndsWith("Uri", StringComparison.OrdinalIgnoreCase) || p.EndsWith("Url", StringComparison.OrdinalIgnoreCase) || p is "directory" or "path";

    private static bool NamesHost(string p) => HostNames.Contains(p) || UrlNames.Contains(p) || p.Contains("host", StringComparison.OrdinalIgnoreCase) || p.EndsWith("Uri", StringComparison.OrdinalIgnoreCase);

    /// <summary>Which arguments of this call to map or look at, or null to leave it alone. <paramref name="loose"/>: it takes an address in a way that can't be mapped.</summary>
    private static Plan? PlanFor(MethodReference mr, out string? loose)
    {
        loose = null;
        var owner = Name(mr.DeclaringType);
        if (PlanReflection(mr, owner) is { } reflection) return reflection;
        var isNet = NetTypes.TryGetValue(owner, out var protocol);
        var isFile = !isNet && owner != "System.IO.Path" &&
                     (owner.StartsWith("System.IO.", StringComparison.Ordinal) || owner.StartsWith("System.Xml.", StringComparison.Ordinal));
        var guardOnly = FileOwners.Contains(owner);
        if (!isNet && !isFile && !guardOnly) return null;

        var target = Resolve(mr);
        if (target == null)
        {
            // Not a call this .NET has. If the class is, nobody knows what it would do.
            if (isNet && TypeOf(mr) == null) loose = $"{owner} of a library";
            return null;
        }
        var ps = target.GetParameters();
        var maps = new List<Mapping>();
        var receives = isNet && target.Name.Contains("Receive", StringComparison.Ordinal); // the address says where to listen, or is filled in
        for (var i = 0; i < ps.Length; i++)
        {
            var p = ps[i];
            var t = p.ParameterType;
            var name = p.Name ?? "";
            if (t.IsByRef) continue; // Receive(ref IPEndPoint remoteEP) and the like report where data came from
            if (!isNet)
            {
                if (t != typeof(string)) continue;
                if (owner == "System.IO.DirectoryInfo" && target.Name == "CreateSubdirectory") continue; // relative to that folder, and .NET keeps it inside
                if (name == "pathToTarget") maps.Add(new Mapping(Kind.GuardLink, i));
                else if (isFile && PathNames.Contains(name)) maps.Add(new Mapping(Kind.Path, i));
                else if (NamesFile(name)) maps.Add(new Mapping(Kind.GuardPath, i));
                continue;
            }
            if (t == typeof(string) && NamesFile(name) && !UrlNames.Contains(name)) { maps.Add(new Mapping(Kind.GuardPath, i)); continue; }
            if (receives || name.StartsWith("local", StringComparison.OrdinalIgnoreCase)) continue; // binding a local port, not a destination
            var nextIsPort = i + 1 < ps.Length && ps[i + 1].ParameterType == typeof(int) && ps[i + 1].Name is "port" or "remotePort";
            var setsBase = target.Name == "set_BaseAddress" && name == "value";
            if (owner == "System.Net.Dns") { if (t == typeof(string) && NamesHost(name)) maps.Add(new Mapping(Kind.Name, i)); else if (t == typeof(IPAddress)) maps.Add(new Mapping(Kind.NameAddress, i)); }
            else if (owner == "System.Net.NetworkInformation.Ping")
            {
                if (t == typeof(string) && NamesHost(name)) maps.Add(new Mapping(Kind.PingName, i));
                else if (t == typeof(IPAddress)) maps.Add(new Mapping(Kind.PingAddress, i));
            }
            else if (t == typeof(string) && HostNames.Contains(name) && nextIsPort) { maps.Add(new Mapping(Kind.HostPort, i, i + 1)); i++; }
            else if (t == typeof(IPAddress) && nextIsPort) { maps.Add(new Mapping(Kind.AddressPort, i, i + 1)); i++; }
            else if (t == typeof(IPAddress[]) && nextIsPort) { maps.Add(new Mapping(Kind.Addresses, i, i + 1)); i++; }
            else if (t == typeof(IPEndPoint)) maps.Add(new Mapping(Kind.IPEndPoint, i));
            else if (t == typeof(EndPoint)) maps.Add(new Mapping(Kind.EndPoint, i));
            else if (t == typeof(Uri) && (UrlNames.Contains(name) || setsBase || target.Name == "set_RequestUri")) maps.Add(new Mapping(Kind.Uri, i));
            else if (t == typeof(string) && (UrlNames.Contains(name) || setsBase)) maps.Add(new Mapping(Kind.Url, i));
            else if (t == typeof(SocketAsyncEventArgs)) { if (target.Name is "ConnectAsync" or "SendToAsync") maps.Add(new Mapping(Kind.Args, i)); }
            else if (target.Name is "JoinMulticastGroup" or "DropMulticastGroup") { }
            else if (t == typeof(Uri) || t == typeof(IPAddress) || t == typeof(IPAddress[]) || t == typeof(SocketAddress) || t == typeof(SocketInformation) || t == typeof(SafeSocketHandle) || t == typeof(string) && NamesHost(name))
            {
                loose = $"{(target.IsConstructor ? "new " + owner : owner + "." + target.Name)} with a {t.Name}";
                return null;
            }
        }
        string? after = null;
        var instance = !target.IsStatic && !target.IsConstructor;
        if (typeof(WebRequest).IsAssignableFrom(target.DeclaringType))
        {
            if (target is MethodInfo { IsStatic: true } make && typeof(WebRequest).IsAssignableFrom(make.ReturnType)) after = "GuardRequest";
            else if (instance && target.Name is "GetResponse" or "GetResponseAsync" or "BeginGetResponse" or "GetRequestStream" or "GetRequestStreamAsync" or "BeginGetRequestStream") maps.Add(new Mapping(Kind.Check, -1, Helper: "GuardSend"));
        }
        if (owner == "System.Net.WebClient" && target.Name == "GetWebRequest") after = "GuardSend";
        if (owner == "System.Net.WebSockets.ClientWebSocket" && target.Name == "ConnectAsync") maps.Add(new Mapping(Kind.Check, -1, Helper: "GuardWebSocket"));
        if (instance && owner is "System.IO.FileInfo" or "System.IO.DirectoryInfo" or "System.IO.FileSystemInfo" && !target.Name.StartsWith("get_", StringComparison.Ordinal) && target.Name is not ("ToString" or "Refresh" or "GetHashCode" or "Equals" or "GetType"))
            maps.Add(new Mapping(Kind.Check, -1, Helper: "GuardInfo"));
        if (maps.Count == 0 && after == null) return null;
        var unmap = -1;
        if (owner == "System.IO.Directory" && Listings.Contains(target.Name) && target is MethodInfo mi &&
            (mi.ReturnType == typeof(string[]) || mi.ReturnType == typeof(IEnumerable<string>)) && maps[0].Kind == Kind.Path && maps[0].Param == 0)
            unmap = 0;
        return new Plan(target, maps, protocol ?? "tcp", unmap, after);
    }

    /// <summary>Calls that run or make something named at run time: what that is gets looked at first.</summary>
    private static Plan? PlanReflection(MethodReference mr, string owner)
    {
        const string member = "GuardMember";
        var looks = owner switch
        {
            "System.Reflection.PropertyInfo" or "System.Reflection.FieldInfo" when mr.Name is "GetValue" or "GetValueDirect" => true,
            "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" or "System.Reflection.ConstructorInfo" => mr.Name is "Invoke",
            "System.Reflection.PropertyInfo" or "System.Reflection.FieldInfo" => mr.Name is "SetValue" or "SetValueDirect",
            "System.Type" or "System.Reflection.TypeInfo" => mr.Name == "InvokeMember",
            "System.Linq.Expressions.LambdaExpression" => mr.Name is "Compile" or "CompileToMethod",
            _ => false
        };
        var delegates = owner == "System.Delegate" && mr.Name == "CreateDelegate" || mr.Name == "CreateDelegate" && owner is "System.Reflection.MethodInfo" or "System.Reflection.Emit.DynamicMethod";
        var argument = owner == "System.Activator" && mr.Name == "CreateInstance" || owner == "System.Reflection.Emit.ILGenerator" && mr.Name is "Emit" or "EmitCall"
            || owner is "System.Reflection.MethodInvoker" or "System.Reflection.ConstructorInvoker" && mr.Name == "Create";
        var binder = owner == "Microsoft.CSharp.RuntimeBinder.Binder" && mr.Name is "InvokeMember" or "InvokeConstructor" or "SetMember";
        var query = owner == "System.Linq.Queryable";
        if (!looks && !delegates && !argument && !binder && !query) return null;
        if (Resolve(mr) is not { } target) return null;
        var ps = target.GetParameters();
        var maps = new List<Mapping>();
        if (looks && !target.IsStatic) maps.Add(new Mapping(Kind.Check, -1, Helper: owner == "System.Linq.Expressions.LambdaExpression" ? "GuardExpression" : mr.Name.StartsWith("GetValue", StringComparison.Ordinal) ? "GuardRead" : member));
        for (var i = 0; i < ps.Length; i++)
        {
            var t = ps[i].ParameterType;
            // The first type given to CreateInstance is what is made; the others say nothing.
            if (argument && (typeof(MethodBase).IsAssignableFrom(t) || t == typeof(Type) && i == 0) || delegates && t == typeof(MethodInfo)) maps.Add(new Mapping(Kind.Check, i, Helper: member));
            else if (query && typeof(System.Linq.Expressions.Expression).IsAssignableFrom(t)) maps.Add(new Mapping(Kind.Check, i, Helper: "GuardExpression"));
        }
        if (binder) return new Plan(target, maps, "", Passes: "GuardBinder");
        if (delegates) return new Plan(target, maps, "", After: "GuardDelegate");
        return maps.Count == 0 ? null : new Plan(target, maps, "");
    }

    private static Type? TypeOf(MethodReference mr)
    {
        if (mr.DeclaringType.GetElementType().Scope is not AssemblyNameReference scope) return null;
        try { return Type.GetType(Name(mr.DeclaringType) + ", " + scope.Name, throwOnError: false); }
        catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException) { return null; }
    }

    /// <summary>The method the runtime will bind this reference to, found by reflection on the running .NET.</summary>
    private static MethodBase? Resolve(MethodReference mr)
    {
        if (TypeOf(mr) is not { } type) return null;

        var want = mr.Parameters.Select(p => SigNames.Of(p.ParameterType)).ToArray();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        IEnumerable<MethodBase> candidates = mr.Name == ".ctor"
            ? type.GetConstructors(flags)
            : Hierarchy(type).SelectMany(t => t.GetMethods(flags)).Where(m => m.Name == mr.Name && (m.IsGenericMethodDefinition ? m.GetGenericArguments().Length : 0) == mr.GenericParameters.Count);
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

    private static MethodDefinition MakeWrapper(ModuleDefinition module, TypeDefinition holder, MethodReference mr, OpCode opcode, Plan plan, int n)
    {
        var ctor = opcode.Code == Code.Newobj;
        var instance = mr.HasThis && !ctor;
        var w = new MethodDefinition($"{(mr.Name == ".ctor" ? "New" : mr.Name)}_{n}", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Void);
        foreach (var g in mr.GenericParameters) w.GenericParameters.Add(new GenericParameter(g.Name, w));
        w.ReturnType = ctor ? mr.DeclaringType : Own(mr.ReturnType, w);
        if (instance) w.Parameters.Add(new ParameterDefinition("self", ParameterAttributes.None, mr.DeclaringType));
        var first = instance ? 1 : 0;
        for (var i = 0; i < mr.Parameters.Count; i++)
            w.Parameters.Add(new ParameterDefinition(mr.Parameters[i].Name is { Length: > 0 } pn ? pn : "a" + i, ParameterAttributes.None, Own(mr.Parameters[i].ParameterType, w)));

        var il = w.Body.GetILProcessor();
        ParameterDefinition P(int i) => w.Parameters[first + i];
        // Which socket it is about, for its protocol: the object, or for an extension method the first argument.
        void Owner()
        {
            if (instance) il.Emit(OpCodes.Ldarg, w.Parameters[0]);
            else if (plan.Target.GetParameters() is [{ ParameterType: var t }, ..] && t == typeof(Socket)) il.Emit(OpCodes.Ldarg, w.Parameters[0]);
            else il.Emit(OpCodes.Ldnull);
        }
        MethodReference Helper(string name) => module.ImportReference(Calls.GetMethod(name)!);

        VariableDefinition? original = null;
        if (plan.UnmapParam >= 0)
        {
            original = new VariableDefinition(module.TypeSystem.String);
            w.Body.Variables.Add(original);
            il.Emit(OpCodes.Ldarg, P(plan.UnmapParam));
            il.Emit(OpCodes.Stloc, original);
        }
        foreach (var m in plan.Mappings)
        {
            switch (m.Kind)
            {
                case Kind.Check:
                    il.Emit(OpCodes.Ldarg, m.Param < 0 ? w.Parameters[0] : P(m.Param));
                    il.Emit(OpCodes.Call, Helper(m.Helper!));
                    break;
                case Kind.HostPort: case Kind.AddressPort: case Kind.Addresses:
                    il.Emit(OpCodes.Ldarga, P(m.Param));
                    il.Emit(OpCodes.Ldarga, P(m.Port));
                    Owner();
                    il.Emit(OpCodes.Ldstr, plan.Protocol);
                    il.Emit(OpCodes.Call, Helper(m.Kind switch { Kind.HostPort => "MapHostPort", Kind.AddressPort => "MapAddressPort", _ => "MapAddresses" }));
                    break;
                case Kind.IPEndPoint: case Kind.EndPoint:
                    il.Emit(OpCodes.Ldarg, P(m.Param));
                    Owner();
                    il.Emit(OpCodes.Ldstr, plan.Protocol);
                    il.Emit(OpCodes.Call, Helper(m.Kind == Kind.IPEndPoint ? "MapIPEndPoint" : "MapEndPoint"));
                    il.Emit(OpCodes.Starg, P(m.Param));
                    break;
                case Kind.Args:
                    il.Emit(OpCodes.Ldarg, P(m.Param));
                    Owner();
                    il.Emit(OpCodes.Ldstr, plan.Protocol);
                    il.Emit(OpCodes.Call, Helper("MapArgs"));
                    break;
                default:
                    il.Emit(OpCodes.Ldarg, P(m.Param));
                    il.Emit(OpCodes.Call, Helper(m.Kind switch
                    {
                        Kind.Path => "MapPath", Kind.Url => "MapUrl", Kind.Uri => "MapUri", Kind.Name => "MapName", Kind.NameAddress => "MapNameAddress", Kind.PingName => "MapPing", Kind.PingAddress => "MapPingAddress",
                        Kind.GuardPath => "GuardPath", _ => "GuardLink"
                    }));
                    il.Emit(OpCodes.Starg, P(m.Param));
                    break;
            }
        }
        foreach (var p in w.Parameters) il.Emit(OpCodes.Ldarg, p);
        if (plan.After == DefaultHandler)
        {
            // base(): the same as base(new HttpClientHandler()).
            il.Emit(OpCodes.Call, Helper(DefaultHandler));
            il.Emit(OpCodes.Call, module.ImportReference(typeof(HttpClient).GetConstructor([typeof(HttpMessageHandler)])!));
            il.Emit(OpCodes.Ret);
            holder.Methods.Add(w);
            return w;
        }
        il.Emit(opcode, mr.HasGenericParameters ? Instance(mr, w.GenericParameters) : mr);
        if (original != null)
        {
            il.Emit(OpCodes.Ldloc, original);
            var listing = ((MethodInfo)plan.Target).ReturnType;
            il.Emit(OpCodes.Call, module.ImportReference(Calls.GetMethod("UnmapResults", [listing, typeof(string)])!));
        }
        if (plan.Passes != null) il.Emit(OpCodes.Call, Helper(plan.Passes));
        if (plan.After != null)
        {
            if (mr.Name == ".ctor") il.Emit(OpCodes.Ldarg, w.Parameters[0]); else il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Call, Helper(plan.After));
        }
        il.Emit(OpCodes.Ret);
        holder.Methods.Add(w);
        return w;
    }

    /// <summary>A type of a generic method's signature, with the wrapper's own type parameters in place of the method's.</summary>
    private static TypeReference Own(TypeReference t, MethodDefinition w)
    {
        switch (t)
        {
            case GenericParameter { Type: GenericParameterType.Method } g: return w.GenericParameters[g.Position];
            case GenericInstanceType i:
                var made = new GenericInstanceType(i.ElementType);
                foreach (var a in i.GenericArguments) made.GenericArguments.Add(Own(a, w));
                return made;
            case ByReferenceType b: return new ByReferenceType(Own(b.ElementType, w));
            case ArrayType a: return a.IsVector ? new ArrayType(Own(a.ElementType, w)) : t;
            default: return t;
        }
    }
}
