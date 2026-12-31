using System.Diagnostics;

namespace OpenVP.Core;

/// <summary>
/// When a slot's program last sent a device something out of the ordinary: a command, not the question it asks every few seconds. A text that goes to the same place again and again
/// at about the same distance is taken for such a question; everything else, the first two times included, is something the room is being used for, as far as anybody can tell.
/// Bounded, and quick enough for the program's own threads. Thread-safe.
/// </summary>
public sealed class ProgramTalk(Func<TimeSpan>? uptime = null)
{
    private const int MaxTargets = 200, MaxTexts = 64;
    private sealed class Text { public TimeSpan Last; public TimeSpan? Every; }
    private sealed class Target { public TimeSpan? Fresh; public readonly Dictionary<int, Text> Texts = new(); }

    private readonly long _began = Stopwatch.GetTimestamp();
    private readonly object _gate = new();
    private readonly Dictionary<string, Target> _targets = new(StringComparer.OrdinalIgnoreCase);
    private TimeSpan Now => uptime?.Invoke() ?? Stopwatch.GetElapsedTime(_began);

    /// <summary>The program sent this to a port or an address.</summary>
    internal void Sent(string target, string text)
    {
        var key = text.GetHashCode();
        lock (_gate)
        {
            var now = Now;
            if (!_targets.TryGetValue(target, out var t))
            {
                if (_targets.Count >= MaxTargets) _targets.Remove(_targets.MinBy(x => x.Value.Fresh ?? TimeSpan.Zero).Key);
                _targets[target] = t = new Target();
            }
            if (!t.Texts.TryGetValue(key, out var x))
            {
                if (t.Texts.Count >= MaxTexts) t.Texts.Remove(t.Texts.MinBy(y => y.Value.Last).Key);
                t.Texts[key] = new Text { Last = now };
                t.Fresh = now;
                return;
            }
            var gap = now - x.Last;
            if (x.Every is not { } every || gap < every * 0.5 || gap > every * 2) t.Fresh = now;
            (x.Last, x.Every) = (now, gap);
        }
    }

    /// <summary>Where the program last sent something out of the ordinary, and how long ago; null when it hasn't.</summary>
    /// <param name="except">Places that don't count.</param>
    public (string Target, TimeSpan Ago)? Last(Func<string, bool>? except = null)
    {
        lock (_gate)
        {
            var last = _targets.Where(t => t.Value.Fresh != null && except?.Invoke(t.Key) != true).OrderByDescending(t => t.Value.Fresh).FirstOrDefault();
            return last.Value?.Fresh is { } f ? (last.Key, Now - f) : null;
        }
    }
}
