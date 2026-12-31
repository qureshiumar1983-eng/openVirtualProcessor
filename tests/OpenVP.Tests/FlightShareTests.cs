using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>What is kept of the flight recorder's captures: nobody with the code on the wall can push the others out.</summary>
public static class FlightShareTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public readonly string Dir = Paths.TempData();
        public readonly FlightStore S;
        private int _n;
        public Rig() => S = new FlightStore(Dir);
        public string Add(string trigger, FlightNeeded? needed = null, int keep = 20, int bytes = 0, params FlightAlso[] also)
        {
            var id = RecordingIds.NewId(T0.AddMinutes(++_n));
            S.Save(new FlightCapture { Id = id, Slot = 1, Trigger = trigger, Reason = "x", TriggeredAt = T0.AddMinutes(_n), Also = also, Events = bytes == 0 ? [] : [new FlightEvent { Value = new string('x', bytes) }] }, keep, needed);
            return id;
        }
        public List<string> Ids => S.List(1).Select(i => i.Id).ToList();
        public int Count(string trigger) => S.List(1).Count(i => i.Trigger == trigger);
    }

    private static FlightNeeded Needs(IEnumerable<string>? reports = null, IEnumerable<string>? tickets = null) => new((tickets ?? []).ToHashSet(), (reports ?? []).ToHashSet());

    [Test]
    public static void Reports_have_a_share_and_never_push_out_the_others()
    {
        var r = new Rig();
        var fault = r.Add("fault");
        for (var i = 0; i < 19; i++) r.Add("watch");
        var before = r.Ids;
        for (var i = 0; i < 60; i++) r.Add("report");
        Assert.True(r.Count("report") == 5 && before.All(r.Ids.Contains), "5 from reports, and all the others: " + r.Ids.Count);
        // All of them open: more are kept, but not without end, and still not in place of the others.
        var open = new List<string>();
        for (var i = 0; i < 60; i++) open.Add(r.Add("report", Needs(open)));
        Assert.True(r.Count("report") == FlightStore.MaxNeededReports && before.All(r.Ids.Contains) && r.Ids.Contains(fault), "a hard end: " + r.Count("report"));
    }

    [Test]
    public static void Reports_have_a_share_of_the_disk_too()
    {
        var r = new Rig();
        for (var i = 0; i < 9; i++) r.Add("watch", bytes: 8_000_000);
        var before = r.Ids;
        var open = new List<string>();
        for (var i = 0; i < 6; i++) open.Add(r.Add("report", Needs(open), bytes: 8_000_000));
        Assert.True(r.Count("report") == 3 && before.All(r.Ids.Contains), "reports: " + r.Count("report"));
        for (var i = 0; i < 4; i++) r.Add("watch", bytes: 8_000_000);
        Assert.True(Directory.EnumerateFiles(Path.Combine(r.Dir, "flight", "slot01")).Sum(f => new FileInfo(f).Length) <= FlightStore.MaxBytesPerSlot && r.Count("watch") == 9, "never over the limit");
    }

    [Test]
    public static void The_newest_fault_and_what_a_ticket_points_to_stay()
    {
        var r = new Rig();
        var old = r.Add("fault");
        var newest = r.Add("report", null, 20, 0, new FlightAlso("fault", "crashed", T0)); // the fault joined a capture that a report had begun
        var ticket = r.Add("manual");
        var report = r.Add("watch");
        for (var i = 0; i < 40; i++) r.Add(i % 2 == 0 ? "watch" : "exception", Needs([report], [ticket]), keep: 6);
        Assert.True(r.Ids.Contains(newest) && r.Ids.Contains(ticket) && r.Ids.Contains(report) && !r.Ids.Contains(old) && r.Ids.Count == 6, "kept: " + string.Join(", ", r.S.List(1).Select(i => i.Trigger)));
        Assert.True(r.Count("watch") >= 2 && r.Count("exception") >= 1, "the kind with the most gives way");
        r.Add("manual", keep: 1);
        Assert.True(r.Ids.Contains(newest) && r.Ids.Count == 2, "the fault stays, with the one just saved");
    }
}
