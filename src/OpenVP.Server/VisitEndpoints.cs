using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Desk;
using OpenVP.Core.Photos;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Reports;
using OpenVP.Core.Security;
using OpenVP.Core.Visits;
using static OpenVP.Server.FixEndpoints;

namespace OpenVP.Server;

/// <summary>
/// Guided site visits (docs/site-visits.md) for visit.html and REST. A visit can be about several slots, so the slot limits are checked here: a visit with a room the caller may
/// not use isn't there for them. What a playbook does and what a check presses keep their own permissions and locks.
/// </summary>
internal static class VisitEndpoints
{
    private static object Brief(Visit v) => new
    {
        id = v.Id, place = v.Place, technician = v.Technician, client = v.Client, started = v.Started, finished = v.Finished, rooms = v.Slots.Select(n => new { slot = n, name = v.Rooms.GetValueOrDefault(n) ?? $"Slot {n}" }),
        steps = v.Steps.Count, done = v.Steps.Count(s => s.State == VisitStep.Done)
    };

    private static object Shape(Visit v, VisitService service, PlaybookEngine engine)
    {
        var photos = service.Photos(v).List().ToDictionary(p => p.Id);
        var (tone, word, why) = VisitReport.Verdict(v);
        return new
        {
            visit = Brief(v), notes = v.Notes, verdict = new { good = tone == ReportTone.Good, word, why },
            steps = v.Steps.Select(s => new
            {
                id = s.Id, slot = s.Slot, kind = s.Kind, kindText = VisitReport.Kind(s.Kind), title = s.Title, details = s.Details, state = s.State, at = s.At, by = s.By, said = s.Said, confirmed = s.Confirmed, proof = s.Proof, photo = s.Kind == VisitStep.Care ? s.Ref : null,
                playbook = s.PlaybookId == null ? null : new { id = s.PlaybookId, title = s.PlaybookTitle }, session = s.Session == null ? null : new { id = s.Session, result = s.SessionResult, open = engine.Get(s.Session) is { Phase: not PlaybookPhase.Over } }
            }),
            photos = v.Photos.Where(p => photos.ContainsKey(p.Id)).Select(p => new { id = p.Id, step = p.Step, caption = photos[p.Id].Caption, width = photos[p.Id].Width, height = photos[p.Id].Height, version = photos[p.Id].Version })
        };
    }

