namespace OpenVP.Core.Fuzzing;

/// <summary>Makes a failing list shorter: leaves out bigger and then smaller pieces as long as it still fails, then simplifies what is left.</summary>
public static class Shrinker
{
    /// <param name="fails">Whether a list still fails the same way. Asked at most <paramref name="tries"/> times.</param>
    /// <param name="simpler">Simpler forms of one item to try, simplest first.</param>
    public static List<T> Shrink<T>(IReadOnlyList<T> failing, Func<IReadOnlyList<T>, bool> fails, int tries, Func<T, IEnumerable<T>>? simpler = null)
    {
        var best = failing.ToList();
        bool Try(List<T> candidate)
        {
            if (tries <= 0) return false;
            tries--;
            if (!fails(candidate)) return false;
            best = candidate;
            return true;
        }
        var size = best.Count / 2;
        while (size > 0 && tries > 0)
        {
            var cut = false;
            // From the end: what fails is usually set up late, and a cut there leaves the earlier places as they are.
            for (var end = best.Count; end > 0 && tries > 0; end -= size)
            {
                var from = Math.Max(0, end - size);
                if (end > best.Count) continue;
                cut |= Try([.. best.Take(from), .. best.Skip(end)]);
            }
            if (size == 1 && !cut) break;
            size = size == 1 ? 1 : size / 2;
        }
        if (simpler == null) return best;
        for (var i = 0; i < best.Count; i++)
            foreach (var s in simpler(best[i]))
            {
                if (EqualityComparer<T>.Default.Equals(s, best[i])) continue;
                var copy = best.ToList();
                copy[i] = s;
                if (Try(copy)) break;
            }
        return best;
    }
}
