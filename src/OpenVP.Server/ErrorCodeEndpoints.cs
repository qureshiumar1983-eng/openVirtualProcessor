using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// REST endpoints for device error replies in plain words: the decoder tables every slot can use, the ports and addresses of a slot that are
/// decoded, and the faults those devices reported. The work is in <c>OpenVP.Core.ErrorCodes</c>; OpenVP only listens, so nothing here reaches a device.
/// </summary>
public static class ErrorCodeEndpoints
{
    private const int MaxBody = 2 * 1024 * 1024;

    private static IResult Ok(object? o) => Results.Json(o, ErrorTableFormat.Json);
    private static IResult Bad(string m) => Results.BadRequest(new { error = m });
    private static IResult Missing(string m) => Results.NotFound(new { error = m });
    private const string NoTable = "There's no such error table.", NoDevice = "There's no such device in this slot.";

    // ------------------------------------------------------------------ shared with the MCP tools

    public static object TableRow(ErrorTable t) => new
    {
        id = t.Id, name = t.Name, deviceKind = t.DeviceKind, maker = t.Maker, model = t.Model, notes = t.Notes, rules = t.Rules.Count, builtIn = ErrorTableStore.IsBuiltIn(t.Id)
    };

    /// <summary>One word for how a decoded device is. There is no "healthy": the device only told what it was asked.</summary>
    public static string Status(FaultDeviceView v) => !v.Link.Enabled ? "off" : v.TableName == null ? "noTable" : v.Active.Count > 0 ? "faults" : v.Replies == 0 ? "nothingReceived" : "noKnownError";

    public static object DeviceDto(FaultDeviceView v) => new
    {
        slot = v.Slot, id = v.Link.Id, name = v.Link.Name, kind = v.Link.Kind, target = v.Link.Target, enabled = v.Link.Enabled, tableId = v.Link.TableId, table = v.TableName,
        terminators = v.Link.Terminators, status = Status(v), problem = v.Problem, faults = v.Active, simulated = v.Simulated, lastReply = v.LastReply,
        replies = v.Replies, dropped = v.Dropped, skipped = v.Skipped, notKept = v.NotKept
    };

    /// <summary>The COM ports and client addresses the program uses now, to choose from.</summary>
    private static object Targets(SlotIo io) => io.Ports.All.Select(p => new { kind = "com", target = p.Key, label = p.Label })
        .Concat(io.Sockets.All.Where(s => s.Remote.Length > 0 && (s.Role == "client" || s.Protocol == "udp")).Select(s => new { kind = s.Protocol, target = s.Remote, label = s.Kind }).DistinctBy(x => (x.kind, x.target)).Take(100));

