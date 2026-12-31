using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core;
using OpenVP.Core.Learning;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// Simulators learned from traffic (docs/learned-simulators.md), for the Devices page and the MCP tool: finds the traffic and hands it to <see cref="SimLearner"/>.
/// Nothing is saved or attached here. A flight recorder capture needs Debug, as reading one does.
/// </summary>
public sealed class SimLearning(Processor processor, FlightRecorder flight)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static object Dto(TrafficLog l) => new { port = l.Target, kind = l.Kind, sent = l.Sent, received = l.Received };

    /// <summary>What there is to learn from: ports and addresses with traffic, and the captures that hold any.</summary>
    public object Sources(int slot)
    {
        var io = processor.Slot(slot).Io;
        io.Sockets.Watch(); // from now on sockets keep whole texts, while someone looks
        return new
        {
            ports = TrafficLog.Live(io).Select(Dto).ToList(),
            captures = Principal.Current?.Has(Perm.Debug) == false ? [] : flight.List(slot).Where(c => c.Counts.GetValueOrDefault(FlightKinds.Tx) > 0 && c.Counts.GetValueOrDefault(FlightKinds.Rx) > 0)
                .Select(c => (object)new { id = c.Id, reason = c.Reason, triggeredAt = c.TriggeredAt, sent = c.Counts[FlightKinds.Tx], received = c.Counts[FlightKinds.Rx] }).ToList()
        };
    }

    /// <summary>The traffic that is meant: a pasted log, a capture's, or what the slot holds now. Without a port the one with the most answers. Throws <see cref="ArgumentException"/>,
    /// <see cref="KeyNotFoundException"/> or <see cref="UnauthorizedAccessException"/>.</summary>
    public (TrafficLog Log, IReadOnlyList<TrafficLog> All) Find(int slot, string? port, string? captureId, string? log, string? kind)
    {
        if (!string.IsNullOrWhiteSpace(log))
        {
            if (!string.IsNullOrWhiteSpace(captureId)) throw new ArgumentException("Give a capture or a log, not both.");
            var k = string.IsNullOrWhiteSpace(kind) ? port?.Contains(':') == true ? "tcp" : "com" : kind.Trim().ToLowerInvariant();
            if (k is not ("com" or "tcp" or "udp")) throw new ArgumentException("kind is com, tcp or udp.");
            var pasted = TrafficLog.Parse(log, k, port?.Trim() ?? "");
            return (pasted, [pasted]);
        }
        IReadOnlyList<TrafficLog> all;
        if (!string.IsNullOrWhiteSpace(captureId))
        {
            if (Principal.Current is { } p && !p.Has(Perm.Debug)) throw new UnauthorizedAccessException("Reading a flight recorder capture needs the Debug permission, which you don't have.");
            all = TrafficLog.FromCapture(flight.Get(slot, captureId.Trim()) ?? throw new KeyNotFoundException(FlightEndpoints.NoCapture));
        }
        else
        {
            processor.Slot(slot).Io.Sockets.Watch();
            all = TrafficLog.Live(processor.Slot(slot).Io);
        }
        if (all.Count == 0) throw new ArgumentException("There is no device traffic to learn from there. Use the room for a while, switch the devices on and off, then try again.");
        if (string.IsNullOrWhiteSpace(port)) return (all.OrderByDescending(l => Math.Min(l.Sent, l.Received)).First(), all);
        var want = port.Trim();
        var found = all.Where(l => l.Target.Equals(want, StringComparison.OrdinalIgnoreCase) || l.Target.EndsWith("/" + want, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count == 1 ? (found[0], all) : throw new ArgumentException($"{(found.Count == 0 ? "There is no traffic of" : "More than one port is called")} {want}. There is: {string.Join(", ", all.Take(20).Select(l => l.Target))}.");
    }

    public object Learn(int slot, string? port, string? captureId, string? log, string? kind, string? name)
    {
        var (from, all) = Find(slot, port, captureId, log, kind);
        var r = SimLearner.Learn(from, new LearnOptions { Name = name });
        return new
        {
            port = from.Target, kind = from.Kind, ports = all.Select(Dto).ToList(), sent = r.Sent, received = r.Received, simulator = r.Simulator,
            rules = r.Rules.Select(x => new { match = x.Rule.Match, name = x.Rule.Name, confidence = x.Confidence, seen = x.Seen, agreed = x.Agreed, why = x.Why, examples = x.Examples, everySeconds = x.EverySeconds }).ToList(),
            heldBack = Score(r.HeldBack), heldBackNote = r.HeldBackNote, sentByItself = r.SentByItself, exchanges = r.Exchanges, hiddenPasswords = r.HiddenPasswords, notes = r.Notes,
            redirect = from.Kind != "com" && from.Target.Length > 0 ? from.Target : null
        };
    }

    public static object? Score(SimulatorTest? t) => t == null ? null : new { tested = t.Tested, right = t.Right, percent = t.Percent, otherValue = t.OtherValue, wrong = t.Wrong, silent = t.Silent, newCommands = t.New, misses = t.Misses };

    public static void Map(RouteGroupBuilder slotApi, SimLearning api)
    {
        slotApi.MapGet("/simulators/learn", (int n) => api.Sources(n));

        // {"port"?, "captureId"?, "log"?, "kind"?, "name"?}: a proposal. Saving it is POST /simulators, as for any other.
        slotApi.MapPost("/simulators/learn", (int n, JsonElement body) =>
        {
            static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
            try
            {
                if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
                string? Text(string k) => !body.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{k} must be text.");
                return Results.Json(api.Learn(n, Text("port"), Text("captureId"), Text("log"), Text("kind"), Text("name")), Json);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
        });
    }
}
