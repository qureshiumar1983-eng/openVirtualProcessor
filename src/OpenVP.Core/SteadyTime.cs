using System.Diagnostics;

namespace OpenVP.Core;

/// <summary>
/// Time for limits such as "three times a day". The computer's clock can be wrong and then be set, forwards or backwards, so how long ago something was is measured by a
/// clock that only runs; the computer's clock is asked once, for what happened before OpenVP started.
/// </summary>
/// <param name="uptime">How long it has been running. Null: the computer's own steady clock, or, when a test gives a <paramref name="clock"/>, that one.</param>
public sealed class SteadyTime(Func<DateTimeOffset>? clock = null, Func<TimeSpan>? uptime = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<TimeSpan> _up = uptime ?? Up(clock);

    private static Func<TimeSpan> Up(Func<DateTimeOffset>? clock)
    {
        if (clock != null) { var began = clock(); return () => clock() - began; }
        var stamp = Stopwatch.GetTimestamp();
        return () => Stopwatch.GetElapsedTime(stamp);
    }

    /// <summary>What the computer's clock says.</summary>
    public DateTimeOffset Now => _clock();
    public TimeSpan Uptime => _up();
}

/// <summary>When something happened. Its age is right even if the computer's clock is set meanwhile.</summary>
public sealed class SteadyMark
{
    private readonly SteadyTime _time;
    private TimeSpan _at;

    /// <param name="when">By the computer's clock, for something read from a file; null is now. A time in the future can't be right, so it counts as now.</param>
    public SteadyMark(SteadyTime time, DateTimeOffset? when = null)
    {
        _time = time;
        var age = when is { } w ? time.Now - w : TimeSpan.Zero;
        _at = time.Uptime - (age > TimeSpan.Zero ? age : TimeSpan.Zero);
    }

    /// <summary>Never negative.</summary>
    public TimeSpan Age { get { var up = _time.Uptime; if (up < _at) _at = up; return up - _at; } }
    /// <summary>By the computer's clock as it is set now: what belongs in a file.</summary>
    public DateTimeOffset When => _time.Now - Age;
}
