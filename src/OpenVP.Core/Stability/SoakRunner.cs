using System.Diagnostics;
using OpenVP.Core.Fuzzing;

namespace OpenVP.Core.Stability;

public sealed record SlowEvent(string Name, int Ms, int Times);

public sealed class SoakRun : SlotTestRun
{
    public SoakScenario Scenario { get; set; } = new();
    /// <summary>See <see cref="TestSurface.Fingerprint"/>.</summary>
    public string? Fingerprint { get; set; }
    public int ControlCount { get; set; }
    public int ActionsDone { get; set; }
    /// <summary>How much of the program's time went by.</summary>
    public double HoursDone { get; set; }
    /// <summary>For charts: at most <see cref="SoakRunner.MostSamples"/>, evenly over the time.</summary>
    public IReadOnlyList<SoakSample> Samples { get; set; } = [];
    /// <summary>The verdict, line by line. Empty until it is over.</summary>
    public IReadOnlyList<SoakCheck> Checks { get; set; } = [];
    public IReadOnlyList<SlotFault> Faults { get; set; } = [];
    public IReadOnlyList<SlowEvent> SlowEvents { get; set; } = [];
    /// <summary>The longest OpenVP stood still for a memory measurement, in ms.</summary>
    public int LongestPauseMs { get; set; }
}

/// <summary>
/// A soak test: panels used as people use them, for days of the program's time in minutes of real time, while memory, handles, threads, timers and the
/// slot's work are measured. Blocks until it is over; the slot is as it was before (its program restarted) when it returns.
/// </summary>
public static class SoakRunner
{
    public const int MostSamples = 40;
    private const int SlowNames = 50, SlowShown = 10;
    private const double HourMs = 3_600_000;

    private enum What { Act, LetGo, Sample, PanelDrop, PanelBack, DeviceDrop, DeviceBack }
    private sealed record Event(What What, int Who = 0, string Target = "");

    public static void Run(ProgramSlot slot, SoakRun run, SlotSafetyOptions safety, CancellationToken cancel)
    {
        run.Program = slot.Runtime?.ProgramName;
        var (status, message) = (FuzzStatus.Error, "");
        try
        {
            var s = run.Scenario;
            var rules = FuzzRule.ParseAll(s.Rules);
            using var held = IsolatedSlot.Open(slot, safety, s.StartAt);
            using var drive = new SlotDrive(held, rules, new FuzzLimits(), cancel);
            var slow = new Dictionary<string, SlowEvent>(StringComparer.Ordinal);
            var why = Go(run, drive, slow);
            if (cancel.IsCancellationRequested) throw new OperationCanceledException();
            foreach (var n in drive.Notes) run.Note(n);
            foreach (var b in held.Fence.Blocked) run.Note($"The program tried to reach {b}. It was kept away from it.");
            lock (slow) run.SlowEvents = slow.Values.OrderByDescending(e => e.Ms).Take(SlowShown).ToList();
            var worst = run.SlowEvents.FirstOrDefault();
            run.Checks = SoakVerdict.Judge(run.Samples, s.Limits, run.Faults, worst == null ? null : (worst.Name, worst.Ms, worst.Times), drive.Slowest);
            var time = $"{SoakVerdict.N(run.HoursDone / 24)}{(run.HoursDone / 24 < s.Days * 0.999 ? $" of {SoakVerdict.N(s.Days)}" : "")} day{(SoakVerdict.N(run.HoursDone / 24) == "1" && run.HoursDone / 24 >= s.Days * 0.999 ? "" : "s")} and {run.ActionsDone} actions";
            var bad = run.Checks.Where(c => c.Ok == false).ToList();
            var unsure = run.Checks.Where(c => c.Ok == null && c.Id != "handles").ToList();
            (status, message) = bad.Count > 0 ? (FuzzStatus.Failed, $"Over the limit after {time}: {string.Join(", ", bad.Select(c => c.Name.ToLowerInvariant()))}.")
                : unsure.Count > 0 ? (FuzzStatus.Stopped, $"Too short to judge after {time}.")
                : (FuzzStatus.Passed, $"Within every limit after {time}.");
            if (why != null) message += " " + why;
        }
        catch (OperationCanceledException e)
        {
            (status, message) = (FuzzStatus.Stopped, $"{(cancel.IsCancellationRequested ? "Someone stopped it." : e.Message)} It got to {SoakVerdict.N(run.HoursDone / 24)} days, which isn't judged.");
        }
        catch (Exception e) when (e is SlotNotSafeException or ArgumentException) { message = e.Message; }
        catch (Exception e) { message = "It couldn't go on: " + (e is AggregateException { InnerException: { } i } ? i : e).Message; }
        run.End(status, message);
    }

