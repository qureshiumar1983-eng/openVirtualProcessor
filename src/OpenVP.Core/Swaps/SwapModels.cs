namespace OpenVP.Core.Swaps;

/// <summary>Something the program reaches: a network address, a COM port, or an IP ID a panel connects with.</summary>
/// <param name="Kind"><c>tcp</c>, <c>udp</c>, <c>com</c> or <c>ipid</c>.</param>
/// <param name="Target">As the program names it: <c>host:port</c>, a COM port's path, or an IP ID in hex.</param>
/// <param name="Name">What people call it.</param>
/// <param name="GoesTo">Where OpenVP sends it now when that is somewhere else, or null.</param>
/// <param name="State">What is known about whether it answers, in a few words.</param>
/// <param name="WhyNot">Why OpenVP can't point the program at another device here, or null. Says what to do instead.</param>
/// <param name="Also">Other addresses on the same host that the program uses. They move along.</param>
/// <param name="Answered">Something has come back from it, so watching it makes sense.</param>
public sealed record SwapDevice(string Kind, string Target, string Name, string? RoomDevice, string? Maker, string? Model, string? GoesTo, string State, string? WhyNot,
    IReadOnlyList<string> Also, bool Answered, bool Watched);

/// <param name="To">The new address (<c>host</c> or <c>host:port</c>), or the IP ID the new panel connects with.</param>
/// <param name="Maker">The new device's maker and model for the room model; null leaves them.</param>
/// <param name="Watch">Watch the device for not answering, when nothing does yet.</param>
public sealed record SwapRequest(string Kind, string Target, string? To, string? Name = null, string? Maker = null, string? Model = null, bool Watch = false);

/// <summary>What a swap would do. Nothing was done, and no device was asked anything.</summary>
/// <param name="To">The new address in full, or null when none was given yet.</param>
/// <param name="Steps">What OpenVP changes.</param>
/// <param name="Notes">What to know or do besides.</param>
/// <param name="ProgramChange">Why the program (or a setting outside OpenVP) has to change as well, or instead. Empty when nothing is known that needs it.</param>
/// <param name="Possible">Whether OpenVP can do its part.</param>
public sealed record SwapPlan(SwapDevice Device, string? To, bool Possible, IReadOnlyList<string> Steps, IReadOnlyList<string> Notes, IReadOnlyList<string> ProgramChange);

/// <summary>A device found on the network that could be the new one.</summary>
/// <param name="Ports">Ports that accepted a connection when the network was searched.</param>
public sealed record FoundDevice(string Address, string? Name = null, string? Model = null, string? Mac = null, IReadOnlyList<int>? Ports = null);

/// <param name="To">What to give as <see cref="SwapRequest.To"/>.</param>
/// <param name="Why">What speaks for it.</param>
public sealed record SwapCandidate(string To, string? Name, string? Model, string? Mac, IReadOnlyList<string> Why);

/// <summary>One redirect a swap made or changed.</summary>
/// <param name="Before">The redirect as it was, or null when it is new.</param>
public sealed record SwapRedirect(string Id, string From, string To, RedirectEntry? Before);

/// <summary>A swap that was done, with what it takes to undo it.</summary>
public sealed record DeviceSwap(string Id, string Kind, string Target, string To, string Name, string By, DateTimeOffset At)
{
    public IReadOnlyList<SwapRedirect> Redirects { get; init; } = [];
    /// <summary>The IP ID it answered at before (<c>ipid</c>).</summary>
    public string? PublicBefore { get; init; }
    public string? RoomDevice { get; init; }
    public string? Maker { get; init; }
    public string? Model { get; init; }
    public string? MakerBefore { get; init; }
    public string? ModelBefore { get; init; }
    /// <summary>The watch the swap added.</summary>
    public string? WatchId { get; init; }
    /// <summary>When something at the new address was first seen to answer the program.</summary>
    public DateTimeOffset? AnsweredAt { get; init; }
    public string? UndoneBy { get; init; }
    public DateTimeOffset? UndoneAt { get; init; }
}

/// <summary>Whether the program talks to the new device.</summary>
/// <param name="State"><c>answering</c>, <c>connected</c>, <c>silent</c>, <c>no-connection</c>, <c>hung-up</c>, <c>waiting</c>, <c>not-followed</c>, <c>stopped</c>, <c>changed</c> (somebody changed the redirect since) or <c>undone</c>.</param>
/// <param name="Advice">What to do now, or null.</param>
public sealed record SwapCheck(string State, string Text, string? Advice);

/// <param name="WhyNotUndo">Why it can't be undone here, or null.</param>
public sealed record SwapView(DeviceSwap Swap, SwapCheck Check, string? WhyNotUndo, IReadOnlyList<string> Notes);

public enum SwapRefusal { Locked, Busy, Conflict, Failed }

/// <summary>A swap or undo that can't be done now. Nothing was changed; the message is for a person.</summary>
public sealed class SwapException(SwapRefusal reason, string message) : Exception(message)
{
    public SwapRefusal Reason { get; } = reason;
}
