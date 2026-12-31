using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Testing;

/// <summary>A control name in a "live" block: exact (ignoring case), with * and ?, or a /regular expression/.</summary>
internal sealed class NamePattern
{
    private readonly Regex? _regex;
    private readonly string? _join;

    private NamePattern(string text, Regex? regex)
    {
        Text = text;
        _regex = regex;
        if (regex == null && LiveGuard.TryJoinName(text, out var ip, out var key)) _join = LiveGuard.JoinName(ip, key);
    }

    public string Text { get; }
    /// <summary>A plain name, so matching nothing is a mistake.</summary>
    public bool Exact => _regex == null;
    /// <summary>Names a join outright (IPID03.d10), which can't be a misspelt label.</summary>
    public bool IsJoin => _join != null;

    public static NamePattern Parse(string text, string where)
    {
        if (text.Length > 2 && text.StartsWith('/') && text.EndsWith('/'))
        {
            try { return new NamePattern(text, new Regex(text[1..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200))); }
            catch (ArgumentException e) { throw new TestSuiteFormatException($"The pattern {text} in \"{where}\" isn't a valid regular expression: {e.Message}"); }
        }
        if (text.Contains('*') || text.Contains('?'))
            return new NamePattern(text, new Regex("^" + Regex.Escape(text).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking));
        return new NamePattern(text, null);
    }

    public bool Matches(string name)
    {
        if (_regex == null) return name.Equals(_join ?? Text, StringComparison.OrdinalIgnoreCase);
        try { return _regex.IsMatch(name); }
        catch (RegexMatchTimeoutException) { return true; } // can't tell: treat it as listed
    }
}

/// <summary>
/// The limits and neverPress list of a live run. They are held against what a step drives, not against how it names it: a control's id, label,
/// signal, panel button, list entry, CH5 contract name and device join are one thing here, followed through the program's wiring where the
/// runtime can describe it (SIMPL Windows and compiled programs). Anything it can't identify is refused. Thread-safe.
/// </summary>
internal sealed class LiveGuard
{
    /// <summary>From here up a panel's joins are reserved ones, wired to device extenders the wiring list doesn't cover.</summary>
    internal const uint ReservedJoins = 17000;

    private sealed record Rule(string? Never, LiveLimit? Limit);

    private readonly ProgramSlot _slot;
    private readonly List<NamePattern> _never;
    private readonly List<(NamePattern Name, LiveLimit Limit)> _limits;
    private readonly object _gate = new();
    private (int Generation, int Devices) _builtFor = (-1, -1);

    // What the program and its panels look like, rebuilt when the program changes.
    private Dictionary<string, SigKind> _signals = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<(uint, JoinKey), string> _signalOf = new();
    private ILookup<string, (uint Ip, JoinKey Key)> _joinsOf = Enumerable.Empty<(uint, JoinKey)>().ToLookup(_ => "");
    private Dictionary<(uint, JoinKey), List<string>> _panelNames = new();
    private Dictionary<(uint, uint), List<string>> _listNames = new();
    private Dictionary<uint, List<Ch5Contract>> _contracts = new();
    private readonly HashSet<uint> _wired = new();
    private readonly Dictionary<string, Rule> _rules = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _problems = new();

    public LiveGuard(ProgramSlot slot, LiveSettings live)
    {
        _slot = slot;
        _never = live.NeverPress.Select(n => NamePattern.Parse(n, "neverPress")).ToList();
        _limits = live.Limits.Select(l => (NamePattern.Parse(l.Control, "limits"), l)).ToList();
    }

    private bool Active => _never.Count > 0 || _limits.Count > 0;

    /// <summary>Names in the block that match nothing in the slot: they would protect nothing, so the run may not start.</summary>
    public IReadOnlyList<string> Problems()
    {
        if (!Active) return Array.Empty<string>();
        lock (_gate) { Build(); return _problems; }
    }

    // ------------------------------------------------------------------ what may be sent

    /// <summary>Why this value may not go to a device join (the program's IP ID), or null.</summary>
    public string? CheckInput(uint ip, JoinKey key, object? value, IEnumerable<string>? alsoCalled = null)
    {
        if (!Active) return null;
        lock (_gate)
        {
            Build();
            if (_problems.Count > 0) return _problems[0];
            if (_wired.Contains(ip) && key.Join >= ReservedJoins && !_signalOf.ContainsKey((ip, key)))
                return $"{JoinName(ip, key)} is a reserved join; OpenVP can't tell which signal it drives, so it can't check it against the limits and neverPress.";
            var name = JoinName(ip, key);
            if (!_rules.TryGetValue(name, out var rule)) _rules[name] = rule = RuleFor(NamesOf(ip, key));
            if (alsoCalled != null && RuleFor(alsoCalled) is var more) rule = new Rule(rule.Never ?? more.Never, Lower(rule.Limit, more.Limit));
            return Verdict(rule, name, key.Kind, value);
        }
    }

