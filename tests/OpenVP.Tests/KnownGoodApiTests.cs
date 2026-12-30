using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>Last known good on a real server: a program that keeps crashing goes back by itself, and the REST and MCP sides of it.</summary>
public static class KnownGoodApiTests
{
    /// <summary>Programs that are text files. One that says "crashes" throws on the slot's own thread soon after every start.</summary>
    private sealed class Loader : IProgramLoader
    {
        public int Crashes;
        public bool CanLoad(string path) => path.EndsWith(".fake", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => new Runtime(this, File.ReadAllText(path), slot);
    }

    private sealed class Runtime(Loader loader, string text, ProgramSlot slot) : IProgramRuntime
    {
        private Timer? _timer;
        public string Kind => "fake";
        public string ProgramName => text;
        public void Start()
        {
            if (text.Contains("crashes")) _timer = new Timer(_ => slot.Dispatcher.Post(() => { Interlocked.Increment(ref loader.Crashes); throw new InvalidOperationException("lost the <b>projector</b>"); }), null, 150, Timeout.Infinite);
        }
        public void Stop() => _timer?.Dispose();
        public void Dispose() => _timer?.Dispose();
        public IReadOnlyList<SignalInfo> GetSignals() => [];
        public bool TrySetSignal(string name, object value) => false;
    }

    private static Loader AddLoader(OpsTestServer s) { var l = new Loader(); s.P.AddLoader(l); return l; }

    private static (int Status, string Text) Upload(OpsTestServer s, int slot, string text)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", "Room.fake" } };
        using var r = s.Http.PostAsync($"{s.Url}/api/slots/{slot}/program", form).GetAwaiter().GetResult();
        return ((int)r.StatusCode, r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    private static string KG(int slot) => $"/api/slots/{slot}/known-good";
    private static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string Loaded(OpsTestServer s, int slot = 1) => Str(s.Get(KG(slot)).Json, "loadedVersion") ?? "";
    private static List<JsonElement> Activity(OpsTestServer s, string action) => s.Get("/api/activity").Json.EnumerateArray().Where(e => Str(e, "action") == action).ToList();
    private static List<JsonElement> FallbackAlerts(OpsTestServer s) => s.Get("/api/alerts").Json.GetProperty("active").EnumerateArray().Where(a => Str(a, "kind") == "crash.fallback").ToList();

    /// <summary>Good is loaded and marked, the switch is on, then a crashing one is loaded.</summary>
    private static (string Good, string Bad) Prepare(OpsTestServer s)
    {
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { crash = new { mode = "limited", maxRestarts = 1, windowMinutes = 10, faultOnUnhandled = true, fallBackToKnownGood = true } }).Status, "settings");
        Assert.Equal(200, Upload(s, 1, "good").Status, "good loads");
        var good = Loaded(s);
        Assert.Equal(200, s.Post(KG(1), new { note = "works" }).Status, "marked");
        var up = Upload(s, 1, "crashes");
        Assert.Equal(200, up.Status, "the crashing one loads: " + up.Text);
        return (good, Loaded(s));
    }

    private static JsonElement WaitForFallback(OpsTestServer s)
    {
        JsonElement st = default;
        Assert.Eventually(() => (st = s.Get(KG(1)).Json).TryGetProperty("fallback", out var f) && f.ValueKind == JsonValueKind.Object && Str(f, "result") == "done", "the slot goes back", 20000);
        return st;
    }

    [Test]
    public static void A_program_that_keeps_crashing_goes_back_once_and_says_so_until_acknowledged()
    {
        using var s = new OpsTestServer();
        var l = AddLoader(s);
        var (good, bad) = Prepare(s);
        Assert.True(good != bad && good.Length == 12 && bad.Length == 12, "two versions");
        var f = WaitForFallback(s).GetProperty("fallback");

        Assert.Equal(2, l.Crashes, "crashed, restarted, crashed again");
        Assert.True(s.P.Slot(1).State == SlotState.Running && s.P.Slot(1).Runtime!.ProgramName == "good" && Loaded(s) == good, "the known-good version runs");
        Assert.True(Str(f, "fromVersion") == bad && Str(f, "toVersion") == good && f.GetProperty("crashes").GetInt32() == 2, "what happened: " + f);
        var slot = s.Get("/api/slots/1").Json.GetProperty("crash");
        Assert.True(Str(slot, "wentBack") == Str(f, "id") && slot.GetProperty("fallBackToKnownGood").GetBoolean(), "the console is told: " + slot);
        Assert.Eventually(() => Str(s.Get("/api/slots/1").Json.GetProperty("crash").GetProperty("last"), "action") == "went back", "last action", 5000);

        // One snapshot for the fall back, of what was crashing.
        var snaps = s.Get("/api/slots/1/snapshots").Json.EnumerateArray().ToList();
        Assert.True(snaps.Count(x => Str(x, "reason") == "before going back") == 1 && Str(snaps[0], "id") == Str(f, "snapshot"), "one snapshot, the newest, named in the record");
        var v = s.Get("/api/slots/1/versions").Json.GetProperty("versions").EnumerateArray().First(x => Str(x, "id") == good);
        Assert.True(v.GetProperty("knownGood").GetBoolean() && v.GetProperty("current").GetBoolean() && Str(v, "lastHow") == "known-good" && Str(v, "lastWho") == Actors.Auto, "the versions list: " + v);

        Assert.Eventually(() => Activity(s, "knowngood.fallback").Count == 1, "in the activity feed", 5000);
        var entry = Activity(s, "knowngood.fallback")[0];
        Assert.True(Str(entry, "who") == Actors.Auto && Str(entry, "user") == null, "done by OpenVP, not by whoever loaded the program: " + entry);
        Assert.Equal(1, FallbackAlerts(s).Count, "one alert");
        Assert.True(Str(FallbackAlerts(s)[0], "title")!.Contains("went back"), "that says so");

        // Acknowledging it in the alert list closes it.
        Assert.Equal(200, s.Post($"/api/alerts/{Str(FallbackAlerts(s)[0], "id")}/ack").Status, "acknowledged");
        Assert.Eventually(() => s.Get(KG(1)).Json.GetProperty("fallback").TryGetProperty("ackTime", out var t) && t.ValueKind == JsonValueKind.String, "closed", 5000);
        Assert.True(Str(s.Get("/api/slots/1").Json.GetProperty("crash"), "wentBack") == null && FallbackAlerts(s).Count == 0, "no banner and no alert left");
        Assert.Equal(404, s.Post(KG(1) + "/acknowledge").Status, "nothing left to acknowledge");
    }

