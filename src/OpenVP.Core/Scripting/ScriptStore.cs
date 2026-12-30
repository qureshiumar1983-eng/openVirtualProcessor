using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;

namespace OpenVP.Core.Scripting;

/// <summary>One saved version of a script.</summary>
public sealed record ScriptVersion(int Version, DateTimeOffset Saved, string By, string Source);

/// <summary>A script kept in a slot, newest version first.</summary>
public sealed record SavedScript
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTimeOffset Created { get; init; }
    public IReadOnlyList<ScriptVersion> Versions { get; init; } = [];

    [JsonIgnore] public ScriptVersion Latest => Versions[0];
    /// <summary>This version, the latest for null, or null when it isn't kept.</summary>
    public ScriptVersion? At(int? version) => version is not { } v ? Latest : Versions.FirstOrDefault(x => x.Version == v);
}

/// <summary>Somebody else saved a newer version than the one this change was made to.</summary>
public sealed class ScriptConflictException(int version) : Exception($"The script was changed meanwhile: it is at version {version}. Open it again, then make your change.") { public int Version { get; } = version; }

/// <summary>
/// The scripts of every slot: <c>program01/scripts/&lt;id&gt;.json</c> in the data folder, one file each with its last versions, so a damaged file costs one script. Ids are made
/// here and anything else is refused, so a request can't reach outside the folder. Files are read when asked for, so an import needs no reload.
/// </summary>
public sealed class ScriptStore(string dataDirectory, Func<DateTimeOffset>? clock = null)
{
    public const int MaxPerSlot = 50, KeptVersions = 10;
    private const long MaxFile = 6L * KeptVersions * Script.MaxBytes + 64 * 1024; // escaping can make the text in it up to six times as large

    private static readonly Regex IdPattern = new(@"^[0-9a-f]{10}\z", RegexOptions.Compiled);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _gate = new();

    /// <summary>Raised after a script is saved, or deleted (null), with the slot and the id. A feature that keeps an id should also keep the version it was allowed to run.</summary>
    public event Action<int, string, SavedScript?>? Changed;

    public static bool IsValidId(string? id) => id != null && IdPattern.IsMatch(id);
    private string Folder(int slot) => Path.Combine(DataLayout.SlotFolder(dataDirectory, slot), "scripts");
    private string FileOf(int slot, string id) => Path.Combine(Folder(slot), id + ".json");

    /// <summary>The slot's scripts by name. A file that can't be read is left out.</summary>
    public IReadOnlyList<SavedScript> List(int slot)
    {
        lock (_gate) return Ids(slot).Select(id => Read(slot, id)).OfType<SavedScript>().OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    public SavedScript? Get(int slot, string? id)
    {
        if (slot < 1 || !IsValidId(id)) return null;
        lock (_gate) return Read(slot, id!);
    }

    /// <summary>
    /// Adds a script (no id) or saves a new version of one. The same text again changes nothing. Returns null when there is no script with that id. Throws <see cref="ArgumentException"/>
    /// for a name that is taken or too many scripts, and <see cref="ScriptConflictException"/> when <paramref name="expectedVersion"/> isn't the latest any more.
    /// </summary>
    public SavedScript? Save(int slot, string? id, Script script, string by, int? expectedVersion = null)
    {
        if (slot < 1) throw new ArgumentException("Choose a slot.");
        SavedScript saved;
        lock (_gate)
        {
            SavedScript? old = null;
            if (id != null && (old = Get(slot, id)) == null) return null;
            if (old != null && expectedVersion is { } v && v != old.Latest.Version) throw new ScriptConflictException(old.Latest.Version);
            if (List(slot).Any(s => s.Id != id && s.Name.Equals(script.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"Slot {slot} already has a script called “{script.Name}”.");
            if (old != null && old.Latest.Source == script.Source) return old;
            var now = _clock();
            if (old == null)
            {
                var ids = Ids(slot);
                if (ids.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} scripts per slot.");
                do id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(); while (ids.Contains(id));
                old = new SavedScript { Id = id, Created = now };
            }
            var next = new ScriptVersion((old.Versions.Count > 0 ? old.Latest.Version : 0) + 1, now, by, script.Source);
            saved = old with { Name = script.Name, Versions = [next, .. old.Versions.Take(KeptVersions - 1)] };
            IntegrationFiles.Save(FileOf(slot, saved.Id), saved);
        }
        Raise(slot, saved.Id, saved);
        return saved;
    }

    /// <summary>Deletes a script with all its versions.</summary>
    public bool Delete(int slot, string? id)
    {
        if (slot < 1 || !IsValidId(id)) return false;
        lock (_gate)
        {
            if (!File.Exists(FileOf(slot, id!))) return false;
            File.Delete(FileOf(slot, id!));
        }
        Raise(slot, id!, null);
        return true;
    }

    private List<string> Ids(int slot)
    {
        try { return Directory.Exists(Folder(slot)) ? Directory.EnumerateFiles(Folder(slot), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(IsValidId).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private SavedScript? Read(int slot, string id)
    {
        try
        {
            var path = FileOf(slot, id);
            if (!File.Exists(path) || new FileInfo(path).Length > MaxFile) return null;
            var s = JsonSerializer.Deserialize<SavedScript>(File.ReadAllText(path), IntegrationFiles.Json);
            var versions = s?.Versions?.Where(v => v is { Source.Length: > 0 }).Select(v => v with { By = v.By ?? "" }).OrderByDescending(v => v.Version).Take(KeptVersions).ToList();
            return versions is { Count: > 0 } ? s! with { Id = id, Name = string.IsNullOrWhiteSpace(s.Name) ? id : s.Name, Versions = versions } : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Raise(int slot, string id, SavedScript? s) { try { Changed?.Invoke(slot, id, s); } catch (Exception) { /* the script is saved whatever a listener does */ } }
}
