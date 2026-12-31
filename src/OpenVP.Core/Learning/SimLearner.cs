using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Learning;

/// <summary>A rule and what speaks for it.</summary>
/// <param name="Confidence"><c>high</c>, <c>medium</c> or <c>low</c>.</param>
/// <param name="Seen">How often the program sent something this rule answers.</param>
/// <param name="Agreed">How often the device then answered as the rule says, apart from values it reports.</param>
/// <param name="Why">One or two sentences for a person.</param>
/// <param name="EverySeconds">The program asks this over and over, about this often.</param>
public sealed record LearnedRule(SimRule Rule, string Confidence, int Seen, int Agreed, string Why, IReadOnlyList<string> Examples, double? EverySeconds)
{
    public const string High = "high", Medium = "medium", Low = "low";
}

/// <summary>What a command got as an answer, over the whole log. Texts have escapes, and "(hidden)" for a password.</summary>
public sealed record ExchangeSummary(string Sent, int Count, IReadOnlyList<ReplySummary> Replies, int Unanswered, int? ReplyMs, double? EverySeconds);
public sealed record ReplySummary(string Text, int Count);

/// <summary>How a simulator did on traffic it wasn't made from.</summary>
/// <param name="Tested">Commands the device answered.</param>
/// <param name="Right">The simulator gave the same answer, to the letter.</param>
/// <param name="OtherValue">The same answer but for a value in it.</param>
/// <param name="Wrong">Another answer.</param>
/// <param name="Silent">No answer.</param>
/// <param name="New">How many of these commands hadn't been seen before, so there was nothing to learn them from.</param>
/// <param name="Misses">Some of those that weren't right.</param>
public sealed record SimulatorTest(int Tested, int Right, int OtherValue, int Wrong, int Silent, int New, IReadOnlyList<SimulatorMiss> Misses)
{
    public int Percent => Tested == 0 ? 0 : (int)Math.Floor(100.0 * Right / Tested);
}
public sealed record SimulatorMiss(string Sent, string Device, string Simulator);

/// <summary>What was learned from one port's traffic. <see cref="Simulator"/> is switched off: a person looks at it first.</summary>
/// <param name="HeldBack">How the rules learned from the first part did on the rest; null when there was too little traffic, and <paramref name="HeldBackNote"/> says so.</param>
/// <param name="SentByItself">What the device sent without being asked.</param>
/// <param name="HiddenPasswords">How many different passwords were taken out.</param>
public sealed record LearnedSimulator(SimDef Simulator, IReadOnlyList<LearnedRule> Rules, SimulatorTest? HeldBack, string HeldBackNote, IReadOnlyList<ExchangeSummary> Exchanges,
    IReadOnlyList<ReplySummary> SentByItself, int Sent, int Received, int HiddenPasswords, IReadOnlyList<string> Notes);

public sealed record LearnOptions
{
    public string? Name { get; init; }
    /// <summary>What comes later than this after a command isn't taken as its answer.</summary>
    public int ReplyWindowMs { get; init; } = 3000;
    /// <summary>Values known to be passwords.</summary>
    public IReadOnlyCollection<string> Secrets { get; init; } = [];
    /// <summary>Try the rules on traffic that was held back.</summary>
    public bool HoldBack { get; init; } = true;
    /// <summary>The simulator starts with what the device last reported before this time in the log; null: with the first it reported.</summary>
    public double? StateAt { get; init; }

    public LearnOptions Validated() => ReplyWindowMs is >= 50 and <= 60_000 ? this : throw new ArgumentException("The reply window is 50 to 60000 ms.");
}

/// <summary>
/// Proposes a device simulator from recorded traffic (docs/learned-simulators.md): pairs each command with its answer, turns numbers that vary into captures, finds which
/// commands set what others report, and says for each rule what it rests on. It knows no protocol, and learns only what the traffic shows.
/// </summary>
public static class SimLearner
{
    public const int MaxRules = 250, MaxExchanges = 200;

