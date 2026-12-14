namespace OpenVP.Core;

/// <summary>What to put in a coverage report.</summary>
/// <param name="Section">all, summary, controls, signals, symbols or panel (the real panel UI only).</param>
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
    IReadOnlyList<GroupCoverage>? SymbolGroups, IReadOnlyList<SignalCoverageRow>? Covered, IReadOnlyList<PanelUiCoverage>? PanelUi = null)
{
    /// <summary>
    /// Builds the report from a session's counters and the program as it is now: its signals, its generated panel (<see cref="AutoPanel"/>) and,
    /// for SIMPL Windows programs, its wiring (<see cref="IProgramGraphSource"/>). Signals named "0" and "1" (SIMPL Windows' constants) don't count.
    /// </summary>
    public static CoverageReport Build(int slot, string? program, string? kind, CoverageSnapshot snap, IReadOnlyList<SignalInfo> signals,
        AutoPanelModel? panel, ProgramGraph? graph, CoverageQuery? query = null, DateTimeOffset? now = null, IReadOnlyList<PanelUiCoverage>? panelUi = null)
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
            neverPressed, fbGaps, sigGaps, oneWay, neverEval, deadOut, inputs, groups, covered, panelUi is { Count: > 0 } ? panelUi : null);
    }
}

/// <param name="Id">The control id: pass it to press_panel_button (presses) or set_panel_control (sliders, text entry).</param>
/// <param name="Joins">The joins the control sends: d10, a1, so2.d1.</param>
public sealed record PanelUiControlGap(string Id, string Label, string Type, string Page, string Joins, string Tool);

/// <param name="Control">The control id, or null for a page's own join.</param>
/// <param name="Role">feedback, level, text, visibility, enable, page, list item n feedback.</param>
public sealed record PanelUiFeedbackGap(string? Control, string Label, string Type, string Page, string Join, string Role);

/// <param name="Shown">For a page or subpage with a join: whether it went high during coverage or is showing now. Null when it has no join.</param>
public sealed record PanelUiPageCoverage(string Page, string Kind, int Touchable, int Touched, int Feedback, int FeedbackChanged, bool? Shown);

