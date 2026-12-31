using System.Runtime.InteropServices;
using System.Text;

namespace OpenVP.Core.Integrations;

/// <summary>
/// Keeps secrets (the MQTT password) in one small file, <c>data/integrations/secrets.json</c>. On Windows each value is
/// encrypted with DPAPI for the current user (so the file is useless on another account or machine); elsewhere the
/// values are stored as they are and the file is readable only by its owner, like <c>apikey.txt</c>. Values are never
/// returned by the API. If DPAPI fails the value is stored plainly rather than lost.
/// </summary>
public sealed class SecretStore
{
    private const string Prefix = "dpapi:";
    private readonly string _file;
    private readonly object _gate = new();
    private Dictionary<string, string> _values;
    private readonly Func<string, string?> _protect;
    private readonly Func<string, string?> _unprotect;

    public SecretStore(string dataDirectory) : this(dataDirectory, Dpapi.Protect, Dpapi.Unprotect) { }

    /// <summary>For tests: supply the protection functions (they return null when they can't).</summary>
    public SecretStore(string dataDirectory, Func<string, string?> protect, Func<string, string?> unprotect)
    {
        _file = Path.Combine(dataDirectory, "integrations", "secrets.json");
        _protect = protect;
        _unprotect = unprotect;
        _values = IntegrationFiles.Load<Dictionary<string, string>>(_file);
    }

    public string FilePath => _file;

    public bool Has(string name) { lock (_gate) return _values.TryGetValue(name, out var v) && v.Length > 0; }

    /// <summary>The value, or null. Null too for one that was saved with <see cref="SetFor"/>: that has to be asked for with the place it would go to.</summary>
    public string? Get(string name) => Raw(name) is { } v && !v.StartsWith(Bound, StringComparison.Ordinal) ? v : null;

    private string? Raw(string name)
    {
        lock (_gate)
        {
            if (!_values.TryGetValue(name, out var v) || v.Length == 0) return null;
            if (!v.StartsWith(Prefix, StringComparison.Ordinal)) return v;
            return _unprotect(v[Prefix.Length..]);
        }
    }

    // ------------------------------------------------------------------ secrets that belong to one place

    // The place is kept with the value, so neither a changed setting nor an imported settings file can send it anywhere else.
    private const string Bound = "\u0001for:";

    /// <summary>What a secret is tied to: scheme, host and port of an address. Empty for something that isn't an address.</summary>
    public static string PlaceOf(string? url) => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Host.Length > 0 ? $"{u.Scheme}://{u.IdnHost}:{u.Port}".ToLowerInvariant() : "";

    /// <summary>Saves a value that may only go to <paramref name="place"/>; null or empty removes it.</summary>
    public void SetFor(string name, string? value, string place) => Set(name, string.IsNullOrEmpty(value) ? null : $"{Bound}{place}\n{value}");

