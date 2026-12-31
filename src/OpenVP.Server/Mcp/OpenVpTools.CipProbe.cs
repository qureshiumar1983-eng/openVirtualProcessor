using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core.Security;
using OpenVP.Panels;

namespace OpenVP.Server.Mcp;

/// <summary>
/// The CIP device probe over MCP (Labs: <c>cip-device-probe</c>): connect out to a real Crestron processor as a device at an IP ID, read
/// the joins its program sends that device, and answer with feedback joins, to map a device's join layout. The same
/// <see cref="CipProbeManager"/> and the same Admin permission as the <c>/api/cip-probes</c> endpoints in <see cref="CommunityEndpoints"/>.
/// </summary>
public sealed partial class OpenVpTools
{
    private CipProbeManager Probes(bool needOn)
    {
        var m = bridge.CipProbes ?? throw new McpException("The CIP device probe isn't available on this OpenVP.");
        if (needOn && !m.Enabled)
            throw new McpException("The CIP device probe is switched off in Labs. Ask the user to switch on \"CIP device probe\" on the Labs page of the OpenVP web console (an Admin can); you can't switch it on yourself.");
        return m;
    }

    [McpServerTool(Name = "list_cip_probes", Title = "List CIP device probes", ReadOnly = true, Idempotent = true)]
    [Description("Lists the CIP device probes: connections OpenVP made OUT to a real Crestron processor (CP4, RMC4, ...), signed on as a device at an IP ID, to record how the processor's program drives that device. Each has an id, the processor, the IP ID, a state (connecting, registered, refused, ended, failed), how many records it holds and how many distinct command joins the processor has sent. Also says whether the Labs switch is on. Needs Admin.")]
    public object ListCipProbes()
    {
        bridge.Require(Perm.Admin);
        var m = Probes(needOn: false);
        return new { labsOn = m.Enabled, maxProbes = CipProbeManager.MaxProbes, probes = m.List() };
    }

