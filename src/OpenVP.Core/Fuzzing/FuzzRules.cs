using System.Globalization;

namespace OpenVP.Core.Fuzzing;

/// <summary>
/// Something that must hold whatever is pressed, written as one line (the expressions are <see cref="SignalExpression"/>s):
/// <code>
/// never Room_On=0 &amp;&amp; Mic_Live=1              must not be true (add "for 2s" to allow it for a moment)
/// always Vol &lt;= 80%                         the opposite; not checked until its signals have a value
/// when Power_On then Power_fb=1 within 5s   after the first comes true, the second has to be true within that time
/// Busy=0 within 30s                         whenever it isn't true, it has to be again within that time
/// </code>
/// </summary>
public sealed class FuzzRule
{
    public const int MaxRules = 50, MaxWithinMs = 3_600_000;

    public string Text { get; }
    /// <summary>Must not be true (after <see cref="ForMs"/>).</summary>
    internal SignalExpression? Never { get; private init; }
    internal SignalExpression? Always { get; private init; }
    internal SignalExpression? When { get; private init; }
    internal SignalExpression? Must { get; private init; }
    public int ForMs => Never?.ForMs ?? 0;
    public int WithinMs { get; private init; }

    private FuzzRule(string text) => Text = text;

    public IEnumerable<string> Signals => new[] { Never, Always, When, Must }.OfType<SignalExpression>().SelectMany(e => e.Signals).Distinct();

    /// <summary>What must be true for the rule to hold at the moment it was broken, as an expression for a test suite.</summary>
    public string Holds => Never != null ? $"not ({Plain(Never)})" : (Always ?? Must)!.Text;

    private static string Plain(SignalExpression e) => e.ForMs == 0 ? e.Text : e.Text[..e.Text.LastIndexOf(" for ", StringComparison.OrdinalIgnoreCase)].Trim();

    /// <exception cref="ArgumentException">The line can't be read; the message says why.</exception>
    public static FuzzRule Parse(string? line)
    {
        var t = (line ?? "").Trim();
        if (t.Length == 0) throw new ArgumentException("A rule is empty.");
        if (t.Length > SignalExpression.MaxLength) throw new ArgumentException($"A rule is longer than {SignalExpression.MaxLength} characters.");
        if (After(t, "never") is { } n) return new(t) { Never = Expr(t, n, true) };
        if (After(t, "always") is { } a) return new(t) { Always = Expr(t, a) };
        var w = t.LastIndexOf(" within ", StringComparison.OrdinalIgnoreCase);
        if (w < 0) throw new ArgumentException($"The rule \"{t}\" isn't one of: never X · always X · when X then Y within 5s · Y within 5s.");
        if (!SignalExpression.TryDuration(t[(w + 8)..], out var ms) || ms is < 1 or > MaxWithinMs) throw new ArgumentException($"In the rule \"{t}\", within needs a time such as 2s, 500ms or 1m (at most an hour).");
        var body = t[..w];
        if (After(body, "when") is not { } when) return new(t) { Must = Expr(t, body), WithinMs = ms };
        // "then" may also be in a text value, so take the first one that leaves something readable on both sides.
        string? error = null;
        for (var i = when.IndexOf(" then ", StringComparison.OrdinalIgnoreCase); i >= 0; i = when.IndexOf(" then ", i + 1, StringComparison.OrdinalIgnoreCase))
            try { return new(t) { When = Expr(t, when[..i]), Must = Expr(t, when[(i + 6)..]), WithinMs = ms }; }
            catch (ArgumentException e) { error ??= e.Message; }
        throw new ArgumentException(error ?? $"The rule \"{t}\" says when but not then: when X then Y within 5s.");
    }

