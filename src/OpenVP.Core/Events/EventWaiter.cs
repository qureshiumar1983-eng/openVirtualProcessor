using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using OpenVP.Core.Logs;

namespace OpenVP.Core.Events;

/// <summary>One thing to wait for.</summary>
public sealed record EventCondition
{
    [Description("What to wait for: signal, log, exception, tx (the program sent text on a port), rx (it received text), alert, device (a panel or device at an IP ID connects or disconnects) or page (a panel page or subpage shows).")]
    public string On { get; init; } = "";
    [Description("signal: an expression, e.g. Proj_On=1, Vol > 50% && !Mute, or Room_On=1 for 2s (exact signal names, from find_signals). log, exception, alert: text it must contain, in any case. tx, rx: the text, where \\r \\n \\xNN work. page: the page's name or number. Leave out for any (not for signal).")]
    public string? Match { get; init; }
    [Description("match is a regular expression (log, exception, alert, tx, rx).")]
    public bool Regex { get; init; }
    [Description("Where: for tx and rx the COM port or socket (COM-01, socket:3 or its address 10.0.0.5:23), for device its IP ID, for page the panel's IP ID. Leave out for any; page needs it when the slot has several panels.")]
    public string? Target { get; init; }
    [Description("device: online or offline. Leave out for either.")]
    public string? State { get; init; }
    [Description("log: this level or worse (Info, Notice, Warning, Error). alert: this severity or worse (info, warning, critical).")]
    public string? Level { get; init; }
    [Description("signal, device, page: when it is already so, wait until it becomes so again. Default false: already so counts at once.")]
    public bool OnlyNew { get; init; }
}

/// <summary>A condition that was met.</summary>
public sealed record EventHit
{
    /// <summary>Which condition: its place in the list, from 0.</summary>
    public required int Condition { get; init; }
    public required string On { get; init; }
    public required DateTimeOffset Time { get; init; }
    /// <summary>It was already so when the wait (or the cursor) began; <see cref="Time"/> is then that moment, not when it came about.</summary>
    public bool Already { get; init; }
    /// <summary>The signal that changed, the port, the exception's type, the alert's kind, the IP ID or the page.</summary>
    public string? Name { get; init; }
    public string? Text { get; init; }
    public string? Detail { get; init; }
    public string? Source { get; init; }
    public string? Level { get; init; }
    /// <summary>tx, rx: the part that matched.</summary>
    public string? Matched { get; init; }
    /// <summary>signal: the values of the signals in the expression at that moment.</summary>
    public IReadOnlyDictionary<string, object?>? Values { get; init; }
}

/// <summary>An event that happened during the wait, for context.</summary>
public sealed record EventSeen(DateTimeOffset Time, string What, string Name, string Text);

public sealed record EventWaitResult
{
    /// <summary>A condition was met; false when the time ran out.</summary>
    public required bool Happened { get; init; }
    /// <summary>The first thing that happened.</summary>
    public EventHit? First { get; init; }
    /// <summary>Other conditions the same event met.</summary>
    public IReadOnlyList<EventHit> Also { get; init; } = [];
    public long WaitedMs { get; init; }
    /// <summary>Pass it as since to go on right after this.</summary>
    public required string Cursor { get; init; }
    /// <summary>Why something since the cursor may have been missed; null when nothing was.</summary>
    public string? Gap { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>The last things that happened up to then, oldest first.</summary>
    public IReadOnlyList<EventSeen> Before { get; init; } = [];
    public required string Program { get; init; }
}

/// <summary>
/// Waits for the first of several conditions. It reads the slot's <see cref="SlotEventFeed"/> and <see cref="SignalJournal"/> in the order things
/// happened, from a cursor on, so a pulse shorter than a look and anything between two calls still counts. Nothing here runs on the slot's thread.
/// </summary>
public static class EventWaiter
{
    public const int MaxConditions = 10, MaxTimeoutMs = 120_000, MaxWaitsPerSlot = 8, MaxBefore = 10;
    private const int PollMs = 25;
    /// <summary>Pieces of text this close together are read as one message, also across a cursor.</summary>
    private static readonly TimeSpan SameMessage = TimeSpan.FromMilliseconds(200);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SlotEventFeed, SemaphoreSlim> Waits = new();