    public static void Map(WebApplication app, Processor processor, VisitService service, PlaybooksHost books, RoomCheckApi checks, Func<int, string> nameOf, TimeZoneInfo zone, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        static IResult Gone() => Error(404, VisitService.NotThere);
        string By(HttpContext ctx) => Principal.Current?.Display ?? who(ctx);
        Visit? Mine(string id) => service.Get(id, FixApi.Visible);
        void Say(HttpContext ctx, Visit v, string text) => note(ctx, "visit", $"{text} ({v.Id})", v.Slots.Count == 1 ? v.Slots[0] : null);
        IResult Answer(Visit? v) => v == null ? Gone() : Results.Ok(Shape(v, service, books.Engine));
        // Only on a visit the caller may see; the change itself then works on what is there at that moment.
        IResult On(string id, Func<Visit, IResult> work) => Try(() => Mine(id) is { } v ? work(v) : Gone());

        app.MapGet("/api/visits", () => new
        {
            visits = service.List(FixApi.Visible).Select(Brief).ToList(), damaged = Principal.Current?.AllSlots == false ? 0 : service.Damaged.Count,
            rooms = processor.Slots.Where(s => FixApi.Visible(s.Number) && s.Runtime != null).Select(s => { var (desk, care) = service.Waiting(s.Number); return new { slot = s.Number, name = nameOf(s.Number), desk, care }; }).ToList()
        });
        // {"slots": [1, 2], "technician": "Kim", "client": "...", "place": "...", "op": "..."}
        app.MapPost("/api/visits", (HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("slots", out var l) || l.ValueKind != JsonValueKind.Array || l.GetArrayLength() > 100 || l.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out _))) throw new ArgumentException("\"slots\" is a list of slot numbers.");
            var slots = l.EnumerateArray().Select(x => x.GetInt32()).ToList();
            if (slots.Any(n => !FixApi.Visible(n))) return Error(403, "You can't use one of these slots.");
            var v = service.Start(slots, Changed(body), By(ctx), Text(body, "op"));
            if (Mine(v.Id) is not { } mine) return Gone();
            Say(ctx, v, "Began a site visit");
            return Answer(mine);
        }));
        app.MapGet("/api/visits/{id}", (string id) => Answer(Mine(id)));
        app.MapPut("/api/visits/{id}", (string id, JsonElement body) => On(id, _ => Answer(service.Edit(id, Changed(body), Text(body, "op")))));
        app.MapPost("/api/visits/{id}/refresh", (string id, JsonElement body) => On(id, _ => Answer(service.Refresh(id, Text(body, "op")))));
        app.MapPost("/api/visits/{id}/finish", (string id, HttpContext ctx, JsonElement body) => On(id, was =>
        {
            var v = service.Finish(id, Changed(body), Text(body, "op"));
            if (v != null && was.Finished == null) Say(ctx, v, "Finished a site visit");
            return Answer(v);
        }));
        app.MapDelete("/api/visits/{id}", (string id, HttpContext ctx) => On(id, v =>
        {
            service.Delete(id); Say(ctx, v, "Deleted a site visit and its photos");
            return Results.Ok(new { deleted = id });
        }));

        app.MapPost("/api/visits/{id}/steps", (string id, JsonElement body) => On(id, _ => Answer(service.AddStep(id, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("slot", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var slot) ? slot : throw new ArgumentException("Say which slot."), Text(body, "title"), Text(body, "op")))));
        // {"cause": "cable", "fix": "cable", "text": "...", "worked": true, "op": "..."}
        app.MapPost("/api/visits/{id}/steps/{step}/done", (string id, string step, HttpContext ctx, JsonElement body) => On(id, was =>
        {
            var v = service.Done(id, step, By(ctx), Text(body, "cause"), Text(body, "fix"), Text(body, "text"), Switch(body, "worked"), Text(body, "op"));
            if (v?.Steps.FirstOrDefault(s => s.Id == step) is { State: VisitStep.Done } s && was.Steps.First(x => x.Id == step).State != VisitStep.Done) note(ctx, "visit.step", $"Ticked off a step of a site visit in slot {s.Slot}: {VisitReport.Kind(s.Kind).ToLowerInvariant()} ({id})", s.Slot);
            return Answer(v);
        }));
        app.MapPost("/api/visits/{id}/steps/{step}/skip", (string id, string step, HttpContext ctx, JsonElement body) => On(id, _ => Answer(service.Skip(id, step, By(ctx), Text(body, "text"), Text(body, "op")))));
        // Opens the step's playbook with the steps for the caller's own account; the engine checks each action.
        app.MapPost("/api/visits/{id}/steps/{step}/playbook", (string id, string step) => On(id, v =>
        {
            if (v.Finished != null) throw new ArgumentException(VisitService.Over);
            var s = v.Steps.FirstOrDefault(x => x.Id == step) ?? throw new KeyNotFoundException(VisitService.NoStep);
            if (s.PlaybookId == null) throw new ArgumentException("There's no playbook for this step.");
            if (s.Session != null && books.Engine.Get(s.Session) is { Phase: not PlaybookPhase.Over } open) return Results.Ok(new { slot = s.Slot, session = open.Id });
            PlaybookSessionView made;
            try { made = books.Start(s.PlaybookId, (s.Facts ?? new()) with { Slot = s.Slot }, PlaybooksHost.Actor(Principal.Current ?? Principal.Anonymous(""))); }
            catch (PlaybookSessionException e) { return Error(e.Reason switch { PlaybookRefusal.NotFound => 404, PlaybookRefusal.Forbidden => 403, PlaybookRefusal.Busy => 429, _ => 400 }, e.Message); }
            service.Working(id, step, made.Id);
            return Results.Ok(new { slot = s.Slot, session = made.Id });
        }));
        // The room's own checks, exactly as "Check now" runs them: with the permissions of their steps, the slot's lock and their live block.
        app.MapPost("/api/visits/{id}/steps/{step}/check", (string id, string step, HttpContext ctx) => On(id, v =>
        {
            if (v.Finished != null) throw new ArgumentException(VisitService.Over);
            var s = v.Steps.FirstOrDefault(x => x.Id == step) ?? throw new KeyNotFoundException(VisitService.NoStep);
            if (s.Kind != VisitStep.Check) throw new ArgumentException("This step isn't a room check.");
            var on = checks.Store.List(s.Slot).Where(c => c.Enabled).ToList();
            if (checks.WhyNotCheck(s.Slot, Principal.Current) is { } no) return Error(on.Count == 0 ? 409 : 403, no);
            if (checks.Busy(s.Slot)) return Error(409, "The room is being checked already. Wait until that is done.");
            var now = service.Checking(id, step, By(ctx));
            try { _ = checks.StartAll(s.Slot, on, Principal.Current?.ActivityUser ?? who(ctx), Principal.Current); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
            return Answer(now);
        }));

        app.MapGet("/api/visits/{id}/report", (string id, HttpContext ctx) =>
        {
            if (Mine(id) is not { } v) return Gone();
            ctx.Response.Headers.ContentSecurityPolicy = HtmlReport.Csp + "; sandbox"; // a file to save, never a page of this site
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(VisitReport.Html(v, service.Photos(v), zone)), "text/html; charset=utf-8", $"openvp-visit-{TimeZoneInfo.ConvertTime(v.Started, zone):yyyyMMdd-HHmm}-{v.Id}.html");
        });
        app.MapPut("/api/visits/{id}/photos/{photo}", async (HttpContext ctx, string id, string photo, string? step, string? caption) =>
        {
            if (Mine(id) == null) return Gone();
            if (await PhotoEndpoints.Body(ctx) is not { } data) return Error(413, $"The picture is too large ({PhotoCleaner.MaxBytes / 1024 / 1024} MB at most).");
            try { return Try(() => Answer(service.AddPhoto(id, photo, string.IsNullOrEmpty(step) ? null : step, data, caption, By(ctx)))); }
            catch (PhotoException e) { return Error(400, e.Message); }
            catch (IOException e) { return Error(500, $"This couldn't be saved: {e.Message}"); }
        });
        app.MapDelete("/api/visits/{id}/photos/{photo}", (string id, string photo) => On(id, _ => Answer(service.DeletePhoto(id, photo))));
        app.MapGet("/api/visits/{id}/photos/{photo}/image", (HttpContext ctx, string id, string photo) => Mine(id) is { } v && v.Photos.Any(p => p.Id == photo) && service.Photos(v).Read(photo) is { } x ? PhotoEndpoints.Image(ctx, x.Data, x.Photo.Type) : Error(404, "There's no such photo."));
    }

    private static VisitChange Changed(JsonElement b) => new(Text(b, "technician"), Text(b, "client"), Text(b, "place"), Text(b, "notes"));
}
