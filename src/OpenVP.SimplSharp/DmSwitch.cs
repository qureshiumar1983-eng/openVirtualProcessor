using System;
using System.Collections.Generic;
using System.Linq;
using Crestron.SimplSharpPro.DM.Endpoints.Receivers;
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

        internal DMInputOutputBase(Switch device, uint number, JoinKey nameKey, JoinKey endpointKey)
        {
            Switch = device;
            Number = number;
            Name = new StringInputSig(device, nameKey.Join);
            NameFeedback = new StringOutputSig(device, nameKey.Join);
            _endpointOnline = new BoolOutputSig(device, endpointKey.Join);
        }

        /// <summary>An input or output of a switcher that has a device map.</summary>
        internal DMInputOutputBase(object parent, PartJoins joins) : base(parent, joins)
        {
            Switch = Nearest<Switch>();
            Number = Switch?.NumberOf(joins.Path) is uint n && n > 0 ? n : (parent as DMInputOutputBase)?.Number ?? 0;
            Name = joins.StringIn("Name");
            NameFeedback = joins.StringOut("NameFeedback");
            _endpointOnline = joins.BoolOut("EndpointOnlineFeedback");
        }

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

    /// <summary>A switcher input. <see cref="VideoDetectedFeedback"/> is false until you plug in a source: set the input's digital join in the
    /// IP table (digital 1 for input 1 ...).</summary>
    public class DMInput : DMInputOutputBase
    {
        internal DMInput(Switch device, uint number)
            : base(device, number, Switch.InputNameJoin(number), Switch.InputEndpointJoin(number))
        {
            VideoDetectedFeedback = new BoolOutputSig(device, Switch.InputSyncJoin(number).Join);
        }

        internal DMInput(object parent, PartJoins joins) : base(parent, joins) => VideoDetectedFeedback = joins.BoolOut("VideoDetectedFeedback");

        public BoolOutputSig VideoDetectedFeedback { get; }
    }

    /// <summary>A switcher output. Set <see cref="VideoOut"/> to an input (null to clear it) to route; the switcher reports the route in
    /// <see cref="VideoOutFeedback"/> and raises <see cref="Switch.DMOutputChange"/>. Audio follows video unless audio breakaway is on.</summary>
    public class DMOutput : DMInputOutputBase
    {
        internal DMOutput(Switch device, uint number)
            : base(device, number, Switch.OutputNameJoin(number), Switch.OutputEndpointJoin(number)) { }

        internal DMOutput(object parent, PartJoins joins) : base(parent, joins) { }

        // Where a route goes. A mapped switcher that has no join for it (the HD-PS622 has none for audio) gives null.
        private JoinKey? Key(string name, Func<uint, JoinKey> own) => !Switch.Mapped ? own(Number) : J.Map.Sent(J.Full(name))?.Key;
        private DMInput Get(JoinKey? key, bool reported) => key is JoinKey k ? Switch.InputOrNull(reported ? Switch.GetReported(k) : Switch.GetRequested(k)) : null;
        private void Set(string name, JoinKey? key, DMInputOutputBase input) { if (key is JoinKey k) Switch.Route(this, input, k); else J.Note(name); }

        public DMInput VideoOut
        {
            get => Get(Key(nameof(VideoOut), Switch.VideoRouteJoin), false);
            set => Set(nameof(VideoOut), Key(nameof(VideoOut), Switch.VideoRouteJoin), value);
        }

        public DMInput VideoOutFeedback => Get(Key(nameof(VideoOut), Switch.VideoRouteJoin), true);

        public DMInput AudioOut
        {
            get => Get(Key(nameof(AudioOut), Switch.AudioRouteJoin), false);
            set => Set(nameof(AudioOut), Key(nameof(AudioOut), Switch.AudioRouteJoin), value);
        }

        public DMInput AudioOutFeedback => Get(Key(nameof(AudioOut), Switch.AudioRouteJoin), true);

        /// <summary>The input this output's USB follows (only inputs are supported here).</summary>
        public DMInputOutputBase USBRoutedTo
        {
            get => Get(Key(nameof(USBRoutedTo), Switch.UsbRouteJoin), false);
            set => Set(nameof(USBRoutedTo), Key(nameof(USBRoutedTo), Switch.UsbRouteJoin), value);
        }

        public DMInputOutputBase USBRoutedToFeedback => Get(Key(nameof(USBRoutedTo), Switch.UsbRouteJoin), true);
    }

    /// <summary>
    /// Base of the DM and HD-MD matrix switchers. OpenVP simulates the switcher: once registered it is in the IP table at its IP ID and
    /// comes online; a route the program makes is reported back at once, with <see cref="DMOutputChange"/>. Its joins in the IP table
    /// (OpenVP's own numbers): analog n is output n's video route (the input number, 0 for none), analog 100+n its audio route,
    /// analog 200+n its USB route; digital n is input n's video sync (set it to plug in a source); serial n is input n's name,
    /// serial 100+n output n's name; digital 1001 audio breakaway, 1002 USB breakaway. Setting an output's route in the IP table
    /// is a front-panel switch: the program gets <see cref="DMOutputChange"/> as from the hardware. A switcher with a device map (the
    /// HD-PS622; see <see cref="DeviceMap"/>) uses the real unit's joins and events instead, and a real unit can take over.
    /// </summary>
    public abstract class Switch : SimulatedDevice, IPartRegistry
    {
        internal static JoinKey VideoRouteJoin(uint output) => new JoinKey(SigKind.Analog, output);
        internal static JoinKey AudioRouteJoin(uint output) => new JoinKey(SigKind.Analog, 100 + output);
        internal static JoinKey UsbRouteJoin(uint output) => new JoinKey(SigKind.Analog, 200 + output);
        internal static JoinKey InputSyncJoin(uint input) => new JoinKey(SigKind.Digital, input);
        internal static JoinKey InputEndpointJoin(uint input) => new JoinKey(SigKind.Digital, 100 + input);
        internal static JoinKey OutputEndpointJoin(uint output) => new JoinKey(SigKind.Digital, 200 + output);
        internal static JoinKey InputNameJoin(uint input) => new JoinKey(SigKind.Serial, input);
        internal static JoinKey OutputNameJoin(uint output) => new JoinKey(SigKind.Serial, 100 + output);
        internal static readonly JoinKey AudioBreakawayJoin = new JoinKey(SigKind.Digital, 1001);
        internal static readonly JoinKey UsbBreakawayJoin = new JoinKey(SigKind.Digital, 1002);
        internal static readonly JoinKey VideoEnterJoin = new JoinKey(SigKind.Digital, 1011);
        internal static readonly JoinKey AudioEnterJoin = new JoinKey(SigKind.Digital, 1012);
        internal static readonly JoinKey UsbEnterJoin = new JoinKey(SigKind.Digital, 1013);

        private readonly PartEvents _parts;

        /// <summary>A switcher with a device map.</summary>
        internal Switch(uint ipId, string map, string model, CrestronControlSystem cs) : base(ipId, model, cs)
        {
            _parts = new PartEvents();
            J = new PartJoins(this, DeviceMap.Load(map), "");
            foreach (var path in J.Map.ReportedPaths) { var k = J.Map.Reported(path).Value; Seed(k, SigValue.Default(k.Kind)); }
            InputCount = (uint)J.Map.Inputs.Count;
            OutputCount = (uint)J.Map.Outputs.Count;
            VideoEnter = J.BoolIn("VideoEnter");
            AudioEnter = J.BoolIn("AudioEnter");
            USBEnter = J.BoolIn("USBEnter");
            EnableAudioBreakaway = J.BoolIn("EnableAudioBreakaway");
            EnableAudioBreakawayFeedback = J.BoolOut("EnableAudioBreakawayFeedback");
            EnableUSBBreakaway = J.BoolIn("EnableUSBBreakaway");
            EnableUSBBreakawayFeedback = J.BoolOut("EnableUSBBreakawayFeedback");
        }

        internal PartJoins J { get; }
        internal bool Mapped => J != null;
        internal override bool TakesRealDevice => Mapped;
        void IPartRegistry.AddPart(string path, DevicePart part) => _parts.Add(path, part);
        internal uint NumberOf(string path) => J.Map.Inputs.TryGetValue(path, out var i) ? i : J.Map.Outputs.TryGetValue(path, out var o) ? o : 0;

        private CrestronCollection<T> Ports<T>(Dictionary<string, uint> paths) where T : DMInputOutputBase
        {
            var c = new CrestronCollection<T>();
            foreach (var p in paths.OrderBy(p => p.Value)) if (PartEvents.Make(this, p.Key) is T port) c.Add(p.Value, port);
            return c;
        }

        internal Switch(uint ipId, CrestronControlSystem cs, string model, uint inputs, uint outputs) : base(ipId, model, cs)
        {
            InputCount = inputs;
            OutputCount = outputs;
            _inputs = new CrestronCollection<DMInput>();
            _outputs = new CrestronCollection<DMOutput>();
            for (uint i = 1; i <= inputs; i++)
            {
                Inputs.Add(i, CreateInput(i));
                Seed(InputSyncJoin(i), false);
            }
            for (uint o = 1; o <= outputs; o++)
            {
                Outputs.Add(o, CreateOutput(o));
                Seed(VideoRouteJoin(o), (ushort)0);
                Seed(AudioRouteJoin(o), (ushort)0);
            }
            Seed(AudioBreakawayJoin, false);
            Seed(UsbBreakawayJoin, false);
            VideoEnter = new BoolInputSig(this, VideoEnterJoin.Join);
            AudioEnter = new BoolInputSig(this, AudioEnterJoin.Join);
            USBEnter = new BoolInputSig(this, UsbEnterJoin.Join);
            EnableAudioBreakaway = new BoolInputSig(this, AudioBreakawayJoin.Join);
            EnableAudioBreakawayFeedback = new BoolOutputSig(this, AudioBreakawayJoin.Join);
            EnableUSBBreakaway = new BoolInputSig(this, UsbBreakawayJoin.Join);
            EnableUSBBreakawayFeedback = new BoolOutputSig(this, UsbBreakawayJoin.Join);
        }

        internal virtual DMInput CreateInput(uint number) => new DMInput(this, number);
        internal virtual DMOutput CreateOutput(uint number) => new DMOutput(this, number);

        internal uint InputCount { get; }
        internal uint OutputCount { get; }

        public int NumberOfInputs => (int)InputCount;
        public int NumberOfOutputs => (int)OutputCount;

        /// <summary>The inputs, from 1.</summary>
        public CrestronCollection<DMInput> Inputs => _inputs ??= Ports<DMInput>(J.Map.Inputs);
        private CrestronCollection<DMInput> _inputs;

        /// <summary>The outputs, from 1.</summary>
        public CrestronCollection<DMOutput> Outputs => _outputs ??= Ports<DMOutput>(J.Map.Outputs);
        private CrestronCollection<DMOutput> _outputs;

        public event DMInputEventHandler DMInputChange;
        public event DMOutputEventHandler DMOutputChange;
        public event DMSystemEventHandler DMSystemChange;

        /// <summary>Accepted for compatibility: OpenVP's switcher applies a route as soon as it is set.</summary>
        public BoolInputSig VideoEnter { get; }
        public BoolInputSig AudioEnter { get; }
        public BoolInputSig USBEnter { get; }

        /// <summary>When off (the default), audio follows video: setting <see cref="DMOutput.VideoOut"/> routes the audio too.</summary>
        public BoolInputSig EnableAudioBreakaway { get; }
        public BoolOutputSig EnableAudioBreakawayFeedback { get; }
        public BoolInputSig EnableUSBBreakaway { get; }
        public BoolOutputSig EnableUSBBreakawayFeedback { get; }

        internal override string Help => Mapped ? $"Analog 1-{OutputCount} route an output as from the front panel; set its other joins as the unit would" : $"In the IP table: digital 1-{InputCount} plug a source into an input, analog 1-{OutputCount} route an output as from the front panel";

        internal DMInput InputOrNull(object number)
        {
            var n = (ushort)number;
            return n >= 1 && n <= InputCount ? Inputs[n] : null;
        }

        /// <summary>A program set an output's VideoOut, AudioOut or USBRoutedTo.</summary>
        internal void Route(DMOutput output, DMInputOutputBase input, JoinKey key)
        {
            if (input != null && (input.Switch != this || !(input is DMInput)))
            {
                OpenVPBridge.Log("Warning", $"{Label}: output {output.Number} can't take {input} ({(input.Switch != this ? "it belongs to another switcher" : "not an input")}); route ignored");
                return;
            }
            Request(key, (ushort)(input?.Number ?? 0));
        }

        internal override void Requested(JoinKey key, object value)
        {
            if (Mapped)
            {
                if (RealDeviceConnected) return; // it answers for itself
                foreach (var to in J.Map.SentOn(key))
                {
                    if (to.Path.EndsWith(".VideoOut", StringComparison.Ordinal))
                    {
                        if (!(value is ushort n) || n > InputCount) { OpenVPBridge.Log("Warning", $"{Label}: there is no input {value}; output {key.Join} route ignored"); continue; }
                        OpenVPBridge.Log("Info", n == 0 ? $"{Label}: output {key.Join} cleared" : $"{Label}: input {n} → output {key.Join}");
                    }
                    foreach (var answer in J.Map.Echo(to, value)) Report(answer.Key, answer.Value);
                }
                return;
            }
            if (key.Kind == SigKind.Analog && key.Join >= 1 && key.Join <= 200 + OutputCount)
            {
                var kind = key.Join > 200 ? "USB" : key.Join > 100 ? "audio" : "video";
                var output = key.Join > 200 ? key.Join - 200 : key.Join > 100 ? key.Join - 100 : key.Join;
                if (output < 1 || output > OutputCount) return;
                var input = (ushort)value;
                if (input > InputCount)
                {
                    OpenVPBridge.Log("Warning", $"{Label}: there is no input {input}; output {output} {kind} route ignored");
                    return;
                }
                var follow = kind == "video" && !(bool)GetReported(AudioBreakawayJoin);
                OpenVPBridge.Log("Info", input == 0
                    ? $"{Label}: output {output} {(follow ? "video and audio" : kind)} cleared"
                    : $"{Label}: input {input} → output {output} ({(follow ? "video and audio" : kind)})");
                Report(key, value);
                if (follow) Report(AudioRouteJoin(output), value);
                return;
            }
            if (key == AudioBreakawayJoin || key == UsbBreakawayJoin)
            {
                Report(key, value);
                return;
            }
            if (key.Kind == SigKind.Serial && (key.Join is >= 1 && key.Join <= InputCount || key.Join > 100 && key.Join <= 100 + OutputCount))
                Report(key, value); // names are kept and reported back
            // VideoEnter, AudioEnter, USBEnter: routes already took effect.
        }

        /// <summary>Raise one of a mapped switcher's own events by name.</summary>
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
            if (Mapped) { _parts.Raise(this, J.Map, key, RaiseOnDevice); return; }
            if (key.Kind == SigKind.Analog)
            {
                if (key.Join >= 1 && key.Join <= OutputCount)
                {
                    // A route set from the IP table (a front-panel switch) takes the audio along too, unless breakaway is on.
                    if (!(bool)GetReported(AudioBreakawayJoin)) Report(AudioRouteJoin(key.Join), value);
                    RaiseOutput(key.Join, DMOutputEventIds.VideoOutEventId);
                }
                else if (key.Join > 100 && key.Join <= 100 + OutputCount) RaiseOutput(key.Join - 100, DMOutputEventIds.AudioOutEventId);
                else if (key.Join > 200 && key.Join <= 200 + OutputCount) RaiseOutput(key.Join - 200, DMOutputEventIds.UsbRoutedToEventId);
            }
            else if (key.Kind == SigKind.Digital)
            {
                if (key == AudioBreakawayJoin) DMSystemChange?.Invoke(this, new DMSystemEventArgs(DMSystemEventIds.AudioBreakawayEventId));
                else if (key == UsbBreakawayJoin) DMSystemChange?.Invoke(this, new DMSystemEventArgs(DMSystemEventIds.USBBreakawayEventId));
                else if (key.Join >= 1 && key.Join <= InputCount)
                {
                    OpenVPBridge.Log("Info", $"{Label}: input {key.Join} {((bool)value ? "has a source (video detected)" : "lost its source")}");
                    RaiseInput(key.Join, DMInputEventIds.VideoDetectedEventId);
                }
                else if (key.Join > 100 && key.Join <= 100 + InputCount) RaiseInput(key.Join - 100, DMInputEventIds.EndpointOnlineEventId);
                else if (key.Join > 200 && key.Join <= 200 + OutputCount) RaiseOutput(key.Join - 200, DMOutputEventIds.EndpointOnlineEventId);
            }
            else
            {
                if (key.Join >= 1 && key.Join <= InputCount) RaiseInput(key.Join, DMInputEventIds.NameFeedbackEventId);
                else if (key.Join > 100 && key.Join <= 100 + OutputCount) RaiseOutput(key.Join - 100, DMOutputEventIds.NameFeedbackEventId);
            }
        }

        private void RaiseInput(uint number, int eventId) => DMInputChange?.Invoke(this, new DMInputEventArgs(number, eventId));
        private void RaiseOutput(uint number, int eventId) => DMOutputChange?.Invoke(this, new DMOutputEventArgs(number, eventId));

        /// <summary>A DM endpoint on an output came online or went offline.</summary>
        internal void OutputEndpointOnline(uint output, bool online)
        {
            if (output >= 1 && output <= OutputCount) Report(OutputEndpointJoin(output), online);
        }
    }

    // ------------------------------------------------------------------ HD-MD 4KZ-E (HDMI matrix switchers on Ethernet)

    /// <summary>An HDMI input of an HD-MD-4KZ-E switcher.</summary>
    public class HdMdNxM4kzEHdmiInput : DMInput
    {
        internal HdMdNxM4kzEHdmiInput(Switch device, uint number) : base(device, number) { }
    }

    /// <summary>An HDMI output of an HD-MD-4KZ-E switcher.</summary>
    public class HdMdNxM4kzEHdmiOutput : DMOutput
    {
        internal HdMdNxM4kzEHdmiOutput(Switch device, uint number) : base(device, number) { }
    }

    /// <summary>Base of the HD-MD-4KZ-E HDMI matrix switchers (4x4, 8x4, 8x8). See <see cref="Switch"/> for how the simulation works.</summary>
    public abstract partial class HdMdNxM4kzE : Switch
    {
        internal HdMdNxM4kzE(uint ipId, CrestronControlSystem cs, string model, uint inputs, uint outputs) : base(ipId, cs, model, inputs, outputs)
        {
            HdmiInputs = new CrestronCollection<HdMdNxM4kzEHdmiInput>();
            HdmiOutputs = new CrestronCollection<HdMdNxM4kzEHdmiOutput>();
            foreach (var i in Inputs) HdmiInputs.Add(i.Number, (HdMdNxM4kzEHdmiInput)i);
            foreach (var o in Outputs) HdmiOutputs.Add(o.Number, (HdMdNxM4kzEHdmiOutput)o);
        }

        internal override DMInput CreateInput(uint number) => new HdMdNxM4kzEHdmiInput(this, number);
        internal override DMOutput CreateOutput(uint number) => new HdMdNxM4kzEHdmiOutput(this, number);

        /// <summary>The same inputs as <see cref="Switch.Inputs"/>, as HDMI inputs.</summary>
        public CrestronCollection<HdMdNxM4kzEHdmiInput> HdmiInputs { get; }

        /// <summary>The same outputs as <see cref="Switch.Outputs"/>, as HDMI outputs.</summary>
        public CrestronCollection<HdMdNxM4kzEHdmiOutput> HdmiOutputs { get; }
    }

    /// <summary>HD-MD4X4-4KZ-E: 4 HDMI inputs, 4 outputs.</summary>
    public class HdMd4x44kzE : HdMdNxM4kzE
    {
        public HdMd4x44kzE(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "HD-MD4X4-4KZ-E", 4, 4) { }
        public HdMd4x44kzE(uint ipId, string hostname, CrestronControlSystem cs) : this(ipId, cs) { }
    }

    /// <summary>HD-MD8X4-4KZ-E: 8 HDMI inputs, 4 outputs.</summary>
    public class HdMd8x44kzE : HdMdNxM4kzE
    {
        public HdMd8x44kzE(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "HD-MD8X4-4KZ-E", 8, 4) { }
        public HdMd8x44kzE(uint ipId, string hostname, CrestronControlSystem cs) : this(ipId, cs) { }
    }

    /// <summary>HD-MD8X8-4KZ-E: 8 HDMI inputs, 8 outputs.</summary>
    public class HdMd8x84kzE : HdMdNxM4kzE
    {
        public HdMd8x84kzE(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "HD-MD8X8-4KZ-E", 8, 8) { }
        public HdMd8x84kzE(uint ipId, string hostname, CrestronControlSystem cs) : this(ipId, cs) { }
    }

    // ------------------------------------------------------------------ DM-MD card frames

    /// <summary>Base of the DM-MD card-frame switchers. OpenVP has no cards: every input and output is there and works like an HDMI port.
    /// See <see cref="Switch"/> for how the simulation works.</summary>
    public abstract class DmMDMnxn : Switch
    {
        internal DmMDMnxn(uint ipId, CrestronControlSystem cs, string model, uint size) : base(ipId, cs, model, size, size) { }
    }

    /// <summary>DM-MD8X8: 8 inputs, 8 outputs.</summary>
    public class DmMd8x8 : DmMDMnxn
    {
        public DmMd8x8(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD8X8", 8) { }
    }

    /// <summary>DM-MD16X16: 16 inputs, 16 outputs.</summary>
    public class DmMd16x16 : DmMDMnxn
    {
        public DmMd16x16(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD16X16", 16) { }
    }

    /// <summary>DM-MD32X32: 32 inputs, 32 outputs.</summary>
    public class DmMd32x32 : DmMDMnxn
    {
        public DmMd32x32(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-MD32X32", 32) { }
    }
}

namespace Crestron.SimplSharpPro.DM.Endpoints.Receivers
{
    /// <summary>
    /// DM-RMC-SCALER-C receiver. OpenVP simulates it: standalone (an IP ID) it is in the IP table; on a switcher output it shows as that
    /// output's endpoint (<see cref="DMInputOutputBase.EndpointOnlineFeedback"/>). Its COM port is a virtual port named
    /// <c>IP-ID-xx/COM-01</c> standalone, or <c>DM-xx-OUT-nn/COM-01</c> on output nn of the switcher at IP ID xx; a device simulator
    /// can be attached to it like any COM port. Its IR port logs what it would send.
    /// </summary>
    public class DmRmcScalerC : SimulatedDevice
    {
        private const string ModelName = "DM-RMC-SCALER-C";
        private readonly DMOutput _output;
        private CrestronCollection<ComPort> _comPorts;
        private CrestronCollection<IROutputPort> _irPorts;

        /// <summary>A standalone receiver at an IP ID.</summary>
        public DmRmcScalerC(uint ipId, CrestronControlSystem cs) : base(ipId, ModelName, cs) { }

        /// <summary>A receiver on a switcher output, with an IP ID of its own (it is in the IP table there).</summary>
        public DmRmcScalerC(uint ipId, DMOutput output) : base(ipId, ModelName, output?.Switch.ControlSystem)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>A receiver on a switcher output, without an IP ID of its own.</summary>
        public DmRmcScalerC(DMOutput output) : base(output?.Number ?? 0, ModelName, output?.Switch.ControlSystem)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
            OnOutputOnly = true;
        }

        private bool OnOutputOnly { get; }

        /// <summary>The switcher output this receiver is on (null when standalone).</summary>
        public DMOutput DMOutput => _output;

        internal override bool NotInIpTable => OnOutputOnly;

        internal override string Label => OnOutputOnly ? $"{Model} on output {_output.Number} of {_output.Switch.Label}" : base.Label;

        private string PortPrefix => OnOutputOnly ? $"DM-{_output.Switch.ID:X2}-OUT-{_output.Number:00}" : $"IP-ID-{ID:X2}";

        public int NumberOfComPorts => 1;
        public int NumberOfIROutputPorts => 1;

        /// <summary>The receiver's COM port, registered with the receiver. See the class summary for its name.</summary>
        public CrestronCollection<ComPort> ComPorts
        {
            get
            {
                if (_comPorts == null)
                {
                    var c = new CrestronCollection<ComPort>();
                    c.Add(1, new ComPort(1, PortPrefix + "/COM-01", $"COM port 1 of {Label}"));
                    _comPorts = c;
                }
                return _comPorts;
            }
        }

        /// <summary>The receiver's IR port, registered with the receiver. Commands are logged, not sent.</summary>
        public CrestronCollection<IROutputPort> IROutputPorts
        {
            get
            {
                if (_irPorts == null)
                {
                    var c = new CrestronCollection<IROutputPort>();
                    c.Add(1, new IROutputPort(1));
                    _irPorts = c;
                }
                return _irPorts;
            }
        }

        internal override void AfterRegister()
        {
            foreach (var port in ComPorts) port.Register();
            foreach (var port in IROutputPorts) port.Register();
            OnlineStatusChange += TellSwitch;
        }

        internal override void BeforeUnregister()
        {
            OnlineStatusChange -= TellSwitch;
            if (_comPorts != null) foreach (var port in _comPorts) port.UnRegister();
            if (_irPorts != null) foreach (var port in _irPorts) port.UnRegister();
            _output?.Switch.OutputEndpointOnline(_output.Number, false);
        }

        private void TellSwitch(GenericBase device, OnlineOfflineEventArgs args) => _output?.Switch.OutputEndpointOnline(_output.Number, args.DeviceOnLine);

        internal override void Requested(JoinKey key, object value) => Report(key, value);
        internal override void Reported(JoinKey key, object value) { }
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