    [Test]
    public static void Undo_loads_the_crashed_version_again_and_closes_the_alert()
    {
        using var s = new OpsTestServer();
        AddLoader(s);
        var (_, bad) = Prepare(s);
        var st = WaitForFallback(s);
        Assert.Equal(200, s.Put("/api/slots/1/settings", new { crash = new { mode = "stop" } }).Status, "so it stays put after the undo");
        Assert.Equal(200, s.Post($"/api/slots/1/versions/{Str(st.GetProperty("fallback"), "fromVersion")}/load", new { start = false }).Status, "undone");
        Assert.Equal(bad, Loaded(s), "the crashed version is back");
        Assert.True(Str(s.Get(KG(1)).Json.GetProperty("fallback"), "replaced") != null && Str(s.Get("/api/slots/1").Json.GetProperty("crash"), "wentBack") == null, "closed");
        Assert.Eventually(() => FallbackAlerts(s).Count == 0, "the alert is gone", 5000);
    }

    [Test]
    public static void A_locked_slot_or_a_switched_off_option_stays_stopped()
    {
        using var s = new OpsTestServer();
        var l = AddLoader(s);
        Prepare(s);
        Assert.Equal(200, s.Post("/api/slots/1/lock", new { reason = "live event" }).Status, "locked");
        Assert.Eventually(() => l.Crashes == 2 && s.P.Slot(1).State == SlotState.Error && s.P.Slot(1).Runtime?.ProgramName == "crashes", "restarts used up", 20000);
        Thread.Sleep(500);
        Assert.True(s.P.Slot(1).State == SlotState.Error && s.P.Slot(1).Runtime!.ProgramName == "crashes", "a locked slot is left alone");
        Assert.True(Str(s.Get(KG(1)).Json, "text")!.Contains("locked"), "and it says why");
        Assert.Equal(200, s.Delete("/api/slots/1/lock").Status, "unlocked");

        Assert.Equal(200, s.Put("/api/slots/1/settings", new { crash = new { fallBackToKnownGood = false } }).Status, "off");
        l.Crashes = 0;
        Assert.Equal(200, Upload(s, 1, "crashes").Status, "again");
        Assert.Eventually(() => l.Crashes == 2 && s.P.Slot(1).State == SlotState.Error, "restarts used up", 20000);
        Thread.Sleep(500);
        Assert.True(s.P.Slot(1).State == SlotState.Error && !s.Get(KG(1)).Json.GetProperty("enabled").GetBoolean(), "off: it stays stopped");
        Assert.Equal(0, Activity(s, "knowngood.fallback").Count, "never went back");
    }