    /// <summary>
    /// Waits until a condition is met or the time runs out. With no conditions it only gives a cursor. Throws <see cref="ArgumentException"/> for a
    /// condition or cursor that can't be used, <see cref="InvalidOperationException"/> when too many callers wait on the slot already.
    /// </summary>
    public static async Task<EventWaitResult> WaitAsync(SlotEventFeed feed, IReadOnlyList<EventCondition>? conditions, string? since = null, int timeoutMs = 20_000, CancellationToken cancel = default)
    {
        conditions ??= [];
        if (conditions.Count > MaxConditions) throw new ArgumentException($"At most {MaxConditions} conditions.");
        var from = string.IsNullOrWhiteSpace(since) ? (EventCursor?)null : EventCursor.Parse(since);
        var room = Waits.GetValue(feed, _ => new SemaphoreSlim(MaxWaitsPerSlot));
        if (!room.Wait(0, CancellationToken.None)) throw new InvalidOperationException($"{MaxWaitsPerSlot} calls are waiting on slot {feed.Slot.Number} already. Put several conditions in one call.");
        try { return await RunAsync(feed, conditions, from, Math.Clamp(timeoutMs, 0, MaxTimeoutMs), cancel); }
        catch (RegexMatchTimeoutException) { throw new ArgumentException("The regular expression took too long to match. Make it simpler."); }
        finally { room.Release(); }
    }

    private static async Task<EventWaitResult> RunAsync(SlotEventFeed feed, IReadOnlyList<EventCondition> conditions, EventCursor? from, int timeout, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        feed.Touch();
        var at = feed.Now();
        string? gap = null;
        var resumed = false;
        if (from is { } f)
        {
            if (f.Epoch != at.Epoch) gap = "OpenVP wasn't recording this slot's events all the time since that cursor (it stops after 15 minutes without a call, and when OpenVP restarts), or the cursor is another slot's. This wait started now.";
            else if (f.Seq > at.Seq || f.Mark > at.Mark) throw new ArgumentException("That cursor is changed or from another slot. Pass the cursor of an earlier answer exactly as it was.");
            else { at = f; resumed = true; }
        }
        var notes = new List<string>();
        var matchers = conditions.Select((c, i) => Matcher.Make(i, c ?? throw new ArgumentException("A condition is empty."), feed, at, resumed, notes)).ToList();
        var signals = matchers.Any(m => m is SignalMatcher);
        var kinds = matchers.SelectMany(m => m.Kinds).Distinct().ToList();
        long startSeq = at.Seq, seq = at.Seq, mark = at.Mark;
        if (resumed && signals && mark < feed.Journal.StartedAtSeq) gap ??= "Signal changes weren't recorded all the time since that cursor.";

        EventWaitResult Result(List<EventHit>? hits, EventCursor cursor) => new()
        {
            Happened = hits != null, First = hits?[0], Also = hits?.Skip(1).ToList() ?? [], WaitedMs = clock.ElapsedMilliseconds, Cursor = cursor.ToString(), Gap = gap, Notes = notes,
            Before = feed.ReadAfter(startSeq).Where(e => e.Seq <= cursor.Seq && e.Kind != SlotEventKind.Page).TakeLast(MaxBefore)
                .Select(e => new EventSeen(e.Time, e.Kind.ToString().ToLowerInvariant(), e.Name, Short(e.Kind == SlotEventKind.Device ? (e.On ? "online" : "offline") : e.Text))).ToList(),
            Program = feed.Slot.State.ToString()
        };
        List<EventHit>? Hits(Func<Matcher, EventHit?> look)
        {
            List<EventHit>? l = null;
            foreach (var m in matchers) if (look(m) is { } h) (l ??= []).Add(h);
            return l;
        }

        if (Hits(m => m.Start()) is { } already) return Result(already, at);
        while (true)
        {
            var last = clock.ElapsedMilliseconds >= timeout;
            feed.Touch();
            // The order of these three matters: what is recorded after `until` was read has a mark of at least `until`, so everything taken below is
            // complete and in order, and the rest is for the next look.
            var now = DateTimeOffset.Now;
            var until = feed.Journal.Mark;
            var events = feed.ReadAfter(seq);
            var changes = signals && until > mark ? feed.Journal.Read(mark) : [];
            if (changes.Count > 0 && changes[0].Seq > mark) gap ??= $"More than {SignalJournal.Capacity} signal changes happened at once, so some weren't looked at.";
            if (kinds.Any(k => feed.Lost(k, seq))) gap ??= "So much happened that the oldest events were dropped before they were looked at.";
            var next = 0;

            List<EventHit>? Change(long before)
            {
                for (; next < changes.Count && changes[next].Seq < before; next++)
                {
                    var c = changes[next];
                    if (Hits(m => m.Tick(c.Event.Time)) is { } due) return due;
                    mark = c.Seq + 1;
                    if (Hits(m => m.Signal(c)) is { } hit) { next++; return hit; }
                }
                return null;
            }

            foreach (var e in events)
            {
                if (e.Mark > until) break;
                if ((Change(e.Mark) ?? Hits(m => m.Tick(e.Time))) is { } h) return Result(h, new(at.Epoch, seq, mark, h[0].Time));
                (seq, mark) = (e.Seq, Math.Max(mark, e.Mark));
                if (Hits(m => m.Event(e)) is { } hit) return Result(hit, new(at.Epoch, seq, mark, e.Time));
            }
            if ((Change(until) ?? Hits(m => m.Tick(now))) is { } late) return Result(late, new(at.Epoch, seq, mark, late[0].Time));
            mark = Math.Max(mark, until);
            if (last) return Result(null, new(at.Epoch, seq, mark, now));
            await Task.Delay((int)Math.Clamp(timeout - clock.ElapsedMilliseconds, 1, PollMs), cancel);
        }
    }

