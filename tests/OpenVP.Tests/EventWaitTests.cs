using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Events;
using OpenVP.Server.Mcp;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Waiting for the first of several events (EventWaiter), wait_for_event over MCP, and the notifications for alerts and exceptions.</summary>
public static class EventWaitTests
{
    // Digital a -> b and serial s, nothing else: values are forced, as the debugger does.
    private const string Smw = "[\nObjTp=Hd\nPgmNm=Events\n]\n[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n[\nObjTp=Sg\nH=20\nNm=a\n]\n[\nObjTp=Sg\nH=21\nNm=b\n]\n";

    private sealed class Rig : IDisposable
    {
        private readonly string _dir = Paths.TempData();
        private readonly string _path;
        public readonly Processor P;
        public readonly SlotEventFeed Feed;
        public ProgramSlot Slot => P.Slot(1);
        public Rig(TimeSpan? idle = null)
        {
            P = new Processor(_dir, 2);
            P.AddLoader(new SimplLoader());
            _path = Path.Combine(_dir, "events.smw");
            File.WriteAllText(_path, Smw);
            P.LoadProgram(1, _path);
            Feed = new SlotEventFeed(Slot, new SignalJournal(Slot)) { IdleTimeout = idle ?? SignalJournal.IdleTimeout };
        }
        public void Reload() => P.LoadProgram(1, _path);
        // The force is posted to the slot's thread; come back when it is done.
        public void Set(string signal, bool v) { Assert.True(Slot.ForceSignal(signal, v), "forced " + signal); Slot.Dispatcher.Invoke(() => { }); }
        public Task<EventWaitResult> Start(string? since, int ms, params EventCondition[] c) => EventWaiter.WaitAsync(Feed, c, since, ms);
        public EventWaitResult Wait(string? since, int ms, params EventCondition[] c) => Start(since, ms, c).GetAwaiter().GetResult();
        public string Cursor() => Wait(null, 0).Cursor;
        public void Dispose() { Feed.Dispose(); P.Dispose(); try { Directory.Delete(_dir, true); } catch { } }
    }

    private static EventCondition Sig(string x, bool onlyNew = false) => new() { On = "signal", Match = x, OnlyNew = onlyNew };
    private static string Show(EventWaitResult r) => JsonSerializer.Serialize(r);

    [Test]
    public static void The_first_of_several_things_ends_the_wait()
    {
        using var rig = new Rig();
        var wait = rig.Start(null, 5000, Sig("a && b"), new() { On = "log", Match = "WARM", Level = "notice" }, new() { On = "exception" });
        rig.Slot.Log("Info", "warm but only info");
        rig.Set("a", true);
        rig.Slot.Log("Notice", "Projector warming up", fromProgram: true);
        rig.Set("b", true);
        var r = wait.GetAwaiter().GetResult();
        Assert.True(r.Happened && r.First!.Condition == 1 && r.First.On == "log" && r.First.Text == "Projector warming up" && r.First.Name == "program" && r.Gap == null, Show(r));
        Assert.True(r.Before.Any(e => e.Text == "warm but only info"), "with what came before: " + Show(r));

        var next = rig.Wait(r.Cursor, 0, Sig("a && b"), new() { On = "log" });
        Assert.True(next.First is { Condition: 0, Already: false, Name: "b" } && next.First.Values!.Count == 2, "it goes on right after that: " + Show(next));

        rig.Slot.ReportException("a timer", new InvalidOperationException("no reply"));
        var x = rig.Wait(next.Cursor, 0, new() { On = "log", Match = "Unhandled" }, new() { On = "exception", Match = "invalidoperation" });
        Assert.True(x.First is { Condition: 1, Text: "no reply", Source: "a timer" } && x.First.Detail!.Contains("InvalidOperationException"), "the exception comes before its log line: " + Show(x));
    }

