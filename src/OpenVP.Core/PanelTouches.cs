using System.Diagnostics;

namespace OpenVP.Core;

/// <summary>One touch of a panel: when, on which IP ID (the program's) and which join.</summary>
public sealed record PanelTouch(DateTimeOffset Time, uint IpId, string DeviceType, JoinKey Join)
{
    public override string ToString() => $"IP ID {IpId:X2} {Join}";
}

/// <summary>
/// When a panel in this slot was last used by a person. A touch is any changed input (a press, its release, a slider level, text) that comes
/// in through a panel's connection (browser or CIP) or the panel-press tools. Not touches: a test suite's own steps, signals forced in the
/// debugger, EISC traffic, what a device reports about itself (a DM-NVX, a simulated device) and the release OpenVP sends when a panel
/// disconnects. Belongs to the slot, so a reload doesn't forget it; it isn't saved, so after OpenVP starts the slot counts as in use from
/// that moment. Costs one small object per touch. Thread-safe.
/// </summary>
public sealed class PanelTouches
{
    private sealed record Mark(PanelTouch Touch, long Stamp);

    private readonly long _startStamp = Stopwatch.GetTimestamp();
    private volatile Mark? _last;

    /// <summary>When OpenVP began watching this slot; nothing is known about touches before it.</summary>
    public DateTimeOffset WatchingSince { get; } = DateTimeOffset.Now;

    /// <summary>The latest touch, or null when there was none since <see cref="WatchingSince"/>.</summary>
    public PanelTouch? Last => _last?.Touch;

    /// <summary>How long no panel has been touched: since the last touch, else since <see cref="WatchingSince"/>. Not affected by changes to the computer's clock.</summary>
    public TimeSpan IdleFor => Stopwatch.GetElapsedTime(_last?.Stamp ?? _startStamp);

    /// <summary>Raised for every touch, on the panel's own thread: handlers must be quick and must not throw.</summary>
    public event Action<PanelTouch>? Touched;

    internal void OnInput(JoinDevice device, JoinKey key)
    {
        // Another processor or an NVX endpoint connects the way a panel does, but nobody is touching it.
        if (device.UsesComponents || device.Type == "EISC") return;
        var t = new PanelTouch(DateTimeOffset.Now, device.IpId, device.Type, key);
        _last = new Mark(t, Stopwatch.GetTimestamp());
        Touched?.Invoke(t);
    }
}
