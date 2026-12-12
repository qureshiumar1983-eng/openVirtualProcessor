using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Crestron.SimplSharpProInternal;
using OpenVP.SimplSharp;
using SIO = System.IO;

namespace Crestron.SimplSharpPro
{
    /// <summary>
    /// An IR output port of the (virtual) control processor. OpenVP has no IR emitters: a command the program fires is written to
    /// the slot log and the trace (port, command, how long), so you can see what would have gone out.
    /// <para>Drivers: <see cref="LoadIRDriver"/> reads the file from the slot's folders (<c>/user/...</c> works). A Crestron
    /// <c>.ir</c> file is binary and its command names aren't read, so every command counts as available and
    /// <see cref="AvailableIRCmds"/> is empty. A plain-text driver (one command name per line, anything after <c>=</c>,
    /// a tab or a comma ignored) lists its commands, and only those are available.</para>
    /// </summary>
    public class IROutputPort : CrestronDevice
    {
        private sealed class Driver
        {
            public string File;
            public HashSet<string> Commands; // null: any command (binary driver)
        }

        private readonly Dictionary<uint, Driver> _drivers = new Dictionary<uint, Driver>();
        private uint _nextDriver = 1;
        private string _pressed;

        internal IROutputPort(uint number) : base(number, $"IR port {number}") { }

        protected override eDeviceRegistrationUnRegistrationResponse OnRegister()
        {
            OpenVPBridge.Log("Info", $"IR port {ID} registered (virtual: commands are logged, no IR is sent)");
            return eDeviceRegistrationUnRegistrationResponse.Success;
        }

        public override bool IsOnline => Registered;

        /// <summary>Loads an IR driver and returns its ID (0 if the file can't be read).</summary>
        public uint LoadIRDriver(string irFileName)
        {
            var full = Crestron.SimplSharp.CrestronIO.Paths.Read(irFileName ?? string.Empty);
            if (!SIO.File.Exists(full))
            {
                OpenVPBridge.Log("Warning", $"IR port {ID}: driver {irFileName} not found");
                return 0;
            }
            var driver = new Driver { File = SIO.Path.GetFileName(full), Commands = ReadCommands(SIO.File.ReadAllBytes(full)) };
            uint id;
            lock (_drivers) { id = _nextDriver++; _drivers[id] = driver; }
            OpenVPBridge.Log("Info", $"IR port {ID}: loaded driver {driver.File} as {id}" +
                (driver.Commands == null ? " (binary .ir file: its command names aren't read, every command is accepted)" : $" ({driver.Commands.Count} commands)"));
            return id;
        }

        public void UnloadIRDriver(uint irDriverId)
        {
            lock (_drivers) _drivers.Remove(irDriverId);
        }

        public void UnloadAllIRDrivers()
        {
            lock (_drivers) _drivers.Clear();
        }

        public bool IsIRCommandAvailable(uint irDriverId, string irCommandName)
        {
            var d = Find(irDriverId);
            return d != null && !string.IsNullOrEmpty(irCommandName) && (d.Commands == null || d.Commands.Contains(irCommandName));
        }

        public string[] AvailableIRCmds(uint irDriverId) => Find(irDriverId)?.Commands?.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray() ?? Array.Empty<string>();

        public string[] AvailableIRCmds() => AvailableIRCmds(LastDriver());

        public bool IsIRCommandAvailable(string irCommandName) => IsIRCommandAvailable(LastDriver(), irCommandName);

        /// <summary>Presses the command and releases it after <paramref name="timeOutInMs"/> ms.</summary>
        public void PressAndRelease(string irCommandName, ushort timeOutInMs) => Fire(irCommandName, $"pressed for {timeOutInMs} ms");

        public void Press(string irCommandName)
        {
            _pressed = irCommandName;
            Fire(irCommandName, "pressed");
        }

        public void Release()
        {
            if (_pressed == null) return;
            OpenVPBridge.Log("Info", $"IR port {ID}: '{_pressed}' released");
            _pressed = null;
        }

        private void Fire(string command, string how)
        {
            if (!Registered) { OpenVPBridge.Log("Warning", $"IR port {ID}: '{command}' not sent: the port isn't registered"); return; }
            var d = Find(LastDriver());
            OpenVPBridge.Log("Info", $"IR port {ID}: '{command}' {how}{(d == null ? "" : " (" + d.File + ")")}");
            if (OpenVPBridge.Slot is { TraceWanted: true } slot) slot.Trace($"IR{ID:00}", OpenVP.Core.SigKind.Serial, command, "program");
        }

        private Driver Find(uint id) { lock (_drivers) return _drivers.TryGetValue(id, out var d) ? d : null; }

        private uint LastDriver() { lock (_drivers) return _drivers.Count == 0 ? 0 : _drivers.Keys.Max(); }

        /// <summary>Command names of a text driver; null for a binary file.</summary>
        internal static HashSet<string> ReadCommands(byte[] data)
        {
            if (data.Length == 0 || Array.IndexOf(data, (byte)0) >= 0) return null;
            string text;
            try { text = new UTF8Encoding(false, true).GetString(data); } catch (DecoderFallbackException) { return null; }
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                var cut = line.IndexOfAny(new[] { '=', '\t', ',' });
                var name = (cut >= 0 ? line.Substring(0, cut) : line).Trim();
                if (name.Length > 0) set.Add(name);
            }
            return set.Count == 0 ? null : set;
        }
    }
}