    internal static string Short(string s) => s.Length > 300 ? s[..297] + "..." : s;

    // ------------------------------------------------------------------ the conditions

    private abstract class Matcher(int index, EventCondition c)
    {
        protected EventCondition C => c;
        /// <summary>The events it looks at, to say when some were dropped.</summary>
        public virtual IEnumerable<SlotEventKind> Kinds => [];
        /// <summary>Already so when the wait began?</summary>
        public virtual EventHit? Start() => null;
        public virtual EventHit? Event(SlotEvent e) => null;
        public virtual EventHit? Signal(JournalEntry e) => null;
        /// <summary>Time went by, up to <paramref name="now"/>.</summary>
        public virtual EventHit? Tick(DateTimeOffset now) => null;

        protected EventHit Hit(DateTimeOffset time) => new() { Condition = index, On = c.On.Trim().ToLowerInvariant(), Time = time };
        protected EventHit Hit(SlotEvent e) => Hit(e.Time) with { Name = e.Name, Text = e.Text, Detail = e.Detail, Source = e.Source, Level = e.Level };

        public static Matcher Make(int index, EventCondition c, SlotEventFeed feed, EventCursor at, bool resumed, List<string> notes)
        {
            try
            {
                var on = (c.On ?? "").Trim().ToLowerInvariant();
                if (c.OnlyNew && on is not ("signal" or "device" or "page")) throw new ArgumentException("onlyNew is for signal, device and page; the others are always new.");
                if (c.Regex && on is ("signal" or "device" or "page")) throw new ArgumentException("regex is for log, exception, alert, tx and rx.");
                if (c.State != null && on != "device") throw new ArgumentException("state is for device.");
                if (c.Level != null && on is not ("log" or "alert")) throw new ArgumentException("level is for log and alert.");
                if (c.Match is { Length: > 1000 }) throw new ArgumentException("match is longer than 1000 characters.");
                return on switch
                {
                    "signal" => new SignalMatcher(index, c, feed, at, resumed),
                    "log" or "exception" or "alert" => new TextMatcher(index, c, on, feed),
                    "tx" or "rx" => new PortMatcher(index, c, on == "tx" ? SlotEventKind.Tx : SlotEventKind.Rx, feed, at, resumed, notes),
                    "device" => new DeviceMatcher(index, c, feed, at, notes),
                    "page" => new PageMatcher(index, c, feed, at, resumed),
                    _ => throw new ArgumentException("on must be signal, log, exception, tx, rx, alert, device or page.")
                };
            }
            catch (ArgumentException e) { throw new ArgumentException($"Condition {index + 1}: {e.Message}"); }
        }
    }

