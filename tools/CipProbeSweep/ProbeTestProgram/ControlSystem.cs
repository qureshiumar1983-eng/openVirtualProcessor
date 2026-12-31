using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronIO;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DeviceSupport;
using Crestron.SimplSharpPro.DM;

namespace ProbeTestProgram
{
    /// <summary>
    /// Test program for OpenVP's CIP probe sweep. Declares one Ethernet device of any SDK class at an IP ID, given in
    /// /user/probe-sweep.txt ("class=DmNvx360" and "ipid=11", hex) or later with the console command "psinit".
    /// Optional lines: "cards=Dmc4kzHd:1,Dmc4kzCoHdSingle:1" puts cards in a DM switcher (class:slot), "ir=/user/x.ir" loads an IR
    /// driver on every IR port, "depth=4" looks deeper for components.
    /// Every event the device or its components raise is printed with each feedback value that changed, and console
    /// commands set any property, route any input or call any method with simple arguments, found by reflection over the SDK's public API.
    /// Printed lines are kept, numbered, so "pslog &lt;since&gt;" can replay them to a script that connects now and then.
    /// </summary>
    public class ControlSystem : CrestronControlSystem
    {
        private const string Prefix = "PSWEEP ";
        private GenericDevice _device;
        private string _class;
        private uint _ipId;
        private readonly List<KeyValuePair<string, object>> _components = new List<KeyValuePair<string, object>>();
        private readonly Dictionary<string, string> _last = new Dictionary<string, string>();
        private readonly object _gate = new object();

        // Never called by pscall, whatever the class offers.
        private static readonly string[] NeverCall = { "Reboot", "Dispose", "Register", "UnRegister", "ReRegister", "Unregister", "FactoryReset", "Restore", "GetType", "UnloadIRDriver", "UnloadAllIRDrivers", "UnUse", "Use" };
        // Methods with arguments that send nothing to a device, or that psir does properly.
        private static readonly string[] NeverCallWithArgs = { "Equals", "LoadSmartObjects", "LoadIRDriver", "Press", "PressAndRelease", "CopyTo" };
        private readonly List<string> _notes = new List<string>();   // what happened while the device was declared, for "pspage notes"
        private int _depth = 3;

        public ControlSystem() : base()
        {
            try
            {
                Crestron.SimplSharpPro.CrestronThread.Thread.MaxNumberOfUserThreads = 20;
                AddCommand("psinit", "psinit <Class> <ipid hex> : declare and register the device", a => { var p = a.Split(' '); return Init(p[0], p.Length > 1 ? p[1] : "11"); });
                AddCommand("psinfo", "psinfo : device class, IP ID, registration and online state", a => Info());
                AddCommand("pslist", "pslist [filter] : list settable properties and methods", a => ListSettable(a));
                AddCommand("pspage", "pspage <list|numbers|notes> <from> : 20 numbered lines", a => Page(a));
                AddCommand("psargs", "psargs <path> <args> : call a method, #n = nth enum value", a => CallWithArgs(a));
                AddCommand("psir", "psir <port path> <command> : press and release an IR command", a => PressIr(a));
                AddCommand("psenter", "psenter : pulse the switcher's video, audio and USB enter", a => PulseEnter());
                AddCommand("psset", "psset <path> <value> : set a property listed by pslist", a => SetPath(a));
                AddCommand("pscall", "pscall <path> : call a method listed by pslist", a => CallPath(a));
                AddCommand("psdump", "psdump [filter] : print every feedback value now", a => Dump(a));
                AddCommand("pslog", "pslog [since] : replay printed lines after number <since>", a => LogSince(a));

                var cfg = ReadConfig();
                if (cfg.TryGetValue("depth", out var dp) && int.TryParse(dp, out var dn)) _depth = Math.Max(1, Math.Min(6, dn));
                cfg.TryGetValue("cards", out _cards); cfg.TryGetValue("ir", out _irFile);
                if (cfg.TryGetValue("class", out var cls)) Print(Init(cls, cfg.TryGetValue("ipid", out var id) ? id : "11"));
                else Print("no /user/probe-sweep.txt: waiting for psinit");
            }
            catch (Exception e) { ErrorLog.Error("PSWEEP constructor: {0}", e); }
        }