    /// <summary>Why this value may not be forced on a signal, or null.</summary>
    public string? CheckSignal(string signal, object? value)
    {
        if (!Active) return null;
        if (TryJoinName(signal, out var ip, out var key)) return CheckInput(ip, key, value);
        lock (_gate)
        {
            Build();
            if (_problems.Count > 0) return _problems[0];
            if (!_signals.TryGetValue(signal, out var kind))
                return $"The program lists no signal \"{signal}\", so OpenVP can't check it against the limits and neverPress.";
            if (!_rules.TryGetValue("signal " + signal, out var rule)) _rules["signal " + signal] = rule = RuleFor(NamesOfSignal(signal));
            return Verdict(rule, signal, kind, value);
        }
    }

    private static string? Verdict(Rule rule, string name, SigKind kind, object? value)
    {
        if (rule.Never is { } n) return $"{name} is on the suite's neverPress list ({n}).";
        if (rule.Limit is not { } l || kind != SigKind.Analog) return null;
        var v = (ushort)SigValue.Coerce(SigKind.Analog, value);
        return v <= l.Max ? null : $"{v} ({Percent(v)}) for {name} is over the suite's limit of {l.Max} ({Percent(l.Max)}) for \"{l.Control}\".";
    }

    private static string Percent(ushort v) => (v * 100.0 / 65535).ToString("0.#", CultureInfo.InvariantCulture) + "%";
    private static LiveLimit? Lower(LiveLimit? a, LiveLimit? b) => a == null ? b : b == null || a.Max <= b.Max ? a : b;

    private Rule RuleFor(IEnumerable<string> names)
    {
        var all = names.ToList();
        LiveLimit? limit = null;
        foreach (var (p, l) in _limits) if (all.Any(p.Matches)) limit = Lower(limit, l);
        return new Rule(_never.FirstOrDefault(p => all.Any(p.Matches))?.Text, limit);
    }

    // ------------------------------------------------------------------ what a step would send

    /// <summary>
    /// Why a step may not run, or null. Looks at everything the step would send before it sends any of it. A step that names something that
    /// isn't there gives null: it fails by itself, with a better message, without sending anything.
    /// </summary>
    public string? CheckStep(string kind, JsonElement step, TestRunOptions options)
    {
        if (!Active || _slot.Runtime == null) return null;
        var a = new TestStepArgs(kind, step);
        try
        {
            switch (kind)
            {
                case "press": return CheckSignal(PanelControls.Resolve(_slot, a.MainText("a control name")).Drive, SigValue.True);
                case "set":
                    var ctl = PanelControls.Resolve(_slot, a.MainText("a control name"));
                    return CheckSignal(ctl.Drive, PanelControls.ParseValue(ctl.SigKind, a.String("value")));
                case "pressPanel":
                case "setPanel": return CheckPanel(a);
                case "replay": return CheckReplay(a, options);
                case "restoreState": return CheckRestore(a);
                default: return null;
            }
        }
        catch (Exception e) when (e is ControlNotFoundException or PanelUiException or TestStepFailedException or TestSuiteFormatException or FormatException) { return null; }
        catch (Exception e) { return $"Couldn't check what the step would send: {e.Message}"; }
    }

    private string? CheckPanel(TestStepArgs a)
    {
        var project = PanelUi.FindSmartGraphics(_slot.Processor, _slot.Number, a.String("ipId"));
        var c = PanelSteps.Resolve(project.Project!, a.MainText("a control label or id"), a.String("page"));
        if (_slot.FindPanelDevice(project.IpId) is not { } device) return null;
        var names = ControlNames(c);
        if (a.Kind == "pressPanel")
        {
            var join = a.Has("item") ? PanelUi.ListItemJoins(c.Object, a.Int("item", 1, 1, 10_000)).Press : c.Joins.Press;
            return join == 0 ? null : CheckInput(device.IpId, PanelUi.Key(c, SigKind.Digital, join), SigValue.True, names);
        }
        if (c.Joins.AnalogOut != 0) return CheckInput(device.IpId, PanelUi.Key(c, SigKind.Analog, c.Joins.AnalogOut), PanelControls.ParseValue(SigKind.Analog, a.String("value")), names);
        return c.Joins.SerialOut == 0 ? null : CheckInput(device.IpId, PanelUi.Key(c, SigKind.Serial, c.Joins.SerialOut), a.String("value"), names);
    }

