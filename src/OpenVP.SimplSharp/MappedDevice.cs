using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpProInternal;
using OpenVP.Core;

namespace OpenVP.SimplSharp
{
    /// <summary>
    /// Which join carries what in a device, as observed on a 4-series processor with the CIP device probe (tools/CipProbeSweep) and
    /// condensed by tools/DeviceGen into DeviceMaps/&lt;class&gt;.map. One line each, tab separated:
    /// <c>T path join set|call [name=number|...]</c> the program sets or calls, <c>F path join</c> the device reports,
    /// <c>E path part event id index</c> the event the program gets for it, <c>C ports count</c>, <c>I path number</c> and <c>O path number</c> a switcher's inputs
    /// and outputs by the number a route uses. A path is the SDK's: <c>HdmiIn.SyncDetectedFeedback</c>.
    /// </summary>
    internal sealed class DeviceMap
    {
        internal sealed class To { public string Path; public JoinKey Key; public bool Call; public bool? Latch; public Dictionary<string, ushort> Values; }
        internal sealed class Event { public string Part, Name; public int Id, Index; }

        private static readonly Dictionary<string, DeviceMap> Loaded = new Dictionary<string, DeviceMap>();

        private readonly Dictionary<string, To> _to = new Dictionary<string, To>();
        private readonly Dictionary<JoinKey, List<To>> _toByKey = new Dictionary<JoinKey, List<To>>();
        private readonly Dictionary<string, JoinKey> _from = new Dictionary<string, JoinKey>();
        private readonly Dictionary<JoinKey, List<string>> _fromByKey = new Dictionary<JoinKey, List<string>>();
        private readonly Dictionary<string, Event> _events = new Dictionary<string, Event>();
        private readonly Dictionary<string, uint> _counts = new Dictionary<string, uint>();

        public static DeviceMap Load(string name)
        {
            lock (Loaded)
            {
                if (Loaded.TryGetValue(name, out var map)) return map;
                using (var s = typeof(DeviceMap).Assembly.GetManifestResourceStream("DeviceMaps." + name + ".map"))
                {
                    if (s == null) throw new InvalidOperationException("No device map " + name);
                    using (var r = new StreamReader(s)) map = Parse(r.ReadToEnd());
                }
                return Loaded[name] = map;
            }
        }

