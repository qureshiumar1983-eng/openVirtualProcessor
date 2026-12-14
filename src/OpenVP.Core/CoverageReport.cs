namespace OpenVP.Core;

/// <summary>What to put in a coverage report.</summary>
/// <param name="Section">all, summary, controls, signals or symbols.</param>
/// <param name="Search">Only entries whose name, id, label, group or path contain this (case-insensitive).</param>
/// <param name="Max">At most this many entries per list.</param>
/// <param name="IncludeCovered">Also list every signal that did change, with its counters.</param>
public sealed record CoverageQuery(string Section = "all", string? Search = null, int Max = 50, bool IncludeCovered = false);

public sealed record CoverageRatio(int Total, int Covered, double Percent)
{
    public static CoverageRatio Of(int total, int covered) => new(total, covered, total == 0 ? 100 : Math.Round(100.0 * covered / total, 1));
}

/// <param name="Controls">Buttons, sliders and text fields of the generated panel that a tester drives, and how many were pressed or set.</param>
/// <param name="Feedback">Feedback the program sends to a panel or device, and how much of it changed.</param>
/// <param name="SymbolsEvaluated">Logic symbols at least one of whose inputs changed (so the symbol ran).</param>
/// <param name="SymbolsOutputChanged">Logic symbols at least one of whose outputs changed.</param>
public sealed record CoverageSummary(CoverageRatio Signals, CoverageRatio Controls, CoverageRatio Feedback, CoverageRatio DigitalsBothWays,
    CoverageRatio? SymbolsEvaluated, CoverageRatio? SymbolsOutputChanged);

/// <param name="Id">Pass to press_button (digital) or set_value (analog, serial).</param>
public sealed record ControlGap(string Id, string Label, string Kind, string Group, string Drives, string Tool);
public sealed record FeedbackGap(string Signal, string Kind, string Group, string? ControlId, object? Value, IReadOnlyList<string> DrivenBy);
public sealed record SignalGap(string Name, string Kind, object? Value);
public sealed record DigitalOneWay(string Name, bool WentHigh, bool WentLow, object? Value);
public sealed record SymbolPin(string Signal, bool Changed, object? Value, IReadOnlyList<string> DrivenBy);
/// <param name="TryDriving">Control ids or signal names upstream of the symbol's unchanged inputs that a tester can press or set to reach it.</param>
public sealed record SymbolGap(string Id, string Name, string Path, string Group, string Status, IReadOnlyList<SymbolPin> Inputs,
    IReadOnlyList<SymbolPin> Outputs, IReadOnlyList<string> TryDriving, string Hint);
public sealed record InputGap(string Signal, string Kind, string? ControlId, IReadOnlyList<string> Feeds);
public sealed record GroupCoverage(string Group, int Symbols, int Evaluated, int OutputChanged);
public sealed record SignalCoverageRow(string Name, string Kind, int Writes, int Changes, bool WentHigh, bool WentLow, int Distinct, bool DistinctCapped,
    DateTimeOffset? FirstChange, DateTimeOffset? LastChange);