    /// <returns>Why it ended before its time, or null.</returns>
    private static string? Go(SoakRun run, SlotDrive drive, Dictionary<string, SlowEvent> slow)
    {
        var s = run.Scenario;
        var slot = drive.Slot;
        drive.Start(s.Panels);
        run.Faults = drive.Faults;
        if (drive.Over is { } early) return early;
        var surface = TestSurface.Of(slot, s.Controls, s.Exclude);
        (run.ControlCount, run.Fingerprint) = (surface.Controls.Count, surface.Fingerprint);
        foreach (var n in surface.Notes) run.Note(n);

        var seed = s.Seed!.Value;
        var people = new List<ActionGenerator>();
        try { for (var i = 0; i < s.Panels; i++) people.Add(new ActionGenerator(surface, unchecked(seed + i * 7919), ActionProfile.Everyday)); }
        catch (ArgumentException) { run.Note("There is nothing to press or slide, so only the time went by."); }

        // A seeded Random gives the same numbers on every computer. One each, so nobody's timing depends on who else was first.
        var random = new Random(seed);
        var pace = people.Select((_, i) => new Random(unchecked(seed + 31 + i * 104_729))).ToList();
        var start = s.StartAt!.Value;
        var end = start.AddDays(s.Days);
        var endMs = s.Days * 24 * HourMs;
        var plan = new PriorityQueue<Event, (double At, long No)>();
        long no = 0;
        void At(double ms, Event e) { if (ms <= endMs) plan.Enqueue(e, (ms, no++)); }
        void NextFor(int who, double now) { if (s.Next(start.AddMilliseconds(now), end, pace[who]) is { } t) At((t - start).TotalMilliseconds, new(What.Act, who)); }
        double Soon(double perDay) => random.NextDouble() * 2 * 24 * HourMs / perDay;

        for (var i = 0; i < people.Count; i++) NextFor(i, 0);
        if (s.PanelDropsPerDay > 0 && surface.Panels.Count > 0) At(Soon(s.PanelDropsPerDay), new(What.PanelDrop));
        if (s.DeviceDropsPerDay > 0 && surface.Simulators.Count == 0) run.Note("There are no simulators, so no device dropped off.");
        else if (s.DeviceDropsPerDay > 0) At(Soon(s.DeviceDropsPerDay), new(What.DeviceDrop));

        // Often at first, so a test that runs out of time still has samples; when there are too many, every other one goes and they come half as often.
        var every = endMs / (MostSamples * 4);
        var samples = new List<SoakSample>();
        var worst = (Ms: 0, After: (string?)null);
        var slowNow = 0;
        void Heard(string name, long ms)
        {
            lock (slow)
            {
                slowNow = Math.Max(slowNow, (int)ms);
                if (slow.TryGetValue(name, out var had)) slow[name] = new(name, Math.Max(had.Ms, (int)ms), had.Times + 1);
                else if (slow.Count < SlowNames) slow[name] = new(name, (int)ms, 1);
            }
        }
        void Sample()
        {
            int slowest;
            lock (slow) (slowest, slowNow) = (slowNow, 0);
            var (sample, pause) = SoakMeter.Read(slot, drive.Now / HourMs, run.ActionsDone, drive.LongestQueue, slowest, drive.Slowest.Ms);
            samples.Add(sample);
            run.LongestPauseMs = Math.Max(run.LongestPauseMs, pause);
            if (drive.Slowest.Ms > worst.Ms) worst = drive.Slowest;
            (drive.Slowest, drive.LongestQueue) = (default, 0);
            if (samples.Count > MostSamples)
            {
                samples = samples.Chunk(2).Select(p => p.Length == 1 ? p[0] : p[1] with
                {
                    Queue = Math.Max(p[0].Queue, p[1].Queue), SlowestEventMs = Math.Max(p[0].SlowestEventMs, p[1].SlowestEventMs), SlowestAnswerMs = Math.Max(p[0].SlowestAnswerMs, p[1].SlowestAnswerMs)
                }).ToList();
                every *= 2;
            }
            run.Samples = samples.ToList();
            run.HoursDone = drive.Now / HourMs;
            run.Faults = drive.Faults;
            run.Message = $"Day {(int)(run.HoursDone / 24) + 1} of {SoakVerdict.N(Math.Ceiling(s.Days))}, {run.ActionsDone} actions";
        }

        var down = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (panelsOff, devicesOff) = (new HashSet<string>(), new HashSet<string>());
        var clock = Stopwatch.StartNew();
        var dispatchers = new[] { slot.Dispatcher, slot.Metrics.Callbacks }.OfType<SlotDispatcher>().ToList();
        foreach (var d in dispatchers) d.SlowEvent = Heard;
        string? why = null;
        try
        {
            At(every, new(What.Sample));
            while (plan.TryDequeue(out var e, out var due))
            {
                if (clock.Elapsed.TotalMinutes >= s.MaxMinutes) { why = $"The time was up ({s.MaxMinutes} min)."; break; }
                // Long quiet stretches are cut, so the time limit holds in them too.
                while (due.At - drive.Now > HourMs && drive.Over == null && clock.Elapsed.TotalMinutes < s.MaxMinutes) drive.PassUntil(drive.Now + HourMs);
                if (clock.Elapsed.TotalMinutes >= s.MaxMinutes) { why = $"The time was up ({s.MaxMinutes} min)."; break; }
                drive.PassUntil(due.At);
                if (drive.Over != null) { why = drive.Over; break; }
                switch (e.What)
                {
                    case What.Act:
                        var a = people[e.Who].NextAction();
                        if (a.Kind == ActionKind.Press)
                        {
                            if (down.Add(a.Target)) { drive.Do(a); run.ActionsDone++; At(due.At + a.HoldMs, new(What.LetGo, Target: a.Target)); }
                        }
                        else if (a.Kind != ActionKind.Wait) { drive.Do(a); run.ActionsDone++; }
                        NextFor(e.Who, due.At);
                        break;
                    case What.LetGo: down.Remove(e.Target); drive.LetGo(e.Target); break;
                    case What.PanelDrop:
                    case What.DeviceDrop:
                        var panel = e.What == What.PanelDrop;
                        var off = panel ? panelsOff : devicesOff;
                        var one = panel ? surface.Panels[random.Next(surface.Panels.Count)] : surface.Simulators[random.Next(surface.Simulators.Count)].Id;
                        if (off.Add(one))
                        {
                            drive.Do(panel ? new(ActionKind.Link, one, "offline") : new(ActionKind.Fault, one, SimFaultSet.Offline));
                            At(due.At + s.DropMinutes * 60_000, new(panel ? What.PanelBack : What.DeviceBack, Target: one));
                        }
                        At(due.At + Soon(panel ? s.PanelDropsPerDay : s.DeviceDropsPerDay), new(e.What));
                        break;
                    case What.PanelBack: panelsOff.Remove(e.Target); drive.Do(new(ActionKind.Link, e.Target, "online")); break;
                    case What.DeviceBack: devicesOff.Remove(e.Target); drive.Do(new(ActionKind.Fault, e.Target, "clear")); break;
                    case What.Sample: Sample(); At(due.At + every, new(What.Sample)); break;
                }
                if (drive.Over != null) { why = drive.Over; break; }
            }
            if (why == null) drive.PassUntil(endMs);
            if (samples.Count == 0 || drive.Now - samples[^1].Hours * HourMs > every / 2) Sample();
        }
        finally
        {
            foreach (var d in dispatchers) d.SlowEvent = null;
            foreach (var b in down) slot.ForceSignal(b, SigValue.False);
        }
        drive.Slowest = worst;
        return why ?? drive.Over;
    }
}

