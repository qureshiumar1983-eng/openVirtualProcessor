using System.Collections.Concurrent;
using OpenVP.Core.Testing;

namespace OpenVP.Core;

/// <summary>
/// Marks everything a test suite sends, so its presses aren't taken for a person's, and is the last gate before a live suite's input reaches
/// the program: the inputs of <see cref="JoinDevice"/> and the forces of <see cref="ProgramSlot"/> ask it first. It follows the suite's
/// async flow (into the task a replay runs on, too) and nothing else, so a panel's own thread never carries it. One per phase of a run (a
/// test, a teardown): cutting the test's off stops a straggler, such as a replay still winding down, while the teardown goes on with its own.
/// </summary>
internal sealed class SuiteInput(ProgramSlot slot, LiveGuard? guard)
{
    private static readonly AsyncLocal<SuiteInput?> Flow = new();
    private readonly ConcurrentDictionary<(uint Ip, JoinKey Key), bool> _heldJoins = new();
    private readonly ConcurrentDictionary<string, bool> _heldSignals = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _cut, _ended, _replaying, _abandoned;
    private volatile string? _refused;

    /// <summary>The suite phase the calling code belongs to, or null.</summary>
    public static SuiteInput? Current => Flow.Value is { _ended: false } s ? s : null;

    /// <summary>From here to the end of the calling async method, what is sent belongs to this phase.</summary>
    public void Enter() => Flow.Value = this;

    /// <summary>Nothing more goes out for this phase, except releases.</summary>
    public void Cut() => _cut = true;
    public bool IsCut => _cut;

    /// <summary>The run is over: code that inherited this phase (a program restarted by a step) is on its own again.</summary>
    public void End() { if (!_abandoned) _ended = true; }

    /// <summary>A step was left behind still running: it stays cut off for good, also once the run is over.</summary>
    public void Abandon() { _abandoned = true; _cut = true; }

    /// <summary>True while a replay step runs: what it holds down is remembered, so it can be let go if the replay is cut short.</summary>
    public bool Replaying { get => _replaying; set => _replaying = value; }

    /// <summary>Why something was refused at the gate, or null.</summary>
    public string? Refused => _refused;

    public void BeforeInput(JoinDevice device, JoinKey key, object value, InputSource source)
    {
        // An EISC input is the suite's own only when it comes out of a recording; otherwise it is a program answering.
        if (device.Slot != slot.Number || (source == InputSource.Eisc && !_replaying)) return;
        if (value is false) { _heldJoins.TryRemove((device.IpId, key), out _); return; }
        Gate(guard?.CheckInput(device.IpId, key, value));
        if (_replaying && value is true) _heldJoins[(device.IpId, key)] = true;
    }

    /// <summary>Asks the current suite phase, if any, whether a force may go out.</summary>
    public static void BeforeForce(ProgramSlot target, string signal, object? value) => Current?.Force(target, signal, value);

    private void Force(ProgramSlot target, string signal, object? value)
    {
        if (target.Number != slot.Number) return;
        if (value is false) { _heldSignals.TryRemove(signal, out _); return; }
        Gate(guard?.CheckSignal(signal, value));
        if (_replaying && value is true) _heldSignals[signal] = true;
    }

    private void Gate(string? refusal)
    {
        if (_cut) throw new OperationCanceledException("The test was stopped.");
        if (refusal == null) return;
        _refused ??= refusal;
        throw new TestStepRefusedException(refusal);
    }

    /// <summary>Lets go of everything a cut-short replay still holds down. Returns how many.</summary>
    public int ReleaseHeld()
    {
        var n = 0;
        foreach (var (ip, key) in _heldJoins.Keys)
            if (slot.FindDevice(ip) is { } d) { d.ReceiveInput(key, SigValue.False); n++; }
        foreach (var s in _heldSignals.Keys)
            if (slot.ForceSignal(s, SigValue.False)) n++;
        _heldJoins.Clear();
        _heldSignals.Clear();
        return n;
    }
}
