using System.Text.Json;
using OpenVP.Core.Rigs;

namespace OpenVP.Core.Testing;

/// <summary>
/// A suite's "environments" block (docs/suite-environments.md): one file for two places. <see cref="Sim"/> is what stands in for the devices when the suite runs in a
/// processor made for it, <see cref="Live"/> the rules for a real room. Either can be missing; the suite then only runs in the other place.
/// </summary>
public sealed record SuiteEnvironments(TestRig? Sim, LiveSettings? Live)
{
    public const string SimName = "sim", LiveName = "live";

    /// <summary>Why a suite in "sim" isn't run in a processor that can reach real devices.</summary>
    public const string NotInARoom = "The \"sim\" settings of a suite are never used in a room: its simulators, redirects and clock are for a processor of its own. "
        + "Run the file with `openvp test`, or give its \"environments\" a \"live\" block for a room.";

    private static readonly string[] SimKeys = ["simulators", "redirects", "clock", "faults"];

    internal static SuiteEnvironments Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.EnumerateObject().Any())
            throw new TestSuiteFormatException("\"environments\" is an object with \"sim\" (simulators, redirects, clock, faults) and \"live\" (the rules for a real room), or one of them.");
        foreach (var p in e.EnumerateObject())
            if (p.Name is not (SimName or LiveName)) throw new TestSuiteFormatException($"Unknown environment \"{p.Name}\". Allowed: {SimName}, {LiveName}.");
        // The last of two would win without a word, and with it perhaps a "live" block that lacks the limits.
        if (e.EnumerateObject().GroupBy(p => p.Name).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new TestSuiteFormatException($"\"environments\" has \"{twice.Key}\" twice.");
        return new SuiteEnvironments(e.TryGetProperty(SimName, out var sim) ? ParseSim(sim) : null, e.TryGetProperty(LiveName, out var live) ? LiveSettings.Parse(live) : null);
    }

    /// <summary>The "sim" block: those sections of a <see cref="TestRig"/>. What it leaves out isn't there, unlike in a rig.</summary>
    private static TestRig ParseSim(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new TestSuiteFormatException($"\"sim\" in \"environments\" is an object with {string.Join(", ", SimKeys)}. Use {{}} for no simulators.");
        foreach (var p in e.EnumerateObject())
            if (!SimKeys.Contains(p.Name)) throw new TestSuiteFormatException($"Unknown property \"{p.Name}\" in \"sim\". Allowed: {string.Join(", ", SimKeys)}. For more, give a rig: openvp test --rig (docs/test-rigs.md).");
        TestRig rig;
        try
        {
            var sections = e.EnumerateObject().Select(p => $",{JsonSerializer.Serialize(p.Name)}:{JsonSerializer.Serialize(p.Value)}");
            rig = TestRig.Parse($"{{\"openvpRig\":{TestRig.CurrentFormat},\"name\":\"The suite's simulators\"{string.Concat(sections)}}}");
        }
        catch (RigException x) { throw new TestSuiteFormatException("\"sim\" in \"environments\": " + string.Join(" ", x.Problems).Replace(", line 1)", ")")); }
        rig = rig with { Simulators = rig.Simulators ?? [], Redirects = rig.Redirects ?? [], Clock = rig.Clock ?? new RigClock(), Faults = rig.Faults ?? [] };
        foreach (var r in rig.Redirects)
        {
            if (!r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) throw new TestSuiteFormatException($"The redirect of {r.From} in \"sim\" goes to {r.To}. In \"sim\" a redirect goes to a simulator: \"sim:Name\".");
            if (Find(rig, r.To) is not { } s) throw new TestSuiteFormatException($"The redirect of {r.From} in \"sim\" goes to the simulator \"{r.To[4..].Trim()}\", which isn't in \"simulators\".");
            if (s.Kind == "com" || !s.Enabled) throw new TestSuiteFormatException($"The redirect of {r.From} in \"sim\" goes to the simulator \"{s.Name}\", which {(s.Enabled ? "answers a COM port and not the network" : "is off")}.");
        }
        foreach (var f in rig.Faults)
            if (Find(rig, f.Simulator) == null) throw new TestSuiteFormatException($"There's a fault in \"sim\" for the simulator \"{f.Simulator}\", which isn't in \"simulators\".");
        return rig;
    }

    /// <summary>The simulator a step, fault or redirect names, with or without "sim:" in front.</summary>
    internal static SimDef? Find(TestRig rig, string name)
    {
        name = name.Trim();
        if (name.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) name = name[4..].Trim();
        return rig.Simulators?.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Puts "sim" settings in a slot, before its program is loaded. Only in a processor that can't reach a device (<see cref="Processor.Isolated"/>): anywhere else it throws and
    /// changes nothing. <see cref="RigBuilder.TakeDown"/> undoes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The processor isn't isolated.</exception>
    /// <exception cref="RigException">They can't be set up.</exception>
    public static RigUp SetUp(Processor processor, int slot, TestRig sim)
    {
        if (!processor.Isolated) throw new InvalidOperationException(NotInARoom);
        return new RigBuilder(processor).Build(slot, WithOwnPorts(sim), new RigBuildOptions { Who = "openvp test", Replace = true });
    }

    /// <summary>
    /// The rig with its simulators on free ports, so they get in nobody's way: the fixed ones may be in use, by the room's own simulators for instance.
    /// A program that connects to a simulator's port directly is sent to where it is now.
    /// </summary>
    public static TestRig WithOwnPorts(TestRig rig)
    {
        const int maxRedirects = 100;
        var sims = rig.Simulators?.ToList() ?? [];
        var redirects = rig.Redirects?.Select(r => new RedirectEntry { Id = r.Id, From = r.From, To = r.To, Proto = r.Proto, Enabled = r.Enabled, Note = r.Note, Moved = r.Moved }).ToList() ?? [];
        for (var i = 0; i < sims.Count; i++)
        {
            if (sims[i] is not { Kind: "tcp" or "udp", Port: > 0 } s) continue;
            foreach (var host in new[] { "127.0.0.1", "localhost" })
            {
                foreach (var r in redirects.Where(r => r.To.Equals($"{host}:{s.Port}", StringComparison.OrdinalIgnoreCase))) r.To = "sim:" + s.Name;
                if (redirects.Count < maxRedirects && !redirects.Any(r => r.From.Equals($"{host}:{s.Port}", StringComparison.OrdinalIgnoreCase)))
                    redirects.Add(new RedirectEntry { From = $"{host}:{s.Port}", To = "sim:" + s.Name, Proto = s.Kind });
            }
            (sims[i] = s.Clone()).Port = 0;
        }
        return rig with { Simulators = rig.Simulators == null ? null : sims, Redirects = rig.Redirects == null && redirects.Count == 0 ? null : redirects };
    }
}
