using System.Globalization;
using System.Net;
using System.Text;

namespace OpenVP.Core.Reach;

/// <summary><c>Fine</c>: it can be reached and nothing says it doesn't work.</summary>
public enum NetVerdict { LikelyNetwork, LikelyDevice, Unclear, Fine }

public enum PeerState { Up, Down, Unknown }

/// <summary>Another device of the slot in the same part of the network.</summary>
/// <param name="How">What says so.</param>
public sealed record NetPeer(string Name, string Address, PeerState State, string How);

/// <summary>What was seen, before anyone says what it means.</summary>
/// <param name="Address">The address that was looked at; null when a name couldn't be looked up.</param>
/// <param name="Silent">A watch says the device isn't answering the program.</param>
/// <param name="HeardSecondsAgo">When the program last heard from it.</param>
/// <param name="Connected">The program has a connection open to it, so none was tried beside it.</param>
/// <param name="Mac">Its hardware address when this computer knows it.</param>
/// <param name="NoNeighbour">It is in this computer's own network, and nobody answered when this computer asked who has the address.</param>
public sealed record NetFacts(string Kind, string Host, int Port, IPAddress? Address, LookupResult? Lookup, PingResult Ping, double PingMs, TcpResult Tcp, bool Silent, double? HeardSecondsAgo, bool Connected,
    IReadOnlyList<LocalNetwork> Networks, string? Mac, bool NoNeighbour, IReadOnlyList<NetPeer> Peers)
{
    /// <summary>The network of this computer the device is in, or null when it is reached through a router.</summary>
    public LocalNetwork? Own => Address == null ? null : Networks.FirstOrDefault(n => n.Contains(Address));
}

/// <param name="Text">The verdict in a sentence for anyone: no addresses.</param>
/// <param name="Advice">Who should do what, for anyone.</param>
/// <param name="Evidence">What it goes by, for whoever looks after the network: with addresses.</param>
public sealed record NetJudgement(NetVerdict Verdict, string Text, string Advice, IReadOnlyList<string> Evidence);

/// <summary>
/// Says whether a silent device is more likely a matter for IT or for whoever looks after the device (docs/network-check.md). Fixed rules on what one computer can
/// see; when that doesn't settle it, the verdict is <see cref="NetVerdict.Unclear"/>.
/// </summary>
public static class NetJudge
{
    public const double RecentSeconds = 60;

    private const string AskDevice = "Look at the device first: does it have power, is it on, and is its network cable in? After that, whoever looks after the device.";
    private const string AskIt = "Tell whoever looks after the network. The network check has a text for them.";
    private const string Both = "Check the device's power and network cable first. If they are fine, tell whoever looks after the network; the network check has a text for them.";

    public static NetJudgement Judge(NetFacts f)
    {
        var e = Evidence(f);
        NetJudgement Say(NetVerdict v, string text, string advice) => new(v, text, advice, e);
        int up = f.Peers.Count(p => p.State == PeerState.Up), down = f.Peers.Count(p => p.State == PeerState.Down);

        if (f.HeardSecondsAgo <= RecentSeconds && !f.Silent) return Say(NetVerdict.Fine, "The device is talking to the room's program, so the network works.", "Nothing to do for the network.");
        if (f.Networks.Count == 0) return Say(NetVerdict.LikelyNetwork, "The computer OpenVP runs on has no network connection.", "Check that computer's network cable first. Then " + char.ToLowerInvariant(AskIt[0]) + AskIt[1..]);
        if (f.Lookup == LookupResult.NoService) return Say(NetVerdict.LikelyNetwork, "The network's name service doesn't answer, so the device can't be found by its name.", AskIt);
        if (f.Lookup == LookupResult.NotFound) return Say(NetVerdict.Unclear, "The network doesn't know the name the program uses for this device. The name may have been removed, or it was never right.", "Ask IT whether the name exists. If it was changed, the program or a redirect has to change too.");
        if (f.Tcp == TcpResult.NoRoute || f.Ping == PingResult.NoRoute) return Say(NetVerdict.LikelyNetwork, "There is no way through the network to where the device is.", AskIt);
        if (f.HeardSecondsAgo <= RecentSeconds || f.Tcp == TcpResult.Open)
            return f.Silent ? Say(NetVerdict.LikelyDevice, "The network reaches the device, but the device doesn't answer the program as it should.", "Restart the device. If that doesn't help, whoever looks after it should look at its control settings.")
                : Say(NetVerdict.Fine, "The device can be reached now, and nothing points to the network.", "If it still doesn't do what it should, look at the device or the program.");
        if (f.Tcp == TcpResult.Refused)
            return Say(NetVerdict.LikelyDevice, "Something at the device's address answers, but it doesn't accept control connections.", "Look at the device's network control setting: it may be off, or on another port. Another device may also have got this address, or a firewall may refuse the connection.");
        if (f.Ping == PingResult.Reply)
        {
            if (f.Own != null) return Say(NetVerdict.LikelyDevice, "The network reaches the device, but its control connection doesn't answer.", "Restart the device. If that doesn't help, look at its network control setting.");
            return Say(NetVerdict.Unclear, "The device answers on the network, but not on its control connection. The device may be stuck, or a firewall between them blocks it.", "Restart the device. If that doesn't help, tell whoever looks after the network; the network check has a text for them.");
        }
        // Nothing at the address gives a sign of life. The others in the same place are what tells the two apart.
        if (up > 0 && down == 0) return Say(NetVerdict.LikelyDevice, $"Only this device can't be reached. {(up == 1 ? "Another device" : $"{up} other devices")} in the same part of the network can.", AskDevice + " If it was replaced or got another address, swap it in OpenVP. A fault of just its cable or network socket looks the same from here.");
        if (up == 0 && down >= 2) return Say(NetVerdict.LikelyNetwork, $"This device and {down} others in the same part of the network can't be reached.", "Check that the room has power: without it, this looks the same. If it has, " + char.ToLowerInvariant(AskIt[0]) + AskIt[1..]);
        if (up > 0) return Say(NetVerdict.Unclear, "Some devices in the same part of the network can be reached and others, this one too, can't.", Both);
        return Say(NetVerdict.Unclear, "The device can't be reached, and there is nothing to compare it with well enough to say why.", Both);
    }

