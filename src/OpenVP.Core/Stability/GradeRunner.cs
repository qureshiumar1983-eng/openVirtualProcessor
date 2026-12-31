using System.Diagnostics;
using OpenVP.Core.Fuzzing;

namespace OpenVP.Core.Stability;

public sealed record GradeOptions
{
    public const int MostActions = 40;

    /// <summary>Which order the controls are used in, and what garbage the devices send.</summary>
    public int Seed { get; init; } = 1;
    /// <summary>The program's time with a device working before it fails, and how long it then fails.</summary>
    public int PhaseSeconds { get; init; } = 60;
    /// <summary>How long the program gets, on its own clock, to talk to the device again once that works.</summary>
    public int RecoverSeconds { get; init; } = 60;
    /// <summary>How long a panel may have to wait for the program, on the program's clock.</summary>
    public int AnswerMs { get; init; } = 1000;
    /// <summary>As in random testing: only these controls, and never those.</summary>
    public IReadOnlyList<string>? Controls { get; init; }
    public IReadOnlyList<string>? Exclude { get; init; }
    /// <summary>The date and time the program sees at each start. Null: now.</summary>
    public DateTime? StartAt { get; init; }
    /// <summary>The whole pass ends after this much real time, without a grade when it isn't done.</summary>
    public int MaxMinutes { get; init; } = 30;

    /// <summary>Reads the options as JSON. Nothing in it: the usual ones.</summary>
    /// <exception cref="ArgumentException">It can't be read; the message says where.</exception>
    public static GradeOptions Parse(string? text) => SoakScenario.Read<GradeOptions>(text, "options");

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public GradeOptions Validated()
    {
        static void In(string name, int v, int min, int max) { if (v < min || v > max) throw new ArgumentException($"{name} is a number from {min} to {max}."); }
        In("phaseSeconds", PhaseSeconds, 10, 3600); In("recoverSeconds", RecoverSeconds, 5, 3600); In("answerMs", AnswerMs, 100, 60_000); In("maxMinutes", MaxMinutes, 1, 600);
        if (Controls?.Count > 500 || Exclude?.Count > 500) throw new ArgumentException("At most 500 names in controls and exclude.");
        if (StartAt is { Year: < 2000 or > 2099 }) throw new ArgumentException("startAt is a date from 2000 to 2099.");
        return this;
    }
}

/// <summary>One device failed in one way, or (<see cref="Failure"/> null) the program with everything working.</summary>
public sealed record GradeCase
{
    /// <summary>The simulator's name; null for the first pass, with every device working.</summary>
    public string? Device { get; init; }
    public string? Failure { get; init; }
    public IReadOnlyList<SlotFault> Faults { get; init; } = [];
    /// <summary>The program stopped or hung, so the case ended there.</summary>
    public string? Over { get; init; }
    public int SlowestAnswerMs { get; init; }
    public string? SlowestAfter { get; init; }
    public int Actions { get; init; }
    /// <summary>How long after the device worked again the program had sent it something and got a reply; null: not in time.</summary>
    public double? RecoveredAfterSeconds { get; init; }
    /// <summary>Panel lights that ended up other than they do when the device never fails: "03 d1 off instead of on".</summary>
    public IReadOnlyList<string> Different { get; init; } = [];

    public string Name => Device == null ? "Everything works" : $"{Device} {Failure}";
}

/// <summary>One rule of the grade, whether it held, and why not.</summary>
/// <param name="Costs">The best grade that is left when it doesn't hold.</param>
/// <param name="Ok">Null: it doesn't apply here (<paramref name="Reasons"/> says why) and costs nothing.</param>
public sealed record GradeRule(string Id, string Rule, string Costs, bool? Ok, IReadOnlyList<string> Reasons);

public sealed class GradeRun : SlotTestRun
{
    public GradeOptions Options { get; set; } = new();
    /// <summary>A, B, C, D or F; null while it runs, and when it couldn't finish.</summary>
    public string? Grade { get; set; }
    public IReadOnlyList<GradeRule> Rules { get; set; } = [];
    /// <summary>The evidence.</summary>
    public IReadOnlyList<GradeCase> Cases { get; set; } = [];
}

