using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The stored log over REST and MCP on a real server: search, paging, summary, settings, and that a slot limit always holds.</summary>
public static class LogApiTests
{
    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static (bool IsError, string Text, JsonElement Json) Tool(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static string Token(OpsTestServer s, string name, string scope, params int[] slots) =>
        s.Post("/api/tokens", slots.Length == 0 ? new { name, scope } : (object)new { name, scope, slots }).Json.GetProperty("token").GetString()!;

    private static (int Status, JsonElement Json, string Text) As(OpsTestServer s, string bearer, HttpMethod m, string path, object? body = null)
    {
        var req = new HttpRequestMessage(m, s.Url + path) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", bearer) } };
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        var r = s.Http.Send(req);
        var text = r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        JsonElement j = default; try { if (text.Length > 0) j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return ((int)r.StatusCode, j, text);
    }

    private static int[] SlotsIn(JsonElement page) => page.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("slot").GetInt32()).Distinct().Order().ToArray();

    private static void Seed(OpsTestServer s)
    {
        for (var i = 1; i <= 5; i++) s.P.Slot(1).Log("Error", $"needle one: retry {i} of 5");
        s.P.Slot(2).Log("Warning", "needle two <b>bold</b>");
        s.P.Slot(3).Log("Info", "needle three");
        // OpenVP's own lines come from inside the core, so this one goes in by the same (internal) door.
        typeof(Processor).GetMethod("WriteLog", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(s.P, [new LogEntry(DateTimeOffset.Now, 0, "Notice", "needle zero")]);
    }

    [Test]
    public static void Log_api_a_slot_limited_token_only_finds_its_own_slots()
    {
        using var s = new OpsTestServer();
        Seed(s);
        Assert.Equal("0,1,2,3", string.Join(",", SlotsIn(s.Get("/api/log/search?text=needle").Json)), "the access key sees every slot and OpenVP's own lines");
        var token = Token(s, "room2", "read-only", 2);

        // However the slot is asked for, only slot 2 comes back; the live log is the yardstick.
        Assert.True(As(s, token, HttpMethod.Get, "/api/log?max=2000").Json.EnumerateArray().All(e => e.GetProperty("slot").GetInt32() == 2), "the live log shows slot 2 only, so not slot 0");
        foreach (var q in new[] { "", "&slot=2", "&slot=1,2,3,0", "&slot=1&slot=2&slot=0", "&order=oldest" })
            Assert.Equal("2", string.Join(",", SlotsIn(As(s, token, HttpMethod.Get, "/api/log/search?text=needle&limit=1000" + q).Json)), "search " + q);
        foreach (var q in new[] { "slot=1", "slot=0", "slot=0,1,3", "slot=1&text=retry&regex=true" })
        {
            var r = As(s, token, HttpMethod.Get, "/api/log/search?" + q);
            Assert.True(r.Status == 200 && r.Json.GetProperty("entries").GetArrayLength() == 0, "nothing of another slot for " + q + ": " + r.Text);
            Assert.Equal(0L, As(s, token, HttpMethod.Get, "/api/log/summary?" + q).Json.GetProperty("lines").GetInt64(), "nor a count for " + q);
        }
        // A cursor from someone who sees everything opens nothing either.
        var cursor = s.Get("/api/log/search?limit=1").Json.GetProperty("nextCursor").GetString();
        Assert.True(SlotsIn(As(s, token, HttpMethod.Get, "/api/log/search?limit=1000&cursor=" + cursor).Json).All(n => n == 2), "with another caller's cursor");
        var sum = As(s, token, HttpMethod.Get, "/api/log/summary?text=needle");
        Assert.True(sum.Json.GetProperty("lines").GetInt64() == 1 && !sum.Text.Contains("retry"), "summary: " + sum.Text);

        using var c = Connect(s, token);
        var all = Tool(c, "query_log", new() { ["text"] = "needle" });
        Assert.True(!all.IsError && string.Join(",", SlotsIn(all.Json)) == "2", "query_log: " + all.Text);
        var groups = Tool(c, "summarize_log", new() { ["text"] = "needle" });
        Assert.True(!groups.IsError && groups.Json.GetProperty("lines").GetInt64() == 1, "summarize_log: " + groups.Text);
        foreach (var tool in new[] { "query_log", "summarize_log" })
            foreach (var n in new[] { 0, 1, 3 })
            {
                var r = Tool(c, tool, new() { ["slot"] = n });
                Assert.True(r.IsError && !r.Text.Contains("needle"), $"{tool} of slot {n} is refused: " + r.Text);
            }

        // The counts are over all slots: a limited account doesn't get them.
        var st = As(s, token, HttpMethod.Get, "/api/log/status");
        Assert.True(st.Status == 200 && st.Json.GetProperty("written").ValueKind == JsonValueKind.Null && st.Json.GetProperty("folder").ValueKind == JsonValueKind.Null, "status: " + st.Text);
        Assert.Equal(0, OpenVP.Server.LogEndpoints.SlotsFor(null, null)!.Count, "nobody known gets no slot");
    }

    [Test]
    public static void Log_api_searches_pages_and_summarizes()
    {
        using var s = new OpsTestServer();
        Seed(s);
        var p1 = s.Get("/api/log/search?text=retry&slot=1&limit=2").Json;
        Assert.Equal("needle one: retry 5 of 5", p1.GetProperty("entries")[0].GetProperty("message").GetString(), "newest first");
        Assert.True(p1.GetProperty("more").GetBoolean(), "more pages");
        var p2 = s.Get("/api/log/search?text=retry&slot=1&limit=2&cursor=" + p1.GetProperty("nextCursor").GetString()).Json;
        Assert.Equal("needle one: retry 3 of 5", p2.GetProperty("entries")[0].GetProperty("message").GetString(), "the next page carries on");
        Assert.Equal(6, s.Get("/api/log/search?text=needle&level=Warning&from=1h").Json.GetProperty("entries").GetArrayLength(), "Warning or worse");
        Assert.Equal(0, s.Get("/api/log/search?text=needle&to=1h").Json.GetProperty("entries").GetArrayLength(), "nothing that old");
        var g = s.Get("/api/log/summary?text=needle").Json;
        Assert.True(g.GetProperty("lines").GetInt64() == 8 && g.GetProperty("groups")[0].GetProperty("pattern").GetString() == "needle one: retry # of #" && g.GetProperty("groups")[0].GetProperty("count").GetInt64() == 5, "grouped: " + g);

        foreach (var bad in new[] { "text=(&regex=true", "level=loud", "limit=0", "limit=5000", "limit=x", "slot=one", "slot=-1", "from=yesterday", "cursor=zz", "order=up", "regex=maybe", "from=1h&to=2h" })
        {
            var r = s.Get("/api/log/search?" + bad);
            Assert.True(r.Status == 400 && r.Json.GetProperty("error").GetString()!.Length > 0, $"{bad} is a 400 with a reason: {r.Status} {r.Text}");
        }
        s.Http.DefaultRequestHeaders.Authorization = null;
        foreach (var path in new[] { "search", "summary", "status" }) Assert.Equal(401, s.Get("/api/log/" + path).Status, path + " needs a sign-in");
    }

    [Test]
    public static void Log_api_mcp_tools_search_and_explain_mistakes()
    {
        using var s = new OpsTestServer();
        Seed(s);
        using var c = Connect(s, Token(s, "reader", "read-only"));
        var tools = c.Client.ListToolsAsync().GetAwaiter().GetResult().ToDictionary(t => t.Name);
        foreach (var t in new[] { "query_log", "summarize_log" }) Assert.True(tools[t].ProtocolTool.Annotations?.ReadOnlyHint == true, t + " is marked read-only, so the hub offers it to readers");
        var q = Tool(c, "query_log", new() { ["text"] = "RETRY", ["slot"] = 1, ["limit"] = 2, ["from"] = "1h" });
        Assert.True(q.Json.GetProperty("entries").GetArrayLength() == 2 && q.Json.GetProperty("more").GetBoolean(), "a page: " + q.Text);
        var next = Tool(c, "query_log", new() { ["text"] = "RETRY", ["slot"] = 1, ["limit"] = 10, ["from"] = "1h", ["cursor"] = q.Json.GetProperty("nextCursor").GetString() });
        Assert.True(next.Json.GetProperty("entries").GetArrayLength() == 3 && !next.Json.GetProperty("more").GetBoolean(), "the rest: " + next.Text);
        Assert.Equal("0", string.Join(",", SlotsIn(Tool(c, "query_log", new() { ["text"] = "needle", ["slot"] = 0 }).Json)), "OpenVP's own lines for an account with no slot limit");
        Assert.Equal(5L, Tool(c, "summarize_log", new() { ["text"] = "needle" }).Json.GetProperty("groups")[0].GetProperty("count").GetInt64(), "the most frequent first");
        Assert.True(Tool(c, "query_log", new() { ["text"] = "(", ["regex"] = true }).Text.Contains("regular expression"), "a bad pattern is explained");
        Assert.True(Tool(c, "query_log", new() { ["from"] = "yesterday" }).Text.Contains("isn't a time"), "and a bad time");
        Assert.True(Tool(c, "query_log", new() { ["slot"] = 99 }).IsError, "no such slot");
        Assert.True(!Tool(c, "read_log", new() { ["slot"] = 1 }).IsError, "read_log is as it was");
    }

    [Test]
    public static void Log_api_settings_are_for_admins_and_the_log_survives_a_restart()
    {
        var dir = Directory.CreateTempSubdirectory("openvp-log-api").FullName;
        var keep = dir + "-copy";
        try
        {
            using (var s = new OpsTestServer(existingData: dir))
            {
                Seed(s);
                Assert.Equal(30, s.Get("/api/log/status").Json.GetProperty("settings").GetProperty("retentionDays").GetInt32(), "default");
                Assert.True(s.Get("/api/log/status").Json.GetProperty("folder").GetString()!.EndsWith("logs"), "an Admin sees the folder");
                foreach (var scope in new[] { "read-only", "operator", "programmer" })
                {
                    var t = Token(s, scope, scope);
                    Assert.Equal(403, As(s, t, HttpMethod.Put, "/api/log/settings", new { retentionDays = 7 }).Status, scope + " can't change it");
                    Assert.True(As(s, t, HttpMethod.Get, "/api/log/status").Json.GetProperty("folder").ValueKind == JsonValueKind.Null, scope + " doesn't see the folder");
                }
                foreach (var bad in new object[] { new { }, new { retentionDays = 0 }, new { retentionDays = "7" }, new { maxTotalMB = 0 }, new { maxTotalMB = 1.5 }, new[] { 1 } })
                    Assert.Equal(400, s.Put("/api/log/settings", bad).Status, JsonSerializer.Serialize(bad));
                Assert.Equal(30, s.Get("/api/log/status").Json.GetProperty("settings").GetProperty("retentionDays").GetInt32(), "a refused change changes nothing");
                Assert.Equal(200, s.Put("/api/log/settings", new { retentionDays = 7 }).Status, "Admin");
                Assert.True(s.Get("/api/activity").Text.Contains("keep 7 days"), "in the activity feed");

                // The log may hold what a program printed, so no export takes it, with or without history.
                var req = new HttpRequestMessage(HttpMethod.Post, s.Url + "/api/export") { Content = new StringContent("{\"history\":true}", Encoding.UTF8, "application/json") };
                using var zip = new ZipArchive(new MemoryStream(s.Http.Send(req).Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()));
                Assert.True(zip.Entries.Count > 0 && !zip.Entries.Any(e => e.FullName.Contains("logs/") || e.FullName.EndsWith(".jsonl") && e.FullName.Contains("log-")), "not exported: " + string.Join(", ", zip.Entries.Select(e => e.FullName)));

                s.App.StopAsync().GetAwaiter().GetResult();   // the data folder goes with the server, so carry on with a copy
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(keep, Path.GetRelativePath(dir, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to);
                }
            }
            using var again = new OpsTestServer(existingData: keep, more: "--OpenVP:LogMaxTotalMB=50");
            Assert.Equal(8, again.Get("/api/log/search?text=needle").Json.GetProperty("entries").GetArrayLength(), "every line is there after a restart");
            var set = again.Get("/api/log/status").Json.GetProperty("settings");
            Assert.True(set.GetProperty("retentionDays").GetInt32() == 7 && set.GetProperty("maxTotalMB").GetInt32() == 50, "saved where it was set, else from the configuration: " + set);
        }
        finally { foreach (var d in new[] { dir, keep }) try { Directory.Delete(d, true); } catch (IOException) { } }
    }

    [Test]
    public static void Log_api_says_when_the_store_is_off()
    {
        using var s = new OpsTestServer(more: "--OpenVP:LogStore=false");
        foreach (var path in new[] { "search", "summary", "status" }) Assert.Equal(404, s.Get("/api/log/" + path).Status, path);
        Assert.Equal(404, s.Put("/api/log/settings", new { retentionDays = 7 }).Status, "settings");
        using var c = Connect(s, s.Key);
        Assert.True(Tool(c, "query_log", new()).Text.Contains("OpenVP:LogStore"), "the tool says which setting");
        Assert.True(!Directory.Exists(Path.Combine(s.Dir, "logs")), "and nothing is written");
        Assert.Equal(200, s.Get("/api/log").Status, "the live log still works");
    }
}
