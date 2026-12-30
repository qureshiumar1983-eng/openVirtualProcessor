using System.Globalization;

namespace OpenVP.Core.Rooms;

/// <summary>Something a person asked for: <c>on</c>, <c>off</c>, <c>toggle</c>, <c>select</c>, <c>mute</c>, <c>unmute</c>, <c>volume</c>, <c>up</c>, <c>down</c> or <c>stop</c>.</summary>
/// <param name="Target">A device's name, id or kind, "room", or null: the room if it can do it, else the only device that can.</param>
/// <param name="Value">For select, the source or input; for volume, a percentage, "up" or "down".</param>
public sealed record RoomActionRequest(string Action, string? Target = null, string? Value = null);

/// <summary>One signal change of a plan.</summary>
/// <param name="Do"><c>pulse</c> (high, then low: <see cref="ProgramSlot.ForcePulse"/>) or <c>set</c> (<see cref="ProgramSlot.ForceSignal"/> with <paramref name="Value"/>).</param>
/// <param name="Value">For set: a bool, a ushort or text, as the signal takes it.</param>
public sealed record RoomStep(string Do, string Signal, SigKind Kind, object? Value, string Text);

/// <summary>
/// What a request comes down to. Nothing has been done: whoever carries it out checks permission and the slot's lock, and that the slot's
/// generation and the model's revision are still the ones the plan was made for.
/// </summary>
/// <param name="Ok">False when it can't be done; <paramref name="Text"/> then says why, and there are no steps.</param>
/// <param name="Steps">Empty for an Ok plan when there is nothing to do.</param>
/// <param name="Now">What the matching feedback says at the moment, when the model has it.</param>
public sealed record RoomPlan(bool Ok, string Text, string? Ref, IReadOnlyList<RoomStep> Steps, RoomStateItem? Now, int Slot, int Generation, long Revision);

/// <summary>An action the confirmed part of a model can do, for a menu or an assistant.</summary>
public sealed record RoomAction(string Ref, string Target, string Action, IReadOnlyList<string> Values);

/// <summary>Turns a request into the exact signals and values, using only what a person confirmed.</summary>
public static class RoomActions
{
    /// <summary>Everything that can be asked for.</summary>
    public static IReadOnlyList<RoomAction> Available(RoomModel model)
    {
        var res = new List<RoomAction>();
        foreach (var (r, d, role) in model.AllRoles().Where(x => Usable(x.Device, x.Role)))
        {
            var target = d?.Name ?? RoomModel.RoomOwner;
            var names = role.ValueList.Select(v => v.Name).ToList();
            switch (role.Meaning)
            {
                case RoomMeaning.Input or RoomMeaning.Source: res.Add(new RoomAction(r, target, "select", names)); break;
                case RoomMeaning.Volume:
                    if (role.Control != null) names.Insert(0, "0-100%");
                    res.Add(new RoomAction(r, target, "volume", names));
                    break;
                case RoomMeaning.Mute: foreach (var n in names) res.Add(new RoomAction(r, target, n switch { "on" => "mute", "off" => "unmute", _ => "toggle mute" }, [])); break;
                default: foreach (var n in names) res.Add(new RoomAction(r, target, n, [])); break;
            }
        }
        return res;
    }

    private static bool Usable(RoomDevice? d, RoomRole r) => r.IsCommand && r.Origin.Confirmed && d?.Origin.Confirmed != false;

