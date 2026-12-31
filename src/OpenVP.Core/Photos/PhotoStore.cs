using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Playbooks;

namespace OpenVP.Core.Photos;

/// <param name="Version">Changes with the picture, not with its caption.</param>
public sealed record Photo(string Id, string Caption, string Type, int Width, int Height, int Bytes, string Version, DateTimeOffset At, string By);

/// <summary>A file in a photo folder that isn't used. It is left where it is.</summary>
public sealed record PhotoProblem(string File, string Message);

/// <summary>There already is a photo with this id.</summary>
public sealed class PhotoExistsException(string id) : Exception($"There already is a photo “{id}”. Replace that one, or choose another name.");

/// <summary>
/// The photos of one folder: <c>&lt;id&gt;.img</c> (a picture as <see cref="PhotoCleaner"/> writes it) and <c>&lt;id&gt;.json</c> (caption, when and by whom). Bounded in number
/// and size. The files are read the first time somebody asks; one that isn't as OpenVP writes it (put there by hand, damaged) is named in <see cref="Problems"/> and
/// never served. Safe to use from several threads; not for a slot's thread, as it uses the disk.
/// </summary>
public sealed class PhotoStore(string folder)
{
    public const int MaxPhotos = 100, MaxCaption = 200;
    public const long MaxTotalBytes = 40L * 1024 * 1024;
    public const string Extension = ".img";

    private sealed record Card(string? Caption = null, DateTimeOffset At = default, string? By = null);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private Dictionary<string, Photo>? _photos;
    private readonly List<PhotoProblem> _problems = new();

    public string Folder => folder;

    /// <summary>1 to 64 lower-case letters, digits and dashes, as in a playbook, so it is safe as a file name.</summary>
    public static bool IsValidId(string? id) => id != null && Playbook.IsValidId(id);

    /// <summary>Looks at the files again the next time somebody asks (after an import).</summary>
    public void Reload() { lock (_gate) _photos = null; }

    public IReadOnlyList<Photo> List() { lock (_gate) return Load().Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToList(); }
    public IReadOnlyList<PhotoProblem> Problems { get { lock (_gate) { Load(); return _problems.ToList(); } } }
    public Photo? Get(string? id) { if (!IsValidId(id)) return null; lock (_gate) return Load().GetValueOrDefault(id!); }