/// <summary>What was found before anything was pressed.</summary>
/// <param name="Unsupported">What OpenVP can't run in this program.</param>
/// <param name="Wiring">Panel controls and lights that lead nowhere; null when no panel project is loaded.</param>
/// <param name="Uncovered">Devices that weren't tested, as sentences.</param>
public sealed record GradeFindings(IReadOnlyList<string> Unsupported, IReadOnlyList<string>? Wiring, IReadOnlyList<string> Uncovered);

/// <summary>The rules. There is no score: the grade is the lowest letter among the rules that didn't hold, and A when all did.</summary>
public static class GradeRules
{
    private const int MostReasons = 20;

    public static (string Grade, IReadOnlyList<GradeRule> Rules) Judge(GradeFindings found, IReadOnlyList<GradeCase> cases, GradeOptions o)
    {
        var healthy = cases.Where(c => c.Device == null).ToList();
        var failed = cases.Where(c => c.Device != null).ToList();
        static IEnumerable<string> Broke(GradeCase c) => c.Faults.Select(f => $"{c.Name}: {f.Message}{(f.Count > 1 ? $" ({f.Count} times)" : "")}{(f.After is { } a ? $" After: {a}" : "")}");
        GradeRule Rule(string id, string text, string costs, IEnumerable<string> reasons, string? notHere = null)
        {
            var r = reasons.ToList();
            return new(id, text, costs, notHere != null ? null : r.Count == 0, notHere != null ? [notHere] : r.Count > MostReasons ? [.. r.Take(MostReasons), $"And {r.Count - MostReasons} more."] : r);
        }
        var none = failed.Count == 0 ? "No device could be made to fail." : null;
        var rules = new List<GradeRule>
        {
            Rule("works", "With every device working, the program doesn't stop or hang, throws no exception, and no signal flickers.", "F", healthy.SelectMany(Broke)),
            Rule("stays-up", "The program doesn't stop or hang when a device fails.", "D", failed.Where(c => c.Over != null).Select(c => $"{c.Name}: {c.Over}"), none),
            Rule("recovers", $"Once the device works again, the program talks to it again within {o.RecoverSeconds} s, without a restart.", "D",
                failed.Where(c => c.Over == null && c.RecoveredAfterSeconds == null).Select(c => $"{c.Name}: no command with a reply in {o.RecoverSeconds} s after it worked again."), none),
            Rule("no-faults", "When a device fails, the program throws no exception, no signal flickers and its work doesn't pile up.", "C", failed.SelectMany(Broke), none),
            Rule("answers", $"Whatever fails, the program takes the next press within {o.AnswerMs} ms.", "C",
                cases.Where(c => c.SlowestAnswerMs > o.AnswerMs).Select(c => $"{c.Name}: panels waited about {c.SlowestAnswerMs} ms. After: {c.SlowestAfter}")),
            Rule("same-after", "After a failure the panels' lights end up as they do when the device never failed.", "B", failed.Where(c => c.Different.Count > 0).Select(c => $"{c.Name}: {string.Join(", ", c.Different.Take(8))}"), none),
            Rule("covered", "Every device the program uses was made to fail.", "B", found.Uncovered),
            Rule("supported", "The program uses nothing OpenVP can't run.", "B", found.Unsupported),
            Rule("wiring", "Every control on the loaded panels reaches the program, and the program drives every light on them.", "B", found.Wiring ?? [], found.Wiring == null ? "No panel project is loaded, so the wiring wasn't checked." : null)
        };
        var broken = rules.Where(r => r.Ok == false).Select(r => r.Costs).ToList();
        return (broken.Count == 0 ? "A" : broken.Max(StringComparer.Ordinal)!, rules);
    }
}

