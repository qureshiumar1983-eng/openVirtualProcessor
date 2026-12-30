using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenVP.Core.Rooms;

/// <summary>Splits signal names and labels into words, and knows the words programmers use for AV gear.</summary>
internal static class RoomWords
{
    private static readonly Regex Word = new(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+", RegexOptions.CultureInvariant);

    /// <summary>"Display1_PowerOn_FB" is display, 1, power, on, fb. Whole words only, so "Commute" has no "mute" in it.</summary>
    public static List<string> Split(string name) => Word.Matches(name).Select(m => m.Value.ToLowerInvariant()).ToList();

    public static readonly Dictionary<string, string> Kind = new()
    {
        ["display"] = RoomKinds.Display, ["disp"] = RoomKinds.Display, ["tv"] = RoomKinds.Display, ["lcd"] = RoomKinds.Display, ["monitor"] = RoomKinds.Display, ["videowall"] = RoomKinds.Display,
        ["projector"] = RoomKinds.Projector, ["proj"] = RoomKinds.Projector, ["pj"] = RoomKinds.Projector, ["prj"] = RoomKinds.Projector,
        ["screen"] = RoomKinds.Screen, ["scrn"] = RoomKinds.Screen,
        ["switcher"] = RoomKinds.Switcher, ["matrix"] = RoomKinds.Switcher,
        ["dsp"] = RoomKinds.Dsp, ["biamp"] = RoomKinds.Dsp, ["tesira"] = RoomKinds.Dsp, ["qsys"] = RoomKinds.Dsp, ["qsc"] = RoomKinds.Dsp,
        ["mic"] = RoomKinds.Microphone, ["mics"] = RoomKinds.Microphone, ["microphone"] = RoomKinds.Microphone,
        ["camera"] = RoomKinds.Camera, ["cam"] = RoomKinds.Camera,
        ["codec"] = RoomKinds.Codec, ["vtc"] = RoomKinds.Codec
    };

    public static readonly HashSet<string> Feedback = ["fb", "feedback", "status", "stat", "ind", "is"];
    public static readonly HashSet<string> Command = ["press", "btn", "button", "pb", "cmd", "command", "push", "set", "req", "trig", "select", "sel"];
    public static readonly HashSet<string> Room = ["room", "system", "sys", "av"];
    /// <summary>Words that go with a room's sound without naming a device.</summary>
    public static readonly HashSet<string> Sound = ["program", "pgm", "master", "main", "audio", "speaker", "speakers", "level", "lvl"];
    /// <summary>Words that say where a device is, so they belong to its name.</summary>
    public static readonly HashSet<string> Place = ["left", "right", "front", "rear", "back", "main", "side", "centre", "center", "wall", "ceiling", "table", "lobby", "lectern", "confidence", "upper", "lower", "wireless", "handheld", "lapel", "podium"];
    /// <summary>What sources are called, as people write it.</summary>
    public static readonly Dictionary<string, string> Source = new()
    {
        ["hdmi"] = "HDMI", ["laptop"] = "Laptop", ["pc"] = "PC", ["vga"] = "VGA", ["dvi"] = "DVI", ["dp"] = "DisplayPort", ["displayport"] = "DisplayPort", ["usb"] = "USB", ["usbc"] = "USB-C",
        ["airplay"] = "AirPlay", ["airmedia"] = "AirMedia", ["appletv"] = "Apple TV", ["clickshare"] = "ClickShare", ["bluray"] = "Blu-ray", ["dvd"] = "DVD", ["cable"] = "Cable",
        ["signage"] = "Signage", ["doccam"] = "Document camera", ["wireless"] = "Wireless", ["sdi"] = "SDI", ["tuner"] = "Tuner", ["byod"] = "BYOD"
    };
}

/// <summary>
/// Suggests a room model from what a program shows: signal names, the labels on its panels, its devices and simulators, and the comments on
/// its symbols. Every item says how sure it is and why, and none is confirmed. A name is only used when every word in it is understood, so
/// "PowerPoint_Start" or "Display_Page_3" is left alone rather than guessed at.
/// </summary>
public static class RoomModelProposer
{
    private const int MaxLabels = 5000;

    /// <summary>One reading of a name: this signal is this value of this role.</summary>
    private sealed record Reading(string? Kind, string DeviceName, string Meaning, bool? Command, string? Value, string? Problem = null, bool Room = false);

