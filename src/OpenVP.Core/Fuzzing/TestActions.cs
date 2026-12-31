using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Fuzzing;

/// <summary>The kinds of <see cref="TestAction"/>.</summary>
public static class ActionKind
{
    public const string Press = "press", Level = "level", Text = "text", Reply = "reply", BadReply = "badReply", Fault = "fault", Link = "link", Wait = "wait";
    public static readonly IReadOnlyList<string> All = [Press, Level, Text, Reply, BadReply, Fault, Link, Wait];
}

/// <summary>One thing done to a slot: a button, a slider, a text, a device's reply, a device or panel that drops off, or nothing for a while.</summary>
/// <param name="Target">The signal, COM port, simulator id or IP ID (hex) it is done to.</param>
/// <param name="Value">level: 0-65535; text: the text; reply, badReply: the text with escapes; fault: a simulator fault kind, or clear; link: online or offline.</param>
/// <param name="HoldMs">press: how long it is held.</param>
/// <param name="AfterMs">How long to wait after it, on the program's clock.</param>
/// <param name="Seed">fault: which replies are hit.</param>
public sealed record TestAction(string Kind, string Target = "", string? Value = null, int HoldMs = 0, int AfterMs = 0, int Seed = 0)
{
    /// <summary>For people: "Press Power_On, hold 100 ms, then wait 300 ms".</summary>
    [JsonIgnore]
    public string Describe
    {
        get
        {
            var what = Kind switch
            {
                ActionKind.Press => $"Press {Target}, hold {HoldMs} ms",
                ActionKind.Level => $"Set {Target} to {Value}",
                ActionKind.Text => $"Send {Target} the text \"{Short(SimText.Escape(Value ?? ""))}\"",
                ActionKind.Reply => $"The device on {Target} sends \"{Short(Value ?? "")}\"",
                ActionKind.BadReply => $"The device on {Target} sends rubbish: \"{Short(Value ?? "")}\"",
                ActionKind.Fault when Value == "clear" => $"Simulator {Target} works again",
                ActionKind.Fault => $"Simulator {Target}: {Value?.Replace('_', ' ')}",
                ActionKind.Link => $"The panel at IP ID {Target} {(Value == "online" ? "connects" : "drops off")}",
                _ => "Do nothing"
            };
            return AfterMs > 0 ? $"{what}, then wait {AfterMs} ms" : what;
        }
    }

    private static string Short(string s) => s.Length > 80 ? s[..80] + "…" : s;
}

public sealed record TestControl(string Name, SigKind Kind);
/// <param name="Replies">What its simulator may answer, with escapes; empty without a simulator.</param>
public sealed record TestPort(string Key, IReadOnlyList<string> Replies);
public sealed record TestSimulator(string Id, string Kind);

/// <summary>What there is to act on in a slot: what its panels can send, the COM ports, the simulators and the panels themselves. In a fixed order.</summary>
public sealed record TestSurface(IReadOnlyList<TestControl> Controls, IReadOnlyList<TestPort> Ports, IReadOnlyList<TestSimulator> Simulators, IReadOnlyList<string> Panels, IReadOnlyList<string> Notes)
{
    public const int MaxControls = 4000;

