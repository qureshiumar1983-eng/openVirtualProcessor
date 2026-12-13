using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DM.Streaming;
using Crestron.SimplSharpPro.UI;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace OpenVP.Tests;

/// <summary>SIMPL# device APIs: registration results, smart objects, DM-NVX endpoints, IR ports and COM port settings.</summary>
public static class ShimDeviceTests
{
    private sealed class TestSystem : CrestronControlSystem { }

    /// <summary>Runs the shim as slot 1 of a fresh processor; <see cref="Flush"/> waits for events posted to the slot's thread.</summary>
    private sealed class AsSlot : IDisposable
    {
        public readonly Processor Proc = new(Paths.TempData());
        public ProgramSlot Slot => Proc.Slot(1);
        public readonly CrestronControlSystem Cs;
        public AsSlot() { OpenVPBridge.Slot = Slot; OpenVPBridge.Callbacks = null; Cs = new TestSystem(); }
        public void Flush() { Slot.Dispatcher.Invoke(() => { }); Slot.Dispatcher.Invoke(() => { }); }
        public bool Logged(string text) => Proc.RecentLog(1).Any(l => l.Message.Contains(text));
        public void Dispose() { OpenVPBridge.Slot = null; Proc.Dispose(); }
    }

    [Test]
    public static void Enum_values_match_compiled_programs()
    {
        // Programs compare with the numbers compiled into them, so these must not change.
        Assert.Equal(2, (int)eDeviceRegistrationUnRegistrationResponse.Success, "Register() success");
        Assert.Equal(256, (int)ComPort.eComBaudRates.ComspecBaudRate9600, "9600 baud");
        Assert.Equal(1024, (int)ComPort.eComBaudRates.ComspecBaudRate19200, "19200 baud");
        Assert.Equal(65536, (int)ComPort.eComBaudRates.ComspecBaudRate115200, "115200 baud");
        Assert.Equal(3, (int)eSfpVideoSourceTypes.Stream, "stream source");
        Assert.Equal(1, (int)eDeviceMode.Transmitter, "transmitter");
        Assert.Equal(0, (int)eDeviceMode.Receiver, "receiver");
    }

    [Test]
    public static void Smart_objects_carry_their_id_both_ways()
    {
        using var s = new AsSlot();
        var panel = new Tsw1070(0x03, s.Cs);
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, panel.Register(), "panel registers");
        Assert.Equal(eDeviceRegistrationUnRegistrationFailureReason.NoFailure, panel.RegistrationFailureReason, "no failure reason");
        var dev = s.Slot.FindDevice(0x03)!;

        var so = panel.SmartObjects[7];
        Assert.Equal(7u, so.ID, "made on first use");
        Assert.True(ReferenceEquals(so, panel.SmartObjects[7]), "the same object every time");
        so.BooleanInput[2].BoolValue = true;
        so.StringInput[1].StringValue = "Camera 1";
        Assert.Equal(true, dev.GetFeedback(new JoinKey(SigKind.Digital, 2, 7)), "smart object feedback goes to the panel tagged with its ID");
        Assert.Equal("Camera 1", dev.GetFeedback(new JoinKey(SigKind.Serial, 1, 7)), "serial too");
        Assert.Equal(false, dev.GetFeedback(new JoinKey(SigKind.Digital, 2)), "not the panel's own join");

