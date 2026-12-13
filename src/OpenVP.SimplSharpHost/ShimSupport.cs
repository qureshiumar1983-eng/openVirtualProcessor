using System.Reflection;
using System.Text.RegularExpressions;

namespace OpenVP.SimplSharpHost;

/// <summary>
/// Whether an entry of the unsupported log (docs/unsupported.md) for a SIMPL# API is something the API shim implements now, so a row written
/// by an older build disappears from the file and the dashboard once the type or member is added. The server gives this to
/// <c>UnsupportedLog.SetSupportCheck</c> next to the SIMPL Windows check.
/// </summary>
public static class ShimSupport
{
    private static Assembly? _shim;
    private static bool _tried;

    private static Assembly? Shim()
    {
        if (_tried) return _shim;
        _tried = true;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "OpenVP.SimplSharp.dll");
            _shim = File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
        catch (Exception e) when (e is IOException or BadImageFormatException) { _shim = null; }
        return _shim;
    }

    public static bool IsSupported(string kind, string name) => IsSupported(Shim(), kind, name);

    public static bool IsSupported(Assembly? shim, string kind, string name)
    {
        if (kind.Equals("SIMPL# type", StringComparison.OrdinalIgnoreCase)) return shim?.GetType(name) != null;
        if (kind.Equals("SIMPL# member", StringComparison.OrdinalIgnoreCase))
            return shim?.GetType(CompatReport.OwnerOf(name)) is { } type && CompatScanner.IsMemberSupported(type, name);
        if (kind.Equals(".NET API", StringComparison.OrdinalIgnoreCase))
        {
            var typeOnly = TypeEntry().Match(name); // "Ns.Type (Assembly)"
            if (typeOnly.Success) return Runtime(typeOnly.Groups["type"].Value, typeOnly.Groups["asm"].Value) != null;
            return Runtime(CompatReport.OwnerOf(name), null) is { } t && CompatScanner.IsMemberSupported(t, name);
        }
        return false;
    }

    private static readonly Regex TypeEntryRegex = new(@"^(?<type>[^ (]+) \((?<asm>[^()]+)\)$");
    private static Regex TypeEntry() => TypeEntryRegex;

    private static Type? Runtime(string type, string? assembly)
    {
        try { return Type.GetType(assembly == null ? type : type + ", " + assembly, throwOnError: false); }
        catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException or TypeLoadException) { return null; }
    }
}
