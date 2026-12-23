using System.ComponentModel;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Community;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Loading and checking a program that isn't on the OpenVP computer, for an assistant that runs somewhere else (in the cloud, on a
/// laptop): the program comes in the call as base64, or from an http(s) address. Both go through the console's own upload (the same
/// snapshot, version, Recent entry and slot folder) and the console's pre-load check. Nothing here reads or writes a path the caller names,
/// except <c>check_compatibility</c> with a path, which like <c>/api/check/path</c> only works for a caller on the OpenVP computer.
/// </summary>
public sealed partial class OpenVpTools
{
    private static readonly string[] ProgramTypes = { ".cpz", ".dll", ".lpz", ".smw", ".zip" };
    private const int MaxFiles = 100;
    private static readonly TimeSpan UrlTimeout = TimeSpan.FromSeconds(120);

    /// <summary>A file sent in a tool call.</summary>
    public sealed record UploadedFile(
        [property: Description("File name only, no folders, e.g. Room.sig or Room.openvp.json.")] string Name,
        [property: Description("The file's bytes, base64-encoded.")] string Base64);

    [McpServerTool(Name = "upload_program", Title = "Upload a program", Destructive = true)]
    [Description("Loads a program into a slot from files sent in this call, exactly as uploading it in the web console does, so it works when you (the MCP client) don't run on the OpenVP computer. "
        + "Send the main file (.cpz, .dll, .lpz or .smw; a SIMPL# .zip also works) as base64, plus the files that go with it: the .sig of a compiled program, the .lpz behind a .smw, a <Program>.openvp.json sidecar, extra DLLs and the .pdb of a SIMPL# program. "
        + "Replaces what's in the slot (a snapshot of the old program is kept, so the console's Undo works). Names must be plain file names (no folders or '..'). "
        + "All files together may be at most the server's upload limit (64 MB unless OpenVP:McpUploadMaxMB says otherwise; the error says the limit). "
        + "Run check_compatibility first if you want the verdict without loading. After loading, use list_controls and press_button to test it.")]
    public async Task<object> UploadProgram(
        [Description("Slot number, 1-based.")] int slot,
        [Description("File name of the main program, e.g. Room.cpz or Room.smw. Its extension decides how it is loaded.")] string fileName,
        [Description("The main program file, base64-encoded.")] string contentBase64,
        [Description("Optional files that go with the program, each {name, base64}.")] List<UploadedFile>? companions = null,
        [Description("Start the program once loaded (default true).")] bool start = true)
    {
        bridge.Require(Perm.LoadProgram, slot, locks: true);
        var files = Gather(fileName, contentBase64, companions);
        await LoadInto(slot, files, start, "uploaded");
        return Loaded(slot, files);
    }

    [McpServerTool(Name = "load_program_from_url", Title = "Load a program from a URL", Destructive = true)]
    [Description("Downloads a program from an http(s) address and loads it into a slot, exactly as uploading it in the web console does. Use it for a GitHub release asset, a CI build artifact or any download link. "
        + "The address can be the program itself (.cpz, .dll, .lpz, .smw) or a .zip of the program and its files (.sig, .openvp.json, the .lpz behind a .smw, DLLs); in a .zip the main file is the one .cpz, .lpz or .smw in it, or the one you name in mainFile. "
        + "A .zip with no .cpz, .lpz or .smw in it and no mainFile is loaded as a SIMPL# program package. "
        + "For a private download, pass a token: it is sent as 'Authorization: Bearer <token>' to that address only (never to an address it redirects to) and is never logged. For a GitHub release asset in a private repository, use the API address (https://api.github.com/repos/OWNER/REPO/releases/assets/ID) with a token. "
        + "The server only fetches from public internet addresses unless its OpenVP:McpUrlLoad setting allows private ones; cloud metadata and link-local addresses are always refused. "
        + "Size limit as upload_program; the download times out after 2 minutes.")]
    public async Task<object> LoadProgramFromUrl(
        [Description("Slot number, 1-based.")] int slot,
        [Description("http:// or https:// address of the program or of a .zip of its files.")] string url,
        [Description("Optional bearer token for a private download (e.g. a GitHub token for a private release or an artifact).")] string? token = null,
        [Description("In a .zip: the main program's file name, when there is more than one candidate (e.g. Room.cpz).")] string? mainFile = null,
        [Description("The file name to use when the address doesn't show one, e.g. Room.cpz or build.zip.")] string? fileName = null,
        [Description("Start the program once loaded (default true).")] bool start = true)
    {
        bridge.Require(Perm.LoadProgram, slot, locks: true);
        var (files, host) = await Fetch(url, token, mainFile, fileName);
        await LoadInto(slot, files, start, $"downloaded from {host}");
        return Loaded(slot, files);
    }