    private sealed record Candidate(string? Kind, string DeviceName, string Meaning, bool Command, string? Value, string Control, SigKind Sig, double Confidence, List<string> Evidence);

    public static RoomModel Propose(ProgramSlot slot)
    {
        var rt = slot.Runtime;
        if (rt == null) return new RoomModel();
        var signals = rt.GetSignals().Where(s => s.Name is not ("0" or "1")).ToList();
        var wiring = new Wiring(slot, rt);
        var found = new List<Candidate>();
        foreach (var s in signals) FromSignal(s, wiring, found);
        FromPanels(slot, found);
        var labels = SourceLabels(signals);

        var roles = Roles(found.Where(c => c.Kind == null), labels);
        var devices = new List<RoomDevice>();
        foreach (var g in found.Where(c => c.Kind != null).GroupBy(c => (c.Kind, Name: c.DeviceName.ToLowerInvariant())))
        {
            var r = Roles(g, new());
            if (r.Count == 0) continue;
            var best = r.Max(x => x.Origin.Confidence ?? 0);
            devices.Add(new RoomDevice("", g.First().DeviceName, g.Key.Kind!, null, null, null, r)
            {
                Origin = new RoomOrigin(Confidence: best, Evidence: [$"{r.Count} {(r.Count == 1 ? "role is" : "roles are")} named after it."])
            });
        }
        Connect(slot, devices);
        IpDevices(slot, devices);
        var name = slot.Name ?? "";
        var words = RoomWords.Split($"{slot.Name} {rt.ProgramName}");
        var type = new[] { "boardroom", "huddle", "classroom", "auditorium", "training", "conference", "meeting", "lobby" }.FirstOrDefault(words.Contains) ?? "";
        return new RoomModel(name.Length > RoomModel.MaxNameLength ? "" : name, type, roles, devices.Take(RoomModel.MaxDevices).ToList()).Validated();
    }

    // ---------------------------------------------------------------- the program's wiring

    private sealed class Wiring
    {
        public readonly bool Known;
        private readonly Dictionary<string, List<GraphSymbol>> _drivers = new(StringComparer.Ordinal), _readers = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pressed = new(StringComparer.Ordinal), _shown = new(StringComparer.Ordinal);
        private readonly IReadOnlyDictionary<string, string>? _comments;

        public Wiring(ProgramSlot slot, IProgramRuntime rt)
        {
            if (rt is not IProgramGraphSource g) return;
            try
            {
                foreach (var s in g.GetGraph().Symbols)
                {
                    foreach (var o in s.Outputs.Distinct()) Add(_drivers, o, s);
                    foreach (var i in s.Inputs.Distinct()) Add(_readers, i, s);
                }
                _comments = (rt as ISymbolComments)?.GetSymbolComments();
                Known = true;
                // A compiled program's panels have no model name in its wiring, so ask for the joins of the panels in the IP table.
                if (rt is not IPanelJoinSource joins) return;
                foreach (var d in slot.Devices.Where(d => DeviceKinds.Classify(d.Type) == DeviceClass.Panel))
                    foreach (var j in joins.PanelJoins(d.IpId)?.Joins ?? [])
                        if (j.Signal != null) (j.FromDevice ? _pressed : _shown).Add(j.Signal);
            }
            catch (Exception) { _drivers.Clear(); _readers.Clear(); } // a runtime that can't describe its wiring: names only
        }

        private static void Add(Dictionary<string, List<GraphSymbol>> d, string pin, GraphSymbol s)
        {
            if (pin.Length == 0) return;
            if (!d.TryGetValue(pin, out var l)) d[pin] = l = new();
            l.Add(s);
        }

        public IReadOnlyList<GraphSymbol> Drivers(string signal) => _drivers.GetValueOrDefault(signal) ?? [];
        public IReadOnlyList<GraphSymbol> Readers(string signal) => _readers.GetValueOrDefault(signal) ?? [];
        /// <summary>A panel sets the signal.</summary>
        public bool Pressed(string signal) => _pressed.Contains(signal) || Drivers(signal).Any(IsPanel);
        /// <summary>A panel shows the signal.</summary>
        public bool Shown(string signal) => _shown.Contains(signal) || Readers(signal).Any(IsPanel);
        public string? Comment(GraphSymbol s) => _comments?.GetValueOrDefault(s.Id);
        public static bool IsPanel(GraphSymbol s) => s.Device && DeviceKinds.Classify(s.Name) == DeviceClass.Panel;
    }