    [Test]
    public static void Nothing_between_two_calls_is_missed()
    {
        using var rig = new Rig();
        var cursor = rig.Cursor();
        for (var i = 0; i < 20; i++) { rig.Set("a", true); rig.Set("a", false); }
        for (var i = 0; i < 20; i++)
        {
            var r = rig.Wait(cursor, 0, Sig("a", onlyNew: true));
            Assert.True(r.Happened && r.First is { Name: "a", Already: false }, $"pulse {i + 1}: {Show(r)}");
            cursor = r.Cursor;
        }
        Assert.True(!rig.Wait(cursor, 0, Sig("a", onlyNew: true)).Happened, "and no more than there were");

        // The same with somebody pulsing while the waits come and go.
        const int pulses = 300;
        cursor = rig.Cursor();
        var work = Task.Run(() => { for (var i = 0; i < pulses; i++) { rig.Set("a", true); rig.Slot.Log("Info", "n" + i); rig.Set("a", false); } });
        int ups = 0, lines = 0;
        while (ups + lines < 2 * pulses)
        {
            var r = rig.Wait(cursor, 3000, Sig("a", onlyNew: true), new() { On = "log", Match = "n" });
            Assert.True(r.Happened && r.Gap == null, $"after {ups} pulses and {lines} lines: {Show(r)}");
            if (r.First!.Condition == 0) { Assert.Equal(lines, ups, "a pulse comes before its line"); ups++; }
            else { Assert.Equal("n" + lines, r.First.Text, "the lines are in order"); lines++; }
            cursor = r.Cursor;
        }
        work.GetAwaiter().GetResult();
        Assert.True(ups == pulses && lines == pulses, $"{ups} pulses, {lines} lines");
    }

    [Test]
    public static void A_signal_that_is_already_so_counts_at_once_unless_only_new()
    {
        using var rig = new Rig();
        rig.Set("a", true);
        var now = rig.Wait(null, 0, Sig("a"));
        Assert.True(now.First is { Already: true }, Show(now));
        var wait = rig.Start(null, 5000, Sig("a", onlyNew: true));
        rig.Set("a", false); rig.Set("a", true);
        Assert.True(wait.GetAwaiter().GetResult().First is { Already: false }, "the next time");

        // At the cursor it was high; it is low now.
        var cursor = rig.Cursor();
        rig.Set("a", false);
        Assert.True(rig.Wait(cursor, 0, Sig("a")).First is { Already: true }, "what counts is the cursor, not now");
        Assert.True(rig.Wait(cursor, 0, Sig("!a")).First is { Already: false, Name: "a" }, "and what changed since");
    }

    [Test]
    public static void For_a_time_means_all_that_time_also_across_two_calls()
    {
        using var rig = new Rig();
        var cursor = rig.Cursor();
        rig.Set("a", true);
        Thread.Sleep(20);
        rig.Set("a", false);
        Assert.True(!rig.Wait(cursor, 250, Sig("a for 200ms")).Happened, "too short");
        rig.Set("a", true);
        var first = rig.Wait(rig.Cursor(), 60, Sig("a for 400ms"));
        Assert.True(!first.Happened, "not yet: " + Show(first));
        var second = rig.Wait(first.Cursor, 5000, Sig("a for 400ms"));
        Assert.True(second.Happened && !second.First!.Already && second.WaitedMs < 390, "the time before the second call counts: " + Show(second));
    }

    [Test]
    public static void Port_text_counts_in_pieces_and_across_the_cursor()
    {
        using var rig = new Rig();
        var com = rig.Slot.Io.Ports.Open("IP-ID-11/COM-01", "Projector", _ => { });
        EventCondition Rx(string t, bool regex = false) => new() { On = "rx", Match = t, Regex = regex, Target = "COM-01" };
        var cursor = rig.Cursor();
        com.FromProgram("PWR ON\r");
        com.ToProgramRx("PWR", TrafficOrigin.Device);
        var part = rig.Wait(cursor, 0, Rx(@"PWR=1\r"));
        Assert.True(!part.Happened, "only the start of it");
        com.ToProgramRx("=1\rOK\r", TrafficOrigin.Device);
        var whole = rig.Wait(part.Cursor, 0, Rx(@"PWR=1\r"), new() { On = "tx" });
        Assert.True(whole.First is { Condition: 0, Source: TrafficOrigin.Device, Text: "=1\rOK\r", Matched: "PWR=1\r" }, "a reply cut in two by the cursor: " + Show(whole));
        Assert.True(!rig.Wait(whole.Cursor, 0, Rx(@"PWR=1\r")).Happened, "the same reply counts once");
        var re = rig.Wait(cursor, 0, Rx(@"PWR=(\d)", regex: true), new() { On = "tx", Match = "PWR ON" });
        Assert.True(re.First is { Condition: 1, On: "tx" }, "what was sent came first: " + Show(re));

        var other = rig.Wait(cursor, 0, new EventCondition { On = "rx", Target = "COM-02" });
        Assert.True(!other.Happened && other.Notes.Single().Contains("COM-02"), "another port, and a hint: " + Show(other));
    }

