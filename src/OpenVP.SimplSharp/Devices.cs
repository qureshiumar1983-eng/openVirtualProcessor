using System;
using System.Collections.Generic;
using OpenVP.Core;
using OpenVP.SimplSharp;
using Crestron.SimplSharpPro.DeviceSupport;

namespace Crestron.SimplSharpPro
{
    /// <summary>What Register and UnRegister return. <see cref="Success"/> is 2, as in compiled programs (they compare the result
    /// with that number); the other values are OpenVP's own.</summary>
    public enum eDeviceRegistrationUnRegistrationResponse
    {
        Failure = 1,
        Success = 2,
        ProductIdNotFound = 3,
        ParentRegistered = 4,
        ParentNotRegistered = 5,
        NoAvailableSlots = 6,
        DeviceAlreadyRegistered = 7,
        DeviceNotRegistered = 8,
        InvalidId = 9
    }

    /// <summary>Why <see cref="GenericBase.Register"/> failed (<see cref="NoFailure"/> when it didn't).</summary>
    public enum eDeviceRegistrationUnRegistrationFailureReason
    {
        NoFailure = 0,
        Failure = 1,
        ProductIdNotFound = 2,
        ParentRegistered = 3,
        ParentNotRegistered = 4,
        NoAvailableSlots = 5,
        DeviceAlreadyRegistered = 6,
        DeviceNotRegistered = 7,
        InvalidId = 8,
        IdInUse = 9
    }

    public enum eSigType { NA = 0, Bool = 1, UShort = 2, String = 3 }

    public enum eSigEvent { NA = 0, BoolChange = 1, UShortChange = 2, StringChange = 3 }

    public class OnlineOfflineEventArgs : EventArgs
    {
        public OnlineOfflineEventArgs(bool online) { DeviceOnLine = online; }
        public bool DeviceOnLine { get; }
    }

    public delegate void OnlineStatusChangeEventHandler(GenericBase currentDevice, OnlineOfflineEventArgs args);

    /// <summary>A device-specific change: <see cref="EventId"/> says what changed (each device class has its own numbers) and
    /// <see cref="Index"/> which input, output or port, when that matters.</summary>
    public class BaseEventArgs : EventArgs
    {
        public BaseEventArgs(int eventId, int index) { EventId = eventId; Index = index; }
        public BaseEventArgs(int eventId) : this(eventId, 0) { }
        public int EventId { get; }
        public int Index { get; }   // a signed int in compiled programs
    }

    public delegate void BaseEventHandler(GenericBase device, BaseEventArgs args);

    /// <summary>One connection to a device's IP ID (<see cref="GenericBase.ConnectedIpList"/>).</summary>
    public class ConnectedIpInformation
    {
        internal ConnectedIpInformation(string address, uint port, uint ipId) { DeviceIpAddress = address; DeviceIpPort = port; DeviceIpId = ipId; }

        /// <summary>The address the device (or panel) connected from.</summary>
        public string DeviceIpAddress { get; }
        public uint DeviceIpPort { get; }
        public uint DeviceIpId { get; }
        public override string ToString() => DeviceIpAddress;
    }

    /// <summary>Base of every device a program can register.</summary>
    public abstract class GenericBase
    {
        protected GenericBase(uint id, string description)
        {
            ID = id;
            Description = description;
            Name = GetType().Name;
        }

        public uint ID { get; }
        public virtual string Description { get; set; }
        public string Name { get; protected set; }
        public bool Registered { get; private set; }
        public virtual bool IsOnline => false;
        public eDeviceRegistrationUnRegistrationFailureReason RegistrationFailureReason { get; private set; }

        /// <summary>The slot's device behind this one, once registered (null for devices OpenVP doesn't connect).</summary>
        internal virtual JoinDevice ConnectedDevice => null;

        /// <summary>
        /// Who is connected to this device's IP ID: one entry per connection, with its address. A device OpenVP simulates on this
        /// machine shows as 127.0.0.1. Empty while nothing is connected.
        /// </summary>
        public System.Collections.ObjectModel.ReadOnlyCollection<ConnectedIpInformation> ConnectedIpList
        {
            get
            {
                var list = new List<ConnectedIpInformation>();
                if (ConnectedDevice is { } d)
                    foreach (var c in d.Connections)
                        list.Add(new ConnectedIpInformation(string.IsNullOrEmpty(c.RemoteAddress) ? "127.0.0.1" : c.RemoteAddress, (uint)Math.Max(0, c.RemotePort), ID));
                return list.AsReadOnly();
            }
        }

