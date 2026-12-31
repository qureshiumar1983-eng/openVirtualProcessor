using OpenVP.Core.Eisc;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Fuzzing;

/// <summary>What <see cref="SlotSafety"/> can't see from the slot itself, given by the host.</summary>
public sealed class SlotSafetyOptions
{
    /// <summary>Why the slot is locked, or null. Any lock counts, also the caller's own.</summary>
    public Func<int, string?>? Locked { get; init; }
    /// <summary>The integrations that could carry the slot's signals out (MQTT, OSC, Art-Net, webhooks).</summary>
    public IntegrationStore? Integrations { get; init; }
    /// <summary>More ways out the host knows about, each as a sentence (a port bridge to real hardware).</summary>
    public Func<ProgramSlot, IEnumerable<string>>? OtherWaysOut { get; init; }
    /// <summary>The fence was up before the program was loaded (the command line), so addresses without a simulator are only noted: they were never reached.</summary>
    public bool FencedFromTheStart { get; init; }
    /// <summary>Unloads a slot, runs the action while nothing is loaded, loads and starts it again. Default: <see cref="SlotStateStore.Reload"/>.</summary>
    public Func<int, Action, Task>? Reload { get; init; }
}

/// <param name="Problems">Why the slot may not be tested automatically, as sentences for people. Empty: it may.</param>
/// <param name="Notes">Worth knowing, but no obstacle.</param>
public sealed record SlotSafetyReport(IReadOnlyList<string> Problems, IReadOnlyList<string> Notes)
{
    public bool Safe => Problems.Count == 0;
}

