using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Presses;

/// <summary>
/// Finds the presses on a flight recorder timeline (saved, or recorded for one press by <see cref="PressRecorder"/>) and follows one through everything it
/// did: the logic, what was sent to devices, their replies, and what changed on the panel.
/// <para>What the runtime recorded (a change's cause and chain, see docs/debugger-paths.md) and what the wiring or the very same text proves is certain.
/// A device's reply, logic that acted after a delay, and everything a SIMPL# program does are only known by their timing: those links, and all that follows from
/// them, are marked likely. What was already going on by itself before the press (polling, clocks) is left out.</para>
/// </summary>
public static partial class PressFollower
{
    public const int MaxSteps = 500, MaxRows = 150, MaxPresses = 200, DefaultFollowMs = 10_000, MaxFollowMs = 30_000;
    /// <summary>With nothing but time to go by, a change this soon after the last step is taken for part of the press. The debugger's path view uses the same time.</summary>
    public const double NearMs = 400;
    /// <summary>A device's reply is looked for this long after something was sent to it.</summary>
    public const double ReplyMs = 5000;
    /// <summary>How long a press may wait for the program's thread.</summary>
    private const double QueueMs = 5000;
    private const double BackgroundMs = 30_000, SameDragMs = 1000;
    private const int MaxData = 300;

    [GeneratedRegex(@"^IPID([0-9A-Fa-f]{2,8})\.(in|out)\.(?:so([0-9]{1,9})\.)?([das])([0-9]{1,9})\z")] private static partial Regex JoinName();
    [GeneratedRegex(@"^IPID([0-9A-Fa-f]{2,8})\.in\.")] private static partial Regex ToDevice();
    [GeneratedRegex(@"^IPID[0-9A-Fa-f]{2,8}\z")] private static partial Regex PanelSource();
    [GeneratedRegex(@"^IR([0-9]{2,4})\z")] private static partial Regex IrName();