    /// <summary>Learns from a log. Throws <see cref="ArgumentException"/> when there is nothing to learn from.</summary>
    public static LearnedSimulator Learn(TrafficLog log, LearnOptions? options = null)
    {
        var o = (options ?? new()).Validated();
        var talk = Conversation.Of(log, o);
        if (talk.Exchanges.Count == 0) throw new ArgumentException($"The program sent nothing on {log.Name}, so there is nothing to learn.");
        if (talk.Exchanges.All(e => e.Rx.Count == 0)) throw new ArgumentException($"Nothing was answered on {log.Name}, so there is nothing to learn. {(log.Received == 0 ? "The device sent nothing at all." : "What the device sent came without a command before it.")}");

        SimulatorTest? test = null;
        var note = "";
        var at = talk.Exchanges.Count * 7 / 10;
        if (!o.HoldBack) note = "Not tried on held-back traffic.";
        else if (talk.Exchanges.Skip(at).Count(e => e.Rx.Count > 0) < 3 || at < 4) note = "Too little traffic to hold some back and try the rules on it.";
        else
        {
            var from = talk.Exchanges[at].Tx.Index;
            var first = new ModelBuilder(talk.Before(from), log, o).Build();
            var known = talk.Exchanges.Take(at).Select(e => e.Tx.Shape).ToHashSet(StringComparer.Ordinal);
            test = Try(first.Def, talk, e => e.Tx.Index >= from, known);
            note = $"The rules made from the first {at} of {talk.Exchanges.Count} commands gave the device's exact answer to {test.Right} of the {test.Tested} answered commands after that ({test.Percent}%).";
        }

        var model = new ModelBuilder(talk, log, o).Build();
        var notes = log.Notes.Concat(model.Notes).ToList();
        if (talk.Hidden > 0) notes.Add($"{(talk.Hidden == 1 ? "A password was" : $"{talk.Hidden} passwords were")} taken out: the simulator accepts any. A password that nothing in the traffic announces can't be recognised, so look through the texts.");
        return new LearnedSimulator(model.Def, model.Rules, test, note, talk.Summary(), talk.SpontaneousSummary(), log.Sent, log.Received, talk.Hidden, notes);
    }

    /// <summary>Tries a simulator, such as one written from a protocol document, on recorded traffic.</summary>
    public static SimulatorTest Test(SimDef def, TrafficLog log, LearnOptions? options = null) => Try(def, Conversation.Of(log, (options ?? new()).Validated()), _ => true, null);

    /// <summary>Plays every command into a copy and compares the answers of those that count.</summary>
    internal static SimulatorTest Try(SimDef def, Conversation talk, Func<Exchange, bool> counts, IReadOnlySet<string>? known, Action<Exchange, bool>? judged = null)
    {
        var said = new StringBuilder();
        using var engine = new SimEngine(def.Clone(), (_, s) => said.Append(s), new ImmediateSimClock());
        int tested = 0, right = 0, other = 0, wrong = 0, silent = 0, fresh = 0;
        var misses = new List<SimulatorMiss>();
        foreach (var e in talk.Exchanges)
        {
            said.Clear();
            engine.Receive(0, TrafficSecrets.Show(e.Tx.Text));
            if (!counts(e) || e.Rx.Count == 0) { if (counts(e)) judged?.Invoke(e, said.Length == 0); continue; }
            tested++;
            if (known?.Contains(e.Tx.Shape) == false) fresh++;
            var (want, got) = (TrafficSecrets.Show(e.Reply), said.ToString());
            judged?.Invoke(e, want == got);
            if (want == got) { right++; continue; }
            if (got.Length == 0) silent++; else if (Message.ShapeOf(want) == Message.ShapeOf(got)) other++; else wrong++;
            if (misses.Count < 10) misses.Add(new(Short(e.Tx.Text), Short(e.Reply), got.Length == 0 ? "" : Short(got)));
        }
        return new SimulatorTest(tested, right, other, wrong, silent, fresh, misses);
    }

    internal static string Short(string s, int max = 160) => SimText.Escape(TrafficSecrets.Show(s)) is var t && t.Length > max ? t[..max] + "…" : t;
}

/// <summary>One whole message.</summary>
internal sealed record Message(int Index, double T, TrafficDir Dir, string Text, string Connection)
{
    internal static readonly Regex Number = new(@"(?<![\w.])-\d+(?:\.\d+)?|\d+(?:\.\d+)?", RegexOptions.CultureInvariant);
    private string? _shape;
    /// <summary>The text with # for every number; text that isn't readable stays as it is.</summary>
    public string Shape => _shape ??= ShapeOf(Text);

    public static string ShapeOf(string s) => Readable(s) ? Number.Replace(s, "\uE001") : s;
    /// <summary>Text a person could read, with the usual control characters around it. In anything else a byte that looks like a digit isn't a number.</summary>
    public static bool Readable(string s) => s.All(c => c is >= ' ' and < (char)0x7F or '\r' or '\n' or '\t' or (char)2 or (char)3 or (char)4 or (char)6 or (char)0x15 or (char)0x1B or '\0' or TrafficSecrets.Mark);
}

/// <summary>A command and what came back for it.</summary>
internal sealed class Exchange(Message tx)
{
    public readonly Message Tx = tx;
    public readonly List<Message> Rx = [];
    /// <summary>Other commands were waiting for an answer too, and nothing told which this one belongs to.</summary>
    public bool Guessed;
    public string Reply => string.Concat(Rx.Select(m => m.Text));
}

