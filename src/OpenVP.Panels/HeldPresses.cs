using OpenVP.Core;

namespace OpenVP.Panels;

/// <summary>
/// The buttons one client holds down. When it goes away while other panels of the same IP ID stay connected (a share link that ended in the middle of a press), they are let go
/// here, so a volume button doesn't stay pressed. When it was the last client, <see cref="JoinDevice"/> has let go of everything already.
/// </summary>
internal sealed class HeldPresses
{
    private readonly HashSet<JoinKey> _down = new();

    public void Note(JoinKey key, object value)
    {
        if (key.Kind != SigKind.Digital) return;
        lock (_down) { if (value is true) _down.Add(key); else _down.Remove(key); }
    }

    public void Release(JoinDevice device)
    {
        JoinKey[] down;
        lock (_down) { down = _down.ToArray(); _down.Clear(); }
        foreach (var k in down) device.ReceiveInput(k, false, InputSource.Device);
    }
}
