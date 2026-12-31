using System.Globalization;
using OpenVP.Core.Fuzzing;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.RoomAccess;

/// <summary>The touch panels of a room's program, as the features that let somebody else use them for a while see them.</summary>
public static class RoomPanels
{
    public static IReadOnlyList<JoinDevice> Of(ProgramSlot slot) => slot.Devices.Where(d => DeviceKinds.Classify(d.Type) == DeviceClass.Panel).OrderBy(d => d.IpId).ToList();

    /// <summary>Whether the panel itself is connected. Somebody with a share link, a test's panel and a simulator aren't the panel.</summary>
    public static bool Connected(JoinDevice d) => d.Connections.Any(c =>
        c.GetDetail(DeviceConnection.SharedLink) == null && c.Transport is not ("Internal" or TestPanel.Transport) && !c.Transport.StartsWith("Simulated", StringComparison.Ordinal));

    /// <summary>What people call it: its confirmed name in the room model, else "Touch panel", numbered when there are more.</summary>
    public static string NameOf(ProgramSlot slot, RoomModels rooms, uint ipId)
    {
        var named = rooms.Get(slot.Number)?.DeviceList.FirstOrDefault(d => d.Origin.Confirmed && d.Kind == RoomKinds.TouchPanel
            && uint.TryParse(d.Connection?.IpId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id == ipId);
        if (!string.IsNullOrWhiteSpace(named?.Name)) return named.Name;
        var all = Of(slot);
        var at = all.TakeWhile(d => d.IpId != ipId).Count();
        return all.Count < 2 || at == all.Count ? "Touch panel" : $"Touch panel {at + 1}";
    }
}

/// <summary>Why it can't be done now, in words for the person who asked.</summary>
public sealed class RoomAccessException(string message, int status = 409) : Exception(message)
{
    public int Status { get; } = status;
}
