using System.Text;
using OpenVP.Core;
using OpenVP.Core.Presses;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>One press followed through the program: what is certain, what is only likely, and what is left out.</summary>
public static class PressTests
{
    /// <summary>Panel 03: d1 switches a toggle (panel d1) and sends PWR ON out of a COM port; what comes back shows as panel s1. d2 is wired to nothing.</summary>
    internal const string Program =
        "[\nObjTp=Hd\nPgmNm=Press\n]\n[\nObjTp=Sg\nH=1\nNm=0\n]\n[\nObjTp=Sg\nH=2\nNm=1\n]\n" +
        "[\nObjTp=Sg\nH=10\nNm=power_fb\n]\n[\nObjTp=Sg\nH=20\nNm=power_press\n]\n[\nObjTp=Sg\nH=21\nNm=spare_press\n]\n" +
        "[\nObjTp=Sg\nH=30\nNm=proj_tx\nSgTp=4\n]\n[\nObjTp=Sg\nH=31\nNm=proj_rx\nSgTp=4\n]\n" +
        "[\nObjTp=Sm\nH=5\nSmC=6840\nNm=XPanel 2.0 Smart Graphics\nDvH=589\nPrH=1\nn1I=1\nn2I=0\nn3I=1\nn1O=2\nn2O=0\nn3O=0\nmI=2\nI1=10\nI2=31\nmO=2\nO1=20\nO2=21\n]\n" +
        "[\nObjTp=Sm\nH=6\nSmC=0\nNm=Toggle\nmI=3\nI3=20\nmO=1\nO1=10\n]\n" +
        "[\nObjTp=Sm\nH=7\nSmC=0\nNm=Serial Send\nmI=1\nI1=20\nmO=1\nO1=30\nmP=1\nP1=\"PWR ON\"\n]\n" +
        "[\nObjTp=Sm\nH=8\nSmC=6581\nNm=CP4 COM\nDvH=516\nPrH=1\n]\n" +
        "[\nObjTp=Sm\nH=9\nSmC=6301\nNm=COM 2-Way Serial Driver\nDvH=518\nPrH=8\nn1I=5\nn1O=3\nmI=5\nmO=3\nI1=30\nO1=31\n]\n" +
        "[\nObjTp=Dv\nNm=COM 2-Way Serial Driver\nH=518\nPrH=517\nAd=01\nSmH=9\n]\n";

    private static FlightEvent E(double t, string kind, string? name, string? value, string? type = null, string? source = null, string? symbol = null, string? cause = null, int? depth = null, long? chain = null) =>
        new() { T = t, Kind = kind, Name = name, Value = value, Type = type, Source = source, Symbol = symbol, Cause = cause, Depth = depth, Chain = chain, Time = DateTimeOffset.UnixEpoch.AddMilliseconds(t) };
    private static FlightEvent Touch(double t, string join, string value = "1", string type = "digital") => E(t, FlightKinds.Touch, "IPID03.in." + join, value, type);

    private static PressTrace Follow(PressWiring? w, params FlightEvent[] e) { var wiring = w ?? PressWiring.None; return PressFollower.Follow("x", 1, e, PressFollower.Find(e, wiring)[0], wiring); }
    private static string Kinds(PressTrace t) => string.Join(",", t.Steps.Select(s => s.Kind + (s.Certain ? "" : "?")));