    /// <summary>The same for the same program, panels and simulators: a seed gives the same actions only as long as this doesn't change.</summary>
    [JsonIgnore]
    public string Fingerprint
    {
        get
        {
            var all = string.Join('\n', Controls.Select(c => $"{c.Kind} {c.Name}").Concat(Ports.Select(p => $"port {p.Key} {string.Join('\t', p.Replies)}")).Concat(Simulators.Select(s => $"sim {s.Id} {s.Kind}")).Concat(Panels));
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(all)))[..12].ToLowerInvariant();
        }
    }

    /// <param name="controls">Only these: control ids, labels or signal names, with * and ?, or /regular expressions/. Null: every join the program reads from its panels.</param>
    /// <param name="exclude">Never these, however they are wired or named (as a live suite's neverPress).</param>
    /// <exception cref="ArgumentException">A name matches nothing, or can't be read.</exception>
    public static TestSurface Of(ProgramSlot slot, IReadOnlyList<string>? controls = null, IReadOnlyList<string>? exclude = null)
    {
        var rt = slot.Runtime ?? throw new ArgumentException($"Slot {slot.Number} has no program.");
        var notes = new List<string>();
        IEnumerable<TestControl> found;
        LiveGuard? guard = null;
        try
        {
            found = controls is { Count: > 0 } ? Chosen(slot, controls) : FromPanels(slot, rt, notes);
            if (exclude is { Count: > 0 }) guard = new LiveGuard(slot, new LiveSettings { NeverPress = exclude });
        }
        catch (TestSuiteFormatException e) { throw new ArgumentException(e.Message); }
        if (guard?.Problems() is { Count: > 0 } wrong) throw new ArgumentException(wrong[0].Replace("the suite's neverPress", "exclude"));
        var list = found.Where(c => c.Name is not ("0" or "1")).DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Where(c => guard?.CheckSignal(c.Name, c.Kind == SigKind.Digital ? SigValue.True : c.Kind == SigKind.Analog ? (ushort)1 : "x") == null)
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        if (list.Count > MaxControls) { notes.Add($"Only the first {MaxControls} of {list.Count} controls are used."); list = list.Take(MaxControls).ToList(); }
        var sims = slot.Io.Simulators.All.Where(s => s.Def.Enabled && (s.ComActive || s.Listening)).OrderBy(s => s.Def.Id, StringComparer.Ordinal).ToList();
        return new(list,
            slot.Io.Ports.All.Where(p => p.Open).Select(p => new TestPort(p.Key, sims.Where(s => s.MatchesCom(p.Key)).SelectMany(s => Replies(s.Def)).Distinct().Take(100).ToList())).ToList(),
            sims.Select(s => new TestSimulator(s.Def.Id, s.Def.Kind)).ToList(),
            slot.Devices.Where(IsPanel).Select(d => $"{d.IpId:X2}").Order(StringComparer.Ordinal).ToList(), notes);
    }

    private static bool IsPanel(JoinDevice d) => d.Type != "EISC" && !d.UsesComponents;

    // {name} stands for something the simulator fills in, and ${name} for a suite's variable: neither can be sent as it is.
    private static IEnumerable<string> Replies(SimDef d) => d.Rules.Select(r => r.Reply).Concat(d.OnConnect).Concat(d.Unsolicited.Select(u => u.Text))
        .Where(t => !string.IsNullOrEmpty(t) && !t.Contains('{') && !t.Contains('$'));

    private static IEnumerable<TestControl> Chosen(ProgramSlot slot, IReadOnlyList<string> names)
    {
        var all = PanelControls.ForSlot(slot)!.Groups.SelectMany(g => g.Controls).ToList();
        var res = new List<TestControl>();
        foreach (var n in names.Select(n => n.Trim()).Where(n => n.Length > 0))
        {
            var p = NamePattern.Parse(n, "controls");
            var hits = all.Where(c => p.Matches(c.Id) || p.Matches(c.DriveName) || p.Matches(c.Label)).Select(c => new TestControl(c.DriveName, PanelControls.KindOf(c.Kind))).ToList();
            if (hits.Count == 0 && p.Exact)
                try { var c = PanelControls.Resolve(slot, n); hits.Add(new(c.Drive, c.SigKind)); } catch (ControlNotFoundException) { }
            if (hits.Count == 0) throw new ArgumentException($"No control or signal of this program matches \"{n}\".");
            res.AddRange(hits);
        }
        return res;
    }

    private static List<TestControl> FromPanels(ProgramSlot slot, IProgramRuntime rt, List<string> notes)
    {
        var res = new List<TestControl>();
        var named = rt is IProgramGraphSource; // a SIMPL Windows program's joins have signals; a SIMPL# program's joins are its signals
        void Add(uint ip, JoinKey key) { if (key.Join is > 0 and < LiveGuard.ReservedJoins) res.Add(new($"IPID{ip:X2}.out.{key}", key.Kind)); }
        foreach (var d in slot.Devices.Where(IsPanel))
        {
            var use = (rt as IPanelJoinSource)?.PanelJoins(d.IpId);
            foreach (var j in use?.Joins.Where(j => j is { FromDevice: true, Live: true }) ?? [])
            {
                if (named) { if (j is { Signal: { } s, Kind: { } k } && j.Join < LiveGuard.ReservedJoins) res.Add(new(s, k)); continue; }
                foreach (var so in j.SmartObject == ProgramJoin.AnyObject ? use!.SmartObjects.Distinct() : [j.SmartObject ?? 0])
                    // The code compares the number without saying the kind: a press and a level can both reach it.
                    foreach (var k in j.Kind is { } known ? [known] : new[] { SigKind.Digital, SigKind.Analog, SigKind.Serial })
                        Add(d.IpId, new JoinKey(k, j.Join, so));
            }
            if (!named) foreach (var k in d.InputSnapshot().Keys) Add(d.IpId, k);
        }
        if (!named)
            foreach (var p in PanelUi.ForSlot(slot.Processor, slot.Number))
            {
                if (p.Project is not { } sg || slot.FindPanelDevice(p.IpId) is not { } d) continue;
                foreach (var c in PanelUi.Controls(sg))
                {
                    Add(d.IpId, PanelUi.Key(c, SigKind.Digital, c.Joins.Press));
                    Add(d.IpId, PanelUi.Key(c, SigKind.Analog, c.Joins.AnalogOut));
                    Add(d.IpId, PanelUi.Key(c, SigKind.Serial, c.Joins.SerialOut));
                }
            }
        if (res.Count == 0) notes.Add("OpenVP found nothing this program reads from a panel. Name the controls to use.");
        return res;
    }
}

