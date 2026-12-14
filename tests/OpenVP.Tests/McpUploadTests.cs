using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenVP.Tests;

/// <summary>Loading and checking programs over MCP from an assistant that isn't on the OpenVP computer: base64 uploads, URL downloads, the pre-load check.</summary>
public static class McpUploadTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer } });
        return new Conn(McpClient.CreateAsync(transport).GetAwaiter().GetResult());
    }

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static string SmwDir => Path.Combine(Paths.RepoRoot, "samples", "SimplWindows");
    private static string B64(string path) => Convert.ToBase64String(File.ReadAllBytes(path));
    private static object File64(string name, string path) => new Dictionary<string, object?> { ["name"] = name, ["base64"] = B64(path) };

    [Test]
    public static void Upload_program_loads_the_simpl_sharp_dll_and_the_smw_with_its_sidecar()
    {
        using var s = new OpsTestServer();
        using var c = Connect(s, s.Key);
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToHashSet();
        foreach (var t in new[] { "upload_program", "load_program_from_url", "check_compatibility", "get_unsupported" })
            Assert.True(tools.Contains(t), "tool " + t);

        var dll = Paths.SampleDll;
        var pdb = Path.ChangeExtension(dll, ".pdb");
        var companions = File.Exists(pdb) ? new object[] { File64("SampleProgram.pdb", pdb) } : Array.Empty<object>();
        var up = Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "SampleProgram.dll", ["contentBase64"] = B64(dll), ["companions"] = companions });
        Assert.True(!up.IsError && up.Json.GetProperty("state").GetString() == "Running", "the SIMPL# sample runs: " + up.Text);
        Assert.True(!Call(c, "list_controls", new() { ["slot"] = 1 }).IsError, "its controls list");

        var smw = Call(c, "upload_program", new()
        {
            ["slot"] = 2, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = B64(Path.Combine(SmwDir, "SampleProgram.smw")),
            ["companions"] = new[] { File64("SampleProgram.openvp.json", Path.Combine(SmwDir, "SampleProgram.openvp.json")) }
        });
        Assert.True(!smw.IsError && smw.Json.GetProperty("state").GetString() == "Running", "the .smw sample runs: " + smw.Text);
        var controls = Call(c, "list_controls", new() { ["slot"] = 2, ["search"] = "toggle" });
        Assert.True(!controls.IsError && controls.Text.Contains("toggle_press"), "its controls list: " + controls.Text);
        var press = Call(c, "press_button", new() { ["slot"] = 2, ["control"] = "toggle_press" });
        Assert.True(!press.IsError && press.Text.Contains("toggle_fb"), "and a press works: " + press.Text);

        // The same path as the console's upload: the files are in the slot's folder, the version is kept, and the feed says MCP.
        Assert.True(File.Exists(Path.Combine(s.Dir, "uploads", "slot02", "SampleProgram.openvp.json")), "the sidecar went with it");
        Assert.True(s.Get("/api/activity").Text.Contains("Loaded SampleProgram.smw into slot 2"), "activity entry");
        Assert.True(s.Get("/api/activity").Text.Contains("(MCP)"), "marked MCP");

        // Loading again over the first keeps a snapshot, so Undo works.
        Assert.True(!Call(c, "upload_program", new() { ["slot"] = 2, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = B64(Path.Combine(SmwDir, "SampleProgram.smw")) }).IsError, "reload");
        Assert.True(s.Get("/api/slots/2/snapshots").Text.Contains("SampleProgram"), "a snapshot of the old program: " + s.Get("/api/slots/2/snapshots").Text);
    }

    [Test]
    public static void Upload_program_refuses_paths_in_names_oversized_files_and_callers_who_cant_load()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpUploadMaxMB=1");
        using var c = Connect(s, s.Key);
        var smw = B64(Path.Combine(SmwDir, "SampleProgram.smw"));
        foreach (var bad in new[] { "../evil.smw", "..\\evil.smw", "sub/evil.smw", "/tmp/evil.smw", "C:evil.smw", "..", ".smw" })
        {
            var r = Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = bad, ["contentBase64"] = smw });
            Assert.True(r.IsError && r.Text.Contains("isn't allowed"), $"main name {bad} refused: " + r.Text);
        }
        foreach (var bad in new[] { "../../x.openvp.json", "a/b.sig", "..\\x.sig" })
        {
            var r = Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = smw, ["companions"] = new[] { new Dictionary<string, object?> { ["name"] = bad, ["base64"] = "AAAA" } } });
            Assert.True(r.IsError && r.Text.Contains("isn't allowed"), $"companion name {bad} refused: " + r.Text);
        }
        Assert.Equal(OpenVP.Core.SlotState.Empty, s.P.Slot(1).State, "nothing was loaded");
        Assert.True(Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "notes.txt", ["contentBase64"] = smw }).Text.Contains("isn't a program"), "a .txt isn't a program");
        Assert.True(Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = "not base64!" }).Text.Contains("base64"), "bad base64");

        var big = Convert.ToBase64String(new byte[2 * 1024 * 1024]);
        var tooBig = Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "Big.cpz", ["contentBase64"] = big });
        Assert.True(tooBig.IsError && tooBig.Text.Contains("too big") && tooBig.Text.Contains("1 MB"), "over the limit: " + tooBig.Text);
        var split = Call(c, "upload_program", new() { ["slot"] = 1, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = smw,
            ["companions"] = new[] { new Dictionary<string, object?> { ["name"] = "a.dll", ["base64"] = Convert.ToBase64String(new byte[600_000]) }, new Dictionary<string, object?> { ["name"] = "b.dll", ["base64"] = Convert.ToBase64String(new byte[600_000]) } } });
        Assert.True(split.IsError && split.Text.Contains("too big"), "the limit is for all files together: " + split.Text);

        string Token(object body) => s.Post("/api/tokens", body).Json.GetProperty("token").GetString()!;
        using var op = Connect(s, Token(new { name = "op", scope = "operator" }));
        var denied = Call(op, "upload_program", new() { ["slot"] = 1, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = smw });
        Assert.True(denied.IsError && denied.Text.Contains("LoadProgram"), "an operator can't upload: " + denied.Text);
        Assert.True(Call(op, "check_compatibility", new() { ["fileName"] = "SampleProgram.smw", ["contentBase64"] = smw }).Text.Contains("LoadProgram"), "or check (as /api/check)");
        Assert.True(!Call(op, "list_slots", new()).IsError, "but can still look");

        Assert.Equal(200, s.Post("/api/slots/2/lock", new { reason = "live" }).Status, "lock slot 2");
        using var tech = Connect(s, Token(new { name = "prog", scope = "programmer" }));
        var locked = Call(tech, "upload_program", new() { ["slot"] = 2, ["fileName"] = "SampleProgram.smw", ["contentBase64"] = smw });
        Assert.True(locked.IsError && locked.Text.Contains("locked", StringComparison.OrdinalIgnoreCase), "a locked slot refuses an upload: " + locked.Text);
    }

    [Test]
    public static void Check_compatibility_gives_the_verdict_without_loading_and_get_unsupported_reads_a_slot()
    {
        using var s = new OpsTestServer();
        using var c = Connect(s, s.Key);
        var check = Call(c, "check_compatibility", new()
        {
            ["fileName"] = "SampleProgram.smw", ["contentBase64"] = B64(Path.Combine(SmwDir, "SampleProgram.smw")),
            ["companions"] = new[] { File64("SampleProgram.openvp.json", Path.Combine(SmwDir, "SampleProgram.openvp.json")) }
        });
        Assert.True(!check.IsError && check.Json.GetProperty("verdict").GetString() is "will-run" or "partly", "a verdict for the .smw: " + check.Text);
        Assert.True(check.Json.GetProperty("headline").GetString()!.StartsWith("Will"), "with the console's headline: " + check.Text);
        Assert.Equal(OpenVP.Core.SlotState.Empty, s.P.Slot(1).State, "nothing loaded");

        var dll = Call(c, "check_compatibility", new() { ["fileName"] = "SampleProgram.dll", ["contentBase64"] = B64(Paths.SampleDll) });
        Assert.True(!dll.IsError && dll.Json.GetProperty("kind").GetString() == "SIMPL#", "the SIMPL# sample is read: " + dll.Text);

        var junk = Call(c, "check_compatibility", new() { ["fileName"] = "Junk.dll", ["contentBase64"] = Convert.ToBase64String(Encoding.ASCII.GetBytes("not a program")) });
        Assert.True(!junk.IsError && junk.Json.GetProperty("verdict").GetString() == "wont-run", "junk won't run: " + junk.Text);

        var byPath = Call(c, "check_compatibility", new() { ["path"] = Path.Combine(SmwDir, "SampleProgram.smw") });
        Assert.True(!byPath.IsError && byPath.Json.GetProperty("verdict").GetString() is "will-run" or "partly", "a path on this computer: " + byPath.Text);
        Assert.True(Call(c, "check_compatibility", new()).IsError, "nothing to check is an error");

        s.LoadSample(1);
        var un = Call(c, "get_unsupported", new() { ["slot"] = 1 });
        Assert.True(!un.IsError && un.Json.GetProperty("verdict").GetString() is "will-run" or "partly" && un.Json.TryGetProperty("unsupported", out _) && un.Json.GetProperty("report").GetString()!.Length > 0, "the loaded slot's list: " + un.Text);
        Assert.True(Call(c, "get_unsupported", new() { ["slot"] = 2 }).Text.Contains("no program"), "an empty slot says so");
    }

    /// <summary>A small web server on this computer: serves a .zip of the .smw sample (bearer token required), the SIMPL# DLL, and a too-big file.</summary>
    private sealed class Files : IDisposable
    {
        private readonly HttpListener _l = new();
        public readonly int Port = IntegrationServiceTests.FreePort();
        public readonly List<string?> Auth = new();
        public string Url => $"http://127.0.0.1:{Port}";

        public Files()
        {
            var zip = new MemoryStream();
            using (var a = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            {
                a.CreateEntryFromFile(Path.Combine(SmwDir, "SampleProgram.smw"), "bin/SampleProgram.smw");
                a.CreateEntryFromFile(Path.Combine(SmwDir, "SampleProgram.openvp.json"), "bin/SampleProgram.openvp.json");
                a.CreateEntryFromFile(Path.Combine(SmwDir, "SampleProgram.smw"), "other/Old.txt");
            }
            var routes = new Dictionary<string, (byte[] Data, string? Name, bool Private)>
            {
                ["/artifacts/42/zip"] = (zip.ToArray(), "build.zip", true),
                ["/SampleProgram.dll"] = (File.ReadAllBytes(Paths.SampleDll), null, false),
                ["/Big.cpz"] = (new byte[2 * 1024 * 1024], null, false),
            };
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await _l.GetContextAsync(); } catch { return; }
                    var auth = ctx.Request.Headers["Authorization"];
                    lock (Auth) Auth.Add(auth);
                    if (!routes.TryGetValue(ctx.Request.Url!.AbsolutePath, out var r)) ctx.Response.StatusCode = 404;
                    else if (r.Private && auth != "Bearer s3cret-token") ctx.Response.StatusCode = 401;
                    else
                    {
                        if (r.Name != null) ctx.Response.AddHeader("Content-Disposition", $"attachment; filename={r.Name}");
                        ctx.Response.ContentLength64 = r.Data.Length;
                        try { await ctx.Response.OutputStream.WriteAsync(r.Data); } catch { }
                    }
                    try { ctx.Response.Close(); } catch { }
                }
            });
        }

        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    [Test]
    public static void Load_program_from_url_downloads_a_zip_or_a_file_with_a_token_and_refuses_private_addresses()
    {
        using var web = new Files();
        using (var s = new OpsTestServer(more: new[] { "--OpenVP:McpUrlLoad=any", "--OpenVP:McpUploadMaxMB=1" }))
        using (var c = Connect(s, s.Key))
        {
            var noToken = Call(c, "load_program_from_url", new() { ["slot"] = 1, ["url"] = web.Url + "/artifacts/42/zip" });
            Assert.True(noToken.IsError && noToken.Text.Contains("401"), "a private download needs the token: " + noToken.Text);

            var zip = Call(c, "load_program_from_url", new() { ["slot"] = 1, ["url"] = web.Url + "/artifacts/42/zip", ["token"] = "s3cret-token" });
            Assert.True(!zip.IsError && zip.Json.GetProperty("state").GetString() == "Running", "the .smw from the zip runs: " + zip.Text);
            Assert.True(zip.Text.Contains("SampleProgram.openvp.json") && !zip.Text.Contains("Old.txt"), "with the files in its folder only: " + zip.Text);
            Assert.True(Call(c, "list_controls", new() { ["slot"] = 1, ["search"] = "toggle" }).Text.Contains("toggle_press"), "and its controls");

            var dll = Call(c, "load_program_from_url", new() { ["slot"] = 2, ["url"] = web.Url + "/SampleProgram.dll" });
            Assert.True(!dll.IsError && dll.Json.GetProperty("state").GetString() == "Running", "a file straight from its address: " + dll.Text);

            var big = Call(c, "load_program_from_url", new() { ["slot"] = 3, ["url"] = web.Url + "/Big.cpz" });
            Assert.True(big.IsError && big.Text.Contains("too big"), "the size limit holds for downloads: " + big.Text);

            var check = Call(c, "check_compatibility", new() { ["url"] = web.Url + "/artifacts/42/zip", ["token"] = "s3cret-token" });
            Assert.True(!check.IsError && check.Json.GetProperty("verdict").GetString() is "will-run" or "partly", "check from a url: " + check.Text);

            var activity = s.Get("/api/activity").Text;
            Assert.True(activity.Contains("downloaded from 127.0.0.1") && !activity.Contains("s3cret"), "the feed says where from and never shows the token");
            Assert.True(!File.ReadAllText(Path.Combine(s.Dir, "activity.jsonl")).Contains("s3cret"), "nor does the activity file");

            var meta = Call(c, "load_program_from_url", new() { ["slot"] = 3, ["url"] = "http://169.254.169.254/latest/meta-data/x.cpz" });
            Assert.True(meta.IsError && meta.Text.Contains("link-local"), "cloud metadata is refused even with McpUrlLoad=any: " + meta.Text);
            Assert.True(Call(c, "load_program_from_url", new() { ["slot"] = 3, ["url"] = "http://[fe80::1]/x.cpz" }).Text.Contains("link-local"), "IPv6 link-local too");
            Assert.True(Call(c, "load_program_from_url", new() { ["slot"] = 3, ["url"] = "file:///etc/passwd" }).Text.Contains("http"), "only http(s)");
        }

        using (var s = new OpsTestServer())
        using (var c = Connect(s, s.Key))
        {
            var local = Call(c, "load_program_from_url", new() { ["slot"] = 1, ["url"] = web.Url + "/SampleProgram.dll" });
            Assert.True(local.IsError && local.Text.Contains("loopback"), "by default only public addresses: " + local.Text);
            var byName = Call(c, "load_program_from_url", new() { ["slot"] = 1, ["url"] = $"http://localhost:{web.Port}/SampleProgram.dll" });
            Assert.True(byName.IsError && byName.Text.Contains("loopback"), "also when given by name (checked at connect time): " + byName.Text);
            Assert.Equal(OpenVP.Core.SlotState.Empty, s.P.Slot(1).State, "nothing loaded");
        }

        using (var s = new OpsTestServer(more: "--OpenVP:McpUrlLoad=off"))
        using (var c = Connect(s, s.Key))
            Assert.True(Call(c, "load_program_from_url", new() { ["slot"] = 1, ["url"] = "https://example.com/x.cpz" }).Text.Contains("switched off"), "off is off");
    }

    [Test]
    public static void Upload_name_and_address_checks()
    {
        foreach (var ok in new[] { "Room.cpz", "My Room v2.lpz", "SampleProgram.openvp.json" })
            Assert.Equal(ok, OpenVP.Server.Mcp.OpenVpTools.SafeName(ok, "name"), ok);
        bool Refused(string ip, bool any) => OpenVP.Server.Mcp.OpenVpTools.Refusal(IPAddress.Parse(ip), any) != null;
        foreach (var ip in new[] { "169.254.169.254", "fe80::1", "fd00:ec2::254", "100.100.100.200", "::ffff:169.254.169.254", "64:ff9b::a9fe:a9fe", "0.0.0.0", "224.0.0.1" })
            Assert.True(Refused(ip, true), ip + " is always refused");
        foreach (var ip in new[] { "127.0.0.1", "::1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "100.64.0.1", "fd12::1", "::ffff:10.0.0.1" })
            Assert.True(Refused(ip, false) && !Refused(ip, true), ip + " is private: refused by default, allowed with any");
        foreach (var ip in new[] { "140.82.112.3", "2606:4700::1111", "8.8.8.8" })
            Assert.True(!Refused(ip, false), ip + " is public");
    }
}
