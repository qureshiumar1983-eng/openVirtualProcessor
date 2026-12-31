using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Ops;
using OpenVP.Core.Repro;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>Playing a failed room check again (<see cref="ReproService"/>, docs/reproduce.md), for REST, the Room health page and the MCP tool. A file holds device traffic, so everything but the list needs Debug.</summary>
public sealed class ReproApi(ReproService service, RoomCheckService checks)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public const string Gone = "Nothing is kept of that run to play it again. Only the last failed room checks are kept.";
    public ReproService Service => service;

    /// <summary>The failed runs that can be played again, and the replay going on or the last one.</summary>
    public object List(int slot)
    {
        var debug = Principal.Current?.Has(Perm.Debug) != false;
        return new
        {
            runs = service.Store.List(slot).Select(id => checks.History.Get(slot, id) is { } r ? (object)new { id, name = r.Name, reason = r.Reason, started = r.Started } : new { id }).ToList(),
            replay = service.Get(slot) is { } p ? debug ? p : p with { Result = null, Error = null } : null, keep = checks.Store.Settings.KeepFailures
        };
    }

    /// <summary>What a file holds, without the contents.</summary>
    public static object Describe(ReproFile f) => new
    {
        run = f.Id, name = f.Name, reason = f.Reason, started = f.Started, openVpVersion = f.OpenVpVersion, program = new { f.Program.Name, f.Program.File, f.Program.Sha256, f.Program.Version, inFile = f.Program.Files.Count > 0 }, failures = f.Failures,
        traffic = f.Traffic.Select(t => new { port = t.Target, kind = t.Kind, before = t.Lines.Count(l => l.T < 0), during = t.Lines.Count(l => l.T >= 0) }).ToList(), inputs = f.Inputs.Count, savedFiles = f.ReadRig().State?.Files?.Select(x => x.Path).ToList(),
        hiddenPasswords = f.Hidden, notes = f.Notes, warning = ReproFile.Warning
    };

    /// <summary>Starts a replay after checking that the caller may do what the suite does. Throws <see cref="UnauthorizedAccessException"/>, <see cref="KeyNotFoundException"/>, <see cref="ReproException"/> or <see cref="InvalidOperationException"/>.</summary>
    public ReproRun Start(int slot, string? run, ReproFile? file, string? fileName, int? tries, string who)
    {
        if (Principal.Current is { } p && !p.Has(Perm.Debug)) throw new UnauthorizedAccessException("Playing a failure again needs the Debug permission, which you don't have.");
        file ??= service.Export(slot, run ?? "", withProgram: false) ?? throw new KeyNotFoundException(Gone);
        if (RoomCheckApi.Missing(RoomCheckStore.RequiredPermissions(file.ReadSuite())) is { } perm) throw new UnauthorizedAccessException($"The test suite in it needs the {perm} permission, which you don't have.");
        return service.Start(slot, file, fileName ?? run!, who, tries ?? 2);
    }

    public byte[]? TestZip(int slot)
    {
        if (service.TestFiles(slot) is not { } files) return null;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, data) in files) { using var s = zip.CreateEntry(Path.GetFileName(name)).Open(); s.Write(data); }
        return ms.ToArray();
    }

    public static string Started(ReproRun r) => $"Started to play the failed check “{r.Name}” again, away from slot {r.Slot}";

    public static void Map(RouteGroupBuilder slotApi, ReproApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        string Person(HttpContext c) => Principal.Current?.Display ?? who(c);
        static void Private(HttpContext c) => c.Response.Headers.CacheControl = "no-store";

        slotApi.MapGet("/repro", (int n) => Results.Json(api.List(n), Json));
        slotApi.MapGet("/repro/{run}", (int n, string run) => api.Service.Export(n, run, withProgram: false) is { } f ? Results.Json(Describe(f), Json) : Error(404, Gone));

        // The whole file; ?program=false leaves the program out.
        slotApi.MapGet("/repro/{run}/download", (int n, string run, bool? program, HttpContext ctx) =>
        {
            Private(ctx);
            if (api.Service.Export(n, run, program != false) is not { } f) return Error(404, Gone);
            note(ctx, "repro", $"Downloaded the failed check “{f.Name}” of slot {n} as a file{(program == false ? ", without the program" : "")}", n);
            return Results.File(f.ToBytes(), "application/json", $"slot{n:00}-{f.Started:yyyyMMdd-HHmm}{ReproFile.Suffix}");
        });

        // {"run": "..."}, or a form with a file made on any OpenVP. "tries" is 1 to 5.
        slotApi.MapPost("/repro/replay", async (int n, HttpContext ctx) =>
        {
            try
            {
                string? run = null, name = null;
                ReproFile? file = null;
                int? tries = null;
                if (ctx.Request.HasFormContentType)
                {
                    var form = await ctx.Request.ReadFormAsync();
                    if (form.Files.FirstOrDefault() is not { } sent) return Error(400, "Send the file.");
                    if (sent.Length > ReproFile.MaxBytes) return Error(413, "The file is too big.");
                    using var ms = new MemoryStream();
                    await sent.CopyToAsync(ms);
                    file = ReproFile.Parse(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                    name = Path.GetFileName(sent.FileName.Replace('\\', '/'));
                    if (name.Length > 120) name = name[..120];
                    if (form["tries"].ToString() is { Length: > 0 } t) tries = int.TryParse(t, out var i) ? i : throw new ReproException("tries is a whole number.");
                }
                else
                {
                    JsonElement body;
                    try { body = await ctx.Request.ReadFromJsonAsync<JsonElement>(); } catch (Exception e) when (e is JsonException or InvalidOperationException) { return Error(400, "Send {\"run\": \"...\"} or a form with a file."); }
                    if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("run", out var r) || r.ValueKind != JsonValueKind.String) return Error(400, "Send {\"run\": \"...\"} or a form with a file.");
                    run = r.GetString();
                    if (body.TryGetProperty("tries", out var t) && t.ValueKind != JsonValueKind.Null) tries = t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var i) ? i : throw new ReproException("tries is a whole number.");
                }
                var started = api.Start(n, run, file, name, tries, Person(ctx));
                note(ctx, "repro", Started(started), n);
                return Results.Json(new { replay = started }, Json, statusCode: 202);
            }
            catch (ReproException e) { return Error(400, e.Message); }
            catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
            catch (KeyNotFoundException e) { return Error(404, e.Message); }
            catch (InvalidOperationException e) { return Error(409, e.Message); }
        });

        slotApi.MapDelete("/repro/replay", (int n, HttpContext ctx) =>
        {
            if (!api.Service.Stop(n, Person(ctx))) return Error(409, "Nothing is being played again in this slot.");
            note(ctx, "repro", $"Stopped playing a failed check of slot {n} again", n);
            return Results.Ok(new { stopped = true });
        });

        // The last replay as a test to keep: a suite, a rig and the program, in a zip.
        slotApi.MapGet("/repro/replay/test", (int n, HttpContext ctx) =>
        {
            Private(ctx);
            if (api.TestZip(n) is not { } zip) return Error(404, "Play a failed check again first.");
            note(ctx, "repro", $"Downloaded the replayed check of slot {n} as a test", n);
            return Results.File(zip, "application/zip", $"openvp-test-slot{n:00}.zip");
        });
    }
}