    // ---------------------------------------------------------------- names

    private static void FromSignal(SignalInfo s, Wiring wiring, List<Candidate> found)
    {
        if (s.Name.Length > RoomModel.MaxControlLength || Read(RoomWords.Split(s.Name), s.Kind) is not { } r) return;
        var evidence = new List<string> { $"The signal is called {s.Name}." };
        var confidence = 0.55;

        var drivers = wiring.Drivers(s.Name);
        var readers = wiring.Readers(s.Name);
        var pressed = wiring.Pressed(s.Name);
        var shown = wiring.Shown(s.Name);
        var command = r.Command;
        if (command != null) confidence += 0.1;
        var loop = false;
        if (wiring.Known)
        {
            var says = pressed == shown ? (bool?)null : pressed;
            if (pressed && shown) { loop = s.Kind == SigKind.Analog; evidence.Add("A panel both sets it and shows it."); }
            else if (says != null) evidence.Add(pressed ? "A panel sets it." : "A panel shows it.");
            if (says != null && command != null) confidence += says == command ? 0.15 : -0.25;
            command ??= says ?? (loop ? false : null);
        }
        if (r.Meaning is RoomMeaning.Online or RoomMeaning.Error) command = false;

        // A comment or module name beside the signal: it can back the name up, or say which device a bare name belongs to.
        foreach (var sym in drivers.Concat(readers).Where(x => !Wiring.IsPanel(x)).Take(20))
        {
            var text = $"{wiring.Comment(sym)} {(RoomWords.Split(sym.Name).Any(RoomWords.Kind.ContainsKey) ? sym.Name : "")}".Trim();
            if (text.Length == 0) continue;
            var kinds = RoomWords.Split(text).Select(RoomWords.Kind.GetValueOrDefault).OfType<string>().Distinct().ToList();
            if (kinds.Count != 1) continue;
            if (kinds[0] == r.Kind) confidence += 0.1;
            else if (r.Kind == null && !r.Room && Fits(kinds[0], r.Meaning))
            {
                r = r with { Kind = kinds[0], DeviceName = Title(RoomKinds.Text(kinds[0])) };
                confidence -= 0.1;
            }
            else continue;
            evidence.Add($"The symbol beside it says \"{(text.Length > 80 ? text[..80] + "…" : text)}\".");
            break;
        }
        if (r.Problem != null) { confidence -= 0.15; evidence.Add(r.Problem); }

        if (r.Value == "toggle" && command != false && readers.FirstOrDefault(x => x.Name.Equals("Toggle", StringComparison.OrdinalIgnoreCase)) != null)
        {
            confidence += 0.1;
            evidence.Add("It works a Toggle symbol.");
        }
        if (command == null)
        {
            command = s.Kind == SigKind.Digital && r.Value != null;
            confidence -= 0.2;
            evidence.Add($"Nothing says whether it is a command or feedback; {(command.Value ? "command" : "feedback")} is a guess.");
        }
        void Add(bool cmd)
        {
            var c = confidence;
            var e = new List<string>(evidence);
            if (wiring.Known && (cmd ? readers.Count == 0 : drivers.Count == 0)) { c -= 0.2; e.Add(cmd ? "Nothing in the program reads it." : "Nothing in the program sets it."); }
            found.Add(new Candidate(r.Kind, r.DeviceName, r.Meaning, cmd, r.Value, s.Name, s.Kind, c, e));
        }
        Add(command.Value);
        if (loop && r.Meaning == RoomMeaning.Volume && r.Command == null) Add(!command.Value);
    }

    private static bool Fits(string kind, string meaning) => kind switch
    {
        RoomKinds.Screen => meaning == RoomMeaning.Position,
        RoomKinds.Microphone => meaning is RoomMeaning.Mute or RoomMeaning.Volume or RoomMeaning.Power or RoomMeaning.Online,
        RoomKinds.Switcher => meaning is not (RoomMeaning.Mute or RoomMeaning.Position),
        _ => meaning is not (RoomMeaning.Position or RoomMeaning.Source)
    };

