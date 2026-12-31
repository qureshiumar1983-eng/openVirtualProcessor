using System.Net;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Hub;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Tickets;

namespace OpenVP.Tests;

/// <summary>A saved password, key or signing secret goes only to the scheme, host and port it was entered for, however the address was changed. Local listeners only.</summary>
public static class SecretPlaceTests
{
    /// <summary>Notes the headers of every request.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly HttpListener _l = new();
        public readonly int Port = IntegrationServiceTests.FreePort();
        public readonly List<string> Got = [];
        public volatile string Answer = """{"id":1}""", Reason = "OK";
        public volatile int Status = 200;
        public string? Location;
        public string Url => $"http://127.0.0.1:{Port}";
        public Listener()
        {
            _l.Prefixes.Add(Url + "/"); _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                    try
                    {
                        var c = await _l.GetContextAsync();
                        lock (Got) Got.Add(string.Join("\n", c.Request.Headers.AllKeys.Select(k => $"{k}: {c.Request.Headers[k]}")));
                        c.Response.StatusCode = Status; c.Response.StatusDescription = Reason;
                        if (Location != null) c.Response.RedirectLocation = Location;
                        await c.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Answer)); c.Response.Close();
                    }
                    catch { }
            });
        }
        public string All { get { lock (Got) return string.Join("\n\n", Got); } }
        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    private sealed class Desk : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public readonly SecretStore Secrets;
        private readonly Processor _p;
        private readonly RoomCheckService _checks;
        public TicketService S;
        public Desk() { _p = new Processor(Dir, 1); _checks = new RoomCheckService(_p); Secrets = new SecretStore(Dir); S = Make(); }
        public TicketService Make() => new(_p, _checks, Secrets, _ => new TicketFacts("Room", "x"), autoStart: false);
        public (bool Ok, int? Status, string? Error, string? ExternalId) Test() => S.TestAsync().GetAwaiter().GetResult();
        public void Dispose() { S.Dispose(); _checks.Dispose(); _p.Dispose(); }
    }

    [Test]
    public static void A_saved_login_isnt_sent_to_another_ticket_system()
    {
        using var first = new Listener(); using var second = new Listener(); using var d = new Desk();
        d.S.Save(new TicketSettingsChange { Enabled = true, Address = first.Url + "/desk", Secret = "SIGN-1234", Headers = new() { ["Authorization"] = "Basic c2VjcmV0" } });
        Assert.True(d.Test().Ok && first.All.Contains("Basic c2VjcmV0") && first.All.Contains("X-OpenVP-Signature"), "the first gets them");
        d.S.Save(new TicketSettingsChange { Address = first.Url + "/other" });
        Assert.True(d.Test().Ok && d.S.HasSecret && d.S.MissingHeaders.Count == 0, "another path of the same server keeps them");

        d.S.Save(new TicketSettingsChange { Address = second.Url });
        var r = d.Test();
        Assert.True(!r.Ok && r.Error!.Contains("another address") && second.Got.Count == 0 && !d.S.HasSecret && d.S.SecretElsewhere && d.S.MissingHeaders.Single() == "Authorization", "asked for again: " + r.Error);
        d.S.Save(new TicketSettingsChange { Headers = new() { ["Authorization"] = "Basic new" } });
        Assert.True(d.Test().Error!.Contains("signing secret") && second.Got.Count == 0, "the signing secret as well, and nothing goes out unsigned");
        d.S.Save(new TicketSettingsChange { Secret = "" });
        Assert.True(d.Test().Ok && second.All.Contains("Basic new") && !second.All.Contains("c2VjcmV0") && !second.All.Contains("X-OpenVP-Signature"), "with what was entered for it");
    }

    [Test]
    public static void Ticket_secrets_from_before_belong_to_the_address_of_then()
    {
        using var first = new Listener(); using var second = new Listener(); using var d = new Desk();
        d.S.Dispose();
        d.Secrets.Set("tickets.url", first.Url); d.Secrets.Set("tickets.secret", "SIGN-1234"); d.Secrets.Set("tickets.header.authorization", "Basic old");
        IntegrationFiles.Save(Path.Combine(d.Dir, "tickets.json"), new TicketSettings { Enabled = true, Headers = ["Authorization"] });
        d.S = d.Make(); // the first start of this version
        Assert.True(d.Test().Ok && first.All.Contains("Basic old"), "they go on working");
        d.Secrets.Set("tickets.url", second.Url); // as a file somebody replaced would
        d.S.Reload();
        Assert.True(!d.Test().Ok && second.Got.Count == 0, "and stay where they were");
    }

    [Test]
    public static void Tickets_never_go_to_a_metadata_address_and_an_answer_isnt_repeated()
    {
        using var l = new Listener(); using var d = new Desk();
        foreach (var bad in new[] { "http://169.254.169.254/latest", "http://[fd00:ec2::254]/", "http://[::ffff:169.254.169.254]/", "http://[2002:a9fe:a9fe::1]/", "http://100.100.100.200/" })
        {
            d.S.Save(new TicketSettingsChange { Enabled = true, Address = bad });
            Assert.True(d.Test() is { Ok: false, Error: { } e } && e.Contains("won't send tickets there"), bad);
        }
        d.S.Save(new TicketSettingsChange { Address = l.Url });
        Assert.True(d.Test() is { Ok: true, ExternalId: "1" }, "a private address is fine");
        l.Answer = """{"id":"<script>alert(1)</script>"}""";
        Assert.True(d.Test() is { Ok: true, ExternalId: null }, "a number that isn't one isn't taken");
        l.Answer = $$"""{"id":"{{new string('1', 101)}}"}""";
        Assert.True(d.Test() is { Ok: true, ExternalId: null }, "nor one that is too long");
        l.Status = 500; l.Reason = "SECRET-IN-THE-REASON"; l.Answer = "SECRET-IN-THE-ANSWER";
        Assert.True(d.Test() is { Ok: false, Status: 500, Error: "The ticket system answered 500." }, "only the status: " + d.Test().Error);
        l.Dispose();
        Assert.True(d.Test() is { Ok: false, Error: { } gone } && gone.Contains("couldn't be reached"), "said in words of our own");
    }

    [Test]
    public static void A_targets_key_stays_with_its_address()
    {
        var dir = Paths.TempData(); Directory.CreateDirectory(dir);
        var secrets = new SecretStore(dir);
        var s = new TargetStore(dir, secrets);
        var t = s.Add("Lobby", "http://127.0.0.1:9001", "the-key", null);
        t = s.Update(t.Id, "Lobby 2", "http://127.0.0.1:9001", null, null)!;
        Assert.True(s.KeyOf(t) == "the-key", "another name keeps it");
        foreach (var other in new[] { "http://127.0.0.1:9002", "https://127.0.0.1:9001", "http://localhost:9001" })
        {
            t = s.Update(t.Id, "Lobby", other, null, null)!;
            Assert.True(s.KeyOf(t) == null && !s.HasKey(t.Id), "not for " + other);
        }
        using var l = new Listener();
        t = s.Update(t.Id, "Lobby", l.Url, null, null)!;
        new PushClient(s).TestAsync(t).GetAwaiter().GetResult();
        Assert.True(l.Got.Count > 0 && !l.All.Contains("the-key"), "and it isn't sent");
        t = s.Update(t.Id, "Lobby", l.Url, "new-key", null)!;
        Assert.True(s.KeyOf(t) == "new-key", "entered again");

        // An imported list with another address for the same target.
        File.WriteAllText(Path.Combine(dir, "targets.json"), File.ReadAllText(Path.Combine(dir, "targets.json")).Replace(l.Url, "http://127.0.0.1:9009"));
        s.Reload();
        Assert.True(!s.HasKey(t.Id), "not by way of a file either");
        // From before.
        secrets.Set($"target.{t.Id}.key", "old-key");
        var again = new TargetStore(dir, secrets);
        t = again.Update(t.Id, "Lobby", "http://127.0.0.1:9010", null, null)!;
        Assert.True(again.KeyOf(t) == null && secrets.GetFor($"target.{t.Id}.key", "http://127.0.0.1:9009") == "old-key", "one from before belongs to the address of then");
    }

    [Test]
    public static void Alert_channels_keep_their_secrets_to_their_address()
    {
        using var first = new Listener(); using var second = new Listener();
        var dir = Paths.TempData(); Directory.CreateDirectory(dir);
        var secrets = new SecretStore(dir);
        var store = new AlertConfigStore(dir, secrets);
        AlertChannel Hook(string url) => new() { Id = "w", Name = "Hook", Type = "webhook", Url = url };
        AlertChannel Ntfy(string url) => new() { Id = "n", Name = "Ntfy", Type = "ntfy", Url = url, Topic = "room" };
        AlertChannel Mail(int port) => new() { Id = "m", Name = "Mail", Type = "email", Host = "127.0.0.1", Port = port, Security = "none", Username = "u", From = "a@example.org", To = "b@example.org" };
        store.Save(store.Current with { Rules = [], Channels = [Hook(first.Url), Ntfy(first.Url), Mail(25)] }, new Dictionary<string, string?> { ["alert.w.secret"] = "SIGN-1", ["alert.n.token"] = "TOKEN-1", ["alert.m.password"] = "PASS-1" });
        Assert.True(store.Current.Channels.All(c => store.Has(c, c.Type switch { "webhook" => "secret", "ntfy" => "token", _ => "password" })), "saved");
        using var d = new ChannelDispatcher(secrets.Get, new NoMail(), new AlertStream(), null, secrets);
        DeliveryOutcome Send(string id) => d.SendAsync(store.Current.Channel(id)!, new Notification("raised", "1", "x", "x", AlertSeverity.Info, "t", "t", 1, null, null, DateTimeOffset.UtcNow, 1, [], "h"), false).GetAwaiter().GetResult();
        Assert.True(Send("n").Ok && Send("w").Ok && first.All.Contains("TOKEN-1") && first.All.Contains("X-OpenVP-Signature"), "used");
        store.Save(store.Current with { Channels = [Hook(second.Url), Ntfy(second.Url), Mail(26)] });
        foreach (var id in new[] { "w", "n", "m" }) Assert.True(Send(id) is { Ok: false, Note: { } why } && why.Contains("another address"), id);
        Assert.True(second.Got.Count == 0 && store.Current.Channels.All(c => !store.Has(c, "secret") && !store.Has(c, "token") && !store.Has(c, "password")), "nothing went there");
        // A redirect doesn't carry a token on either.
        first.Status = 307; first.Location = second.Url + "/x";
        store.Save(store.Current with { Channels = [Hook(first.Url), Ntfy(first.Url), Mail(25)] });
        Assert.True(!Send("n").Ok && !Send("w").Ok && second.Got.Count == 0, "redirects aren't followed");
    }

    private sealed class NoMail : IEmailSender { public Task SendAsync(SmtpEndpoint server, EmailMessage message, CancellationToken ct) => throw new InvalidOperationException("must not be reached"); }

    [Test]
    public static void Webhooks_ask_again_and_never_show_a_login()
    {
        WebhookRule Rule(string url, string? secret, string auth) => new() { Id = "w", Url = url, Signal = "x", Secret = secret, Headers = new() { ["Authorization"] = auth, ["X-Note"] = "hi" } };
        var old = SlotIntegrations.CheckWebhooks([Rule("http://127.0.0.1:1/a", "SIGN", "Bearer abc")], []);
        Assert.True(old[0].ShownHeaders["Authorization"] == WebhookRule.SavedValue && old[0].ShownHeaders["X-Note"] == "hi", "only what isn't a login is shown");
        var kept = SlotIntegrations.CheckWebhooks([Rule("http://127.0.0.1:1/b", null, WebhookRule.SavedValue)], old)[0];
        Assert.True(kept.Secret == "SIGN" && kept.Headers["Authorization"] == "Bearer abc", "kept for the same server");
        Assert.True(Assert.Throws<ArgumentException>(() => SlotIntegrations.CheckWebhooks([Rule("http://127.0.0.1:2/b", "NEW", WebhookRule.SavedValue)], old)).Message.Contains("Authorization"), "the header");
        Assert.True(Assert.Throws<ArgumentException>(() => SlotIntegrations.CheckWebhooks([Rule("https://127.0.0.1:1/b", null, "Bearer new")], old)).Message.Contains("signing secret"), "the secret");
        Assert.True(SlotIntegrations.CheckWebhooks([Rule("http://127.0.0.1:2/b", "", "Bearer new")], old)[0].Secret == null, "or it is removed");
    }

    [Test]
    public static void The_mqtt_password_stays_with_its_broker()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 1);
        var secrets = new SecretStore(dir);
        Directory.CreateDirectory(Path.Combine(dir, "integrations"));
        File.WriteAllText(Path.Combine(dir, "integrations", "global.json"), """{"mqtt":{"host":"broker.test","port":1883}}""");
        secrets.Set("mqtt.password", "old-pw");
        var s = new IntegrationStore(p, secrets);
        Assert.Equal("old-pw", s.MqttPassword, "one from before");
        s.SetMqtt(s.Global.Mqtt with { Host = "thief.test" });
        Assert.True(s.MqttPassword == null, "another host");
        s.SetMqtt(s.Global.Mqtt with { Host = "broker.test", Tls = true });
        Assert.True(s.MqttPassword == null, "with TLS it is another place");
        s.SetMqtt(s.Global.Mqtt, "new-pw");
        Assert.Equal("new-pw", s.MqttPassword, "entered again");
        File.WriteAllText(Path.Combine(dir, "integrations", "global.json"), """{"mqtt":{"host":"thief.test","port":1883}}""");
        s.ReloadGlobal();
        Assert.True(s.MqttPassword == null, "nor by an import");
    }

    [Test]
    public static void The_store_hands_a_tied_secret_only_to_its_place()
    {
        var dir = Paths.TempData();
        var s = new SecretStore(dir);
        s.SetFor("a", "value\nwith a line", SecretStore.PlaceOf("https://Example.org/x?y"));
        Assert.True(s.GetFor("a", "https://example.org:443") == "value\nwith a line" && s.GetFor("a", "http://example.org:80") == null && s.GetFor("a", "") == null && s.Get("a") == null && s.Has("a"), "tied");
        Assert.True(s.IsForElsewhere("a", "http://example.org:80") && !s.IsForElsewhere("b", "http://example.org:80"), "and says so");
        s.Set("power.1.x", """{"To":"http://10.0.0.5:80","Value":"outlet-pw"}"""); s.Set("plain", "plain-pw");
        Assert.True(s.Sensitive().Order().SequenceEqual(new[] { "outlet-pw", "plain-pw", "value\nwith a line" }.Order()), string.Join("|", s.Sensitive()));
        Assert.Equal("x (hidden) y (hidden)", s.Hide("x outlet-pw y value\\nwith a line"), "also as JSON writes it");
        // An export with secrets carries the place along.
        var other = new SecretStore(Paths.TempData());
        foreach (var (k, v) in s.Snapshot()) other.Set(k, v);
        Assert.True(other.GetFor("a", "https://example.org:443") != null && other.GetFor("a", "http://thief.test:80") == null, "after an import too");
        s.SetFor("a", "", "x");
        Assert.True(!s.Has("a"), "removed");
    }
}