    /// <summary>
    /// The value, if it was entered for this place; else null. One from before places were kept belongs to where it is used now: each store asks for its secrets once when it
    /// starts, before anything can change the address, and that ties them.
    /// </summary>
    public string? GetFor(string name, string place)
    {
        lock (_gate)
        {
            if (Raw(name) is not { } v) return null;
            if (v.StartsWith(Bound, StringComparison.Ordinal))
                return v.IndexOf('\n') is var at && at > 0 && place.Length > 0 && v[Bound.Length..at] == place ? v[(at + 1)..] : null;
            if (place.Length == 0) return null;
            try { SetFor(name, v, place); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return v;
        }
    }

    /// <summary>There is a value, but it was entered for another place, so it has to be entered again.</summary>
    public bool IsForElsewhere(string name, string place) => Has(name) && GetFor(name, place) == null;

    /// <summary>What must never show up in anything that leaves this computer: every saved value as it would be sent, without what is kept with it.</summary>
    public IReadOnlyList<string> Sensitive()
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? v) { if (v is { Length: >= 4 }) all.Add(v); }
        foreach (var v in Snapshot().Values)
        {
            if (v.StartsWith(Bound, StringComparison.Ordinal)) { Add(v[(v.IndexOf('\n') + 1)..]); continue; }
            if (v[0] is '{' or '[')
                try
                {
                    // A few are kept with what belongs to them, as JSON: the password of an outlet, the codes of the help pages.
                    using var d = System.Text.Json.JsonDocument.Parse(v);
                    var items = d.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? d.RootElement.EnumerateArray().ToList() : [d.RootElement];
                    foreach (var p in items.Where(i => i.ValueKind == System.Text.Json.JsonValueKind.Object).SelectMany(i => i.EnumerateObject()))
                        if (p.Value.ValueKind == System.Text.Json.JsonValueKind.String && p.Name.ToLowerInvariant() is "value" or "token" or "key" or "password" or "secret") Add(p.Value.GetString());
                    continue;
                }
                catch (System.Text.Json.JsonException) { }
            Add(v);
        }
        return all.OrderByDescending(v => v.Length).ToList();
    }

    /// <summary>The ways a value can be written in a file: as it is, as JSON writes it, and as an address does.</summary>
    public static IEnumerable<string> Forms(string value) => new[]
    {
        value, System.Text.Json.JsonEncodedText.Encode(value).ToString(), System.Text.Json.JsonEncodedText.Encode(value, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString(), Uri.EscapeDataString(value)
    }.Distinct(StringComparer.Ordinal);

    /// <summary>The text without any saved secret in it.</summary>
    public string Hide(string text) => Hide(text, Sensitive());

    public static string Hide(string text, IEnumerable<string> secrets)
    {
        foreach (var f in secrets.SelectMany(Forms).OrderByDescending(f => f.Length)) text = text.Replace(f, Reports.SecretWords.Hidden, StringComparison.Ordinal);
        return text;
    }

    /// <summary>Every saved secret with its value, for an export that the person protects with a password. Names whose value can't be read are left out.</summary>
    public Dictionary<string, string> Snapshot()
    {
        lock (_gate)
        {
            var all = new Dictionary<string, string>();
            foreach (var name in _values.Keys)
            {
                var v = Raw(name);
                if (!string.IsNullOrEmpty(v)) all[name] = v;
            }
            return all;
        }
    }

    /// <summary>Reads the file again (after an import replaced it).</summary>
    public void Reload()
    {
        lock (_gate) _values = IntegrationFiles.Load<Dictionary<string, string>>(_file);
    }

    /// <summary>Saves a value; null or empty removes it.</summary>
    public void Set(string name, string? value)
    {
        lock (_gate)
        {
            var next = new Dictionary<string, string>(_values);
            if (string.IsNullOrEmpty(value)) next.Remove(name);
            else next[name] = _protect(value) is { } p ? Prefix + p : value;
            IntegrationFiles.Save(_file, next, ownerOnly: true);
            _values = next;
        }
    }

    /// <summary>Windows DPAPI through crypt32 (no package needed).</summary>
    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob { public int cbData; public IntPtr pbData; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr mem);

        private static string? Run(byte[] input, bool protect)
        {
            if (!OperatingSystem.IsWindows()) return null;
            var handle = GCHandle.Alloc(input, GCHandleType.Pinned);
            try
            {
                var inBlob = new DataBlob { cbData = input.Length, pbData = handle.AddrOfPinnedObject() };
                var ok = protect ? CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var o1) : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out o1);
                if (!ok) return null;
                try
                {
                    var bytes = new byte[o1.cbData];
                    Marshal.Copy(o1.pbData, bytes, 0, o1.cbData);
                    return protect ? Convert.ToBase64String(bytes) : Encoding.UTF8.GetString(bytes);
                }
                finally { LocalFree(o1.pbData); }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException) { return null; }
            finally { handle.Free(); }
        }

        public static string? Protect(string plain) => Run(Encoding.UTF8.GetBytes(plain), true);
        public static string? Unprotect(string b64)
        {
            try { return Run(Convert.FromBase64String(b64), false); }
            catch (FormatException) { return null; }
        }
    }
}