    /// <summary>What a name means, or null when a word in it isn't understood or it says nothing about the room.</summary>
    private static Reading? Read(List<string> words, SigKind sig)
    {
        if (words.Count is 0 or > 9) return null;
        bool? command = null;
        var rest = new List<string>();
        string? kind = null, number = null, meaning = null, value = null, problem = null;
        var place = new List<string>();
        var choice = new List<string>();     // the words that name an input or source
        bool room = false, sound = false;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var next = i + 1 < words.Count ? words[i + 1] : null;
            var choosing = meaning is RoomMeaning.Input or RoomMeaning.Source;
            if (RoomWords.Feedback.Contains(w)) { if (command == true) return null; command = false; }
            else if (RoomWords.Command.Contains(w) && !(w is "select" or "sel" && command == false)) { if (command == false) return null; command = true; }
            else if (choosing && w == "apple" && next == "tv") { choice.Add("Apple TV"); i++; }
            else if (choosing && w == "usb" && next == "c") { choice.Add("USB-C"); i++; }
            else if (choosing && w is "doc" or "document" && next is "cam" or "camera") { choice.Add("Document camera"); i++; }
            else if (choosing && RoomWords.Source.TryGetValue(w, out var src)) choice.Add(src);
            else if (choosing && char.IsDigit(w[0])) choice.Add(w.TrimStart('0') is { Length: > 0 } t ? t : w);
            else if (char.IsDigit(w[0])) { if (number != null) return null; number = w.TrimStart('0') is { Length: > 0 } t ? t : w; if (kind == null) problem = "It isn't clear what its number counts."; }
            else if (w is "power" or "pwr") { if (meaning != null) return null; meaning = RoomMeaning.Power; }
            else if (w is "volume" or "vol") { if (meaning != null) return null; meaning = RoomMeaning.Volume; }
            else if (w is "mute" or "muted") { if (meaning is not (null or RoomMeaning.Volume)) return null; meaning = RoomMeaning.Mute; }
            else if (w == "unmute") { if (meaning != null) return null; meaning = RoomMeaning.Mute; value = "off"; }
            else if (w is "source" or "src") { if (meaning != null) return null; meaning = RoomMeaning.Source; }
            else if (w is "input" or "inp") { if (meaning != null) return null; meaning = RoomMeaning.Input; }
            else if (w is "online" or "offline") { if (meaning != null) return null; meaning = RoomMeaning.Online; value = w; }
            else if (w is "error" or "fault") { if (meaning != null) return null; meaning = RoomMeaning.Error; }
            else if (w is "on" or "off" or "toggle" or "tog") { if (value != null) return null; value = w == "tog" ? "toggle" : w; }
            else if (w is "up" or "raise") { if (value != null) return null; value = "up"; }
            else if (w is "down" or "lower" && !(w == "lower" && next != null && RoomWords.Kind.ContainsKey(next))) { if (value != null) return null; value = "down"; }
            else if (w == "stop") { if (value != null) return null; value = "stop"; }
            else if (w is "text" or "txt" or "message" or "msg" && sig == SigKind.Serial && meaning == RoomMeaning.Error) { }
            else if (kind == null && RoomWords.Kind.TryGetValue(w, out var k)) { kind = k; if (number != null) return null; }
            else if (kind == null && RoomWords.Room.Contains(w)) room = true;
            else if (kind == null && RoomWords.Place.Contains(w)) place.Add(w);
            else if (RoomWords.Sound.Contains(w)) sound = true;
            else return null;
        }
        if (words.Contains("monitor") && (sound || meaning is RoomMeaning.Volume or RoomMeaning.Mute)) return null; // an audio monitor, not a screen
        // "Screen_Up" and "Mic_On": the device and the value say it between them.
        if (meaning == null && kind == RoomKinds.Screen && value is "up" or "down" or "stop") meaning = RoomMeaning.Position;
        else if (meaning == null && kind != null && value is "on" or "off" or "toggle") meaning = kind == RoomKinds.Microphone ? null : RoomMeaning.Power;
        else if (meaning == null && kind == null && room && value is "on" or "off" or "toggle") meaning = RoomMeaning.Power;
        if (meaning == null || (kind != null && !Fits(kind, meaning == RoomMeaning.Source ? RoomMeaning.Input : meaning))) return null;
        if (sound && meaning is not (RoomMeaning.Volume or RoomMeaning.Mute)) return null;
        // "Main" says which volume when there is no device, else it is part of the device's name.
        if (kind == null && (place.Any(p => p != "main") || (place.Count > 0 && meaning is not (RoomMeaning.Volume or RoomMeaning.Mute)))) return null;
        if (kind == null && number != null) return null;

