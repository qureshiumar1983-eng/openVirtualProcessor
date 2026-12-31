using System.Collections.Concurrent;
using System.Globalization;
using OpenVP.Core.Security;

namespace OpenVP.Core.Testing;

/// <summary>
/// Step kinds that reach past the panel: what the program sends to devices (<c>expectPortTx</c>), device replies (<c>expectPortRx</c>, <c>sendPortRx</c>),
/// simulator and EISC faults (<c>injectFault</c>, <c>clearFaults</c>), the slot's clock (<c>setClock</c>, <c>advanceClock</c>) and runtime
/// state snapshots (<c>snapshotState</c>, <c>restoreState</c>). They use the same core code as the MCP tools of the same names.
/// </summary>
public static class DeviceSteps
{
    /// <summary>Per test and port: where the last expectPortTx and expectPortRx matches were, so the next one looks only at what came after.</summary>
    private static readonly ConcurrentDictionary<(int Slot, DateTimeOffset Test, string Port), Marks> Consumed = new();

    /// <param name="Tx">The entry the last expectPortTx match starts in.</param>
    /// <param name="TxEnd">The entry that match ends in: the whole command was out by then.</param>
    /// <param name="Rx">The entry the last expectPortRx match ends in.</param>
    private readonly record struct Marks(long? Tx, long? TxEnd, long? Rx);

