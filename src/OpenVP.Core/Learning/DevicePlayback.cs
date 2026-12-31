using System.Text.RegularExpressions;

namespace OpenVP.Core.Learning;

/// <summary>A simulator that does again what a device did in one stretch of its traffic, and otherwise what was learned from all of it.</summary>
/// <param name="Says">What the device sent by itself in that stretch, by its time in the log.</param>
/// <param name="PlayedBack">Commands whose recorded answers are played one after another, because no rule explains them (also: no answer).</param>
public sealed record DevicePlayback(SimDef Simulator, IReadOnlyList<(double T, string Text)> Says, int PlayedBack)
{
    public const int MaxPlayedBack = 40;

    /// <param name="from">Where the stretch begins; what came before is only learned from.</param>
    public static DevicePlayback Of(TrafficLog log, double from, string name, IReadOnlyCollection<string>? secrets = null)
    {
        var o = new LearnOptions { Name = name, HoldBack = false, Secrets = secrets ?? [], StateAt = from }.Validated();
        var talk = Conversation.Of(log, o);
        var def = new ModelBuilder(talk, log, o).Build().Def;
        def.Enabled = true;
        var run = talk.After(from);
        var done = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 5 && done.Count < MaxPlayedBack; round++)
        {
            var wrong = new HashSet<string>(StringComparer.Ordinal);
            SimLearner.Try(def, run, _ => true, null, (e, right) => { if (!right) wrong.Add(e.Tx.Text); });
            wrong.ExceptWith(done);
            if (wrong.Count == 0) break;
            foreach (var text in wrong.OrderBy(t => t.Length).Take(MaxPlayedBack - done.Count)) // the longest ends up first
            {
                done.Add(text);
                Insert(def, text, run.Exchanges.Where(e => e.Tx.Text == text).Take(SimRule.MaxFirst).Select(e => e.Rx.Count == 0 ? new SimReply(null) : new SimReply(SimText.Escape(TrafficSecrets.Show(e.Reply)), run.Delay([e]) ?? 0)).ToList());
            }
        }
        return new DevicePlayback(def, run.Spontaneous.Select(m => (m.T, TrafficSecrets.Show(m.Text))).ToList(), done.Count);
    }

    private static void Insert(SimDef def, string text, List<SimReply> first)
    {
        var plain = TrafficSecrets.Show(text);
        var secret = text.Contains(TrafficSecrets.Mark);
        var (at, match) = (-1, (Match?)null);
        for (var i = 0; i < def.Rules.Count && at < 0; i++)
        {
            var r = def.Rules[i];
            if (r.Regex ? Regex.Match(plain, r.Match, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)) is { Success: true, Index: 0 } m && (match = m) != null : plain.StartsWith(SimText.Unescape(r.Match), StringComparison.Ordinal)) at = i;
        }
        // When the recording has been played the rule goes on as before; a device that was silent at the end stays silent.
        var then = at >= 0 && first[^1].Text != null ? def.Rules[at] : null;
        string Filled(string s) => match == null ? s : Regex.Replace(s, @"\{(\d+)\}", x => int.Parse(x.Groups[1].Value) is var n && n < match.Groups.Count ? SimText.Escape(match.Groups[n].Value) : x.Value);
        var rule = new SimRule
        {
            Name = SimLearner.Short(text, 60), Match = secret ? ModelBuilder.Pattern(text, true) : SimText.Escape(text), Regex = secret, First = first,
            Reply = then == null ? "" : Filled(then.Reply), DelayMs = then?.DelayMs ?? 0, Set = then?.Set.ToDictionary(s => Filled(s.Key), s => Filled(s.Value)) ?? []
        };
        // A rule that takes any text (a password) mustn't get in front of the others.
        def.Rules.Insert(secret && at >= 0 ? at : 0, rule);
    }
}