        public override void InitializeSystem()
        {
            try
            {
                if (_device != null) lock (_gate) Snapshot();
                // Some feedback values change a moment after the event that announces them, so the event sees the old value. Look again
                // every second and print what changed since, so no change is missed.
                _poll = new CTimer(_ => Report("poll", ""), null, 1000, 1000);
                Print("ready " + Info());
            }
            catch (Exception e) { ErrorLog.Error("PSWEEP InitializeSystem: {0}", e); }
        }

        private static Dictionary<string, string> ReadConfig()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // On a 4-series processor the application root is empty, so the SFTP path /user is used as is.
                var path = (Directory.GetApplicationRootDirectory() ?? "").TrimEnd('/') + "/user/probe-sweep.txt";
                if (!File.Exists(path)) return d;
                foreach (var line in File.ReadToEnd(path, Encoding.ASCII).Split('\n'))
                {
                    var eq = line.IndexOf('=');
                    if (eq > 0) d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception e) { Print("could not read probe-sweep.txt: " + e.Message); }
            return d;
        }

        // ---- device -----------------------------------------------------------------------------------------------------

        private string _cards, _irFile;
        private readonly Dictionary<object, string> _names = new Dictionary<object, string>(ReferenceComparer.Instance);

        private void Note(string line) { _notes.Add(line); Print(line); }

