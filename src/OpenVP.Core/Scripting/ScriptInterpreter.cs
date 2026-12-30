using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Scripting;

/// <summary>The script itself is wrong, or did something it may not: a limit, a refused step, text that isn't a number.</summary>
internal sealed class ScriptErrorException(string message) : Exception(message);
/// <summary>The script may not go on, through no fault of its own: the slot was locked, or its program changed.</summary>
internal sealed class ScriptBlockedException(string message) : Exception(message);
internal sealed class ScriptEndException(string message) : Exception(message);

/// <summary>
/// Walks one run of a script. It runs inside a phase of a <see cref="SuiteRun"/> (see <see cref="ScriptRunner"/>), which owns the live block, the time limit, touches
/// and the teardown; every value a step sends passes that phase's gate. Not on the program's own thread.
/// </summary>
internal sealed class ScriptInterpreter
{
    private const int MaxCalls = 16;
    /// <summary>Where text from the room may go in a step: what is sent or compared, never what is pressed, read or done.</summary>
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal) { "value", "text", "textContains", "on", "level" };

    private readonly Script _script;
    private readonly ScriptRun _run;
    private readonly ProgramSlot _slot;
    private readonly Func<string?>? _mayAct;
    private readonly TestRunOptions _options;
    private readonly LiveGuard? _guard;
    private readonly Dictionary<string, ScriptValue> _vars;
    private readonly Dictionary<string, string> _signals = new(StringComparer.Ordinal);
    private int _generation, _signalsOf = -1, _left, _calls;
    private bool _cleaning;
    private string _at = "";
    private CancellationToken _cancel;
    private DateTimeOffset _started;

    public ScriptInterpreter(Script script, ScriptRun run, ProgramSlot slot, IReadOnlyDictionary<string, ScriptValue> vars, Func<string?>? mayAct, SlotRecordings? recordings, Func<int, Task> restart)
    {
        _script = script; _run = run; _slot = slot; _mayAct = mayAct;
        _guard = script.Live == null ? null : new LiveGuard(slot, script.Live);
        _vars = new Dictionary<string, ScriptValue>(vars, StringComparer.Ordinal);
        _generation = slot.Generation;
        _options = new TestRunOptions
        {
            Registry = script.Registry, Recordings = recordings, AllowFiles = false,
            Restart = async n => { await restart(n); Volatile.Write(ref _generation, _slot.Generation); }
        };
    }

    /// <summary>How the steps ended, or null when they were cut off (stopped, out of time, someone touched a panel).</summary>
    public (string Status, string Message, string? Where)? Outcome { get; private set; }
    /// <summary>The first thing that went wrong in the teardown, or null.</summary>
    public string? CleanUpProblem { get; private set; }

    public async Task Body(TestStepContext c)
    {
        _cancel = c.Cancel; _started = c.TestStarted; _left = _script.MaxSteps;
        try
        {
            await Block(_script.Steps);
            Outcome = (ScriptStatus.Done, "The script finished.", null);
        }
        catch (ScriptEndException e) { Outcome = (ScriptStatus.Done, e.Message, _at); }
        catch (Exception) when (_cancel.IsCancellationRequested || SuiteInput.Current is null or { IsCut: true }) { throw new OperationCanceledException(_cancel); }
        catch (Exception e) { var (status, why) = Explain(e); Outcome = (status, why, _at); _run.Add(_at, "error", why); }
        finally { _run.Remember(_vars); }
    }

    /// <summary>Every step of the teardown, whatever the ones before it did.</summary>
    public async Task Teardown(TestStepContext c)
    {
        _cancel = c.Cancel; _started = c.TestStarted; _left = Script.TeardownSteps; _cleaning = true; _calls = 0;
        foreach (var s in _script.Teardown)
            try { await Run(s); }
            catch (ScriptEndException) { break; }
            catch (Exception e) when (!_cancel.IsCancellationRequested)
            {
                var why = Explain(e).Message;
                _run.Add(_at, "error", why);
                CleanUpProblem ??= $"{_at}: {why}";
                if (e is ScriptBlockedException) break;
            }
        _cancel.ThrowIfCancellationRequested();
        if (CleanUpProblem != null) throw new TestStepFailedException(CleanUpProblem);
    }

    private static (string Status, string Message) Explain(Exception e) => e switch
    {
        TestStepFailedException => (ScriptStatus.Failed, e.Message),
        ScriptBlockedException => (ScriptStatus.Stopped, e.Message),
        TestStepRefusedException => (ScriptStatus.Error, "Refused, nothing was sent: " + ScriptRun.Words(e.Message)),
        ScriptErrorException or TestSuiteFormatException or FormatException or ArgumentException => (ScriptStatus.Error, ScriptRun.Words(e.Message)),
        _ => (ScriptStatus.Error, $"{e.GetType().Name}: {e.Message}")
    };

    // ------------------------------------------------------------------ the language

    private async Task Block(IReadOnlyList<ScriptNode> nodes) { foreach (var n in nodes) await Run(n); }

    /// <summary>One more step. Loops count every time round, so one that does nothing ends too.</summary>
    private void Spend(string where)
    {
        _at = where;
        _cancel.ThrowIfCancellationRequested();
        if (--_left < 0) throw new ScriptErrorException(_cleaning ? $"The teardown did more than {Script.TeardownSteps} steps." : $"The script did more than {_script.MaxSteps} steps (\"maxSteps\"), so it was stopped. Is a loop never ending?");
        _run.Count();
    }

    private async Task Run(ScriptNode node)
    {
        Spend(node.Where);
        switch (node)
        {
            case StepNode n: await Step(n); break;
            case LetNode n: Set(n.Name, n.Calc != null ? ScriptValue.Of(ScriptCalc.Evaluate(n.Calc, v => Var(v).Number(v))) : n.Signal is { } s ? ScriptValue.Of(Read(Trusted(s, "signal")), true) : n.Value!.Get(Var)); break;
            case IfNode n: await Block(Test(n.If) ? n.Then : n.Else); break;
            case WhileNode n:
                while (Test(n.While)) { await Block(n.Do); Spend(n.Where); }
                break;
            case EachNode n:
                foreach (var item in n.In) { Set(n.Name, item.Get(Var)); await Block(n.Do); Spend(n.Where); }
                break;
            case CountNode n:
            {
                double from = n.From.Get(Var).Number("from"), to = n.To.Get(Var).Number("to"), by = n.By.Get(Var).Number("by");
                if (by == 0) throw new ScriptErrorException("\"by\" is 0, so the loop would never end.");
                // Counted, not added up: ten times 0.1 is 1.
                for (var i = 0; by > 0 ? from + i * by <= to : from + i * by >= to; i++) { Set(n.Name, ScriptValue.Of(from + i * by)); await Block(n.Do); Spend(n.Where); }
                break;
            }
            case WaitForNode n: await WaitFor(n); break;
            case CallNode n:
                if (++_calls > MaxCalls) throw new ScriptErrorException($"Functions call each other more than {MaxCalls} deep.");
                foreach (var (name, value) in n.With.Select(w => (w.Name, w.Value.Get(Var))).ToList()) Set(name, value);
                await Block(_script.Functions[n.Function]);
                _calls--;
                break;
            case SayNode n:
                var text = n.Text.Fill(Var).Text;
                if (n.Kind == "stop") { _run.Add(n.Where, "log", text); throw new ScriptEndException(text); }
                if (n.Kind == "fail") throw new TestStepFailedException(text);
                _run.Add(n.Where, "log", text);
                break;
        }
    }

    private async Task WaitFor(WaitForNode n)
    {
        var sw = Stopwatch.StartNew();
        long? since = null;
        while (true)
        {
            var now = sw.ElapsedMilliseconds;
            if (!Test(n.For)) since = null;
            else if (now - (since ??= now) >= n.For.Expression.ForMs) return;
            if (now >= n.TimeoutMs) break;
            await Task.Delay(40, _cancel);
        }
        if (n.Else == null) throw new TestStepFailedException($"Waited {n.TimeoutMs} ms, and this didn't come true: {n.For.Expression.Text}");
        await Block(n.Else);
    }

    // ------------------------------------------------------------------ variables and signals

    private void Set(string name, ScriptValue v) => _vars[name] = v;
    private ScriptValue Var(string name) => _vars.TryGetValue(name, out var v) ? v : throw new ScriptErrorException($"${{{name}}} has no value yet.");

    /// <summary>A name built from variables. Text from the room can't choose one.</summary>
    private string Trusted(ScriptTemplate t, string what)
    {
        var v = t.Fill(Var);
        return v.FromRoom ? throw new ScriptErrorException($"\"{what}\" would use text that came from the room. Such text can be sent, compared or logged, but can't choose a control or signal: compare it with \"if\" instead.") : v.Text;
    }

    private bool Test(ScriptCondition c) => c.Expression.Evaluate(name =>
        c.Names[name] is { Single: { } one } ? Var(one).Raw : Read(Trusted(c.Names[name], "a signal's name")));

    /// <summary>What a signal is now. A name that is exactly a signal is that signal; otherwise a control's id or label, which is its feedback.</summary>
    private object? Read(string name)
    {
        if (_slot.Runtime is not { } rt) throw new ScriptBlockedException($"Slot {_slot.Number} has no program any more.");
        if (_signalsOf != _slot.Generation) { _signals.Clear(); _signalsOf = _slot.Generation; }
        if (!_signals.TryGetValue(name, out var signal))
        {
            if (rt.GetSignals().Any(s => s.Name == name)) signal = name;
            else
                try { signal = PanelControls.Resolve(_slot, name).Feedback; }
                catch (ControlNotFoundException) when (LiveGuard.TryJoinName(name, out _, out _)) { return null; } // a join nothing has used yet
                catch (ControlNotFoundException e) { throw new ScriptErrorException(e.Message); }
            _signals[name] = signal;
        }
        return PanelControls.ValueOf(_slot, signal);
    }

    // ------------------------------------------------------------------ test steps

    private async Task Step(StepNode n)
    {
        if (Volatile.Read(ref _generation) != _slot.Generation)
            throw new ScriptBlockedException($"The program in slot {_slot.Number} was replaced, restarted or unloaded by something else{(_cleaning ? ", so the clean-up wasn't done" : ", so the script stopped")}.");
        // A clean-up puts the room back even when the slot was locked meanwhile, as a test suite's does.
        if (!_cleaning && _mayAct?.Invoke() is { } no) throw new ScriptBlockedException(no);

        var step = new TestStep(n.Filled ? Fill(n) : n.Json);
        _run.Add(n.Where, "step", step.Text);
        if (_script.Live is { } live && (live.RefuseKind(n.Kind.Name, step.Json) ?? _guard!.CheckStep(n.Kind.Name, step.Json, _options)) is { } refused) throw new TestStepRefusedException(refused);
        var input = SuiteInput.Current ?? throw new OperationCanceledException("The run is over.");
        var c = new TestStepContext(_slot, new TestStepArgs(n.Kind.Name, step.Json), _started, _options, _cancel);
        var replay = n.Kind.Name == "replay";
        var before = input.Refused;
        var ok = false;
        input.Replaying = replay;
        try
        {
            await n.Kind.Run(c);
            ok = true;
        }
        finally
        {
            if (replay && !ok) await EndReplay(input);
            input.Replaying = false;
            foreach (var note in c.Notes.Take(20)) _run.Add(n.Where, "note", note);
            if (n.Kind.Name == "restoreState") Volatile.Write(ref _generation, _slot.Generation); // it may have reloaded the program
        }
        if (before == null && input.Refused is { } why) throw new TestStepRefusedException(why); // a step that swallowed the refusal
    }

    /// <summary>A replay plays on its own thread: wait until it has stopped, then let go of what it was holding.</summary>
    private async Task EndReplay(SuiteInput input)
    {
        bool Running() => _options.Recordings?.Status(_slot.Number).Replay is { State: "running" };
        if (Running()) _options.Recordings!.CancelReplay(_slot.Number);
        for (var i = 0; i < 75 && Running(); i++) await Task.Delay(20);
        if (Running()) input.Abandon();
        input.ReleaseHeld();
    }

    private JsonElement Fill(StepNode n)
    {
        var regex = n.Json.TryGetProperty("regex", out var r) && r.ValueKind != JsonValueKind.False;
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            void Write(JsonElement v, string option)
            {
                switch (v.ValueKind)
                {
                    case JsonValueKind.String:
                        var t = ScriptTemplate.Parse(v.GetString()!);
                        if (!ValueOptions.Contains(option) || regex) (t.Single is { } one && !Var(one).FromRoom ? Var(one) : ScriptValue.Of(Trusted(t, option))).WriteTo(w);
                        else t.Fill(Var).WriteTo(w);
                        break;
                    case JsonValueKind.Array:
                        w.WriteStartArray();
                        foreach (var x in v.EnumerateArray()) Write(x, option);
                        w.WriteEndArray();
                        break;
                    default: v.WriteTo(w); break;
                }
            }
            w.WriteStartObject();
            foreach (var p in n.Json.EnumerateObject())
            {
                w.WritePropertyName(p.Name);
                if (p.Name == "comment") p.Value.WriteTo(w); else Write(p.Value, p.Name);
            }
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }
}
