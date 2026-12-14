namespace OpenVP.Core;

/// <summary>
/// One join a program uses on a device. <see cref="FromDevice"/> true: the program reads it (a press, level or text from the panel); false:
/// the program drives it (feedback, a level, text, a page or visibility join).
/// </summary>
/// <param name="Kind">Null when the program uses the number without saying which kind (a SIMPL# handler that compares <c>Sig.Number</c>).</param>
/// <param name="SmartObject">0: the device's own join; a number: that smart object's; <see cref="AnyObject"/>: some smart object whose ID the
/// program doesn't say; null: not known whether it is the device's or an object's.</param>
/// <param name="Source">Where the use was found: "wiring", "code", "observed".</param>
/// <param name="Signal">The program's name for it, when it has one (a SIMPL Windows signal).</param>
/// <param name="Live">False when the join is wired but goes nowhere (a SIMPL Windows signal on the device that no logic reads or drives).</param>
public sealed record ProgramJoin(SigKind? Kind, uint Join, uint? SmartObject, bool FromDevice, string Source, string? Signal = null, bool Live = true)
{
    /// <summary>"Some smart object" (the ID isn't known).</summary>
    public const uint AnyObject = uint.MaxValue;

    /// <summary>The join as people write it: d10, so2.a1, so?.d1 (some object), join 10 (kind not known).</summary>
    public string Text
    {
        get
        {
            var j = Kind is { } k ? $"{JoinKey.KindLetter(k)}{Join}" : $"join {Join} (kind not known)";
            return SmartObject switch
            {
                null or 0 => j,
                AnyObject => $"smart object ?.{j}",
                var so => $"so{so}.{j}"
            };
        }
    }

    /// <summary>Whether this program join is the device join <paramref name="key"/>.</summary>
    public bool Matches(JoinKey key) =>
        Join == key.Join && (Kind == null || Kind == key.Kind) &&
        SmartObject switch { null => true, AnyObject => key.SmartObject != 0, var so => so == key.SmartObject };
}

/// <summary>What a program uses on one device, as its runtime can tell (<see cref="IPanelJoinSource"/>).</summary>
/// <param name="SmartObjects">Smart object IDs the program knows on the device.</param>
/// <param name="Confidence">high, medium or low: how complete <see cref="Joins"/> is.</param>
/// <param name="Notes">What the list does and doesn't cover, in plain words.</param>
public sealed record ProgramJoinUse(IReadOnlyList<ProgramJoin> Joins, IReadOnlyCollection<uint> SmartObjects, string Confidence, IReadOnlyList<string> Notes);

/// <summary>Optional: a runtime that can say which joins its program uses on a device (for <see cref="PanelWiring"/>).</summary>
public interface IPanelJoinSource
{
    /// <summary>The joins the program uses on its device at <paramref name="ipId"/> (the program's IP ID), or null when it doesn't know.</summary>
    ProgramJoinUse? PanelJoins(uint ipId);
}

/// <summary>One mismatch between the panel project and the program.</summary>
/// <param name="Problem">dead-control, missing-feedback, unused-program-join, unknown-smart-object, smart-object-not-on-panel, no-program-device.</param>
/// <param name="Control">The control id (p1.3) for press_panel_button / get_panel_control; null for a page or a program join.</param>
/// <param name="Join">The device join (d10, a1, s5, so2.d1).</param>
/// <param name="Role">What the join does on the control: press, level out, text out, feedback, level, text, visibility, enable, page, list item n.</param>
/// <param name="Hint">A near miss worth checking (a join one off that the other side uses), or null.</param>
public sealed record PanelWiringFinding(string Problem, string Severity, string? Control, string? Label, string? Page, string? Type, string Join, string? Role,
    string Message, string Suggestion, string? Hint = null, string? Signal = null);

public sealed record PanelWiringSummary(int Controls, int Checked, int Ok, int DeadControls, int MissingFeedback, int UnusedProgramJoins, int SmartObjectMismatches);

