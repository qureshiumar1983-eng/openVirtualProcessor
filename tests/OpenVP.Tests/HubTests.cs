using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;
using OpenVP.Hub;

namespace OpenVP.Tests;

/// <summary>The hub without the MCP SDK: a real hub web server, and sites that are real <see cref="SiteConnector"/>s with a stand-in for OpenVP's tools.</summary>
public static class HubTests
{
    /// <summary>A hub on a free port with three tools. <c>/mcp</c> just says who the caller is.</summary>
    internal sealed class TestHub : IDisposable
    {
        public WebApplication App; public string Url, Dir; public HubServices S; public HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
        private readonly bool _keep;

        public TestHub(string? dir = null, int port = 0, bool keep = false, params string[] more)
        {
            Dir = dir ?? Directory.CreateTempSubdirectory("openvp-hub").FullName; _keep = keep;
            if (port == 0) { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
            Url = "http://127.0.0.1:" + port;
            static JsonObject T(string name, bool read) => (JsonObject)JsonNode.Parse("""{"name":"NAME","description":"d","inputSchema":{"type":"object","properties":{"slot":{"type":"integer"}},"required":["slot"]},"annotations":{"readOnlyHint":READ}}""".Replace("NAME", name).Replace("READ", read ? "true" : "false"))!;
            App = HubServer.Create([$"--urls={Url}", $"--Hub:DataDirectory={Dir}", "--Hub:CallTimeoutSeconds=5", "--Logging:LogLevel:Default=Warning", .. more],
                [T("read_log", true), T("press_button", false), T("start_cip_probe", false)], null, app => app.MapPost("/mcp", () => HubCaller.Current!.Value.Person.Name));
            App.StartAsync().GetAwaiter().GetResult();
            S = App.Services.GetRequiredService<HubServices>();
        }

        public (int Status, JsonElement Json) Admin(HttpMethod m, string path, object? body = null, string? key = null)
        {
            var r = new HttpRequestMessage(m, Url + "/admin/api" + path) { Content = body == null ? null : JsonContent.Create(body) };
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? S.AdminKey);
            using var a = Http.Send(r); var t = a.Content.ReadAsStringAsync().Result;
            return ((int)a.StatusCode, t.Length == 0 ? default : JsonDocument.Parse(t).RootElement.Clone());
        }