    private string? CheckReplay(TestStepArgs a, TestRunOptions options)
    {
        if (options.Recordings is not { } store) return null;
        var r = a.MainText("a recording id, name or file");
        Recording? rec;
        if (BuiltInSteps.IsFile(r))
        {
            var path = options.ResolveFile(r);
            if (!File.Exists(path) || new FileInfo(path).Length > RecordingStore.MaxFileBytes) return null;
            rec = RecordingJson.Parse(File.ReadAllBytes(path));
        }
        else rec = BuiltInSteps.FindRecording(store, _slot.Number, r) is { } info ? store.Store.Load(_slot.Number, info.Id) : null;
        if (rec == null) return null;
        string? In(string? refusal, string what) => refusal == null ? null : $"The recording \"{(rec.Name.Length > 0 ? rec.Name : r)}\" {what}: {refusal}";

        var eisc = a.Bool("includeEisc", true);
        var inputs = rec.Inputs.Where(i => eisc || i.Source != RecordedInput.EiscSource).ToList();
        foreach (var i in inputs)
            if (In(CheckInput(i.Ip, i.Key, i.Value), $"sends a refused input at {i.T} ms") is { } no) return no;
        // Before it starts, a replay puts the joins it uses back to what they held when the recording began.
        var start = new Dictionary<(uint, JoinKey), object?>();
        foreach (var d in rec.StartInputs) foreach (var j in d.Joins) start[(d.Ip, j.Key)] = j.Value;
        foreach (var j in inputs.Select(i => (i.Ip, i.Key)).Distinct())
            if (start.TryGetValue(j, out var v) && In(CheckInput(j.Ip, j.Key, v), "starts from a refused value") is { } no) return no;
        foreach (var f in rec.Forces)
            if (In(CheckSignal(f.Signal, f.Pulse ? SigValue.True : f.Value), $"forces a refused signal at {f.T} ms") is { } no) return no;
        return null;
    }

    private string? CheckRestore(TestStepArgs a)
    {
        var name = a.MainText("a name");
        if (!SlotStateStore.IsValidName(name) || SlotStateStore.For(_slot.Processor).Get(_slot.Number, name) is not { } snap) return null;
        var reload = (a.String("mode") ?? "live").Trim().Equals("reload", StringComparison.OrdinalIgnoreCase);
        string? In(string? refusal) => refusal == null ? null : $"The state \"{name}\" would send a refused value: {refusal}";
        static SigKind Kind(string k) => JoinKey.ParseKind(k);

        // Only what differs is sent (after a reload, everything that isn't at its default).
        var wanted = new HashSet<(uint, JoinKey)>();
        foreach (var i in snap.Inputs)
        {
            var key = new JoinKey(Kind(i.Kind), i.Join, i.SmartObject);
            var ip = uint.Parse(i.IpId, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            wanted.Add((ip, key));
            var want = SlotStateStore.Value(i.Kind, i.Value);
            var now = reload ? SigValue.Default(key.Kind) : _slot.FindDevice(ip)?.GetInput(key);
            if ((now == null || !SigValue.AreEqual(now, want)) && In(CheckInput(ip, key, want)) is { } no) return no;
        }
        if (reload) return null;
        foreach (var d in _slot.Devices)
            foreach (var (k, v) in d.InputSnapshot())
                if (!wanted.Contains((d.IpId, k)) && !SigValue.AreEqual(v, SigValue.Default(k.Kind)) && In(CheckInput(d.IpId, k, SigValue.Default(k.Kind))) is { } no) return no;
        var current = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var s in _slot.Runtime?.GetSignals() ?? Array.Empty<SignalInfo>()) current[s.Name] = s.Value;
        foreach (var s in snap.Signals)
        {
            if (SlotStateStore.IsJoinSignal(s.Name) || !current.TryGetValue(s.Name, out var now)) continue;
            var kind = Kind(s.Kind);
            var want = SlotStateStore.Value(s.Kind, s.Value);
            if (!SigValue.AreEqual(SigValue.Coerce(kind, now), want) && In(CheckSignal(s.Name, want)) is { } no) return no;
        }
        return null;
    }

    // ------------------------------------------------------------------ everything one control is called

    private IEnumerable<string> NamesOf(uint ip, JoinKey key)
    {
        if (!_signalOf.TryGetValue((ip, key), out var signal)) return JoinNames(ip, key);
        return JoinNames(ip, key).Concat(NamesOfSignal(signal));
    }