/// <summary>
/// Grades a program before it goes to a room: checks its wiring, uses it with every device working, then fails each simulator in turn, in each way it
/// can fail, with the program started afresh every time. Blocks until it is over; the slot is as it was before when it returns.
/// </summary>
public static class GradeRunner
{
    /// <param name="Name">For people, after the device's name.</param>
    private sealed record Failure(string Name, params SimFault[] Faults) { public bool HangUp { get; init; } }

    private const int HoldMs = 100, QuietMs = 5000, MostDevices = 30;

    /// <param name="unsupported">What OpenVP can't run in the program, as sentences. Null: ask its runtime.</param>
    public static void Run(ProgramSlot slot, GradeRun run, SlotSafetyOptions safety, CancellationToken cancel, Func<string, IReadOnlyList<string>>? unsupported = null)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(TimeSpan.FromMinutes(run.Options.MaxMinutes));
        run.Program = slot.Runtime?.ProgramName;
        var (status, message) = (FuzzStatus.Error, "");
        try
        {
            using var held = IsolatedSlot.Open(slot, safety, run.Options.StartAt);
            run.Message = "Reading the program";
            var missing = unsupported != null && slot.ProgramPath is { } path ? unsupported(path) : (slot.Runtime as IProgramAnalysis)?.Problems().Select(p => $"{p.Kind} {p.Name}. {p.Detail}".Trim()).ToList() ?? [];
            var findings = new Session(held, run, time.Token).Go(missing);
            foreach (var b in held.Fence.Blocked) findings = findings with { Uncovered = [.. findings.Uncovered, $"{b} has no simulator. The program was kept away from it."] };
            (run.Grade, run.Rules) = GradeRules.Judge(findings, run.Cases, run.Options);
            var broken = run.Rules.Where(r => r.Ok == false).OrderByDescending(r => r.Costs, StringComparer.Ordinal).ToList();
            var tested = run.Cases.Where(c => c.Device != null).Select(c => c.Device).Distinct().Count();
            message = $"Grade {run.Grade}, with {tested} device{(tested == 1 ? "" : "s")} made to fail. {(broken.Count == 0 ? "Every rule held." : $"Not held: {broken[0].Rule}{(broken.Count > 1 ? $" And {broken.Count - 1} more." : "")}")}";
            status = run.Grade is "A" or "B" ? FuzzStatus.Passed : FuzzStatus.Failed;
        }
        catch (OperationCanceledException e)
        {
            (status, message) = (FuzzStatus.Stopped, $"{(cancel.IsCancellationRequested ? "Someone stopped it." : time.IsCancellationRequested ? $"The time was up ({run.Options.MaxMinutes} min)." : e.Message)} There is no grade; what was found until then is kept.");
        }
        catch (Exception e) when (e is SlotNotSafeException or ArgumentException) { message = e.Message; }
        catch (Exception e) { message = "It couldn't go on: " + (e is AggregateException { InnerException: { } i } ? i : e).Message; }
        run.End(status, message);
    }

    private sealed class Session(IsolatedSlot held, GradeRun run, CancellationToken cancel)
    {
        private readonly GradeOptions _o = run.Options;
        private IReadOnlyList<TestAction> _all = [];
        // Simulator id: the actions after which the program sent it something.
        private readonly Dictionary<string, HashSet<TestAction>> _talkers = new(StringComparer.Ordinal);
        private Dictionary<string, bool> _lights = new(); // of the last pass without a failure

        private ProgramSlot Slot => held.Slot;

        public GradeFindings Go(IReadOnlyList<string> unsupported)
        {
            TestSurface surface = null!;
            run.Message = "Using the program with every device working";
            var healthy = Pass(null, null, () => { surface = TestSurface.Of(Slot, _o.Controls, _o.Exclude); return _all = Everything(surface); });
            run.Cases = [healthy.Case];
            foreach (var n in surface?.Notes ?? []) run.Note(n);
            // Read while the program runs, after everything was used: what a SIMPL# program sets is known by then.
            var wiring = Wiring();
            var uncovered = new List<string>();
            if (healthy.Case.Over != null) return new(unsupported, wiring, ["No device was made to fail, because the program doesn't work with all of them working."]);

            foreach (var p in surface!.Ports.Where(p => !Slot.Io.Simulators.All.Any(s => s.MatchesCom(p.Key)))) uncovered.Add($"Nothing answers on {p.Key}. Attach a simulator to it.");
            if (surface.Simulators.Count > MostDevices) uncovered.Add($"Only the first {MostDevices} of {surface.Simulators.Count} simulators were made to fail.");
            var sims = surface.Simulators.Take(MostDevices).ToList();
            foreach (var (sim, at) in sims.Select((s, i) => (s, i)))
            {
                var name = Slot.Io.Simulators.Find(sim.Id)?.Def.Name is { Length: > 0 } n ? n : sim.Id;
                // What makes the program talk to this device first, then others, up to a number that fits a minute.
                var mine = _talkers.GetValueOrDefault(sim.Id) ?? [];
                var actions = _all.Where(mine.Contains).Take(GradeOptions.MostActions).Concat(_all.Where(a => !mine.Contains(a))).Take(GradeOptions.MostActions).ToList();
                run.Message = $"{name}, device {at + 1} of {sims.Count}: how it is when it works";
                var normal = Pass(sim.Id, null, () => actions);
                if (normal.Case.RecoveredAfterSeconds == null) { uncovered.Add($"The program sent {name} nothing it answered, so failing it would show nothing."); continue; }
                var lights = _lights;
                foreach (var f in WaysToFail(sim.Kind))
                {
                    run.Message = $"{name}, device {at + 1} of {sims.Count}: {f.Name}";
                    var (c, after) = Pass(sim.Id, f, () => actions);
                    var different = c.Over != null || c.RecoveredAfterSeconds == null ? [] : lights.Where(l => after.TryGetValue(l.Key, out var v) && v != l.Value).Select(l => $"{l.Key} {(l.Value ? "off instead of on" : "on instead of off")}").ToList();
                    run.Cases = [.. run.Cases, c with { Device = name, Failure = f.Name, Different = different }];
                }
            }
            return new(unsupported, wiring, uncovered);
        }

        /// <summary>The faults a simulator has, put together as a device fails. A serial or UDP device that is off and one that hangs look the same.</summary>
        private IEnumerable<Failure> WaysToFail(string kind)
        {
            var garbage = new Failure("sends garbage", new SimFault(SimFaultSet.Garbage, Seed: _o.Seed, Mode: "corrupt"));
            if (kind != "tcp") return [new("doesn't answer", new SimFault(SimFaultSet.Offline)), garbage];
            return [new("drops off the network", new SimFault(SimFaultSet.Offline), new SimFault(SimFaultSet.RefuseConnections)) { HangUp = true }, new("stays connected but doesn't answer", new SimFault(SimFaultSet.Drop)), garbage];
        }

        /// <summary>Every control once, in an order the seed gives.</summary>
        private List<TestAction> Everything(TestSurface surface)
        {
            var random = new Random(_o.Seed);
            var list = surface.Controls.Where(c => c.Kind != SigKind.Serial)
                .Select(c => c.Kind == SigKind.Digital ? new TestAction(ActionKind.Press, c.Name, HoldMs: HoldMs) : new TestAction(ActionKind.Level, c.Name, "32768")).ToArray();
            random.Shuffle(list);
            return list.ToList();
        }

        /// <summary>From a fresh start: working, failing (or not), working again. The same actions in each part.</summary>
        private (GradeCase Case, Dictionary<string, bool> Lights) Pass(string? simId, Failure? failure, Func<IReadOnlyList<TestAction>> get)
        {
            using var drive = new SlotDrive(held, [], new FuzzLimits(), cancel);
            drive.Start();
            var actions = drive.Over == null ? get() : [];
            var done = 0;
            var phase = _o.PhaseSeconds * 1000.0;
            SimHost? Sim() => simId == null ? null : Slot.Io.Simulators.Find(simId);
            double? recovered = null;

            void Use(double from, double ms, Action? look = null)
            {
                var gap = ms / Math.Max(1, actions.Count);
                for (var i = 0; i < actions.Count && drive.Over == null; i++)
                {
                    var before = simId == null && failure == null ? Slot.Io.Simulators.All.ToDictionary(s => s.Def.Id, s => s.BytesIn) : null;
                    drive.Do(actions[i]);
                    done++;
                    if (actions[i].Kind == ActionKind.Press) { drive.PassUntil(drive.Now + actions[i].HoldMs); drive.LetGo(actions[i].Target); }
                    if (before != null)
                        foreach (var s in Slot.Io.Simulators.All)
                            if (before.TryGetValue(s.Def.Id, out var b) && s.BytesIn > b) (_talkers.TryGetValue(s.Def.Id, out var set) ? set : _talkers[s.Def.Id] = []).Add(actions[i]);
                    To(from + gap * (i + 1), look);
                }
                To(from + ms, look);
            }
            void To(double at, Action? look)
            {
                look?.Invoke();
                while (look != null && drive.Over == null && at - drive.Now >= 1) { drive.PassUntil(Math.Min(at, drive.Now + 250)); look(); }
                drive.PassUntil(at);
            }

            if (simId == null) Use(0, Math.Max(phase, actions.Count * 1000.0)); // once through everything
            else
            {
                Use(0, phase);
                if (Sim() is { } sim && failure != null && drive.Over == null)
                {
                    foreach (var f in failure.Faults) sim.Faults.Inject(f);
                    if (failure.HangUp) sim.DisconnectClients();
                }
                Use(phase, phase);
                Sim()?.Faults.Clear();
                var (sent, got, since) = (Sim()?.BytesIn ?? 0, Sim()?.BytesOut ?? 0, drive.Now);
                var asked = false;
                Use(2 * phase, _o.RecoverSeconds * 1000.0, () =>
                {
                    if (recovered != null || Sim() is not { } s) return;
                    // A reply to something sent after it worked again; what the device sends by itself doesn't count.
                    if (!asked) { if (s.BytesIn <= sent) { got = s.BytesOut; return; } asked = true; }
                    if (s.BytesOut > got) recovered = Math.Round((drive.Now - since) / 1000, 1);
                });
            }
            var lights = drive.Over == null ? Lights() : new();
            if (failure == null && drive.Over == null)
            {
                // What blinks by itself can't be compared.
                for (var i = 0; i < 5 && drive.Over == null; i++)
                {
                    drive.PassUntil(drive.Now + QuietMs / 5.0 + i * 130);
                    foreach (var (k, v) in Lights()) if (lights.TryGetValue(k, out var had) && had != v) lights.Remove(k);
                }
                _lights = lights;
            }
            foreach (var n in drive.Notes) run.Note(n);
            return (new GradeCase { Faults = drive.Faults, Over = drive.Over, SlowestAnswerMs = drive.Slowest.Ms, SlowestAfter = drive.Slowest.After, Actions = done, RecoveredAfterSeconds = recovered }, lights);
        }

        private Dictionary<string, bool> Lights() => Slot.Devices.Where(d => d.Type != "EISC")
            .SelectMany(d => d.FeedbackSnapshot().Where(f => f.Value is bool).Select(f => (Name: $"{d.IpId:X2} {f.Key}", On: (bool)f.Value))).GroupBy(l => l.Name).ToDictionary(g => g.Key, g => g.First().On);

        private List<string>? Wiring()
        {
            var projects = PanelUi.ForSlot(Slot.Processor, Slot.Number).Where(p => p.Project != null).ToList();
            if (projects.Count == 0 || Slot.Runtime == null) return null;
            var res = new List<string>();
            foreach (var p in projects)
            {
                var r = PanelWiring.Check(Slot, p.IpId, p.Project!);
                res.AddRange(r.DeadControls.Concat(r.MissingFeedback).Concat(r.SmartObjects).Where(f => f.Severity != "info").Select(f => $"IP ID {p.IpId:X2}: {f.Message}"));
            }
            return res;
        }
    }
}
