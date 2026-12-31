using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Tools that help an AI assistant find out why a program does what it does, not just that it does: explain a signal's value from the
/// wiring and the trace, list what changed since a mark, diff the state against a checkpoint, find where a signal is used, and look at
/// the panel. All of them only read (View), like the debugger endpoints they mirror (GET /why, /graph, /signals, /autopanel).
/// </summary>
public sealed partial class OpenVpTools
{
    /// <summary>The MCP side's per-slot state: its change journal and its checkpoints. Keyed by the slot object, so each server has its own.</summary>
    private sealed class DebugState(ProgramSlot slot)
    {
        public SignalJournal Journal { get; } = new(slot);
        public SignalCheckpoints Checkpoints { get; } = new();
        /// <summary>Made by the first wait_for_event (OpenVpTools.Events.cs).</summary>
        public OpenVP.Core.Events.SlotEventFeed? Events;
    }

    private static readonly ConditionalWeakTable<ProgramSlot, DebugState> DebugStates = new();
    private static DebugState StateOf(ProgramSlot s) => DebugStates.GetValue(s, x => new DebugState(x));

    // ------------------------------------------------------------------ explain_signal

    [McpServerTool(Name = "explain_signal", Title = "Explain a signal's value", ReadOnly = true, Idempotent = true)]
    [Description("Answers \"why is X high?\" or \"why didn't X change?\". Walks back from a signal through the program's logic: the symbol that drives it, each of its inputs with its current value, and which inputs are the reason (e.g. the AND is low because its input 2, Proj_On, is low), then the same for those inputs, to a depth limit. Also gives the history from the trace when there is one: the chain of changes back to the panel press, force, timer or start-up that caused it. For SIMPL# programs there is no logic graph; it says which device join the signal is and who last set it. Use find_signals first if you don't know the exact name. Calling it starts change recording for the slot, so if there's no history yet, repeat the action and ask again.")]
    public object ExplainSignal(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Signal name (e.g. Proj_Power_On, IPID03.in.d5), or a control id/label (its feedback signal is explained).")] string signal,
        [Description("How many symbols to walk back (default 4, at most 8).")] int depth = 4,
        [Description("At most this many signals in the answer (default 60).")] int maxNodes = 60)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var rt = s.Runtime ?? throw new McpException($"Slot {slot} has no program.");
        var name = SignalName(s, signal);
        var st = StateOf(s);
        var startedNow = st.Journal.Touch();
        var values = Snapshot(s);
        object? Value(string n) => values.TryGetValue(n, out var v) ? v : null;
        var rows = TraceRows(s, st);
        var last = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var r in rows) last[r.Signal] = r.Time;
        var graph = GraphOf(rt);
        var comments = CommentsOf(rt);

        var why = WhyChain.Build(name, new WhyContext
        {
            Graph = graph, RuntimeKind = rt.Kind, Trace = rows,
            CurrentValue = n => Value(n) is { } v ? TraceRow.Normalize(v is bool ? "Digital" : v is string ? "Serial" : "Analog", v) : null,
            ClientsOf = ip => ClientsOf(s, ip),
            TraceAvailable = rows.Count > 0 || st.Journal.Recording
        });
        var history = new { summary = why.Summary, complete = why.Complete, note = why.Note,
            steps = why.Steps.Select(x => new { kind = x.Kind, signal = x.Signal, value = x.Value, time = x.Time, text = x.Text, symbol = x.Symbol, cause = x.Cause }) };
        var recordingNote = startedNow ? "OpenVP started recording this slot's signal changes just now, so there's no history yet: repeat the action (press_button, set_value) and call explain_signal again to see what caused the change." : null;
        var lastChange = rows.LastOrDefault(r => r.Signal == name);
        var lastWriter = lastChange == null ? null : new { time = lastChange.Time, value = lastChange.ValueText, source = lastChange.Source, symbol = lastChange.Symbol, cause = lastChange.Cause };

        if (graph == null)
        {
            var join = Regex.Match(name, @"^IPID([0-9A-Fa-f]{2,})\.(in|out)\.(?:so(\d+)\.)?([das])(\d+)$");
            object? joinInfo = join.Success ? new
            {
                ipId = join.Groups[1].Value.ToUpperInvariant(),
                direction = join.Groups[2].Value == "in" ? "feedback: the program sets it, the panel/device shows it" : "input: the panel/device sets it, the program reacts",
                smartObject = join.Groups[3].Success ? join.Groups[3].Value : null,
                join = $"{join.Groups[4].Value}{join.Groups[5].Value}",
                device = uint.TryParse(join.Groups[1].Value, NumberStyles.HexNumber, null, out var ip) && s.FindDevice(ip) is { } d ? $"{d.Type} {d.Description}".Trim() : null
            } : null;
            return new
            {
                slot, signal = name, value = SignalExplain.Show(Value(name)), kind = rt.Kind, graphAvailable = false,
                summary = why.Summary,
                note = $"{rt.Kind} programs don't expose their logic as a graph (their logic is compiled code), so OpenVP can't walk back through it. It can say which device join this is, when it last changed and who set it (the program or a device), from the trace." + (recordingNote != null ? " " + recordingNote : ""),
                join = joinInfo, lastChange = lastWriter, history
            };
        }

        var tree = SignalExplain.Explain(graph, name, Value, Math.Clamp(depth, 1, 8), Math.Clamp(maxNodes, 1, 400), n => last.TryGetValue(n, out var t) ? t : null, comments);
        var reasons = tree.Drivers.Select(d => d.Verdict).ToList();
        return new
        {
            slot, signal = name, value = SignalExplain.Show(Value(name)), kind = rt.Kind, graphAvailable = true,
            summary = string.Join(" ", reasons.DefaultIfEmpty(tree.Stop ?? $"{name} is {SignalExplain.Show(Value(name))}.")) + (why.Steps.Any(x => x.Kind != "none") ? " History: " + why.Summary : ""),
            note = recordingNote,
            logic = tree, lastChange = lastWriter, history
        };
    }

    // ------------------------------------------------------------------ trace_signals

    [McpServerTool(Name = "trace_signals", Title = "Signal changes since a mark", ReadOnly = true)]
    [Description("Lists the signal changes in a slot, in order with times, value, source and the symbol that caused each one: since a mark, or in the last N milliseconds, optionally only signals matching a search. Every call returns a new 'mark': pass it as 'since' on a later call to get exactly what changed in between (e.g. call once to get a mark, press buttons, then ask what changed since). Recording starts on the first call (or on explain_signal) and stops by itself after 15 minutes without a call; it keeps the last 20,000 changes. Call it with max 0 just to take a mark.")]
    public object TraceSignals(
        [Description("Slot number, 1-based.")] int slot,
        [Description("A mark from an earlier call: only changes after it.")] long? since = null,
        [Description("Only changes in the last this-many milliseconds.")] int? lastMs = null,
        [Description("Only signals whose name contains every word of this (case-insensitive, * matches anything).")] string? search = null,
        [Description("At most this many changes, the newest ones (default 200, at most 5000; 0 for none, just a mark).")] int max = 200)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var j = StateOf(s).Journal;
        var startedNow = j.Touch();
        var mark = j.Mark;
        var all = j.Read(since).Where(e => e.Seq < mark);
        if (lastMs is { } ms) { var from = DateTimeOffset.Now.AddMilliseconds(-Math.Clamp(ms, 0, 86_400_000)); all = all.Where(e => e.Event.Time >= from); }
        if (!string.IsNullOrWhiteSpace(search)) all = all.Where(e => SignalExplain.Matches(e.Event.Signal, search));
        var list = all.ToList();
        var take = Math.Clamp(max, 0, 5000);
        var shown = list.Skip(Math.Max(0, list.Count - take)).ToList();
        var first = shown.FirstOrDefault()?.Event.Time;
        var notes = new List<string>();
        if (startedNow) notes.Add("Recording started with this call, so there are no earlier changes. Do something (press_button, set_value), then call again with since=" + mark + ".");
        else if (since is { } m && m < j.StartedAtSeq) notes.Add("Recording stopped (15 minutes without a call) and started again after your mark, so changes in between weren't recorded.");
        else if (since is { } m2 && m2 < j.Oldest && list.Count > 0) notes.Add("More than 20,000 changes happened since your mark; the oldest of them were dropped.");
        if (list.Count > shown.Count) notes.Add($"{list.Count} changes matched; only the newest {shown.Count} are listed. Narrow it with search, or take marks closer together.");
        return new
        {
            slot, mark, recordingSince = j.Since, matched = list.Count, returned = shown.Count, truncated = list.Count > shown.Count,
            note = notes.Count > 0 ? string.Join(" ", notes) : null,
            changes = shown.Select(e => new
            {
                seq = e.Seq, time = e.Event.Time, ms = first == null ? 0 : (long)(e.Event.Time - first.Value).TotalMilliseconds,
                signal = e.Event.Signal, kind = AutoPanel.KindName(e.Event.Kind), value = TraceRow.Normalize(e.Event.Kind.ToString(), e.Event.Value),
                source = e.Event.Source, via = e.Event.Symbol, cause = e.Event.Cause, depth = e.Event.Depth
            })
        };
    }

    // ------------------------------------------------------------------ diff_state

    [McpServerTool(Name = "diff_state", Title = "Checkpoint and diff signal values", ReadOnly = true)]
    [Description("Saves a named checkpoint of every signal's value in a slot, and diffs the current values against it (or two checkpoints against each other): which signals changed (before and after), appeared and disappeared. Typical use: save 'before', run a test, diff against 'before'. Checkpoints are kept in memory per slot (at most 20, the oldest is dropped; lost when OpenVP restarts). Actions: save, diff (default), list, delete.")]
    public object DiffState(
        [Description("Slot number, 1-based.")] int slot,
        [Description("save, diff, list or delete (default diff).")] string action = "diff",
        [Description("The checkpoint's name. For diff, leave out to use the newest checkpoint.")] string? name = null,
        [Description("For diff: a second checkpoint to compare 'name' with, instead of the current values.")] string? to = null,
        [Description("For diff: only signals whose name contains every word of this (case-insensitive, * matches anything).")] string? search = null,
        [Description("For diff: at most this many entries per list (default 200).")] int max = 200)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var cps = StateOf(s).Checkpoints;
        var a = (action ?? "diff").Trim().ToLowerInvariant();
        string Program() => s.Runtime?.ProgramName ?? "";
        switch (a)
        {
            case "save":
            {
                if (s.Runtime == null) throw new McpException($"Slot {slot} has no program.");
                var n = string.IsNullOrWhiteSpace(name) ? "checkpoint" : name.Trim();
                if (n.Length > 80) n = n[..80];
                var cp = cps.Save(n, Program(), Snapshot(s));
                return new { slot, saved = cp.Name, taken = cp.Taken, signals = cp.Values.Count, checkpoints = cps.List().Select(c => c.Name) };
            }
            case "list":
                return new { slot, checkpoints = cps.List().Select(c => new { name = c.Name, taken = c.Taken, program = c.Program, signals = c.Values.Count }) };
            case "delete":
                if (string.IsNullOrWhiteSpace(name)) throw new McpException("Say which checkpoint to delete (name).");
                return new { slot, deleted = cps.Delete(name.Trim()) };
            case "diff":
            {
                var from = string.IsNullOrWhiteSpace(name) ? cps.List().LastOrDefault() : cps.Get(name.Trim());
                if (from == null) throw new McpException(string.IsNullOrWhiteSpace(name) ? "There's no checkpoint yet. Save one first: diff_state with action save." : $"There's no checkpoint \"{name}\". Saved: {string.Join(", ", cps.List().Select(c => c.Name).DefaultIfEmpty("none"))}.");
                IReadOnlyDictionary<string, object> after; string toName; string toProgram;
                if (!string.IsNullOrWhiteSpace(to))
                {
                    var t = cps.Get(to.Trim()) ?? throw new McpException($"There's no checkpoint \"{to}\".");
                    after = t.Values; toName = t.Name; toProgram = t.Program;
                }
                else
                {
                    if (s.Runtime == null) throw new McpException($"Slot {slot} has no program to compare with.");
                    after = Snapshot(s); toName = "now"; toProgram = Program();
                }
                var d = SignalCheckpoints.Diff(from.Values, after);
                bool Keep(string sig) => string.IsNullOrWhiteSpace(search) || SignalExplain.Matches(sig, search);
                var cap = Math.Clamp(max, 1, 10_000);
                var changed = d.Changed.Where(x => Keep(x.Signal)).ToList();
                var appeared = d.Appeared.Where(x => Keep(x.Signal)).ToList();
                var gone = d.Disappeared.Where(x => Keep(x.Signal)).ToList();
                return new
                {
                    slot, from = from.Name, fromTaken = from.Taken, to = toName,
                    note = from.Program != toProgram ? $"The checkpoint was taken with program \"{from.Program}\" and is compared with \"{toProgram}\"." : null,
                    counts = new { changed = changed.Count, appeared = appeared.Count, disappeared = gone.Count },
                    truncated = changed.Count > cap || appeared.Count > cap || gone.Count > cap,
                    changed = changed.Take(cap).Select(x => new { signal = x.Signal, before = x.Before, after = x.After }),
                    appeared = appeared.Take(cap).Select(x => new { signal = x.Signal, value = x.Value }),
                    disappeared = gone.Take(cap).Select(x => new { signal = x.Signal, value = x.Value })
                };
            }
            default: throw new McpException("action must be save, diff, list or delete.");
        }
    }

    // ------------------------------------------------------------------ find_signals

    [McpServerTool(Name = "find_signals", Title = "Find signals and where they're used", ReadOnly = true, Idempotent = true)]
    [Description("Searches a slot's signal names (and the notes added to signals in the debugger) and, for SIMPL Windows and compiled programs, symbol names, positions and the comments written on symbols. For each matching signal: its kind and current value, the symbols that drive it and the symbols that read it (with pin numbers). Matching symbols are listed with their inputs and outputs. Use it to find the exact name before explain_signal, or to see what a signal affects.")]
    public object FindSignals(
        [Description("Slot number, 1-based.")] int slot,
        [Description("Words to look for (all must match, case-insensitive, * matches anything), e.g. 'proj power' or 'vol*fb'.")] string query,
        [Description("At most this many signals and this many symbols (default 30, at most 500).")] int max = 30)
    {
        bridge.Require(Perm.View, slot);
        if (string.IsNullOrWhiteSpace(query)) throw new McpException("Give some words to look for.");
        var s = P.Slot(slot);
        var rt = s.Runtime ?? throw new McpException($"Slot {slot} has no program.");
        var cap = Math.Clamp(max, 1, 500);
        var graph = GraphOf(rt);
        var comments = CommentsOf(rt);
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        try { notes = new BookmarkStore(P.DataDirectory).Get(rt.ProgramName).Notes; } catch { /* no notes */ }
        var signals = rt.GetSignals();
        var values = signals.GroupBy(x => x.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var (drivers, readers) = graph == null ? (new(), new()) : SignalExplain.Uses(graph, comments);

        var names = new HashSet<string>(values.Keys, StringComparer.Ordinal);
        if (graph != null) names.UnionWith(graph.Signals.Select(g => g.Name));
        var hits = names.Where(n => SignalExplain.Matches(n, query) || (notes.TryGetValue(n, out var note) && SignalExplain.Matches(note, query)))
            .OrderBy(n => n.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : n.StartsWith(query.Trim(), StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        object Use(SignalUse u) => new { symbol = u.Symbol, name = u.Name, path = u.Path, device = u.Device, pin = u.Pin, comment = u.Comment };
        var symHits = graph?.Symbols.Where(x => SignalExplain.Matches($"{x.Name} {x.Path} {x.Id} {(comments != null && comments.TryGetValue(x.Id, out var c) ? c : "")}", query)).ToList() ?? new();
        string? Val(string n) => values.TryGetValue(n, out var v) ? SignalExplain.Show(v.Value) : null;
        // Panels' smart-object / CH5 contract joins: matched by their join name (IPIDA4.in.so3.d1) or contract name.
        var contractHits = ContractSignals.List(s, new Ch5Panels(P.DataDirectory))
            .Where(j => SignalExplain.Matches(j.Signal, query) || (j.Contract != null && SignalExplain.Matches(j.Contract, query))).ToList();
        return new
        {
            slot, program = rt.ProgramName, graphAvailable = graph != null,
            note = graph == null ? $"{rt.Kind} programs don't expose their logic as a graph, so only signal names and values are searched; drivers and readers aren't known." : null,
            signalsFound = hits.Count, symbolsFound = symHits.Count, contractJoinsFound = contractHits.Count,
            contractJoins = contractHits.Take(cap).Select(j => new
            {
                signal = j.Signal, contract = j.Contract, direction = j.Event ? "event (panel -> program)" : "state (program -> panel)",
                kind = AutoPanel.KindName(j.Key.Kind), value = SignalExplain.Show(j.Value)
            }),
            signals = hits.Take(cap).Select(n => new
            {
                name = n, kind = values.TryGetValue(n, out var v) ? AutoPanel.KindName(v.Kind) : null, value = Val(n),
                note = notes.GetValueOrDefault(n),
                drivenBy = drivers.GetValueOrDefault(n)?.Take(10).Select(Use),
                readBy = readers.GetValueOrDefault(n)?.Take(20).Select(Use),
                readers = readers.GetValueOrDefault(n)?.Count ?? 0
            }),
            symbols = symHits.Take(cap).Select(x => new
            {
                symbol = x.Id, name = x.Name, path = x.Path, group = x.Group, device = x.Device,
                comment = comments != null && comments.TryGetValue(x.Id, out var cm) ? cm : null,
                inputs = x.Inputs.Select((p, i) => (p, i)).Where(t => t.p.Length > 0).Take(40).Select(t => new { pin = t.i + 1, signal = t.p, value = t.p is "0" or "1" ? t.p : Val(t.p) }),
                outputs = x.Outputs.Select((p, i) => (p, i)).Where(t => t.p.Length > 0).Take(40).Select(t => new { pin = t.i + 1, signal = t.p, value = Val(t.p) })
            })
        };
    }

    // ------------------------------------------------------------------ panel_screenshot

    [McpServerTool(Name = "panel_screenshot", Title = "Screenshot the panel", ReadOnly = true)]
    [Description("A picture (PNG) of the slot's touch panel as a person sees it, with the feedback the program shows now: the uploaded panel project (smart graphics .vtz/.c3p, or CH5) when there is one, else the generated test panel. It also returns the panel as text: pages, buttons with labels and on/off state, slider levels and text. Taking the picture needs Chrome, Edge or Chromium on the OpenVP computer; without one you get the text and the reason. Use output 'text' for the text only (cheaper).")]
    public async Task<CallToolResult> PanelScreenshot(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID (hex, e.g. 03), when the slot has more than one panel project. For the generated panel it shows only that IP ID's controls.")] string? ipId = null,
        [Description("Smart-graphics page: its number (1-based) or name. For the generated panel: a search that picks groups of controls.")] string? page = null,
        [Description("image (picture plus a short caption, default), text (the panel as text only) or both.")] string output = "image",
        [Description("Width of the screen in pixels (default 1024).")] int width = 1024,
        [Description("Height of the screen in pixels (default 600; the generated panel is captured to its full height, up to 4000).")] int height = 600,
        [Description("How long to let the page load and receive feedback before taking the picture, in ms (default 1500).")] int settleMs = 1500)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var mode = (output ?? "image").Trim().ToLowerInvariant();
        if (mode is not ("image" or "text" or "both")) throw new McpException("output must be image, text or both.");
        uint? ip = null;
        if (!string.IsNullOrWhiteSpace(ipId))
        {
            if (!uint.TryParse(ipId.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, null, out var v) || v is 0 or > 0xFE)
                throw new McpException("ipId is two hex digits, 01 to FE.");
            ip = v;
        }

        // What to show: a smart-graphics project, a CH5 project, or the generated panel.
        var sgStore = new SmartGraphicsStore(P.DataDirectory);
        var ch5 = new Ch5Panels(P.DataDirectory);
        var sgList = sgStore.List().Where(i => i.Slot == slot && (ip == null || i.IpId == ip)).ToList();
        var ch5List = ch5.List().Where(i => i.Slot == slot && (ip == null || i.IpId == ip)).ToList();
        var others = sgList.Select(i => $"{i.IpId:X2} (smart graphics {i.Name})").Concat(ch5List.Select(i => $"{i.IpId:X2} (CH5 {i.Name})")).ToList();
        string what, path, text; string? script = null; var fullPage = false;
        if (sgList.FirstOrDefault() is { } sgi && sgStore.Get(slot, sgi.IpId) is { } project)
        {
            int? pageIndex = null;
            if (!string.IsNullOrWhiteSpace(page))
            {
                pageIndex = int.TryParse(page.Trim(), out var pn) ? pn - 1 : project.Pages.ToList().FindIndex(p => p.Name.Equals(page.Trim(), StringComparison.OrdinalIgnoreCase));
                if (pageIndex is null or < 0 || pageIndex >= project.Pages.Count)
                    throw new McpException($"The project has no page \"{page}\". Pages: {string.Join(", ", project.Pages.Select((p, i) => $"{i + 1}. {p.Name}"))}.");
                script = $"(() => {{ const b = document.querySelectorAll('.sg-tabs button'); if (b[{pageIndex}]) b[{pageIndex}].click(); }})()";
            }
            var dev = s.FindPanelDevice(sgi.IpId);
            what = $"smart-graphics project \"{project.Name}\" for IP ID {sgi.IpId:X2}{(pageIndex is { } pi ? $", page {pi + 1} ({project.Pages[pi].Name})" : project.Pages.Count > 1 ? $", page 1 of {project.Pages.Count} (pass page for another)" : "")}";
            path = $"/sgpanel.html?src={slot}:{sgi.IpId:X2}&slot={slot}&ipid={sgi.IpId:X2}&kiosk=1";
            text = PanelText.FromSmartGraphics(project, k => dev?.GetFeedback(k), pageIndex ?? (project.Pages.Count > 1 ? 0 : null));
            if (dev == null) text += $"\n(The program doesn't have a device at IP ID {sgi.IpId:X2}, so no feedback is shown.)";
        }
        else if (ch5List.FirstOrDefault() is { } c)
        {
            what = $"CH5 project \"{c.Name}\" for IP ID {c.IpId:X2}" + (page != null ? " (page can't be chosen for CH5 projects: it shows the project's start page)" : "");
            path = $"/emulate/{slot}/{c.IpId:X2}/as/{slot}/{c.IpId:X2}/?kiosk=1";
            var contractText = ContractSignals.Describe(s, ch5, c.IpId);
            text = $"CH5 project \"{c.Name}\" for IP ID {c.IpId:X2}: OpenVP can't describe a CH5 project's controls as text (it's a web app)."
                + (contractText.Length > 0 ? $" What the program sends it and what it can send back, by contract name:\n\n{contractText}\n\nThe generated panel for this IP ID, with its plain joins:\n\n" : " The generated panel for this IP ID, with the same joins:\n\n")
                + (Model(s) is { } m0 ? PanelText.FromAutoPanel(m0, $"IPID{c.IpId:X2}") : "(no program)");
        }
        else
        {
            if (s.Runtime == null) throw new McpException($"Slot {slot} has no program and no panel project.");
            var model = Model(s);
            var group = ip is { } g ? $"IPID{g:X2}" : null;
            var filter = string.Join(" ", new[] { group, page }.Where(x => !string.IsNullOrWhiteSpace(x)));
            what = $"generated panel for slot {slot}{(filter.Length > 0 ? $" (controls matching \"{filter}\")" : "")}" + (ip != null ? $" — no panel project is uploaded for IP ID {ip:X2}" : "");
            path = $"/autopanel.html?slot={slot}&kiosk=1";
            if (filter.Length > 0)
                script = $"(() => {{ const q = document.getElementById('q'); if (q) {{ q.value = {System.Text.Json.JsonSerializer.Serialize(filter)}; q.dispatchEvent(new Event('input', {{ bubbles: true }})); }} }})()";
            fullPage = true;
            text = PanelText.FromAutoPanel(model, filter.Length > 0 ? filter : null);
        }
        if (others.Count > 1) what += $". Other panel projects in this slot: {string.Join(", ", others.Skip(1))} (pass ipId)";

        var content = new List<ContentBlock>();
        if (mode == "text")
        {
            content.Add(new TextContentBlock { Text = $"The {what}, as text:\n\n{text}" });
            return new CallToolResult { Content = content };
        }

        string? failure = null;
        byte[]? png = null;
        var cfg = http.HttpContext?.RequestServices.GetService(typeof(IConfiguration)) as IConfiguration;
        var configured = cfg?["OpenVP:ScreenshotBrowser"];
        var browser = HeadlessBrowser.Find(configured);
        if (browser == null)
            failure = configured is { Length: > 0 } && configured.Trim().ToLowerInvariant() is "off" or "none"
                ? "Screenshots are switched off on this server (OpenVP:ScreenshotBrowser=off)."
                : string.IsNullOrWhiteSpace(configured)
                    ? "No Chrome, Edge or Chromium was found on the OpenVP computer, so OpenVP can't take a picture. Install one, or set OpenVP:ScreenshotBrowser to the browser's path."
                    : $"The browser set in OpenVP:ScreenshotBrowser ({configured}) wasn't found.";
        else
        {
            try
            {
                var (baseUrl, headers) = BrowserAccess();
                png = await HeadlessBrowser.Screenshot(browser, new HeadlessBrowser.Shot(baseUrl + path, Math.Clamp(width, 200, 3840), Math.Clamp(height, 200, 2160), settleMs, headers, script, fullPage), TimeSpan.FromSeconds(45));
            }
            catch (HeadlessBrowserException e) { failure = "The screenshot failed: " + e.Message; }
            catch (McpException e) { failure = "The screenshot failed: " + e.Message; }
        }

        if (png != null)
        {
            content.Add(ImageContentBlock.FromBytes(png, "image/png"));
            content.Add(new TextContentBlock { Text = mode == "both" ? $"The {what}.\n\n{text}" : $"The {what}. (output 'text' or 'both' describes it in words, with every join.)" });
        }
        else
            content.Add(new TextContentBlock { Text = $"No picture: {failure}\n\nHere is the {what} as text instead:\n\n{text}" });
        return new CallToolResult { Content = content };
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Where the headless browser reaches this server, and the caller's own sign-in for it to send: the browser runs on this computer and
    /// loads the page from the address the MCP request arrived at (loopback when it came from this computer, so the localhost rule applies
    /// as it did to the caller), with the caller's Authorization, key header or cookies. It never gets more access than the caller has.
    /// </summary>
    private (string BaseUrl, Dictionary<string, string> Headers) BrowserAccess()
    {
        var ctx = http.HttpContext ?? throw new McpException("No request to take the address from.");
        var local = ctx.Connection.LocalIpAddress ?? IPAddress.Loopback;
        if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
        var host = IPAddress.IsLoopback(local) ? (local.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[::1]" : "127.0.0.1")
            : local.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{local}]" : local.ToString();
        var baseUrl = $"{ctx.Request.Scheme}://{host}:{ctx.Connection.LocalPort}";
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var h = ctx.Request.Headers;
        if (h.Authorization.ToString() is { Length: > 0 } a) headers["Authorization"] = a;
        if (h[ApiAuth.HeaderName].ToString() is { Length: > 0 } k) headers[ApiAuth.HeaderName] = k;
        if (h.Cookie.ToString() is { Length: > 0 } c) headers["Cookie"] = c;
        return (baseUrl, headers);
    }

    /// <summary>The exact signal name: as given, ignoring case, or the feedback signal of a control id or label.</summary>
    private static string SignalName(ProgramSlot s, string signal)
    {
        var q = (signal ?? "").Trim();
        if (q.Length == 0) throw new McpException("Say which signal.");
        var sigs = s.Runtime!.GetSignals();
        if (sigs.FirstOrDefault(x => x.Name == q) is { } exact) return exact.Name;
        if (GraphOf(s.Runtime) is { } g && g.Signals.Any(x => x.Name == q)) return q;
        if (sigs.FirstOrDefault(x => x.Name.Equals(q, StringComparison.OrdinalIgnoreCase)) is { } ci) return ci.Name;
        return Resolve(s, q).Feedback;
    }

    private static ProgramGraph? GraphOf(IProgramRuntime rt)
    {
        try { return (rt as IProgramGraphSource)?.GetGraph(); } catch { return null; }
    }

    private static IReadOnlyDictionary<string, string>? CommentsOf(IProgramRuntime rt)
    {
        try { return (rt as ISymbolComments)?.GetSymbolComments(); } catch { return null; }
    }

    /// <summary>The recent changes to explain from: this tool's journal or the debugger's buffer, whichever holds more.</summary>
    private static List<TraceRow> TraceRows(ProgramSlot s, DebugState st)
    {
        var mine = st.Journal.Read().Select(e => e.Event).ToList();
        var dbg = s.Monitor.Buffer.Snapshot();
        return (dbg.Count > mine.Count ? dbg : mine).Select(TraceRow.From).ToList();
    }

    private static List<string> ClientsOf(ProgramSlot s, string ipId) =>
        uint.TryParse(ipId, NumberStyles.HexNumber, null, out var id) && s.FindDevice(id) is { } d
            ? d.Connections.Select(c => c.Hostname is { Length: > 0 } h ? $"{h} ({c.RemoteAddress})" : c.RemoteAddress ?? "").Where(x => x.Length > 0).ToList()
            : new List<string>();
}
