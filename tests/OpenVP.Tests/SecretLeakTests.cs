using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;

namespace OpenVP.Tests;

/// <summary>Saves a marked secret everywhere one can be saved, uses them all, then looks for the marks in everything that leaves the server.</summary>
public static class SecretLeakTests
{
    private static readonly string[] Marks = ["MARK-TKTURL-1x", "MARK-TKTSIGN-2x", "MARK-TKTHEAD-3x", "MARK-CALENDAR-4x", "MARK-TARGET-5x", "MARK-MAILPW-6x", "MARK-NTFY-7x", "MARK-HOOKSIG-8x", "MARK-SLACK-9x", "MARK-MQTT-ax", "MARK-WHSIGN-bx", "MARK-WHHEAD-cx", "MARK-OUTLET-dx", "MARK-OIDC-ex", "MARK-BACKUP-fx"];

    private static void None(string text, string where, params string[] more)
    {
        foreach (var m in Marks.Concat(more)) Assert.True(!text.Contains(m, StringComparison.OrdinalIgnoreCase), $"{m} is in {where}: …{text[Math.Max(0, text.IndexOf(m, StringComparison.OrdinalIgnoreCase) - 100)..][..Math.Min(200, text.Length - Math.Max(0, text.IndexOf(m, StringComparison.OrdinalIgnoreCase) - 100))]}…");
    }

    private static void NoneInZip(byte[] zip, string where, string key, bool skipEncrypted = false)
    {
        using var z = new ZipArchive(new MemoryStream(zip));
        foreach (var e in z.Entries.Where(e => !skipEncrypted || e.FullName != "secrets.enc")) { using var r = new StreamReader(e.Open(), Encoding.Latin1); None(e.FullName + "\n" + r.ReadToEnd(), where + "/" + e.FullName, key); }
    }

    [Test]
    public static void No_saved_secret_shows_up_in_anything_that_leaves()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        var port = IntegrationServiceTests.FreePort(); // nobody listens there: every use fails, and says why
        var u = $"http://127.0.0.1:{port}";
        void Ok((int Status, JsonElement Json, string Text) r, string what) => Assert.True(r.Status == 200, $"{what}: {r.Status} {r.Text}");
        Ok(s.Put("/api/tickets/settings", new { enabled = true, address = $"{u}/desk?key={Marks[0]}", secret = Marks[1], headers = new Dictionary<string, string> { ["Authorization"] = "Basic " + Marks[2] } }), "tickets");
        Ok(s.Put("/api/slots/1/calendar", new { enabled = true, address = $"{u}/{Marks[3]}.ics" }), "calendar");
        var target = s.Post("/api/targets", new { name = "Lobby", url = u, key = Marks[4] }); Ok(target, "target");
        var channels = new List<string>();
        foreach (var c in new object[] { new { type = "email", name = "Mail", host = "127.0.0.1", port, security = "none", username = "u", from = "a@example.org", to = "b@example.org", password = Marks[5] }, new { type = "ntfy", name = "Ntfy", url = u, topic = "room", token = Marks[6] },
            new { type = "webhook", name = "Hook", url = u + "/x", secret = Marks[7] }, new { type = "slack", name = "Slack", url = $"{u}/services/{Marks[8]}" } })
        { var r = s.Post("/api/alerts/channels", c); Ok(r, "channel"); channels.Add(r.Json.GetProperty("channel").GetProperty("id").GetString()!); }
        Ok(s.Put("/api/integrations/mqtt", new { enabled = true, host = "127.0.0.1", port, username = "u", password = Marks[9] }), "mqtt");
        Ok(s.Put("/api/slots/1/integrations", new { webhooks = new[] { new { id = "w1", name = "Hook", url = u + "/w", signal = "toggle_fb", secret = Marks[10], headers = new Dictionary<string, string> { ["X-Api-Key"] = Marks[11] } } } }), "webhook");
        Ok(s.Person.Post("/api/slots/1/power-cycle", new { device = "Codec", off = new { kind = "http", url = u + "/off?p={password}" }, on = new { kind = "http", url = u + "/on?p={password}" }, password = Marks[12] }), "outlet");
        s.App.Services.GetRequiredService<OpenVP.Core.Processor>();
        var backup = s.Put("/api/backups", new { enabled = true, time = "03:00", keepDays = 3, includeSecrets = true, password = Marks[14] });
        var store = new SecretStore(s.Dir); // what is on disk
        foreach (var (name, mark) in new[] { ("tickets.url", Marks[0]), ("mqtt.password", Marks[9]) }) Assert.True(store.Snapshot()[name].Contains(mark), name + " is saved");