    private sealed class SignalMatcher : Matcher
    {
        private readonly SlotEventFeed _feed;
        private readonly SignalExpression _x;
        private readonly HashSet<string> _names;
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        private readonly DateTimeOffset _began;
        private bool _unloaded, _met;            // _met: it has been true (long enough) since it last became true
        private DateTimeOffset? _trueSince;
        private string? _changed;
        private TraceEvent? _by;

        public override IEnumerable<SlotEventKind> Kinds => [SlotEventKind.State];

        public SignalMatcher(int index, EventCondition c, SlotEventFeed feed, EventCursor at, bool resumed) : base(index, c)
        {
            _feed = feed;
            _began = at.Time;
            if (!SignalExpression.TryParse(c.Match, out var x, out var error)) throw new ArgumentException(error);
            _x = x!;
            _names = _x.Signals.ToHashSet(StringComparer.Ordinal);
            var live = Live() ?? throw new ArgumentException("The slot has no program, so it has no signals.");
            var unknown = _x.UnknownSignals(live.ContainsKey);
            if (unknown.Count > 0) throw new ArgumentException($"The program has no signal called {string.Join(", ", unknown)}. Names must be exact, capitals too; one with spaces goes in [square brackets].");

            // Where to start from: the cursor, or earlier by the time in "for 2s", so a stretch that began before the cursor counts in full.
            var journal = feed.Journal;
            var start = at.Mark;
            var known = at.Time;
            var earlier = new List<JournalEntry>();
            if (resumed && _x.ForMs > 0)
            {
                known = at.Time.AddMilliseconds(-_x.ForMs);
                if (journal.Since is { } s && s > known) known = s;
                earlier = journal.Read(Math.Max(journal.StartedAtSeq, journal.EarliestPoint + 1)).Where(e => e.Seq < at.Mark && e.Event.Time >= known).ToList();
                if (earlier.Count > 0) start = earlier[0].Seq;
            }
            foreach (var n in _names) _values[n] = live[n];
            if (resumed)
            {
                if (journal.ValuesAt(start - 1) is { } then)
                    foreach (var v in then) { if (_names.Contains(v.Signal)) _values[v.Signal] = v.Known ? v.Then : null; }
                else if (feed.ReadAfter(at.Seq).Any(e => e is { Kind: SlotEventKind.State, Text: nameof(SlotState.Empty) }))
                    foreach (var n in _names) _values[n] = null;   // another load since the cursor: what the signals were before it is gone
            }
            if (IsTrue()) _trueSince = known;
            foreach (var e in earlier) Set(e.Event);
        }

        private Dictionary<string, object>? Live() => _feed.Slot.Runtime?.GetSignals().GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

        // A signal whose value isn't known yet (null) makes it neither true nor false: "not X" mustn't be met by not knowing X.
        private bool IsTrue() => _values.Values.All(v => v != null) && _x.Evaluate(_values.GetValueOrDefault);

        // Takes a change; true when the expression just became true.
        private bool Set(TraceEvent e)
        {
            if (!_names.Contains(e.Signal)) return false;
            _values[e.Signal] = e.Value;
            return Look(e.Time, e.Signal, e);
        }

        private bool Look(DateTimeOffset time, string? changed, TraceEvent? by)
        {
            if (!IsTrue()) { _trueSince = null; _met = false; return false; }
            if (_trueSince != null) return false;
            (_trueSince, _changed, _by) = (time, changed, by);
            return true;
        }

        private EventHit Found(DateTimeOffset time) => Hit(time) with
        {
            Name = _changed, Text = _x.Text, Values = new Dictionary<string, object?>(_values),
            Source = _by == null ? null : string.Join(", ", new[] { _by.Source, _by.Symbol, _by.Cause == null ? null : "because of " + _by.Cause }.Where(s => !string.IsNullOrEmpty(s)))
        };

        public override EventHit? Start()
        {
            if (_trueSince is not { } t || t.AddMilliseconds(_x.ForMs) > _began) return null;
            _met = true;
            return C.OnlyNew ? null : Found(_began) with { Already = true };
        }