    internal static RoomPlan Plan(ProgramSlot slot, RoomModel model, RoomSignals signals, RoomActionRequest request)
    {
        RoomPlan Refuse(string why, string? r = null, RoomStateItem? now = null) => new(false, why, r, [], now, slot.Number, signals.Generation, model.Revision);
        if (signals.Program == null) return Refuse("No program is loaded in this slot.");
        if (!signals.Running) return Refuse("The program isn't running.");

        var (meanings, value) = Understand(request);
        if (meanings.Length == 0) return Refuse($"\"{request.Action}\" isn't an action. Use on, off, toggle, select, mute, unmute, volume, up, down or stop.");
        if (string.IsNullOrWhiteSpace(value)) return Refuse(meanings[0] == RoomMeaning.Volume ? "Say how loud: a percentage, up or down." : "Say what to select.");

        // ---- who
        var fits = model.AllRoles().Where(x => x.Role.IsCommand && meanings.Contains(x.Role.Meaning)).ToList();
        var target = (request.Target ?? "").Trim();
        if (target.StartsWith("the ", StringComparison.OrdinalIgnoreCase)) target = target[4..].Trim();
        if (target.Length > 0)
        {
            string? owner;
            if (target.Equals(RoomModel.RoomOwner, StringComparison.OrdinalIgnoreCase) || (model.Name.Length > 0 && target.Equals(model.Name, StringComparison.OrdinalIgnoreCase))) owner = null;
            else
            {
                var named = model.DeviceList.Where(d => d.Id.Equals(target, StringComparison.OrdinalIgnoreCase) || d.Name.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count == 0) named = model.DeviceList.Where(d => d.Kind.Equals(target, StringComparison.OrdinalIgnoreCase) || RoomKinds.Text(d.Kind).Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count == 0) return Refuse($"The room model has no \"{target}\".{(model.DeviceList.Count > 0 ? $" It has: {string.Join(", ", model.DeviceList.Take(20).Select(d => d.Name))}." : "")}");
                if (named.Count > 1) return Refuse($"Which one: {string.Join(" or ", named.Take(20).Select(d => d.Name))}?");
                owner = named[0].Id;
            }
            fits = fits.Where(x => x.Device?.Id == owner).ToList();
        }
        var usable = fits.Where(x => Usable(x.Device, x.Role)).ToList();
        if (usable.Count == 0)
            return Refuse(fits.Count > 0
                ? $"The room model only suggests how to do that ({fits[0].Ref}); a person has to confirm it first."
                : $"The room model has no way to do that{(target.Length > 0 ? $" for \"{target}\"" : "")}.");
        if (usable.Count > 1 && target.Length == 0 && usable.Where(x => x.Device == null).ToList() is { Count: > 0 } own) usable = own;
        if (usable.Count > 1) return Refuse($"Which one: {string.Join(" or ", usable.Take(20).Select(x => x.Device?.Name ?? "the room"))}?");
        var (reference, device, role) = usable[0];
        var who = device == null ? "the room" : RoomStateReader.Lower(RoomStateReader.The(device.Name));

        var feedback = (device?.RoleList ?? model.RoleList).FirstOrDefault(r => !r.IsCommand && r.Meaning == role.Meaning && r.Origin.Confirmed);
        var now = feedback == null ? null : RoomStateReader.Item(device, feedback, signals);