        public event OnlineStatusChangeEventHandler OnlineStatusChange;

        /// <summary>Device-specific changes (see <see cref="BaseEventArgs"/>).</summary>
        public event BaseEventHandler BaseEvent;

        public eDeviceRegistrationUnRegistrationResponse Register()
        {
            if (Registered) return eDeviceRegistrationUnRegistrationResponse.DeviceAlreadyRegistered;
            var result = OnRegister();
            Registered = result == eDeviceRegistrationUnRegistrationResponse.Success;
            RegistrationFailureReason = Registered ? eDeviceRegistrationUnRegistrationFailureReason.NoFailure : Reason(result);
            return result;
        }

        public eDeviceRegistrationUnRegistrationResponse UnRegister()
        {
            if (!Registered) return eDeviceRegistrationUnRegistrationResponse.DeviceNotRegistered;
            OnUnregister();
            Registered = false;
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        private static eDeviceRegistrationUnRegistrationFailureReason Reason(eDeviceRegistrationUnRegistrationResponse r) => r switch
        {
            eDeviceRegistrationUnRegistrationResponse.ProductIdNotFound => eDeviceRegistrationUnRegistrationFailureReason.ProductIdNotFound,
            eDeviceRegistrationUnRegistrationResponse.ParentRegistered => eDeviceRegistrationUnRegistrationFailureReason.ParentRegistered,
            eDeviceRegistrationUnRegistrationResponse.ParentNotRegistered => eDeviceRegistrationUnRegistrationFailureReason.ParentNotRegistered,
            eDeviceRegistrationUnRegistrationResponse.NoAvailableSlots => eDeviceRegistrationUnRegistrationFailureReason.NoAvailableSlots,
            eDeviceRegistrationUnRegistrationResponse.DeviceAlreadyRegistered => eDeviceRegistrationUnRegistrationFailureReason.DeviceAlreadyRegistered,
            eDeviceRegistrationUnRegistrationResponse.DeviceNotRegistered => eDeviceRegistrationUnRegistrationFailureReason.DeviceNotRegistered,
            eDeviceRegistrationUnRegistrationResponse.InvalidId => eDeviceRegistrationUnRegistrationFailureReason.InvalidId,
            _ => eDeviceRegistrationUnRegistrationFailureReason.Failure
        };

        protected virtual eDeviceRegistrationUnRegistrationResponse OnRegister() => eDeviceRegistrationUnRegistrationResponse.Success;
        protected virtual void OnUnregister() { }

        protected void RaiseOnline(bool online) => OnlineStatusChange?.Invoke(this, new OnlineOfflineEventArgs(online));

        protected void RaiseBaseEvent(int eventId, int index = 0) => BaseEvent?.Invoke(this, new BaseEventArgs(eventId, index));

        public override string ToString() => $"{Name} ID {ID:X2}";
    }

    public abstract class GenericDevice : GenericBase
    {
        protected GenericDevice(uint id, string description) : base(id, description) { }
    }
}

namespace Crestron.SimplSharpProInternal
{
    using Crestron.SimplSharpPro;

    /// <summary>Base of the devices a program creates and registers itself (<see cref="CrestronDevice"/>).</summary>
    public abstract class DeviceBasis : GenericDevice
    {
        protected DeviceBasis(uint id, string description) : base(id, description) { }

        /// <summary>Why the last Register() failed (<see cref="eDeviceRegistrationUnRegistrationFailureReason.NoFailure"/> when it didn't).
        /// The same value as <see cref="GenericBase.RegistrationFailureReason"/>.</summary>
        public eDeviceRegistrationUnRegistrationFailureReason DeviceRegistrationFailureReason => RegistrationFailureReason;
    }

    /// <summary>Base of devices a program creates itself and registers (COM and IR ports, DM switchers and endpoints).</summary>
    public abstract class CrestronDevice : DeviceBasis
    {
        protected CrestronDevice(uint id, string description) : base(id, description) { }

