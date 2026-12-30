using System.Globalization;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Integrations;
using OpenVP.Core.Logs;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>How much of the stored log to keep, as an Admin set it (<c>data/log-store.json</c>). What isn't set comes from the configuration.</summary>
public sealed class LogStoreSettings
{
    public int? MaxFileMB { get; set; }
    public int? MaxTotalMB { get; set; }
    public int? RetentionDays { get; set; }
    public int? QueueLimit { get; set; }

    public static string FileIn(string dataDir) => Path.Combine(dataDir, "log-store.json");

    public LogStoreOptions Over(LogStoreOptions o) => o with
    {
        MaxFileBytes = MaxFileMB is { } f ? f * 1048576L : o.MaxFileBytes, MaxTotalBytes = MaxTotalMB is { } t ? t * 1048576L : o.MaxTotalBytes,
        RetentionDays = RetentionDays ?? o.RetentionDays, QueueLimit = QueueLimit ?? o.QueueLimit
    };

    public static object Dto(LogStoreOptions o) => new
    {
        maxFileMB = o.MaxFileBytes / 1048576, maxTotalMB = o.MaxTotalBytes / 1048576, retentionDays = o.RetentionDays, queueLimit = o.QueueLimit
    };
}

/// <summary>The stored log over REST: search, summary, status and settings. The engine is <see cref="LogStore"/>; the live log is still <c>GET /api/log</c>.</summary>
public static class LogEndpoints
{
    public const string Off = "The log store is off (OpenVP:LogStore), so only the latest lines in memory can be read.";

    /// <summary>The store the configuration and saved settings ask for, following <paramref name="processor"/>; null when it is switched off.</summary>
    public static LogStore? Open(IConfiguration cfg, Processor processor)
    {
        if (!cfg.GetValue("LogStore", true)) return null;
        LogStoreOptions Checked(LogStoreOptions wanted, LogStoreOptions instead, string where)
        {
            try { return wanted.Validate(); }
            catch (ArgumentException e) { Console.WriteLine($"The log settings in {where} aren't used: {e.Message}"); return instead; }
        }
        var options = Checked(new LogStoreOptions
        {
            MaxFileBytes = cfg.GetValue("LogMaxFileMB", 10) * 1048576L, MaxTotalBytes = cfg.GetValue("LogMaxTotalMB", 200) * 1048576L,
            RetentionDays = cfg.GetValue("LogRetentionDays", 30), QueueLimit = cfg.GetValue("LogQueueLimit", 10_000)
        }, new LogStoreOptions(), "the configuration");
        var file = LogStoreSettings.FileIn(processor.DataDirectory);
        options = Checked(IntegrationFiles.Load<LogStoreSettings>(file).Over(options), options, file);
        var logs = new LogStore(processor.DataDirectory, options);
        logs.Attach(processor);
        return logs;
    }

    /// <summary>
    /// The slots a search may look in: the ones asked for that the caller may use. The engine doesn't know who asks, so every search must go through this.
    /// Null (every slot, and OpenVP's own lines in slot 0) only for a caller with no slot limit; nobody known gets nothing.
    /// </summary>
    public static IReadOnlyCollection<int>? SlotsFor(Principal? caller, IReadOnlyCollection<int>? wanted) =>
        caller == null ? [] : wanted == null ? caller.Slots : wanted.Where(caller.CanSlot).ToArray();

    public static void Map(WebApplication app, LogStore? logs, string dataDir, Action<HttpContext, string, string> note)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

        IResult Read(HttpContext ctx, int limit, Func<LogStore, LogQuery, object> run)
        {
            if (logs == null) return Error(404, Off);
            try { return Results.Ok(run(logs, QueryOf(ctx.Request.Query, limit))); }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { return Results.Empty; }
        }

        app.MapGet("/api/log/search", (HttpContext ctx) => Read(ctx, 100, (l, q) => l.Search(q, ctx.RequestAborted)));
        app.MapGet("/api/log/summary", (HttpContext ctx) => Read(ctx, 20, (l, q) => l.Summarize(q, ctx.RequestAborted)));

