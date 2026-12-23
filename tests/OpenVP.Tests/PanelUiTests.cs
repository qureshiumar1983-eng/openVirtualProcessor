using OpenVP.Core;

namespace OpenVP.Tests;

/// <summary>The shared panel-UI core (<see cref="PanelUi"/>): the sample panel project on the sample smart-object program.</summary>
public static class PanelUiTests
{
    public static string SamplePanel => Path.Combine(Paths.RepoRoot, "samples", "SmartObjectProgram", "SmartObjectPanel.openvp-sg.json");

    /// <summary>Loads the sample program in slot 1 and the sample panel project on IP ID 03.</summary>
    public static void LoadSample(Processor p, int slot = 1, uint ipId = 0x03)
    {
        p.LoadProgram(slot, Paths.SmartObjectDll);
        using var f = File.OpenRead(SamplePanel);
        new SmartGraphicsStore(p.DataDirectory).Install(slot, ipId, f, Path.GetFileName(SamplePanel));
    }

    public static bool WaitFor(Func<bool> test, int ms = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { if (test()) return true; Thread.Sleep(20); }
        return test();
    }

    [Test]
    public static void Finds_presses_and_sets_controls_by_their_designed_labels()
    {
        using var s = new OpsTestServer();
        LoadSample(s.P);
        var proj = PanelUi.FindSmartGraphics(s.P, 1, null);
        Assert.Equal(0x03u, proj.IpId, "the only project is found without an IP ID");
        var sg = proj.Project!;
        Assert.Equal(20u, sg.Pages[0].Join, "the page join is read from the native format");
        Assert.Equal("subpage", sg.Pages[2].Kind, "subpage kind");

        var projector = PanelUi.Resolve(sg, "projector on");
        Assert.Equal("p1.2", projector.Id, "found by label, ignoring case");
        Assert.Equal("p2.2", PanelUi.Resolve(sg, "Home", "Sources").Id, "narrowed by page name");
        Assert.Equal("p1.5", PanelUi.Resolve(sg, "Volume").Id, "a slider by label");
        Assert.Throws<PanelUiException>(() => PanelUi.Resolve(sg, "Title"));   // on three pages
        Assert.Throws<PanelUiException>(() => PanelUi.Resolve(sg, "nothing like it"));
        Assert.Throws<PanelUiException>(() => PanelUi.ResolvePage(sg, "Kitchen"));

        var dev = s.P.Slot(1).FindPanelDevice(0x03)!;
        Assert.True(dev != null, "the program has a panel at 03");
        Assert.True(PanelUi.State(dev, projector).On == false, "projector feedback starts off");
        PanelUi.Push(dev!, projector, true); PanelUi.Push(dev!, projector, false);
        Assert.True(WaitFor(() => PanelUi.State(dev, projector).On == true), "pressing Projector On turns its feedback on");

        var toggle = PanelUi.Resolve(sg, "Toggle");
        PanelUi.Push(dev!, toggle, true); PanelUi.Push(dev!, toggle, false);
        Assert.True(WaitFor(() => PanelUi.State(dev, toggle).On == true), "a smart-object button presses through its smart object");

        var vol = PanelUi.Resolve(sg, "Volume");
        PanelUi.SetValue(dev!, vol, "50%");
        Assert.True(WaitFor(() => PanelUi.State(dev, vol).Level == 32768), "the slider level echoes");

        var room = PanelUi.Resolve(sg, "Room name");
        PanelUi.SetValue(dev!, room, "Boardroom");
        Assert.True(WaitFor(() => PanelUi.State(dev, room).Text == "Room: Boardroom"), "text entry echoes");

        Assert.Throws<PanelUiException>(() => PanelUi.Push(dev!, PanelUi.Resolve(sg, "Warming"), true));   // feedback only
        Assert.Throws<PanelUiException>(() => PanelUi.SetValue(dev!, projector, "1"));
    }
}