        public new eDeviceRegistrationUnRegistrationResponse Register() => base.Register();
        public new eDeviceRegistrationUnRegistrationResponse UnRegister() => base.UnRegister();
    }
}

namespace Crestron.SimplSharpPro
{
    // ------------------------------------------------------------------ sigs

    /// <summary>Where a sig's value lives: a panel or EISC (<see cref="BasicTriList"/>), one of its smart objects, or a device
    /// that keeps its own state (an NVX endpoint).</summary>
    internal interface ISigOwner
    {
        object Feedback(JoinKey key);
        object Input(JoinKey key);
        void SetFeedback(JoinKey key, object value);
    }

    public abstract class Sig
    {
        internal Sig(ISigOwner owner, eSigType type, uint number, uint smartObject = 0)
        {
            Owner = owner;
            Type = type;
            Number = number;
            SmartObject = smartObject;
        }

        internal ISigOwner Owner { get; }
        internal uint SmartObject { get; }

        /// <summary>For a join of one of the device's components (a DM-NVX's HDMI input), the component's CIP path, as in
        /// <see cref="JoinKey.Component"/> ("c04"). Null for the device's own joins.</summary>
        internal string Component { get; set; }
        public uint Number { get; }
        public eSigType Type { get; }
        public string Name { get; set; } = string.Empty;
        public object UserObject { get; set; }

        /// <summary>For output sigs: the value delivered with the most recent SigChange, so handlers see
        /// the value the event carried even if newer input is already queued.</summary>
        internal object Delivered { get; set; }

        internal JoinKey Key => new JoinKey(Type switch
        {
            eSigType.Bool => SigKind.Digital,
            eSigType.UShort => SigKind.Analog,
            _ => SigKind.Serial
        }, Number, SmartObject) { Component = Component };

        public virtual bool BoolValue { get => false; set => throw new InvalidOperationException("This sig is read-only."); }
        public virtual ushort UShortValue { get => 0; set => throw new InvalidOperationException("This sig is read-only."); }
        public virtual string StringValue { get => string.Empty; set => throw new InvalidOperationException("This sig is read-only."); }
        public short ShortValue { get => unchecked((short)UShortValue); set => UShortValue = unchecked((ushort)value); }

        public override string ToString() => $"{Type} {Number} = {(Type == eSigType.Bool ? BoolValue : Type == eSigType.UShort ? UShortValue : (object)StringValue)}";
    }

    /// <summary>Program to device (feedback). Setting the value updates the panel.</summary>
    public class BoolInputSig : Sig
    {
        internal BoolInputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.Bool, n, so) { }
        public override bool BoolValue
        {
            get => (bool)Owner.Feedback(Key);
            set => Owner.SetFeedback(Key, value);
        }

        public void Pulse() => Pulse(100);

        public void Pulse(int ms)
        {
            BoolValue = true;
            var timer = default(Crestron.SimplSharp.CTimer);
            timer = new Crestron.SimplSharp.CTimer(_ => { BoolValue = false; timer?.Dispose(); }, ms);
        }
    }

