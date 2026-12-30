using System.Text.RegularExpressions;
using OpenVP.Core.Rooms;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>
/// Says what a room check found in words for someone who has never seen the program: "the display didn't turn on". What a failed step looked at is found
/// in the slot's room model, and only where a person confirmed it; otherwise the test's own name is used. Names of signals and joins never come through.
/// </summary>
public static class RoomStatusWords
{
    private const RegexOptions Fast = RegexOptions.CultureInvariant;
    // What people type for a room isn't written like this: Disp_On_fb, IPID03.in.d10, PowerOn, d10, "a quoted name", {json}.
    private static readonly Regex Technical = new(@"[_$#\\{}""]|\bIPID|\b[das]\d+\b|\p{Ll}\p{Lu}|\w\.\w", Fast);

    /// <summary>True when the text looks like it holds a signal name or something else that only means something to a programmer.</summary>
    public static bool IsTechnical(string s) => Technical.IsMatch(s);

    /// <summary>What a failed test says about the room, without a capital or a full stop.</summary>
    public static string Failed(RoomCheckTest t, RoomModel? model)
    {
        if (t.What != null && model != null && FromModel(t.What, t.Expected, model) is { } s) return s;
        return IsTechnical(t.Name) || string.IsNullOrWhiteSpace(t.Name) ? "one of its tests failed" : $"the test “{t.Name.Trim()}” failed";
    }

    private static string? FromModel(string what, string? expected, RoomModel model)
    {
        var devices = model.DeviceList.Where(d => d.Origin.Confirmed).ToList();
        if (devices.FirstOrDefault(d => Same(d.Connection?.ComPort, what) || Same(d.Connection?.Socket, what)) is { } port) return $"{It(port)} didn't answer as expected";
        foreach (var (_, d, r) in model.AllRoles())
        {
            if (r.IsCommand || !r.Origin.Confirmed || d?.Origin.Confirmed == false) continue;
            if (r.Controls().Any(c => Same(RoomSignals.NameOf(c, false), what))) return Sentence(d, r.Meaning, Wanted(r, what, expected), expected);
        }
        return null;
    }

    private static bool Same(string? a, string b) => a != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static string It(RoomDevice? d) => d == null ? "the room" : RoomStateReader.Lower(RoomStateReader.The(d.Name));

    /// <summary>The model's name for the state the test waited for ("on", "HDMI 2"), or null when the model has none.</summary>
    private static string? Wanted(RoomRole r, string what, string? expected)
    {
        bool? high = expected switch { "true" => true, "false" => false, _ => null };
        var pair = RoomMeaning.Pair(r.Meaning);
        if (r.ValueList.Count == 0) return pair is { } p && high is { } h ? h ? p.High : p.Low : null;
        foreach (var v in r.ValueList.Where(v => v.When == null && Same(RoomSignals.NameOf((v.Control ?? r.Control)!, false), what)))
        {
            if (v.Value != null ? Matches(v.Value, expected) : high == true) return v.Name;
            if (v.Value == null && high == false && pair is { } o) return v.Name == o.High ? o.Low : v.Name == o.Low ? o.High : null;
        }
        return null;
    }

    private static bool Matches(string value, string? expected)
    {
        if (expected == null) return false;
        if (value.Trim().Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        object? now = expected is "true" or "false" ? SigValue.Box(expected == "true") : ushort.TryParse(expected, out var u) ? u : null;
        return now != null && RoomSignals.Matches(new RoomSignal("", now is bool ? SigKind.Digital : SigKind.Analog, now, true), value) == true;
    }

    private static string Sentence(RoomDevice? d, string meaning, string? wanted, string? expected)
    {
        var it = It(d);
        if (meaning == RoomMeaning.Volume) return d == null ? "the volume wasn't as expected" : $"{it}'s volume wasn't as expected";
        if (meaning == RoomMeaning.Error && expected is "false" or "") return $"{it} reported an error";
        return (meaning, wanted) switch
        {
            (RoomMeaning.Power, "on" or "off") => $"{it} didn't turn {wanted}",
            (RoomMeaning.Mute, "on" or "off") => $"{(d == null ? "the sound" : it)} didn't {(wanted == "on" ? "mute" : "unmute")}",
            (RoomMeaning.Online, "online") => $"{it} was offline",
            (RoomMeaning.Position, "up" or "down") => $"{it} didn't go {wanted}",
            (RoomMeaning.Input or RoomMeaning.Source, not null) => $"{it} didn't switch to {wanted}",
            _ => $"{it} didn't do what was expected"
        };
    }

    /// <summary>Why a check couldn't be done, for the same reader: the slot is "the room", and anything technical is left to the technician.</summary>
    public static string CouldNot(string reason, int slot)
    {
        // These name the button that was touched.
        if (reason.StartsWith("The room isn't idle", StringComparison.Ordinal)) return "it wasn't empty for long enough before the check";
        if (reason.StartsWith("A panel was touched during the run", StringComparison.Ordinal)) return "someone started using it during the check";
        var s = Regex.Replace(reason, $@"\bslot {slot}\b", "the room", Fast | RegexOptions.IgnoreCase).Trim().TrimEnd('.');
        return s.Length == 0 || IsTechnical(s) ? "the check itself needs attention from a technician" : RoomStateReader.Lower(s);
    }
}
