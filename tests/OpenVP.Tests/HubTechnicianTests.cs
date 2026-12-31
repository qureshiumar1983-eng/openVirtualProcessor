using System.Net.WebSockets;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;
using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The hub's technician level: enough for the service desk, and hubs and sites that don't know it get less, never more.</summary>
public static class HubTechnicianTests
{
    [Test]
    public static void Hub_technician_is_between_operator_and_programmer()
    {
        Scope[] up = [Scope.ReadOnly, Scope.Operator, Scope.Technician, Scope.Programmer];
        for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) Assert.Equal(up[Math.Min(i, j)], HubLink.Lower(up[i], up[j]), $"{up[i]} and {up[j]}");
        foreach (var odd in new[] { Scope.Admin, Scope.EiscLink, Scope.Client, (Scope)99 }) Assert.Equal(Scope.ReadOnly, HubLink.Lower(odd, Scope.Programmer), odd + " isn't a level here");
        for (var i = 1; i < 4; i++) Assert.True(Permissions.ForScope(up[i - 1]).All(Permissions.ForScope(up[i]).Contains), up[i] + " has all of the one below");
        Assert.True(Permissions.ForScope(Scope.Technician).Contains(Perm.AlertAck) && !Permissions.ForScope(Scope.Technician).Contains(Perm.LoadProgram) && !Permissions.ForScope(Scope.Operator).Contains(Perm.AlertAck), "what it is for");
        Assert.True(HubLink.TryScope("technician", out var t) && t == Scope.Technician && Permissions.ScopeName(t) == "technician" && !HubLink.TryScope("admin", out _) && !HubLink.TryScope("foreman", out _), "its name");
    }

    [Test]
    public static void Hub_technician_at_a_new_site_and_at_an_old_one()
    {
        using var h = new HubTests.TestHub(); using var s = new HubTests.TestSite(); s.Join(h, "New", "programmer");
        var kim = h.Person("Kim", "technician");
        h.Call(kim, "press_button", """{"site":"new","slot":1}""");
        Assert.Equal(Scope.Technician, s.Calls[^1].Scope, "a site that knows it");
        Assert.Equal("technician", h.S.Router.Desk.Writer("new").Scope, "the desk asks for no more");
        s.C.Update(null, "operator", false, null, 10);
        Assert.Eventually(() => h.S.Sessions.Online("new")?.Scope == "operator", "lowered", 5000);
        h.Call(kim, "press_button", """{"site":"new","slot":1}""");
        Assert.Equal(Scope.Operator, s.Calls[^1].Scope, "the site's limit counts");
        s.C.Update(false, null, false, null, 10);
        Assert.Eventually(() => h.S.Sessions.Online("new") == null, "off", 5000);

        // The same site as an OpenVP from before: it doesn't say which levels it knows.
        using var ws = new ClientWebSocket(); ws.Options.SetRequestHeader("Authorization", "Bearer " + new SecretStore(s.Dir).GetFor(SiteConnector.KeyName, SecretStore.PlaceOf(h.Url)));
        ws.ConnectAsync(new Uri("ws" + h.Url[4..] + "/site/link"), default).GetAwaiter().GetResult();
        var ch = new HubChannel(ws); HubFrame? asked = null;
        ch.SendAsync(new HubFrame { T = "hello", V = 1, Instance = h.S.Store.Site("new")!.Instance, Scope = "programmer" }, default).GetAwaiter().GetResult();
        Assert.Equal("welcome", ch.ReceiveAsync(default).GetAwaiter().GetResult()!.T, "an old site can still join");
        var answer = Task.Run(async () => { while (await ch.ReceiveAsync(default) is { } f) if (f.T == "call") { asked = f; await ch.SendAsync(new HubFrame { T = "result", Id = f.Id, Error = "no" }, default); return; } });
        h.Call(kim, "press_button", """{"site":"new","slot":1}""");
        Assert.True(answer.Wait(5000) && asked!.Scope == "operator", "a technician is an operator there, not refused and not a programmer: " + asked?.Scope);
        Assert.Equal("programmer", h.S.Router.Desk.Writer("new").Scope, "the desk needs what it always needed there");
    }
}
