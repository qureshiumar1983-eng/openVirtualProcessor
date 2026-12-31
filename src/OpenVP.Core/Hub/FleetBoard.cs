using OpenVP.Core.Ops;
using OpenVP.Core.Setup;

namespace OpenVP.Core.Hub;

/// <summary>What to show of the board.</summary>
/// <param name="Search">Every word must be in the row: site, room, program, reason, device or version.</param>
/// <param name="Status">red, unknown, amber or green; null for all.</param>
/// <param name="Only"><c>drift</c> (another program version), <c>devices</c> (a device isn't answering), <c>oldversion</c> (an older OpenVP) or <c>setup</c> (the setup audit found something missing); null for all.</param>
public sealed record FleetQuery(string? Search = null, string? Status = null, string? Only = null, int Limit = 200)
{
    public const int MaxLimit = 500;
}

/// <summary>One room of one site on the board. A site that has no rooms to show has one row without a slot.</summary>
/// <param name="Status">red, unknown (offline or not reporting), amber (nobody has tested it lately) or green.</param>
/// <param name="Before">For an unknown room: what it was when last heard, "red: …".</param>
/// <param name="Drift">Why the program's version stands out, or null.</param>
/// <param name="OldVersion">Another site of the fleet runs a newer OpenVP.</param>
/// <param name="NotAnswering">The devices that aren't answering.</param>
/// <param name="Lacks">What isn't set up for the room, by the ids in <see cref="FleetBoard.Setup"/>; null when nothing is missing or the site doesn't say.</param>
public sealed record FleetRow(string Site, string SiteName, bool Online, DateTimeOffset? LastSeen, int? Slot, string? Room, string? Program, string? ProgramId, string Status, string Reason,
    string? Before, DateTimeOffset? LastChecked, string? Version, bool OldVersion, string? Drift, IReadOnlyList<FleetDevice>? NotAnswering, IReadOnlyList<string>? Lacks = null);

/// <summary>A device model across the fleet, from the sites that are online.</summary>
/// <param name="Failures">Times one stopped answering in the last 30 days.</param>
public sealed record FleetModel(string Model, int Total, int NotAnswering, int Unknown, int Failures, IReadOnlyList<string> Rooms);

/// <summary>Something that isn't set up, across the fleet, from the sites that are online. The words are the hub's own.</summary>
/// <param name="Count">How many rooms lack it, or how many sites when it is about OpenVP as a whole (<paramref name="Sites"/>).</param>
/// <param name="Where">The first of them.</param>
public sealed record FleetGap(string Id, string Severity, string Title, string Why, bool Sites, int Count, IReadOnlyList<string> Where);

/// <param name="Lacking">Rooms for which something isn't set up.</param>
public sealed record FleetSummary(int Sites, int Online, int Rooms, int Red, int Unknown, int Amber, int Green, int Drift, int OldVersion, int DevicesNotAnswering, int Lacking = 0);

/// <param name="Setup">What isn't set up, the worst first.</param>
/// <param name="SetupUnknown">Rooms of which the hub doesn't know: their site is offline, or its OpenVP too old to say.</param>
/// <param name="Matching">Rows that fit the query; <paramref name="Rows"/> has the first of them, worst first.</param>
public sealed record FleetBoard(DateTimeOffset Time, FleetSummary Summary, int Matching, IReadOnlyList<FleetRow> Rows, IReadOnlyList<FleetModel> Models, IReadOnlyList<FleetGap> Setup, int SetupUnknown)
{
    public const string Unknown = "unknown";
    /// <summary>A connected site sends its report at least every 5 minutes, so an older one says nothing any more.</summary>
    public static readonly TimeSpan OldAfter = TimeSpan.FromMinutes(15), FirstReport = TimeSpan.FromMinutes(2);
    private const int MaxModels = 20, MaxModelRooms = 10, MaxGapRooms = 30;