        internal static DeviceMap Parse(string text)
        {
            var map = new DeviceMap();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0 || line[0] == '#') continue;
                var c = line.Split('\t');
                map.Count(c[1]);
                switch (c[0])
                {
                    case "T":
                        var to = new To { Path = c[1], Key = ParseKey(c[2]), Call = c[3] != "set", Latch = c[3] == "on" ? true : c[3] == "off" ? false : (bool?)null };
                        if (c.Length > 4) to.Values = c[4].Split('|').Select(v => v.Split('=')).ToDictionary(v => v[0], v => ushort.Parse(v[1], CultureInfo.InvariantCulture));
                        map._to[to.Path] = to;
                        Add(map._toByKey, to.Key, to);
                        break;
                    case "F":
                        map._from[c[1]] = ParseKey(c[2]);
                        Add(map._fromByKey, ParseKey(c[2]), c[1]);
                        break;
                    case "E":
                        map._events[c[1]] = new Event { Part = c[2], Name = c[3], Id = int.Parse(c[4], CultureInfo.InvariantCulture), Index = int.Parse(c[5], CultureInfo.InvariantCulture) };
                        break;
                    case "C": map._counts[c[1]] = uint.Parse(c[2], CultureInfo.InvariantCulture); break;
                    case "I": map.Inputs[c[1]] = uint.Parse(c[2], CultureInfo.InvariantCulture); map.Count(c[1]); break;
                    case "O": map.Outputs[c[1]] = uint.Parse(c[2], CultureInfo.InvariantCulture); map.Count(c[1]); break;
                }
            }
            return map;
        }

        private static void Add<T>(Dictionary<JoinKey, List<T>> d, JoinKey key, T value)
        {
            if (!d.TryGetValue(key, out var list)) d[key] = list = new List<T>();
            list.Add(value);
        }

        private static JoinKey ParseKey(string s)
        {
            var dot = s.LastIndexOf('.');
            var tail = s.Substring(dot + 1);
            return new JoinKey(JoinKey.ParseKind(tail.Substring(0, 1)), uint.Parse(tail.Substring(1), CultureInfo.InvariantCulture)) { Component = dot < 0 ? null : s.Substring(0, dot) };
        }

        /// <summary>"Zones[3].Name" says the device has at least 3 Zones.</summary>
        private void Count(string path)
        {
            for (int open = path.IndexOf('['); open >= 0; open = path.IndexOf('[', open + 1))
            {
                var n = uint.Parse(path.Substring(open + 1, path.IndexOf(']', open) - open - 1), CultureInfo.InvariantCulture);
                var name = path.Substring(0, open);
                if (!_counts.TryGetValue(name, out var had) || had < n) _counts[name] = n;
            }
        }

        public Dictionary<string, uint> Inputs { get; } = new Dictionary<string, uint>();
        public Dictionary<string, uint> Outputs { get; } = new Dictionary<string, uint>();

        public uint CountOf(string collection) => _counts.TryGetValue(collection, out var n) ? n : 0;
        public To Sent(string path) => _to.TryGetValue(path, out var t) ? t : null;
        public IReadOnlyList<To> SentOn(JoinKey key) => _toByKey.TryGetValue(key, out var l) ? l : (IReadOnlyList<To>)Array.Empty<To>();
        public JoinKey? Reported(string path) => _from.TryGetValue(path, out var k) ? k : (JoinKey?)null;
        public IReadOnlyList<string> ReportedOn(JoinKey key) => _fromByKey.TryGetValue(key, out var l) ? l : (IReadOnlyList<string>)Array.Empty<string>();
        public Event EventFor(string path) => _events.TryGetValue(path, out var e) ? e : null;
        public IEnumerable<string> ReportedPaths => _from.Keys;
        public IEnumerable<To> AllSent => _to.Values;

        /// <summary>The number the processor sends for an enum value: as observed, or the enum's own for a value that wasn't tried.</summary>
        public static ushort Wire(To to, Enum value) =>
            to?.Values != null && to.Values.TryGetValue(value.ToString(), out var n) ? n : unchecked((ushort)Convert.ToInt64(value, CultureInfo.InvariantCulture));

        /// <summary>The feedback a simulated device gives to what the program asks for, by the SDK's naming: Resolution answers on
        /// ResolutionFeedback, CanvasEnable() on CanvasEnabledFeedback with CanvasDisabledFeedback cleared.</summary>
        public IEnumerable<KeyValuePair<JoinKey, object>> Echo(To to, object value)
        {
            var path = to.Path; var paren = path.IndexOf('('); if (paren > 0) path = path.Substring(0, paren);
            var dot = path.LastIndexOf('.') + 1; string part = path.Substring(0, dot), name = path.Substring(dot);
            if (!to.Call)
            {
                // SetVideoSource(2, x) answers on VideoSourceFeedback[2]; a relay's State on State.
                if (paren > 0 && name.StartsWith("Set", StringComparison.Ordinal) && Reported($"{part}{name.Substring(3)}Feedback[{to.Path.Substring(paren + 1).TrimEnd(')')}]") is JoinKey w)
                { yield return new KeyValuePair<JoinKey, object>(w, value); yield break; }
                if (Reported(path) is JoinKey same && same.Kind == to.Key.Kind) yield return new KeyValuePair<JoinKey, object>(same, value);
                if (Reported(path + "Feedback") is JoinKey k && k.Kind == to.Key.Kind) yield return new KeyValuePair<JoinKey, object>(k, value);
                yield break;
            }
            if (!(bool)value) yield break; // a call is a pulse; it acts on the rising edge
            foreach (var (on, off) in Pairs(name))
            {
                var yes = Reported(part + on); var no = Reported(part + off);
                if (yes == null && no == null) continue;
                // Only a state has two sides: a feedback for each, or one feedback and a call to end it (MuteOn, MuteOff).
                if ((yes == null || no == null) && Sent(part + Opposite(name)) == null) yield break;
                if (no != null) yield return new KeyValuePair<JoinKey, object>(no.Value, false);
                if (yes != null) yield return new KeyValuePair<JoinKey, object>(yes.Value, true);
                yield break;
            }
        }

        /// <summary>CanvasEnabledFeedback for CanvasDisabledFeedback, MuteOff for MuteOn. Empty if the name has no opposite.</summary>
        private static string Opposite(string s)
        {
            var body = s.EndsWith("Feedback", StringComparison.Ordinal) ? s.Substring(0, s.Length - 8) : s; var tail = s.Substring(body.Length);
            foreach (var (a, b) in new[] { ("Enabled", "Disabled"), ("Enable", "Disable"), ("On", "Off"), ("OrWhen", "AndWhen") })
                foreach (var (x, y) in new[] { (a, b), (b, a) })
                {
                    if (body.EndsWith(x, StringComparison.Ordinal)) return body.Substring(0, body.Length - x.Length) + y + tail;
                    if (x != "On" && x != "Off" && body.StartsWith(x, StringComparison.Ordinal)) return y + body.Substring(x.Length) + tail;
                }
            return "";
        }

        private static IEnumerable<(string on, string off)> Pairs(string name)
        {
            // An occupancy sensor told what to report: the two states are named after neither call.
            if (name == "ForceOccupied") { yield return ("OccupancyDetectedFeedback", "VacancyDetectedFeedback"); yield break; }
            if (name == "ForceVacant") { yield return ("VacancyDetectedFeedback", "OccupancyDetectedFeedback"); yield break; }
            var tries = new List<string> { name + "Feedback" };
            if (name.EndsWith("Enable", StringComparison.Ordinal) || name.EndsWith("Disable", StringComparison.Ordinal)) tries.Insert(0, name + "dFeedback");
            if (name.StartsWith("Enable", StringComparison.Ordinal)) tries.Add(name.Substring(6) + "EnabledFeedback");
            if (name.StartsWith("Disable", StringComparison.Ordinal)) tries.Add(name.Substring(7) + "DisabledFeedback");
            foreach (var t in tries) yield return (t, Opposite(t));
        }
    }

    /// <summary>Holds what a program sets on a property the real device has no join for: kept, sent nowhere.</summary>
    internal sealed class NoJoin : ISigOwner
    {
        private readonly Dictionary<JoinKey, object> _values = new Dictionary<JoinKey, object>();
        object ISigOwner.Feedback(JoinKey key) { lock (_values) return _values.TryGetValue(key, out var v) ? v : SigValue.Default(key.Kind); }
        object ISigOwner.Input(JoinKey key) => SigValue.Default(key.Kind);
        void ISigOwner.SetFeedback(JoinKey key, object value) { lock (_values) _values[key] = value; }
    }

    /// <summary>What the generated classes use to reach the joins of one part of a device (the device itself, or its HdmiIn).</summary>
    internal sealed class PartJoins
    {
        private readonly ISigOwner _owner;
        private readonly Dictionary<string, object> _made = new Dictionary<string, object>();

        public PartJoins(ISigOwner owner, DeviceMap map, string path) { _owner = owner; Map = map; Path = path; }

        public DeviceMap Map { get; }
        /// <summary>"" for the device, else "HdmiIn" or "Zones[2].Audio".</summary>
        public string Path { get; }
        public string Full(string name) => Path.Length == 0 ? name : Path + "." + name;
        public PartJoins Child(string name) => new PartJoins(_owner, Map, Full(name));

        public T Once<T>(string name, Func<T> make) where T : class
        {
            lock (_made) { if (_made.TryGetValue(name, out var had)) return (T)had; var v = make(); _made[name] = v; return v; }
        }

        private T Sig<T>(string name, JoinKey? key, SigKind kind, Func<ISigOwner, uint, T> make) where T : Sig => Once(name, () =>
        {
            var has = key is JoinKey k && k.Kind == kind;
            var sig = make(has ? _owner : new NoJoin(), has ? key.Value.Join : 0);
            if (has) sig.Component = key.Value.Component;
            sig.Name = name;
            return sig;
        });

        public BoolInputSig BoolIn(string name) => Sig(name, Map.Sent(Full(name))?.Key, SigKind.Digital, (o, n) => new BoolInputSig(o, n));
        public UShortInputSig UShortIn(string name) => Sig(name, Map.Sent(Full(name))?.Key, SigKind.Analog, (o, n) => new UShortInputSig(o, n));
        public StringInputSig StringIn(string name) => Sig(name, Map.Sent(Full(name))?.Key, SigKind.Serial, (o, n) => new StringInputSig(o, n));
        public BoolOutputSig BoolOut(string name) => Sig(name, Map.Reported(Full(name)), SigKind.Digital, (o, n) => new BoolOutputSig(o, n));
        public UShortOutputSig UShortOut(string name) => Sig(name, Map.Reported(Full(name)), SigKind.Analog, (o, n) => new UShortOutputSig(o, n));
        public StringOutputSig StringOut(string name) => Sig(name, Map.Reported(Full(name)), SigKind.Serial, (o, n) => new StringOutputSig(o, n));

        private readonly Dictionary<string, object> _kept = new Dictionary<string, object>();

        /// <summary>Read a plain property: what the device reports for it, else what the program last set.</summary>
        public T Get<T>(string name)
        {
            if (Map.Reported(Full(name)) is JoinKey from) return FromWire<T>(name, _owner.Input(from));
            lock (_kept) return _kept.TryGetValue(name, out var v) ? (T)v : default;
        }

        public void Set<T>(string name, T value)
        {
            lock (_kept) _kept[name] = value;
            var to = Map.Sent(Full(name));
            if (to != null) _owner.SetFeedback(to.Key, ToWire(to, value));
        }

        private static object ToWire(DeviceMap.To to, object value) => value is Enum e ? DeviceMap.Wire(to, e) : SigValue.Coerce(to.Key.Kind, value ?? string.Empty);

        private T FromWire<T>(string name, object value)
        {
            if (!typeof(T).IsEnum) return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
            if (!(value is ushort n)) return default;
            // ResolutionFeedback reads the numbers Resolution sends.
            var set = name.EndsWith("Feedback", StringComparison.Ordinal) ? Map.Sent(Full(name.Substring(0, name.Length - 8))) : null;
            if (set?.Values != null)
                foreach (T v in Enum.GetValues(typeof(T)))
                    if (set.Values.TryGetValue(v.ToString(), out var w) && w == n) return v;
            return (T)Enum.ToObject(typeof(T), n);
        }

        /// <summary>A method: sent as a pulse, true then false straight away, as the processor sends it.</summary>
        public void Call(string name)
        {
            var to = Map.Sent(Full(name));
            if (to == null) { Note(name + "()"); return; }
            if (to.Latch is bool state) { _owner.SetFeedback(to.Key, state); return; }
            _owner.SetFeedback(to.Key, true);
            _owner.SetFeedback(to.Key, false);
        }

        /// <summary>A method that sets something of one window or port: SetVideoSource(2, Input4).</summary>
        public void CallAt<T>(string name, uint index, T value)
        {
            lock (_kept) _kept[$"{name.Substring(3)}({index})"] = value;
            var to = Map.Sent(Full($"{name}({index})"));
            if (to == null) { Note(name); return; }
            _owner.SetFeedback(to.Key, ToWire(to, value));
        }

        /// <summary>GetVideoSource(2), GetAspectRatioFeedback(2): what the device reports, else what was last set.</summary>
        public T GetAt<T>(string name, uint index)
        {
            var plain = name.Substring(3); var body = plain.EndsWith("Feedback", StringComparison.Ordinal) ? plain.Substring(0, plain.Length - 8) : plain;
            if (body != plain && Map.Reported(Full($"{plain}[{index}]")) is JoinKey from) return FromWire<T>($"Set{body}({index})Feedback", _owner.Input(from));
            lock (_kept) return _kept.TryGetValue($"{body}({index})", out var v) ? (T)v : default;
        }

        /// <summary>VideoSourceFeedback[n], as it is now.</summary>
        public CrestronCollection<T> Values<T>(string name)
        {
            var c = new CrestronCollection<T>(); var body = name.Substring(0, name.Length - 8);
            for (uint i = 1; i <= Map.CountOf(Full(name)); i++) c.Add(i, GetAt<T>($"Get{body}Feedback", i));
            return c;
        }

        /// <summary>A method with one argument, sent as a value.</summary>
        public void Call(string name, string signature, object argument)
        {
            var to = Map.Sent(Full(name + signature));
            if (to == null) { Note(name); return; }
            _owner.SetFeedback(to.Key, ToWire(to, argument));
        }

        /// <summary>A method whose joins were not observed (or that the real device ignored): say so once.</summary>
        public void Note(string name) => Once("note " + name, () =>
        {
            OpenVPBridge.Log("Warning", $"{Full(name)}: no join is known for it on this device, so it does nothing here");
            return "";
        });

        public CrestronCollection<T> Collection<T>(string name, Func<uint, T> make) => Once(name, () =>
        {
            var c = new CrestronCollection<T>();
            for (uint i = 1; i <= Map.CountOf(Full(name)); i++) c.Add(i, make(i));
            return c;
        });
    }

    /// <summary>A part of a mapped device (an HDMI input, an AirMedia slot, a zone): its properties are joins of the device.</summary>
    public abstract class DevicePart
    {
        internal DevicePart(object parent, PartJoins joins) { ParentPart = parent; J = joins; (TopOf(parent) as IPartRegistry)?.AddPart(joins.Path, this); }

        /// <summary>For a class that has no map (an NVX's HDMI input, which has its own code).</summary>
        internal DevicePart() { J = new PartJoins(new NoJoin(), DeviceMap.Parse(""), ""); }

        internal object ParentPart { get; }
        internal PartJoins J { get; }

        private static object TopOf(object parent) { while (parent is DevicePart p) parent = p.ParentPart; return parent; }

        /// <summary>The nearest part or device of this type, this one included.</summary>
        internal T Nearest<T>() where T : class { object at = this; while (at != null) { if (at is T t) return t; at = (at as DevicePart)?.ParentPart; } return null; }

        /// <summary>Raise one of the part's events by name (generated).</summary>
        internal virtual void Raise(string name, int id, int index, DevicePart source, Sig sig) { }
    }

    /// <summary>A mapped device that is a panel (Flex): the joins it reports reach the extender that names them.</summary>
    internal static class MappedPanel
    {
        public static void Deliver(DeviceMap map, List<DeviceExtender> extenders, JoinKey key, object value)
        {
            foreach (var path in map.ReportedOn(key))
            {
                var dot = path.LastIndexOf('.'); if (dot < 0) continue;
                DeviceExtender x; lock (extenders) x = extenders.Find(e => e.J.Path == path.Substring(0, dot));
                x?.Deliver(path.Substring(dot + 1), key.Kind, value);
            }
        }
    }

    internal interface IPartRegistry { void AddPart(string path, DevicePart part); }

    /// <summary>Finds who to tell when a join changes.</summary>
    internal sealed class PartEvents
    {
        private readonly Dictionary<string, DevicePart> _parts = new Dictionary<string, DevicePart>();
        public void Add(string path, DevicePart part) { lock (_parts) _parts[path] = part; }
        private DevicePart Part(string path) { lock (_parts) return _parts.TryGetValue(path, out var p) ? p : null; }

        internal static DevicePart Make(object at, string path)
        {
            foreach (var step in path.Split('.'))
            {
                var open = step.IndexOf('[');
                object next = null;
                for (var t = at.GetType(); t != null && next == null; t = t.BaseType)
                    next = t.GetProperty(open < 0 ? step : step.Substring(0, open), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.GetValue(at);
                if (open >= 0 && next is System.Collections.IEnumerable items)
                    next = items.Cast<object>().OfType<DevicePart>().FirstOrDefault(p => p.J.Path.EndsWith(step, StringComparison.Ordinal));
                if (next == null) return at as DevicePart;
                at = next;
            }
            return at as DevicePart;
        }

        /// <summary>A part the program never touched has no handler on it, so it need not exist.</summary>
        public void Raise(object top, DeviceMap map, JoinKey key, Action<string, int, int, DevicePart> device)
        {
            string last = null;
            foreach (var path in map.ReportedOn(key))
            {
                var e = map.EventFor(path); if (e == null) continue;
                var id = e.Part + "." + e.Name + "." + e.Id + "." + e.Index; if (id == last) continue; last = id; // two properties of one join share its event
                var dot = path.LastIndexOf('.');
                var source = dot > 0 ? Part(path.Substring(0, dot)) : null;
                // The device's own events bring the part (args.Zone), which the program may meet here for the first time.
                if (e.Part == "Device") device(e.Name, e.Id, e.Index, source ?? (dot > 0 ? Make(top, path.Substring(0, dot)) : null));
                else if (Part(e.Part) is { } part) part.Raise(e.Name, e.Id, e.Index, source, null);
            }
        }
    }

    /// <summary>
    /// Base of the devices made from a device map: the SDK's classes are generated (tools/DeviceGen) and their joins are those a
    /// 4-series processor uses for the device. With no real device connected it is simulated simply: it comes online and answers a
    /// setting with the matching feedback; set any other feedback in the IP table. A real device that signs on over CIP at the IP ID
    /// takes over, and the program then gets its feedback.
    /// </summary>
    public abstract class MappedDevice : SimulatedDevice, IPartRegistry
    {
        private readonly PartEvents _events = new PartEvents();
        private CrestronCollection<ComPort> _comPorts;
        private CrestronCollection<IROutputPort> _irPorts;

        internal MappedDevice(uint id, string map, string model, CrestronControlSystem cs) : base(id, model, cs)
        {
            J = new PartJoins(this, DeviceMap.Load(map), "");
            foreach (var path in J.Map.ReportedPaths) { var k = J.Map.Reported(path).Value; Seed(k, SigValue.Default(k.Kind)); } // so the IP table lists them from the start
        }

        internal PartJoins J { get; }
        internal override bool TakesRealDevice => true;
        internal override string Help => "Answers a setting with its feedback; set its other joins in the IP table";
        void IPartRegistry.AddPart(string path, DevicePart part) => _events.Add(path, part);

        /// <summary>How its ports are named among the virtual ports.</summary>
        internal virtual string PortPrefix => $"IP-ID-{ID:X2}";

        internal CrestronCollection<ComPort> MakeComPorts()
        {
            if (_comPorts != null) return _comPorts;
            var c = new CrestronCollection<ComPort>();
            for (uint i = 1; i <= J.Map.CountOf("ComPorts"); i++) c.Add(i, new ComPort(i, $"{PortPrefix}/COM-{i:00}", $"COM port {i} of {Label}"));
            return _comPorts = c;
        }

        internal CrestronCollection<IROutputPort> MakeIRPorts()
        {
            if (_irPorts != null) return _irPorts;
            var c = new CrestronCollection<IROutputPort>();
            for (uint i = 1; i <= Math.Max(1, J.Map.CountOf("IROutputPorts")); i++) c.Add(i, new IROutputPort(i));
            return _irPorts = c;
        }

        internal override void AfterRegister()
        {
            if (J.Map.CountOf("ComPorts") > 0) foreach (var port in MakeComPorts()) port.Register();
            if (J.Map.CountOf("IROutputPorts") > 0) foreach (var port in MakeIRPorts()) port.Register();
        }

        internal override void BeforeUnregister()
        {
            if (_comPorts != null) foreach (var port in _comPorts) port.UnRegister();
            if (_irPorts != null) foreach (var port in _irPorts) port.UnRegister();
        }

        internal override void Requested(JoinKey key, object value)
        {
            if (RealDeviceConnected) return; // it answers for itself
            foreach (var to in J.Map.SentOn(key))
                foreach (var answer in J.Map.Echo(to, value)) Report(answer.Key, answer.Value);
        }

        internal override void Reported(JoinKey key, object value) => _events.Raise(this, J.Map, key, RaiseOnDevice);

        /// <summary>Raise one of the device's own events by name (generated).</summary>
        internal virtual void RaiseOnDevice(string name, int id, int index, DevicePart source) => RaiseBaseEvent(id, index);
    }

    /// <summary>
    /// A DM transmitter or receiver: standalone (an IP ID), or on an input or output of a switcher, with or without an IP ID of its own.
    /// On an output it shows as that output's endpoint (<see cref="Crestron.SimplSharpPro.DM.DMInputOutputBase.EndpointOnlineFeedback"/>). Its COM port is
    /// named <c>IP-ID-xx/COM-01</c>, or <c>DM-xx-OUT-nn/COM-01</c> on output nn of the switcher at IP ID xx (IN for an input).
    /// </summary>
    public abstract class MappedEndpoint : MappedDevice
    {
        private readonly bool _ownId;

        internal MappedEndpoint(uint id, string map, string model, CrestronControlSystem cs, Crestron.SimplSharpPro.DM.DMInputOutputBase host, bool ownId)
            : base(id, map, model, host?.Switch.ControlSystem ?? cs) { Host = host; _ownId = ownId; }

        internal static Crestron.SimplSharpPro.DM.DMInputOutputBase Need(Crestron.SimplSharpPro.DM.DMInputOutputBase host) => host ?? throw new ArgumentNullException(nameof(host));

        /// <summary>The switcher input or output it is on; null when standalone.</summary>
        internal Crestron.SimplSharpPro.DM.DMInputOutputBase Host { get; }
        private bool OnHostOnly => Host != null && !_ownId;
        private bool OnOutput => Host is Crestron.SimplSharpPro.DM.DMOutput;
        internal override bool NotInIpTable => OnHostOnly;
        internal override string Label => OnHostOnly ? $"{Model} on {(OnOutput ? "output" : "input")} {Host.Number} of {Host.Switch.Label}" : base.Label;
        internal override string PortPrefix => OnHostOnly ? $"DM-{Host.Switch.ID:X2}-{(OnOutput ? "OUT" : "IN")}-{Host.Number:00}" : base.PortPrefix;
        private void TellSwitch(GenericBase device, OnlineOfflineEventArgs args) => Host?.Switch.EndpointOnline(Host, args.DeviceOnLine);
        internal override void AfterRegister() { base.AfterRegister(); OnlineStatusChange += TellSwitch; }
        internal override void BeforeUnregister() { OnlineStatusChange -= TellSwitch; base.BeforeUnregister(); Host?.Switch.EndpointOnline(Host, false); }
    }
}

