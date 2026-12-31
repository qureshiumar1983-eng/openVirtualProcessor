namespace OpenVP.Core.Hub;

/// <summary>One thing that isn't the same everywhere: a program version, the OpenVP version or a slot setting.</summary>
/// <param name="What">In words: "Program version", "After a crash".</param>
/// <param name="Usual">What most of the group have, or null when no value is the most common.</param>
/// <param name="Same">How many of the group have <paramref name="Usual"/>.</param>
/// <param name="Of">How many were compared.</param>
public sealed record FleetDifference(string Site, string SiteName, int? Slot, string? Room, string What, string Value, string? Usual, int Same, int Of);

/// <summary>A value to compare. Only facts with the same <paramref name="Group"/> and <paramref name="What"/> are compared with each other.</summary>
public sealed record FleetFact(string Site, string SiteName, int? Slot, string? Room, string Group, string What, string Value);

/// <summary>Finds what stands out in a group of rooms. It compares only what was read, so a room nobody could reach is never called the same or different.</summary>
public static class FleetDrift
{
    public static IReadOnlyList<FleetDifference> Find(IEnumerable<FleetFact> facts)
    {
        var res = new List<FleetDifference>();
        foreach (var g in facts.GroupBy(f => (Group: f.Group.ToUpperInvariant(), f.What)))
        {
            var kinds = g.GroupBy(f => f.Value, StringComparer.Ordinal).OrderByDescending(k => k.Count()).ToList();
            if (kinds.Count < 2) continue;
            var usual = kinds[0].Count() > kinds[1].Count() ? kinds[0].Key : null;
            var (same, of) = (usual == null ? 0 : kinds[0].Count(), g.Count());
            res.AddRange(g.Where(f => f.Value != usual).Select(f => new FleetDifference(f.Site, f.SiteName, f.Slot, f.Room, f.What, f.Value, usual, same, of)));
        }
        return res.OrderBy(d => d.What, StringComparer.Ordinal).ThenBy(d => d.SiteName, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Slot ?? 0).ToList();
    }
}