/// <summary>An automatic test may not touch this slot; the message says why.</summary>
public sealed class SlotNotSafeException(IReadOnlyList<string> problems) : Exception(string.Join(" ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// Whether a slot has no path to a real device, so a machine may press anything in it. It must be marked for testing, unlocked and running, and everything
/// its program is connected to must be one of the slot's simulators, or an address redirected to one, and its code must be such that OpenVP can keep it in. Changes nothing.
/// Before acting, open an <see cref="IsolatedSlot"/>, which checks this and then holds it.
/// </summary>
public static class SlotSafety
{
    public static SlotSafetyReport Check(ProgramSlot slot, SlotSafetyOptions? options = null)
    {
        options ??= new();
        var no = new List<string>();
        var notes = new List<string>();
        if (!slot.Settings.McpTesting) no.Add($"Slot {slot.Number} isn't marked as a test slot. If it is safe to test on, tick \"Allow AI testing (MCP)\" in its settings.");
        if (options.Locked?.Invoke(slot.Number) is { } l) no.Add(l);
        if (slot.Runtime == null || slot.ProgramPath == null) { no.Add($"Slot {slot.Number} has no program."); return new(no, notes); }
        if (slot.State != SlotState.Running) no.Add("The program isn't running.");
        if (slot.Stepper.Enabled) no.Add("The debugger can stop this program. Turn stepping and breakpoints off first.");
        if (slot.Settings.Crash is { Mode: CrashPolicy.Limited, FallBackToKnownGood: true })
            no.Add("This slot goes back to its known-good version when it keeps crashing, which would change the program under the test. Turn that off first.");
        no.AddRange(WaysOut(slot, options, notes));
        return new(no.Distinct().ToList(), notes.Distinct().ToList());
    }

    /// <summary>Each way this slot reaches something real now, as a sentence. Reads files (comports.json): not for a slot's thread.</summary>
    public static IReadOnlyList<string> WaysOut(ProgramSlot slot, SlotSafetyOptions? options = null, List<string>? notes = null)
    {
        var res = Connections(slot, options?.FencedFromTheStart == true ? null : slot.Io.Since, notes);
        foreach (var p in slot.Io.Ports.All.Where(p => p.Open))
        {
            var server = PortTraffic.DeviceServer([slot.Directory, slot.Processor.DataDirectory], p.Key);
            if (server != null && !(NetworkRedirects.ParseEndpoint(server) is { Port: { } sp } at && slot.Io.IsOwnSimulator("tcp", at.Host, sp)))
                res.Add($"{p.Label} goes to a serial device server at {server} (comports.json). Take it out of that file, and attach a simulator to the port.");
            else if (server == null && !slot.Io.Simulators.All.Any(s => s.MatchesCom(p.Key)))
                notes?.Add($"Nothing answers on {p.Label}. Attach a simulator to test how the program handles its replies.");
        }
        foreach (var l in slot.Io.Barrier.Loose) res.Add($"{l}, which OpenVP can't keep away from real devices, so this program can't be tested automatically.");
        if (options?.FencedFromTheStart != true)
            foreach (var a in slot.Io.Barrier.Reached) res.Add($"The program connected or sent to {a} (plain .NET). Add a redirect from it to a simulator, then restart the program.");
        if (options?.Integrations is { } store)
        {
            var (all, mine) = (store.Global, store.Slot(slot.Number));
            if (all.Mqtt.Enabled && mine.Mqtt.Count > 0) res.Add("The slot's signals are sent out over MQTT. Take them off its integrations first.");
            if (all.Osc.TargetHost.Length > 0 && mine.Osc.Any(o => o.Send)) res.Add("The slot's signals are sent out over OSC. Take them off its integrations first.");
            if (all.ArtNet.Enabled && mine.ArtNet.Any(a => a.Send)) res.Add("The slot drives lights over Art-Net. Take its channels off its integrations first.");
            if (mine.Webhooks.Any(w => w.Enabled)) res.Add("The slot has outgoing webhooks. Turn them off first.");
        }
        if (options?.OtherWaysOut is { } more) res.AddRange(more(slot));
        return res;
    }

    /// <summary>The live connections that lead off this computer or into another slot. Only looks at memory, so it can be asked again before every action.</summary>
    /// <param name="since">Also count connections the program tried since then, even when they failed: whatever it looks for may come back.</param>
    internal static List<string> Connections(ProgramSlot slot, DateTimeOffset? since, List<string>? notes = null)
    {
        var res = new List<string>();
        foreach (var s in slot.Io.Sockets.All)
        {
            if (s.Closed != null && (since == null || s.Role != "client" || s.Opened < since)) continue;
            if (since == null && s.State != "connected" && s.Role == "client") continue; // the fence stops it before it is one
            var to = s.RedirectedTo ?? s.Remote;
            var host = NetworkRedirects.ParseEndpoint(to).Host;
            if (host.Length == 0 || host is "0.0.0.0" or "::") continue;
            if (s.Role == "server" && s.Protocol == "tcp" && NetworkFence.IsThisComputer(host)) continue;
            if (NetworkRedirects.ParseEndpoint(to).Port is { } port && (slot.Io.IsOwn(s.Protocol, host, port) || NetworkFence.IsNowhere(host, port))) continue;
            if (since == null && s.Role == "server" && s.Kind.Contains("UDP", StringComparison.OrdinalIgnoreCase)) continue; // it only names the address; sending to it is fenced
            res.Add(s.Role == "server" && s.Protocol == "tcp"
                ? $"{to} is connected to the program's own server ({s.Kind})."
                : $"The program {(s.Closed == null ? "talks" : "tried to talk")} to {to} ({s.Kind}). Add a redirect from {s.Remote} to a simulator, then restart the program.");
        }
        foreach (var d in slot.Devices)
        {
            foreach (var c in d.Connections)
            {
                if (c.Transport == RemoteEiscSession.Transport) res.Add($"IP ID {d.IpId:X2} is linked to another processor. Turn that link off first.");
                else if (c.Transport == "EISC") res.Add($"IP ID {d.IpId:X2} is linked to {c.Peer ?? "another slot"}, which would react. Unload that program first.");
                else if (c.Transport == "Web panel") notes?.Add($"A panel is open on IP ID {d.IpId:X2}. The test stops if someone touches it.");
                else if (c.Transport is not ("Internal" or TestPanel.Transport) && !c.Transport.StartsWith("Simulated", StringComparison.Ordinal) && !NetworkFence.IsThisComputer(c.RemoteAddress))
                    res.Add($"A device or panel is connected at IP ID {d.IpId:X2} ({c.Endpoint}).");
            }
        }
        return res;
    }
}

/// <summary>A panel that is only there for a test: the program sees its IP ID come online and go offline.</summary>
public static class TestPanel
{
    public const string Transport = "Test panel";

    /// <summary>Connects or disconnects the test panel of an IP ID (the program's). False when there's no such device.</summary>
    public static bool Set(ProgramSlot slot, uint ipId, bool online)
    {
        if (slot.FindDevice(ipId) is not { } d) return false;
        var mine = d.Connections.Where(c => c.Transport == Transport).ToList();
        if (online && mine.Count == 0) d.AttachConnection(new DeviceConnection(Transport));
        if (!online) foreach (var c in mine) d.DetachConnection(c);
        return true;
    }
}

/// <summary>
/// A test slot held for an automatic test (random testing, a soak test, a stability check). Opening it checks <see cref="SlotSafety"/>, keeps other test runs
/// out, puts the <see cref="NetworkFence"/> up, remembers the NVRAM and User files and starts the program afresh. <see cref="Reset"/> gives the same start
/// again; <see cref="Interrupted"/> says when to stop; disposing puts the files back, restarts the program and takes the fence down.
/// The files are also kept as a state snapshot named before-test-… until then, so they can be put back by hand if OpenVP itself dies halfway.
/// Use it from one thread that isn't the slot's.
/// </summary>
public sealed class IsolatedSlot : IDisposable
{
    private readonly SlotSafetyOptions _options;
    private readonly List<IDisposable> _held = new();
    private readonly string _name = $"before-test-{DateTime.Now:yyyyMMdd-HHmmss}";
    private IDisposable? _claim;
    private SlotStateSnapshot? _start;
    private int _generation;
    private volatile string? _touched;
    private bool _disposed;

    public ProgramSlot Slot { get; }
    /// <summary>The date and time the program sees at each start, so a run can be repeated exactly.</summary>
    public DateTime StartAt { get; }
    public NetworkFence Fence => Slot.Io.Redirects.Fence;

    /// <exception cref="SlotNotSafeException">The slot may not be tested automatically.</exception>
    public static IsolatedSlot Open(ProgramSlot slot, SlotSafetyOptions? options = null, DateTime? startAt = null)
    {
        options ??= new();
        var report = SlotSafety.Check(slot, options);
        if (!report.Safe) throw new SlotNotSafeException(report.Problems);
        var me = new IsolatedSlot(slot, options, startAt ?? DateTime.Now);
        try { me.Begin(); }
        catch { me.Dispose(); throw; }
        return me;
    }

    private IsolatedSlot(ProgramSlot slot, SlotSafetyOptions options, DateTime startAt)
    {
        Slot = slot;
        _options = options;
        StartAt = new DateTime(startAt.Year, startAt.Month, startAt.Day, startAt.Hour, startAt.Minute, startAt.Second, DateTimeKind.Local);
        _generation = slot.Generation;
    }

    private void Begin()
    {
        Claim();
        _held.Add(Slot.Stepper.KeepRunning("an automatic test is running") ?? throw new SlotNotSafeException(["Someone is holding this slot in the debugger."]));
        _held.Add(Fence.Raise());
        Slot.Touches.Touched += OnTouch;
        // Taken while nothing runs, so what the program keeps in memory is on disk.
        string? failed = null;
        Restart(() =>
        {
            try
            {
                _start = SlotStateStore.For(Slot.Processor).Take(Slot, _name, save: true);
                if (_start.SkippedFiles.Count > 0) failed = $"The slot's files couldn't all be kept to put back afterwards: {_start.SkippedFiles[0]}.";
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { failed = e.Message; }
        });
        if (failed != null) { _start = null; throw new SlotNotSafeException([failed]); }
    }

    /// <summary>
    /// Asked once the program has started inside the fence and before anything is pressed: throws when it looked for an address that is no simulator. Not every
    /// kind of connection is in the list of sockets (HTTPS, SSH), so <see cref="SlotSafety"/> alone doesn't see them all.
    /// </summary>
    public void RequireSimulators()
    {
        if (_options.FencedFromTheStart || Fence.Blocked is not { Count: > 0 } b) return;
        throw new SlotNotSafeException([$"The program looks for {string.Join(", ", b.Take(5))}{(b.Count > 5 ? $" and {b.Count - 5} more" : "")}, which no simulator stands in for. Add a redirect to a simulator, then restart the program."]);
    }

    private void OnTouch(PanelTouch t) => _touched ??= $"Someone touched a panel ({t}).";

    private void Claim() => _claim = Testing.SuiteRun.Claim(Slot, "An automatic test") ?? throw new SlotNotSafeException([$"A test is already running in slot {Slot.Number}."]);

    /// <summary>Why the test has to stop now, or null: the slot was locked, unmarked, touched or changed, or something real connected to it.</summary>
    public string? Interrupted()
    {
        if (_touched is { } t) return t;
        if (Slot.Generation != _generation) return "The program in this slot was changed.";
        if (!Slot.Settings.McpTesting) return "The slot isn't marked as a test slot any more.";
        if (_options.Locked?.Invoke(Slot.Number) is { } l) return l;
        if (Slot.Io.Barrier.Loose is { Count: > 0 } loose) return $"{loose[0]}, which OpenVP can't keep away from real devices.";
        return SlotSafety.Connections(Slot, null).FirstOrDefault();
    }

    /// <summary>The program starts afresh: files, simulators and clock as they were when the slot was opened, and no faults.</summary>
    /// <param name="unloaded">Runs while nothing is loaded: subscribe here to hear the new program from its first moment and nothing of the old one.</param>
    /// <exception cref="OperationCanceledException">The test may not go on (see <see cref="Interrupted"/>).</exception>
    public void Reset(Action? unloaded = null)
    {
        if (Interrupted() is { } why) throw new OperationCanceledException(why);
        ClearFaults();
        Slot.Clock.Reset();
        Slot.Clock.SetDateTime(StartAt);
        Restart(() => { PutFilesBack(); unloaded?.Invoke(); });
        RestoreSimulators();
    }

    private void RestoreSimulators() { if (_start != null) SlotStateStore.RestoreSimulators(Slot, _start, new StateRestoreReport()); }
    private void PutFilesBack() { if (_start != null) SlotStateStore.RestoreFiles(Slot, _start, includeRuntimeStore: true, new StateRestoreReport()); }

    private void Restart(Action between)
    {
        try
        {
            if (_options.Reload is { } reload) reload(Slot.Number, between).GetAwaiter().GetResult();
            else SlotStateStore.Reload(Slot.Processor, Slot.Number, between);
        }
        finally { _generation = Slot.Generation; }
    }

    private void ClearFaults()
    {
        foreach (var s in Slot.Io.Simulators.All) s.Faults.Clear();
        Slot.Processor.Bus.BringUpAll(Slot.Number);
    }

    /// <summary>Lets a test suite run in the slot, inside the same fence, and takes the slot back after.</summary>
    public T Lend<T>(Func<T> suite)
    {
        _claim?.Dispose();
        try { return suite(); }
        finally { _generation = Slot.Generation; Claim(); }
    }

    /// <summary>For a suite run inside <see cref="Lend{T}"/>: restarts the program with the files it had at the start.</summary>
    public Task RestartForSuite(int _) => Task.Run(() => { Restart(PutFilesBack); RestoreSimulators(); });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Slot.Touches.Touched -= OnTouch;
        var mine = Slot.Generation == _generation;
        try
        {
            ClearFaults();
            Slot.Clock.Reset();
            for (var i = _held.Count - 1; i >= 0; i--) _held[i].Dispose();
            if (_start != null)
            {
                // When someone loaded another program meanwhile, its files are its own.
                if (mine) { Restart(PutFilesBack); RestoreSimulators(); }
                SlotStateStore.For(Slot.Processor).Delete(Slot.Number, _name);
            }
        }
        catch (Exception e) { Slot.Log("Error", $"After the automatic test the slot couldn't be put back: {(e is AggregateException { InnerException: { } i } ? i : e).Message}"); }
        finally { _claim?.Dispose(); }
    }
}