        switch (meaning)
        {
            case RoomMeaning.Power or RoomMeaning.Mute:
                if (sig != SigKind.Digital || value is "up" or "down" or "stop") return null;
                if (command != false && value == null) { value = "toggle"; problem ??= "Its name doesn't say on, off or toggle."; }
                if (command == false && value == "toggle") return null;
                break;
            case RoomMeaning.Volume:
                if (sig == SigKind.Digital ? value is not ("up" or "down") || command == false : sig != SigKind.Analog || value != null) return null;
                break;
            case RoomMeaning.Online:
                if (sig != SigKind.Digital || kind == null || command == true) return null;
                break;
            case RoomMeaning.Error:
                if (sig == SigKind.Analog || value != null || command == true) return null;
                break;
            case RoomMeaning.Position:
                if (sig != SigKind.Digital || (command == false && value == "stop")) return null;
                break;
            default:
                if (sig != SigKind.Digital || value != null || choice.Count == 0) return null;
                if (meaning == RoomMeaning.Source && kind != null) meaning = RoomMeaning.Input;
                if (meaning == RoomMeaning.Input && kind == null) meaning = RoomMeaning.Source;
                value = string.Join(" ", choice);
                if (choice.All(c => char.IsDigit(c[0]))) value = $"{(meaning == RoomMeaning.Input ? "Input" : "Source")} {value}";
                break;
        }
        var name = kind == null ? "" : Title($"{string.Join(" ", place)} {RoomKinds.Text(kind)} {number}".Trim());
        if (name.Length > RoomModel.MaxNameLength || value?.Length > RoomModel.MaxNameLength) return null;
        return new Reading(kind, name, meaning, command, value, problem, room);
    }

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // ---------------------------------------------------------------- panel labels