    /// <summary>A signal's own names, and those of every panel join wired to it (the same button on another panel).</summary>
    private IEnumerable<string> NamesOfSignal(string signal) =>
        SignalNames(signal).Concat(_joinsOf[signal].SelectMany(j => JoinNames(j.Ip, j.Key)));

    private static IEnumerable<string> SignalNames(string name)
    {
        yield return name;
        yield return AutoPanel.Label(name, null);
        if (AutoPanel.Prefix(name) is { Length: > 0 } p) yield return AutoPanel.Label(name, p); // as the generated panel labels it in its group
    }

    private IEnumerable<string> JoinNames(uint ip, JoinKey key)
    {
        yield return JoinName(ip, key);
        yield return $"IPID{ip:X2}.out.{key}";
        yield return $"IPID{ip:X2}.in.{key}";
        var kind = AutoPanel.KindName(key.Kind);
        yield return $"{(key.SmartObject != 0 ? $"Smart object {key.SmartObject} · " : "")}{char.ToUpperInvariant(kind[0])}{kind[1..]} {key.Join}";
        if (_panelNames.TryGetValue((ip, key), out var labels)) foreach (var l in labels) yield return l;
        if (key.SmartObject != 0 && _listNames.TryGetValue((ip, key.SmartObject), out var lists)) foreach (var l in lists) yield return l;
        if (_contracts.TryGetValue(ip, out var contracts))
            foreach (var c in contracts)
                if (c.NameOf(key, true) is { } n) { yield return n; if (c.Name.Length > 0) yield return c.Name + "." + n; }
    }

    private static List<string> ControlNames(PanelUiControl c) => new[] { c.Id, c.Label, c.Object.Name.Trim() }.Where(n => n.Length > 0).ToList();

    private void Build()
    {
        if (_slot.Runtime is not { } rt) { _problems = new() { "No program is loaded, so OpenVP can't check the limits and neverPress." }; _builtFor = (-1, -1); return; }
        var devices = _slot.Devices;
        var now = (_slot.Generation, devices.Count);
        if (_builtFor == now) return;
        _rules.Clear();
        _wired.Clear();
        _signals = new(StringComparer.OrdinalIgnoreCase);
        foreach (var s in rt.GetSignals()) _signals.TryAdd(s.Name, s.Kind);
        _signalOf = new();
        if (rt is IProgramGraphSource && rt is IPanelJoinSource wiring) // named signals; a SIMPL# program's joins are its signals
            foreach (var d in devices)
            {
                if (wiring.PanelJoins(d.IpId) is not { } use) continue;
                _wired.Add(d.IpId);
                foreach (var j in use.Joins)
                    if (j is { FromDevice: true, Signal: { } sig, Kind: { } k }) _signalOf.TryAdd((d.IpId, new JoinKey(k, j.Join, j.SmartObject ?? 0)), sig);
            }
        _joinsOf = _signalOf.ToLookup(p => p.Value, p => (Ip: p.Key.Item1, Key: p.Key.Item2), StringComparer.OrdinalIgnoreCase);

        _panelNames = new();
        _listNames = new();
        _contracts = new();
        void Name(uint ip, JoinKey key, IEnumerable<string> names)
        {
            if (key.Join == 0) return;
            if (!_panelNames.TryGetValue((ip, key), out var l)) _panelNames[(ip, key)] = l = new();
            l.AddRange(names);
        }
        foreach (var p in PanelUi.ForSlot(_slot.Processor, _slot.Number))
        {
            if (_slot.Io.Remap.ToProgram(p.IpId) is not { } ip || p.Project is not { } sg) continue;
            foreach (var c in PanelUi.Controls(sg))
            {
                var names = ControlNames(c);
                Name(ip, PanelUi.Key(c, SigKind.Digital, c.Joins.Press), names);
                Name(ip, PanelUi.Key(c, SigKind.Analog, c.Joins.AnalogOut), names);
                Name(ip, PanelUi.Key(c, SigKind.Serial, c.Joins.SerialOut), names);
                if (c.Type != "list") continue;
                if (c.Joins.SmartObject != 0)
                {
                    if (!_listNames.TryGetValue((ip, c.Joins.SmartObject), out var l)) _listNames[(ip, c.Joins.SmartObject)] = l = new();
                    l.AddRange(names);
                }
                var items = c.Object.Items ?? Array.Empty<string>();
                for (var i = 0; i < items.Count; i++)
                    Name(ip, PanelUi.Key(c, SigKind.Digital, PanelUi.ListItemJoins(c.Object, i + 1).Press), names.Append(items[i].Trim()));
            }
        }
        var ch5 = new Ch5Panels(_slot.Processor.DataDirectory);
        foreach (var d in devices)
            foreach (var id in new[] { d.IpId, _slot.PublicIpId(d.IpId) }.Distinct())
                if (ch5.Contract(_slot.Number, id) is { } contract)
                {
                    if (!_contracts.TryGetValue(d.IpId, out var l)) _contracts[d.IpId] = l = new();
                    l.Add(contract);
                }
        _problems = Unmatched(devices);
        _builtFor = now;
    }

