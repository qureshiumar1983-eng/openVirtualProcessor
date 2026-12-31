using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>
/// Room checks for the REST API, the Room health page and the MCP tools (docs/room-checks.md): what a check needs, what to warn about, starting and
/// stopping runs, and the shapes both sides answer with. The engine is <see cref="RoomCheckService"/>.
/// </summary>
public sealed class RoomCheckApi(Processor processor, RoomCheckService service, SlotRecordings recordings, Scheduler scheduler, OpenVP.Core.Rooms.RoomModels? rooms = null)
{
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _batches = new();

    public RoomCheckService Service => service;
    public RoomCheckStore Store => service.Store;
    /// <summary>"Check now" that begins with what failed last time (docs/next-step.md).</summary>
    public RoomRecheck Recheck { get; } = new(service, rooms);

    /// <summary>Why the caller can't have the room checked now, in words for anyone, or null.</summary>
    public string? WhyNotCheck(int slot, Principal? caller)
    {
        var checks = Store.List(slot).Where(c => c.Enabled).ToList();
        if (checks.Count == 0) return "No check is set up for this room.";
        if (processor.Slot(slot).State != SlotState.Running) return "The room's program isn't running.";
        try { return caller == null || checks.SelectMany(Needs).All(caller.Has) ? null : "This room's check does things your account isn't allowed to do."; }
        catch (ArgumentException) { return "The check itself needs attention from a technician."; }
    }

    // ------------------------------------------------------------------ what a check needs, and what to warn about

    /// <summary>Everything a person must be allowed to do to save or run this check: its steps' permissions, teardowns included. Throws <see cref="ArgumentException"/> for a bad suite.</summary>
    public static IReadOnlyList<Perm> Needs(RoomCheck c) => RoomCheckStore.RequiredPermissions(RoomCheckStore.SuiteOf(c));

    /// <summary>What a schedule's action needs of the person who sets it up or runs it. Throws <see cref="ArgumentException"/> when the check or recording isn't there.</summary>
    public IReadOnlyList<Perm> Needs(ScheduleAction a)
    {
        var n = a.Slot ?? 0;
        if (a.Type == ScheduleAction.RunSuite) return Needs(Store.Get(n, a.CheckId) ?? throw new ArgumentException($"Slot {n} has no such room check."));
        if (a.Type == ScheduleAction.Replay) return recordings.Store.Get(n, a.RecordingId ?? "") != null ? [Perm.Signal, Perm.Recording] : throw new ArgumentException($"Slot {n} has no such recording.");
        return [];
    }

    /// <summary>The first of these the caller may not do, or null. Code that runs outside a request may do everything.</summary>
    public static Perm? Missing(IEnumerable<Perm> needs) => Principal.Current is { } p ? needs.Where(x => !p.Has(x)).Select(x => (Perm?)x).FirstOrDefault() : null;

    /// <summary>True when the suite does something to the room, not just look at it.</summary>
    public static bool Acts(TestSuite s) => s.StepsToRun(null).Select(x => x.KindIn(TestStepRegistry.Default).Name)
        .Any(k => k is not ("wait" or "capture" or "snapshotState" or "clearFaults" or ScreenshotStep.KindName) && !k.StartsWith("expect", StringComparison.Ordinal));

    /// <summary>The schedules that run this check or recording.</summary>
    public IReadOnlyList<ScheduleView> SchedulesOf(int slot, string kind, string id) =>
        scheduler.List().Where(v => v.Def.Action is var a && a.Slot == slot && (kind == RoomCheckRun.Replay ? a.Type == ScheduleAction.Replay && a.RecordingId == id : a.Type == ScheduleAction.RunSuite && a.CheckId == id)).ToList();

    /// <summary>When a schedule that is on last passed over this check or recording because OpenVP wasn't running, or null.</summary>
    public DateTimeOffset? MissedAt(int slot, string kind, string id) =>
        SchedulesOf(slot, kind, id).Where(v => v.Def.Enabled).Select(v => scheduler.History(Scheduler.MaxHistory, v.Def.Id).FirstOrDefault(r => r is { Status: "skipped", Trigger: "missed" })?.Time).Max();

