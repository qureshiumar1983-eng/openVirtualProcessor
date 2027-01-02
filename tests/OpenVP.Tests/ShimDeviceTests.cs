using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DM.Cards;
using Crestron.SimplSharpPro.DM.Streaming;
using Crestron.SimplSharpPro.UI;
using OpenVP.Core;
using OpenVP.Panels;
using OpenVP.SimplSharp;
using OpenVP.SimplSharpHost;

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
        // As the processor sent them to OpenVP's CIP device probe signed on as a DM-NVX-360.
        Assert.Equal(11, (int)eSfpVideoSourceTypes.Usbc1, "USB-C 1 video");
        Assert.Equal(12, (int)eSfpVideoSourceTypes.Usbc2, "USB-C 2 video");
        var audio = new (DmNvxControl.eAudioSource v, int n)[]
        {
            (DmNvxControl.eAudioSource.Automatic, 0), (DmNvxControl.eAudioSource.Input1, 1), (DmNvxControl.eAudioSource.Input2, 2),
            (DmNvxControl.eAudioSource.AnalogAudio, 3), (DmNvxControl.eAudioSource.PrimaryStreamAudio, 4), (DmNvxControl.eAudioSource.SecondaryStreamAudio, 5),
            (DmNvxControl.eAudioSource.DanteAes67Audio, 6), (DmNvxControl.eAudioSource.Bts, 7), (DmNvxControl.eAudioSource.Usbc1, 11),
            (DmNvxControl.eAudioSource.Usbc2, 12), (DmNvxControl.eAudioSource.eArc, 21)
        };
        foreach (var (v, n) in audio) Assert.Equal(n, (int)v, "NVX audio source " + v);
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
        Assert.Equal("239.8.0.2", s.Slot.FindDevice(0x21)!.GetFeedback(new JoinKey(SigKind.Serial, 4)), "sent on serial 4, as the processor sends it");
        Assert.Equal("239.8.0.2", s.Slot.FindDevice(0x21)!.GetInput(new JoinKey(SigKind.Serial, 4)), "and reported on serial 4");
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
        Assert.Equal((object)(ushort)3, s.Slot.FindDevice(0x21)!.GetFeedback(new JoinKey(SigKind.Analog, 51)), "sent on analog 51");
        Assert.Equal(eSfpVideoSourceTypes.Stream, rx.Control.ActiveVideoSourceFeedback, "the active source (analog 52) follows");
        s.Flush();
        Assert.True(events >= 1, "feedback changes raise BaseEvent");
        Assert.Equal(url, s.Slot.FindDevice(0x21)!.GetInput(new JoinKey(SigKind.Serial, 1)), "the IP table shows the reported stream");

        rx.Control.DeviceMode = eDeviceMode.Transmitter;
        Assert.Equal(eDeviceMode.Receiver, rx.Control.DeviceModeFeedback, "a D30 stays a receiver");
        both.Control.DeviceMode = eDeviceMode.Receiver;
        Assert.Equal(eDeviceMode.Receiver, both.Control.DeviceModeFeedback, "a 360 becomes a receiver");
        Assert.Equal((object)(ushort)0, s.Slot.FindDevice(0x22)!.GetFeedback(new JoinKey(SigKind.Analog, 1)), "device mode on analog 1");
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
    public static void Hd_md_matrix_switchers_route_and_report()
    {
        using var s = new AsSlot();
        Crestron.SimplSharpPro.DM.HdMdNxM4kzE hd = new Crestron.SimplSharpPro.DM.HdMd8x84kzE(0x0A, s.Cs);
        Crestron.SimplSharpPro.DM.Switch sw = hd;
        var outputs = new List<(uint, int)>(); var inputs = new List<(uint, int)>(); var system = new List<(int, uint)>();
        sw.DMOutputChange += (_, a) => outputs.Add((a.Number, a.EventId));
        sw.DMInputChange += (_, a) => inputs.Add((a.Number, a.EventId));
        sw.DMSystemChange += (_, a) => system.Add((a.EventId, a.Index));
        s.Slot.Dispatcher.Invoke(() => Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, sw.Register(), "registers"));
        s.Flush();
        var dev = s.Slot.FindDevice(0x0A)!;
        Assert.Equal("HD-MD8X8-4KZ-E", dev.Type, "in the IP table");
        Assert.True(sw.IsOnline, "online");
        Assert.True(sw.NumberOfInputs == 8 && sw.NumberOfOutputs == 8 && sw.Inputs.Count == 8 && sw.Outputs.Count == 8, "8x8");
        Assert.True(ReferenceEquals(hd.HdmiInputs[3], sw.Inputs[3]) && ReferenceEquals(hd.HdmiOutputs[2], sw.Outputs[2]), "HdmiInputs are the same inputs");
        Assert.True(sw.Outputs[1].VideoOutFeedback == null, "nothing routed at first");

        sw.Outputs[1].VideoOut = sw.Inputs[3];
        Assert.True(ReferenceEquals(sw.Inputs[3], sw.Outputs[1].VideoOutFeedback), "the route is reported back");
        Assert.True(ReferenceEquals(sw.Inputs[3], sw.Outputs[1].VideoOut), "VideoOut reads what was asked");
        s.Flush();
        Assert.True(system.Contains((Crestron.SimplSharpPro.DM.DMSystemEventIds.VideoOutFeedbackEventId, 1u)), "DMSystemChange with the output, as the processor raises it: " + string.Join(",", system));
        Assert.True(outputs.Count == 0, "and no DMOutputChange");
        Assert.Equal((ushort)3, dev.GetInput(new JoinKey(SigKind.Analog, 1)), "the IP table shows the route");
        sw.Outputs[1].VideoOut = null;
        Assert.True(sw.Outputs[1].VideoOutFeedback == null, "null clears the route");
        var other = new Crestron.SimplSharpPro.DM.HdMd4x44kzE(0x0B, s.Cs);
        sw.Outputs[2].VideoOut = other.Inputs[1];
        Assert.True(sw.Outputs[2].VideoOutFeedback == null && s.Logged("belongs to another switcher"), "another switcher's input is refused");

        sw.Inputs[2].Name.StringValue = "Laptop"; s.Flush();
        Assert.Equal("Laptop", sw.Inputs[2].NameFeedback.StringValue, "the name is kept");
        dev.ReceiveInput(new JoinKey(SigKind.Digital, 2) { Component = "c01.c04" }, true); // plug a source in from the IP table
        dev.ReceiveInput(new JoinKey(SigKind.Analog, 7), (ushort)2); // a front-panel switch
        s.Flush();
        Assert.True(hd.HdmiInputs[4].HdmiInputPort.SyncDetectedFeedback.BoolValue && inputs.Contains((4, 14)), "a source on input 4, with DMInputChange: " + string.Join(",", inputs));
        Assert.Equal(2u, sw.Outputs[7].VideoOutFeedback!.Number, "a route set in the IP table is reported");
        Assert.True(system.Contains((186, 7u)), "with its event");

        var small = new Crestron.SimplSharpPro.DM.HdMd8x44kzE(0x0C, s.Cs);
        Assert.True(small.Inputs.Count == 8 && small.Outputs.Count == 4 && small.AuxiliaryOutputs.Count == 2, "HD-MD8X4");
        Assert.True(new Crestron.SimplSharpPro.DM.HdMd4x24kzE(0x0D, s.Cs).Outputs.Count == 2, "HD-MD4X2");
        sw.UnRegister();
        Assert.True(s.Slot.FindDevice(0x0A) == null, "unregistering removes it");
    }

    [Test]
    public static void Dm_frames_route_video_audio_and_usb()
    {
        using var s = new AsSlot();
        var sw = new Crestron.SimplSharpPro.DM.DmMd8x8Cpu3(0x0A, s.Cs);
        var outputs = new List<(uint, int)>(); var inputs = new List<(uint, int)>(); var system = new List<int>();
        sw.DMOutputChange += (_, a) => outputs.Add((a.Number, a.EventId));
        sw.DMInputChange += (_, a) => inputs.Add((a.Number, a.EventId));
        sw.DMSystemChange += (_, a) => system.Add(a.EventId);
        s.Slot.Dispatcher.Invoke(() => Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, sw.Register(), "registers"));
        s.Flush();
        var dev = s.Slot.FindDevice(0x0A)!;
        sw.Outputs[1].VideoOut = sw.Inputs[3]; s.Flush();
        Assert.Equal((ushort)3, dev.GetFeedback(new JoinKey(SigKind.Analog, 11)), "video route on a11");
        Assert.True(ReferenceEquals(sw.Inputs[3], sw.Outputs[1].VideoOutFeedback) && ReferenceEquals(sw.Inputs[3], sw.Outputs[1].AudioOutFeedback), "audio follows video");
        sw.VideoEnter.BoolValue = true; // accepted, nothing more to do
        Assert.True(outputs.Contains((1, 12)) && outputs.Contains((1, 10)), "DMOutputChange for both: " + string.Join(",", outputs));

        sw.EnableAudioBreakaway.BoolValue = true; s.Flush();
        Assert.True(sw.EnableAudioBreakawayFeedback.BoolValue && system.Contains(4), "breakaway on");
        sw.Outputs[1].VideoOut = sw.Inputs[5];
        Assert.True(sw.Outputs[1].VideoOutFeedback?.Number == 5 && sw.Outputs[1].AudioOutFeedback?.Number == 3, "audio stays with breakaway on");
        sw.Outputs[1].AudioOut = sw.Inputs[6];
        Assert.Equal(6u, sw.Outputs[1].AudioOutFeedback!.Number, "audio routed on its own");
        sw.Inputs[2].USBRoutedTo = sw.Outputs[8]; s.Flush();
        Assert.Equal((ushort)24, dev.GetFeedback(new JoinKey(SigKind.Analog, 69)), "an output as a USB route is 16 + its number");
        Assert.True(ReferenceEquals(sw.Outputs[8], sw.Inputs[2].USBRoutedToFeedback) && inputs.Contains((2, 8)), "USB route of an input");

        Assert.True(!sw.Inputs[4].VideoDetectedFeedback.BoolValue, "no source at first");
        dev.ReceiveInput(new JoinKey(SigKind.Digital, 4), true);
        dev.ReceiveInput(new JoinKey(SigKind.Analog, 17), (ushort)2); // a front-panel switch
        s.Flush();
        Assert.True(sw.Inputs[4].VideoDetectedFeedback.BoolValue && inputs.Contains((4, 9)), "a source set in the IP table is detected");
        Assert.True(sw.Outputs[7].VideoOutFeedback!.Number == 2 && outputs.Contains((7, 12)), "a route set in the IP table is reported");

        var big = new Crestron.SimplSharpPro.DM.DmMd32x32(0x0C, s.Cs); big.Register(); s.Flush();
        big.Outputs[32].VideoOut = big.Inputs[31]; big.Inputs[32].USBRoutedTo = big.Outputs[32];
        Assert.True(big.Outputs[32].VideoOutFeedback!.Number == 31 && big.Inputs[32].USBRoutedToFeedback is Crestron.SimplSharpPro.DM.DMOutput { Number: 32 }, "32x32");
        Assert.True(new Crestron.SimplSharpPro.DM.DmMd16x16(0x0D, s.Cs).Outputs.Count == 16, "16x16");
    }

    [Test]
    public static void A_window_processor_and_endpoints_set_their_sources()
    {
        using var s = new AsSlot();
        var wp = new Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C(0x0A, s.Cs);
        wp.Register(); s.Flush();
        var w = wp.HdWpWindowLayout;
        w.SetVideoSource(2, Crestron.SimplSharpPro.DM.WindowLayout.eVideoSourceType.Input3); s.Flush();
        Assert.Equal((ushort)3, s.Slot.FindDevice(0x0A)!.GetFeedback(new JoinKey(SigKind.Analog, 12) { Component = "c01" }), "window 2 is c01.a12");
        Assert.Equal(Crestron.SimplSharpPro.DM.WindowLayout.eVideoSourceType.Input3, w.VideoSourceFeedback[2], "reported");
        Assert.Equal(Crestron.SimplSharpPro.DM.WindowLayout.eVideoSourceType.Input3, w.GetVideoSource(2), "GetVideoSource");
        Assert.Equal(1, wp.ComPorts.Count, "its COM port");

        var sw = new Crestron.SimplSharpPro.DM.DmMd8x8Cpu3(0x0B, s.Cs);
        var rx = new Crestron.SimplSharpPro.DM.Endpoints.Receivers.DmRmc4kzScalerC(0x0C, sw.Outputs[2]);
        var tx = new Crestron.SimplSharpPro.DM.Endpoints.Transmitters.DmTx4kz302C(sw.Inputs[3]);
        s.Slot.Dispatcher.Invoke(() => { sw.Register(); rx.Register(); tx.Register(); }); s.Flush();
        Assert.True(rx.IsOnline && tx.IsOnline && sw.Outputs[2].EndpointOnlineFeedback, "online, and the output sees its receiver");
        Assert.True(ReferenceEquals(rx.DMOutput, sw.Outputs[2]) && ReferenceEquals(tx.DMInput, sw.Inputs[3]), "their ports");
        tx.VideoSource = Crestron.SimplSharpPro.DeviceSupport.eX02VideoSourceType.Hdmi2; s.Flush();
        Assert.Equal(Crestron.SimplSharpPro.DeviceSupport.eX02VideoSourceType.Hdmi2, tx.VideoSourceFeedback, "a transmitter without an IP ID still answers");
        Assert.True(rx.IROutputPorts.Count == 2 && rx.NumberOfIROutputPorts == 2 && rx.RelayPorts.Count == 2, "the receiver's ports");
        rx.RelayPorts[2].Close(); s.Flush(); Assert.True(rx.RelayPorts[2].State, "relay closed");
        rx.RelayPorts[2].Open(); s.Flush(); Assert.True(!rx.RelayPorts[2].State, "relay open");
        Assert.Equal(1, new Crestron.SimplSharpPro.DM.AirMedia.Am3200(0x0E, s.Cs).ComPorts.Count, "an AM-3200 has a COM port");
    }

    [Test]
    public static void Dm_receivers_bring_their_ports()
    {
        using var s = new AsSlot();
        var sw = new Crestron.SimplSharpPro.DM.DmMd8x8(0x0A, s.Cs);
        var standalone = new Crestron.SimplSharpPro.DM.Endpoints.Receivers.DmRmcScalerC(0x31, s.Cs);
        var onOutput = new Crestron.SimplSharpPro.DM.Endpoints.Receivers.DmRmcScalerC(sw.Outputs[3]);
        s.Slot.Dispatcher.Invoke(() =>
        {
            Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, sw.Register(), "switcher registers");
            Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, standalone.Register(), "standalone receiver registers");
            Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, onOutput.Register(), "receiver on an output registers");
        });
        s.Flush();
        Assert.Equal("DM-RMC-SCALER-C", s.Slot.FindDevice(0x31)!.Type, "a standalone receiver is in the IP table");
        Assert.True(standalone.IsOnline && onOutput.IsOnline, "both online");
        Assert.True(sw.Outputs[3].EndpointOnlineFeedback, "the switcher output sees its endpoint");
        Assert.True(standalone.ComPorts[1].Registered, "its COM port is registered with it");
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.DeviceAlreadyRegistered, standalone.ComPorts[1].Register(), "registering it again says so");
        Assert.Equal(1, standalone.NumberOfIROutputPorts, "one IR port");
        onOutput.ComPorts[1].Send("PWR ON\r");
        var channel = s.Slot.Io.Ports.Find("DM-0A-OUT-03/COM-01");
        Assert.True(channel != null && channel.Traffic.Since().Any(t => t.Text == "PWR ON\r"), "the receiver's COM port on the output carries the text");
        Assert.True(s.Slot.Io.Ports.Find("IP-ID-31/COM-01") != null, "a standalone receiver's port is named by its IP ID");
        s.Slot.Dispatcher.Invoke(() => onOutput.UnRegister());
        s.Flush();
        Assert.True(!sw.Outputs[3].EndpointOnlineFeedback, "endpoint gone");
    }

    [Test]
    public static void Partition_sensor_is_simulated()
    {
        using var s = new AsSlot();
        var gls = new Crestron.SimplSharpPro.GeneralIO.GlsPartCn(0x97, s.Cs);
        var events = new List<int>();
        gls.BaseEvent += (_, a) => events.Add(a.EventId);
        s.Slot.Dispatcher.Invoke(() => Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, gls.Register(), "registers"));
        s.Flush();
        Assert.True(gls.IsOnline && gls.EnableFeedback.BoolValue, "online and enabled");
        Assert.True(gls.PartitionSensedFeedback.BoolValue && !gls.PartitionNotSensedFeedback.BoolValue, "starts with the partition closed");
        s.Slot.FindDevice(0x97)!.ReceiveInput(new JoinKey(SigKind.Digital, 1), false);
        s.Flush();
        Assert.True(!gls.PartitionSensedFeedback.BoolValue && gls.PartitionNotSensedFeedback.BoolValue, "opened from the IP table");
        Assert.True(events.Contains(Crestron.SimplSharpPro.GeneralIO.GlsPartCn.PartitionSensedFeedbackEventId)
            && events.Contains(Crestron.SimplSharpPro.GeneralIO.GlsPartCn.PartitionNotSensedFeedbackEventId), "BaseEvent for both");
        var start = gls.SensitivityFeedback.UShortValue;
        gls.IncreaseSensitivity();
        Assert.Equal((ushort)(start + 1), gls.SensitivityFeedback.UShortValue, "sensitivity up");
        gls.Sensitivity.UShortValue = 50;
        Assert.Equal((ushort)10, gls.SensitivityFeedback.UShortValue, "kept within 1-10");

        // A Cresnet ID that an IP device already uses still works, without a row in the IP table.
        new Tsw1070(0x05, s.Cs).Register();
        var shared = new Crestron.SimplSharpPro.GeneralIO.GlsPartCn(0x05, s.Cs);
        s.Slot.Dispatcher.Invoke(() => Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, shared.Register(), "registers on a shared ID"));
        s.Flush();
        Assert.True(shared.IsOnline && shared.PartitionSensedFeedback.BoolValue, "and works");
        Assert.True(s.Logged("without a row in the IP table"), "the log says why it isn't in the IP table");
    }

    [Test]
    public static void Nvx_hdmi_inputs_report_sync()
    {
        using var s = new AsSlot();
        DmNvx36x nvx = new DmNvx360(0x41, s.Cs);
        DmNvx35x n35 = new DmNvx350(0x42, s.Cs);
        Assert.True(nvx.HdmiIn.Count == 2 && n35.HdmiIn.Count == 2, "two HDMI inputs");
        Assert.Equal(1, new DmNvxE30(0x43, s.Cs).HdmiIn.Count, "an E30 has one");
        Assert.Equal(0, new DmNvxD30(0x44, s.Cs).HdmiIn.Count, "a D30 none");
        var events = new List<(int, uint)>();
        nvx.BaseEvent += (_, a) => events.Add((a.EventId, (uint)a.Index));
        s.Slot.Dispatcher.Invoke(() => nvx.Register());
        s.Flush();
        var dev = s.Slot.FindDevice(0x41)!;
        Crestron.SimplSharpPro.DeviceSupport.Hdmi hdmi1 = nvx.HdmiIn[1], hdmi2 = nvx.HdmiIn[2];
        Assert.True(!hdmi1.SyncDetectedFeedback.BoolValue && !hdmi2.SyncDetectedFeedback.BoolValue, "no source at first");
        Assert.True(dev.UsesComponents, "an NVX's IP table entry takes component joins");

        dev.ReceiveInput(new JoinKey(SigKind.Digital, 1) { Component = "c04" }, true); // HdmiIn[1] is component 04 (observed)
        s.Flush();
        Assert.True(hdmi1.SyncDetectedFeedback.BoolValue, "c04.d1 is HDMI 1's sync");
        Assert.True(!hdmi2.SyncDetectedFeedback.BoolValue, "not HDMI 2's");
        Assert.True(events.Contains((Dm100xStrBase.HdmiInputSyncEventId, 1u)), "BaseEvent with the input number");

        dev.ReceiveInput(new JoinKey(SigKind.Digital, 1) { Component = "c05" }, true); // HdmiIn[2]: c05 is a guess, not observed
        s.Flush();
        Assert.True(hdmi2.SyncDetectedFeedback.BoolValue, "c05.d1 is HDMI 2's sync");
        Assert.True(events.Contains((Dm100xStrBase.HdmiInputSyncEventId, 2u)), "BaseEvent for input 2");

        events.Clear();
        dev.ReceiveInput(new JoinKey(SigKind.Digital, 2), true); // OpenVP's old sync join for HDMI 2: now just a device join
        s.Flush();
        Assert.True(hdmi2.SyncDetectedFeedback.BoolValue && events.SequenceEqual([(Dm100xStrBase.FeedbackChangeEventId, 0u)]), "d2 raises the generic event: " + string.Join(",", events));
        Assert.True(OpenVP.SimplSharpHost.DeviceSignals.TrySet(s.Slot, "IPID41.out.c04.d1", false), "the debugger name sets it too");
        s.Flush();
        Assert.True(!hdmi1.SyncDetectedFeedback.BoolValue, "HDMI 1 lost sync");
    }

    [Test]
    public static void Nvx_control_members_use_the_observed_joins()
    {
        using var s = new AsSlot();
        var nvx = new DmNvx360(0x45, s.Cs);
        var events = new List<int>();
        nvx.BaseEvent += (_, a) => events.Add(a.EventId);
        s.Slot.Dispatcher.Invoke(() => nvx.Register());
        s.Flush();
        var dev = s.Slot.FindDevice(0x45)!;
        var sent = new List<(JoinKey, object)>();
        dev.FeedbackChanged += (_, k, v) => { lock (sent) sent.Add((k, v)); };
        var c = nvx.Control;
        JoinKey D(uint n) => new(SigKind.Digital, n);
        JoinKey A(uint n) => new(SigKind.Analog, n);
        JoinKey S(uint n) => new(SigKind.Serial, n);

        Assert.True(c.DeviceReadyFeedback.BoolValue, "a simulated endpoint is ready (d4)");
        Assert.True(c.StartFeedback.BoolValue && !c.StopFeedback.BoolValue, "a transmitter starts out streaming");
        c.Stop();
        Assert.True(sent.SequenceEqual([(D(2), (object)true), (D(2), false)]), "Stop() is a pulse on d2: " + string.Join(", ", sent));
        Assert.True(!c.StartFeedback.BoolValue && c.StopFeedback.BoolValue, "stopped (d1/d2 feedback)");
        sent.Clear();
        c.Start();
        Assert.True(sent.SequenceEqual([(D(1), (object)true), (D(1), false)]), "Start() is a pulse on d1");
        Assert.True(c.StartFeedback.BoolValue && !c.StopFeedback.BoolValue, "started");

        Assert.True(c.AudioUnmutedFeedback.BoolValue && !c.AudioMutedFeedback.BoolValue, "unmuted at first");
        sent.Clear();
        c.AudioMute();
        Assert.True(sent.SequenceEqual([(D(6), (object)true), (D(6), false)]), "AudioMute() is a pulse on d6");
        Assert.True(c.AudioMutedFeedback.BoolValue && !c.AudioUnmutedFeedback.BoolValue, "muted (d6/d7 feedback)");
        c.AudioUnmute();
        Assert.True(sent.Skip(2).SequenceEqual([(D(7), (object)true), (D(7), false)]), "AudioUnmute() is a pulse on d7");
        Assert.True(!c.AudioMutedFeedback.BoolValue && c.AudioUnmutedFeedback.BoolValue, "unmuted");

        c.Name.StringValue = "Lobby TX";
        Assert.Equal("Lobby TX", dev.GetFeedback(S(101)), "Name on s101");
        Assert.Equal("Lobby TX", c.NameFeedback.StringValue, "and reported back");

        c.AudioSource = DmNvxControl.eAudioSource.AnalogAudio;
        Assert.Equal((object)(ushort)3, dev.GetFeedback(A(61)), "AudioSource on a61");
        Assert.Equal(DmNvxControl.eAudioSource.AnalogAudio, c.AudioSource, "read back");
        Assert.Equal(DmNvxControl.eAudioSource.AnalogAudio, c.AudioSourceFeedback, "reported on a61");
        Assert.Equal(DmNvxControl.eAudioSource.AnalogAudio, c.ActiveAudioSourceFeedback, "active on a62");
        DmfXx4kSfpControl card = c;
        card.AudioSource = eSfpAudioSourceTypes.Analog;
        Assert.Equal((object)(ushort)2, dev.GetFeedback(A(61)), "the hidden base AudioSource uses a61 too");

        c.VideoSource = eSfpVideoSourceTypes.Usbc1;
        Assert.Equal((object)(ushort)11, dev.GetFeedback(A(51)), "VideoSource on a51");
        Assert.Equal(eSfpVideoSourceTypes.Usbc1, c.ActiveVideoSourceFeedback, "active video source on a52");

        s.Flush();
        events.Clear();
        dev.ReceiveInput(S(2), "Stream started");
        dev.ReceiveInput(A(1), (ushort)0);
        dev.ReceiveInput(A(51), (ushort)2);
        dev.ReceiveInput(S(4), "239.1.2.3");
        dev.ReceiveInput(S(1), "rtsp://elsewhere/live.sdp");
        s.Flush();
        Assert.Equal("Stream started", c.StatusTextFeedback.StringValue, "StatusTextFeedback on s2");
        Assert.True(events.SequenceEqual([Dm100xStrBase.FeedbackChangeEventId, Dm100xStrBase.DeviceModeChangeEventId, Dm100xStrBase.VideoSourceChangeEventId,
            Dm100xStrBase.StreamChangeEventId, Dm100xStrBase.StreamChangeEventId]), "BaseEvent IDs by join: " + string.Join(",", events));

        // Programs bind each member on the class the SDK declares it on.
        const BindingFlags Own = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        Assert.True(typeof(DmcStrControl).GetMethod("Start", Own) != null && typeof(DmcStrControl).GetProperty("StopFeedback", Own) != null, "Start/Stop on DmcStrControl");
        Assert.True(typeof(DmcStriControl).GetProperty("StatusTextFeedback", Own)?.PropertyType == typeof(StringOutputSig), "StatusTextFeedback on DmcStriControl");
        Assert.True(typeof(DmRmc100StrControl).GetMethod("AudioMute", Own) != null && typeof(DmRmc100StrControl).BaseType == typeof(DmcStriControl), "DmRmc100StrControl sits under DmcStriControl");
        Assert.True(typeof(DmfXx4kSfpControl).BaseType == typeof(DmRmc100StrControl) && typeof(DmfXx4kSfpControl).GetProperty("NameFeedback", Own) != null, "DmfXx4kSfpControl under it, with Name");
        Assert.True(typeof(DmfXx4kSfpControl).GetProperty("AudioSource", Own)?.PropertyType == typeof(eSfpAudioSourceTypes), "the card's AudioSource");
        Assert.True(typeof(DmNvxControl).GetProperty("AudioSource", Own)?.PropertyType == typeof(DmNvxControl.eAudioSource), "hidden by the NVX's own");
        Assert.True(typeof(DmNvxControl).GetProperty("DeviceReadyFeedback", Own) != null && typeof(DmNvxControl).GetProperty("ActiveVideoSourceFeedback", Own) != null, "and its feedback");
    }

    [Test]
    public static void A_real_nvx_signing_on_over_cip_takes_over_from_the_simulation()
    {
        using var s = new AsSlot();
        var nvx = new DmNvx360(0x51, s.Cs);
        var online = new List<bool>(); var events = new List<(int, uint)>();
        nvx.OnlineStatusChange += (_, a) => { lock (online) online.Add(a.DeviceOnLine); };
        nvx.BaseEvent += (_, a) => { lock (events) events.Add((a.EventId, (uint)a.Index)); };
        s.Slot.Dispatcher.Invoke(() => nvx.Register());
        s.Flush();
        var dev = s.Slot.FindDevice(0x51)!;
        Assert.True(nvx.IsOnline && dev.Connections.Single().Transport == "Simulated NVX", "simulated until a real one connects");

        using var server = new CipServer(s.Proc, 0, IPAddress.Loopback);
        server.Start();
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, server.Port);
        var net = client.GetStream();
        net.ReadTimeout = 3000;
        Read(net); // who are you
        net.Write(Cip.Frame(Cip.ConnectRequest, 0x00, 0x00, 0x00, 0x00, 0x00, 0x51, 0x40, 0xFF, 0xFF, 0xF1, 0x01));
        Assert.Equal(Cip.ConnectResponse, Read(net).type, "connect response");
        Assert.Eventually(() => dev.Connections.Count == 1 && dev.Connections[0].Transport == "CIP", "the simulation's connection left");
        s.Flush();
        Assert.True(nvx.IsOnline, "still online: the real device attached first");
        lock (online) Assert.True(online.SequenceEqual([true]), "no offline blip: " + string.Join(",", online));
        Assert.True(s.Logged("a real device connected"), "the log says so");

        // The program's request goes to the device; the simulation doesn't answer it any more.
        nvx.Control.VideoSource = eSfpVideoSourceTypes.Hdmi2;
        var got = false;
        for (var i = 0; i < 20 && !got; i++)
        {
            var (type, payload) = Read(net);
            got = Cip.Decode(type, payload, components: true).Any(j => j.key == new JoinKey(SigKind.Analog, 51) && j.value is (ushort)2);
        }
        Assert.True(got, "VideoSource went to the device as a51 = 2");
        Assert.Equal(eSfpVideoSourceTypes.Hdmi1, nvx.Control.VideoSourceFeedback, "nothing answers for the device");

        // The device's feedback, including a component join, drives the program.
        net.Write(Cip.Encode(new JoinKey(SigKind.Analog, 51), (ushort)2));
        net.Write(Cip.Encode(new JoinKey(SigKind.Digital, 1) { Component = "c04" }, true));
        Assert.Eventually(() => nvx.Control.VideoSourceFeedback == eSfpVideoSourceTypes.Hdmi2, "a51 feedback from the device");
        Assert.Eventually(() => nvx.HdmiIn[1].SyncDetectedFeedback.BoolValue, "c04.d1 from the device: HDMI 1 has sync");
        s.Flush();
        lock (events) Assert.True(events.Contains((Dm100xStrBase.HdmiInputSyncEventId, 1u)) && events.Contains((Dm100xStrBase.VideoSourceChangeEventId, 0u)), "BaseEvents for both");

        client.Close();
        Assert.Eventually(() => !nvx.IsOnline, "offline when the real device goes");
        s.Flush();
        lock (online) Assert.True(online.SequenceEqual([true, false]), "the program sees it go offline");
    }

    // ---- devices made from a map (MappedDevices.g.cs)

    [Test]
    public static void Every_mapped_device_registers_and_every_property_can_be_used()
    {
        uint id = 0x20;
        foreach (var type in new[] { typeof(Crestron.SimplSharpPro.DM.AirMedia.Am3200), typeof(Crestron.SimplSharpPro.DM.AirMedia.Am3100), typeof(Crestron.SimplSharpPro.AudioDistribution.DmNax8Zsa),
            typeof(Crestron.SimplSharpPro.UC.UcEngineFlexTeams), typeof(Crestron.SimplSharpPro.UC.UcEngineFlexZoom), typeof(Crestron.SimplSharpPro.DM.HdPs622),
            typeof(Crestron.SimplSharpPro.AudioDistribution.DmNax4Zsp), typeof(Crestron.SimplSharpPro.AudioDistribution.DmNaxAudIoCommercial), typeof(Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C),
            typeof(Crestron.SimplSharpPro.DM.Endpoints.Transmitters.DmTx4kz302C), typeof(Crestron.SimplSharpPro.DM.Endpoints.Receivers.DmRmc4kzScalerC), typeof(Crestron.SimplSharpPro.DM.Endpoints.Receivers.DmRmcScalerC),
            typeof(Crestron.SimplSharpPro.DM.HdMd4x24kzE), typeof(Crestron.SimplSharpPro.DM.HdMd4x44kzE), typeof(Crestron.SimplSharpPro.DM.HdMd8x44kzE), typeof(Crestron.SimplSharpPro.DM.HdMd8x84kzE) })
        {
            using var s = new AsSlot();
            var dev = (GenericDevice)Activator.CreateInstance(type, ++id, s.Cs)!;
            Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, dev.Register(), type.Name + " registers");
            s.Flush();
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            Walk(dev, type.Name, seen, 0);
            Assert.True(seen.Count > 5, $"{type.Name}: {seen.Count} parts");
            dev.UnRegister();
        }
    }

    private static void Walk(object at, string path, HashSet<object> seen, int depth)
    {
        if (depth > 6 || !seen.Add(at)) return;
        for (var t = at.GetType(); t != null && t.Namespace?.StartsWith("Crestron") == true; t = t.BaseType)
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                object? v;
                try { v = p.GetValue(at); } catch (TargetInvocationException e) { throw new Exception($"{path}.{p.Name}: {e.InnerException}"); }
                if (v is DevicePart) Walk(v, path + "." + p.Name, seen, depth + 1);
                else if (v is System.Collections.IEnumerable list and not string) { var n = 0; foreach (var x in list) if (x is DevicePart && ++n <= 2) Walk(x, $"{path}.{p.Name}[{n}]", seen, depth + 1); }
            }
    }

    [Test]
    public static void An_airmedia_uses_the_joins_a_processor_uses()
    {
        using var s = new AsSlot();
        var am = new Crestron.SimplSharpPro.DM.AirMedia.Am3200(0x20, s.Cs);
        var display = new List<int>(); var air = new List<int>(); var video = new List<int>();
        am.DisplayControl.DisplayControlChange += (_, a) => display.Add(a.EventId);
        am.AirMedia.AirMediaChange += (_, a) => air.Add(a.EventId);
        am.HdmiIn.StreamChange += (_, a) => video.Add(a.EventId);
        am.Register(); s.Flush();
        Assert.True(am.IsOnline, "online");
        var dev = s.Slot.FindDevice(0x20)!;

        am.DisplayControl.VideoOut = Crestron.SimplSharpPro.DM.AirMedia.AmX00DisplayControl.eAirMediaX00VideoSource.HDMI;
        s.Flush();
        Assert.Equal((ushort)2, dev.GetFeedback(new JoinKey(SigKind.Analog, 1) { Component = "c08" }), "VideoOut is c08.a1");
        Assert.Equal(Crestron.SimplSharpPro.DM.AirMedia.AmX00DisplayControl.eAirMediaX00VideoSource.HDMI, am.DisplayControl.VideoOutFeedback, "and is answered");
        Assert.True(display.Contains(3), "with its event: " + string.Join(",", display));

        am.AirMedia.CanvasEnable(); s.Flush();
        Assert.True(am.AirMedia.CanvasEnabledFeedback.BoolValue, "canvas enabled");
        Assert.True(air.Contains(289), "CanvasEnabledFeedback's event: " + string.Join(",", air));
        am.AirMedia.CanvasDisable(); s.Flush();
        Assert.True(!am.AirMedia.CanvasEnabledFeedback.BoolValue && am.AirMedia.CanvasDisabledFeedback.BoolValue, "and disabled");

        dev.ReceiveInput(new JoinKey(SigKind.Digital, 1) { Component = "c04" }, true); s.Flush();
        Assert.True(am.HdmiIn.SyncDetectedFeedback.BoolValue, "HDMI sync set in the IP table");
        Assert.True(video.Contains(14), "raises StreamChange 14: " + string.Join(",", video));
    }

    [Test]
    public static void A_nax_amplifier_runs_its_zones()
    {
        using var s = new AsSlot();
        var nax = new Crestron.SimplSharpPro.AudioDistribution.DmNax8Zsa(0x21, s.Cs);
        var zones = new List<(int id, bool five)>();
        Crestron.SimplSharpPro.AudioDistribution.Zone? first = null;
        nax.OnZoneChange += (_, a) => first ??= a.Zone;
        nax.Register(); s.Flush();
        s.Slot.FindDevice(0x21)!.ReceiveInput(new JoinKey(SigKind.Digital, 4) { Component = "c06.c05" }, true); s.Flush();
        var z5 = nax.Zones[5];
        Assert.True(first != null && ReferenceEquals(first, z5), "the event brings the zone even if the program never used Zones");
        z5.MuteOff(); s.Flush();
        nax.OnZoneChange += (_, a) => zones.Add((a.EventId, ReferenceEquals(a.Zone, z5)));
        Assert.Equal(8, nax.Zones.Count, "8 zones");
        var dev = s.Slot.FindDevice(0x21)!;
        z5.Volume.UShortValue = 30000; s.Flush();
        Assert.Equal((ushort)30000, dev.GetFeedback(new JoinKey(SigKind.Analog, 1) { Component = "c06.c05" }), "zone 5's volume, a zone the sweep didn't test, is c06.c05.a1");
        Assert.Equal((ushort)30000, z5.VolumeFeedback.UShortValue, "answered");
        Assert.True(zones.Contains((6, true)), "OnZoneChange 6 with the zone: " + string.Join(",", zones));
        z5.MuteOn(); s.Flush(); Assert.True(z5.MuteOnFeedback.BoolValue, "muted");
        z5.MuteOff(); s.Flush(); Assert.True(!z5.MuteOnFeedback.BoolValue, "unmuted");
        Assert.True(!nax.Zones[4].MuteOnFeedback.BoolValue && nax.Zones[4].VolumeFeedback.UShortValue == 0, "zone 4 untouched");
    }

    [Test]
    public static void An_occupancy_sensor_tells_who_is_there()
    {
        using var s = new AsSlot();
        var odt = new Crestron.SimplSharpPro.GeneralIO.CenOdtCPoe(0x23, s.Cs);
        var state = new List<int>(); var setup = new List<int>();
        odt.BaseEvent += (_, a) => state.Add(a.EventId);
        odt.CenOccupancySensorChange += (_, a) => setup.Add(a.EventId);
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, odt.Register(), "registers"); s.Flush();
        Assert.True(odt.IsOnline, "online");
        var dev = s.Slot.FindDevice(0x23)!;

        dev.ReceiveInput(new JoinKey(SigKind.Digital, 1), true); s.Flush();
        Assert.True(odt.OccupancyDetectedFeedback.BoolValue && state.Contains(1), "occupied in the IP table (d1) raises BaseEvent 1: " + string.Join(",", state));
        odt.ForceVacant(); s.Flush();
        Assert.True(!odt.OccupancyDetectedFeedback.BoolValue && odt.VacancyDetectedFeedback.BoolValue && state.Contains(3), "ForceVacant");
        odt.ForceOccupied(); s.Flush();
        Assert.True(odt.OccupancyDetectedFeedback.BoolValue && !odt.VacancyDetectedFeedback.BoolValue, "ForceOccupied");

        odt.AndWhenOccupied(); s.Flush();
        Assert.True(odt.AndWhenOccupiedFeedback.BoolValue && !odt.OrWhenOccupiedFeedback.BoolValue && setup.Contains(25), "both sensors needed: " + string.Join(",", setup));
        odt.OrWhenOccupied(); s.Flush();
        Assert.True(!odt.AndWhenOccupiedFeedback.BoolValue && odt.OrWhenOccupiedFeedback.BoolValue, "either sensor");

        odt.RemoteTimeout.UShortValue = 300; s.Flush();
        Assert.Equal((ushort)300, dev.GetFeedback(new JoinKey(SigKind.Analog, 1)), "timeout is a1");
        odt.PassiveInfraredSensorSensitivityInOccupiedState = Crestron.SimplSharpPro.GeneralIO.eSensitivityLevel.High; s.Flush();
        Assert.Equal(Crestron.SimplSharpPro.GeneralIO.eSensitivityLevel.High, odt.PassiveInfraredSensorSensitivityInOccupiedStateFeedback, "sensitivity answered");
    }

    [Test]
    public static void A_connected_display_turns_on_and_switches()
    {
        using var s = new AsSlot();
        var tv = new Crestron.SimplSharpPro.CrestronConnected.CrestronConnectedDisplayV2(0x24, s.Cs);
        var events = new List<int>();
        tv.BaseEvent += (_, a) => events.Add(a.EventId);
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, tv.Register(), "registers"); s.Flush();
        var dev = s.Slot.FindDevice(0x24)!;
        tv.Power.PowerOn(); s.Flush();
        Assert.True(tv.Power.PowerOnFeedback.BoolValue && !tv.Power.PowerOffFeedback.BoolValue, "on");
        tv.Power.PowerOff(); s.Flush();
        Assert.True(!tv.Power.PowerOnFeedback.BoolValue && tv.Power.PowerOffFeedback.BoolValue && events.Contains(3), "off: " + string.Join(",", events));
        tv.Video.Source.SourceSelect.UShortValue = 2; s.Flush();
        Assert.Equal((ushort)2, dev.GetFeedback(new JoinKey(SigKind.Analog, 2) { Component = "c02.c01" }), "source is c02.c01.a2");
        Assert.Equal((ushort)2, tv.Video.Source.SourceSelectFeedback.UShortValue, "source answered");
        tv.Audio.Volume.UShortValue = 20000; s.Flush();
        Assert.Equal((ushort)20000, tv.Audio.VolumeFeedback.UShortValue, "volume answered");
        tv.Audio.MuteOn(); s.Flush(); Assert.True(tv.Audio.MuteOnFeedback.BoolValue, "muted");
        tv.Audio.MuteOff(); s.Flush(); Assert.True(!tv.Audio.MuteOnFeedback.BoolValue, "unmuted");
    }

    [Test]
    public static void A_presentation_switcher_routes_as_a_processor_sees_it()
    {
        using var s = new AsSlot();
        var ps = new Crestron.SimplSharpPro.DM.HdPs622(0x25, s.Cs);
        Crestron.SimplSharpPro.DM.Switch sw = ps;
        var system = new List<(int, uint)>(); var inputs = new List<(uint, int)>(); var outputs = new List<(uint, int)>();
        sw.DMSystemChange += (_, a) => system.Add((a.EventId, a.Index));
        sw.DMInputChange += (_, a) => inputs.Add((a.Number, a.EventId));
        sw.DMOutputChange += (_, a) => outputs.Add((a.Number, a.EventId));
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, ps.Register(), "registers"); s.Flush();
        var dev = s.Slot.FindDevice(0x25)!;
        Assert.True(sw.NumberOfInputs == 8 && sw.NumberOfOutputs == 2 && sw.Inputs.Count == 8 && sw.Outputs.Count == 2, "8 inputs, 2 outputs");
        Assert.True(ReferenceEquals(sw.Inputs[7], ps.DmLiteInputs[1]) && ReferenceEquals(sw.Inputs[3], ps.HdmiInputs[3]), "DM Lite inputs are 7 and 8");
        Assert.True(ReferenceEquals(sw.Outputs[2], ps.HdmiDmLiteOutputs[2]) && ps.DmLiteInputs[2].Number == 8, "numbers");

        ps.HdmiDmLiteOutputs[1].VideoOut = ps.DmLiteInputs[1]; s.Flush();
        Assert.Equal((ushort)7, dev.GetFeedback(new JoinKey(SigKind.Analog, 1)), "the route is a1, input 7");
        Assert.True(ReferenceEquals(ps.DmLiteInputs[1], ps.HdmiDmLiteOutputs[1].VideoOutFeedback), "reported back");
        Assert.True(system.Contains((186, 1)), "DMSystemChange 186 for output 1: " + string.Join(",", system));
        ps.HdmiDmLiteOutputs[1].VideoOut = null; s.Flush();
        Assert.True(ps.HdmiDmLiteOutputs[1].VideoOutFeedback == null, "cleared");
        dev.ReceiveInput(new JoinKey(SigKind.Analog, 2), (ushort)3); s.Flush(); // the front panel
        Assert.True(ReferenceEquals(ps.HdmiInputs[3], sw.Outputs[2].VideoOutFeedback) && system.Contains((186, 2)), "a front-panel switch");

        var sync = ps.HdmiInputs[3].InputPort.SyncDetectedFeedback;
        dev.ReceiveInput(new JoinKey(SigKind.Digital, 2) { Component = "c01.c03" }, true); s.Flush();
        Assert.True(sync.BoolValue && inputs.Contains((3, 14)), "a source on input 3: " + string.Join(",", inputs));
        ps.HdmiDmLiteOutputs[1].AudioOut = ps.HdmiInputs[1];
        Assert.True(ps.HdmiDmLiteOutputs[1].AudioOutFeedback == null, "no audio route on this switcher, and no failure");
        ps.HdmiInputs[2].Name.StringValue = "Laptop"; s.Flush();
        Assert.Equal("Laptop", ps.HdmiInputs[2].NameFeedback.StringValue, "name kept");
        ps.AutoRouteOn(); s.Flush(); Assert.True(ps.AutoRouteOnFeedback.BoolValue && !ps.AutoRouteOffFeedback.BoolValue, "auto route on");
    }

    [Test]
    public static void A_flex_systems_extenders_get_their_reserved_joins()
    {
        using var s = new AsSlot();
        var flex = new Crestron.SimplSharpPro.UC.UcEngineFlexTeams(0x22, s.Cs);
        var audio = flex.ExtenderUcEngineTeamsAudioReservedSigs;
        audio.Use();
        var got = new List<string>();
        audio.DeviceExtenderSigChange += (x, a) => got.Add($"{ReferenceEquals(x, audio)}:{a.Sig.Number}:{a.Sig.UShortValue}");
        flex.Register(); s.Flush();
        var dev = s.Slot.FindDevice(0x22)!;
        audio.ConferenceMicVolume.UShortValue = 1234;
        Assert.Equal((ushort)1234, dev.GetFeedback(new JoinKey(SigKind.Analog, 17347)), "ConferenceMicVolume is a17347");
        dev.ReceiveInput(new JoinKey(SigKind.Analog, 17347), (ushort)77); s.Flush();
        Assert.Equal((ushort)77, audio.ConferenceMicVolumeFeedback.UShortValue, "feedback");
        Assert.True(got.Contains("True:17347:77"), "DeviceExtenderSigChange: " + string.Join(",", got));
    }

    [Test]
    public static void Switcher_event_numbers_are_the_sdks()
    {
        // Compiled programs have these built in.
        Assert.Equal(12, Crestron.SimplSharpPro.DM.DMOutputEventIds.VideoOutEventId, "video route");
        Assert.Equal(10, Crestron.SimplSharpPro.DM.DMOutputEventIds.AudioOutEventId, "audio route");
        Assert.Equal(9, Crestron.SimplSharpPro.DM.DMInputEventIds.VideoDetectedEventId, "video detected");
        Assert.Equal(4, Crestron.SimplSharpPro.DM.DMSystemEventIds.AudioBreakawayEventId, "audio breakaway");
    }

    private static (byte type, byte[] payload) Read(NetworkStream net)
    {
        var h = new byte[3];
        net.ReadExactly(h);
        var payload = new byte[(h[1] << 8) | h[2]];
        net.ReadExactly(payload);
        return (h[0], payload);
    }

    [Test]
    public static void Com_ports_are_crestron_devices()
    {
        using var s = new AsSlot();
        Crestron.SimplSharpProInternal.CrestronDevice port = s.Cs.ComPorts[1];
        Crestron.SimplSharpProInternal.DeviceBasis basis = port;
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.Success, port.Register(), "registers");
        Assert.Equal(eDeviceRegistrationUnRegistrationFailureReason.NoFailure, basis.DeviceRegistrationFailureReason, "no failure");
        Assert.Equal(eDeviceRegistrationUnRegistrationResponse.DeviceAlreadyRegistered, port.Register(), "twice");
        Assert.True(port.IsOnline, "a registered port is online");
        Assert.True(CompatScanner.HasMethod(typeof(Crestron.SimplSharpProInternal.CrestronDevice), "get_DeviceRegistrationFailureReason", [],
            "Crestron.SimplSharpPro.eDeviceRegistrationUnRegistrationFailureReason", true, 0), "programs bind DeviceRegistrationFailureReason on CrestronDevice");
        Assert.True(CompatScanner.HasMethod(typeof(DmNvxBaseClass), "get_HdmiIn", [],
            "Crestron.SimplSharpPro.CrestronCollection`1<Crestron.SimplSharpPro.DeviceSupport.HdmiInWithColorSpaceMode>", true, 0), "and HdmiIn on DmNvxBaseClass");
        Assert.True(CompatScanner.HasMethod(typeof(Crestron.SimplSharpPro.DM.Switch), "get_NumberOfOutputs", [], "int", true, 0)
            && CompatScanner.HasMethod(typeof(Crestron.SimplSharpPro.DM.Switch), "get_NumberOfInputs", [], "int", true, 0), "Switch.NumberOfInputs/Outputs are int");
        port.UnRegister();
        Assert.True(!port.Registered, "unregisters");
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
