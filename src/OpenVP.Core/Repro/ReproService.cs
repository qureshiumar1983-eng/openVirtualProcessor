using OpenVP.Core.Learning;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Repro;

/// <summary>A replay that is going on, or the last one.</summary>
/// <param name="Doing">What it is at, while it runs.</param>
/// <param name="From">The run it plays, or the name of the file that was sent.</param>
public sealed record ReproRun(string Id, int Slot, string Name, string From, string Who, DateTimeOffset Started, DateTimeOffset? Finished, string Doing, ReproResult? Result, string? Error);

/// <summary>
/// Makes files of the failed checks this OpenVP remembers, and plays such files again, one at a time and away from the slots. Only ever because somebody asked.
/// </summary>
public sealed class ReproService(Processor processor, ProgramVersions versions, ReproStore store, FlightRecorder? flight, ThrowawayOptions options) : IDisposable
{
    private sealed class Active(ReproRun run) { public volatile ReproRun Run = run; public readonly CancellationTokenSource Cts = new(); public Task Task = Task.CompletedTask; public ReproFile? File; public IReadOnlyList<(string, byte[])>? Program; public volatile string? StoppedBy; }

    private readonly Dictionary<int, Active> _runs = new();
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>A replay ended, however it went.</summary>
    public event Action<ReproRun>? Finished;
    public ReproStore Store => store;

    // ------------------------------------------------------------------ making the file

    /// <summary>The file of a failed run: what was kept of it, more of the device traffic before it from the flight recorder, and the program. Null when nothing was kept.</summary>
    public ReproFile? Export(int slot, string runId, bool withProgram = true)
    {
        if (store.Get(slot, runId) is not { } f) return null;
        var notes = f.Notes.ToList();
        f = WithFlight(f, notes);
        if (withProgram)
        {
            var files = Program(f);
            if (files == null) notes.Add("The program isn't kept here any more, so it isn't in the file.");
            else if (files.Sum(x => (long)x.Data.Length) > ReproFile.MaxProgramBytes) notes.Add("The program is too big for the file. Send it along.");
            else f = f with { Program = f.Program with { Files = files.Select(x => new ReproBlob(x.Name, Convert.ToBase64String(x.Data))).ToList() } };
        }
        else notes.Add($"The program {f.Program.File} was left out.");
        return f with { Notes = notes };
    }

