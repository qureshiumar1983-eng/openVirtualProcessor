using OpenVP.Core.Ops;

namespace OpenVP.Core.Testing;

/// <summary>How throwaway processors are made. The defaults suit a server that also runs real rooms.</summary>
public sealed record ThrowawayOptions
{
    /// <summary>Adds the program loaders (SIMPL#, SIMPL Windows) to a new processor.</summary>
    public required Action<Processor> AddLoaders { get; init; }
    /// <summary>The data folder the throwaway folders are made in (<see cref="ThrowawayFolder"/>). Default: the slot's.</summary>
    public string? DataDirectory { get; init; }
    /// <summary>What a program gets to start up before anything is run in it.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>A program that takes longer to load and start is given up.</summary>
    public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>How long a program may take to stop when the processor is thrown away.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>The most NVRAM, User files, device settings and panel projects that are copied.</summary>
    public long MaxStateBytes { get; init; } = 200L * 1024 * 1024;
}

/// <summary>A program that couldn't be tried: it doesn't load, doesn't start, or can't be kept apart from the room.</summary>
public class ThrowawayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A program hangs and can't be stopped. It stays in memory until OpenVP is restarted, so nothing more should be tried.</summary>
public sealed class ThrowawayStuckException(string message) : ThrowawayException(message);

/// <summary>
/// Makes throwaway processors for one slot (<see cref="LoadAsync"/>), all starting from the same copy of what the slot holds: NVRAM, User files, slot settings, simulators,
/// network redirects and panel projects as they were when the bench was made. The slot itself is only read. Dispose it when done; that deletes the copy.
/// </summary>
public sealed class ThrowawayBench : IDisposable
{
    private readonly ThrowawayOptions _options;
    private readonly RecordingStore? _recordings;
    private readonly ThrowawayFolder _folder;
    private readonly string? _data;
    private string _seed => _folder.FullName;

    /// <param name="slot">The slot whose state is copied and whose number the program sees.</param>
    /// <param name="recordings">Where the recordings named by a suite's replay steps are read from.</param>
    /// <exception cref="ThrowawayException">The slot holds too much to copy, or it can't be copied.</exception>
    public ThrowawayBench(ProgramSlot slot, ThrowawayOptions options, RecordingStore? recordings = null)
    {
        SlotNumber = slot.Number;
        _options = options;
        _recordings = recordings;
        _data = options.DataDirectory ?? slot.Processor.DataDirectory;
        _folder = ThrowawayFolder.Create(_data);
        try
        {
            var data = slot.Processor.DataDirectory;
            var folders = new[] { "nvram", "user", "devices" }.Select(f => Path.Combine($"program{SlotNumber:00}", f)).Append(Path.Combine("panels", $"slot{SlotNumber:00}")).ToList();
            var links = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            var size = folders.Select(f => new DirectoryInfo(Path.Combine(data, f))).Where(d => d.Exists).SelectMany(d => d.EnumerateFiles("*", links)).Sum(f => f.Length);
            if (size > options.MaxStateBytes)
                throw new ThrowawayException($"The slot's NVRAM, User files and panel projects are too large to copy ({size / 1048576} MB; at most {options.MaxStateBytes / 1048576} MB).");
            foreach (var f in folders) SlotSnapshots.Copy(Path.Combine(data, f), Path.Combine(_seed, f), f, []);
            var settings = Path.Combine(slot.Directory, "slot.json");
            if (File.Exists(settings)) File.Copy(settings, Path.Combine(_seed, $"program{SlotNumber:00}", "slot.json"));
        }
        catch (Exception e)
        {
            Dispose();
            if (e is IOException or UnauthorizedAccessException) throw new ThrowawayException($"The slot's files couldn't be copied: {e.Message}", e);
            throw;
        }
    }

    private ThrowawayBench(int slot, ThrowawayOptions options) { SlotNumber = slot; _options = options; _data = options.DataDirectory; _folder = ThrowawayFolder.Create(_data); }

    /// <summary>A bench with nothing on it, for a program that comes with everything it needs (<see cref="SetUpAsync"/>).</summary>
    public static ThrowawayBench Empty(int slot, ThrowawayOptions options) => new(slot, options);

    public int SlotNumber { get; }

