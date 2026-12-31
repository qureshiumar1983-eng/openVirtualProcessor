using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Testing;

/// <summary>What two programs are given to do, the same for both: a test suite or a recording, one of the two.</summary>
public sealed record CompareInputs
{
    public TestSuite? Suite { get; init; }
    public Recording? Recording { get; init; }
    /// <summary>Shorten the recording's long pauses.</summary>
    public bool Fast { get; init; }
}

/// <summary>Something one side of a comparison did, <paramref name="T"/> ms after watching began.</summary>
/// <param name="Kind">One of <see cref="RunCapture"/>'s kinds.</param>
/// <param name="Symbol">The symbol that did it, as the debugger names it, or null.</param>
public sealed record RunEvent(double T, string Kind, string Name, string Value, bool Analog = false, string? Symbol = null);

/// <summary>Something that was done to a side: a press, a forced signal, or the program starting. Both sides get the same ones, so times are measured from them.</summary>
public sealed record RunInput(double T, string Text);

/// <summary>What one side of a comparison did. Everything in it is untrusted data from the program.</summary>
public sealed record RunCapture
{
    public const string Signal = "signal", Port = "port", Panel = "panel", Page = "page";
    /// <summary>The text of the input that stands for the program (re)starting.</summary>
    public const string Started = "the program started";

    public string? Program { get; init; }
    public IReadOnlyList<RunEvent> Events { get; init; } = [];
    public IReadOnlyList<RunInput> Inputs { get; init; } = [];
    /// <summary>When watching ended.</summary>
    public double EndMs { get; init; }
    /// <summary>The names of the signals the program has: one that only one of the programs has isn't compared.</summary>
    public IReadOnlySet<string> Signals { get; init; } = new HashSet<string>();
    /// <summary>There was more than is kept; <see cref="EndMs"/> is where it was cut.</summary>
    public bool Truncated { get; init; }
    /// <summary>Whether the suite or recording passed, and what failed first.</summary>
    public bool? Passed { get; init; }
    public string? Failure { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Values that must not be shown.</summary>
    public IReadOnlySet<string> Secrets { get; init; } = new HashSet<string>();
}

/// <summary>
/// Something that can be compared: a program that is given inputs and watched. <see cref="ThrowawaySource"/> runs one in a throwaway processor; another could be a processor
/// on the network, reporting what can be seen of it from outside.
/// </summary>
public interface ICompareSource
{
    string Label { get; }
    /// <summary>Gets it ready to be given the inputs. Throws <see cref="ThrowawayException"/> when it can't be tried.</summary>
    Task<ICompareSession> OpenAsync(CancellationToken cancel);
}

public interface ICompareSession : IAsyncDisposable
{
    /// <summary>Gives it the inputs, and watches it for <paramref name="linger"/> more after the last.</summary>
    Task<RunCapture> RunAsync(CompareInputs inputs, TimeSpan limit, TimeSpan linger, CancellationToken cancel);
}

/// <summary>A program in a throwaway processor (<see cref="ThrowawayBench"/>), as one side of a comparison.</summary>
public sealed class ThrowawaySource(ThrowawayBench bench, string label, IReadOnlyList<(string Name, byte[] Data)> files, TestSuite? suite = null) : ICompareSource
{
    public string Label => label;

    public async Task<ICompareSession> OpenAsync(CancellationToken cancel)
    {
        RunRecorder? recorder = null;
        try
        {
            var p = await bench.LoadAsync(files, cancel, t => recorder = new RunRecorder(t.Slot), suite).ConfigureAwait(false);
            return new Session(p, recorder!);
        }
        catch { recorder?.Dispose(); throw; }
    }