/// <summary>The wiring check of one panel project against the slot's program (<see cref="PanelWiring.Check"/>).</summary>
/// <param name="ProgramIpId">The program's IP ID for the device (differs from <see cref="IpId"/> when the slot remaps IP IDs); null when it has none.</param>
/// <param name="Confidence">high (read from the program's wiring), medium (found in the program's code), low (only feedback the program has set so far).</param>
/// <param name="ReadsChecked">False when OpenVP can't tell which joins the program reads: dead controls and unused program inputs aren't reported then.</param>
/// <param name="Ok">Controls whose every join the program uses: "p1.2 Projector On".</param>
public sealed record PanelWiringReport(int Slot, string IpId, string? ProgramIpId, string Project, string? Program, string? Runtime, string Confidence, bool ReadsChecked,
    IReadOnlyList<string> Notes, PanelWiringSummary Summary, IReadOnlyList<PanelWiringFinding> DeadControls, IReadOnlyList<PanelWiringFinding> MissingFeedback,
    IReadOnlyList<PanelWiringFinding> UnusedProgramJoins, IReadOnlyList<PanelWiringFinding> SmartObjects, IReadOnlyList<string> Ok);

/// <summary>
/// Compares a loaded panel project (smart graphics: pages and objects with join numbers) with the program in the slot: controls whose press
/// the program never reads, feedback it never drives, program joins no panel object uses, smart-object IDs only one side knows, and near
/// misses (a join one off). What the program uses comes from its runtime (<see cref="IPanelJoinSource"/>: SIMPL Windows and compiled
/// programs read it from the wiring, SIMPL# from the code) plus every feedback join the program has set so far.
/// </summary>
public static class PanelWiring
{
    /// <summary>One join a panel object or page uses.</summary>
    private sealed record PanelJoin(PanelUiControl? Control, SgPage? PageObj, string Page, JoinKey Key, bool FromDevice, string Role);