    [Test]
    public static void Devices_going_on_and_offline()
    {
        using var rig = new Rig();
        var d = rig.Slot.RegisterDevice(3, "XPanel", "Lobby");
        EventCondition Dev(string? state, bool onlyNew = false) => new() { On = "device", Target = "03", State = state, OnlyNew = onlyNew };
        Assert.True(rig.Wait(null, 0, Dev("offline")).First is { Already: true }, "offline to begin with");
        var cursor = rig.Cursor();
        d.AttachConnection(); d.DetachConnection();
        Assert.True(rig.Wait(cursor, 0, Dev("online")).First is { Already: false, Name: "03", Text: "online" }, "a short visit");
        Assert.True(rig.Wait(cursor, 0, Dev("offline")).First is { Already: true }, "offline at the cursor");
        Assert.True(rig.Wait(cursor, 0, Dev("offline", onlyNew: true)).First is { Already: false, Text: "offline" }, "and again");
        Assert.True(!rig.Wait(cursor, 0, new EventCondition { On = "device", Target = "04" }).Happened, "another panel");
    }

    [Test]
    public static void Loading_the_program_again_starts_its_signals_over()
    {
        using var rig = new Rig();
        rig.Set("a", true);
        var cursor = rig.Cursor();
        rig.Reload();
        Assert.True(rig.Wait(cursor, 0, Sig("a && b")).Happened == false, "nothing of that");
        rig.Set("b", true);
        Assert.True(!rig.Wait(cursor, 0, Sig("a && b")).Happened, "a's old value doesn't count for the new program");
        rig.Set("a", true);
        Assert.True(rig.Wait(cursor, 0, Sig("a && b")).First is { Name: "a", Already: false }, "until it is set again");
    }

    [Test]
    public static void It_stops_listening_when_idle_and_says_there_is_a_gap()
    {
        using var rig = new Rig(TimeSpan.FromMilliseconds(50));
        Assert.True(!rig.Feed.Recording, "off costs nothing");
        var cursor = rig.Cursor();
        Assert.True(rig.Feed.Recording, "on once asked");
        Thread.Sleep(80);
        rig.Slot.Log("Info", "nobody asks");
        Assert.True(!rig.Feed.Recording, "off again");
        var r = rig.Wait(cursor, 0, new EventCondition { On = "log" });
        Assert.True(!r.Happened && r.Gap!.Contains("wasn't recording"), Show(r));
    }

    [Test]
    public static void Each_kind_has_its_own_room_and_a_loss_is_said()
    {
        using var rig = new Rig();
        var cursor = rig.Cursor();
        rig.Slot.ReportException("a timer", new InvalidOperationException("early"));
        for (var i = 0; i < SlotEventFeed.MaxPerKind + 10; i++) rig.Slot.Log("Info", "line " + i);
        Assert.True(rig.Wait(cursor, 0, new EventCondition { On = "exception" }) is { Happened: true, Gap: null }, "the log didn't push it out");
        Assert.True(rig.Wait(cursor, 0, new EventCondition { On = "log" }) is { Happened: true, Gap: not null }, "but it lost its own oldest lines");
    }

