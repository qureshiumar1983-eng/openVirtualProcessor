using System;
using Crestron.SimplSharpPro.DM.Cards;
using Crestron.SimplSharpProInternal;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace Crestron.SimplSharpPro.DM.Streaming
{
    /// <summary>Whether a configurable NVX endpoint (DM-NVX-36x, 35x, 38x) encodes or decodes.</summary>
    public enum eDeviceMode { Receiver = 0, Transmitter = 1 }

    /// <summary>What an NVX endpoint shows or sends.</summary>
    public enum eSfpVideoSourceTypes { Disable = 0, Hdmi1 = 1, Hdmi2 = 2, Stream = 3 }

    /// <summary>
    /// Base of the DM streaming endpoints. OpenVP has no real endpoints to talk to, so each one is simulated: once registered it
    /// appears in the IP table at its IP ID, comes online, and answers what the program asks for the way the hardware does (a
    /// transmitter reports its stream URL; a receiver takes the URL it's given and reports it back). Requests and feedback are the
    /// device's joins in the IP table and debugger: serial 1 the stream URL, serial 2 the multicast address, analog 1 the video
    /// source, analog 2 the device mode (these numbers are OpenVP's own). Its COM port is a virtual port named
    /// <c>IP-ID-xx/COM-01</c>, like the processor's.
    /// </summary>
    public abstract class Dm100xStrBase : CrestronDevice, Crestron.SimplSharpPro.ISigOwner
    {
        internal static readonly JoinKey StreamUrl = new JoinKey(SigKind.Serial, 1);
        internal static readonly JoinKey Multicast = new JoinKey(SigKind.Serial, 2);
        internal static readonly JoinKey VideoSourceJoin = new JoinKey(SigKind.Analog, 1);
        internal static readonly JoinKey ModeJoin = new JoinKey(SigKind.Analog, 2);

        /// <summary>BaseEvent IDs this simulation raises (OpenVP's own numbers). An HDMI input's sync change carries the input number
        /// in <see cref="BaseEventArgs.Index"/>.</summary>
        public const int StreamChangeEventId = 1, VideoSourceChangeEventId = 2, DeviceModeChangeEventId = 3, HdmiInputSyncEventId = 4;

        /// <summary>Digital join n: HDMI input n has sync (OpenVP's own numbering). Set it in the IP table to plug in a source.</summary>
        internal static JoinKey HdmiSyncJoin(uint input) => new JoinKey(SigKind.Digital, input);

        private readonly CrestronControlSystem _cs;
        private readonly System.Collections.Generic.Dictionary<JoinKey, object> _requested = new System.Collections.Generic.Dictionary<JoinKey, object>();
        private readonly System.Collections.Generic.Dictionary<JoinKey, object> _feedback = new System.Collections.Generic.Dictionary<JoinKey, object>();
        private CrestronCollection<ComPort> _comPorts;
        private JoinDevice _device;
        private DeviceConnection _connection;

        protected Dm100xStrBase(uint ipId, CrestronControlSystem cs, string model, eDeviceMode defaultMode, bool modeSelectable)
            : base(ipId, model)
        {
            _cs = cs;
            Model = model;
            ModeSelectable = modeSelectable;
            Mode = defaultMode;
            ResetFeedback();
        }

        /// <summary>The model, as the IP table shows it (DM-NVX-E30 ...).</summary>
        public string Model { get; }

        public CrestronControlSystem ControlSystem => _cs;

        internal bool ModeSelectable { get; }
        internal eDeviceMode Mode { get; private set; }

        public int NumberOfComPorts => 1;

        /// <summary>The endpoint's COM port(s). Usable once the endpoint is registered; see <see cref="ComPort"/>.</summary>
        public CrestronCollection<ComPort> ComPorts
        {
            get
            {
                if (_comPorts == null)
                {
                    var c = new CrestronCollection<ComPort>();
                    for (uint i = 1; i <= NumberOfComPorts; i++)
                        c.Add(i, new ComPort(i, $"IP-ID-{ID:X2}/COM-{i:00}", $"COM port {i} of {Model} IP ID {ID:X2}"));
                    _comPorts = c;
                }
                return _comPorts;
            }
        }

        public override bool IsOnline => _device?.Online ?? false;
        internal override JoinDevice ConnectedDevice => _device;

        /// <summary>The stream URL a simulated transmitter reports.</summary>
        internal string OwnStreamUrl => $"rtsp://nvx-ipid-{ID:x2}.openvp.invalid:554/live.sdp";
        internal string OwnMulticast => $"239.8.0.{ID}";

        protected override eDeviceRegistrationUnRegistrationResponse OnRegister()
        {
            if (ID < 3 || ID > 0xFE) return eDeviceRegistrationUnRegistrationResponse.InvalidId;
            var slot = OpenVPBridge.RequireSlot;
            if (slot.FindDevice(ID) is { } taken)
            {
                OpenVPBridge.Log("Warning", $"{Model} IP ID {ID:X2} not registered: the IP ID is already used by {taken.Type}");
                return eDeviceRegistrationUnRegistrationResponse.Failure;
            }
            _device = slot.RegisterDevice(ID, Model, string.IsNullOrEmpty(Description) || Description == Model ? Model + " (simulated)" : Description);
            lock (_feedback)
            {
                foreach (var p in _requested) _device.SetFeedback(p.Key, p.Value);
                foreach (var p in _feedback) _device.ReceiveInput(p.Key, p.Value);
            }
            _device.InputReceived += OnInputFromDevice;
            _device.OnlineChanged += OnDeviceOnline;
            foreach (var port in ComPorts) port.Register();
            OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2} registered: simulated {(Mode == eDeviceMode.Transmitter ? "transmitter" : "receiver")}, comes online now");
            // Online after the program's own setup has run, as a real endpoint connects a moment after registration.
            _connection = new DeviceConnection("Simulated NVX");
            OpenVPBridge.Post(() => _device?.AttachConnection(_connection));
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        protected override void OnUnregister()
        {
            if (_comPorts != null) foreach (var port in _comPorts) port.UnRegister();
            if (_device == null) return;
            _device.InputReceived -= OnInputFromDevice;
            _device.OnlineChanged -= OnDeviceOnline;
            if (_connection != null) _device.DetachConnection(_connection);
            OpenVPBridge.Slot?.UnregisterDevice(ID);
            _device = null;
        }

        private void OnDeviceOnline(JoinDevice dev, bool online) => OpenVPBridge.Post(() => RaiseOnline(online));

        /// <summary>Someone set a feedback value from outside (a test panel at this IP ID): tell the program, as hardware would.</summary>
        private void OnInputFromDevice(JoinDevice dev, JoinKey key, object value)
        {
            lock (_feedback) _feedback[key] = value;
            if (key.Kind == SigKind.Digital)
            {
                OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2}: HDMI input {key.Join} {((bool)value ? "has sync" : "lost sync")}");
                OpenVPBridge.Post(() => RaiseBaseEvent(HdmiInputSyncEventId, key.Join));
                return;
            }
            OpenVPBridge.Post(() => RaiseBaseEvent(EventFor(key)));
        }

        private static int EventFor(JoinKey key) => key == VideoSourceJoin ? VideoSourceChangeEventId : key == ModeJoin ? DeviceModeChangeEventId : StreamChangeEventId;

        // ---- ISigOwner: requests are what the program sets, feedback what the endpoint reports.

        object Crestron.SimplSharpPro.ISigOwner.Feedback(JoinKey key) => Requested(key);
        object Crestron.SimplSharpPro.ISigOwner.Input(JoinKey key) => Reported(key);
        void Crestron.SimplSharpPro.ISigOwner.SetFeedback(JoinKey key, object value) => Request(key, value);

        internal object Requested(JoinKey key) { lock (_feedback) return _requested.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        internal object Reported(JoinKey key) { lock (_feedback) return _feedback.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        /// <summary>The program asked for something: store it, then answer as the simulated endpoint.</summary>
        internal void Request(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_feedback) _requested[key] = value;
            _device?.SetFeedback(key, value);
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.in.{key}", key.Kind, value, "program");

            if (key == ModeJoin)
            {
                var mode = (eDeviceMode)(ushort)value;
                if (!ModeSelectable)
                {
                    OpenVPBridge.Log("Warning", $"{Model} IP ID {ID:X2}: its mode can't be changed (it is always a {(Mode == eDeviceMode.Transmitter ? "transmitter" : "receiver")}); DeviceMode = {mode} ignored");
                    return;
                }
                if (mode != eDeviceMode.Transmitter && mode != eDeviceMode.Receiver) return;
                if (mode != Mode) OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2}: now a {(mode == eDeviceMode.Transmitter ? "transmitter" : "receiver")}");
                Mode = mode;
                Report(ModeJoin, (ushort)mode);
                Report(StreamUrl, mode == eDeviceMode.Transmitter ? OwnStreamUrl : (string)Requested(StreamUrl));
                Report(Multicast, mode == eDeviceMode.Transmitter ? OwnMulticast : (string)Requested(Multicast));
            }
            else if (key == StreamUrl)
            {
                if (Mode == eDeviceMode.Transmitter)
                    OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2} is a transmitter: it keeps streaming at {OwnStreamUrl} (ServerUrl '{value}' noted)");
                else
                {
                    OpenVPBridge.Log("Info", (string)value == "" ? $"{Model} IP ID {ID:X2}: stream cleared" : $"{Model} IP ID {ID:X2}: now receiving {value}");
                    Report(StreamUrl, value);
                }
            }
            else if (key == Multicast)
            {
                if (Mode == eDeviceMode.Receiver) Report(Multicast, value);
            }
            else if (key == VideoSourceJoin)
                Report(VideoSourceJoin, value);
        }

        /// <summary>The simulated endpoint reports a value (only when it changes, as feedback does).</summary>
        private void Report(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_feedback)
            {
                if (_feedback.TryGetValue(key, out var old) && SigValue.AreEqual(old, value)) return;
                _feedback[key] = value;
            }
            if (_device != null) _device.ReceiveInput(key, value); // shows in the IP table, then raises BaseEvent via OnInputFromDevice
        }

        /// <summary>Gives a join its starting value, so the IP table lists it from the start (before Register).</summary>
        internal void Seed(JoinKey key, object value) { lock (_feedback) _feedback[key] = SigValue.Coerce(key.Kind, value); }

        private void ResetFeedback()
        {
            lock (_feedback)
            {
                _feedback[ModeJoin] = (ushort)Mode;
                _feedback[VideoSourceJoin] = (ushort)(Mode == eDeviceMode.Transmitter ? eSfpVideoSourceTypes.Hdmi1 : eSfpVideoSourceTypes.Stream);
                _feedback[StreamUrl] = Mode == eDeviceMode.Transmitter ? OwnStreamUrl : string.Empty;
                _feedback[Multicast] = Mode == eDeviceMode.Transmitter ? OwnMulticast : string.Empty;
            }
        }
    }

    /// <summary>Base of the DM-NVX endpoints. <see cref="Control"/> holds the stream, source and mode settings.</summary>
    public abstract class DmNvxBaseClass : Dm100xStrBase
    {
        protected DmNvxBaseClass(uint ipId, CrestronControlSystem cs, string model, eDeviceMode defaultMode, bool modeSelectable)
            : this(ipId, cs, model, defaultMode, modeSelectable, defaultMode == eDeviceMode.Receiver && !modeSelectable ? 0u : 2u) { }

        internal DmNvxBaseClass(uint ipId, CrestronControlSystem cs, string model, eDeviceMode defaultMode, bool modeSelectable, uint hdmiInputs)
            : base(ipId, cs, model, defaultMode, modeSelectable)
        {
            Control = new DmNvxControl(this);
            HdmiIn = new CrestronCollection<Crestron.SimplSharpPro.DeviceSupport.HdmiInWithColorSpaceMode>();
            for (uint i = 1; i <= hdmiInputs; i++) {
                HdmiIn.Add(i, new Crestron.SimplSharpPro.DeviceSupport.HdmiInWithColorSpaceMode(this, i, HdmiSyncJoin(i)));
                Seed(HdmiSyncJoin(i), false);
            }
        }

        public DmNvxControl Control { get; }

        /// <summary>The HDMI inputs (1-based; a decoder has none). No source is plugged in until you set the input's sync in the IP table:
        /// digital join 1 for HDMI 1, 2 for HDMI 2. The program then gets BaseEvent <see cref="Dm100xStrBase.HdmiInputSyncEventId"/>.</summary>
        public CrestronCollection<Crestron.SimplSharpPro.DeviceSupport.HdmiInWithColorSpaceMode> HdmiIn { get; }
    }

    /// <summary>The DM-NVX-35x family (350, 351, 352).</summary>
    public abstract class DmNvx35x : DmNvxBaseClass
    {
        internal DmNvx35x(uint ipId, CrestronControlSystem cs, string model) : base(ipId, cs, model, eDeviceMode.Transmitter, true, 2) { }
    }

    /// <summary>The DM-NVX-36x family (360, 363).</summary>
    public abstract class DmNvx36x : DmNvxBaseClass
    {
        internal DmNvx36x(uint ipId, CrestronControlSystem cs, string model) : base(ipId, cs, model, eDeviceMode.Transmitter, true, 2) { }
    }

    /// <summary>The DM-NVX-38x family (384, 385).</summary>
    public abstract class DmNvx38x : DmNvxBaseClass
    {
        internal DmNvx38x(uint ipId, CrestronControlSystem cs, string model) : base(ipId, cs, model, eDeviceMode.Transmitter, true, 2) { }
    }

    /// <summary>The DM-NVX-E3x encoders (E30): always transmitters, one HDMI input.</summary>
    public abstract class DmNvxE3x : DmNvxBaseClass
    {
        internal DmNvxE3x(uint ipId, CrestronControlSystem cs, string model) : base(ipId, cs, model, eDeviceMode.Transmitter, false, 1) { }
    }

    /// <summary>The DM-NVX-D3x decoders (D30): always receivers, no HDMI input.</summary>
    public abstract class DmNvxD3x : DmNvxBaseClass
    {
        internal DmNvxD3x(uint ipId, CrestronControlSystem cs, string model) : base(ipId, cs, model, eDeviceMode.Receiver, false, 0) { }
    }

    /// <summary>Video source settings of a streaming endpoint.</summary>
    public class DmfXx4kSfpControl : DmcStriControl
    {
        internal DmfXx4kSfpControl(Dm100xStrBase owner) : base(owner) { }

        public eSfpVideoSourceTypes VideoSource
        {
            set => Endpoint.Request(Dm100xStrBase.VideoSourceJoin, (ushort)value);
        }

        public eSfpVideoSourceTypes VideoSourceFeedback => (eSfpVideoSourceTypes)(ushort)Endpoint.Reported(Dm100xStrBase.VideoSourceJoin);
    }

    /// <summary>The NVX settings: stream URL and multicast address (from <see cref="DmcStriControl"/>), video source and device mode.</summary>
    public class DmNvxControl : DmfXx4kSfpControl
    {
        internal DmNvxControl(Dm100xStrBase owner) : base(owner) { }

        /// <summary>Transmitter or receiver. Only the configurable models (36x, 35x, 38x) change; the others keep their mode.</summary>
        public eDeviceMode DeviceMode
        {
            set => Endpoint.Request(Dm100xStrBase.ModeJoin, (ushort)value);
        }

        public eDeviceMode DeviceModeFeedback => (eDeviceMode)(ushort)Endpoint.Reported(Dm100xStrBase.ModeJoin);
    }

    // Models. Encoders (E) are always transmitters, decoders (D) always receivers; the others can be either.
    public class DmNvxE30 : DmNvxE3x { public DmNvxE30(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-E30") { } }
    public class DmNvxE202g : DmNvxBaseClass { public DmNvxE202g(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-E20-2G", eDeviceMode.Transmitter, false, 1) { } }
    public class DmNvxD30 : DmNvxD3x { public DmNvxD30(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-D30") { } }
    public class DmNvx350 : DmNvx35x { public DmNvx350(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-350") { } }
    public class DmNvx351 : DmNvx35x { public DmNvx351(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-351") { } }
    public class DmNvx352 : DmNvx35x { public DmNvx352(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-352") { } }
    public class DmNvx360 : DmNvx36x { public DmNvx360(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-360") { } }
    public class DmNvx363 : DmNvx36x { public DmNvx363(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-363") { } }
    public class DmNvx384 : DmNvx38x { public DmNvx384(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-384") { } }
    public class DmNvx385 : DmNvx38x { public DmNvx385(uint ipId, CrestronControlSystem cs) : base(ipId, cs, "DM-NVX-385") { } }
}

namespace Crestron.SimplSharpPro.DM.Cards
{
    using Crestron.SimplSharpPro.DM.Streaming;

    /// <summary>Stream settings every streaming endpoint has: the multicast address, requested and reported.</summary>
    public class DmcStrControl
    {
        internal DmcStrControl(Dm100xStrBase owner)
        {
            Endpoint = owner;
            MulticastAddress = new StringInputSig(owner, Dm100xStrBase.Multicast.Join);
            MulticastAddressFeedback = new StringOutputSig(owner, Dm100xStrBase.Multicast.Join);
        }

        internal Dm100xStrBase Endpoint { get; }

        public StringInputSig MulticastAddress { get; }
        public StringOutputSig MulticastAddressFeedback { get; }
    }

    /// <summary>Stream settings of a streaming endpoint: the stream (server) URL, and the multicast address (<see cref="DmcStrControl"/>).</summary>
    public class DmcStriControl : DmcStrControl
    {
        internal DmcStriControl(Dm100xStrBase owner) : base(owner)
        {
            ServerUrl = new StringInputSig(owner, Dm100xStrBase.StreamUrl.Join);
            ServerUrlFeedback = new StringOutputSig(owner, Dm100xStrBase.StreamUrl.Join);
        }

        /// <summary>A receiver's source stream (set it to a transmitter's <see cref="ServerUrlFeedback"/>); empty stops it.</summary>
        public StringInputSig ServerUrl { get; }
        /// <summary>A transmitter's own stream URL, or the stream a receiver is showing.</summary>
        public StringOutputSig ServerUrlFeedback { get; }
    }
}
