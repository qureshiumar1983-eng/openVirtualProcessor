using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Core.Workarounds;

/// <summary>One thing to switch, in the words of the room model.</summary>
/// <param name="Action"><c>on</c>, <c>off</c>, <c>select</c>, <c>mute</c>, <c>unmute</c>, <c>volume</c>, <c>up</c> or <c>down</c>.</param>
/// <param name="Target">A device's id, or <c>room</c>.</param>
/// <param name="Value">For select the source or input, for volume a percentage.</param>
public sealed record RouteStep(string Action, string? Target = null, string? Value = null)
{
    public static readonly IReadOnlyList<string> Actions = ["on", "off", "select", "mute", "unmute", "volume", "up", "down"];

    internal string Owner => Target ?? RoomModel.RoomOwner;
    internal string Meaning => Action switch
    {
        "on" or "off" => RoomMeaning.Power, "mute" or "unmute" => RoomMeaning.Mute, "volume" => RoomMeaning.Volume, "up" or "down" => RoomMeaning.Position,
        _ => Owner == RoomModel.RoomOwner ? RoomMeaning.Source : RoomMeaning.Input
    };
    /// <summary>What the room says when it worked.</summary>
    internal string Wanted => Action switch { "mute" => "on", "unmute" => "off", "select" or "volume" => Value!, _ => Action };
    internal string Feedback => $"{Owner}/{Meaning}-{RoomDirection.Feedback}";
    internal RoomActionRequest Request => new(Action, Owner, Value);
}

