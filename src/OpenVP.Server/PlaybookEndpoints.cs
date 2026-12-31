using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// The fix playbooks of this processor and the sessions that walk people through them (docs/playbooks.md), shared by the REST endpoints and the MCP tools.
/// Who a caller is to a playbook (user, technician, programmer) always comes from their permissions; see <see cref="Actor"/>.
/// </summary>
public sealed class PlaybooksHost : IDisposable
{
    private const string McpMark = " (MCP)";
    private readonly RoomPlaybookNames? _names;

    /// <param name="restart">The server's own restart of a slot.</param>
    /// <param name="rooms">The room models, for names such as <c>@display.on</c>; without them those steps are passed over and the person is asked.</param>
    public PlaybooksHost(Processor processor, SlotLocks locks, ActivityLog activity, Func<int, Task> restart, RoomModels? rooms = null, Func<OpenVP.Core.Power.PowerCycleService?>? power = null)
    {
        Pictures = new TestPictures(rooms);
        _names = rooms == null ? null : new RoomPlaybookNames(rooms, Pictures);
        Store = new PlaybookStore(processor.DataDirectory);
        Engine = new PlaybookEngine(Store, new SlotPlaybookRoom(processor, _names), new SlotPlaybookExecutor(processor, restart, Pictures, power), locks);
        // The history's names end in "(MCP)" for steps taken through an assistant, so the feed can say so whenever the entry is written.
        void Add(string action, string text, string by, int slot, string? detail)
        {
            var p = Principal.Current;
            var mcp = by.EndsWith(McpMark, StringComparison.Ordinal);
            var name = mcp ? by[..^McpMark.Length] : by;
            activity.Add(action, text + (mcp ? McpMark : ""), slot, p == null ? Actors.Auto : Actors.FromAddress(p.Ip, p.Kind == PrincipalKind.Local),
                p is null or { Kind: PrincipalKind.Anonymous } && name != Actors.ThisComputer && name != Actors.Auto ? name : null, detail);
        }
        Engine.Finished += v => Add("playbook", $"Playbook “{v.Title}” in slot {v.Situation.Slot}: {(v.DryRun ? "the dry run is over, nothing was done" : v.Result switch { PlaybookResult.Fixed => "fixed", PlaybookResult.NotFixed => "not fixed", _ => "needs someone to look at it" })}",
            v.StartedBy, v.Situation.Slot, v.Summary);
        Engine.Acted += (v, e) => Add("playbook.act", $"Playbook “{v.Title}” in slot {v.Situation.Slot}, step “{e.Text}”: {e.Outcome}", e.By, v.Situation.Slot, e.Detail);
    }

    public PlaybookStore Store { get; }
    public PlaybookEngine Engine { get; }
    /// <summary>What happened before with such a trouble (docs/fix-memory.md), for the page.</summary>
    public Func<PlaybookSituation, object>? Before { get; set; }
    /// <summary>Where the test picture page is open.</summary>
    public TestPictures Pictures { get; }