    /// <summary>The board for these sites. The summary, drift and models are worked out from these sites only, so pass just the ones the person may see.</summary>
    public static FleetBoard Build(IEnumerable<HubSite> sites, Func<string, HubSiteReport?> online, Func<string, FleetHeard?> heard, FleetQuery q, DateTimeOffset now)
    {
        var status = Pick(q.Status, "status", RoomHealth.Red, Unknown, RoomHealth.Amber, RoomHealth.Green);
        var only = Pick(q.Only, "only", "drift", "devices", "oldversion", "setup");
        var all = new List<FleetRow>();
        var devices = new List<(FleetDevice Device, string Room)>();
        var lacking = new List<(string Id, string Where)>();
        int count = 0, up = 0, down = 0, said = 0;
        foreach (var s in sites)
        {
            count++;
            var on = online(s.Id);
            if (on != null) up++;
            var had = heard(s.Id);
            var version = on?.Version ?? s.Version;
            FleetRow Row(int? slot, string? room, string? program, string st, string why) => new(s.Id, s.Name, on != null, s.LastSeen, slot, room, program, null, st, why, null, null, version, false, null, null);

            var why = s.KeyHash == null ? "This site isn't set up yet: nobody has used its code."
                : on == null ? s.LastSeen is { } seen ? $"The site is offline. Last seen {seen.UtcDateTime:yyyy-MM-dd HH:mm} UTC." : "The site has never connected."
                : had is { Newer: true } && had.Received >= on.Since ? "The site reports its health in a newer format. Update the hub."
                : had?.Report == null || had.Received < on.Since ? now - on.Since < FirstReport ? "The site has just connected and hasn't reported yet." : "The site doesn't report its health. Its OpenVP may be too old."
                : now - had.Received > OldAfter ? $"The site is connected but hasn't reported its health since {had.Received.UtcDateTime:yyyy-MM-dd HH:mm} UTC."
                : null;
            if (why != null)
            {
                // An OpenVP that sends no health still says what is loaded; otherwise show the rooms it had.
                var fresh = had?.Report != null && (on == null || had.Received >= on.Since);
                var rows = !fresh && on != null ? on.Programs.Where(p => p.Program != null).Select(p => Row(p.Slot, FleetReport.Text(p.Name, FleetReport.MaxName), FleetReport.Text(p.Program, FleetReport.MaxName), Unknown, why)).ToList()
                    : (had?.Report?.Rooms ?? []).Select(r => Row(r.Slot, r.Name, r.Program, Unknown, why) with { ProgramId = r.ProgramId, LastChecked = r.LastChecked, Before = Judge(r) is var (st, reason) ? $"{st}: {reason}" : null }).ToList();
                all.AddRange(rows.Count > 0 ? rows : [Row(null, null, null, Unknown, why)]);
                continue;
            }
            if (had!.Report!.Rooms is not { Count: > 0 } rooms) { all.Add(Row(null, null, null, RoomHealth.Amber, "No program is loaded in the slots this site shares.")); continue; }
            lacking.AddRange((had.Report.Lacks ?? []).Select(id => (id, s.Name)));
            foreach (var r in rooms)
            {
                if (r.Lacks != null) said++;
                lacking.AddRange((r.Lacks ?? []).Select(id => (id, $"{s.Name}: {r.Name ?? (r.Program == null ? "" : r.Program + ", ") + "slot " + r.Slot}")));
                var (st, reason) = Judge(r);
                var silent = (r.Devices ?? []).Where(d => d.State == FleetDevice.NotAnswering).ToList();
                down += silent.Count;
                devices.AddRange((r.Devices ?? []).Select(d => (d, $"{s.Name}: {r.Name ?? r.Program ?? "slot " + r.Slot}")));
                all.Add(Row(r.Slot, r.Name, r.Program, st, reason) with { ProgramId = r.ProgramId, LastChecked = r.LastChecked, NotAnswering = silent.Count > 0 ? silent : null, Lacks = r.Lacks is { Count: > 0 } ? r.Lacks : null });
            }
        }
        all = Versions(Drifted(all));
        lacking.AddRange(all.Where(r => r.OldVersion && r.Online).DistinctBy(r => r.Site).Select(r => (SetupTopic.OldVersion, r.SiteName)));
        var words = (q.Search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(10).ToArray();
        var fit = all.Where(r => (status == null || r.Status == status) && (only == null || only == "drift" && r.Drift != null || only == "devices" && r.NotAnswering != null || only == "oldversion" && r.OldVersion || only == "setup" && r.Lacks != null) && words.All(w => Has(r, w)))
            .OrderBy(r => Rank(r.Status)).ThenByDescending(r => r.NotAnswering?.Count ?? 0).ThenBy(r => r.Drift == null).ThenBy(r => !r.OldVersion).ThenBy(r => r.LastChecked ?? DateTimeOffset.MinValue)
            .ThenBy(r => r.SiteName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Slot ?? 0).ToList();
        int N(string st) => all.Count(r => r.Status == st);
        return new FleetBoard(now, new FleetSummary(count, up, all.Count(r => r.Slot != null), N(RoomHealth.Red), N(Unknown), N(RoomHealth.Amber), N(RoomHealth.Green), all.Count(r => r.Drift != null),
            all.Where(r => r.OldVersion).Select(r => r.Site).Distinct().Count(), down, all.Count(r => r.Lacks != null)), fit.Count, fit.Take(Math.Clamp(q.Limit, 1, FleetQuery.MaxLimit)).ToList(), ModelsOf(devices),
            SetupTopic.All.Select(t => (Topic: t, Where: lacking.Where(l => l.Id == t.Id).Select(l => l.Where).ToList())).Where(t => t.Where.Count > 0)
                .Select(t => new FleetGap(t.Topic.Id, t.Topic.Severity, t.Topic.Title, t.Topic.Why, t.Topic.Whole, t.Where.Count, t.Where.Take(MaxGapRooms).ToList())).ToList(), all.Count(r => r.Slot != null) - said);
    }

    private static string? Pick(string? value, string name, params string[] known)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return known.FirstOrDefault(k => k.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"“{name}” is {string.Join(", ", known[..^1])} or {known[^1]}.");
    }