    [Test]
    public static void An_open_fall_back_survives_a_restart_of_OpenVP()
    {
        var dir = Paths.TempData();
        string? id;
        var s = new OpsTestServer(existingData: dir);
        try
        {
            AddLoader(s);
            Prepare(s);
            id = Str(WaitForFallback(s).GetProperty("fallback"), "id");
            Assert.Equal(200, s.Post("/api/slots/1/unload").Status, "nothing to restore: the test's loader isn't there at start-up");
            s.App.StopAsync().GetAwaiter().GetResult();
            s.App.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally { s.Http.Dispose(); }
        using var again = new OpsTestServer(existingData: dir);
        Assert.Equal(id, Str(again.Get("/api/slots/1").Json.GetProperty("crash"), "wentBack"), "still open");
        Assert.Equal(1, FallbackAlerts(again).Count, "and the alert is raised again");
        Assert.Equal(200, again.Post(KG(1) + "/acknowledge").Status, "acknowledged without the alert list");
        Assert.Eventually(() => FallbackAlerts(again).Count == 0, "gone", 5000);
        Assert.Equal(1, Activity(again, "knowngood.ack").Count, "in the feed once");
    }

    [Test]
    public static void Marking_checks_its_input_and_the_mark_goes_with_the_version()
    {
        using var s = new OpsTestServer();
        AddLoader(s);
        Assert.Equal(409, s.Post(KG(1)).Status, "nothing is loaded");
        Assert.Equal(404, s.Delete(KG(1)).Status, "no mark to remove");
        Upload(s, 1, "one"); var one = Loaded(s);
        Upload(s, 1, "two");
        Assert.Equal(404, s.Post(KG(1), new { versionId = "000000000000" }).Status, "no such version");
        Assert.Equal(404, s.Post(KG(1), new { versionId = "../../slot02/x" }).Status, "an id is never a path");
        Assert.Equal(400, s.Post(KG(1), new { versionId = 5 }).Status, "an id that isn't text doesn't mark the loaded one");
        Assert.Equal(400, s.Post(KG(1), new[] { 1 }).Status, "not an object");
        Assert.Equal(400, s.Post(KG(1), new { note = new string('x', 501) }).Status, "a long note");
        Assert.True(!s.Get(KG(1)).Json.TryGetProperty("mark", out var none) || none.ValueKind == JsonValueKind.Null, "none of those marked anything");

        var m = s.Post(KG(1), new { versionId = one, note = "ran for a month" });
        Assert.True(m.Status == 200 && Str(m.Json.GetProperty("mark"), "versionId") == one && Str(m.Json.GetProperty("mark"), "why") == "ran for a month", "marked: " + m.Text);
        Assert.Equal(1, Activity(s, "knowngood.mark").Count, "in the feed");
        Assert.Equal(200, s.Delete($"/api/slots/1/versions/{one}").Status, "deleted by hand");
        Assert.True(!s.Get(KG(1)).Json.TryGetProperty("mark", out var gone) || gone.ValueKind == JsonValueKind.Null, "and the mark with it");
        s.Post(KG(1));
        Assert.Equal(200, s.Delete(KG(1)).Status, "removed");
        Assert.Equal(1, Activity(s, "knowngood.clear").Count, "in the feed");
    }

    [Test]
    public static void Permissions_and_slot_limits_hold()
    {
        using var s = new OpsTestServer();
        AddLoader(s);
        Upload(s, 1, "one"); Upload(s, 2, "two");
        SecClient Token(string scope, int[]? slots = null) => new(s, s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json.GetProperty("token").GetString());
        using var viewer = Token("read-only"); using var op = Token("operator"); using var limited = Token("programmer", [2]); using var nobody = new SecClient(s);
        Assert.Equal(401, nobody.Get(KG(1)).Status, "signed out");
        Assert.Equal(200, viewer.Get(KG(1)).Status, "a viewer may look");
        foreach (var c in new[] { viewer, op })
        {
            Assert.Equal(403, c.Post(KG(1)).Status, "but not mark");
            Assert.Equal(403, c.Delete(KG(1)).Status, "or unmark");
        }
        foreach (var c in new[] { viewer, op, limited }) Assert.Equal(403, c.Post(KG(1) + "/acknowledge").Status, "or acknowledge");
        Assert.Equal(404, limited.Post(KG(2) + "/acknowledge").Status, "someone who may, but there is nothing to acknowledge");
        Assert.Equal(403, limited.Get(KG(1)).Status, "another slot can't be seen");
        Assert.Equal(403, limited.Post(KG(1)).Status, "or marked");
        Assert.Equal(200, limited.Post(KG(2)).Status, "its own can");
    }

    [Test]
    public static void The_mcp_tools_read_and_mark_and_keep_to_test_slots()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        AddLoader(s);
        Upload(s, 1, "one"); Upload(s, 2, "two");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        var client = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.Key }
        })).GetAwaiter().GetResult();
        try
        {
            (bool Error, string Text) Call(string tool, Dictionary<string, object?> args)
            {
                var r = client.CallToolAsync(tool, args).GetAwaiter().GetResult();
                return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text)));
            }
            var marked = Call("mark_known_good", new() { ["slot"] = 1, ["note"] = "tested" });
            Assert.True(!marked.Error && marked.Text.Contains(Loaded(s)), "marked the loaded version: " + marked.Text);
            Assert.Equal(Loaded(s), Str(s.Get(KG(1)).Json.GetProperty("mark"), "versionId"), "as REST sees it");
            Assert.True(!Call("get_known_good", new() { ["slot"] = 2 }).Error, "any slot can be read");
            var refused = Call("mark_known_good", new() { ["slot"] = 2 });
            Assert.True(refused.Error && refused.Text.Contains("AI testing"), "a slot that isn't for testing: " + refused.Text);
            var bad = Call("mark_known_good", new() { ["slot"] = 1, ["versionId"] = "nope" });
            Assert.True(bad.Error && bad.Text.Contains("no such version"), "a clear error: " + bad.Text);
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
