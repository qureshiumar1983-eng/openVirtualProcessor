using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

namespace OpenVP.SimplSharpHost;

/// <summary>
/// One spelling of a type as it appears in a method signature, the same whether it comes from a compiled program's metadata,
/// from Mono.Cecil or from reflection over the API shim or the .NET runtime: <c>int</c>, <c>string</c>, <c>Crestron.SimplSharpPro.ComPort+eComBaudRates</c>,
/// <c>System.Action`1&lt;string&gt;</c>, <c>byte[]</c>, <c>int&amp;</c>, <c>!0</c> (a type's generic parameter), <c>!!0</c> (a method's).
/// The runtime binds a call only when every one of these matches, so comparing them tells whether a call a program makes
/// will find its method. Assembly names are left out on purpose: OpenVP's facades forward Crestron's types by name.
/// </summary>
public static class SigNames
{
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["System.Void"] = "void", ["System.Boolean"] = "bool", ["System.Char"] = "char",
        ["System.SByte"] = "sbyte", ["System.Byte"] = "byte", ["System.Int16"] = "short", ["System.UInt16"] = "ushort",
        ["System.Int32"] = "int", ["System.UInt32"] = "uint", ["System.Int64"] = "long", ["System.UInt64"] = "ulong",
        ["System.Single"] = "float", ["System.Double"] = "double", ["System.String"] = "string", ["System.Object"] = "object",
        ["System.IntPtr"] = "System.IntPtr", ["System.UIntPtr"] = "System.UIntPtr", ["System.TypedReference"] = "System.TypedReference",
    };

    private static readonly Dictionary<string, string> FromAlias = Aliases.Where(p => p.Value != p.Key).ToDictionary(p => p.Value, p => p.Key);

    /// <summary>A short name (<c>int</c>) back to the full one (<c>System.Int32</c>); anything else unchanged.</summary>
    public static string Unalias(string name) => FromAlias.TryGetValue(name, out var full) ? full : name;

    public static string Named(string fullName) => Aliases.TryGetValue(fullName, out var a) ? a : fullName;

    /// <summary>A reflection type, spelled as above.</summary>
    public static string Of(Type t)
    {
        if (t.IsByRef) return Of(t.GetElementType()!) + "&";
        if (t.IsPointer) return Of(t.GetElementType()!) + "*";
        if (t.IsArray) return Of(t.GetElementType()!) + (t.IsSZArray ? "[]" : "[" + new string(',', t.GetArrayRank() - 1) + "]");
        if (t.IsGenericParameter) return (t.DeclaringMethod != null ? "!!" : "!") + t.GenericParameterPosition;
        // Inside a generic type's own members, reflection spells Foo<T> over the type's own parameters as the definition itself.
        if (t.IsGenericType)
            return Raw(t.IsGenericTypeDefinition ? t : t.GetGenericTypeDefinition()) + "<" + string.Join(",", t.GetGenericArguments().Select(Of)) + ">";
        return Named(Raw(t));
    }

    private static string Raw(Type t) => t.DeclaringType != null ? Raw(t.DeclaringType) + "+" + t.Name : (t.Namespace is { Length: > 0 } ns ? ns + "." + t.Name : t.Name);

    /// <summary>A Mono.Cecil type reference, spelled as above.</summary>
    public static string Of(Mono.Cecil.TypeReference t) => t switch
    {
        Mono.Cecil.ByReferenceType b => Of(b.ElementType) + "&",
        Mono.Cecil.PointerType p => Of(p.ElementType) + "*",
        Mono.Cecil.ArrayType a => Of(a.ElementType) + (a.IsVector ? "[]" : "[" + new string(',', a.Rank - 1) + "]"),
        Mono.Cecil.GenericParameter g => (g.Type == Mono.Cecil.GenericParameterType.Method ? "!!" : "!") + g.Position,
        Mono.Cecil.GenericInstanceType gi => Of(gi.ElementType) + "<" + string.Join(",", gi.GenericArguments.Select(Of)) + ">",
        Mono.Cecil.IModifierType m => Of(m.ElementType),
        Mono.Cecil.PinnedType p => Of(p.ElementType),
        Mono.Cecil.SentinelType s => Of(s.ElementType),
        _ => Named(t.DeclaringType != null ? Of(t.DeclaringType) + "+" + t.Name : (t.Namespace.Length > 0 ? t.Namespace + "." + t.Name : t.Name)),
    };

    /// <summary>Decodes signatures from a program's metadata (<see cref="System.Reflection.Metadata"/>) into the same spelling.</summary>
    public sealed class Provider : ISignatureTypeProvider<string, object?>
    {
        private readonly Func<TypeReferenceHandle, string> _typeRef;
        public Provider(Func<TypeReferenceHandle, string> typeRef) => _typeRef = typeRef;

        public string GetPrimitiveType(PrimitiveTypeCode code) => code switch
        {
            PrimitiveTypeCode.Void => "void", PrimitiveTypeCode.Boolean => "bool", PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte", PrimitiveTypeCode.Byte => "byte", PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort", PrimitiveTypeCode.Int32 => "int", PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long", PrimitiveTypeCode.UInt64 => "ulong", PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double", PrimitiveTypeCode.String => "string", PrimitiveTypeCode.Object => "object",
            PrimitiveTypeCode.IntPtr => "System.IntPtr", PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
            PrimitiveTypeCode.TypedReference => "System.TypedReference",
            _ => code.ToString(),
        };

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Named(_typeRef(handle));

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var td = reader.GetTypeDefinition(handle);
            var name = reader.GetString(td.Name);
            if (td.GetDeclaringType() is { IsNil: false } outer) return GetTypeFromDefinition(reader, outer, rawTypeKind) + "+" + name;
            var ns = reader.GetString(td.Namespace);
            return ns.Length > 0 ? ns + "." + name : name;
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, context);

        public string GetSZArrayType(string element) => element + "[]";
        public string GetArrayType(string element, ArrayShape shape) => element + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string element) => element + "&";
        public string GetPointerType(string element) => element + "*";
        public string GetPinnedType(string element) => element;
        public string GetModifiedType(string modifier, string unmodified, bool isRequired) => unmodified;
        public string GetGenericInstantiation(string generic, ImmutableArray<string> args) => generic + "<" + string.Join(",", args) + ">";
        public string GetGenericTypeParameter(object? context, int index) => "!" + index;
        public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
    }
}