/// <summary>What the actions are like: how often each kind comes, how long presses last and what lies between.</summary>
public sealed record ActionProfile
{
    /// <summary>Weights by <see cref="ActionKind"/>; a kind left out never comes.</summary>
    public IReadOnlyDictionary<string, int> Weights { get; init; } = Random;
    public IReadOnlyList<int> HoldsMs { get; init; } = [100, 100, 100, 50, 600, 3000];
    public IReadOnlyList<int> GapsMs { get; init; } = [0, 50, 100, 100, 300, 1000, 5000];

    /// <summary>For finding faults: everything, and close together.</summary>
    public static readonly IReadOnlyDictionary<string, int> Random = new Dictionary<string, int>
    {
        [ActionKind.Press] = 10, [ActionKind.Level] = 4, [ActionKind.Text] = 2, [ActionKind.Reply] = 3, [ActionKind.BadReply] = 2, [ActionKind.Fault] = 1, [ActionKind.Link] = 1, [ActionKind.Wait] = 1
    };

    /// <summary>For using a room as people do, for a long time: presses, sliders and pauses, nothing broken.</summary>
    public static readonly ActionProfile Everyday = new()
    {
        Weights = new Dictionary<string, int> { [ActionKind.Press] = 10, [ActionKind.Level] = 3, [ActionKind.Wait] = 3 }, HoldsMs = [100, 150, 250], GapsMs = [500, 1000, 2000, 5000, 30_000]
    };
}

/// <summary>Makes actions from a seed: the same seed, surface and profile always give the same ones, on any computer. Not thread-safe.</summary>
public sealed class ActionGenerator
{
    private readonly TestSurface _surface;
    private readonly ActionProfile _profile;
    private readonly ILookup<SigKind, TestControl> _controls;
    private readonly List<(string Kind, int Weight)> _kinds;
    private readonly HashSet<string> _faulty = new(StringComparer.Ordinal), _offline = new(StringComparer.Ordinal);
    private ulong _state;

    /// <exception cref="ArgumentException">There is nothing in the slot the profile's kinds could act on.</exception>
    public ActionGenerator(TestSurface surface, int seed, ActionProfile? profile = null)
    {
        (_surface, _profile, _state) = (surface, profile ?? new(), (ulong)(uint)seed);
        _controls = surface.Controls.ToLookup(c => c.Kind);
        if (_profile.HoldsMs.Count == 0 || _profile.GapsMs.Count == 0) throw new ArgumentException("A profile needs hold and gap times.");
        bool Has(string kind) => kind switch
        {
            ActionKind.Press => _controls.Contains(SigKind.Digital), ActionKind.Level => _controls.Contains(SigKind.Analog), ActionKind.Text => _controls.Contains(SigKind.Serial),
            ActionKind.Reply => surface.Ports.Any(p => p.Replies.Count > 0), ActionKind.BadReply => surface.Ports.Count > 0, ActionKind.Fault => surface.Simulators.Count > 0,
            ActionKind.Link => surface.Panels.Count > 0, _ => true
        };
        _kinds = ActionKind.All.Select(k => (k, _profile.Weights.GetValueOrDefault(k))).Where(k => k.Item2 > 0 && Has(k.k)).ToList();
        if (_kinds.All(k => k.Kind == ActionKind.Wait)) throw new ArgumentException("There is nothing to act on in this slot: " + (surface.Notes.LastOrDefault() ?? "no controls, COM ports or simulators of the kinds asked for."));
    }

