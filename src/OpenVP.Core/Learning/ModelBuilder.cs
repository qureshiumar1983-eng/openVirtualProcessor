using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Learning;

/// <summary>A message with places that vary: its fixed parts, and between each two of them a number or, in one place at most, a few words.</summary>
internal sealed class Template
{
    private readonly Regex _rx;
    public IReadOnlyList<string> Fixed { get; }
    /// <summary>Two messages with the same key have the same fixed parts.</summary>
    public string Key { get; }
    public int Slots => Fixed.Count - 1;
    public bool Words { get; }

    private Template(IReadOnlyList<string> parts, int word)
    {
        Fixed = parts;
        Words = word >= 0;
        Key = string.Join('\uE001', parts) + (Words ? $"\uE002{word}" : "");
        var sb = new StringBuilder("^");
        for (var i = 0; i < parts.Count; i++)
        {
            sb.Append(Regex.Escape(parts[i]));
            if (i < parts.Count - 1) sb.Append(i == word ? "([^\\r\\n]*?)" : @"(-?\d+(?:\.\d+)?)");
        }
        _rx = new Regex(sb.Append(@"\z").ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    public static Template Of(string text)
    {
        if (!Message.Readable(text)) return new Template([text], -1);
        var parts = new List<string>();
        var at = 0;
        foreach (Match m in Message.Number.Matches(text)) { parts.Add(text[at..m.Index]); at = m.Index + m.Length; }
        parts.Add(text[at..]);
        return new Template(parts, -1);
    }

    /// <summary>One template for texts that differ in a word ("POWER ON", "POWER OFF"), or null when they don't look like the same message.</summary>
    public static Template? OfWords(IReadOnlyList<string> texts)
    {
        if (texts.Any(t => !Message.Readable(t) || t.Length == 0)) return null;
        var shapes = texts.Select(Message.ShapeOf).Distinct(StringComparer.Ordinal).ToList();
        if (shapes.Count is < 2 or > 24) return null;
        int start = 0, end = 0, min = shapes.Min(s => s.Length);
        while (start < min && shapes.All(s => s[start] == shapes[0][start])) start++;
        while (end < min - start && shapes.All(s => s[^(end + 1)] == shapes[0][^(end + 1)])) end++;
        static bool InWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '\uE001';
        while (start > 0 && InWord(shapes[0][start - 1])) start--;
        while (end > 0 && InWord(shapes[0][^end])) end--;
        var (head, tail) = (shapes[0][..start], shapes[0][^end..]);
        if (shapes.Any(s => s.Length - start - end is <= 0 or > 40 || s[start..^end].IndexOfAny(['\r', '\n']) >= 0) || start == 0 && end == 0) return null;
        var before = head.Split('\uE001');
        return new Template([.. before, .. tail.Split('\uE001')], before.Length - 1);
    }

    public string[]? Values(string text)
    {
        try { return _rx.Match(text) is { Success: true } m ? m.Groups.Cast<Group>().Skip(1).Select(g => g.Value).ToArray() : null; }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>The fixed parts name something, so another message like it reports the same thing.</summary>
    public bool Specific => Slots > 0 && Fixed.Sum(f => f.Count(char.IsLetter)) >= 2;
}

/// <summary>Commands that one rule answers: one text, or texts that differ in numbers.</summary>
internal sealed class Unit
{
    public required Template Tx;
    /// <summary>Everything the program sent of this kind, with its numbers.</summary>
    public required List<(Exchange E, string[] Numbers)> All;
    /// <summary>The places in the command whose number varied; the first is {1} in the rule.</summary>
    public required List<int> Vary;
    public Template? Reply;
    /// <summary>Exchanges answered as <see cref="Reply"/> says, with the values in the answer.</summary>
    public List<(Exchange E, string[] Numbers, string[] Values)> Answers = [];
    public int Answered;
    public bool Asks;
    public double? Every;
    public readonly List<(Variable Var, string Key, string Value, int Seen)> Sets = [];
    /// <summary>What stands in each place of the answer: text for the rule's reply.</summary>
    public string[] Fill = [];
    public readonly List<string> Reads = [];
    public bool OnlySeenKeys;

    public string Capture(int place) => Vary.IndexOf(place) is >= 0 and var i ? $"{{{i + 1}}}" : SimText.Escape(All[0].Numbers[place]);
    public string Sample => All[0].E.Tx.Text;
    public IEnumerable<string> WordsIn => Model.Words(string.Join(' ', Tx.Fixed));
}

/// <summary>Something the device remembers and reports: a value in an answer that the command doesn't explain.</summary>
internal sealed class Variable
{
    public required string Name;
    public required Template Reply;
    public required int Place;
    /// <summary>Places in the answer that say whose value it is ("VOL 2=35": the channel).</summary>
    public required int[] KeyPlaces;
    /// <summary>Only this unit's answers report it, and the key comes from its commands.</summary>
    public Unit? OnlyFrom;
    public required HashSet<string> Words;
    public readonly List<(int Index, string Key, string Value)> Seen = [];
    public string Ref(string key) => key.Length == 0 ? Name : $"{Name}_{key}";
}

internal static class Model
{
    public static IEnumerable<string> Words(string s) => Regex.Matches(s, "[A-Za-z]{2,}").Select(m => m.Value.ToLowerInvariant());
}

/// <summary>Turns a conversation into a simulator (see <see cref="SimLearner"/>).</summary>
internal sealed class ModelBuilder(Conversation talk, TrafficLog log, LearnOptions options)
{
    private readonly List<Unit> _units = [];
    private readonly List<Variable> _vars = [];
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Notes { get; } = [];

    public (SimDef Def, IReadOnlyList<LearnedRule> Rules, List<string> Notes) Build()
    {
        foreach (var g in talk.Exchanges.GroupBy(e => e.Tx.Shape, StringComparer.Ordinal)) AddUnits(g.ToList());
        foreach (var u in _units)
        {
            u.Every = talk.Every(u.All.Select(a => a.E).ToList());
            u.Asks = u.Every != null || u.Sample.Contains('?') || u.WordsIn.Any(w => w is "get" or "query" or "status" or "read" or "poll" or "req" or "request");
        }
        FindVariables();
        FindSetters();
        return (Define(out var rules), rules, Notes);
    }

    // ------------------------------------------------------------------ which commands go together

    private void AddUnits(List<Exchange> list)
    {
        var tx = Template.Of(list[0].Tx.Text);
        var all = list.Select(e => (E: e, Numbers: tx.Values(e.Tx.Text) ?? [])).ToList();
        var texts = all.GroupBy(a => a.E.Tx.Text, StringComparer.Ordinal).ToList();
        if (texts.Count == 1) { Add(tx, all); return; }

        // Texts that differ in numbers are one rule when their answers have the same form.
        var forms = texts.ToDictionary(t => t.Key, t => Usual(t.Select(a => a.E)), StringComparer.Ordinal);
        var most = forms.Values.GroupBy(f => f, StringComparer.Ordinal).OrderByDescending(g => g.Count()).First();
        if (most.Count() < 2 || most.Count() * 2 < texts.Count)
        {
            if (Template.OfWords(all.Where(a => a.E.Rx.Count > 0).Select(a => a.E.Reply).ToList()) != null) { Add(tx, all); return; } // "MUTE 1 ON", "MUTE 2 OFF"
            foreach (var t in texts) Add(tx, t.ToList());
            return;
        }
        Add(tx, texts.Where(t => forms[t.Key] == most.Key).SelectMany(t => t).OrderBy(a => a.E.Tx.Index).ToList());
        foreach (var t in texts.Where(t => forms[t.Key] != most.Key)) Add(tx, t.ToList());
    }

    private static string Usual(IEnumerable<Exchange> list)
    {
        var all = list.ToList();
        var sure = all.Where(e => !e.Guessed).ToList();
        return (sure.Count > 0 ? sure : all).GroupBy(e => Message.ShapeOf(e.Reply), StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Length == 0).First().Key;
    }

    private void Add(Template tx, List<(Exchange E, string[] Numbers)> all)
    {
        var u = new Unit { Tx = tx, All = all, Vary = Enumerable.Range(0, tx.Slots).Where(i => all.Select(a => a.Numbers[i]).Distinct(StringComparer.Ordinal).Skip(1).Any()).ToList() };
        _units.Add(u);
        var answered = all.Where(a => a.E.Rx.Count > 0).ToList();
        u.Answered = answered.Count;
        // An answer that only sometimes comes is more likely something the device sent by itself.
        if (answered.Count == 0 || answered.Count * 2 < all.Count) return;
        // The device may have added something of its own after some of the answers.
        var usual = answered.GroupBy(a => a.E.Rx.Count).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        string Text(Exchange e) => string.Concat(e.Rx.Take(usual).Select(m => m.Text));
        var sure = answered.Where(a => !a.E.Guessed).ToList();
        var from = (sure.Count > 0 ? sure : answered).Select(a => Text(a.E)).ToList();
        var forms = from.GroupBy(Message.ShapeOf, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ToList();
        u.Reply = (forms.Count > 1 ? Template.OfWords(from) : null) ?? Template.Of(forms[0].First());
        u.Answers = answered.Select(a => (a.E, a.Numbers, Values: u.Reply.Values(Text(a.E))!)).Where(a => a.Values != null).ToList();
        if (u.Answers.Count == 0) u.Reply = null;
    }

    // ------------------------------------------------------------------ what the device remembers

    private void FindVariables()
    {
        // The values that a form of answer has had anywhere, also when nobody asked.
        var pool = new Dictionary<string, List<(int Index, string[] Values)>>(StringComparer.Ordinal);
        foreach (var t in _units.Where(u => u.Reply is { Slots: > 0 }).Select(u => u.Reply!).DistinctBy(t => t.Key))
            pool[t.Key] = talk.Received.Where(m => t.Words || m.Shape == t.Key).Select(m => (m.Index, Values: t.Values(m.Text)!)).Where(x => x.Values != null).ToList();

        foreach (var u in _units.Where(u => u.Reply != null).OrderByDescending(u => u.Asks))
        {
            var t = u.Reply!;
            u.Fill = new string[t.Slots];
            var state = new List<int>();
            for (var i = 0; i < t.Slots; i++)
            {
                var place = i;
                if (u.Vary.FirstOrDefault(v => u.Answers.All(a => a.Values[place] == a.Numbers[v]), -1) is >= 0 and var from) { u.Fill[i] = u.Capture(from); continue; }
                var same = u.Answers.Select(a => a.Values[place]).Distinct(StringComparer.Ordinal).Count() == 1;
                // Always the same here, but not elsewhere: a question asks for what it is now, a command is answered with what it did.
                if (same && !(u.Asks && t.Specific && Elsewhere(u, t, place, pool[t.Key]))) u.Fill[i] = SimText.Escape(TrafficSecrets.Show(u.Answers[0].Values[i]));
                else state.Add(i);
            }
            foreach (var place in state) u.Fill[place] = Remember(u, t, place, state, pool);
        }
    }

    private static bool Elsewhere(Unit u, Template t, int place, List<(int Index, string[] Values)> seen)
    {
        var mine = u.Answers[0].Values;
        // Only for the same channel: another channel's level isn't this one's.
        var keys = Enumerable.Range(0, t.Slots).Where(i => i != place && u.Tx.Slots > 0 && Enumerable.Range(0, u.Tx.Slots).Any(n => u.Answers.All(a => a.Numbers[n] == a.Values[i]))).ToList();
        return seen.Any(s => s.Values[place] != mine[place] && keys.All(k => s.Values[k] == mine[k]));
    }

    private string Remember(Unit u, Template t, int place, List<int> state, Dictionary<string, List<(int Index, string[] Values)>> pool)
    {
        // Whose value it is: the numbers of the command, where the answer repeats them.
        var asked = Enumerable.Range(0, u.Tx.Slots).ToList();
        var keyAt = asked.Select(n => Enumerable.Range(0, t.Slots).FirstOrDefault(i => !state.Contains(i) && u.Answers.All(a => a.Values[i] == a.Numbers[n]), -1)).ToList();
        var shared = t.Specific && u.Vary.All(v => keyAt[v] >= 0);
        var places = shared ? keyAt.Where(k => k >= 0).Distinct().Order().ToArray() : [];
        var v = shared ? _vars.FirstOrDefault(x => x.OnlyFrom == null && x.Reply.Key == t.Key && x.Place == place) : null;
        if (v != null && !v.KeyPlaces.SequenceEqual(places)) { v = null; shared = false; places = []; }
        if (v == null)
        {
            var words = Model.Words(string.Join(' ', t.Fixed)).Concat(u.WordsIn).Where(w => w is not ("get" or "set" or "ok" or "ack" or "query" or "status" or "read" or "is" or "the")).ToHashSet(StringComparer.Ordinal);
            _vars.Add(v = new Variable { Name = NameFor(t.Fixed[place], words), Reply = t, Place = place, KeyPlaces = places, OnlyFrom = shared ? null : u, Words = words });
            if (shared) foreach (var (index, values) in pool[t.Key]) v.Seen.Add((index, string.Join('_', places.Select(p => values[p])), values[place]));
            else foreach (var a in u.Answers) v.Seen.Add((a.E.Rx[0].Index, string.Join('_', u.Vary.Select(n => a.Numbers[n])), a.Values[place]));
        }
        // {vol_{1}}: the engine fills in the capture first.
        u.OnlySeenKeys |= u.Vary.Count > 0;
        u.Reads.Add(v.Name);
        var key = shared ? string.Join('_', places.Select(p => u.Capture(asked.First(n => keyAt[n] == p)))) : string.Join('_', u.Vary.Select(u.Capture));
        return "{" + v.Ref(key) + "}";
    }

    private string NameFor(string before, HashSet<string> words)
    {
        var name = Regex.Matches(before, "[A-Za-z][A-Za-z_]*").LastOrDefault()?.Value.ToLowerInvariant() ?? words.FirstOrDefault() ?? "value";
        if (name.Length > 30) name = name[..30];
        var unique = name;
        for (var i = 2; !_names.Add(unique); i++) unique = $"{name}{(char.IsDigit(name[^1]) ? "_" : "")}{i}";
        return unique;
    }

    // ------------------------------------------------------------------ which commands change it

    private sealed record Hypothesis(Unit U, Variable V, string Key, string Value, int Matches, bool Related, int Rank, HashSet<int> Explains);

    private void FindSetters()
    {
        var commands = _units.Where(u => !u.Asks).ToList();
        var at = commands.SelectMany(u => u.All.Select(a => a.E.Tx.Index)).Order().ToArray();
        int Next(int index) => Array.BinarySearch(at, index + 1) is var i && (i < 0 ? ~i : i) is var j && j < at.Length ? at[j] : int.MaxValue;
        foreach (var v in _vars.Take(100))
        {
            var found = new List<Hypothesis>();
            var byKey = v.Seen.GroupBy(s => s.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Index).ToList(), StringComparer.Ordinal);
            var keys = v.OnlyFrom != null ? v.OnlyFrom.Vary.Count : v.KeyPlaces.Length;
            foreach (var u in commands.Where(c => c.Tx.Slots <= 6))
                foreach (var places in Choose(u.Tx.Slots, keys))
                    if (Explain(u, v, places, byKey, Next) is { } h) found.Add(h);
            // The surest first; what one command explains isn't evidence for another that happened to come along.
            var explained = new HashSet<int>();
            foreach (var h in found.OrderByDescending(h => h.Rank).ThenByDescending(h => h.Matches))
            {
                if (h.U.Sets.Any(s => s.Var == v)) continue;
                var fresh = h.Explains.Count(i => !explained.Contains(i));
                if (h.Related ? fresh == 0 : fresh < 2) continue;
                h.U.Sets.Add((v, v.Ref(h.Key), h.Value, h.Matches));
                explained.UnionWith(h.Explains);
            }
        }
    }

    private static IEnumerable<int[]> Choose(int slots, int keys)
    {
        if (keys == 0) { yield return []; yield break; }
        if (keys > 2) yield break;
        for (var a = 0; a < slots; a++)
        {
            if (keys == 1) { yield return [a]; continue; }
            for (var b = 0; b < slots; b++) if (b != a) yield return [a, b];
        }
    }

    /// <summary>What a command seems to do to a value: set it to a number in the command, to one fixed value, or change it by a step. Null when the traffic speaks against each.</summary>
    private static Hypothesis? Explain(Unit u, Variable v, int[] keyPlaces, Dictionary<string, List<(int Index, string Key, string Value)>> byKey, Func<int, int> next)
    {
        var pairs = new List<(string[] Numbers, string? Before, string After, int At, bool Sure)>();
        foreach (var (e, numbers) in u.All)
        {
            if (!byKey.TryGetValue(string.Join('_', keyPlaces.Select(p => numbers[p])), out var seen)) continue;
            var i = seen.FindIndex(s => s.Index > e.Tx.Index);
            if (i < 0) continue;
            var until = next(e.Tx.Index);
            // The last report before the next command: a device may need a moment.
            var last = i;
            while (last + 1 < seen.Count && seen[last + 1].Index < until) last++;
            pairs.Add((numbers, i > 0 ? seen[i - 1].Value : null, seen[last].Value, seen[last].Index, seen[i].Index < until));
        }
        var sure = pairs.Where(p => p.Sure).ToList();
        if (pairs.Count == 0) return null;
        var related = u.WordsIn.Any(w => v.Words.Any(x => x == w || w.Length >= 3 && x.StartsWith(w, StringComparison.Ordinal) || x.Length >= 3 && w.StartsWith(x, StringComparison.Ordinal)));
        var key = string.Join('_', keyPlaces.Select(u.Capture));
        static bool Changed((string[], string? Before, string After, int, bool) p) => p.Before != p.After;

        for (var n = 0; n < u.Tx.Slots; n++)
        {
            if (keyPlaces.Contains(n) || !u.Vary.Contains(n)) continue;
            var place = n;
            if (sure.Any(p => p.Numbers[place] != p.After)) continue;
            var hits = pairs.Where(p => p.Numbers[place] == p.After && Changed(p)).ToList();
            var different = hits.Select(p => p.After).Distinct(StringComparer.Ordinal).Count();
            if (different >= 2 || related && different >= 1) return new(u, v, key, u.Capture(n), hits.Count, true, related ? 5 : 4, hits.Select(p => p.At).ToHashSet());
        }
        if (sure.Count == 0) return null;
        if (sure.All(p => p.After == sure[0].After))
        {
            var hits = sure.Where(Changed).ToList();
            return hits.Count == 0 ? null : new(u, v, key, SimText.Escape(TrafficSecrets.Show(sure[0].After)), hits.Count, related, related ? 3 : 1, hits.Select(p => p.At).ToHashSet());
        }
        var steps = sure.Where(p => p.Before != null).Select(p => long.TryParse(p.Before, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var a) && long.TryParse(p.After, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var b) ? b - a : (long?)null).ToList();
        if (steps.Count >= 2 && steps[0] is { } step and not 0 && steps.All(s => s == step) && (related || steps.Count >= 3))
            return new(u, v, key, "{" + v.Ref(key) + "}" + (step > 0 ? "+" : "-") + Math.Abs(step).ToString(CultureInfo.InvariantCulture), steps.Count, related, 2, sure.Select(p => p.At).ToHashSet());
        return null;
    }

    // ------------------------------------------------------------------ writing it down

    private SimDef Define(out IReadOnlyList<LearnedRule> rules)
    {
        var made = new List<(LearnedRule Rule, int Order, int Length)>();
        var noAnswer = new List<string>();
        foreach (var u in _units)
        {
            if (u.Reply == null && u.Sets.Count == 0) { noAnswer.Add(SimLearner.Short(u.Sample, 60)); continue; }
            var r = Write(u);
            var letters = u.Tx.Fixed.Sum(f => f.Replace(TrafficSecrets.Mark.ToString(), "").Count(char.IsLetterOrDigit));
            made.Add((r, letters == 0 && u.Sample.Contains(TrafficSecrets.Mark) ? 3 : r.Rule.Regex ? 2 : 1, letters));
        }
        // Rules are tried in order: exact texts first, then patterns, and one that takes any text (a password) last.
        var sorted = made.OrderBy(m => m.Order).ThenByDescending(m => m.Length).Select(m => m.Rule).ToList();
        var fits = sorted.Where(r => r.Rule.Match.Length <= 500 && r.Rule.Reply.Length <= 2000).OrderByDescending(r => r.Seen).Take(SimLearner.MaxRules).ToHashSet();
        if (fits.Count < sorted.Count) Notes.Add($"{sorted.Count - fits.Count} rules were left out: there are too many, or their texts are too long.");
        rules = sorted.Where(fits.Contains).ToList();
        if (noAnswer.Count > 0) Notes.Add($"No rule for what the device didn't answer: {string.Join(", ", noAnswer.Take(8))}{(noAnswer.Count > 8 ? $" and {noAnswer.Count - 8} more" : "")}.");

        var def = new SimDef
        {
            Name = options.Name?.Trim() is { Length: > 0 } n ? n : Cut($"Learned from {log.Name}", 80), Kind = log.Kind, Com = log.Kind == "com" ? log.Target : "", Enabled = false, Rules = rules.Select(r => r.Rule).ToList()
        };
        var start = options.StateAt is { } at ? talk.Received.FirstOrDefault(m => m.T >= at)?.Index ?? int.MaxValue : 0;
        foreach (var v in _vars)
            foreach (var g in v.Seen.GroupBy(s => s.Key, StringComparer.Ordinal))
                if (def.State.Count < 500) def.State[v.Ref(g.Key)] = TrafficSecrets.Show((g.Any(s => s.Index < start) ? g.Where(s => s.Index < start).MaxBy(s => s.Index) : g.MinBy(s => s.Index)).Value);
        var free = _vars.Where(v => v.Seen.GroupBy(s => s.Key).Any(g => g.Select(s => s.Value).Distinct().Skip(1).Any()) && !_units.Any(u => u.Sets.Any(s => s.Var == v))).Select(v => v.Name).ToList();
        if (free.Count > 0) Notes.Add($"No command was found that changes {string.Join(", ", free.Take(6))}, though {(free.Count == 1 ? "it" : "they")} changed. The simulator keeps the first value; set it by hand or add a rule.");
        ByItself(def);
        return def;
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    private LearnedRule Write(Unit u)
    {
        var regex = u.Vary.Count > 0 || u.Sample.Contains(TrafficSecrets.Mark);
        var match = new StringBuilder();
        if (!regex) match.Append(SimText.Escape(u.Sample));
        else
            for (var i = 0; i < u.Tx.Fixed.Count; i++)
            {
                match.Append(Pattern(u.Tx.Fixed[i], i == u.Tx.Fixed.Count - 1));
                if (i == u.Tx.Slots) continue;
                var place = i;
                match.Append(!u.Vary.Contains(i) ? Pattern(u.All[0].Numbers[i], false)
                    // Which channels there are is known, not what the others would say.
                    : u.OnlySeenKeys ? "(" + string.Join('|', u.Answers.Select(a => a.Numbers[place]).Distinct(StringComparer.Ordinal).OrderByDescending(x => x.Length).ThenBy(x => x, StringComparer.Ordinal).Select(x => Pattern(x, false))) + ")"
                    : u.All.All(a => a.Numbers[place].All(char.IsAsciiDigit)) ? @"(\d+)" : @"(-?\d+(?:\.\d+)?)");
            }

        var reply = new StringBuilder();
        for (var i = 0; i < (u.Reply?.Fixed.Count ?? 0); i++)
        {
            reply.Append(SimText.Escape(TrafficSecrets.Show(u.Reply!.Fixed[i])));
            if (i < u.Reply.Slots) reply.Append(u.Fill[i]);
        }
        var delay = u.Reply == null ? null : talk.Delay(u.Answers.Select(a => a.E));
        var rule = new SimRule
        {
            Name = Cut(Regex.Replace(TrafficSecrets.Show(string.Join('#', u.Tx.Fixed)), @"[^\x20-\x7E]+", " ").Trim(), 80), Match = match.ToString(), Regex = regex, Reply = reply.ToString(), DelayMs = delay ?? 0,
            Set = u.Sets.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal)
        };

        var (seen, agreed) = (u.All.Count, u.Reply == null ? u.All.Count - u.Answered : u.Answers.Count);
        var guessed = u.Answers.Count > 0 && u.Answers.All(a => a.E.Guessed);
        var weakSet = u.Sets.Any(s => s.Seen < 2);
        var why = new List<string> { $"Sent {Times(seen)}; {(u.Reply == null ? "the device never answered it" : agreed == seen ? (seen == 1 ? "answered like this" : "always answered like this") : $"answered like this {Times(agreed)}")}." };
        if (u.Vary.Count > 0) why.Add($"{u.All.Select(a => a.E.Tx.Text).Distinct().Count()} different numbers were seen{(u.OnlySeenKeys ? "; only those are answered" : "")}.");
        if (u.Reads.Count > 0) why.Add($"Reports {string.Join(", ", u.Reads.Distinct())}.");
        foreach (var s in u.Sets) why.Add($"{s.Var.Name} changed to match after it {Times(s.Seen)}.");
        if (guessed) why.Add("Other commands were waiting for an answer at the same time, so this may be the answer to one of those.");
        var sure = agreed >= seen * 0.9;
        var confidence = guessed || !sure && agreed < seen * 0.6 || seen == 1 ? LearnedRule.Low : sure && seen >= 3 && !weakSet && (u.Vary.Count == 0 || u.All.Select(a => a.E.Tx.Text).Distinct().Count() >= 3) ? LearnedRule.High : LearnedRule.Medium;
        var examples = (u.Answers.Count > 0 ? u.Answers.Select(a => a.E) : u.All.Select(a => a.E)).DistinctBy(e => e.Tx.Text + "\0" + e.Reply).Take(3).Select(e => $"{SimLearner.Short(e.Tx.Text)} → {(e.Rx.Count == 0 ? "nothing" : SimLearner.Short(e.Reply))}").ToList();
        return new LearnedRule(rule, confidence, seen, agreed, string.Join(" ", why), examples, u.Every);
    }

    private static string Times(int n) => n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";

    /// <summary>Text as a regular expression that matches it. A password matches anything.</summary>
    internal static string Pattern(string s, bool last)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            sb.Append(c switch
            {
                TrafficSecrets.Mark => last && i == s.Length - 1 ? @"[^\r\n]+" : @"[^\r\n]+?",
                '\r' => @"\r", '\n' => @"\n", '\t' => @"\t",
                '\\' or '*' or '+' or '?' or '|' or '{' or '}' or '[' or ']' or '(' or ')' or '^' or '$' or '.' => "\\" + c,
                < ' ' or > '~' => $"\\x{(int)c & 0xFF:X2}",
                _ => c.ToString()
            });
        }
        return sb.ToString();
    }

    /// <summary>What the device sent without being asked: a greeting, a message at an even pace, or neither.</summary>
    private void ByItself(SimDef def)
    {
        var rest = talk.Spontaneous.ToList();
        // The first thing on a new connection, before any command.
        if (log.Kind == "tcp")
        {
            var firstTx = talk.Exchanges.GroupBy(e => e.Tx.Connection).ToDictionary(g => g.Key, g => g.Min(e => e.Tx.Index));
            var hello = rest.GroupBy(m => m.Connection).Select(g => (g.Key, Text: g.Where(m => m.Index < firstTx.GetValueOrDefault(g.Key, int.MaxValue)).Take(5).ToList())).Where(g => g.Text.Count > 0).ToList();
            if (hello.GroupBy(h => string.Concat(h.Text.Select(m => m.Text)), StringComparer.Ordinal).OrderByDescending(g => g.Count()).FirstOrDefault() is { } usual && usual.Count() * 2 >= talk.Connections)
            {
                def.OnConnect = usual.First().Text.Select(m => SimText.Escape(TrafficSecrets.Show(m.Text))).ToList();
                rest = rest.Except(usual.SelectMany(h => h.Text)).ToList();
            }
        }
        var odd = 0;
        foreach (var g in rest.GroupBy(m => m.Shape, StringComparer.Ordinal))
        {
            if (def.Unsolicited.Count < 20 && talk.Even(g.Select(m => m.T).ToList()) is { } every && every * 1000 is >= 50 and <= 3_600_000)
            {
                var v = _vars.FirstOrDefault(x => x.OnlyFrom == null && x.KeyPlaces.Length == 0 && x.Reply.Key == g.Key);
                var text = g.Last().Text;
                if (v != null && v.Reply.Slots == 1) text = SimText.Escape(v.Reply.Fixed[0]) + "{" + v.Name + "}" + SimText.Escape(v.Reply.Fixed[1]); else text = SimText.Escape(TrafficSecrets.Show(text));
                def.Unsolicited.Add(new SimTimer { Name = Cut(SimLearner.Short(text, 60), 80), EveryMs = (int)(every * 1000), Text = text });
            }
            else odd += g.Count();
        }
        if (odd > 0) Notes.Add($"The device sent {odd} {(odd == 1 ? "message" : "messages")} by itself at no fixed pace. {(odd == 1 ? "It isn't" : "They aren't")} in the simulator.");
    }
}