/// <summary>A coverage report: summary percentages and the never-exercised controls, signals and symbols, each with what a test needs to reach it.</summary>
/// <param name="Counts">How many entries each list has before <see cref="CoverageQuery.Max"/> and the search cut it.</param>
public sealed record CoverageReport(int Slot, string? Program, string? Kind, bool Running, DateTimeOffset? Started, DateTimeOffset? Stopped, double Seconds,
    long Events, CoverageSummary Summary, IReadOnlyList<string> Notes, IReadOnlyDictionary<string, int> Counts, bool Truncated,
    IReadOnlyList<ControlGap>? NeverPressed, IReadOnlyList<FeedbackGap>? FeedbackNeverChanged,
    IReadOnlyList<SignalGap>? SignalsNeverChanged, IReadOnlyList<DigitalOneWay>? DigitalsOneWay,
    IReadOnlyList<SymbolGap>? SymbolsNeverEvaluated, IReadOnlyList<SymbolGap>? SymbolsOutputsNeverChanged, IReadOnlyList<InputGap>? InputsNeverDriven,
    IReadOnlyList<GroupCoverage>? SymbolGroups, IReadOnlyList<SignalCoverageRow>? Covered)
{
    /// <summary>
    /// Builds the report from a session's counters and the program as it is now: its signals, its generated panel (<see cref="AutoPanel"/>) and,
    /// for SIMPL Windows programs, its wiring (<see cref="IProgramGraphSource"/>). Signals named "0" and "1" (SIMPL Windows' constants) don't count.
    /// </summary>
    public static CoverageReport Build(int slot, string? program, string? kind, CoverageSnapshot snap, IReadOnlyList<SignalInfo> signals,
        AutoPanelModel? panel, ProgramGraph? graph, CoverageQuery? query = null, DateTimeOffset? now = null)
    {
        var q = query ?? new CoverageQuery();
        var section = (q.Section ?? "all").Trim().ToLowerInvariant();
        bool Want(string s) => section is "" or "all" || section == s;
        var max = Math.Clamp(q.Max, 1, 5000);
        var search = string.IsNullOrWhiteSpace(q.Search) ? null : q.Search.Trim();
        bool Hit(params string?[] xs) => search == null || xs.Any(x => x != null && x.Contains(search, StringComparison.OrdinalIgnoreCase));

        var notes = new List<string>();
        var counts = new Dictionary<string, int>();
        var truncated = false;
        List<T>? Cut<T>(string name, IEnumerable<T> all, bool want)
        {
            if (!want) return null;
            var list = all.ToList();
            counts[name] = list.Count;
            if (list.Count > max) truncated = true;
            return list.Take(max).ToList();
        }

        var sigs = signals.Where(s => s.Name is not ("0" or "1")).GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        SignalStat? StatOf(string name) => snap.Signals.GetValueOrDefault(name);
        bool Changed(string name) => StatOf(name) is { Changes: > 0 };
        bool Written(string name) => StatOf(name) is { Writes: > 0 };
        object? ValueOf(string name) => sigs.TryGetValue(name, out var s) ? s.Value : null;
        static bool Constant(string pin) => pin is "" or "0" or "1";

        // ---- the wiring: which signals logic drives, which feed devices, who drives what
        var logic = graph?.Symbols.Where(s => !s.Device).ToList() ?? new List<GraphSymbol>();
        var drivers = new Dictionary<string, List<GraphSymbol>>(StringComparer.Ordinal);
        var feeds = new Dictionary<string, List<GraphSymbol>>(StringComparer.Ordinal);
        var deviceOut = new Dictionary<string, string>(StringComparer.Ordinal);
        var deviceIn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sym in graph?.Symbols ?? Array.Empty<GraphSymbol>())
        {
            foreach (var o in sym.Outputs.Where(o => !Constant(o)))
                if (sym.Device) deviceOut.TryAdd(o, sym.Name);
                else (drivers.TryGetValue(o, out var l) ? l : drivers[o] = new()).Add(sym);
            foreach (var i in sym.Inputs.Where(i => !Constant(i)))
                if (sym.Device) deviceIn.Add(i);
                else (feeds.TryGetValue(i, out var l) ? l : feeds[i] = new()).Add(sym);
        }
        static string SymLabel(GraphSymbol s) => s.Path == s.Id ? $"{s.Name} [{s.Id}]" : $"{s.Path} ({s.Name})";
        IReadOnlyList<string> DrivenBy(string pin)
        {
            if (pin is "0" or "1") return new[] { "constant " + pin };
            if (pin == "") return Array.Empty<string>();
            var list = drivers.TryGetValue(pin, out var d) ? d.Select(SymLabel).ToList() : new List<string>();
            if (deviceOut.TryGetValue(pin, out var dev)) list.Add("device " + dev);
            if (list.Count == 0) list.Add("nothing in the program (set it with set_value or press_button)");
            return list;
        }

        // ---- controls: what a tester presses or sets, and the feedback the program shows
        var controlByDrive = new Dictionary<string, AutoControl>(StringComparer.Ordinal);
        var press = new List<(AutoControl C, string Group, bool Done)>();
        var feedback = new List<(string Signal, string Kind, string Group, string? Control, bool Done)>();
        foreach (var g in panel?.Groups ?? Array.Empty<AutoGroup>())
        {
            var group = g.Subtitle is { Length: > 0 } sub ? $"{g.Title} ({sub})" : g.Title;
            foreach (var c in g.Controls)
            {
                controlByDrive.TryAdd(c.DriveName, c);
                var joined = c.DriveName != c.FeedbackName;   // a device join: press one signal, read another
                var byLogic = graph != null && drivers.ContainsKey(c.DriveName);
                if (joined || !byLogic)
                {
                    var st = StatOf(c.DriveName);
                    var done = c.Kind == "digital" ? st is { WentHigh: true } : st is { Writes: > 0 };
                    press.Add((c, group, done));
                }
                if (joined ? sigs.ContainsKey(c.FeedbackName) : byLogic && deviceIn.Contains(c.FeedbackName))
                    feedback.Add((c.FeedbackName, c.Kind, group, joined ? c.Id : null, Changed(c.FeedbackName)));
            }
        }
        if (panel?.Truncated == true) notes.Add($"The generated panel was cut off at {AutoPanel.MaxControls} controls; controls past that aren't counted.");

        // ---- signals
        var sigList = sigs.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var digitalsChanged = sigList.Where(s => s.Kind == SigKind.Digital && Changed(s.Name)).ToList();
        var bothWays = digitalsChanged.Count(s => StatOf(s.Name) is { WentHigh: true, WentLow: true });

        // ---- symbols
        var symRows = new List<(GraphSymbol S, bool Evaluated, bool OutChanged, bool StartupOnly)>();
        foreach (var s in logic)
        {
            var live = s.Inputs.Where(i => !Constant(i)).ToList();
            var st = snap.Symbols.GetValueOrDefault(s.Id);
            var evaluated = live.Any(Written) || st is { OutputWrites: > 0 };
            var wiredOut = s.Outputs.Where(o => !Constant(o)).ToList();
            var outChanged = st is { OutputChanges: > 0 } || (wiredOut.Count == 0 && evaluated);
            symRows.Add((s, evaluated, outChanged, live.Count == 0 && !evaluated));
        }
        var counted = symRows.Where(r => !r.StartupOnly).ToList();
        var startupOnly = symRows.Count - counted.Count;
        if (startupOnly > 0) notes.Add($"{startupOnly} symbol{(startupOnly == 1 ? " has" : "s have")} only constant inputs (they act once at program start) and aren't counted; restart the program with coverage on to see them run.");

        IReadOnlyList<string> TryDriving(GraphSymbol s)
        {
            var found = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(s.Inputs.Where(i => !Constant(i) && !Written(i)));
            var visits = 0;
            while (queue.Count > 0 && found.Count < 8 && visits++ < 400)
            {
                var pin = queue.Dequeue();
                if (!seen.Add(pin)) continue;
                if (!drivers.TryGetValue(pin, out var up))
                {
                    found.Add(controlByDrive.TryGetValue(pin, out var c) ? c.Id : pin);
                    continue;
                }
                foreach (var u in up) foreach (var i in u.Inputs.Where(i => !Constant(i))) queue.Enqueue(i);
            }
            return found;
        }

        SymbolGap Gap(GraphSymbol s, bool evaluated)
        {
            var ins = s.Inputs.Where(i => i != "").Select(i => new SymbolPin(i, Changed(i), ValueOf(i), DrivenBy(i))).ToList();
            var outs = s.Outputs.Where(o => !Constant(o)).Select(o => new SymbolPin(o, Changed(o), ValueOf(o), Array.Empty<string>())).ToList();
            var tryDriving = TryDriving(s);
            string hint;
            if (!evaluated)
                hint = tryDriving.Count > 0
                    ? $"None of its inputs changed. Drive {string.Join(", ", tryDriving.Take(4))} (press_button for a digital, set_value otherwise) to reach it."
                    : "None of its inputs changed, and they're only driven by logic that never ran: see drivenBy and reach that logic first.";
            else
            {
                var live = ins.Where(p => !Constant(p.Signal)).ToList();
                hint = $"{live.Count(p => p.Changed)} of {live.Count} inputs changed but no output did. Try other combinations, orders or values of its inputs" +
                    (tryDriving.Count > 0 ? $"; unchanged inputs can be reached from {string.Join(", ", tryDriving.Take(4))}." : ".");
            }
            return new SymbolGap(s.Id, s.Name, s.Path, s.Group, evaluated ? "evaluated, outputs never changed" : "never evaluated", ins, outs, tryDriving, hint);
        }

        var summary = new CoverageSummary(
            CoverageRatio.Of(sigList.Count, sigList.Count(s => Changed(s.Name))),
            CoverageRatio.Of(press.Count, press.Count(p => p.Done)),
            CoverageRatio.Of(feedback.Count, feedback.Count(f => f.Done)),
            CoverageRatio.Of(digitalsChanged.Count, bothWays),
            graph == null ? null : CoverageRatio.Of(counted.Count, counted.Count(r => r.Evaluated)),
            graph == null ? null : CoverageRatio.Of(counted.Count, counted.Count(r => r.OutChanged)));

        if (snap.Started == null) notes.Add("Coverage hasn't been started on this slot: call start_coverage (POST /api/slots/{n}/coverage/start), exercise the program, then read this again.");
        else if (!snap.Running) notes.Add("Coverage is stopped: these are the counters up to when it stopped.");
        if (snap.Reloaded) notes.Add("The program was reloaded or restarted since coverage started: counters include the earlier run. Start again with reset for a clean count.");
        if (graph == null && kind == "SIMPL#")
            notes.Add("SIMPL# program: coverage is per signal and panel join, not per line of code. OpenVP only knows the joins the program or a panel has used, so a join nobody has touched yet isn't listed.");

        var neverPressed = Cut("neverPressed", press.Where(p => !p.Done && Hit(p.C.Id, p.C.Label, p.Group, p.C.DriveName))
            .Select(p => new ControlGap(p.C.Id, p.C.Label, p.C.Kind, p.Group, p.C.DriveName, p.C.Kind == "digital" ? "press_button" : "set_value")), Want("controls"));
        var fbGaps = Cut("feedbackNeverChanged", feedback.Where(f => !f.Done && Hit(f.Signal, f.Group, f.Control))
            .Select(f => new FeedbackGap(f.Signal, f.Kind, f.Group, f.Control, ValueOf(f.Signal), graph == null ? Array.Empty<string>() : DrivenBy(f.Signal))), Want("controls"));
        var sigGaps = Cut("signalsNeverChanged", sigList.Where(s => !Changed(s.Name) && Hit(s.Name))
            .Select(s => new SignalGap(s.Name, AutoPanel.KindName(s.Kind), s.Value)), Want("signals"));
        var oneWay = Cut("digitalsOneWay", digitalsChanged.Where(s => StatOf(s.Name) is { } st && !(st.WentHigh && st.WentLow) && Hit(s.Name))
            .Select(s => { var st = StatOf(s.Name)!; return new DigitalOneWay(s.Name, st.WentHigh, st.WentLow, s.Value); }), Want("signals"));
        var covered = Cut("covered", sigList.Where(s => Changed(s.Name) && Hit(s.Name)).Select(s =>
        {
            var st = StatOf(s.Name)!;
            return new SignalCoverageRow(s.Name, AutoPanel.KindName(s.Kind), st.Writes, st.Changes, st.WentHigh, st.WentLow, st.Distinct, st.DistinctCapped, st.FirstChange, st.LastChange);
        }), Want("signals") && q.IncludeCovered);

        var wantSym = Want("symbols") && graph != null;
        IEnumerable<(GraphSymbol S, bool Evaluated, bool OutChanged, bool StartupOnly)> Ordered(IEnumerable<(GraphSymbol S, bool Evaluated, bool OutChanged, bool StartupOnly)> rows) =>
            rows.Where(r => Hit(r.S.Id, r.S.Name, r.S.Path, r.S.Group)).OrderBy(r => r.S.Group, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.S.Path, StringComparer.OrdinalIgnoreCase);
        var neverEval = Cut("symbolsNeverEvaluated", Ordered(counted.Where(r => !r.Evaluated)).Select(r => Gap(r.S, false)), wantSym);
        var deadOut = Cut("symbolsOutputsNeverChanged", Ordered(counted.Where(r => r.Evaluated && !r.OutChanged)).Select(r => Gap(r.S, true)), wantSym);
        var inputs = Cut("inputsNeverDriven", feeds.Keys.Where(i => !drivers.ContainsKey(i) && !Written(i) && Hit(i, controlByDrive.GetValueOrDefault(i)?.Id))
            .OrderBy(i => i, StringComparer.OrdinalIgnoreCase)
            .Select(i => new InputGap(i, sigs.TryGetValue(i, out var si) ? AutoPanel.KindName(si.Kind) : "", controlByDrive.GetValueOrDefault(i)?.Id,
                feeds[i].Select(SymLabel).Take(10).ToList())), wantSym);
        var groups = Cut("symbolGroups", counted.GroupBy(r => r.S.Group.Length == 0 ? "(top level)" : r.S.Group, StringComparer.OrdinalIgnoreCase)
            .Where(g => Hit(g.Key)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GroupCoverage(g.Key, g.Count(), g.Count(r => r.Evaluated), g.Count(r => r.OutChanged))), wantSym);

        var end = snap.Stopped ?? now ?? DateTimeOffset.Now;
        return new CoverageReport(slot, program, kind, snap.Running, snap.Started, snap.Stopped,
            snap.Started is { } st0 ? Math.Round((end - st0).TotalSeconds, 1) : 0, snap.Events, summary, notes, counts, truncated,
            neverPressed, fbGaps, sigGaps, oneWay, neverEval, deadOut, inputs, groups, covered);
    }
}
