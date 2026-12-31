using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Server;
using OpenVP.Server.Mcp;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>The role and token scope for a client's IT team: only how its own rooms are, and every other endpoint and tool refuses it.</summary>
public static class ClientAccessTests
{
    private sealed class Rt : IProgramRuntime
    {
        public readonly Dictionary<string, object> Values = new() { ["Disp_On"] = false, ["Disp_Pwr"] = true, ["Secret_Join"] = false };
        public int Touched;
        public required ProgramSlot Slot;
        public string Kind => "fake";
        public string ProgramName => "ClientBuild_v7";
        public void Start() { } public void Stop() => Touched++; public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Values.Select(v => new SignalInfo(v.Key, SigKind.Digital, v.Value)).ToList();
        public bool TrySetSignal(string name, object value) { Touched++; return Values.ContainsKey(name); }
    }

    /// <summary>Slot 1: a room whose display is off and whose volume is unknown. Slot 2: another client's room.</summary>
    private static (OpsTestServer S, Rt R) Server(bool localRequiresKey = true)
    {
        var s = new OpsTestServer(localRequiresKey);
        var rt = new Rt { Slot = s.P.Slot(1) };
        s.P.Slot(1).Load("fake", rt); s.P.Slot(1).Start();
        using (var m = new RoomModels(s.P))
        {
            m.Save(1, new RoomModel("Boardroom", "", [new("volume", "feedback", "Vol_Missing_fb", [])],
                [new("display-1", "Display", "display", Roles: [new("power", "feedback", "Disp_Pwr", []), new("power", "command", null, [new RoomValue("on", "Disp_On")])])]));
            m.Confirm(1, m.Get(1)!.AllRoles().Select(r => r.Ref).Append("display-1"), "Sam");
        }
        s.Get("/api/slots/1/room-model/state"); // from now on it follows the signals
        rt.Values["Disp_Pwr"] = false; rt.Slot.Trace("Disp_Pwr", SigKind.Digital, false, "logic");
        s.LoadSample(2);
        Assert.Equal(200, s.Put("/api/slots/2/settings", new { name = "Othertenant" }).Status, "the other room has a name");
        s.Post("/api/slots/1/problems", new { what = "no-picture", text = "Black again, 10.0.0.5 and Disp_On_fb" });
        rt.Touched = 0;
        return (s, rt);
    }

    private static (string Id, string Secret) Token(OpsTestServer s, string scope, int[]? slots = null)
    {
        var r = s.Post("/api/tokens", new { name = scope, scope, slots });
        Assert.Equal(200, r.Status, "token: " + r.Text);
        return (r.Json.GetProperty("id").GetString()!, r.Json.GetProperty("token").GetString()!);
    }

    private static McpClient Connect(OpsTestServer s, string bearer) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult();