    private sealed class Session(ThrowawayProcessor p, RunRecorder recorder) : ICompareSession
    {
        public async Task<RunCapture> RunAsync(CompareInputs inputs, TimeSpan limit, TimeSpan linger, CancellationToken cancel)
        {
            bool passed;
            string? failure;
            IReadOnlySet<string> secrets = new HashSet<string>();
            if (inputs.Suite != null)
            {
                var r = await p.RunSuiteAsync(inputs.Suite, limit, cancel: cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (r.Error != null) throw new ThrowawayException(r.Error);
                passed = r.Outcome == "PASSED";
                failure = passed ? null : SuiteWords.Failure(r).Why;
                secrets = r.Secrets;
            }
            else
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                cts.CancelAfter(limit);
                try
                {
                    var r = await p.ReplayAsync(inputs.Recording!, new ReplayOptions { Fast = inputs.Fast }, cts.Token).ConfigureAwait(false);
                    passed = r.Passed;
                    failure = passed ? null : r.Differences.FirstOrDefault(d => d.Severity == "fail")?.Message;
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new ThrowawayException($"The recording took longer than {limit.TotalSeconds:0} seconds."); }
            }
            await Task.Delay(linger, cancel).ConfigureAwait(false);
            if (p.Incomplete is { } no) throw new ThrowawayException(no);
            return recorder.Finish() with { Passed = passed, Failure = failure, Secrets = secrets };
        }

        public ValueTask DisposeAsync() { recorder.Dispose(); return p.DisposeAsync(); }
    }
}

/// <summary>A suite's result in a sentence without its secrets.</summary>
internal static class SuiteWords
{
    /// <summary>The first test that failed, and what it said.</summary>
    public static (string? Test, string Why) Failure(SuiteResult s)
    {
        string Clean(string? t) => Reports.SecretWords.Clean(t, s.Secrets, 400);
        var bad = s.Tests.FirstOrDefault(t => t.Status is TestStatus.Fail or TestStatus.Error);
        return bad == null ? (null, Clean(s.Error ?? $"Putting things back failed: {s.TeardownFailures?.FirstOrDefault()?.Failure.Message}")) : (bad.Name, Clean($"“{bad.Name}”: {bad.Failure?.Message}"));
    }
}

/// <summary>Writes down what a slot's program does from now on: signal changes, what it sends to ports and panels, and which panel page shows.</summary>
internal sealed partial class RunRecorder : IDisposable
{
    public const int MaxEvents = 100_000, MaxText = 4096;
    // A program that changes page drops one page's join and raises another's: what shows in between isn't a page change.
    private const double PageSettleMs = 30;

    private readonly ProgramSlot _slot;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly List<RunEvent> _events = new();
    private readonly List<RunInput> _inputs = new();
    private readonly List<(double T, JoinDevice Device, JoinKey Key, object Value)> _pageJoins = new();
    private readonly Dictionary<uint, (SgProject Project, HashSet<uint> Joins)> _panels = new();
    private readonly DeviceTap _tap;
    private SlotState _state;
    private double? _cut;
    private bool _disposed;

    public RunRecorder(ProgramSlot slot)
    {
        _slot = slot;
        _state = slot.State;
        var store = new SmartGraphicsStore(slot.Processor.DataDirectory);
        foreach (var i in store.List().Where(i => i.Slot == slot.Number))
            if (store.Get(i.Slot, i.IpId) is { } project) _panels[i.IpId] = (project, project.Pages.Where(p => p.Join != 0).Select(p => p.Join).ToHashSet());
        slot.StateChanged += OnState;
        slot.Traced += OnTrace;
        slot.Io.Ports.TrafficSeen += OnPort;
        slot.Io.Sockets.TrafficSeen += OnSocket;
        _tap = new DeviceTap(slot, OnInput, OnFeedback);
    }

    [GeneratedRegex(@"^IPID[0-9A-Fa-f]{2,}\.(in|out)\.")] private static partial Regex JoinName();
    [GeneratedRegex(@"^socket:\d+ ")] private static partial Regex SocketNumber();

    private void Add(string kind, string name, string value, bool analog = false, string? symbol = null)
    {
        var t = _clock.Elapsed.TotalMilliseconds;
        lock (_gate)
        {
            if (_cut != null) return;
            if (_events.Count >= MaxEvents) { _cut = t; return; }
            _events.Add(new RunEvent(t, kind, name, value.Length > MaxText ? value[..MaxText] : value, analog, symbol));
        }
    }

    private void Input(string text)
    {
        var t = _clock.Elapsed.TotalMilliseconds;
        lock (_gate) if (_cut == null) _inputs.Add(new RunInput(t, text));
    }