    /// <summary>The warning for a check that presses things without a "live" block, or null. Nobody may be there to see what it does.</summary>
    public string? Unattended(int slot, RoomCheck c)
    {
        TestSuite s;
        try { s = RoomCheckStore.SuiteOf(c); } catch (ArgumentException) { return null; }
        if (s.Live != null || !Acts(s)) return null;
        if (Careful(c))
            return "This check presses things in the room, and its suite has no \"live\" block, so nothing limits the volume or names what must not be pressed. "
                + $"On a schedule it {Manner(c)} and stops when someone touches a panel; when a person starts it, it does neither.";
        var on = SchedulesOf(slot, RoomCheckRun.Suite, c.Id).Where(v => v.Def.Enabled).Select(v => $"“{v.Def.Name}”").ToList();
        return $"{(on.Count > 0 ? $"This check presses things in the room by itself (schedule {string.Join(", ", on)})" : "This check presses things in the room")}, and its suite has no \"live\" block. "
            + "It won't wait for an empty room, won't stop when someone touches a panel, and has no volume limit. Add a \"live\" block" + (on.Count > 0 ? "." : " before a schedule runs it.");
    }

    /// <summary>A schedule that runs this (null: a replay) stays out of people's way: a quiet window or an idle time is set for it.</summary>
    private bool Careful(RoomCheck? c) => service.Manners(c) is var (window, idle) && (window != null || idle > 0);

    private string Manner(RoomCheck? c)
    {
        var (window, idle) = service.Manners(c);
        return string.Join(" and ", new[] { window == null ? null : $"only runs from {window}", idle > 0 ? $"waits until no panel was touched for {idle} minutes" : null }.OfType<string>());
    }

    /// <summary>The same for a schedule's action; a replay never has a live block.</summary>
    public string? Unattended(ScheduleAction a) => a.Type switch
    {
        ScheduleAction.RunSuite when Store.Get(a.Slot ?? 0, a.CheckId) is { } c => Unattended(a.Slot ?? 0, c),
        ScheduleAction.Replay when Careful(null) => $"A replay sends every recorded press again, with no volume limit. On a schedule it {Manner(null)} and stops when someone touches a panel.",
        ScheduleAction.Replay => "A replay sends every recorded press again, whoever is in the room: it doesn't wait for an empty room, doesn't stop when someone touches a panel, and has no volume limit. For a room people use, run a room check with a \"live\" block instead.",
        _ => null
    };

    // ------------------------------------------------------------------ running

    /// <summary>
    /// Starts a check or replay; the task is its result. The caller has checked the permissions. Throws <see cref="KeyNotFoundException"/> when it isn't there and
    /// <see cref="InvalidOperationException"/> when something is already running (which would only leave an amber "already running" behind).
    /// </summary>
    public Task<RoomCheckRun> Start(RoomCheckRequest req, CancellationToken cancel = default)
    {
        if (req.RecordingId != null ? recordings.Store.Get(req.Slot, req.RecordingId) == null : Store.Get(req.Slot, req.CheckId) == null)
            throw new KeyNotFoundException(req.RecordingId != null ? "There's no such recording." : "There's no such room check.");
        ThrowIfBusy(req.Slot);
        return Observed(service.RunAsync(req, cancel));
    }

    /// <summary>Runs these checks one after the other. A cancel ends the whole row.</summary>
    /// <param name="failedFirst">Begin with only the tests that failed last time; <see cref="Recheck"/> says how it goes.</param>
    public Task StartAll(int slot, IReadOnlyList<RoomCheck> checks, string who, Principal? by, bool failedFirst = false, string trigger = RoomCheckRequest.Manual)
    {
        ThrowIfBusy(slot);
        var cts = new CancellationTokenSource();
        if (!_batches.TryAdd(slot, cts)) throw new InvalidOperationException($"Slot {slot} is already being checked.");
        return Observed(Task.Run(async () =>
        {
            try
            {
                if (failedFirst) { await Recheck.RunAsync(slot, checks, trigger, who, by, cts.Token); return; }
                foreach (var c in checks)
                {
                    if (cts.IsCancellationRequested) return;
                    if (Store.Get(slot, c.Id) == null) continue; // deleted meanwhile
                    await service.RunAsync(new RoomCheckRequest(slot, c.Id, Trigger: trigger, Who: who, By: by));
                }
            }
            finally { _batches.TryRemove(slot, out _); }
        }));
    }