    private static string Count(double seconds) => seconds < 90 ? $"{Math.Max(0, seconds):0} seconds" : seconds < 5400 ? $"{seconds / 60:0} minutes" : seconds < 172_800 ? $"{seconds / 3600:0} hours" : $"{seconds / 86_400:0} days";

    private static List<string> Evidence(NetFacts f)
    {
        var e = new List<string>();
        var ip = f.Address?.ToString() ?? f.Host;
        if (f.Lookup is { } l) e.Add(l switch { LookupResult.Found => $"The name {f.Host} is {ip}.", LookupResult.NotFound => $"The name {f.Host} isn't known (DNS).", _ => $"The name service (DNS) gave no answer for {f.Host}." });
        if (f.Networks.Count == 0) e.Add("This computer has no network address.");
        else if (f.Own is { } own) e.Add($"{ip} is in this computer's own network ({own}), so no router is between them.");
        else if (f.Address != null) e.Add($"{ip} is in another network than this computer ({string.Join(", ", f.Networks.Take(3))}), so a router is between them.");
        if (f.HeardSecondsAgo is { } h) e.Add($"The program last heard from it {Count(h)} ago.");
        if (f.Connected) e.Add("The program has a connection open to it, so no second one was tried.");
        if (f.Ping != PingResult.NotTried)
            e.Add(f.Ping switch
            {
                PingResult.Reply => $"It answers ping ({f.PingMs.ToString("0.#", CultureInfo.InvariantCulture)} ms).", PingResult.NoReply => "It doesn't answer ping. Some devices and networks never do.",
                PingResult.Unreachable => "Ping: the address is reported as unreachable.", PingResult.NoRoute => "Ping: there is no route to that network.", _ => "Ping can't be used on this computer."
            });
        if (f.Tcp != TcpResult.NotTried)
            e.Add($"TCP port {f.Port}: " + f.Tcp switch
            {
                TcpResult.Open => "accepts connections.", TcpResult.Refused => "the connection was refused.", TcpResult.TimedOut => "no answer at all.", TcpResult.HostUnreachable => "the address is reported as unreachable.",
                TcpResult.NoRoute => "there is no route to that network.", _ => "the connection failed."
            });
        else if (f.Kind == "udp") e.Add($"It is reached over UDP port {f.Port}, which can't be tested without sending the device something.");
        if (f.Mac != null) e.Add($"This computer knows a hardware address for it: {f.Mac}. It was on the network not long ago.");
        else if (f.NoNeighbour) e.Add("Nobody answered when this computer asked the network who has this address.");
        foreach (var p in f.Peers) e.Add($"{p.Name} ({p.Address}): {p.How}");
        if (f.Peers.Count == 0 && f.Address != null) e.Add("OpenVP knows of no other device of this room in the same part of the network.");
        return e;
    }

    /// <summary>A text for whoever looks after the network, with what they need and nothing else.</summary>
    public static string ForIt(string name, NetFacts f, NetJudgement j, DateTimeOffset time)
    {
        var from = (f.Own ?? f.Networks.FirstOrDefault())?.Address.ToString();
        var port = $"{f.Kind.ToUpperInvariant()} port {f.Port}";
        var to = f.Address == null || f.Address.ToString() == f.Host ? f.Host : $"{f.Host} ({f.Address})";
        var b = new StringBuilder();
        b.Append($"Room control: {(j.Verdict == NetVerdict.Fine ? "network check" : "can't reach")} “{name}”\n\n");
        b.Append($"From: the room control computer{(from == null ? "" : $", {from}")}\nTo: {to}, {port}\n");
        if (f.Mac != null) b.Append($"MAC address: {f.Mac}\n");
        if ((f.Own ?? f.Networks.FirstOrDefault())?.Gateway is { } gw) b.Append($"Gateway of the control computer: {gw}\n");
        b.Append($"Checked: {time.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)}\n\nWhat we saw:\n");
        foreach (var x in j.Evidence) b.Append($"- {x}\n");
        b.Append($"\nOur reading: {j.Text}\n");
        if (j.Verdict == NetVerdict.Fine) return b.ToString();
        b.Append("\nCould you check:\n");
        if (f.Lookup is LookupResult.NotFound or LookupResult.NoService) b.Append($"- that the name {f.Host} exists and can be looked up from the control computer\n");
        else
        {
            b.Append("- whether the device is seen on its switch port, and whether that port is up and in the right VLAN\n- whether the address is still the device's, and is reserved for it\n");
            b.Append(f.Own != null ? $"- whether anything on the switch keeps the two apart (client isolation, port security)\n" : $"- that {port} from {from ?? "the control computer"} to {f.Address} is allowed on the way\n");
        }
        return b.ToString();
    }
}