namespace Crestron.SimplSharpPro
{
    using OpenVP.SimplSharp;

    public delegate void DeviceExtenderJoinChangeEventHandler(DeviceExtender currentDeviceExtender, SigEventArgs args);

    /// <summary>A named group of a device's reserved joins. As on a processor, it only works once <see cref="Use"/> was called,
    /// before the device is registered.</summary>
    public abstract class DeviceExtender : DevicePart
    {
        internal DeviceExtender(object parent, PartJoins joins) : base(parent, joins) { }

        internal bool InUse { get; private set; }

        public void Use() => InUse = true;

        public event DeviceExtenderJoinChangeEventHandler DeviceExtenderSigChange;

        /// <summary>The device reported one of these joins.</summary>
        internal void Deliver(string name, SigKind kind, object value)
        {
            if (!InUse) return;
            Sig sig = kind == SigKind.Digital ? J.BoolOut(name) : kind == SigKind.Analog ? (Sig)J.UShortOut(name) : J.StringOut(name);
            sig.Delivered = value;
            DeviceExtenderSigChange?.Invoke(this, new SigEventArgs(sig, kind == SigKind.Digital ? eSigEvent.BoolChange : kind == SigKind.Analog ? eSigEvent.UShortChange : eSigEvent.StringChange));
        }
    }
}