        // The counts are over every slot, so an account limited to some slots only learns whether lines are missing. Paths (the folder, a disk error) are for Admins.
        object Status(LogStore l)
        {
            var s = l.Status;
            var p = Principal.Current;
            var all = p?.AllSlots == true;
            var admin = p?.IsAdmin == true;
            return new
            {
                oldestDay = s.OldestDay, writeFailing = s.LastError != null, linesMissing = s.Dropped > 0, settings = LogStoreSettings.Dto(s.Options),
                files = all ? s.Files : (int?)null, bytes = all ? s.Bytes : (long?)null, queued = all ? s.Queued : (int?)null,
                written = all ? s.Written : (long?)null, dropped = all ? s.Dropped : (long?)null,
                folder = admin ? s.Folder : null, lastError = admin ? s.LastError : null
            };
        }
        app.MapGet("/api/log/status", () => logs == null ? Error(404, Off) : Results.Ok(Status(logs)));

        var saving = new object();
        app.MapPut("/api/log/settings", (HttpContext ctx, JsonElement body) =>
        {
            if (logs == null) return Error(404, Off);
            try
            {
                var change = new LogStoreSettings { MaxFileMB = Whole(body, "maxFileMB"), MaxTotalMB = Whole(body, "maxTotalMB"), RetentionDays = Whole(body, "retentionDays"), QueueLimit = Whole(body, "queueLimit") };
                if (change is { MaxFileMB: null, MaxTotalMB: null, RetentionDays: null, QueueLimit: null })
                    return Error(400, "Send at least one of maxFileMB, maxTotalMB, retentionDays and queueLimit.");
                lock (saving)
                {
                    var options = change.Over(logs.Status.Options).Validate();
                    var file = LogStoreSettings.FileIn(dataDir);
                    var saved = IntegrationFiles.Load<LogStoreSettings>(file);
                    // Only what was set here is saved; the rest keeps following the configuration.
                    IntegrationFiles.Save(file, new LogStoreSettings
                    {
                        MaxFileMB = change.MaxFileMB ?? saved.MaxFileMB, MaxTotalMB = change.MaxTotalMB ?? saved.MaxTotalMB,
                        RetentionDays = change.RetentionDays ?? saved.RetentionDays, QueueLimit = change.QueueLimit ?? saved.QueueLimit
                    });
                    logs.Configure(options);
                    note(ctx, "settings", $"Log on disk: keep {options.RetentionDays} days, at most {options.MaxTotalBytes / 1048576} MB");
                }
                return Results.Ok(Status(logs));
            }
            catch (ArgumentException e) { return Error(400, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, "Couldn't save the log settings, so nothing changed: " + e.Message); }
        });
    }

    private static int? Whole(JsonElement b, string name)
    {
        if (b.ValueKind != JsonValueKind.Object) throw new ArgumentException("Send the settings as a JSON object.");
        if (!b.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : throw new ArgumentException($"{name} must be a whole number.");
    }

    private static LogQuery QueryOf(IQueryCollection q, int limit)
    {
        string? Text(string name) => q[name].ToString() is { Length: > 0 } s ? s : null;
        bool Flag(string name) => Text(name)?.ToLowerInvariant() switch
        {
            null or "false" or "0" => false, "true" or "1" => true, _ => throw new ArgumentException($"{name} is true or false.")
        };
        int Number(string text, string what) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"{what} must be a whole number, not \"{text}\".");
        var wanted = q["slot"].SelectMany(s => (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Select(s => Number(s, "slot")).Distinct().ToArray();
        var now = DateTimeOffset.UtcNow;
        return new LogQuery
        {
            Text = Text("text"), IsRegex = Flag("regex"), MatchCase = Flag("matchCase"), MinLevel = Text("level"), FromProgramOnly = Flag("program"),
            Slots = SlotsFor(Principal.Current, wanted.Length > 0 ? wanted : null),
            From = LogQuery.ParseTime(Text("from"), now), To = LogQuery.ParseTime(Text("to"), now),
            OldestFirst = Text("order")?.ToLowerInvariant() switch { null or "newest" => false, "oldest" => true, _ => throw new ArgumentException("order is newest or oldest.") },
            Limit = Text("limit") is { } l ? Number(l, "limit") : limit, Cursor = Text("cursor")
        };
    }
}