        public string AddSite(string name) => Admin(HttpMethod.Post, "/sites", new { name }).Json.GetProperty("code").GetString()!;
        public HubPerson Person(string name, string scope = "programmer", string[]? sites = null) => S.Store.AddPerson(name, scope, sites).Person;
        public JsonObject Call(HubPerson who, string tool, string json) => S.Router.CallAsync(S.Store.Person(who.Id)!, "1.2.3.4", tool, (JsonObject)JsonNode.Parse(json)!, default).GetAwaiter().GetResult();
        public void Stop() { using var t = new CancellationTokenSource(3000); try { App.StopAsync(t.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { } App.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        public void Dispose() { Stop(); Http.Dispose(); if (!_keep) try { Directory.Delete(Dir, true); } catch { } }
    }

    internal sealed class TestSite : IDisposable
    {
        public readonly string Dir = Directory.CreateTempSubdirectory("openvp-site").FullName;
        public readonly List<SiteCall> Calls = new();
        public Func<SiteCall, CancellationToken, Task<string>> Answer = (c, _) => Task.FromResult("done " + c.Tool);
        public SiteConnector C;

        public TestSite(string? instance = null)
        {
            C = new SiteConnector(Dir, new SecretStore(Dir), instance ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(12)), "0.2.0", async (c, ct) =>
            {
                lock (Calls) Calls.Add(c);
                return JsonSerializer.SerializeToElement(new { content = new[] { new { type = "text", text = await Answer(c, ct) } } });
            }, () => [new HubProgram(1, "Boardroom", "Room.lpz", "Running"), new HubProgram(2, null, "Lobby.lpz", "Stopped")]);
            C.Start();
        }

        public TestSite Join(TestHub h, string name, string scope = "read-only", int[]? slots = null)
        {
            C.EnrollAsync(h.Url, h.AddSite(name), scope, slots, 10).GetAwaiter().GetResult();
            Assert.Eventually(() => C.Status().State == "connected", name + " connects: " + C.Status().Message, 5000);
            return this;
        }
        public void Dispose() { C.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static string All(JsonObject r) => string.Join("\n", r["content"]!.AsArray().Select(c => (string)c!["text"]!));
    private static bool Err(JsonObject r) => r["isError"] is { } e && (bool)e;

    [Test]
    public static void Hub_sends_a_call_to_the_named_site_only()
    {
        using var h = new TestHub(); using var a = new TestSite(); using var b = new TestSite();
        a.Join(h, "Torys – 6th floor"); b.Join(h, "GS1 Don Mills");
        var p = h.Person("Umar");
        var list = JsonNode.Parse(All(h.Call(p, "list_sites", "{}")))!;
        Assert.Equal(2, (int)list["online"]!, "both online");
        Assert.Equal("gs1-don-mills,torys-6th-floor", string.Join(",", list["sites"]!.AsArray().Select(s => (string)s!["site"]!)), "ids come from the names");
        Assert.Equal("read-only", (string)list["sites"]![0]!["yourAccess"]!, "the site's limit shows");

        var r = h.Call(p, "read_log", """{"site":"torys-6th-floor","slot":1}""");
        Assert.True(!Err(r) && All(r) == "Site: Torys – 6th floor (torys-6th-floor)\ndone read_log", "answered, naming the site: " + r);
        Assert.True(a.Calls.Count == 1 && b.Calls.Count == 0, "only the named site was called");
        Assert.True(a.Calls[0].User == "Umar" && !a.Calls[0].Arguments.TryGetProperty("site", out _) && a.Calls[0].Arguments.GetProperty("slot").GetInt32() == 1, "the arguments arrive without 'site'");
        Assert.True(!Err(h.Call(p, "read_log", """{"site":"GS1 don mills","slot":1}""")) && b.Calls.Count == 1, "the exact name works in any case");
        foreach (var bad in new[] { "torys", "gs1", "", "torys-6th-floor2" }) Assert.True(Err(h.Call(p, "read_log", $$"""{"site":"{{bad}}","slot":1}""")), $"'{bad}' is refused, not guessed");
        Assert.True(Err(h.Call(p, "read_log", """{"slot":1}""")), "a call with no site is refused");
        Assert.Equal(1, JsonNode.Parse(All(h.Call(p, "list_sites", """{"search":"torys"}""")))!["sites"]!.AsArray().Count, "search");
        Assert.True(h.S.Audit.Query(new AuditFilter { Action = "hub.call" }).Any(e => e.User == "Umar" && e.Text.Contains("Torys") && e.Slot == 1 && e.Detail == "ok"), "calls are audited");
    }

    [Test]
    public static void Hub_page_starts_and_cancels_a_fleet_run()
    {
        using var h = new TestHub(); using var a = new TestSite(); a.Join(h, "Torys");
        a.Answer = async (c, ct) => { if (c.Tool == "get_room_health") { await Task.Delay(-1, ct); } return "{}"; };
        Assert.Equal(401, h.Admin(HttpMethod.Post, "/fleet/runs", new { }, h.S.Store.AddPerson("P", "programmer", null).Token).Status, "admin key only");
        Assert.Equal(400, h.Admin(HttpMethod.Post, "/fleet/runs", new { sites = Array.Empty<string>() }).Status, "no site chosen isn't everywhere");
        Assert.Equal(400, h.Admin(HttpMethod.Post, "/fleet/runs", new { what = "check", check = "x" }).Status, "a check needs its sites");
        var r = h.Admin(HttpMethod.Post, "/fleet/runs", new { what = "health", sites = new[] { "torys" } });
        Assert.Equal(202, r.Status, "started"); var id = r.Json.GetProperty("id").GetString();
        Assert.Eventually(() => a.Calls.Count == 1, "the site is asked", 5000);
        Assert.True(a.Calls[0] is { User: "Hub admin", Scope: Scope.ReadOnly }, "as the admin, reading only");
        Assert.Equal(1, h.Admin(HttpMethod.Get, "/fleet/runs").Json.GetArrayLength(), "listed");
        Assert.Equal(200, h.Admin(HttpMethod.Post, $"/fleet/runs/{id}/cancel").Status, "cancel");
        Assert.Eventually(() => h.Admin(HttpMethod.Get, $"/fleet/runs/{id}").Json.GetProperty("state").GetString() == "cancelled", "ended", 5000);
        Assert.Equal(404, h.Admin(HttpMethod.Get, "/fleet/runs/nope").Status, "unknown");
    }

    [Test]
    public static void Hub_tools_need_a_site_and_fit_the_person()
    {
        using var h = new TestHub();
        var tools = h.S.Router.Tools(h.Person("Op", "operator"));
        Assert.Equal("list_sites,get_fleet_health,get_fleet_desk,fleet_run,read_log,press_button", string.Join(",", tools.Select(t => (string)t["name"]!)), "tools, without the CIP probe");
        var schema = tools[4]["inputSchema"]!;
        Assert.True((string)schema["required"]![0]! == "site" && (string)schema["required"]![1]! == "slot" && schema["properties"]!["site"] != null, "site is required: " + schema);
        var reader = h.Person("Reader", "read-only");
        Assert.Equal("list_sites,get_fleet_health,get_fleet_desk,fleet_run,read_log", string.Join(",", h.S.Router.Tools(reader).Select(t => (string)t["name"]!)), "a reader isn't offered presses");
        using var s = new TestSite(); s.Join(h, "Site", "programmer");
        Assert.True(Err(h.Call(reader, "press_button", """{"site":"site","slot":1}""")) && s.Calls.Count == 0, "and can't call them anyway");
        Assert.True(Err(h.Call(h.Person("P"), "start_cip_probe", """{"site":"site","slot":1}""")) && s.Calls.Count == 0, "nobody can call a probe tool");
    }

    [Test]
    public static void Hub_the_lower_access_counts_and_the_site_decides()
    {
        using var h = new TestHub(); using var s = new TestSite(); s.Join(h, "Site");
        var prog = h.Person("Prog"); var op = h.Person("Op", "operator");
        h.Call(prog, "press_button", """{"site":"site","slot":1}""");
        Assert.Equal(Scope.ReadOnly, s.Calls[^1].Scope, "a new site is read-only even for a programmer");
        void Set(string scope, int[]? slots) { s.C.Update(null, scope, true, slots, 10); Assert.Eventually(() => s.C.Status().State == "connected" && h.S.Sessions.Online("site")?.Scope == scope, "reconnects with " + scope, 5000); }
        Set("programmer", [2]);
        h.Call(prog, "press_button", """{"site":"site","slot":1}"""); Assert.True(s.Calls[^1].Scope == Scope.Programmer && s.Calls[^1].Slots!.Single() == 2, "raised, one slot");
        h.Call(op, "press_button", """{"site":"site","slot":1}"""); Assert.Equal(Scope.Operator, s.Calls[^1].Scope, "the person's lower access counts");
        var programs = JsonNode.Parse(All(h.Call(prog, "list_sites", "{}")))!["sites"]![0]!["programs"]!.AsArray();
        Assert.True(programs.Count == 1 && (int)programs[0]!["slot"]! == 2, "slots that aren't shared aren't listed");
        Assert.Throws<ArgumentException>(() => s.C.Update(null, "admin", false, null, 10));
        Assert.Throws<ArgumentException>(() => s.C.Update(null, "eisc-link", false, null, 10));
        Assert.Throws<ArgumentException>(() => h.Person("Boss", "admin"));
        foreach (var x in new[] { Scope.ReadOnly, Scope.Operator, Scope.Programmer }) foreach (var y in new[] { Scope.ReadOnly, Scope.Operator, Scope.Programmer })
            Assert.Equal((Scope)Math.Min((int)x, (int)y), HubLink.Lower(x, y), $"{x} and {y}");
    }

    [Test]
    public static void Hub_site_refuses_a_hub_that_claims_too_much()
    {
        // A stand-in for a hub that was taken over: it asks for admin and for a level nobody knows.
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var got = new List<HubFrame>();
        var app = WebApplication.Create([$"--urls=http://127.0.0.1:{port}", "--Logging:LogLevel:Default=Warning"]);
        app.UseWebSockets();
        app.MapPost("/site/enroll", () => Results.Json(new { siteId = "x", name = "X", key = "k" }));
        app.Map("/site/link", async (HttpContext c) =>
        {
            using var ws = await c.WebSockets.AcceptWebSocketAsync(); var ch = new HubChannel(ws);
            await ch.ReceiveAsync(default); await ch.SendAsync(new HubFrame { T = "welcome", V = 1, Name = "X" }, default);
            foreach (var (id, scope) in new[] { (1, "admin"), (2, "root"), (3, "programmer") }) await ch.SendAsync(new HubFrame { T = "call", Id = id, User = "u", Scope = scope, Tool = "read_log" }, default);
            while (got.Count < 3 && await ch.ReceiveAsync(default) is { } f) lock (got) got.Add(f);
        });
        app.StartAsync().GetAwaiter().GetResult();
        using var s = new TestSite();
        s.C.EnrollAsync($"http://127.0.0.1:{port}", "c", "operator", null, 10).GetAwaiter().GetResult();
        Assert.Eventually(() => { lock (got) return got.Count == 3; }, "three answers", 5000);
        Assert.True(got.Count(f => f.Error != null) == 2 && s.Calls.Count == 1 && s.Calls[0].Scope == Scope.Operator, "admin and unknown levels are refused, programmer is cut to operator");
        s.C.Dispose(); app.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    [Test]
    public static void Hub_codes_work_once_and_expire()
    {
        var now = DateTimeOffset.UtcNow; var dir = Directory.CreateTempSubdirectory("openvp-hubstore").FullName;
        var st = new HubStore(dir, () => now); const string inst = "0123456789abcdef";
        var (site, code) = st.AddSite("A");
        Assert.True(st.Enroll("AAAAA-AAAAA", inst, "1") == null && st.Enroll("", inst, "1") == null && st.Enroll(null, inst, "1") == null && st.Enroll(code, "short", "1") == null, "wrong codes");
        var done = st.Enroll(code.ToLowerInvariant().Replace("-", " "), inst, "1");
        Assert.True(st.SiteForKey(done!.Value.Key)?.Id == site.Id, "the code works however it's typed");
        Assert.True(st.Enroll(code, inst, "1") == null, "once");
        var next = st.NewCode(site.Id)!.Value;
        Assert.True(st.SiteForKey(done.Value.Key) != null, "the old key works until the new code is used");
        now += TimeSpan.FromHours(25);
        Assert.True(st.Enroll(next.Code, inst, "1") == null, "codes expire");
        var third = st.Enroll(st.NewCode(site.Id)!.Value.Code, inst, "1");
        Assert.True(st.SiteForKey(done.Value.Key) == null && st.SiteForKey(third!.Value.Key) != null, "the new key replaces the old one");
        Assert.True(new HubStore(dir).SiteForKey(third.Value.Key) != null, "it's saved");
        var text = File.ReadAllText(Path.Combine(dir, "hub.json"));
        Assert.True(!text.Contains(third.Value.Key), "the key itself isn't");
        Assert.Throws<ArgumentException>(() => st.AddSite("a"));
        Assert.Equal("a-b", st.AddSite("A/B").Site.Id, "slug"); Assert.Equal("a-b-2", st.AddSite("A B").Site.Id, "a second one with the same letters");
        Assert.Throws<ArgumentException>(() => st.AddSite("a-b-2"));
        File.WriteAllText(Path.Combine(dir, "hub.json"), "{ damaged");
        Assert.Throws<InvalidDataException>(() => new HubStore(dir));
        Directory.Delete(dir, true);
    }

    [Test]
    public static void Hub_removed_site_is_cut_off()
    {
        using var h = new TestHub(); using var s = new TestSite(); s.Join(h, "Site");
        Assert.Equal(204, h.Admin(HttpMethod.Delete, "/sites/site").Status, "removed");
        Assert.Eventually(() => s.C.Status().State == "refused", "the site is told its key no longer works: " + s.C.Status().Message, 8000);
        Assert.True(h.S.Sessions.Online("site") == null, "offline");
        s.Join(h, "Site again");
        Assert.Eventually(() => h.S.Sessions.Online("site-again") != null, "a new code brings it back");
        s.C.Leave();
        Assert.Eventually(() => h.S.Sessions.Online("site-again") == null, "leaving ends the link");
        Assert.True(s.C.Status().State == "none" && !File.Exists(Path.Combine(s.Dir, "hub-link.json")) && !new SecretStore(s.Dir).Has(SiteConnector.KeyName), "and forgets the key");
    }

    [Test]
    public static void Hub_key_copied_to_another_installation_is_refused()
    {
        using var h = new TestHub(); using var s = new TestSite(); s.Join(h, "Site");
        using var ws = new ClientWebSocket(); ws.Options.SetRequestHeader("Authorization", "Bearer " + new SecretStore(s.Dir).GetFor(SiteConnector.KeyName, SecretStore.PlaceOf(h.Url)));
        ws.ConnectAsync(new Uri("ws" + h.Url[4..] + "/site/link"), default).GetAwaiter().GetResult();
        var ch = new HubChannel(ws);
        ch.SendAsync(new HubFrame { T = "hello", V = 1, Instance = "ffffffffffffffffffffffff", Scope = "programmer" }, default).GetAwaiter().GetResult();
        Assert.True(ch.ReceiveAsync(default).GetAwaiter().GetResult() == null && ws.CloseStatusDescription!.Contains("another OpenVP"), "closed: " + ws.CloseStatusDescription);
        Assert.Equal("connected", s.C.Status().State, "the real one stays");
    }

    [Test]
    public static void Hub_person_limited_to_some_sites()
    {
        using var h = new TestHub(); using var a = new TestSite(); using var b = new TestSite(); a.Join(h, "A"); b.Join(h, "B");
        var p = h.Person("P", "programmer", ["a"]);
        var list = All(h.Call(p, "list_sites", "{}"));
        Assert.True(list.Contains("\"a\"") && !list.Contains("\"b\"") && list.Contains("\"total\":1"), "sees only A: " + list);
        Assert.Equal(All(h.Call(p, "read_log", """{"site":"b"}""")).Replace("“b”", ""), All(h.Call(p, "read_log", """{"site":"zz"}""")).Replace("“zz”", ""), "a site they may not use looks like one that isn't there");
        Assert.Equal(0, b.Calls.Count, "B wasn't called");
        h.S.Store.RemoveSite("a"); h.S.Store.AddSite("A");
        Assert.True(!h.S.Store.Person(p.Id)!.CanUse("a"), "a new site with the same id isn't theirs");
    }

    [Test]
    public static void Hub_lost_and_slow_calls_say_what_may_have_happened()
    {
        using var h = new TestHub(); using var s = new TestSite(); s.Join(h, "Site"); var p = h.Person("P");
        var cancelled = false;
        s.Answer = async (_, ct) => { try { await Task.Delay(20000, ct); } catch (OperationCanceledException) { cancelled = true; throw; } return ""; };
        var slow = h.Call(p, "read_log", """{"site":"site"}""");   // the test hub waits 5 s
        Assert.True(Err(slow) && All(slow).Contains("didn't finish"), "timeout: " + slow);
        Assert.Eventually(() => cancelled, "the site is told to stop");
        var t = Task.Run(() => h.Call(p, "read_log", """{"site":"site"}"""));
        Assert.Eventually(() => s.Calls.Count == 2, "running"); s.C.Update(false, null, false, null, 10);
        var lost = t.GetAwaiter().GetResult();
        Assert.True(Err(lost) && All(lost).Contains("MAY ALREADY HAVE DONE IT"), "lost: " + lost);
        Assert.True(All(h.Call(p, "read_log", """{"site":"site"}""")).Contains("Nothing was sent"), "offline says nothing was sent");
        s.Answer = (_, _) => throw new InvalidOperationException("no such slot"); s.C.Update(true, null, false, null, 10);
        Assert.Eventually(() => s.C.Status().State == "connected", "back on", 5000);
        Assert.True(All(h.Call(p, "read_log", """{"site":"site"}""")).Contains("no such slot"), "a failure at the site reaches the assistant");
    }

    [Test]
    public static void Hub_runs_calls_side_by_side_but_not_too_many()
    {
        using var h = new TestHub(); using var s = new TestSite(); s.Join(h, "Site"); var p = h.Person("P");
        using var go = new SemaphoreSlim(0);
        s.Answer = async (_, ct) => { await go.WaitAsync(ct); return "ok"; };
        var all = Enumerable.Range(0, HubLink.MaxCallsAtOnce).Select(_ => Task.Run(() => h.Call(p, "read_log", """{"site":"site"}"""))).ToArray();
        Assert.Eventually(() => { lock (s.Calls) return s.Calls.Count == HubLink.MaxCallsAtOnce; }, "eight at once");
        Assert.True(All(h.Call(p, "read_log", """{"site":"site"}""")).Contains("busy"), "the ninth is told to wait");
        go.Release(HubLink.MaxCallsAtOnce); Task.WaitAll(all);
        Assert.True(all.All(t => !Err(t.Result)), "the eight finish");
        s.Answer = (_, _) => Task.FromResult(new string('x', 5_000_000));
        Assert.True(All(h.Call(p, "read_log", """{"site":"site"}""")).Length > 5_000_000, "a large answer gets through");
        s.Answer = (_, _) => Task.FromResult(new string('x', HubLink.MaxFrameBytes));
        Assert.True(All(h.Call(p, "read_log", """{"site":"site"}""")).Contains("couldn't be sent"), "one that's too large is explained");
        Assert.Equal("connected", s.C.Status().State, "and doesn't cost the link");
    }

    [Test]
    public static void Hub_sites_come_back_after_a_hub_restart()
    {
        var h = new TestHub(keep: true); using var s = new TestSite();
        s.Join(h, "Site"); var p = h.Person("P"); var port = new Uri(h.Url).Port;
        h.Stop();
        Assert.Eventually(() => s.C.Status().State == "reconnecting", "notices", 5000);
        using var again = new TestHub(h.Dir, port);
        Assert.Eventually(() => again.S.Sessions.Online("site") != null, "reconnects by itself", 15000);
        Assert.True(!Err(again.Call(p, "read_log", """{"site":"site"}""")), "and works");
    }

    [Test]
    public static void Hub_holds_a_hundred_sites()
    {
        using var h = new TestHub(); var sites = Enumerable.Range(1, 100).Select(_ => new TestSite()).ToList(); var p = h.Person("P");
        try
        {
            // From one address, as here, a wrong code would count against everyone: right ones must not.
            Parallel.For(0, 100, new ParallelOptions { MaxDegreeOfParallelism = 10 }, i => sites[i].Join(h, $"Site {i + 1:000}"));
            Parallel.For(0, 100, i => Assert.True(!Err(h.Call(p, "read_log", $$"""{"site":"site-{{i + 1:000}}","slot":{{i + 1}}}""")), "site " + (i + 1)));
            for (var i = 0; i < 100; i++) Assert.True(sites[i].Calls.Count == 1 && sites[i].Calls[0].Arguments.GetProperty("slot").GetInt32() == i + 1, $"site {i + 1} got its own call and no other");
        }
        finally { foreach (var s in sites) s.Dispose(); }
    }

    [Test]
    public static void Hub_admin_and_mcp_need_their_own_key()
    {
        using var h = new TestHub();
        Assert.Equal(401, h.Admin(HttpMethod.Get, "/sites", key: "nope").Status, "wrong admin key");
        var made = h.Admin(HttpMethod.Post, "/people", new { name = "Umar", scope = "operator" });
        var token = made.Json.GetProperty("token").GetString()!; var id = made.Json.GetProperty("person").GetProperty("id").GetString();
        Assert.Equal(401, h.Admin(HttpMethod.Get, "/sites", key: token).Status, "a person's token isn't the admin key");
        Assert.True(!h.Admin(HttpMethod.Get, "/people").Json.ToString().Contains("ash"), "no hashes in the list");
        (int, string, string) Mcp(string? t, string? origin = null)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, h.Url + "/mcp"); if (t != null) r.Headers.Authorization = new("Bearer", t); if (origin != null) r.Headers.Add("Origin", origin);
            using var a = h.Http.Send(r); return ((int)a.StatusCode, a.Content.ReadAsStringAsync().Result, a.Headers.WwwAuthenticate.ToString());
        }
        Assert.Equal(200, Mcp(token).Item1, "the token works"); Assert.Equal("Umar", Mcp(token).Item2, "as that person");
        Assert.True(Mcp(null) is (401, _, var w) && w.Contains($"resource_metadata=\"{h.Url}/.well-known/oauth-protected-resource/mcp\""), "401 says where to sign in");
        Assert.Equal(401, Mcp(h.S.AdminKey).Item1, "the admin key isn't a person");
        Assert.Equal(403, Mcp(token, "https://evil.example").Item1, "another site's page is refused");
        h.Admin(HttpMethod.Post, $"/people/{id}/token"); Assert.Equal(401, Mcp(token).Item1, "a new token ends the old one");
        Assert.Equal(400, h.Admin(HttpMethod.Post, "/people", new { name = "X", scope = "admin" }).Status, "no admin people");
        for (var i = 0; i < 12; i++) h.Admin(HttpMethod.Get, "/sites", key: "guess" + i);
        Assert.Equal(429, h.Admin(HttpMethod.Get, "/sites").Status, "guessing is slowed down");
        Assert.True(h.Http.GetStringAsync(h.Url + "/").Result.Contains("OpenVP Hub"), "the page is there");
    }

    [Test]
    public static void Hub_enrolling_is_slowed_down_and_needs_https()
    {
        using var h = new TestHub(); using var s = new TestSite();
        Assert.Throws<ArgumentException>(() => s.C.EnrollAsync("http://hub.example.com", "x", "read-only", null, 10).GetAwaiter().GetResult());
        for (var i = 0; i < 10; i++) Assert.Throws<ArgumentException>(() => s.C.EnrollAsync(h.Url, "WRONG-CODE" + i, "read-only", null, 10).GetAwaiter().GetResult());
        var e = Assert.Throws<ArgumentException>(() => s.C.EnrollAsync(h.Url, h.AddSite("A"), "read-only", null, 10).GetAwaiter().GetResult());
        Assert.True(e.Message.Contains("Too many"), "locked out: " + e.Message);
        Assert.Equal("none", s.C.Status().State, "not enrolled");
    }

    // ------------------------------------------------------------------ OAuth

    private const string Callback = "https://claude.ai/api/mcp/auth_callback";
    private static string S256(string v) => Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(v))).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static (int Status, JsonElement Json) Form(TestHub h, params (string, string)[] f)
    {
        using var a = h.Http.PostAsync(h.Url + "/oauth/token", new FormUrlEncodedContent(f.Select(x => KeyValuePair.Create(x.Item1, x.Item2)))).Result;
        return ((int)a.StatusCode, JsonDocument.Parse(a.Content.ReadAsStringAsync().Result).RootElement.Clone());
    }

