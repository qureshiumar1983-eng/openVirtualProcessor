using System.Globalization;
using System.Text.RegularExpressions;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Testing;

/// <summary>What counts as the same.</summary>
public sealed record CompareOptions
{
    public const int DefaultToleranceMs = 500, MaxToleranceMs = 10_000, MaxIgnore = 100;

    /// <summary>The same change, this much earlier or later in relation to the input before it, is no difference.</summary>
    public int ToleranceMs { get; init; } = DefaultToleranceMs;
    /// <summary>Analog values that are this close are the same.</summary>
    public int AnalogTolerance { get; init; }
    /// <summary>What isn't compared: names with <c>*</c> and <c>?</c>, optionally after <c>signal:</c>, <c>port:</c>, <c>panel:</c> or <c>page:</c>.</summary>
    public IReadOnlyList<string> Ignore { get; init; } = [];

    /// <exception cref="ArgumentException">Something is out of range.</exception>
    public void Validate()
    {
        if (ToleranceMs is < 0 or > MaxToleranceMs) throw new ArgumentException($"The time tolerance is 0 to {MaxToleranceMs} ms.");
        if (AnalogTolerance is < 0 or > 65535) throw new ArgumentException("The analog tolerance is 0 to 65535.");
        if (Ignore.Count > MaxIgnore || Ignore.Any(i => string.IsNullOrWhiteSpace(i) || i.Length > 200)) throw new ArgumentException($"At most {MaxIgnore} names to ignore, each at most 200 characters.");
    }
}

/// <summary>One thing the two sides did differently.</summary>
/// <param name="Kind"><c>signal</c>, <c>port</c> (what the program sent), <c>panel</c> (a join to a panel or EISC) or <c>page</c>.</param>
/// <param name="What"><c>onlyA</c>, <c>onlyB</c>, <c>value</c> or <c>timing</c>.</param>
/// <param name="AtMs">When, in A's time from the start of the program.</param>
/// <param name="DeltaMs">For <c>timing</c>: how much later B is.</param>
/// <param name="After">The input it came after.</param>
/// <param name="Symbol">The symbol that made the change, as the debugger names it.</param>
public sealed record SideDifference(string Kind, string Name, string What, long AtMs, string? A, string? B, long? DeltaMs, string? After, string? Symbol, string Text);

/// <summary>How two captures compare. <see cref="Differences"/> are in the order they happened, at most <see cref="MaxListed"/>; <see cref="Total"/> counts all.</summary>
public sealed record SideComparison(int Total, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<SideDifference> Differences, int Compared,
    int SignalsOnlyInA, int SignalsOnlyInB, IReadOnlyList<string> OnlyInA, IReadOnlyList<string> OnlyInB, IReadOnlyList<string> Notes)
{
    public const int MaxListed = 200, MaxNames = 50;
    public SideDifference? First => Differences.Count > 0 ? Differences[0] : null;
}