/// <summary>
/// Panel UI coverage for one loaded smart-graphics panel project: which touchable controls were pressed or set while coverage was on (by
/// anyone: a real panel, MCP, a test suite, the debugger), which feedback joins the panel shows changed, and the untouched controls by page.
/// </summary>
/// <param name="Controls">Touchable controls (press, slider, text entry, list) and how many were touched.</param>
/// <param name="Feedback">Feedback, level, text, visibility, enable and page joins the panel shows, and how many changed.</param>
/// <param name="UntouchedByPage">Page name to "id label" of every touchable control nobody touched.</param>
public sealed record PanelUiCoverage(string IpId, string Project, string? ProgramIpId, CoverageRatio Controls, CoverageRatio Feedback, CoverageRatio? PagesShown,
    IReadOnlyList<PanelUiPageCoverage>? Pages, IReadOnlyDictionary<string, IReadOnlyList<string>>? UntouchedByPage, IReadOnlyList<PanelUiControlGap>? Untouched,
    IReadOnlyList<PanelUiFeedbackGap>? FeedbackNeverChanged, IReadOnlyList<string> Notes)
{
    /// <summary>
    /// Panel UI coverage for every smart-graphics project loaded for the slot (CH5 projects are web apps whose controls can't be listed).
    /// <paramref name="lists"/> false gives the ratios only (the summary section).
    /// </summary>
    public static IReadOnlyList<PanelUiCoverage> For(ProgramSlot slot, CoverageSnapshot snap, CoverageQuery? query = null, bool lists = true)
    {
        var res = new List<PanelUiCoverage>();
        IReadOnlyList<PanelUiProject> projects;
        try { projects = OpenVP.Core.PanelUi.ForSlot(slot.Processor, slot.Number); }
        catch (Exception) { return res; }
        foreach (var p in projects.Where(p => p.IsSmartGraphics))
            res.Add(Build(slot, p, snap, query ?? new CoverageQuery(), lists));
        return res;
    }

    private static PanelUiCoverage Build(ProgramSlot slot, PanelUiProject p, CoverageSnapshot snap, CoverageQuery q, bool lists)
    {
        var project = p.Project!;
        var notes = new List<string>();
        var dev = slot.FindPanelDevice(p.IpId);
        if (dev == null) notes.Add($"The program has no device at IP ID {p.IpId:X2}: nothing on this panel can be touched or change.");
        var ip = dev?.IpId;
        var stats = (snap.Joins ?? Array.Empty<DeviceJoinStat>()).Where(j => j.IpId == ip).ToDictionary(j => (j.Key, j.FromDevice));
        DeviceJoinStat? Stat(JoinKey k, bool from) => stats.GetValueOrDefault((k, from));
        bool Sent(JoinKey k) => Stat(k, true) is { } st && (k.Kind == SigKind.Digital ? st.WentHigh : st.Changes > 0);
        bool Changed(JoinKey k) => Stat(k, false) is { Changes: > 0 };

        var search = string.IsNullOrWhiteSpace(q.Search) ? null : q.Search.Trim();
        bool Hit(params string?[] xs) => search == null || xs.Any(x => x != null && x.Contains(search, StringComparison.OrdinalIgnoreCase));
        var max = Math.Clamp(q.Max, 1, 5000);

        var touch = new List<(PanelUiControl C, bool Done, List<JoinKey> Keys)>();
        var fb = new List<(PanelUiControl? C, SgPage? Pg, string Page, JoinKey Key, string Role, bool Done)>();
        foreach (var c in OpenVP.Core.PanelUi.Controls(project))
        {
            var j = c.Joins;
            var outs = new List<JoinKey>();
            if (c.Type == "list")
            {
                var n = Math.Clamp(c.Object.Items?.Count ?? 1, 1, 200);
                for (var i = 1; i <= n; i++)
                {
                    var (press, f) = OpenVP.Core.PanelUi.ListItemJoins(c.Object, i);
                    outs.Add(OpenVP.Core.PanelUi.Key(c, SigKind.Digital, press));
                    if (j.Feedback != 0 || j.SmartObject != 0) fb.Add((c, null, c.PageName, OpenVP.Core.PanelUi.Key(c, SigKind.Digital, f), $"list item {i} feedback", false));
                }
            }
            else if (j.Press != 0) outs.Add(OpenVP.Core.PanelUi.Key(c, SigKind.Digital, j.Press));
            if (j.AnalogOut != 0) outs.Add(OpenVP.Core.PanelUi.Key(c, SigKind.Analog, j.AnalogOut));
            if (j.SerialOut != 0) outs.Add(OpenVP.Core.PanelUi.Key(c, SigKind.Serial, j.SerialOut));
            if (OpenVP.Core.PanelUi.Touchable(c)) touch.Add((c, outs.Any(Sent), outs));
            void F(SigKind k, uint join, string role) { if (join != 0) fb.Add((c, null, c.PageName, OpenVP.Core.PanelUi.Key(c, k, join), role, false)); }
            if (c.Type != "list") F(SigKind.Digital, j.Feedback, "feedback");
            F(SigKind.Analog, j.AnalogIn, "level");
            F(SigKind.Serial, j.SerialIn, "text");
            F(SigKind.Digital, j.Visibility, "visibility");
            F(SigKind.Digital, j.Enable, "enable");
        }
        foreach (var pg in project.Pages.Where(x => x.Join != 0))
            fb.Add((null, pg, pg.Name, new JoinKey(SigKind.Digital, pg.Join), pg.Kind == "page" ? "page" : $"{pg.Kind} visibility", false));
        fb = fb.Select(f => f with { Done = Changed(f.Key) }).ToList();

        bool? Shown(SgPage pg)
        {
            if (pg.Join == 0) return null;
            var k = new JoinKey(SigKind.Digital, pg.Join);
            return Stat(k, false) is { WentHigh: true } || dev?.GetFeedback(k) is true;
        }
        var withJoin = project.Pages.Where(x => x.Join != 0).ToList();
        var pages = project.Pages.Select(pg => new PanelUiPageCoverage(pg.Name, pg.Kind,
            touch.Count(t => t.C.PageName == pg.Name), touch.Count(t => t.C.PageName == pg.Name && t.Done),
            fb.Count(f => f.C?.PageName == pg.Name), fb.Count(f => f.C?.PageName == pg.Name && f.Done), Shown(pg))).ToList();

        if (snap.Joins == null) notes.Add("This coverage session doesn't record device joins: start coverage again to count panel touches.");
        notes.Add("A control counts as touched when its press went high or its value was sent while coverage was on, by a real panel, MCP, a test suite or the debugger.");

        var untouched = touch.Where(t => !t.Done && Hit(t.C.Id, t.C.Label, t.C.PageName)).ToList();
        IReadOnlyDictionary<string, IReadOnlyList<string>>? byPage = null;
        if (lists)
            byPage = untouched.GroupBy(t => t.C.PageName).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Take(max).Select(t => $"{t.C.Id} {t.C.Label}").ToList());
        return new PanelUiCoverage($"{p.IpId:X2}", project.Name, ip is { } i2 ? $"{i2:X2}" : null,
            CoverageRatio.Of(touch.Count, touch.Count(t => t.Done)), CoverageRatio.Of(fb.Count, fb.Count(f => f.Done)),
            withJoin.Count == 0 ? null : CoverageRatio.Of(withJoin.Count, withJoin.Count(pg => Shown(pg) == true)),
            lists ? pages : null, byPage,
            lists ? untouched.Take(max).Select(t => new PanelUiControlGap(t.C.Id, t.C.Label, t.C.Type, t.C.PageName, string.Join(", ", t.Keys),
                t.C.Joins.Press != 0 || t.C.Type == "list" ? "press_panel_button" : "set_panel_control")).ToList() : null,
            lists ? fb.Where(f => !f.Done && Hit(f.C?.Id, f.C?.Label ?? f.Page, f.Page)).Take(max)
                .Select(f => new PanelUiFeedbackGap(f.C?.Id, f.C?.Label ?? f.Page, f.C?.Type ?? f.Pg!.Kind, f.Page, f.Key.ToString(), f.Role)).ToList() : null,
            notes);
    }
}