    public class UShortInputSig : Sig
    {
        internal UShortInputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.UShort, n, so) { }
        public override ushort UShortValue
        {
            get => (ushort)Owner.Feedback(Key);
            set => Owner.SetFeedback(Key, value);
        }
    }

    public class StringInputSig : Sig
    {
        internal StringInputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.String, n, so) { }
        public override string StringValue
        {
            get => (string)Owner.Feedback(Key);
            set => Owner.SetFeedback(Key, value ?? string.Empty);
        }
    }

    /// <summary>Device to program (press, value, text). Read-only.</summary>
    public class BoolOutputSig : Sig
    {
        internal BoolOutputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.Bool, n, so) { }
        public override bool BoolValue { get => (bool)(Delivered ?? Owner.Input(Key)); set => throw new InvalidOperationException("Output sigs are read-only."); }
    }

    public class UShortOutputSig : Sig
    {
        internal UShortOutputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.UShort, n, so) { }
        public override ushort UShortValue { get => (ushort)(Delivered ?? Owner.Input(Key)); set => throw new InvalidOperationException("Output sigs are read-only."); }
    }

    public class StringOutputSig : Sig
    {
        internal StringOutputSig(ISigOwner o, uint n, uint so = 0) : base(o, eSigType.String, n, so) { }
        public override string StringValue { get => (string)(Delivered ?? Owner.Input(Key)); set => throw new InvalidOperationException("Output sigs are read-only."); }
    }

    public class SigEventArgs : EventArgs
    {
        public SigEventArgs(Sig sig, eSigEvent evt) { Sig = sig; Event = evt; }
        public Sig Sig { get; }
        public eSigEvent Event { get; }
    }

    /// <summary>Indexed by join number (1-based), created on first use.</summary>
    public abstract class SigCollectionBase<T> : IEnumerable<T> where T : Sig
    {
        private readonly Dictionary<uint, T> _sigs = new Dictionary<uint, T>();
        private readonly Func<uint, T> _factory;
        private readonly uint _max;

        internal SigCollectionBase(Func<uint, T> factory, uint max) { _factory = factory; _max = max; }

        public T this[uint join]
        {
            get
            {
                if (join == 0 || join > _max) throw new IndexOutOfRangeException($"Join {join} is outside 1–{_max}.");
                lock (_sigs)
                {
                    if (!_sigs.TryGetValue(join, out var s)) _sigs[join] = s = _factory(join);
                    return s;
                }
            }
        }

        public uint Count => _max;

        public IEnumerator<T> GetEnumerator()
        {
            for (uint i = 1; i <= _max; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class DeviceBooleanInputCollection : SigCollectionBase<BoolInputSig> { internal DeviceBooleanInputCollection(Func<uint, BoolInputSig> f, uint m) : base(f, m) { } }
    public class DeviceUShortInputCollection : SigCollectionBase<UShortInputSig> { internal DeviceUShortInputCollection(Func<uint, UShortInputSig> f, uint m) : base(f, m) { } }
    public class DeviceStringInputCollection : SigCollectionBase<StringInputSig> { internal DeviceStringInputCollection(Func<uint, StringInputSig> f, uint m) : base(f, m) { } }
    public class DeviceBooleanOutputCollection : SigCollectionBase<BoolOutputSig> { internal DeviceBooleanOutputCollection(Func<uint, BoolOutputSig> f, uint m) : base(f, m) { } }
    public class DeviceUShortOutputCollection : SigCollectionBase<UShortOutputSig> { internal DeviceUShortOutputCollection(Func<uint, UShortOutputSig> f, uint m) : base(f, m) { } }
    public class DeviceStringOutputCollection : SigCollectionBase<StringOutputSig> { internal DeviceStringOutputCollection(Func<uint, StringOutputSig> f, uint m) : base(f, m) { } }
}

namespace Crestron.SimplSharpPro.DeviceSupport
{
    using Crestron.SimplSharpPro;

    public delegate void SigEventHandler(BasicTriList currentDevice, SigEventArgs args);

    /// <summary>
    /// A device with digital, analog and serial joins in both directions: touch panels, XPanels and EISCs.
    /// Inputs = program to device (feedback); outputs = device to program (presses).
    /// </summary>
    public abstract class BasicTriList : GenericDevice, ISigOwner
    {
        public const uint MaxJoins = 65535;
        private readonly CrestronControlSystem _cs;
        private JoinDevice _device;

        protected BasicTriList(uint ipId, CrestronControlSystem controlSystem, string description = null)
            : base(ipId, description ?? string.Empty)
        {
            _cs = controlSystem;
            BooleanInput = new DeviceBooleanInputCollection(n => new BoolInputSig(this, n), MaxJoins);
            UShortInput = new DeviceUShortInputCollection(n => new UShortInputSig(this, n), MaxJoins);
            StringInput = new DeviceStringInputCollection(n => new StringInputSig(this, n), MaxJoins);
            BooleanOutput = new DeviceBooleanOutputCollection(n => new BoolOutputSig(this, n), MaxJoins);
            UShortOutput = new DeviceUShortOutputCollection(n => new UShortOutputSig(this, n), MaxJoins);
            StringOutput = new DeviceStringOutputCollection(n => new StringOutputSig(this, n), MaxJoins);
        }

        public DeviceBooleanInputCollection BooleanInput { get; }
        public DeviceUShortInputCollection UShortInput { get; }
        public DeviceStringInputCollection StringInput { get; }
        public DeviceBooleanOutputCollection BooleanOutput { get; }
        public DeviceUShortOutputCollection UShortOutput { get; }
        public DeviceStringOutputCollection StringOutput { get; }

        public CrestronControlSystem ControlSystem => _cs;

        public event SigEventHandler SigChange;

        public override bool IsOnline => _device?.Online ?? false;
        internal override JoinDevice ConnectedDevice => _device;

        /// <summary>Device type name shown in the IP table.</summary>
        protected virtual string DeviceTypeName => GetType().Name;

        /// <summary>The OpenVP device backing this object (null until registered).</summary>
        protected JoinDevice Device => _device;

        protected override eDeviceRegistrationUnRegistrationResponse OnRegister()
        {
            if (ID == 0 || ID > 0xFE) return eDeviceRegistrationUnRegistrationResponse.InvalidId;
            var slot = OpenVPBridge.RequireSlot;
            _device = slot.RegisterDevice(ID, DeviceTypeName, Description);
            _device.InputReceived += OnInputFromDevice;
            _device.OnlineChanged += OnDeviceOnline;
            AfterRegister(slot);
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        protected virtual void AfterRegister(ProgramSlot slot) { }

        protected override void OnUnregister()
        {
            if (_device == null) return;
            _device.InputReceived -= OnInputFromDevice;
            _device.OnlineChanged -= OnDeviceOnline;
            BeforeUnregister(OpenVPBridge.Slot);
            OpenVPBridge.Slot?.UnregisterDevice(ID);
            _device = null;
        }

        protected virtual void BeforeUnregister(ProgramSlot slot) { }

        object ISigOwner.Feedback(JoinKey key) => Feedback(key);
        object ISigOwner.Input(JoinKey key) => Input(key);
        void ISigOwner.SetFeedback(JoinKey key, object value) => SetFeedback(key, value);

        internal object Feedback(JoinKey key) => _device?.GetFeedback(key) ?? SigValue.Default(key.Kind);

        internal object Input(JoinKey key) => _device?.GetInput(key) ?? SigValue.Default(key.Kind);

        internal void SetFeedback(JoinKey key, object value)
        {
            if (_device == null)
            {
                OpenVPBridge.Log("Warning", $"{this}: set {key} before Register(); value ignored.");
                return;
            }
            _device.SetFeedback(key, value);
            // Only build the trace name when someone is listening.
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.in.{key}", key.Kind, value, "program");
        }

        private void OnInputFromDevice(JoinDevice dev, JoinKey key, object value)
        {
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.out.{key}", key.Kind, value, "device");
            if (key.SmartObject != 0)
            {
                OpenVPBridge.Post(() => DeliverSmartObjectInput(key, value));
                return;
            }
            // Kind and join ride in the int so no closure is allocated per press.
            OpenVPBridge.Post(static (d, v, packed) => ((BasicTriList)d!).DeliverInput((SigKind)(packed >>> 30), (uint)(packed & 0x3FFFFFFF), v!),
                this, value, (int)(((uint)key.Kind << 30) | (key.Join & 0x3FFFFFFFu)));
        }

        private void DeliverInput(SigKind kind, uint join, object value)
        {
            Sig sig = kind switch
            {
                SigKind.Digital => BooleanOutput[join],
                SigKind.Analog => UShortOutput[join],
                _ => StringOutput[join]
            };
            sig.Delivered = value;
            var evt = kind switch
            {
                SigKind.Digital => eSigEvent.BoolChange,
                SigKind.Analog => eSigEvent.UShortChange,
                _ => eSigEvent.StringChange
            };
            SigChange?.Invoke(this, new SigEventArgs(sig, evt));
            DeliverReserved(new JoinKey(kind, join), value);
        }

        /// <summary>For a device whose reserved joins have names (a Flex system's extenders): tell those too.</summary>
        internal virtual void DeliverReserved(JoinKey key, object value) { }

        /// <summary>A join of one of the panel's smart objects changed (only panels with smart objects get them).</summary>
        internal virtual void DeliverSmartObjectInput(JoinKey key, object value) { }

        private void OnDeviceOnline(JoinDevice dev, bool online) => OpenVPBridge.Post(() => RaiseOnline(online));
    }

    public abstract class BasicTriListWithSmartObject : BasicTriList
    {
        protected BasicTriListWithSmartObject(uint ipId, CrestronControlSystem cs, string description = null)
            : base(ipId, cs, description)
        {
            SmartObjects = new SmartObjectCollection(id => new SmartObject(this, id));
        }

        /// <summary>The panel's smart objects by ID. On a processor they come from the panel's .sgd file (or CH5 contract);
        /// here one is made the first time the program asks for it, so no file is needed.</summary>
        public SmartObjectCollection SmartObjects { get; }

        public int LoadSmartObjects(string sgdFilePath)
        {
            OpenVPBridge.Log("Info", $"{this}: LoadSmartObjects('{sgdFilePath}'): OpenVP doesn't read .sgd files; each smart object is made when the program first uses it.");
            return 0;
        }

        internal override void DeliverSmartObjectInput(JoinKey key, object value) => SmartObjects[key.SmartObject].Deliver(key, value);
    }
}

namespace Crestron.SimplSharpPro
{
    using Crestron.SimplSharpPro.DeviceSupport;

    /// <summary>A smart object's sig changed: <see cref="SigEventArgs.Sig"/> is the sig, <see cref="SmartObjectArgs"/> the object.</summary>
    public class SmartObjectEventArgs : SigEventArgs
    {
        public SmartObjectEventArgs(SmartObject smartObject, Sig sig, eSigEvent evt) : base(sig, evt) { SmartObjectArgs = smartObject; }
        public SmartObject SmartObjectArgs { get; }
    }

    public delegate void SmartObjectSigChangeEventHandler(GenericBase currentDevice, SmartObjectEventArgs args);

    /// <summary>
    /// A Smart Graphics object on a panel (a list, keypad, D-pad, or a CH5 contract's component). It has its own join numbers;
    /// they travel to the panel tagged with the object's ID, as Smart Graphics joins do over CIP.
    /// </summary>
    public class SmartObject
    {
        internal SmartObject(BasicTriListWithSmartObject device, uint id)
        {
            Device = device;
            ID = id;
            const uint max = BasicTriList.MaxJoins;
            BooleanInput = new DeviceBooleanInputCollection(n => new BoolInputSig(device, n, id), max);
            UShortInput = new DeviceUShortInputCollection(n => new UShortInputSig(device, n, id), max);
            StringInput = new DeviceStringInputCollection(n => new StringInputSig(device, n, id), max);
            BooleanOutput = new DeviceBooleanOutputCollection(n => new BoolOutputSig(device, n, id), max);
            UShortOutput = new DeviceUShortOutputCollection(n => new UShortOutputSig(device, n, id), max);
            StringOutput = new DeviceStringOutputCollection(n => new StringOutputSig(device, n, id), max);
        }

        public uint ID { get; }
        public BasicTriListWithSmartObject Device { get; }
        public object UserObject { get; set; }

        public DeviceBooleanInputCollection BooleanInput { get; }
        public DeviceUShortInputCollection UShortInput { get; }
        public DeviceStringInputCollection StringInput { get; }
        public DeviceBooleanOutputCollection BooleanOutput { get; }
        public DeviceUShortOutputCollection UShortOutput { get; }
        public DeviceStringOutputCollection StringOutput { get; }

        public event SmartObjectSigChangeEventHandler SigChange;

        /// <summary>A join of this object came from the panel (on the slot's thread).</summary>
        internal void Deliver(JoinKey key, object value)
        {
            Sig sig = key.Kind switch
            {
                SigKind.Digital => BooleanOutput[key.Join],
                SigKind.Analog => UShortOutput[key.Join],
                _ => StringOutput[key.Join]
            };
            sig.Delivered = value;
            var evt = key.Kind switch
            {
                SigKind.Digital => eSigEvent.BoolChange,
                SigKind.Analog => eSigEvent.UShortChange,
                _ => eSigEvent.StringChange
            };
            SigChange?.Invoke(Device, new SmartObjectEventArgs(this, sig, evt));
        }

        public override string ToString() => $"Smart object {ID} on {Device}";
    }

    /// <summary>A panel's smart objects by ID.</summary>
    public class SmartObjectCollection : ReadOnlyCollection<uint, SmartObject>
    {
        internal SmartObjectCollection(Func<uint, SmartObject> create) : base(create) { }
    }
}