    // SplitMix64: a few lines, and unlike System.Random its numbers are written down.
    private ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    private int Below(int n) => (int)(Next() % (ulong)n);
    private T Pick<T>(IReadOnlyList<T> l) => l[Below(l.Count)];
    private TestControl Control(SigKind k) => Pick(_controls[k].ToList());

    public IEnumerable<TestAction> Take(int count) { for (var i = 0; i < count; i++) yield return NextAction(); }

    public TestAction NextAction()
    {
        var at = Below(_kinds.Sum(k => k.Weight));
        var kind = _kinds.First(k => (at -= k.Weight) < 0).Kind;
        var gap = Pick(_profile.GapsMs);
        switch (kind)
        {
            case ActionKind.Press: return new(kind, Control(SigKind.Digital).Name, HoldMs: Pick(_profile.HoldsMs), AfterMs: gap);
            case ActionKind.Level:
                var level = Below(8) switch { 0 => 0, 1 => 65535, 2 => 1, 3 => 32768, _ => Below(65536) };
                return new(kind, Control(SigKind.Analog).Name, level.ToString(CultureInfo.InvariantCulture), AfterMs: gap);
            case ActionKind.Text:
                return new(kind, Control(SigKind.Serial).Name, Below(6) switch { 0 => "", 1 => new string('A', 300), 2 => "\"quoted\", \\ and \r\n", 3 => "Ünïcödé ★", 4 => Below(100_000).ToString(CultureInfo.InvariantCulture), _ => Letters(1 + Below(20)) }, AfterMs: gap);
            case ActionKind.Reply:
                var with = Pick(_surface.Ports.Where(p => p.Replies.Count > 0).ToList());
                return new(kind, with.Key, Pick(with.Replies), AfterMs: gap);
            case ActionKind.BadReply:
                var port = Pick(_surface.Ports);
                return new(kind, port.Key, SimText.Escape(Rubbish(port)), AfterMs: gap);
            case ActionKind.Fault:
                var sim = Pick(_surface.Simulators);
                if (_faulty.Remove(sim.Id)) return new(kind, sim.Id, "clear", AfterMs: gap);
                var faults = sim.Kind switch
                {
                    "com" => new[] { SimFaultSet.Offline, SimFaultSet.Delay, SimFaultSet.Drop, SimFaultSet.Garbage },
                    "tcp" => [SimFaultSet.Offline, SimFaultSet.Delay, SimFaultSet.Drop, SimFaultSet.Garbage, SimFaultSet.Disconnect, SimFaultSet.RefuseConnections],
                    _ => [SimFaultSet.Offline, SimFaultSet.Delay, SimFaultSet.Drop, SimFaultSet.Garbage]
                };
                var fault = Pick(faults);
                if (fault != SimFaultSet.Disconnect) _faulty.Add(sim.Id);
                return new(kind, sim.Id, fault, AfterMs: gap, Seed: Below(1_000_000));
            case ActionKind.Link:
                var panel = Pick(_surface.Panels);
                if (!_offline.Remove(panel)) { _offline.Add(panel); return new(kind, panel, "offline", AfterMs: gap); }
                return new(kind, panel, "online", AfterMs: gap);
            default: return new(ActionKind.Wait, AfterMs: 1000 + Below(10) * 1000);
        }
    }

    private string Letters(int n) => string.Concat(Enumerable.Range(0, n).Select(_ => (char)('a' + Below(26))));

    // Never '$', which means a variable in a suite.
    private char Any() { char c; do c = (char)Below(256); while (c == '$'); return c; }

    private string Rubbish(TestPort p)
    {
        if (p.Replies.Count == 0 || Below(3) == 0)
            return Below(4) switch { 0 => "\r\n\r\n", 1 => new string('9', 600), _ => string.Concat(Enumerable.Range(0, 1 + Below(40)).Select(_ => Any())) };
        var t = SimText.Unescape(Pick(p.Replies));
        switch (Below(4))
        {
            case 0: return t[..Math.Max(1, Below(t.Length))];              // cut off
            case 1: return t + t[..Math.Max(1, t.Length / 2)];              // and half of it again
            case 2: return t.TrimEnd('\r', '\n') is { Length: > 0 } x ? x : t; // the end never comes
            default:
                var b = new StringBuilder(t);
                b[Below(b.Length)] = Any();
                return b.ToString();
        }
    }
}
