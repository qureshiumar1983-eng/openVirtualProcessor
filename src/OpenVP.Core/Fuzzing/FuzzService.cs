using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;

namespace OpenVP.Core.Fuzzing;

/// <summary>
/// The random tests of a processor's slots: starts, follows and stops them, and keeps each slot's last ones in <c>data/programNN/fuzz/&lt;id&gt;.json</c>.
/// One runs in a slot at a time, and two at most altogether.
/// </summary>
public sealed class FuzzService(Processor processor, SlotSafetyOptions safety) : IDisposable
{
    public const int KeptPerSlot = 20, MaxAtOnce = 2;
    private const long MaxFile = 16 * 1024 * 1024;
    private static readonly Regex Id = new("^[0-9a-f]{8}$", RegexOptions.CultureInvariant);

    private sealed class Active(FuzzRun run) { public readonly FuzzRun Run = run; public readonly CancellationTokenSource Cancel = new(); public Thread? Thread; }

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, Active> _active = new();
    private bool _disposed;

    /// <summary>A run is over and saved. Raised on its own thread.</summary>
    public event Action<FuzzRun>? Finished;

    /// <summary>Whether the slot may be tested now, and if not why.</summary>
    public SlotSafetyReport Check(int slot) => SlotSafety.Check(processor.Slot(slot), safety);

    /// <summary>Starts a run and returns at once.</summary>
    /// <exception cref="ArgumentException">An option is wrong.</exception>
    /// <exception cref="SlotNotSafeException">The slot may not be tested.</exception>
    /// <exception cref="InvalidOperationException">One is running already.</exception>
    public FuzzRun Start(int slot, FuzzOptions options, string who)
    {
        options = options.Validated();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active.ContainsKey(slot)) throw new InvalidOperationException($"A random test is already running in slot {slot}.");
            if (_active.Count >= MaxAtOnce) throw new InvalidOperationException($"{MaxAtOnce} random tests are running already. Wait for one to finish.");
            if (Check(slot) is { Safe: false } no) throw new SlotNotSafeException(no.Problems);
            var a = new Active(new FuzzRun { Id = Guid.NewGuid().ToString("N")[..8], Slot = slot, Who = who, Options = options, Program = processor.Slot(slot).Runtime?.ProgramName });
            _active[slot] = a;
            // Its own thread, with none of the caller's context: presses belong to no request.
            a.Thread = new Thread(() => Work(a)) { IsBackground = true, Name = $"random test {slot:00}" };
            a.Thread.UnsafeStart();
            return a.Run;
        }
    }

    private void Work(Active a)
    {
        var slot = processor.Slot(a.Run.Slot);
        slot.Log("Notice", $"Random test started (seed {a.Run.Options.Seed}, {a.Run.Options.Actions} actions). The program is restarted for it and again afterwards.");
        FuzzRunner.Run(slot, a.Run, safety, a.Cancel.Token);
        try { slot.Log(a.Run.Status == FuzzStatus.Passed ? "Notice" : "Warning", $"Random test {a.Run.Status}: {a.Run.Message}"); } catch (Exception) { /* closing */ }
        lock (_gate)
        {
            try { IntegrationFiles.Save(FileOf(a.Run.Slot, a.Run.Id), a.Run); Trim(a.Run.Slot); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { slot.Log("Warning", $"The result of the random test couldn't be saved: {e.Message}"); }
            _active.TryRemove(a.Run.Slot, out _);
        }
        try { Finished?.Invoke(a.Run); } catch (Exception) { /* the run is over whatever a listener does */ }
    }

    public FuzzRun? Running(int slot) => _active.GetValueOrDefault(slot)?.Run;

    public bool Stop(int slot)
    {
        if (!_active.TryGetValue(slot, out var a)) return false;
        a.Cancel.Cancel();
        return true;
    }

    public FuzzRun? Get(int slot, string? id)
    {
        if (id == null || !Id.IsMatch(id)) return null;
        if (Running(slot) is { } r && r.Id == id) return r;
        lock (_gate) return Read(FileOf(slot, id));
    }

    /// <summary>The slot's runs, the newest first; the one going on is first.</summary>
    public IReadOnlyList<FuzzRun> List(int slot)
    {
        var res = new List<FuzzRun>();
        var now = Running(slot);
        if (now != null) res.Add(now);
        lock (_gate) res.AddRange(Files(slot).Select(f => Read(f.FullName)).OfType<FuzzRun>().Where(r => r.Id != now?.Id).OrderByDescending(r => r.Started));
        return res;
    }

    private string Folder(int slot) => Path.Combine(DataLayout.SlotFolder(processor.DataDirectory, slot), "fuzz");
    private string FileOf(int slot, string id) => Path.Combine(Folder(slot), id + ".json");

    private List<FileInfo> Files(int slot)
    {
        try { return new DirectoryInfo(Folder(slot)) is { Exists: true } d ? d.EnumerateFiles("*.json").Where(f => Id.IsMatch(Path.GetFileNameWithoutExtension(f.Name))).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private void Trim(int slot) { foreach (var f in Files(slot).OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptPerSlot)) f.Delete(); }

    private static FuzzRun? Read(string path)
    {
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists || f.Length > MaxFile) return null;
            var r = JsonSerializer.Deserialize<FuzzRun>(File.ReadAllText(path), IntegrationFiles.Json);
            return r is { Over: true, Options: not null, Notes: not null } && r.Id == Path.GetFileNameWithoutExtension(path) ? r : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Stops what is running and gives it a while to put its slot back.</summary>
    public void Dispose()
    {
        List<Active> left;
        lock (_gate) { _disposed = true; left = _active.Values.ToList(); }
        foreach (var a in left) a.Cancel.Cancel();
        foreach (var a in left) a.Thread?.Join(TimeSpan.FromSeconds(10));
    }
}