    [McpServerTool(Name = "start_cip_probe", Title = "Start a CIP device probe", Destructive = true)]
    [Description("Connects OUT to a real Crestron processor over plain CIP (TCP 41794) and signs on as a device at an IP ID, as a real device such as a DM-NVX would. A program on that processor that declares a device at that IP ID then drives it: read_cip_probe shows every join it sends (the device's command joins) and send_cip_probe_join answers with feedback joins. Use it to map a device's join layout: change one thing in the program (or on its panel), read what arrived. The sign-on is provisional; frames OpenVP doesn't understand are recorded raw (hex) and are the clues to the device handshake. Waits up to waitSeconds for the processor to answer the sign-on and returns the probe either way. The processor must be unsecured (no secure CIP). Use a test program: feedback you send reaches the real program. Needs Admin and the Labs switch \"CIP device probe\".")]
    public async Task<object> StartCipProbe(
        [Description("The processor's address (host name or IP).")] string host,
        [Description("The IP ID to sign on as, hex as in the program, e.g. 11 or 0x11 (03-FE).")] string ipId,
        [Description("The CIP port (default 41794, plain CIP).")] int port = 41794,
        [Description("Which sign-on frame to send: long (frame 0x01, default) or short (frame 0x0A). Try the other if the processor doesn't answer.")] string signOn = "long",
        [Description("How long to wait for the processor's answer, in seconds (default 5, at most 30).")] double waitSeconds = 5)
    {
        bridge.Require(Perm.Admin);
        var m = Probes(needOn: true);
        if (!CipProbeManager.TryIpId(ipId, out var id)) throw new McpException("The IP ID must be hex 03-FE, as in the program (for example 11).");
        var form = (signOn ?? "long").Trim().ToLowerInvariant();
        if (form is not ("long" or "short")) throw new McpException("signOn is long or short.");
        var who = bridge.Who(http.HttpContext);
        try
        {
            var p = await m.StartAsync(host, port, id, form == "long", who, TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 0, 30)));
            bridge.Note?.Invoke("cip.probe", $"Started CIP device probe {p.Id}: signed on to {p.Host}:{p.Port} as IP ID {p.IpId} ({p.State}) (MCP)", null);
            return new
            {
                probe = p,
                hint = p.State switch
                {
                    "registered" => "The processor accepted the sign-on. Make the program drive the device, then read_cip_probe (pass next back as since).",
                    "connecting" => "Connected but the processor hasn't accepted the sign-on yet. read_cip_probe shows its log and any unknown frames; try signOn short if nothing arrives.",
                    "refused" => "The processor refused the sign-on: check a device is declared at that IP ID in the running program, or try the other signOn form.",
                    _ => "The probe isn't connected: see 'ended'. Check the address and port, and that the processor isn't in secured mode.",
                }
            };
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
    }

    [McpServerTool(Name = "read_cip_probe", Title = "Read a CIP device probe's records", ReadOnly = true)]
    [Description("Reads what a CIP device probe recorded, oldest first: each join the processor sent the device (direction from-processor, with join like d3/a2/s1/so5.d1, or c04.s1 for a join of one of the device's components, and its value), each feedback join sent back (to-processor), and frames OpenVP didn't recognise (hex). Also returns commandJoins (every join the processor has driven, with its latest value: the device's command surface so far) and the probe's log (handshake steps, unknown frames). Pass 'next' back as since to read only newer records. Needs Admin.")]
    public object ReadCipProbe(
        [Description("The probe's id (list_cip_probes).")] string id,
        [Description("Only records after this sequence number (the 'next' of the previous read); 0 for all.")] long since = 0,
        [Description("At most this many records (default 200, at most 5000).")] int max = 200)
    {
        bridge.Require(Perm.Admin);
        var m = Probes(needOn: false);
        return m.Records((id ?? "").Trim(), Math.Max(0, since), max) ?? throw new McpException($"There is no probe \"{id}\". See list_cip_probes.");
    }

    [McpServerTool(Name = "send_cip_probe_join", Title = "Send a feedback join from a CIP device probe", Destructive = true)]
    [Description("Sends one feedback join from the probe to the processor, as the real device would (device to processor): a digital (true/false), analog (0-65535) or serial (text) join, optionally on a smart object or on one of the device's components (component path as the probe records it, e.g. c06 or c12.c01). Use it to find which join drives which feedback property in the program. It reaches the real program on the processor, so use a test program. Needs Admin and the Labs switch on.")]
    public async Task<object> SendCipProbeJoin(
        [Description("The probe's id (list_cip_probes).")] string id,
        [Description("The join: its number with kind given, or the short form d3, a2, s1, so5.d1 or c06.a21.")] string join,
        [Description("The value: true/false (or 1/0) for digital, 0-65535 for analog, text for serial.")] string value,
        [Description("digital, analog or serial; leave out when join is in the short form.")] string? kind = null,
        [Description("The smart object ID; leave out (or 0) for the device's own joins.")] uint smartObject = 0,
        [Description("A component path (c04, c12.c01, x3E8) for a join of one of the device's components; leave out for the device's own joins.")] string? component = null)
    {
        bridge.Require(Perm.Admin);
        var m = Probes(needOn: true);
        if (!CipProbeManager.TryJoin(kind, join, smartObject == 0 ? null : smartObject.ToString(System.Globalization.CultureInfo.InvariantCulture), out var key, out var err, component))
            throw new McpException(err!);
        if (!CipProbeManager.TryValue(key.Kind, value, out var v, out err)) throw new McpException(err!);
        try { await m.SendJoin((id ?? "").Trim(), key, v); }
        catch (KeyNotFoundException e) { throw new McpException(e.Message + " See list_cip_probes."); }
        catch (InvalidOperationException e) { throw new McpException(e.Message); }
        return new { sent = key.ToString(), value = v };
    }

    [McpServerTool(Name = "stop_cip_probe", Title = "Stop and remove a CIP device probe", Destructive = true)]
    [Description("Disconnects a CIP device probe from the processor and removes it with its records. Read what you need first (read_cip_probe). Needs Admin.")]
    public object StopCipProbe([Description("The probe's id (list_cip_probes).")] string id)
    {
        bridge.Require(Perm.Admin);
        var m = Probes(needOn: false);
        var p = m.Get((id ?? "").Trim());
        if (p == null || !m.Remove(p.Id)) throw new McpException($"There is no probe \"{id}\". See list_cip_probes.");
        bridge.Note?.Invoke("cip.probe", $"Stopped and removed CIP device probe {p.Id} ({p.Host}:{p.Port}, IP ID {p.IpId}, {p.Records} records) (MCP)", null);
        return new { removed = p.Id, records = p.Records };
    }
}