        public override EventHit? Signal(JournalEntry e)
        {
            if (_unloaded || !Set(e.Event) || _x.ForMs > 0) return null;
            _met = true;
            return Found(e.Event.Time);
        }

        public override EventHit? Tick(DateTimeOffset now)
        {
            if (_met || _x.ForMs == 0 || _trueSince is not { } t || t.AddMilliseconds(_x.ForMs) is var due && due > now) return null;
            _met = true;
            return Found(due);
        }

        // Another program, or the same one loaded again: its signals start over.
        public override EventHit? Event(SlotEvent e)
        {
            if (e.Kind != SlotEventKind.State) return null;
            if (e.Text == nameof(SlotState.Empty)) { _unloaded = true; _trueSince = null; _met = false; return null; }
            if (!_unloaded || Live() is not { } live) return null;
            _unloaded = false;
            // The values now may be later than this event: a signal that changed since had its start value then. (Read in this order, a change in between counts as later.)
            var later = _feed.Journal.Read(e.Mark).Select(c => c.Event).Where(c => _names.Contains(c.Signal)).GroupBy(c => c.Signal).ToDictionary(g => g.Key, g => g.First().Kind);
            foreach (var n in _names) _values[n] = later.TryGetValue(n, out var kind) ? SigValue.Default(kind) : live.GetValueOrDefault(n);
            if (!Look(e.Time, null, null) || _x.ForMs > 0) return null;
            _met = true;
            return Found(e.Time);
        }
    }

    private sealed class TextMatcher : Matcher
    {
        private readonly SlotEventKind _kind;
        private readonly Regex? _regex;
        private readonly int _level;

        public override IEnumerable<SlotEventKind> Kinds => [_kind];

        public TextMatcher(int index, EventCondition c, string on, SlotEventFeed feed) : base(index, c)
        {
            _kind = on switch { "log" => SlotEventKind.Log, "alert" => SlotEventKind.Alert, _ => SlotEventKind.Exception };
            if (_kind == SlotEventKind.Alert && !feed.HasAlerts) throw new ArgumentException("Alerts are switched off on this OpenVP.");
            if (c.Target != null) throw new ArgumentException($"target isn't for {on}.");
            if (c.Regex) _regex = PortTraffic.Compile(c.Match ?? "", true);
            if (c.Level is { } level)
            {
                string[] names = _kind == SlotEventKind.Log ? ["info", "notice", "warning", "error"] : ["info", "warning", "critical"];
                _level = Array.IndexOf(names, level.Trim().ToLowerInvariant());
                if (_level < 0) throw new ArgumentException($"level must be {string.Join(", ", names)}.");
            }
        }

        private int Rank(string? level) => _kind == SlotEventKind.Log ? LogStore.Rank(level) : level switch { "critical" => 2, "warning" => 1, _ => 0 };

        public override EventHit? Event(SlotEvent e)
        {
            if (e.Kind != _kind || (_level > 0 && Rank(e.Level) < _level)) return null;
            if (string.IsNullOrEmpty(C.Match)) return Hit(e);
            // Whether a log line is the program's own isn't something it says, so its Name isn't searched.
            string?[] texts = _kind == SlotEventKind.Log ? [e.Text, e.Detail] : _kind == SlotEventKind.Alert ? [e.Name, e.Text, e.Detail] : [e.Name, e.Text, e.Source];
            return texts.Any(t => t != null && (_regex?.IsMatch(t) ?? t.Contains(C.Match, StringComparison.OrdinalIgnoreCase))) ? Hit(e) : null;
        }
    }

    private sealed class PortMatcher : Matcher
    {
        private const int Keep = 16_384;
        // The text of one port so far. A match must end after Old: what is before that came before the cursor.
        private sealed class Stream { public string Text = ""; public int Old; public DateTimeOffset Last; }

        private readonly SlotEventKind _kind;
        private readonly Regex? _regex;
        private readonly string? _literal, _target;
        private readonly Dictionary<string, Stream> _streams = new(StringComparer.OrdinalIgnoreCase);

        public override IEnumerable<SlotEventKind> Kinds => [_kind];

