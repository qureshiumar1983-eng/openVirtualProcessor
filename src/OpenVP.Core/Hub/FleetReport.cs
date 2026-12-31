using System.Text.Json;
using OpenVP.Core.Ops;
using OpenVP.Core.Setup;

namespace OpenVP.Core.Hub;

/// <summary>A device in a room as a site reports it. No address, no port and nothing of what is sent.</summary>
/// <param name="State"><c>answering</c>, <c>notAnswering</c> or <c>unknown</c>.</param>
/// <param name="Since">When it stopped answering.</param>
/// <param name="Failures">How often it stopped answering in the last 30 days, as far as the site's alert history goes.</param>
public sealed record FleetDevice(string Name, string State, string? Kind = null, string? Maker = null, string? Model = null, DateTimeOffset? Since = null, int Failures = 0)
{
    public const string Answering = "answering", NotAnswering = "notAnswering", Unknown = "unknown";
}

/// <summary>One program slot, which is one room, as a site reports it.</summary>
/// <param name="ProgramId">The first characters of the program file's SHA-256: the same at two sites means the same file.</param>
/// <param name="State">The slot's state: Running, Stopped, Error, …</param>
/// <param name="Status">The room checks' result as it counts now (<see cref="RoomHealth"/>): green, amber or red.</param>
/// <param name="Reason">Why, in plain words, without signal names or the text of steps.</param>
/// <param name="LastChecked">When a check last got a result.</param>
/// <param name="Lacks">What the setup audit says is missing, by the ids of <see cref="SetupTopic"/>; null from a site that doesn't say.</param>
public sealed record FleetRoom(int Slot, string? Name, string? Program, string? ProgramId, string State, string Status, string Reason, DateTimeOffset? LastChecked,
    IReadOnlyList<FleetDevice>? Devices = null, IReadOnlyList<string>? Lacks = null);

/// <summary>
/// The short health summary a site sends over its hub link (docs/fleet-health.md). <see cref="V"/> only goes up when an older hub would misread it; new fields don't
/// need that. Older hubs ignore the message, and older sites never send it.
/// </summary>
/// <param name="Lacks">What OpenVP itself lacks at the site, such as backups; null from a site that doesn't say.</param>
public sealed record FleetReport(int V, IReadOnlyList<FleetRoom>? Rooms, IReadOnlyList<string>? Lacks = null)
{
    public const int Version = 1, MaxRooms = 100, MaxDevicesPerRoom = 100, MaxDevices = 500, MaxName = 100, MaxReason = 300;

    /// <summary>
    /// Reads what a site sent. Everything in it is that site's word: texts are cut and lose their control characters, and values this version doesn't know become "unknown".
    /// Throws <see cref="InvalidDataException"/> when it can't be read and <see cref="NotSupportedException"/> when it is from a newer version.
    /// </summary>
    public static FleetReport Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version)) throw new InvalidDataException("no version");
        if (version != Version) throw new NotSupportedException("version " + version);
        FleetReport r;
        try { r = body.Deserialize<FleetReport>(HubLink.Json) ?? throw new InvalidDataException("empty"); }
        catch (JsonException e) { throw new InvalidDataException(e.Message); }
        return r.Clean();
    }

    internal FleetReport Clean()
    {
        var left = MaxDevices;
        var rooms = new List<FleetRoom>();
        foreach (var r in (Rooms ?? []).Where(r => r != null).DistinctBy(r => r.Slot).Take(MaxRooms))
        {
            var devices = (r.Devices ?? []).Where(d => d != null).Take(Math.Min(MaxDevicesPerRoom, left)).Select(d => new FleetDevice(Text(d.Name, MaxName) ?? "A device",
                d.State is FleetDevice.Answering or FleetDevice.NotAnswering ? d.State : FleetDevice.Unknown, Text(d.Kind, 40), Text(d.Maker, MaxName), Text(d.Model, MaxName), d.Since, Math.Clamp(d.Failures, 0, 9999))).ToList();
            left -= devices.Count;
            rooms.Add(new FleetRoom(r.Slot, Text(r.Name, MaxName), Text(r.Program, MaxName), Text(r.ProgramId, 64), Text(r.State, 20) ?? "", r.Status is RoomHealth.Green or RoomHealth.Red ? r.Status : RoomHealth.Amber,
                Text(r.Reason, MaxReason) ?? "", r.LastChecked, devices.Count == 0 ? null : devices, Known(r.Lacks, false)));
        }
        return new FleetReport(Version, rooms, Known(Lacks, true));
    }

    /// <summary>Only names this version knows: the words for them come from the hub, never from a site.</summary>
    private static List<string>? Known(IReadOnlyList<string>? ids, bool whole) => ids == null ? null : SetupTopic.All.Where(t => t.Whole == whole && t.Id != SetupTopic.OldVersion && ids.Contains(t.Id)).Select(t => t.Id).ToList();

    /// <summary>One line without control characters, at most this long; null when nothing is left.</summary>
    internal static string? Text(string? s, int max)
    {
        if (s == null) return null;
        s = new string(s.Take(max * 4).Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? ' ' : c).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > max ? s[..(max - 1)] + "…" : s;
    }
}
