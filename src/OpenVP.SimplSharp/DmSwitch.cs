using System;
using System.Collections.Generic;
using System.Linq;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace Crestron.SimplSharpPro.DM
{
    /// <summary>
    /// Event IDs of <see cref="Switch.DMInputChange"/>: the SDK's numbers, which a program compiled against it has built in, so a
    /// handler that compares <see cref="DMInputEventArgs.EventId"/> with them matches.
    /// </summary>
    public static class DMInputEventIds
    {
        public const int VideoDetectedEventId = 9;
        public const int InputNameEventId = 3;
        public const int NameFeedbackEventId = 176;
        public const int InputNameFeedbackEventId = 346;
        public const int EndpointOnlineEventId = 7;
        public const int OnlineFeedbackEventId = 19;
        public const int SourceSyncEventId = 14;
        public const int UsbRoutedToEventId = 8;
        public const int ResolutionEventId = 120;
        public const int HorizontalResolutionFeedbackEventId = 268;
        public const int VerticalResolutionFeedbackEventId = 267;
        public const int FramesPerSecondFeedbackEventId = 266;
        public const int HdcpSupportOnEventId = 10;
        public const int HdcpSupportOffEventId = 11;
        public const int HdcpCapabilityFeedbackEventId = 238;
        public const int StartEventId = 93;
        public const int StopEventId = 94;
        public const int PauseEventId = 95;
        public const int ServerUrlEventId = 97;
        public const int MulticastAddressEventId = 101;
    }

    /// <summary>Event IDs of <see cref="Switch.DMOutputChange"/> (the SDK's numbers; see <see cref="DMInputEventIds"/>).</summary>
    public static class DMOutputEventIds
    {
        public const int VideoOutEventId = 12;
        public const int AudioOutEventId = 10;
        public const int UsbRoutedToEventId = 11;
        public const int OutputNameEventId = 2;
        public const int NameFeedbackEventId = 122;
        public const int EndpointOnlineEventId = 7;
        public const int OnlineFeedbackEventId = 17;
        public const int VolumeEventId = 41;
        public const int DisabledByHdcpEventId = 4;
        public const int ResolutionEventId = 92;
        public const int HdcpTransmitterModeFeedbackEventId = 125;
        public const int StartEventId = 67;
        public const int StopEventId = 68;
        public const int PauseEventId = 69;
    }

    /// <summary>Event IDs of <see cref="Switch.DMSystemChange"/> (the SDK's numbers; see <see cref="DMInputEventIds"/>).</summary>
    public static class DMSystemEventIds
    {
        /// <summary>The route of the output in <see cref="DMSystemEventArgs.Index"/> changed (HD-MD and HD-PS switchers).</summary>
        public const int VideoOutFeedbackEventId = 186;
        public const int AudioBreakawayEventId = 4;
        public const int USBBreakawayEventId = 6;
        public const int SystemIdEventId = 8;
        public const int SystemIdBusyEventId = 7;
        public const int FrontPanelLockOnEventId = 11;
        public const int FrontPanelLockOffEventId = 10;
    }

    /// <summary>Something about a switcher input changed: <see cref="Number"/> says which input, <see cref="EventId"/> what.</summary>
    public class DMInputEventArgs : EventArgs
    {
        public DMInputEventArgs(uint number, int eventId) { Number = number; EventId = eventId; }
        public uint Number { get; }
        public int EventId { get; }
        public override string ToString() => $"input {Number}, event {EventId}";
    }

    /// <summary>Something about a switcher output changed: <see cref="Number"/> says which output, <see cref="EventId"/> what.</summary>
    public class DMOutputEventArgs : EventArgs
    {
        public DMOutputEventArgs(uint number, int eventId) { Number = number; EventId = eventId; }
        internal DMOutputEventArgs(uint number, int eventId, int index) : this(number, eventId) { Index = (uint)index; }
        public uint Index { get; }
        public uint Number { get; }
        public int EventId { get; }
        public override string ToString() => $"output {Number}, event {EventId}";
    }

    /// <summary>A switcher-wide setting changed (breakaway ...).</summary>
    public class DMSystemEventArgs : EventArgs
    {
        public DMSystemEventArgs(int eventId) { EventId = eventId; }
        internal DMSystemEventArgs(int eventId, int index) : this(eventId) { Index = (uint)index; }
        /// <summary>Which one, for an event about an input or output (the output whose route changed).</summary>
        public uint Index { get; }
        public int EventId { get; }
    }

    public delegate void DMInputEventHandler(Switch device, DMInputEventArgs args);
    public delegate void DMOutputEventHandler(Switch device, DMOutputEventArgs args);
    public delegate void DMSystemEventHandler(Switch device, DMSystemEventArgs args);

    /// <summary>What switcher inputs and outputs have in common: a number, a name and whether an endpoint is connected.</summary>
    public abstract class DMInputOutputBase : DevicePart
    {
        private readonly BoolOutputSig _endpointOnline;

        internal DMInputOutputBase(object parent, PartJoins joins) : base(parent, joins)
        {
            Switch = Nearest<Switch>();
            Number = Switch?.NumberOf(joins.Path) is uint n && n > 0 ? n : (parent as DMInputOutputBase)?.Number ?? 0;
            Name = joins.StringIn("Name");
            NameFeedback = joins.StringOut("NameFeedback");
            _endpointOnline = joins.BoolOut("EndpointOnlineFeedback");
        }

        // Where a route goes; null on a switcher that has no join for it (the HD-PS622 and the HD-MD have none for audio).
        private protected JoinKey? Key(string name) => J.Map.Sent(J.Full(name))?.Key;
        private protected DMInputOutputBase Routed(string name, bool reported) =>
            Key(name) is JoinKey k ? Switch.PortOrNull((ushort)(reported ? Switch.GetReported(k) : Switch.GetRequested(k))) : null;
        private protected void Route(string name, DMInputOutputBase to) { if (Key(name) is JoinKey k) Switch.Route(this, to, k); else J.Note(name); }

        /// <summary>The input or output this one's USB goes with; null for none.</summary>
        public DMInputOutputBase USBRoutedTo { get => Routed(nameof(USBRoutedTo), false); set => Route(nameof(USBRoutedTo), value); }
        public DMInputOutputBase USBRoutedToFeedback => Routed(nameof(USBRoutedTo), true);

        internal Switch Switch { get; }

        /// <summary>The switcher this belongs to.</summary>
        public Switch BaseDevice => Switch;

        /// <summary>The input or output number, from 1.</summary>
        public uint Number { get; }

        /// <summary>The name the program gives it (the switcher keeps it; <see cref="NameFeedback"/> reports it back).</summary>
        public StringInputSig Name { get; }
        public StringOutputSig NameFeedback { get; }

        /// <summary>True while a DM endpoint on this port is online.</summary>
        public bool EndpointOnlineFeedback => _endpointOnline.BoolValue;

        public object UserSpecifiedObject { get; set; }

        public override string ToString() => $"{GetType().Name} {Number}";
    }

    /// <summary>A switcher input. <see cref="VideoDetectedFeedback"/> is false until you plug in a source: on a DM frame set the input's digital
    /// join in the IP table (digital 1 for input 1 ...). The HD-MD and HD-PS report a source as sync on the input's port instead.</summary>
    public class DMInput : DMInputOutputBase
    {
        internal DMInput(object parent, PartJoins joins) : base(parent, joins) => VideoDetectedFeedback = joins.BoolOut("VideoDetectedFeedback");

        public BoolOutputSig VideoDetectedFeedback { get; }
    }

    /// <summary>A switcher output. Set <see cref="VideoOut"/> to an input (null to clear it) to route; the switcher reports the route in
    /// <see cref="VideoOutFeedback"/>. A DM frame then raises <see cref="Switch.DMOutputChange"/>, an HD-MD or HD-PS
    /// <see cref="Switch.DMSystemChange"/>. On a DM frame audio follows video unless audio breakaway is on.</summary>
    public class DMOutput : DMInputOutputBase
    {
        internal DMOutput(object parent, PartJoins joins) : base(parent, joins) { }

        public DMInput VideoOut { get => Routed(nameof(VideoOut), false) as DMInput; set => Route(nameof(VideoOut), value); }
        public DMInput VideoOutFeedback => Routed(nameof(VideoOut), true) as DMInput;
        public DMInput AudioOut { get => Routed(nameof(AudioOut), false) as DMInput; set => Route(nameof(AudioOut), value); }
        public DMInput AudioOutFeedback => Routed(nameof(AudioOut), true) as DMInput;
    }

    /// <summary>
    /// Base of the DM, HD-MD and HD-PS switchers. OpenVP simulates them: a route takes effect at once and is reported back with the
    /// events the hardware raises. The joins in the IP table are those a processor uses for the real switcher, from its device map
    /// (<see cref="DeviceMap"/>); setting an output's route there is a front-panel switch. A real switcher that signs on at the IP ID takes over.
    /// </summary>
    public abstract class Switch : SimulatedDevice, IPartRegistry
    {
        private readonly PartEvents _parts = new PartEvents();
        private readonly JoinKey? _audioBreakaway;
        private CrestronCollection<DMInput> _inputs;
        private CrestronCollection<DMOutput> _outputs;

        internal Switch(uint ipId, string map, string model, CrestronControlSystem cs) : this(ipId, DeviceMap.Load(map), model, cs) { }

        internal Switch(uint ipId, DeviceMap map, string model, CrestronControlSystem cs) : base(ipId, model, cs)
        {
            J = new PartJoins(this, map, "");
            foreach (var path in map.ReportedPaths) { var k = map.Reported(path).Value; Seed(k, SigValue.Default(k.Kind)); }
            InputCount = (uint)map.Inputs.Count;
            OutputCount = (uint)map.Outputs.Count;
            VideoEnter = J.BoolIn("VideoEnter");
            AudioEnter = J.BoolIn("AudioEnter");
            USBEnter = J.BoolIn("USBEnter");
            EnableAudioBreakaway = J.BoolIn("EnableAudioBreakaway");
            EnableAudioBreakawayFeedback = J.BoolOut("EnableAudioBreakawayFeedback");
            EnableUSBBreakaway = J.BoolIn("EnableUSBBreakaway");
            EnableUSBBreakawayFeedback = J.BoolOut("EnableUSBBreakawayFeedback");
            _audioBreakaway = map.Reported("EnableAudioBreakawayFeedback");
        }

        internal PartJoins J { get; }
        internal override bool TakesRealDevice => true;
        void IPartRegistry.AddPart(string path, DevicePart part) => _parts.Add(path, part);
        internal uint NumberOf(string path) => J.Map.Inputs.TryGetValue(path, out var i) ? i : J.Map.Outputs.TryGetValue(path, out var o) ? o : 0;

        // A model with its own collections (HdmiInputs) has the ports there; a DM frame's are plain.
        private CrestronCollection<T> Ports<T>(Dictionary<string, uint> paths, string plain, Func<PartJoins, T> make) where T : DMInputOutputBase
        {
            var c = new CrestronCollection<T>();
            foreach (var p in paths.OrderBy(p => p.Value))
                if ((p.Key.StartsWith(plain, StringComparison.Ordinal) ? make(J.Child(p.Key)) : PartEvents.Make(this, p.Key) as T) is T port) c.Add(p.Value, port);
            return c;
        }

        internal uint InputCount { get; }
        internal uint OutputCount { get; }

        public int NumberOfInputs => (int)InputCount;
        public int NumberOfOutputs => (int)OutputCount;

        /// <summary>The inputs, from 1.</summary>
        public CrestronCollection<DMInput> Inputs => _inputs ??= Ports(J.Map.Inputs, "Inputs[", j => new DMInput(this, j));

        /// <summary>The outputs, from 1.</summary>
        public CrestronCollection<DMOutput> Outputs => _outputs ??= Ports(J.Map.Outputs, "Outputs[", j => new DMOutput(this, j));

        public event DMInputEventHandler DMInputChange;
        public event DMOutputEventHandler DMOutputChange;
        public event DMSystemEventHandler DMSystemChange;

        /// <summary>Accepted for compatibility: OpenVP's switcher applies a route as soon as it is set.</summary>
        public BoolInputSig VideoEnter { get; }
        public BoolInputSig AudioEnter { get; }
        public BoolInputSig USBEnter { get; }

        /// <summary>DM frames: when off (the default), audio follows video.</summary>
        public BoolInputSig EnableAudioBreakaway { get; }
        public BoolOutputSig EnableAudioBreakawayFeedback { get; }
        public BoolInputSig EnableUSBBreakaway { get; }
        public BoolOutputSig EnableUSBBreakawayFeedback { get; }

        internal override string Help
        {
            get
            {
                var routes = J.Map.Outputs.Keys.Select(o => J.Map.Sent(o + ".VideoOut")?.Key.Join ?? 0).Where(n => n > 0).ToList();
                return routes.Count == 0 ? "" : $"In the IP table: analog {routes.Min()}-{routes.Max()} route an output as from the front panel; set its other joins as the unit would";
            }
        }

        /// <summary>How a USB route counts outputs: after the inputs of the biggest frame that shares the joins.</summary>
        internal virtual uint OutputsFrom => 16;

        internal DMInputOutputBase PortOrNull(ushort n) => n == 0 ? null : n <= InputCount ? Inputs[n] : n > OutputsFrom && n <= OutputsFrom + OutputCount ? Outputs[n - OutputsFrom] : (DMInputOutputBase)null;

        /// <summary>A program set an output's VideoOut or AudioOut, or a port's USBRoutedTo.</summary>
        internal void Route(DMInputOutputBase port, DMInputOutputBase to, JoinKey key)
        {
            if (to != null && to.Switch != this)
            {
                OpenVPBridge.Log("Warning", $"{Label}: {port} can't take {to} (it belongs to another switcher); route ignored");
                return;
            }
            Request(key, (ushort)(to == null ? 0 : to is DMOutput ? OutputsFrom + to.Number : to.Number));
        }

        internal override void Requested(JoinKey key, object value)
        {
            if (RealDeviceConnected) return; // it answers for itself
            foreach (var to in J.Map.SentOn(key))
            {
                if (to.Path.EndsWith(".VideoOut", StringComparison.Ordinal))
                {
                    var output = NumberOf(to.Path.Substring(0, to.Path.Length - 9));
                    if (!(value is ushort n) || n > InputCount) { OpenVPBridge.Log("Warning", $"{Label}: there is no input {value}; output {output} route ignored"); continue; }
                    var what = AudioWith(key) != null ? "video and audio" : "video";
                    OpenVPBridge.Log("Info", n == 0 ? $"{Label}: output {output} {what} cleared" : $"{Label}: input {n} → output {output} ({what})");
                }
                foreach (var answer in J.Map.Echo(to, value)) Report(answer.Key, answer.Value);
            }
        }

        /// <summary>The audio route that goes along with a video route: on a DM frame, unless audio breakaway is on.</summary>
        private JoinKey? AudioWith(JoinKey video)
        {
            if (!(_audioBreakaway is JoinKey b) || (bool)GetReported(b)) return null;
            foreach (var path in J.Map.ReportedOn(video))
                if (path.EndsWith(".VideoOutFeedback", StringComparison.Ordinal)) return J.Map.Reported(path.Substring(0, path.Length - 16) + "AudioOutFeedback");
            return null;
        }

        /// <summary>Raise one of the switcher's own events by name.</summary>
        internal virtual void RaiseOnDevice(string name, int id, int index, DevicePart source)
        {
            switch (name)
            {
                case "DMInputChange": DMInputChange?.Invoke(this, new DMInputEventArgs(source?.Nearest<DMInput>()?.Number ?? 0, id)); return;
                case "DMOutputChange": DMOutputChange?.Invoke(this, new DMOutputEventArgs(source?.Nearest<DMOutput>()?.Number ?? 0, id, index)); return;
                case "DMSystemChange": DMSystemChange?.Invoke(this, new DMSystemEventArgs(id, index)); return;
                default: RaiseBaseEvent(id, index); return;
            }
        }

        internal override void Reported(JoinKey key, object value)
        {
            if (!RealDeviceConnected && AudioWith(key) is JoinKey audio) Report(audio, value);
            _parts.Raise(this, J.Map, key, RaiseOnDevice);
        }

        /// <summary>A DM endpoint on an input or output came online or went offline.</summary>
        internal void EndpointOnline(DMInputOutputBase port, bool online)
        {
            if (!RealDeviceConnected && J.Map.Reported(port.J.Full("EndpointOnlineFeedback")) is JoinKey k) Report(k, online);
        }
    }

    // ------------------------------------------------------------------ DM-MD card frames

    /// <summary>
    /// Base of the DM-MD card-frame switchers. OpenVP has no cards: every input and output is there and works like an HDMI port.
    /// The joins of a frame are those of a DM-MD8X8-CPU3 in the sweep of January 2027 (docs/devices/dm-md8x8-cpu3-joins.md): analog 10+n is output
    /// n's video route, 30+n its audio route, 50+n its USB route, 67+n input n's USB route, digital n input n's video, 200+n output n's endpoint,
    /// serial n input n's name, 20+n output n's. They leave room for 16, so the DM-MD16X16 is taken to use the same. The DM-MD32X32
    /// was not swept: its joins here are OpenVP's own (100, 200, 300, 400+n ...), so a real one can't take over.
    /// </summary>
    public abstract class DmMDMnxn : Switch
    {
        private readonly bool _real;

        internal DmMDMnxn(uint ipId, CrestronControlSystem cs, string model, uint size) : base(ipId, FrameMap(size), model, cs) { _real = size <= 16; }

        internal override bool TakesRealDevice => _real;
        internal override uint OutputsFrom => _real ? 16u : 32u;

        private static DeviceMap FrameMap(uint size)
        {
            var (video, audio, usb, inUsb, outName) = size <= 16 ? (10u, 30u, 50u, 67u, 20u) : (100u, 200u, 300u, 400u, 100u);
            var t = new System.Text.StringBuilder();
            void Both(string path, string join, string ev, int id) => t.Append($"T\t{path}\t{join}\tset\nF\t{path}Feedback\t{join}\nE\t{path}Feedback\tDevice\t{ev}\t{id}\t0\n");
            void From(string path, string join, string ev, int id) => t.Append($"F\t{path}\t{join}\nE\t{path}\tDevice\t{ev}\t{id}\t0\n");
            for (uint n = 1; n <= size; n++)
            {
                t.Append($"I\tInputs[{n}]\t{n}\nO\tOutputs[{n}]\t{n}\n");
                Both($"Inputs[{n}].Name", $"s{n}", "DMInputChange", DMInputEventIds.NameFeedbackEventId);
                Both($"Inputs[{n}].USBRoutedTo", $"a{inUsb + n}", "DMInputChange", 8);
                From($"Inputs[{n}].VideoDetectedFeedback", $"d{n}", "DMInputChange", DMInputEventIds.VideoDetectedEventId);
                Both($"Outputs[{n}].Name", $"s{outName + n}", "DMOutputChange", DMOutputEventIds.NameFeedbackEventId);
                Both($"Outputs[{n}].VideoOut", $"a{video + n}", "DMOutputChange", DMOutputEventIds.VideoOutEventId);
                Both($"Outputs[{n}].AudioOut", $"a{audio + n}", "DMOutputChange", DMOutputEventIds.AudioOutEventId);
                Both($"Outputs[{n}].USBRoutedTo", $"a{usb + n}", "DMOutputChange", DMOutputEventIds.UsbRoutedToEventId);
                From($"Outputs[{n}].EndpointOnlineFeedback", $"d{200 + n}", "DMOutputChange", DMOutputEventIds.EndpointOnlineEventId);
            }
            var d = size <= 16 ? 0 : 1000;
            foreach (var (name, join) in new[] { ("VideoEnter", 20), ("AudioEnter", 40), ("USBEnter", 60) }) t.Append($"T\t{name}\td{d + join}\tset\n");
            Both("EnableAudioBreakaway", $"d{d + 41}", "DMSystemChange", DMSystemEventIds.AudioBreakawayEventId);
            Both("EnableUSBBreakaway", $"d{d + 61}", "DMSystemChange", DMSystemEventIds.USBBreakawayEventId);
            return DeviceMap.Parse(t.ToString());
        }
    }

    /// <summary>DM-MD8X8: 8 inputs, 8 outputs.</summary>
    public class DmMd8x8 : DmMDMnxn
    {
        public DmMd8x8(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD8X8", 8) { }
    }

    /// <summary>DM-MD8X8-CPU3: 8 inputs, 8 outputs.</summary>
    public class DmMd8x8Cpu3 : DmMDMnxn
    {
        public DmMd8x8Cpu3(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD8X8-CPU3", 8) { }
    }

    /// <summary>DM-MD8X8-CPU3RPS: 8 inputs, 8 outputs.</summary>
    public class DmMd8x8Cpu3rps : DmMDMnxn
    {
        public DmMd8x8Cpu3rps(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD8X8-CPU3RPS", 8) { }
    }

    /// <summary>DM-MD16X16: 16 inputs, 16 outputs.</summary>
    public class DmMd16x16 : DmMDMnxn
    {
        public DmMd16x16(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD16X16", 16) { }
    }

    /// <summary>DM-MD16X16-CPU3: 16 inputs, 16 outputs.</summary>
    public class DmMd16x16Cpu3 : DmMDMnxn
    {
        public DmMd16x16Cpu3(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD16X16-CPU3", 16) { }
    }

    /// <summary>DM-MD16X16-CPU3RPS: 16 inputs, 16 outputs.</summary>
    public class DmMd16x16Cpu3rps : DmMDMnxn
    {
        public DmMd16x16Cpu3rps(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD16X16-CPU3RPS", 16) { }
    }

    /// <summary>DM-MD32X32: 32 inputs, 32 outputs.</summary>
    public class DmMd32x32 : DmMDMnxn
    {
        public DmMd32x32(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD32X32", 32) { }
    }

    /// <summary>DM-MD32X32-CPU3: 32 inputs, 32 outputs.</summary>
    public class DmMd32x32Cpu3 : DmMDMnxn
    {
        public DmMd32x32Cpu3(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD32X32-CPU3", 32) { }
    }

    /// <summary>DM-MD32X32-CPU3RPS: 32 inputs, 32 outputs.</summary>
    public class DmMd32x32Cpu3rps : DmMDMnxn
    {
        public DmMd32x32Cpu3rps(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD32X32-CPU3RPS", 32) { }
    }
}

namespace Crestron.SimplSharpPro.GeneralIO
{
    /// <summary>
    /// GLS-PART-CN partition sensor. OpenVP has no Cresnet: the sensor is simulated and shows in the IP table at its Cresnet ID (if no IP
    /// device uses that ID). It starts enabled with the partition sensed (wall closed). Set digital join 1 in the IP table to close
    /// (1) or open (0) the partition; the program gets BaseEvent with <see cref="PartitionSensedFeedbackEventId"/> and
    /// <see cref="PartitionNotSensedFeedbackEventId"/>. Digital 3 is Enable, analog 1 the sensitivity (1-10).
    /// </summary>
    public class GlsPartCn : SimulatedDevice
    {
        // OpenVP's own numbers: a program compiled against Crestron's SDK has the SDK's numbers built in.
        public const int EnableFeedbackEventId = 1;
        public const int PartitionSensedFeedbackEventId = 2;
        public const int PartitionNotSensedFeedbackEventId = 3;
        public const int SensitivityFeedbackEventId = 4;

        private static readonly JoinKey SensedJoin = new JoinKey(SigKind.Digital, 1);
        private static readonly JoinKey NotSensedJoin = new JoinKey(SigKind.Digital, 2);
        private static readonly JoinKey EnableJoin = new JoinKey(SigKind.Digital, 3);
        private static readonly JoinKey SensitivityJoin = new JoinKey(SigKind.Analog, 1);
        private const ushort MinSensitivity = 1, MaxSensitivity = 10;

        public GlsPartCn(uint cresnetId, CrestronControlSystem cs) : base(cresnetId, "GLS-PART-CN", cs)
        {
            Seed(SensedJoin, true);
            Seed(NotSensedJoin, false);
            Seed(EnableJoin, true);
            Seed(SensitivityJoin, (ushort)5);
            Enable = new BoolInputSig(this, EnableJoin.Join);
            EnableFeedback = new BoolOutputSig(this, EnableJoin.Join);
            PartitionSensedFeedback = new BoolOutputSig(this, SensedJoin.Join);
            PartitionNotSensedFeedback = new BoolOutputSig(this, NotSensedJoin.Join);
            Sensitivity = new UShortInputSig(this, SensitivityJoin.Join);
            SensitivityFeedback = new UShortOutputSig(this, SensitivityJoin.Join);
        }

        internal override string IdKind => "Cresnet ID";
        internal override bool MayShareId => true;
        internal override string Help => "In the IP table: digital 1 closes (1) or opens (0) the partition";

        public BoolInputSig Enable { get; }
        public BoolOutputSig EnableFeedback { get; }
        public BoolOutputSig PartitionSensedFeedback { get; }
        public BoolOutputSig PartitionNotSensedFeedback { get; }
        public UShortInputSig Sensitivity { get; }
        public UShortOutputSig SensitivityFeedback { get; }

        public void IncreaseSensitivity() => Sensitivity.UShortValue = (ushort)Math.Min(MaxSensitivity, SensitivityFeedback.UShortValue + 1);
        public void DecreaseSensitivity() => Sensitivity.UShortValue = (ushort)Math.Max(MinSensitivity, SensitivityFeedback.UShortValue - 1);

        internal override void Requested(JoinKey key, object value)
        {
            if (key == EnableJoin) Report(EnableJoin, value);
            else if (key == SensitivityJoin) Report(SensitivityJoin, (ushort)Math.Clamp((ushort)value, MinSensitivity, MaxSensitivity));
        }

        internal override void Reported(JoinKey key, object value)
        {
            if (key == SensedJoin)
            {
                OpenVPBridge.Log("Info", $"{Label}: partition {((bool)value ? "closed (sensed)" : "open (not sensed)")}");
                Report(NotSensedJoin, !(bool)value);
                RaiseBaseEvent(PartitionSensedFeedbackEventId);
            }
            else if (key == NotSensedJoin)
            {
                Report(SensedJoin, !(bool)value);
                RaiseBaseEvent(PartitionNotSensedFeedbackEventId);
            }
            else if (key == EnableJoin) RaiseBaseEvent(EnableFeedbackEventId);
            else if (key == SensitivityJoin) RaiseBaseEvent(SensitivityFeedbackEventId);
        }
    }
}

namespace Crestron.SimplSharpPro.DeviceSupport
{
    /// <summary>An HDMI port of a device. <see cref="SyncDetectedFeedback"/> is true while a source is connected.</summary>
    public partial class Hdmi
    {
        internal Hdmi(ISigOwner owner, uint number, JoinKey syncKey)
        {
            Number = number;
            SyncDetectedFeedback = new BoolOutputSig(owner, syncKey.Join, syncKey.SmartObject) { Component = syncKey.Component };
        }

        /// <summary>The port number, from 1.</summary>
        public uint Number { get; }

        public BoolOutputSig SyncDetectedFeedback { get; }

        public override string ToString() => $"HDMI {Number}";
    }

    /// <summary>An HDMI input of a DM NVX endpoint (<c>HdmiIn[n]</c>). No source is connected until you set its sync in the IP table.</summary>
    public class HdmiInWithColorSpaceMode : Hdmi
    {
        internal HdmiInWithColorSpaceMode(ISigOwner owner, uint number, JoinKey syncKey) : base(owner, number, syncKey) { }
    }
}
