using System;
using System.Collections;
using System.Collections.Generic;
using OpenVP.Core;
using OpenVP.SimplSharp;

namespace Crestron.SimplSharpPro
{
    public class ComPortSerialDataEventArgs : EventArgs
    {
        public ComPortSerialDataEventArgs(string data) { SerialData = data; }
        public string SerialData { get; }
    }

    public delegate void ComPortDataReceivedEvent(ComPort receivingComPort, ComPortSerialDataEventArgs args);

    /// <summary>
    /// A read-only collection keyed by number (ports, smart objects). <see cref="this[TKey]"/> throws for a key it doesn't hold,
    /// unless the owner creates items on demand (smart objects are made the first time a program asks for one).
    /// </summary>
    public class ReadOnlyCollection<TKey, TValue> : IEnumerable<TValue>
    {
        private readonly SortedDictionary<TKey, TValue> _items = new SortedDictionary<TKey, TValue>();
        private readonly Func<TKey, TValue> _create;

        internal ReadOnlyCollection() { }
        internal ReadOnlyCollection(Func<TKey, TValue> create) { _create = create; }

        internal void Add(TKey key, TValue item) { lock (_items) _items[key] = item; }

        public TValue this[TKey key]
        {
            get
            {
                lock (_items)
                {
                    if (_items.TryGetValue(key, out var v)) return v;
                    if (_create == null) throw new ArgumentOutOfRangeException(nameof(key), $"There is no item {key}.");
                    return _items[key] = _create(key);
                }
            }
        }

