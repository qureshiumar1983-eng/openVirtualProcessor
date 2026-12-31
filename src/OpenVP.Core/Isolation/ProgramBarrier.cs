using System.Reflection;
using System.Runtime.Loader;

namespace OpenVP.Core.Isolation;

/// <summary>
/// What of .NET a program may use while it is kept away from real devices (a throwaway processor, a slot under an automatic test). Used twice: on a program's code as
/// it is loaded (SystemCallRewriter), and at run time on what it reaches by reflection.
/// <para>
/// It is an allow-list: the namespaces and types below are harmless or are handled call by call; anything else that belongs to .NET (or to OpenVP) isn't kept in.
/// This is a barrier inside one process, not an operating-system sandbox: see docs/version-bisect.md, "What the barrier is".
/// </para>
/// </summary>
public static class ProgramBarrier
{
    private static HashSet<string> Set(string names) => new(names.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    // Nothing in these reaches a device, a file or another program by itself, except the types in Look.
    private static readonly HashSet<string> FreeNamespaces = Set("""
        System System.Collections System.Collections.Generic System.Collections.Concurrent System.Collections.ObjectModel System.Collections.Specialized System.Collections.Immutable
        System.Collections.Frozen System.Linq System.Text System.Text.RegularExpressions System.Text.Json System.Text.Json.Serialization System.Text.Json.Serialization.Metadata
        System.Text.Json.Nodes System.Text.Encodings.Web System.Text.Unicode System.Threading System.Threading.Tasks System.Threading.Tasks.Sources System.Threading.Tasks.Dataflow
        System.Threading.Channels System.Timers System.Globalization System.Numerics System.Buffers System.Buffers.Binary System.Buffers.Text System.ComponentModel
        System.ComponentModel.DataAnnotations System.ComponentModel.DataAnnotations.Schema System.ComponentModel.Design System.ComponentModel.Design.Serialization
        System.Diagnostics.CodeAnalysis System.Diagnostics.Contracts System.Diagnostics.Tracing System.Diagnostics.Metrics System.Diagnostics.SymbolStore
        System.Runtime System.Runtime.CompilerServices System.Runtime.ExceptionServices System.Runtime.Serialization System.Runtime.Serialization.Json System.Runtime.Serialization.Formatters
        System.Runtime.Versioning System.Runtime.ConstrainedExecution System.Runtime.Intrinsics System.Runtime.Intrinsics.X86 System.Runtime.Intrinsics.Arm System.Runtime.InteropServices.ComTypes
        System.Security System.Security.Claims System.Security.Principal System.Security.Authentication System.Security.Authentication.ExtendedProtection System.Security.Cryptography
        System.Security.Permissions System.Security.Policy System.Security.AccessControl System.Data.Common System.Data.SqlTypes System.Web System.Drawing System.Dynamic System.Transactions
        System.Windows.Input System.Windows.Markup System.Configuration System.Configuration.Assemblies System.IO.Pipelines System.Security.Cryptography.Pkcs
        System.Net.Security System.Net.Http.Headers System.Net.Mime System.Net.Cache System.Net.WebSockets System.Net.Mail System.Net.NetworkInformation System.Net.Http
        System.Reflection.Metadata.Ecma335 System.Reflection.PortableExecutable Microsoft.Win32.SafeHandles Microsoft.VisualBasic.CompilerServices Microsoft.VisualBasic
        """);

    // Harmless types of namespaces that aren't free as a whole.
    private static readonly HashSet<string> FreeTypes = Set("""
        System.Net.IPAddress System.Net.IPEndPoint System.Net.EndPoint System.Net.DnsEndPoint System.Net.IPNetwork System.Net.IPHostEntry System.Net.SocketAddress
        System.Net.Cookie System.Net.CookieCollection System.Net.CookieContainer System.Net.CookieException System.Net.HttpStatusCode System.Net.HttpVersion System.Net.HttpVersionNumber
        System.Net.DecompressionMethods System.Net.NetworkCredential System.Net.CredentialCache System.Net.ICredentials System.Net.ICredentialsByHost System.Net.ICredentialPolicy
        System.Net.IAuthenticationModule System.Net.AuthenticationManager System.Net.Authorization System.Net.AuthenticationSchemes System.Net.WebException System.Net.WebExceptionStatus
        System.Net.WebUtility System.Net.TransportContext System.Net.ProtocolViolationException System.Net.WebHeaderCollection System.Net.HttpRequestHeader System.Net.HttpResponseHeader
        System.Net.SecurityProtocolType System.Net.ServicePoint System.Net.ServicePointManager System.Net.BindIPEndPoint System.Net.WebRequestMethods System.Net.WebResponse
        System.Net.HttpWebResponse System.Net.FtpWebResponse System.Net.FileWebResponse System.Net.FtpStatusCode System.Net.IWebProxy System.Net.WebProxy System.Net.IWebRequestCreate
        System.Net.HttpContinueDelegate System.Net.DownloadProgressChangedEventArgs System.Net.DownloadProgressChangedEventHandler System.Net.UploadProgressChangedEventArgs
        System.Net.UploadProgressChangedEventHandler System.Net.OpenReadCompletedEventArgs System.Net.OpenReadCompletedEventHandler System.Net.OpenWriteCompletedEventArgs
        System.Net.OpenWriteCompletedEventHandler System.Net.DownloadStringCompletedEventArgs System.Net.DownloadStringCompletedEventHandler System.Net.DownloadDataCompletedEventArgs
        System.Net.DownloadDataCompletedEventHandler System.Net.UploadStringCompletedEventArgs System.Net.UploadStringCompletedEventHandler System.Net.UploadDataCompletedEventArgs
        System.Net.UploadDataCompletedEventHandler System.Net.UploadFileCompletedEventArgs System.Net.UploadFileCompletedEventHandler System.Net.UploadValuesCompletedEventArgs
        System.Net.UploadValuesCompletedEventHandler
        System.Net.Sockets.AddressFamily System.Net.Sockets.SocketType System.Net.Sockets.ProtocolType System.Net.Sockets.ProtocolFamily System.Net.Sockets.SocketFlags
        System.Net.Sockets.SocketException System.Net.Sockets.SocketError System.Net.Sockets.NetworkStream System.Net.Sockets.LingerOption System.Net.Sockets.MulticastOption
        System.Net.Sockets.IPv6MulticastOption System.Net.Sockets.SelectMode System.Net.Sockets.SocketShutdown System.Net.Sockets.SocketOptionLevel System.Net.Sockets.SocketOptionName
        System.Net.Sockets.IOControlCode System.Net.Sockets.UdpReceiveResult System.Net.Sockets.SocketAsyncEventArgs System.Net.Sockets.SocketAsyncOperation
        System.Net.Sockets.SocketInformation System.Net.Sockets.SocketInformationOptions System.Net.Sockets.TransmitFileOptions System.Net.Sockets.IPProtectionLevel
        System.Net.Sockets.IPPacketInformation System.Net.Sockets.SocketReceiveFromResult System.Net.Sockets.SocketReceiveMessageFromResult System.Net.Sockets.SafeSocketHandle
        System.IO.Ports.Parity System.IO.Ports.StopBits System.IO.Ports.Handshake System.IO.Ports.SerialData System.IO.Ports.SerialError System.IO.Ports.SerialPinChange
        System.Linq.Expressions.ExpressionType System.Linq.Expressions.ExpressionVisitor
        """);

    // Types of free namespaces that need a look all the same.
    private static readonly HashSet<string> Look = Set("""
        System.Activator System.AppDomain System.AppContext System.Environment System.Type System.Delegate System.Lazy`1 System.RuntimeMethodHandle System.Threading.LazyInitializer
        System.Linq.Queryable System.ComponentModel.TypeDescriptor System.Runtime.CompilerServices.ConditionalWeakTable`2
        System.Net.Mail.SmtpClient System.Net.NetworkInformation.Ping System.Net.WebSockets.ClientWebSocket System.Net.WebSockets.ClientWebSocketOptions
        System.Net.Http.HttpClient System.Net.Http.HttpClientHandler System.Net.Http.SocketsHttpHandler System.Net.Http.HttpRequestMessage System.Net.Http.WinHttpHandler
        Microsoft.VisualBasic.FileSystem Microsoft.VisualBasic.Interaction Microsoft.VisualBasic.CompilerServices.NewLateBinding Microsoft.VisualBasic.CompilerServices.LateBinding
        Microsoft.VisualBasic.CompilerServices.Versioned
        """);

    // Never kept in, whatever the member ("*") or only these members ("Load*" is every member that starts so). The order doesn't matter.
    private static readonly Dictionary<string, string[]> Never = new(StringComparer.Ordinal)
    {
        ["System.IO.Ports.SerialPort"] = ["*"], ["System.Net.Mail.SmtpClient"] = ["*"], ["System.Net.HttpListener"] = ["*"], ["System.Net.Http.WinHttpHandler"] = ["*"],
        ["System.Net.Sockets.UnixDomainSocketEndPoint"] = ["*"], ["System.Xml.XmlUrlResolver"] = ["*"],
        ["System.Environment"] = ["Exit", "FailFast"], // they would end OpenVP itself
        ["System.AppDomain"] = ["Load", "Execute*", "CreateInstance*"], ["System.Activator"] = ["CreateInstanceFrom"],
        ["System.Type"] = ["GetTypeFromProgID", "GetTypeFromCLSID"], ["System.RuntimeMethodHandle"] = ["GetFunctionPointer"],
        ["System.ComponentModel.TypeDescriptor"] = ["CreateInstance"],
        ["System.Reflection.Assembly"] = ["Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom", "LoadModule", "ReflectionOnlyLoad*", "CreateInstance"], // the overloads that aren't replaced
        ["System.Reflection.Emit.ILGenerator"] = ["EmitCalli"], ["System.Reflection.Emit.DynamicILInfo"] = ["*"],
        ["System.Reflection.Emit.MethodBuilder"] = ["SetMethodBody", "CreateMethodBody"], ["System.Reflection.Emit.TypeBuilder"] = ["DefinePInvokeMethod"], ["System.Reflection.Emit.ModuleBuilder"] = ["DefinePInvokeMethod"],
        ["System.Reflection.Metadata.MetadataUpdater"] = ["*"],
        ["System.Runtime.InteropServices.NativeLibrary"] = ["*"], ["System.Runtime.InteropServices.ComWrappers"] = ["*"],
        ["System.Runtime.InteropServices.Marshal"] = ["GetDelegateForFunctionPointer", "GetObjectForIUnknown", "GetTypedObjectForIUnknown", "GetUniqueObjectForIUnknown", "GetObjectForNativeVariant*", "BindToMoniker", "GetActiveObject"],
        ["System.Runtime.Loader.AssemblyLoadContext"] = ["LoadFromAssemblyPath", "get_Default", "LoadFromNativeImagePath", "LoadFromStream", "LoadUnmanagedDll*"],
        ["Microsoft.Win32.SafeHandles.SafeFileHandle"] = [".ctor"], ["System.Diagnostics.DefaultTraceListener"] = ["set_LogFileName"],
        ["Microsoft.VisualBasic.FileSystem"] = ["*"], ["Microsoft.VisualBasic.Interaction"] = ["Shell", "AppActivate", "CreateObject", "GetObject"],
        ["Microsoft.VisualBasic.CompilerServices.NewLateBinding"] = ["*"], ["Microsoft.VisualBasic.CompilerServices.LateBinding"] = ["*"], ["Microsoft.VisualBasic.CompilerServices.Versioned"] = ["CallByName"],
    };

    // Of these only the named members are harmless.
    private static readonly Dictionary<string, string[]> Only = new(StringComparer.Ordinal)
    {
        ["System.Diagnostics.Process"] = ["GetCurrentProcess", "get_*", "add_*", "remove_*", "Dispose", "Close", "Refresh", "WaitForExit*", "ToString", ".ctor", "set_StartInfo", "set_EnableRaisingEvents"],
    };

    // Namespaces whose calls are looked at one by one and are harmless when nothing above names them. Everything here that takes a path or a member is mapped by the rewriter.
    private static readonly HashSet<string> LookedAt = Set("""
        System.IO System.IO.Compression System.IO.MemoryMappedFiles System.IO.Enumeration System.IO.Hashing System.Formats.Tar System.Formats.Asn1
        System.Xml System.Xml.Linq System.Xml.XPath System.Xml.Xsl System.Xml.Schema System.Xml.Serialization System.Xml.Resolvers
        System.Reflection System.Reflection.Emit System.Reflection.Metadata System.Runtime.InteropServices System.Runtime.InteropServices.Marshalling System.Runtime.Loader System.Runtime.Remoting
        System.Linq.Expressions Microsoft.CSharp.RuntimeBinder System.Diagnostics System.Resources System.Data System.Security.Cryptography.X509Certificates
        """);

    // The network types whose calls the rewriter maps; an address it can't map is refused there.
    private static readonly HashSet<string> Mapped = Set("""
        System.Net.Sockets.TcpClient System.Net.Sockets.UdpClient System.Net.Sockets.Socket System.Net.Sockets.SocketTaskExtensions System.Net.Sockets.TcpListener System.Net.Sockets.SendPacketsElement
        System.Net.Http.HttpClient System.Net.Http.HttpRequestMessage System.Net.Http.HttpClientHandler System.Net.Http.SocketsHttpHandler System.Net.Http.Json.HttpClientJsonExtensions
        System.Net.Http.Json.HttpContentJsonExtensions System.Net.Http.Json.JsonContent
        System.Net.WebRequest System.Net.HttpWebRequest System.Net.FtpWebRequest System.Net.FileWebRequest System.Net.WebClient System.Net.Dns
        System.Net.WebSockets.ClientWebSocket System.Net.WebSockets.ClientWebSocketOptions System.Net.NetworkInformation.Ping
        """);

    /// <summary>The namespace and the outermost type of <c>A.B.Type+Nested</c>, without generic arguments.</summary>
    private static (string Namespace, string Type) Outer(string type)
    {
        var plus = type.IndexOf('+');
        if (plus >= 0) type = type[..plus];
        var dot = type.LastIndexOf('.');
        return (dot < 0 ? "" : type[..dot], type);
    }

    /// <summary>Whether calls on this type have to be looked at: false for the program's own and other libraries' types, and for harmless ones of .NET.</summary>
    public static bool Concerns(string type)
    {
        if (type.StartsWith("OpenVP.", StringComparison.Ordinal)) return true;
        if (!type.StartsWith("System.", StringComparison.Ordinal) && !type.StartsWith("Microsoft.", StringComparison.Ordinal)) return false;
        if (type.EndsWith("Attribute", StringComparison.Ordinal)) return false;
        var (ns, t) = Outer(type);
        if (Look.Contains(t) || Mapped.Contains(t) || Never.ContainsKey(t)) return true;
        return !FreeNamespaces.Contains(ns) && !FreeTypes.Contains(t);
    }

    /// <summary>One of the network types whose calls are mapped one by one.</summary>
    public static bool IsMapped(string type) => Mapped.Contains(type);

    /// <summary>
    /// Why a call that wasn't mapped or replaced can't be kept in, as the name of the call for people; null when it is harmless.
    /// </summary>
    /// <param name="known">Whether the type is one of this .NET. A type of a library the program brings is judged when that library is loaded.</param>
    public static string? WhyNot(string type, string member, Func<bool> known)
    {
        if (!Concerns(type)) return null;
        var (ns, t) = Outer(type);
        var call = member == ".ctor" ? $"new {type}" : $"{type}.{(member.StartsWith("set_", StringComparison.Ordinal) || member.StartsWith("get_", StringComparison.Ordinal) ? member[4..] : member)}";
        if (type.StartsWith("OpenVP.", StringComparison.Ordinal)) return call;
        if (Never.TryGetValue(t, out var no)) return Matches(no, member) ? call : null;
        if (Only.TryGetValue(t, out var yes)) return Matches(yes, member) ? null : call;
        if (Look.Contains(t) || Mapped.Contains(t) || LookedAt.Contains(ns)) return null;
        return known() ? call : null;
    }

    private static bool Matches(string[] members, string member) => members.Any(m => m == "*" || (m.EndsWith('*') ? member.StartsWith(m[..^1], StringComparison.Ordinal) : m == member));

    // ------------------------------------------------------------------ at run time, for what a program reaches by reflection

    private static readonly HashSet<string> FileTypes = Set("""
        System.IO.File System.IO.Directory System.IO.FileInfo System.IO.DirectoryInfo System.IO.FileSystemInfo System.IO.FileStream System.IO.StreamReader System.IO.StreamWriter System.IO.FileSystemWatcher
        System.IO.Compression.ZipFile System.IO.Compression.ZipFileExtensions System.IO.MemoryMappedFiles.MemoryMappedFile System.Formats.Tar.TarFile
        System.Xml.XmlReader System.Xml.XmlWriter System.Xml.XmlDocument System.Xml.XmlTextReader System.Xml.XmlTextWriter System.Xml.Linq.XDocument System.Xml.Linq.XElement System.Xml.XPath.XPathDocument
        """);

    // Reflection on reflection: what the rewriter checks in the program's own code would go unchecked.
    private static readonly HashSet<string> Reflective = Set("""
        Invoke InvokeMember SetValue SetValueDirect CreateDelegate CreateInstance Emit EmitCall Compile CompileToMethod Create LoadFromAssemblyName SetSwitch InvokeConstructor
        """);

    private static string NameOf(Type t)
    {
        if (t.IsGenericType && !t.IsGenericTypeDefinition) t = t.GetGenericTypeDefinition();
        return t.FullName ?? t.Name;
    }

    /// <summary>The type isn't .NET's or OpenVP's, but the program's own or a library's that was loaded (and looked at) with it.</summary>
    private static bool Own(Type t, string name) =>
        name.StartsWith("Crestron.", StringComparison.Ordinal) || AssemblyLoadContext.GetLoadContext(t.Assembly) != AssemblyLoadContext.Default && t.Assembly.GetName().Name?.StartsWith("OpenVP", StringComparison.OrdinalIgnoreCase) != true;

    /// <summary>Why a program that is kept in may not make one of these by reflection, or call it by name; null when it may.</summary>
    public static string? WhyNotType(Type? t)
    {
        if (t == null || t.IsGenericParameter) return null;
        while (t.HasElementType) t = t.GetElementType()!;
        var name = NameOf(t);
        if (Own(t, name)) return null;
        if (t.Namespace == null || !t.Assembly.IsDynamic && !Net(name)) return name; // Interop and the like; a library of OpenVP itself
        var (_, outer) = Outer(name);
        return Mapped.Contains(outer) || FileTypes.Contains(outer) || Never.TryGetValue(outer, out var no) && no[0] == "*" || Only.ContainsKey(outer) ? name : WhyNot(name, ".ctor", () => true);
    }

    private static bool Net(string name) => name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal);

