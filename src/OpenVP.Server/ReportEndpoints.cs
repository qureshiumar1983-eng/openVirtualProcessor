using System.Text;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;

namespace OpenVP.Server;

/// <summary>Downloads of evidence reports (docs/evidence-reports.md): room checks, replays and suites run over MCP, one HTML file each.</summary>
internal static class ReportEndpoints
{
    /// <summary>Where a run's report is, on this server.</summary>
    public static string Link(int slot, string id) => $"/api/slots/{slot}/reports/{id}";

    public static void Map(RouteGroupBuilder slotApi, RoomCheckService service, TimeZoneInfo zone)
    {
        slotApi.MapGet("/reports", (int n) => service.Reports.List(n).Select(r => new
        {
            id = r.Id, kind = r.Kind, name = r.Name, verdict = r.Verdict, reason = r.Reason, started = r.Started, finished = r.Finished, who = r.Who,
            passed = r.PassedCount, failed = r.FailedCount, skipped = r.SkippedCount, url = Link(n, r.Id)
        }));

        slotApi.MapGet("/reports/{id}", (int n, string id, HttpContext ctx) =>
        {
            if (service.Report(n, id) is not { } r) return Results.Json(new { error = "That report isn't kept any more." }, statusCode: 404);
            // A file to save, never a page of this site; the sandbox is for a browser that shows it anyway.
            ctx.Response.Headers.ContentSecurityPolicy = HtmlReport.Csp + "; sandbox";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(r.ToHtml(zone)), "text/html; charset=utf-8", $"openvp-report-slot{n:00}-{TimeZoneInfo.ConvertTime(r.Started, zone):yyyyMMdd-HHmm}-{r.Id}.html");
        });
    }
}
