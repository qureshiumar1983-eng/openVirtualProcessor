using System.Diagnostics;
using System.Reflection;

namespace OpenVP.Core.Inspection;

/// <summary>A line of the program that was running. <see cref="Line"/> is 0 when no symbols say it.</summary>
/// <param name="Exact">False for code the compiler may optimize (a Release build): .NET then only knows roughly where in the method a call
/// was, and the line can be a few off, usually too early.</param>
public sealed record SourceSpot(string Method, string? File, int Line, bool Exact = true);

/// <summary>One time a chosen signal was set.</summary>
/// <param name="By">code (a line of the program), module (a SIMPL+ module), logic (a logic symbol), device (a press or a value from outside) or debugger.</param>
/// <param name="Spot">Where, when code set it.</param>
/// <param name="Callers">What called that, the nearest first.</param>
/// <param name="Symbol">The logic symbol or SIMPL+ module instance.</param>
public sealed record SetBy(DateTimeOffset Time, string Value, string By, string What, SourceSpot? Spot, IReadOnlyList<SourceSpot> Callers, string? Symbol, string? ModuleFile);

/// <summary>What is known about a chosen signal.</summary>
/// <param name="Sets">How often it was set since it was chosen (or the program was loaded).</param>
/// <param name="Skipped">Of these, how many weren't looked at because there were too many.</param>
/// <param name="Hits">The last ones, newest first.</param>
public sealed record SetByStatus(string Signal, bool On, DateTimeOffset? Until, long Sets, long Skipped, IReadOnlyList<SetBy> Hits);

/// <summary>What looking has cost the program's own threads, measured.</summary>
public sealed record SetByCost(long Looked, double AverageMicroseconds, double LongestMicroseconds, double TotalMilliseconds);

/// <summary>
/// Which line of the program set a signal. For the signals someone chose, and only while they are switched on, the call stack is taken at
/// the moment the signal is set, on the thread that sets it: that is the only place it can be seen, so it costs that thread the time it
/// takes, which is measured and limited to <see cref="MaxPerSecond"/>. The program is never stopped. Nothing is saved: after a restart of
/// OpenVP nothing is on.
/// </summary>
public sealed class SetByTracker : IDisposable
{
    public const int MaxSignals = 20, MaxHits = 10, MaxPerSecond = 50, DefaultMinutes = 10, MaxMinutes = 240, MaxCallers = 6;

    private readonly Processor _processor;
    private readonly SlotSetBy[] _slots;

    public SetByTracker(Processor processor, TimeProvider? time = null)
    {
        _processor = processor;
        _slots = processor.Slots.Select(s => new SlotSetBy(s, time ?? TimeProvider.System)).ToArray();
    }

    private SlotSetBy Of(int slot) => _slots[_processor.Slot(slot).Number - 1];
    public IReadOnlyList<SetByStatus> List(int slot) => Of(slot).List();
    public SetByCost Cost(int slot) => Of(slot).Cost;

    /// <summary>Watch a signal for a while; again for one that is on starts its time again. Throws ArgumentException.</summary>
    public SetByStatus Watch(int slot, string signal, int minutes = DefaultMinutes) => Of(slot).Watch(signal, minutes);

    /// <summary>Stop watching a signal, or all when null, and forget what was seen. Returns how many.</summary>
    public int Forget(int slot, string? signal) => Of(slot).Forget(signal);

    public void Dispose() { foreach (var s in _slots) s.Dispose(); }
}

internal sealed class SlotSetBy : IDisposable
{
    private sealed class Watched(string signal)
    {
        public readonly string Signal = signal;
        public readonly Queue<SetBy> Hits = new(); // under lock (this), as the counts
        public long Sets, Skipped;
        public DateTimeOffset? Until; // null: its time is up. Under _config.
    }

    private readonly ProgramSlot _slot;
    private readonly TimeProvider _time;
    private readonly object _config = new();
    private readonly List<Watched> _all = new();
    private volatile Dictionary<string, Watched>? _on; // what the program's threads look at; replaced as a whole
    private volatile HashSet<string> _modules = new(StringComparer.Ordinal);
    private IProgramRuntime? _runtime;
    private ITimer? _expiry;
    private bool _listening, _disposed;

    // Where a call was, by method and place in it: finding the line in the symbols is the slow part, and it is always the same few places.
    // Under _spots, with the counts. The keys mean nothing after another program is loaded, so it is emptied then.
    private readonly Dictionary<(IntPtr Method, int Offset), SourceSpot?> _spots = new();
    private long _second, _inSecond, _looked, _ticks, _longest;

    public SlotSetBy(ProgramSlot slot, TimeProvider time)
    {
        _slot = slot;
        _time = time;
        _runtime = slot.Runtime;
        slot.StateChanged += OnState;
    }