    /// <summary>Stops what runs in the slot, what waits behind it and scheduled checks that wait for the room. False when nothing does.</summary>
    public bool Cancel(int slot, string who)
    {
        var batch = _batches.TryGetValue(slot, out var cts);
        if (batch) cts!.Cancel();
        var waited = service.CancelWaiting(slot, $"cancelled by {who}.");
        return service.Cancel(slot, $"cancelled by {who}.") || batch || waited;
    }

    public bool Busy(int slot) => service.Running(slot) != null || _batches.ContainsKey(slot);

    private void ThrowIfBusy(int slot)
    {
        if (service.Running(slot) is { } r) throw new InvalidOperationException($"“{r.Name}” is already running in slot {slot}.");
        if (_batches.ContainsKey(slot)) throw new InvalidOperationException($"Slot {slot} is already being checked.");
    }

    private static T Observed<T>(T task) where T : Task
    {
        _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // OpenVP shutting down, for instance
        return task;
    }

    // ------------------------------------------------------------------ shapes

    /// <summary>A run without its tests, for lists.</summary>
    public static object? Brief(RoomCheckRun? r) => r == null ? null : new
    {
        id = r.Id, kind = r.Kind, checkId = r.CheckId, name = r.Name, status = r.Status, reason = r.Reason, started = r.Started, finished = r.Finished,
        trigger = r.Trigger, who = r.Who, passed = r.Passed, failed = r.Failed, skipped = r.Skipped
    };

    public static object Run(RoomCheckRun r) => new
    {
        id = r.Id, slot = r.Slot, kind = r.Kind, checkId = r.CheckId, name = r.Name, depth = r.Depth, status = r.Status, reason = r.Reason, started = r.Started, finished = r.Finished,
        program = r.Program, programFile = r.ProgramFile, trigger = r.Trigger, who = r.Who, passed = r.Passed, failed = r.Failed, skipped = r.Skipped, tests = r.Tests, report = ReportEndpoints.Link(r.Slot, r.Id)
    };

    /// <summary>A saved check with what the page shows next to it; the suite's text only when asked.</summary>
    public object Check(int slot, RoomCheck c, bool suite = false)
    {
        TestSuite? s = null;
        string? problem = null;
        try { s = RoomCheckStore.SuiteOf(c); } catch (ArgumentException e) { problem = e.Message; }
        return new
        {
            id = c.Id, name = c.Name, depth = c.Depth, enabled = c.Enabled, tags = c.Tags, excludeTags = c.ExcludeTags, timeoutSeconds = c.TimeoutSeconds, staleAfterHours = c.StaleAfterHours, window = c.Window, idleMinutes = c.IdleMinutes, careful = Careful(c), created = c.Created, suiteChanged = c.SuiteChanged,
            tests = s?.Tests.Count, problem, presses = s != null && Acts(s), needs = s == null ? [] : RoomCheckStore.RequiredPermissions(s).Select(p => p.ToString()).ToArray(),
            live = s?.Live is { } l ? new { requireIdleMinutes = l.RequireIdleMinutes, abortOnTouch = l.AbortOnTouch, limits = l.Limits.Count, neverPress = l.NeverPress.Count } : null,
            teardown = s != null && (s.Teardown.Count > 0 || s.Tests.Any(t => t.Teardown.Count > 0)),
            warning = Unattended(slot, c), schedules = Schedules(slot, RoomCheckRun.Suite, c.Id), flaky = service.Flaky(slot, c), suite = suite ? c.Suite : null
        };
    }

    private object[] Schedules(int slot, string kind, string id) =>
        SchedulesOf(slot, kind, id).Select(v => (object)new { id = v.Def.Id, name = v.Def.Name, enabled = v.Def.Enabled, when = v.Summary, nextRun = v.NextRun }).ToArray();