        SmartObjectEventArgs? got = null; GenericBase? from = null; var plain = 0;
        so.SigChange += (d, a) => { from = d; got = a; };
        panel.SigChange += (_, _) => plain++;
        dev.ReceiveInput(new JoinKey(SigKind.Digital, 5, 7), true);
        dev.ReceiveInput(new JoinKey(SigKind.Analog, 3, 9), (ushort)42); // another object, nobody listening
        s.Flush();
        Assert.True(got != null, "the smart object's SigChange fired");
        Assert.Equal(7u, got!.SmartObjectArgs.ID, "with the object");
        Assert.Equal(5u, got.Sig.Number, "and the join");
        Assert.Equal(eSigType.Bool, got.Sig.Type, "a digital");
        Assert.True(got.Sig.BoolValue, "pressed");
        Assert.True(ReferenceEquals(from, panel), "sent by the panel");
        Assert.Equal(0, plain, "the panel's own SigChange didn't fire");
        Assert.Equal((ushort)42, panel.SmartObjects[9].UShortOutput[3].UShortValue, "an object nobody listened to still has the value");
    }

    [Test]
    public static void Nvx_endpoints_are_simulated_and_route_streams()
    {
        using var s = new AsSlot();
        var tx = new DmNvxE30(0x11, s.Cs) { Description = "tx-pc" };
        var rx = new DmNvxD30(0x21, s.Cs);
        var both = new DmNvx360(0x22, s.Cs);
        var online = new List<string>(); var events = 0;
        var onlineDuringSetup = true;
        // A program registers in its setup, on the slot's thread; the endpoints come online once that returns.
        s.Slot.Dispatcher.Invoke(() =>
        {
            foreach (var d in new Dm100xStrBase[] { tx, rx, both })
            {
                d.OnlineStatusChange += (dev, a) => { if (a.DeviceOnLine) online.Add(((Dm100xStrBase)dev).Model); };
                Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, d.Register(), d.Model + " registers");
            }
            Thread.Sleep(50); // time for a post to run if it weren't queued behind the setup
            onlineDuringSetup = tx.IsOnline;
        });
        rx.BaseEvent += (_, _) => events++;
        Assert.Equal("DM-NVX-E30", s.Slot.FindDevice(0x11)!.Type, "in the IP table");
        Assert.Equal("tx-pc", s.Slot.FindDevice(0x11)!.Description, "with the program's description");
        Assert.True(!onlineDuringSetup, "online only after the program's setup");
        s.Flush();
        Assert.True(tx.IsOnline && rx.IsOnline && both.IsOnline, "all online");
        Assert.Equal(3, online.Count, "OnlineStatusChange for each");
        Assert.Equal("127.0.0.1", tx.ConnectedIpList.Single().DeviceIpAddress, "ConnectedIpList: a simulated endpoint is connected from this machine");
        Assert.Equal(0x11u, tx.ConnectedIpList[0].DeviceIpId, "with its IP ID");
        Crestron.SimplSharpPro.DM.Cards.DmcStrControl strControl = rx.Control; // programs compile multicast against the base class
        strControl.MulticastAddress.StringValue = "239.8.0.2";
        Assert.Equal("239.8.0.2", strControl.MulticastAddressFeedback.StringValue, "multicast address through DmcStrControl");
        Assert.True(new Tsw1070(0x05, s.Cs).ConnectedIpList.Count == 0, "nothing connected to an unregistered device");
        Crestron.SimplSharp.ErrorLog.Error("Audio source 4: slot 4 is taken");
        Crestron.SimplSharp.CrestronConsole.PrintLine("plain console line");
        Assert.True(s.Proc.RecentLog(1).Where(l => l.Message.Contains("slot 4 is taken") || l.Message.Contains("plain console line")).Count(l => l.FromProgram) == 2, "lines the program writes are marked as the program's");
        Assert.True(s.Proc.RecentLog(1).Where(l => l.Message.Contains("registered: simulated")).All(l => !l.FromProgram), "OpenVP's own lines are not");

        var url = tx.Control.ServerUrlFeedback.StringValue;
        Assert.True(url.StartsWith("rtsp://"), "a transmitter reports its stream: " + url);
        Assert.Equal("", rx.Control.ServerUrlFeedback.StringValue, "a receiver shows nothing yet");
        rx.Control.ServerUrl.StringValue = url;
        Assert.Equal(url, rx.Control.ServerUrlFeedback.StringValue, "the receiver takes the stream");
        rx.Control.VideoSource = eSfpVideoSourceTypes.Stream;
        Assert.Equal(eSfpVideoSourceTypes.Stream, rx.Control.VideoSourceFeedback, "video source");
        s.Flush();
        Assert.True(events >= 1, "feedback changes raise BaseEvent");
        Assert.Equal(url, s.Slot.FindDevice(0x21)!.GetInput(new JoinKey(SigKind.Serial, 1)), "the IP table shows the reported stream");

        rx.Control.DeviceMode = eDeviceMode.Transmitter;
        Assert.Equal(eDeviceMode.Receiver, rx.Control.DeviceModeFeedback, "a D30 stays a receiver");
        both.Control.DeviceMode = eDeviceMode.Receiver;
        Assert.Equal(eDeviceMode.Receiver, both.Control.DeviceModeFeedback, "a 360 becomes a receiver");
        Assert.Equal("", both.Control.ServerUrlFeedback.StringValue, "and stops reporting its own stream");
        both.Control.DeviceMode = eDeviceMode.Transmitter;
        Assert.True(both.Control.ServerUrlFeedback.StringValue.StartsWith("rtsp://"), "back to transmitter");

        Assert.Equal(1, rx.NumberOfComPorts, "one COM port");
        var port = rx.ComPorts[1];
        port.SetComPortSpec(ComPort.eComBaudRates.ComspecBaudRate9600, ComPort.eComDataBits.ComspecDataBits8, ComPort.eComParityType.ComspecParityNone,
            ComPort.eComStopBits.ComspecStopBits1, ComPort.eComProtocolType.ComspecProtocolRS232, ComPort.eComHardwareHandshakeType.ComspecHardwareHandshakeNone,
            ComPort.eComSoftwareHandshakeType.ComspecSoftwareHandshakeNone, false);
        Assert.True(s.Logged("set to 9600 8N1 RS-232"), "the settings are logged with the real baud rate");
        port.Send("ka 01 01\r");
        var channel = s.Slot.Io.Ports.Find("IP-ID-21/COM-01");
        Assert.True(channel != null && channel.Traffic.Since().Any(t => t.Text == "ka 01 01\r"), "the endpoint's COM port carries the text");
        string? rxText = null;
        port.SerialDataReceived += (_, a) => rxText = a.SerialData;
        channel!.ToProgramRx("a 01 OK01x", "test");
        s.Flush();
        Assert.Equal("a 01 OK01x", rxText, "and delivers what comes back");

        var dup = new DmNvxE30(0x21, s.Cs);
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Failure, dup.Register(), "an IP ID in use is refused");
        Assert.Equal(eDeviceRegistrationUnRegistrationFailureReason.Failure, dup.RegistrationFailureReason, "with a reason");
        rx.UnRegister();
        Assert.True(s.Slot.FindDevice(0x21) == null, "unregistering removes it from the IP table");
    }

    [Test]
    public static void Ir_ports_log_commands_and_read_text_drivers()
    {
        using var s = new AsSlot();
        Assert.True(s.Cs.SupportsIROut && s.Cs.NumberOfIROutputPorts == 8, "eight virtual IR ports");
        var ir = s.Cs.IROutputPorts[1];
        Assert.True(ReferenceEquals(ir, s.Cs.IROutputPorts[1]), "the same port every time");
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, ir.Register(), "registers");

        var user = Path.Combine(s.Slot.Directory, "user");
        Directory.CreateDirectory(user);
        File.WriteAllText(Path.Combine(user, "box.ir"), "# a text driver\nCH+\nCH-=0x20\nGUIDE\n");
        File.WriteAllBytes(Path.Combine(user, "real.ir"), new byte[] { 0x01, 0x00, 0x43, 0x48, 0x2B, 0x00 });

        var text = ir.LoadIRDriver("/user/box.ir");
        Assert.True(text != 0, "loaded from the slot's User folder");
        Assert.True(ir.IsIRCommandAvailable(text, "CH+") && ir.IsIRCommandAvailable(text, "GUIDE"), "its commands are available");
        Assert.True(!ir.IsIRCommandAvailable(text, "MENU"), "others aren't");
        Assert.True(ir.AvailableIRCmds(text).SequenceEqual(new[] { "CH+", "CH-", "GUIDE" }), "listed: " + string.Join(",", ir.AvailableIRCmds(text)));

        var binary = ir.LoadIRDriver("\\USER\\real.ir");
        Assert.True(binary != 0 && binary != text, "a second driver");
        Assert.True(ir.IsIRCommandAvailable(binary, "ANYTHING"), "a binary .ir accepts any command");
        Assert.Equal(0, ir.AvailableIRCmds(binary).Length, "but lists none");
        Assert.Equal(0u, ir.LoadIRDriver("/user/missing.ir"), "a missing file gives 0");

        ir.PressAndRelease("CH+", 200);
        Assert.True(s.Logged("IR port 1: 'CH+' pressed for 200 ms"), "the command is logged");
        ir.UnloadIRDriver(text);
        Assert.True(!ir.IsIRCommandAvailable(text, "CH+"), "unloaded");
    }
}