    public SetByCost Cost
    {
        get
        {
            lock (_spots)
            {
                double Us(double t) => Math.Round(t * 1_000_000 / Stopwatch.Frequency, 1);
                return new SetByCost(_looked, _looked == 0 ? 0 : Us((double)_ticks / _looked), Us(_longest), Math.Round(_ticks * 1000.0 / Stopwatch.Frequency, 2));
            }
        }
    }

    public IReadOnlyList<SetByStatus> List() { lock (_config) return _all.Select(Status).ToList(); }

    private static SetByStatus Status(Watched w) { lock (w) return new(w.Signal, w.Until != null, w.Until, w.Sets, w.Skipped, w.Hits.Reverse().ToList()); }

    public SetByStatus Watch(string signal, int minutes)
    {
        signal = (signal ?? "").Trim();
        if (signal.Length is 0 or > 200) throw new ArgumentException("Give a signal's name, such as IPID03.in.d5 or Room_On.");
        if (minutes is < 1 or > SetByTracker.MaxMinutes) throw new ArgumentException($"minutes must be 1 to {SetByTracker.MaxMinutes}.");
        // The spelling the program uses. A join nothing has set yet isn't in the list, so an unknown name is not a mistake.
        try { signal = _slot.Runtime?.GetSignals().FirstOrDefault(s => s.Name.Equals(signal, StringComparison.OrdinalIgnoreCase))?.Name ?? signal; } catch (Exception) { }
        // .NET gets its own part of this ready the first time, which takes a while: here, not on the program's thread.
        try { _ = Spots(); _ = new StackTrace(true).FrameCount; } catch (Exception) { }
        lock (_config)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(SetByTracker));
            var w = _all.FirstOrDefault(x => x.Signal.Equals(signal, StringComparison.OrdinalIgnoreCase));
            if (w == null)
            {
                if (_all.Count >= SetByTracker.MaxSignals) throw new ArgumentException($"At most {SetByTracker.MaxSignals} signals per slot. Remove one first.");
                _all.Add(w = new Watched(signal));
            }
            w.Until = _time.GetUtcNow().AddMinutes(minutes);
            Arm();
            return Status(w);
        }
    }

    public int Forget(string? signal)
    {
        lock (_config)
        {
            var n = _all.RemoveAll(w => signal == null || w.Signal.Equals(signal.Trim(), StringComparison.OrdinalIgnoreCase));
            if (n > 0) Arm();
            return n;
        }
    }

    /// <summary>Listen while something is on, and not otherwise. Call with <see cref="_config"/> held.</summary>
    private void Arm()
    {
        var now = _time.GetUtcNow();
        foreach (var w in _all) if (_disposed || w.Until <= now) w.Until = null;
        var on = _all.Where(w => w.Until != null).ToDictionary(w => w.Signal, StringComparer.OrdinalIgnoreCase);
        _expiry?.Dispose();
        _expiry = null;
        if (on.Count > 0)
        {
            try { _modules = ((_slot.Runtime as ISplusFunctionSource)?.GetSplusFunctions() ?? []).Select(f => f.Module).ToHashSet(StringComparer.Ordinal); }
            catch (Exception) { _modules = new(StringComparer.Ordinal); }
            _on = on;
            var wait = on.Values.Min(w => w.Until!.Value) - now;
            _expiry = _time.CreateTimer(_ => { lock (_config) if (!_disposed) Arm(); }, null, wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait, Timeout.InfiniteTimeSpan);
        }
        else _on = null;
        if (on.Count > 0 == _listening) return;
        _listening = !_listening;
        if (_listening) { _slot.Traced += OnTrace; _slot.ModuleOutput = OnModule; }
        else { _slot.Traced -= OnTrace; _slot.ModuleOutput = null; }
    }

    private void OnState(ProgramSlot slot)
    {
        lock (_config)
        {
            if (_disposed || ReferenceEquals(slot.Runtime, _runtime)) return;
            _runtime = slot.Runtime;
            foreach (var w in _all) lock (w) { w.Hits.Clear(); w.Sets = w.Skipped = 0; }
            lock (_spots) { _spots.Clear(); _looked = _ticks = _longest = 0; }
            Arm();
        }
    }

    // ------------------------------------------------------------------ on the program's own threads

    private void OnTrace(TraceEvent e)
    {
        if (_on is not { } on || !on.TryGetValue(e.Signal, out var w)) return;
        if (e.Symbol == null && _modules.Contains(e.Source)) return; // a module's output, which OnModule saw when the module set it
        switch (e.Source)
        {
            case "program": Look(w, e.Value, null, null, 0); break;
            case "device": Keep(w, e.Value, "device", "a press or a value from the panel or device", null, [], null, null); break;
            case "debugger": Keep(w, e.Value, "debugger", "set by hand in the debugger", null, [], null, null); break;
            case "start": Keep(w, e.Value, "logic", "the program starting", null, [], null, null); break;
            default:
                if (e.Source.StartsWith("IPID", StringComparison.Ordinal)) Keep(w, e.Value, "device", "a press or a value from " + e.Source, null, [], null, null);
                else Keep(w, e.Value, "logic", e.Symbol == null || e.Symbol == e.Source ? "the logic symbol " + e.Source : $"the logic symbol {e.Symbol} ({e.Source})", null, [], e.Symbol ?? e.Source, null);
                break;
        }
    }

    private void OnModule(ModuleOutput o)
    {
        if (_on is { } on && on.TryGetValue(o.Signal, out var w)) Look(w, o.Value, o.Module, o.File, o.Line);
    }

    private void Look(Watched w, object value, string? module, string? moduleFile, int moduleLine)
    {
        var start = Stopwatch.GetTimestamp();
        lock (_spots)
        {
            var second = _time.GetTimestamp() / _time.TimestampFrequency;
            if (second != _second) { _second = second; _inSecond = 0; }
            if (_inSecond++ >= SetByTracker.MaxPerSecond)
            {
                lock (w) { w.Sets++; w.Skipped++; }
                return;
            }
        }
        List<SourceSpot> spots;
        try { spots = Spots(); } catch (Exception) { spots = []; }
        // A compiled SIMPL+ module has no symbols, but it notes the line of its own source as it goes.
        if (module != null && moduleLine > 0 && spots.Count > 0) spots[0] = spots[0] with { Line = moduleLine, Exact = true };
        var at = spots.Count > 0 ? spots[0] : module != null && moduleLine > 0 ? new SourceSpot("", null, moduleLine) : null;
        Keep(w, value, module != null ? "module" : "code", module != null ? "the SIMPL+ module " + module : at == null ? "the program (the call stack doesn't say where)" : "the program's code",
            at, spots.Skip(1).ToList(), module, moduleFile);
        var took = Stopwatch.GetTimestamp() - start;
        lock (_spots) { _looked++; _ticks += took; _longest = Math.Max(_longest, took); }
    }

    /// <summary>The program's own methods on this thread's stack, the innermost first.</summary>
    private List<SourceSpot> Spots()
    {
        var trace = new StackTrace(false);
        StackTrace? lines = null;
        var list = new List<SourceSpot>();
        for (var i = 0; i < trace.FrameCount && list.Count <= SetByTracker.MaxCallers; i++)
        {
            if (trace.GetFrame(i) is not { } f || f.GetMethod() is not { } m || m.DeclaringType is not { } type || !ProgramTypes.IsProgram(type)) continue;
            var key = (m.MethodHandle.Value, f.GetILOffset());
            SourceSpot? spot;
            lock (_spots) if (_spots.TryGetValue(key, out spot)) { list.Add(spot!); continue; }
            lines ??= new StackTrace(true); // the same frames, with their files: only the first time for each place
            var l = lines.FrameCount == trace.FrameCount ? lines.GetFrame(i) : null;
            var file = l?.GetFileName();
            spot = new SourceSpot(Describe(m, type), string.IsNullOrEmpty(file) ? null : ExceptionReport.ShortFile(file), string.IsNullOrEmpty(file) ? 0 : l!.GetFileLineNumber(), Unoptimized(m));
            lock (_spots) { if (_spots.Count >= 1000) _spots.Clear(); _spots[key] = spot; }
            list.Add(spot);
        }
        return list;
    }

    private static bool Unoptimized(MethodBase m) => m.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoOptimization)
        || m.Module.Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled == true;

    private static string Describe(MethodBase m, Type type)
    {
        // An async method or an iterator runs in a class of its own, named after it.
        var name = m.Name == "MoveNext" && type.Name.StartsWith('<') ? ObjectReader.FieldName(type.Name) : ObjectReader.MethodName(m.Name);
        return $"{ObjectReader.TypeName(type)}.{name}";
    }

    private void Keep(Watched w, object value, string by, string what, SourceSpot? spot, IReadOnlyList<SourceSpot> callers, string? symbol, string? file)
    {
        var text = SecretText.IsName(w.Signal) ? SecretText.Hidden : value switch { bool b => b ? "1" : "0", string s => SecretText.Show(s, 100), _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "" };
        var hit = new SetBy(_time.GetLocalNow(), text, by, what, spot, callers, symbol, file);
        lock (w)
        {
            w.Sets++;
            w.Hits.Enqueue(hit);
            if (w.Hits.Count > SetByTracker.MaxHits) w.Hits.Dequeue();
        }
    }

    public void Dispose()
    {
        _slot.StateChanged -= OnState;
        lock (_config) { if (_disposed) return; _disposed = true; Arm(); }
    }
}