    /// <summary>The checks a room should have on a schedule and hasn't: a quiet one every night, a full one every week. Nothing is set up until a person says so.</summary>
    private List<object> Offers(int slot, IReadOnlyList<RoomCheck> checks)
    {
        var res = new List<object>();
        if (processor.Slot(slot).Runtime == null) return res;
        bool Scheduled(RoomCheck c) => SchedulesOf(slot, RoomCheckRun.Suite, c.Id).Any(v => v.Def.Enabled);
        foreach (var depth in new[] { RoomCheck.Quiet, RoomCheck.Full })
        {
            var on = checks.Where(c => c.Enabled && c.Depth == depth).ToList();
            if (on.Any(Scheduled) || (on.Count == 0 && depth == RoomCheck.Full)) continue; // only a person can say what a full check presses
            var quiet = depth == RoomCheck.Quiet;
            var c = on.FirstOrDefault();
            res.Add(new
            {
                depth, checkId = c?.Id, name = c?.Name ?? QuietCheck.Name, warning = c == null ? null : Unattended(slot, c),
                staleAfterHours = quiet || c!.StaleAfterHours != null ? (int?)null : QuietCheck.WeeklyStaleHours, // else a weekly result is out of date most of the week
                // So that it is out of the way from the start, unless somebody has already said when.
                window = quiet || service.Manners(c).Window != null || c!.Window != null ? null : "01:00-05:00", idleMinutes = quiet || service.Manners(c).IdleMinutes > 0 || c!.IdleMinutes != null ? (int?)null : 30,
                schedule = new { mode = quiet ? "daily" : "weekly", time = quiet ? "02:30" : "03:30", days = quiet ? null : new[] { 0 } }, when = quiet ? "every night at 02:30" : "every Sunday at 03:30"
            });
        }
        return res;
    }

    private static object? Depth(DepthHealth? d) => d == null ? null : new { status = d.Status, reason = d.Reason, lastTested = d.LastTested, checks = d.Checks };

    /// <summary>A quiet check asked for without a suite gets the one made for the room. Throws <see cref="ArgumentException"/> while the program isn't running.</summary>
    public RoomCheck Filled(int slot, RoomCheck c) =>
        c.Suite.Length > 0 || c.Depth.Trim().ToLowerInvariant() != RoomCheck.Quiet ? c : c with { Suite = QuietCheck.For(processor.Slot(slot)).Suite, Name = c.Name.Trim().Length > 0 ? c.Name : QuietCheck.Name };

    /// <summary>A slot's health. Only this knows what is out of date: the last result alone may be old.</summary>
    public object Health(SlotHealth h)
    {
        var s = processor.Slot(h.Slot);
        // What comes next: a try of a check that waits for the room, or the first schedule.
        var next = h.Waiting.Select(w => (Time: w.NextTry, w.Name, Waits: (string?)w.Reason))
            .Concat(h.Checks.Where(c => c.Enabled).SelectMany(c => SchedulesOf(h.Slot, c.Kind, c.CheckId).Where(v => v is { Running: false, NextRun: not null }).Select(v => (Time: v.NextRun!.Value, c.Name, Waits: (string?)null))))
            .OrderBy(x => x.Time).Take(1).Select(x => new { time = x.Time, name = x.Name, waitsFor = x.Waits }).FirstOrDefault();
        return new
        {
            next, waiting = h.Waiting.Select(Wait).ToList(),
            slot = h.Slot, slotName = s.Settings.Name, program = s.Runtime?.ProgramName, status = h.Status, reason = h.Reason, lastTested = h.LastTested,
            running = h.Running is { } r ? new { name = r.Name, kind = r.Kind, checkId = r.CheckId, started = r.Started, trigger = r.Trigger, who = r.Who } : null, busy = Busy(h.Slot),
            quiet = Depth(h.Quiet), full = Depth(h.Full), offers = Offers(h.Slot, Store.List(h.Slot)),
            idleMinutes = Math.Floor(s.Touches.IdleFor.TotalMinutes), lastTouch = s.Touches.Last?.Time,
            checks = h.Checks.Select(c => new
            {
                kind = c.Kind, checkId = c.CheckId, name = c.Name, depth = c.Depth, enabled = c.Enabled, status = c.Status, reason = c.Reason,
                warning = c.Kind == RoomCheckRun.Suite && Store.Get(h.Slot, c.CheckId) is { } def ? Unattended(h.Slot, def) : null,
                flaky = c.Kind == RoomCheckRun.Suite && Store.Get(h.Slot, c.CheckId) is { } def2 ? service.Flaky(h.Slot, def2).Count : 0,
                schedules = Schedules(h.Slot, c.Kind, c.CheckId), latest = Brief(c.Latest), lastTested = c.LastTested?.Finished
            })
        };
    }

