using OpenVP.Core;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

public static class SimplSharpTests
{
    private static Processor NewProcessor()
    {
        var p = new Processor(Paths.TempData());
        p.AddLoader(new SimplSharpLoader());
        return p;
    }

    [Test]
    public static void Compat_scan_finds_entry_class_and_reports_supported()
    {
        var shim = System.Reflection.Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "OpenVP.SimplSharp.dll"));
        var report = CompatScanner.Scan(Paths.SampleDll, shim);
        Assert.Equal("SampleProgram.ControlSystem", report.ControlSystemType, "entry class");
        Assert.True(report.CrestronAssemblies.Contains("SimplSharpPro"), "references SimplSharpPro by name");
        Assert.True(report.FullySupported, "fully supported:\n" + report);
    }

    [Test]
    public static void Sample_program_runs_and_answers_panel_presses()
    {
        using var p = NewProcessor();
        p.LoadProgram(1, Paths.SampleDll);
        var slot = p.Slot(1);
        Assert.Equal(SlotState.Running, slot.State, "slot state (" + slot.LastError + ")");

        var panel = slot.FindDevice(0x03);
        Assert.True(panel != null, "panel IPID 03 registered");
        Assert.Equal("SampleProgram running", (string)panel!.GetFeedback(new JoinKey(SigKind.Serial, 10)), "startup text");

        panel.AttachConnection();
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        Assert.Eventually(() => (bool)panel.GetFeedback(new JoinKey(SigKind.Digital, 1)), "d1 toggled on");
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), false);
        panel.ReceiveInput(new JoinKey(SigKind.Digital, 1), true);
        Assert.Eventually(() => !(bool)panel.GetFeedback(new JoinKey(SigKind.Digital, 1)), "d1 toggled off");

        panel.ReceiveInput(new JoinKey(SigKind.Analog, 1), 1234);
        Assert.Eventually(() => (string)panel.GetFeedback(new JoinKey(SigKind.Serial, 1)) == "Level 1234", "analog echoed as text");

        panel.ReceiveInput(new JoinKey(SigKind.Serial, 1), "hello");
        Assert.Eventually(() => (string)panel.GetFeedback(new JoinKey(SigKind.Serial, 2)) == "HELLO", "serial upper-cased");

        Assert.Eventually(() => (ushort)panel.GetFeedback(new JoinKey(SigKind.Analog, 10)) >= 1, "heartbeat timer ticking", 2500);
    }

    [Test]
    public static void Console_command_registered_by_program_works()
    {
        using var p = NewProcessor();
        p.LoadProgram(1, Paths.SampleDll);
        var resp = p.Slot(1).RunConsoleCommand("sample abc");
        Assert.True(resp.StartsWith("sample ok") && resp.EndsWith("args=abc"), "console response: " + resp);
    }

    [Test]
    public static void Two_slots_run_separately_and_link_over_eisc()
    {
        using var p = NewProcessor();
        p.LoadProgram(1, Paths.SampleDll);
        p.LoadProgram(2, Paths.SampleDll);
        var a = p.Slot(1).FindDevice(0x03)!;
        var b = p.Slot(2).FindDevice(0x03)!;
        Assert.True(a != b, "each slot has its own panel");

        // d10 on slot 1's panel -> EISC 10 -> slot 2's EISC output d1 -> slot 2 panel feedback d10
        a.ReceiveInput(new JoinKey(SigKind.Digital, 10), true);
        Assert.Eventually(() => (bool)b.GetFeedback(new JoinKey(SigKind.Digital, 10)), "slot 2 panel sees slot 1 press");
        Assert.True(!(bool)a.GetFeedback(new JoinKey(SigKind.Digital, 1)), "slot 1 state untouched by slot 2");
    }

    [Test]
    public static void Stop_and_reload_unloads_cleanly()
    {
        using var p = NewProcessor();
        p.LoadProgram(1, Paths.SampleDll);
        p.Slot(1).Stop();
        Assert.Equal(SlotState.Stopped, p.Slot(1).State, "stopped");
        Assert.True(p.RecentLog(1).Any(l => l.Message.Contains("SampleProgram stopping")), "program saw Stopping event");
        p.LoadProgram(1, Paths.SampleDll);
        Assert.Equal(SlotState.Running, p.Slot(1).State, "running again");
    }

    [Test]
    public static void Framework_libraries_find_code_access_security_types()
    {
        // Programs ship .NET Framework libraries (Newtonsoft.Json's net45 build) that create a ReflectionPermission and
        // call Demand(). On .NET 8 mscorlib forwards that type to System.Security.Permissions, which OpenVP must supply.
        var t = Type.GetType("System.Security.Permissions.ReflectionPermission, mscorlib", throwOnError: false);
        Assert.True(t != null, "ReflectionPermission resolves through mscorlib");
        var flag = Enum.Parse(Type.GetType("System.Security.Permissions.ReflectionPermissionFlag, mscorlib", throwOnError: true)!, "MemberAccess");
        var permission = Activator.CreateInstance(t!, flag)!;
        t!.GetMethod("Demand")!.Invoke(permission, null);
    }

    [Test]
    public static void Debugger_names_of_device_joins_parse_with_and_without_a_smart_object()
    {
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TryParse("IPID03.out.d11", out var ip, out var input, out var key) && ip == 3 && input && key == new JoinKey(SigKind.Digital, 11), "a plain press");
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TryParse("IPID1F.in.so2.s1", out ip, out input, out key) && ip == 0x1F && !input && key == new JoinKey(SigKind.Serial, 1, 2), "smart-object feedback");
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TryParse("ipid05.OUT.SO12.a4", out ip, out input, out key) && ip == 5 && input && key == new JoinKey(SigKind.Analog, 4, 12), "any case");
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TryParse("IPID41.out.c04.d1", out ip, out input, out key) && ip == 0x41 && input
            && key == new JoinKey(SigKind.Digital, 1) { Component = "c04" }, "a component join (an NVX's HDMI input)");
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TryParse("IPID41.in.C12.c1.x3e8.s5", out _, out _, out key) && key == new JoinKey(SigKind.Serial, 5) { Component = "c12.c01.x3E8" }, "nested, written the canonical way");
        foreach (var bad in new[] { "IPID03.out.so0.d1", "IPID03.out.y2.d1", "IPID03.out.c100.d1", "IPID03.out.so2.c04.d1", "IPID03.up.d1", "IPID03.out.d0", "IPID03.out.q1", "IPIDZZ.out.d1", "IPID03.out.so2.d1.x", "toggle_press" })
            Assert.True(!OpenVP.SimplSharpHost.DeviceSignals.TryParse(bad, out _, out _, out _), "rejects " + bad);
    }
}