    /// <summary>Why a program that is kept in may not read this by reflection; null when it may.</summary>
    public static string? WhyNotRead(MemberInfo? m) =>
        m?.DeclaringType is { } t && NameOf(t) is var name && !Own(t, name) && !Net(name) && !name.StartsWith("<", StringComparison.Ordinal) ? $"{name}.{m.Name}" : null;

    /// <summary>Why a program that is kept in may not call or set this by reflection; null when it may.</summary>
    public static string? WhyNotMember(MemberInfo? m)
    {
        if (m is Type type) return WhyNotType(type);
        if (m?.DeclaringType is not { } t) return null; // a method the program made while it ran: what it calls was looked at as it was made
        var name = NameOf(t);
        if (Own(t, name)) return null;
        var call = m is ConstructorInfo ? $"new {name}" : $"{name}.{m.Name}";
        if (m.Name.StartsWith("get_", StringComparison.Ordinal) && Net(name)) return null;
        if (Net(name) && m.Name is "Dispose" or "Close" or "ToString" or "GetHashCode" or "Equals") return null;
        if (WhyNotType(t) != null) return call;
        if (!Concerns(name)) return null;
        return Reflective.Contains(m.Name) || m.Name.StartsWith("Load", StringComparison.Ordinal) ? call : WhyNot(name, m is ConstructorInfo ? ".ctor" : m is PropertyInfo ? "set_" + m.Name : m.Name, () => true);
    }
}