    /// <summary>Signs in as Claude does: finds the server from the 401, registers, enters the token, swaps the code.</summary>
    internal static (string Access, string Refresh, string Client) SignIn(TestHub h, string token, string redirect = Callback, string? registered = null)
    {
        using var r401 = h.Http.PostAsync(h.Url + "/mcp", null).Result;
        var metaUrl = r401.Headers.WwwAuthenticate.ToString().Split('"')[1];
        var res = h.Http.GetFromJsonAsync<JsonElement>(metaUrl).Result;
        Assert.Equal(h.Url + "/mcp", res.GetProperty("resource").GetString(), "the resource is the MCP address");
        var srv = h.Http.GetFromJsonAsync<JsonElement>(res.GetProperty("authorization_servers")[0].GetString() + "/.well-known/oauth-authorization-server").Result;
        using var reg = h.Http.PostAsJsonAsync(srv.GetProperty("registration_endpoint").GetString(), new { client_name = "Claude", redirect_uris = new[] { registered ?? redirect } }).Result;
        Assert.Equal(201, (int)reg.StatusCode, "registered");
        var client = reg.Content.ReadFromJsonAsync<JsonElement>().Result.GetProperty("client_id").GetString()!;
        var verifier = HubLink.NewSecret("v");
        var fields = new Dictionary<string, string> { ["client_id"] = client, ["redirect_uri"] = redirect, ["response_type"] = "code", ["code_challenge"] = S256(verifier), ["code_challenge_method"] = "S256", ["state"] = "a&b\"<", ["resource"] = h.Url + "/mcp" };
        var page = h.Http.GetStringAsync(srv.GetProperty("authorization_endpoint").GetString() + "?" + string.Join("&", fields.Select(f => f.Key + "=" + Uri.EscapeDataString(f.Value)))).Result;
        Assert.True(page.Contains("Claude") && page.Contains(new Uri(redirect).IsLoopback ? "this computer" : "claude.ai") && !page.Contains("a&b\"<"), "the page says who and where, and escapes the state");
        using var wrong = h.Http.PostAsync(h.Url + "/oauth/authorize", new FormUrlEncodedContent(fields.Append(new("token", "ovh_wrong")))).Result;
        Assert.Equal(403, (int)wrong.StatusCode, "a wrong token is refused");
        using var ok = h.Http.PostAsync(h.Url + "/oauth/authorize", new FormUrlEncodedContent(fields.Append(new("token", token)))).Result;
        Assert.True((int)ok.StatusCode == 302 && ok.Headers.Location!.AbsoluteUri.StartsWith(redirect), "sent back: " + ok.Headers.Location);
        var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(ok.Headers.Location!.Query);
        Assert.Equal("a&b\"<", q["state"].ToString(), "state");
        var t = Form(h, ("grant_type", "authorization_code"), ("code", q["code"].ToString()), ("client_id", client), ("redirect_uri", redirect), ("code_verifier", verifier));
        Assert.Equal(200, t.Status, "tokens: " + t.Json);
        Assert.Equal(400, Form(h, ("grant_type", "authorization_code"), ("code", q["code"].ToString()), ("client_id", client), ("redirect_uri", redirect), ("code_verifier", verifier)).Status, "a code works once");
        return (t.Json.GetProperty("access_token").GetString()!, t.Json.GetProperty("refresh_token").GetString()!, client);
    }