    public static object Wait(RoomCheckWait w) => new { kind = w.Kind, checkId = w.CheckId, name = w.Name, reason = w.Reason, since = w.Since, nextTry = w.NextTry, until = w.Until, who = w.Who };

    /// <summary>After a save: the check, and everything a person should read about it, the missing live block first.</summary>
    public object Saved(int slot, RoomCheckSaved saved) => new
    {
        check = Check(slot, saved.Check), warnings = (Unattended(slot, saved.Check) is { } w ? new[] { w } : []).Concat(saved.Warnings).ToList()
    };

    /// <summary>The line in the activity feed for a run a person or an assistant asked for; the scheduler writes its own.</summary>
    /// <param name="part">Only the tests that failed last time were run.</param>
    public static void Log(ActivityLog activity, RoomCheckRun run, bool part = false)
    {
        if (run.Trigger == RoomCheckRequest.Schedule) return;
        var p = Principal.Current; // the caller of the request that started the run
        var who = p == null ? run.Who : Actors.FromAddress(p.Ip, p.Kind == PrincipalKind.Local || (IPAddress.TryParse(p.Ip, out var ip) && IPAddress.IsLoopback(ip)));
        activity.Add("check", $"{(run.Kind == RoomCheckRun.Replay ? "Replay of" : "Room check")} “{run.Name}” in slot {run.Slot}{(part ? ", only what failed last time," : "")} {(run.Status switch { RoomHealth.Green => "passed", RoomHealth.Red => "failed", _ => "wasn't done" })}"
            + $"{(run.Trigger == RoomCheckRequest.Mcp ? " (MCP)" : "")}: {run.Reason}", run.Slot, who);
    }
}

/// <summary>The room check endpoints. Every route has a line in <see cref="PolicyTable"/>; what a suite's steps need on top of that is checked here.</summary>
internal static class RoomCheckEndpoints
{
    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    /// <summary>403 when the caller may not do everything on the list, else null.</summary>
    internal static IResult? Refuse(IEnumerable<Perm> needs, string what) =>
        RoomCheckApi.Missing(needs) is { } p ? Error(403, $"Your account isn't allowed to {what}: its steps need the {p} permission.") : null;

    private sealed class NotAllowed(Perm perm) : Exception { public Perm Perm => perm; }