    /// <summary>The photo with its bytes, or null when there is none (or somebody changed the file).</summary>
    public (Photo Photo, byte[] Data)? Read(string? id)
    {
        if (!IsValidId(id)) return null;
        lock (_gate)
        {
            if (Load().GetValueOrDefault(id!) is not { } p) return null;
            try { return ReadFile(PathOf(id!)) is { } data && VersionOf(data) == p.Version ? (p, data) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>
    /// Keeps a picture under this id, in place of the one that is there; its caption stays when <paramref name="caption"/> is null. Throws <see cref="PhotoException"/>,
    /// <see cref="PhotoExistsException"/> when <paramref name="mustBeNew"/>, or what the disk says.
    /// </summary>
    public Photo Save(string id, ReadOnlySpan<byte> data, string by, string? caption = null, bool mustBeNew = false, DateTimeOffset? at = null)
    {
        if (!IsValidId(id)) throw new PhotoException("A photo's name is 1 to 64 lower-case letters, digits and dashes.");
        caption = caption == null ? null : Caption(caption);
        var clean = PhotoCleaner.Clean(data);
        lock (_gate)
        {
            var all = Load();
            var old = all.GetValueOrDefault(id);
            if (old != null && mustBeNew) throw new PhotoExistsException(id);
            if (old == null && all.Count >= MaxPhotos) throw new PhotoException($"There can be at most {MaxPhotos} photos here. Delete one first.");
            if (all.Values.Sum(p => (long)p.Bytes) - (old?.Bytes ?? 0) + clean.Data.Length > MaxTotalBytes) throw new PhotoException($"The photos here can take {MaxTotalBytes / 1024 / 1024} MB together. Delete one first, or send a smaller picture.");
            var photo = new Photo(id, caption ?? old?.Caption ?? "", clean.Type, clean.Width, clean.Height, clean.Data.Length, VersionOf(clean.Data), at ?? DateTimeOffset.UtcNow, by);
            Directory.CreateDirectory(folder);
            Write(PathOf(id), clean.Data);
            all[id] = photo;
            _problems.RemoveAll(p => p.File == id + Extension);
            WriteCard(photo);
            return photo;
        }
    }

    /// <summary>Null when there is no such photo.</summary>
    public Photo? SetCaption(string id, string caption)
    {
        caption = Caption(caption);
        if (!IsValidId(id)) return null;
        lock (_gate)
        {
            if (Load().GetValueOrDefault(id) is not { } p) return null;
            p = p with { Caption = caption };
            WriteCard(p);
            return _photos![id] = p;
        }
    }

    public bool Delete(string id)
    {
        if (!IsValidId(id)) return false;
        lock (_gate)
        {
            if (!Load().ContainsKey(id)) return false;
            File.Delete(PathOf(id));
            _photos!.Remove(id);
            try { File.Delete(CardOf(id)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a caption without a photo is ignored */ }
            return true;
        }
    }

    // ------------------------------------------------------------------ files

    private string PathOf(string id) => Path.Combine(folder, id + Extension);
    private string CardOf(string id) => Path.Combine(folder, id + ".json");
    private static string VersionOf(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..16].ToLowerInvariant();

    private static string Caption(string s)
    {
        s = s.Trim();
        return s.Length > MaxCaption ? throw new PhotoException($"A caption can be at most {MaxCaption} characters.") : s.Any(char.IsControl) ? throw new PhotoException("A caption is one line of text.") : s;
    }

    private static void Write(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, true);
    }

    private void WriteCard(Photo p) => Write(CardOf(p.Id), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Card(p.Caption, p.At, p.By), Json)));

    private static byte[]? ReadFile(string path) => new FileInfo(path) is { Exists: true, Length: <= PhotoCleaner.MaxBytes + 64 } ? File.ReadAllBytes(path) : null;

    private Dictionary<string, Photo> Load()
    {
        if (_photos != null) return _photos;
        var all = new Dictionary<string, Photo>(StringComparer.Ordinal);
        _problems.Clear();
        long total = 0;
        List<string> files;
        try { files = Files(folder).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problems.Add(new("photos", $"The folder can't be read: {e.Message}")); return _photos = all; }
        foreach (var f in files)
        {
            var id = Path.GetFileNameWithoutExtension(f);
            void Bad(string why) { if (_problems.Count < 100) _problems.Add(new(Path.GetFileName(f), why)); }
            try
            {
                if (!IsValidId(id)) { Bad("Not used: that isn't the name of a photo."); continue; }
                if (all.Count >= MaxPhotos) { Bad($"Not used: there can be at most {MaxPhotos} photos."); continue; }
                if (ReadFile(f) is not { } data) { Bad("Not used: the file is too large."); continue; }
                if (total + data.Length > MaxTotalBytes) { Bad($"Not used: the photos here can take {MaxTotalBytes / 1024 / 1024} MB together."); continue; }
                var clean = PhotoCleaner.Clean(data);
                if (!clean.Data.AsSpan().SequenceEqual(data)) { Bad("Not used: it isn't as OpenVP saves photos. Add it on the Photos page instead."); continue; }
                Card card = new();
                try { if (new FileInfo(CardOf(id)) is { Exists: true, Length: < 16 * 1024 }) card = JsonSerializer.Deserialize<Card>(File.ReadAllText(CardOf(id)), Json) ?? card; }
                catch (JsonException) { /* no caption then */ }
                var caption = card.Caption ?? "";
                if (caption.Length > MaxCaption || caption.Any(char.IsControl)) caption = "";
                all[id] = new(id, caption, clean.Type, clean.Width, clean.Height, data.Length, VersionOf(data), card.At, card.By is { Length: <= 200 } by ? by : "");
                total += data.Length;
            }
            catch (PhotoException e) { Bad("Not used: " + e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Bad(e.Message); }
        }
        return _photos = all;
    }

    /// <summary>The picture files of a photo folder, by name. Links aren't followed.</summary>
    public static IEnumerable<string> Files(string folder) => !Directory.Exists(folder) ? []
        : Directory.EnumerateFiles(folder, "*" + Extension).Where(f => f.EndsWith(Extension, StringComparison.Ordinal) && (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0).Order(StringComparer.Ordinal);
}

/// <summary>Where a photo is used.</summary>
/// <param name="Slot">The one slot that shows it there; null for any (a playbook works in every room).</param>
/// <param name="Text">"Playbook “No picture”, step “cable”".</param>
public sealed record PhotoUse(string Id, int? Slot, string Text);

/// <summary>
/// All photos: those for every room (<c>data/photos</c>) and each slot's own (<c>photos</c> in the slot's folder). Where a photo is shown for a slot, the slot's own one goes
/// before a shared one with the same id, so a playbook for every room can show each room's own cable box.
/// </summary>
public sealed class PhotoLibrary
{
    private readonly PhotoStore[] _slots;
    private readonly List<Func<IEnumerable<PhotoUse>>> _uses = new();

    public PhotoLibrary(string dataDirectory, int slots, PlaybookStore? playbooks = null)
    {
        Shared = new(Path.Combine(dataDirectory, "photos"));
        _slots = Enumerable.Range(1, slots).Select(n => new PhotoStore(Path.Combine(Ops.DataLayout.SlotFolder(dataDirectory, n), "photos"))).ToArray();
        if (playbooks != null) AddUses(() => playbooks.List().SelectMany(p => p.Playbook.Steps.Select(s => (p.Playbook, Step: s, Photo: s switch { SayStep x => x.Photo, AskStep x => x.Photo, _ => null })))
            .Where(x => x.Photo != null).Select(x => new PhotoUse(x.Photo!, null, $"Playbook “{x.Playbook.Title}”, step “{x.Step.Id}”")));
    }

    public PhotoStore Shared { get; }
    public PhotoStore Slot(int n) => _slots[n - 1];
    /// <summary>The store for a slot, or the shared one for null.</summary>
    public PhotoStore For(int? slot) => slot is { } n ? Slot(n) : Shared;

    /// <summary>Says where else photos are used. Set up once, before the first request.</summary>
    public void AddUses(Func<IEnumerable<PhotoUse>> uses) => _uses.Add(uses);

    /// <summary>The photo a slot shows for this id: its own, else the shared one.</summary>
    public Photo? Find(int slot, string? id) => Slot(slot).Get(id) ?? Shared.Get(id);
    public (Photo Photo, byte[] Data)? Read(int slot, string? id) => Slot(slot).Read(id) ?? Shared.Read(id);

    /// <summary>Every use of the photos of one store. A room that has its own photo of that name doesn't use the shared one.</summary>
    /// <param name="visible">Which slots the caller may hear about.</param>
    public ILookup<string, string> Uses(int? slot, Func<int, bool>? visible = null) => _uses.SelectMany(u => u())
        .Where(u => u.Slot is not { } n || (visible?.Invoke(n) != false && (slot == n || (slot == null && Shared.Get(u.Id) != null && Slot(n).Get(u.Id) == null)))).ToLookup(u => u.Id, u => u.Text, StringComparer.Ordinal);
}
