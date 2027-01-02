using System;
using System.Collections.Generic;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpProInternal;
using OpenVP.Core;

namespace OpenVP.SimplSharp
{
    /// <summary>
    /// Base of the hardware OpenVP simulates for SIMPL# programs (DM switchers and receivers, partition sensors). Once registered the
    /// device appears in the IP table at its ID, comes online a moment after the program's setup, and answers what the program asks
    /// for the way the hardware does. Its joins in the IP table are its state: what the program asks for is the feedback side
    /// (program to device), what the device reports is the input side (device to program). Setting an input join in the IP table
    /// is how you play the hardware: plug in a source, close the partition, press a front-panel button.
    /// </summary>
    public abstract class SimulatedDevice : CrestronDevice, ISigOwner
    {
        private readonly Dictionary<JoinKey, object> _requested = new Dictionary<JoinKey, object>();
        private readonly Dictionary<JoinKey, object> _reported = new Dictionary<JoinKey, object>();
        private JoinDevice _device;
        private DeviceConnection _connection;
        private bool _onlineWithoutIpTable;

        internal SimulatedDevice(uint id, string model, CrestronControlSystem cs) : base(id, model)
        {
            Model = model;
            ControlSystem = cs;
        }

        /// <summary>The model, as the IP table shows it.</summary>
        internal string Model { get; }

        public CrestronControlSystem ControlSystem { get; }

        /// <summary>How the log names it: <c>HD-MD8X8-4KZ-E IP ID 0A</c>.</summary>
        internal virtual string Label => $"{Model} {IdKind} {ID:X2}";

        internal virtual string IdKind => "IP ID";

        /// <summary>A device that may run without its own row in the IP table (a Cresnet device whose ID an IP device already uses).</summary>
        internal virtual bool MayShareId => false;

        /// <summary>A device that is never in the IP table (a DM endpoint on a switcher output: it has no IP ID of its own).</summary>
        internal virtual bool NotInIpTable => false;

        /// <summary>Whether a real device that signs on over CIP at this IP ID takes over from the simulation. Only for devices whose
        /// joins are the real ones.</summary>
        internal virtual bool TakesRealDevice => false;

        /// <summary>True once a real device signed on at this IP ID: the simulation no longer answers.</summary>
        internal bool RealDeviceConnected { get; private set; }

        public override bool IsOnline => _device?.Online ?? _onlineWithoutIpTable;
        internal override JoinDevice ConnectedDevice => _device;