/// <summary>
/// Compares what two programs did with the same inputs. Times are measured from the input before, because a suite goes on as soon as it sees what it waits for: a program
/// that answers faster gets its next press sooner. Each thing's changes are then lined up by <see cref="TraceCompare"/>.
/// </summary>
public static class SideBySideCompare
{
    public static SideComparison Compare(RunCapture a, RunCapture b, CompareOptions options)
    {
        var anchors = Align(a.Inputs, b.Inputs);
        double ToA(double t)
        {
            var i = anchors.FindLastIndex(x => x.B <= t);
            return Math.Max(0, i < 0 ? t : t - anchors[i].B + anchors[i].A);
        }

        var ignore = options.Ignore.Select(Pattern).ToList();
        var seen = new Dictionary<(string, string), bool>();
        bool Wanted(RunEvent e)
        {
            if (seen.TryGetValue((e.Kind, e.Name), out var w)) return w;
            return seen[(e.Kind, e.Name)] = (e.Kind != RunCapture.Signal || a.Signals.Contains(e.Name) && b.Signals.Contains(e.Name)) && !ignore.Any(p => (p.Kind == null || p.Kind == e.Kind) && p.Name.IsMatch(e.Name));
        }

        // Both sides start with the same row, so that TraceCompare, which measures from the first, measures from the same moment.
        static TraceRow Row(double t, RunEvent? e, int n) => new(DateTimeOffset.UnixEpoch.AddMilliseconds(t), e == null ? "\0" : e.Kind + "\0" + e.Name, e?.Analog == true ? "Analog" : "Serial", e?.Value ?? "", "", e?.Symbol, Chain: n);
        var rowsA = new List<TraceRow> { Row(0, null, 0) };
        var rowsB = new List<TraceRow> { Row(0, null, 0) };
        foreach (var e in a.Events) if (Wanted(e)) rowsA.Add(Row(e.T, e, rowsA.Count));
        foreach (var e in b.Events) if (Wanted(e)) rowsB.Add(Row(ToA(e.T), e, rowsB.Count));

        // What a side does just before the end the other may do just after it.
        var end = Math.Min(a.EndMs, ToA(b.EndMs)) - options.ToleranceMs;
        // The same bytes in other pieces are the same command.
        static Dictionary<string, string> Sent(List<TraceRow> rows) => rows.Where(r => r.Signal.StartsWith(RunCapture.Port, StringComparison.Ordinal)).GroupBy(r => r.Signal).ToDictionary(g => g.Key, g => string.Concat(g.Select(r => r.ValueText)));
        var (sentA, sentB) = (Sent(rowsA), Sent(rowsB));

        bool Counts(TraceDiff d)
        {
            if (d.Kind == "timing") return true;
            if (d.OffsetMs > end) return false;
            if (d.A != null && d.B != null && d.A.Kind == "Analog" && Number(d.A) is { } x && Number(d.B) is { } y && Math.Abs(x - y) <= options.AnalogTolerance) return false;
            return !(sentA.TryGetValue(d.Signal, out var sa) && sentB.TryGetValue(d.Signal, out var sb) && sa == sb);
        }
        var all = TraceCompare.Compare(rowsA, rowsB, options.ToleranceMs, int.MaxValue).Diffs.Where(Counts).OrderBy(d => d.OffsetMs).ThenBy(d => d.A?.Chain ?? d.B!.Chain).ToList();

        var secrets = a.Secrets.Concat(b.Secrets).ToHashSet(StringComparer.Ordinal);
        foreach (var e in a.Events.Concat(b.Events)) if (SecretWords.IsName(e.Name)) SecretWords.Add(secrets, e.Value);
        var listed = all.Take(SideComparison.MaxListed).Select(d => Describe(d, a.Inputs, secrets)).ToList();

        var notes = a.Notes.Concat(b.Notes).Distinct().ToList();
        if (a.Truncated || b.Truncated) notes.Add($"There was more than is kept, so only the first {end / 1000:0} seconds were compared.");
        if (a.Inputs.Count == 0 && b.Inputs.Count == 0 || a.Inputs.Concat(b.Inputs).All(i => i.Text == RunCapture.Started)) notes.Add("Nothing was pressed or changed, so only what the programs do by themselves was compared.");
        else if (anchors.Count < Math.Max(a.Inputs.Count, b.Inputs.Count)) notes.Add("The two didn't get all the same inputs: a test that fails skips the rest of its steps. Differences after that may only follow from it.");
        List<string> Only(IReadOnlySet<string> x, IReadOnlySet<string> y) => x.Except(y).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var (onlyA, onlyB) = (Only(a.Signals, b.Signals), Only(b.Signals, a.Signals));
        return new SideComparison(all.Count, all.GroupBy(d => KindOf(d.Signal)).ToDictionary(g => g.Key, g => g.Count()), listed, Math.Max(rowsA.Count, rowsB.Count) - 1,
            onlyA.Count, onlyB.Count, onlyA.Take(SideComparison.MaxNames).ToList(), onlyB.Take(SideComparison.MaxNames).ToList(), notes);
    }