    private static void FromPanels(ProgramSlot slot, List<Candidate> found)
    {
        IReadOnlyList<PanelUiProject> projects;
        try { projects = PanelUi.ForSlot(slot.Processor, slot.Number); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var p in projects)
        {
            if (p.Project == null || slot.FindPanelDevice(p.IpId) is not { } dev) continue;
            ProgramJoinUse? use = null;
            if (slot.Runtime is IPanelJoinSource src) try { use = src.PanelJoins(dev.IpId); } catch (Exception) { /* names only */ }
            var graph = slot.Runtime is IProgramGraphSource;
            // The signal on a join: by name for a SIMPL Windows program, the join itself for SIMPL#.
            string? Signal(JoinKey key, bool press)
            {
                if (key.Join == 0) return null;
                if (graph) return use?.Joins.FirstOrDefault(j => j.FromDevice == press && j.Live && j.Signal is not (null or "0" or "1") && j.Matches(key))?.Signal;
                if (use != null && use.Confidence != "low" && press && !use.Joins.Any(j => j.FromDevice && j.Live && j.Matches(key))) return null;
                return $"IPID{dev.IpId:X2}.{(press ? "out" : "in")}.{key}";
            }
            void Add(Reading r, bool command, JoinKey key, string evidence, double confidence)
            {
                if (Signal(key, command) is not { } signal) return;
                // The words are what the panel shows, so they win over whether the name reads like a command.
                var value = r.Value;
                if (!command && value == "toggle") value = null;
                found.Add(new Candidate(r.Kind, r.DeviceName, r.Meaning, command, value, signal, key.Kind, confidence, [evidence, .. r.Problem == null ? Array.Empty<string>() : [r.Problem]]));
            }

            var controls = PanelUi.Controls(p.Project).Take(MaxLabels).ToList();
            var choices = new List<(PanelUiControl Control, string Name)>();
            foreach (var c in controls)
            {
                var label = c.Label;
                if (label.Length is 0 or > 60) continue;
                var where = $"on page {c.PageName} of the panel at IP ID {p.IpId:X2}";
                var words = RoomWords.Split(label);
                if (words.Count == 0) continue;
                var j = c.Joins;
                if (c.Type == "list")
                {
                    if (words.Count is 0 or > 2 || !words.Any(w => w is "source" or "sources" or "input" or "inputs") || c.Object.Items is not { Count: > 1 and <= RoomModel.MaxValues } items) continue;
                    for (var i = 1; i <= items.Count; i++)
                    {
                        if (string.IsNullOrWhiteSpace(items[i - 1]) || items[i - 1].Length > RoomModel.MaxNameLength || items[i - 1].Any(char.IsControl)) continue;
                        var (press, fb) = PanelUi.ListItemJoins(c.Object, i);
                        var r = new Reading(null, "", RoomMeaning.Source, null, items[i - 1].Trim());
                        Add(r, true, PanelUi.Key(c, SigKind.Digital, press), $"The list \"{label}\" {where} has the item \"{items[i - 1]}\".", 0.6);
                        Add(r, false, PanelUi.Key(c, SigKind.Digital, fb), $"The list \"{label}\" {where} has the item \"{items[i - 1]}\".", 0.6);
                    }
                    continue;
                }
                if (j.AnalogOut != 0 || j.AnalogIn != 0)
                {
                    if (Read(words, SigKind.Analog) is { } level)
                    {
                        Add(level, true, PanelUi.Key(c, SigKind.Analog, j.AnalogOut), $"The slider \"{label}\" {where}.", 0.65);
                        Add(level, false, PanelUi.Key(c, SigKind.Analog, j.AnalogIn), $"The slider \"{label}\" {where}.", 0.65);
                    }
                    continue;
                }
                if (j.Press == 0) continue;
                if (Read(words, SigKind.Digital) is { } b && b.Meaning is not (RoomMeaning.Online or RoomMeaning.Error))
                {
                    Add(b, true, PanelUi.Key(c, SigKind.Digital, j.Press), $"The button \"{label}\" {where}.", 0.5);
                    if (b.Value != "stop" && b.Meaning != RoomMeaning.Volume) Add(b, false, PanelUi.Key(c, SigKind.Digital, j.Feedback), $"The button \"{label}\" {where} lights with it.", 0.45);
                }
                else if (Read(["source", .. words], SigKind.Digital) is { Kind: null, Meaning: RoomMeaning.Source, Value: { } v } && !char.IsDigit(words[0][0])) choices.Add((c, v));
            }
            // "HDMI 1" and "Laptop" on buttons: sources, if one page has at least two of them that also light up.
            foreach (var g in choices.Where(x => x.Control.Joins.Feedback != 0).GroupBy(x => x.Control.PageIndex).Where(g => g.Select(x => x.Name).Distinct().Count() > 1))
                foreach (var (c, v) in g)
                {
                    var r = new Reading(null, "", RoomMeaning.Source, null, v);
                    var evidence = $"The button \"{c.Label}\" on page {c.PageName} of the panel at IP ID {p.IpId:X2}, next to other sources.";
                    Add(r, true, PanelUi.Key(c, SigKind.Digital, c.Joins.Press), evidence, 0.45);
                    Add(r, false, PanelUi.Key(c, SigKind.Digital, c.Joins.Feedback), evidence, 0.45);
                }
        }
    }

    /// <summary>"Source 2" is "HDMI 2" when the program sends that text as label2 (or Source_2_Name): the names by source number.</summary>
    private static Dictionary<string, (string Name, string Signal)> SourceLabels(IReadOnlyList<SignalInfo> signals)
    {
        var res = new Dictionary<string, (string, string)>();
        var twice = new HashSet<string>();
        foreach (var s in signals.Where(s => s.Kind == SigKind.Serial))
        {
            var w = RoomWords.Split(s.Name).Where(x => !RoomWords.Feedback.Contains(x)).ToList();
            var n = w.Where(x => char.IsDigit(x[0])).ToList();
            if (n.Count != 1 || !w.Any(x => x is "label" or "name" or "text" or "txt") || w.Any(x => !char.IsDigit(x[0]) && x is not ("label" or "name" or "text" or "txt" or "source" or "src"))) continue;
            if (s.Value is not string t || t.Trim().Length is 0 or > RoomModel.MaxNameLength || t.Any(char.IsControl)) continue;
            var key = n[0].TrimStart('0');
            if (!res.TryAdd(key, (t.Trim(), s.Name))) twice.Add(key);
        }
        foreach (var k in twice) res.Remove(k); // two signals claim the same number: neither is trusted
        return res.Values.Select(v => v.Item1).Distinct(StringComparer.OrdinalIgnoreCase).Count() == res.Count ? res : new();
    }

    // ---------------------------------------------------------------- putting it together

