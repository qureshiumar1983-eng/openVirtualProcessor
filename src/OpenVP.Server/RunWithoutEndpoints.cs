using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Security;
using OpenVP.Core.Workarounds;

namespace OpenVP.Server;

/// <summary>Running a room without a broken device (<see cref="RunWithoutService"/>, docs/run-without-it.md) as the REST API, devices.html and the MCP tool show it.</summary>
public sealed class RunWithoutApi(Processor processor, RunWithoutService service)
{
    public RunWithoutService Service { get; } = service;
    /// <summary>The room checks that can't be green because of what is on (<see cref="OpenVP.Core.Ops.RoomCheckService.HeldBack"/>).</summary>
    public Func<int, IReadOnlyList<string>>? ChecksHeldBack { get; set; }

    /// <summary>What is on in a slot, for the lists of slots.</summary>
    public static object Brief(WorkaroundService? s, int slot) =>
        (s?.List(slot) ?? []).Select(w => new { id = w.Id, title = w.Title, text = w.Text, until = w.Until, by = w.By, why = w.Why, ending = w.Ending });

    /// <param name="full">With what the edit dialog needs.</param>
    /// <param name="switchBack">For the MCP tool: where the room uses something else instead of a broken device, and how to go back.</param>
    public object View(int slot, bool full = true, IReadOnlyList<RouteBack>? switchBack = null)
    {
        var (modes, error) = Service.Modes(slot);
        var on = Service.Workarounds.List(slot);
        var io = processor.Slot(slot).Io;
        return new
        {
            slot, active = on, modes = modes.Select(m => ModeDto(m, on)), loadError = error, checksHeldBack = on.Count == 0 ? [] : ChecksHeldBack?.Invoke(slot) ?? [],
            switchBack, simulators = full ? io.Simulators.All.Select(h => new { id = h.Def.Id, name = h.Def.Name }) : null,
            profiles = full ? SimProfiles.All.Select(p => new { id = p.Id, name = p.Name }) : null,
        };
    }

    public static object ModeDto(RunWithoutMode m, IReadOnlyList<WorkaroundView> on) => new
    {
        id = m.Id, device = m.Device, name = m.Name, kind = m.Kind, target = m.Target, spare = m.Spare, simulator = m.Simulator is { } s ? new { name = s.Name, rules = s.Rules.Count } : null,
        holds = m.Holds, hiddenSources = m.HiddenSources, guidance = m.Guidance, hours = m.Hours, maxHours = m.MaxHours, endWhenBack = m.EndWhenBack, approvedBy = m.ApprovedBy, imported = m.Imported == true, approvedAt = m.ApprovedAt,
        active = on.FirstOrDefault(w => w.Source == RunWithoutMode.Source && w.SourceId == m.Id)?.Id
    };

    /// <summary>
    /// A mode from JSON, over the one it replaces: what is left out stays. <c>simulator</c> is the id of one of the slot's simulators or <c>profile:projector</c>, null for none;
    /// it is copied, so a later change to that simulator isn't approved unseen. Throws <see cref="ArgumentException"/>.
    /// </summary>
    public RunWithoutMode Parse(int slot, JsonElement b, RunWithoutMode? old)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the mode as a JSON object.");
        T Field<T>(string key, T was)
        {
            if (!b.TryGetProperty(key, out var v)) return was;
            try { return v.Deserialize<T>(JsonSerializerOptions.Web)!; }
            catch (JsonException) { throw new ArgumentException($"{key} has the wrong type."); }
        }
        var m = old ?? new RunWithoutMode("", "");
        var sim = m.Simulator;
        if (b.TryGetProperty("simulator", out var chosen))
        {
            var id = chosen.ValueKind switch { JsonValueKind.Null => "", JsonValueKind.String => chosen.GetString()!.Trim(), _ => throw new ArgumentException("simulator is the id of a simulator, or null.") };
            sim = id.Length == 0 ? null : id.StartsWith("profile:", StringComparison.Ordinal) ? SimProfiles.Create(id[8..]) ?? throw new ArgumentException("There's no such simulator profile.")
                : processor.Slot(slot).Io.Simulators.Find(id)?.Def.Clone() ?? throw new ArgumentException("There's no such simulator in this slot.");
        }
        var target = Field<string?>("target", m.Target);
        return m with
        {
            Device = Field<string?>("device", m.Device) ?? "", Name = Field("name", m.Name), Kind = Field("kind", m.Kind), Target = target, Simulator = sim, Spare = Field("spare", m.Spare),
            Holds = Field("holds", m.Holds), HiddenSources = Field("hiddenSources", m.HiddenSources), Guidance = Field("guidance", m.Guidance),
            Hours = Field("hours", m.Hours), MaxHours = Field("maxHours", m.MaxHours), EndWhenBack = Field("endWhenBack", old?.EndWhenBack ?? !string.IsNullOrWhiteSpace(target))
        };
    }

    /// <summary>
    /// Switches on a workaround that isn't a prepared mode: the same JSON as for one, with <c>hours</c> and <c>why</c>. The caller checked for Simulator. Throws as
    /// <see cref="RunWithoutService.StartOnce"/>.
    /// </summary>
    public WorkaroundView StartOnce(int slot, JsonElement b, Principal? by, string who)
    {
        var fix = Parse(slot, b, null);
        if (!b.TryGetProperty("hours", out _)) throw new ArgumentException("Say for how many hours.");
        var why = b.TryGetProperty("why", out var y) && y.ValueKind != JsonValueKind.Null ? y.ValueKind == JsonValueKind.String ? y.GetString() : throw new ArgumentException("why must be text.") : null;
        return Service.StartOnce(slot, fix, why, by, who, b.TryGetProperty("evenIfAnswering", out var e) && e.ValueKind == JsonValueKind.True);
    }

    /// <summary>Whether this caller may not give a workaround another end: nobody approved a longest time for a one-off, so that takes who could have made it.</summary>
    public bool NotTheirs(int slot, string id, Principal? by) => Service.Workarounds.Get(slot, id)?.Plan.Source == WorkaroundPlan.OneOff && by?.Has(Perm.Simulator) != true;
    public const string OnlyMakers = "This workaround isn't a prepared one, so only someone with the Simulator permission can give it another end. You can end it.";

    public static string Started(int slot, WorkaroundView w) => $"Slot {slot}: {w.Text}{(w.Why != null ? $" Why: {w.Why}" : "")}";
    public static string Ended(int slot, Workaround w) => $"Ended in slot {slot}: {w.Plan.Title}";
}