/// <summary>A log as whole messages, commands paired with answers, and what came without being asked for.</summary>
internal sealed class Conversation
{
    public IReadOnlyList<Exchange> Exchanges { get; private init; } = [];
    public IReadOnlyList<Message> Spontaneous { get; private init; } = [];
    public IReadOnlyList<Message> Received { get; private init; } = [];
    public bool HasTimes { get; private init; }
    public int Hidden { get; private init; }
    public int Connections { get; private init; }

    public static Conversation Of(TrafficLog log, LearnOptions o)
    {
        var secrets = new TrafficSecrets(o.Secrets);
        var before = secrets.Values.Count;
        // Whole messages first, so that a password that came in pieces is found; the prompt before it stands on its own.
        var lines = secrets.Clean(Whole(log).ToList());
        var messages = lines.Where(l => l.Text.Length > 0).Select((l, i) => new Message(i, l.T, l.Dir, l.Text, l.Connection)).ToList();
        var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        Pair(messages, log.HasTimes, o.ReplyWindowMs, known, learn: true);
        var (exchanges, alone) = Pair(messages, log.HasTimes, o.ReplyWindowMs, known, learn: false);
        var marks = messages.Any(m => m.Text.Contains(TrafficSecrets.Mark));
        return new Conversation
        {
            Exchanges = exchanges, Spontaneous = alone, Received = messages.Where(m => m.Dir == TrafficDir.Rx).ToList(), HasTimes = log.HasTimes,
            Hidden = marks ? Math.Max(1, secrets.Values.Count - before) : 0, Connections = messages.Select(m => m.Connection).Distinct().Count()
        };
    }

    /// <summary>The same up to a message.</summary>
    public Conversation Before(int index) => new()
    {
        Exchanges = Exchanges.TakeWhile(e => e.Tx.Index < index).ToList(), Spontaneous = Spontaneous.TakeWhile(m => m.Index < index).ToList(), Received = Received.TakeWhile(m => m.Index < index).ToList(),
        HasTimes = HasTimes, Hidden = Hidden, Connections = Connections
    };

    /// <summary>What was said from a time on.</summary>
    public Conversation After(double from) => new()
    {
        Exchanges = Exchanges.Where(e => e.Tx.T >= from).ToList(), Spontaneous = Spontaneous.Where(m => m.T >= from).ToList(), Received = Received.Where(m => m.T >= from).ToList(), HasTimes = HasTimes, Hidden = Hidden, Connections = Connections
    };

    // ------------------------------------------------------------------ whole messages

