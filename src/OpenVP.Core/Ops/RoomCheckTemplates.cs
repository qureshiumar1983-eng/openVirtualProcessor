using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenVP.Core.Rooms;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>A kind of room to make a check for.</summary>
/// <param name="IdleMinutes">How long no panel may have been touched before the check starts.</param>
/// <param name="MaxVolume">The loudest it sets, in percent, unless the caller says otherwise.</param>
public sealed record RoomCheckTemplate(string Id, string Name, string Description, int IdleMinutes, int MaxVolume);

/// <summary>A check made from a template and a room model. Nothing is saved or run.</summary>
/// <param name="Suite">The suite's JSON.</param>
/// <param name="Depth"><c>full</c>, or <c>quiet</c> when there was no sure way to turn the room off again, so it only looks.</param>
/// <param name="TimeoutSeconds">A time limit that lets every step take as long as it may, once.</param>
/// <param name="Tests">The names of its tests, in order.</param>
/// <param name="Gaps">What isn't tested, or not surely, and why: what the model lacks, only suggests, or gets wrong.</param>
/// <param name="Notes">What to know before it runs in a real room.</param>
public sealed record RoomCheckDraft(string Template, string Name, string Depth, string Suite, int TimeoutSeconds, IReadOnlyList<string> Tests, IReadOnlyList<string> Gaps, IReadOnlyList<string> Notes);

/// <summary>
/// Room checks by type of room (docs/room-check-templates.md). A check is made only from what a person confirmed in the slot's room model: every press has feedback
/// that proves it, and nothing is turned on that can't be turned off again. What the model lacks is a gap in the answer, never a guess.
/// </summary>
public static class RoomCheckTemplates
{
    public const string Huddle = "huddle", Boardroom = "boardroom", Divisible = "divisible", Classroom = "classroom";
    private const int MaxTests = 90, MaxStepMs = 60_000;