        // ---- what
        if (role.Meaning == RoomMeaning.Volume && Percent(value) is { } pct)
        {
            if (role.Control == null) return Refuse($"The volume can only be turned {string.Join(" or ", role.ValueList.Select(v => v.Name))} here, not set to a level.", reference, now);
            if (pct is < 0 or > 100) return Refuse("A volume is 0 to 100 %.", reference, now);
            double min = role.Min ?? 0, max = role.Max ?? 65535;
            var raw = (int)Math.Round(min + pct / 100 * (max - min), MidpointRounding.AwayFromZero);
            if (signals.Find(role.Control, true) is not { } level) return Refuse(Missing(role.Control), reference, now);
            object v = raw.ToString(CultureInfo.InvariantCulture);
            if (level.Kind == SigKind.Analog) v = (ushort)(raw < 0 ? raw + 65536 : raw);
            else if (level.Kind == SigKind.Digital) return Refuse($"{level.Name} is a digital signal, so it can't take a level.", reference, now);
            return Done($"Set the volume{(device == null ? "" : $" of {who}")} to {pct.ToString("0.#", CultureInfo.InvariantCulture)}%.", new RoomStep(RoomValue.Set, level.Name, level.Kind, v, $"Set {level.Name} to {RoomSignals.Show(v)}."));
        }

        var choice = Choose(role.ValueList, value, out var problem);
        if (problem != null) return Refuse(problem, reference, now);
        var pair = RoomMeaning.Pair(role.Meaning);
        if (choice == null && pair != null && value is "on" or "off")
        {
            // Only a toggle: use it when it is certain which way it will go.
            choice = role.ValueList.FirstOrDefault(v => v.Name == "toggle");
            if (choice != null)
            {
                if (now is not { Known: true, Value: "on" or "off" })
                    return Refuse($"There is only a toggle for this, and it isn't known whether it is on or off now, so toggling could do the opposite.", reference, now);
                if (now.Value == value) return new RoomPlan(true, $"Nothing to do. {now.Text}", reference, [], now, slot.Number, signals.Generation, model.Revision);
            }
        }
        if (choice == null) return Refuse($"\"{value}\" isn't one of the choices for {who}: {string.Join(", ", role.ValueList.Select(v => v.Name))}.", reference, now);

        var control = choice.Control ?? role.Control!;
        if (signals.Find(control, true) is not { } sig) return Refuse(Missing(control), reference, now);
        RoomStep step;
        if (choice.Action == RoomValue.Pulse)
        {
            if (sig.Kind != SigKind.Digital) return Refuse($"{sig.Name} isn't a digital signal, so it can't be pulsed.", reference, now);
            step = new RoomStep(RoomValue.Pulse, sig.Name, sig.Kind, null, $"Pulse {sig.Name}.");
        }
        else
        {
            object v;
            try { v = PanelControls.ParseValue(sig.Kind, choice.Value); }
            catch (FormatException e) { return Refuse($"{sig.Name} can't take the value in the room model. {e.Message}", reference, now); }
            step = new RoomStep(RoomValue.Set, sig.Name, sig.Kind, v, $"Set {sig.Name} to {RoomSignals.Show(v)}.");
        }
        return Done(role.Meaning switch
        {
            RoomMeaning.Source => $"Select {choice.Name}.",
            RoomMeaning.Input => $"Switch {who} to {choice.Name}.",
            RoomMeaning.Volume => $"Turn the volume{(device == null ? "" : $" of {who}")} {choice.Name}.",
            RoomMeaning.Mute => $"{(value == "on" ? "Mute" : value == "off" ? "Unmute" : "Toggle the mute of")} {(device == null ? "the sound" : who)}.",
            RoomMeaning.Position => value == "stop" ? $"Stop {who}." : $"Move {who} {choice.Name}.",
            _ => value is "on" or "off" ? $"Turn {who} {value}." : $"Do \"{choice.Name}\" for {who}."
        }, step);

        RoomPlan Done(string text, RoomStep s) => new(true, text, reference, [s], now, slot.Number, signals.Generation, model.Revision);
        static string Missing(string c) => $"The program has no signal {RoomSignals.NameOf(c, true)} any more. Check the room model.";
    }

    private static (string[] Meanings, string? Value) Understand(RoomActionRequest q)
    {
        var a = (q.Action ?? "").Trim().ToLowerInvariant().Replace('-', ' ').Replace('_', ' ');
        var v = q.Value?.Trim();
        switch (a)
        {
            case "on" or "turn on" or "power on" or "switch on": return ([RoomMeaning.Power], "on");
            case "off" or "turn off" or "power off" or "switch off": return ([RoomMeaning.Power], "off");
            case "toggle" or "toggle power" or "power toggle": return ([RoomMeaning.Power], "toggle");
            case "mute": return ([RoomMeaning.Mute], v?.ToLowerInvariant() is "off" or "toggle" ? v.ToLowerInvariant() : "on");
            case "unmute" or "mute off": return ([RoomMeaning.Mute], "off");
            case "toggle mute" or "mute toggle": return ([RoomMeaning.Mute], "toggle");
            case "select" or "select source" or "select input" or "source" or "input": return ([RoomMeaning.Source, RoomMeaning.Input], v);
            case "volume" or "set volume": return ([RoomMeaning.Volume], v?.ToLowerInvariant());
            case "volume up": return ([RoomMeaning.Volume], "up");
            case "volume down": return ([RoomMeaning.Volume], "down");
            case "up" or "raise": return ([RoomMeaning.Position], "up");
            case "down" or "lower": return ([RoomMeaning.Position], "down");
            case "stop": return ([RoomMeaning.Position], "stop");
            default: return ([], null);
        }
    }

    private static double? Percent(string v) =>
        double.TryParse(v.TrimEnd('%').Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var p) ? p : null;

    /// <summary>The value with this name: as written, else ignoring case, spaces and punctuation ("hdmi1" is "HDMI 1").</summary>
    private static RoomValue? Choose(IReadOnlyList<RoomValue> values, string name, out string? problem)
    {
        problem = null;
        if (values.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var k = Key(name);
        var hits = k.Length == 0 ? [] : values.Where(v => Key(v.Name) == k).ToList();
        if (hits.Count > 1) problem = $"Which one: {string.Join(" or ", hits.Select(h => h.Name))}?";
        return hits.Count == 1 ? hits[0] : null;
    }
}