/// <summary>Reads what a soak test watches.</summary>
internal static class SoakMeter
{
    /// <returns>The sample, and how long OpenVP stood still for it in ms.</returns>
    public static (SoakSample Sample, int PauseMs) Read(ProgramSlot slot, double hours, int actions, int queue, int slowestEvent, int slowestAnswer)
    {
        var sw = Stopwatch.StartNew();
        // Twice, with the finalizers in between: what they let go of is only free then.
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        var pause = sw.ElapsedMilliseconds;
        // A program's finalizer may hang; then the figure is a little high.
        Task.Run(GC.WaitForPendingFinalizers).Wait(1000);
        sw.Restart();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        pause = Math.Max(pause, sw.ElapsedMilliseconds);
        var memory = GC.GetTotalMemory(false) / 1048576.0;
        int threads;
        using (var p = Process.GetCurrentProcess()) threads = ProcMemory.Read(p).Threads;
        return (new(Math.Round(hours, 3), actions, Math.Round(memory, 2), Handles(), Math.Max(0, threads - ThreadPool.ThreadCount), slot.Metrics.Threads.Count(t => !t.Orphaned),
            Math.Max(slot.Metrics.ActiveTimers, slot.Clock.PendingTimers), queue, slowestEvent, slowestAnswer), (int)pause);
    }

    private static int? Handles()
    {
        try
        {
            if (OperatingSystem.IsLinux()) return Directory.EnumerateFileSystemEntries("/proc/self/fd").Count();
            if (!OperatingSystem.IsWindows()) return null;
            using var p = Process.GetCurrentProcess();
            return p.HandleCount;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }
}
