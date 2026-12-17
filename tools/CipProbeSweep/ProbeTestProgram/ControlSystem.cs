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

namespace ProbeTestProgram
{
    /// <summary>
    /// Test program for OpenVP's CIP probe sweep. Declares one Ethernet device of any SDK class at an IP ID, given in
    /// /user/probe-sweep.txt ("class=DmNvx360" and "ipid=11", hex) or later with the console command "psinit".
    /// Every event the device or its components raise is printed with each feedback value that changed, and console
    /// commands set any property or call any no-argument method, found by reflection over the SDK's public API.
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
        private static readonly string[] NeverCall = { "Reboot", "Dispose", "Register", "UnRegister", "ReRegister", "Unregister", "FactoryReset", "Restore", "GetType" };

        public ControlSystem() : base()
        {
            try
            {
                Crestron.SimplSharpPro.CrestronThread.Thread.MaxNumberOfUserThreads = 20;
                AddCommand("psinit", "psinit <Class> <ipid hex> : declare and register the device", a => { var p = a.Split(' '); return Init(p[0], p.Length > 1 ? p[1] : "11"); });
                AddCommand("psinfo", "psinfo : device class, IP ID, registration and online state", a => Info());
                AddCommand("pslist", "pslist [filter] : list settable properties and methods", a => ListSettable(a));
                AddCommand("psset", "psset <path> <value> : set a property listed by pslist", a => SetPath(a));
                AddCommand("pscall", "pscall <path> : call a method listed by pslist", a => CallPath(a));
                AddCommand("psdump", "psdump [filter] : print every feedback value now", a => Dump(a));
                AddCommand("pslog", "pslog [since] : replay printed lines after number <since>", a => LogSince(a));

                var cfg = ReadConfig();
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

        private string Init(string className, string ipIdHex)
        {
            if (_device != null) return "already declared: " + Info();
            // The SDK's device assemblies load lazily: load them by name so their classes can be found.
            foreach (var n in new[] { "DM", "DeviceSupport", "UI", "GeneralIO", "Keypads", "Lighting", "Media", "Gateways", "AudioDistribution",
                                      "Thermostats", "Shades", "Remotes", "UC", "Fusion", "EthernetCommunications", "CrestronConnected", "ThreeSeriesCards" })
                try { Assembly.Load("Crestron.SimplSharpPro." + n); } catch { }
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name.StartsWith("Crestron", StringComparison.Ordinal))
                .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); } })
                .FirstOrDefault(t => t.IsPublic && !t.IsAbstract && (t.Name == className || t.FullName == className) && typeof(GenericDevice).IsAssignableFrom(t));
            if (type == null) return "no device class " + className;
            var ctor = type.GetConstructor(new[] { typeof(uint), typeof(CrestronControlSystem) });
            if (ctor == null) return className + " has no (uint ipId, CrestronControlSystem) constructor";
            _ipId = uint.Parse(ipIdHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            _class = type.FullName;
            _device = (GenericDevice)ctor.Invoke(new object[] { _ipId, this });

            _components.Clear();
            Discover("Device", _device, 0, new HashSet<object>(ReferenceComparer.Instance));
            foreach (var c in _components) Hook(c.Value, c.Key);

            var result = _device.Register();
            return "declared " + _class + " at IP ID " + _ipId.ToString("X2") + ", " + _components.Count + " components, Register() = " + result
                + (result != eDeviceRegistrationUnRegistrationResponse.Success ? " (" + _device.RegistrationFailureReason + ")" : "");
        }

        private string Info() => _device == null ? "no device declared"
            : "class=" + _class + " ipid=" + _ipId.ToString("X2") + " registered=" + _device.Registered + " online=" + _device.IsOnline;

        private static readonly HashSet<string> SkipMembers = new HashSet<string> { "Parent", "Parent2", "Owner", "UserSpecifiedObject", "Card", "InputOutput", "ConnectedIpList" };

        /// <summary>Find the device's components: public properties holding Crestron objects that are not sigs, two levels down, collections by index.</summary>
        private void Discover(string path, object obj, int depth, HashSet<object> seen)
        {
            if (obj == null || !seen.Add(obj)) return;
            _components.Add(new KeyValuePair<string, object>(path, obj));
            if (depth >= 2) return;
            foreach (var p in Props(obj.GetType()))
            {
                if (SkipMembers.Contains(p.Name) || p.GetGetMethod() == null || !IsComponentType(p.PropertyType)) continue;
                object v; try { v = p.GetValue(obj, null); } catch { continue; }
                if (v == null) { Print("no " + path + "." + p.Name + " on this device"); continue; }
                if (v is IEnumerable list && !(v is string))
                {
                    int i = 0; var items = new List<object>();
                    try { foreach (var item in list) items.Add(item); } catch { continue; }
                    foreach (var item in items) { i++; if (item != null && IsComponentType(item.GetType())) Discover((path == "Device" ? "" : path + ".") + p.Name + "[" + i + "]", item, depth + 1, seen); }
                }
                else Discover((path == "Device" ? "" : path + ".") + p.Name, v, depth + 1, seen);
            }
        }

        private static bool IsComponentType(Type t)
        {
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(object) || typeof(Sig).IsAssignableFrom(t) || typeof(CrestronControlSystem).IsAssignableFrom(t)) return false;
            if (t.IsGenericType && t.GetGenericArguments().Any(g => typeof(Sig).IsAssignableFrom(g) || g.IsPrimitive || g == typeof(string))) return false;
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
            foreach (var comp in _components)
            {
                foreach (var p in Props(comp.Value.GetType()))
                {
                    string kind = null; var pt = p.PropertyType;
                    if (pt == typeof(StringInputSig)) kind = "serial";
                    else if (pt == typeof(UShortInputSig)) kind = "analog";
                    else if (pt == typeof(BoolInputSig)) kind = "digital";
                    else if (pt.IsEnum && p.GetSetMethod() != null) kind = "enum " + string.Join("|", Enum.GetNames(pt));
                    else if ((pt == typeof(string) || pt == typeof(bool) || pt == typeof(ushort)) && p.GetSetMethod() != null) kind = pt.Name;
                    if (kind == null) continue;
                    var path = comp.Key + "." + p.Name;
                    if (!string.IsNullOrEmpty(filter) && path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    CrestronConsole.PrintLine("  set  " + path + " : " + kind); n++;
                }
                var names = new HashSet<string>();
                foreach (var m in comp.Value.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.IsSpecialName || m.GetParameters().Length != 0 || m.ReturnType != typeof(void) || m.DeclaringType == typeof(object) || NeverCall.Contains(m.Name) || !names.Add(m.Name)) continue;
                    var path = comp.Key + "." + m.Name;
                    if (!string.IsNullOrEmpty(filter) && path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    CrestronConsole.PrintLine("  call " + path + "()"); n++;
                }
            }
            return n + " entries";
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
                catch (Exception e) { var inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e; Print("CMD " + name + " " + arg + " failed: " + inner.Message); }
            }, name, help, ConsoleAccessLevelEnum.AccessOperator);
        }
    }
}