    public static PanelWiringReport Check(ProgramSlot slot, uint ipId, SgProject project)
    {
        var rt = slot.Runtime ?? throw new PanelUiException($"Slot {slot.Number} has no program to check the panel against. Load one first (load_program).");
        var controls = PanelUi.Controls(project);
        var notes = new List<string>();
        var dev = slot.FindPanelDevice(ipId);
        if (dev == null)
        {
            var f = new PanelWiringFinding("no-program-device", "error", null, null, null, null, $"IP ID {ipId:X2}", null,
                $"The program has no device at IP ID {ipId:X2}, so nothing on this panel reaches it.",
                "Check the IP ID the panel project was loaded for against the program's IP table (get_ip_table / list_panels), or load the project for the right IP ID.");
            return new PanelWiringReport(slot.Number, $"{ipId:X2}", null, project.Name, rt.ProgramName, rt.Kind, "high", false,
                new[] { "The program has no device at this IP ID." }, new PanelWiringSummary(controls.Count, 0, 0, 0, 0, 0, 0),
                new[] { f }, Array.Empty<PanelWiringFinding>(), Array.Empty<PanelWiringFinding>(), Array.Empty<PanelWiringFinding>(), Array.Empty<string>());
        }
        if (dev.IpId != ipId) notes.Add($"The slot remaps IP ID {ipId:X2} to the program's IP ID {dev.IpId:X2}; the program's joins on {dev.IpId:X2} are checked.");

        // ---- what the program uses
        ProgramJoinUse? use = null;
        if (rt is IPanelJoinSource src)
        {
            try { use = src.PanelJoins(dev.IpId); }
            catch (Exception e) { notes.Add($"The program's joins couldn't be read ({e.Message}); only feedback it has set so far is used."); }
        }
        var joins = new List<ProgramJoin>(use?.Joins ?? Array.Empty<ProgramJoin>());
        foreach (var k in dev.FeedbackSnapshot().Keys)
            if (!joins.Any(j => !j.FromDevice && j.Live && j.Kind == k.Kind && j.Join == k.Join && j.SmartObject == k.SmartObject))
                joins.Add(new ProgramJoin(k.Kind, k.Join, k.SmartObject, false, "observed"));
        var readsChecked = use != null;
        var confidence = use?.Confidence ?? "low";
        if (use != null) notes.AddRange(use.Notes);
        else notes.Add($"{rt.Kind} program: OpenVP can't tell which joins this program reads, so dead controls and unused program inputs aren't reported. Feedback is checked against the joins the program has set so far (exercise the program, then check again).");

        var reads = joins.Where(j => j.FromDevice).ToList();
        var drives = joins.Where(j => !j.FromDevice).ToList();
        bool Reads(JoinKey k) => reads.Any(j => j.Live && j.Matches(k));
        bool Drives(JoinKey k) => drives.Any(j => j.Live && j.Matches(k));

        // ---- what the panel uses
        var panel = new List<PanelJoin>();
        foreach (var c in controls)
        {
            var j = c.Joins;
            void Add(SigKind kind, uint join, bool from, string role) { if (join != 0) panel.Add(new PanelJoin(c, null, c.PageName, PanelUi.Key(c, kind, join), from, role)); }
            if (c.Type == "list")
            {
                var n = Math.Clamp(c.Object.Items?.Count ?? 1, 1, 200);
                for (var i = 1; i <= n; i++)
                {
                    var (p, fb) = PanelUi.ListItemJoins(c.Object, i);
                    Add(SigKind.Digital, p, true, $"list item {i}");
                    if (j.Feedback != 0 || j.SmartObject != 0) Add(SigKind.Digital, fb, false, $"list item {i} feedback");
                }
            }
            else
            {
                Add(SigKind.Digital, j.Press, true, "press");
                Add(SigKind.Digital, j.Feedback, false, "feedback");
            }
            Add(SigKind.Analog, j.AnalogOut, true, "level out");
            Add(SigKind.Serial, j.SerialOut, true, "text out");
            Add(SigKind.Analog, j.AnalogIn, false, "level");
            Add(SigKind.Serial, j.SerialIn, false, "text");
            Add(SigKind.Digital, j.Visibility, false, "visibility");
            Add(SigKind.Digital, j.Enable, false, "enable");
        }
        foreach (var pg in project.Pages.Where(p => p.Join != 0))
            panel.Add(new PanelJoin(null, pg, pg.Name, new JoinKey(SigKind.Digital, pg.Join), false, pg.Kind == "page" ? "page" : $"{pg.Kind} visibility"));

        var unusedReads = reads.Where(r => r.Live && !panel.Any(p => p.FromDevice && r.Matches(p.Key))).ToList();
        var unusedDrives = drives.Where(d => d.Live && !panel.Any(p => !p.FromDevice && d.Matches(p.Key))).ToList();

        string? Near(PanelJoin pj, List<ProgramJoin> unused, List<ProgramJoin> all, string verb)
        {
            var k = pj.Key;
            // The same join, but wired to nothing in the program.
            var dead = all.FirstOrDefault(j => !j.Live && j.Matches(k));
            if (dead != null) return $"The program has {dead.Text}{(dead.Signal != null ? $" as signal \"{dead.Signal}\"" : "")}, but nothing in its logic {(pj.FromDevice ? "uses" : "drives")} that signal.";
            bool SameScope(ProgramJoin j) => j.SmartObject switch { null => true, ProgramJoin.AnyObject => k.SmartObject != 0, var so => so == k.SmartObject };
            foreach (var d in new[] { 1, 2 })
            {
                var near = unused.Where(j => (j.Kind == null || j.Kind == k.Kind) && SameScope(j) && Math.Abs((long)j.Join - k.Join) == d).OrderBy(j => j.Join).FirstOrDefault();
                if (near != null)
                    return $"The program {verb} {near.Text}{(near.Signal != null ? $" (\"{near.Signal}\")" : "")}, which nothing on this panel uses: off by {(d == 1 ? "one" : "two")}?";
            }
            var otherKind = unused.FirstOrDefault(j => j.Join == k.Join && j.Kind != null && j.Kind != k.Kind && SameScope(j));
            if (otherKind != null) return $"The program {verb} {otherKind.Text} (same number, other kind): is the join type right?";
            var otherObject = unused.FirstOrDefault(j => j.Join == k.Join && (j.Kind == null || j.Kind == k.Kind) && j.SmartObject is { } so && so != ProgramJoin.AnyObject && so != k.SmartObject);
            if (otherObject != null) return $"The program {verb} {otherObject.Text}: is the smart object ID right?";
            return null;
        }

        string Where(PanelJoin p) => p.Control != null ? $"{p.Control.Id} {p.Control.Type} \"{p.Control.Label}\" on {p.Page}" : $"{p.PageObj!.Kind} \"{p.Page}\"";

        var dead = new List<PanelWiringFinding>();
        var missing = new List<PanelWiringFinding>();
        var bad = new HashSet<PanelUiControl>();
        if (readsChecked)
            foreach (var p in panel.Where(p => p.FromDevice && !Reads(p.Key)))
            {
                bad.Add(p.Control!);
                dead.Add(new PanelWiringFinding("dead-control", "warning", p.Control!.Id, p.Control.Label, p.Page, p.Control.Type, p.Key.ToString(), p.Role,
                    $"{Where(p)} sends {p.Key} ({p.Role}), but the program never reads {p.Key} on this device: touching it does nothing.",
                    $"Wire {p.Key} in the program, or change the control's {p.Role} join to one the program reads.", Near(p, unusedReads, reads, "reads")));
            }
        foreach (var p in panel.Where(p => !p.FromDevice && !Drives(p.Key)))
        {
            if (p.Control != null) bad.Add(p.Control);
            var what = p.Role switch
            {
                "page" => "this page never shows from the program (the program never drives its page join)",
                "visibility" or "subpage visibility" or "popup visibility" => "it never shows or hides from the program",
                "enable" => "it is never enabled or disabled by the program",
                _ => "it never changes"
            };
            missing.Add(new PanelWiringFinding("missing-feedback", "warning", p.Control?.Id, p.Control?.Label ?? p.Page, p.Page, p.Control?.Type ?? p.PageObj!.Kind, p.Key.ToString(), p.Role,
                $"{Where(p)} shows {p.Key} ({p.Role}), but the program never drives {p.Key} on this device: {what}.",
                $"Drive {p.Key} from the program, or change the {p.Role} join to one the program drives.", Near(p, unusedDrives, drives, "drives")));
        }

        // ---- program joins no panel object uses
        var unused = new List<PanelWiringFinding>();
        string? ReverseHint(ProgramJoin j, IEnumerable<PanelWiringFinding> panelSide)
        {
            foreach (var d in new[] { 1, 2 })
            {
                var f = panelSide.FirstOrDefault(x => x.Control != null && x.Hint != null && x.Hint.Contains(j.Text, StringComparison.Ordinal)) ??
                        panelSide.FirstOrDefault(x => TryKey(x.Join) is { } k && (j.Kind == null || j.Kind == k.Kind) && Math.Abs((long)j.Join - k.Join) == d);
                if (f != null) return $"The panel's {f.Control ?? f.Page} \"{f.Label}\" uses {f.Join} instead: off by {(d == 1 ? "one" : "two")}?";
            }
            return null;
        }
        if (readsChecked)
            foreach (var j in Distinct(unusedReads))
                unused.Add(new PanelWiringFinding("unused-program-join", "info", null, null, null, null, j.Text, "program input",
                    $"The program reads {j.Text}{(j.Signal != null ? $" (\"{j.Signal}\")" : "")} on this device, but no control on the panel sends it.",
                    "A button, slider or text entry may be missing from the panel, or have the wrong join number.", ReverseHint(j, dead), j.Signal));
        foreach (var j in Distinct(unusedDrives))
            unused.Add(new PanelWiringFinding("unused-program-join", "info", null, null, null, null, j.Text, "program output",
                $"The program drives {j.Text}{(j.Signal != null ? $" (\"{j.Signal}\")" : "")} on this device, but nothing on the panel shows it.",
                "Feedback, a level, text or a page may be missing from the panel, or have the wrong join number.", ReverseHint(j, missing), j.Signal));

        // ---- smart objects
        var objects = new List<PanelWiringFinding>();
        var panelObjects = controls.Where(c => c.Joins.SmartObject != 0).GroupBy(c => c.Joins.SmartObject).ToDictionary(g => g.Key, g => g.ToList());
        var programObjects = new HashSet<uint>(use?.SmartObjects ?? Array.Empty<uint>());
        foreach (var j in joins) if (j.SmartObject is { } so && so != 0 && so != ProgramJoin.AnyObject) programObjects.Add(so);
        if (readsChecked)
            foreach (var (id, cs) in panelObjects.Where(kv => !programObjects.Contains(kv.Key)))
                objects.Add(new PanelWiringFinding("unknown-smart-object", "warning", cs[0].Id, cs[0].Label, cs[0].PageName, cs[0].Type, $"so{id}", "smart object",
                    $"The panel uses smart object {id} ({string.Join(", ", cs.Take(5).Select(c => $"{c.Id} \"{c.Label}\""))}), but the program never mentions smart object {id}.",
                    programObjects.Count > 0 ? $"The program knows smart object{(programObjects.Count == 1 ? "" : "s")} {string.Join(", ", programObjects.OrderBy(x => x))}: check the object ID in the panel project or the program." : "Check the object ID in the panel project and the program."));
        foreach (var id in programObjects.Where(id => !panelObjects.ContainsKey(id)).OrderBy(x => x))
            objects.Add(new PanelWiringFinding("smart-object-not-on-panel", "info", null, null, null, null, $"so{id}", "smart object",
                $"The program uses smart object {id} on this device, but the panel project has no object with ID {id}.",
                panelObjects.Count > 0 ? $"The panel's smart objects are {string.Join(", ", panelObjects.Keys.OrderBy(x => x))}: check the IDs match." : "The object may be missing from the panel, or belong to another panel."));
        // Smart-object joins are matched by ID only when the program names it; an unknown object makes its controls dead already.

        var checkedControls = controls.Where(c => panel.Any(p => p.Control == c)).ToList();
        var ok = checkedControls.Where(c => !bad.Contains(c) && (readsChecked || !panel.Any(p => p.Control == c && p.FromDevice))).Select(c => $"{c.Id} {c.Label}").ToList();
        if (!readsChecked)
        {
            var unknown = checkedControls.Count(c => !bad.Contains(c) && panel.Any(p => p.Control == c && p.FromDevice));
            if (unknown > 0) notes.Add($"{unknown} control{(unknown == 1 ? "" : "s")} that send{(unknown == 1 ? "s" : "")} presses or values weren't judged (reads unknown) and aren't in ok.");
        }
        if (project.Pages.Any(p => p.Join == 0 && p.Kind == "page") && project.Pages.Count > 1)
            notes.Add("Pages without a page join can only be reached by the panel's own page flips (not modelled), so they aren't checked.");

        return new PanelWiringReport(slot.Number, $"{ipId:X2}", $"{dev.IpId:X2}", project.Name, rt.ProgramName, rt.Kind, confidence, readsChecked, notes,
            new PanelWiringSummary(controls.Count, checkedControls.Count, ok.Count, dead.Count, missing.Count, unused.Count, objects.Count),
            dead, missing, unused, objects, ok);
    }

    private static IEnumerable<ProgramJoin> Distinct(IEnumerable<ProgramJoin> js)
    {
        var list = js.GroupBy(j => (j.Kind, j.Join, j.SmartObject)).Select(g => g.FirstOrDefault(x => x.Signal != null) ?? g.First()).ToList();
        // A vaguer entry (kind or object not known) adds nothing when an exact one for the same join is listed.
        bool Covered(ProgramJoin j) => (j.Kind == null || j.SmartObject is null or ProgramJoin.AnyObject) &&
            list.Any(x => x != j && x.Kind != null && x.SmartObject is { } so && so != ProgramJoin.AnyObject && j.Matches(new JoinKey(x.Kind.Value, x.Join, so)));
        return list.Where(j => !Covered(j)).OrderBy(j => j.SmartObject ?? 0).ThenBy(j => j.Kind ?? SigKind.Digital).ThenBy(j => j.Join).ToList();
    }

    private static JoinKey? TryKey(string text)
    {
        var t = text;
        uint so = 0;
        if (t.StartsWith("so", StringComparison.Ordinal) && t.IndexOf('.') is var dot and > 2 && uint.TryParse(t[2..dot], out so)) t = t[(dot + 1)..];
        if (t.Length < 2 || "das".IndexOf(t[0]) < 0 || !uint.TryParse(t[1..], out var n)) return null;
        return new JoinKey(JoinKey.ParseKind(t[..1]), n, so);
    }
}