        public PortMatcher(int index, EventCondition c, SlotEventKind kind, SlotEventFeed feed, EventCursor at, bool resumed, List<string> notes) : base(index, c)
        {
            _kind = kind;
            _target = string.IsNullOrWhiteSpace(c.Target) ? null : c.Target.Trim();
            if (!string.IsNullOrEmpty(c.Match)) { if (c.Regex) _regex = PortTraffic.Compile(c.Match, false); else _literal = SimText.Unescape(c.Match); }
            var io = feed.Slot.Io;
            if (_target != null && !io.Ports.All.Any(p => IsTarget(p.Key)) && !io.Sockets.All.Any(s => IsTarget($"socket:{s.Id} {s.Kind} {s.Remote}")))
                notes.Add($"The program has no COM port or socket \"{_target}\" now; list_ports shows them.");
            if (!resumed || (_regex == null && _literal == null)) return;
            // The start of a message that was still coming in at the cursor.
            foreach (var port in feed.UpTo(kind, at.Seq).Where(e => IsTarget(e.Name)).GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                var parts = new List<string>();
                DateTimeOffset? next = null;
                foreach (var e in port.Reverse())
                {
                    if (next is { } n && n - e.Time > SameMessage) break;
                    parts.Add(e.Text);
                    next = e.Time;
                    if (parts.Count >= 50) break;
                }
                parts.Reverse();
                var text = string.Concat(parts);
                if (text.Length > Keep) text = text[^Keep..];
                _streams[port.Key] = new Stream { Text = text, Old = text.Length, Last = port.Last().Time };
            }
        }

        // COM-01 or its whole path; socket:3, 3 or the socket's address.
        private bool IsTarget(string name)
        {
            if (_target == null || name.Equals(_target, StringComparison.OrdinalIgnoreCase)) return true;
            if (!name.StartsWith("socket:", StringComparison.Ordinal)) return name.EndsWith("/" + _target, StringComparison.OrdinalIgnoreCase);
            var id = name[..(name.IndexOf(' ') is var i and > 0 ? i : name.Length)];
            return id.Equals(_target, StringComparison.OrdinalIgnoreCase) || id[7..] == _target || name.EndsWith(" " + _target, StringComparison.OrdinalIgnoreCase);
        }

        public override EventHit? Event(SlotEvent e)
        {
            if (e.Kind != _kind || !IsTarget(e.Name)) return null;
            if (_regex == null && _literal == null) return Hit(e);
            if (!_streams.TryGetValue(e.Name, out var s)) _streams[e.Name] = s = new Stream();
            else if (s.Old > 0 && s.Old == s.Text.Length && e.Time - s.Last > SameMessage) (s.Text, s.Old) = ("", 0);
            s.Text += e.Text;
            s.Last = e.Time;
            if (s.Text.Length > Keep) { var cut = s.Text.Length - Keep; s.Text = s.Text[cut..]; s.Old = Math.Max(0, s.Old - cut); }
            return Find(s) is { } found ? Hit(e) with { Matched = found } : null;
        }

        private string? Find(Stream s)
        {
            if (_literal != null)
            {
                for (var i = s.Text.IndexOf(_literal, StringComparison.Ordinal); i >= 0; i = s.Text.IndexOf(_literal, i + 1, StringComparison.Ordinal))
                    if (s.Old == 0 || i + _literal.Length > s.Old) return _literal;
                return null;
            }
            for (var m = _regex!.Match(s.Text); m.Success; m = m.NextMatch())
                if (s.Old == 0 || m.Index + m.Length > s.Old) return m.Value;
            return null;
        }
    }

    private sealed class DeviceMatcher : Matcher
    {
        private readonly uint? _id;
        private readonly bool? _want;
        private readonly bool _already;
        private readonly DateTimeOffset _began;

        public override IEnumerable<SlotEventKind> Kinds => [SlotEventKind.Device];