        protected override eDeviceRegistrationUnRegistrationResponse OnRegister()
        {
            var slot = OpenVPBridge.RequireSlot;
            if (!NotInIpTable)
            {
                if (ID < 3 || ID > 0xFE) return eDeviceRegistrationUnRegistrationResponse.InvalidId;
                // A real device that connected before the program registered it waits in the IP table as a placeholder; that's ours.
                if (slot.FindDevice(ID) is { } taken && !(TakesRealDevice && taken.Type.StartsWith("Panel (waiting", StringComparison.Ordinal)))
                {
                    if (!MayShareId)
                    {
                        OpenVPBridge.Log("Warning", $"{Label} not registered: the ID is already used by {taken.Type}");
                        return eDeviceRegistrationUnRegistrationResponse.Failure;
                    }
                    OpenVPBridge.Log("Warning", $"{Label}: IP ID {ID:X2} is taken by {taken.Type}, so this device runs without a row in the IP table " +
                        "(its state can't be set from there). Give it a free ID to control it from the IP table.");
                }
                else
                {
                    _device = slot.RegisterDevice(ID, Model, string.IsNullOrEmpty(Description) || Description == Model ? Model + " (simulated)" : Description);
                    lock (_reported)
                    {
                        foreach (var p in _requested) _device.SetFeedback(p.Key, p.Value);
                        foreach (var p in _reported) _device.ReceiveInput(p.Key, p.Value, InputSource.Device);
                    }
                    _device.InputReceived += OnInputFromDevice;
                    _device.OnlineChanged += OnDeviceOnline;
                    if (TakesRealDevice)
                    {
                        _device.UsesComponents = true;
                        _device.ConnectionAttached += OnConnectionAttached;
                    }
                }
            }
            AfterRegister();
            if (TakesRealDevice && _device?.ConnectionCount > 0)
            {
                TakeOver(_device.Connections[0]);
                return eDeviceRegistrationUnRegistrationResponse.Success;
            }
            OpenVPBridge.Log("Info", $"{Label} registered: simulated, comes online now{(_device != null ? ". " + Help : "")}");
            // Online after the program's own setup has run, as real hardware connects a moment after registration.
            if (_device != null)
            {
                _connection = new DeviceConnection("Simulated " + Model);
                OpenVPBridge.Post(() => { if (!RealDeviceConnected) _device?.AttachConnection(_connection); });
            }
            else
                OpenVPBridge.Post(() =>
                {
                    if (!Registered) return;
                    _onlineWithoutIpTable = true;
                    RaiseOnline(true);
                });
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        protected override void OnUnregister()
        {
            BeforeUnregister();
            _onlineWithoutIpTable = false;
            if (_device == null) return;
            _device.InputReceived -= OnInputFromDevice;
            _device.OnlineChanged -= OnDeviceOnline;
            _device.ConnectionAttached -= OnConnectionAttached;
            RealDeviceConnected = false;
            if (_connection != null) _device.DetachConnection(_connection);
            OpenVPBridge.Slot?.UnregisterDevice(ID);
            _device = null;
        }

        /// <summary>One line on which IP table joins do what, logged when the device registers.</summary>
        internal virtual string Help => string.Empty;

        internal virtual void AfterRegister() { }
        internal virtual void BeforeUnregister() { }

        private void OnConnectionAttached(JoinDevice dev, DeviceConnection conn)
        {
            if (!ReferenceEquals(conn, _connection) && !RealDeviceConnected) TakeOver(conn);
        }

        /// <summary>A real device signed on: stop simulating. It attached before the simulation leaves, so the device stays online.</summary>
        private void TakeOver(DeviceConnection real)
        {
            RealDeviceConnected = true;
            var dev = _device;
            if (dev == null) return;
            if (dev.Description.EndsWith(" (simulated)", StringComparison.Ordinal)) dev.Description = Model;
            if (_connection != null) dev.DetachConnection(_connection);
            OpenVPBridge.Log("Info", $"{Label}: a real device connected ({real.Summary}); the simulation stops and the program now gets the device's own feedback");
        }

        private void OnDeviceOnline(JoinDevice dev, bool online) => OpenVPBridge.Post(() => RaiseOnline(online));

        /// <summary>The device reported something (the simulation, or someone in the IP table): remember it, tell the program.</summary>
        private void OnInputFromDevice(JoinDevice dev, JoinKey key, object value)
        {
            lock (_reported) _reported[key] = value;
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.out.{key}", key.Kind, value, "device");
            OpenVPBridge.Post(() => Reported(key, value));
        }

        // ---- ISigOwner: input sigs are what the program asks for, output sigs what the device reports.

        object ISigOwner.Feedback(JoinKey key) => GetRequested(key);
        object ISigOwner.Input(JoinKey key) => GetReported(key);
        void ISigOwner.SetFeedback(JoinKey key, object value) => Request(key, value);

        internal object GetRequested(JoinKey key) { lock (_reported) return _requested.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        internal object GetReported(JoinKey key) { lock (_reported) return _reported.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }

        /// <summary>The program asked for something: store it (it shows in the IP table), then let the simulation answer.</summary>
        internal void Request(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_reported) _requested[key] = value;
            _device?.SetFeedback(key, value);
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IPID{ID:X2}.in.{key}", key.Kind, value, "program");
            Requested(key, value);
        }

        /// <summary>Gives a join its starting value without telling the program (before Register, or at power-up).</summary>
        internal void Seed(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_reported) _reported[key] = value;
        }

        /// <summary>The device reports a value. Only a change is reported, as feedback is; the program hears of it on the slot's thread.</summary>
        internal void Report(JoinKey key, object value)
        {
            value = SigValue.Coerce(key.Kind, value);
            lock (_reported)
            {
                if (_reported.TryGetValue(key, out var old) && SigValue.AreEqual(old, value) && key.Kind != SigKind.Serial) return;
                _reported[key] = value;
            }
            if (_device != null) _device.ReceiveInput(key, value, InputSource.Device); // shows in the IP table, then reaches Reported via OnInputFromDevice
            else if (Registered) OpenVPBridge.Post(() => Reported(key, value));
        }

        /// <summary>The program set an input sig (on the program's thread). Answer with <see cref="Report"/>.</summary>
        internal abstract void Requested(JoinKey key, object value);

        /// <summary>A reported value changed (on the slot's thread): raise the device's event.</summary>
        internal abstract void Reported(JoinKey key, object value);
    }
}