        // Use them, and let them fail.
        s.Post("/api/tickets/test"); s.Post($"/api/targets/{target.Json.GetProperty("id").GetString()}/test"); s.Post("/api/slots/1/webhooks/w1/test");
        foreach (var c in channels) s.Post($"/api/alerts/channels/{c}/test");
        // The program and the feed repeat one, as a careless person or program would.
        s.P.Slot(1).Log("Notice", $"Connecting with {Marks[4]}");
        Directory.CreateDirectory(Path.Combine(s.P.Slot(1).Directory, "user"));
        File.WriteAllText(Path.Combine(s.P.Slot(1).Directory, "user", "notes.txt"), "the outlet: " + Marks[12]);
        File.WriteAllText(Path.Combine(s.P.Slot(1).Directory, "user", "fine.txt"), "nothing here");

        // Support bundles, without and with the program's files.
        foreach (var q in new[] { "", "?includeProgram=true" })
        {
            var b = s.Http.GetByteArrayAsync($"{s.Url}/api/slots/1/support-bundle{q}").GetAwaiter().GetResult();
            NoneInZip(b, "the support bundle" + q, s.Key);
            using var z = new ZipArchive(new MemoryStream(b));
            Assert.True(z.Entries.Any(e => e.FullName == "log.txt") && (q == "" || (z.Entries.Any(e => e.FullName.EndsWith("fine.txt")) && z.Entries.Any(e => e.FullName.EndsWith("integrations.json")))), "and it has the rest");
        }
        File.Delete(Path.Combine(s.P.Slot(1).Directory, "user", "notes.txt")); // an export takes a program's own files as they are

        // Everything that can be read over REST, by an Admin, but for the log of the program, which says what the program says.
        var seen = 0;
        foreach (var e in s.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            if (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") != true) continue;
            var path = (e.RoutePattern.RawText ?? "").Replace("{n:int}", "1");
            if (!path.StartsWith("/api/") || path.Contains('{') || path.Contains("stream") || path.Contains("/log") || path.Contains("oidc") || path.Contains("support-bundle") || path.EndsWith("/key")) continue;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                using var r = s.Http.GetAsync(s.Url + path, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult();
                None(r.Content.ReadAsStringAsync().GetAwaiter().GetResult(), "GET " + path);
                seen++;
            }
            catch (OperationCanceledException) { }
        }
        Assert.True(seen > 150, "endpoints read: " + seen);

        // And over MCP: every tool that only reads and needs no more than a slot.
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key } })).GetAwaiter().GetResult();
        var tools = 0;
        foreach (var t in client.ListToolsAsync().GetAwaiter().GetResult())
        {
            if (t.ProtocolTool.Annotations?.ReadOnlyHint != true || t.Name.Contains("log") || t.Name.Contains("wait")) continue;
            var schema = t.JsonSchema;
            if (schema.TryGetProperty("required", out var req) && req.EnumerateArray().Any(x => x.GetString() != "slot")) continue;
            var args = schema.TryGetProperty("properties", out var props) && props.TryGetProperty("slot", out _) ? new Dictionary<string, object?> { ["slot"] = 1 } : new();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { None(string.Concat(client.CallToolAsync(t.Name, args, cancellationToken: cts.Token).AsTask().GetAwaiter().GetResult().Content.OfType<TextContentBlock>().Select(b => b.Text)), "MCP " + t.Name, s.Key); tools++; }
            catch (Exception e) when (e is OperationCanceledException or ModelContextProtocol.McpException) { }
        }
        client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(tools > 20, "tools called: " + tools);

        // Exports: without secrets, and with them only in the encrypted part.
        foreach (var body in new object[] { new { history = true, snapshots = true }, new { history = true, secrets = true, password = "a long password" } })
        {
            var r = s.Http.Send(new HttpRequestMessage(HttpMethod.Post, s.Url + "/api/export") { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
            Assert.True(r.IsSuccessStatusCode, "export");
            NoneInZip(r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), "the export", s.Key, true);
        }

        // Git: the files and the messages.
        if (GitCli.Version() != null)
        {
            var repo = Path.Combine(Paths.TempData(), "repo");
            using var git = new GitConfigSync(s.Dir, 3, () => new SecretStore(s.Dir).Sensitive().Append(s.Key));
            git.Init(repo);
            git.Update(git.Settings with { Enabled = true, Repo = repo });
            var c = git.CommitNow($"Set the key to {Marks[4]}");
            Assert.True(c.Committed && c.Message.Contains("(hidden)"), "committed: " + c.Message);
            foreach (var f in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar))) None(File.ReadAllText(f, Encoding.Latin1), "git: " + f, s.Key);
            None(GitCli.Run(repo, TimeSpan.FromSeconds(20), "log", "-p").Output, "the history of the repository", s.Key);
        }

        // On disk they are only where secrets are kept.
        string[] kept = [Path.Combine("integrations", "secrets.json"), Path.Combine("program01", "devices", "integrations.json"), "openvp.log"];
        foreach (var f in Directory.EnumerateFiles(s.Dir, "*", SearchOption.AllDirectories).Where(f => !kept.Any(f.EndsWith) && !Path.GetRelativePath(s.Dir, f).StartsWith("log")))
            try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(fs, Encoding.Latin1); None(r.ReadToEnd(), f); } catch (IOException) { }
    }
}
