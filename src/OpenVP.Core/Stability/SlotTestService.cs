using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Stability;

/// <summary>A long automatic test of one slot and what came of it. Written by one thread; readers see each property whole.</summary>
public abstract class SlotTestRun
{
    public string Id { get; set; } = "";
    public int Slot { get; set; }
    public string? Program { get; set; }
    /// <summary>The program file that was tested, so a result can be told to be of another version.</summary>
    public string? ProgramSha256 { get; set; }
    public string Who { get; set; } = "";
    public DateTimeOffset Started { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Ended { get; set; }
    /// <summary>One of <see cref="FuzzStatus"/>.</summary>
    public string Status { get; set; } = FuzzStatus.Running;
    /// <summary>What it is doing, or how it ended, in a sentence.</summary>
    public string Message { get; set; } = "Starting";
    public List<string> Notes { get; set; } = new();

    [JsonIgnore] public bool Over => Status != FuzzStatus.Running;

    internal void Note(string n) { if (Notes.Count < 30 && !Notes.Contains(n)) Notes = [.. Notes, n]; }

    /// <summary>Written last: whoever sees it over sees the rest too.</summary>
    internal void End(string status, string message) { Ended = DateTimeOffset.Now; Message = message; Status = status; }
}

/// <summary>
/// One kind of long test for a processor's slots: starts, follows and stops runs, and keeps each slot's last ones in <c>data/programNN/&lt;folder&gt;/&lt;id&gt;.json</c>.
/// One run at a time altogether, because it measures the whole OpenVP process and keeps the computer busy.
/// </summary>
public sealed class SlotTestService<TRun>(Processor processor, SlotSafetyOptions safety, string folder, string title, Action<ProgramSlot, TRun, SlotSafetyOptions, CancellationToken> work) : IDisposable
    where TRun : SlotTestRun
{
    public const int KeptPerSlot = 20;
    private const long MaxFile = 16 * 1024 * 1024;
    private static readonly Regex IdForm = new("^[0-9a-f]{8}$", RegexOptions.CultureInvariant);

    private sealed class Active(TRun run) { public readonly TRun Run = run; public readonly CancellationTokenSource Cancel = new(); public Thread? Thread; }

    private readonly object _gate = new();
    private volatile Active? _active;
    private bool _disposed;

    /// <summary>A run is over and saved. Raised on its own thread.</summary>
    public event Action<TRun>? Finished;

    public SlotSafetyReport Check(int slot)
    {
        var r = SlotSafety.Check(processor.Slot(slot), safety);
        var others = processor.Slots.Where(s => s.Number != slot && s.State == SlotState.Running).Select(s => s.Number).ToList();
        return others.Count == 0 ? r : r with { Notes = [.. r.Notes, $"Slot {string.Join(", ", others)} also run{(others.Count == 1 ? "s" : "")} a program on this computer. The test keeps the computer busy, so don't start it while people use {(others.Count == 1 ? "that room" : "those rooms")}."] };
    }

    /// <summary>Starts a run (its options already set and checked) and returns at once.</summary>
    /// <exception cref="SlotNotSafeException">The slot may not be tested.</exception>
    /// <exception cref="InvalidOperationException">One is running already.</exception>
    public TRun Start(int slot, TRun run, string who)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is { } now) throw new InvalidOperationException(now.Run.Slot == slot ? $"A {title} is already running in slot {slot}." : $"A {title} is running in another slot. Only one runs at a time.");
            if (SlotSafety.Check(processor.Slot(slot), safety) is { Safe: false } no) throw new SlotNotSafeException(no.Problems);
            (run.Id, run.Slot, run.Who, run.Program) = (Guid.NewGuid().ToString("N")[..8], slot, who, processor.Slot(slot).Runtime?.ProgramName);
            var a = _active = new Active(run);
            // Its own thread, with none of the caller's context: presses belong to no request.
            a.Thread = new Thread(() => Work(a)) { IsBackground = true, Name = $"{title} {slot:00}", Priority = ThreadPriority.BelowNormal };
            a.Thread.UnsafeStart();
            return run;
        }
    }

    private void Work(Active a)
    {
        var slot = processor.Slot(a.Run.Slot);
        slot.Log("Notice", $"The {title} started. The program is restarted for it and again afterwards.");
        try
        {
            a.Run.ProgramSha256 = ProgramHash.Of(slot.ProgramPath);
            work(slot, a.Run, safety, a.Cancel.Token);
        }
        catch (Exception e) { a.Run.End(FuzzStatus.Error, "It couldn't go on: " + e.Message); }
        try { slot.Log(a.Run.Status == FuzzStatus.Passed ? "Notice" : "Warning", $"The {title} is over ({a.Run.Status}): {a.Run.Message}"); } catch (Exception) { /* closing */ }
        lock (_gate)
        {
            try
            {
                IntegrationFiles.Save(FileOf(a.Run.Slot, a.Run.Id), a.Run);
                foreach (var f in Files(a.Run.Slot).OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptPerSlot)) f.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { slot.Log("Warning", $"The result of the {title} couldn't be saved: {e.Message}"); }
            _active = null;
        }
        try { Finished?.Invoke(a.Run); } catch (Exception) { /* the run is over whatever a listener does */ }
    }

    public TRun? Running(int slot) => _active?.Run is { } r && r.Slot == slot ? r : null;
    /// <summary>A run in some other slot, which this one has to wait for.</summary>
    public bool BusyElsewhere(int slot) => _active?.Run is { } r && r.Slot != slot;

    public bool Stop(int slot)
    {
        if (_active is not { } a || a.Run.Slot != slot) return false;
        a.Cancel.Cancel();
        return true;
    }

    public TRun? Get(int slot, string? id)
    {
        if (id == null || !IdForm.IsMatch(id)) return null;
        if (Running(slot) is { } r && r.Id == id) return r;
        lock (_gate) return Read(FileOf(slot, id));
    }

    /// <summary>The slot's runs, the newest first; the one going on is first.</summary>
    public IReadOnlyList<TRun> List(int slot)
    {
        var res = new List<TRun>();
        var now = Running(slot);
        if (now != null) res.Add(now);
        lock (_gate) res.AddRange(Files(slot).Select(f => Read(f.FullName)).OfType<TRun>().Where(r => r.Id != now?.Id).OrderByDescending(r => r.Started));
        return res;
    }

    private string Folder(int slot) => Path.Combine(DataLayout.SlotFolder(processor.DataDirectory, slot), folder);
    private string FileOf(int slot, string id) => Path.Combine(Folder(slot), id + ".json");

    private List<FileInfo> Files(int slot)
    {
        try { return new DirectoryInfo(Folder(slot)) is { Exists: true } d ? d.EnumerateFiles("*.json").Where(f => IdForm.IsMatch(Path.GetFileNameWithoutExtension(f.Name))).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static TRun? Read(string path)
    {
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists || f.Length > MaxFile) return null;
            var r = JsonSerializer.Deserialize<TRun>(File.ReadAllText(path), IntegrationFiles.Json);
            return r is { Over: true, Notes: not null } && r.Id == Path.GetFileNameWithoutExtension(path) ? r : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Stops what is running and gives it a while to put its slot back.</summary>
    public void Dispose()
    {
        Active? a;
        lock (_gate) { _disposed = true; a = _active; }
        a?.Cancel.Cancel();
        a?.Thread?.Join(TimeSpan.FromSeconds(10));
    }
}
