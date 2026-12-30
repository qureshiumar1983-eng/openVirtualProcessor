using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core.Security;
using OpenVP.Hub;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The whole way: the MCP SDK's own client, a real hub, and real OpenVP servers that joined it.</summary>
public static class HubMcpTests
{
    private sealed class Hub : IDisposable
    {
        public readonly WebApplication App; public readonly HubServices S; public readonly string Dir = Directory.CreateTempSubdirectory("openvp-hubmcp").FullName, Url;
        private readonly List<McpClient> _clients = new();
        public Hub()
        {
            Url = "http://127.0.0.1:" + IntegrationServiceTests.FreePort();
            App = HubCommand.Create([$"--urls={Url}", $"--Hub:DataDirectory={Dir}"]);
            App.StartAsync().GetAwaiter().GetResult();
            S = App.Services.GetRequiredService<HubServices>();
        }

        public void Join(OpsTestServer site, string name, string scope = "read-only", int[]? slots = null)
        {
            var r = site.Post("/api/hub-link/enroll", new { url = Url, code = S.Store.AddSite(name).Code, scope, slots });
            Assert.Equal(200, r.Status, "enroll: " + r.Text);
            Assert.Eventually(() => site.Get("/api/hub-link").Json.GetProperty("state").GetString() == "connected", name + " connects", 8000);
        }