    [Test]
    public static void A_real_program_is_followed_from_the_press_to_the_reply_on_the_panel()
    {
        var path = Path.Combine(Paths.TempData(), "press.smw");
        File.WriteAllText(path, Program);
        using var p = new Processor(Paths.TempData());
        p.AddLoader(new SimplLoader());
        p.LoadProgram(1, path);
        var slot = p.Slot(1);
        Assert.Equal(SlotState.Running, slot.State, "running: " + slot.LastError);
        using var rec = new PressRecorder(p);
        Assert.True(!slot.TraceWanted, "nothing listens before it is asked to");
        Assert.Throws<ArgumentException>(() => rec.Start(1, ipId: 0x44));
        Assert.Throws<ArgumentException>(() => rec.Start(1, waitSeconds: 1000));
        Assert.Throws<InvalidOperationException>(() => rec.Start(2));
        Assert.Equal("waiting", rec.Start(1, by: "Sam").State, "waiting");
        Assert.True(Assert.Throws<InvalidOperationException>(() => rec.Start(1)).Message.Contains("Sam"), "one at a time, and who");

        var com = slot.Io.Ports.All.Single();
        var panel = slot.Devices.Single(d => d.Type.Contains("XPanel"));
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        Assert.Eventually(() => com.TxBytes() > 0, "the program sent its command");
        Assert.Equal("following", rec.Status(1).State, "following");
        com.ToProgramRx("PWR=1", "device");
        Assert.Eventually(() => panel.GetFeedback(new JoinKey(SigKind.Serial, 1)) is "PWR=1", "the reply is on the panel");
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), false);
        slot.Dispatcher.Invoke(() => { });
        Assert.True(rec.Cancel(1), "ended early");
        Assert.True(!slot.TraceWanted, "and nothing listens any more");

        var st = rec.Status(1);
        Assert.True(st.State == "idle" && st.Presses.Count == 1 && st.Presses[0].Reacted, "one press kept");
        var t = rec.Get(1, st.Presses[0].Id)!;
        var all = PressText.Render(t, signals: true);
        PressStep Step(string kind, string? data = null) => t.Steps.FirstOrDefault(s => s.Kind == kind && (data == null || s.Data == data)) ?? throw new AssertException($"no {kind} {data}: {all}");
        Assert.True(Step(PressSteps.Press).Text == "Button 1 was pressed", all);
        var sent = Step(PressSteps.Sent, "PWR ON");
        Assert.True(sent.Certain && sent.How == PressLinks.Matched && t.Steps[sent.Parent!.Value].Signal!.StartsWith("proj_tx"), "the command comes from the logic: " + all);
        Assert.True(t.Steps.Any(s => s.Kind == PressSteps.Panel && s.Certain && s.Text.Contains("Indicator 1")), "the button's feedback is certain: " + all);
        var reply = Step(PressSteps.Reply, "PWR=1");
        Assert.True(!reply.Certain && reply.Parent == sent.Index, "a reply is only likely: " + all);
        var shown = Step(PressSteps.Panel, "PWR=1");
        Assert.True(!shown.Certain && shown.How == PressLinks.Matched, "and so is what comes of it, though its own link is known: " + all);
        Step(PressSteps.Release);
        Assert.True(t.Press.Summary.Contains("1 message went to") && t.Press.Summary.Contains("first answer came") && t.Press.Summary.Contains("only likely"), t.Press.Summary);
        Assert.True(all.Contains("because of power_press"), "causes by signal: " + all);

        // A button that is wired to nothing.
        rec.Start(1);
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 2), true);
        slot.Dispatcher.Invoke(() => { });
        rec.Cancel(1);
        var dead = rec.Status(1).Presses[0];
        Assert.True(!dead.Reacted && dead.Summary.Contains("nothing came of it") && dead.Text.Contains("Button 2"), "a dead button: " + dead);

        rec.Start(1);
        rec.Cancel(1);
        Assert.True(rec.Status(1).Last!.Contains("cancelled") && rec.Status(1).Presses.Count == 2, "a cancelled one leaves no press");
        rec.Start(1);
        rec.Dispose();
        Assert.True(!slot.TraceWanted, "disposing stops listening");
    }

    private static long TxBytes(this PortChannel c) => c.Traffic.Since(0, 100).Count(e => e.Dir == TrafficDir.Tx);

    [Test]
    public static void Only_the_presss_own_chain_is_certain_and_other_chains_stay_out()
    {
        var t = Follow(null,
            Touch(0, "d1"),
            E(1, FlightKinds.Signal, "press", "1", "digital", "IPID03", chain: 7),
            E(1.1, FlightKinds.Signal, "a", "1", "digital", "S1", "S1", "press", 1, 7),
            E(1.2, FlightKinds.Signal, "other", "1", "digital", "S9", "S9", "x", 3, 6),
            E(1.3, FlightKinds.Signal, "elsewhere", "1", "digital", "IPID04", chain: 8),
            E(1.4, FlightKinds.Signal, "b", "1", "digital", "S8", "S8", "elsewhere", 1, 8),
            E(300, FlightKinds.Signal, "later", "1", "digital", "S2 delay", chain: 9),
            E(5000, FlightKinds.Signal, "much_later", "1", "digital", "S3 delay", chain: 10));
        Assert.Equal("press,logic,logic,logic?", Kinds(t), "steps");
        Assert.True(t.Steps[2].Parent == 1 && t.Steps[2].How == PressLinks.Recorded && t.Steps[3].Signal == "later = 1", "links");
        Assert.True(t.Notes.Any(n => n.Contains("wiring isn't known")), "says that the wiring is missing");
        Assert.Equal(3, t.Rows.Count, "changes in a row are one arrow, certain and likely apart");
    }

    [Test]
    public static void A_program_without_causes_is_likely_all_the_way_and_polling_is_left_out()
    {
        var before = Enumerable.Range(1, 5).SelectMany(i => new[]
        {
            E(-6000 + i * 1000, FlightKinds.Signal, "IPID03.in.a10", i.ToString(), "analog", "program"),
            E(-5999 + i * 1000, FlightKinds.Tx, "COM-01", "POLL?")
        });
        var t = Follow(null, before.Concat(
        [
            Touch(0, "d1"),
            E(0.2, FlightKinds.Signal, "IPID03.out.d1", "1", "digital", "device"),
            E(2, FlightKinds.Signal, "IPID03.in.a10", "9", "analog", "program"),
            E(3, FlightKinds.Tx, "COM-01", "POLL?"),
            E(20, FlightKinds.Rx, "COM-01", "IDLE"),
            E(30, FlightKinds.Signal, "IPID03.in.d1", "1", "digital", "program"),
            E(31, FlightKinds.Signal, "IPID03.in.d1", "1", "digital", "program"),
            E(40, FlightKinds.Tx, "socket:3 TCPClient 10.0.0.5:23", "ON"),
            E(900, FlightKinds.Rx, "socket:3 TCPClient 10.0.0.5:23", "OK"),
            E(910, FlightKinds.Log, "Notice", "on now", source: "program"),
            E(911, FlightKinds.Log, "Info", "OpenVP's own line")
        ]).ToArray());
        Assert.Equal("press,panel?,sent?,reply?,log?", Kinds(t), "steps");
        Assert.True(t.Lanes.Any(l => l.Name == "10.0.0.5:23") && t.Lanes.All(l => l.Name != "COM-01"), "the polled port has no part in it");
        Assert.True(t.Steps[3].Why.Contains("860 ms"), t.Steps[3].Why);
    }

    [Test]
    public static void Another_press_ends_what_is_known_by_time_only()
    {
        var t = Follow(null, Touch(0, "d1"), E(1, FlightKinds.Signal, "IPID03.out.d1", "1", "digital", "device"), E(10, FlightKinds.Tx, "COM-01", "A"),
            Touch(50, "d2"), E(51, FlightKinds.Tx, "COM-02", "B"), E(60, FlightKinds.Rx, "COM-01", "ok"));
        Assert.Equal("press,sent?,reply?", Kinds(t), "the reply still belongs to what was sent; the second press's command doesn't");
        Assert.True(t.Notes.Any(n => n.Contains("Another control was used 50 ms")), "and it says so");

        // Two buttons of one panel, waiting for the program at once: which one a change came from can't be told without the wiring.
        var two = Follow(null, Touch(0, "d1"), Touch(1, "d2"), E(5, FlightKinds.Signal, "one_of_them", "1", "digital", "IPID03", chain: 3));
        Assert.Equal("press", Kinds(two), "so it isn't claimed");
    }

    [Test]
    public static void Presses_are_found_once_each()
    {
        FlightEvent[] e =
        [
            Touch(0, "d1"), Touch(100, "d1", "0"), Touch(200, "a1", "100", "analog"), Touch(300, "a1", "200", "analog"), Touch(1200, "a1", "300", "analog"), Touch(5000, "a1", "65535", "analog"),
            E(6000, FlightKinds.Eisc, "IPID10.in.d1", "1", "digital"), E(7000, FlightKinds.Touch, "IPID20.in.d1", "1", "digital"),
            E(8000, FlightKinds.Signal, "sig", "1", "digital", "debugger", chain: 4), E(8000.5, FlightKinds.Signal, "next", "1", "digital", "S1", "S1", "sig", 1, 4), E(8100, FlightKinds.Signal, "sig", "0", "digital", "debugger", chain: 5)
        ];
        var w = new PressWiring { Devices = new Dictionary<uint, string> { [3] = "XPanel", [0x20] = "DM-NVX-360" } };
        Assert.Equal("0,2,5,8", string.Join(",", PressFollower.Find(e, w)), "a drag is one, a release, another program and a device's own status none");
        Assert.True(PressFollower.Follow("x", 1, e, 5, w).Press.Text.Contains("100%"), "a level in percent");
        var drag = PressFollower.Follow("x", 1, e, 2, w);
        Assert.Equal(3, drag.Steps.Count(s => s.Kind == PressSteps.Press), "the whole drag");
        var forced = PressFollower.Follow("x", 1, e, 8, w);
        Assert.True(forced.Press.Reacted && forced.Press.Panel.Contains("by hand") && Kinds(forced) == "press,logic,logic,release,logic", "set in the debugger: " + Kinds(forced));
    }

    [Test]
    public static void It_is_bounded_and_text_from_devices_stays_text()
    {
        var evil = "x\n    L0->>L1: forged; %%{init}%% <img src=x onerror=1> end\u2028#";
        var many = Enumerable.Range(0, 3000).Select(i => E(2 + i * 0.01, FlightKinds.Signal, "s" + i, "1", "digital", "S1", "S1", "press", 1, 7));
        var t = Follow(null, [Touch(0, "d1"), E(1, FlightKinds.Signal, "press", "1", "digital", "IPID03", chain: 7), E(1.5, FlightKinds.Tx, "COM-01", evil), .. many]);
        Assert.True(t.Steps.Count == PressFollower.MaxSteps && t.Notes.Any(n => n.Contains("Only the first")), "bounded: " + t.Steps.Count);
        var m = PressText.Mermaid(t, data: true);
        var lines = m.TrimEnd('\n').Split('\n');
        Assert.True(lines[0] == "sequenceDiagram" && lines.Length == 1 + t.Lanes.Count + t.Rows.Count, "one line each: " + m);
        Assert.True(!m.Contains('<') && !m.Contains('%') && !m.Contains('{') && !m.Contains("\u2028") && !m.Contains(" end"), "nothing Mermaid would act on: " + m);
        Assert.True(m.Contains("-->>") && m.Contains("(likely)"), "likely is dashed and says so");
        Assert.True(!PressText.Mermaid(t).Contains("forged") && !PressText.Render(t, data: false).Contains("forged"), "without the text that was sent");
        Assert.True(PressText.Render(t).Split('\n').All(l => !l.TrimStart().StartsWith("L0->>")), "no line of its own");
        Assert.True(PressText.Render(t, signals: true, maxCharacters: 2000).Length < 2100, "bounded text");
    }

    [Test]
    public static void A_capture_with_junk_in_it_does_not_throw()
    {
        var c = new FlightCapture { Id = "20260101T000000Z-abcd", Slot = 1, TriggeredAt = DateTimeOffset.UnixEpoch, SavedAt = DateTimeOffset.UnixEpoch.AddSeconds(1),
            Events = [E(-5, FlightKinds.Touch, null, "1", "digital"), E(-4, FlightKinds.Touch, "IPIDzz.in.d99999999999", "1", "digital"), E(-3, "?", null, null), E(-2, FlightKinds.Signal, null, null, chain: 1), E(-1, FlightKinds.Tx, null, null), E(0, FlightKinds.Rx, null, null)] };
        var list = PressFollower.List(c, PressWiring.None);
        Assert.Equal(2, list.Count, "two touches");
        Assert.True(PressFollower.Get(c, list[1].Id, PressWiring.None) != null && PressFollower.Get(c, c.Id + ".3", PressWiring.None) == null && PressFollower.Get(c, c.Id + ".-1", PressWiring.None) == null && PressFollower.Get(c, "x.0", PressWiring.None) == null, "by ID");
    }
}