    internal static (uint IpId, JoinKey Key, bool In)? Join(string? name)
    {
        if (name == null || JoinName().Match(name) is not { Success: true } m) return null;
        var kind = m.Groups[4].Value switch { "d" => SigKind.Digital, "a" => SigKind.Analog, _ => SigKind.Serial };
        return (uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber), new JoinKey(kind, uint.Parse(m.Groups[5].Value), m.Groups[3].Success ? uint.Parse(m.Groups[3].Value) : 0), m.Groups[2].Value == "in");
    }

    /// <summary>A panel was used, or someone set a signal by hand in the debugger; not the release of a button.</summary>
    internal static bool Starts(FlightEvent e) =>
        (e.Kind == FlightKinds.Touch || (e.Kind == FlightKinds.Signal && e.Source == "debugger" && e.Symbol == null)) && (e.Type != "digital" || e.Value == "1");

    /// <summary>The same, leaving out what a device that isn't a panel reports about itself: the flight recorder writes both down as a touch.</summary>
    private static bool Starts(FlightEvent e, PressWiring wiring) =>
        Starts(e) && (e.Kind != FlightKinds.Touch || Join(e.Name) is not { } j || wiring.Devices.GetValueOrDefault(j.IpId) is not { Length: > 0 } type || DeviceKinds.Classify(type) != DeviceClass.Other);

    /// <summary>The places of the presses on the timeline, oldest first. A slider that is dragged counts once.</summary>
    public static List<int> Find(IReadOnlyList<FlightEvent> events, PressWiring wiring)
    {
        var found = new List<int>();
        var moved = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            if (!Starts(e, wiring)) continue;
            if (e.Type != "digital")
            {
                var drag = moved.TryGetValue(e.Name ?? "", out var t) && e.T - t < SameDragMs;
                moved[e.Name ?? ""] = e.T;
                if (drag) continue;
            }
            found.Add(i);
        }
        return found;
    }

    /// <summary>Every press in a flight recorder capture, oldest first (the last <see cref="MaxPresses"/>).</summary>
    public static IReadOnlyList<PressInfo> List(FlightCapture c, PressWiring wiring) =>
        Find(c.Events, wiring).TakeLast(MaxPresses).Select(i => InCapture(c, i, wiring).Press).ToList();

    /// <summary>One press of a capture by its ID (the capture's, a dot and its place), or null.</summary>
    public static PressTrace? Get(FlightCapture c, string id, PressWiring wiring) =>
        id.StartsWith(c.Id + ".", StringComparison.Ordinal) && int.TryParse(id.AsSpan(c.Id.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var i) && Find(c.Events, wiring).Contains(i)
            ? InCapture(c, i, wiring) : null;

    private static PressTrace InCapture(FlightCapture c, int i, PressWiring wiring)
    {
        var left = (c.SavedAt - c.TriggeredAt).TotalMilliseconds - c.Events[i].T; // the capture may end soon after the press
        var notes = c.Notes.ToList();
        if (left < DefaultFollowMs) notes.Add($"The capture ends {Ms(Math.Max(0, left))} after the press.");
        return Follow($"{c.Id}.{i.ToString(CultureInfo.InvariantCulture)}", c.Slot, c.Events, i, wiring, Math.Min(DefaultFollowMs, left), c.Id, notes);
    }

    /// <summary>Follow the press at <paramref name="at"/>.</summary>
    /// <param name="events">The timeline, oldest first.</param>
    /// <param name="notes">What a reader should know about gaps.</param>
    public static PressTrace Follow(string id, int slot, IReadOnlyList<FlightEvent> events, int at, PressWiring wiring, double followMs = DefaultFollowMs, string? captureId = null, IEnumerable<string>? notes = null) =>
        new Run(id, slot, events, at, wiring, Math.Clamp(followMs, 100, MaxFollowMs), captureId, notes).Go();

    private sealed class Run(string id, int slot, IReadOnlyList<FlightEvent> events, int at, PressWiring wiring, double followMs, string? captureId, IEnumerable<string>? given)
    {
        /// <summary>An input the program hasn't been seen to take yet.</summary>
        private sealed record Waiting(uint? IpId, JoinKey Key, string? Signal, string? Type, string? Value, double T, int Step);

        private readonly double _start = events[at].T;
        private readonly List<PressStep> _steps = new();
        private readonly List<PressLane> _lanes = new();
        private readonly List<string> _notes = [.. given ?? []];
        private readonly List<Waiting> _waiting = new();
        private readonly Dictionary<long, int> _chains = new();                                    // chain → the step it began with
        private readonly Dictionary<string, int> _last = new(StringComparer.Ordinal);              // signal → its latest step
        private readonly Dictionary<string, (double T, int Step)> _sent = new(StringComparer.Ordinal); // port → the last thing sent; step -1 when it isn't ours
        private readonly Dictionary<string, string?> _shown = new(StringComparer.Ordinal);
        private readonly HashSet<string> _busySignals = new(StringComparer.Ordinal), _busyTexts = new(StringComparer.Ordinal);
        private bool _reached, _full;

        public PressTrace Go()
        {
            Background();
            var e = events[at];
            var join = e.Kind == FlightKinds.Touch ? Join(e.Name) : null;
            var panel = join is { } j ? DeviceLane(j.IpId) : Lane("by-hand", "Set by hand in OpenVP", "panel");
            Lane("program", "Program", "program");
            var text = PressText(e, join);
            Add(0, PressSteps.Press, panel, "program", text, e.Type == "serial" ? e.Value : null, null, null, null, PressLinks.Recorded, "This is the press.");
            if (join is { } w) Wait(e, w, 0);
            else Root(e, 0, 0);

            double? next = null;
            var drag = e.T;
            for (var i = at + 1; i < events.Count && !_full; i++)
            {
                var x = events[i];
                var t = x.T - _start;
                if (t > followMs) break;
                if (x.Kind == e.Kind && x.Name == e.Name && (e.Kind == FlightKinds.Touch || x is { Source: "debugger", Symbol: null }) && (x.Type == "digital" ? x.Value == "0" && !_steps.Any(s => s.Kind == PressSteps.Release) : x.T - drag < SameDragMs && next == null))
                {
                    drag = x.T;
                    var release = x.Type == "digital";
                    var s = Add(t, release ? PressSteps.Release : PressSteps.Press, panel, "program", release ? (join == null ? "Turned off again" : "Let go") : PressText(x, join), x.Type == "serial" ? x.Value : null, null, null, 0, PressLinks.Recorded, "The same control.");
                    if (s < 0) break;
                    if (join is { } again) Wait(x, again, s); else Root(x, t, s);
                    continue;
                }
                if (Starts(x, wiring)) { next ??= t; continue; }
                if (x.Kind == FlightKinds.State) { Add(t, PressSteps.State, "program", "program", $"The program's state changed: {Plain(x.Value)}", null, null, null, _steps.Count - 1, PressLinks.Likely, "It happened after the last step."); _notes.Add("The program stopped or started, so nothing after that is followed."); break; }
                switch (x.Kind)
                {
                    case FlightKinds.Signal: Signal(x, t, i, next); break;
                    case FlightKinds.Tx: Tx(x, t, i, next); break;
                    case FlightKinds.Rx: Rx(x, t); break;
                    case FlightKinds.Eisc: Eisc(x, t); break;
                    case FlightKinds.Exception:
                        if (Near(t, next)) Add(t, PressSteps.Error, "program", "program", $"The program had an error ({Plain(x.Name)})", x.Value, null, null, _steps.Count - 1, PressLinks.Likely, NearText(t));
                        break;
                    case FlightKinds.Log:
                        if (x.Source == "program" && Near(t, next)) Add(t, PressSteps.Log, "program", "program", "The program wrote a log line", x.Value, null, null, _steps.Count - 1, PressLinks.Likely, NearText(t));
                        break;
                }
            }
            if (next is { } n) _notes.Add($"Another control was used {Ms(n)} after this press. From there on, only what is tied to this press by more than time is shown.");
            if (_full) _notes.Add($"Only the first {MaxSteps} steps are shown.");
            if (!wiring.Known) _notes.Add("The program's wiring isn't known here, so more of the links are only likely, and some changes on the panel may be missing.");
            var rows = Rows();
            if (rows.Count > MaxRows) { _notes.Add($"The diagram shows the first {MaxRows} of {rows.Count} arrows."); rows = rows.Take(MaxRows).ToList(); }
            var info = new PressInfo(id, slot, e.Time, text, _lanes[0].Name, Reacted, Summary());
            return new PressTrace(info, captureId, followMs, _notes, _lanes, rows, _steps);
        }

        // ---------- what happened ----------

        private void Signal(FlightEvent x, double t, int i, double? next)
        {
            var name = x.Name ?? "";
            var chain = x.Chain ?? 0;
            if (chain != 0 && (x.Depth ?? 0) > 0)
            {
                if (_chains.TryGetValue(chain, out var root))
                    Change(x, t, x.Cause != null && _last.TryGetValue(x.Cause, out var c) ? c : root, PressLinks.Recorded, "The program recorded what caused it.");
                return;
            }
            if (Take(x) is { } w)
            {
                _reached = true;
                if (Join(name) is { In: false }) { if (chain != 0) _chains[chain] = w.Step; return; } // a SIMPL# program sees the press itself
                Change(x, t, w.Step, w.Signal != null ? PressLinks.Matched : PressLinks.Recorded, w.Signal != null ? "This is what the control is wired to." : "The program recorded that it came from this panel.");
                return;
            }
            if (x.Symbol == null && (PanelSource().IsMatch(x.Source ?? "") || Join(name) is { In: false } || x.Source is "start" or "debugger")) return; // another control
            if (x.Type == "serial" && x.Value is { Length: > 0 } v && _steps.FindLast(s => s.Kind == PressSteps.Reply && s.Data is { } d && t - s.T < 2000 && (d == v || (v.Length > 3 && d.Contains(v, StringComparison.Ordinal)))) is { } reply)
            {
                Change(x, t, reply.Index, PressLinks.Matched, "It holds the text that just arrived.");
                return;
            }
            if (_busySignals.Contains(name)) return;
            if (wiring.Known)
            {
                // A timer or a delay: the runtime starts a new chain, but the symbol has an input this press changed.
                var from = wiring.Drivers(name).SelectMany(s => s.Inputs).Select(s => _last.TryGetValue(s, out var k) ? k : -1).DefaultIfEmpty(-1).Max();
                if (from >= 0) Change(x, t, from, PressLinks.Likely, "The logic that did this acts later, and one of its inputs changed because of the press.");
                return;
            }
            if (Near(t, next)) Change(x, t, _steps.Count - 1, PressLinks.Likely, NearText(t));
        }

        private void Change(FlightEvent x, double t, int parent, string how, string why)
        {
            var name = x.Name ?? "";
            var shown = $"{name} = {(x.Type == "serial" ? "text" : x.Value)}";
            if (Join(name) is { In: true } j)
            {
                // A SIMPL# program setting a join is the change on the panel.
                if (Show(name, x)) _last[name] = Add(t, StepFor(j.IpId), "program", DeviceLane(j.IpId), ShownText(j.IpId, j.Key, x), x.Type == "serial" ? x.Value : null, shown, x.Symbol, parent, how, why);
                return;
            }
            if (ToDevice().Match(name) is { Success: true } d)
            {
                _last[name] = Add(t, PressSteps.Link, "program", DeviceLane(uint.Parse(d.Groups[1].Value, NumberStyles.HexNumber)), "Set something on the device", x.Type == "serial" ? x.Value : null, shown, x.Symbol, parent, how, why);
                return;
            }
            if (x.Source == "program" && IrName().Match(name) is { Success: true } ir)
            {
                Add(t, PressSteps.Sent, "program", Lane("ir-" + ir.Groups[1].Value, "IR port " + int.Parse(ir.Groups[1].Value), "device"), "Sent an IR command", x.Value, null, null, parent, how, why);
                return;
            }
            var at = Add(t, PressSteps.Logic, "program", "program", "The logic changed", x.Type == "serial" ? x.Value : null, shown, x.Symbol, parent, how, why);
            if (at < 0) return;
            _last[name] = at;
            if (x is { Chain: { } chain and not 0 } && (x.Depth ?? 0) == 0) _chains[chain] = at;
            foreach (var to in wiring.ShownOn(name).Take(20))
                if (Show($"{to.IpId:X2}.{to.Join}", x))
                    Add(t, StepFor(to.IpId), "program", DeviceLane(to.IpId), ShownText(to.IpId, to.Join, x), x.Type == "serial" ? x.Value : null, shown, null, at, PressLinks.Matched, "The changed signal is wired to it.");
        }

        private void Tx(FlightEvent x, double t, int i, double? next)
        {
            var port = x.Name ?? "";
            // A port symbol sends while the change of its text signal is handled, so that change is the last one before it and holds the same text.
            var b = i - 1;
            while (b > at && events[b].Kind != FlightKinds.Signal) b--;
            var sent = -1;
            if (b >= at && events[b] is { Kind: FlightKinds.Signal, Type: "serial" } s && (s.Chain ?? 0) != 0 && s.Value == x.Value && s.Length == x.Length)
            {
                if (_last.TryGetValue(s.Name ?? "", out var k) && Math.Abs(_steps[k].T - (s.T - _start)) < 0.01) sent = Send(PressLinks.Matched, "The same text was set in the logic just before.", k);
            }
            else if (!_busyTexts.Contains(port + "\n" + x.Value) && Near(t, next)) sent = Send(PressLinks.Likely, NearText(t), _steps.Count - 1);
            _sent[port] = (t, sent);

            int Send(string how, string why, int parent) => Add(t, PressSteps.Sent, "program", PortLane(port), "Sent text", x.Value, null, null, parent, how, why);
        }

        private void Rx(FlightEvent x, double t)
        {
            if (!_sent.TryGetValue(x.Name ?? "", out var s) || s.Step < 0 || t - s.T > ReplyMs) return;
            Add(t, PressSteps.Reply, PortLane(x.Name ?? ""), "program", "Answered", x.Value, null, null, s.Step, PressLinks.Likely, $"It came back on the same connection {Ms(t - s.T)} after the program sent something.");
        }

        private void Eisc(FlightEvent x, double t)
        {
            if (Join(x.Name) is not { } j) return;
            var lane = $"device-{j.IpId:X2}";
            if (_steps.FindLast(s => s.To == lane && t - s.T <= ReplyMs) is not { } asked) return;
            var step = Add(t, PressSteps.Reply, lane, "program", "The other program answered", x.Type == "serial" ? x.Value : null, $"{x.Name} = {(x.Type == "serial" ? "text" : x.Value)}", null, asked.Index, PressLinks.Likely, $"It came over the same link {Ms(t - asked.T)} after the program used it.");
            if (step >= 0) Wait(x, j, step);
        }

        // ---------- helpers ----------

        /// <summary>What was going on by itself before the press: signals that changed and texts that were sent with no panel touched in the second before.</summary>
        private void Background()
        {
            var used = double.NegativeInfinity;
            for (var i = Math.Max(0, at - 50_000); i < at; i++)
            {
                var x = events[i];
                if (x.Kind == FlightKinds.Touch || Starts(x)) { used = x.T; continue; }
                if (_start - x.T > BackgroundMs || x.T - used < 1000) continue;
                if (x.Kind == FlightKinds.Signal && (x.Depth ?? 0) == 0 && _busySignals.Count < 5000) _busySignals.Add(x.Name ?? "");
                else if (x.Kind == FlightKinds.Tx)
                {
                    if (_busyTexts.Count < 1000) _busyTexts.Add(x.Name + "\n" + x.Value);
                }
            }
        }

        private void Wait(FlightEvent e, (uint IpId, JoinKey Key, bool In) j, int step) =>
            _waiting.Add(new Waiting(j.IpId, j.Key, wiring.PressedSignal(j.IpId, j.Key), e.Type, e.Value, e.T, step));

        private void Root(FlightEvent e, double t, int step)
        {
            _reached = true;
            var chain = e.Chain ?? 0;
            Change(e, t, step, PressLinks.Recorded, "It was set by hand.");
            if (chain != 0) _chains.TryAdd(chain, step);
        }

        /// <summary>The input this change is the program's first sight of, or null.</summary>
        private Waiting? Take(FlightEvent x)
        {
            for (var k = 0; k < _waiting.Count; k++)
            {
                var w = _waiting[k];
                if (x.T - w.T > QueueMs || x.Type != w.Type || x.Value != w.Value) continue;
                var own = Join(x.Name) is { In: false } j && j.IpId == w.IpId && j.Key == w.Key;
                var fits = own || (w.Signal != null ? x.Name == w.Signal && x.Symbol == null : x.Source == $"IPID{w.IpId:X2}" && !AnotherTouch(w, x));
                if (!fits) continue;
                _waiting.RemoveAt(k);
                return own ? w with { Signal = null } : w;
            }
            return null;
        }

        /// <summary>Whether another control of the same panel could have made this change too; then it can't be said to be ours.</summary>
        private bool AnotherTouch(Waiting w, FlightEvent x)
        {
            for (var i = at - 1; i >= 0 && x.T - events[i].T < QueueMs; i--) if (Same(events[i])) return true;
            for (var i = at + 1; i < events.Count && events[i].T <= x.T; i++) if (Same(events[i])) return true;
            return false;
            bool Same(FlightEvent e) => e.Kind == FlightKinds.Touch && e.Name != events[at].Name && e.Type == x.Type && e.Value == x.Value && Join(e.Name) is { } j && j.IpId == w.IpId;
        }

        /// <summary>Something new to see: a value a join already had isn't.</summary>
        private bool Show(string key, FlightEvent x)
        {
            if (x.Type != "serial" && _shown.TryGetValue(key, out var was) && was == x.Value) return false;
            _shown[key] = x.Value;
            return true;
        }

        private bool Near(double t, double? next) => next == null && t - _steps[^1].T <= NearMs;
        private string NearText(double t) => $"It happened {Ms(t - _steps[^1].T)} after the step before it. Nothing else ties them together.";

        private int Add(double t, string kind, string from, string to, string text, string? data, string? signal, string? symbol, int? parent, string how, string why)
        {
            if (_steps.Count >= MaxSteps) { _full = true; return -1; }
            var certain = how != PressLinks.Likely && (parent is not { } p || _steps[p].Certain);
            _steps.Add(new PressStep(_steps.Count, Math.Round(t, 3), kind, from, to, text, data is { Length: > MaxData } ? data[..MaxData] + "…" : data, signal, symbol, parent, how, certain, why));
            return _steps.Count - 1;
        }

        private string Lane(string lane, string name, string kind)
        {
            if (_lanes.All(l => l.Id != lane)) _lanes.Add(new PressLane(lane, Plain(name), kind));
            return lane;
        }

        private string DeviceLane(uint ip)
        {
            var type = wiring.Devices.GetValueOrDefault(ip);
            return DeviceKinds.Classify(type) switch
            {
                DeviceClass.Eisc => Lane($"device-{ip:X2}", $"Other program ({ip:X2})", "link"),
                DeviceClass.Other when type != null => Lane($"device-{ip:X2}", $"{type} {ip:X2}", "device"),
                _ => Lane($"device-{ip:X2}", $"Panel {ip:X2}", "panel")
            };
        }

        private string StepFor(uint ip) => _lanes.Find(l => l.Id == DeviceLane(ip))!.Kind == "panel" ? PressSteps.Panel : PressSteps.Link;

        private string PortLane(string port)
        {
            var parts = port.Split(' ');
            return Lane("port-" + port, wiring.DeviceName(port) ?? (port.StartsWith("socket:", StringComparison.Ordinal) ? parts[^1] : port), "device");
        }

        private string PressText(FlightEvent e, (uint IpId, JoinKey Key, bool In)? j)
        {
            var label = j is { } k ? wiring.Label(k.IpId, k.Key, true) : null;
            var what = label is { Length: > 0 } ? $"\"{Plain(label)}\"" : j is { } n ? (n.Key.Kind switch { SigKind.Digital => "Button ", SigKind.Analog => "Slider ", _ => "Text box " }) + Number(n.Key) : "A signal";
            return what + (j == null ? (e.Type == "digital" ? " was turned on" : " was set") : e.Type switch { "digital" => " was pressed", "analog" => " was moved to " + Percent(e.Value), _ => " sent text" });
        }

        private string ShownText(uint ip, JoinKey key, FlightEvent x)
        {
            var label = wiring.Label(ip, key, false);
            var what = label is { Length: > 0 } ? $"\"{Plain(label)}\"" : (key.Kind switch { SigKind.Digital => "Indicator ", SigKind.Analog => "Level ", _ => "Text " }) + Number(key);
            return what + key.Kind switch { SigKind.Digital => x.Value == "1" ? " turned on" : " turned off", SigKind.Analog => " went to " + Percent(x.Value), _ => " changed" };
        }

        private static string Number(JoinKey k) => k.SmartObject == 0 ? k.Join.ToString(CultureInfo.InvariantCulture) : $"{k.Join} of object {k.SmartObject}";
        private static string Percent(string? v) => ushort.TryParse(v, out var u) ? $"{Math.Round(u * 100.0 / 65535).ToString(CultureInfo.InvariantCulture)}% ({u})" : Plain(v);

        // ---------- the whole of it ----------

        private List<PressRow> Rows()
        {
            var rows = new List<PressRow>();
            foreach (var s in _steps)
            {
                if (s.Kind == PressSteps.Logic && rows.Count > 0 && rows[^1] is { Kind: PressSteps.Logic } last && last.Certain == s.Certain)
                {
                    var all = last.Steps.Append(s.Index).ToList();
                    rows[^1] = last with { Text = $"The logic worked it out ({all.Count} changes)", Data = null, Steps = all };
                }
                else rows.Add(new PressRow(s.T, s.Kind, s.From, s.To, s.Kind == PressSteps.Logic ? "The logic worked it out (1 change)" : s.Text, s.Kind == PressSteps.Logic ? null : s.Data, s.Certain, s.Why, [s.Index]));
            }
            return rows;
        }

        /// <summary>More came of it than the pressed signal itself.</summary>
        private bool Reacted => _steps.Any(s => s.Kind is not (PressSteps.Press or PressSteps.Release or PressSteps.Logic) || (s.Kind == PressSteps.Logic && s.Parent is { } p && _steps[p].Kind is not (PressSteps.Press or PressSteps.Release)));

        private string Summary()
        {
            var time = Ms(followMs);
            if (!Reacted) return _reached || _steps.Any(s => s.Kind == PressSteps.Logic) ? $"The press reached the program, but nothing came of it in {time}." : $"The program wasn't seen to react in {time}.";
            var parts = new List<string>();
            var sent = _steps.Where(s => s.Kind == PressSteps.Sent).ToList();
            if (sent.Count > 0) parts.Add($"{Count(sent.Count, "message")} went to {string.Join(", ", sent.Select(s => _lanes.Find(l => l.Id == s.To)!.Name).Distinct().Take(3))}");
            if (_steps.Find(s => s.Kind == PressSteps.Reply) is { } first) parts.Add($"the first answer came {Ms(first.T)} after the press");
            else if (sent.Count > 0) parts.Add("no answer was seen");
            var panel = _steps.Count(s => s.Kind == PressSteps.Panel);
            parts.Add(panel > 0 ? $"{Count(panel, "thing")} changed on a panel" : "nothing was seen to change on a panel");
            if (_steps.Any(s => s.Kind == PressSteps.Error)) parts.Add("the program had an error");
            var text = string.Join("; ", parts);
            return char.ToUpperInvariant(text[0]) + text[1..] + "." + (_steps.Any(s => !s.Certain) ? " Some of it is only likely to be part of this press." : "");
        }

        private static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
    }

    internal static string Ms(double ms) => ms < 1000 ? $"{Math.Round(ms).ToString(CultureInfo.InvariantCulture)} ms" : $"{(ms / 1000).ToString("0.0#", CultureInfo.InvariantCulture)} s";

    /// <summary>One short line without control characters.</summary>
    internal static string Plain(string? s)
    {
        s = new string((s ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return s.Length > 120 ? s[..120] + "…" : s;
    }
}