        private static IEnumerable<Type> SdkTypes() => AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name.StartsWith("Crestron", StringComparison.Ordinal) || a == typeof(Switch).Assembly)
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); } });

        /// <summary>Put the configured cards in a DM switcher. Must happen before the switcher is registered.</summary>
        private List<KeyValuePair<string, object>> AddCards()
        {
            var made = new List<KeyValuePair<string, object>>();
            if (string.IsNullOrEmpty(_cards)) return made;
            if (!(_device is Switch)) { Note("cards ignored: " + _class + " is not a switcher"); return made; }
            foreach (var item in _cards.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = item.Trim().Split(':');
                try
                {
                    var type = SdkTypes().FirstOrDefault(t => t.IsPublic && !t.IsAbstract && t.Name == parts[0] && t.Namespace == "Crestron.SimplSharpPro.DM.Cards");
                    if (type == null) { Note("card " + item + ": no such class"); continue; }
                    var ctor = type.GetConstructor(new[] { typeof(uint), typeof(Switch) });
                    if (ctor == null) { Note("card " + item + ": no (slot, switcher) constructor"); continue; }
                    var card = ctor.Invoke(new object[] { uint.Parse(parts[1], CultureInfo.InvariantCulture), _device });
                    // An input card is a device; an output module holds two of them.
                    made.Add(new KeyValuePair<string, object>((card is GenericDevice ? "InputCard[" : "OutputCard[") + parts[1] + "]", card));
                    Note("card " + item + ": added");
                }
                catch (Exception e) { Note("card " + item + " failed: " + Inner(e).Message); }
            }
            return made;
        }

        private static Exception Inner(Exception e) => e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;

        // By name, so the program also loads in OpenVP, whose own SDK stand-in lacks some of these classes.
        private static bool HasBase(object o, string name) { for (var t = o.GetType(); t != null; t = t.BaseType) if (t.Name == name) return true; return false; }
        private static bool IsPort(object o) => HasBase(o, "PortDevice") || o is ComPort || o is IROutputPort;

        /// <summary>
        /// Some parts do nothing until they are switched on: a DeviceExtender (reserved joins of a panel or a Flex system) needs Use() and
        /// a port needs Register(), both before the device is registered.
        /// </summary>
        private void SwitchOnParts()
        {
            foreach (var c in _components)
            {
                if (HasBase(c.Value, "DeviceExtender"))
                {
                    try { c.Value.GetType().GetMethod("Use", Type.EmptyTypes).Invoke(c.Value, null); Note("extender " + c.Key + ": in use"); } catch (Exception e) { Note("extender " + c.Key + " failed: " + Inner(e).Message); }
                    continue;
                }
                if (ReferenceEquals(c.Value, _device) || !IsPort(c.Value)) continue;
                try
                {
                    var register = c.Value.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "Register" && m.GetParameters().Length == 0);
                    if (register != null) Note("port " + c.Key + ": Register() = " + register.Invoke(c.Value, null));
                }
                catch (Exception e) { Note("port " + c.Key + " failed to register: " + Inner(e).Message); }
            }
        }

        private void LoadIr()
        {
            foreach (var c in _components)
            {
                if (!(c.Value is IROutputPort port)) continue;
                if (string.IsNullOrEmpty(_irFile)) { Note("ir " + c.Key + ": no driver given, only IR serial can be tested"); continue; }
                try { Note("ir " + c.Key + ": driver id " + port.LoadIRDriver(_irFile) + ", " + port.AvailableIRCmds().Length + " commands"); }
                catch (Exception e) { Note("ir " + c.Key + ": " + _irFile + " failed: " + Inner(e).Message); }
            }
        }

        private string Init(string className, string ipIdHex)
        {
            if (_device != null) return "already declared: " + Info();
            // The SDK's device assemblies load lazily: load them by name so their classes can be found.
            foreach (var n in new[] { "DM", "DeviceSupport", "UI", "GeneralIO", "Keypads", "Lighting", "Media", "Gateways", "AudioDistribution",
                                      "Thermostats", "Shades", "Remotes", "UC", "Fusion", "EthernetCommunications", "CrestronConnected", "ThreeSeriesCards" })
                try { Assembly.Load("Crestron.SimplSharpPro." + n); } catch { }
            var type = SdkTypes()
                .FirstOrDefault(t => t.IsPublic && !t.IsAbstract && (t.Name == className || t.FullName == className) && typeof(GenericDevice).IsAssignableFrom(t));
            if (type == null) return "no device class " + className;
            var ctor = type.GetConstructor(new[] { typeof(uint), typeof(CrestronControlSystem) });
            if (ctor == null) return className + " has no (uint ipId, CrestronControlSystem) constructor";
            _ipId = uint.Parse(ipIdHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            _class = type.FullName;
            _device = (GenericDevice)ctor.Invoke(new object[] { _ipId, this });

            _components.Clear();
            Discover(AddCards());
            SwitchOnParts();
            foreach (var c in _components) Hook(c.Value, c.Key);

            var result = _device.Register();
            LoadIr();
            return "declared " + _class + " at IP ID " + _ipId.ToString("X2") + ", " + _components.Count + " components, Register() = " + result
                + (result != eDeviceRegistrationUnRegistrationResponse.Success ? " (" + _device.RegistrationFailureReason + ")" : "");
        }

        private string Info() => _device == null ? "no device declared"
            : "class=" + _class + " ipid=" + _ipId.ToString("X2") + " registered=" + _device.Registered + " online=" + _device.IsOnline;

        private static readonly HashSet<string> SkipMembers = new HashSet<string> { "Parent", "Parent2", "Owner", "UserSpecifiedObject", "Card", "InputOutput", "ConnectedIpList", "BaseDevice", "Switcher", "SwitcherInputOutput", "ParentDevice", "AttachedDevices", "Slots", "IntegerParameters", "StringParameters" };

        // Shallowest first, so a part reachable two ways gets its shortest name.
        /// <summary>Find the device's components: public properties holding Crestron objects that are not sigs, to _depth levels, collections by index.</summary>
        private void Discover(List<KeyValuePair<string, object>> cards)
        {
            var seen = new HashSet<object>(ReferenceComparer.Instance);
            var queue = new Queue<Tuple<string, object, int>>();
            void Add(string path, object obj, int depth)
            {
                if (obj == null || !seen.Add(obj)) return;
                _components.Add(new KeyValuePair<string, object>(path, obj)); _names[obj] = path;
                queue.Enqueue(Tuple.Create(path, obj, depth));
            }
            Add("Device", _device, 0);
            foreach (var c in cards) Add(c.Key, c.Value, 1);
            while (queue.Count > 0)
            {
                var at = queue.Dequeue(); string path = at.Item1; var obj = at.Item2; int depth = at.Item3;
                if (depth >= _depth) continue;
                foreach (var p in Props(obj.GetType()))
                {
                    if (SkipMembers.Contains(p.Name) || p.GetGetMethod() == null || !IsComponentType(p.PropertyType) || IsRoute(p)) continue;
                    object v; try { v = p.GetValue(obj, null); } catch { continue; }
                    if (v == null) { if (depth == 0) Note("no " + path + "." + p.Name + " on this device"); continue; }
                    var name = (path == "Device" ? "" : path + ".") + p.Name;
                    if (v is IEnumerable list && !(v is string))
                    {
                        int i = 0; var items = new List<object>();
                        try { foreach (var item in list) items.Add(item); } catch { continue; }
                        foreach (var item in items) { i++; if (item != null && IsComponentType(item.GetType())) Add(name + "[" + i + "]", item, depth + 1); }
                    }
                    else Add(name, v, depth + 1);
                }
            }
        }

        /// <summary>A property that names another input or output: a switcher's VideoOut, AudioOut, USBRoutedTo and their feedback.</summary>
        private static bool IsRoute(PropertyInfo p) => typeof(DMInputOutputBase).IsAssignableFrom(p.PropertyType) && (p.GetSetMethod() != null || p.Name.EndsWith("Feedback", StringComparison.Ordinal));

        private static bool IsComponentType(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(object) || typeof(Sig).IsAssignableFrom(t) || typeof(CrestronControlSystem).IsAssignableFrom(t)) return false;
            if (t.IsGenericType && t.GetGenericArguments().Any(g => typeof(Sig).IsAssignableFrom(g) || g.IsPrimitive || g.IsEnum || g == typeof(string))) return false;
            return t.Namespace != null && t.Namespace.StartsWith("Crestron", StringComparison.Ordinal);
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        // ---- printing ---------------------------------------------------------------------------------------------------

        private static readonly List<string> _log = new List<string>();
        private static int _logSeq;

        private static void Print(string line)
        {
            lock (_log)
            {
                _logSeq++;
                _log.Add(_logSeq + " " + DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line);
                if (_log.Count > 20000) _log.RemoveAt(0);
            }
            CrestronConsole.PrintLine(Prefix + line);
        }

        private static string LogSince(string arg)
        {
            int.TryParse(arg, out var since);
            List<string> lines;
            // The console drops output past a size, so give the oldest 20 lines after <since>; ask again from the last one shown for more.
            lock (_log) lines = _log.Where(l => int.Parse(l.Substring(0, l.IndexOf(' ')), CultureInfo.InvariantCulture) > since).Take(20).ToList();
            foreach (var l in lines) CrestronConsole.PrintLine("LOG " + l);
            return "last=" + _logSeq;
        }

        private CTimer _poll;

        private void Report(string evt, string args)
        {
            try
            {
                List<string> changes;
                lock (_gate) changes = Snapshot();
                if (evt == "poll" && changes.Count == 0) return;
                Print("EVENT " + evt + " " + args + (changes.Count == 0 ? " (no feedback changed)" : ""));
                foreach (var c in changes) Print("  " + c);
            }
            catch (Exception e) { ErrorLog.Error("PSWEEP Report: {0}", e); }
        }

        private void Hook(object component, string label)
        {
            foreach (var ev in component.GetType().GetEvents(BindingFlags.Public | BindingFlags.Instance))
            {
                try
                {
                    var ps = ev.EventHandlerType.GetMethod("Invoke").GetParameters();
                    if (ps.Length != 2) continue;
                    var sink = new EventSink(this, label + "." + ev.Name);
                    var mi = typeof(EventSink).GetMethod("On").MakeGenericMethod(ps[0].ParameterType, ps[1].ParameterType);
                    ev.AddEventHandler(component, Delegate.CreateDelegate(ev.EventHandlerType, sink, mi));
                }
                catch (Exception e) { Print("could not hook " + label + "." + ev.Name + ": " + e.Message); }
            }
        }

        public sealed class EventSink
        {
            private readonly ControlSystem _cs; private readonly string _name;
            public EventSink(ControlSystem cs, string name) { _cs = cs; _name = name; }
            public void On<TSender, TArgs>(TSender sender, TArgs args) { _cs.Report(_name, DescribeArgs(args)); }
        }

        private static string DescribeArgs(object args)
        {
            if (args == null) return "";
            var sb = new StringBuilder();
            foreach (var p in args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                object v; try { v = p.GetValue(args, null); } catch { continue; }
                if (v == null || v is string || v.GetType().IsPrimitive || v.GetType().IsEnum) sb.Append(p.Name).Append('=').Append(v).Append(' ');
            }
            return sb.ToString().TrimEnd();
        }

        // ---- feedback snapshot ------------------------------------------------------------------------------------------

        /// <summary>Most-derived public instance property per name (a derived class may hide a base property of the same name).</summary>
        private static IEnumerable<PropertyInfo> Props(Type t)
        {
            var names = new HashSet<string>();
            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
                foreach (var p in cur.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (p.GetIndexParameters().Length == 0 && names.Add(p.Name)) yield return p;
        }

        // A sig the device doesn't have is a NullSig, which throws when read: skip it.
        private static string SafeRead(object v) { try { return ReadValue(v); } catch { return null; } }

        private static string ReadValue(object v)
        {
            switch (v)
            {
                case null: return null;
                case BoolOutputSig b: return b.BoolValue ? "true" : "false";
                case UShortOutputSig u: return u.UShortValue.ToString(CultureInfo.InvariantCulture);
                case StringOutputSig s: return "\"" + s.StringValue + "\"";
                case Enum e: return e + " (" + Convert.ToInt64(e, CultureInfo.InvariantCulture) + ")";
                default: return v.GetType().IsPrimitive || v is string ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
            }
        }

        /// <summary>Read every feedback on every component; return "path: old -> new" for each that changed since the last call.</summary>
        private List<string> Snapshot()
        {
            var changes = new List<string>();
            foreach (var comp in _components)
            {
                foreach (var p in Props(comp.Value.GetType()))
                {
                    if (p.GetGetMethod() == null || SkipMembers.Contains(p.Name)) continue;
                    var pt = p.PropertyType;
                    if (IsRoute(p))
                    {
                        object at; try { at = p.GetValue(comp.Value, null); } catch { continue; }
                        Record(comp.Key + "." + p.Name, at == null ? "none" : _names.TryGetValue(at, out var n) ? n : at.ToString(), changes);
                        continue;
                    }
                    if (pt == typeof(object) || IsComponentType(pt)) continue;
                    object v; try { v = p.GetValue(comp.Value, null); } catch { continue; }
                    if (v is BoolInputSig || v is UShortInputSig || v is StringInputSig) continue;
                    if (v is IEnumerable list && !(v is string))
                    {
                        int i = 0;
                        try { foreach (var item in list) { i++; Record(comp.Key + "." + p.Name + "[" + i + "]", SafeRead(item), changes); } } catch { }
                        continue;
                    }
                    Record(comp.Key + "." + p.Name, SafeRead(v), changes);
                }
            }
            return changes;
        }

        private void Record(string path, string value, List<string> changes)
        {
            if (value == null) return;
            if (_last.TryGetValue(path, out var old)) { if (old == value) return; changes.Add(path + ": " + old + " -> " + value); }
            _last[path] = value;
        }

        private string Dump(string filter)
        {
            RequireDevice();
            lock (_gate)
            {
                Snapshot();
                foreach (var kv in _last.Where(k => string.IsNullOrEmpty(filter) || k.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(k => k.Key))
                    CrestronConsole.PrintLine("  " + kv.Key + " = " + kv.Value);
            }
            return "dump done";
        }

        // ---- setters ----------------------------------------------------------------------------------------------------

        private void RequireDevice() { if (_device == null) throw new InvalidOperationException("no device declared: use psinit"); }

        private object Component(string name)
        {
            var c = _components.FirstOrDefault(k => string.Equals(k.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
            if (c == null) throw new ArgumentException("no component " + name);
            return c;
        }

        private static void SplitPath(string path, out string component, out string member)
        {
            var dot = path.LastIndexOf('.');
            if (dot < 0) throw new ArgumentException("path is Component.Member, e.g. Control.ServerUrl");
            component = path.Substring(0, dot); member = path.Substring(dot + 1);
        }

        private string ListSettable(string filter)
        {
            RequireDevice();
            var n = 0;
            foreach (var line in Settable()) if (string.IsNullOrEmpty(filter) || line.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) { CrestronConsole.PrintLine("  " + line); n++; }
            return n + " entries";
        }

        private List<string> _settable, _numbers;

        /// <summary>Everything the script can do: "set path : kind", "call path()", "args path(types)" and "ir path : commands".</summary>
        private List<string> Settable()
        {
            if (_settable != null) return _settable;
            var lines = new List<string>();
            foreach (var comp in _components)
            {
                foreach (var p in Props(comp.Value.GetType()))
                {
                    string kind = null; var pt = p.PropertyType;
                    if (pt == typeof(StringInputSig)) kind = "serial";
                    else if (pt == typeof(UShortInputSig)) kind = "analog";
                    else if (pt == typeof(BoolInputSig)) kind = "digital";
                    else if (pt.IsEnum && p.GetSetMethod() != null) kind = "enum " + string.Join("|", Enum.GetNames(pt));
                    else if (IsRoute(p) && p.GetSetMethod() != null) kind = "route " + string.Join("|", RouteChoices(comp.Value, pt).Concat(new[] { "none" }));
                    else if ((pt == typeof(string) || pt == typeof(bool) || pt == typeof(ushort)) && p.GetSetMethod() != null) kind = pt.Name;
                    if (kind != null) lines.Add("set  " + comp.Key + "." + p.Name + " : " + kind);
                }
                var names = new HashSet<string>();
                foreach (var m in comp.Value.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.IsSpecialName || m.DeclaringType == typeof(object) || NeverCall.Contains(m.Name)) continue;
                    if (m.GetParameters().Length == 0) { if (m.ReturnType == typeof(void) && names.Add(m.Name)) lines.Add("call " + comp.Key + "." + m.Name + "()"); continue; }
                    if (!CallableWithArgs(m)) continue;
                    var sig = m.Name + "(" + string.Join(", ", m.GetParameters().Select(q => DescribeParameter(q.ParameterType))) + ")";
                    if (names.Add(sig)) lines.Add("args " + comp.Key + "." + sig);
                }
                if (comp.Value is IROutputPort port)
                    try { var cmds = port.AvailableIRCmds(); if (cmds != null && cmds.Length > 0) lines.Add("ir   " + comp.Key + " : " + string.Join("|", cmds.Take(8))); } catch { }
            }
            return _settable = lines;
        }

        /// <summary>An output takes inputs; for USB an input takes outputs and an output takes inputs.</summary>
        private IEnumerable<string> RouteChoices(object owner, Type type)
        {
            foreach (var c in _components)
                if (c.Value is DMInputOutputBase && type.IsInstanceOfType(c.Value) && (owner is DMInput ? c.Value is DMOutput : c.Value is DMInput)) yield return c.Key;
        }

        private static readonly HashSet<string> PlainBases = new HashSet<string> { "Object", "GenericBase", "GenericDevice", "CrestronDevice", "DeviceBasis", "PortDevice" };

        private static bool CallableWithArgs(MethodInfo m) => !m.IsGenericMethod && !NeverCallWithArgs.Contains(m.Name) && !PlainBases.Contains(m.DeclaringType.Name)
            && (m.ReturnType == typeof(void) || m.ReturnType == typeof(int) || m.ReturnType == typeof(bool)) && !m.Name.StartsWith("Get", StringComparison.Ordinal) && !m.Name.StartsWith("Is", StringComparison.Ordinal)
            && !typeof(IEnumerable).IsAssignableFrom(m.DeclaringType) && m.GetParameters().All(p => DescribeParameter(p.ParameterType) != null);

        private static string DescribeParameter(Type t) =>
            t.IsEnum ? "enum " + string.Join("|", Enum.GetNames(t))
            : t == typeof(uint) || t == typeof(int) ? "index" : t == typeof(ushort) ? "analog" : t == typeof(bool) ? "digital" : t == typeof(string) ? "serial"
            : t == typeof(byte[]) ? "bytes" : t == typeof(Encoding) ? "encoding" : null;

        /// <summary>
        /// The join number of each feedback sig, as the SDK's own Sig.Number says. A device's reserved joins lie far outside the
        /// range a sweep would try, so the script adds these to what it sends.
        /// </summary>
        private List<string> Numbers()
        {
            if (_numbers != null) return _numbers;
            var lines = new List<string>();
            foreach (var comp in _components)
                foreach (var p in Props(comp.Value.GetType()))
                {
                    if (!typeof(Sig).IsAssignableFrom(p.PropertyType) || p.GetGetMethod() == null) continue;
                    try
                    {
                        var v = p.GetValue(comp.Value, null) as Sig;
                        var kind = v is BoolOutputSig ? "digital" : v is UShortOutputSig ? "analog" : v is StringOutputSig ? "serial" : null;
                        if (kind != null && v.Number > 0) lines.Add(comp.Key + "." + p.Name + " " + kind + " " + v.Number);
                    }
                    catch { }   // a NullSig: the device doesn't have it
                }
            return _numbers = lines;
        }

        // The console cuts long output, so lists go out numbered, 20 lines at a time, and the script asks again for what is missing.
        private string Page(string args)
        {
            RequireDevice();
            var sp = args.Split(' ');
            var from = 0; if (sp.Length > 1) int.TryParse(sp[1], out from);
            var lines = sp[0] == "numbers" ? Numbers() : sp[0] == "notes" ? _notes : Settable();
            for (int i = Math.Max(0, from); i < lines.Count && i < from + 20; i++) CrestronConsole.PrintLine("ITEM " + sp[0] + " " + i + " " + lines[i]);
            return "total=" + lines.Count;
        }

        private object Argument(Type t, string s)
        {
            if (t.IsEnum) return s.StartsWith("#", StringComparison.Ordinal) ? Enum.Parse(t, Enum.GetNames(t)[int.Parse(s.Substring(1), CultureInfo.InvariantCulture)]) : Enum.Parse(t, s, true);
            if (t == typeof(uint)) return uint.Parse(s, CultureInfo.InvariantCulture);
            if (t == typeof(int)) return int.Parse(s, CultureInfo.InvariantCulture);
            if (t == typeof(ushort)) return ParseUShort(s);
            if (t == typeof(bool)) return ParseBool(s);
            if (t == typeof(Encoding)) return Encoding.ASCII;
            if (t == typeof(byte[]))
            {
                // One entry for each input, counting up or down.
                var n = _device is Switch sw ? sw.NumberOfInputs : 4;
                return Enumerable.Range(1, n).Select(i => (byte)(s == "down" ? n + 1 - i : i)).ToArray();
            }
            return s;
        }

        private string CallWithArgs(string args)
        {
            RequireDevice();
            var parts = args.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            SplitPath(parts[0], out var compName, out var name);
            var owner = Component(compName);
            var given = parts.Skip(1).ToArray(); Exception last = null;
            foreach (var m in owner.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(x => x.Name == name && x.GetParameters().Length == given.Length && CallableWithArgs(x)))
            {
                object[] values;
                try { values = m.GetParameters().Select((p, i) => Argument(p.ParameterType, given[i])).ToArray(); }
                catch (Exception e) { last = e; continue; }
                var result = m.Invoke(owner, values);
                return parts[0] + "(" + string.Join(", ", values.Select(v => v is byte[] b ? string.Join("-", b) : Convert.ToString(v, CultureInfo.InvariantCulture))) + ")" + (m.ReturnType == typeof(void) ? "" : " returned " + result);
            }
            throw last ?? new ArgumentException("no method " + parts[0] + " with " + given.Length + " simple arguments");
        }

        private string PressIr(string args)
        {
            RequireDevice();
            var sp = args.IndexOf(' '); if (sp < 0) throw new ArgumentException("psir <port path> <command>");
            var port = Component(args.Substring(0, sp)) as IROutputPort; if (port == null) throw new ArgumentException(args.Substring(0, sp) + " is not an IR port");
            port.PressAndRelease(args.Substring(sp + 1), 200);
            return args;
        }

        private string PulseEnter()
        {
            RequireDevice();
            var done = new List<string>();
            foreach (var name in new[] { "VideoEnter", "AudioEnter", "USBEnter" })
                try
                {
                    var p = Props(_device.GetType()).FirstOrDefault(x => x.Name == name);
                    if (p != null && p.GetValue(_device, null) is BoolInputSig b) { b.BoolValue = true; b.BoolValue = false; done.Add(name); }
                }
                catch { }   // not on this switcher
            return done.Count == 0 ? "no enter on this device" : string.Join(" ", done);
        }

        private string SetPath(string args)
        {
            RequireDevice();
            var sp = args.IndexOf(' ');
            var path = sp < 0 ? args : args.Substring(0, sp); var value = sp < 0 ? "" : args.Substring(sp + 1);
            SplitPath(path, out var compName, out var member);
            var owner = Component(compName);
            var prop = Props(owner.GetType()).FirstOrDefault(p => string.Equals(p.Name, member, StringComparison.OrdinalIgnoreCase));
            if (prop == null) throw new ArgumentException("no property " + path);
            var cur = prop.GetGetMethod() != null ? prop.GetValue(owner, null) : null;
            switch (cur)
            {
                case StringInputSig s: s.StringValue = value; return path + ".StringValue = \"" + value + "\"";
                case UShortInputSig u: var uv = ParseUShort(value); u.UShortValue = uv; return path + ".UShortValue = " + uv;
                case BoolInputSig b: var bv = ParseBool(value); b.BoolValue = bv; return path + ".BoolValue = " + bv;
            }
            if (IsRoute(prop))
            {
                prop.SetValue(owner, value == "none" ? null : Component(value), null);
                return path + " = " + value;
            }
            var pt = prop.PropertyType;
            object v = pt.IsEnum ? (int.TryParse(value, out var iv) ? Enum.ToObject(pt, iv) : Enum.Parse(pt, value, true))
                : pt == typeof(bool) ? (object)ParseBool(value) : pt == typeof(ushort) ? (object)ParseUShort(value) : value;
            prop.SetValue(owner, v, null);
            return path + " = " + v + (pt.IsEnum ? " (" + Convert.ToInt64(v, CultureInfo.InvariantCulture) + ")" : "");
        }

        private string CallPath(string path)
        {
            RequireDevice();
            SplitPath(path.Trim().TrimEnd('(', ')'), out var compName, out var name);
            if (NeverCall.Contains(name)) throw new ArgumentException(name + " is never called by this program");
            var owner = Component(compName);
            var m = owner.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) && x.GetParameters().Length == 0);
            if (m == null) throw new ArgumentException("no method " + path);
            m.Invoke(owner, null);
            return path + "()";
        }

        private static ushort ParseUShort(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? ushort.Parse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : ushort.Parse(s, CultureInfo.InvariantCulture);
        private static bool ParseBool(string s) => s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("on", StringComparison.OrdinalIgnoreCase);

        // 4-series refuses console help text of 79 bytes or more, and then the program fails to start.
        private static void AddCommand(string name, string help, Func<string, string> action)
        {
            if (help.Length >= 79) help = help.Substring(0, 78);
            CrestronConsole.AddNewConsoleCommand(a =>
            {
                var arg = (a ?? "").Trim();
                try { Print("CMD " + name + " " + arg + " => " + action(arg)); }
                catch (Exception e) { Print("CMD " + name + " " + arg + " failed: " + Inner(e).Message); }
            }, name, help, ConsoleAccessLevelEnum.AccessOperator);
        }
    }
}