    /// <summary>Tries text with a saved or a pasted table. Throws <see cref="ArgumentException"/> with a message for people.</summary>
    public static ErrorTryResult Try(ErrorTableStore tables, string? tableId, ErrorTable? table, string? text, IReadOnlyList<string>? terminators)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Give the text the device sent.");
        if (table == null)
        {
            if (string.IsNullOrWhiteSpace(tableId)) throw new ArgumentException("Choose an error table.");
            table = tables.Get(tableId.Trim().ToLowerInvariant()) ?? throw new ArgumentException(NoTable);
        }
        if (terminators != null && (terminators.Count > ErrorTableFormat.MaxTerminators || terminators.Any(t => t == null || SimText.Unescape(t).Length is 0 or > 8)))
            throw new ArgumentException($"At most {ErrorTableFormat.MaxTerminators} terminators of 1 to 8 characters.");
        return ErrorDecoder.Try(table, text, terminators);
    }

    // ------------------------------------------------------------------ endpoints

    private sealed record TryBody(string? TableId, ErrorTable? Table, string? Text, List<string>? Terminators);
    private sealed record ClearBody(string? Code);

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, ErrorTableStore tables, DeviceFaultEngine faults, Action<HttpContext, string, string, int?> note)
    {
        // Runs a handler on the raw body, and turns the engine's messages into answers.
        static async Task<IResult> WithBody(HttpContext ctx, Func<string, IResult> run)
        {
            var bytes = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int n; (n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0;)
            {
                if (bytes.Length + n > MaxBody) return Results.Json(new { error = "That is too big (at most 2 MB)." }, statusCode: 413);
                bytes.Write(buffer, 0, n);
            }
            return Guard(() => run(Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length)));
        }
        static IResult Guard(Func<IResult> run)
        {
            try { return run(); }
            catch (JsonException) { return Bad("That isn't the JSON expected here."); }
            catch (ArgumentException e) { return Bad(e.Message); }
            catch (InvalidOperationException e) { return Results.Json(new { error = e.Message }, statusCode: 500); }
        }
        static T Read<T>(string body) where T : class => JsonSerializer.Deserialize<T>(body, ErrorTableFormat.Json) ?? throw new ArgumentException("Send a JSON object.");
        object Saved(ErrorTable t) => new { table = t, warnings = ErrorTableFormat.Check(t).Warnings };

        // ---------------------------------------------------------------- tables
        // The return type is spelled out where only the HttpContext is asked for: without it MapPost takes the lambda for a RequestDelegate and drops the answer.
        app.MapGet("/api/error-tables", () =>
        {
            var me = Principal.Current;
            return Ok(new { tables = tables.All.Select(TableRow), problems = me?.IsAdmin ?? true ? tables.Problems : null });
        });
        app.MapGet("/api/error-tables/{id}", (string id) => tables.Get(id) is { } t ? Ok(t) : Missing(NoTable));
        app.MapPost("/api/error-tables/check", Task<IResult> (HttpContext ctx) => WithBody(ctx, body =>
        {
            var c = ErrorTableFormat.Check(ErrorTableFormat.Parse(body));
            return Ok(new { errors = c.Errors, warnings = c.Warnings });
        }));
        app.MapPost("/api/error-tables/try", Task<IResult> (HttpContext ctx) => WithBody(ctx, body =>
        {
            var b = Read<TryBody>(body);
            return Ok(Try(tables, b.TableId, b.Table, b.Text, b.Terminators));
        }));
        app.MapPost("/api/error-tables", Task<IResult> (HttpContext ctx) => WithBody(ctx, body =>
        {
            var t = ErrorTableFormat.Parse(body);
            if (t.Id.Length > 0 && tables.Get(t.Id) is { } same) return Results.Conflict(new { error = $"“{same.Name}” already has the id {t.Id}. Change that one, or leave the id out." });
            t = tables.Save(t);
            note(ctx, "errortable.add", $"Added the error table “{t.Name}”", null);
            return Ok(Saved(t));
        }));
        app.MapPut("/api/error-tables/{id}", (HttpContext ctx, string id) => WithBody(ctx, body =>
        {
            if (tables.Get(id) == null) return Missing(NoTable);
            var t = tables.Save(ErrorTableFormat.Parse(body) with { Id = id });
            note(ctx, "errortable.edit", $"Changed the error table “{t.Name}”", null);
            return Ok(Saved(t));
        }));
        app.MapDelete("/api/error-tables/{id}", (HttpContext ctx, string id) => Guard(() =>
        {
            var name = tables.Get(id)?.Name;
            var used = faults.UsedBy(id);
            if (name != null && !ErrorTableStore.IsBuiltIn(id) && used.Count > 0)
                return Results.Conflict(new
                {
                    error = $"“{name}” is still used by {string.Join(", ", used.Take(5).Select(u => $"{u.Link.Name} (slot {u.Slot})"))}{(used.Count > 5 ? $" and {used.Count - 5} more" : "")}. Choose another table there first.",
                    usedBy = used.Select(u => new { slot = u.Slot, id = u.Link.Id, name = u.Link.Name })
                });
            if (!tables.Delete(id)) return Missing(NoTable);
            note(ctx, "errortable.remove", $"Deleted the error table “{name}”", null);
            return Results.Ok(new { deleted = id });
        }));

        // ---------------------------------------------------------------- devices and their faults
        app.MapGet("/api/device-faults", () =>
        {
            var me = Principal.Current;
            return Ok(new { devices = faults.Devices().Where(d => d.Active.Count > 0 && (me?.CanSlot(d.Slot) ?? true)).Select(DeviceDto) });
        });

        slotApi.MapGet("/error-devices", (int n) =>
        {
            var io = processor.Slot(n).Io;
            return Ok(new { devices = faults.Devices(n).Select(DeviceDto), problems = io.ErrorTables.Problems, targets = Targets(io), max = SlotErrorTables.MaxPerSlot });
        });
        slotApi.MapGet("/error-devices/{id}/history", (int n, string id, int? limit) =>
            faults.Find(n, id) is { } d ? Ok(new { id, name = d.Link.Name, faults = faults.History(n, id, limit ?? 50) }) : Missing(NoDevice));
        slotApi.MapPost("/error-devices", (int n, HttpContext ctx) => WithBody(ctx, body =>
        {
            var l = processor.Slot(n).Io.ErrorTables.Add(Known(Read<ErrorTableLink>(body)));
            note(ctx, "errorcodes.add", $"Slot {n}: error replies of “{l.Name}” ({l.Target}) are decoded now", n);
            return Ok(DeviceDto(faults.Find(n, l.Id)!));
        }));
        slotApi.MapPut("/error-devices/{id}", (int n, string id, HttpContext ctx) => WithBody(ctx, body =>
        {
            if (processor.Slot(n).Io.ErrorTables.Update(id, Known(Read<ErrorTableLink>(body))) is not { } l) return Missing(NoDevice);
            note(ctx, "errorcodes.edit", $"Slot {n}: changed how error replies of “{l.Name}” ({l.Target}{(l.Enabled ? "" : ", off")}) are decoded", n);
            return Ok(DeviceDto(faults.Find(n, l.Id)!));
        }));
        slotApi.MapDelete("/error-devices/{id}", (int n, string id, HttpContext ctx) => Guard(() =>
        {
            var links = processor.Slot(n).Io.ErrorTables;
            var name = links.Find(id)?.Name;
            if (!links.Remove(id)) return Missing(NoDevice);
            note(ctx, "errorcodes.remove", $"Slot {n}: error replies of “{name}” are no longer decoded", n);
            return Results.Ok(new { deleted = id });
        }));
        slotApi.MapPost("/error-devices/{id}/clear", (int n, string id, HttpContext ctx) => WithBody(ctx, body =>
        {
            if (processor.Slot(n).Io.ErrorTables.Find(id) is not { } l) return Missing(NoDevice);
            var code = string.IsNullOrWhiteSpace(body) ? null : Read<ClearBody>(body).Code;
            var cleared = faults.Clear(n, id, code, Principal.Current?.Display ?? Actors.ThisComputer);
            if (cleared > 0) note(ctx, "errorcodes.clear", $"Slot {n}: cleared {(code == null ? cleared == 1 ? "a fault" : $"{cleared} faults" : $"the fault {code}")} of “{l.Name}” by hand", n);
            return Ok(new { cleared });
        }));

        // The engine takes a link to a table that isn't there (an import may bring it later); a person made a mistake.
        ErrorTableLink Known(ErrorTableLink l) => tables.Get((l.TableId ?? "").Trim().ToLowerInvariant()) != null ? l : throw new ArgumentException(string.IsNullOrWhiteSpace(l.TableId) ? "Choose an error table." : NoTable);
    }
}
