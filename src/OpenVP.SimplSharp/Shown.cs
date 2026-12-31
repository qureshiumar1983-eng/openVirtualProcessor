using System;
using System.Collections.Generic;
using OpenVP.Core.Inspection;

namespace OpenVP.SimplSharp
{
    internal interface IShown { ShownValue Show(); }

    /// <summary>
    /// How this library's objects look when someone looks into a running program (docs/source-view.md): what they are for, not their
    /// insides. Runs on any thread, so nothing here takes a lock or calls a member that a program can override.
    /// </summary>
    public static class Shown
    {
        public static ShownValue Describe(object value)
        {
            switch (value)
            {
                case IShown s: return s.Show();
                case Crestron.SimplSharpPro.Sig s:
                    // Straight from the device's table: the program's own Sig classes can't get in between.
                    object now;
                    try { now = Now(s); } catch (Exception) { return new ShownValue($"join {s.Number}"); }
                    return new ShownValue($"join {s.Number} = {SecretOrText(s.Name, now)}", s.UserObject == null ? null : new[] { ("UserObject", s.UserObject) });
                case Crestron.SimplSharpPro.CrestronControlSystem: return null;
                case Crestron.SimplSharpPro.GenericBase d:
                    return new ShownValue($"ID {d.ID:X2}, {(!d.Registered ? "not registered" : d.ConnectedDevice is not { } c ? "registered" : c.Online ? "online" : "offline")}");
                case Crestron.SimplSharpPro.SmartObject o:
                    return new ShownValue($"smart object {o.ID}", o.UserObject == null ? null : new[] { ("UserObject", o.UserObject) });
                case Crestron.SimplSharp.CTimer t: return t.Shown();
                case Crestron.SimplSharpPro.CrestronThread.Thread t: return new ShownValue($"{(t.Name is { } n ? n + ", " : "")}{t.ThreadState}");
                case Crestron.SimplSharp.CrestronSockets.TCPClient tcp:
                    return new ShownValue($"{SecretText.Show(tcp.AddressClientConnectedTo ?? "", 100)}:{tcp.PortNumber}, {tcp.ClientStatus}");
                case Crestron.SimplSharp.IPAddress a: return new ShownValue(a.Inner.GetType() == typeof(System.Net.IPAddress) ? a.Inner.ToString() : null);
                case Crestron.SimplSharp.SimplSharpString s: return new ShownValue(SecretText.Show((string)s, ObjectReader.MaxText));
                default: return null;
            }
        }

        private static object Now(Crestron.SimplSharpPro.Sig s) =>
            s is Crestron.SimplSharpPro.BoolOutputSig or Crestron.SimplSharpPro.UShortOutputSig or Crestron.SimplSharpPro.StringOutputSig ? s.Owner.Input(s.Key) : s.Owner.Feedback(s.Key);

        private static string SecretOrText(string name, object value) =>
            SecretText.IsName(name) ? SecretText.Hidden : value switch { bool b => b ? "1" : "0", string t => "\"" + SecretText.Show(t, 100) + "\"", _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) };
    }
}
