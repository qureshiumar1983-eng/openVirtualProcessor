using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.FixMemory;
using OpenVP.Core.Hub;
using OpenVP.Core.Ops;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>The fix memory: what is counted as one incident, the sentence with its numbers, the order of playbooks, what leaves for other sites, files, and on a real server who may do what.</summary>
public static class FixMemoryTests
{
    private sealed class FakeRoom : IPlaybookRoom
    {
        public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names) => new(new Dictionary<string, object>(), names.ToList(), true);
        public string? Control(PlaybookSituation where, string name) => name;
    }
    private sealed class FakeExecutor : IPlaybookExecutor
    {
        public Task<PlaybookActOutcome> RunAsync(PlaybookActRequest request, CancellationToken cancel) => Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Done, "Done."));
    }

    private const string Book = """
        { "id": "cycle", "title": "Cycle it", "version": 1, "appliesTo": { "symptoms": ["no-picture"] }, "steps": [
          { "id": "go", "kind": "act", "text": "Switch it off and on?", "do": "power-cycle", "control": "projector", "risk": "medium", "approvedFor": ["technician"], "onPass": "ask", "onFail": "nok" },
          { "id": "ask", "kind": "ask", "text": "Picture?", "answers": [ { "id": "yes", "text": "Yes", "next": "ok" }, { "id": "no", "text": "No", "next": "cable" } ] },
          { "id": "cable", "kind": "say", "text": "Push in the cable.", "next": "ask2" },
          { "id": "ask2", "kind": "ask", "text": "And now?", "answers": [ { "id": "yes", "text": "Yes", "next": "ok" }, { "id": "no", "text": "No", "next": "nok" } ] },
          { "id": "ok", "kind": "end", "result": "fixed", "text": "Works." }, { "id": "nok", "kind": "end", "result": "escalate", "text": "Call someone." } ] }
        """;

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        public readonly Processor P;
        public readonly ProblemReportService Problems;
        public readonly PlaybookEngine Engine;
        public FixMemoryService S;
        public static readonly PlaybookActor Tech = new(PlaybookCaller.Technician, "Sam");
        public Rig()
        {
            P = new Processor(Dir, 3);
            Problems = new ProblemReportService(P, clock: () => Now);
            var store = new PlaybookStore(Dir); store.Save(Book);
            Engine = new PlaybookEngine(store, new FakeRoom(), new FakeExecutor(), null, null, () => Now, autoTick: false);
            S = Make();
        }
        public FixMemoryService Make() => new(P, Problems, null, Engine, w => w.DeviceId == "projector" ? w with { DeviceKind = "projector", Maker = "Acme", Model = "VX-4100" } : w, () => Now);
        public PlaybookSituation Trouble(int slot = 1) => new() { Slot = slot, Symptoms = ["no-picture"], DeviceId = "projector", DeviceKind = "projector", Maker = "Acme", Model = "VX-4100" };
        /// <summary>Goes through the playbook: yes at once, or the cable and then this answer.</summary>
        public void Play(string first, string? then = null, int slot = 1)
        {
            var v = Engine.Start("cycle", Trouble(slot), Tech);
            v = Engine.Continue(v.Id, v.Seq, Tech);
            Assert.Eventually(() => Engine.Get(v.Id)!.Phase == PlaybookPhase.Answer, "the action is done");
            v = Engine.Get(v.Id)!;
            v = Engine.Answer(v.Id, v.Seq, first, Tech);
            if (then != null) { v = Engine.Continue(v.Id, v.Seq, Tech); v = Engine.Answer(v.Id, v.Seq, then, Tech); }
            Assert.True(v.ReachedEnd, "at an end");
        }
        public ProblemReport Report(int slot = 1) => Problems.Report(new ProblemRequest(slot, "no-picture", null, "Kim")).Report!;
        public void Later(double hours) => Now += TimeSpan.FromHours(hours);
        public string File1 => Path.Combine(Dir, "history", "fix-memory", "cases.json");
        public void Dispose() { S.Dispose(); Engine.Dispose(); Problems.Dispose(); P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    [Test]
    public static void Counts_incidents_and_says_so_with_its_numbers()
    {
        using var r = new Rig();
        Assert.True(r.S.Look(r.Trouble()) == null, "nothing yet");
        for (var i = 0; i < 12; i++) { r.Later(5); r.S.Add(new(1, "no-picture", "projector", Fix: "power-cycle"), "Sam"); }
        r.Later(5); r.S.Add(new(2, "no-picture", DeviceKind: "projector", Maker: "ACME", Model: "vx 4100", Fix: "cable", Worked: false), "Sam");
        r.Later(5); r.S.Add(new(1, "no-picture", "projector", Cause: "device-broken"), "Sam");
        var c = r.S.Look(r.Trouble())!;
        Assert.True(c is { Scope: "model", Seen: 14, Fixed: 12, NotFixed: 1, Unknown: 1 }, c.ToString());
        Assert.Equal("Seen 14 times on this model (VX-4100): 12 fixed by a power cycle, 1 not fixed, 1 closed without a word about the fix. Tried without success: a cable once.", c.Text, "the sentence");
        Assert.True(r.S.Look(r.Trouble(), n => n == 2) is { Seen: 1, Fixed: 0 }, "only the slots the caller may see");
        Assert.True(r.S.Look(new() { Slot = 3, Symptoms = ["no-picture"], DeviceKind = "projector", Model = "Other" }) is { Scope: "kind", Seen: 14 }, "else the kind of device");
        Assert.True(r.S.Look(new() { Slot = 3, Symptoms = ["no-picture"] }) is { Scope: "symptom" } && r.S.Look(new() { Slot = 3, Symptoms = ["no-sound"], Model = "VX-4100" }) == null, "another trouble isn't counted");
        foreach (var bad in new FixNote[] { new(1, "no-picture"), new(1, Fix: "cable"), new(1, "no-picture", Fix: "magic"), new(1, "no-picture", Cause: "magic"), new(1, "NO!", Fix: "cable"), new(1, "no-picture", Words: new string('x', 301)) }) Assert.Throws<ArgumentException>(() => r.S.Add(bad, "Sam"));
        Assert.Throws<KeyNotFoundException>(() => r.S.Add(new(1, Fix: "cable", Report: "nope"), "Sam"));
        r.S.Dispose(); r.S = r.Make();
        Assert.Equal(14, r.S.Look(r.Trouble())!.Seen, "after a restart");
        File.WriteAllText(r.File1, "{ half"); r.S.Reload();
        Assert.True(r.S.List().Count == 0 && r.S.Problem!.Contains(".bad") && File.Exists(r.File1 + ".bad"), "damaged");
        File.WriteAllText(r.File1, """{"cases":[null,{"id":"a","slot":9},{"id":"b","slot":1,"fix":"magic"},{"id":"c","slot":1,"symptom":"no-picture","fix":"cable","worked":true,"incident":null,"by":null}]}"""); r.S.Reload();
        Assert.True(r.S.List().Single() is { Id: "c", Incident: "c" }, "nonsense is left out");
    }

    [Test]
    public static void Learns_from_playbooks_and_reports_and_counts_one_trouble_once()
    {
        using var r = new Rig();
        var report = r.Report(); r.Later(.1);
        r.Play("yes");
        Assert.True(r.S.List().Single() is { Source: "playbook", Fix: "power-cycle", Worked: true, Model: "VX-4100", PlaybookId: "cycle" }, "what was done last: " + r.S.List()[0]);
        r.Problems.Close(1, report.Id, "Lee");
        Assert.True(r.S.Look(r.Trouble()) is { Seen: 1, Fixed: 1 } && r.S.List().Count == 1, "the report is the same trouble, and says nothing new");
        r.Later(5); r.Play("no", "yes");
        Assert.True(r.S.List()[0] is { Fix: "playbook-steps", Worked: true } && r.S.Look(r.Trouble())!.Text.Contains("1 fixed by the steps of “Cycle it”"), "not the action before it: " + r.S.Look(r.Trouble())!.Text);
        r.Later(5); r.Play("no", "no"); r.Later(.5); r.Play("yes");
        Assert.True(r.S.Look(r.Trouble()) is { Seen: 3, Fixed: 3 } x && x.Fixes.Any(f => f is { Fix: "playbook-steps", Failed: 1 }), "two tries at one incident");
        var v = r.Engine.Start("cycle", r.Trouble(), Rig.Tech); r.Engine.Stop(v.Id, Rig.Tech);
        Assert.Equal(3, r.S.Look(r.Trouble())!.Seen, "one that was stopped says nothing");

        r.Later(5); var second = r.Report(); r.Later(.1); r.Problems.Close(1, second.Id, "Lee");
        Assert.True(r.S.Look(new() { Slot = 1, Symptoms = ["no-picture"] }) is { Seen: 4, Unknown: 1 }, "closed without a word");
        r.S.Add(new(1, Fix: "battery", Report: second.Id), "Lee");
        Assert.True(r.S.Look(new() { Slot = 1, Symptoms = ["no-picture"] }) is { Seen: 4, Unknown: 0, Fixed: 4 }, "written down afterwards");
        r.Problems.Reopen(1, second.Id, "Lee");
        Assert.True(r.S.Look(new() { Slot = 1, Symptoms = ["no-picture"] }) is { Seen: 4, NotFixed: 1, Fixed: 3 }, "it wasn't fixed after all");
        r.S.Add(new(1, Fix: "replaced", Report: second.Id), "Lee"); r.Problems.Close(1, second.Id, "Lee");
        Assert.True(r.S.Look(new() { Slot = 1, Symptoms = ["no-picture"] }) is { Seen: 4, NotFixed: 0, Fixed: 4 } y && y.Fixes.Any(f => f is { Fix: "battery", Fixed: 0, Failed: 1 }) && y.Fixes.Any(f => f is { Fix: "replaced", Fixed: 1 }), "the second fix counts, the first is one that didn't help");
        Assert.True(r.S.Delete(1, r.S.List()[0].Id) != null && r.S.Delete(2, r.S.List()[0].Id) == null, "taken back, in its own room only");
    }

    [Test]
    public static void Past_fixes_move_a_playbook_a_little_and_never_over_a_safer_one()
    {
        static StoredPlaybook Pb(string id, string risk, string extra = "") => new(Playbook.Parse($$"""{ "id": "{{id}}", "title": "{{id}}", "appliesTo": { "symptoms": ["no-picture"]{{extra}} }, "steps": [ {{(risk == "" ? "" : $$"""{ "id": "a", "kind": "act", "text": "x", "do": "press", "control": "P", "risk": "{{risk}}", "approvedFor": ["technician"], "onPass": "e", "onFail": "e" },""")}} { "id": "e", "kind": "end", "result": "fixed", "text": "x" } ] }"""), PlaybookSource.Own);
        StoredPlaybook[] all = [Pb("a-look", ""), Pb("b-look", ""), Pb("c-press", "medium"), Pb("d-exact", "", ", \"roomTypes\": [\"boardroom\"]")];
        var where = new PlaybookSituation { Slot = 1, Symptoms = ["no-picture"], RoomType = "boardroom" };
        string Order(params (string Id, int Yes, int No)[] past) => string.Join(",", PlaybookMatcher.Match(all, where, null, 20, past.ToDictionary(p => p.Id, p => new PlaybookPast(p.Yes, p.No, $"{p.Yes} of {p.Yes + p.No}"))).Select(m => m.Id));
        Assert.Equal("d-exact,a-look,b-look,c-press", Order(), "as before");
        Assert.Equal("d-exact,b-look,a-look,c-press", Order(("b-look", 3, 1)), "up over an equal one");
        Assert.Equal("d-exact,a-look,b-look,c-press", Order(("c-press", 500, 0)), "a riskier one stays behind the safe ones that fit as well, however often it helped");
        Assert.Equal("d-exact,b-look,a-look,c-press", Order(("b-look", 500, 0)), "and one more thing that fits always counts more");
        Assert.Equal("d-exact,a-look,b-look,c-press", Order(("b-look", 1, 9)), "a bad record adds nothing");
        var m = PlaybookMatcher.Match(all, where, null, 20, new Dictionary<string, PlaybookPast> { ["b-look"] = new(3, 1, "It fixed this 3 of 4 times here"), ["none"] = new(9, 0, "x") });
        Assert.True(m.Count == 4 && m.Single(x => x.Id == "b-look").Reasons[^1].Contains("3 of 4"), "with its numbers, and nothing that doesn't fit");
        using var r = new Rig();
        r.Play("yes"); r.Later(5); r.Play("no", "no"); r.Later(5); r.Play("yes", slot: 2);
        Assert.Equal("It fixed this 2 of 3 times on this model (VX-4100)", r.S.Past(r.Trouble())["cycle"].Text, "the reason");
        Assert.True(r.S.Past(r.Trouble(), n => n == 2)["cycle"] is { Fixed: 1, NotFixed: 0 }, "only from rooms the caller may see");
    }

    [Test]
    public static void Only_counts_leave_and_only_when_allowed()
    {
        using var r = new Rig();
        r.P.Slot(1).UpdateSettings(s => s with { Name = "Boardroom" });
        r.S.Add(new(1, "no-picture", "projector", Cause: "device-stuck", Fix: "power-cycle", Words: "Kim at 10.0.0.5 in the Boardroom switched it off"), "Kim");
        r.S.Add(new(2, "no-sound", DeviceKind: "dsp", Model: "Boardroom amp", Fix: "cable"), "Lee"); r.S.Add(new(2, "my-own", Fix: "cable", DeviceKind: "gadget", Maker: "http://x.y/z"), "Lee");
        Assert.True(r.S.Outgoing(null, []) == null, "nothing until a person switches it on");
        r.S.Share(new(true));
        string Sent(int[]? slots = null) => JsonSerializer.Serialize(r.S.Outgoing(slots, ["Torys"]), HubLink.Json);
        var sent = Sent();
        Assert.True(sent.Contains("power-cycle") && sent.Contains("VX-4100") && sent.Contains("no-sound"), sent);
        foreach (var no in new[] { "Boardroom", "Kim", "Lee", "10.0.0.5", "slot", "words\":[", "my-own", "gadget", "x.y", "2026", "Torys" }) Assert.True(!sent.Contains(no, StringComparison.OrdinalIgnoreCase), $"“{no}” stays here: {sent}");
        Assert.True(!Sent([2]).Contains("power-cycle"), "only slots the hub may see");
        r.S.Share(new(true, true));
        sent = Sent();
        Assert.True(sent.Contains("switched it off") && !sent.Contains("10.0.0.5") && !sent.Contains("Boardroom"), "words, without address and room: " + sent);

        // The hub adds up the others, and only for one that shares.
        var dir = Paths.TempData();
        var hub = new HubStore(dir);
        HubSite Join(string name) { var (s, code) = hub.AddSite(name); hub.Enroll(code, name, "1"); return hub.Site(s.Id)!; }
        var (a, b, c) = (Join("Torys"), Join("GS1"), Join("Hines"));
        var store = new SharedFixStore(dir, hub);
        JsonElement J(FixShare s) => JsonSerializer.SerializeToElement(s, HubLink.Json);
        FixRow Row(int n) => new() { Symptom = "no-picture", Kind = "projector", Model = "VX-4100", Seen = 999, Fixed = 999, NotFixed = 1, Fixes = [new("power-cycle", n, 0), new("magic", 50, 0)] };
        store.Accept(a, J(new(1, true, true, [Row(5)], [new("Hold the button", "no-picture", "projector", null, "VX-4100", "power-cycle", Site: "Someone else")])));
        store.Accept(b, J(new(1, true, false, [Row(7)], [new("Wait a bit")])));
        long t = 0, t2 = 0, t3 = 0;
        Assert.True(store.For(c.Id, ref t) == null, "one that doesn't share gets nothing");
        r.S.Incoming(J(store.For(a.Id, ref t2)!));
        Assert.True(r.S.OtherSites == 1 && r.S.Elsewhere(r.Trouble()) is { Seen: 8, Fixed: 7, NotFixed: 1 } e && e.Text.StartsWith("At the other site that shares: seen 8 times on this model"), "only the others, and numbers that add up: " + r.S.Elsewhere(r.Trouble())?.Text);
        Assert.True(store.For(a.Id, ref t2) == null, "nothing new, nothing sent");
        var words = store.For(b.Id, ref t3)!.Words!.Single();
        Assert.True(words is { Text: "Hold the button", Site: "Torys" }, "the hub's name for the site, as it allowed: " + words);
        Assert.True(r.S.WordsElsewhere(r.Trouble()).Count == 0 || r.S.WordsElsewhere(r.Trouble())[0].Site == null, "no name without leave");
        Assert.True(new SharedFixStore(dir, hub).Shares(a.Id), "after a restart of the hub");
        store.Accept(a, J(new(1, false)));
        Assert.True(!store.Shares(a.Id) && !new SharedFixStore(dir, hub).Shares(a.Id) && store.For(b.Id, ref t3)!.Rows!.Count == 0, "forgotten when it stops");
        store.Accept(b, JsonDocument.Parse("""{"v":2,"on":true}""").RootElement); store.Accept(b, JsonDocument.Parse("[]").RootElement); store.Accept(b, JsonDocument.Parse("""{"v":1,"on":true,"rows":[null,{"seen":-5}],"words":[null]}""").RootElement);
        r.S.Share(new(false, true));
        Assert.True(r.S.Outgoing(null, []) is { On: false, Rows: null } && r.S.OtherSites == null && r.S.Sharing is { Words: false }, "off tells the hub to forget");
        try { Directory.Delete(dir, true); } catch { }
    }

    private static string Token(OpsTestServer s, string scope, params int[] slots) =>
        s.Post("/api/tokens", new { name = scope + string.Join("", slots), scope, slots = slots.Length == 0 ? null : slots }).Json.GetProperty("token").GetString()!;

    [Test]
    public static void Rest_and_mcp_keep_to_permissions_and_slots()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        s.Post("/api/users", new { name = "tess", password = "a-long-password-1", role = "technician" });
        using var tess = new SecClient(s); tess.Login("tess", "a-long-password-1");
        using var none = new SecClient(s); using var ro = new SecClient(s, Token(s, "read-only")); using var two = new SecClient(s, Token(s, "admin", 2));
        var body = new { symptom = "no-picture", deviceKind = "projector", model = "VX-4100", fix = "power-cycle", words = "Hold it <b>10 seconds" };
        foreach (var (c, want) in new[] { (none, 401), (ro, 403), (two, 403) }) Assert.Equal(want, c.Post("/api/slots/1/fixes", body).Status, "adding");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        var made = tess.Post("/api/slots/1/fixes", body);
        Assert.True(made.Status == 200 && made.Json.GetProperty("by").GetString() == "tess", "a technician, also in a locked room: " + made.Text);
        s.Delete("/api/slots/1/lock");
        foreach (var bad in new object[] { new { fix = 5 }, new { fix = "nope", symptom = "no-picture" }, new { fix = "cable" }, new { symptom = "no-picture", fix = "cable", close = true } }) Assert.Equal(400, tess.Post("/api/slots/1/fixes", bad).Status, "bad: " + JsonSerializer.Serialize(bad));
        Assert.True(ro.Get("/api/fixes?symptom=no-picture&model=vx4100").Json.GetProperty("before").GetProperty("here").GetProperty("text").GetString() == "Seen once on this model (vx4100): 1 fixed by a power cycle.", ro.Get("/api/fixes?symptom=no-picture&model=vx4100").Text);
        Assert.True(!two.Get("/api/fixes?symptom=no-picture").Text.Contains("VX-4100") && two.Get("/api/fixes?slot=1").Status == 403, "only their slots");
        Assert.True(two.Post("/api/slots/2/playbooks/match", new { symptoms = new[] { "no-picture" } }) is { Status: 200 } q && !q.Text.Contains("Seen once") && s.Post("/api/slots/2/playbooks/match", new { symptoms = new[] { "no-picture" } }).Text.Contains("Seen once"), "with the playbooks");

        var report = s.Post("/api/slots/1/problems", new { what = "no-sound" }).Json.GetProperty("report").GetProperty("id").GetString()!;
        Assert.Equal(200, tess.Post("/api/slots/1/fixes", new { cause = "cable", fix = "cable", report, close = true }).Status, "with a report");
        Assert.True(s.Get($"/api/slots/1/problems/{report}").Json.GetProperty("status").GetString() == "closed" && s.Get("/api/fixes?symptom=no-sound").Json.GetProperty("before").GetProperty("here").GetProperty("seen").GetInt32() == 1, "closed, and counted once");

        foreach (var (c, want) in new[] { (tess, 403), (ro, 403), (two, 403) }) Assert.Equal(want, c.Put("/api/fixes/sharing", new { on = true }).Status, "sharing is an Admin's");
        Assert.True(s.Get("/api/fixes/sharing").Json is var off && !off.GetProperty("on").GetBoolean() && s.Put("/api/fixes/sharing", new { on = true }).Json.GetProperty("preview").ToString().Contains("power-cycle"), "with what would be sent");
        var feed = s.Get("/api/activity").Text;
        Assert.True(feed.Contains("fix.save") && feed.Contains("fix.sharing") && !feed.Contains("10 seconds"), "in the feed, without the words");

        (bool Error, string Text) Ask(string key, Dictionary<string, object?> args)
        {
            var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
            var r = c.CallToolAsync("fix_memory", args).GetAwaiter().GetResult();
            c.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
        }
        Assert.True(Ask(ro.Bearer!, new() { ["symptom"] = "no-picture" }).Text.Contains("Seen once") && !Ask(two.Bearer!, new() { ["symptom"] = "no-picture" }).Text.Contains("Seen once"), "found");
        Assert.True(Ask(ro.Bearer!, new() { ["action"] = "add", ["slot"] = 1, ["symptom"] = "no-picture", ["fix"] = "cable" }).Error && Ask(s.Key, new() { ["action"] = "add", ["symptom"] = "no-picture", ["fix"] = "cable" }).Error, "refused");
        Assert.True(Ask(s.Key, new() { ["action"] = "add", ["slot"] = 1, ["symptom"] = "no-picture", ["fix"] = "cable" }) is { Error: false } ok && ok.Text.Contains("(MCP)"), "added");
        var id = made.Json.GetProperty("id").GetString();
        Assert.True(ro.Delete($"/api/slots/1/fixes/{id}").Status == 403 && tess.Delete($"/api/slots/2/fixes/{id}").Status == 404 && tess.Delete($"/api/slots/1/fixes/{id}").Status == 200, "taken back");
        var zip = Path.Combine(s.Dir, "x.openvp");
        using (var fs = File.Create(zip)) new ProcessorExporter(s.P.DataDirectory, s.P.Slots.Count, null).Export(fs);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Assert.True(!z.Entries.Any(e => e.FullName.Contains("fix-")), "only with the history, and the switches never");
    }
}
