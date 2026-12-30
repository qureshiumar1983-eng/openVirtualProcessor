using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core;
using OpenVP.Core.Rigs;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>Test rigs for the REST API and the MCP tool (docs/test-rigs.md): one at a time per slot, with the slot's upload lock held. The work is <see cref="RigBuilder"/>'s.</summary>
/// <param name="keepOther">Saves the slot as a snapshot, when taking a rig down would lose a program someone loaded since.</param>
public sealed class RigApi(RigBuilder builder, SemaphoreSlim[] uploadLocks, Action<ProgramSlot> keepOther)
{
    public RigBuilder Builder => builder;

    /// <summary>What the caller lacks to set this rig up, or null.</summary>
    public static Perm? Missing(TestRig rig) => rig.Needs().Where(p => Principal.Current?.Has(p) != true).Select(p => (Perm?)p).FirstOrDefault();

    /// <summary>Whether the caller may name files on this computer: only a request made on it, never one through the hub or the tunnel.</summary>
    public static bool MayReadDisk(HttpContext? ctx) => ctx != null && ApiAuth.IsDirectLocal(ctx) && Principal.Current?.ViaHub != true;

    /// <summary>A rig from a file on this computer; the files it names are looked for next to it.</summary>
    public static (TestRig Rig, IRigFiles Files) FromDisk(string path, HttpContext? ctx)
    {
        if (!MayReadDisk(ctx)) throw new RigException("Reading a rig from a path only works on the computer OpenVP runs on. Send the rig itself.");
        path = path.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path)) throw new RigException("Give the rig's full path.");
        if (!File.Exists(path)) throw new RigException($"There's no file at {path}.");
        if (new FileInfo(path).Length > TestRig.MaxTextLength) throw new RigException("The rig is too big.");
        return (TestRig.Parse(File.ReadAllText(path)), new DiskRigFiles(Path.GetDirectoryName(path)));
    }

    /// <summary>Where the files of a rig that came in the call itself may come from.</summary>
    public static IRigFiles FilesFor(HttpContext? ctx) => MayReadDisk(ctx) ? new DiskRigFiles(null) : NoRigFiles.Instance;

    private static RigBuildOptions Options(IRigFiles files, bool replace, string who)
    {
        var p = Principal.Current;
        return new RigBuildOptions { Files = files, Replace = replace, Who = who, CanSee = n => p?.CanSlot(n) == true };
    }

    public RigPlan Plan(int slot, TestRig rig, IRigFiles files, bool replace) => builder.Plan(slot, rig, Options(files, replace, ""));

    public async Task<RigUp> Build(int slot, TestRig rig, IRigFiles files, bool replace, string who)
    {
        var options = Options(files, replace, who);
        return await Held(slot, () => builder.Build(slot, rig, options));
    }

    public Task<RigTakenDown?> TakeDown(int slot) => Held(slot, () => builder.TakeDown(slot, keepOther));
    public Task<bool> Forget(int slot) => Held(slot, () => builder.Forget(slot));

    private async Task<T> Held<T>(int slot, Func<T> work)
    {
        await uploadLocks[slot - 1].WaitAsync();
        try { return await Task.Run(work); }
        finally { uploadLocks[slot - 1].Release(); }
    }

    /// <summary>What is up in the slot, for the page and the tool.</summary>
    public object Status(int slot)
    {
        try { var rig = builder.Current(slot); return new { up = rig != null, rig, problem = (string?)null }; }
        catch (RigException e) { return new { up = true, rig = (RigUp?)null, problem = (string?)e.Message }; }
    }

    public object Export(int slot, string? name, bool state)
    {
        var x = builder.Export(slot, name, state);
        return new { rig = JsonNode.Parse(x.Rig.ToJson()), notes = x.Notes };
    }
}

/// <summary>The test rig endpoints. What a rig's sections need beyond LoadProgram is checked here, before anything is changed.</summary>
internal static class RigEndpoints
{
    private static IResult Error(int status, string message, object? problems = null) => Results.Json(new { error = message, problems }, statusCode: status);

    private static async Task<IResult> Guarded(Func<Task<IResult>> work, int status = 422)
    {
        try { return await work(); }
        catch (RigException e) { return Error(status, e.Message, e.Problems); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Error(500, "A file couldn't be read or written: " + e.Message); }
    }

