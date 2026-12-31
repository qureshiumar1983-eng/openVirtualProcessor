using System.Diagnostics;
using System.Text.Json;

namespace OpenVP.Core.Testing;

/// <summary>A step looked and can't say: the test is SKIPPED with this message, which is neither a pass nor a failure.</summary>
public sealed class CannotTellException(string message) : Exception(message);

/// <summary>
/// <c>{ "expectHealthy": "program" }</c>: looks at what OpenVP already knows about the slot, and sends nothing: is the program running, are these panels online
/// (<c>ipIds</c>), do the watched devices answer, does a device report a fault. What a quiet room check is made of (<see cref="Ops.QuietCheck"/>).
/// </summary>
public static class HealthStep
{
    public const string KindName = "expectHealthy", Program = "program", Panels = "panels", Devices = "devices", Faults = "faults";
    private const int MaxNamed = 5;

    public static TestStepKind Kind { get; } = new()
    {
        Name = KindName, OnlyLooks = true, Options = ["ipIds", "timeoutMs"],
        Description = "Look at what OpenVP knows, sending nothing: { \"expectHealthy\": \"program\" } (it runs), \"panels\" with \"ipIds\": \"03, 04\" (they are online), \"devices\" (every watched device answers) "
            + "or \"faults\" (no device reports a fault). Waits up to timeoutMs for it. When nobody can tell, such as for a device the program hasn't talked to lately, the test is skipped with the reason.",
        Validate = c =>
        {
            var what = What(c.Args);
            c.Args.Int("timeoutMs", 2000, 0, 60_000);
            if (what == Panels) foreach (var ip in IpIds(c.Args)) { if (c.Slot?.Runtime != null && c.Slot.FindPanelDevice(ip) == null) c.Problem($"The program has no panel at IP ID {ip:X2}."); }
            else if (c.Args.Has("ipIds")) c.Problem("\"ipIds\" only goes with \"panels\".");
        },
        Run = async c =>
        {
            var what = What(c.Args);
            var ips = what == Panels ? IpIds(c.Args) : [];
            var timeout = c.Args.Int("timeoutMs", 2000, 0, 60_000);
            var sw = Stopwatch.StartNew();
            while (true)
            {
                var (bad, unknown) = Look(c, what, ips);
                if (bad == null && unknown == null) return;
                if (bad == null) throw new CannotTellException(unknown!);
                if (sw.ElapsedMilliseconds >= timeout) c.Fail(bad);
                await Task.Delay(100, c.Cancel);
            }
        }
    };

    internal static bool LooksAtProgram(TestStep s) => s.Json.TryGetProperty(KindName, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() == Program;

    private static string What(TestStepArgs a) => a.MainText("program, panels, devices or faults").Trim() is (Program or Panels or Devices or Faults) and var w ? w
        : throw new TestSuiteFormatException($"\"{KindName}\" is program, panels, devices or faults.");

    private static List<uint> IpIds(TestStepArgs a)
    {
        var res = new List<uint>();
        foreach (var t in (a.String("ipIds") ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            try { res.Add(PanelUi.ParseIpId(t)); }
            catch (PanelUiException e) { throw new TestSuiteFormatException($"\"ipIds\" in {KindName}: {e.Message}"); }
        return res.Count is > 0 and <= 254 ? res : throw new TestSuiteFormatException("\"panels\" needs \"ipIds\", the panels that must be online: \"03, 04\".");
    }

    private static (string? Bad, string? Unknown) Look(TestStepContext c, string what, List<uint> ips)
    {
        var slot = c.Slot;
        if (slot.State != SlotState.Running) return what == Program ? (slot.State == SlotState.Error ? "The program has faulted and isn't running." : "The program isn't running.", null) : (null, "The program isn't running.");
        switch (what)
        {
            case Panels:
                var off = ips.Where(ip => slot.FindPanelDevice(ip) is not { Online: true }).Select(ip => ip.ToString("X2")).ToList();
                return (off.Count == 0 ? null : off.Count == 1 ? $"The panel at IP ID {off[0]} is offline." : $"{off.Count} panels are offline: IP IDs {Join(off)}.", null);
            case Devices:
                var all = slot.Io.DeviceWatches.All.Where(d => d.State != DeviceWatchState.Off).ToList();
                if (all.Count == 0) return (null, "No device is watched. Add the room's devices under Watched devices to have them checked.");
                // What a simulator answers says nothing about the device.
                var silent = all.Where(d => d.State == DeviceWatchState.NotAnswering && d.AnsweredBy == null).Select(d => d.Watch.Name).ToList();
                if (silent.Count > 0) return ($"{Join(silent)} {(silent.Count == 1 ? "isn't" : "aren't")} answering.", null);
                var quiet = all.Where(d => d.State != DeviceWatchState.Healthy || d.AnsweredBy != null).Select(d => d.Watch.Name).ToList();
                return (null, quiet.Count == 0 ? null : $"Nobody can tell whether {Join(quiet)} {(quiet.Count == 1 ? "is" : "are")} answering: the program hasn't heard from {(quiet.Count == 1 ? "it" : "them")} lately, or a simulator answers instead.");
            case Faults:
                if (c.Options.DeviceFaults?.Invoke(slot.Number) is not { } faults) return (null, "No device's replies are read for faults.");
                return (faults.Count == 0 ? null : string.Join(" ", faults.Take(MaxNamed)) + (faults.Count > MaxNamed ? $" And {faults.Count - MaxNamed} more." : ""), null);
            default: return (null, null);
        }
    }

    private static string Join(IReadOnlyList<string> names)
    {
        var shown = names.Take(MaxNamed).ToList();
        return names.Count > MaxNamed ? $"{string.Join(", ", shown)} and {names.Count - MaxNamed} more" : shown.Count == 1 ? shown[0] : $"{string.Join(", ", shown.SkipLast(1))} and {shown[^1]}";
    }
}
