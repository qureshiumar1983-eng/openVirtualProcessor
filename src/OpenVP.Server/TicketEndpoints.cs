using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;
using OpenVP.Core.Tickets;

namespace OpenVP.Server;

/// <summary>Tickets (docs/tickets.md) as REST, the Alerts page and the MCP tool show them.</summary>
public sealed class TicketApi(TicketService service, RoomCheckService checks)
{
    public const string None = "There's no such ticket.";
    public TicketService Service { get; } = service;

    public object List(Func<int, bool> visible, string? status, int max)
    {
        if (status is not (null or "" or "all" or Ticket.Open or Ticket.Resolved)) throw new ArgumentException("The status is open, resolved or all.");
        var all = Service.List().Where(t => visible(t.Slot)).ToList();
        return new
        {
            enabled = Service.Settings.Enabled, afterFailures = Service.Settings.AfterFailures, open = all.Count(t => t.IsOpen), total = all.Count, problem = Service.Problem,
            tickets = all.Where(t => status is not (Ticket.Open or Ticket.Resolved) || t.Status == status).Take(Math.Clamp(max, 1, TicketService.MaxTickets)).Select(Shape).ToList()
        };
    }

    public object Shape(Ticket t) => new
    {
        id = t.Id, slot = t.Slot, room = t.Room, status = t.Status, title = t.Title, reason = t.Reason, opened = t.Opened, updated = t.Updated, resolvedAt = t.ResolvedAt, resolution = t.Resolution,
        failures = t.Failures, firstFailed = t.FirstFailed, lastFailed = t.LastFailed, checks = t.Checks, nextStep = t.NextStep, playbook = t.PlaybookId == null ? null : new { id = t.PlaybookId, title = t.PlaybookTitle },
        report = t.Runs.Count == 0 ? null : TicketBody.ReportOf(t, t.Runs[^1], null), likelyCause = t.Cause == null ? null : new { text = t.Cause.Text, aiWritten = true, label = TicketBody.AiLabel, by = t.Cause.By, time = t.Cause.Time },
        externalId = t.ExternalId, waiting = Service.Waiting(t), lastSent = t.Delivery.LastSent, gaveUp = t.Delivery.GaveUp, error = t.Delivery.Error
    };

    /// <summary>A ticket with its evidence: what failed in the last runs, and the ids to read more with.</summary>
    public object Evidence(Ticket t) => new
    {
        ticket = Shape(t), program = t.Program, flightCapture = t.Capture, problemReports = t.Problems,
        runs = t.Runs.Reverse().Select((r, i) => new
        {
            id = r.Id, check = r.Check, time = r.Time, report = TicketBody.ReportOf(t, r, null),
            result = i < 3 && checks.History.Get(t.Slot, r.Id) is { } run
                ? new { reason = run.Reason, passed = run.Passed, failed = run.Failed, skipped = run.Skipped, failedTests = run.Tests.Where(x => x.Status is TestStatus.Fail or TestStatus.Error).Take(20).Select(x => new { name = x.Name, message = x.Message, expected = x.Expected }).ToList() } : null
        }).ToList()
    };

    /// <summary>For an Admin. The address is only hinted at, and of the headers only the names are told.</summary>
    public object SettingsDto()
    {
        var s = Service.Settings;
        return new
        {
            enabled = s.Enabled, afterFailures = s.AfterFailures, slots = s.Slots, updateMinutes = s.UpdateMinutes, idField = s.IdField, headers = s.Headers, requests = s.Requests,
            hasAddress = Service.Address != null, addressHint = AlertEndpoints.Hint(Service.Address), hasSecret = Service.HasSecret, secretElsewhere = Service.SecretElsewhere, headersToEnter = Service.MissingHeaders, names = TicketBody.Names
        };
    }
}

internal static class TicketEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app, RouteGroupBuilder slotApi, TicketApi api, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        static IResult Try(Func<IResult> work)
        {
            try { return work(); }
            catch (JsonException) { return Error(400, "Something in the settings has the wrong type."); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (InvalidOperationException e) { return Error(500, e.Message); }
        }

        app.MapGet("/api/tickets", (string? status, int? max) => Try(() => Results.Ok(api.List(n => Principal.Current?.CanSlot(n) ?? true, status, max ?? 100))));
        slotApi.MapGet("/tickets/{id}", (int n, string id) => api.Service.Get(n, id) is { } t ? Results.Ok(api.Evidence(t)) : Error(404, TicketApi.None));
        slotApi.MapPost("/tickets/{id}/send", (int n, string id, HttpContext ctx) =>
        {
            if (api.Service.SendAgain(n, id) is not { } t) return Error(404, TicketApi.None);
            note(ctx, "ticket.send", $"Asked to send the ticket for {t.Room} ({t.Id}) again", n);
            return Results.Ok(api.Shape(t));
        });

        app.MapGet("/api/tickets/settings", () => Results.Ok(api.SettingsDto()));
        app.MapPut("/api/tickets/settings", (HttpContext ctx, JsonElement body) => Try(() =>
        {
            if (body.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send a JSON object.");
            var s = api.Service.Save(body.Deserialize<TicketSettingsChange>(Json)!);
            note(ctx, "ticket.settings", $"Changed the ticket settings (tickets are {(s.Enabled ? "on" : "off")})", null);
            return Results.Ok(api.SettingsDto());
        }));
        app.MapGet("/api/tickets/preview", () => Results.Ok(new { requests = api.Service.Preview().Select(p => new { @event = p.Event, method = p.Method, path = p.Path, body = p.Body }) }));
        app.MapPost("/api/tickets/test", async (HttpContext ctx) =>
        {
            try
            {
                var r = await api.Service.TestAsync();
                note(ctx, "ticket.test", $"Sent a test ticket to the ticket system: {(r.Ok ? "accepted" : "failed")}", null);
                return Results.Ok(new { ok = r.Ok, status = r.Status, error = r.Error, externalId = r.ExternalId });
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
        });
    }
}