/// <summary>What to use instead of a device when it is broken: another source, microphone or display. Confirmed by whoever looks after the room's program.</summary>
/// <param name="Device">The id of the device it is for.</param>
/// <param name="Name">What is used instead, as people call it: "side display".</param>
/// <param name="Uses">The id of the device that is used instead, to see whether that one works; null for something the room model has no device for.</param>
/// <param name="WhileSources">The sources that need the broken device. It is only in use while one of them is selected, and they aren't offered while the other one is used. Empty: it always counts as in use while the room is on.</param>
/// <param name="Hours">How long the room is marked as running like this.</param>
public sealed record RouteAlternative(string Id, string Device, string Name, IReadOnlyList<RouteStep>? Steps = null, string? Uses = null, IReadOnlyList<string>? WhileSources = null,
    string? Guidance = null, double Hours = 8)
{
    public const int MaxSteps = 4, MaxName = 40;
    /// <summary>The <see cref="WorkaroundPlan.Source"/> of the workaround that marks the room.</summary>
    public const string Source = "route-around";
    public string? ConfirmedBy { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
    /// <summary>It came with an import, and nobody here has confirmed it yet.</summary>
    public bool? Imported { get; init; }

    /// <summary>The alternative, tidied. Whether the room can do it is <see cref="Problem"/>. Throws <see cref="ArgumentException"/>.</summary>
    internal RouteAlternative Checked()
    {
        var device = WorkaroundPlan.Line(Device, MaxName, "the device", true)!;
        if (!double.IsFinite(Hours) || Hours < 0.25 || Hours > WorkaroundService.Longest.TotalHours) throw new ArgumentException($"The time must be a quarter of an hour to {WorkaroundService.Longest.TotalHours:0} hours.");
        if (WhileSources is { Count: > WorkaroundPlan.MaxHidden }) throw new ArgumentException($"At most {WorkaroundPlan.MaxHidden} sources.");
        if (Steps is not { Count: > 0 and <= MaxSteps }) throw new ArgumentException($"Say what to switch: one to {MaxSteps} things.");
        var steps = Steps.Select(s =>
        {
            var action = (s?.Action ?? "").Trim().ToLowerInvariant();
            if (!RouteStep.Actions.Contains(action)) throw new ArgumentException($"A step is one of: {string.Join(", ", RouteStep.Actions)}.");
            var target = WorkaroundPlan.Line(s!.Target, MaxName, "the step's device") ?? RoomModel.RoomOwner;
            if (target == device) throw new ArgumentException("A step can't use the device that is broken.");
            var value = action is "select" or "volume" ? WorkaroundPlan.Line(s.Value, RoomModel.MaxNameLength, action == "select" ? "what to select" : "how loud, in percent", true) : null;
            if (action == "volume")
                value = int.TryParse(value!.TrimEnd('%').Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) && p <= 100 ? $"{p}%" : throw new ArgumentException("A volume is 0 to 100 %.");
            return new RouteStep(action, target, value);
        }).ToList();
        if (steps.GroupBy(s => s.Feedback).Any(g => g.Count() > 1)) throw new ArgumentException("Two steps change the same thing.");
        var uses = WorkaroundPlan.Line(Uses, MaxName, "the other device");
        if (uses == device) throw new ArgumentException("The other device is the same device.");
        return this with
        {
            Device = device, Name = WorkaroundPlan.Line(Name, MaxName, "a name for what is used instead", true)!, Steps = steps, Uses = uses, Guidance = WorkaroundPlan.Line(Guidance, WorkaroundPlan.MaxGuidance, "the guidance"),
            WhileSources = (WhileSources ?? []).Select(s => WorkaroundPlan.Line(s, WorkaroundPlan.MaxName, "a source's name")).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    /// <summary>Why the room model can't do this (any more), or null. It only uses what a person confirmed there.</summary>
    internal string? Problem(RoomModel? model)
    {
        if (Imported == true) return HumanMarks.Look;
        if (model == null) return "This slot has no room model.";
        if (model.DeviceList.FirstOrDefault(d => d.Id == Device) is not { Origin.Confirmed: true } broken) return "The device it is for isn't in the room model, or isn't confirmed there.";
        if (Uses != null && model.DeviceList.FirstOrDefault(d => d.Id == Uses) is not { Origin.Confirmed: true }) return "The device to use instead isn't in the room model, or isn't confirmed there.";
        foreach (var s in Steps!)
        {
            var d = s.Owner == RoomModel.RoomOwner ? null : model.DeviceList.FirstOrDefault(x => x.Id == s.Owner);
            if (d == null && s.Owner != RoomModel.RoomOwner) return $"The room model has no device “{s.Owner}”.";
            var who = d?.Name ?? "the room";
            var role = (d?.RoleList ?? model.RoleList).FirstOrDefault(r => r.IsCommand && r.Meaning == s.Meaning);
            if (role is not { Origin.Confirmed: true } || d?.Origin.Confirmed == false) return $"There is no confirmed way in the room model to do “{s.Action}” for {who}.";
            if (s.Action == "volume" ? role.Control == null : !role.ValueList.Any(v => v.Name.Equals(s.Wanted, StringComparison.OrdinalIgnoreCase) || (s.Action != "select" && v.Name == "toggle")))
                return $"“{(s.Action == "select" ? s.Value : s.Action)}” isn't one of the choices for {who}.";
        }
        var sources = Sources(model);
        if (WhileSources!.FirstOrDefault(w => !sources.Contains(w, StringComparer.OrdinalIgnoreCase)) is { } gone) return $"“{gone}” isn't one of the room's sources.";
        if (WhileSources!.Count > 0 && model.RoleList.All(r => r.IsCommand || r.Meaning != RoomMeaning.Source || !r.Origin.Confirmed)) return "The room model has no confirmed feedback for the selected source, so OpenVP can't tell when this device is in use.";
        return null;
    }

    /// <summary>The names of the room's sources a person confirmed.</summary>
    public static List<string> Sources(RoomModel m) => m.RoleList.Where(r => r.Meaning == RoomMeaning.Source && r.Origin.Confirmed).SelectMany(r => r.ValueList).Select(v => v.Name)
        .Where(n => n.ToLowerInvariant() is not ("off" or "none")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static readonly string[] Shows = [RoomKinds.Display, RoomKinds.Projector], Plays = [RoomKinds.Camera, RoomKinds.Codec, RoomKinds.Other];

    /// <summary>
    /// What could stand in for what, from confirmed devices of the same kind: a display for a display or projector, a microphone for a microphone, and one source for another when
    /// the names of devices say which source they are. Only suggestions: an integrator looks at each and confirms it.
    /// </summary>
    internal static IReadOnlyList<RouteAlternative> Suggest(RoomModel model, IReadOnlyList<RouteAlternative> have)
    {
        var res = new List<RouteAlternative>();
        var devices = model.DeviceList.Where(d => d.Origin.Confirmed).ToList();
        bool Can(RoomDevice d, string meaning, string value) => d.RoleList.Any(r => r.IsCommand && r.Origin.Confirmed && r.Meaning == meaning && r.ValueList.Any(v => v.Name == value || v.Name == "toggle"));
        var sources = Sources(model);
        var select = model.RoleList.FirstOrDefault(r => r.IsCommand && r.Meaning == RoomMeaning.Source && r.Origin.Confirmed)?.ValueList.Select(v => v.Name).ToList() ?? [];
        string? SourceOf(RoomDevice d)
        {
            var words = Words(d.Name);
            return sources.Where(s => Words(s) is { Count: > 0 } w && w.Any(x => x.Length > 3) && w.All(words.Contains)).ToList() is [var one] ? one : null;
        }
        foreach (var d in devices)
            foreach (var e in devices.Where(e => e.Id != d.Id && !have.Any(h => h.Device == d.Id && h.Uses == e.Id)))
            {
                if (res.Count >= 20) return res;
                RouteStep? step = null;
                IReadOnlyList<string> only = [];
                if (Shows.Contains(d.Kind) && Shows.Contains(e.Kind) && Can(e, RoomMeaning.Power, "on")) step = new("on", e.Id);
                else if (d.Kind == RoomKinds.Microphone && e.Kind == d.Kind && Can(e, RoomMeaning.Mute, "off")) step = new("unmute", e.Id);
                else if (Plays.Contains(d.Kind) && e.Kind == d.Kind && SourceOf(d) is { } mine && SourceOf(e) is { } other && mine != other && select.Contains(other)) { step = new("select", RoomModel.RoomOwner, other); only = [mine]; }
                if (step == null || e.Name.Length > MaxName) continue;
                res.Add(new RouteAlternative("", d.Id, e.Name, [step], e.Id, only).Checked());
            }
        return res;
    }

    private static List<string> Words(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
}

/// <summary>An alternative that works now, as a plan a person can agree to. <paramref name="Fix"/> has the plan's id, which stands for exactly these changes.</summary>
public sealed record RouteOffer(int Slot, RouteAlternative Alternative, RoomDevice Device, OfferedFix Fix);

/// <summary>One thing that was switched.</summary>
/// <param name="Text">In a sentence: "Turn the side display on."</param>
/// <param name="Before">What the room said just before, or null when that wasn't known; then it can't be put back.</param>
/// <param name="Seen">The room showed the change.</param>
public sealed record RouteChange(RouteStep Step, string Text, string? Before, bool Seen);

/// <summary>An alternative that a person switched to, kept so that it can be undone.</summary>
/// <param name="Id">The workaround's id.</param>
public sealed record RouteDone(string Id, int Slot, RouteAlternative Alternative, string DeviceName, string By, DateTimeOffset At, DateTimeOffset Until, IReadOnlyList<RouteChange> Changes);

/// <summary>Going back, as a plan a person can agree to.</summary>
/// <param name="Id">The workaround's id.</param>
/// <param name="Plan">Stands for exactly these changes. Send it back to agree.</param>
/// <param name="On">The room is still marked as running with the workaround.</param>
/// <param name="WhyNot">Why this caller can't have it done, or null.</param>
public sealed record RouteBack(string Id, string Plan, string Text, string Question, IReadOnlyList<string> Steps, IReadOnlyList<string> Notes, bool On, string By, DateTimeOffset At, string? WhyNot);