internal static class RunWithoutEndpoints
{
    public static void Map(RouteGroupBuilder slotApi, RunWithoutApi api, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> body)
        {
            try { return body(); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (WorkaroundException e)
            {
                return Results.Json(new { error = e.Message, reason = JsonNamingPolicy.CamelCase.ConvertName(e.Reason.ToString()) }, statusCode: e.Reason == WorkaroundRefusal.Locked ? 423 : 409);
            }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }
        static JsonElement? Get(JsonElement? b, string key) => b is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
        static double? Hours(JsonElement? b) => Get(b, "hours") is not { } v ? null : v.ValueKind == JsonValueKind.Number ? v.GetDouble() : throw new ArgumentException("hours must be a number.");
        static string Who(out Principal p) => (p = Principal.Current ?? Principal.Anonymous("")).Display;

        slotApi.MapGet("/run-without", (int n) => api.View(n));

        slotApi.MapPost("/run-without", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var m = api.Service.Save(n, api.Parse(n, body, null), Who(out _))!;
            note(ctx, "workaround.approve", $"Approved running slot {n} without “{m.Device}”", n);
            return Results.Ok(RunWithoutApi.ModeDto(m, []));
        }));

        slotApi.MapPut("/run-without/{id}", (int n, string id, HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (api.Service.Modes(n).Modes.FirstOrDefault(m => m.Id == id) is not { } old || api.Service.Save(n, api.Parse(n, body, old), Who(out _)) is not { } m) return Error(404, "There's no such mode.");
            note(ctx, "workaround.approve", $"Changed and approved how slot {n} runs without “{m.Device}”", n);
            return Results.Ok(RunWithoutApi.ModeDto(m, api.Service.Workarounds.List(n)));
        }));

        slotApi.MapDelete("/run-without/{id}", (int n, string id, HttpContext ctx) => Try(() =>
        {
            var m = api.Service.Modes(n).Modes.FirstOrDefault(m => m.Id == id);
            if (!api.Service.Delete(n, id)) return Error(404, "There's no such mode.");
            note(ctx, "workaround.approve", $"Deleted how slot {n} runs without “{m?.Device}”", n);
            return Results.Ok(new { deleted = id });
        }));

        slotApi.MapPost("/run-without/{id}/start", (int n, string id, HttpContext ctx, JsonElement? body) => Try(() =>
        {
            var why = Get(body, "why") is { } y ? y.ValueKind == JsonValueKind.String ? y.GetString() : throw new ArgumentException("why must be text.") : null;
            var who = Who(out var p);
            var w = api.Service.Start(n, id, Hours(body), why, p, who, Get(body, "evenIfAnswering") is { ValueKind: JsonValueKind.True });
            note(ctx, "workaround.start", RunWithoutApi.Started(n, w), n);
            return Results.Ok(w);
        }));

        slotApi.MapPost("/workarounds", (int n, HttpContext ctx, JsonElement body) => Try(() =>
        {
            var who = Who(out var p);
            var w = api.StartOnce(n, body, p, who);
            note(ctx, "workaround.start", RunWithoutApi.Started(n, w), n);
            return Results.Ok(w);
        }));

        slotApi.MapPost("/workarounds/{id}/end", (int n, string id, HttpContext ctx) => Try(() =>
        {
            var who = Who(out var p);
            if (api.Service.Workarounds.Get(n, id) is not { } w || !api.Service.Workarounds.End(n, id, p, who)) return Error(404, "That isn't on any more.");
            note(ctx, "workaround.end", RunWithoutApi.Ended(n, w), n);
            return Results.Ok(new { ended = id });
        }));

        slotApi.MapPost("/workarounds/{id}/extend", (int n, string id, HttpContext ctx, JsonElement? body) => Try(() =>
        {
            var who = Who(out var p);
            if (api.NotTheirs(n, id, p)) return Error(403, RunWithoutApi.OnlyMakers);
            if (api.Service.Extend(n, id, Hours(body) ?? throw new ArgumentException("Say for how many hours from now."), p, who) is not { } w) return Error(404, "That isn't on any more.");
            note(ctx, "workaround.start", $"Another end in slot {n}: {w.Text}", n);
            return Results.Ok(w);
        }));
    }
}