    private static (bool Error, string Text) Call(McpClient c, string tool, Dictionary<string, object?>? args = null)
    {
        try
        {
            var r = c.CallToolAsync(tool, args ?? new()).GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        catch (Exception e) { return (true, e.Message); }
    }

    private static void Plain(string text)
    {
        foreach (var no in new[] { "Disp_", "Vol_", "Secret_Join", "ClientBuild", "10.0.0.5", "Othertenant", "SampleProgram", "access key", "\"by\"" }) Assert.True(!text.Contains(no), $"no {no} in {text}");
    }

    // ------------------------------------------------------------------ the role itself

    [Test]
    public static void The_role_may_see_rooms_and_nothing_else_and_is_the_lowest()
    {
        Assert.True(Permissions.ForRole(Role.Client).SequenceEqual([Perm.Rooms]) && Permissions.ForScope(Scope.Client).SequenceEqual([Perm.Rooms]), "one permission");
        foreach (var r in new[] { Role.Viewer, Role.Technician, Role.Programmer, Role.Admin }) Assert.True(Permissions.ForRole(r).Contains(Perm.Rooms) && Permissions.ForRole(r).Contains(Perm.View), $"{r} sees rooms too");
        Assert.True(!Permissions.ForScope(Scope.EiscLink).Contains(Perm.Rooms), "a link token doesn't");
        Assert.True(Permissions.ForRole((Role)77).Count == 0 && Permissions.ForScope((Scope)77).Count == 0, "a number nobody knows may do nothing");

        var both = new OidcSettings { Mappings = [new() { Value = "client-it", Role = Role.Client }, new() { Value = "techs", Role = Role.Technician }] };
        OidcMapResult Map(params string[] groups) => OidcMapper.Map([new("preferred_username", "kim"), .. groups.Select(g => new KeyValuePair<string, string>("roles", g))], both);
        Assert.Equal(Role.Technician, Map("client-it", "techs").Role, "the highest role wins");
        Assert.Equal(Role.Technician, Map("techs", "client-it").Role, "in any order");
        Assert.Equal(Role.Client, Map("client-it").Role, "alone");
    }

    [Test]
    public static void Files_keep_numbers_for_the_old_roles_and_a_name_for_the_new_one()
    {
        var dir = Paths.TempData();
        var users = new UserStore(dir);
        users.Create("boss", "boss-password-1", Role.Admin); users.Create("kim", "kim-password-1", Role.Client, [1]);
        var (_, secret) = new TokenStore(dir).Create("it", Scope.Client, [1], null, null);
        string Read(string f) => File.ReadAllText(Path.Combine(dir, "security", f));
        Assert.True(Read("users.json").Contains("\"role\": 3") && Read("users.json").Contains("\"role\": \"client\""), "an older OpenVP reads the first and refuses the second: " + Read("users.json"));
        Assert.True(Read("tokens.json").Contains("\"scope\": \"client\""), "tokens too");
        var again = new UserStore(dir);
        Assert.True(again.FindByName("boss")!.Role == Role.Admin && again.FindByName("kim") is { Role: Role.Client, Slots: [1] }, "read back");
        Assert.Equal(Scope.Client, new TokenStore(dir).Validate(secret).Token!.Scope, "and the token");

        var sso = users.UpsertSso("lee", Role.Client, null);
        Assert.True(sso.Slots is { Length: 0 }, "somebody new from single sign-on sees no room until an Admin chose");
        users.Update(sso.Id, setSlots: true, slots: [2]);
        Assert.True(users.UpsertSso("lee", Role.Client, null).Slots is [2] && users.UpsertSso("max", Role.Viewer, null).Slots == null, "then those; a Viewer as before");

        var auth = new UserConsoleAuth(() => "key", users);
        var r = auth.Authenticate("kim", "kim-password-1", "10.0.0.9");
        Assert.True(!r.Ok && auth.Authenticate("boss", "boss-password-1", "10.0.0.9").Ok, "no telnet or SSH console for a client: " + r);
        File.WriteAllText(users.FilePath, Read("users.json").Replace("\"client\"", "\"king\""));
        Assert.Throws<InvalidDataException>(() => new UserStore(dir));
    }

    // ------------------------------------------------------------------ REST

    [Test]
    public static void Every_other_endpoint_refuses_it()
    {
        var (s, rt) = Server(); using var _ = s;
        using var c = new SecClient(s, Token(s, "client", [1]).Secret);
        var open = EndpointPolicy.Table.Where(p => p.Value.Kind == "perm" && p.Value.Perm == Perm.Rooms).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
        Assert.True(open.SequenceEqual(["GET /api/slots/{n:int}/about", "GET /api/status/rooms", "POST /api/me/password", "POST /mcp/"]), "all it may call: " + string.Join("; ", open));

        var tried = 0; var wrong = new List<string>();
        foreach (var e in s.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = e.RoutePattern.RawText ?? "";
            foreach (var method in e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods is { Count: > 0 } m ? m.ToArray() : ["GET"])
            {
                var policy = EndpointPolicy.For(method, e);
                if (policy is { Kind: "public" } || policy is { Kind: "perm", Perm: Perm.Rooms }) continue;
                var path = System.Text.RegularExpressions.Regex.Replace(pattern, @"\{(\**)(\w+)[^}]*\}", x => x.Value.Contains(":int") || x.Value.Contains(":long") ? "1" : "x");
                var status = c.Call(new HttpMethod(method), path, method == "GET" ? null : new { }).Status;
                tried++;
                if (status != 403) wrong.Add($"{method} {path}: {status}");
            }
        }
        Assert.True(tried > 350 && wrong.Count == 0, $"{tried} tried; let through: {string.Join("; ", wrong)}");
        Assert.True(rt.Touched == 0 && s.P.Slot(1).State == SlotState.Running, "nothing happened in the room");

        using var stranger = new SecClient(s);
        Assert.True(stranger.WebSocket("/ws/panel?ipid=03&slot=1") == 101 && c.WebSocket("/ws/panel?ipid=03&slot=1") == 403 && c.WebSocket("/ws/trace?slot=1") == 403, "panels are open to the network here, but not to this account");
        Assert.True(s.Get("/api/audit").Text.Contains("token client tried"), "refusals are in the audit log");
    }

    [Test]
    public static void It_sees_its_own_rooms_in_words()
    {
        var (s, rt) = Server(); using var _ = s;
        using var c = new SecClient(s, Token(s, "client", [1]).Secret);
        s.Post("/api/slots/1/lock", new { reason = "Umar's event" });

        var list = c.Get("/api/status/rooms");
        Assert.True(list.Status == 200 && list.Json.GetProperty("client").GetBoolean() && list.Json.GetProperty("rooms").GetArrayLength() == 1 && list.Json.GetProperty("rooms")[0].GetProperty("name").GetString() == "Boardroom", "its room only: " + list.Text);
        var a = c.Get("/api/slots/1/about");
        Assert.Equal(200, a.Status, a.Text);
        var now = a.Json.GetProperty("now").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.True(now.SequenceEqual(["The volume is unknown.", "The display is off."]), "the state, without the signal it couldn't find: " + a.Text);
        var report = a.Json.GetProperty("reports")[0];
        Assert.True(report.GetProperty("what").GetString() == "There's no picture" && report.GetProperty("open").GetBoolean() && report.GetProperty("said").GetString()!.StartsWith("Black again"), "what was reported: " + a.Text);
        Assert.True(a.Json.GetProperty("guidance").GetProperty("text").GetString()!.Length > 0, "what to do: " + a.Text);

        var why = c.Get("/api/slots/1/about?problem=no-picture");
        var g = why.Json.GetProperty("guidance");
        Assert.True(g.GetProperty("causes")[0].GetProperty("text").GetString() == "The display is off." && g.GetProperty("tryInTheRoom").GetArrayLength() > 0 && !why.Text.Contains("fix\""), "the cause and what to try, no fix: " + why.Text);
        foreach (var t in new[] { list.Text, a.Text, why.Text }) { Plain(t); Assert.True(!t.Contains("Umar") && !t.Contains("@display"), "nobody's name: " + t); }

        Assert.Equal(400, c.Get("/api/slots/1/about?problem=program-stopped").Status, "not on the list");
        Assert.Equal(400, c.Get("/api/slots/1/about?problem=no-picture&device=" + new string('x', 201)).Status, "nonsense for a device");
        Assert.Equal(403, c.Get("/api/slots/2/about").Status, "another client's room");
        Assert.Equal(403, c.Get("/api/slots/3/about").Status, "an empty one says no more");
        Assert.Equal(404, s.Get("/api/slots/3/about").Status, "nothing there");
        Assert.True(s.Get("/api/status/rooms").Json.GetProperty("rooms").GetArrayLength() == 2 && !s.Get("/api/status/rooms").Text.Contains("\"client\""), "others get the status they always got");
        Assert.True(rt.Touched == 0, "only looked");
    }

    [Test]
    public static void A_person_signs_in_and_changes_only_their_password()
    {
        var (s, _) = Server(); using var __ = s;
        Assert.Equal(200, s.Post("/api/users", new { name = "boss", password = "boss-password-1", role = "admin" }).Status, "an admin");
        Assert.Equal(200, s.Post("/api/users", new { name = "kim", password = "kim-password-1", role = "client", slots = new[] { 2 } }).Status, "a client");
        using var c = new SecClient(s);
        Assert.Equal(200, c.Login("kim", "kim-password-1"), "signs in");
        var me = c.Get("/api/info").Json.GetProperty("me");
        Assert.True(me.GetProperty("role").GetString() == "client" && me.GetProperty("perms").GetArrayLength() == 1, "me: " + me.GetRawText());
        var list = c.Get("/api/status/rooms");
        Assert.True(list.Text.Contains("Othertenant") && !list.Text.Contains("Boardroom"), "slot 2 only: " + list.Text);
        Assert.True(c.Get("/api/slots").Status == 403 && c.Post("/api/slots/2/restart").Status == 403 && c.Post("/api/slots/2/room-reset").Status == 403 && c.Post("/api/slots/2/problems").Status == 403, "nothing else");
        Assert.Equal(200, c.Post("/api/me/password", new { current = "kim-password-1", @new = "kim-password-2" }).Status, "their own password");
        Assert.True(c.Get("/status.html").Text.Contains("More about this room"), "the page");
    }

    [Test]
    public static void An_ended_token_opens_nothing_on_the_computer_itself()
    {
        var (s, _) = Server(localRequiresKey: false); using var __ = s;
        var t = Token(s, "client", [1]);
        using var c = new SecClient(s, t.Secret);
        Assert.True(c.Get("/api/status/rooms").Status == 200 && c.Get("/api/slots").Status == 403, "the token counts, not the computer");
        s.Delete("/api/tokens/" + t.Id);
        Assert.True(c.Get("/api/status/rooms").Status == 401 && c.Get("/api/slots").Status == 401, "revoked: not suddenly an Admin because it is this computer");
    }

    // ------------------------------------------------------------------ MCP

    [Test]
    public static void Its_mcp_profile_has_two_tools_and_no_other_exists_for_it()
    {
        var (s, rt) = Server(); using var _ = s;
        using var rest = new SecClient(s);
        var c = Connect(s, Token(s, "client", [1]).Secret);
        try
        {
            Assert.True(c.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).Order().SequenceEqual(["get_room", "list_rooms"]), "two tools");
            Assert.True(c.ServerInstructions == ClientTools.Instructions && c.ServerCapabilities is { Prompts: null, Resources: null }, "its own instructions, no prompts and no resources");
            foreach (var get in new Action[] { () => c.ReadResourceAsync("openvp://slots").GetAwaiter().GetResult(), () => c.GetPromptAsync("smoke_test_slot", new Dictionary<string, object?> { ["slot"] = "1" }).GetAwaiter().GetResult() })
            {
                var refused = false; try { get(); } catch (Exception) { refused = true; }
                Assert.True(refused, "nor when asked for by name");
            }

            var list = Call(c, "list_rooms");
            Assert.True(!list.Error && list.Text.Contains("Boardroom"), list.Text);
            var room = Call(c, "get_room", new() { ["slot"] = 1, ["problem"] = "no-picture" });
            Assert.True(!room.Error && room.Text.Contains("The display is off."), room.Text);
            Plain(list.Text); Plain(room.Text);
            Assert.True(Call(c, "get_room", new() { ["slot"] = 2 }) is { Error: true } other && other.Text.Contains("isn't allowed to use slot 2"), "another client's room");
            Assert.True(Call(c, "get_room", new() { ["slot"] = 99 }).Error && Call(c, "get_room", new() { ["slot"] = 1, ["problem"] = "x" }).Error, "nonsense");

            var all = typeof(OpenVpTools).GetMethods().Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name).OfType<string>().ToList();
            var through = all.Where(t => !Call(c, t, new() { ["slot"] = 1, ["control"] = "Disp_On", ["value"] = "1", ["action"] = "start", ["name"] = "Disp_On" }).Error).ToList();
            Assert.True(all.Count > 100 && through.Count == 0, $"{all.Count} tools tried; let through: {string.Join(", ", through)}");
            Assert.True(rt.Touched == 0, "nothing was touched");
        }
        finally { c.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        var viewer = Connect(s, Token(s, "read-only").Secret);
        try
        {
            var tools = viewer.ListToolsAsync().GetAwaiter().GetResult().Select(t => t.Name).ToList();
            Assert.True(tools.Count > 100 && !tools.Contains("list_rooms") && viewer.ServerCapabilities is { Prompts: not null, Resources: not null }, "everybody else has what they had: " + tools.Count);
        }
        finally { viewer.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
