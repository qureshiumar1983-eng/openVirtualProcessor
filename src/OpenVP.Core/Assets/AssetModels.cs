using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Assets;

/// <summary>What is written down about a device, and how a value has to look.</summary>
public static class AssetFields
{
    public const string Name = "name", Kind = "kind", Maker = "maker", Model = "model", Serial = "serial", Firmware = "firmware", Address = "address", Mac = "mac",
        Installed = "installed", WarrantyEnds = "warrantyEnds", Notes = "notes";
    public const int MaxLine = 100, MaxNotes = 1000;

    public static readonly IReadOnlyList<string> All = [Name, Kind, Maker, Model, Serial, Firmware, Address, Mac, Installed, WarrantyEnds, Notes];
    /// <summary>A change of these means that something happened to the device itself.</summary>
    public static readonly IReadOnlyList<string> Hardware = [Firmware, Model, Serial, Mac, Address];

    public static string Text(string field) => field switch
    {
        Serial => "serial number", Address => "address", Mac => "MAC address", Installed => "install date", WarrantyEnds => "end of the warranty", _ => field
    };

    private static readonly Regex Secret = new(@"\b(?:pass(?:word|wd|code|phrase)?|pwd|secret|api[ _-]?key|token)\b\s*(?:is\b|[:=])\s*\S|\bpin\b(?:\s*code)?\s*(?:is\b|[:=])?\s*\d{4,}\b|\S:\S+@\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The value as it is kept, or null when it is empty. Throws <see cref="ArgumentException"/> with a plain message.</summary>
    public static string? Clean(string field, string? value)
    {
        if (!All.Contains(field)) throw new ArgumentException($"There's no field “{(field.Length > 40 ? field[..40] : field)}”. There are: {string.Join(", ", All)}.");
        var v = new string((value ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && !(c == '\n' && field == Notes) ? ' ' : c).ToArray()).Trim();
        if (v.Length == 0) return null;
        var max = field == Notes ? MaxNotes : MaxLine;
        if (v.Length > max) throw new ArgumentException($"The {Text(field)} can be at most {max} characters.");
        if (Secret.IsMatch(v)) throw new ArgumentException($"There seems to be a password in the {Text(field)}. OpenVP doesn't keep passwords with a device; put it in a password manager.");
        switch (field)
        {
            case Kind:
                v = v.ToLowerInvariant();
                return RoomKinds.All.Contains(v) ? v : RoomKinds.All.FirstOrDefault(k => RoomKinds.Text(k).Equals(v, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"The kind is one of: {string.Join(", ", RoomKinds.All)}.");
            case Installed or WarrantyEnds:
                return Day(v) is { Year: >= 1980 and <= 2200 } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : throw new ArgumentException($"Write the {Text(field)} like 2026-03-31.");
            default: return v;
        }
    }

    public static DateOnly? Day(string? v) => DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

/// <summary>What a person wrote down about a device. What OpenVP knows itself (the room model, what the device says) isn't copied here.</summary>
/// <param name="Id">The device's id in the room model, or <c>x-…</c> for something a person added.</param>
public sealed record Asset(string Id, IReadOnlyDictionary<string, string> Values);

/// <summary>A value a device gave, and when it last did.</summary>
public sealed record AssetSeen(string Value, DateTimeOffset At);

/// <param name="Field">One of <see cref="AssetFields"/>, or <see cref="Added"/> or <see cref="Removed"/>.</param>
/// <param name="Time">When it was written down, or when OpenVP first saw the new value.</param>
/// <param name="Source"><c>console</c>, <c>csv</c>, <c>mcp</c>, or <c>device</c> when the device itself said so.</param>
/// <param name="Before">From the device: when it last gave the old value. It changed at some time in between.</param>
/// <param name="On">From a person: the day it was changed, if they said so.</param>
public sealed record AssetChange(string Asset, string Name, string Field, string? From, string? To, DateTimeOffset Time, string By, string Source, DateTimeOffset? Before = null, DateOnly? On = null)
{
    public const string Added = "added", Removed = "removed";
    public const string FromConsole = "console", FromCsv = "csv", FromMcp = "mcp", FromDevice = "device";
}

/// <param name="From"><c>person</c>, <c>device</c> (it said so itself) or <c>model</c> (the room model).</param>
/// <param name="Seen">What the device says, when a person wrote something else.</param>
/// <param name="At">When the device last said so.</param>
public sealed record AssetValue(string Value, string From, string? Seen = null, DateTimeOffset? At = null)
{
    public const string Person = "person", Device = "device", RoomModel = "model";
}

/// <summary>Something to look at.</summary>
/// <param name="Kind"><c>warranty</c>, <c>timing</c>, <c>differs</c>, <c>serial</c> or <c>gone</c>.</param>
public sealed record AssetFlag(string Kind, string Title, string Text)
{
    public const string Warranty = "warranty", Timing = "timing", Differs = "differs", Serial = "serial", Gone = "gone";
}

/// <param name="InModel">It is in the room model, and a person confirmed it there.</param>
/// <param name="Connection">How the program reaches it, in words, or null.</param>
/// <param name="WarrantyDays">Days until the warranty ends; negative when it has ended.</param>
public sealed record AssetView(string Id, bool InModel, string Name, IReadOnlyDictionary<string, AssetValue> Fields, string? Connection, int? WarrantyDays, IReadOnlyList<AssetFlag> Flags)
{
    [JsonIgnore] public string? this[string field] => Fields.GetValueOrDefault(field)?.Value;
}

/// <param name="Suggested">Devices in the room model that nobody confirmed yet: they aren't listed.</param>
public sealed record AssetRoom(int Slot, IReadOnlyList<AssetView> Assets, int Suggested, string? Problem);

public sealed record AssetImportChange(string Field, string? From, string? To);
/// <param name="Action"><c>add</c>, <c>change</c> or <c>same</c>.</param>
public sealed record AssetImportRow(int Line, string Name, string Action, IReadOnlyList<AssetImportChange> Changes);
/// <param name="Errors">With one of these, nothing is taken over.</param>
/// <param name="Ignored">Columns that weren't read.</param>
/// <param name="OtherSlots">Lines for other slots, which were passed over.</param>
public sealed record AssetImport(bool Applied, IReadOnlyList<AssetImportRow> Rows, IReadOnlyList<string> Errors, IReadOnlyList<string> Ignored, int OtherSlots);