    /// <summary>The program of a run: in the file, a kept version, or what is loaded now if that is the same file.</summary>
    public IReadOnlyList<(string Name, byte[] Data)>? Program(ReproFile f)
    {
        if (f.ProgramFiles() is { } own) return own;
        if (!processor.IsValidSlot(f.Slot)) return null;
        bool Right(IReadOnlyList<(string Name, byte[] Data)>? files) => files is { Count: > 0 } && (f.Program.Sha256 == null || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(files[0].Data)).Equals(f.Program.Sha256, StringComparison.OrdinalIgnoreCase));
        foreach (var id in versions.List(f.Slot).Where(v => f.Program.Version == null || v.Id == f.Program.Version).Select(v => v.Id))
            if (versions.ReadFiles(f.Slot, id) is { } files && Right(files)) return files;
        if (f.Program.Sha256 == null || processor.Slot(f.Slot).ProgramPath is not { } path || !File.Exists(path)) return null;
        try { var now = ProgramSource.Companions(path).Select(c => (Path.GetFileName(c.Name), File.ReadAllBytes(c.Source))).ToList(); return Right(now) ? now : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // The more the simulators' rules are learned from, the better. What the check itself saw is kept already.
    private ReproFile WithFlight(ReproFile f, List<string> notes)
    {
        var near = flight?.List(f.Slot).Where(c => c.TriggeredAt >= f.Started.AddMinutes(-30) && c.TriggeredAt <= f.Finished.AddMinutes(2)).Take(3).ToList() ?? [];
        if (near.Count == 0) return f;
        var events = near.Select(c => flight!.Get(f.Slot, c.Id)).OfType<FlightCapture>().SelectMany(c => c.Events).Where(e => e.Time < f.Started && e.Length == null && e.Kind is FlightKinds.Tx or FlightKinds.Rx)
            .DistinctBy(e => (e.Time, e.Kind, e.Name, e.Value)).OrderBy(e => e.Time).Select(e => e with { T = (e.Time - f.Started).TotalMilliseconds }).ToList();
        var more = ReproTraffics.Clean(TrafficLog.FromEvents(events), []);
        var all = f.Traffic.ToList();
        var added = 0;
        foreach (var m in more)
        {
            var i = all.FindIndex(t => t.Kind == m.Kind && t.Target == m.Target);
            if (i >= 0 && all[i].Lines.Count(l => l.T < 0) >= m.Lines.Count) continue;
            added += m.Lines.Count;
            if (i < 0) all.Add(m); else all[i] = all[i] with { Lines = [.. m.Lines, .. all[i].Lines.Where(l => l.T >= 0)] };
        }
        if (added > 0) notes.Add($"Has {added} messages from before the check out of the flight recorder.");
        return f with { Traffic = all };
    }

    // ------------------------------------------------------------------ playing it

    public ReproRun? Get(int slot) { lock (_gate) return _runs.GetValueOrDefault(slot)?.Run; }

    /// <summary>Starts a replay and returns at once. Throws <see cref="ReproException"/> or, when one is running, <see cref="InvalidOperationException"/>.</summary>
    /// <param name="slot">Whose replay it is, for who may see it; nothing happens in that slot.</param>
    public ReproRun Start(int slot, ReproFile file, string from, string who, int tries = 2, IReadOnlyList<(string Name, byte[] Data)>? program = null)
    {
        if (tries is < 1 or > ReproRunner.MaxTries) throw new ReproException($"It can be tried 1 to {ReproRunner.MaxTries} times.");
        program ??= file.ProgramFiles() ?? (file.Slot == slot ? Program(file) : null) ?? // another slot's program isn't the caller's to have
             throw new ReproException($"The program {file.Program.File} isn't in the file, and this OpenVP doesn't have it.");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_runs.Values.Any(x => x.Run.Finished == null)) throw new InvalidOperationException("Another failure is being played again on this OpenVP. Try again when it is done.");
            var a = new Active(new ReproRun(Guid.NewGuid().ToString("N")[..10], slot, file.Name, from, who, DateTimeOffset.UtcNow, null, "Starting…", null, null)) { File = file, Program = program };
            _runs[slot] = a;
            var started = a.Run;
            a.Task = Task.Run(() => RunAsync(a, file, program, tries));
            return started;
        }
    }

    private async Task RunAsync(Active a, ReproFile file, IReadOnlyList<(string, byte[])> program, int tries)
    {
        var end = a.Run;
        try
        {
            a.Cts.CancelAfter(TimeSpan.FromMinutes(5) + tries * (TimeSpan.FromSeconds(file.TimeoutSeconds) + TimeSpan.FromMinutes(2)));
            var r = await ReproRunner.RunAsync(file, options, program, tries, s => a.Run = a.Run with { Doing = s }, a.Cts.Token).ConfigureAwait(false);
            end = a.Run with { Result = r };
        }
        catch (OperationCanceledException) when (a.Cts.IsCancellationRequested) { end = a.Run with { Error = a.StoppedBy is { } who ? $"Stopped by {who}." : "Stopped: it took too long." }; }
        catch (Exception e) { end = a.Run with { Error = e is ReproException or ThrowawayException ? e.Message : $"It couldn't be played: {e.Message}" }; }
        a.Run = end with { Finished = DateTimeOffset.UtcNow, Doing = "" };
        try { Finished?.Invoke(a.Run); } catch (Exception) { /* a listener's trouble */ }
    }

    public bool Stop(int slot, string who)
    {
        lock (_gate)
        {
            if (_runs.GetValueOrDefault(slot) is not { Run.Finished: null } a) return false;
            a.StoppedBy ??= who;
            _ = a.Cts.CancelAsync();
            return true;
        }
    }

    public async Task WaitAsync(int slot, TimeSpan max, CancellationToken cancel = default)
    {
        Task? t;
        lock (_gate) t = _runs.GetValueOrDefault(slot)?.Task;
        if (t != null) try { await t.WaitAsync(max, cancel).ConfigureAwait(false); } catch (TimeoutException) { }
    }

    /// <summary>The files of a test made of the last replay of a slot, or null when there was none.</summary>
    public IReadOnlyList<(string Name, byte[] Data)>? TestFiles(int slot)
    {
        Active? a;
        lock (_gate) a = _runs.GetValueOrDefault(slot);
        return a?.File == null ? null : ReproRunner.TestFiles(a.File, a.Program, a.Run.Result is { Verdict: ReproResult.Same, FreshStart: true });
    }

    public void Dispose()
    {
        List<Active> all;
        lock (_gate) { if (_disposed) return; _disposed = true; all = _runs.Values.ToList(); }
        foreach (var a in all) a.Cts.Cancel();
        try { Task.WaitAll(all.Select(a => a.Task).ToArray(), TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }
}