    [Test]
    public static void Bad_questions_are_refused_and_waits_are_bounded()
    {
        using var rig = new Rig();
        void Refused(string part, string? since, params EventCondition[] c)
        {
            var e = Assert.Throws<ArgumentException>(() => rig.Wait(since, 0, c));
            Assert.True(e.Message.Contains(part, StringComparison.OrdinalIgnoreCase), $"{part}: {e.Message}");
        }
        Refused("on must be", null, new EventCondition { On = "smoke" });
        Refused("no signal called A", null, Sig("A"));
        Refused("empty", null, Sig(""));
        Refused("Condition 2", null, Sig("a"), new() { On = "rx", Match = "(", Regex = true });
        Refused("switched off", null, new EventCondition { On = "alert" });
        Refused("state must be", null, new EventCondition { On = "device", Target = "03", State = "asleep" });
        Refused("level must be", null, new EventCondition { On = "log", Level = "loud" });
        Refused("At most", null, Enumerable.Repeat(Sig("a"), 11).ToArray());
        foreach (var bad in new[] { "x", "a-b-c-d", "abc-1-1-99999999999999999", "--1-1" }) Refused("cursor", bad, Sig("a"));
        var parts = rig.Cursor().Split('-');
        Refused("cursor", $"{parts[0]}-{long.Parse(parts[1]) + 5}-{parts[2]}-{parts[3]}", Sig("a"));
        var slow = rig.Cursor();
        rig.Slot.Log("Info", new string('a', 4000) + "!");
        Refused("too long", slow, new EventCondition { On = "log", Match = "(a+)+$", Regex = true });

        using var stop = new CancellationTokenSource();
        var many = Enumerable.Range(0, EventWaiter.MaxWaitsPerSlot).Select(_ => EventWaiter.WaitAsync(rig.Feed, [Sig("a")], null, 60_000, stop.Token)).ToList();
        Assert.Throws<InvalidOperationException>(() => rig.Wait(null, 0));
        stop.Cancel();
        foreach (var t in many) Assert.Throws<OperationCanceledException>(() => t.GetAwaiter().GetResult());
        rig.Wait(null, 0);
    }

    // ------------------------------------------------------------------ over MCP

    private sealed class Conn(McpClient client) : IDisposable
    {
        public McpClient Client { get; } = client;
        public void Dispose() { try { Client.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } }
    }

