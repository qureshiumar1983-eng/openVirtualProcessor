using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core.Hub;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>Fleet runs: one call at many sites. The sites are stand-ins here; <see cref="HubMcpTests"/> has real ones.</summary>
public static class FleetRunTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData(); public readonly HubStore Store; public readonly FleetStore Fleet; public readonly AuditLog Audit; public readonly FleetRuns Runs;
        public readonly Dictionary<string, HubSiteReport> Up = new();
        public readonly List<(string Site, string Tool, string Scope, string User, JsonElement Args)> Calls = new();
        public Func<string, string, JsonElement, CancellationToken, Task<object>> Answer = (_, _, _, _) => throw new InvalidOperationException();
        public int Now, Most;

        public Rig()
        {
            Store = new HubStore(Dir); Fleet = new FleetStore(Dir, Store); Audit = new AuditLog(Dir);
            Runs = new FleetRuns(Store, id => { lock (Up) return Up.GetValueOrDefault(id); }, async (s, who, tool, args, _, ct) =>
            {
                lock (Calls) { Calls.Add((s.Id, tool, who.Scope, who.Name, args)); Most = Math.Max(Most, ++Now); }
                try
                {
                    var a = await Answer(s.Id, tool, args, ct);
                    return a is HubReply r ? r : new HubReply(JsonSerializer.SerializeToElement(new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(a) } } }), null);
                }
                finally { lock (Calls) Now--; }
            }, Audit, Fleet) { Poll = TimeSpan.FromMilliseconds(5) };
        }

        public static HubReply No(string why) => new(JsonSerializer.SerializeToElement(new { isError = true, content = new[] { new { type = "text", text = why } } }), null);

        /// <summary>A site that is online with these programs in slots 1, 2, …; each program's file is reported as its own version.</summary>
        public HubSite Site(string name, string version = "0.2.0", params (string Program, string File)[] slots)
        {
            var (s, code) = Store.AddSite(name); s = Store.Enroll(code, "0123456789abcdef", version)!.Value.Site;
            Up[s.Id] = new HubSiteReport("operator", null, slots.Select((p, i) => new HubProgram(i + 1, null, p.Program, "Running")).ToList(), version, DateTimeOffset.UtcNow.AddMinutes(-1));
            Fleet.Accept(s, JsonSerializer.SerializeToElement(new FleetReport(1, slots.Select((p, i) => new FleetRoom(i + 1, null, p.Program, p.File, "Running", "green", "ok", null)).ToList()), HubLink.Json));
            return s;
        }
        public HubPerson Person(string name = "Umar", string scope = "operator", string[]? sites = null) => Store.AddPerson(name, scope, sites).Person;
        public FleetRunView Go(HubPerson who, FleetRunRequest q) { var r = Runs.Start(who, "1.2.3.4", q); return End(who, r.Id); }
        public FleetRunView End(HubPerson who, string id) { var v = Runs.WaitAsync(who, id, TimeSpan.FromSeconds(20), 500, default).GetAwaiter().GetResult()!; Assert.True(v.State != "running", "it ends"); return v; }
        public int Count(string tool) { lock (Calls) return Calls.Count(c => c.Tool == tool); }
        public void Dispose() { Runs.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static object SlotOf(string program, string state = "Running", string mode = "stop", bool autostart = true) => new { number = 1, state, program, autostart, startDelaySeconds = 0, cwsPublic = false, mcpTesting = true, crash = new { mode, maxRestarts = 3, windowMinutes = 10, stuckSeconds = 0, faultOnUnhandled = false } };
    private static object HealthOf(params (int Slot, string Status)[] rooms) => new { slots = rooms.Select(r => new { slot = r.Slot, slotName = "Room " + r.Slot, status = r.Status, reason = r.Status == "green" ? "The room check passed." : "It failed.\u202e", lastTested = DateTimeOffset.UtcNow }) };
    private static string Line(FleetRunRow r) => $"{r.Site}:{r.Slot}={r.Status}/{r.Outcome}";
    private static void Refused(string has, Action a) { try { a(); } catch (ArgumentException e) { Assert.True(e.Message.Contains(has), $"“{e.Message}” has “{has}”"); return; } Assert.True(false, "refused: " + has); }

    [Test]
    public static void Fleet_run_health_reads_all_sites_and_offline_is_unknown()
    {
        using var g = new Rig();
        g.Site("A", "0.2.0", ("Board", "aaaaaaaaaaaa"), ("Board", "aaaaaaaaaaaa")); g.Site("B", "0.2.0", ("Board", "bbbbbbbbbbbb")); g.Site("C", "0.1.0", ("Board", "aaaaaaaaaaaa"), ("Lobby", "cccccccccccc"));
        var off = g.Site("Off", "0.1.0", ("Board", "dddddddddddd")); g.Up.Remove(off.Id); g.Site("Bad", "0.2.0", ("Board", "aaaaaaaaaaaa")); g.Site("Secret");
        g.Answer = (site, tool, args, _) => Task.FromResult<object>((site, tool) switch
        {
            ("bad", "get_room_health") => Rig.No("Your account isn't allowed to do that."),
            ("a", "get_room_health") => HealthOf((1, "green"), (2, "green")),
            ("b", "get_room_health") => HealthOf((1, "red")),
            ("c", "get_room_health") => HealthOf((1, "green"), (2, "green")),
            ("a", _) => args.GetProperty("slot").GetInt32() == 2 ? SlotOf("Board", mode: "restart") : SlotOf("Board"),
            ("c", _) => args.GetProperty("slot").GetInt32() == 2 ? SlotOf("Lobby", "Stopped", autostart: false) : SlotOf("Board"),
            _ => SlotOf("Board")
        });
        var who = g.Person(scope: "programmer", sites: ["a", "b", "c", "off", "bad"]);
        var v = g.Go(who, new());
        Assert.Equal("b:1=red/answered,bad:=unknown/refused,off:=unknown/offline,c:2=amber/answered,a:1=green/answered,a:2=green/answered,c:1=green/answered", string.Join(",", v.Rows!.Select(Line)), "worst first; the site this person may not use isn't there");
        Assert.Equal(new FleetRunSummary(7, 1, 2, 1, 3), v.Summary, "counts");
        Assert.True(v.State == "done" && v.SitesDone == 5 && v.Rows![0].Reason == "It failed." && v.Rows.Single(r => r.Site == "off").Reason.Contains("Nothing was sent") && v.Rows.Single(r => r.Slot == 2 && r.Site == "c").Reason == "The program isn't running.", "reasons, cleaned: " + JsonSerializer.Serialize(v));
        Assert.True(g.Calls.All(c => c.Scope == "read-only" && c.User == "Umar") && g.Calls.All(c => c.Site != "off" && c.Site != "secret"), "reads go out with read-only access, and nothing to an offline or hidden site");
        Assert.Equal("After a crash a:2 restarts/stays stopped 3 of 4;OpenVP version c: 0.1.0/0.2.0 2 of 3;Program version b:1 bbbbbbb/aaaaaaa 3 of 4", string.Join(";", v.Drift!.Select(d => $"{d.What} {d.Site}:{d.Slot} {d.Value}/{d.Usual} {d.Same} of {d.Of}")), "drift within the same program, without the rooms nobody could read");
        Assert.True(g.Runs.Get(g.Person("Other"), v.Id) == null && g.Runs.List(g.Person("Third")).Count == 0 && g.Runs.Get(null, v.Id) != null, "only its owner and the admin see a run");
        Assert.True(g.Audit.Query(new AuditFilter { Action = "hub.fleet" }).Count == 2 && g.Audit.Query(new AuditFilter { Action = "hub.call" }).Count == 4, "in the audit log");

        // A green answer without having seen the program isn't good.
        g.Answer = (_, tool, _, _) => Task.FromResult<object>(tool == "get_slot" ? Rig.No("no") : HealthOf((1, "green")));
        Assert.Equal("a:1=unknown/refused,a:3=unknown/skipped", string.Join(",", g.Go(who, new(Sites: ["a:1", "a:3"])).Rows!.Select(Line)), "named rooms");
    }

    [Test]
    public static void Fleet_run_drift_without_a_most_common_value_blames_nobody()
    {
        FleetFact F(string s, string v, string g = "P") => new(s, s, 1, null, g, "X", v);
        Assert.Equal("a:1:,b:2:", string.Join(",", FleetDrift.Find([F("a", "1"), F("b", "2")]).Select(d => $"{d.Site}:{d.Value}:{d.Usual}")), "one against one lists both");
        Assert.Equal(0, FleetDrift.Find([F("a", "1"), F("b", "2", "Q"), F("c", "1")]).Count, "other programs aren't compared");
    }

    [Test]
    public static void Fleet_run_check_follows_the_site_and_its_rules()
    {
        using var g = new Rig();
        g.Site("A", "1", ("P", "a"), ("P", "a")); g.Site("B", "1", ("P", "a")); g.Site("C", "1", ("P", "a"), ("P", "a"), ("P", "a"), ("P", "a")); g.Site("D", "1", ("P", "a"));
        object Check(string id, string name = "Night", bool enabled = true, bool presses = true, object? live = null) => new { id, name, enabled, presses, live };
        var live = new { requireIdleMinutes = 5 };
        g.Answer = (site, tool, args, _) =>
        {
            var slot = args.TryGetProperty("slot", out var n) ? n.GetInt32() : 0;
            return Task.FromResult<object>((site, tool, slot) switch
            {
                ("a", "list_room_checks", 1) => new { checks = new[] { Check("x", live: live), Check("y", "Other") } },
                ("a", "list_room_checks", 2) => new { checks = Array.Empty<object>() },
                ("b", "list_room_checks", _) => new { checks = new[] { Check("q", "night", presses: false) } },
                ("c", "list_room_checks", 1) => new { checks = new[] { Check("n") } },
                ("c", "list_room_checks", 2) => new { checks = new[] { Check("n", enabled: false, live: live) } },
                ("c", "list_room_checks", 3) => new { checks = new[] { Check("n", live: live), Check("m", live: live) } },
                ("c", "list_room_checks", 4) => new { checks = new[] { new { id = "n", name = "Night", enabled = true } } },
                ("d", "list_room_checks", _) => new { checks = new[] { Check("other", "Weekly", live: live) } },
                ("a", "run_room_check", _) => new { id = "r1", status = "red", reason = "1 of 2 tests failed.", finished = DateTimeOffset.UtcNow, passed = 1, failed = 1 },
                ("b", "run_room_check", _) => Rig.No("Slot 1 isn't marked for AI testing."),
                _ => SlotOf("P")
            });
        };
        var who = g.Person();
        var v = g.Go(who, new("check", ["a", "B", "c", "d"], " night "));
        Assert.Equal("a:1=red/answered,b:1=unknown/refused,c:1=unknown/skipped,c:2=unknown/skipped,c:3=unknown/skipped,c:4=unknown/skipped,d:=unknown/skipped", string.Join(",", v.Rows!.Select(Line)), "the table");
        Assert.True(v.Rows![0] is { RunId: "r1", Passed: 1, Failed: 1 } && v.Rows[1].Reason.Contains("AI testing") && v.Rows[2].Reason.Contains("live") && v.Rows[3].Reason.Contains("switched off") && v.Rows[4].Reason.Contains("2 checks"), "reasons: " + JsonSerializer.Serialize(v.Rows));
        Assert.True(g.Calls.Where(c => c.Tool == "run_room_check").Select(c => c.Site).Order().SequenceEqual(["a", "b"]) && g.Calls.Where(c => c.Tool == "run_room_check").All(c => c.Scope == "operator"), "only the two that may run are called, once");
        Assert.True(g.Audit.Query(new AuditFilter { Text = "run_room_check at A" }).Single() is { Slot: 1, Detail: "ok" }, "each run is audited");

        g.Calls.Clear();
        Refused("Name the sites", () => g.Runs.Start(who, "", new("check", null, "Night")));
        Refused("no site “a:9:1”", () => g.Runs.Start(who, "", new("check", ["b", "a:9:1"], "Night")));
        Refused("which room check", () => g.Runs.Start(who, "", new("check", ["a"])));
        Refused("health, check or suite", () => g.Runs.Start(who, "", new("press", ["a"])));
        Refused("read-only", () => g.Runs.Start(g.Person("Reader", "read-only"), "", new("check", ["a"], "Night")));
        Refused("that you may use", () => g.Runs.Start(g.Person("Limited", sites: ["b"]), "", new("health", ["a"])));
        Refused("1 to 20", () => g.Runs.Start(who, "", new(AtOnce: 21)));
        Refused("1 to 1800", () => g.Runs.Start(who, "", new(TimeoutSeconds: 0)));
        const string press = """{"name":"S","tests":[{"name":"t","steps":[{"press":"x"}]}]}""";
        Refused("which room", () => g.Runs.Start(who, "", new("suite", ["a"], Suite: press)));
        Refused("live", () => g.Runs.Start(who, "", new("suite", ["a:1"], Suite: press)));
        Refused("Nothing was sent", () => g.Runs.Start(who, "", new("suite", ["a:1"], Suite: "{")));
        Assert.Equal(0, g.Calls.Count, "a refused run sends nothing");
    }

    [Test]
    public static void Fleet_run_suite_maps_outcomes()
    {
        using var g = new Rig(); g.Site("A", "1", ("P", "a"), ("P", "a"), ("P", "a"), ("P", "a"), ("P", "a"));
        g.Answer = (_, tool, args, _) => Task.FromResult<object>(tool != "run_test_suite" ? SlotOf("P") : args.GetProperty("slot").GetInt32() switch
        {
            1 => new { outcome = "PASSED", result = new { tests = new[] { new { name = "t", status = "PASS" } }, passedCount = 1, failed = 0, errors = 0 } },
            2 => new { outcome = "FAILED", result = new { tests = new[] { new { name = "t", status = "PASS" }, new { name = "Display on", status = "FAIL" } }, passedCount = 1, failed = 1, errors = 0, teardownFailures = new[] { new { step = "x" } } } },
            5 => new { outcome = "PASSED", result = new { workaround = "Running without the projector until 17:00", tests = new[] { new { name = "t", status = "PASS" } }, passedCount = 1, failed = 0, errors = 0 } },
            3 => new { outcome = "ABORTED", result = new { aborted = "someone touched a panel.", tests = Array.Empty<object>() } },
            _ => new { outcome = "NEW WORD", result = new { } }
        });
        var v = g.Go(g.Person(), new("suite", ["a:1", "a:2", "a:3", "a:4", "a:5"], Suite: """{"name":"S","live":{"requireIdleMinutes":1},"tests":[{"name":"t","steps":[{"press":"x"}]}]}"""));
        Assert.Equal("2red,3amber,4amber,5amber,1green", string.Join(",", v.Rows!.Select(r => r.Slot + r.Status)), "a word this hub doesn't know isn't a pass");
        Assert.True(v.Rows![0].Reason is var w && w.Contains("1 of 2 tests failed: “Display on”") && w.Contains("back to normal") && v.Rows[1].Reason.Contains("touched"), "reasons: " + w);
    }

    [Test]
    public static void Fleet_run_keeps_its_limit_times_out_and_cancels()
    {
        using var g = new Rig(); foreach (var n in new[] { "A", "B", "C", "D", "E", "F" }) g.Site(n, "1", ("P", "a"));
        var who = g.Person();
        g.Answer = async (_, tool, _, ct) => { await Task.Delay(30, ct); return tool == "get_slot" ? SlotOf("P") : HealthOf((1, "green")); };
        Assert.Equal(6, g.Go(who, new(AtOnce: 2)).Summary.Green, "all"); Assert.True(g.Most == 2, "two sites at once: " + g.Most);

        g.Answer = async (site, tool, _, ct) => { if (site == "b") await Task.Delay(-1, ct); return tool == "get_slot" ? SlotOf("P") : HealthOf((1, "green")); };
        var v = g.Go(who, new(Sites: ["a", "b"], TimeoutSeconds: 1));
        Assert.Equal("b:=unknown/timeout,a:1=green/answered", string.Join(",", v.Rows!.Select(Line)), "a slow site doesn't hold up the others");

        g.Calls.Clear();
        g.Answer = async (_, _, _, ct) => { await Task.Delay(-1, ct); return 0; };
        var r = g.Runs.Start(who, "", new(Sites: ["a", "b", "c"], AtOnce: 1)); g.Runs.Start(who, "", new(Sites: ["d"], AtOnce: 1));
        Refused("Too many", () => g.Runs.Start(who, "", new()));
        Assert.Eventually(() => g.Count("get_room_health") == 2, "both going");
        Assert.True(g.Runs.Cancel(g.Person("Other"), r.Id, "Other", "") == null, "someone else can't cancel it");
        g.Runs.Cancel(who, r.Id, who.Name, "");
        v = g.End(who, r.Id);
        Assert.True(v.State == "cancelled" && v.Rows!.All(x => x is { Status: "unknown", Outcome: "cancelled" }) && v.Rows!.Count == 3 && v.Rows.Count(x => x.Reason.Contains("Nothing was sent")) == 2, "cancelled: " + JsonSerializer.Serialize(v));
        Assert.Equal(2, g.Count("get_room_health"), "sites whose turn hadn't come weren't called");

        // Access that is taken away counts at once, also in a run that is going.
        var gate = new TaskCompletionSource(); var second = g.Person("Second");
        g.Answer = async (_, _, _, _) => { await gate.Task; return HealthOf((1, "green")); };
        r = g.Runs.Start(second, "", new(Sites: ["a", "b"], AtOnce: 1));
        Assert.Eventually(() => g.Calls.Any(c => c.User == "Second"), "going"); g.Store.RemovePerson(second.Id); gate.SetResult();
        Assert.True(g.End(second, r.Id).Rows!.All(x => x is { Status: "unknown", Outcome: "refused" }), "nothing more for someone who was removed");
    }

    [Test]
    public static void Fleet_run_follows_a_long_check_stops_only_its_own_and_never_retries()
    {
        using var g = new Rig(); g.Site("A", "1", ("P", "a"), ("P", "a")); var who = g.Person();
        var asks = 0; var running = "x"; var lose = false;
        g.Answer = (_, tool, args, _) => Task.FromResult<object>(tool switch
        {
            "list_room_checks" => new { checks = new[] { new { id = "x", name = "Night", enabled = true, presses = false } } },
            "run_room_check" => lose ? new HubReply(null, "The connection was lost.") : new { running = true },
            "get_room_health" => new { slots = new[] { new { slot = 1, running = ++asks > 3 && running == "x" && !lose ? null : new { checkId = running, started = "t1" } } } },
            "get_health_run" => new { runs = new object[] { new { id = "s", trigger = "schedule", status = "red" }, new { id = "m", trigger = "mcp", status = "green", reason = "Passed." } } },
            _ => SlotOf("P")
        });
        Assert.True(g.Go(who, new("check", ["a:1"], "Night")).Rows!.Single() is { Status: "green", RunId: "m" }, "asked after until it was done");

        g.Runs.Poll = TimeSpan.FromMilliseconds(400); asks = -1000;
        Assert.Equal("a:1=unknown/timeout", string.Join(",", g.Go(who, new("check", ["a:1"], "Night", TimeoutSeconds: 1)).Rows!.Select(Line)), "time was up");
        Assert.Equal(1, g.Count("cancel_room_check"), "and the check was stopped");

        lose = true; g.Calls.Clear();
        var v = g.Go(who, new("check", ["a"], "Night"));
        Assert.True(v.Rows!.Count == 2 && v.Rows.All(r => r is { Status: "unknown", Outcome: "noAnswer" }) && g.Count("run_room_check") == 1, "a lost link isn't tried again, nor the site's other room: " + JsonSerializer.Serialize(v.Rows));
    }
}
