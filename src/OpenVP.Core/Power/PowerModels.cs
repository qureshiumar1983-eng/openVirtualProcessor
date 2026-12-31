using System.Text.Json.Serialization;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Power;

/// <summary>
/// One thing to send or set so that an outlet or network port switches: an HTTP request, a text over TCP, or a signal of the room's program. The integrator types in
/// what the outlet's manual says; OpenVP knows no makers. Where the password belongs it says <c>{password}</c>.
/// </summary>
public sealed record PowerAction
{
    public const string Http = "http", Tcp = "tcp", Signal = "signal", Password = "{password}", Pulse = "pulse";
    public static readonly IReadOnlyList<string> Kinds = [Http, Tcp, Signal];
    public static readonly IReadOnlyList<string> Methods = ["GET", "POST", "PUT", "PATCH"];

    public string Kind { get; init; } = Http;
    public string? Method { get; init; }
    public string? Url { get; init; }
    public string? ContentType { get; init; }
    public string? Body { get; init; }
    /// <summary>http: one more header, "Name: value".</summary>
    public string? Header { get; init; }
    /// <summary>tcp: host:port.</summary>
    public string? Address { get; init; }
    /// <summary>tcp: what to send, with \r, \n and \x1B for what can't be typed.</summary>
    public string? Text { get; init; }
    /// <summary>tcp: what the answer has to contain. Without it, sending counts as done.</summary>
    public string? Expect { get; init; }
    /// <summary>signal: a control's id or label, or a signal's name, of the program in the slot.</summary>
    [JsonPropertyName("signal")] public string? Control { get; init; }
    /// <summary>signal: the value, or <see cref="Pulse"/>.</summary>
    public string? Value { get; init; }

    [JsonIgnore] internal bool UsesPassword => new[] { Url, Body, Header, Text }.Any(t => t?.Contains(Password, StringComparison.Ordinal) == true);

    /// <summary>Where it goes, as scheme, host and port: what a saved password belongs to. Null for a signal.</summary>
    [JsonIgnore]
    internal (string Scheme, string Host, int Port)? To => Kind switch
    {
        Http => Uri.TryCreate(Url?.Replace(Password, "x"), UriKind.Absolute, out var u) ? (u.Scheme, u.IdnHost.Trim('[', ']').ToLowerInvariant(), u.Port) : null,
        Tcp => Split(Address) is { } a ? ("tcp", a.Host, a.Port) : null,
        _ => null
    };

    private static (string Host, int Port)? Split(string? address)
    {
        if (!Uri.TryCreate("tcp://" + address?.Trim(), UriKind.Absolute, out var u) || u.Port is < 1 or > 65535 || u.Host.Length == 0 || u.UserInfo.Length > 0 || u.AbsolutePath.Length > 1 || u.Query.Length + u.Fragment.Length > 0) return null;
        return (u.IdnHost.Trim('[', ']').ToLowerInvariant(), u.Port);
    }