    private static int Rank(string status) => status switch { RoomHealth.Red => 0, Unknown => 1, RoomHealth.Amber => 2, _ => 3 };

    /// <summary>A reported room's status: its checks, and also a program that failed or a device that isn't answering, which no check may have looked at.</summary>
    private static (string Status, string Reason) Judge(FleetRoom r)
    {
        var bad = new List<string>();
        if (r.State == nameof(SlotState.Error)) bad.Add("The program stopped with an error.");
        if (r.Status == RoomHealth.Red) bad.Add(r.Reason);
        var silent = (r.Devices ?? []).Where(d => d.State == FleetDevice.NotAnswering).Select(d => $"“{d.Name}”").ToList();
        if (silent.Count > 0) bad.Add(silent.Count == 1 ? $"{silent[0]} isn't answering." : $"{silent.Count} devices aren't answering: {string.Join(", ", silent.Take(3))}{(silent.Count > 3 ? ", …" : "")}.");
        if (bad.Count > 0) return (RoomHealth.Red, string.Join(" ", bad));
        if (r.State != nameof(SlotState.Running)) return (RoomHealth.Amber, r.State is nameof(SlotState.Empty) or "" ? "No program is loaded." : "The program isn't running.");
        return (r.Status, r.Reason);
    }

    /// <summary>Marks rooms whose program has the same name as others' but isn't the same file. Unknown rooms are left out: nobody knows what they run now.</summary>
    private static List<FleetRow> Drifted(List<FleetRow> rows)
    {
        var why = new Dictionary<FleetRow, string>(ReferenceEqualityComparer.Instance);
        foreach (var g in rows.Where(r => r is { Program: not null, ProgramId: not null } && r.Status != Unknown).GroupBy(r => r.Program!, StringComparer.OrdinalIgnoreCase))
        {
            var kinds = g.GroupBy(r => r.ProgramId).OrderByDescending(k => k.Count()).ToList();
            if (kinds.Count < 2) continue;
            var most = kinds[0].Count() > kinds[1].Count() ? kinds[0].Key : null;
            foreach (var r in g.Where(r => r.ProgramId != most))
                why[r] = most != null ? $"Not the version most rooms with this program run ({kinds[0].Count()} of {g.Count()} run the same one)." : $"The {g.Count()} rooms with this program run {kinds.Count} different versions.";
        }
        return rows.Select(r => why.TryGetValue(r, out var w) ? r with { Drift = w } : r).ToList();
    }

    private static List<FleetRow> Versions(List<FleetRow> rows)
    {
        static Version? V(string? s) => Version.TryParse(s, out var v) ? v : null;
        var newest = rows.Select(r => V(r.Version)).Max();
        return rows.Select(r => V(r.Version) < newest ? r with { OldVersion = true } : r).ToList();
    }

    private static bool Has(FleetRow r, string word) =>
        new[] { r.Site, r.SiteName, r.Room, r.Program, r.ProgramId, r.Reason, r.Version }.Concat((r.NotAnswering ?? []).SelectMany(d => new[] { d.Name, d.Maker, d.Model, d.Kind })).Any(x => x?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);

    private static List<FleetModel> ModelsOf(List<(FleetDevice Device, string Room)> devices) => devices
        .Where(d => d.Device.Model != null).GroupBy(d => $"{d.Device.Maker} {d.Device.Model}".Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(g => new FleetModel(g.Key, g.Count(), g.Count(d => d.Device.State == FleetDevice.NotAnswering), g.Count(d => d.Device.State == FleetDevice.Unknown), g.Sum(d => d.Device.Failures),
            g.Where(d => d.Device.State == FleetDevice.NotAnswering || d.Device.Failures > 0).Select(d => d.Room).Distinct().Take(MaxModelRooms).ToList()))
        .Where(m => m.NotAnswering > 0 || m.Failures > 0).OrderByDescending(m => m.NotAnswering).ThenByDescending(m => m.Failures).ThenBy(m => m.Model, StringComparer.OrdinalIgnoreCase).Take(MaxModels).ToList();
}