    /// <summary>The rig in a request: <c>{"rig": {...}}</c>, <c>{"path": "..."}</c>, or a form with the rig as <c>rig</c> and the files it names.</summary>
    private static async Task<(TestRig Rig, IRigFiles Files, bool Replace)> Read(HttpContext ctx)
    {
        if (ctx.Request.HasFormContentType)
        {
            var form = await ctx.Request.ReadFormAsync();
            string text;
            if (form.Files["rig"] is { } f) { using var r = new StreamReader(f.OpenReadStream()); text = await r.ReadToEndAsync(); }
            else text = form["rig"].ToString();
            var sent = new List<(string, byte[])>();
            foreach (var x in form.Files.Where(x => x.Name != "rig"))
            {
                using var ms = new MemoryStream();
                await x.CopyToAsync(ms);
                sent.Add((x.FileName, ms.ToArray()));
            }
            return (TestRig.Parse(text), new SentRigFiles(sent), form["replace"] == "true");
        }
        JsonElement body;
        try { body = await ctx.Request.ReadFromJsonAsync<JsonElement>(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new RigException("Send {\"rig\": {...}} as JSON, or a form with the rig and its files."); }
        if (body.ValueKind != JsonValueKind.Object) throw new RigException("Send {\"rig\": {...}}.");
        var replace = body.TryGetProperty("replace", out var rp) && rp.ValueKind == JsonValueKind.True;
        if (body.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
        {
            var (rig, files) = RigApi.FromDisk(path.GetString()!, ctx);
            return (rig, files, replace);
        }
        if (!body.TryGetProperty("rig", out var j) || j.ValueKind != JsonValueKind.Object) throw new RigException("Send {\"rig\": {...}}.");
        return (TestRig.Parse(j.GetRawText()), RigApi.FilesFor(ctx), replace);
    }

    public static void Map(RouteGroupBuilder slotApi, RigApi api, Func<HttpContext, string> who, Action<HttpContext, string, string, int?> note)
    {
        slotApi.MapGet("/rig", (int n) => api.Status(n));
        slotApi.MapGet("/rig/export", (int n, string? name, bool? state) => api.Export(n, name, state == true));

        slotApi.MapPost("/rig/plan", (int n, HttpContext ctx) => Guarded(async () =>
        {
            var (rig, files, replace) = await Read(ctx);
            return Results.Ok(new { plan = await Task.Run(() => api.Plan(n, rig, files, replace)), missing = RigApi.Missing(rig)?.ToString() });
        }, 400));

        slotApi.MapPost("/rig", (int n, HttpContext ctx) => Guarded(async () =>
        {
            TestRig rig; IRigFiles files; bool replace;
            try { (rig, files, replace) = await Read(ctx); }
            catch (RigException e) { return Error(400, e.Message, e.Problems); }
            if (RigApi.Missing(rig) is { } no) return Error(403, $"Your account isn't allowed to set up this rig: it needs the {no} permission.");
            try
            {
                var up = await api.Build(n, rig, files, replace, who(ctx));
                note(ctx, "rig.build", $"Set up the test rig “{up.Name}” in slot {n}", n);
                return Results.Ok(new { up = true, rig = up });
            }
            catch (RigException e) { note(ctx, "rig.build", $"Couldn't set up the test rig “{rig.Name}” in slot {n}: {e.Message}", n); throw; }
        }));

        // keep=true leaves the slot as it is now and forgets what was there before.
        slotApi.MapDelete("/rig", (int n, HttpContext ctx, bool? keep) => Guarded(async () =>
        {
            if (keep == true)
            {
                if (!await api.Forget(n)) return Error(404, $"No test rig is up in slot {n}.");
                note(ctx, "rig.keep", $"Kept slot {n} as its test rig left it", n);
                return Results.Ok(new { up = false, kept = true });
            }
            if (await api.TakeDown(n) is not { } down) return Error(404, $"No test rig is up in slot {n}.");
            note(ctx, "rig.down", $"Took down the test rig “{down.Name}” in slot {n}; what was there before is back", n);
            return Results.Ok(new { up = false, down });
        }));
    }
}