    private static readonly Regex Negotiation = new("\xFF[\xFB-\xFE].|\xFF\xFA.*?\xFF\xF0", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    internal static IEnumerable<TrafficLine> Whole(TrafficLog log)
    {
        // Telnet's own bytes aren't the device talking.
        var lines = log.Lines.Any(l => l.Text.Contains('\xFF')) && log.Lines.Where(l => Negotiation.Replace(l.Text, "") is { Length: > 0 }).ToList() is var rest
            && rest.Count(l => Message.Readable(Negotiation.Replace(l.Text, ""))) > rest.Count / 2 ? log.Lines.Select(l => l with { Text = Negotiation.Replace(l.Text, "") }).Where(l => l.Text.Length > 0).ToList() : log.Lines;
        var ends = new[] { TrafficDir.Tx, TrafficDir.Rx }.ToDictionary(d => d, d => End(lines.Where(l => l.Dir == d).Select(l => l.Text).ToList()));
        TrafficLine? held = null; // the start of a message whose end hasn't come yet
        double at = 0;
        foreach (var l in lines)
        {
            var line = l;
            var end = ends[l.Dir];
            if (held != null)
            {
                // Without an end sign only what arrives at once is one message, and only for the device: the program sends a command in one go.
                if (held.Dir == l.Dir && held.Connection == l.Connection && (!log.HasTimes ? end != null : l.T - at <= (end != null ? 300 : 40)) && (end != null || l.Dir == TrafficDir.Rx)) line = l with { Text = held.Text + l.Text, T = held.T };
                else yield return held;
                held = null;
            }
            at = l.T;
            var rest2 = line.Text;
            if (end != null)
                for (int i; (i = rest2.IndexOf(end, StringComparison.Ordinal)) >= 0; rest2 = rest2[(i + end.Length)..]) yield return line with { Text = rest2[..(i + end.Length)] };
            if (rest2.Length > 0) held = line with { Text = rest2.Length > 4000 ? rest2[..4000] : rest2 };
        }
        if (held != null) yield return held;
    }

    /// <summary>What messages end with, or null when nothing shows it.</summary>
    private static string? End(IReadOnlyList<string> chunks)
    {
        if (chunks.Count == 0) return null;
        foreach (var end in new[] { "\r\n", "\n\r", "\r", "\n", "\x03" })
        {
            if (chunks.Count(c => c.EndsWith(end, StringComparison.Ordinal)) * 2 >= chunks.Count) return end;
            // In small pieces: ends are rare per piece, but there.
            if (chunks.Average(c => c.Length) < 8 && chunks.All(Message.Readable) && chunks.Sum(c => c.Split(end).Length - 1) >= 2) return end;
        }
        return null;
    }

    // ------------------------------------------------------------------ commands and answers

    private static (List<Exchange>, List<Message>) Pair(IReadOnlyList<Message> messages, bool timed, double window, Dictionary<string, HashSet<string>> known, bool learn)
    {
        var all = new List<Exchange>();
        var alone = new List<Message>();
        var waiting = new List<Exchange>();
        bool Knows(Exchange e, Message m) => known.TryGetValue(e.Tx.Shape, out var k) && k.Contains(m.Shape);
        foreach (var m in messages)
        {
            waiting.RemoveAll(e => e.Tx.Connection != m.Connection || timed && m.T - e.Tx.T > window);
            if (m.Dir == TrafficDir.Tx)
            {
                waiting.RemoveAll(e => e.Rx.Count > 0); // it had its answer
                if (waiting.Count > 20) waiting.RemoveAt(0);
                var x = new Exchange(m);
                all.Add(x); waiting.Add(x);
                continue;
            }
            // More text after a pause comes by itself (a device that is warm at last), not as part of the answer.
            var open = waiting.Where(e => e.Rx.Count == 0 || !timed || m.T - e.Rx[^1].T <= 500).ToList();
            if (open.Count == 0) { alone.Add(m); continue; }
            if (open.Count == 1 && waiting.Count == 1)
            {
                open[0].Rx.Add(m);
                if (learn && open[0].Rx.Count == 1) (known.TryGetValue(open[0].Tx.Shape, out var k) ? k : known[open[0].Tx.Shape] = new(StringComparer.Ordinal)).Add(m.Shape);
                continue;
            }
            if (learn) { open[0].Rx.Add(m); if (open[0].Rx.Count > 0) waiting.Remove(open[0]); continue; }
            var fits = open.FirstOrDefault(e => e.Rx.Count == 0 && Knows(e, m));
            var to = fits ?? open.FirstOrDefault(e => e.Rx.Count == 0) ?? open[^1];
            to.Rx.Add(m);
            to.Guessed |= fits == null;
            // Devices answer in turn: what was asked before this got no answer.
            waiting.RemoveAll(e => fits != null && e.Tx.Index < to.Tx.Index && e.Rx.Count == 0);
        }
        return (all, alone);
    }

    // ------------------------------------------------------------------ for reading

    public IReadOnlyList<ExchangeSummary> Summary() => Exchanges.GroupBy(e => e.Tx.Text, StringComparer.Ordinal).Take(SimLearner.MaxExchanges).Select(g => new ExchangeSummary(
        SimLearner.Short(g.Key, 400), g.Count(), g.Where(e => e.Rx.Count > 0).GroupBy(e => e.Reply, StringComparer.Ordinal).OrderByDescending(r => r.Count()).Take(6).Select(r => new ReplySummary(SimLearner.Short(r.Key, 400), r.Count())).ToList(),
        g.Count(e => e.Rx.Count == 0), Delay(g), Every(g.ToList()))).ToList();

    public IReadOnlyList<ReplySummary> SpontaneousSummary() => Spontaneous.GroupBy(m => m.Text, StringComparer.Ordinal).OrderByDescending(g => g.Count()).Take(30).Select(g => new ReplySummary(SimLearner.Short(g.Key, 400), g.Count())).ToList();

    /// <summary>The usual time to the answer.</summary>
    public int? Delay(IEnumerable<Exchange> list) => !HasTimes || list.Where(e => e.Rx.Count > 0).Select(e => e.Rx[0].T - e.Tx.T).Order().ToList() is not { Count: > 0 } t ? null : (int)Math.Round(Math.Clamp(t[t.Count / 2], 0, 60_000));

    /// <summary>Seconds between these when they come at an even pace: at least four times, most gaps close to the usual one.</summary>
    public double? Every(IReadOnlyList<Exchange> list) => Even(list.Select(e => e.Tx.T).ToList());

    public double? Even(IReadOnlyList<double> times)
    {
        if (!HasTimes || times.Count < 4) return null;
        var gaps = times.Skip(1).Zip(times, (b, a) => b - a).ToList();
        var usual = gaps.Order().ElementAt(gaps.Count / 2);
        return usual >= 50 && gaps.Count(g => Math.Abs(g - usual) <= Math.Max(usual * 0.25, 60)) >= gaps.Count * 0.7 ? Math.Round(usual / 1000, usual < 10_000 ? 1 : 0) : null;
    }
}
