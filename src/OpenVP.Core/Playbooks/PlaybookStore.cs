using System.Text;

namespace OpenVP.Core.Playbooks;

/// <summary>Where a playbook comes from: it ships with OpenVP, it was made here, or it is a built-in one changed here.</summary>
public enum PlaybookSource { BuiltIn, Own, Changed }

public sealed record StoredPlaybook(Playbook Playbook, PlaybookSource Source);

/// <summary>A file in the playbooks folder that couldn't be used. It is left where it is.</summary>
public sealed record PlaybookFileProblem(string File, string Message);

/// <summary>Someone else saved the playbook since it was opened.</summary>
public sealed class PlaybookConflictException(string message) : Exception(message);

/// <summary>
/// The processor's playbooks: the built-in ones, and those made or changed here, one file each in <c>data/playbooks/&lt;id&gt;.json</c>. A file with the id of a
/// built-in playbook replaces it; deleting it brings the built-in one back. A file that can't be read is reported in <see cref="Problems"/> and
/// otherwise ignored. Safe to use from any thread; reading never touches the disk.
/// </summary>
public sealed class PlaybookStore
{
    /// <summary>How many playbooks of its own a processor can have.</summary>
    public const int MaxPlaybooks = 500;

    private readonly string _dir;
    private readonly Security.HumanMarks _marks;
    private readonly object _gate = new();
    private readonly IReadOnlyDictionary<string, Playbook> _builtIn;
    private readonly Dictionary<string, Playbook> _own = new(StringComparer.Ordinal);
    private readonly List<PlaybookFileProblem> _problems = new();

    /// <summary>Raised (outside the lock) with the id after a playbook was saved or deleted.</summary>
    public event Action<string>? Changed;

    public PlaybookStore(string dataDirectory, IEnumerable<Playbook>? builtIn = null)
    {
        _dir = Path.Combine(dataDirectory, "playbooks");
        _marks = Security.HumanMarks.Open(dataDirectory);
        _builtIn = (builtIn ?? BuiltInPlaybooks.All).ToDictionary(p => p.Id, StringComparer.Ordinal);
        Reload();
    }

    public string Folder => _dir;

