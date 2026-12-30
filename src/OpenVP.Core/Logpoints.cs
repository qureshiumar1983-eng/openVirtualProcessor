using System.Collections.Concurrent;
using OpenVP.Core.Integrations;

namespace OpenVP.Core;

/// <summary>
/// Logpoints: log lines attached to a running program without changing it. Each slot's are saved in <c>logpoints.json</c> in its folder and
/// switch themselves off when their time is up. A slot with none switched on pays nothing: nothing is subscribed. Lines go to the slot's
/// log, never to a file from here, so the program's threads don't wait for the disk.
/// </summary>
public sealed class Logpoints : IDisposable
{
    public const int MaxPerSlot = 50;
    /// <summary>All logpoints of a slot together write at most this many lines a minute.</summary>
    public const int MaxLinesPerMinute = 600;

    private readonly Processor _processor;
    private readonly SlotLogpoints[] _slots;

    /// <summary>Make it before programs are loaded, so logpoints that are still on see the program start.</summary>
    public Logpoints(Processor processor, TimeProvider? time = null)
    {
        _processor = processor;
        _slots = processor.Slots.Select(s => new SlotLogpoints(s, time ?? TimeProvider.System)).ToArray();
    }

    private SlotLogpoints Of(int slot) => _slots[_processor.Slot(slot).Number - 1];

    public IReadOnlyList<LogpointStatus> List(int slot) => Of(slot).List();

    /// <summary>Add one. Throws ArgumentException for a bad one, InvalidOperationException when it can't be saved.</summary>
    public LogpointStatus Add(int slot, LogpointDef def) => Of(slot).Put(null, _ => def with { Enabled = true }, restart: true)!;

    /// <summary>Change one; null if there is no such logpoint. <paramref name="restart"/> starts its time again.</summary>
    public LogpointStatus? Change(int slot, string id, Func<LogpointDef, LogpointDef> change, bool restart = false) => Of(slot).Put(id, change, restart);

    /// <summary>Remove one, or all when <paramref name="id"/> is null. Returns the ones that are gone.</summary>
    public IReadOnlyList<LogpointDef> Remove(int slot, string? id) => Of(slot).Remove(id);

    /// <summary>Signals, symbols or SIMPL+ functions of the slot's program whose name contains <paramref name="search"/>.</summary>
    public IReadOnlyList<LogpointTarget> Find(int slot, string on, string? search, int max = 50) => Of(slot).Find(on, (search ?? "").Trim(), Math.Clamp(max, 1, 500));

    public void Dispose() { foreach (var s in _slots) s.Dispose(); }
}

/// <summary>One slot's logpoints.</summary>
internal sealed class SlotLogpoints : IDisposable
{
    /// <summary>A limit of lines per minute, counted in whole minutes from the first line.</summary>
    private sealed class Window
    {
        private long _start;
        private int _used;
        private bool _open;
        public bool Take(long now, long minute, int max, out bool last)
        {
            if (!_open || now - _start >= minute) { _open = true; _start = now; _used = 0; }
            last = _used + 1 == max;
            if (_used >= max) return false;
            _used++;
            return true;
        }
    }

    private sealed class Point(LogpointDef def, Point? was)
    {
        public readonly LogpointDef Def = def;
        public readonly LogpointText Text = LogpointText.Parse(def);
        public readonly SignalExpression? Expr = def.On == LogpointKinds.Expression ? SignalExpression.Parse(def.Target) : null;
        public string? Problem;

        // Under the lock of Count, which a changed logpoint shares with the one it replaces.
        public readonly Counter Count = was != null && was.Def.On == def.On && was.Def.Target == def.Target ? was.Count : new Counter();
        // Under lock (this): whether the expression is true, and whether it was reported.
        public bool Truth, Fired, Ready;
        public ITimer? Wait;

        public IEnumerable<string> Reads => Expr == null ? Text.Signals : Text.Signals.Concat(Expr.Signals);
        public void Reset() { lock (this) { Wait?.Dispose(); Wait = null; Truth = Fired = Ready = false; } }
    }

    private sealed class Counter
    {
        public readonly Window Limit = new();
        public long Hits, Written, Unsaid;
        public DateTimeOffset? LastHit;
        public string? LastLine;
    }

