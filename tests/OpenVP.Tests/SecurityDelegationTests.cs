using System.Text.Json;
using OpenVP.Core.Security;
using OpenVP.Server;
using static OpenVP.Tests.BackupPanelTests;

namespace OpenVP.Tests;

/// <summary>An account or token limited to some slots stays limited: it reaches nothing that is about the whole processor, and nobody gives more than they have.</summary>
public static class SecurityDelegationTests
{
    /// <summary>Admin endpoints without a slot in the address that aren't +all. Each says who checks the slots instead.</summary>
    private static readonly HashSet<string> Exceptions =
    [
        "DELETE /api/visits/{id}", // VisitEndpoints: a visit with a slot the caller may not use isn't there
    ];

    [Test]
    public static void Every_admin_endpoint_without_a_slot_is_only_for_accounts_with_every_slot()
    {
        var open = EndpointPolicy.Table.Where(e => e.Value is { Kind: "perm", Perm: Perm.Admin, AllSlots: false } && !e.Key.Contains("{n:int}")).Select(e => e.Key).ToList();
        Assert.True(open.Except(Exceptions).ToList() is { Count: 0 }, "no +all: " + string.Join(", ", open.Except(Exceptions)));
        Assert.True(Exceptions.All(open.Contains), "an exception that isn't needed any more");
    }

    [Test]
    public static void A_limited_admin_cant_lift_the_limit()
    {
        using var s = new OpsTestServer(); s.LoadSample(1); s.LoadSample(2);
        using var lim = Token(s, "admin", [2]); using var u = User(s, "limadmin", "admin", [2]);
        var id = s.Get("/api/users").Json.EnumerateArray().First(x => x.GetProperty("name").ToString() == "limadmin").GetProperty("id").GetString();
        foreach (var c in new[] { lim, u })
        {
            Assert.Equal(200, c.Get("/api/slots/2/").Status, "its own slot works");
            Assert.Equal(403, c.Get("/api/slots/1/").Status, "limited");
            Assert.Equal(403, c.Post("/api/tokens", new { name = "all", scope = "admin" }).Status, "no token");
            Assert.Equal(403, c.Post("/api/tokens", new { name = "two", scope = "read-only", slots = new[] { 1 } }).Status, "nor one for another slot");
            Assert.Equal(403, c.Post("/api/users", new { name = "x", password = "correct horse battery 1", role = "viewer" }).Status, "no user");
            Assert.Equal(403, c.Put("/api/users/" + id, new { slots = (int[]?)null }).Status, "the limit stays");
            foreach (var (m, path, body) in new (HttpMethod, string, object?)[]
            {
                (HttpMethod.Post, "/api/export", new { }), (HttpMethod.Post, "/api/import/preview", new { }), (HttpMethod.Get, "/api/backups", null), (HttpMethod.Get, "/api/backups/x/download", null), (HttpMethod.Get, "/api/push", null),
                (HttpMethod.Get, "/api/git", null), (HttpMethod.Get, "/api/hub-link", null), (HttpMethod.Get, "/api/targets", null), (HttpMethod.Put, "/api/security", new { localExemption = true }), (HttpMethod.Get, "/api/tokens", null),
                (HttpMethod.Post, "/api/alerts/channels", new { }), (HttpMethod.Put, "/api/checks/settings", new { idleMinutes = 0 }), (HttpMethod.Get, "/api/audit", null), (HttpMethod.Put, "/api/oidc", new { })
            })
                Assert.Equal(403, c.Call(m, path, body).Status, $"{m} {path}");
        }
        Assert.Equal(403, u.Get("/api/slots/1/").Status, "still limited");
        Assert.Equal(200, s.Post("/api/tokens", new { name = "ok", scope = "admin" }).Status, "an Admin with every slot can");
    }

    [Test]
    public static void Nobody_can_give_more_than_they_have()
    {
        static Principal P(Role r, params int[] slots) => Principal.ForRole(r, "x", "", slots.Length == 0 ? null : slots);
        static IReadOnlyCollection<Perm> R(Role r) => Permissions.ForRole(r);
        Assert.True(P(Role.Admin).CanGive(R(Role.Admin), null), "an Admin gives all of it");
        Assert.True(!P(Role.Admin, 2).CanGive(R(Role.Viewer), null), "not every slot");
        Assert.True(!P(Role.Admin, 2).CanGive(R(Role.Viewer), [1, 2]), "nor one more");
        Assert.True(P(Role.Admin, 2, 3).CanGive(R(Role.Viewer), [3]), "but some of their own");
        Assert.True(!P(Role.Programmer).CanGive(R(Role.Admin), [1]) && P(Role.Programmer).CanGive(R(Role.Technician), [1]), "nor a higher role");
        Assert.True(!P(Role.Programmer).CanGive(Permissions.ForScope(Scope.EiscLink), null), "nor a permission that isn't theirs");
    }

    [Test]
    public static void The_technician_level_is_only_for_the_hub()
    {
        using var s = new OpsTestServer();
        Assert.Equal(400, s.Post("/api/tokens", new { name = "t", scope = "technician" }).Status, "no API token has it");
    }
}
