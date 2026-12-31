using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenVP.Core.Inspection;

/// <summary>One thing in a running program: text and names only, so nothing of the program is kept alive by it.</summary>
/// <param name="Path">What to ask for to look into it; null when there is nothing in it.</param>
/// <param name="Kind">value, object, list, null, hidden (its name says it is a password or key) or unread (reading it would run the program's code).</param>
/// <param name="Count">How many items a list has.</param>
public sealed record ObjectNode(string Name, string? Path, string Kind, string? Type, string? Value, int? Count = null, string? Note = null,
    IReadOnlyList<ObjectNode>? Children = null, int From = 0, bool More = false);

/// <summary>
/// Reads the fields of a running program's objects. It never runs the program's code: no property, no ToString, no enumerator, no class
/// initializer. It takes no lock and doesn't stop the program, so values that belong together can be from slightly different moments.
/// Lists and dictionaries of .NET are read from their own fields too. Everything is bounded: items per object, depth, and nodes per read.
/// </summary>
public sealed class ObjectReader
{
    public const int MaxDepth = 4, MaxItems = 200, MaxNodes = 1000, MaxText = 300;
    private const int MaxPath = 40, MaxFields = 400;
    private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly IProgramObjects _program;
    private int _left = MaxNodes;

    private ObjectReader(IProgramObjects program) => _program = program;