    /// <summary>The check with the fields the request has; the rest stays as it is. Throws <see cref="ArgumentException"/> for a field of the wrong type.</summary>
    private static RoomCheck Apply(RoomCheck c, JsonElement b)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the room check as a JSON object.");
        string? Text(string k) => !b.TryGetProperty(k, out var v) ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"\"{k}\" must be text.");
        int? Whole(string k) => !b.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new ArgumentException($"\"{k}\" must be a whole number.");
        var suite = !b.TryGetProperty("suite", out var s) ? c.Suite : s.ValueKind == JsonValueKind.String ? s.GetString()! : s.ValueKind == JsonValueKind.Object ? s.GetRawText() : throw new ArgumentException("\"suite\" is the suite's JSON.");
        var enabled = !b.TryGetProperty("enabled", out var e) ? c.Enabled : e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : throw new ArgumentException("\"enabled\" must be true or false.");
        // As text ("smoke, night") or as an array of words.
        IReadOnlyList<string> Tags(string k, IReadOnlyList<string> old) => !b.TryGetProperty(k, out var v) ? old : v.ValueKind == JsonValueKind.Null ? []
            : v.ValueKind == JsonValueKind.String ? TestSelection.ParseTags(v.GetString())
            : v.ValueKind == JsonValueKind.Array && v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String) ? v.EnumerateArray().Select(x => x.GetString()!).ToList() : throw new ArgumentException($"\"{k}\" is an array of tags.");
        return c with
        {
            Tags = Tags("tags", c.Tags), ExcludeTags = Tags("excludeTags", c.ExcludeTags),
            Name = Text("name") ?? c.Name, Depth = Text("depth") ?? c.Depth, Suite = suite, Enabled = enabled, TimeoutSeconds = Whole("timeoutSeconds") ?? c.TimeoutSeconds,
            Window = b.TryGetProperty("window", out var win) ? win.ValueKind == JsonValueKind.Null ? null : Text("window") : c.Window, IdleMinutes = b.TryGetProperty("idleMinutes", out _) ? Whole("idleMinutes") : c.IdleMinutes,
            StaleAfterHours = b.TryGetProperty("staleAfterHours", out _) ? Whole("staleAfterHours") : c.StaleAfterHours
        };
    }

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, Processor processor, RoomCheckApi api, SlotRecordings recordings, TimeZoneInfo zone, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        var service = api.Service;
        static bool Visible(int n) => Principal.Current?.CanSlot(n) ?? true;
        string Person(HttpContext ctx) => Principal.Current?.ActivityUser ?? who(ctx);

        app.MapGet("/api/health/rooms", () => new
        {
            now = DateTimeOffset.UtcNow, slots = service.HealthAll().Where(h => Visible(h.Slot)).Select(api.Health).ToList()
        });

        // One entry per day on which something ran; the page fills in the rest.
        app.MapGet("/api/health/rooms/days", (int? days) =>
        {
            var count = Math.Clamp(days ?? 90, 1, 366);
            return new
            {
                days = count, today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime).ToString("yyyy-MM-dd"),
                slots = processor.Slots.Where(s => Visible(s.Number)).Select(s => new
                {
                    slot = s.Number,
                    days = service.History.Days(s.Number, count, zone).Select(d => new { date = d.Date.ToString("yyyy-MM-dd"), status = d.Status, green = d.Green, amber = d.Amber, red = d.Red, name = d.Name, reason = d.Reason })
                }).Where(s => s.days.Any()).ToList()
            };
        });

        app.MapGet("/api/checks/settings", () => service.Store.Settings);
        app.MapPut("/api/checks/settings", (HttpContext ctx, JsonElement body) =>
        {
            try
            {
                int Whole(string k, int old) => body.ValueKind != JsonValueKind.Object || !body.TryGetProperty(k, out var v) ? old : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new ArgumentException($"\"{k}\" must be a whole number.");
                var old = service.Store.Settings;
                var s = service.Store.UpdateSettings(new RoomCheckSettings { StaleAfterHours = Whole("staleAfterHours", old.StaleAfterHours), KeepDays = Whole("keepDays", old.KeepDays), IdleMinutes = Whole("idleMinutes", old.IdleMinutes), KeepFailures = Whole("keepFailures", old.KeepFailures),
                    Window = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("window", out var w) ? old.Window : w.ValueKind == JsonValueKind.Null ? null : w.ValueKind == JsonValueKind.String ? w.GetString() : throw new ArgumentException("\"window\" must be text, for example 22:00-06:00.") });
                note(ctx, "settings", $"Changed the room check settings (a result counts for {s.StaleAfterHours} hours, kept for {s.KeepDays} days; scheduled checks: {(s.Window is { } win ? $"quiet window {win}" : "no quiet window")}, {s.IdleMinutes} idle minutes)", null);
                return Results.Ok(s);
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });

        slotApi.MapGet("/checks", (int n) => new { health = api.Health(service.Health(n)), checks = service.Store.List(n).Select(c => api.Check(n, c)), max = RoomCheckStore.MaxPerSlot });

        // The quiet check OpenVP would make for the room as it is now. Nothing is saved.
        slotApi.MapGet("/checks/quiet-suite", (int n) =>
        {
            try { return Results.Ok(QuietCheck.For(processor.Slot(n))); }
            catch (ArgumentException e) { return Error(409, e.Message); }
        });

        slotApi.MapGet("/checks/{id}", (int n, string id) => service.Store.Get(n, id) is { } c ? Results.Ok(api.Check(n, c, suite: true)) : Error(404, "There's no such room check."));

        slotApi.MapPost("/checks", (int n, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                var c = api.Filled(n, Apply(new RoomCheck(), body));
                if (Refuse(RoomCheckApi.Needs(c), "save this room check") is { } no) return no;
                var saved = service.Store.Add(n, c, processor.Slot(n), recordings);
                note(ctx, "check.save", $"Added the room check “{saved.Check.Name}” to slot {n}", n);
                return Results.Ok(api.Saved(n, saved));
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });

        slotApi.MapPut("/checks/{id}", (int n, string id, HttpContext ctx, JsonElement body) =>
        {
            try
            {
                var saved = service.Store.Update(n, id, old =>
                {
                    var next = Apply(old, body);
                    return RoomCheckApi.Missing(RoomCheckApi.Needs(next)) is { } p ? throw new NotAllowed(p) : next;
                }, processor.Slot(n), recordings);
                if (saved == null) return Error(404, "There's no such room check.");
                note(ctx, "check.save", $"Changed the room check “{saved.Check.Name}” of slot {n}{(saved.Check.Enabled ? "" : " (switched off)")}", n);
                return Results.Ok(api.Saved(n, saved));
            }
            catch (NotAllowed e) { return Refuse([e.Perm], "save this room check")!; }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });

        slotApi.MapDelete("/checks/{id}", (int n, string id, HttpContext ctx) =>
        {
            var name = service.Store.Get(n, id)?.Name;
            if (!service.Store.Delete(n, id)) return Error(404, "There's no such room check.");
            note(ctx, "check.delete", $"Deleted the room check “{name ?? id}” of slot {n}", n);
            return Results.Ok(new { deleted = id });
        });

        // Runs one check (or replays a recording, with ?kind=replay). A check takes minutes, so the answer comes at once and the page asks again.
        slotApi.MapPost("/checks/{id}/run", async (int n, string id, string? kind, HttpContext ctx) =>
        {
            try
            {
                var replay = kind == RoomCheckRun.Replay;
                if (!replay)
                {
                    if (service.Store.Get(n, id) is not { } c) return Error(404, "There's no such room check.");
                    if (Refuse(RoomCheckApi.Needs(c), "run this room check") is { } no) return no;
                }
                else if (Refuse([Perm.Recording], "replay a recording") is { } no) return no;
                var t = api.Start(new RoomCheckRequest(n, replay ? null : id, replay ? id : null, Who: Person(ctx), By: Principal.Current));
                await Task.WhenAny(t, Task.Delay(300)); // what can't be done, or is over in a moment, is answered straight away
                return t.IsCompletedSuccessfully ? Results.Ok(new { running = false, run = RoomCheckApi.Run(t.Result) }) : Results.Json(new { running = true }, statusCode: 202);
            }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });

        // "Check now" for the slot: every check that is switched on, one after the other. With failedFirst, what failed last time runs before that.
        slotApi.MapPost("/checks/run", (int n, bool? failedFirst, HttpContext ctx) =>
        {
            try
            {
                var checks = service.Store.List(n).Where(c => c.Enabled).ToList();
                if (checks.Count == 0) return Error(409, $"Slot {n} has no room check that is switched on.");
                if (Refuse(checks.SelectMany(RoomCheckApi.Needs).Distinct(), "run every room check of this slot") is { } no) return no;
                _ = api.StartAll(n, checks, Person(ctx), Principal.Current, failedFirst ?? false);
                return Results.Json(new { running = true, checks = checks.Count }, statusCode: 202);
            }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });

        slotApi.MapPost("/checks/cancel", (int n, HttpContext ctx) =>
            api.Cancel(n, Person(ctx)) ? Results.Ok(new { cancelled = true }) : Error(409, $"No room check is running or waiting in slot {n}."));

        ReportEndpoints.Map(slotApi, service, zone);

        slotApi.MapGet("/checks/history", (int n, int? limit, string? check, string? status, DateTimeOffset? before) =>
            service.History.Query(n, limit ?? 50, check, status, before).Select(RoomCheckApi.Brief));

        slotApi.MapGet("/checks/history/{run}", (int n, string run) => service.History.Get(n, run) is { } r ? Results.Ok(RoomCheckApi.Run(r)) : Error(404, "That result isn't kept any more."));
    }
}