    public static readonly IReadOnlyList<RoomCheckTemplate> All =
    [
        new(Huddle, "Huddle room", "On and off, a display, every source and the volume.", 15, 30),
        new(Boardroom, "Boardroom", "On and off, displays, every source, the volume, mute and the touch panel.", 30, 30),
        new(Divisible, "Divisible room", "As a boardroom, with a display in each part. It waits longer, since the other part may be in use.", 60, 20),
        new(Classroom, "Classroom", "On and off, a projector or display and its screen, every source, the volume, mute, microphones and the touch panel.", 30, 40)
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static RoomCheckTemplate? Find(string? id) => All.FirstOrDefault(t => t.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The template that goes with what a person called the type of room, or null.</summary>
    public static RoomCheckTemplate? Suggested(string? roomType)
    {
        var words = Regex.Split((roomType ?? "").ToLowerInvariant(), "[^a-z]+");
        bool Any(params string[] starts) => words.Any(w => starts.Any(s => w.StartsWith(s, StringComparison.Ordinal)));
        return Find(Any("divis", "combin", "divid") ? Divisible : Any("class", "lecture", "training") ? Classroom : Any("huddle") ? Huddle : Any("board", "meeting", "conference") ? Boardroom : null);
    }

    /// <summary>Makes a check. Throws <see cref="ArgumentException"/>, in plain words, when there is nothing to make it from.</summary>
    public static RoomCheckDraft For(ProgramSlot slot, RoomModel? model, RoomCheckTemplate template, int? maxVolume = null)
    {
        var cap = maxVolume ?? template.MaxVolume;
        if (cap is < 1 or > 100) throw new ArgumentException("The volume cap is 1 to 100 percent.");
        if (slot.State != SlotState.Running) throw new ArgumentException("Start the program first: the check is compared with what is running.");
        if (model == null || model.Empty) throw new ArgumentException("This room has no room model yet. Make one under Tools, Room model, confirm what is right, and try again.");
        if (!model.AllRoles().Any(r => Confirmed(r.Device, r.Role)) && !model.DeviceList.Any(d => d.Origin.Confirmed))
            throw new ArgumentException("Nobody has confirmed anything in the room model yet, so there is nothing to make a check from. Confirm what is right under Tools, Room model.");
        return new Builder(slot, model, template, cap).Make();
    }

    private static bool Confirmed(RoomDevice? d, RoomRole r) => r.Origin.Confirmed && d?.Origin.Confirmed != false;

    /// <summary>How feedback shows a state: a signal with a value, or a condition when that isn't enough.</summary>
    private sealed record Shows(string? Signal, JsonNode? Value, string? When)
    {
        public JsonObject Step(int timeoutMs) => When != null ? new() { ["expectTrue"] = When, ["timeoutMs"] = timeoutMs } : new() { ["expect"] = Signal, ["value"] = Value!.DeepClone(), ["timeoutMs"] = timeoutMs };
        /// <summary>The state as a condition, or null for a signal whose name can't be written in one.</summary>
        public string? Text => When ?? (Signal!.Contains(']') ? null : Value!.GetValueKind() switch
        {
            JsonValueKind.True => $"[{Signal}]", JsonValueKind.False => $"!([{Signal}])", JsonValueKind.Number => $"[{Signal}] = {Value.ToJsonString()}", _ => $"[{Signal}] = {Quote(Value.GetValue<string>())}"
        });
        public Shows? Not() => When == null && Value!.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? this with { Value = Value!.GetValueKind() == JsonValueKind.False } : Text is { } t ? Condition($"!({t})") : null;
        public static Shows? Condition(string text) => SignalExpression.TryParse(text, out _, out _) ? new(null, null, text) : null;
        private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private sealed class Builder(ProgramSlot slot, RoomModel model, RoomCheckTemplate template, int cap)
    {
        /// <summary>The room (null) or a device, with a sure way on and off.</summary>
        private sealed record Power(JsonObject On, Shows IsOn, JsonObject Off, Shows IsOff, int TimeoutMs);

        private readonly RoomSignals _signals = RoomSignals.Read(slot);
        private readonly List<(string Name, JsonArray Steps, JsonArray? Teardown)> _tests = [];
        private readonly List<string> _gaps = [], _notes = [];
        private readonly JsonArray _teardown = [];
        private readonly SortedDictionary<string, int> _limits = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _never = new(StringComparer.OrdinalIgnoreCase), _used = new(StringComparer.OrdinalIgnoreCase), _levels = new(StringComparer.OrdinalIgnoreCase);
        private int _left;

        public RoomCheckDraft Make()
        {
            var devices = model.DeviceList.Where(d => d.Origin.Confirmed).ToList();
            foreach (var g in model.AllRoles().Where(r => !Confirmed(r.Device, r.Role)).GroupBy(r => r.Device?.Id))
                Gap($"The room model only suggests the {List(g.Select(r => r.Role.Meaning).Distinct())} of {Who(g.First().Device)}. Confirm it in the room model if it is right, then make the check again.");
            foreach (var d in model.DeviceList.Where(d => !d.Origin.Confirmed && d.RoleList.Count == 0)) Gap($"The room model only suggests that there is {Name(d)}. Confirm it if it is right.");
            Lacks();

            var room = PowerOf(null);
            var power = devices.Select(d => (Device: d, Power: PowerOf(d))).Where(x => x.Power != null).ToDictionary(x => x.Device.Id, x => x.Power!);
            var acts = room != null || power.Count > 0;
            Protect();

            Test("The program is running", new JsonObject { ["expectHealthy"] = HealthStep.Program });
            Connected(devices);
            if (acts)
            {
                if (room != null) Test("The room turns on", room.On, room.IsOn.Step(room.TimeoutMs));
                foreach (var d in devices.Where(d => power.ContainsKey(d.Id))) Test($"{The(d)} turns on", power[d.Id].On, power[d.Id].IsOn.Step(power[d.Id].TimeoutMs));
            }
            Answers(devices);
            if (acts)
            {
                foreach (var d in devices) Choices(d, RoomMeaning.Input, room != null || power.ContainsKey(d.Id));
                Choices(null, RoomMeaning.Source, room != null);
                foreach (var d in devices.Prepend(null)) { Volume(d); Mute(d); }
                foreach (var d in devices) Position(d);
                // The room's own off first, since the program knows the right order; then what the check turned on itself.
                foreach (var p in new[] { room }.Concat(devices.Select(d => power.GetValueOrDefault(d.Id))).OfType<Power>()) { _teardown.Add(p.Off); _teardown.Add(p.IsOff.Step(p.TimeoutMs)); }
                _notes.Add("What it presses is real. When it ends, everything it turned on is off again, also when somebody had left the room on.");
            }
            else Gap("There is no sure way to turn anything off again: that takes a confirmed off command and feedback that says it is off. So this check only looks and presses nothing.");
            Faults(devices);

            if (_left > 0) Gap($"The room model has more than fits in one check: {_left} {(_left == 1 ? "test was" : "tests were")} left out.");
            if (template.Id == Divisible) Gap("A room model can't say whether the room is open or divided, so nothing here opens or closes the divider or tests the room both ways. Run the check in the arrangement the room is usually in.");

            var suite = Suite(acts);
            // The same look a save takes, so what the program or the live block would refuse is known now.
            foreach (var p in TestSuiteValidator.Validate(suite.Parsed, slot, new TestRunOptions { AllowFiles = false }).Problems.Take(10)) Gap($"Look at “{p.Where}” before you save this: {p.Message}");
            var time = _tests.SelectMany(t => t.Steps).Sum(Time) / 1000 + 60;
            return new RoomCheckDraft(template.Id, $"{template.Name} check", acts ? RoomCheck.Full : RoomCheck.Quiet, suite.Text, Math.Clamp(time, RoomCheck.DefaultTimeoutSeconds, RoomCheck.MaxTimeoutSeconds),
                _tests.Select(t => t.Name).ToList(), _gaps.Distinct().ToList(), _notes);
        }

        private (string Text, TestSuite Parsed) Suite(bool acts)
        {
            var s = new JsonObject { ["name"] = model.Name.Length > 0 ? $"{model.Name}: {template.Name.ToLowerInvariant()} check" : $"{template.Name} check" };
            if (acts)
            {
                var limits = new JsonObject();
                foreach (var (k, v) in _limits) limits[Exactly(k)] = v;
                s["live"] = new JsonObject
                {
                    ["requireIdleMinutes"] = template.IdleMinutes, ["abortOnTouch"] = true, ["limits"] = limits,
                    ["neverPress"] = new JsonArray(_never.Where(n => !_used.Contains(n)).Order(StringComparer.OrdinalIgnoreCase).Select(n => (JsonNode)Exactly(n)).ToArray())
                };
            }
            s["tests"] = new JsonArray(_tests.Select(t =>
            {
                var o = new JsonObject { ["name"] = t.Name, ["steps"] = t.Steps };
                if (t.Teardown != null) o["teardown"] = t.Teardown;
                return (JsonNode)o;
            }).ToArray());
            if (acts)
            {
                s["teardownTimeoutSeconds"] = Math.Clamp(_teardown.Sum(Time) / 1000 + 10, 30, 600);
                s["teardown"] = _teardown;
            }
            var text = s.ToJsonString(Json);
            try { return (text, TestSuite.Parse(text)); }
            catch (TestSuiteFormatException e) { throw new ArgumentException($"The check couldn't be made: {e.Message}"); }
        }

        private static int Time(JsonNode? step) => step!["timeoutMs"]?.GetValue<int>() ?? 200;

        /// <summary>A name for the live block that means only itself: * and ? and /…/ are patterns there.</summary>
        private static string Exactly(string name) => name.IndexOfAny(['*', '?']) >= 0 || (name.Length > 2 && name[0] == '/' && name[^1] == '/') ? $"/^{Regex.Escape(name)}$/" : name;

        // ------------------------------------------------------------------ what a room of this type should have

        private void Lacks()
        {
            var roles = model.AllRoles().ToList();
            bool Has(string meaning) => roles.Any(r => r.Role.Meaning == meaning);
            bool Kind(params string[] kinds) => model.DeviceList.Any(d => kinds.Contains(d.Kind));
            void Need(bool there, string what) { if (!there) Gap($"The room model has no {what}, so that isn't tested."); }

            Need(Has(RoomMeaning.Power), "power");
            var pictures = model.DeviceList.Count(d => d.Kind is RoomKinds.Display or RoomKinds.Projector);
            if (template.Id == Divisible) Need(pictures >= 2, "display or projector for each part of the room");
            else Need(pictures > 0, "display or projector");
            Need(Has(RoomMeaning.Source) || Has(RoomMeaning.Input), "source or input to select");
            Need(Has(RoomMeaning.Volume), "volume");
            if (template.Id == Huddle) return;
            Need(Has(RoomMeaning.Mute), "mute");
            Need(Kind(RoomKinds.TouchPanel), "touch panel");
            if (template.Id != Classroom) return;
            Need(Kind(RoomKinds.Microphone), "microphone");
            if (Kind(RoomKinds.Projector)) Need(Kind(RoomKinds.Screen), "screen for the projector");
        }

        // ------------------------------------------------------------------ looking

        private void Connected(List<RoomDevice> devices)
        {
            foreach (var d in devices)
            {
                if (d.Connection?.IpId is not { } ip)
                {
                    if (d.Kind == RoomKinds.TouchPanel && Role(d, RoomMeaning.Online, false) == null) Gap($"The room model doesn't say at which IP ID {Who(d)} is, so nothing tells whether it is online.");
                    continue;
                }
                var id = Convert.ToUInt32(ip, 16);
                if (slot.FindDevice(id) == null) Gap($"The program has nothing at the IP ID the room model gives for {Who(d)}. Check the room model.");
                else Test($"{The(d)} is connected", new JsonObject { ["expectHealthy"] = HealthStep.Panels, ["ipIds"] = slot.PublicIpId(id).ToString("X2", CultureInfo.InvariantCulture), ["timeoutMs"] = 30_000 });
            }
        }

        private void Answers(List<RoomDevice> devices)
        {
            var watches = slot.Io.DeviceWatches.All.Where(w => w.State != DeviceWatchState.Off).Select(w => w.Watch).ToList();
            foreach (var d in devices)
            {
                if (Role(d, RoomMeaning.Online, false) is { } online)
                {
                    if (State(online, "online") is { } shows) Test($"{The(d)} is online", shows.Step(30_000)); else Lost(d, "whether it is online");
                }
                else if (d.Kind is not (RoomKinds.Screen or RoomKinds.TouchPanel or RoomKinds.Microphone) && d.Connection?.IpId == null
                    && !watches.Any(w => Same(w.Target, d.Connection?.ComPort) || Same(w.Target, d.Connection?.Socket)))
                    Gap($"Nothing tells whether {Who(d)} still answers: the room model has no online feedback for it, and it isn't a watched device.");
            }
            if (watches.Count > 0) Test("The watched devices answer", new JsonObject { ["expectHealthy"] = HealthStep.Devices, ["timeoutMs"] = 10_000 });
            static bool Same(string target, string? port) => port != null && (target.Equals(port, StringComparison.OrdinalIgnoreCase) || port.EndsWith("/" + target, StringComparison.OrdinalIgnoreCase));
        }

        private void Faults(List<RoomDevice> devices)
        {
            foreach (var d in devices.Prepend(null))
            {
                if (Role(d, RoomMeaning.Error, false) is not { } r) continue;
                // As the room's state is read: any text, a high signal or a named error is an error.
                var errors = r.ValueList.Count == 0 ? [Bare(r)] : r.ValueList.Where(v => v.Name != "none").Select(v => Of(r, v)).ToList();
                if (errors.Count > 0 && errors.All(e => e?.Text != null) && Shows.Condition(string.Join(" && ", errors.Select(e => $"!({e!.Text})"))) is { } fine)
                    Test($"{The(d)} reports no error", fine.Step(2000));
                else Lost(d, "whether it has an error");
            }
            Test("No device reports a fault", new JsonObject { ["expectHealthy"] = HealthStep.Faults });

            Shows? Bare(RoomRole r) => Signal(r.Control!) is { Kind: not SigKind.Analog } s && !s.Name.Contains(']') ? Shows.Condition($"[{s.Name}]") : null;
        }

        // ------------------------------------------------------------------ acting

        private Power? PowerOf(RoomDevice? d)
        {
            var (cmd, fb) = (Role(d, RoomMeaning.Power, true), Role(d, RoomMeaning.Power, false));
            if (cmd == null && fb == null) return null;
            string? why = null;
            Power? p = null;
            if (cmd == null) why = "the room model doesn't say how to turn it on and off";
            else if (Value(cmd, "on") is not { } on || Value(cmd, "off") is not { } off)
                why = cmd.ValueList.Any(v => v.Name == "toggle") ? "there is only a toggle, which could do the opposite" : $"the room model doesn't say how to turn it {(Value(cmd, "on") == null ? "on" : "off")}";
            else if (fb == null) why = "the room model has no feedback that says whether it is on";
            else if (Do(cmd, on) is not { } turnOn || Do(cmd, off) is not { } turnOff || State(fb, "on") is not { } isOn || State(fb, "off") is not { } isOff) why = "what the room model names for it isn't in the program, or can't say both on and off";
            else p = new Power(turnOn, isOn, turnOff, isOff, d?.Kind == RoomKinds.Projector || (d == null && model.DeviceList.Any(x => x.Kind == RoomKinds.Projector)) ? MaxStepMs : 30_000);
            if (why != null) Gap($"{The(d)} isn't turned on and off: {why}.");
            else if (d?.Kind == RoomKinds.Projector) _notes.Add($"{The(d)} gets {MaxStepMs / 1000} seconds to say it is on, and as long to say it is off. If it needs longer, split the wait into several steps.");
            return p;
        }

        private void Choices(RoomDevice? d, string meaning, bool canTurnOff)
        {
            var (cmd, fb) = (Role(d, meaning, true), Role(d, meaning, false));
            if (cmd == null && fb == null) return;
            var what = d == null ? "The sources aren't tested" : $"The inputs of {Who(d)} aren't tested";
            if (cmd == null || fb == null) { Gap($"{what}: the room model {(cmd == null ? "doesn't say how to select one" : "has no feedback that says which one is selected")}."); return; }
            if (!canTurnOff) { Gap($"{what}: selecting one may turn something on, and there is no sure way to turn it off again."); return; }
            foreach (var v in cmd.ValueList)
            {
                var name = d == null ? $"Source {v.Name}" : $"{The(d)} switches to {v.Name}";
                if (Value(fb, v.Name) == null) Gap($"“{name}” isn't tested: the feedback in the room model has no {v.Name}.");
                else if (Do(cmd, v) is not { } step || State(fb, v.Name) is not { } shows) Gap($"“{name}” isn't tested: what the room model names for it isn't in the program, or is of another type.");
                else Test(name, step, shows.Step(15_000));
            }
        }

        private void Volume(RoomDevice? d)
        {
            var (cmd, fb) = (Role(d, RoomMeaning.Volume, true), Role(d, RoomMeaning.Volume, false));
            if (cmd == null && fb == null) return;
            var what = d == null ? "The volume isn't tested" : $"The volume of {Who(d)} isn't tested";
            if (cmd == null || fb == null) { Gap($"{what}: the room model {(cmd == null ? "doesn't say how to set it" : "has no feedback that says how loud it is")}."); return; }
            if (cmd.Control == null) { Gap($"{what}: it can only be turned up and down, and a press on up can't be held to a limit."); return; }
            if (Signal(cmd.Control, true) is not { Kind: SigKind.Analog } set || (cmd.Min ?? 0) < 0) { Gap($"{what}: OpenVP can't hold this kind of level to a limit."); return; }
            if (Signal(fb.Control!) is not { Kind: not SigKind.Digital } level || level.Name.Contains(']')) { Gap($"{what}: what the room model names for it isn't in the program, or is of another type."); return; }
            if (!_levels.Add(set.Name)) return; // the room's volume and the device's are one
            double min = cmd.Min ?? 0, span = (cmd.Max ?? 65535) - min;
            var top = _limits[set.Name];
            var steps = new JsonArray();
            foreach (var raw in new[] { (int)Math.Round(min + (top - min) / 2), top })
            {
                _used.Add(set.Name);
                steps.Add(new JsonObject { ["set"] = set.Name, ["value"] = raw });
                steps.Add(new JsonObject { ["expectTrue"] = Between(level, fb, (raw - min) / span), ["timeoutMs"] = 5000 });
            }
            AddTest(d == null ? "The volume follows" : $"The volume of {Who(d)} follows", steps);
            _notes.Add($"{(d == null ? "The volume" : $"The volume of {Who(d)}")} is at {Math.Round((top - min) / span * 100)}% afterwards: putting back a louder one would break the check's own limit. The limit holds what the check sends, not what the program sets by itself.");
        }

        /// <summary>Within 2 % of this part of the feedback's range, which may round, or be signed.</summary>
        private static string Between(RoomSignal s, RoomRole fb, double part)
        {
            double min = fb.Min ?? 0, max = fb.Max ?? 65535;
            int At(double p) => (int)Math.Round(min + Math.Clamp(p, 0, 1) * (max - min));
            int lo = At(part - 0.02), hi = At(part + 0.02);
            if (s.Kind != SigKind.Analog || lo >= 0) return $"[{s.Name}] >= {lo} && [{s.Name}] <= {hi}";
            return hi < 0 ? $"[{s.Name}] >= {lo + 65536} && [{s.Name}] <= {hi + 65536}" : $"[{s.Name}] >= {lo + 65536} || [{s.Name}] <= {hi}";
        }

        private void Mute(RoomDevice? d)
        {
            var (cmd, fb) = (Role(d, RoomMeaning.Mute, true), Role(d, RoomMeaning.Mute, false));
            if (cmd == null && fb == null) return;
            var what = d == null ? "Mute isn't tested" : $"The mute of {Who(d)} isn't tested";
            if (cmd == null || fb == null) { Gap($"{what}: the room model {(cmd == null ? "doesn't say how to mute" : "has no feedback that says whether it is muted")}."); return; }
            if (Value(cmd, "on") is not { } on || Value(cmd, "off") is not { } off) { Gap($"{what}: the room model has no separate mute and unmute, and a toggle could leave it muted."); return; }
            if (Do(cmd, on) is not { } mute || Do(cmd, off) is not { } unmute || State(fb, "on") is not { } muted || State(fb, "off") is not { } open) { Gap($"{what}: what the room model names for it isn't in the program, or can't say both muted and not muted."); return; }
            AddTest(d == null ? "The sound mutes and comes back" : $"{The(d)} mutes and comes back", [mute, muted.Step(5000), unmute, open.Step(5000)], [unmute.DeepClone(), open.Step(5000)]);
            _notes.Add($"{(d == null ? "The sound" : The(d))} isn't muted afterwards, also when it was before.");
        }

        private void Position(RoomDevice d)
        {
            var (cmd, fb) = (Role(d, RoomMeaning.Position, true), Role(d, RoomMeaning.Position, false));
            if (cmd == null && fb == null) return;
            if (d.Kind != RoomKinds.Screen) { Gap($"{The(d)} isn't moved: a check with nobody watching only moves projection screens."); return; }
            if (cmd == null || fb == null || Value(cmd, "down") is not { } down || Value(cmd, "up") is not { } up) { Gap($"{The(d)} isn't moved: that takes a command for up and one for down, and feedback that says where it is."); return; }
            if (Do(cmd, down) is not { } lower || Do(cmd, up) is not { } raise || State(fb, "down") is not { } isDown || State(fb, "up") is not { } isUp) { Gap($"{The(d)} isn't moved: what the room model names for it isn't in the program, or can't say both up and down."); return; }
            AddTest($"{The(d)} goes down and up", [lower, isDown.Step(MaxStepMs), raise, isUp.Step(MaxStepMs)], [raise.DeepClone(), isUp.Step(MaxStepMs)]);
            _notes.Add($"{The(d)} moves, and is up afterwards.");
        }

        /// <summary>The live block, from everything the model knows, suggested or not: a level gets a limit, and what turns the sound up or moves something isn't pressed.</summary>
        private void Protect()
        {
            foreach (var (_, d, r) in model.AllRoles().Where(r => r.Role.IsCommand))
            {
                if (r.Meaning == RoomMeaning.Volume && r.Control != null && Signal(r.Control, true) is { Kind: SigKind.Analog } level && (r.Min ?? 0) >= 0)
                {
                    int min = r.Min ?? 0, max = r.Max ?? 65535, raw = min + (int)Math.Round((max - min) * cap / 100.0);
                    _limits[level.Name] = _limits.TryGetValue(level.Name, out var was) ? Math.Min(was, raw) : raw;
                }
                if (r.Meaning == RoomMeaning.Volume || (r.Meaning == RoomMeaning.Position && d!.Kind != RoomKinds.Screen))
                    foreach (var v in r.ValueList) if (Signal(v.Control ?? r.Control!, true) is { } s && !_limits.ContainsKey(s.Name)) _never.Add(s.Name);
            }
        }

        // ------------------------------------------------------------------ from the model to steps

        private static RoomValue? Value(RoomRole r, string name) => r.ValueList.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        private RoomRole? Role(RoomDevice? d, string meaning, bool command) => (d?.RoleList ?? model.RoleList).FirstOrDefault(r => r.Meaning == meaning && r.IsCommand == command && Confirmed(d, r));

        private RoomSignal? Signal(string control, bool command = false) => _signals.Find(control, command);

        private static JsonNode? JsonOf(SigKind kind, string? value)
        {
            if (value == null) return kind == SigKind.Digital ? true : null;
            try { return PanelControls.ParseValue(kind, value) switch { bool b => b, ushort u => (int)u, var t => t.ToString() }; }
            catch (FormatException) { return null; }
        }

        /// <summary>The step that gives a command, or null when the program can't take it.</summary>
        private JsonObject? Do(RoomRole r, RoomValue v)
        {
            if (Signal(v.Control ?? r.Control!, true) is not { } s) return null;
            if (v.Action == RoomValue.Pulse)
            {
                if (s.Kind != SigKind.Digital) return null;
                _used.Add(s.Name);
                return new() { ["press"] = s.Name };
            }
            if (v.Value == null || JsonOf(s.Kind, v.Value) is not { } value) return null;
            _used.Add(s.Name);
            return new() { ["set"] = s.Name, ["value"] = value };
        }

        /// <summary>How the feedback shows this state, or null when it can't.</summary>
        private Shows? State(RoomRole r, string name)
        {
            if (Value(r, name) is { } v) return Of(r, v);
            if (RoomMeaning.Pair(r.Meaning) is not { } pair) return null;
            if (r.ValueList.Count == 0) return Signal(r.Control!) is { Kind: SigKind.Digital } s ? new Shows(s.Name, name == pair.High, null) : null;
            // "On" alone: when that doesn't hold, it is off.
            return r.ValueList.Count == 1 && (r.ValueList[0].Name == pair.High || r.ValueList[0].Name == pair.Low) ? Of(r, r.ValueList[0])?.Not() : null;
        }

        private Shows? Of(RoomRole r, RoomValue v)
        {
            if (v.When != null) // only as it is written: a step takes the signals' exact names
                return SignalExpression.TryParse(v.When, out var e, out _) && e!.Signals.All(n => Signal(n)?.Name == n) ? Shows.Condition(e.Text) : null;
            return Signal(v.Control ?? r.Control!) is { } s && JsonOf(s.Kind, v.Value) is { } value ? new Shows(s.Name, value, null) : null;
        }

        private void Test(string name, params JsonObject[] steps) => AddTest(name, new JsonArray(steps));
        private void AddTest(string name, JsonArray steps, JsonArray? teardown = null)
        {
            if (_tests.Count >= MaxTests) { _left++; return; }
            var called = name;
            for (var n = 2; _tests.Any(t => t.Name == called); n++) called = $"{name} ({n})";
            _tests.Add((called, steps, teardown));
        }

        private void Gap(string text) => _gaps.Add(text);
        private void Lost(RoomDevice? d, string what) => Gap($"Nothing tells {what} for {Who(d)}: what the room model names for it isn't in the program, or is of another type.");
        private static string The(RoomDevice? d) => d == null ? "The room" : RoomStateReader.The(d.Name);
        private static string Who(RoomDevice? d) => RoomStateReader.Lower(The(d));
        private static string Name(RoomDevice d) => $"a {RoomKinds.Text(d.Kind)} called “{d.Name}”";
        private static string List(IEnumerable<string> items) => items.ToList() is var l && l.Count == 1 ? l[0] : $"{string.Join(", ", l.SkipLast(1))} and {l[^1]}";
    }
}