    /// <summary>Reads the folder again (after an import or a restored backup).</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _own.Clear();
            _problems.Clear();
            List<string> files;
            try { files = Directory.Exists(_dir) ? Directory.EnumerateFiles(_dir, "*.json").Order(StringComparer.Ordinal).ToList() : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problems.Add(new("playbooks", $"The folder can't be read: {e.Message}")); return; }
            foreach (var f in files)
            {
                var name = Path.GetFileName(f);
                if (_problems.Count >= 100) break;
                try
                {
                    if (_own.Count >= MaxPlaybooks) { _problems.Add(new(name, $"Not loaded: there can be at most {MaxPlaybooks} playbooks.")); continue; }
                    if (new FileInfo(f).Length > Playbook.MaxBytes + Security.HumanMarks.PlaybookExtra) { _problems.Add(new(name, "Not loaded: the file is too large.")); continue; }
                    var text = File.ReadAllText(f);
                    var pb = Playbook.Parse(Security.HumanMarks.PlaybookOf(text));
                    if (name != pb.Id + ".json") { _problems.Add(new(name, $"Not loaded: the file has to be called {pb.Id}.json, like the id in it.")); continue; }
                    // Who an action is approved for is for somebody here to say, not for the file.
                    if (!_marks.IsPlaybookFromHere(text) && pb.Steps.OfType<ActStep>().Any())
                    {
                        pb = pb with { Steps = pb.Steps.Select(s => s is ActStep a ? a with { ApprovedFor = PlaybookApproval.None } : s).ToList() };
                        _problems.Add(new(name, "Came with an import or was changed outside OpenVP, so nothing it does is approved. Look at it again: choose who each action is approved for, and save it."));
                    }
                    _own[pb.Id] = pb;
                }
                catch (Exception e) when (e is PlaybookFormatException or IOException or UnauthorizedAccessException) { _problems.Add(new(name, e.Message)); }
            }
        }
    }

    /// <summary>Files in the folder that weren't loaded, and why.</summary>
    public IReadOnlyList<PlaybookFileProblem> Problems { get { lock (_gate) return _problems.ToList(); } }

    /// <summary>Every playbook, by title.</summary>
    public IReadOnlyList<StoredPlaybook> List()
    {
        lock (_gate)
            return _own.Values.Select(p => new StoredPlaybook(p, _builtIn.ContainsKey(p.Id) ? PlaybookSource.Changed : PlaybookSource.Own))
                .Concat(_builtIn.Values.Where(p => !_own.ContainsKey(p.Id)).Select(p => new StoredPlaybook(p, PlaybookSource.BuiltIn)))
                .OrderBy(p => p.Playbook.Title, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Playbook.Id, StringComparer.Ordinal).ToList();
    }

    public StoredPlaybook? Get(string? id)
    {
        if (id == null) return null;
        lock (_gate)
        {
            if (_own.TryGetValue(id, out var own)) return new(own, _builtIn.ContainsKey(id) ? PlaybookSource.Changed : PlaybookSource.Own);
            return _builtIn.TryGetValue(id, out var b) ? new(b, PlaybookSource.BuiltIn) : null;
        }
    }

    /// <summary>
    /// Saves a playbook from JSON. A new one keeps its version; a changed one gets a version above the one it replaces (a higher one in the JSON is kept).
    /// Saving what is already there changes nothing. Throws <see cref="PlaybookFormatException"/> with every problem, or
    /// <see cref="PlaybookConflictException"/> when <paramref name="expectedVersion"/> is given and isn't the version stored now (0: it must not exist yet).
    /// </summary>
    public StoredPlaybook Save(string json, int? expectedVersion = null)
    {
        var pb = Playbook.Parse(json);
        StoredPlaybook saved;
        lock (_gate)
        {
            var current = _own.GetValueOrDefault(pb.Id) ?? _builtIn.GetValueOrDefault(pb.Id);
            if (expectedVersion is { } want && want != (current?.Version ?? 0))
                throw new PlaybookConflictException(current == null ? $"There's no playbook \"{pb.Id}\" any more: it was deleted." : want == 0
                    ? $"There already is a playbook \"{pb.Id}\" ({current.Title})."
                    : $"\"{current.Title}\" was changed by someone else (it is version {current.Version} now, you started from {want}). Open it again.");
            if (current != null)
            {
                if ((pb with { Version = current.Version }).ToJson() == current.ToJson()) return Get(pb.Id)!;
                pb = pb with { Version = Math.Max(pb.Version, current.Version + 1) };
            }
            if (!_own.ContainsKey(pb.Id) && _own.Count >= MaxPlaybooks) throw new InvalidOperationException($"There can be at most {MaxPlaybooks} playbooks. Delete one first.");
            var text = pb.ToJson();
            if (Encoding.UTF8.GetByteCount(text) > Playbook.MaxBytes) throw new PlaybookFormatException($"The playbook is too large ({Playbook.MaxBytes / 1024} KB at most).");
            Directory.CreateDirectory(_dir);
            var path = PathFor(pb.Id);
            // A file that couldn't be read is kept beside the new one instead of being lost.
            if (!_own.ContainsKey(pb.Id) && File.Exists(path)) File.Move(path, path + ".bad", true);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, _marks.SignPlaybook(text));
            File.Move(tmp, path, true);
            _own[pb.Id] = pb;
            _problems.RemoveAll(p => p.File == pb.Id + ".json");
            saved = new(pb, _builtIn.ContainsKey(pb.Id) ? PlaybookSource.Changed : PlaybookSource.Own);
        }
        Changed?.Invoke(pb.Id);
        return saved;
    }

    /// <summary>Deletes a playbook made here, or brings a changed built-in one back. False if there's nothing of that id to delete (a built-in one can be turned off instead: save it with "enabled": false).</summary>
    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (!_own.ContainsKey(id)) return false;
            File.Delete(PathFor(id));
            _own.Remove(id);
        }
        Changed?.Invoke(id);
        return true;
    }

    /// <summary>Only ever called with a valid id, so it stays in the folder.</summary>
    private string PathFor(string id) => Path.Combine(_dir, id + ".json");
}