    public static IReadOnlyList<FuzzRule> ParseAll(IEnumerable<string>? lines)
    {
        var res = (lines ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(Parse).ToList();
        return res.Count <= MaxRules ? res : throw new ArgumentException($"At most {MaxRules} rules.");
    }

    private static string? After(string t, string word) => t.Length > word.Length && t.StartsWith(word, StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(t[word.Length]) ? t[word.Length..].Trim() : null;

    private static SignalExpression Expr(string rule, string text, bool mayWait = false)
    {
        if (!SignalExpression.TryParse(text, out var e, out var error)) throw new ArgumentException($"In the rule \"{rule}\": {error}");
        return e!.ForMs == 0 || mayWait ? e : throw new ArgumentException($"In the rule \"{rule}\", \"for\" only works after never.");
    }
}

/// <summary>What broke. <see cref="Key"/> is the same for the same kind of failure, so a shorter sequence can be compared with a longer one.</summary>
/// <param name="Kind">rule, exception, stopped, oscillation or backlog.</param>
/// <param name="AfterMs">How long after the action before it (on the program's clock).</param>
public sealed record FuzzViolation(string Kind, string Key, string Message, int AfterMs, string? Holds = null)
{
    /// <summary>The last button was still held down.</summary>
    public bool WhileHeld { get; init; }
}

public sealed record FuzzLimits
{
    /// <summary>A digital signal that changes this often inside <see cref="WindowMs"/> of the program's time, after one action, is oscillating.</summary>
    public int Changes { get; init; } = 20;
    public int WindowMs { get; init; } = 1000;
    /// <summary>More changes of one signal than this in one burst (one event and all it causes) is a loop in the logic.</summary>
    public int PerBurst { get; init; } = 50;
    /// <summary>How much of the program's own time it gets to work off what is waiting.</summary>
    public int BacklogSeconds { get; init; } = 10;
}

/// <summary>
/// Watches a program for the rules and for what is always wrong: exceptions nothing caught, a program that stops, signals that oscillate. It is told about
/// changes by the slot, and judges when asked (<see cref="Observe"/>), once the program has settled: what is true for an instant inside one event isn't seen.
/// All times are on the slot's own clock, so a run on a fast clock is judged as a slow one would be.
/// </summary>
public sealed class RuleChecker : IDisposable
{
    private sealed class State(FuzzRule rule) { public readonly FuzzRule Rule = rule; public double? Since; public bool WasWhen; }

    private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly ProgramSlot _slot;
    private readonly List<State> _rules;
    private readonly SignalValueCache _values = new();
    private readonly OscillationDetector _oscillation = new();
    private readonly object _feed = new();
    private OscillationAlert? _alert;
    private ProgramException? _thrown;
    private double _actionAt;
    private long _changes;
    private bool _judging;

    public RuleChecker(ProgramSlot slot, IEnumerable<FuzzRule>? rules = null, FuzzLimits? limits = null)
    {
        _slot = slot;
        _rules = (rules ?? []).Select(r => new State(r)).ToList();
        limits ??= new();
        _oscillation.Configure(new MonitorSettings { MaxChangesPerBurst = limits.PerBurst, OscillationChanges = limits.Changes, OscillationWindowMs = limits.WindowMs });
        _oscillation.Alert += a => _alert ??= a;
        slot.Exceptions.Added += OnThrown;
        slot.Traced += OnTrace;
    }

    /// <summary>Goes up with every signal change, so a caller can tell whether the program is still busy.</summary>
    public long Changes => Interlocked.Read(ref _changes);

    private void OnThrown(ProgramException e) => Interlocked.CompareExchange(ref _thrown, e, null);

    private void OnTrace(TraceEvent e)
    {
        Interlocked.Increment(ref _changes);
        _values.Set(e.Signal, e.Value);
        var now = Epoch.AddMilliseconds(_slot.Clock.NowMs());
        lock (_feed) _oscillation.OnChange(e.Signal, e.Kind, now, e.Chain);
    }

    /// <summary>The program has started and settled: from here on the rules count. Exceptions count from the beginning.</summary>
    /// <exception cref="ArgumentException">A rule names a signal the program doesn't have, so it could never tell anything.</exception>
    public void StartJudging()
    {
        var all = _slot.Runtime?.GetSignals() ?? [];
        _values.Seed(all);
        var named = _slot.Runtime is IProgramGraphSource;
        foreach (var r in _rules)
            foreach (var s in r.Rule.Signals)
                if (!_values.Has(s) && (named || !Join.IsMatch(s)))
                    throw new ArgumentException($"The rule \"{r.Rule.Text}\" names \"{s}\", which this program doesn't have.");
        _judging = true;
        ActionDone();
    }

    private static readonly System.Text.RegularExpressions.Regex Join = new(@"^IPID[0-9A-Fa-f]{1,2}\.(in|out)\.", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The next action is about to begin: changes are counted afresh, so a button pressed again and again isn't an oscillation.</summary>
    public void NextAction() { lock (_feed) _oscillation.Reset(); }

    /// <summary>The action was performed: what is found from now on is dated from here.</summary>
    public void ActionDone() => _actionAt = _slot.Clock.NowMs();

    /// <summary>The first thing found wrong, or null. Call when the program has settled, not from its own thread.</summary>
    public FuzzViolation? Observe()
    {
        var now = _slot.Clock.NowMs();
        int Since(double at) => (int)Math.Clamp(Math.Ceiling(at - _actionAt), 0, int.MaxValue);
        if (_thrown is { } e) return new("exception", "exception " + e.Type, $"The program threw {e.Type} in {e.Source}: {Cut(e.Message)}", Since(now));
        if (_slot.State != SlotState.Running) return new("stopped", "stopped", $"The program stopped: {Cut(_slot.LastError ?? _slot.State.ToString())}", Since(now));
        lock (_feed) if (_alert is { } a) return new("oscillation", "oscillation " + a.Kind, a.Message, Since(now));
        if (!_judging) return null;
        foreach (var r in _rules)
            if (Judge(r, now) is { } at) return new("rule", "rule " + r.Rule.Text, $"Broke the rule \"{r.Rule.Text}\" ({Values(r.Rule)}).", Since(at), r.Rule.Holds);
        return null;
    }

    /// <summary>When the rule was broken, or null.</summary>
    private double? Judge(State s, double now)
    {
        var r = s.Rule;
        if (r.Never is { } never)
        {
            if (!never.Evaluate(_values.Get)) { s.Since = null; return null; }
            s.Since ??= now;
            return now - s.Since >= r.ForMs ? s.Since + r.ForMs : null;
        }
        if (r.Always is { } always) return always.Signals.All(_values.Has) && !always.Evaluate(_values.Get) ? now : null;
        var when = r.When?.Evaluate(_values.Get) ?? true;
        var started = when && (r.When == null || !s.WasWhen);
        s.WasWhen = when;
        // First whether what was due came too late, then whether it is there now: between two looks nothing changed.
        if (s.Since is { } due && now > due + r.WithinMs) return due + r.WithinMs;
        if (r.Must!.Evaluate(_values.Get)) s.Since = null;
        else if (started) s.Since ??= now;
        return null;
    }

    private string Values(FuzzRule r) => string.Join(", ", r.Signals.Take(6).Select(s => $"{s} = {_values.Get(s) switch
    {
        null => "nothing", bool b => b ? "1" : "0", string t => $"\"{Cut(t)}\"", var v => Convert.ToString(v, CultureInfo.InvariantCulture)
    }}"));

    internal static string Cut(string s) => SimText.Escape(s.Length > 300 ? s[..300] + "…" : s);

    public void Dispose()
    {
        _slot.Exceptions.Added -= OnThrown;
        _slot.Traced -= OnTrace;
    }
}