    private static string KindOf(string key) => key[..key.IndexOf('\0')];
    private static long? Number(TraceRow r) => long.TryParse(r.ValueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static (string? Kind, Regex Name) Pattern(string text)
    {
        text = text.Trim();
        string? kind = null;
        foreach (var k in new[] { RunCapture.Signal, RunCapture.Port, RunCapture.Panel, RunCapture.Page })
            if (text.StartsWith(k + ":", StringComparison.OrdinalIgnoreCase)) { kind = k; text = text[(k.Length + 1)..].Trim(); break; }
        return (kind, new Regex("^" + Regex.Escape(text).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking));
    }

    /// <summary>The inputs both got, in order (a longest common subsequence), with their times.</summary>
    private static List<(double A, double B)> Align(IReadOnlyList<RunInput> a, IReadOnlyList<RunInput> b)
    {
        var res = new List<(double, double)>();
        // Nearly always they are the same: only what is left after the common beginning needs lining up.
        var n = 0;
        while (n < a.Count && n < b.Count && a[n].Text == b[n].Text) { res.Add((a[n].T, b[n].T)); n++; }
        int ra = a.Count - n, rb = b.Count - n;
        if (ra == 0 || rb == 0 || (long)ra * rb > 4_000_000) return res;
        var len = new int[ra + 1, rb + 1];
        for (var i = ra - 1; i >= 0; i--)
            for (var j = rb - 1; j >= 0; j--)
                len[i, j] = a[n + i].Text == b[n + j].Text ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        for (int x = 0, y = 0; x < ra && y < rb;)
        {
            if (a[n + x].Text == b[n + y].Text) { res.Add((a[n + x].T, b[n + y].T)); x++; y++; }
            else if (len[x + 1, y] >= len[x, y + 1]) x++;
            else y++;
        }
        return res;
    }

    // ------------------------------------------------------------------ in words

    private static SideDifference Describe(TraceDiff d, IReadOnlyList<RunInput> inputs, IReadOnlySet<string> secrets)
    {
        var kind = KindOf(d.Signal);
        var name = d.Signal[(kind.Length + 1)..];
        string? Show(TraceRow? r) => r == null ? null : SecretWords.IsName(name) ? SecretWords.Hidden : SecretWords.Clean(kind is RunCapture.Page ? r.ValueText : SimText.Escape(r.ValueText), secrets, 200);
        var (a, b) = (Show(d.A), Show(d.B));
        var input = inputs.LastOrDefault(i => i.T <= d.OffsetMs);
        var after = input == null ? null : SecretWords.IsName(input.Text) ? input.Text.Split(" = ")[0] : SecretWords.Clean(input.Text, secrets, 120);
        var wait = input == null ? d.OffsetMs : d.OffsetMs - input.T;
        var time = (wait < 1000 ? $"{wait:0} ms" : $"{wait / 1000:0.0} s") + (after == null ? " after the start" : $" after {after}");
        string Did(string? v) => kind switch
        {
            RunCapture.Port => $"“{v}” is sent to {name}", RunCapture.Page => $"the panel {name} shows {v}",
            _ => d.A?.Kind == "Analog" || d.B?.Kind == "Analog" || v is "0" or "1" ? $"{name} becomes {v}" : $"{name} becomes “{v}”"
        };
        var text = d.Kind switch
        {
            "onlyA" => $"{Did(a)} in A, not in B", "onlyB" => $"{Did(b)} in B, not in A",
            "timing" => $"{Did(a)} in both, but {Math.Abs(d.DeltaMs ?? 0):0} ms {(d.DeltaMs >= 0 ? "later" : "earlier")} in B",
            _ => $"in A {Did(a)}, in B {Did(b)}"
        };
        return new SideDifference(kind, name, d.Kind, (long)d.OffsetMs, a, b, d.DeltaMs is { } ms ? (long)ms : null, after, d.A?.Symbol ?? d.B?.Symbol, $"{(text.StartsWith(name, StringComparison.Ordinal) ? text : char.ToUpperInvariant(text[0]) + text[1..])} ({time}).");
    }
}