    /// <summary>Tidied, with only what its kind uses. Throws <see cref="ArgumentException"/>.</summary>
    /// <param name="what">"off" or "on", for the messages.</param>
    internal PowerAction Checked(string what)
    {
        static string? T(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        ArgumentException Bad(string text) => new($"Switching {what}: {text}");
        foreach (var t in new[] { Url, ContentType, Body, Header, Address, Text, Expect, Control, Value }) if (t is { Length: > 4000 }) throw Bad("a text is longer than 4000 characters.");
        switch (T(Kind)?.ToLowerInvariant())
        {
            case Http:
            {
                var url = T(Url) ?? throw Bad("enter the address of the HTTP request.");
                if (!Uri.TryCreate(url.Replace(Password, "x"), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) throw Bad("the address must start with http:// or https://.");
                var authority = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..].Split('/', '?', '#')[0];
                if (u.UserInfo.Length > 0 || authority.Contains('@') || authority.Contains('{')) throw Bad("don't put a name or password before the host. Use the user name and password boxes.");
                foreach (var pair in u.Query.TrimStart('?').Split('&'))
                    if (pair.IndexOf('=') is > 0 and var i && SecretWords.IsName(Uri.UnescapeDataString(pair[..i])) && pair[(i + 1)..] is { Length: > 0 } and not "x")
                        throw Bad($"don't type a password into the address. Put it in the password box and write {Password} in its place.");
                var method = T(Method)?.ToUpperInvariant() ?? "GET";
                if (!Methods.Contains(method)) throw Bad($"the method is one of {string.Join(", ", Methods)}.");
                var header = T(Header);
                if (header != null)
                {
                    var at = header.IndexOf(':');
                    if (at < 1 || header.Any(char.IsControl) || !header[..at].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw Bad("a header is one line: Name: value.");
                    var name = header[..at];
                    if (name.ToLowerInvariant() is "host" or "content-length" or "transfer-encoding" or "connection") throw Bad($"the header {name} can't be set.");
                    if ((SecretWords.IsName(name) || name.Contains("auth", StringComparison.OrdinalIgnoreCase) || name.Contains("key", StringComparison.OrdinalIgnoreCase) || name.Equals("cookie", StringComparison.OrdinalIgnoreCase))
                        && !header.Contains(Password, StringComparison.Ordinal)) throw Bad($"the header {name} is a secret. Put it in the password box and write {Password} in its place.");
                }
                var body = method == "GET" || string.IsNullOrEmpty(Body) ? null : Body;
                var type = body == null ? null : T(ContentType) ?? "text/plain";
                if (type != null && !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(type, out _)) throw Bad("the content type looks like application/json.");
                return new PowerAction { Kind = Http, Method = method, Url = url, Header = header, Body = body, ContentType = type };
            }
            case Tcp:
                if (Split(Address) == null) throw Bad("enter the address as host:port, for example 192.168.1.40:23.");
                if (string.IsNullOrEmpty(Text)) throw Bad("enter the text to send.");
                return new PowerAction { Kind = Tcp, Address = Address!.Trim(), Text = Text, Expect = string.IsNullOrEmpty(Expect) ? null : Expect };
            case Signal:
                if (T(Control) is not { Length: <= 300 } control) throw Bad("enter the control or signal of the program.");
                if (T(Value) == null) throw Bad($"enter the value to set, or {Pulse}.");
                return new PowerAction { Kind = Signal, Control = control, Value = Value!.Trim() };
            default: throw Bad($"the kind is one of {string.Join(", ", Kinds)}.");
        }
    }
}

/// <summary>A device whose power OpenVP can take away and give back, written down and approved by whoever looks after the room.</summary>
/// <param name="Watch">The watched device (<see cref="DeviceWatches"/>) that tells whether it is back: its id or name. Null: the one with this device's name.</param>
/// <param name="On">Null when the outlet turns the power back on by itself after <paramref name="Off"/> (a "reboot" command).</param>
/// <param name="OffSeconds">How long it stays without power.</param>
/// <param name="CheckSeconds">How long it may take to answer again.</param>
/// <param name="DoNotCycle">Never switch it off, whoever asks.</param>
/// <param name="Caution">What to think of before doing it, shown with the question.</param>
/// <param name="Username">For an HTTP sign-in (basic or digest) with the saved password.</param>
/// <param name="AnyCertificate">https: accept a certificate that can't be checked, as many outlets have.</param>
public sealed record PowerDevice(string Id, string Device, PowerAction Off, PowerAction? On = null, string? Watch = null, int OffSeconds = 15, int CheckSeconds = 180, int MaxPerDay = 3,
    bool DoNotCycle = false, string? Caution = null, string? Username = null, bool AnyCertificate = false)
{
    public const int MaxName = 80, ShortestOff = 3, LongestOff = 600, LongestCheck = 900, HardMaxPerDay = 10;
    public string? ApprovedBy { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    /// <summary>It came with an import, and nobody here has approved it yet.</summary>
    public bool? Imported { get; init; }

    [JsonIgnore] internal bool NeedsPassword => Username != null || Off.UsesPassword || On?.UsesPassword == true;
    /// <summary>Everywhere the password may be sent. A saved password is only used for the same places.</summary>
    [JsonIgnore] internal string Destinations => string.Join(" ", new[] { Off.To, On?.To }.OfType<(string S, string H, int P)>().Select(t => $"{t.S}://{t.H}:{t.P}").Distinct().Order(StringComparer.Ordinal));

    internal PowerDevice Checked()
    {
        static string? Line(string? s, int max, string what)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max && !s.Any(char.IsControl) ? s : throw new ArgumentException($"{what} can be at most {max} characters on one line.");
        }
        var name = Line(Device, MaxName, "The device's name") ?? throw new ArgumentException("Give the device a name.");
        if (Off == null) throw new ArgumentException("Say how the power is switched off.");
        if (OffSeconds is < ShortestOff or > LongestOff) throw new ArgumentException($"The time without power must be {ShortestOff} to {LongestOff} seconds.");
        if (CheckSeconds is < 0 or > LongestCheck) throw new ArgumentException($"The time to answer again must be 0 to {LongestCheck} seconds.");
        if (MaxPerDay is < 1 or > HardMaxPerDay) throw new ArgumentException($"At most 1 to {HardMaxPerDay} times a day.");
        return this with
        {
            Device = name, Off = Off.Checked("off"), On = On?.Checked("on"), Watch = Line(Watch, 200, "The watched device"), Caution = Line(Caution, 300, "The caution"), Username = Line(Username, 200, "The user name")
        };
    }
}

/// <summary>One time the power of a device was taken away and given back.</summary>
/// <param name="Phase"><c>off</c> (about to be switched off, or being), <c>waiting</c>, <c>on</c> (being switched on), <c>checking</c> or <c>done</c>.</param>
/// <param name="Result"><c>back</c> (it answers again), <c>unknown</c> (power is back, nothing can tell about the device), <c>not-back</c> or <c>failed</c>; null while it runs.</param>
/// <param name="Owed">Switching it on hasn't worked yet, so it may be without power.</param>
public sealed record PowerRun(string Id, int Slot, string DeviceId, string Device, string By, bool Automatic, DateTimeOffset Started, string Phase, bool Owed = false, DateTimeOffset? Ended = null, string? Result = null, string? Text = null)
{
    public const string Back = "back", Unknown = "unknown", NotBack = "not-back", Failed = "failed";
    [JsonIgnore] public bool Running => Ended == null;
}

public enum PowerRefusal { NotFound, NotAllowed, Locked, Busy, InUse, Limit, NotReady }

/// <summary>The power isn't switched. The message says why, for the person who asked.</summary>
public sealed class PowerException(PowerRefusal reason, string message) : Exception(message) { public PowerRefusal Reason { get; } = reason; }