    private static string Text(SigKind kind, object? v) => TraceRow.Normalize(kind.ToString(), v) switch { bool b => b ? "1" : "0", var x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? "" };

    private void OnState(ProgramSlot s)
    {
        var now = s.State;
        lock (_gate) { if (now == _state) return; _state = now; }
        if (now == SlotState.Running) Input(RunCapture.Started);
    }

    private void OnTrace(TraceEvent e)
    {
        if (JoinName().IsMatch(e.Signal)) return; // a SIMPL# program's joins: seen at the devices
        var text = Text(e.Kind, e.Value);
        if (e.Source == "debugger") Input($"{e.Signal} = {text}");
        Add(RunCapture.Signal, e.Signal, text, e.Kind == SigKind.Analog, e.Symbol);
    }

    private void OnPort(string key, TrafficDir dir, string text, string origin) { if (dir == TrafficDir.Tx) Add(RunCapture.Port, key, text); }

    private void OnSocket(string name, TrafficDir dir, string text, string origin)
    {
        if (dir != TrafficDir.Tx) return;
        name = SocketNumber().Replace(name, "");
        // The address of who connected to a server is another one every time.
        if (name.IndexOf(' ') is var space and > 0 && name[..space].Contains("Server", StringComparison.OrdinalIgnoreCase)) name = name[..space];
        Add(RunCapture.Port, name, text);
    }

    private void OnInput(JoinDevice d, JoinKey key, object value, InputSource source) => Input($"IPID{d.IpId:X2}.out.{key} = {Text(key.Kind, value)}");

    private void OnFeedback(JoinDevice d, JoinKey key, object value)
    {
        Add(RunCapture.Panel, $"IPID{d.IpId:X2}.in.{key}", Text(key.Kind, value), key.Kind == SigKind.Analog);
        if (key.Kind != SigKind.Digital || key.SmartObject != 0 || !_panels.TryGetValue(d.IpId, out var p) || !p.Joins.Contains(key.Join)) return;
        var t = _clock.Elapsed.TotalMilliseconds;
        lock (_gate) if (_cut == null && _pageJoins.Count < MaxEvents) _pageJoins.Add((t, d, key, value));
    }

    public RunCapture Finish()
    {
        var names = _slot.Runtime?.GetSignals().Select(s => s.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        Dispose();
        lock (_gate)
        {
            var notes = new List<string>();
            if (names.Any(n => n.StartsWith('#')))
            {
                names.RemoveWhere(n => n.StartsWith('#')); // numbers mean other signals in another compile
                notes.Add("Signals without a name weren't compared. Load the .sig together with the .lpz to compare them all.");
            }
            _events.AddRange(Pages());
            return new RunCapture
            {
                Program = _slot.Runtime?.ProgramName, Events = _events, Inputs = _inputs, Signals = names, EndMs = _cut ?? _clock.Elapsed.TotalMilliseconds, Truncated = _cut != null, Notes = notes
            };
        }
    }

    // What each panel showed, worked out once its joins had come to rest.
    private IEnumerable<RunEvent> Pages()
    {
        foreach (var g in _pageJoins.GroupBy(x => x.Device.IpId))
        {
            var project = _panels[g.Key].Project;
            var panel = new JoinDevice(_slot.Number, g.Key, "", "");
            var shown = PanelPages.Current(project, panel).Describe();
            var list = g.OrderBy(x => x.T).ToList();
            var from = 0;
            for (var i = 0; i < list.Count; i++)
            {
                panel.SetFeedback(list[i].Key, list[i].Value);
                if (i + 1 < list.Count && list[i + 1].T - list[i].T <= PageSettleMs) continue;
                var now = PanelPages.Current(project, panel).Describe();
                if (now != shown) yield return new RunEvent(list[from].T, RunCapture.Page, $"IPID{g.Key:X2}", shown = now);
                from = i + 1;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; }
        _slot.StateChanged -= OnState;
        _slot.Traced -= OnTrace;
        _slot.Io.Ports.TrafficSeen -= OnPort;
        _slot.Io.Sockets.TrafficSeen -= OnSocket;
        _tap.Dispose();
    }
}