    /// <summary>
    /// A new processor that <paramref name="setUp"/> fills and in which it starts a program, on a thread of its own and within <see cref="ThrowawayOptions.LoadTimeout"/>.
    /// </summary>
    /// <exception cref="ThrowawayException">It didn't work.</exception>
    public async Task<ThrowawayProcessor> SetUpAsync(Action<ThrowawayProcessor> setUp, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var folder = ThrowawayFolder.Create(_data);
        var dir = folder.FullName;
        ThrowawayProcessor? made = null;
        try
        {
            SlotSnapshots.Copy(_seed, dir, "", []);
            made = new ThrowawayProcessor(folder, SlotNumber, _options, _recordings);
            var p = made;
            await made.Start(() => setUp(p), cancel).ConfigureAwait(false);
            return made;
        }
        catch
        {
            if (made != null) await made.DisposeAsync().ConfigureAwait(false); // a stuck one says so instead
            else folder.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A new processor with this program running in it, in the slot number of the bench. <paramref name="files"/> is the program first, then its companions, as
    /// <see cref="ProgramVersions.ReadFiles"/> gives them. Dispose it with <see cref="ThrowawayProcessor.DisposeAsync"/>.
    /// </summary>
    /// <param name="before">Called with the new processor before the program is loaded, to watch it from its first change on.</param>
    /// <param name="suite">The suite that will be run in it: the simulators of its "sim" environment, if it has one, take the place of the slot's.</param>
    /// <exception cref="ThrowawayException">The program can't be tried.</exception>
    public async Task<ThrowawayProcessor> LoadAsync(IReadOnlyList<(string Name, byte[] Data)> files, CancellationToken cancel = default, Action<ThrowawayProcessor>? before = null, TestSuite? suite = null)
    {
        if (files.Count == 0) throw new ArgumentException("No files.");
        cancel.ThrowIfCancellationRequested();
        var folder = ThrowawayFolder.Create(_data);
        var dir = folder.FullName;
        ThrowawayProcessor? made = null;
        try
        {
            SlotSnapshots.Copy(_seed, dir, "", []);
            made = new ThrowawayProcessor(folder, SlotNumber, _options, _recordings);
            if (suite?.Environments?.Sim is { } sim) SuiteEnvironments.SetUp(made.Processor, SlotNumber, sim);
            var uploads = DataLayout.Uploads(dir, SlotNumber);
            Directory.CreateDirectory(uploads);
            foreach (var (name, data) in files) File.WriteAllBytes(Path.Combine(uploads, Path.GetFileName(name)), data);
            before?.Invoke(made);
            await made.Start(Path.Combine(uploads, Path.GetFileName(files[0].Name)), cancel).ConfigureAwait(false);
            return made;
        }
        catch (Exception e)
        {
            if (made != null) await made.DisposeAsync().ConfigureAwait(false); // a stuck one says so instead
            else folder.Dispose();
            if (e is IOException or UnauthorizedAccessException) throw new ThrowawayException($"The program's files couldn't be copied: {e.Message}", e);
            if (e is Rigs.RigException) throw new ThrowawayException($"The simulators of the suite couldn't be set up: {e.Message}", e);
            throw;
        }
    }

    public void Dispose() => _folder.Dispose();
}

/// <summary>
/// A processor that exists only to try one program: its own temporary data folder, no web server or panels, and no way to the room's equipment
/// (<see cref="Processor.Isolated"/>). The slot's simulators run in it, on ports of their own. Made by <see cref="ThrowawayBench"/>; its <see cref="Slot"/> can be watched
/// (signals, port traffic, panels) like any other while a suite or recording runs.
/// </summary>
public sealed class ThrowawayProcessor : IAsyncDisposable
{
    private readonly ThrowawayFolder _folder;
    private string _dir => _folder.FullName;
    private readonly ThrowawayOptions _options;
    private readonly RecordingStore? _source;
    private bool _disposed;

    internal ThrowawayProcessor(ThrowawayFolder folder, int slot, ThrowawayOptions options, RecordingStore? source)
    {
        _folder = folder; _options = options; _source = source;
        Processor = new Processor(_dir, slot) { Isolated = true };
        Slot = Processor.Slot(slot);
        Recordings = new SlotRecordings(Processor, new RecordingStore(_dir));
        options.AddLoaders(Processor);
        StartSimulators();
    }

    public Processor Processor { get; }
    public ProgramSlot Slot { get; }
    public SlotRecordings Recordings { get; }

    /// <summary>Why a part of the program wasn't run, which makes a result say little; or null.</summary>
    public string? Incomplete => Processor.IsolationRefusal;

    // The room's own simulators hold their ports, so these get others, and whatever pointed at the old ones is pointed here.
    private void StartSimulators()
    {
        var io = Slot.Io;
        foreach (var h in io.Simulators.All.Where(h => h.Def.Kind is "tcp" or "udp" && h.Def.Port != 0))
        {
            var def = h.Def.Clone();
            def.Port = 0;
            io.Simulators.Update(def.Id, def);
            foreach (var host in new[] { "127.0.0.1", "localhost" })
            {
                foreach (var r in io.Redirects.List.Where(r => r.To.Equals($"{host}:{h.Def.Port}", StringComparison.OrdinalIgnoreCase))) { r.To = "sim:" + def.Id; io.Redirects.Update(r.Id, r); }
                try { io.Redirects.Add(new RedirectEntry { From = $"{host}:{h.Def.Port}", To = "sim:" + def.Id, Proto = def.Kind }); }
                catch (ArgumentException) { } // the slot has as many redirects as it may
            }
        }
        foreach (var h in io.Simulators.All.Where(h => !h.Listening)) h.Start();
    }

    internal Task Start(string program, CancellationToken cancel) => Start(() => Processor.LoadProgram(Slot.Number, program), cancel);

    internal async Task Start(Action work, CancellationToken cancel)
    {
        // On its own thread: a program may block in its constructor.
        var load = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { await load.WaitAsync(_options.LoadTimeout, cancel).ConfigureAwait(false); }
        catch (TimeoutException) when (!load.IsCompleted) { throw new ThrowawayException($"The program didn't start within {_options.LoadTimeout.TotalSeconds:0} seconds."); }
        catch (Exception e) when (load.IsFaulted) { throw new ThrowawayException(Processor.IsolationRefusal ?? (e is Rigs.RigException ? e.Message : $"The program doesn't load: {Readiness.Explain(e)}"), e); }
        await Task.Delay(_options.Settle, cancel).ConfigureAwait(false);
    }

    /// <summary>Runs a suite in the program, in its "sim" environment if it has one. A "live" block is left out: its rules are for a room with people in it.</summary>
    public Task<SuiteResult> RunSuiteAsync(TestSuite suite, TimeSpan timeout, bool allowFiles = false, Action<TestResult>? testFinished = null, CancellationToken cancel = default)
    {
        BringRecordings(suite);
        return Task.Run(() => TestSuiteRunner.RunAsync(suite.WithoutLive(), Slot, new TestRunOptions
        {
            Recordings = Recordings, BaseDirectory = suite.BaseDirectory, AllowFiles = allowFiles, Timeout = timeout, TestFinished = testFinished,
            TeardownPermissionsChecked = true // nothing here reaches a room
        }, cancel), CancellationToken.None);
    }

    /// <summary>Plays a recording into the program and compares the feedback. A program that stops meanwhile gives a failed report.</summary>
    public Task<ReplayReport> ReplayAsync(Recording recording, ReplayOptions? options = null, CancellationToken cancel = default) =>
        Task.Factory.StartNew(() =>
        {
            var replayer = new RecordingReplayer(Slot, recording, options);
            try { return replayer.Run(cancel); }
            catch (OperationCanceledException) when (replayer.AbortReason is { } why && !cancel.IsCancellationRequested)
            {
                return new ReplayReport
                {
                    RecordingId = recording.Id, RecordingName = recording.Name, Slot = Slot.Number, RecordedMs = recording.DurationMs, ReplayMs = replayer.ElapsedMs,
                    Differences = [new ReplayDifference { Kind = ReplayDifference.Input, Message = why }]
                };
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // The recordings its replay steps name, under the same ids.
    private void BringRecordings(TestSuite suite)
    {
        if (_source == null) return;
        var names = suite.StepsToRun(null).Select(s => s.Json.TryGetProperty("replay", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.String ? r.GetString() : null).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return;
        var to = DataLayout.Recordings(_dir, Slot.Number);
        Directory.CreateDirectory(to);
        foreach (var r in _source.List(Slot.Number).Where(r => names.Contains(r.Id) || names.Contains(r.Name)))
            if (_source.ReadFile(Slot.Number, r.Id) is { } bytes) File.WriteAllBytes(Path.Combine(to, r.Id + ".json"), bytes);
    }

    /// <summary>Stops the program and deletes everything.</summary>
    /// <exception cref="ThrowawayStuckException">The program can't be stopped.</exception>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        var stop = Task.Factory.StartNew(() => { Recordings.Dispose(); Processor.Dispose(); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var ended = stop.ContinueWith(t => { _ = t.Exception; _folder.Dispose(); }, TaskScheduler.Default); // also when it stops later
        try { await ended.WaitAsync(_options.StopTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { throw new ThrowawayStuckException("The program hangs and can't be stopped. The copy that was tried stays in memory until OpenVP is restarted."); }
    }
}