    /// <summary>What the program's threads look at; replaced as a whole.</summary>
    private sealed class Armed
    {
        public readonly Dictionary<string, List<Point>> BySignal = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<Point>> ByExpression = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<Point>> BySymbol = new(StringComparer.Ordinal);
        /// <summary>A symbol's outputs: a change after a delay, or from a SIMPL+ module, doesn't say which symbol made it. When another symbol drives the
        /// same signal (<c>Shared</c>), the source of the change has to be this one's.</summary>
        public readonly Dictionary<string, List<(Point Point, GraphSymbol Symbol, bool Shared)>> ByOutput = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<(Point Point, string? Module, string Name)> Functions = new();
    }

    private sealed class Saved { public List<LogpointDef>? Logpoints { get; set; } }

    private readonly ProgramSlot _slot;
    private readonly TimeProvider _time;
    private readonly object _config = new();
    private readonly object _overall = new();
    private readonly Window _slotLimit = new();
    private readonly ConcurrentDictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);
    private List<Point> _points = new();
    private volatile HashSet<string> _reads = new(StringComparer.OrdinalIgnoreCase);
    private volatile Armed? _armed;
    private volatile IProgramRuntime? _runtime;
    private volatile bool _running;
    private IReadOnlyList<GraphSymbol>? _symbols;
    private ITimer? _expiry;
    private bool _tracing, _disposed;

    public SlotLogpoints(ProgramSlot slot, TimeProvider time)
    {
        _slot = slot;
        _time = time;
        var now = time.GetUtcNow();
        foreach (var d in IntegrationFiles.Load<Saved>(FilePath).Logpoints ?? new())
        {
            if (_points.Count == Logpoints.MaxPerSlot) break;
            try
            {
                if (d == null) continue;
                var v = d.Validated();
                if (string.IsNullOrEmpty(v.Id) || _points.Any(p => p.Def.Id == v.Id)) v = v with { Id = NewId() };
                var latest = now.AddMinutes(v.Minutes);
                v = v with { Enabled = v.Enabled && v.Until > now, Until = v.Until > latest ? latest : v.Until };
                if (!v.Enabled) v = v with { Until = null };
                _points.Add(new Point(v, null));
            }
            catch (ArgumentException) { /* a hand-edited one that makes no sense */ }
        }
        _slot.StateChanged += OnState;
        lock (_config) { (_runtime, _running) = (_slot.Runtime, _slot.State == SlotState.Running); Arm(); }
    }

    private string FilePath => Path.Combine(_slot.Directory, "logpoints.json");
    private static string NewId() => Guid.NewGuid().ToString("N")[..8];

    // ------------------------------------------------------------------ changing

    public IReadOnlyList<LogpointStatus> List() { lock (_config) return _points.Select(Status).ToList(); }

    private static LogpointStatus Status(Point p)
    {
        lock (p.Count) return new(p.Def, p.Problem, p.Count.Hits, p.Count.Written, p.Count.Hits - p.Count.Written, p.Count.LastHit, p.Count.LastLine);
    }

    public LogpointStatus? Put(string? id, Func<LogpointDef, LogpointDef> change, bool restart)
    {
        lock (_config)
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(Logpoints));
            var at = id == null ? -1 : _points.FindIndex(p => p.Def.Id == id);
            if (id != null && at < 0) return null;
            if (id == null && _points.Count >= Logpoints.MaxPerSlot) throw new ArgumentException($"At most {Logpoints.MaxPerSlot} logpoints per slot. Remove one first.");
            var was = at < 0 ? null : _points[at];
            var d = change(was?.Def ?? new LogpointDef()).Validated() with { Id = was?.Def.Id ?? NewId() };
            var on = d.Enabled && (restart || was?.Def.Enabled != true || was.Def.Minutes != d.Minutes);
            d = d with { Until = !d.Enabled ? null : on ? _time.GetUtcNow().AddMinutes(d.Minutes) : was!.Def.Until };
            var next = _points.ToList();
            var point = new Point(d, was);
            if (at < 0) next.Add(point); else next[at] = point;
            Save(next);
            was?.Reset();
            _points = next;
            Arm();
            return Status(point);
        }
    }

    public IReadOnlyList<LogpointDef> Remove(string? id)
    {
        lock (_config)
        {
            var gone = _points.Where(p => id == null || p.Def.Id == id).ToList();
            if (gone.Count == 0) return [];
            var next = _points.Except(gone).ToList();
            Save(next);
            foreach (var p in gone) p.Reset();
            _points = next;
            Arm();
            return gone.Select(p => p.Def).ToList();
        }
    }

    private void Save(List<Point> points)
    {
        try { IntegrationFiles.Save(FilePath, new Saved { Logpoints = points.Select(p => p.Def).ToList() }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"Couldn't save the logpoints: {e.Message}", e); }
    }

    private void Expire()
    {
        lock (_config)
        {
            if (_disposed) return;
            var now = _time.GetUtcNow();
            var over = _points.Where(p => p.Def.Enabled && p.Def.Until <= now).ToList();
            foreach (var p in over)
            {
                p.Reset();
                var s = Status(p);
                _slot.Log("Info", $"Logpoint {p.Def.Title} switched itself off: its time is up ({s.Hits} hit{(s.Hits == 1 ? "" : "s")}, {s.Written} line{(s.Written == 1 ? "" : "s")}).");
            }
            if (over.Count > 0)
            {
                _points = _points.Select(p => over.Contains(p) ? new Point(p.Def with { Enabled = false, Until = null }, p) : p).ToList();
                try { Save(_points); } catch (InvalidOperationException e) { _slot.Log("Warning", e.Message); } // its end is in the file, so it stays off after a restart too
            }
            Arm();
        }
    }

    // ------------------------------------------------------------------ on and off

    private void OnState(ProgramSlot slot)
    {
        // Settings changes and faults come here too, some of them on the slot's own thread: only a new program or a start matters.
        var running = slot.State == SlotState.Running;
        if (ReferenceEquals(slot.Runtime, _runtime) && (!running || _running)) { _running = running; return; }
        lock (_config)
        {
            var fresh = !ReferenceEquals(slot.Runtime, _runtime);
            (_runtime, _running) = (slot.Runtime, running);
            if (fresh)
            {
                _armed = null;
                _values.Clear();
                _symbols = null;
                foreach (var p in _points) p.Reset();
            }
            if (!_disposed) Arm(started: true);
        }
    }

    /// <summary>Listen for exactly what the logpoints that are on need. Call with <see cref="_config"/> held.</summary>
    /// <param name="started">The program was loaded or started just now, so what it has may have changed and nothing of it is half done.</param>
    private void Arm(bool started = false)
    {
        var on = _disposed || _runtime == null ? [] : _points.Where(p => p.Def.Enabled).ToList();
        foreach (var p in _points) if (!on.Contains(p)) p.Problem = null;
        ScheduleExpiry();
        if (on.Count == 0)
        {
            _armed = null;
            _slot.FunctionRan = null;
            Trace(false);
            _reads = new(StringComparer.OrdinalIgnoreCase);
            _values.Clear();
            return;
        }

        var reads = on.SelectMany(p => p.Reads).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newReads = reads.Any(r => !_reads.Contains(r));
        _reads = reads;
        var wasTracing = _tracing;
        Trace(reads.Count > 0 || on.Any(p => p.Def.On != LogpointKinds.Function));
        // Values: from now on changes are heard, so read what everything is now and let whatever was heard meanwhile win. A burst of logic that
        // began before anyone listened isn't heard, so let it finish first (not for long: the step debugger may be holding it).
        if (_tracing && _running && !started && (!wasTracing || newReads)) LetLogicFinish();
        IReadOnlyList<SignalInfo> signals;
        try { signals = _runtime!.GetSignals(); } catch (Exception) { signals = []; }
        foreach (var s in signals) if (reads.Contains(s.Name)) _values.TryAdd(s.Name, s.Value);
        foreach (var old in _values.Keys) if (!reads.Contains(old)) _values.TryRemove(old, out _);

        var names = signals.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var a = new Armed();
        IReadOnlyList<SplusFunction>? functions = null;
        foreach (var p in on)
        {
            var target = p.Def.Target;
            var missing = p.Reads.Concat(p.Def.On == LogpointKinds.Signal ? [target] : []).Where(r => !names.Contains(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            p.Problem = missing.Count == 0 ? null : $"Not in this program{(_running ? "" : " yet")}: {string.Join(", ", missing.Take(10))}";
            switch (p.Def.On)
            {
                case LogpointKinds.Signal: AddTo(a.BySignal, target, p); break;
                case LogpointKinds.Expression:
                    lock (p) if (!p.Ready) { p.Ready = true; p.Truth = p.Fired = p.Expr!.Evaluate(Value); } // already true: it fires when it becomes true again
                    foreach (var s in p.Expr!.Signals) AddTo(a.ByExpression, s, p);
                    break;
                case LogpointKinds.Symbol:
                    if (Symbols().FirstOrDefault(s => s.Id == target) is { } sym)
                    {
                        AddTo(a.BySymbol, target, p);
                        foreach (var o in sym.Outputs.Where(o => o is not ("" or "0" or "1")).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (!a.ByOutput.TryGetValue(o, out var l)) a.ByOutput[o] = l = new();
                            l.Add((p, sym, Symbols().Any(s => s != sym && s.Outputs.Contains(o, StringComparer.OrdinalIgnoreCase))));
                        }
                    }
                    else p.Problem = _runtime is IProgramGraphSource ? $"This program has no logic symbol {target}." : $"{_runtime!.Kind} programs have no logic symbols.";
                    break;
                default:
                    var space = target.LastIndexOf(' ');
                    var (module, name) = space < 0 ? (null, target) : (target[..space].Trim(), target[(space + 1)..]);
                    a.Functions.Add((p, module, name));
                    functions ??= Functions();
                    if (!functions.Any(f => Same(f.Name, name) && (module == null || Same(f.Module, module))))
                        p.Problem = functions.Count == 0 ? "This program has no compiled SIMPL+ modules running." : $"No SIMPL+ event handler {target} was found in this program.";
                    break;
            }
        }
        _armed = a;
        _slot.FunctionRan = a.Functions.Count > 0 ? OnFunction : null;
    }

    private static void AddTo(Dictionary<string, List<Point>> d, string key, Point p)
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = new();
        if (!l.Contains(p)) l.Add(p);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private void Trace(bool on)
    {
        if (on == _tracing) return;
        _tracing = on;
        if (on) _slot.Traced += OnTrace;
        else { _slot.Traced -= OnTrace; _values.Clear(); }
    }

    private void LetLogicFinish()
    {
        using var done = new ManualResetEventSlim();
        _slot.Dispatcher.Post(() => { try { done.Set(); } catch (ObjectDisposedException) { } });
        done.Wait(1000);
    }

    private void ScheduleExpiry()
    {
        _expiry?.Dispose();
        _expiry = null;
        if (_disposed || _points.Where(p => p.Def.Enabled).Min(p => p.Def.Until) is not { } first) return;
        var wait = first - _time.GetUtcNow();
        _expiry = _time.CreateTimer(_ => Expire(), null, wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait, Timeout.InfiniteTimeSpan);
    }

    // ------------------------------------------------------------------ what the program does (on its own threads)

    private object? Value(string name) => _values.TryGetValue(name, out var v) ? v : null;

    private void OnTrace(TraceEvent e)
    {
        if (_reads.Contains(e.Signal)) _values[e.Signal] = e.Value;
        if (_armed is not { } a) return;
        var cause = new LogpointCause(e.Signal, e.Value);
        if (a.BySignal.TryGetValue(e.Signal, out var points)) foreach (var p in points) Fire(p, cause);
        if (a.ByExpression.TryGetValue(e.Signal, out points)) foreach (var p in points) Evaluate(p, cause);
        if (e.Symbol != null) { if (a.BySymbol.TryGetValue(e.Symbol, out points)) foreach (var p in points) Fire(p, cause); }
        else if (e.Source is not ("debugger" or "start") && a.ByOutput.TryGetValue(e.Signal, out var outputs))
            foreach (var (p, sym, shared) in outputs)
                if (shared ? e.Source == sym.Path || e.Source == sym.Name : sym.Device || !e.Source.StartsWith("IPID", StringComparison.Ordinal)) Fire(p, cause);
    }

    private void OnFunction(string module, string function)
    {
        if (_armed is not { } a) return;
        foreach (var (p, m, name) in a.Functions)
            if (Same(name, function) && (m == null || Same(m, module))) Fire(p, new LogpointCause(null, null, module, function));
    }

    private void Evaluate(Point p, LogpointCause cause)
    {
        var fire = false;
        lock (p)
        {
            if (!p.Expr!.Evaluate(Value)) { p.Truth = p.Fired = false; p.Wait?.Dispose(); p.Wait = null; return; }
            if (p.Truth) return;
            p.Truth = true;
            if (p.Expr.ForMs == 0) fire = p.Fired = true;
            else
            {
                ITimer? mine = null;
                mine = p.Wait = _time.CreateTimer(_ =>
                {
                    lock (p)
                    {
                        if (!ReferenceEquals(p.Wait, mine) || !p.Truth || p.Fired) return;
                        p.Fired = true; p.Wait = null; mine?.Dispose();
                    }
                    Fire(p, cause);
                }, null, TimeSpan.FromMilliseconds(p.Expr.ForMs), Timeout.InfiniteTimeSpan);
            }
        }
        if (fire) Fire(p, cause);
    }

    private void Fire(Point p, in LogpointCause cause)
    {
        if (p.Def.Until <= _time.GetUtcNow()) return; // the timer switches it off in a moment
        var now = _time.GetTimestamp();
        var minute = 60 * _time.TimestampFrequency;
        bool last, slotLast;
        long unsaid;
        lock (p.Count)
        {
            p.Count.Hits++;
            p.Count.LastHit = _time.GetLocalNow();
            bool ok;
            slotLast = false;
            if (ok = p.Count.Limit.Take(now, minute, p.Def.MaxPerMinute, out last))
                lock (_overall) ok = _slotLimit.Take(now, minute, Logpoints.MaxLinesPerMinute, out slotLast);
            if (!ok) { p.Count.Unsaid++; return; }
            p.Count.Written++;
            unsaid = p.Count.Unsaid;
            p.Count.Unsaid = 0;
        }
        var line = $"Logpoint {(p.Def.Name is { } n ? n + ": " : "")}{p.Text.Fill(cause, Value)}";
        lock (p.Count) p.Count.LastLine = line;
        if (unsaid > 0) line += $"  ({unsaid} more since the last line, not written)";
        if (last) line += $"  (limit of {p.Def.MaxPerMinute} a minute reached: the next ones are only counted)";
        else if (slotLast) line += $"  (all logpoints together reached {Logpoints.MaxLinesPerMinute} lines a minute: the next ones are only counted)";
        _slot.Log(p.Def.Level, line);
    }

    // ------------------------------------------------------------------ what there is

    private IReadOnlyList<GraphSymbol> Symbols()
    {
        if (_symbols != null) return _symbols;
        try { return _symbols = (_runtime as IProgramGraphSource)?.GetGraph().Symbols ?? []; }
        catch (Exception) { return []; }
    }

    private IReadOnlyList<SplusFunction> Functions()
    {
        try { return (_runtime as ISplusFunctionSource)?.GetSplusFunctions() ?? []; }
        catch (Exception) { return []; }
    }

    public IReadOnlyList<LogpointTarget> Find(string on, string search, int max)
    {
        bool Has(string s) => s.Contains(search, StringComparison.OrdinalIgnoreCase);
        switch (on)
        {
            case LogpointKinds.Signal:
                return (_slot.Runtime?.GetSignals() ?? []).Where(s => Has(s.Name)).Take(max).Select(s => new LogpointTarget(s.Name, s.Kind.ToString().ToLowerInvariant())).ToList();
            case LogpointKinds.Symbol:
                IReadOnlyList<GraphSymbol> all;
                lock (_config) all = _runtime == null ? [] : Symbols();
                return all.Where(s => Has(s.Id) || Has(s.Name) || s.Outputs.Any(Has)).Take(max).Select(s =>
                {
                    var outs = s.Outputs.Where(o => o is not ("" or "0" or "1")).ToList();
                    return new LogpointTarget(s.Id, $"{s.Name}{(outs.Count == 0 ? "" : " → " + string.Join(", ", outs.Take(3)) + (outs.Count > 3 ? "…" : ""))}");
                }).ToList();
            case LogpointKinds.Function:
                return Functions().Where(f => Has(f.Name) || Has(f.File) || Has(f.Module)).Take(max).Select(f => new LogpointTarget($"{f.Module} {f.Name}", f.File)).ToList();
            default: throw new ArgumentException("Search for a signal, a symbol or a function.");
        }
    }

    public void Dispose()
    {
        _slot.StateChanged -= OnState;
        lock (_config)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var p in _points) p.Reset();
            Arm();
        }
    }
}