    [McpServerTool(Name = "check_compatibility", Title = "Check a program before loading", ReadOnly = true)]
    [Description("Says whether a program will run in OpenVP, without loading it into a slot: the same 'Will run' / 'Will partly run' / 'Won't run' verdict, reason and list of unsupported things the web console shows before loading, plus a summary of what the program contains (panels, EISCs, ports, SIMPL+ modules). "
        + "Give the program one way: as base64 (contentBase64 + fileName, with optional companions as for upload_program), as an http(s) url (as for load_program_from_url), or as a full path on the OpenVP computer (path; only when you run on that computer). "
        + "'Will partly run' still loads and runs; the listed things just don't do anything yet.")]
    public async Task<object> CheckCompatibility(
        [Description("File name of the main program when sending base64, e.g. Room.cpz.")] string? fileName = null,
        [Description("The main program file, base64-encoded.")] string? contentBase64 = null,
        [Description("Optional files that go with the program, each {name, base64}.")] List<UploadedFile>? companions = null,
        [Description("Or: an http(s) address of the program or of a .zip of its files.")] string? url = null,
        [Description("Optional bearer token for the url.")] string? token = null,
        [Description("In a .zip from url: the main program's file name, when there is more than one candidate.")] string? mainFile = null,
        [Description("Or: the program's full path on the OpenVP computer (its .sig and sidecar files next to it come along).")] string? path = null)
    {
        bridge.Require(Perm.LoadProgram);
        var check = bridge.CheckFiles ?? throw new McpException("Checking isn't available.");
        var ways = new[] { contentBase64, url, path }.Count(x => !string.IsNullOrWhiteSpace(x));
        if (ways != 1) throw new McpException("Give the program one way: contentBase64 (with fileName), url, or path.");
        IReadOnlyList<(string Name, byte[] Data)> files;
        if (!string.IsNullOrWhiteSpace(contentBase64)) files = Gather(fileName ?? "", contentBase64, companions);
        else if (!string.IsNullOrWhiteSpace(url)) files = (await Fetch(url, token, mainFile, fileName)).Files;
        else
        {
            var ctx = http.HttpContext;
            if (ctx == null || !ApiAuth.IsDirectLocal(ctx))
                throw new McpException("Checking a path only works when the MCP client runs on the computer OpenVP runs on. Send the file as contentBase64, or a url.");
            var p = path!.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(p)) throw new McpException("Give the program's full path.");
            if (!File.Exists(p)) throw new McpException($"There's no file at {p}.");
            try { files = ProgramSource.Companions(p).Select(f => (f.Name, File.ReadAllBytes(f.Source))).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new McpException($"Couldn't read the program: {e.Message}"); }
        }
        return await check(files);
    }

    [McpServerTool(Name = "get_unsupported", Title = "What the loaded program uses that OpenVP doesn't support", ReadOnly = true, Idempotent = true)]
    [Description("For the program loaded in a slot: the verdict ('Will run', 'Will partly run', 'Won't run'), each thing it uses that OpenVP doesn't implement yet (SIMPL symbols, compiled primitive types, SIMPL+ modules, SIMPL# types and members, hardware) with its category and whether it is partly or not supported, and the slot's full compatibility report as text (what the console's Compatibility button shows). "
        + "Use it when a button seems to do nothing: the logic behind it may use something on this list.")]
    public object GetUnsupported([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        var s = P.Slot(slot);
        var rt = s.Runtime ?? throw new McpException($"Slot {slot} has no program. Load one first.");
        var problems = new List<ReadinessProblem>();
        string? blocker = null, warning = null;
        if (rt is IProgramAnalysis a)
        {
            try { problems.AddRange(a.Problems()); blocker = a.Blocker; warning = a.Warning; }
            catch (Exception e) { warning = "Couldn't list everything: " + e.Message; }
        }
        var verdict = Readiness.Evaluate(problems, s.State == SlotState.Error ? s.LastError : null, blocker, warning);
        string report;
        try { report = bridge.CompatText?.Invoke(s) ?? ""; } catch (Exception e) { report = "Couldn't build the report: " + e.Message; }
        const int maxReport = 30_000;
        return new
        {
            slot, program = rt.ProgramName, kind = rt.Kind, state = s.State.ToString(),
            verdict = verdict.Code, headline = verdict.Headline, reason = verdict.Reason,
            unsupported = verdict.Problems.Select(p => new { kind = p.Kind, name = p.Name, detail = p.Detail, category = CompatCatalog.CategoryOf(p.Kind), status = CompatCatalog.Code(CompatCatalog.StatusOf(p.Kind)) }),
            report = report.Length > maxReport ? report[..maxReport] + "\n… (cut; GET /api/slots/" + slot + "/compat has all of it)" : report
        };
    }

    // ------------------------------------------------------------------ helpers

    private async Task LoadInto(int slot, IReadOnlyList<(string Name, byte[] Data)> files, bool start, string how)
    {
        var load = bridge.LoadFiles ?? throw new McpException("Loading isn't available.");
        var name = files[0].Name;
        var error = await load(slot, files, start, bridge.Who(http.HttpContext));
        if (error != null)
        {
            bridge.Note?.Invoke("load", $"Couldn't load {name} into slot {slot} ({how}): {error} (MCP)", slot);
            throw new McpException($"Couldn't load {name} into slot {slot}: {error}");
        }
        bridge.Note?.Invoke("load", $"Loaded {name} into slot {slot}{(start ? "" : " (not started)")}, {how} (MCP)", slot);
    }

    private object Loaded(int slot, IReadOnlyList<(string Name, byte[] Data)> files)
    {
        var s = P.Slot(slot);
        return new
        {
            slot, state = s.State.ToString(), kind = s.Runtime?.Kind, program = s.Runtime?.ProgramName, error = s.LastError,
            files = files.Select(f => new { name = f.Name, bytes = f.Data.Length }),
            devices = s.Devices.OrderBy(d => d.IpId).Select(d => new { ipId = $"{d.IpId:X2}", type = d.Type, description = d.Description })
        };
    }

    /// <summary>The main file and its companions from base64, checked like the console's upload, in the order Install wants (program first).</summary>
    private List<(string Name, byte[] Data)> Gather(string fileName, string contentBase64, List<UploadedFile>? companions)
    {
        var main = SafeName(fileName, "fileName");
        RequireProgramType(main);
        var all = new List<(string Name, string B64)> { (main, contentBase64 ?? "") };
        foreach (var c in companions ?? new())
            all.Add((SafeName(c?.Name, "companion name"), c?.Base64 ?? ""));
        if (all.Count > MaxFiles) throw new McpException($"Too many files ({all.Count}); at most {MaxFiles}.");
        // Refuse before decoding anything: base64 is 4 characters for every 3 bytes.
        var estimate = all.Sum(f => (long)f.B64.Length / 4 * 3);
        if (estimate > bridge.MaxUploadBytes + 3L * all.Count) throw TooBig(estimate);
        var files = new List<(string Name, byte[] Data)>();
        foreach (var (name, b64) in all)
        {
            byte[] data;
            try { data = Convert.FromBase64String(b64.Trim()); }
            catch (FormatException) { throw new McpException($"{name} isn't valid base64."); }
            if (data.Length == 0) throw new McpException($"{name} is empty.");
            files.Add((name, data));
        }
        var total = files.Sum(f => (long)f.Data.Length);
        if (total > bridge.MaxUploadBytes) throw TooBig(total);
        return Arrange(files);
    }

    /// <summary>Duplicate names refused, and the console upload's .sig rule: a compiled program's signal names are in its .sig, which the loader
    /// looks for under the program's own name, so when exactly one .sig comes with an .lpz it is saved under the program's name.</summary>
    private static List<(string Name, byte[] Data)> Arrange(List<(string Name, byte[] Data)> files)
    {
        var dup = files.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) throw new McpException($"Two files are called {dup.Key}.");
        var main = files[0].Name;
        var sigs = files.Skip(1).Where(f => f.Name.EndsWith(".sig", StringComparison.OrdinalIgnoreCase)).ToList();
        if (main.EndsWith(".lpz", StringComparison.OrdinalIgnoreCase) && sigs.Count == 1)
        {
            var i = files.IndexOf(sigs[0]);
            var want = Path.ChangeExtension(main, ".sig");
            if (!files.Any(f => f.Name.Equals(want, StringComparison.OrdinalIgnoreCase))) files[i] = (want, sigs[0].Data);
        }
        return files;
    }

    private McpException TooBig(long bytes) =>
        new($"That's too big: about {bytes / 1048576.0:0.#} MB, and the limit is {bridge.MaxUploadBytes / 1048576.0:0.#} MB for all files together (OpenVP:McpUploadMaxMB on the server).");

    /// <summary>A plain file name: no folders, no '..', nothing the file system would read as a path or a device.</summary>
    public static string SafeName(string? name, string what)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) throw new McpException($"The {what} is missing.");
        if (n.Length > 200 || n.Contains('/') || n.Contains('\\') || n.Contains(':') || n.Contains("..") || n.StartsWith('.')
            || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.Any(char.IsControl) || n != Path.GetFileName(n))
            throw new McpException($"'{n}' isn't allowed as a {what}: give a plain file name, without folders or '..'.");
        return n;
    }

    private static void RequireProgramType(string name)
    {
        if (!ProgramTypes.Contains(Path.GetExtension(name).ToLowerInvariant()))
            throw new McpException($"{name} isn't a program OpenVP loads. The main file must be a {Readiness.FileTypes}.");
    }

    // ------------------------------------------------------------------ downloading

    /// <summary>Downloads the address (guarded, capped, timed out) and turns it into the files to load, program first.</summary>
    private async Task<(List<(string Name, byte[] Data)> Files, string Host)> Fetch(string url, string? token, string? mainFile, string? fileName)
    {
        var (data, served, uri) = await Download(url, token);

        // The file's name: what the server says, else the address's last part, else what the caller said.
        var name = new[] { served?.Trim('"', ' '), fileName, Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "") }
            .Select(x => x == null ? null : Path.GetFileName(x.Replace('\\', '/')))
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && (ProgramTypes.Contains(Path.GetExtension(x).ToLowerInvariant())));
        if (name == null)
        {
            if (data.Length > 4 && data[0] == 'P' && data[1] == 'K') name = "download.zip";
            else throw new McpException("Couldn't tell what kind of file that is from the address. Pass fileName (e.g. Room.cpz).");
        }
        name = SafeName(name, "file name");

        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && Unzip(data, mainFile, limit: bridge.MaxUploadBytes) is { } bundle)
            return (Arrange(bundle), uri.Host);
        if (!string.IsNullOrWhiteSpace(mainFile) && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new McpException($"mainFile is for a .zip, and {name} isn't one.");
        return (new List<(string, byte[])> { (name, data) }, uri.Host);
    }

    /// <summary>Downloads an http(s) address under OpenVP:McpUrlLoad's rules (guarded addresses, the upload limit, a 2-minute timeout):
    /// the bytes, the file name the server gave (Content-Disposition) if any, and the address. Used for programs and panel projects alike.</summary>
    private async Task<(byte[] Data, string? Served, Uri Uri)> Download(string url, string? token)
    {
        var mode = (bridge.UrlLoad ?? "public").Trim().ToLowerInvariant();
        if (mode is "off" or "false" or "none")
            throw new McpException("Loading from a URL is switched off on this server (OpenVP:McpUrlLoad=off). Send the file as base64 instead (upload_program for a program, load_panel with contentBase64 for a panel project).");
        var allowPrivate = mode is "any" or "all" or "private";
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new McpException("Give an http:// or https:// address.");
        if (uri.UserInfo.Length > 0) throw new McpException("Don't put a user name or password in the address; pass a token instead.");
        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var literal) && Refusal(literal, allowPrivate) is { } why)
            throw new McpException($"OpenVP won't download from {uri.Host}: {why}");

        var limit = bridge.MaxUploadBytes;
        byte[] data;
        string? served = null;
        using (var handler = new SocketsHttpHandler
        {
            UseProxy = false, // the address checks below are on the address actually connected to; through a proxy they would see the proxy's
            AllowAutoRedirect = true, MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15), ConnectCallback = (c, ct) => GuardedConnect(c, allowPrivate, ct)
        })
        using (var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan })
        using (var cts = new CancellationTokenSource(UrlTimeout)) // the whole download, body included, not just the headers
        {
            var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd("OpenVP");
            req.Headers.Accept.ParseAdd("application/octet-stream"); // GitHub's API sends a release asset's bytes only when asked for them
            req.Headers.Accept.ParseAdd("*/*");
            // .NET drops the Authorization header when it follows a redirect, so the token only ever goes to the address given.
            if (!string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            try
            {
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!resp.IsSuccessStatusCode)
                    throw new McpException($"{uri.Host} answered {(int)resp.StatusCode} {resp.ReasonPhrase}{((int)resp.StatusCode is 401 or 403 or 404 && string.IsNullOrWhiteSpace(token) ? " (for a private download, pass a token)" : "")}.");
                if (resp.Content.Headers.ContentLength is { } len && len > limit) throw TooBig(len);
                served = resp.Content.Headers.ContentDisposition?.FileNameStar ?? resp.Content.Headers.ContentDisposition?.FileName;
                await using var body = await resp.Content.ReadAsStreamAsync(cts.Token);
                using var ms = new MemoryStream();
                var buf = new byte[81920];
                int n;
                while ((n = await body.ReadAsync(buf, cts.Token)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > limit) throw TooBig(ms.Length);
                }
                data = ms.ToArray();
            }
            catch (McpException) { throw; }
            catch (Exception e) when (Find<UrlRefusedException>(e) is { } r) { throw new McpException($"OpenVP won't download from {uri.Host}: {r.Message}"); }
            catch (OperationCanceledException) { throw new McpException($"Downloading from {uri.Host} took longer than {UrlTimeout.TotalSeconds:0} seconds."); }
            catch (HttpRequestException e) { throw new McpException($"Couldn't download from {uri.Host}: {e.Message}"); }
        }
        if (data.Length == 0) throw new McpException($"{uri.Host} sent an empty file.");
        return (data, served, uri);
    }

    /// <summary>The program and its files from a .zip of them; null when it is a SIMPL# package to load as it is (no .cpz, .lpz or .smw in it and no mainFile).</summary>
    private static List<(string Name, byte[] Data)>? Unzip(byte[] zip, string? mainFile, long limit)
    {
        ZipArchive archive;
        try { archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new McpException("The .zip is damaged or isn't a zip file."); }
        using (archive)
        {
            var entries = archive.Entries.Where(e => e.Length > 0 && !e.FullName.EndsWith('/') && !e.FullName.Split('/', '\\').Any(p => p == "__MACOSX")).ToList();
            static string Leaf(ZipArchiveEntry e) => e.Name;
            var programs = entries.Where(e => Path.GetExtension(Leaf(e)).ToLowerInvariant() is ".cpz" or ".lpz" or ".smw").ToList();
            ZipArchiveEntry? main;
            if (!string.IsNullOrWhiteSpace(mainFile))
            {
                var want = mainFile.Trim().Replace('\\', '/');
                var hits = entries.Where(e => e.FullName.Equals(want, StringComparison.OrdinalIgnoreCase) || Leaf(e).Equals(want, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 0) throw new McpException($"There's no {mainFile} in the .zip. It has: {List(entries)}.");
                if (hits.Count > 1) throw new McpException($"The .zip has more than one {mainFile}; give its path inside the zip.");
                main = hits[0];
            }
            else if (programs.Count == 0) return null;
            else
            {
                // A compiled .lpz wins over the .smw it was built from, and a .cpz over both; more than one of a kind needs mainFile.
                var best = programs.GroupBy(e => Path.GetExtension(Leaf(e)).ToLowerInvariant()).OrderBy(g => g.Key switch { ".cpz" => 0, ".lpz" => 1, _ => 2 }).First().ToList();
                if (best.Count > 1) throw new McpException($"The .zip has more than one program ({string.Join(", ", best.Select(e => e.FullName))}). Say which with mainFile.");
                main = best[0];
            }
            RequireProgramType(Leaf(main));
            // The files that go with it are the ones in its folder in the zip (a CI artifact often keeps bin/Release/...).
            var folder = Path.GetDirectoryName(main.FullName.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
            var pick = entries.Where(e => (Path.GetDirectoryName(e.FullName.Replace('\\', '/'))?.Replace('\\', '/') ?? "") == folder).ToList();
            if (pick.Count > MaxFiles) throw new McpException($"Too many files next to {Leaf(main)} in the .zip ({pick.Count}); at most {MaxFiles}.");
            if (pick.Sum(e => e.Length) > limit) throw new McpException($"The .zip's files add up to more than the limit of {limit / 1048576.0:0.#} MB.");
            var files = new List<(string Name, byte[] Data)>();
            foreach (var e in new[] { main }.Concat(pick.Where(x => x != main)))
            {
                var n = SafeName(Leaf(e), "file name in the zip");
                using var s = e.Open();
                using var ms = new MemoryStream();
                var buf = new byte[81920];
                int r;
                while ((r = s.Read(buf)) > 0) { ms.Write(buf, 0, r); if (ms.Length > limit) throw new McpException($"{n} in the .zip is bigger than the limit."); }
                files.Add((n, ms.ToArray()));
            }
            return files;
        }

        static string List(List<ZipArchiveEntry> es) => string.Join(", ", es.Take(20).Select(e => e.FullName)) + (es.Count > 20 ? ", …" : "");
    }

    private sealed class UrlRefusedException(string message) : Exception(message);

    private static T? Find<T>(Exception? e) where T : Exception
    {
        for (; e != null; e = e.InnerException) if (e is T t) return t;
        return null;
    }

    /// <summary>Connects only to addresses the setting allows, checking the address actually connected to (so a name that resolves to a
    /// private address, or changes between look-ups, can't slip through), for the first request and every redirect.</summary>
    private static async ValueTask<Stream> GuardedConnect(SocketsHttpConnectionContext ctx, bool allowPrivate, CancellationToken ct)
    {
        var host = ctx.DnsEndPoint.Host;
        var addrs = IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? new[] { ip } : await Dns.GetHostAddressesAsync(host, ct);
        var ok = addrs.Where(a => Refusal(a, allowPrivate) == null).ToArray();
        if (ok.Length == 0)
            throw new UrlRefusedException(addrs.Length == 0 ? $"{host} has no address." : $"{host} is {Refusal(addrs[0], allowPrivate)}");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ok, ctx.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    /// <summary>Why OpenVP won't connect to this address, or null when it may. Link-local and cloud metadata addresses are always refused;
    /// loopback and private networks unless <c>OpenVP:McpUrlLoad=any</c>.</summary>
    public static string? Refusal(IPAddress a, bool allowPrivate)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = a.GetAddressBytes();
            // NAT64 (64:ff9b::/96) carries an IPv4 address; judge that.
            if (v6[0] == 0 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b && v6.Skip(4).Take(8).All(b => b == 0))
                return Refusal(new IPAddress(v6[12..]), allowPrivate);
            if (a.IsIPv6LinkLocal || (v6[0] == 0xfe && (v6[1] & 0xc0) == 0x80)) return "a link-local address, which is never allowed (it reaches cloud metadata services).";
            if (a.Equals(IPAddress.Parse("fd00:ec2::254"))) return "a cloud metadata address, which is never allowed.";
            if (a.IsIPv6Multicast || a.Equals(IPAddress.IPv6Any) || a.Equals(IPAddress.IPv6None)) return "not an address OpenVP downloads from.";
            if (allowPrivate) return null;
            if (IPAddress.IsLoopback(a)) return "this computer (loopback), which OpenVP:McpUrlLoad=public doesn't allow.";
            if ((v6[0] & 0xfe) == 0xfc || a.IsIPv6SiteLocal) return "a private network address, which OpenVP:McpUrlLoad=public doesn't allow.";
            return null;
        }
        var b = a.GetAddressBytes();
        if (b[0] == 169 && b[1] == 254) return "a link-local address, which is never allowed (it reaches cloud metadata services).";
        if ((b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200) || (b[0] == 168 && b[1] == 63 && b[2] == 129 && b[3] == 16))
            return "a cloud metadata address, which is never allowed.";
        if (b[0] == 0 || b[0] >= 224) return "not an address OpenVP downloads from.";
        if (allowPrivate) return null;
        if (b[0] == 127) return "this computer (loopback), which OpenVP:McpUrlLoad=public doesn't allow.";
        if (b[0] == 10 || (b[0] == 172 && (b[1] & 0xf0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xc0) == 64)
            || (b[0] == 198 && (b[1] & 0xfe) == 18) || (b[0] == 192 && b[1] == 0 && b[2] == 0))
            return "a private network address, which OpenVP:McpUrlLoad=public doesn't allow.";
        return null;
    }
}