    private static List<RoomRole> Roles(IEnumerable<Candidate> candidates, Dictionary<string, (string Name, string Signal)> labels)
    {
        var res = new List<RoomRole>();
        foreach (var g in candidates.GroupBy(c => (c.Meaning, c.Command)).OrderBy(g => g.Key.Meaning, StringComparer.Ordinal).ThenBy(g => g.Key.Command))
        {
            // One signal per value: the surest one; the others are mentioned.
            var picks = new List<Candidate>();
            foreach (var v in g.GroupBy(c => c.Value ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var order = v.GroupBy(c => c.Control, StringComparer.OrdinalIgnoreCase)
                    .Select(x => { var b = x.MaxBy(c => c.Confidence)!; return x.Count() == 1 ? b : b with { Confidence = b.Confidence + 0.1, Evidence = x.SelectMany(c => c.Evidence).Distinct().ToList() }; })
                    .OrderByDescending(c => c.Confidence).ThenBy(c => c.Control, StringComparer.OrdinalIgnoreCase).ToList();
                var pick = order[0];
                if (order.Count > 1)
                    pick = pick with { Confidence = pick.Confidence - 0.15, Evidence = [.. pick.Evidence, $"It could also be {string.Join(" or ", order.Skip(1).Take(3).Select(c => c.Control))}."] };
                picks.Add(pick);
            }
            // One signal can't mean two values (a button labelled "Projector On" on a signal called proj_toggle): the surer reading stays.
            picks = picks.GroupBy(c => c.Control, StringComparer.OrdinalIgnoreCase).Select(x => x.MaxBy(c => c.Confidence)!).ToList();
            if (Build(g.Key.Meaning, g.Key.Command, picks, labels) is { } role) res.Add(role);
        }
        return res;
    }

    private static RoomRole? Build(string meaning, bool command, List<Candidate> picks, Dictionary<string, (string Name, string Signal)> labels)
    {
        var dir = command ? RoomDirection.Command : RoomDirection.Feedback;
        RoomRole Make(string? control, List<RoomValue>? values, IReadOnlyList<Candidate> used, params string[] more) => new(meaning, dir, control, values)
        {
            Origin = new RoomOrigin(Confidence: Math.Round(Math.Clamp(used.Min(c => c.Confidence), 0.1, 0.95), 2),
                Evidence: more.Concat(used.SelectMany(c => c.Evidence).Distinct()).Take(RoomModel.MaxEvidence).ToList())
        };

        if (meaning is RoomMeaning.Source or RoomMeaning.Input)
        {
            // One lone choice isn't a selector.
            picks = picks.OrderBy(c => c.Value!.Length).ThenBy(c => c.Value, StringComparer.Ordinal).Take(RoomModel.MaxValues).ToList();
            if (picks.Count < 2) return null;
            var numbers = picks.Select(c => c.Value!.StartsWith("Source ", StringComparison.Ordinal) ? c.Value[7..] : null).ToList();
            var named = labels.Count == picks.Count && numbers.All(n => n != null && labels.ContainsKey(n));
            var values = picks.Select((c, i) => new RoomValue(named ? labels[numbers[i]!].Name : c.Value!, c.Control)).ToList();
            return Make(null, values, picks, named ? [$"The names are the texts of {string.Join(", ", numbers.Take(6).Select(n => labels[n!].Signal))}."] : []);
        }
        if (meaning == RoomMeaning.Volume)
        {
            var level = picks.FirstOrDefault(c => c.Value == null);
            if (!command) return level == null ? null : Make(level.Control, null, [level]);
            var steps = picks.Where(c => c.Value != null).ToList();
            return Make(level?.Control, steps.Count == 0 ? null : steps.Select(c => new RoomValue(c.Value!, c.Control, null, null, RoomValue.Pulse)).ToList(), picks);
        }
        if (command) return Make(null, picks.OrderBy(c => c.Value, StringComparer.Ordinal).Select(c => new RoomValue(c.Value!, c.Control)).ToList(), picks);

        // Feedback with one signal: high is what its name says ("Display_Power_FB" and "Display_On_FB": on).
        var bare = picks.FirstOrDefault(c => c.Value == null);
        if (meaning == RoomMeaning.Error) return bare == null ? null : Make(bare.Control, null, [bare]);
        var states = picks.Where(c => c.Value != null).ToList();
        if (states.Count == 0 || (states.Count == 1 && states[0].Value is "on" or "online" && bare == null)) return Make((bare ?? states[0]).Control, null, [bare ?? states[0]]);
        if (bare != null && states.All(c => c.Value != "on")) states.Insert(0, bare with { Value = "on" });
        return Make(null, states.Select(c => new RoomValue(c.Value!, c.Control)).ToList(), states);
    }

    // ---------------------------------------------------------------- devices and ports

    /// <summary>COM ports and sockets to the devices found, when something says which: a simulator named after the device, or a projector-control port.</summary>
    private static void Connect(ProgramSlot slot, List<RoomDevice> devices)
    {
        void Link(string kind, string? number, RoomConnection c, string evidence)
        {
            var fits = devices.Select((d, i) => (d, i)).Where(x => x.d.Kind == kind && x.d.Connection == null).ToList();
            if (fits.Count > 1 && number != null) fits = fits.Where(x => RoomWords.Split(x.d.Name).Contains(number)).ToList();
            if (fits.Count != 1) return;
            var (d, i) = fits[0];
            devices[i] = d with { Connection = c, Origin = d.Origin with { Evidence = [.. d.Origin.Evidence ?? [], evidence] } };
        }
        foreach (var sim in slot.Io.Simulators.All.Select(h => h.Def).Where(d => d.Kind == "com" && d.Com.Trim().Length > 0))
        {
            var w = RoomWords.Split(sim.Name.Length > 0 ? sim.Name : sim.Profile);
            var kinds = w.Select(RoomWords.Kind.GetValueOrDefault).OfType<string>().Distinct().ToList();
            if (kinds.Count == 1) Link(kinds[0], w.FirstOrDefault(x => char.IsDigit(x[0])), new RoomConnection(ComPort: slot.Io.Ports.Find(sim.Com.Trim())?.Key ?? sim.Com.Trim()), $"The simulator \"{sim.Name}\" answers on COM port {sim.Com.Trim()}.");
        }
        var pjlink = slot.Io.Sockets.All.Where(s => s.Role == "client" && s.Remote.EndsWith(":4352", StringComparison.Ordinal)).Select(s => s.Remote).Distinct().ToList();
        if (pjlink.Count == 1) Link(RoomKinds.Projector, null, new RoomConnection(Socket: pjlink[0]), $"The program connects to {pjlink[0]}, the port projectors listen on for PJLink.");
    }

    /// <summary>The touch panels and other devices in the program's IP table. Links to other programs aren't devices of the room.</summary>
    private static void IpDevices(ProgramSlot slot, List<RoomDevice> devices)
    {
        foreach (var d in slot.Devices.OrderBy(d => d.IpId))
        {
            var cls = DeviceKinds.Classify(d.Type);
            if (cls == DeviceClass.Eisc) continue;
            var kinds = RoomWords.Split(d.Type).Select(RoomWords.Kind.GetValueOrDefault).OfType<string>().Distinct().ToList();
            var kind = cls == DeviceClass.Panel ? RoomKinds.TouchPanel : kinds.Count == 1 ? kinds[0] : RoomKinds.Other;
            var ip = d.IpId.ToString("X2", CultureInfo.InvariantCulture);
            var type = new string(d.Type.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (type.Length > 40) type = type[..40].Trim();
            var evidence = $"The program has {(type.Length > 0 ? type : "a device")} at IP ID {ip}.";
            // The only device of its kind that the signals named is most likely this one.
            if (kind is not (RoomKinds.TouchPanel or RoomKinds.Other) && slot.Devices.Count(x => RoomWords.Split(x.Type).Any(w => RoomWords.Kind.GetValueOrDefault(w) == kind)) == 1
                && devices.Select((x, i) => (x, i)).Where(x => x.x.Kind == kind).ToList() is [var only] && only.x.Connection == null)
            {
                devices[only.i] = only.x with { Connection = new RoomConnection(IpId: ip), Model = type, Origin = only.x.Origin with { Evidence = [.. only.x.Origin.Evidence ?? [], evidence] } };
                continue;
            }
            var name = $"{(kind == RoomKinds.Other && type.Length > 0 ? type : Title(RoomKinds.Text(kind)))} {ip}";
            devices.Add(new RoomDevice("", name, kind, null, type, new RoomConnection(IpId: ip))
            {
                Origin = new RoomOrigin(Confidence: cls == DeviceClass.Panel ? 0.9 : 0.6, Evidence: [evidence])
            });
        }
    }
}