    private static Conn Connect(OpsTestServer s, string bearer) => new(McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + bearer }
    })).GetAwaiter().GetResult());

    private static (bool IsError, string Text, JsonElement Json) Call(Conn c, string tool, Dictionary<string, object?> args)
    {
        var r = c.Client.CallToolAsync(tool, args).GetAwaiter().GetResult();
        var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text));
        JsonElement j = default; try { j = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { }
        return (r.IsError == true, text, j);
    }

    private static string Token(OpsTestServer s, params int[] slots) =>
        s.Post("/api/tokens", new { name = "t" + string.Join("", slots), scope = "read-only", slots }).Json.GetProperty("token").GetString()!;

    private static AlertEngine Alerts(OpsTestServer s) => s.App.Services.GetRequiredService<McpBridge>().Alerts!.Engine;

    [Test]
    public static void Mcp_waits_for_a_press_an_alert_and_a_page()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1);
        const string panel = """{"openvpSmartGraphics":1,"name":"Room","pages":[{"name":"Home","kind":"page","objects":[]},{"name":"Sources","kind":"subpage","join":77,"objects":[]}]}""";
        new SmartGraphicsStore(s.P.DataDirectory).Install(1, 0x03, new MemoryStream(Encoding.UTF8.GetBytes(panel)), "Room.openvp-sg.json");
        using var c = Connect(s, Token(s, 1));
        using var admin = Connect(s, s.Key);
        var cursor = Call(c, "wait_for_event", new() { ["slot"] = 1 });
        Assert.True(!cursor.IsError && !cursor.Json.GetProperty("happened").GetBoolean(), "a cursor at once: " + cursor.Text);
        Call(admin, "press_button", new() { ["slot"] = 1, ["control"] = "toggle_press" });
        var on = Call(c, "wait_for_event", new() { ["slot"] = 1, ["since"] = cursor.Json.GetProperty("cursor").GetString(), ["timeoutMs"] = 2000,
            ["conditions"] = new object[] { new { on = "exception" }, new { on = "signal", match = "toggle_fb=1" } } });
        Assert.True(!on.IsError && on.Json.GetProperty("first").GetProperty("condition").GetInt32() == 1 && !on.Json.GetProperty("first").GetProperty("already").GetBoolean(), "the press that came before the call: " + on.Text);

        var since = on.Json.GetProperty("cursor").GetString();
        s.P.Slot(1).FindDevice(3)!.SetFeedback(new JoinKey(SigKind.Digital, 77), true);
        var page = Call(c, "wait_for_event", new() { ["slot"] = 1, ["since"] = since, ["timeoutMs"] = 0, ["conditions"] = new object[] { new { on = "page", match = "sources" } } });
        Assert.True(!page.IsError && page.Json.GetProperty("first").GetProperty("name").GetString() == "Sources" && !page.Json.GetProperty("first").GetProperty("already").GetBoolean(), "the page: " + page.Text);
        Assert.True(Call(c, "wait_for_event", new() { ["slot"] = 1, ["conditions"] = new object[] { new { on = "page", match = "Home" } } }).Text.Contains("no join"), "a page nobody can tell about");

        Alerts(s).Raise(new AlertCandidate(AlertKinds.Watch, "watch:2:x", AlertSeverity.Critical, "Slot 2 secret", "not for slot 1", 2));
        Alerts(s).Raise(new AlertCandidate(AlertKinds.DiskLow, "disk", AlertSeverity.Info, "Disk is filling", "10% left"));
        Alerts(s).Raise(new AlertCandidate(AlertKinds.DeviceSilent, "silent:1:x", AlertSeverity.Warning, "Projector isn't answering", "3 in a row", 1));
        var alert = Call(c, "wait_for_event", new() { ["slot"] = 1, ["since"] = since, ["timeoutMs"] = 0, ["conditions"] = new object[] { new { on = "alert", level = "warning" } } });
        Assert.True(!alert.IsError && alert.Json.GetProperty("first").GetProperty("text").GetString() == "Projector isn't answering" && !alert.Text.Contains("secret"), "its own slot's alerts only: " + alert.Text);
    }

    [Test]
    public static void Mcp_refuses_other_slots_and_stops_when_the_caller_goes()
    {
        using var s = new OpsTestServer(more: "--OpenVP:McpRequireTestSlot=true");
        s.LoadSample(1);
        using var other = Connect(s, Token(s, 2));
        var no = Call(other, "wait_for_event", new() { ["slot"] = 1, ["timeoutMs"] = 0 });
        Assert.True(no.IsError && no.Text.Contains("isn't allowed to use slot 1"), no.Text);
        using var c = Connect(s, Token(s, 1));
        Assert.True(!Call(c, "wait_for_event", new() { ["slot"] = 1 }).IsError, "reading needs no test slot");
        Assert.True(Call(c, "wait_for_event", new() { ["slot"] = 1, ["conditions"] = new object[] { new { on = "signal", match = "nope" } } }).Text.Contains("no signal called nope"), "a reason to act on");

        // As many waits as a slot takes, all given up: then there is room again.
        using var stop = new CancellationTokenSource();
        var args = new Dictionary<string, object?> { ["slot"] = 1, ["timeoutMs"] = 60_000, ["conditions"] = new object[] { new { on = "exception" } } };
        var waits = Enumerable.Range(0, EventWaiter.MaxWaitsPerSlot).Select(_ => c.Client.CallToolAsync("wait_for_event", args, cancellationToken: stop.Token).AsTask()).ToList();
        // The question below takes a place itself for a moment, so one of the waits may have been refused: start that one again.
        Assert.Eventually(() =>
        {
            for (var i = 0; i < waits.Count; i++) if (waits[i].IsCompleted) waits[i] = c.Client.CallToolAsync("wait_for_event", args, cancellationToken: stop.Token).AsTask();
            return Call(c, "wait_for_event", new() { ["slot"] = 1 }).Text.Contains("waiting on slot 1 already");
        }, "full", 15_000);
        stop.Cancel();
        foreach (var w in waits) try { w.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        Assert.Eventually(() => !Call(c, "wait_for_event", new() { ["slot"] = 1 }).IsError, "free again", 5000);
    }

    // ------------------------------------------------------------------ notifications

    /// <summary>A subscriptions/listen request as a 2026-07-28 client sends it, and the messages that come back on it.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly HttpResponseMessage _r;
        private readonly StreamReader _in;
        public int Status => (int)_r.StatusCode;
        public Listener(OpsTestServer s, string bearer, params string[] uris) : this("subscriptions/listen", s, bearer, uris) { }
        public Listener(string method, OpsTestServer s, string bearer, string[] uris)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = "sub-1", ["method"] = method,
                ["params"] = new Dictionary<string, object>
                {
                    ["_meta"] = new Dictionary<string, object>
                    {
                        [MetaKeys.ProtocolVersion] = "2026-07-28", [MetaKeys.ClientInfo] = new { name = "test", version = "1" }, [MetaKeys.ClientCapabilities] = new { }
                    },
                    ["notifications"] = new { resourceSubscriptions = uris }
                }
            });
            var req = new HttpRequestMessage(HttpMethod.Post, s.Url + "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            req.Headers.Accept.ParseAdd("application/json, text/event-stream");
            req.Headers.Add("MCP-Protocol-Version", "2026-07-28");
            req.Headers.Add("Mcp-Method", method);
            _r = s.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            _in = new StreamReader(_r.Content.ReadAsStream());
        }
        public JsonElement Next(int timeoutMs = 5000)
        {
            using var stop = new CancellationTokenSource(timeoutMs);
            while (true)
            {
                var line = _in.ReadLineAsync(stop.Token).AsTask().GetAwaiter().GetResult() ?? throw new AssertException("the stream ended");
                if (line.StartsWith("data:", StringComparison.Ordinal) && line.Length > 6) return JsonDocument.Parse(line[5..]).RootElement.Clone();
                if (line.StartsWith('{')) return JsonDocument.Parse(line).RootElement.Clone();
            }
        }
        public void Dispose() { _in.Dispose(); _r.Dispose(); }
    }

    [Test]
    public static void A_client_that_listens_is_told_of_new_alerts_and_exceptions()
    {
        using var s = new OpsTestServer();
        using var l = new Listener(s, Token(s, 1), "openvp://alerts", "openvp://slot/1/exceptions", "openvp://slot/2/exceptions", "openvp://slots");
        var ack = l.Next();
        Assert.True(ack.GetProperty("method").GetString() == NotificationMethods.SubscriptionsAcknowledgedNotification, $"{l.Status} {ack}");
        var granted = ack.GetProperty("params").GetProperty("notifications").GetProperty("resourceSubscriptions").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.True(granted.SequenceEqual(["openvp://alerts", "openvp://slot/1/exceptions"]), "only what it may see and what there is: " + ack);

        s.P.Slot(2).ReportException("x", new InvalidOperationException("slot 2"));
        Alerts(s).Raise(new AlertCandidate(AlertKinds.Watch, "watch:2:x", AlertSeverity.Critical, "Slot 2", "", 2));
        s.P.Slot(1).ReportException("x", new InvalidOperationException("slot 1"));
        var first = l.Next();
        Assert.True(first.GetProperty("method").GetString() == NotificationMethods.ResourceUpdatedNotification && first.GetProperty("params").GetProperty("uri").GetString() == "openvp://slot/1/exceptions"
            && first.GetProperty("params").GetProperty("_meta").GetProperty(MetaKeys.SubscriptionId).GetString() == "sub-1", "slot 1's exception, nothing of slot 2: " + first);
        Alerts(s).Raise(new AlertCandidate(AlertKinds.DiskLow, "disk", AlertSeverity.Info, "Disk is filling", "10% left"));
        var second = l.Next();
        Assert.Equal("openvp://alerts", second.GetProperty("params").GetProperty("uri").GetString(), "then the alert: " + second);

        using (var ask = new Listener("server/discover", s, s.Key, []))
            Assert.True(ask.Next().GetProperty("result").GetProperty("capabilities").GetProperty("resources").GetProperty("subscribe").GetBoolean(), "a client that can listen is told it may");
        var hello = new HttpRequestMessage(HttpMethod.Post, s.Url + "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"old","version":"1"}}}""", Encoding.UTF8, "application/json")
        };
        hello.Headers.Accept.ParseAdd("application/json, text/event-stream");
        using (var old = s.Http.Send(hello))
        {
            var said = old.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            Assert.True(said.Contains("\"resources\"") && !said.Contains("\"subscribe\":true"), "an older one isn't promised it: " + said[..Math.Min(400, said.Length)]);
        }

        using var c = Connect(s, Token(s, 1, 3));
        var text = string.Concat(c.Client.ReadResourceAsync("openvp://alerts").GetAwaiter().GetResult().Contents.OfType<TextResourceContents>().Select(x => x.Text));
        Assert.True(text.Contains("Disk is filling") && !text.Contains("Slot 2"), "and the resource has it: " + text);
    }
}
