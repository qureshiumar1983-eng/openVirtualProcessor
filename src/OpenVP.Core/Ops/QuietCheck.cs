using System.Text.Json;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>A quiet check made for one slot as it is now.</summary>
/// <param name="Suite">The suite's JSON.</param>
/// <param name="Panels">The IP IDs of the panels it expects to be online: those that are online now.</param>
/// <param name="LeftOut">The other panels of the program, which aren't in it.</param>
/// <param name="Watched">How many devices are watched now. The check looks at whatever is watched when it runs.</param>
public sealed record QuietCheckProposal(string Suite, IReadOnlyList<string> Panels, IReadOnlyList<string> LeftOut, int Watched);

/// <summary>
/// Quiet room checks: they only look, so they can run on any night with anyone in the room. Which steps only look is said by the step kind itself
/// (<see cref="TestStepKind.OnlyLooks"/>); one that doesn't say so, such as a kind a plugin added, counts as doing something.
/// </summary>
public static class QuietCheck
{
    public const string Name = "Quiet check";
    /// <summary>How long the result of a weekly check counts: a week, and a day to spare.</summary>
    public const int WeeklyStaleHours = 192;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Why this suite can't be a quiet check, or null. Setup and teardown count too.</summary>
    public static string? WhyNotQuiet(TestSuite suite)
    {
        foreach (var s in suite.StepsToRun(null))
            if (s.KindIn(TestStepRegistry.Default) is { OnlyLooks: false } k)
                return $"A quiet check may only look, but this suite has a \"{k.Name}\" step, which does something. Make it a full check, or take out every step that does.";
        return null;
    }

    /// <summary>Makes a quiet check for the slot. Nothing is saved. Throws <see cref="ArgumentException"/> while the program isn't running, since its panels can't be told then.</summary>
    public static QuietCheckProposal For(ProgramSlot slot)
    {
        if (slot.State != SlotState.Running) throw new ArgumentException("Start the program first: a quiet check is made from the panels that are online.");
        var panels = slot.Devices.Where(d => !d.UsesComponents && d.Type != "EISC").OrderBy(d => d.IpId).ToList();
        string Id(JoinDevice d) => slot.PublicIpId(d.IpId).ToString("X2");
        var on = panels.Where(d => d.Online).Select(Id).ToList();
        object Test(string name, object step) => new { name, steps = new[] { step } };
        var tests = new List<object> { Test("The program is running", new { expectHealthy = HealthStep.Program }) };
        if (on.Count > 0) tests.Add(Test(on.Count == 1 ? "The panel is online" : "The panels are online", new { expectHealthy = HealthStep.Panels, ipIds = string.Join(", ", on), timeoutMs = 30_000 }));
        tests.Add(Test("The watched devices answer", new { expectHealthy = HealthStep.Devices, timeoutMs = 10_000 }));
        tests.Add(Test("No device reports a fault", new { expectHealthy = HealthStep.Faults }));
        return new QuietCheckProposal(JsonSerializer.Serialize(new { name = Name, tests }, Json), on, panels.Where(d => !d.Online).Select(Id).ToList(),
            slot.Io.DeviceWatches.All.Count(w => w.State != DeviceWatchState.Off));
    }
}