        public int Count { get { lock (_items) return _items.Count; } }
        public bool Contains(TKey key) { lock (_items) return _items.ContainsKey(key); }
        public bool TryGetValue(TKey key, out TValue value) { lock (_items) return _items.TryGetValue(key, out value); }
        public IEnumerable<TKey> Keys { get { lock (_items) return new List<TKey>(_items.Keys); } }
        public IEnumerator<TValue> GetEnumerator() { List<TValue> copy; lock (_items) copy = new List<TValue>(_items.Values); return copy.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A collection indexed by port number (1-based), as on a processor.</summary>
    public class CrestronCollection<T> : ReadOnlyCollection<uint, T>
    {
        internal CrestronCollection() { }
    }

    /// <summary>
    /// A COM port of the (virtual) control processor. OpenVP has no serial hardware: what the program sends is logged, shown in the
    /// slot's COM terminal and answered by a device simulator attached to the port ("COM-01" ...), if there is one. Received text
    /// arrives on <see cref="SerialDataReceived"/> on the slot's thread.
    /// </summary>
    public class ComPort : IDisposable
    {
        /// <summary>Baud rates. The values are flags, as in compiled programs (9600 is 256, 19200 is 1024, 115200 is 65536),
        /// not the rate itself; the log reads the rate from the name.</summary>
        public enum eComBaudRates
        {
            ComspecBaudRate300 = 1, ComspecBaudRate600 = 2, ComspecBaudRate1200 = 4, ComspecBaudRate1800 = 8, ComspecBaudRate2400 = 16,
            ComspecBaudRate3600 = 32, ComspecBaudRate4800 = 64, ComspecBaudRate7200 = 128, ComspecBaudRate9600 = 256, ComspecBaudRate14400 = 512,
            ComspecBaudRate19200 = 1024, ComspecBaudRate28800 = 2048, ComspecBaudRate38400 = 4096, ComspecBaudRate57600 = 16384, ComspecBaudRate115200 = 65536,
        }
        public enum eComDataBits { ComspecDataBits7 = 7, ComspecDataBits8 = 8 }
        public enum eComParityType { ComspecParityNone = 0, ComspecParityOdd = 1, ComspecParityEven = 2 }
        public enum eComStopBits { ComspecStopBits1 = 1, ComspecStopBits2 = 2 }
        public enum eComProtocolType { ComspecProtocolRS232 = 0, ComspecProtocolRS422 = 1, ComspecProtocolRS485 = 2 }
        public enum eComHardwareHandshakeType { ComspecHardwareHandshakeNone = 0, ComspecHardwareHandshakeRTS = 1, ComspecHardwareHandshakeCTS = 2, ComspecHardwareHandshakeRTSCTS = 3 }
        public enum eComSoftwareHandshakeType { ComspecSoftwareHandshakeNone = 0, ComspecSoftwareHandshakeXON = 1, ComspecSoftwareHandshakeXONT = 2, ComspecSoftwareHandshakeXONR = 3 }
        public enum eComPortSetErrorCodes { Success = 0, Failure = 1 }

        public struct ComPortSpec
        {
            public eComBaudRates BaudRate { get; set; }
            public eComDataBits DataBits { get; set; }
            public eComParityType Parity { get; set; }
            public eComStopBits StopBits { get; set; }
            public eComProtocolType Protocol { get; set; }
            public eComHardwareHandshakeType HardwareHandShake { get; set; }
            public eComSoftwareHandshakeType SoftwareHandshake { get; set; }
        }

        private PortChannel _channel;
        private ComPortSpec _spec;

        internal ComPort(uint number) : this(number, $"COM-{number:00}", $"COM processor port {number}") { }

        /// <param name="key">The port's path, as comports.json and simulators name it (<c>COM-01</c>, <c>IP-ID-11/COM-01</c>).</param>
        /// <param name="label">How the log and the COM terminal name it.</param>
        internal ComPort(uint number, string key, string label)
        {
            ID = number;
            Key = key;
            Label = label;
            Name = $"COM port {number}";
            OpenVPBridge.Track(this);
        }

        internal string Label { get; }

        public uint ID { get; }
        public string Name { get; }
        public bool Registered { get; private set; }
        public string RegistrationFailureReason { get; private set; }
        internal string Key { get; }
        public ComPortSpec Spec => _spec;

        public event ComPortDataReceivedEvent SerialDataReceived;

        public eComPortSetErrorCodes SetComPortSpec(ComPortSpec spec)
        {
            _spec = spec;
            OpenVPBridge.Log("Info", $"{Label} set to {Describe(spec)} (no serial hardware: the settings are noted, the text is sent as is)");
            return eComPortSetErrorCodes.Success;
        }

        /// <summary>The settings as separate values. Returns 0 (success).</summary>
        public int SetComPortSpec(eComBaudRates baudRate, eComDataBits numberOfDataBits, eComParityType parityType, eComStopBits numberOfStopBits,
            eComProtocolType protocolType, eComHardwareHandshakeType hardwareHandShake, eComSoftwareHandshakeType softwareHandshake, bool reportCTSChanges)
        {
            SetComPortSpec(new ComPortSpec
            {
                BaudRate = baudRate, DataBits = numberOfDataBits, Parity = parityType, StopBits = numberOfStopBits,
                Protocol = protocolType, HardwareHandShake = hardwareHandShake, SoftwareHandshake = softwareHandshake
            });
            return 0;
        }

        private static string Describe(ComPortSpec s)
        {
            var parity = s.Parity switch { eComParityType.ComspecParityOdd => "O", eComParityType.ComspecParityEven => "E", _ => "N" };
            var proto = s.Protocol switch { eComProtocolType.ComspecProtocolRS422 => "RS-422", eComProtocolType.ComspecProtocolRS485 => "RS-485", _ => "RS-232" };
            var name = s.BaudRate.ToString();
            var baud = name.StartsWith("ComspecBaudRate") ? name.Substring("ComspecBaudRate".Length) : $"baud code {(int)s.BaudRate}";
            return $"{baud} {(int)s.DataBits}{parity}{(int)s.StopBits} {proto}";
        }

        public eDeviceRegistrationUnRegistrationResponse Register()
        {
            if (Registered) return eDeviceRegistrationUnRegistrationResponse.DeviceAlreadyRegistered;
            var slot = OpenVPBridge.Slot;
            if (slot == null) { RegistrationFailureReason = "no slot"; return eDeviceRegistrationUnRegistrationResponse.Failure; }
            _channel = slot.Io.Ports.Open(Key, Label, Received);
            Registered = true;
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        public eDeviceRegistrationUnRegistrationResponse UnRegister()
        {
            if (!Registered) return eDeviceRegistrationUnRegistrationResponse.DeviceNotRegistered;
            Registered = false;
            OpenVPBridge.Slot?.Io.Ports.Close(Key);
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        private void Received(string text)
        {
            OpenVPBridge.Post(() =>
            {
                if (!Registered) return;
                OpenVPBridge.Log("Info", $"{Label} RX ({text.Length}): \"{SimText.Escape(text)}\"");
                SerialDataReceived?.Invoke(this, new ComPortSerialDataEventArgs(text));
            });
        }

        public void Send(string text)
        {
            if (string.IsNullOrEmpty(text) || !Registered || _channel == null) return;
            OpenVPBridge.Log("Info", $"{Label} TX ({text.Length}): \"{SimText.Escape(text)}\"");
            _channel.FromProgram(text);
        }

        public void Send(byte[] data, int length) => Send(System.Text.Encoding.Latin1.GetString(data, 0, length));

        public void Dispose() { UnRegister(); OpenVPBridge.Untrack(this); }
    }
}
