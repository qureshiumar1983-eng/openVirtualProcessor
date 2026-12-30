using System.Text;
using System.Text.Json;

namespace OpenVP.Core.ErrorCodes;

/// <summary>
/// The processor's decoder tables: the built-in ones, and yours in <c>data/error-tables.json</c>. Any slot can use them. A table is checked
/// before it is saved; one in the file that can't be used is left out and named in <see cref="Problems"/>.
/// </summary>
public sealed class ErrorTableStore
{
    public const int MaxTables = 200;
    public const string FileName = "error-tables.json";
    private static readonly HashSet<string> BuiltInIds = BuiltInErrorTables.All.Select(t => t.Id).ToHashSet();
    private readonly string _file;
    private readonly object _gate = new();
    private List<ErrorTable> _own = new();
    private List<string> _problems = new();
    private bool _keepAside;

    public ErrorTableStore(string dataDirectory)
    {
        _file = Path.Combine(dataDirectory, FileName);
        Load();
    }

    /// <summary>Raised (outside the lock) after tables were saved, deleted or read again.</summary>
    public event Action? Changed;

    /// <summary>Built-in tables first, then yours by name.</summary>
    public IReadOnlyList<ErrorTable> All { get { lock (_gate) return [.. BuiltInErrorTables.All, .. _own.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)]; } }

    /// <summary>What couldn't be read from the file, in plain words.</summary>
    public IReadOnlyList<string> Problems { get { lock (_gate) return _problems; } }

    public static bool IsBuiltIn(string id) => BuiltInIds.Contains(id);

    public ErrorTable? Get(string id) { lock (_gate) return BuiltInErrorTables.All.FirstOrDefault(t => t.Id == id) ?? _own.FirstOrDefault(t => t.Id == id); }

    /// <summary>
    /// Adds a table, or replaces the one with its id. With no id it gets one from its name. Throws <see cref="ArgumentException"/> with everything
    /// that is wrong with it, and <see cref="InvalidOperationException"/> when the file can't be written; then nothing changes.
    /// </summary>
    public ErrorTable Save(ErrorTable table)
    {
        table = ErrorTableFormat.Clean(table);
        var check = ErrorTableFormat.Check(table);
        if (!check.Ok) throw new ArgumentException(string.Join(" ", check.Errors.Take(10)) + (check.Errors.Count > 10 ? $" And {check.Errors.Count - 10} more." : ""));
        if (IsBuiltIn(table.Id)) throw new ArgumentException("That table comes with OpenVP and can't be changed. Save it under another id.");
        lock (_gate)
        {
            if (table.Id.Length == 0) table = table with { Id = NewId(table.Name) };
            var next = _own.Where(t => t.Id != table.Id).Append(table).ToList();
            if (next.Count > MaxTables) throw new ArgumentException($"At most {MaxTables} tables.");
            Write(next);
        }
        RaiseChanged();
        return table;
    }

    /// <summary>Deletes one of your tables. False if there is none with that id. Ports that use it stop being decoded (see <see cref="DeviceFaultEngine.UsedBy"/>).</summary>
    public bool Delete(string id)
    {
        if (IsBuiltIn(id)) throw new ArgumentException("That table comes with OpenVP and can't be deleted.");
        lock (_gate)
        {
            if (_own.All(t => t.Id != id)) return false;
            Write(_own.Where(t => t.Id != id).ToList());
        }
        RaiseChanged();
        return true;
    }

    /// <summary>Reads the file again (after an import).</summary>
    public void Reload() { Load(); RaiseChanged(); }

    private string NewId(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c); else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        var stem = sb.ToString().Trim('-');
        stem = stem.Length == 0 ? "table" : stem[..Math.Min(stem.Length, 34)].Trim('-');
        for (var n = 1; ; n++)
            if ((n == 1 ? stem : $"{stem}-{n}") is var id && !IsBuiltIn(id) && _own.All(t => t.Id != id)) return id;
    }

    // Called with the lock held.
    private void Write(List<ErrorTable> next)
    {
        try
        {
            ErrorFiles.Write(_file, JsonSerializer.Serialize(new { tables = next }, ErrorTableFormat.Json), ref _keepAside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"Couldn't save the error tables: {e.Message}", e); }
        _own = next;
        _problems = new();
    }

    private void Load()
    {
        var own = new List<ErrorTable>(); var problems = new List<string>();
        var bad = !ErrorFiles.Read(_file, "tables", (item, i) =>
        {
            var t = ErrorTableFormat.Parse(item.GetRawText());
            var name = t.Name.Length > 0 ? $"“{t.Name}”" : $"Table {i + 1}";
            var check = ErrorTableFormat.Check(t);
            if (t.Id.Length == 0) throw new ArgumentException($"{name} has no id.");
            if (!check.Ok) throw new ArgumentException($"{name}: {string.Join(" ", check.Errors.Take(3))}");
            if (IsBuiltIn(t.Id) || own.Any(x => x.Id == t.Id)) throw new ArgumentException($"{name}: another table has the id {t.Id}.");
            if (own.Count >= MaxTables) throw new ArgumentException($"{name}: at most {MaxTables} tables.");
            own.Add(t);
        }, problems);
        lock (_gate) { _own = own; _problems = problems; _keepAside = bad; }
    }

    private void RaiseChanged() { try { Changed?.Invoke(); } catch { } }
}

/// <summary>Reading a JSON list item by item, so one bad item doesn't lose the rest, and never writing over a file that couldn't be read whole.</summary>
internal static class ErrorFiles
{
    private const long MaxBytes = 32L * 1024 * 1024;

    /// <summary>False if the file is there but something in it couldn't be used; <paramref name="problems"/> says what.</summary>
    public static bool Read(string file, string list, Action<JsonElement, int> item, List<string> problems)
    {
        var name = Path.GetFileName(file);
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return true;
            if (info.Length > MaxBytes) { problems.Add($"{name} is too big to read."); return false; }
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(list, out var items) || items.ValueKind != JsonValueKind.Array)
            { problems.Add($"{name} has no list of {list}."); return false; }
            var i = 0;
            foreach (var x in items.EnumerateArray())
            {
                try { item(x, i); }
                catch (Exception e) when (e is ArgumentException or JsonException) { if (problems.Count < 50) problems.Add(e.Message); }
                i++;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { problems.Add($"{name} can't be read: {e.Message}"); }
        return problems.Count == 0;
    }

    /// <summary>Writes the file in one step. When it couldn't be read whole before, the old one is first copied to <c>.bad</c>.</summary>
    public static void Write(string file, string json, ref bool keepAside)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (keepAside && File.Exists(file)) File.Copy(file, file + ".bad", true);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, file, true);
        keepAside = false;
    }
}
