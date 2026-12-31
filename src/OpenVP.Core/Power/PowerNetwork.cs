using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Power;

/// <summary>
/// Sends a <see cref="PowerAction"/> over the network, and only to where an Admin allowed it: private addresses on the list in <c>data/power/allowed.json</c>. A name is
/// looked up when it is used, and the connection goes to the very address that was checked. No redirects, proxies or cookies; what comes back is never shown.
/// </summary>
public sealed class PowerNetwork
{
    public const int MaxEntries = 200;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private sealed class FileShape { public List<string>? Allowed { get; set; } }
    private sealed class NotAllowedException(string message) : Exception(message);

    private readonly string _file;
    private readonly object _gate = new();

    public PowerNetwork(string dataDirectory) => _file = Path.Combine(dataDirectory, "power", "allowed.json");

    /// <summary>Why an address is never used, or null. Replaced in tests, which have only this computer.</summary>
    public Func<IPAddress, string?> Never { get; set; } = WhyNever;

    public IReadOnlyList<string> Allowed { get { lock (_gate) return IntegrationFiles.Load<FileShape>(_file).Allowed ?? []; } }

    /// <summary>Replaces the list. Throws <see cref="ArgumentException"/> for an entry that can't be used.</summary>
    public IReadOnlyList<string> SetAllowed(IEnumerable<string?> entries)
    {
        var list = entries.Select(e => (e ?? "").Trim()).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count > MaxEntries) throw new ArgumentException($"At most {MaxEntries} addresses.");
        foreach (var e in list)
        {
            if (Parse(e) is not { } p) throw new ArgumentException($"“{(e.Length > 60 ? e[..60] + "…" : e)}” isn't an address. Enter an IP address (10.0.0.40), one with a port (10.0.0.40:80) or a network (10.0.0.0/24).");
            if (Never(p.Net.BaseAddress) is { } why) throw new ArgumentException($"{e}: {why}");
            if (p.Net.PrefixLength < (p.Net.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? 16 : 48)) throw new ArgumentException($"{e}: the network is too large. Use /16 or smaller.");
        }
        lock (_gate) IntegrationFiles.Save(_file, new FileShape { Allowed = list });
        return list;
    }

    private static (IPNetwork Net, int? Port)? Parse(string e)
    {
        if (e.Contains('/')) return IPNetwork.TryParse(e, out var net) ? (net, null) : null;
        if (!e.StartsWith('[') && IPAddress.TryParse(e, out var ip)) return e.Contains(':') || e.Count(c => c == '.') == 3 ? (new IPNetwork(ip, ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128), null) : null;
        return IPEndPoint.TryParse(e, out var ep) && ep.Port > 0 ? (new IPNetwork(ep.Address, ep.Address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128), ep.Port) : null;
    }

    /// <summary>Only private addresses, and never this computer: OpenVP trusts requests that come from it.</summary>
    public static string? WhyNever(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        // fd00:ec2::254 is private by its number, but it hands out a cloud computer's keys.
        if (OutgoingGuard.Refusal(ip, true) != null) return "only addresses of devices can be used, and this one is reserved for something else (a cloud computer's own data, or a link).";
        var b = ip.GetAddressBytes();
        var isPrivate = b.Length == 4 ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) : (b[0] & 0xFE) == 0xFC;
        if (!isPrivate) return "only addresses of a private network can be used (10.x, 172.16 to 172.31, 192.168.x or fc00::/7).";
        try
        {
            if (NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Any(a => a.Address.Equals(ip))) return "that is this computer.";
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { return "OpenVP can't tell whether that is this computer."; }
        return null;
    }

    private string? WhyNot(IPAddress ip, int port)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (Never(ip) is { } never) return $"{ip}: {never}";
        return Allowed.Select(Parse).Any(p => p is { } x && (x.Port == null || x.Port == port) && x.Net.BaseAddress.AddressFamily == ip.AddressFamily && x.Net.Contains(ip)) ? null
            : $"{ip} port {port} isn't on the list of allowed outlet addresses. An Admin can add it.";
    }

    /// <summary>The address to connect to. Throws when it isn't allowed; every address of a name has to be.</summary>
    private async Task<IPAddress> Resolve(string host, int port, CancellationToken cancel)
    {
        var all = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, cancel).ConfigureAwait(false);
        if (all.Length == 0) throw new NotAllowedException($"{host} has no address.");
        foreach (var a in all) if (WhyNot(a, port) is { } why) throw new NotAllowedException(why);
        return all[0];
    }

    /// <summary>Why an action couldn't be sent now, without sending anything; null when nothing is known to be in the way.</summary>
    public async Task<string?> WhyNotAsync(PowerAction a, CancellationToken cancel)
    {
        if (a.To is not { } to) return null;
        try { await Resolve(to.Host, to.Port, cancel).ConfigureAwait(false); return null; }
        catch (NotAllowedException e) { return e.Message; }
        catch (SocketException) { return $"The name {to.Host} can't be found."; }
    }

    private async Task<NetworkStream> Connect(string host, int port, CancellationToken cancel)
    {
        var ip = await Resolve(host, port, cancel).ConfigureAwait(false);
        var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await s.ConnectAsync(new IPEndPoint(ip, port), cancel).ConfigureAwait(false); return new NetworkStream(s, ownsSocket: true); }
        catch { s.Dispose(); throw; }
    }

    /// <summary>Sends an http or tcp action. Null when it was done, else why not: never with the password or with what the other end said.</summary>
    public async Task<string?> SendAsync(PowerAction a, string? username, string? password, bool anyCertificate, CancellationToken cancel)
    {
        if (a.To is not { } to) return "There is nothing to send.";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Limit);
        try { return a.Kind == PowerAction.Http ? await Request(a, username, password, anyCertificate, limit.Token).ConfigureAwait(false) : await Text(a, to, password, limit.Token).ConfigureAwait(false); }
        catch (Exception e)
        {
            for (var x = e; x != null; x = x.InnerException!) if (x is NotAllowedException no) return no.Message;
            return e is OperationCanceledException ? cancel.IsCancellationRequested ? "It was stopped." : $"{to.Host}:{to.Port} didn't answer within {Limit.TotalSeconds:0} seconds."
                : e is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } ? $"The certificate of {to.Host} can't be checked."
                : e is HttpRequestException or SocketException or IOException ? $"The connection to {to.Host}:{to.Port} failed." : $"The request to {to.Host}:{to.Port} couldn't be made.";
        }
    }

    private async Task<string?> Request(PowerAction a, string? username, string? password, bool anyCertificate, CancellationToken cancel)
    {
        var uri = new Uri(a.Url!.Replace(PowerAction.Password, Uri.EscapeDataString(password ?? "")));
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, MaxResponseHeadersLength = 64,
            ConnectCallback = async (c, t) => await Connect(c.DnsEndPoint.Host.Trim('[', ']'), c.DnsEndPoint.Port, t).ConfigureAwait(false)
        };
        if (username != null) handler.Credentials = new NetworkCredential(username, password ?? "");
        if (anyCertificate) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var req = new HttpRequestMessage(new HttpMethod(a.Method!), uri);
        if (a.Body != null)
        {
            // In JSON the password may need escaping, or it would end the text it stands in.
            var secret = a.ContentType!.Contains("json", StringComparison.OrdinalIgnoreCase) ? System.Text.Json.JsonEncodedText.Encode(password ?? "").ToString()
                : a.ContentType.Contains("urlencoded", StringComparison.OrdinalIgnoreCase) ? Uri.EscapeDataString(password ?? "") : password ?? "";
            req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(a.Body.Replace(PowerAction.Password, secret)));
            req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(a.ContentType);
        }
        if (a.Header != null)
        {
            var at = a.Header.IndexOf(':');
            if (!req.Headers.TryAddWithoutValidation(a.Header[..at], a.Header[(at + 1)..].Trim().Replace(PowerAction.Password, password ?? ""))) return $"The header {a.Header[..at]} can't be sent.";
        }
        using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        var code = (int)r.StatusCode;
        return code is >= 200 and < 300 ? null : code is 401 or 403 ? $"{uri.Host} refused the sign-in ({code})." : $"{uri.Host} answered with status {code}.";
    }

    private async Task<string?> Text(PowerAction a, (string Scheme, string Host, int Port) to, string? password, CancellationToken cancel)
    {
        await using var s = await Connect(to.Host, to.Port, cancel).ConfigureAwait(false);
        await s.WriteAsync(Encoding.Latin1.GetBytes(SimText.Unescape(a.Text!).Replace(PowerAction.Password, password ?? "")), cancel).ConfigureAwait(false);
        var want = a.Expect == null ? null : SimText.Unescape(a.Expect);
        var got = new StringBuilder();
        var buffer = new byte[1024];
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        wait.CancelAfter(want == null ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromSeconds(5)); // closing at once could lose the text on its way
        try
        {
            while (await s.ReadAsync(buffer, wait.Token).ConfigureAwait(false) is > 0 and var n)
            {
                if (want == null) continue;
                got.Append(Encoding.Latin1.GetString(buffer, 0, n));
                if (got.ToString().Contains(want, StringComparison.OrdinalIgnoreCase)) return null;
                if (got.Length > 65536) break;
            }
        }
        catch (Exception e) when ((e is OperationCanceledException && !cancel.IsCancellationRequested) || (e is IOException && want == null)) { }
        return want == null ? null : $"{to.Host}:{to.Port} didn't give the expected answer.";
    }
}