    /// <summary>
    /// The caller as playbooks see them. <paramref name="lower"/> can only take them down ("user": walk through it as the person in the room would);
    /// asking for more than their permissions give is refused.
    /// </summary>
    public static PlaybookActor Actor(Principal who, string? lower = null, bool mcp = false)
    {
        var actor = PlaybookActor.For(who);
        if (mcp) actor = actor with { Name = actor.Name + McpMark, Assistant = true };
        if (string.IsNullOrWhiteSpace(lower)) return actor;
        PlaybookCaller? wanted = lower.Trim().ToLowerInvariant() switch { "user" => PlaybookCaller.User, "technician" => PlaybookCaller.Technician, "programmer" => PlaybookCaller.Programmer, _ => null };
        if (wanted is not { } w) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "\"as\" is user, technician or programmer.");
        if (w > actor.Caller) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, $"Your account works through playbooks as a {actor.Caller.ToString().ToLowerInvariant()}, not as a {lower.Trim().ToLowerInvariant()}.");
        return actor with { Caller = w };
    }

    /// <summary>The situation with what the room model knows filled in.</summary>
    public PlaybookSituation Fill(PlaybookSituation where) => _names?.Complete(where) ?? where;

    public IReadOnlyList<PlaybookMatch> Match(PlaybookSituation where) => Engine.Match(Complete(where));

    public PlaybookSessionView Start(string id, PlaybookSituation where, PlaybookActor by) => Engine.Start(id, Complete(where), by);

    /// <summary>The session, when it is one of this slot's; anything else is "not found", so a session of another slot can't be told from none.</summary>
    public PlaybookSessionView Session(int slot, string? id) =>
        id != null && Engine.Get(id) is { } v && v.Situation.Slot == slot ? v : throw new PlaybookSessionException(PlaybookRefusal.NotFound, "This fix isn't open any more. Start it again.");

    private PlaybookSituation Complete(PlaybookSituation where)
    {
        foreach (var s in new[] { where.DeviceId, where.DeviceKind, where.Maker, where.Model, where.RoomType, where.AlertKind, where.FailedTest }.Concat(where.Symptoms))
            if (s is { Length: > 200 }) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "A detail of the situation is longer than 200 characters.");
        if (where.Symptoms.Count > 20) throw new PlaybookSessionException(PlaybookRefusal.Invalid, "At most 20 symptoms.");
        return _names?.Complete(where) ?? where;
    }

    // ------------------------------------------------------------------ as JSON

    /// <summary>JSON with enums as words, written as in a playbook file: <c>not-fixed</c>, <c>built-in</c>, <c>technician</c>.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) } };

    public object ListDto() => new
    {
        playbooks = Store.List().Select(p => new
        {
            id = p.Playbook.Id, title = p.Playbook.Title, description = p.Playbook.Description, version = p.Playbook.Version, source = p.Source, enabled = p.Playbook.Enabled,
            appliesTo = p.Playbook.AppliesTo, steps = p.Playbook.Steps.Count
        }),
        problems = Store.Problems,
        symptoms = PlaybookSymptoms.All.Select(s => new { id = s.Id, label = s.Label }),
        names = PlaybookNames.All.Select(n => new { name = "@" + n.Name, meaning = n.Meaning })
    };

    public static object PlaybookDto(StoredPlaybook p) => new { id = p.Playbook.Id, title = p.Playbook.Title, version = p.Playbook.Version, source = p.Source, playbook = JsonSerializer.Deserialize<JsonElement>(p.Playbook.ToJson()) };

    public static object CheckDto(string json)
    {
        try { var pb = Playbook.Parse(json); return new { valid = true, id = pb.Id, title = pb.Title, problems = Array.Empty<PlaybookProblem>() }; }
        catch (PlaybookFormatException e) { return new { valid = false, id = (string?)null, title = (string?)null, problems = e.Problems }; }
    }

    public void Dispose() => Engine.Dispose();
}

/// <summary>REST endpoints for <see cref="PlaybooksHost"/>. Every route has a line in <see cref="PolicyTable"/>.</summary>
public static class PlaybookEndpoints
{
    private static IResult Ok(object? o) => Results.Json(o, PlaybooksHost.Json);
    private static IResult Error(int status, string message, object? problems = null) => Results.Json(problems == null ? new { error = message } : (object)new { error = message, problems }, PlaybooksHost.Json, statusCode: status);

    internal static IResult Try(Func<object?> work)
    {
        try { return Ok(work()); }
        catch (PlaybookSessionException e)
        {
            return Error(e.Reason switch { PlaybookRefusal.NotFound => 404, PlaybookRefusal.Stale => 409, PlaybookRefusal.Forbidden => 403, PlaybookRefusal.Busy => 429, _ => 400 }, e.Message);
        }
    }

