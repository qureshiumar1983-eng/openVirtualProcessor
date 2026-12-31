using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Lpz;

namespace OpenVP.Tests;

/// <summary>Decoder tables for device error replies: cutting replies, matching, the store, the slot's settings, the live engine and its alerts.</summary>
public static class ErrorCodeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    private static ErrorTable Table(params ErrorRule[] rules) => new() { Id = "acme", Name = "Test table", Terminators = ["\\r"], Rules = rules, ClearedBy = [new ErrorReply { Match = "ERR 00" }] };
    private static ErrorRule Filter => new() { Code = "ERR 04", Match = "ERR 04", Title = "Filter clogged", Action = "Clean the filter", Audience = FaultAudience.User };
    private static ErrorRule Channel => new()
    {
        Code = "CH {1}", Match = @"^CH(\d+) FAIL$", Regex = true, Title = "Channel {1} failed", Action = "Check channel {1}.", Severity = AlertSeverity.Critical,
        ClearedBy = [new ErrorReply { Match = @"^CH(\d+) OK$", Regex = true }]
    };

    private static List<string> Cut(ErrorLines l, params string[] pieces) { var r = new List<string>(); foreach (var p in pieces) l.Feed(p, r); return r; }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = T0;
        public readonly Processor P;
        public readonly ErrorTableStore Tables;
        public readonly AlertEngine Alerts;
        public readonly DeviceFaultEngine E;
        public Rig()
        {
            P = new Processor(Dir, 2);
            Tables = new ErrorTableStore(Dir);
            Alerts = new AlertEngine(() => AlertEngineTests.Config(), new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            E = new DeviceFaultEngine(P, Tables, Alerts, () => Now);
        }
        public SlotIo Io => P.Slot(1).Io;
        public PortChannel Port(string key = "Slot-01/COM-01") => Io.Ports.Open(key, key, _ => { });
        public ErrorTableLink Link(string target, string table = "acme", string kind = "com") => Io.ErrorTables.Add(new ErrorTableLink { Name = "Projector", Kind = kind, Target = target, TableId = table });
        public void Done() => Assert.True(E.Flush(TimeSpan.FromSeconds(5)), "decoded in time");
        public IReadOnlyList<DeviceFault> Active(ErrorTableLink l) => E.Find(1, l.Id)!.Active;
        public string Codes(ErrorTableLink l) => string.Join(",", Active(l).Select(f => f.Code).Order());
        public void Dispose() { E.Dispose(); Alerts.Dispose(); P.Slot(1).Dispose(); P.Slot(2).Dispose(); }
    }

    // ------------------------------------------------------------------ cutting

    [Test]
    public static void Replies_are_cut_whatever_the_pieces()
    {
        Assert.Equal("ERR 04|OK|ERR 05", string.Join("|", Cut(new ErrorLines(["\\r"]), "ER", "R 0", "4\rOK\rERR", " 05", "\r")), "split and joined");
        Assert.Equal("a|b\rc|d", string.Join("|", Cut(new ErrorLines(["\\r\\n"]), "a\r", "\nb\rc\r\n", "d", "\r", "\n")), "a terminator that is split");
        Assert.Equal("a|b", string.Join("|", Cut(new ErrorLines(["\\x03", ">"]), "a\x03" + "b>")), "any of several terminators");
        Assert.Equal("a|b", string.Join("|", Cut(new ErrorLines(["\\r", "\\n"]), "a\r", "\n\r\nb\n")), "blank replies don't count");
        Assert.Equal("ERR|04", string.Join("|", Cut(new ErrorLines([]), "ERR", "04")), "no terminator: each piece is a reply");
    }

    [Test]
    public static void A_reply_without_an_end_stays_bounded_and_the_next_one_is_read()
    {
        var l = new ErrorLines(["\\r\\n"]);
        var got = new List<string>();
        for (var i = 0; i < 50; i++) { l.Feed(new string('x', 1000), got); Assert.True(l.Waiting <= ErrorLines.MaxLine, "bounded"); }
        l.Feed(new string('y', 100_000) + "\r", got);
        l.Feed("\nERR 04\r\n", got);
        Assert.Equal("ERR 04", string.Join("|", got), "reads on after the terminator");
        Assert.Equal(1L, l.TooLong, "counted once");
        l.Feed("ERR", got); l.Gap(); l.Feed(" 05\r\nERR 06\r\n", got);
        Assert.Equal("ERR 04|ERR 06", string.Join("|", got), "after a gap the rest of a reply is skipped");
    }

    // ------------------------------------------------------------------ tables

    [Test]
    public static void Trying_text_decodes_it_and_follows_what_clears()
    {
        var r = ErrorDecoder.Try(Table(Filter, Channel), "err 04\\rERR 04\\rERR 04\\rCH2 FAIL\nCH3 FAIL\\rCH2 OK\\rhello\\rCH9");
        Assert.Equal(8, r.Replies.Count, "eight replies");
        Assert.Equal(0, r.Replies[0].Faults.Count, "case matters unless the rule says not");
        Assert.Equal("Filter clogged. Clean the filter.", r.Replies[1].Faults.Single().Summary, "in plain words");
        Assert.Equal(2L, r.Replies[2].Faults.Single().Count, "a repeat is counted");
        Assert.Equal("Channel 2 failed", r.Replies[3].Faults.Single().Title, "what was caught is filled in");
        Assert.Equal("CH 2", r.Replies[5].Cleared.Single(), "only the channel that is OK again");
        Assert.Equal("CH 3,ERR 04", string.Join(",", r.Active.Select(f => f.Code).Order()), "still active");
        Assert.True(r.Unended, "the last reply has no end");
        var clear = ErrorDecoder.Try(Table(Filter, Channel), "ERR 04\rCH1 FAIL\rERR 00\r");
        Assert.True(clear.Replies[2].AllClear && clear.Active.Count == 0 && !clear.Unended, "the all-clear clears everything");
        Assert.Throws<ArgumentException>(() => ErrorDecoder.Try(Table(Filter with { Title = "" }), "x"));
    }

    [Test]
    public static void A_fallback_rule_only_fits_what_nothing_else_does()
    {
        var any = new ErrorRule { Code = "ERR {1}", Match = @"^ERR (\d+)$", Regex = true, Fallback = true, Title = "Error {1}", Action = "Look it up in the manual." };
        var r = ErrorDecoder.Try(Table(any, Filter), "ERR 04\\rERR 77\\rERR 00\\r");
        Assert.Equal("Filter clogged", r.Replies[0].Faults.Single().Title, "the exact rule wins, wherever it stands");
        Assert.Equal("Error 77", r.Replies[1].Faults.Single().Title, "anything else");
        Assert.Equal(0, r.Replies[2].Faults.Count, "the all-clear is never a fault");
    }

    [Test]
    public static void A_reply_nothing_clears_is_a_one_off()
    {
        var t = Table(Filter) with { ClearedBy = [] };
        var r = ErrorDecoder.Try(t, "ERR 04\\rERR 04\\r");
        Assert.True(r.Active.Count == 0 && r.Replies[1].Faults.Single() is { Lasting: false, State: "once", Count: 2 }, "noted, not active");
    }

    [Test]
    public static void Checking_a_table_lists_everything_wrong()
    {
        var c = ErrorTableFormat.Check(new ErrorTable
        {
            Id = "../x", Terminators = [""],
            Rules = [new ErrorRule { Code = "a", Match = "(", Regex = true, Title = "t" }, new ErrorRule { Code = "A", Match = "x", Title = "{1}", Action = "a" },
                     new ErrorRule { Code = "b", Match = "(x)", Regex = true, Title = "{2}", Action = "a" }, new ErrorRule { Code = "c", Match = "", Title = "" }]
        });
        foreach (var part in new[] { "The id may only", "needs a name", "terminator must", "isn't valid", "same code", "catches nothing", "catches only 1", "reply to look for is empty", "title is empty" })
            Assert.True(c.Errors.Any(e => e.Contains(part)), $"says: {part}");
        Assert.True(c.Warnings.Any(w => w.Contains("what to do")), "no action is only odd");
        Assert.True(ErrorTableFormat.Check(Table(Filter with { Match = "ERR\\r04" })).Warnings.Any(w => w.Contains("contains a terminator")), "a literal that can never fit");
    }

    [Test]
    public static void The_json_format_reads_nulls_and_says_what_is_wrong()
    {
        var t = ErrorTableFormat.Parse("""{ "name":"N", "maker":null, "rules":[{"code":"1","match":"E1","title":"T","audience":"user","severity":"critical","clearedBy":null},null], } """);
        Assert.True(t.Rules[0].Severity == AlertSeverity.Critical && t.Rules[0].Audience == FaultAudience.User && t.Maker == "" && t.Terminators.Count == 2, "read, with defaults");
        Assert.True(!ErrorTableFormat.Check(t).Ok, "the empty rule is reported, not a crash");
        Assert.True(Assert.Throws<ArgumentException>(() => ErrorTableFormat.Parse("""{"rules":[{"severity":"awful"}]}""")).Message.Contains("severity"), "names the place");
        Assert.Throws<ArgumentException>(() => ErrorTableFormat.Parse("nonsense"));
        var back = ErrorTableFormat.Parse(ErrorTableFormat.ToJson(BuiltInErrorTables.All[0]));
        Assert.Equal(ErrorTableFormat.ToJson(BuiltInErrorTables.All[0]), ErrorTableFormat.ToJson(back), "writes and reads the same");
    }

    [Test]
    public static void Built_in_tables_are_sound()
    {
        foreach (var t in BuiltInErrorTables.All)
        {
            var c = ErrorTableFormat.Check(t);
            Assert.True(c.Ok && c.Warnings.Count == 0, $"{t.Id}: {string.Join(" ", c.Errors.Concat(c.Warnings))}");
        }
    }

    [Test]
    public static void PJLink_status_digits_and_errors()
    {
        var t = BuiltInErrorTables.All.Single(x => x.Id == BuiltInErrorTables.PjLink);
        string Active(string text) => string.Join(",", ErrorDecoder.Try(t, text).Active.Select(f => f.Code).Order());
        var codes = new[] { "fan", "lamp", "temperature", "cover", "filter", "other" };
        for (var i = 0; i < 6; i++)
            foreach (var v in "12")
                Assert.Equal($"ERST {codes[i]} {v}", Active("%1ERST=" + new string('0', i) + v + new string('0', 5 - i) + "\\r"), "digit " + (i + 1));
        Assert.Equal("ERST fan 1,ERST filter 2", Active("%1ERST=100020\\r"), "two at once");
        Assert.Equal("ERST filter 1", Active("%1ERST=100020\\r%1ERST=000010\\r"), "better, and one gone");
        Assert.Equal("", Active("%1ERST=222222\\r%1ERST=000000\\r"), "all gone");
        Assert.Equal("ERR3 INPT", Active("%1POWR=ERR3\\r%1INPT=ERR3\\r%1POWR=1\\r"), "an answer clears only its own command");
        Assert.Equal("ERR4 POWR", Active("%1POWR=ERR3\\r%1POWR=ERR4\\r"), "another error replaces it");
        Assert.Equal("ERRA", Active("PJLINK ERRA\\rPJLINK 1 498e4a67\\r"), "a new greeting proves nothing about the password");
        Assert.Equal("", Active("PJLINK ERRA\\r%1POWR=0\\r"), "an answer does");
        Assert.Equal("", Active("PJLINK 0\\r%1POWR=OK\\r%1LAMP=1234 1\\r%1NAME=ERR10\\r"), "ordinary replies");
    }

    // ------------------------------------------------------------------ saving

    [Test]
    public static void Tables_are_saved_and_built_in_ones_protected()
    {
        var dir = Paths.TempData();
        var s = new ErrorTableStore(dir);
        var a = s.Save(Table(Filter) with { Id = "", Name = "Acme  X/1 é" });
        var b = s.Save(Table(Filter) with { Id = "", Name = "acme x-1" });
        Assert.True(a.Id == "acme-x-1" && b.Id == "acme-x-1-2", $"ids from the name: {a.Id}, {b.Id}");
        s.Save(a with { Name = "Renamed" });
        Assert.Throws<ArgumentException>(() => s.Save(Table() with { Id = "bad" }));
        Assert.Throws<ArgumentException>(() => s.Save(Table(Filter) with { Id = BuiltInErrorTables.PjLink }));
        Assert.Throws<ArgumentException>(() => s.Delete(BuiltInErrorTables.PjLink));
        var again = new ErrorTableStore(dir);
        Assert.Equal("Renamed", again.Get(a.Id)!.Name, "read again");
        Assert.True(again.Delete(b.Id) && !again.Delete(b.Id) && new ErrorTableStore(dir).Get(b.Id) == null, "deleted");
    }

    [Test]
    public static void A_damaged_file_keeps_what_it_can_and_is_not_lost()
    {
        var dir = Paths.TempData();
        var file = Path.Combine(dir, ErrorTableStore.FileName);
        new ErrorTableStore(dir).Save(Table(Filter));
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"tables\": [", "\"tables\": [ {\"id\":\"broken\",\"name\":\"Broken\"}, 7,"));
        var s = new ErrorTableStore(dir);
        Assert.True(s.Get("acme") != null && s.Problems.Count == 2 && s.Problems[0].Contains("Broken"), "the good one is there: " + string.Join(" ", s.Problems));
        s.Save(Table(Filter) with { Id = "other" });
        Assert.True(File.ReadAllText(file + ".bad").Contains("broken") && new ErrorTableStore(dir).Problems.Count == 0, "the old file is kept aside");
        File.WriteAllText(file, "{ half");
        Assert.True(new ErrorTableStore(dir) is { Problems.Count: 1 } x && x.Get(BuiltInErrorTables.PjLink) != null, "a broken file doesn't stop it");
    }

    [Test]
    public static void Slot_settings_are_checked_and_saved()
    {
        using var r = new Rig();
        var l = r.Link(" COM-01 ");
        Assert.True(Assert.Throws<ArgumentException>(() => r.Link("com-01")).Message.Contains("already"), "one table per port");
        Assert.Throws<ArgumentException>(() => r.Link("host:99999", kind: "tcp"));
        Assert.Throws<ArgumentException>(() => r.Link("COM-02", "../x"));
        Assert.Throws<ArgumentException>(() => r.Io.ErrorTables.Update(l.Id, l with { Terminators = [""] }));
        r.Io.ErrorTables.Update(l.Id, l with { Name = "Beamer", Terminators = ["\\n"] });
        using var p2 = new Processor(r.Dir, 1);
        var back = p2.Slot(1).Io.ErrorTables.All.Single();
        Assert.True(back.Id == l.Id && back.Name == "Beamer" && back.Target == "COM-01" && back.Terminators!.Single() == "\\n", "read again");
        Assert.True(r.Io.ErrorTables.Remove(l.Id) && !r.Io.ErrorTables.Remove(l.Id) && r.Io.ErrorTables.Update(l.Id, l) == null, "removed");
        File.WriteAllText(Path.Combine(r.Io.Folder, "errortables.json"), "[]");
        r.Io.Reload();
        Assert.True(r.Io.ErrorTables.All.Count == 0 && r.Io.ErrorTables.Problems.Count == 1, "a wrong file is reported");
    }

    // ------------------------------------------------------------------ live

    [Test]
    public static void Only_assigned_ports_are_followed()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        var one = r.Port(); var two = r.Port("Slot-01/COM-02");
        Assert.True(r.Io.ErrorTables.Following == false, "nothing assigned: nothing to call");
        var l = r.Link("COM-01");
        Assert.True(r.Io.ErrorTables.Following && r.P.Slot(2).Io.ErrorTables.Following == false, "only this slot");
        two.ToProgramRx("ERR 04\r", "device"); one.FromProgram("ERR 04\r");
        one.ToProgramRx("ERR 04\r", "terminal"); one.ToProgramRx("ERR 04\r", "MCP"); one.ToProgramRx("ERR 04\r", "test suite");
        r.Done();
        Assert.Equal(0L, r.E.Find(1, l.Id)!.Replies, "not another port, not what the program sends, not what a person typed");
        one.RecordRx("ERR", "serial device server"); one.RecordRx(" 04\r", "serial device server"); r.Done();
        Assert.True(r.Active(l).Single() is { Code: "ERR 04", FromSimulator: false }, "the device's reply, in two pieces");
        r.Io.ErrorTables.Update(l.Id, l with { Enabled = false });
        Assert.True(r.Io.ErrorTables.Following == false && r.Active(l).Count == 0, "off costs nothing again");
    }

    [Test]
    public static void A_bare_port_name_must_be_the_only_one()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        var l = r.Link("COM-01");
        var a = r.Port("Slot-01/COM-01"); var b = r.Port("Slot-02/COM-01");
        a.RecordRx("ERR 04\r"); b.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal(0L, r.E.Find(1, l.Id)!.Replies, "two ports have that name");
        r.Io.ErrorTables.Update(l.Id, l with { Target = "slot-02/com-01" });
        a.RecordRx("ERR 04\r"); b.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal(1L, r.E.Find(1, l.Id)!.Replies, "the whole path says which");
    }

    [Test]
    public static void Sockets_are_found_by_address_and_connections_are_not_mixed()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter, Channel));
        var l = r.Link("10.0.0.5:23", kind: "tcp"); var any = r.Link("10.0.0.6", kind: "tcp");
        static void Rx(SocketRecord s, string t) { var b = Encoding.Latin1.GetBytes(t); s.Received(b, 0, b.Length); }
        SocketRecord Open(string remote, string proto = "tcp") => r.Io.Sockets.Open("TCPClient", "client", proto, "", remote);
        var a = Open("10.0.0.5:23"); var b = Open("10.0.0.5:23");
        Rx(a, "ERR"); Rx(b, " 04\r"); Rx(a, " 04\r");
        Rx(Open("10.0.0.5:24"), "CH1 FAIL\r"); Rx(Open("10.0.0.5:23", "udp"), "CH1 FAIL\r"); Rx(Open("10.0.0.61:23"), "CH1 FAIL\r");
        Rx(Open("10.0.0.6:4000"), "CH2 FAIL\r");
        r.Done();
        Assert.Equal("ERR 04", r.Codes(l), "the address, port and protocol must fit");
        Assert.Equal(1L, r.Active(l).Single().Count, "half a reply of one connection isn't joined to another's");
        Assert.Equal("CH 2", r.Codes(any), "a host alone is any port of it");
        // A long reply is seen whole although the socket's own list keeps only 256 characters.
        Rx(a, new string(' ', 1000) + "CH7 FAIL\r"); r.Done();
        Assert.Equal("CH 7,ERR 04", r.Codes(l), "uncut");
    }

    [Test]
    public static void A_fault_raises_one_alert_and_resolves_it()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter, Channel));
        var port = r.Port(); var l = r.Link("COM-01");
        for (var i = 0; i < 5; i++) port.RecordRx("ERR 04\r");
        r.Done();
        var a = r.Alerts.Active().Single();
        Assert.True(a.Kind == AlertKinds.DeviceFault && a.Slot == 1 && a.Count == 1 && a.Severity == AlertSeverity.Warning, "one alert for five replies");
        Assert.True(a.Title == "Slot 1: Projector: Filter clogged" && a.Message == "Clean the filter.", $"plain: {a.Title} / {a.Message}");
        Assert.Equal(5L, r.Active(l).Single().Count, "counted");
        Assert.True(AlertKinds.IsKnown(AlertKinds.DeviceFault), "rules can choose it");
        // It comes and goes: the alert stays until it has been up for a while.
        r.Now = T0.AddSeconds(5); port.RecordRx("ERR 00\r"); r.Done();
        Assert.True(r.Active(l).Count == 0 && r.Alerts.Active().Count == 1, "the fault is over, the alert waits");
        port.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal(1, r.Alerts.History().Count, "no second alert");
        r.Now = T0.AddSeconds(40); port.RecordRx("ERR 00\r"); r.Done();
        Assert.True(r.Alerts.Active().Count == 0 && r.Alerts.History().Single().Message.Contains("ERR 00"), "resolved, with the reason");
        var h = r.E.History(1, l.Id);
        Assert.True(h.Count == 2 && h.All(f => f.State == "cleared") && h[1].Count == 5, "both are in the history");
    }

    [Test]
    public static void One_offs_and_silent_rules()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter, Channel with { Alert = false }) with { ClearedBy = [] });
        var port = r.Port(); var l = r.Link("COM-01");
        port.RecordRx("ERR 04\rERR 04\rCH1 FAIL\r"); r.Done();
        Assert.Equal("CH 1", r.Codes(l), "a one-off isn't active");
        Assert.True(r.Alerts.Active().Count == 0 && r.Alerts.History().Single() is { State: "event", Count: 1 }, "one event; the silent rule raises nothing");
        r.Now = T0.AddSeconds(61); port.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal(2, r.Alerts.History().Sum(x => x.Count) , "raised again after a minute");
    }

    [Test]
    public static void Clearing_by_hand_and_changing_the_settings()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter, Channel));
        var port = r.Port(); var l = r.Link("COM-01");
        port.RecordRx("ERR 04\rCH1 FAIL\rCH2 FAIL\r"); r.Done();
        Assert.Equal(1, r.E.Clear(1, l.Id, "ch 1", "Sam"), "one of them");
        Assert.True(r.E.History(1, l.Id).Single(f => f.Code == "CH 1").ClearedBy == "Cleared by Sam" && r.Codes(l) == "CH 2,ERR 04", "noted");
        r.Io.ErrorTables.Update(l.Id, l with { Name = "Other name" });
        Assert.Equal("CH 2,ERR 04", r.Codes(l), "a new name changes nothing");
        r.Now = T0.AddMinutes(1);
        r.Tables.Save(Table(Filter with { Title = "Filter full" }));
        Assert.True(r.Active(l).Count == 0 && r.Alerts.Active().Count == 0, "a changed table starts afresh");
        port.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal("Filter full", r.Active(l).Single().Title, "with the new words");
        Assert.Equal(1, r.E.UsedBy("acme").Count, "in use");
        r.Tables.Delete("acme");
        Assert.True(r.E.Find(1, l.Id)!.Problem!.Contains("no error table"), "says what is missing");
        r.Tables.Save(Table(Filter)); port.RecordRx("ERR 04\r"); r.Done();
        Assert.Equal("ERR 04", r.Codes(l), "back when the table is");
    }

    [Test]
    public static void Faults_and_history_stay_bounded()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Channel));
        var port = r.Port(); var l = r.Link("COM-01");
        for (var i = 0; i < 150; i++) { port.RecordRx($"CH{i} FAIL\r"); if (i % 50 == 0) r.Done(); }
        r.Done();
        Assert.True(r.Active(l).Count == 100 && r.E.Find(1, l.Id)!.NotKept == 50, "at most 100 active, the rest counted");
        for (var i = 1000; i < 1300; i++) { port.RecordRx($"CH5 OK\rCH{i} FAIL\rCH{i} OK\r"); if (i % 50 == 0) r.Done(); }
        r.Done();
        var h = r.E.History(1, l.Id, 1000);
        Assert.True(h.Count == 200 && h.Count(f => f.State == "active") == 99, "at most 200 kept, and never without an active one");
    }

    [Test]
    public static void A_flood_is_dropped_and_counted_and_never_joins_halves()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Channel));
        var port = r.Port(); var l = r.Link("COM-01");
        using var go = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        r.E.Changed += () => { held.Set(); go.Wait(5000); }; // holds up the decoder
        port.RecordRx("CH1 FAIL\r");
        Assert.True(held.Wait(5000), "decoder is held");
        var t = Environment.TickCount64;
        for (var i = 0; i < DeviceFaultEngine.MaxQueued - 1; i++) port.RecordRx("x\r");
        port.RecordRx("CH2"); port.RecordRx(" lost\rCH"); port.RecordRx("3 lost\r");
        Assert.True(Environment.TickCount64 - t < 1000, "the port isn't held up");
        go.Set(); r.Done();
        port.RecordRx(" FAIL\r"); port.RecordRx("CH4 FAIL\r"); r.Done();
        Assert.Equal(2L, r.E.Find(1, l.Id)!.Dropped, "counted");
        Assert.Equal("CH 1,CH 4", r.Codes(l), "“CH2” and “ FAIL” aren't one reply");
    }

    [Test]
    public static void Stopping_a_program_forgets_half_a_reply_but_not_the_fault()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter, Channel));
        var l = r.Link("COM-01");
        r.Port().RecordRx("ERR 04\rCH1"); r.Done();
        r.P.Slot(1).Unload();
        r.Port().RecordRx(" FAIL\r"); r.Done();
        Assert.Equal("ERR 04", r.Codes(l), "the filter is still clogged, and there is no CH 1");
    }

    [Test]
    public static void A_regular_expression_that_never_ends_is_given_up()
    {
        using var r = new Rig();
        r.Tables.Save(Table(new ErrorRule { Code = "SLOW", Match = "^(a+)+$", Regex = true, Title = "Slow", Action = "x" }, Filter));
        var port = r.Port(); var l = r.Link("COM-01");
        for (var i = 0; i < 6; i++) port.RecordRx(new string('a', 60) + "!\r");
        port.RecordRx("ERR 04\r"); r.Done();
        Assert.True(r.Codes(l) == "ERR 04" && r.E.Find(1, l.Id)!.Problem!.Contains("SLOW"), "the other rules go on, and it says so");
    }

    [Test]
    public static void Wrong_terminators_are_pointed_out()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        var port = r.Port(); var l = r.Link("COM-01");
        port.RecordRx("ERR 04\n"); r.Done();
        Assert.True(r.E.Find(1, l.Id)!.Problem!.Contains("terminators"), "says where to look");
        r.Io.ErrorTables.Update(l.Id, l with { Terminators = ["\\n"] });
        port.RecordRx("ERR 04\n"); r.Done();
        Assert.True(r.Codes(l) == "ERR 04" && r.E.Find(1, l.Id)!.Problem == null, "the port's own terminator is used");
    }

    [Test]
    public static void The_generic_projector_simulators_error_is_decoded()
    {
        using var r = new Rig();
        var def = SimProfiles.Create("projector")!;
        def.Com = "COM-01";
        foreach (var x in def.Rules) x.DelayMs = 0;
        r.Io.Simulators.Add(def);
        var port = r.Port(); var l = r.Link("COM-01", BuiltInErrorTables.Simulators);
        port.FromProgram("PWR?\r"); port.FromProgram("BLAH\r"); r.Done();
        var f = r.E.History(1, l.Id).Single();
        Assert.True(f is { Code: "ERR", FromSimulator: true, Lasting: false } && f.Title == "Command not understood", "the simulator's ERR");
        Assert.True(r.Alerts.History().Single().Message.Contains("not the real device"), "the alert says it's a simulator");
    }

    [Test]
    public static void Only_real_devices_and_simulators_count_and_simulators_are_marked()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        var port = r.Port(); var l = r.Link("COM-01");
        foreach (var o in new[] { TrafficOrigin.Program, TrafficOrigin.Terminal, TrafficOrigin.TestSuite, TrafficOrigin.Mcp, "something new" }) port.RecordRx("ERR 04\r", o);
        r.Done();
        Assert.True(r.E.Find(1, l.Id) is { Replies: 0, Simulated: false }, "not a device");
        port.RecordRx("ERR 04\r", TrafficOrigin.Simulator); r.Done();
        Assert.True(r.E.Find(1, l.Id) is { Replies: 1, Simulated: true } && r.Active(l).Single().FromSimulator, "a simulator, and marked as one");
        Assert.True(r.E.Lasting(1) == null, "a quiet check learns nothing from it");
        foreach (var o in new[] { TrafficOrigin.Device, TrafficOrigin.Remote, TrafficOrigin.SerialServer })
        {
            port.RecordRx("ERR 04\r", o); r.Done();
            Assert.True(r.E.Find(1, l.Id) is { Simulated: false } && !r.Active(l).Single().FromSimulator, "the real device: " + o);
        }
        Assert.True(r.E.Lasting(1) is { Count: 1 } said && said[0].StartsWith("Projector: "), "what a quiet check says");
    }

    [Test]
    public static void A_tcp_simulator_behind_a_redirect_is_marked_and_a_real_device_there_is_not()
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        var def = SimProfiles.Create("projector")!; def.Kind = "tcp"; def.Port = 0;
        var sim = r.Io.Simulators.Add(def);
        Assert.True(sim.Listening, "listens: " + sim.Error);
        var l = r.Link("10.0.0.5:23", kind: "tcp");
        void Rx(string? redirectedTo) { var s = r.Io.Sockets.Open("TCPClient", "client", "tcp", "", "10.0.0.5:23"); s.RedirectedTo = redirectedTo; var b = Encoding.Latin1.GetBytes("ERR 04\r"); s.Received(b, 0, b.Length); r.Done(); }
        Rx($"127.0.0.1:{sim.ListenPort}");
        Assert.True(r.Active(l).Single().FromSimulator && r.Alerts.History().Single().Message.Contains("not the real device"), "the simulator's");
        Rx(null);
        Assert.True(r.Active(l).Single() is { FromSimulator: false, Count: 2 }, "the real one's");
    }

    // A SIMPL Windows program's TCP/IP Client (-310) and UDP/IP (-242) symbols.
    private static void WithLpz(int type, int port, string kind, Action<Rig, ErrorTableLink> run)
    {
        using var r = new Rig();
        r.Tables.Save(Table(Filter));
        r.P.AddLoader(new LpzLoader());
        var l = r.Link($"127.0.0.1:{port}", kind: kind);
        r.P.LoadProgram(1, DeviceWatchTests.NetProgram(type, port));
        r.P.Slot(1).Runtime!.TrySetSignal("#10", true);
        run(r, l);
    }

    [Test]
    public static void A_compiled_programs_tcp_client_symbol_is_decoded()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        try
        {
            WithLpz(-310, ((IPEndPoint)listener.LocalEndpoint).Port, "tcp", (r, l) =>
            {
                using var dev = listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                dev.NoDelay = true;
                dev.GetStream().Write("ERR"u8); Thread.Sleep(50); dev.GetStream().Write(" 04\r"u8);
                Assert.Eventually(() => r.Codes(l) == "ERR 04", "the symbol's reply is decoded");
                Assert.True(!r.Active(l).Single().FromSimulator, "from the real connection");
                dev.GetStream().Write("ERR 00\r"u8);
                Assert.Eventually(() => r.Codes(l) == "", "and its all-clear");
            });
        }
        finally { listener.Stop(); }
    }

    [Test]
    public static void A_compiled_programs_udp_symbol_is_decoded()
    {
        using var dev = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        WithLpz(-242, ((IPEndPoint)dev.Client.LocalEndPoint!).Port, "udp", (r, l) =>
        {
            Assert.Eventually(() => r.Io.Sockets.All.Any(s => s.Protocol == "udp"), "enabled");
            r.P.Slot(1).Runtime!.TrySetSignal("#11", "status?\r");
            var got = dev.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            dev.Send("ERR 04\r"u8.ToArray(), 7, got.RemoteEndPoint);
            Assert.Eventually(() => r.Codes(l) == "ERR 04", "the symbol's reply is decoded");
            Assert.True(!r.Active(l).Single().FromSimulator, "from the real connection");
        });
    }

    [Test]
    public static void A_compiled_programs_tcp_client_symbol_on_a_simulator_is_marked()
    {
        var port = IntegrationServiceTests.FreePort();
        WithLpz(-310, port, "tcp", (r, l) =>
        {
            r.Io.Simulators.Add(new SimDef { Name = "Fake", Kind = "tcp", Port = port, OnConnect = ["ERR 04\\r"] });
            Assert.Eventually(() => r.Codes(l) == "ERR 04", "decoded once it connects (it retries every 5 seconds)", 12000);
            Assert.True(r.Active(l).Single().FromSimulator, "and marked");
        });
    }

    [Test]
    public static void Trying_a_table_full_of_slow_expressions_ends()
    {
        var t = Table([.. Enumerable.Range(0, 300).Select(i => new ErrorRule { Code = "S" + i, Match = $"^(a+)+{i}$", Regex = true, Title = "Slow", Action = "x" })]);
        var at = Environment.TickCount64;
        var r = ErrorDecoder.Try(t, new string('a', 60) + "!\\r");
        Assert.True(r.TimedOut && r.Replies.Count == 0 && Environment.TickCount64 - at < 3 * ErrorDecoder.MaxTryMs, "given up, and it says so");
    }

    [Test]
    public static void A_disposed_engine_follows_nothing()
    {
        var r = new Rig();
        r.Tables.Save(Table(Filter));
        var port = r.Port(); r.Link("COM-01");
        r.E.Dispose(); r.E.Dispose();
        port.RecordRx("ERR 04\r");
        r.Io.ErrorTables.Load(); r.Tables.Reload();
        Assert.True(r.Io.ErrorTables.Following == false && r.Alerts.Active().Count == 0, "let go");
        r.Dispose();
    }
}