    /// <summary>The object at <paramref name="path"/> (a root's name, then field names and [item] numbers, with slashes) and what is in it,
    /// <paramref name="depth"/> levels deep; an empty path gives the roots. Null when there is nothing there (any more).</summary>
    /// <param name="from">For a long list: the first item to show.</param>
    public static ObjectNode? Read(IProgramObjects program, string? path, int depth = 1, int from = 0, int items = 100)
    {
        depth = Math.Clamp(depth, 1, MaxDepth);
        items = Math.Clamp(items, 1, MaxItems);
        from = Math.Clamp(from, 0, 10_000_000);
        var r = new ObjectReader(program);
        var roots = program.GetRoots();
        var parts = (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return new ObjectNode("", null, "object", null, null, Children: roots.Skip(from).Take(MaxItems + ProgramTypes.MaxStatics)
                .Select(x => x.Statics != null ? new ObjectNode(x.Name, x.Name, "object", x.What, null) : r.Node(x.Name, x.Name, x.Value, 0, 0, 1, []) with { Note = x.What }).ToList());
        if (parts.Length > MaxPath) return null;
        if (roots.FirstOrDefault(x => x.Name == parts[0]) is not { } root) return null;

        // Walk down, one level at a time. A hidden or unread one on the way ends it.
        var at = new Item(root.Name, root.Value, root.Statics);
        for (var i = 1; i < parts.Length; i++)
        {
            if (at.Hidden || at.Unread) return null;
            var want = parts[i];
            var start = want.Length > 2 && want.StartsWith('[') && int.TryParse(want.AsSpan(1, want.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;
            Item? next = null;
            foreach (var c in r.Inside(at, start, start == 0 && !want.StartsWith('[') ? MaxFields : 1, out _, out _, out _)) if (c.Key == want) { next = c; break; }
            if (next == null) return null;
            at = next;
        }
        var full = string.Join('/', parts);
        return at.Hidden || at.Unread ? r.Leaf(at, full) : r.Node(at.Label ?? at.Key, full, at.Value, depth, from, items, [], at.Statics);
    }

    private sealed record Item(string Key, object? Value, Type? Statics = null, bool Hidden = false, bool Unread = false, string? Label = null);

    private ObjectNode Leaf(Item i, string path) =>
        i.Hidden ? new ObjectNode(i.Label ?? i.Key, null, "hidden", null, SecretText.Hidden)
        : new ObjectNode(i.Label ?? i.Key, null, "unread", null, null, Note: "Not read: the class sets up its static fields itself, and reading one could run that code.");

    private ObjectNode Node(string name, string path, object? value, int depth, int from, int items, List<object> above, Type? statics = null)
    {
        _left--;
        if (value == null && statics == null) return new ObjectNode(name, null, "null", null, null);
        string? type = null, text = null, note = null;
        try
        {
            type = statics != null ? "static fields" : TypeName(value!.GetType());
            var shown = value == null ? null : Simple(value);
            if (shown != null) return new ObjectNode(name, null, "value", type, shown);
            if (value != null && ProgramTypes.IsProgram(value.GetType()) && Reports.SecretWords.IsName(value.GetType().Name)) return new ObjectNode(name, null, "hidden", type, SecretText.Hidden);
            if (value != null && !value.GetType().IsValueType && above.Any(a => ReferenceEquals(a, value)))
                return new ObjectNode(name, null, "object", type, null, Note: "The object this is in: not shown again.");
            var me = new Item(name, value, statics);
            var children = Inside(me, from, depth > 0 ? items : 1, out var count, out var more, out text);
            var kind = count != null ? "list" : "object";
            if (depth <= 0) return new ObjectNode(name, children.Count > 0 ? path : null, kind, type, text, count);
            var list = new List<ObjectNode>();
            if (value != null) above.Add(value);
            foreach (var c in children)
            {
                if (_left <= 0) { note = $"Only the first {MaxNodes} values are shown. Open a part of it to see the rest."; break; }
                var p = path + "/" + c.Key;
                if (c.Hidden || c.Unread) { _left--; list.Add(Leaf(c, p)); }
                else list.Add(Node(c.Label ?? c.Key, p, c.Value, depth - 1, 0, items, above, c.Statics));
            }
            if (value != null) above.RemoveAt(above.Count - 1);
            return new ObjectNode(name, path, kind, type, text, count, note, list, from, more || list.Count < children.Count);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The program changes things while they are read, and a class can refer to a library that isn't there.
            return new ObjectNode(name, null, "unread", type, null, Note: $"Couldn't be read just now ({e.GetType().Name}).");
        }
    }

    // ------------------------------------------------------------------ what is in an object

    private List<Item> Inside(Item it, int from, int items, out int? count, out bool more, out string? text)
    {
        count = null; text = null; more = false;
        var list = new List<Item>();
        if (it.Statics is { } st)
        {
            // Reading a static field runs the class's initializer if that hasn't happened yet, and nothing tells whether it has.
            var unread = st.TypeInitializer != null;
            foreach (var f in StaticFields(st).Take(MaxFields)) Add(list, f.Name, unread ? null : () => f.GetValue(null), unread);
            return Page(list, out more);
        }
        var o = it.Value;
        if (o == null || Simple(o) != null) return list;
        var t = o.GetType();

        if (o is Array array)
        {
            if (array.Rank != 1) { text = "array with " + array.Rank + " dimensions, " + array.Length + " items"; return list; }
            count = array.Length;
            for (var i = from; i < array.Length && list.Count < items; i++) list.Add(new Item($"[{i}]", array.GetValue(i)));
            more = from + list.Count < array.Length;
            return list;
        }
        if (Collection(o, from, items, out count) is { } found) { more = from + found.Count < count; return found; }

        if (ProgramTypes.IsOurs(t) || BaseIsOurs(t))
        {
            var d = _program.Describe(o);
            text = d?.Text;
            foreach (var (name, value) in d?.Children ?? []) Add(list, name, () => value, false);
        }
        var known = ProgramTypes.IsFramework(t);
        if (known && !(t.IsGenericType && t.GetGenericTypeDefinition().FullName is { } g && (g.StartsWith("System.ValueTuple`", StringComparison.Ordinal) || g.StartsWith("System.Tuple`", StringComparison.Ordinal) || g.StartsWith("System.Collections.Generic.KeyValuePair`", StringComparison.Ordinal))))
            return list; // a socket, a task, a lock: its insides say nothing about the program
        var fields = new List<FieldInfo>();
        for (var c = t; c != null && c != typeof(object) && (known || ProgramTypes.IsProgram(c)); c = c.BaseType)
        {
            fields.AddRange(c.GetFields(Own | BindingFlags.Instance));
            if (fields.Count > MaxFields) break;
        }
        // A setting kept as a name and a value: the name in it says whether the value is secret.
        var named = fields.Any(f => IsNameField(f) && Get(f, o) is string s && SecretText.IsName(s));
        foreach (var f in fields)
        {
            if (list.Count >= MaxFields) break;
            var name = FieldName(f.Name);
            if (named && !IsNameField(f)) list.Add(new Item(Unique(list, name), null, Hidden: true));
            else Add(list, f.Name, () => Get(f, o), false, pair: known);
        }
        return Page(list, out more);

        List<Item> Page(List<Item> all, out bool cut)
        {
            cut = all.Count > from + items;
            return from == 0 && !cut ? all : all.Skip(from).Take(items).ToList();
        }
    }

    private static bool BaseIsOurs(Type t)
    {
        for (var b = t.BaseType; b != null; b = b.BaseType) if (ProgramTypes.IsOurs(b)) return true;
        return false;
    }

    private static bool IsNameField(FieldInfo f) => FieldName(f.Name).TrimStart('_').ToLowerInvariant() is "name" or "key" or "id" or "item1" or "setting";

    private static void Add(List<Item> list, string field, Func<object?>? read, bool unread, bool pair = false)
    {
        var name = FieldName(field);
        var key = Unique(list, name);
        // A null password isn't told apart from a set one.
        if (SecretText.IsName(name) && !(pair && field == "key")) { list.Add(new Item(key, null, Hidden: true)); return; }
        if (unread) { list.Add(new Item(key, null, Unread: true)); return; }
        list.Add(new Item(key, read!()));
    }

    /// <summary>The same name twice (a private field in a class and in its base class) gets a number.</summary>
    private static string Unique(List<Item> list, string name)
    {
        name = name.Replace('/', '_');
        if (name.StartsWith('[')) name = "_" + name;
        var key = name;
        for (var i = 2; list.Any(x => x.Key == key); i++) key = $"{name}~{i}";
        return key;
    }

    /// <summary>The name in the source: a property for its hidden field, a captured variable for its field, a SIMPL+ name for its compiled one.</summary>
    public static string FieldName(string name)
    {
        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var end) return name[1..end];
        return name.Replace("__DOLLAR__", "$", StringComparison.Ordinal);
    }

    internal static IEnumerable<FieldInfo> StaticFields(Type t) =>
        t.GetFields(Own | BindingFlags.Static).Where(f => !f.IsLiteral && !(f.Name.StartsWith('<') && !f.Name.EndsWith("k__BackingField", StringComparison.Ordinal)) && !f.IsDefined(typeof(ThreadStaticAttribute), false));

    /// <summary>
    /// The value of a field. Reflection runs the initializer of the field's class first, if that hasn't happened, for instance fields too
    /// (an object can exist before it has); a plain field load doesn't.
    /// </summary>
    private static object? Get(FieldInfo f, object o)
    {
        var c = f.DeclaringType!;
        if (f.FieldType.IsPointer || f.FieldType.IsFunctionPointer) return "(pointer)";
        if (c.TypeInitializer == null) return f.GetValue(o);
        var m = new DynamicMethod("read", typeof(object), [typeof(object)], typeof(ObjectReader).Module, skipVisibility: true);
        var il = m.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(c.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, c);
        il.Emit(OpCodes.Ldfld, f);
        if (f.FieldType.IsValueType) il.Emit(OpCodes.Box, f.FieldType);
        il.Emit(OpCodes.Ret);
        return ((Func<object, object?>)m.CreateDelegate(typeof(Func<object, object?>)))(o);
    }

    // ------------------------------------------------------------------ .NET's lists and dictionaries, from their fields

    /// <summary>The items of a .NET collection, or of a program's class derived from one; null when it isn't one that is known.</summary>
    private static List<Item>? Collection(object o, int from, int items, out int? count)
    {
        count = null;
        for (var c = o.GetType(); c != null; c = c.BaseType)
        {
            if (!ProgramTypes.IsFramework(c)) continue;
            object? F(string name) => c.GetField(name, Own | BindingFlags.Instance)?.GetValue(o);
            switch (c.IsGenericType ? c.GetGenericTypeDefinition().FullName : c.FullName)
            {
                case "System.Collections.Generic.List`1":
                case "System.Collections.Generic.Stack`1":
                case "System.Collections.ArrayList":
                {
                    if ((F("_items") ?? F("_array")) is not Array a || F("_size") is not int n) return null;
                    count = n = Math.Min(n, a.Length);
                    var list = new List<Item>();
                    for (var i = from; i < n && list.Count < items; i++) list.Add(new Item($"[{i}]", a.GetValue(i)));
                    return list;
                }
                case "System.Collections.ObjectModel.Collection`1":
                case "System.Collections.ObjectModel.ReadOnlyCollection`1":
                    return (F("items") ?? F("list")) switch
                    {
                        null => null,
                        Array a => Collection(new ArrayList(a), from, items, out count),
                        var inner => ReferenceEquals(inner, o) ? null : Collection(inner, from, items, out count)
                    };
                case "System.Collections.Generic.SortedList`2":
                {
                    if (F("keys") is not Array keys || F("values") is not Array values || F("_size") is not int n) return null;
                    count = n = Math.Min(n, Math.Min(keys.Length, values.Length));
                    var list = new List<Item>();
                    for (var i = from; i < n && list.Count < items; i++) list.Add(Entry(i, keys.GetValue(i), values.GetValue(i)));
                    return list;
                }
                case "System.Collections.Hashtable":
                {
                    if (F("_buckets") is not Array a) return null;
                    var list = new List<Item>();
                    var n = 0;
                    foreach (var b in a)
                    {
                        var key = b.GetType().GetField("key")?.GetValue(b);
                        if (key == null || ReferenceEquals(key, a)) continue; // empty, or a removed one
                        if (n >= from && list.Count < items) list.Add(Entry(n, key, b.GetType().GetField("val")?.GetValue(b)));
                        n++;
                    }
                    count = n;
                    return list;
                }
                case "System.Collections.Generic.Queue`1":
                {
                    if (F("_array") is not Array a || F("_size") is not int n || F("_head") is not int head) return null;
                    count = n = Math.Min(n, a.Length);
                    var list = new List<Item>();
                    for (var i = from; i < n && list.Count < items; i++) list.Add(new Item($"[{i}]", a.GetValue((int)(((long)head + i) % a.Length))));
                    return list;
                }
                case "System.Collections.Generic.Dictionary`2":
                case "System.Collections.Generic.HashSet`1":
                {
                    if (F("_count") is not int used) return null;
                    var free = F("_freeCount") as int? ?? 0;
                    count = Math.Max(0, used - free);
                    var list = new List<Item>();
                    if (F("_entries") is not Array a) return list;
                    FieldInfo? next = null, key = null, value = null;
                    var seen = 0;
                    for (int i = 0, end = Math.Min(used, a.Length); i < end && list.Count < items; i++)
                    {
                        var e = a.GetValue(i)!;
                        var et = e.GetType();
                        next ??= et.GetField("next") ?? et.GetField("Next");
                        value ??= et.GetField("value") ?? et.GetField("Value");
                        key ??= et.GetField("key");
                        if (next?.GetValue(e) is not int link || link < -1) continue; // a removed one
                        if (seen++ < from) continue;
                        var v = value?.GetValue(e);
                        list.Add(key == null ? new Item($"[{seen - 1}]", v) : Entry(seen - 1, key.GetValue(e), v));
                    }
                    return list;
                }
                case "System.Collections.Concurrent.ConcurrentDictionary`2":
                {
                    // Its Count takes the dictionary's locks, so count while walking: the program could be waiting for them.
                    if (F("_tables") is not { } tables || tables.GetType().GetField("_buckets", Own | BindingFlags.Instance)?.GetValue(tables) is not Array buckets) return null;
                    var list = new List<Item>();
                    var n = 0;
                    foreach (var b in buckets)
                    {
                        var node = b?.GetType().Name.StartsWith("VolatileNode", StringComparison.Ordinal) == true ? Of(b, "_node") : b;
                        for (; node != null && n < 100_000; node = Of(node, "_next"))
                        {
                            if (n >= from && list.Count < items) list.Add(Entry(n, Of(node, "_key"), Of(node, "_value")));
                            n++;
                        }
                    }
                    count = n;
                    return list;
                    static object? Of(object x, string name) => x.GetType().GetField(name, Own | BindingFlags.Instance)?.GetValue(x);
                }
            }
        }
        return null;
    }

    private static Item Entry(int i, object? key, object? value)
    {
        var name = key == null ? "null" : key is string s ? "\"" + SecretText.Show(s, 80) + "\"" : Simple(key) ?? TypeName(key.GetType());
        return new Item($"[{i}]", value, Hidden: key is string k && SecretText.IsName(k), Label: $"[{i}] {name}");
    }

    // ------------------------------------------------------------------ values shown as text

    /// <summary>The text of a plain value, or null for something with parts. Only .NET's own types are ever turned into text by themselves.</summary>
    private static string? Simple(object v)
    {
        var c = CultureInfo.InvariantCulture;
        switch (v)
        {
            case string s: return SecretText.Show(s, MaxText);
            case bool b: return b ? "true" : "false";
            case char ch: return "'" + ch + "'";
            case DateTime d: return d.ToString("yyyy-MM-dd HH:mm:ss.fff", c);
            case DateTimeOffset d: return d.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", c);
            case TimeSpan or Guid or decimal or Half or Int128 or UInt128 or DateOnly or TimeOnly or IntPtr or UIntPtr or System.Numerics.BigInteger: return Convert.ToString(v, c);
            case Delegate d: return DelegateName(d);
            case Type t when ProgramTypes.IsFramework(t.GetType()): return TypeName(t);
        }
        var type = v.GetType();
        if (type.IsPrimitive) return Convert.ToString(v, c);
        if (type.IsEnum) return Enum.GetName(type, v) ?? Enum.Format(type, v, "G");
        if (type == typeof(StringBuilder)) return SecretText.Show(((StringBuilder)v).ToString(0, Math.Min(((StringBuilder)v).Length, MaxText + 2000)), MaxText);
        if (type == typeof(System.Net.IPAddress) || type == typeof(Version)) return v.ToString();
        if (type == typeof(Uri)) return SecretText.Show(((Uri)v).OriginalString, MaxText);
        return null;
    }

    private static string DelegateName(Delegate d)
    {
        var all = d.GetInvocationList();
        var names = all.Take(5).Select(x => $"{(x.Method.DeclaringType is { } t ? TypeName(t) + "." : "")}{MethodName(x.Method.Name)}");
        return string.Join(", ", names) + (all.Length > 5 ? $" and {all.Length - 5} more" : "");
    }

    /// <summary>A method's name in the source; a lambda is "lambda in InitializeSystem".</summary>
    public static string MethodName(string name)
    {
        if (!name.StartsWith('<') || name.IndexOf('>') is not (> 0 and var end)) return name;
        var outer = name[1..end];
        if (name.IndexOf("g__", end, StringComparison.Ordinal) is > 0 and var g) return $"{name[(g + 3)..].Split('|')[0]} in {outer}";
        return $"lambda in {outer}";
    }

    /// <summary>A class's name as in the source, without its namespace.</summary>
    public static string TypeName(Type t)
    {
        if (t.IsArray) return TypeName(t.GetElementType()!) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
        if (t.Name.StartsWith('<') && t.DeclaringType is { } outer) return TypeName(outer);
        var name = t.Name;
        if (name.IndexOf('`') is > 0 and var tick) name = name[..tick];
        return t.IsGenericType ? $"{name}<{string.Join(", ", t.GetGenericArguments().Select(TypeName))}>" : name;
    }
}