    private static string? Str(JsonElement b, string key) =>
        b.ValueKind == JsonValueKind.Object && b.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Seq(JsonElement b) => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("seq", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
        ? n : throw new PlaybookSessionException(PlaybookRefusal.Invalid, "Send the \"seq\" of the step you are looking at.");

    private static PlaybookSituation Situation(int slot, JsonElement b) => new()
    {
        Slot = slot, DeviceId = Str(b, "deviceId"), DeviceKind = Str(b, "deviceKind"), Maker = Str(b, "maker"), Model = Str(b, "model"), RoomType = Str(b, "roomType"), AlertKind = Str(b, "alertKind"), FailedTest = Str(b, "failedTest"),
        Symptoms = b.ValueKind == JsonValueKind.Object && b.TryGetProperty("symptoms", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(21).Select(x => x.GetString()!).ToList() : []
    };

    /// <summary>The body as text (a playbook may have comments), or null when it is larger than a playbook can be.</summary>
    private static async Task<string?> Body(HttpContext ctx)
    {
        var buffer = new byte[Playbook.MaxBytes + 1];
        var n = await ctx.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ctx.RequestAborted);
        return n > Playbook.MaxBytes ? null : Encoding.UTF8.GetString(buffer, 0, n).TrimStart('\uFEFF');
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, PlaybooksHost host, Func<QrPageWords?> qrPage, Action<HttpContext, string, string, int?> note)
    {
        static Principal Who() => Principal.Current ?? Principal.Anonymous("");
        static IResult TooLarge() => Error(400, $"The playbook is too large ({Playbook.MaxBytes / 1024} KB at most).");

        // ------------------------------------------------------------------ the playbooks
        app.MapGet("/api/playbooks", () => Ok(host.ListDto()));
        app.MapGet("/api/playbooks/{id}", (string id) => host.Store.Get(id) is { } p ? Ok(PlaybooksHost.PlaybookDto(p)) : Error(404, "There's no such playbook."));
        app.MapPost("/api/playbooks/check", async (HttpContext ctx) => await Body(ctx) is { } json ? Ok(PlaybooksHost.CheckDto(json)) : TooLarge());
        app.MapPut("/api/playbooks/{id}", async (HttpContext ctx, string id, int? expectedVersion) =>
        {
            if (await Body(ctx) is not { } json) return TooLarge();
            try
            {
                if (Playbook.Parse(json).Id != id) return Error(400, "The id in the playbook isn't the one in the address.");
                if (qrPage()?.WhyNotPlaybook(json, Principal.Current) is { } no) return Error(403, no);
                var before = host.Store.Get(id)?.Playbook.Version;
                var saved = host.Store.Save(json, expectedVersion);
                if (saved.Playbook.Version != before) note(ctx, "playbook.save", $"Saved the playbook “{saved.Playbook.Title}” (version {saved.Playbook.Version})", null);
                return Ok(PlaybooksHost.PlaybookDto(saved));
            }
            catch (PlaybookFormatException e) { return Error(400, e.Message, e.Problems); }
            catch (PlaybookConflictException e) { return Error(409, e.Message); }
            catch (InvalidOperationException e) { return Error(400, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"The playbook couldn't be saved: {e.Message}"); }
        });
        app.MapDelete("/api/playbooks/{id}", (HttpContext ctx, string id) =>
        {
            var was = host.Store.Get(id);
            try { if (!host.Store.Delete(id)) return Error(404, was == null ? "There's no such playbook." : "This one ships with OpenVP, so it can't be deleted. Save it with \"enabled\": false to turn it off."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, $"The playbook couldn't be deleted: {e.Message}"); }
            var now = host.Store.Get(id);
            note(ctx, "playbook.delete", now == null ? $"Deleted the playbook “{was!.Playbook.Title}”" : $"Brought back OpenVP's own playbook “{now.Playbook.Title}”", null);
            return Ok(new { restored = now != null });
        });

        // ------------------------------------------------------------------ working through one. View is enough to read along; the engine checks permission and lock before each action.
        slotApi.MapPost("/playbooks/match", (int n, JsonElement body) => Try(() => new { matches = host.Match(Situation(n, body)), before = host.Before?.Invoke(host.Fill(Situation(n, body))), you = PlaybookActor.For(Who()).Caller }));
        slotApi.MapGet("/playbooks/sessions", (int n, bool? active) => Try(() => host.Engine.List(n, active ?? false)));
        slotApi.MapPost("/playbooks/sessions", (int n, JsonElement body) => Try(() =>
        {
            var actor = PlaybooksHost.Actor(Who(), Str(body, "as"));
            var where = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("situation", out var s) ? Situation(n, s) : new PlaybookSituation { Slot = n };
            return host.Start(Str(body, "playbookId") ?? "", where, actor);
        }));
        slotApi.MapGet("/playbooks/sessions/{sid}", (int n, string sid) => Try(() => host.Session(n, sid)));
        slotApi.MapPost("/playbooks/sessions/{sid}/continue", (int n, string sid, JsonElement body) => Try(() => host.Engine.Continue(host.Session(n, sid).Id, Seq(body), PlaybooksHost.Actor(Who()))));
        slotApi.MapPost("/playbooks/sessions/{sid}/answer", (int n, string sid, JsonElement body) => Try(() => host.Engine.Answer(host.Session(n, sid).Id, Seq(body), Str(body, "answer") ?? "", PlaybooksHost.Actor(Who()))));
        slotApi.MapPost("/playbooks/sessions/{sid}/decline", (int n, string sid, JsonElement body) => Try(() => host.Engine.Decline(host.Session(n, sid).Id, Seq(body), PlaybooksHost.Actor(Who()))));
        // The test picture page says every few seconds that it is on a screen, and learns which sources it can say it is. Nothing in the room changes.
        slotApi.MapPost("/test-picture", (int n, JsonElement body) =>
        {
            try
            {
                var visible = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("visible", out var v) && v.ValueKind == JsonValueKind.True;
                var source = host.Pictures.Here(n, Str(body, "screen"), Str(body, "source"), visible);
                return Ok(new { source, sources = host.Pictures.Sources(n) });
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });
        slotApi.MapPost("/playbooks/sessions/{sid}/stop", (int n, string sid) => Try(() => host.Engine.Stop(host.Session(n, sid).Id, PlaybooksHost.Actor(Who()))));
    }
}
