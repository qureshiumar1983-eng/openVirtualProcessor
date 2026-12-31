using OpenVP.Core.Rooms;

namespace OpenVP.Core.Workarounds;

/// <summary>One thing a workaround does.</summary>
/// <param name="Do"><see cref="StandIn"/>: a simulator answers in the device's place. <see cref="Redirect"/>: the program's connections go to another address.
/// <see cref="Hold"/>: a signal is kept at a value.</param>
/// <param name="Kind">For the first two: <c>com</c> or <c>tcp</c> (see <see cref="DeviceTarget"/>); a redirect is always tcp.</param>
/// <param name="Target">The COM port, or the address the program uses.</param>
/// <param name="To">For a redirect: the address to use instead (<c>host:port</c>).</param>
/// <param name="Simulator">For a stand-in: a copy of the simulator, so changing or deleting the original changes nothing here.</param>
public sealed record WorkaroundAction(string Do, string? Kind = null, string? Target = null, string? To = null, SimDef? Simulator = null, string? Signal = null, string? Value = null)
{
    public const string StandIn = "standIn", Redirect = "redirect", Hold = "hold";

    /// <summary>The same action, tidied. Throws <see cref="ArgumentException"/> with a sentence for a person.</summary>
    public WorkaroundAction Checked()
    {
        switch (Do)
        {
            case StandIn:
                var (k, t) = DeviceTarget.Check(Kind, Target);
                if (Simulator == null) throw new ArgumentException("Choose the simulator that answers for the device.");
                var def = Simulator.Clone();
                def.Kind = k; def.Com = k == DeviceTarget.Com ? t : ""; def.Port = 0; def.Id = ""; def.Enabled = true;
                SlotSimulators.Prepare(def);
                return new(StandIn, k, t, Simulator: def);
            case Redirect:
                if ((Kind ?? DeviceTarget.Tcp).Trim().ToLowerInvariant() == DeviceTarget.Com) throw new ArgumentException("A COM port can't be sent to another address. Use a stand-in.");
                var (_, from) = DeviceTarget.Check(Kind ?? DeviceTarget.Tcp, Target);
                string to;
                try { (_, to) = DeviceTarget.Check(DeviceTarget.Tcp, To); }
                catch (ArgumentException) { throw new ArgumentException("The spare address must be host:port, like 192.168.1.51:23."); }
                if (to.Equals(from, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The spare address is the device's own address.");
                return new(Redirect, DeviceTarget.Tcp, from, to);
            case Hold:
                var s = (Signal ?? "").Trim();
                var v = (Value ?? "").Trim();
                if (s.Length is 0 or > 300 || s.Any(char.IsControl)) throw new ArgumentException("Name the signal to hold.");
                if (v.Length is 0 or > 40 || v.Any(char.IsControl)) throw new ArgumentException($"Say at which value {s} is held.");
                return new(Hold, Signal: s, Value: v);
            default: throw new ArgumentException($"A workaround can do {StandIn}, {Redirect} or {Hold}.");
        }
    }

    /// <summary>Whether two actions would get in each other's way in one slot.</summary>
    internal bool Clashes(WorkaroundAction o) =>
        Do == Hold || o.Do == Hold ? Do == o.Do && Signal!.Equals(o.Signal, StringComparison.OrdinalIgnoreCase) : DeviceTarget.Same(Kind!, Target!, o.Kind!, o.Target!);
}

/// <summary>What someone asks <see cref="WorkaroundService.Start"/> for.</summary>
/// <param name="Device">What people call the device. There is never more than one workaround for a device in a slot.</param>
/// <param name="Title">What is going on, for everybody: "Running without the projector". No signal names.</param>
/// <param name="Until">When it ends by itself. There is always an end.</param>
public sealed record WorkaroundPlan(string Device, string Title, string? Why, DateTimeOffset Until, IReadOnlyList<WorkaroundAction> Actions)
{
    /// <summary>The <see cref="Source"/> of one that was made up on the spot (<see cref="RunWithoutService.StartOnce"/>), not from an approved mode.</summary>
    public const string OneOff = "one-off";
    public const int MaxActions = 12, MaxHidden = 20, MaxName = 60, MaxTitle = 100, MaxWhy = 300, MaxGuidance = 500;

    /// <summary>Where it came from: <see cref="RunWithoutMode"/> (with the mode's id in <see cref="SourceId"/>), or another feature's own word.</summary>
    public string Source { get; init; } = "";
    public string? SourceId { get; init; }
    /// <summary>What people in the room should do meanwhile.</summary>
    public string? Guidance { get; init; }
    /// <summary>Sources nobody should be offered meanwhile, by the names people know them by.</summary>
    public IReadOnlyList<string> HiddenSources { get; init; } = [];
    /// <summary>What was switched in the room when it started, in sentences (<see cref="RouteAroundService"/>). The engine only shows it: ending the workaround doesn't switch it back.</summary>
    public IReadOnlyList<string> Switched { get; init; } = [];
    /// <summary>End it as soon as the device itself is there again. Needs <see cref="Kind"/> and <see cref="Target"/>.</summary>
    public bool EndWhenBack { get; init; }
    /// <summary>How the program reaches the device itself, to see whether it is back. Taken from the first stand-in or redirect when left out.</summary>
    public string? Kind { get; init; }
    public string? Target { get; init; }

    internal static string? Line(string? s, int max, string what, bool needed = false)
    {
        var t = (s ?? "").Trim();
        if (t.Length == 0) return needed ? throw new ArgumentException($"Give {what}.") : null;
        if (t.Length > max) throw new ArgumentException($"That is too long: {what} can be at most {max} characters.");
        return t.Any(char.IsControl) ? throw new ArgumentException($"No line breaks or control characters in {what}.") : t;
    }

    /// <summary>The plan, tidied, apart from its end. Throws <see cref="ArgumentException"/>.</summary>
    internal WorkaroundPlan Checked()
    {
        if (Actions is { Count: > MaxActions }) throw new ArgumentException($"At most {MaxActions} stand-ins, redirects and held signals together.");
        var actions = new List<WorkaroundAction>();
        foreach (var a in Actions ?? [])
        {
            var c = (a ?? throw new ArgumentException("An action is empty.")).Checked();
            if (actions.Any(c.Clashes)) throw new ArgumentException(c.Do == WorkaroundAction.Hold ? $"{c.Signal} is held twice." : $"{c.Target} can only have one stand-in or redirect.");
            actions.Add(c);
        }
        if (HiddenSources is { Count: > MaxHidden }) throw new ArgumentException($"At most {MaxHidden} sources.");
        var hidden = (HiddenSources ?? []).Select(h => Line(h, MaxName, "a source's name")).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var guidance = Line(Guidance, MaxGuidance, "the guidance");
        var switched = (Switched ?? []).Take(MaxActions).Select(t => Line(t, MaxWhy, "what was switched")).OfType<string>().ToList();
        if (actions.Count == 0 && hidden.Count == 0 && guidance == null && switched.Count == 0) throw new ArgumentException("It does nothing yet: choose a stand-in, a spare address, a held signal, sources to leave out, or guidance.");
        var own = actions.FirstOrDefault(a => a.Do != WorkaroundAction.Hold);
        string? kind = own?.Kind, target = own?.Target;
        if (!string.IsNullOrWhiteSpace(Target)) (kind, target) = DeviceTarget.Check(Kind, Target);
        if (EndWhenBack && target == null) throw new ArgumentException("Say how the program reaches the device, or OpenVP can't see when it is back.");
        return this with
        {
            Device = Line(Device, MaxName, "the device's name", true)!, Title = Line(Title, MaxTitle, "a title", true)!, Why = Line(Why, MaxWhy, "the reason"), Actions = actions,
            HiddenSources = hidden, Switched = switched, Guidance = guidance, Kind = kind, Target = target, Source = Line(Source, 40, "the source") ?? "", SourceId = Line(SourceId, 40, "the source's id")
        };
    }
}

/// <summary>A workaround that is on.</summary>
public sealed record Workaround(string Id, int Slot, WorkaroundPlan Plan, string By, DateTimeOffset Started)
{
    /// <summary>When its end was last set: reminders fit the time from here.</summary>
    public DateTimeOffset? EndSet { get; init; }
    /// <summary>How many minutes before the end the last reminder was due; null when none went out for this end.</summary>
    public int? Reminded { get; init; }
}

/// <summary>A workaround with how it is doing, for a page or an assistant.</summary>
/// <param name="Text">"Running without the projector until 17:00." with the guidance and what isn't available.</param>
/// <param name="Notes">How it is doing: whether the program uses the stand-in, whether the device was seen again.</param>
/// <param name="Problems">What doesn't work as it was meant to. For whoever looks after the room; can name signals.</param>
public sealed record WorkaroundView(string Id, int Slot, string Title, string Device, string Text, string By, string? Why, DateTimeOffset Started, DateTimeOffset Until, bool EndsWhenBack,
    string? Guidance, IReadOnlyList<string> HiddenSources, IReadOnlyList<string> Does, IReadOnlyList<string> Notes, IReadOnlyList<string> Problems, string Source, string? SourceId)
{
    /// <summary>Somebody was reminded that it ends: what happens then, and what to do. Else null.</summary>
    public string? Ending { get; init; }
}

public enum WorkaroundRefusal { Locked, Busy, Taken, Answering, Failed }

/// <summary>Why a workaround wasn't started or ended, for a person.</summary>
public sealed class WorkaroundException(WorkaroundRefusal reason, string message) : Exception(message)
{
    public WorkaroundRefusal Reason { get; } = reason;
}
