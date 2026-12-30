using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core;
using OpenVP.Core.Presses;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Presses followed through the program (<see cref="PressFollower"/>): recorded live, or found in a flight recorder capture. Shared by REST and MCP.</summary>
public sealed class PressApi(Processor processor, FlightRecorder flight, RoomModels? rooms) : IDisposable
{
    public const string None = "There's no such press. Only the last recorded ones are kept, and only until OpenVP stops.";
    private readonly PressRecorder _recorder = new(processor, s => WiringOf(processor, rooms, s));

    public PressRecorder Recorder => _recorder;

    /// <summary>Two hex digits as an IP ID, or null for none. Throws ArgumentException.</summary>
    public static uint? IpId(string? text) => string.IsNullOrWhiteSpace(text) ? null
        : uint.TryParse(text.Trim(), System.Globalization.NumberStyles.HexNumber, null, out var ip) && ip is >= 3 and <= 0xFE ? ip : throw new ArgumentException("The IP ID is two hex digits, 03 to FE.");

    /// <summary>The presses in a capture, or null when there's no such capture.</summary>
    public IReadOnlyList<PressInfo>? InCapture(int slot, string? capture) =>
        flight.Get(slot, capture) is { } c ? PressFollower.List(c, Wiring(c)) : null;

    /// <summary>A press by its ID, recorded live or in a capture, or null.</summary>
    public PressTrace? Get(int slot, string? id)
    {
        if (id?.IndexOf('.') is not (>= 0 and var dot)) return _recorder.Get(slot, id);
        return flight.Get(slot, id[..dot]) is { } c ? PressFollower.Get(c, id, Wiring(c)) : null; // the store takes nothing but IDs it made
    }

    private PressWiring Wiring(FlightCapture c) => PressWiring.For(c, processor.Slot(c.Slot), s => WiringOf(processor, rooms, s));

    private static PressWiring WiringOf(Processor processor, RoomModels? rooms, ProgramSlot slot)
    {
        var labels = new Dictionary<(uint, JoinKey, bool), string>();
        try { foreach (var p in PanelUi.ForSlot(processor, slot.Number)) if (p.Project is { } sg && slot.FindPanelDevice(p.IpId) is { } d) Labels(sg, d.IpId, labels); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { /* numbers instead of labels */ }
        IReadOnlyList<RoomDevice> devices = [];
        try { devices = rooms?.Get(slot.Number)?.DeviceList.Where(d => d.Origin.Confirmed && d.Connection != null).ToList() ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return PressWiring.Of(slot, (ip, key, sent) => labels.GetValueOrDefault((ip, key, sent)), port =>
            devices.FirstOrDefault(d => d.Connection!.ComPort is { Length: > 0 } com && port.Equals(com, StringComparison.OrdinalIgnoreCase)
                || d.Connection.Socket is { Length: > 0 } socket && port.StartsWith("socket:", StringComparison.Ordinal) && port.EndsWith(" " + socket, StringComparison.OrdinalIgnoreCase))?.Name
            ?? (slot.Io.Ports.Find(port)?.Label is { Length: > 0 } l ? l : null));
    }

    private static void Labels(SgProject sg, uint ip, Dictionary<(uint, JoinKey, bool), string> to)
    {
        void Put(JoinKey key, bool sent, string label) { if (key.Join != 0 && label.Length > 0) to.TryAdd((ip, key, sent), label); }
        foreach (var c in PanelUi.Controls(sg))
        {
            var j = c.Joins;
            Put(PanelUi.Key(c, SigKind.Digital, j.Press), true, c.Label);
            Put(PanelUi.Key(c, SigKind.Analog, j.AnalogOut), true, c.Label);
            Put(PanelUi.Key(c, SigKind.Serial, j.SerialOut), true, c.Label);
            Put(PanelUi.Key(c, SigKind.Digital, j.Feedback), false, c.Label);
            Put(PanelUi.Key(c, SigKind.Analog, j.AnalogIn), false, c.Label);
            Put(PanelUi.Key(c, SigKind.Serial, j.SerialIn), false, c.Label);
        }
        foreach (var p in sg.Pages) Put(new JoinKey(SigKind.Digital, p.Join), false, $"{p.Kind} {p.Name}");
    }

    public void Dispose() => _recorder.Dispose();
}

/// <summary>
/// REST endpoints for followed presses, for flight.html. They follow the flight recorder's rules: a viewer sees whether one is being recorded and the list; the
/// steps hold device traffic, so recording and reading need <see cref="Perm.Debug"/>.
/// </summary>
internal static class PressEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static IResult Ok(object o) => Results.Json(o, Json);
    private static IResult Bad(string m) => Results.BadRequest(new { error = m });

    public static void Map(RouteGroupBuilder slotApi, PressApi presses, Action<HttpContext, string, string, int?> note, Func<HttpContext, string> who)
    {
        slotApi.MapGet("/presses", (int n) => Ok(presses.Recorder.Status(n)));

        slotApi.MapPost("/presses/record", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                if (body.ValueKind != JsonValueKind.Object) return Bad("Send a JSON object, {} for any panel.");
                string? ip = null;
                if (body.TryGetProperty("ipId", out var i) && i.ValueKind != JsonValueKind.Null) ip = i.ValueKind == JsonValueKind.String ? i.GetString() : throw new ArgumentException("ipId is text: two hex digits.");
                int Number(string name, int or) => !body.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? or
                    : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : throw new ArgumentException($"{name} is a whole number of seconds.");
                var st = presses.Recorder.Start(n, PressApi.IpId(ip), Number("waitSeconds", PressRecorder.DefaultWaitSeconds), Number("followSeconds", PressRecorder.DefaultFollowSeconds), Principal.Current?.Display ?? who(ctx));
                note(ctx, "press", $"Recording the next press in slot {n}", n);
                return Ok(st);
            }
            catch (ArgumentException e) { return Bad(e.Message); }
            catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
        });

        slotApi.MapDelete("/presses/record", (int n) => { presses.Recorder.Cancel(n); return Ok(presses.Recorder.Status(n)); });

        // format: json, text or mermaid. The text form has what was sent and received unless data=false; the diagram, made to be passed on, only with data=true.
        slotApi.MapGet("/presses/{id}", (int n, string id, HttpContext ctx, string? format, bool? data, bool? signals) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (presses.Get(n, id) is not { } t) return Results.NotFound(new { error = PressApi.None });
            return (format ?? "json").ToLowerInvariant() switch
            {
                "json" => Ok(t),
                "text" => Results.Text(PressText.Render(t, data ?? true, signals ?? false, 200_000), "text/plain; charset=utf-8"),
                "mermaid" => Results.Text(PressText.Mermaid(t, data ?? false), "text/plain; charset=utf-8"),
                _ => Bad("The format is json, text or mermaid.")
            };
        });

        slotApi.MapGet("/flight/{id}/presses", (int n, string id, HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return presses.InCapture(n, id) is { } list ? Ok(new { slot = n, capture = id, presses = list }) : Results.NotFound(new { error = FlightEndpoints.NoCapture });
        });
    }
}