        public DeviceMatcher(int index, EventCondition c, SlotEventFeed feed, EventCursor at, List<string> notes) : base(index, c)
        {
            if (!string.IsNullOrEmpty(c.Match)) throw new ArgumentException("device has no match: give its IP ID as target.");
            _began = at.Time;
            _want = c.State?.Trim().ToLowerInvariant() switch { null or "" => null, "online" => true, "offline" => false, _ => throw new ArgumentException("state must be online or offline.") };
            if (string.IsNullOrWhiteSpace(c.Target)) return;
            try { _id = PanelUi.ParseIpId(c.Target); } catch (PanelUiException e) { throw new ArgumentException(e.Message); }
            var device = feed.Slot.FindDevice(_id.Value);
            if (device == null) notes.Add($"The program has no device at IP ID {_id:X2} now.");
            // What it was at the cursor: the opposite of the first change since.
            var was = feed.ReadAfter(at.Seq).FirstOrDefault(e => e.Kind == SlotEventKind.Device && e.IpId == _id) is { } first ? !first.On : device?.Online;
            _already = _want != null && was == _want && !c.OnlyNew;
        }

        public override EventHit? Start() => _already ? Hit(_began) with { Already = true, Name = $"{_id:X2}", Text = _want == true ? "online" : "offline" } : null;

        public override EventHit? Event(SlotEvent e) =>
            e.Kind == SlotEventKind.Device && (_id == null || e.IpId == _id) && (_want == null || e.On == _want) ? Hit(e) with { Text = e.On ? "online" : "offline", Detail = e.Text } : null;
    }

    private sealed class PageMatcher : Matcher
    {
        private readonly SlotEventFeed _feed;
        private readonly PanelUiProject _project;
        private readonly SgPage? _page;
        private readonly bool _already;
        private readonly DateTimeOffset _began;

        public override IEnumerable<SlotEventKind> Kinds => [SlotEventKind.Page];

        public PageMatcher(int index, EventCondition c, SlotEventFeed feed, EventCursor at, bool resumed) : base(index, c)
        {
            _feed = feed;
            _began = at.Time;
            try
            {
                _project = PanelUi.FindSmartGraphics(feed.Slot.Processor, feed.Slot.Number, c.Target);
                var pages = _project.Project!.Pages;
                if (pages.All(p => p.Join == 0)) throw new ArgumentException("No page of this panel project has a join, so OpenVP can't tell when the program changes page.");
                if (string.IsNullOrWhiteSpace(c.Match)) return;
                var i = PanelUi.ResolvePage(_project.Project, c.Match);
                _page = pages[i];
                if (_page.Join == 0) throw new ArgumentException($"\"{_page.Name}\" has no join in the project, so OpenVP can't tell when it shows.");
                var device = feed.Slot.FindPanelDevice(_project.IpId);
                var changes = resumed ? feed.ReadAfter(at.Seq).Where(e => IsPanel(e) && pages.Any(p => p.Join == e.Join)).ToList() : [];
                var showed = changes.Count == 0 ? PanelPages.Current(_project.Project, device).IsShowing(i)
                    : changes.FirstOrDefault(e => e.Join == _page.Join) is { } first ? !first.On : device?.GetFeedback(new JoinKey(SigKind.Digital, _page.Join)) is true;
                _already = showed && !c.OnlyNew;
            }
            catch (PanelUiException e) { throw new ArgumentException(e.Message); }
        }

        private bool IsPanel(SlotEvent e) => e.Kind == SlotEventKind.Page && _feed.Slot.Io.Remap.ToProgram(_project.IpId) == e.IpId;

        private EventHit Shows(DateTimeOffset time, string name, string text) => Hit(time) with
        {
            Name = name, Text = text, Source = $"panel {_project.IpId:X2}",
            Detail = "The panel shows " + PanelPages.Current(_project.Project!, _feed.Slot.FindPanelDevice(_project.IpId)).Describe() + " now."
        };

        public override EventHit? Start() => _already ? Shows(_began, _page!.Name, "shows") with { Already = true } : null;

        public override EventHit? Event(SlotEvent e)
        {
            if (!IsPanel(e)) return null;
            if (_page != null) return e.On && e.Join == _page.Join ? Shows(e.Time, _page.Name, "shows") : null;
            // Any change: a page or subpage shows, or a subpage hides. A page that goes low makes way for another, which is the change.
            return _project.Project!.Pages.FirstOrDefault(p => p.Join != 0 && p.Join == e.Join && (e.On || p.Kind == "subpage")) is { } page ? Shows(e.Time, page.Name, e.On ? "shows" : "hides") : null;
        }
    }
}