        public McpClient Client(string token)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token } })).GetAwaiter().GetResult();
            _clients.Add(c); return c;
        }

        public void Dispose()
        {
            foreach (var c in _clients) try { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            using (var t = new CancellationTokenSource(3000)) try { App.StopAsync(t.Token).GetAwaiter().GetResult(); } catch { }
            App.DisposeAsync().AsTask().GetAwaiter().GetResult(); try { Directory.Delete(Dir, true); } catch { }
        }
    }

    private static (bool Error, string Site, string Text) Call(McpClient c, string tool, Dictionary<string, object?> args)
    {
        var r = c.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var t = r.Content.OfType<TextContentBlock>().Select(b => b.Text).ToList();
        return t.Count > 0 && t[0].StartsWith("Site: ") ? (r.IsError == true, t[0], string.Concat(t.Skip(1))) : (r.IsError == true, "", string.Concat(t));
    }

    [Test]
    public static void Hub_mcp_reads_and_changes_the_right_site_within_its_limits()
    {
        using var hub = new Hub(); using var a = new OpsTestServer(); using var b = new OpsTestServer();
        a.LoadSample(1); a.LoadSample(2); b.LoadSample(1);
        hub.Join(a, "Torys"); hub.Join(b, "GS1", "programmer");
        var (_, token) = hub.S.Store.AddPerson("Umar", "programmer", null);
        var c = hub.Client(token);

        var tools = c.ListToolsAsync().GetAwaiter().GetResult().ToList();
        Assert.True(tools.Count > 60 && tools.Any(t => t.Name == "list_sites") && tools.All(t => !t.Name.Contains("cip_probe")), "tools: " + tools.Count);
        foreach (var t in tools.Where(t => t.Name is not ("list_sites" or "get_fleet_health")))
            Assert.True(t.JsonSchema.GetProperty("required").EnumerateArray().Any(r => r.GetString() == "site") && !t.JsonSchema.GetProperty("properties").TryGetProperty("bridge", out _), t.Name + " needs a site");
        Assert.True(c.ServerInstructions!.Contains("OpenVP Hub") && c.ServerInstructions.Contains("press_button"), "instructions");

        var sites = Call(c, "list_sites", new());
        Assert.True(sites.Text.Contains("\"torys\"") && sites.Text.Contains("\"online\":2") && sites.Text.Contains("SampleProgram"), "list_sites: " + sites.Text);

        var read = Call(c, "list_slots", new() { ["site"] = "torys" });
        Assert.True(!read.Error && read.Site == "Site: Torys (torys)" && read.Text.Contains("Running") && read.Text.Contains("\"aiTesting\":false"), "reading works: " + read.Text);

        Dictionary<string, object?> Press(string site, int slot = 1) => new() { ["site"] = site, ["slot"] = slot, ["control"] = "toggle_press" };
        var r = Call(c, "press_button", Press("torys"));
        Assert.True(r.Error && r.Text.Contains("isn't allowed"), "a read-only site refuses a press: " + r.Text);
        r = Call(c, "press_button", Press("gs1"));
        Assert.True(r.Error && r.Text.Contains("Allow AI testing"), "a slot that isn't ticked refuses, though McpRequireTestSlot is off: " + r.Text);
        Assert.Equal(200, b.Put("/api/slots/1/settings", new { mcpTesting = true }).Status, "ticked");
        r = Call(c, "press_button", Press("gs1"));
        Assert.True(!r.Error && r.Text.Contains("toggle_fb"), "and now it presses: " + r.Text);
        Assert.True(b.Get("/api/activity").Text.Contains("(MCP"), "it's in the site's activity feed");
        Assert.True(!a.Get("/api/activity").Text.Contains("(MCP"), "and not in the other site's");

        // Raise Torys, but share slot 1 only.
        Assert.Equal(200, a.Put("/api/hub-link", new { scope = "operator", slots = new[] { 1 } }).Status, "raised");
        a.Put("/api/slots/1/settings", new { mcpTesting = true }); a.Put("/api/slots/2/settings", new { mcpTesting = true });
        Assert.Eventually(() => hub.S.Sessions.Online("torys")?.Scope == "operator", "reconnects", 8000);
        Assert.True(!Call(c, "press_button", Press("torys")).Error, "operator can press");
        r = Call(c, "press_button", Press("torys", 2)); Assert.True(r.Error && r.Text.Contains("slot 2"), "a slot that isn't shared is refused: " + r.Text);
        r = Call(c, "load_program", new() { ["site"] = "torys", ["slot"] = 1, ["path"] = "/x.lpz" }); Assert.True(r.Error && r.Text.Contains("LoadProgram"), "operator can't load: " + r.Text);

        Assert.Equal(200, a.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        r = Call(c, "press_button", Press("torys")); Assert.True(r.Error && r.Text.Contains("live event"), "a locked slot refuses the hub like anyone else: " + r.Text);
        Assert.True(a.Delete("/api/slots/1/lock").Status is 200 or 204, "unlocked");
        var unknown = Call(c, "press_button", new() { ["site"] = "torys", ["slot"] = 1, ["control"] = "no_such" });
        Assert.True(unknown.Error && unknown.Text.Contains("no control or signal"), "a tool's own error comes through: " + unknown.Text);

        var reader = hub.Client(hub.S.Store.AddPerson("Reader", "read-only", ["gs1"]).Token);
        var offered = reader.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToList();
        Assert.True(offered.Contains("read_log") && !offered.Contains("press_button") && !offered.Contains("load_program"), "a reader is offered reading tools: " + string.Join(",", offered));
        Assert.True(Call(reader, "list_slots", new() { ["site"] = "torys" }).Error, "and only their sites");
        Assert.True(!Call(reader, "list_slots", new() { ["site"] = "gs1" }).Error, "which work");
    }

    [Test]
    public static void Hub_mcp_fleet_health_covers_real_sites()
    {
        using var hub = new Hub(); using var a = new OpsTestServer(); using var b = new OpsTestServer();
        a.LoadSample(1); a.LoadSample(2); b.LoadSample(1, smwText: File.ReadAllText(Path.Combine(Paths.RepoRoot, "samples", "SimplWindows", "SampleProgram.smw"), System.Text.Encoding.Latin1) + "\r\n");
        var check = a.Post("/api/slots/1/checks", new { name = "Morning", suite = """{"name":"x","tests":[{"name":"Waits","steps":[{"wait":1}]}]}""" });
        Assert.True(check.Status is 200 or 201, "check: " + check.Text);
        Assert.True(a.Post("/api/slots/1/checks/run").Status is 200 or 202, "run");
        Assert.Eventually(() => a.Get("/api/health/rooms").Text.Contains("\"green\""), "green at the site", 8000);
        hub.Join(a, "Torys", slots: [1]); hub.Join(b, "GS1");
        var c = hub.Client(hub.S.Store.AddPerson("Reader", "read-only", null).Token);
        (bool Error, string Site, string Text) r = default;
        Assert.Eventually(() => { r = Call(c, "get_fleet_health", new()); return JsonDocument.Parse(r.Text).RootElement.GetProperty("summary").GetProperty("unknown").GetInt32() == 0; }, "both report", 8000);
        var j = JsonDocument.Parse(r.Text).RootElement;
        var rows = j.GetProperty("rows").EnumerateArray().ToDictionary(x => x.GetProperty("site").GetString()!);
        Assert.True(rows.Count == 2 && j.GetProperty("summary").GetProperty("rooms").GetInt32() == 2, "Torys' slot 2 isn't shared: " + r.Text);
        Assert.True(rows["torys"].GetProperty("status").GetString() == "green" && rows["torys"].TryGetProperty("lastChecked", out _), "checked: " + r.Text);
        Assert.True(rows["gs1"].GetProperty("status").GetString() == "amber" && rows["gs1"].GetProperty("reason").GetString() == "No room check is set up.", "not checked: " + r.Text);
        Assert.Equal(2, j.GetProperty("summary").GetProperty("drift").GetInt32(), "the same program, another file: " + r.Text);
        Assert.True(Call(c, "get_fleet_health", new() { ["status"] = "green" }).Text.Contains("\"matching\":1"), "filter");
    }

    [Test]
    public static void Hub_tickets_only_open_mcp_and_the_page_is_admin_only()
    {
        using var s = new OpsTestServer();
        var authz = s.App.Services.GetRequiredService<Authz>();
        authz.HubTicket = t => t == "ovticket_test" ? new Principal { Kind = PrincipalKind.Token, Name = "x", Perms = new HashSet<Perm>(Permissions.ForScope(Scope.Programmer)), ViaHub = true } : null;
        s.Http.DefaultRequestHeaders.Authorization = new("Bearer", "ovticket_test");
        Assert.Equal(401, s.Get("/api/slots").Status, "a ticket doesn't open the REST API");
        Assert.Equal(401, s.Get("/api/hub-link").Status, "nor the hub settings");
        s.Http.DefaultRequestHeaders.Authorization = new("Bearer", s.Key);
        Assert.Equal("none", s.Get("/api/hub-link").Json.GetProperty("state").GetString(), "not on a hub");
        Assert.Equal(400, s.Post("/api/hub-link/enroll", new { url = "http://hub.example.com", code = "x" }).Status, "plain http is refused");
        Assert.Equal(400, s.Put("/api/hub-link", new { scope = "operator" }).Status, "nothing to change yet");
        Assert.Equal(200, s.Get("/hub.html").Status, "the page is served");
        Assert.Equal("http://127.0.0.1:8080/", HubCalls.PickSelf(["https://0.0.0.0:8443", "http://127.0.0.1:8085", "http://0.0.0.0:8080"], 8085)!.AbsoluteUri, "calls itself on the console's port");
        Assert.Equal("https://127.0.0.1:8443/", HubCalls.PickSelf(["http://127.0.0.1:8085", "https://[::]:8443"], 8085)!.AbsoluteUri, "or on https when that's all there is");
    }
}