    public static IReadOnlyList<TestStepKind> All { get; } = new[]
    {
        new TestStepKind
        {
            Name = "expectPortTx", OnlyLooks = true, Options = new[] { "text", "regex", "ignoreCase", "timeoutMs" },
            Description = "Wait until the program sends text on a COM port or socket since the test started (or since this port's last expectPortTx match): " +
                "{ \"expectPortTx\": \"COM-01\", \"text\": \"INPUT HDMI2\\\\r\", \"timeoutMs\": 2000 }. Escapes \\r \\n \\xNN work; \"regex\": true for a regular expression.",
            Validate = c => CheckExpect(c, "what the program should send"),
            Run = c => Expect(c, TrafficDir.Tx)
        },
        new TestStepKind
        {
            Name = "expectPortRx", OnlyLooks = true, Options = new[] { "text", "regex", "ignoreCase", "timeoutMs", "maxReplyMs", "real" },
            Description = "Wait until the device replies on a COM port or socket since the test started (or since this port's last expectPortTx or expectPortRx match): " +
                "{ \"expectPortRx\": \"COM-01\", \"text\": \"PWR=1\\r\", \"maxReplyMs\": 500 }. maxReplyMs: the reply must come this soon after the command expectPortTx matched (or the last one sent). " +
                "\"real\": true doesn't count sendPortRx, the COM terminal or a simulator; in a suite's \"sim\" environment it isn't looked at. The notes say where the reply came from and how long it took.",
            Validate = c =>
            {
                CheckExpect(c, "what the device should reply");
                c.Args.Int("maxReplyMs", 1, 1, PortExpect.MaxTimeoutMs);
                c.Args.Bool("real", false);
            },
            Run = c => Expect(c, TrafficDir.Rx)
        },
        new TestStepKind
        {
            Name = "sendPortRx", Options = new[] { "text", "settleMs" }, Permission = Perm.Simulator,
            Description = "Give the program text on a COM port as if the device sent it: { \"sendPortRx\": \"COM-01\", \"text\": \"PWR=1\\\\r\" }. Escapes \\r \\n \\xNN work.",
            Validate = c =>
            {
                c.Args.MainText("a COM port");
                if (string.IsNullOrEmpty(c.Args.String("text"))) c.Problem("\"sendPortRx\" needs \"text\": what the device sends.");
                c.Args.Int("settleMs", 100, 0, 60_000);
            },
            Run = async c =>
            {
                c.RequireRunning();
                var src = Source(c, c.Args.MainText("a COM port"));
                if (src.Port is not { } ch) { c.Fail($"{src.Key} is a socket; sendPortRx works on COM ports. Attach a simulator to answer a socket."); return; }
                var data = SimText.Unescape(c.Args.String("text") ?? "");
                if (!ch.ToProgramRx(data, TrafficOrigin.TestSuite)) c.Fail($"{ch.Label} isn't open: the program isn't running or closed the port.");
                await Task.Delay(c.Args.Int("settleMs", 100, 0, 60_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "injectFault", Options = new[] { "kind", "delayMs", "jitterMs", "percent", "seed", "mode", "text", "durationMs" }, Permission = Perm.Signal,
            Description = "Make a simulator (id or name) or an EISC (\"eisc:XX\") misbehave: { \"injectFault\": \"Projector\", \"kind\": \"offline\" }. " +
                "Simulator kinds: offline, delay (delayMs, jitterMs), drop (percent, seed), garbage (mode replace/corrupt/truncate, text), disconnect, refuse_connections. EISC kind: down. " +
                "Faults stay until clearFaults or durationMs; the runner doesn't clear them between tests.",
            Validate = c =>
            {
                c.Args.MainText("a simulator or eisc:XX");
                var kind = c.Args.String("kind");
                if (string.IsNullOrWhiteSpace(kind)) c.Problem("\"injectFault\" needs a \"kind\" (offline, delay, drop, garbage, disconnect, refuse_connections, or down for an EISC).");
                foreach (var n in new[] { "delayMs", "jitterMs" }) c.Args.Int(n, 0, 0, 60_000);
                c.Args.Int("percent", 100, 0, 100);
                c.Args.Int("durationMs", 0, 0, 86_400_000);
            },
            Run = c =>
            {
                var target = c.Args.MainText("a simulator or eisc:XX");
                var kind = (c.Args.String("kind") ?? "").Trim().ToLowerInvariant();
                int? duration = c.Args.Has("durationMs") ? c.Args.Int("durationMs", 0, 1, 86_400_000) : null;
                try
                {
                    if (Eisc(target) is { } ipId)
                    {
                        if (kind is not ("down" or "offline")) c.Fail("An EISC fault's kind is \"down\".");
                        c.Processor.Bus.TakeDown(c.Slot.Number, ipId, duration);
                    }
                    else
                    {
                        var h = Sim(c, target);
                        if (SimFaultSet.NormalizeKind(kind) == SimFaultSet.Disconnect) h.DisconnectClients();
                        else h.Faults.Inject(new SimFault(kind, c.Args.Int("delayMs", 0, 0, 60_000), c.Args.Int("jitterMs", 0, 0, 60_000), c.Args.Int("percent", 100, 0, 100),
                            c.Args.Has("seed") ? c.Args.Int("seed", 0, int.MinValue) : null, c.Args.String("mode") ?? "", SimText.Unescape(c.Args.String("text") ?? "")), duration);
                    }
                }
                catch (ArgumentException e) { c.Fail(e.Message); }
                return Task.CompletedTask;
            }
        },
        new TestStepKind
        {
            Name = "clearFaults", Options = new[] { "kind" }, Permission = Perm.Signal,
            Description = "Remove injected faults: { \"clearFaults\": \"Projector\" } for one simulator, \"eisc:XX\" to bring an EISC back up, or \"all\" for every fault in the slot.",
            Validate = c => c.Args.MainText("a simulator, eisc:XX or all"),
            Run = c =>
            {
                var target = c.Args.MainText("a simulator, eisc:XX or all").Trim();
                var kind = c.Args.String("kind");
                try
                {
                    if (target.Equals("all", StringComparison.OrdinalIgnoreCase) || target == "*")
                    {
                        foreach (var h in c.Slot.Io.Simulators.All) h.Faults.Clear(kind);
                        if (kind == null || kind.Equals("down", StringComparison.OrdinalIgnoreCase)) c.Processor.Bus.BringUpAll(c.Slot.Number);
                    }
                    else if (Eisc(target) is { } ipId) c.Processor.Bus.BringUp(c.Slot.Number, ipId);
                    else Sim(c, target).Faults.Clear(kind);
                }
                catch (ArgumentException e) { c.Fail(e.Message); }
                return Task.CompletedTask;
            }
        },
        new TestStepKind
        {
            Name = "setClock", Options = new[] { "scale", "dateTime" }, Permission = Perm.Signal,
            Description = "Change the slot's clock: { \"setClock\": \"fast\", \"scale\": 10 } runs timers 10x faster; { \"setClock\": \"date\", \"dateTime\": \"2026-12-24T18:00:00\" } sets the date and time; " +
                "{ \"setClock\": \"reset\" } goes back to real time. The clock is not reset between tests.",
            Validate = c =>
            {
                var what = c.Args.MainText("fast, date or reset").Trim().ToLowerInvariant();
                if (what is not ("fast" or "date" or "reset" or "set")) c.Problem("\"setClock\" is \"fast\" (with scale), \"date\" (with dateTime), \"set\" (either or both) or \"reset\".");
                if (c.Args.String("scale") is { } sc && !TryScale(sc, out _)) c.Problem($"\"scale\" in setClock is a number from {SlotClock.MinScale} to {SlotClock.MaxScale}.");
                if (c.Args.String("dateTime") is { } dt && !TryDate(dt, out _)) c.Problem("\"dateTime\" in setClock is an ISO date and time, e.g. 2026-12-24T18:00:00.");
            },
            Run = c =>
            {
                var clock = c.Slot.Clock;
                if (c.Args.MainText("fast, date or reset").Trim().Equals("reset", StringComparison.OrdinalIgnoreCase)) { clock.Reset(); return Task.CompletedTask; }
                if (c.Args.String("dateTime") is { } dt)
                {
                    if (!TryDate(dt, out var when)) c.Fail($"\"{dt}\" isn't an ISO date and time.");
                    clock.SetDateTime(when);
                }
                if (c.Args.String("scale") is { } sc)
                {
                    if (!TryScale(sc, out var scale)) c.Fail($"scale must be {SlotClock.MinScale} to {SlotClock.MaxScale}.");
                    clock.SetScale(scale);
                }
                return Task.CompletedTask;
            }
        },
        new TestStepKind
        {
            Name = "advanceClock", Options = new[] { "settleMs" }, Permission = Perm.Signal,
            Description = "Jump the slot's clock ahead, firing due timers in order: { \"advanceClock\": 90000 } skips a 90 s warm-up instantly.",
            Validate = c => { c.Args.MainInt(1, 604_800_000); c.Args.Int("settleMs", 200, 0, 10_000); },
            Run = async c =>
            {
                var ms = c.Args.MainInt(1, 604_800_000);
                var s = c.Slot;
                var r = await Task.Run(() => s.Clock.Advance(ms, () => SlotStateStore.Settle(s, 0)), c.Cancel);
                if (r.Truncated) c.Notes.Add($"advanceClock {ms} ms stopped early: {r.Note}");
                await Task.Delay(c.Args.Int("settleMs", 200, 0, 10_000), c.Cancel);
            }
        },
        new TestStepKind
        {
            Name = "snapshotState", Permission = Perm.Snapshot,
            Description = "Save the slot's running state (inputs, signals, NVRAM/User files, simulator state) under a name, in memory: { \"snapshotState\": \"idle\" }. " +
                "Put it in setup's first run, or take it with the snapshot_state tool, then restoreState at the start of each test.",
            Validate = c => { if (!SlotStateStore.IsValidName(c.Args.MainText("a name"))) c.Problem("A state snapshot name is letters, digits, '-', '_' and '.'."); },
            Run = c =>
            {
                if (c.Slot.Runtime == null) c.Fail($"Slot {c.Slot.Number} has no program.");
                SlotStateStore.For(c.Processor).Take(c.Slot, c.Args.MainText("a name"), save: false);
                return Task.CompletedTask;
            }
        },
        new TestStepKind
        {
            Name = "restoreState", Options = new[] { "mode", "settleMs" }, Permission = Perm.Simulator,
            Description = "Put the slot back to a state saved with snapshotState or the snapshot_state tool: { \"restoreState\": \"idle\" }. " +
                "\"mode\": \"reload\" restarts the program with the saved files first (for programs that keep state in toggles or variables); the default \"live\" keeps it running.",
            Validate = c =>
            {
                if (!SlotStateStore.IsValidName(c.Args.MainText("a name"))) c.Problem("A state snapshot name is letters, digits, '-', '_' and '.'.");
                if (c.Args.String("mode") is { } m && m.Trim().ToLowerInvariant() is not ("live" or "reload")) c.Problem("\"mode\" in restoreState is live or reload.");
                c.Args.Int("settleMs", 300, 0, 10_000);
            },
            Run = c =>
            {
                var s = c.Slot;
                var name = c.Args.MainText("a name");
                var snap = SlotStateStore.For(c.Processor).Get(s.Number, name);
                if (snap == null) { c.Fail($"Slot {s.Number} has no state snapshot \"{name}\". Take one first with snapshotState."); return Task.CompletedTask; }
                var reload = (c.Args.String("mode") ?? "live").Trim().Equals("reload", StringComparison.OrdinalIgnoreCase);
                var settle = c.Args.Int("settleMs", 300, 0, 10_000);
                var r = new StateRestoreReport { Mode = reload ? "reload" : "live" };
                if (reload)
                {
                    SlotStateStore.Reload(c.Processor, s.Number, () => SlotStateStore.RestoreFiles(s, snap, includeRuntimeStore: true, r));
                    if (s.State != SlotState.Running) c.Fail($"The program didn't start again: {s.State}{(s.LastError is { } e ? " (" + e + ")" : "")}.");
                }
                else
                {
                    c.RequireRunning();
                    SlotStateStore.RestoreFiles(s, snap, includeRuntimeStore: false, r);
                }
                SlotStateStore.RestoreSimulators(s, snap, r);
                SlotStateStore.RestoreInputs(s, snap, r);
                SlotStateStore.Settle(s, settle);
                if (!reload) { SlotStateStore.RestoreSignals(s, snap, r); SlotStateStore.Settle(s, settle); }
                return Task.CompletedTask;
            }
        },
    };

    /// <summary>Checks what expectPortTx and expectPortRx have in common.</summary>
    private static void CheckExpect(TestStepCheck c, string what)
    {
        c.Args.MainText("a COM port or socket");
        var ignoreCase = c.Args.Bool("ignoreCase", false);
        if (string.IsNullOrEmpty(c.Args.String("text"))) c.Problem($"\"{c.Args.Kind}\" needs \"text\": {what}.");
        else if (c.Args.Bool("regex", false))
        {
            try { PortTraffic.Compile(c.Args.String("text")!, ignoreCase); }
            catch (ArgumentException e) { c.Problem($"\"text\" in {c.Args.Kind} isn't a valid regular expression: {e.Message}"); }
        }
        c.Args.Int("timeoutMs", PortExpect.DefaultTimeoutMs, 0, PortExpect.MaxTimeoutMs);
    }

    /// <summary>
    /// Runs expectPortTx or expectPortRx. An expectPortTx looks at what was sent after the last expectPortTx match on the port. A reply also
    /// has to come after the command expectPortTx matched, so an earlier reply with the same text can't pass for it.
    /// </summary>
    private static async Task Expect(TestStepContext c, TrafficDir dir)
    {
        var rx = dir == TrafficDir.Rx;
        var text = c.Args.String("text") ?? "";
        var real = rx && c.Args.Bool("real", false);
        int? maxReply = rx && c.Args.Has("maxReplyMs") ? c.Args.Int("maxReplyMs", 1, 1, PortExpect.MaxTimeoutMs) : null;
        var src = Source(c, c.Args.MainText("a COM port or socket"));
        var key = (c.Slot.Number, c.TestStarted, src.Key);
        var marks = Consumed.GetValueOrDefault(key);
        var unanswered = marks.Tx != null && (marks.Rx == null || marks.Tx > marks.Rx);
        var r = await PortExpect.WaitAsync(c.Slot.Io, src, new PortExpectation
        {
            Dir = dir, Text = text, Regex = c.Args.Bool("regex", false), IgnoreCase = c.Args.Bool("ignoreCase", false),
            Since = c.TestStarted, SinceMark = !rx || unanswered ? marks.Tx : marks.Rx,
            TimeoutMs = c.Args.Int("timeoutMs", Math.Max(PortExpect.DefaultTimeoutMs, maxReply ?? 0), 0, PortExpect.MaxTimeoutMs),
            RealOnly = real && !c.Simulated, MaxReplyMs = maxReply, ReplyToMark = unanswered ? marks.TxEnd : null,
        }, c.Cancel);
        if (r.Note is { } note) c.Notes.Add(note + (real && c.Simulated ? " \"real\" is only checked live." : ""));
        if (rx || r.Passed) c.Saw(text, r.Passed ? SimText.Escape(r.Match.Text!) + (r.Real == false ? $" (from {r.From}, not a real device)" : "") : null, r.ReplyMs);
        if (!r.Passed) c.Fail(r.Problem!, text, r.Actual(dir));
        Consumed[key] = rx ? marks with { Rx = r.Match.Entries[^1].Mark } : marks with { Tx = r.Match.Mark, TxEnd = r.Match.Entries[^1].Mark };
        Trim();
    }

    private static TrafficSource Source(TestStepContext c, string port)
    {
        var src = PortTraffic.Find(c.Slot.Io, port);
        if (src != null) return src;
        var open = c.Slot.Io.Ports.All.Select(p => p.Key).Concat(c.Slot.Io.Sockets.All.Where(x => x.Closed == null).Select(x => $"socket:{x.Id}")).Take(20).ToList();
        throw new TestStepFailedException($"Slot {c.Slot.Number} has no COM port or socket \"{port}\". " + (open.Count == 0 ? "None is open: is the program running?" : "Open: " + string.Join(", ", open) + "."));
    }

    private static SimHost Sim(TestStepContext c, string target)
    {
        var t = target.Trim();
        if (t.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) t = t[4..];
        if (c.Slot.Io.Simulators.Find(t) is { } h) return h;
        var all = c.Slot.Io.Simulators.All;
        throw new TestStepFailedException(all.Count == 0 ? $"Slot {c.Slot.Number} has no simulators."
            : $"Slot {c.Slot.Number} has no simulator \"{t}\". Its simulators: {string.Join(", ", all.Select(x => $"{x.Def.Id} ({x.Def.Name})"))}.");
    }

    private static uint? Eisc(string target)
    {
        var t = target.Trim();
        if (!t.StartsWith("eisc:", StringComparison.OrdinalIgnoreCase)) return null;
        t = t[5..].Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        if (uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id is > 0 and <= 0xFE) return id;
        throw new TestStepFailedException("An EISC target is \"eisc:XX\" with its IP ID in hex, 01 to FE.");
    }

    private static bool TryScale(string s, out double scale) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out scale) && scale >= SlotClock.MinScale && scale <= SlotClock.MaxScale;

    private static bool TryDate(string s, out DateTime when) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out when);

    /// <summary>Keeps the per-test match marks from growing without end (they only matter while their test runs).</summary>
    private static void Trim()
    {
        if (Consumed.Count < 500) return;
        var cutoff = DateTimeOffset.Now.AddHours(-1);
        foreach (var k in Consumed.Keys.Where(k => k.Test < cutoff).ToList()) Consumed.TryRemove(k, out _);
    }
}