    private static int Mcp(TestHub h, string token) { var r = new HttpRequestMessage(HttpMethod.Post, h.Url + "/mcp"); r.Headers.Authorization = new("Bearer", token); using var a = h.Http.Send(r); return (int)a.StatusCode; }

    [Test]
    public static void Hub_oauth_sign_in_refresh_and_sign_out()
    {
        using var h = new TestHub(); var (p, token) = h.S.Store.AddPerson("Umar", "operator", null);
        var (access, refresh, client) = SignIn(h, token);
        Assert.Equal(200, Mcp(h, access), "the access token works"); Assert.Equal(401, Mcp(h, refresh), "a refresh token isn't one");
        var next = Form(h, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", client));
        var (a2, r2) = (next.Json.GetProperty("access_token").GetString()!, next.Json.GetProperty("refresh_token").GetString()!);
        Assert.True(Mcp(h, a2) == 200 && Mcp(h, access) == 200, "both access tokens work until they run out");
        Assert.Equal(400, Form(h, ("grant_type", "refresh_token"), ("refresh_token", r2), ("client_id", "other")).Status, "another client can't use it");
        var stolen = Form(h, ("grant_type", "refresh_token"), ("refresh_token", refresh), ("client_id", client));
        Assert.True(stolen.Status == 400 && stolen.Json.GetProperty("error").GetString() == "invalid_grant", "a used refresh token is refused");
        Assert.True(Mcp(h, a2) == 401, "and ends that sign-in");
        var again = SignIn(h, token); h.S.OAuth.SignOut(p.Id); Assert.Equal(401, Mcp(h, again.Access), "sign out");
        var third = SignIn(h, token); h.S.Store.RemovePerson(p.Id); Assert.Equal(401, Mcp(h, third.Access), "removing the person ends it too");
        Assert.True(!File.ReadAllText(Path.Combine(h.Dir, "oauth.json")).Contains(third.Access), "only hashes are saved");
    }

    [Test]
    public static void Hub_oauth_only_sends_people_back_to_known_places()
    {
        using var h = new TestHub(); var (_, token) = h.S.Store.AddPerson("Umar", "operator", null);
        SignIn(h, token, "http://localhost:41234/callback", "http://localhost/callback");   // Claude Code: any port
        foreach (var bad in new[] { "https://evil.example/cb", "http://claude.ai/cb", "https://claude.ai.evil.example/cb", "https://claude.ai@evil.example/cb", "https://claude.ai:444/cb", "javascript:alert(1)", "http://10.0.0.5/cb" })
            Assert.Equal(400, (int)h.Http.PostAsJsonAsync(h.Url + "/oauth/register", new { redirect_uris = new[] { bad } }).Result.StatusCode, "refuses " + bad);
        var c = h.S.OAuth.Register("x", [Callback]);
        Assert.True(h.S.OAuth.Check(c.Id, Callback) != null && h.S.OAuth.Check(c.Id, "https://claude.ai/other") == null && h.S.OAuth.Check(c.Id, "http://localhost:1/callback") == null, "only the address it registered");
        var url = $"{h.Url}/oauth/authorize?client_id={c.Id}&redirect_uri={Uri.EscapeDataString(Callback)}&response_type=code";
        Assert.Equal(400, (int)h.Http.GetAsync(url).Result.StatusCode, "no PKCE, no sign-in");
        Assert.Equal(400, (int)h.Http.GetAsync(url + $"&code_challenge_method=S256&code_challenge={S256("x")}&resource=https%3A%2F%2Fother.example%2Fmcp").Result.StatusCode, "a sign-in for another server is refused");
    }
}