    /// <summary>The plain names in the block that nothing in the slot is called.</summary>
    private List<string> Unmatched(IReadOnlyCollection<JoinDevice> devices)
    {
        var res = new List<string>();
        var plain = _never.Where(n => n is { Exact: true, IsJoin: false }).ToList();
        if (plain.Count == 0 && _limits.Count == 0) return res;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var analog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(SigKind kind, IEnumerable<string> of) { foreach (var n in of) { names.Add(n); if (kind == SigKind.Analog) analog.Add(n); } }
        foreach (var (s, k) in _signals)
            if (!TryJoinName(s, out _, out _)) Add(k, SignalNames(s));
        var joins = new HashSet<(uint Ip, JoinKey Key)>(_signalOf.Keys.Concat(_panelNames.Keys));
        foreach (var d in devices) foreach (var k in d.InputSnapshot().Keys.Concat(d.FeedbackSnapshot().Keys)) joins.Add((d.IpId, k));
        foreach (var (ip, list) in _contracts) foreach (var c in list) foreach (var s in c.Signals) if (s.Event) joins.Add((ip, s.Key));
        foreach (var j in joins) Add(j.Key.Kind, JoinNames(j.Ip, j.Key));
        foreach (var l in _listNames.Values) Add(SigKind.Digital, l);

        foreach (var n in plain)
            if (!names.Any(n.Matches)) res.Add($"\"{n.Text}\" in the suite's neverPress is nothing in slot {_slot.Number}, so it would protect nothing. Use a name from list_controls or the panel, a join like IPID03.d10, or a pattern with *.");
        foreach (var (p, l) in _limits)
        {
            if (p.IsJoin ? TryJoinName(l.Control, out _, out var k) && k.Kind == SigKind.Analog : analog.Any(p.Matches)) continue;
            res.Add(p.IsJoin || names.Any(p.Matches) ? $"The suite's limit \"{l.Control}\" isn't an analog control in slot {_slot.Number}, so it would limit nothing."
                : $"The suite's limit \"{l.Control}\" is nothing in slot {_slot.Number}, so it would limit nothing. Use a name from list_controls or the panel, or a join like IPID03.a1.");
        }
        return res;
    }

    // ------------------------------------------------------------------ join names

    public static string JoinName(uint ip, JoinKey key) => $"IPID{ip:X2}.{key}";

    /// <summary>Reads IPID03.d10, IPID03.out.d10 or IPID03.in.d10 in any spelling the debugger takes (case, leading zeros, smart objects, components).</summary>
    public static bool TryJoinName(string name, out uint ip, out JoinKey key)
    {
        ip = 0; key = default;
        var parts = name.Trim().Split('.');
        if (parts.Length < 2 || parts.Length > 12 || !parts[0].StartsWith("IPID", StringComparison.OrdinalIgnoreCase)
            || !uint.TryParse(parts[0][4..], NumberStyles.HexNumber, null, out ip)) return false;
        var from = parts.Length > 2 && (parts[1].Equals("in", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("out", StringComparison.OrdinalIgnoreCase)) ? 2 : 1;
        uint so = 0;
        var components = new List<string>();
        for (var i = from; i < parts.Length - 1; i++)
        {
            var s = parts[i];
            if (i == parts.Length - 2 && s.StartsWith("so", StringComparison.OrdinalIgnoreCase)) { if (!uint.TryParse(s[2..], out so)) return false; }
            else if (s.Length > 1 && s[0] is 'c' or 'C' or 'x' or 'X' && uint.TryParse(s[1..], NumberStyles.HexNumber, null, out var id))
                components.Add(s[0] is 'c' or 'C' ? $"c{id:X2}" : $"x{id:X}");
            else return false;
        }
        var j = parts[^1];
        if (j.Length < 2 || "dasDAS".IndexOf(j[0]) < 0 || !uint.TryParse(j[1..], out var join) || join == 0) return false;
        key = new JoinKey(JoinKey.ParseKind(j[..1]), join, so) { Component = components.Count == 0 ? null : string.Join(".", components) };
        return true;
    }
}
