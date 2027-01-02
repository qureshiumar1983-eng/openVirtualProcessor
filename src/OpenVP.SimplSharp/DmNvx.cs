using System;
using Crestron.SimplSharpPro.DM.Cards;
using Crestron.SimplSharpProInternal;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace Crestron.SimplSharpPro.DM.Streaming
{
    /// <summary>Whether a configurable NVX endpoint (DM-NVX-36x, 35x, 38x) encodes or decodes.</summary>
    public enum eDeviceMode { Receiver = 0, Transmitter = 1 }

    /// <summary>What an NVX endpoint shows or sends. Values as the processor sends them (DM-NVX-360, observed with the CIP device probe).</summary>
    public enum eSfpVideoSourceTypes { Disable = 0, Hdmi1 = 1, Hdmi2 = 2, Stream = 3, Usbc1 = 11, Usbc2 = 12 }

    /// <summary>The audio source of a streaming card (<see cref="DmfXx4kSfpControl.AudioSource"/>). An NVX uses
    /// <see cref="DmNvxControl.eAudioSource"/> instead.</summary>
    public enum eSfpAudioSourceTypes { Disable = 0, Digital = 1, Analog = 2 }

    /// <summary>
    /// Base of the DM streaming endpoints. When no real endpoint is connected, each one is simulated: once registered it appears in
    /// the IP table at its IP ID, comes online, and answers what the program asks for the way the hardware does (a transmitter
    /// reports its stream URL; a receiver takes the URL it's given and reports it back). Requests and feedback are the device's
    /// joins in the IP table and debugger, numbered as a 4-series processor numbers them for a DM-NVX-360 (observed with the CIP
    /// device probe, docs/devices/dm-nvx-joins.md): serial 1 the stream URL, serial 4 the multicast address, analog 1 the device
    /// mode, analog 51 the video source, <c>c04.d1</c> HDMI input 1's sync. Its COM port is a virtual port named
    /// <c>IP-ID-xx/COM-01</c>, like the processor's.
    /// <para>A real endpoint that signs on over CIP at the IP ID takes over: the simulation stops answering and its connection
    /// leaves, so the program sees the real device's feedback, and its offline state when it disconnects.</para>
    /// </summary>
    public abstract class Dm100xStrBase : CrestronDevice, Crestron.SimplSharpPro.ISigOwner
    {
        // Device joins. The same number carries the request (processor → device) and the feedback (device → processor).
        internal static readonly JoinKey StartJoin = new JoinKey(SigKind.Digital, 1);           // Start() pulse; StartFeedback
        internal static readonly JoinKey StopJoin = new JoinKey(SigKind.Digital, 2);            // Stop() pulse; StopFeedback
        internal static readonly JoinKey DeviceReadyJoin = new JoinKey(SigKind.Digital, 4);     // DeviceReadyFeedback
        internal static readonly JoinKey MuteJoin = new JoinKey(SigKind.Digital, 6);            // AudioMute() pulse; AudioMutedFeedback
        internal static readonly JoinKey UnmuteJoin = new JoinKey(SigKind.Digital, 7);          // AudioUnmute() pulse; AudioUnmutedFeedback
        internal static readonly JoinKey ModeJoin = new JoinKey(SigKind.Analog, 1);             // DeviceMode
        internal static readonly JoinKey VideoSourceJoin = new JoinKey(SigKind.Analog, 51);     // VideoSource
        internal static readonly JoinKey ActiveVideoSourceJoin = new JoinKey(SigKind.Analog, 52); // ActiveVideoSourceFeedback
        internal static readonly JoinKey AudioSourceJoin = new JoinKey(SigKind.Analog, 61);     // AudioSource
        internal static readonly JoinKey ActiveAudioSourceJoin = new JoinKey(SigKind.Analog, 62); // ActiveAudioSourceFeedback
        internal static readonly JoinKey StreamUrl = new JoinKey(SigKind.Serial, 1);            // ServerUrl
        internal static readonly JoinKey StatusTextJoin = new JoinKey(SigKind.Serial, 2);       // StatusTextFeedback
        internal static readonly JoinKey Multicast = new JoinKey(SigKind.Serial, 4);            // MulticastAddress
        internal static readonly JoinKey NameJoin = new JoinKey(SigKind.Serial, 101);           // Name

        /// <summary>BaseEvent IDs (OpenVP's own numbers), chosen by the join that changed: a1 device mode, a51 video source, s1 and
        /// s4 the stream, an HDMI input's sync (with the input number in <see cref="BaseEventArgs.Index"/>), and
        /// <see cref="FeedbackChangeEventId"/> for any other feedback.</summary>
        public const int StreamChangeEventId = 1, VideoSourceChangeEventId = 2, DeviceModeChangeEventId = 3, HdmiInputSyncEventId = 4, FeedbackChangeEventId = 5;

        /// <summary>HDMI input n's component path. HdmiIn[1] is component 04 (observed). HdmiIn[2]'s component was never observed:
        /// <c>c05</c> is a guess (UNVERIFIED) until a real two-input NVX is checked.</summary>
        internal static string HdmiInComponent(uint input) => $"c{3 + input:X2}";

        /// <summary>HDMI input n's sync: digital 1 of its component (<c>c04.d1</c> for HDMI 1). Set it in the IP table to plug in a source.</summary>
        internal static JoinKey HdmiSyncJoin(uint input) => new JoinKey(SigKind.Digital, 1) { Component = HdmiInComponent(input) };

        /// <summary>The input number whose sync <paramref name="key"/> is, or 0.</summary>
        private static uint HdmiInputOf(JoinKey key)
        {
            if (key.Kind != SigKind.Digital || key.Join != 1 || key.SmartObject != 0 || key.Component is not { Length: 3 } c || c[0] != 'c') return 0;
            if (!uint.TryParse(c.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out var id)) return 0;
            return id >= 4 && id <= 5 ? id - 3 : 0;
        }

        private readonly CrestronControlSystem _cs;
        private readonly System.Collections.Generic.Dictionary<JoinKey, object> _requested = new System.Collections.Generic.Dictionary<JoinKey, object>();
        private readonly System.Collections.Generic.Dictionary<JoinKey, object> _feedback = new System.Collections.Generic.Dictionary<JoinKey, object>();
        private CrestronCollection<ComPort> _comPorts;
        private JoinDevice _device;
        private DeviceConnection _connection;
        private volatile bool _real;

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

        /// <summary>True once a real endpoint signed on at this IP ID: the simulation no longer answers.</summary>
        internal bool RealDeviceConnected => _real;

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
            // A real endpoint that connected before the program registered it waits in the IP table as a placeholder; that's ours.
            if (slot.FindDevice(ID) is { } taken && !taken.Type.StartsWith("Panel (waiting", StringComparison.Ordinal))
            {
                OpenVPBridge.Log("Warning", $"{Model} IP ID {ID:X2} not registered: the IP ID is already used by {taken.Type}");
                return eDeviceRegistrationUnRegistrationResponse.Failure;
            }
            _device = slot.RegisterDevice(ID, Model, string.IsNullOrEmpty(Description) || Description == Model ? Model + " (simulated)" : Description);
            _device.UsesComponents = true;
            lock (_feedback)
            {
                foreach (var p in _requested) _device.SetFeedback(p.Key, p.Value);
                foreach (var p in _feedback) _device.ReceiveInput(p.Key, p.Value, InputSource.Device);
            }
            _device.InputReceived += OnInputFromDevice;
            _device.OnlineChanged += OnDeviceOnline;
            _device.ConnectionAttached += OnConnectionAttached;
            foreach (var port in ComPorts) port.Register();
            _connection = new DeviceConnection("Simulated NVX");
            if (_device.ConnectionCount > 0)
            {
                TakeOver(_device.Connections[0]);
                return eDeviceRegistrationUnRegistrationResponse.Success;
            }
            OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2} registered: simulated {(Mode == eDeviceMode.Transmitter ? "transmitter" : "receiver")}, comes online now");
            // Online after the program's own setup has run, as a real endpoint connects a moment after registration.
            OpenVPBridge.Post(() => { if (!_real) _device?.AttachConnection(_connection); });
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        protected override void OnUnregister()
        {
            if (_comPorts != null) foreach (var port in _comPorts) port.UnRegister();
            if (_device == null) return;
            _device.InputReceived -= OnInputFromDevice;
            _device.OnlineChanged -= OnDeviceOnline;
            _device.ConnectionAttached -= OnConnectionAttached;
            if (_connection != null) _device.DetachConnection(_connection);
            OpenVPBridge.Slot?.UnregisterDevice(ID);
            _device = null;
            _real = false;
        }

        private void OnDeviceOnline(JoinDevice dev, bool online) => OpenVPBridge.Post(() => RaiseOnline(online));

        private void OnConnectionAttached(JoinDevice dev, DeviceConnection conn)
        {
            if (ReferenceEquals(conn, _connection) || _real) return;
            TakeOver(conn);
        }

        /// <summary>A real endpoint signed on: stop simulating. It attached before the simulation leaves, so the device stays online.</summary>
        private void TakeOver(DeviceConnection real)
        {
            _real = true;
            var dev = _device;
            if (dev == null) return;
            if (dev.Description.EndsWith(" (simulated)", StringComparison.Ordinal)) dev.Description = Model;
            dev.DetachConnection(_connection);
            OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2}: a real device connected ({real.Summary}); the simulation stops and the program now gets the device's own feedback");
        }

        /// <summary>A feedback value arrived: from the real endpoint, from the simulation, or set by hand in the IP table. Tell the program, as hardware would.</summary>
        private void OnInputFromDevice(JoinDevice dev, JoinKey key, object value)
        {
            lock (_feedback) _feedback[key] = value;
            var input = HdmiInputOf(key);
            if (input != 0)
            {
                OpenVPBridge.Log("Info", $"{Model} IP ID {ID:X2}: HDMI input {input} {((bool)value ? "has sync" : "lost sync")}");
                OpenVPBridge.Post(() => RaiseBaseEvent(HdmiInputSyncEventId, (int)input));
                return;
            }
            OpenVPBridge.Post(() => RaiseBaseEvent(EventFor(key)));
        }

        private static int EventFor(JoinKey key) =>
            key == ModeJoin ? DeviceModeChangeEventId
            : key == VideoSourceJoin ? VideoSourceChangeEventId
            : key == StreamUrl || key == Multicast ? StreamChangeEventId
            : FeedbackChangeEventId;

        // ---- ISigOwner: requests are what the program sets, feedback what the endpoint reports.

        object Crestron.SimplSharpPro.ISigOwner.Feedback(JoinKey key) => Requested(key);
        object Crestron.SimplSharpPro.ISigOwner.Input(JoinKey key) => Reported(key);
        void Crestron.SimplSharpPro.ISigOwner.SetFeedback(JoinKey key, object value) => Request(key, value);

        internal object Requested(JoinKey key) { lock (_feedback) return _requested.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        internal object Reported(JoinKey key) { lock (_feedback) return _feedback.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        /// <summary>A method such as Start(): sent as a pulse, true then false straight away, as the processor sends it.</summary>
        internal void Pulse(JoinKey key)
        {
            Request(key, true);
            Request(key, false);
        }

        /// <summary>The program asked for something: store it and send it to the endpoint; when simulated, answer as the endpoint.</summary>
        internal void Request(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_feedback) _requested[key] = value;
            _device?.SetFeedback(key, value);
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.in.{key}", key.Kind, value, "program");
            if (_real) return; // the real endpoint answers for itself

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
            {
                Report(VideoSourceJoin, value);
                Report(ActiveVideoSourceJoin, value);
            }
            else if (key == AudioSourceJoin)
            {
                Report(AudioSourceJoin, value);
                Report(ActiveAudioSourceJoin, value);
            }
            else if (key == NameJoin)
                Report(NameJoin, value);
            else if (key.Kind == SigKind.Digital && (bool)value)
            {
                // Methods act on the rising edge of their pulse.
                if (key == StartJoin || key == StopJoin)
                {
                    Report(StartJoin, key == StartJoin);
                    Report(StopJoin, key == StopJoin);
                }
                else if (key == MuteJoin || key == UnmuteJoin)
                {
                    Report(MuteJoin, key == MuteJoin);
                    Report(UnmuteJoin, key == UnmuteJoin);
                }
            }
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
            if (_device != null) _device.ReceiveInput(key, value, InputSource.Device); // shows in the IP table, then raises BaseEvent via OnInputFromDevice
        }

        /// <summary>Gives a join its starting value, so the IP table lists it from the start (before Register).</summary>
        internal void Seed(JoinKey key, object value) { lock (_feedback) _feedback[key] = SigValue.Coerce(key.Kind, value); }

        private void ResetFeedback()
        {
            lock (_feedback)
            {
                var tx = Mode == eDeviceMode.Transmitter;
                _feedback[ModeJoin] = (ushort)Mode;
                _feedback[VideoSourceJoin] = _feedback[ActiveVideoSourceJoin] = (ushort)(tx ? eSfpVideoSourceTypes.Hdmi1 : eSfpVideoSourceTypes.Stream);
                _feedback[StreamUrl] = tx ? OwnStreamUrl : string.Empty;
                _feedback[Multicast] = tx ? OwnMulticast : string.Empty;
                _feedback[DeviceReadyJoin] = SigValue.True;
                _feedback[StartJoin] = SigValue.Box(tx);
                _feedback[StopJoin] = SigValue.Box(!tx);
                _feedback[UnmuteJoin] = SigValue.True;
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
        /// <c>c04.d1</c> for HDMI 1, <c>c05.d1</c> for HDMI 2 (unverified, see <see cref="Dm100xStrBase.HdmiInComponent"/>). The program
        /// then gets BaseEvent <see cref="Dm100xStrBase.HdmiInputSyncEventId"/> with the input number.</summary>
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

    /// <summary>Audio mute of a streaming endpoint, on top of the stream settings (<see cref="DmcStriControl"/>).</summary>
    public class DmRmc100StrControl : DmcStriControl
    {
        internal DmRmc100StrControl(Dm100xStrBase owner) : base(owner)
        {
            AudioMutedFeedback = new BoolOutputSig(owner, Dm100xStrBase.MuteJoin.Join);
            AudioUnmutedFeedback = new BoolOutputSig(owner, Dm100xStrBase.UnmuteJoin.Join);
        }

        /// <summary>Mutes the audio (sent as a pulse on digital 6).</summary>
        public void AudioMute() => Endpoint.Pulse(Dm100xStrBase.MuteJoin);
        /// <summary>Unmutes the audio (sent as a pulse on digital 7).</summary>
        public void AudioUnmute() => Endpoint.Pulse(Dm100xStrBase.UnmuteJoin);

        public BoolOutputSig AudioMutedFeedback { get; }
        public BoolOutputSig AudioUnmutedFeedback { get; }
    }

    /// <summary>Video and audio source and name of a streaming endpoint.</summary>
    public class DmfXx4kSfpControl : DmRmc100StrControl
    {
        internal DmfXx4kSfpControl(Dm100xStrBase owner) : base(owner)
        {
            Name = new StringInputSig(owner, Dm100xStrBase.NameJoin.Join);
            NameFeedback = new StringOutputSig(owner, Dm100xStrBase.NameJoin.Join);
        }

        public eSfpVideoSourceTypes VideoSource
        {
            get => (eSfpVideoSourceTypes)(ushort)Endpoint.Requested(Dm100xStrBase.VideoSourceJoin);
            set => Endpoint.Request(Dm100xStrBase.VideoSourceJoin, (ushort)value);
        }

        public eSfpVideoSourceTypes VideoSourceFeedback => (eSfpVideoSourceTypes)(ushort)Endpoint.Reported(Dm100xStrBase.VideoSourceJoin);

        /// <summary>The audio source. OpenVP sends it on analog 61, the join an NVX uses for <see cref="DmNvxControl.AudioSource"/>
        /// (which hides this one); what this property sends on other devices was not observed.</summary>
        public eSfpAudioSourceTypes AudioSource
        {
            get => (eSfpAudioSourceTypes)(ushort)Endpoint.Requested(Dm100xStrBase.AudioSourceJoin);
            set => Endpoint.Request(Dm100xStrBase.AudioSourceJoin, (ushort)value);
        }

        public eSfpAudioSourceTypes AudioSourceFeedback => (eSfpAudioSourceTypes)(ushort)Endpoint.Reported(Dm100xStrBase.AudioSourceJoin);

        /// <summary>The endpoint's name (serial 101).</summary>
        public StringInputSig Name { get; }
        public StringOutputSig NameFeedback { get; }
    }

    /// <summary>The NVX settings: stream URL, multicast address and Start/Stop (from <see cref="DmcStriControl"/>), mute, video and
    /// audio source, device mode.</summary>
    public class DmNvxControl : DmfXx4kSfpControl
    {
        /// <summary>An NVX's audio source. Values as the processor sends them (DM-NVX-360, observed with the CIP device probe).</summary>
        public enum eAudioSource
        {
            Automatic = 0, NoAudioSelected = 0, AudioFollowsVideo = 0,
            Input1 = 1, Input2 = 2, AnalogAudio = 3, PrimaryStreamAudio = 4, SecondaryStreamAudio = 5, DmNaxAudio = 5,
            DanteAes67Audio = 6, Bts = 7, Usbc1 = 11, Usbc2 = 12, eArc = 21
        }

        internal DmNvxControl(Dm100xStrBase owner) : base(owner)
        {
            DeviceReadyFeedback = new BoolOutputSig(owner, Dm100xStrBase.DeviceReadyJoin.Join);
        }

        /// <summary>True once the endpoint has started up (digital 4).</summary>
        public BoolOutputSig DeviceReadyFeedback { get; }

        /// <summary>Transmitter or receiver. Only the configurable models (36x, 35x, 38x) change; the others keep their mode.</summary>
        public eDeviceMode DeviceMode
        {
            get => (eDeviceMode)(ushort)Endpoint.Requested(Dm100xStrBase.ModeJoin);
            set => Endpoint.Request(Dm100xStrBase.ModeJoin, (ushort)value);
        }

        public eDeviceMode DeviceModeFeedback => (eDeviceMode)(ushort)Endpoint.Reported(Dm100xStrBase.ModeJoin);

        /// <summary>The source the endpoint is showing (analog 52), which <see cref="DmfXx4kSfpControl.VideoSourceFeedback"/> may differ from.</summary>
        public eSfpVideoSourceTypes ActiveVideoSourceFeedback => (eSfpVideoSourceTypes)(ushort)Endpoint.Reported(Dm100xStrBase.ActiveVideoSourceJoin);

        /// <summary>The audio source (analog 61).</summary>
        public new eAudioSource AudioSource
        {
            get => (eAudioSource)(ushort)Endpoint.Requested(Dm100xStrBase.AudioSourceJoin);
            set => Endpoint.Request(Dm100xStrBase.AudioSourceJoin, (ushort)value);
        }

        public new eAudioSource AudioSourceFeedback => (eAudioSource)(ushort)Endpoint.Reported(Dm100xStrBase.AudioSourceJoin);

        /// <summary>The audio source in use (analog 62).</summary>
        public eAudioSource ActiveAudioSourceFeedback => (eAudioSource)(ushort)Endpoint.Reported(Dm100xStrBase.ActiveAudioSourceJoin);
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

    /// <summary>Stream settings every streaming endpoint has: the multicast address (serial 4) and Start/Stop (digital 1 and 2).</summary>
    public class DmcStrControl
    {
        internal DmcStrControl(Dm100xStrBase owner)
        {
            Endpoint = owner;
            MulticastAddress = new StringInputSig(owner, Dm100xStrBase.Multicast.Join);
            MulticastAddressFeedback = new StringOutputSig(owner, Dm100xStrBase.Multicast.Join);
            StartFeedback = new BoolOutputSig(owner, Dm100xStrBase.StartJoin.Join);
            StopFeedback = new BoolOutputSig(owner, Dm100xStrBase.StopJoin.Join);
        }

        internal Dm100xStrBase Endpoint { get; }

        public StringInputSig MulticastAddress { get; }
        public StringOutputSig MulticastAddressFeedback { get; }

        /// <summary>Starts the stream (sent as a pulse on digital 1).</summary>
        public void Start() => Endpoint.Pulse(Dm100xStrBase.StartJoin);
        /// <summary>Stops the stream (sent as a pulse on digital 2).</summary>
        public void Stop() => Endpoint.Pulse(Dm100xStrBase.StopJoin);

        public BoolOutputSig StartFeedback { get; }
        public BoolOutputSig StopFeedback { get; }
    }

    /// <summary>Stream settings of a streaming endpoint: the stream (server) URL and status text, and the multicast address and
    /// Start/Stop (<see cref="DmcStrControl"/>).</summary>
    public class DmcStriControl : DmcStrControl
    {
        internal DmcStriControl(Dm100xStrBase owner) : base(owner)
        {
            ServerUrl = new StringInputSig(owner, Dm100xStrBase.StreamUrl.Join);
            ServerUrlFeedback = new StringOutputSig(owner, Dm100xStrBase.StreamUrl.Join);
            StatusTextFeedback = new StringOutputSig(owner, Dm100xStrBase.StatusTextJoin.Join);
        }

        /// <summary>A receiver's source stream (set it to a transmitter's <see cref="ServerUrlFeedback"/>); empty stops it.</summary>
        public StringInputSig ServerUrl { get; }
        /// <summary>A transmitter's own stream URL, or the stream a receiver is showing.</summary>
        public StringOutputSig ServerUrlFeedback { get; }
        /// <summary>The endpoint's stream status as text (serial 2). The simulation leaves it empty; a real endpoint fills it in.</summary>
        public StringOutputSig StatusTextFeedback { get; }
    }
}
